using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace Zapret2Auto
{
    /// <summary>
    /// Adds selective routes through the split WARP Wintun adapter. A destination is a /32 IPv4
    /// address or an IPv4 CIDR (Telegram ranges). The same destinations are written to the
    /// winws2 ipset-exclude and hostlist-exclude files so DPI rules do not touch WARP-routed
    /// traffic after the engine is restarted.
    /// </summary>
    internal sealed class AutoWarpSplitRouter
    {
        public const string InterfaceName = "z2ktun0";
        private readonly HashSet<string> _routes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _domains = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _log = new List<string>();
        public int InstalledCount { get { return _installed.Count; } }
        public int DomainCount { get { return _domains.Count; } }
        public int PendingCount { get { return _routes.Count - _installed.Count; } }

        public void ResetForAutoStart()
        {
            _routes.Clear();
            _installed.Clear();
            _domains.Clear();
            _log.Clear();
            AutoModeFiles.EnsureRuntimeFiles();
            AutoModeFiles.WriteLines(AutoModeFiles.WarpExcludeIps, new string[0]);
            AutoModeFiles.WriteLines(AutoModeFiles.WarpExcludeDomains, new string[0]);
        }

        private static int FindTunIndex(out string error)
        {
            error = null;
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (!String.Equals(ni.Name, InterfaceName, StringComparison.OrdinalIgnoreCase)) continue;
                    IPv4InterfaceProperties p = ni.GetIPProperties().GetIPv4Properties();
                    if (p != null && p.Index > 0) return p.Index;
                }
            }
            catch (Exception ex) { error = ex.Message; return 0; }
            error = "Не найден Wintun-адаптер " + InterfaceName + ".";
            return 0;
        }

        private static string NormalizeCidr(string value, out string destination, out string mask)
        {
            destination = ""; mask = "";
            string s = (value ?? "").Trim();
            if (s.Length == 0) return null;
            int slash = s.IndexOf('/');
            string ipPart = slash >= 0 ? s.Substring(0, slash) : s;
            IPAddress ip;
            if (!IPAddress.TryParse(ipPart, out ip)) return null;
            if (ip.AddressFamily != AddressFamily.InterNetwork) return null;
            byte[] b = ip.GetAddressBytes();
            int prefix = 32;
            if (slash >= 0)
            {
                if (!Int32.TryParse(s.Substring(slash + 1), out prefix) || prefix < 0 || prefix > 32) return null;
            }
            destination = ip.ToString();
            uint maskVal = prefix == 0 ? 0u : (0xFFFFFFFFu << (32 - prefix));
            mask = new IPAddress(new byte[]
            {
                (byte)(maskVal >> 24), (byte)(maskVal >> 16), (byte)(maskVal >> 8), (byte)maskVal
            }).ToString();
            uint addrVal = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
            uint netVal = addrVal & maskVal;
            destination = new IPAddress(new byte[]
            {
                (byte)(netVal >> 24), (byte)(netVal >> 16), (byte)(netVal >> 8), (byte)netVal
            }).ToString();
            return slash >= 0 ? destination + "/" + prefix.ToString() : destination;
        }

        /// <summary>Queue an IPv4 host or CIDR. Returns true if a new destination was added.</summary>
        public bool AddDestination(string cidrOrIp)
        {
            string dest, mask;
            string normalized = NormalizeCidr(cidrOrIp, out dest, out mask);
            if (normalized == null) return false;
            return _routes.Add(normalized);
        }

        /// <summary>
        /// Resolve a hostname and queue all of its IPv4 addresses. Returns the number of newly
        /// added routes; the domain is added to the exclusion hostlist even if resolution fails
        /// so subsequent retries don't apply DPI to it.
        /// </summary>
        public int AddDomain(string hostname)
        {
            string host = (hostname ?? "").Trim().TrimEnd('.').ToLowerInvariant();
            if (host.Length == 0 || host.IndexOf(' ') >= 0 || host.IndexOf('/') >= 0) return 0;
            bool domainIsNew = _domains.Add(host);
            int added = 0;
            try
            {
                IPAddress[] addresses = Dns.GetHostAddresses(host);
                for (int i = 0; i < addresses.Length; i++)
                {
                    if (addresses[i].AddressFamily != AddressFamily.InterNetwork) continue;
                    if (AddDestination(addresses[i].ToString())) added++;
                }
                if (added > 0) Log("WARP по hostname: " + host + " → " + added + " IPv4-маршрут(ов).");
                else if (domainIsNew) Log("WARP по hostname: " + host + " — новые IPv4-адреса не найдены.");
            }
            catch (Exception ex)
            {
                if (domainIsNew) Log("Не удалось разрешить " + host + " для WARP: " + ex.Message);
            }
            return added;
        }

        private void Log(string message)
        {
            _log.Add(message);
            if (_log.Count > 100) _log.RemoveAt(0);
        }

        private static string RunRoute(string arguments)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Path.Combine(Environment.SystemDirectory, "route.exe");
                psi.Arguments = arguments;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.Start();
                    string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(6000))
                    {
                        try { p.Kill(); } catch { }
                        return "route.exe timeout";
                    }
                    if (p.ExitCode != 0) return output.Trim() + " (код " + p.ExitCode + ")";
                    return "";
                }
            }
            catch (Exception ex) { return ex.Message; }
        }

        /// <summary>Install all queued routes through z2ktun0 and update the exclusion files.</summary>
        public bool Apply(out string error)
        {
            error = null;
            int idx = FindTunIndex(out error);
            if (idx == 0) return false;
            List<string> pending = new List<string>();
            foreach (string r in _routes) if (!_installed.Contains(r)) pending.Add(r);
            pending.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < pending.Count; i++)
            {
                string dest, mask;
                string normalized = NormalizeCidr(pending[i], out dest, out mask);
                if (normalized == null) continue;
                string output = RunRoute("ADD " + dest + " MASK " + mask + " 0.0.0.0 METRIC 1 IF " + idx.ToString());
                if (output.Length == 0 || output.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    output.IndexOf("уже существует", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _installed.Add(pending[i]);
                }
                else
                {
                    error = "route.exe ADD " + pending[i] + ": " + output;
                    WriteExclusionFiles();
                    return false;
                }
            }
            WriteExclusionFiles();
            return true;
        }

        private void WriteExclusionFiles()
        {
            List<string> ips = new List<string>(_installed);
            ips.Sort(StringComparer.OrdinalIgnoreCase);
            AutoModeFiles.WriteLines(AutoModeFiles.WarpExcludeIps, ips.ToArray());
            List<string> domains = new List<string>(_domains);
            domains.Sort(StringComparer.OrdinalIgnoreCase);
            AutoModeFiles.WriteLines(AutoModeFiles.WarpExcludeDomains, domains.ToArray());
        }

        public void RemoveAllRoutes()
        {
            string ignored;
            int idx = FindTunIndex(out ignored);
            if (idx != 0)
            {
                List<string> installed = new List<string>(_installed);
                for (int i = 0; i < installed.Count; i++)
                {
                    string dest, mask;
                    if (NormalizeCidr(installed[i], out dest, out mask) == null) continue;
                    RunRoute("DELETE " + dest + " MASK " + mask + " IF " + idx.ToString());
                }
            }
            _installed.Clear();
            AutoModeFiles.WriteLines(AutoModeFiles.WarpExcludeIps, new string[0]);
            AutoModeFiles.WriteLines(AutoModeFiles.WarpExcludeDomains, new string[0]);
        }

        public string LastLog
        {
            get { return _log.Count == 0 ? "" : _log[_log.Count - 1]; }
        }
    }
}
