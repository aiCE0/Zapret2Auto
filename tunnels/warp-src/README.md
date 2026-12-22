z2k-warpd for Windows — provenance and local changes
=====================================================

Source: https://github.com/necronicle/z2k (branch z2k-enhanced, fetched 2026-12-22)
        z2k-warpd and its vendored golang.zx2c4.com/wireguard copy.
License: MIT, see ../warp/LICENSE.z2k.txt and ../warp/LICENSE.wireguard.txt.

Zapret2 Auto note: the modified z2k-derived files in this folder keep z2k's
MIT license. The original Zapret2 Auto controller in src/ and its build/docs
are licensed under PolyForm Noncommercial License 1.0.0 (see ../../LICENSE).

The z2k WARP engine is built from z2k-warpd source as a Windows amd64 exe. The
upstream code supplies Cloudflare registration, device keys, WireGuard UDP and
MASQUE-over-HTTP/2 transports, the transport ladder and health monitoring.

Local Windows changes:
- cmd/z2k-warpd-win/main.go: Windows command line (register/run/status/cleanup/
  version) with the upstream engine and transports, API/proxy IP pinning before
  full-tunnel setup, and a stop-file for graceful shutdown by the GUI.
- cmd/z2k-warpd-win/winroute.go: maps the small subset of ip(8) commands used by
  the engine to Windows: Wintun address/MTU/DNS setup through PowerShell,
  endpoint /32 routes and the default route through the tunnel, plus cleanup.
  iptables calls are no-ops because the PC itself is the tunnel client.
- `--split` mode (v4.0.0): keeps the physical default route, skips DNS changes,
  pins only 1.1.1.1/32 into the tunnel for the engine health probe, and lets the
  Zapret2 Auto controller add selective /32/CIDR routes (e.g. blocked hosts and
  Telegram ranges) through the Wintun adapter. Full-tunnel remains the default.
- internal/engine/lock.go: LockFileEx instead of flock (see lock_windows.go;
  original is in lock_linux.go.original).

Known limits of this Windows port:
- IPv4 only: the Windows runner deliberately declines ip -6, so z2k IPv6
  tunnel traffic is not enabled.
- Only the full-tunnel routing mode is implemented. z2k game/IP lists, WARP+
  license UI, edge scanning and the Linux domain/nftables integration are not
  part of this Windows build.
- Requires wintun.dll 0.14.1 from WireGuard LLC (official signed 64-bit DLL).
- Registration and MASQUE key switching call api.cloudflareclient.com. If that
  API is blocked by the local network, configure a system HTTP proxy or use a
  one-time VPN/other network to register; the saved device.json is then reused.

Build command used (portable Go 1.27.5):
  GOOS=windows GOARCH=amd64 go build -trimpath -ldflags "-s -w -X main.version=1.0.9-win2" -o ../../warp/z2k-warpd.exe ./cmd/z2k-warpd-win
