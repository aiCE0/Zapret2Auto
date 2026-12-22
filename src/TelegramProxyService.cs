using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Zapret2Auto
{
    /// <summary>
    /// Controls the bundled MTProto-over-WebSocket Telegram proxy (Flowseal/tg-ws-proxy,
    /// MIT). The proxy runs in portable mode from %LOCALAPPDATA%\Zapret2Auto\tgws and listens
    /// only on 127.0.0.1. The user connects Telegram Desktop with one tg://proxy link.
    /// </summary>
    internal sealed class TelegramProxyService : IDisposable
    {
        private readonly string _bundleExe;
        private readonly string _runtimeDir;
        private readonly string _runtimeExe;
        private readonly string _dataDir;
        private readonly string _configFile;
        private Process _launcher;
        private int _port = 1443;
        private string _secret = "";
        private bool _running;

        public string LastError { get; private set; }
        public bool IsRunning { get { return _running; } }
        public int Port { get { return _port; } }
        public string Secret { get { return _secret; } }
        public string ProxyLink
        {
            get { return "tg://proxy?server=127.0.0.1&port=" + _port + "&secret=dd" + _secret; }
        }
        public string RuntimeDirectory { get { return _runtimeDir; } }
        public string LogFile { get { return Path.Combine(_dataDir, "proxy.log"); } }

        public TelegramProxyService()
        {
            // The normal PyInstaller build targets Windows 10+. On Windows 7/8 use the
            // official Windows 7-compatible asset; it is copied under the usual runtime name.
            string sourceName = WindowsCompat.OsVersion.Major >= 10 ? "TgWsProxy.exe" : "TgWsProxy_win7.exe";
            _bundleExe = Path.Combine(AppPaths.BaseDirectory, "tunnels", "tgws", sourceName);
            _runtimeDir = Path.Combine(AppPaths.DataDirectory, "tgws");
            _runtimeExe = Path.Combine(_runtimeDir, "TgWsProxy.exe");
            _dataDir = Path.Combine(_runtimeDir, "TgWsProxy_data");
            _configFile = Path.Combine(_dataDir, "config.json");
        }

        private static string Quote(string s)
        {
            return "\"" + (s ?? "").Replace("\"", "") + "\"";
        }

        private static bool IsValidSecret(string s)
        {
            if (String.IsNullOrEmpty(s) || s.Length != 32) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return true;
        }

        private static string NewSecret()
        {
            byte[] b = new byte[16];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(b);
            StringBuilder sb = new StringBuilder(32);
            for (int i = 0; i < b.Length; i++) sb.Append(b[i].ToString("x2"));
            return sb.ToString();
        }

        private static bool PortIsListening(int port)
        {
            try
            {
                using (TcpClient c = new TcpClient())
                {
                    IAsyncResult ar = c.BeginConnect(IPAddress.Loopback, port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(250)) return false;
                    c.EndConnect(ar);
                    return true;
                }
            }
            catch { return false; }
        }

        private static bool PortIsFree(int port)
        {
            TcpListener l = null;
            try
            {
                l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                return true;
            }
            catch { return false; }
            finally { try { if (l != null) l.Stop(); } catch { } }
        }

        private void PreparePortableConfig(out string error)
        {
            error = null;
            if (!Directory.Exists(_dataDir)) Directory.CreateDirectory(_dataDir);

            Dictionary<string, object> cfg = new Dictionary<string, object>();
            // Defaults used by tg-ws-proxy 1.12 (the tray app fills missing keys itself,
            // but writing them explicitly keeps the first start deterministic).
            cfg["host"] = "127.0.0.1";
            cfg["port"] = 1443;
            cfg["verbose"] = false;
            cfg["buf_kb"] = 256;
            cfg["pool_size"] = 4;
            cfg["log_max_mb"] = 5;
            cfg["check_updates"] = false;
            cfg["cfproxy"] = true;
            cfg["h2"] = true;
            cfg["cfproxy_user_domain_enabled"] = false;
            cfg["cfproxy_user_domain"] = new object[0];
            cfg["cfproxy_worker_enabled"] = false;
            cfg["cfproxy_worker_domain"] = new object[0];
            cfg["force_test_dc"] = false;
            cfg["no_secure"] = false;
            cfg["appearance"] = "dark";
            cfg["language"] = "ru";
            cfg["autostart"] = false;
            cfg["dc_ip"] = new string[] { "2:149.154.167.220", "4:149.154.167.220" };

            JavaScriptSerializer ser = new JavaScriptSerializer();
            if (File.Exists(_configFile))
            {
                try
                {
                    Dictionary<string, object> loaded = ser.DeserializeObject(File.ReadAllText(_configFile, Encoding.UTF8)) as Dictionary<string, object>;
                    if (loaded != null)
                    {
                        foreach (KeyValuePair<string, object> kv in loaded) cfg[kv.Key] = kv.Value;
                    }
                }
                catch { }
            }

            string secret = cfg.ContainsKey("secret") && cfg["secret"] != null ? Convert.ToString(cfg["secret"]) : "";
            if (!IsValidSecret(secret)) secret = NewSecret();
            secret = secret.ToLowerInvariant();
            int wantedPort = 1443;
            object oldPort;
            if (cfg.TryGetValue("port", out oldPort))
            {
                try { int p = Convert.ToInt32(oldPort); if (p >= 1024 && p <= 65535) wantedPort = p; } catch { }
            }
            int port = wantedPort;
            if (PortIsListening(port) || !PortIsFree(port))
            {
                // The previously chosen port is occupied (probably by another program).
                // Prefer a known-free loopback port over failing silently.
                port = 0;
                for (int p = 1444; p <= 1460; p++)
                {
                    if (!PortIsListening(p) && PortIsFree(p)) { port = p; break; }
                }
                if (port == 0)
                {
                    error = "Нет свободного локального порта 1443–1460 для Telegram-прокси.";
                    return;
                }
            }

            cfg["host"] = "127.0.0.1";
            cfg["port"] = port;
            cfg["secret"] = secret;
            cfg["check_updates"] = false;
            cfg["autostart"] = false;
            cfg["language"] = "ru";
            _port = port;
            _secret = secret;

            // UTF-8 without BOM: Python's json.load in tg-ws-proxy opens config.json as utf-8.
            string json = ser.Serialize(cfg);
            File.WriteAllText(_configFile, json, new UTF8Encoding(false));
            TouchMarker(Path.Combine(_dataDir, ".first_run_done_mtproto"));
            TouchMarker(Path.Combine(_dataDir, ".ipv6_warned"));
        }

        private static void TouchMarker(string path)
        {
            try { if (!File.Exists(path)) File.WriteAllText(path, "", Encoding.ASCII); } catch { }
        }

        private void KillOwnedProcesses()
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("TgWsProxy"))
                {
                    try
                    {
                        string path = p.MainModule.FileName;
                        if (String.Equals(Path.GetFullPath(path), Path.GetFullPath(_runtimeExe), StringComparison.OrdinalIgnoreCase))
                        {
                            p.Kill();
                            try { p.WaitForExit(2000); } catch { }
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            if (_launcher != null)
            {
                try { _launcher.Dispose(); } catch { }
                _launcher = null;
            }
        }

        private static bool AnyOwnedProcess(string exePath)
        {
            try
            {
                string full = Path.GetFullPath(exePath);
                foreach (Process p in Process.GetProcessesByName("TgWsProxy"))
                {
                    try
                    {
                        if (String.Equals(Path.GetFullPath(p.MainModule.FileName), full, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            return false;
        }

        /// <summary>Starts the bundled proxy. Safe to call when it is already running.</summary>
        public bool Start(out string error)
        {
            error = null;
            LastError = null;
            _running = false;
            if (!File.Exists(_bundleExe))
            {
                error = "Не найден компонент Telegram-прокси: " + _bundleExe + ". Распакуйте архив программы полностью.";
                LastError = error;
                return false;
            }
            try
            {
                if (!Directory.Exists(_runtimeDir)) Directory.CreateDirectory(_runtimeDir);
                bool copy = !File.Exists(_runtimeExe) || new FileInfo(_runtimeExe).Length != new FileInfo(_bundleExe).Length;
                if (!copy && File.Exists(_bundleExe) && File.GetLastWriteTimeUtc(_runtimeExe) != File.GetLastWriteTimeUtc(_bundleExe)) copy = true;
                if (copy)
                {
                    KillOwnedProcesses();
                    File.Copy(_bundleExe, _runtimeExe, true);
                }
            }
            catch (Exception ex)
            {
                error = "Не удалось подготовить Telegram-прокси: " + ex.Message;
                LastError = error;
                return false;
            }

            PreparePortableConfig(out error);
            if (error != null)
            {
                LastError = error;
                return false;
            }

            if (AnyOwnedProcess(_runtimeExe) && PortIsListening(_port))
            {
                _running = true;
                return true;
            }

            // Another copy of the tray application (or another program) already owns the port.
            if (PortIsListening(_port))
            {
                error = "Локальный порт " + _port + " уже занят другим процессом. Telegram-прокси не запущен.";
                LastError = error;
                return false;
            }

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = _runtimeExe;
                psi.Arguments = "--portable";
                psi.WorkingDirectory = _runtimeDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process p = new Process();
                p.StartInfo = psi;
                p.OutputDataReceived += delegate { };
                p.ErrorDataReceived += delegate { };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                _launcher = p;
            }
            catch (Exception ex)
            {
                error = "Не удалось запустить Telegram-прокси: " + ex.Message;
                LastError = error;
                return false;
            }

            DateTime deadline = DateTime.UtcNow.AddSeconds(18);
            bool listening = false;
            while (DateTime.UtcNow < deadline)
            {
                if (PortIsListening(_port))
                {
                    listening = true;
                    break;
                }
                bool exited = false;
                try { exited = _launcher.HasExited; } catch { }
                if (exited && !AnyOwnedProcess(_runtimeExe)) break;
                System.Threading.Thread.Sleep(250);
            }
            if (!listening)
            {
                string tail = "";
                try
                {
                    if (File.Exists(LogFile))
                    {
                        string[] lines = File.ReadAllLines(LogFile, Encoding.UTF8);
                        int start = Math.Max(0, lines.Length - 3);
                        for (int i = start; i < lines.Length; i++) tail += lines[i] + " ";
                    }
                }
                catch { }
                KillOwnedProcesses();
                error = "Telegram-прокси не открыл порт " + _port + "." + (String.IsNullOrWhiteSpace(tail) ? "" : " " + tail.Trim());
                LastError = error;
                return false;
            }
            _running = true;
            return true;
        }

        public void Stop()
        {
            _running = false;
            KillOwnedProcesses();
        }

        /// <summary>Opens Telegram Desktop with the local proxy link; on failure copies the link.</summary>
        public bool OpenTelegramLink(out string message)
        {
            message = null;
            if (!_running || String.IsNullOrEmpty(_secret))
            {
                message = "Сначала включите Telegram-прокси.";
                return false;
            }
            string link = ProxyLink;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(link);
                psi.UseShellExecute = true;
                Process.Start(psi);
                message = "Открываю Telegram. Подтвердите подключение прокси.";
                return true;
            }
            catch (Exception ex)
            {
                try { Clipboard.SetText(link); } catch { }
                message = "Не удалось открыть Telegram (" + ex.Message + "). Ссылка скопирована в буфер обмена.";
                return false;
            }
        }

        public void Dispose()
        {
            Stop();
        }
    }
}
