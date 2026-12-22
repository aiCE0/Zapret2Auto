using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Zapret2Auto
{
    /// <summary>Owns the single winws2.exe process and validates the bundled official binaries.</summary>
    internal sealed class EngineService : IDisposable
    {
        private static readonly string[,] CoreHashes = new string[,]
        {
            { "winws2.exe", "9f03a077ddf22cc5704176bd5c2bcbf54246f83bf3f04d001301f91e2408ed2d" },
            { "cygwin1.dll", "103104a52e5293ce418944725df19e2bf81ad9269b9a120d71d39028e821499b" },
            { "WinDivert.dll", "16abd6a029e65557c6a309bea7b13bf81fff4e193567582e1cddbf6719f323e0" },
            { "WinDivert64.sys", "8da085332782708d8767bcace5327a6ec7283c17cfb85e40b03cd2323a90ddc2" },
            { "ip2net.exe", "29da015dcb9470fd8e74d2dbfa591b01b234db5175e288e241eac901cbe87b4d" },
            { "killall.exe", "a2dab793360aaf8ef69082f505bd725ab1962c6d8ef38fbc71ee6f89677d0a3e" },
            { "mdig.exe", "91f76e6b39a7bfb86add52a6b96f70a2b0312dad21767330a65890706d57f3cd" }
        };

        private readonly object _sync = new object();
        private readonly string _engineDir;
        private Process _proc;
        private JobObject _job;
        private bool _disposed;
        private bool _autoModeActive;

        /// <summary>When true, Start() builds the automatic DPI-to-WARP configuration
        /// (RKN/probe hostlists, z2k auto TTL, hostlist-auto and WARP route exclusions).</summary>
        public bool AutoModeActive
        {
            get { return _autoModeActive; }
            set { _autoModeActive = value; }
        }
        private bool _validated;
        private string _validationError;
        private int _lastExitCode = int.MinValue;
        private string _installedVersion = StrategyCatalog.EngineVersion;
        private volatile bool _sawCaptureStarted;

        public event Action<string> OutputLine;

        public EngineService()
        {
            _engineDir = AppPaths.EngineDirectory;
        }

        public bool IsRunning
        {
            get
            {
                lock (_sync)
                {
                    try { return _proc != null && !_proc.HasExited; }
                    catch { return false; }
                }
            }
        }

        public int LastExitCode
        {
            get { lock (_sync) return _lastExitCode; }
        }

        public string InstalledVersion
        {
            get { lock (_sync) return _installedVersion; }
        }

        public bool SawCaptureStarted
        {
            get { return _sawCaptureStarted; }
        }

        /// <summary>Forget cached validation so the next call re-reads engine-info.ini and re-hashes files.</summary>
        public void InvalidateValidation()
        {
            lock (_sync)
            {
                _validated = false;
                _validationError = null;
            }
        }

        public string LastExitDescription
        {
            get
            {
                int code = LastExitCode;
                if (code == int.MinValue) return "процесс не запускался";
                return "winws2 завершился, код " + code;
            }
        }

        public bool ValidateEngine(out string error)
        {
            lock (_sync)
            {
                if (_validated)
                {
                    error = _validationError;
                    return error == null;
                }
                string problem = null;
                string detectedVersion = StrategyCatalog.EngineVersion;
                try
                {
                    if (!Directory.Exists(_engineDir))
                    {
                        problem = "Не найдена папка engine рядом с программой.";
                    }
                    if (problem == null)
                    {
                        string manifestPath = Path.Combine(_engineDir, EngineManifest.FileName);
                        if (File.Exists(manifestPath))
                        {
                            string mError;
                            EngineManifest manifest = EngineManifest.Load(_engineDir, out mError);
                            if (manifest == null)
                            {
                                problem = mError;
                            }
                            else
                            {
                                string fError;
                                if (!manifest.ValidateFiles(_engineDir, out fError))
                                {
                                    problem = fError;
                                }
                                else
                                {
                                    string missing;
                                    if (!manifest.RequiredFilesPresent(_engineDir, out missing))
                                        problem = "Не найден обязательный файл engine\\" + missing.Replace('/', '\\') + ".";
                                    else
                                        detectedVersion = manifest.Version;
                                }
                            }
                        }
                        else
                        {
                            // Legacy layout: bundled zapret2 v1.0.9 without engine-info.ini.
                            for (int i = 0; i < CoreHashes.GetLength(0); i++)
                            {
                                string rel = CoreHashes[i, 0];
                                string path = Path.Combine(_engineDir, rel);
                                if (!File.Exists(path)) { problem = "Не найден файл engine\\" + rel + "."; break; }
                                string actual = EngineManifest.Sha256File(path);
                                if (!String.Equals(actual, CoreHashes[i, 1], StringComparison.OrdinalIgnoreCase))
                                {
                                    problem = "Файл engine\\" + rel + " не совпадает с официальным релизом zapret2 v" + StrategyCatalog.EngineVersion + ".";
                                    break;
                                }
                            }
                            if (problem == null)
                            {
                                for (int i = 0; i < EngineManifest.RequiredPaths.Length; i++)
                                {
                                    string rel = EngineManifest.RequiredPaths[i];
                                    string path = Path.Combine(_engineDir, rel.Replace('/', Path.DirectorySeparatorChar));
                                    if (!File.Exists(path)) { problem = "Не найден обязательный файл engine\\" + rel.Replace('/', '\\') + "."; break; }
                                }
                            }
                            detectedVersion = StrategyCatalog.EngineVersion;
                        }
                    }
                }
                catch (Exception ex)
                {
                    problem = "Не удалось проверить файлы движка: " + ex.Message;
                }
                _validationError = problem;
                _validated = true;
                if (problem == null) _installedVersion = detectedVersion;
                error = problem;
                return problem == null;
            }
        }

        public void Start(CandidateDef candidate)
        {
            if (candidate == null) throw new ArgumentNullException("candidate");
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException("EngineService");
                if (_proc != null)
                {
                    bool alive;
                    try { alive = !_proc.HasExited; } catch { alive = false; }
                    if (alive) throw new InvalidOperationException("Движок уже запущен.");
                    try { _proc.Dispose(); } catch { }
                    _proc = null;
                }
                string err;
                if (!ValidateEngine(out err)) throw new InvalidOperationException(err);

                // Windows 7 has no nested jobs. Putting winws2 into our kill-on-close job
                // makes winws2's own sandbox Job Object fail ("Cannot init Windows sandbox").
                if (_job == null && WindowsCompat.SupportsNestedJobs) _job = new JobObject();

                string[] lines = _autoModeActive ? StrategyCatalog.BuildAutoConfig(candidate) : StrategyCatalog.BuildConfig(candidate);
                try
                {
                    File.WriteAllLines(AppPaths.ActiveConfig, lines, new UTF8Encoding(false));
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("Не удалось записать конфигурацию рядом с движком: " + ex.Message, ex);
                }
                try
                {
                    Directory.CreateDirectory(AppPaths.LogsDirectory);
                    File.Copy(AppPaths.ActiveConfig, Path.Combine(AppPaths.LogsDirectory, "strategy-" + candidate.Id + ".cfg"), true);
                }
                catch
                {
                    // The diagnostic copy in LocalAppData is optional.
                }

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Path.Combine(_engineDir, "winws2.exe");
                psi.Arguments = "@auto-active.cfg";
                psi.WorkingDirectory = _engineDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.StandardOutputEncoding = new UTF8Encoding(false);
                psi.StandardErrorEncoding = new UTF8Encoding(false);
                psi.WindowStyle = ProcessWindowStyle.Hidden;

                Process p = new Process();
                p.StartInfo = psi;
                p.OutputDataReceived += OnOutputData;
                p.ErrorDataReceived += OnOutputData;
                try
                {
                    if (!p.Start()) throw new InvalidOperationException("Process.Start вернул false.");
                }
                catch (Exception ex)
                {
                    try { p.Dispose(); } catch { }
                    throw new InvalidOperationException("Не удалось запустить winws2.exe: " + ex.Message, ex);
                }
                _proc = p;
                _lastExitCode = int.MinValue;
                _sawCaptureStarted = false;
                if (_job != null) _job.Assign(p);
                try
                {
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                }
                catch
                {
                    // Process is already running; output is diagnostic only.
                }
            }
        }

        private void OnOutputData(object sender, DataReceivedEventArgs e)
        {
            if (e == null || String.IsNullOrEmpty(e.Data)) return;
            if (e.Data.IndexOf("capture is started", StringComparison.OrdinalIgnoreCase) >= 0) _sawCaptureStarted = true;
            Action<string> handler = OutputLine;
            if (handler != null)
            {
                try { handler(e.Data); } catch { }
            }
        }

        public void Stop()
        {
            lock (_sync)
            {
                StopLocked();
            }
        }

        private void StopLocked()
        {
            Process p = _proc;
            if (p == null) return;
            _proc = null;
            try
            {
                if (!p.HasExited) p.Kill();
            }
            catch { }
            try
            {
                if (!p.WaitForExit(3000))
                {
                    try { p.Kill(); p.WaitForExit(1500); } catch { }
                }
            }
            catch { }
            try { if (p.HasExited) _lastExitCode = p.ExitCode; } catch { }
            try { p.Dispose(); } catch { }
            // Give WinDivert a moment to release its handle before the next candidate is launched.
            Thread.Sleep(220);
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                StopLocked();
                if (_job != null)
                {
                    _job.Dispose();
                    _job = null;
                }
            }
        }

        /// <summary>Kills children with the app, even if the process exits without running cleanup.</summary>
        private sealed class JobObject : IDisposable
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                public long PerProcessUserTimeLimit;
                public long PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize;
                public UIntPtr MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass;
                public uint SchedulingClass;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct IO_COUNTERS
            {
                public ulong ReadOperationCount;
                public ulong WriteOperationCount;
                public ulong OtherOperationCount;
                public ulong ReadTransferCount;
                public ulong WriteTransferCount;
                public ulong OtherTransferCount;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
                public IO_COUNTERS IoInfo;
                public UIntPtr ProcessMemoryLimit;
                public UIntPtr JobMemoryLimit;
                public UIntPtr PeakProcessMemoryUsed;
                public UIntPtr PeakJobMemoryUsed;
            }

            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool SetInformationJobObject(IntPtr hJob, int infoClass,
                ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int length);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);
            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool CloseHandle(IntPtr hObject);

            private IntPtr _handle = IntPtr.Zero;

            public JobObject()
            {
                try
                {
                    IntPtr h = CreateJobObject(IntPtr.Zero, null);
                    if (h == IntPtr.Zero) return;
                    JOBOBJECT_EXTENDED_LIMIT_INFORMATION info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = 0x2000; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
                    if (!SetInformationJobObject(h, 9, ref info, Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION))))
                    {
                        CloseHandle(h);
                        return;
                    }
                    _handle = h;
                }
                catch
                {
                    _handle = IntPtr.Zero;
                }
            }

            public void Assign(Process p)
            {
                if (_handle == IntPtr.Zero) return;
                try { AssignProcessToJobObject(_handle, p.Handle); } catch { }
            }

            public void Dispose()
            {
                if (_handle != IntPtr.Zero)
                {
                    try { CloseHandle(_handle); } catch { }
                    _handle = IntPtr.Zero;
                }
            }
        }
    }
}
