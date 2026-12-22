using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Zapret2Auto
{
    internal sealed class WarpStatusSnapshot
    {
        public bool Ready;
        public string Transport = "";
        public string Endpoint = "";
        public string Interface = "";
        public string Address = "";
        public string LastError = "";
        public int HandshakeAge = -1;
        public long Rx;
        public long Tx;

        public string TransportLabel
        {
            get
            {
                if (String.Equals(Transport, "wg", StringComparison.OrdinalIgnoreCase)) return "WireGuard UDP";
                if (String.Equals(Transport, "h2", StringComparison.OrdinalIgnoreCase)) return "MASQUE TCP";
                return String.IsNullOrEmpty(Transport) ? "автовыбор" : Transport;
            }
        }
    }

    /// <summary>
    /// Hosts the Windows port of the z2k-warpd engine. It uses the z2k Cloudflare
    /// registration (device.json) and the original transport ladder: WireGuard over UDP
    /// first, MASQUE over HTTP/2 on TCP 443 as the fallback. While enabled, a Wintun
    /// adapter with a low-metric default route carries all IPv4 traffic of this PC.
    /// </summary>
    internal sealed class WarpService : IDisposable
    {
        private readonly string _bundleDir;
        private readonly string _runtimeDir;
        private readonly string _exePath;
        private readonly string _devicePath;
        private readonly string _statusPath;
        private readonly string _logPath;
        private readonly string _stopPath;
        private readonly string _statePath;
        private readonly string _endpointsPath;
        private Process _process;

        public WarpService()
        {
            _bundleDir = Path.Combine(AppPaths.BaseDirectory, "tunnels", "warp");
            _runtimeDir = Path.Combine(AppPaths.DataDirectory, "warp");
            _exePath = Path.Combine(_bundleDir, "z2k-warpd.exe");
            _devicePath = Path.Combine(_runtimeDir, "device.json");
            _statusPath = Path.Combine(_runtimeDir, "status.json");
            _logPath = Path.Combine(_runtimeDir, "warpd.log");
            _stopPath = Path.Combine(_runtimeDir, "stop.flag");
            _statePath = Path.Combine(_runtimeDir, "windows-routes.json");
            _endpointsPath = Path.Combine(_bundleDir, "warp-endpoints.txt");
        }

        public string LastError { get; private set; }
        public string LogPath { get { return _logPath; } }
        public string DevicePath { get { return _devicePath; } }
        public bool IsRunning { get { return _process != null && !_process.HasExited; } }
        public bool IsSplitMode { get; private set; }
        public bool IsRegistered { get { return File.Exists(_devicePath); } }
        public bool ExitCodeAvailable { get; private set; }
        public int LastExitCode { get; private set; }

        public string ProxyUrl
        {
            get
            {
                // Optional explicit override for testing/advanced users. Do not log
                // this value: a proxy URL may contain credentials.
                string[] names = new string[] { "ZAPRET2AUTO_WARP_PROXY", "NETFETCH_PROXY", "HTTPS_PROXY", "https_proxy" };
                for (int i = 0; i < names.Length; i++)
                {
                    string v = Environment.GetEnvironmentVariable(names[i]);
                    if (!String.IsNullOrWhiteSpace(v)) return v.Trim();
                }
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Internet Settings"))
                    {
                        if (k != null)
                        {
                            object enabled = k.GetValue("ProxyEnable");
                            object server = k.GetValue("ProxyServer");
                            if (enabled != null && Convert.ToInt32(enabled) != 0 && server != null)
                            {
                                string s = Convert.ToString(server);
                                if (!String.IsNullOrWhiteSpace(s))
                                {
                                    // "host:port" or "http=host:port;https=host:port".
                                    string pick = s;
                                    if (s.IndexOf('=') >= 0)
                                    {
                                        pick = null;
                                        string[] parts = s.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                                        for (int j = 0; j < parts.Length; j++)
                                        {
                                            int eq = parts[j].IndexOf('=');
                                            if (eq <= 0) continue;
                                            string scheme = parts[j].Substring(0, eq).Trim();
                                            if (String.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase)) pick = parts[j].Substring(eq + 1).Trim();
                                            if (pick == null && String.Equals(scheme, "http", StringComparison.OrdinalIgnoreCase)) pick = parts[j].Substring(eq + 1).Trim();
                                        }
                                    }
                                    if (!String.IsNullOrEmpty(pick) && pick.IndexOf("://", StringComparison.Ordinal) < 0) pick = "http://" + pick;
                                    return String.IsNullOrEmpty(pick) ? null : pick;
                                }
                            }
                        }
                    }
                }
                catch { }
                return null;
            }
        }

        private static string Quote(string s)
        {
            return "\"" + (s ?? "").Replace("\"", "") + "\"";
        }

        private string ProxyArgs()
        {
            string p = ProxyUrl;
            return String.IsNullOrEmpty(p) ? "" : " --proxy " + Quote(p);
        }

        private static void EnsureDirectory(string dir)
        {
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }

        private static string FirstNonEmpty(params string[] values)
        {
            for (int i = 0; i < values.Length; i++)
                if (!String.IsNullOrWhiteSpace(values[i])) return values[i].Trim();
            return "";
        }

        private string ReadLogTail(int lines)
        {
            try
            {
                if (!File.Exists(_logPath)) return "";
                string[] all = File.ReadAllLines(_logPath, Encoding.UTF8);
                int start = Math.Max(0, all.Length - lines);
                StringBuilder sb = new StringBuilder();
                for (int i = start; i < all.Length; i++) sb.AppendLine(all[i]);
                return sb.ToString().Trim();
            }
            catch { return ""; }
        }

        private static string ExecuteCapture(string exe, string args, int timeoutMs, out int exitCode, out bool timedOut)
        {
            exitCode = -1;
            timedOut = false;
            StringBuilder output = new StringBuilder();
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exe;
                psi.Arguments = args;
                psi.WorkingDirectory = Path.GetDirectoryName(exe);
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                    p.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e) { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    if (!p.WaitForExit(timeoutMs))
                    {
                        timedOut = true;
                        try { p.Kill(); } catch { }
                        try { p.WaitForExit(3000); } catch { }
                        return "Операция не завершилась за " + (timeoutMs / 1000) + " с.";
                    }
                    // Ensure async readers finish.
                    try { p.WaitForExit(); } catch { }
                    exitCode = p.ExitCode;
                    lock (output) return output.ToString().Trim();
                }
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        public void EnsureRuntimeDirectory()
        {
            EnsureDirectory(_runtimeDir);
        }

        /// <summary>
        /// Calls the z2k registration/refresh command. A new device is required to succeed;
        /// if a device already exists, a failed online refresh falls back to the saved key.
        /// </summary>
        public bool EnsureRegistered(out string message)
        {
            LastError = null;
            message = "";
            EnsureRuntimeDirectory();
            if (!File.Exists(_exePath))
            {
                message = "Не найден движок WARP: " + _exePath + ". Распакуйте архив программы полностью.";
                LastError = message;
                return false;
            }
            bool hadDevice = File.Exists(_devicePath);
            int code; bool timedOut;
            string output = ExecuteCapture(_exePath, "register --device " + Quote(_devicePath) + ProxyArgs(), 75000, out code, out timedOut);
            if (code == 0 && File.Exists(_devicePath))
            {
                message = hadDevice ? "Ключ устройства WARP проверен у Cloudflare." : "Устройство WARP зарегистрировано в Cloudflare.";
                return true;
            }
            string why = FirstNonEmpty(output, "код " + code);
            if (hadDevice)
            {
                message = "Не удалось обновить регистрацию WARP (" + why + "). Использую сохранённый ключ устройства.";
                return true;
            }
            LastError = "Не удалось зарегистрировать устройство WARP: " + why;
            message = LastError;
            return false;
        }

        public bool StartEngine(Action<string> log, bool splitMode, out string error)
        {
            error = null;
            EnsureRuntimeDirectory();
            if (!File.Exists(_exePath))
            {
                error = "Не найден движок WARP: " + _exePath + ".";
                return false;
            }
            if (!File.Exists(Path.Combine(_bundleDir, "wintun.dll")))
            {
                error = "Не найден wintun.dll рядом с движком WARP.";
                return false;
            }
            if (!File.Exists(_devicePath))
            {
                error = "Устройство WARP ещё не зарегистрировано.";
                return false;
            }
            KillStaleOwnedEngine();
            try { if (File.Exists(_statusPath)) File.Delete(_statusPath); } catch { }
            try { if (File.Exists(_stopPath)) File.Delete(_stopPath); } catch { }

            ProcessStartInfo psi = new ProcessStartInfo();
            psi.FileName = _exePath;
            psi.WorkingDirectory = _bundleDir;
            psi.Arguments = "run --device " + Quote(_devicePath) + " --status " + Quote(_statusPath) + " --log " + Quote(_logPath) +
                " --stop-file " + Quote(_stopPath) + " --endpoints " + Quote(_endpointsPath) + " --transport auto" + ProxyArgs();
            if (splitMode) psi.Arguments += " --split";
            IsSplitMode = splitMode;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.WindowStyle = ProcessWindowStyle.Hidden;
            Process p = new Process();
            p.StartInfo = psi;
            p.OutputDataReceived += delegate { };
            p.ErrorDataReceived += delegate { };
            try
            {
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                _process = p;
                ExitCodeAvailable = false;
                if (log != null) log("Запущен движок WARP (z2k-warpd " + FileVersion(p) + ", " + (splitMode ? "выборочная маршрутизация" : "полный туннель") + ").");
                return true;
            }
            catch (Exception ex)
            {
                try { p.Dispose(); } catch { }
                error = "Не удалось запустить движок WARP: " + ex.Message;
                return false;
            }
        }

        private string FileVersion(Process p)
        {
            try { return p.MainModule.FileVersionInfo.FileVersion; } catch { return "?"; }
        }

        public WarpStatusSnapshot ReadStatus()
        {
            try
            {
                if (!File.Exists(_statusPath)) return null;
                string json = File.ReadAllText(_statusPath, Encoding.UTF8);
                if (String.IsNullOrWhiteSpace(json)) return null;
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> d = ser.DeserializeObject(json) as Dictionary<string, object>;
                if (d == null) return null;
                WarpStatusSnapshot s = new WarpStatusSnapshot();
                s.Ready = ToBool(d, "ready");
                s.Transport = ToStr(d, "transport");
                s.Endpoint = ToStr(d, "endpoint");
                s.Interface = ToStr(d, "iface");
                s.Address = ToStr(d, "addr");
                s.LastError = ToStr(d, "last_error");
                s.HandshakeAge = ToInt(d, "handshake_age");
                s.Rx = ToLong(d, "rx");
                s.Tx = ToLong(d, "tx");
                return s;
            }
            catch { return null; }
        }

        private static string ToStr(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? Convert.ToString(v) : "";
        }
        private static bool ToBool(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return false;
            try { return Convert.ToBoolean(v); } catch { return false; }
        }
        private static int ToInt(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt32(v); } catch { return 0; }
        }
        private static long ToLong(Dictionary<string, object> d, string key)
        {
            object v;
            if (!d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt64(v); } catch { return 0; }
        }

        public bool ProcessExited
        {
            get
            {
                if (_process == null) return true;
                try { return _process.HasExited; } catch { return true; }
            }
        }

        public int ExitCode
        {
            get
            {
                try { if (_process != null && _process.HasExited) { ExitCodeAvailable = true; return _process.ExitCode; } } catch { }
                return -1;
            }
        }

        public string DiagnosticTail
        {
            get { return ReadLogTail(12); }
        }

        private void KillOwnedProcessByName()
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("z2k-warpd"))
                {
                    try
                    {
                        string path = p.MainModule.FileName;
                        if (String.Equals(Path.GetFullPath(path), Path.GetFullPath(_exePath), StringComparison.OrdinalIgnoreCase))
                        {
                            p.Kill();
                            p.WaitForExit(2000);
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }

        private void KillStaleOwnedEngine()
        {
            if (_process != null && !_process.HasExited)
            {
                try { _process.Kill(); _process.WaitForExit(3000); } catch { }
            }
            KillOwnedProcessByName();
        }

        private void RunCleanupCommand()
        {
            if (!File.Exists(_exePath) || !File.Exists(_statePath)) return;
            int code; bool timedOut;
            ExecuteCapture(_exePath, "cleanup --state " + Quote(_statePath), 25000, out code, out timedOut);
        }

        public void StopAndWait(int gracefulTimeoutMs)
        {
            LastError = null;
            if (_process != null && !_process.HasExited)
            {
                try { File.WriteAllText(_stopPath, "stop", Encoding.ASCII); } catch { }
                bool exited = false;
                try { exited = _process.WaitForExit(gracefulTimeoutMs); } catch { }
                if (!exited)
                {
                    try { _process.Kill(); _process.WaitForExit(4000); } catch { }
                }
            }
            try { if (_process != null) { LastExitCode = _process.HasExited ? _process.ExitCode : -1; ExitCodeAvailable = true; _process.Dispose(); } } catch { }
            _process = null;
            // Defensive cleanup for a killed engine or leftover Wintun adapter/routes.
            RunCleanupCommand();
            try { if (File.Exists(_stopPath)) File.Delete(_stopPath); } catch { }
            try { if (File.Exists(_statusPath)) File.Delete(_statusPath); } catch { }
        }

        public void Dispose()
        {
            StopAndWait(12000);
        }

        private static string FirstNonEmpty(string a, string b)
        {
            return String.IsNullOrWhiteSpace(a) ? b : a;
        }
    }
}
