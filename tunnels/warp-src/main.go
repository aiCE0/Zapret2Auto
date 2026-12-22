// z2k-warpd-win — Windows host adapter for the z2k WARP engine.
//
// The account, Cloudflare registration, ladder and both transports (WireGuard UDP
// and MASQUE over HTTP/2 TCP) are the z2k-warpd implementation by Necronicle
// (MIT). This command adds the Windows-only pieces: Wintun setup through the
// wireguard-go tun package, a full-tunnel routing policy, and a stop-file based
// graceful shutdown for the GUI controller.
package main

import (
	"bufio"
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"net"
	"net/http"
	"net/url"
	"os"
	"os/signal"
	"path/filepath"
	"runtime"
	"strings"
	"time"

	"golang.zx2c4.com/wireguard/tun"

	"github.com/necronicle/z2k/z2k-warpd/internal/account"
	"github.com/necronicle/z2k/z2k-warpd/internal/engine"
	"github.com/necronicle/z2k/z2k-warpd/internal/health"
	"github.com/necronicle/z2k/z2k-warpd/internal/ladder"
	"github.com/necronicle/z2k/z2k-warpd/internal/status"
	"github.com/necronicle/z2k/z2k-warpd/internal/transport"
	"github.com/necronicle/z2k/z2k-warpd/internal/transport/h2"
	"github.com/necronicle/z2k/z2k-warpd/internal/transport/wg"
)

var version = "dev"

func main() {
	runtime.GOMAXPROCS(2)
	if len(os.Args) < 2 {
		usage()
	}
	switch os.Args[1] {
	case "version":
		fmt.Println("z2k-warpd-win", version)
	case "register":
		os.Exit(cmdRegister(os.Args[2:]))
	case "run":
		os.Exit(cmdRun(os.Args[2:]))
	case "status":
		os.Exit(cmdStatus(os.Args[2:]))
	case "cleanup":
		os.Exit(cmdCleanup(os.Args[2:]))
	default:
		usage()
	}
}

func usage() {
	fmt.Fprintln(os.Stderr, "usage: z2k-warpd-win register|run|status|cleanup|version [flags]")
	os.Exit(2)
}

func newAccountClient(proxy string) (*account.Client, error) {
	c := &account.Client{HTTP: &http.Client{Timeout: 25 * time.Second}}
	if proxy != "" {
		u, err := url.Parse(proxy)
		if err != nil {
			return nil, err
		}
		c.HTTP.Transport = &http.Transport{Proxy: http.ProxyURL(u)}
	}
	return c, nil
}

// resolveHosts resolves the API and optional proxy host BEFORE the full-tunnel
// default route is installed. The resulting addresses are pinned to the
// physical uplink, and the SwitchTunnel HTTP client dials them by IP. That lets
// the engine obtain the MASQUE key or switch transports while the WARP tunnel
// itself is still down (otherwise DNS and the API would be routed into a dead
// TUN).
func resolveHosts(proxy string) (map[string][]net.IP, error) {
	pins := map[string][]net.IP{}
	hosts := []string{"api.cloudflareclient.com"}
	if proxy != "" {
		if u, err := url.Parse(proxy); err == nil && u.Hostname() != "" {
			hosts = append(hosts, u.Hostname())
		}
	}
	for _, h := range hosts {
		if lit := net.ParseIP(h); lit != nil {
			// An IP-literal proxy must also stay on the physical uplink while
			// the TUN carries the default route.
			if v4 := lit.To4(); v4 != nil {
				pins[strings.ToLower(h)] = []net.IP{v4}
			} else {
				pins[strings.ToLower(h)] = []net.IP{lit}
			}
			continue
		}
		ips, err := net.LookupIP(h)
		if err != nil || len(ips) == 0 {
			if err != nil {
				return pins, fmt.Errorf("resolve %s: %w", h, err)
			}
			return pins, fmt.Errorf("resolve %s: no addresses", h)
		}
		// Prefer IPv4: the Windows preview routes IPv4 only.
		var chosen []net.IP
		for _, ip := range ips {
			if v4 := ip.To4(); v4 != nil {
				chosen = append(chosen, v4)
			}
		}
		if len(chosen) == 0 {
			chosen = ips
		}
		pins[strings.ToLower(h)] = chosen
	}
	return pins, nil
}

