package main

import (
	"encoding/json"
	"errors"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"syscall"

	"github.com/necronicle/z2k/z2k-warpd/internal/account"
	"github.com/necronicle/z2k/z2k-warpd/internal/ladder"
)

// winRouteState is persisted next to status.json so that the controller can clean
// up a previous hard-killed engine before starting a new one.
type winRouteState struct {
	Iface       string   `json:"iface"`
	IfaceIndex  int      `json:"iface_index"`
	PhysIndex   int      `json:"phys_index"`
	PhysNextHop string   `json:"phys_next_hop"`
	Endpoints   []string `json:"endpoints"`
	Active      bool     `json:"active"`
}

// winNet adapts the Linux `ip`/iptables commands used by z2k-warpd to Windows
// networking. The Wintun adapter is created by wireguard-go; this type assigns
// its address, pins WARP endpoint routes to the physical uplink, installs the
// default route into the tunnel and configures DNS on the tunnel interface.
type winNet struct {
	mu          sync.Mutex
	logf        func(string, ...any)
	statePath   string
	iface       string
	ifaceIndex  int
	physIndex   int
	physNextHop string
	endpoints   []string
	addr        string
	mtu         string
	active      bool
	split       bool
}

func newWinNet(statePath string, logf func(string, ...any)) *winNet {
	return &winNet{statePath: statePath, logf: logf}
}

func (w *winNet) setName(name string) {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.iface = name
}

func (w *winNet) setEndpoints(ep []string) {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.endpoints = append([]string(nil), ep...)
}

// endpointsForDevice builds the complete set of IPv4 hosts that must stay on the
// physical uplink: the assigned WG endpoint, all alternative endpoints, the
// MASQUE endpoint and every fallback address used by the ladder.
func endpointsForDevice(d *account.Device) []string {
	seen := map[string]bool{}
	out := []string{}
	add := func(s string) {
		if s == "" || seen[s] {
			return
		}
		seen[s] = true
		out = append(out, s)
	}
	add(d.Endpoint.V4)
	add(d.Endpoint.H2)
	for _, a := range d.Endpoint.Alt {
		add(a.Host)
	}
	for _, h := range ladder.FallbackHosts() {
		add(h)
	}
	if !seen[account.DefaultH2Endpoint] {
		add(account.DefaultH2Endpoint)
	}
	return out
}

func psQuote(s string) string {
	return "'" + strings.ReplaceAll(s, "'", "''") + "'"
}

func (w *winNet) runPS(script string) (string, error) {
	cmd := exec.Command("powershell.exe", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script)
	cmd.SysProcAttr = &syscall.SysProcAttr{HideWindow: true}
	out, err := cmd.CombinedOutput()
	text := strings.TrimSpace(string(out))
	if err != nil {
		if text == "" {
			return "", fmt.Errorf("powershell: %w", err)
		}
		return text, fmt.Errorf("powershell: %w: %s", err, text)
	}
	return text, nil
}

func (w *winNet) saveStateLocked() error {
	st := winRouteState{Iface: w.iface, IfaceIndex: w.ifaceIndex, PhysIndex: w.physIndex,
		PhysNextHop: w.physNextHop, Endpoints: w.endpoints, Active: w.active}
	b, err := json.MarshalIndent(st, "", "  ")
	if err != nil {
		return err
	}
	if err := os.MkdirAll(filepath.Dir(w.statePath), 0700); err != nil {
		return err
	}
	return os.WriteFile(w.statePath, b, 0600)
}