func newPinnedAccountClient(proxy string, pins map[string][]net.IP) (*account.Client, error) {
	tr := &http.Transport{}
	if proxy != "" {
		u, err := url.Parse(proxy)
		if err != nil {
			return nil, err
		}
		tr.Proxy = http.ProxyURL(u)
	}
	baseDialer := &net.Dialer{Timeout: 15 * time.Second}
	tr.DialContext = func(ctx context.Context, network, addr string) (net.Conn, error) {
		host, port, err := net.SplitHostPort(addr)
		if err == nil && net.ParseIP(host) == nil {
			ips := pins[strings.ToLower(host)]
			if len(ips) == 0 {
				return nil, fmt.Errorf("no pinned address for %s", host)
			}
			addr = net.JoinHostPort(ips[0].String(), port)
		}
		return baseDialer.DialContext(ctx, network, addr)
	}
	c := &account.Client{HTTP: &http.Client{Timeout: 25 * time.Second, Transport: tr}}
	return c, nil
}

func cmdRegister(args []string) int {
	fs := flag.NewFlagSet("register", flag.ExitOnError)
	devPath := fs.String("device", "", "device.json")
	proxy := fs.String("proxy", "", "optional HTTPS proxy")
	fs.Parse(args)
	if *devPath == "" {
		fmt.Fprintln(os.Stderr, "register: --device is required")
		return 2
	}
	client, err := newAccountClient(*proxy)
	if err != nil {
		fmt.Fprintln(os.Stderr, "register: bad proxy:", err)
		return 1
	}
	ctx, cancel := context.WithTimeout(context.Background(), 60*time.Second)
	defer cancel()
	d, created, err := client.Ensure(ctx, *devPath)
	if err != nil {
		if errors.Is(err, account.ErrRevoked) {
			fmt.Fprintln(os.Stderr, status.ErrDeviceRevoked, err)
		} else {
			fmt.Fprintln(os.Stderr, status.ErrRegisterBlocked, err)
		}
		return 1
	}
	if created {
		fmt.Println("registered", d.ID)
	} else {
		fmt.Println("device ok", d.ID)
	}
	return 0
}

func readEndpoints(path string) []string {
	f, err := os.Open(path)
	if err != nil {
		return nil
	}
	defer f.Close()
	var out []string
	sc := bufio.NewScanner(f)
	for sc.Scan() {
		line := strings.TrimSpace(sc.Text())
		if line == "" || strings.HasPrefix(line, "#") {
			continue
		}
		if net.ParseIP(line) == nil {
			continue
		}
		out = append(out, line)
	}
	return out
}

func cmdRun(args []string) int {
	fs := flag.NewFlagSet("run", flag.ExitOnError)
	devPath := fs.String("device", "", "device.json")
	stPath := fs.String("status", "", "status.json")
	logPath := fs.String("log", "", "log file")
	stopPath := fs.String("stop-file", "", "file whose appearance requests a graceful stop")
	epPath := fs.String("endpoints", "", "fallback WARP endpoint hosts, one IP per line")
	modeArg := fs.String("transport", "auto", "auto | wg | h2")
	proxy := fs.String("proxy", "", "optional HTTPS proxy for API")
	split := fs.Bool("split", false, "selective routing mode: keep the physical default route; only pinned probe and app-added routes use WARP")
	fs.Parse(args)
	if *devPath == "" || *stPath == "" {
		fmt.Fprintln(os.Stderr, "run: --device and --status are required")
		return 2
	}
	dir := filepath.Dir(*stPath)
	if err := os.MkdirAll(dir, 0700); err != nil {
		fmt.Fprintln(os.Stderr, "mkdir:", err)
		return 1
	}
	statePath := filepath.Join(dir, "windows-routes.json")

	var logFile *os.File
	if *logPath != "" {
		if err := os.MkdirAll(filepath.Dir(*logPath), 0700); err == nil {
			logFile, _ = os.OpenFile(*logPath, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0600)
		}
	}
	logf := func(format string, a ...any) {
		line := time.Now().Format("2006-01-02 15:04:05.000") + " " + fmt.Sprintf(format, a...)
		fmt.Fprintln(os.Stderr, line)
		if logFile != nil {
			fmt.Fprintln(logFile, line)
		}
	}
	if logFile != nil {
		defer logFile.Close()
	}
	if *stopPath != "" {
		_ = os.Remove(*stopPath)
	}

	if hosts := readEndpoints(*epPath); len(hosts) > 0 {
		ladder.SetFallbackHosts(hosts)
		logf("endpoints: %d fallback hosts from %s", len(hosts), *epPath)
	}
	device, err := account.Load(*devPath)
	if err != nil {
		logf("device.json: %v", err)
		return 1
	}
	pins, pinErr := resolveHosts(*proxy)
	if pinErr != nil {
		logf("api pin: %v (continue; running tunnel may still work)", pinErr)
	}
	// Remove routes/adapter from a previous ungraceful run before our engine
	// creates its TUN and installs full-tunnel routes.
	cleanupStaleRoutes(statePath, logf)
	w := newWinNet(statePath, logf)
	w.split = *split
	endpoints := endpointsForDevice(device)
	for _, ips := range pins {
		for _, ip := range ips {
			if v4 := ip.To4(); v4 != nil {
				endpoints = append(endpoints, v4.String())
			}
		}
	}
	w.setEndpoints(uniqueStrings(endpoints))
	logf("endpoints to keep on uplink: %v", w.endpoints)

	mode, modeOK := ladder.ParseMode(*modeArg)
	if !modeOK {
		logf("unknown transport mode %q — using auto", *modeArg)
	}
	cfg := engine.Config{
		DevicePath: *devPath,
		StatusPath: *stPath,
		Logf:       logf,
		Proxy:      *proxy,
		Mode:       mode,
		Run:        w.Run,
		CreateTUN: func(name string, mtu int) (tun.Device, error) {
			dev, err := tun.CreateTUN(name, mtu)
			if err == nil {
				w.setName(name)
			}
			return dev, err
		},
		Probe: health.TraceProbe(8 * time.Second),
		NewTransport: func(step account.Step, dev tun.Device, d *account.Device) (transport.Transport, error) {
			switch step.Transport {
			case "wg":
				return wg.New(dev, d, step.Host, step.Port, logf)
			case "h2":
				return h2.New(dev, d, logf)
			}
			return nil, fmt.Errorf("unknown transport %q", step.Transport)
		},
	}
	if c, cerr := newPinnedAccountClient(*proxy, pins); cerr == nil {
		pinned := c
		cfg.SwitchTunnel = func(ctx context.Context, d *account.Device, tunnel string) error {
			err := pinned.SwitchTunnel(ctx, d, tunnel)
			if err == nil || errors.Is(err, account.ErrRevoked) || *proxy == "" {
				return err
			}
			logf("api: switch to %s direct failed (%v) — retrying via proxy", tunnel, err)
			relay, perr := newPinnedAccountClient(*proxy, pins)
			if perr != nil {
				return err
			}
			return relay.SwitchTunnel(ctx, d, tunnel)
		}
	} else {
		logf("api pinned client: %v", cerr)
	}

	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt)
	defer cancel()
	if *stopPath != "" {
		go func() {
			t := time.NewTicker(150 * time.Millisecond)
			defer t.Stop()
			for {
				select {
				case <-ctx.Done():
					return
				case <-t.C:
					if _, err := os.Stat(*stopPath); err == nil {
						logf("stop file detected — shutting down")
						cancel()
						return
					}
				}
			}
		}()
	}

	logf("z2k-warpd-win %s starting (mode=%s split=%t)", version, mode, *split)
	err = engine.Run(ctx, cfg)
	if err != nil {
		if errors.Is(err, engine.ErrAlreadyRunning) {
			logf("engine is already running")
			return 0
		}
		logf("fatal: %v", err)
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	// engine.Run removes routes through the ip "down" call; run cleanup again
	// defensively for the case where Run returned before the TUN was brought up.
	w.mu.Lock()
	_ = w.cleanupLocked(false)
	w.mu.Unlock()
	logf("stopped")
	return 0
}

func uniqueStrings(in []string) []string {
	seen := map[string]bool{}
	out := make([]string, 0, len(in))
	for _, s := range in {
		if s == "" || seen[s] {
			continue
		}
		seen[s] = true
		out = append(out, s)
	}
	return out
}

func cmdStatus(args []string) int {
	fs := flag.NewFlagSet("status", flag.ExitOnError)
	stPath := fs.String("status", "", "status.json")
	fs.Parse(args)
	if *stPath == "" {
		fmt.Fprintln(os.Stderr, "status: --status is required")
		return 2
	}
	b, err := os.ReadFile(*stPath)
	if err != nil {
		return 1
	}
	var s status.Status
	if err := json.Unmarshal(b, &s); err != nil {
		return 1
	}
	os.Stdout.Write(b)
	fmt.Println()
	if !s.Ready {
		return 2
	}
	return 0
}

func cmdCleanup(args []string) int {
	fs := flag.NewFlagSet("cleanup", flag.ExitOnError)
	statePath := fs.String("state", "", "windows-routes.json")
	iface := fs.String("iface", "z2ktun0", "Wintun adapter name")
	fs.Parse(args)
	if *statePath == "" {
		fmt.Fprintln(os.Stderr, "cleanup: --state is required")
		return 2
	}
	w := newWinNet(*statePath, func(string, ...any) {})
	w.iface = *iface
	w.mu.Lock()
	defer w.mu.Unlock()
	if err := w.cleanupLocked(true); err != nil {
		fmt.Fprintln(os.Stderr, err)
		return 1
	}
	return 0
}