func (w *winNet) setupLocked() error {
	if w.active {
		return nil
	}
	if w.addr == "" {
		return errors.New("windows route: no tunnel address")
	}
	mtu := 1280
	if w.mtu != "" {
		if v, err := strconv.Atoi(w.mtu); err == nil && v > 0 {
			mtu = v
		}
	}
	var eps strings.Builder
	for _, h := range w.endpoints {
		eps.WriteString("$hosts += " + psQuote(h) + "\n")
	}
	script := `
$ErrorActionPreference = 'Stop'
$name = ` + psQuote(w.iface) + `
$tun = Get-NetAdapter -Name $name -ErrorAction Stop
$idx = [int]$tun.ifIndex
$phys = @(Get-NetRoute -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
    Where-Object { $_.InterfaceIndex -ne $idx -and $_.NextHop -ne '0.0.0.0' } |
    Sort-Object { [int]$_.RouteMetric + [int](Get-NetIPInterface -AddressFamily IPv4 -InterfaceIndex $_.InterfaceIndex -ErrorAction SilentlyContinue | Select-Object -First 1).InterfaceMetric } |
    Select-Object -First 1)
if ($phys.Count -eq 0) { throw 'physical default route not found' }
$physIf = [int]$phys[0].InterfaceIndex
$nextHop = [string]$phys[0].NextHop
$addr = ` + psQuote(w.addr) + `
$hosts = @()
` + eps.String() + `
if (-not (Get-NetIPAddress -InterfaceIndex $idx -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -eq $addr })) {
    New-NetIPAddress -InterfaceIndex $idx -IPAddress $addr -PrefixLength 32 -AddressFamily IPv4 -ErrorAction Stop | Out-Null
}
Set-NetIPInterface -InterfaceIndex $idx -AddressFamily IPv4 -NlMtuBytes ` + strconv.Itoa(mtu) + ` -InterfaceMetric 1 -ErrorAction Stop
foreach ($h in ($hosts | Select-Object -Unique)) {
    New-NetRoute -DestinationPrefix ($h + '/32') -InterfaceIndex $physIf -NextHop $nextHop -RouteMetric 1 -PolicyStore ActiveStore -ErrorAction Stop | Out-Null
}
$split = ` + boolPS(w.split) + `
if ($split) {
    # Split mode: keep the physical default route. Only 1.1.1.1 is pinned into the
    # tunnel so the engine health probe checks the WARP path, while the controller
    # adds /32 (and CIDR) routes for selected blocked hosts later.
    New-NetRoute -DestinationPrefix '1.1.1.1/32' -InterfaceIndex $idx -NextHop '0.0.0.0' -RouteMetric 1 -PolicyStore ActiveStore -ErrorAction Stop | Out-Null
} else {
    Set-DnsClientServerAddress -InterfaceIndex $idx -ServerAddresses @('1.1.1.1','1.0.0.1') -ErrorAction Stop
    New-NetRoute -DestinationPrefix '0.0.0.0/0' -InterfaceIndex $idx -NextHop '0.0.0.0' -RouteMetric 1 -PolicyStore ActiveStore -ErrorAction Stop | Out-Null
    Clear-DnsClientCache -ErrorAction SilentlyContinue
}
Write-Output ("iface=" + $idx + " phys=" + $physIf + " hop=" + $nextHop + " hosts=" + ($hosts | Select-Object -Unique).Count)
`
	out, err := w.runPS(script)
	if err != nil {
		return fmt.Errorf("windows route setup: %w", err)
	}
	// Parse iface/phys/hop from output. Fall back to adapter lookup if any parse fails.
	for _, field := range strings.Fields(out) {
		kv := strings.SplitN(field, "=", 2)
		if len(kv) != 2 {
			continue
		}
		switch kv[0] {
		case "iface":
			w.ifaceIndex, _ = strconv.Atoi(kv[1])
		case "phys":
			w.physIndex, _ = strconv.Atoi(kv[1])
		case "hop":
			w.physNextHop = kv[1]
		}
	}
	if w.ifaceIndex == 0 {
		return fmt.Errorf("windows route setup: could not read tunnel interface index (%s)", out)
	}
	w.active = true
	if err := w.saveStateLocked(); err != nil {
		w.logf("windows route: save state: %v", err)
	}
	kind := "full"
	if w.split {
		kind = "split"
	}
	w.logf("windows %s tunnel: iface=%s idx=%d phys=%d hop=%s hosts=%d", kind, w.iface, w.ifaceIndex, w.physIndex, w.physNextHop, len(w.endpoints))
	return nil
}

func (w *winNet) cleanupLocked(tryDeleteAdapter bool) error {
	st := winRouteState{Iface: w.iface, IfaceIndex: w.ifaceIndex, PhysIndex: w.physIndex,
		PhysNextHop: w.physNextHop, Endpoints: w.endpoints, Active: w.active}
	// If our in-memory state is empty, try the persisted one from a previous run.
	if st.IfaceIndex == 0 && w.statePath != "" {
		if b, err := os.ReadFile(w.statePath); err == nil {
			var saved winRouteState
			if json.Unmarshal(b, &saved) == nil && saved.IfaceIndex != 0 {
				st = saved
			}
		}
	}
	var script strings.Builder
	script.WriteString("$ErrorActionPreference = 'SilentlyContinue'\n")
	if st.IfaceIndex != 0 {
		script.WriteString("Remove-NetRoute -DestinationPrefix '0.0.0.0/0' -InterfaceIndex " + strconv.Itoa(st.IfaceIndex) + " -NextHop '0.0.0.0' -PolicyStore ActiveStore -Confirm:$false -ErrorAction SilentlyContinue | Out-Null\n")
		script.WriteString("Remove-NetRoute -DestinationPrefix '1.1.1.1/32' -InterfaceIndex " + strconv.Itoa(st.IfaceIndex) + " -NextHop '0.0.0.0' -PolicyStore ActiveStore -Confirm:$false -ErrorAction SilentlyContinue | Out-Null\n")
		script.WriteString("Remove-DnsClientServerAddress -InterfaceIndex " + strconv.Itoa(st.IfaceIndex) + " -Confirm:$false -ErrorAction SilentlyContinue | Out-Null\n")
	}
	if st.PhysIndex != 0 {
		for _, h := range st.Endpoints {
			script.WriteString("Remove-NetRoute -DestinationPrefix " + psQuote(h+"/32") + " -InterfaceIndex " + strconv.Itoa(st.PhysIndex) + " -NextHop " + psQuote(st.PhysNextHop) + " -PolicyStore ActiveStore -Confirm:$false -ErrorAction SilentlyContinue | Out-Null\n")
		}
	}
	if tryDeleteAdapter && st.Iface != "" {
		script.WriteString("Get-NetAdapter -Name " + psQuote(st.Iface) + " -ErrorAction SilentlyContinue | Remove-NetAdapter -Confirm:$false -ErrorAction SilentlyContinue\n")
	}
	script.WriteString("Clear-DnsClientCache -ErrorAction SilentlyContinue\n")
	out, err := w.runPS(script.String())
	w.active = false
	if err == nil {
		if rmErr := os.Remove(w.statePath); rmErr != nil && !os.IsNotExist(rmErr) {
			w.logf("windows route: remove state: %v", rmErr)
		}
	} else {
		w.logf("windows route cleanup: %v %s", err, out)
	}
	return err
}

// cleanupStaleRoutes is called before a new engine starts. It removes routes left
// by an ungraceful termination and, if necessary, a stale Wintun adapter.
func cleanupStaleRoutes(statePath string, logf func(string, ...any)) {
	w := newWinNet(statePath, logf)
	w.iface = "z2ktun0"
	w.mu.Lock()
	defer w.mu.Unlock()
	_ = w.cleanupLocked(true)
}

func boolPS(v bool) string {
	if v {
		return "$true"
	}
	return "$false"
}

// Run implements tundev.Runner. Only the small subset of ip(8) used by the
// engine is understood; iptables/nft calls are intentionally no-ops because
// routing all host traffic into the Wintun adapter does not need NAT.
func (w *winNet) Run(name string, args ...string) (string, error) {
	w.mu.Lock()
	defer w.mu.Unlock()
	if name == "iptables" || name == "ip6tables" {
		return "", nil
	}
	if name != "ip" {
		return "", fmt.Errorf("windows route: unsupported tool %s", name)
	}
	if len(args) > 0 && args[0] == "-6" {
		return "", errors.New("IPv6 is not configured by the Windows preview")
	}
	if len(args) >= 4 && args[0] == "link" && args[1] == "show" && args[2] == "dev" {
		if w.iface != "" && strings.EqualFold(args[3], w.iface) {
			return w.iface, nil
		}
		return "", errors.New("device not found")
	}
	if len(args) >= 5 && args[0] == "addr" && args[1] == "add" && args[3] == "dev" {
		if !strings.EqualFold(args[4], w.iface) {
			return "", fmt.Errorf("device not found: %s", args[4])
		}
		w.addr = strings.TrimSuffix(args[2], "/32")
		return "", nil
	}
	if len(args) >= 5 && args[0] == "link" && args[1] == "set" && args[2] == "dev" {
		if !strings.EqualFold(args[3], w.iface) {
			return "", fmt.Errorf("device not found: %s", args[3])
		}
		for i := 4; i < len(args); i++ {
			if args[i] == "mtu" && i+1 < len(args) {
				w.mtu = args[i+1]
			}
			if args[i] == "up" {
				if err := w.setupLocked(); err != nil {
					return "", err
				}
				return "", nil
			}
			if args[i] == "down" {
				if err := w.cleanupLocked(false); err != nil {
					return "", err
				}
				return "", nil
			}
		}
		return "", nil
	}
	return "", fmt.Errorf("windows route: unsupported ip arguments: %v", args)
}
