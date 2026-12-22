using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.ServiceProcess;
using System.Text;

namespace Zapret2Auto
{
    internal enum WinDivertServiceState
    {
        NotInstalled,
        Running,
        Stopped,
        Pending,
        Unknown
    }

    internal sealed class ServiceRemoveResult
    {
        public bool Success;
        public bool ServiceExisted;
        public string Message;
    }

    /// <summary>WinDivert driver service management and the portable-app self-uninstall scheduler.</summary>
    internal static class MaintenanceService
    {
        private const string ServiceName = "WinDivert";

        public static WinDivertServiceState QueryWinDivert(out string detail)
        {
            detail = "";
            try
            {
                using (ServiceController sc = new ServiceController(ServiceName))
                {
                    ServiceControllerStatus st = sc.Status;
                    if (st == ServiceControllerStatus.Running) return WinDivertServiceState.Running;
                    if (st == ServiceControllerStatus.Stopped) return WinDivertServiceState.Stopped;
                    return WinDivertServiceState.Pending;
                }
            }
            catch (Exception ex)
            {
                if (IsNotInstalled(ex)) return WinDivertServiceState.NotInstalled;
                detail = ex.Message;
                return WinDivertServiceState.Unknown;
            }
        }

        public static ServiceRemoveResult RemoveWinDivertService()
        {
            ServiceRemoveResult result = new ServiceRemoveResult();
            try
            {
                try
                {
                    using (ServiceController probe = new ServiceController(ServiceName)) { ServiceControllerStatus ignored = probe.Status; }
                }
                catch (Exception ex)
                {
                    if (IsNotInstalled(ex))
                    {
                        result.Success = true;
                        result.ServiceExisted = false;
                        result.Message = "Служба WinDivert не установлена — удалять нечего.";
                        return result;
                    }
                    throw;
                }

                result.ServiceExisted = true;
                using (ServiceController sc = new ServiceController(ServiceName))
                {
                    try
                    {
                        ServiceControllerStatus st = sc.Status;
                        if (st != ServiceControllerStatus.Stopped)
                        {
                            if (st != ServiceControllerStatus.StopPending) sc.Stop();
                            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
                        }
                    }
                    catch (InvalidOperationException ex)
                    {
                        if (!IsNotInstalled(ex)) throw;
                    }
                    catch (System.ServiceProcess.TimeoutException)
                    {
                        throw new InvalidOperationException("Служба WinDivert не остановилась за 15 секунд. Возможно, её использует другая программа.");
                    }
                }

                int code = RunScDelete();
                if (code == 0 || code == 1060)
                {
                    result.Success = true;
                    result.Message = "Служба WinDivert остановлена и удалена. При следующем запуске обхода winws2 установит её снова.";
                    return result;
                }
                if (code == 1072)
                {
                    result.Success = true;
                    result.Message = "Служба WinDivert остановлена и помечена для удаления. Для полного удаления может понадобиться перезагрузка.";
                    return result;
                }
                result.Success = false;
                result.Message = "Не удалось удалить службу WinDivert (код " + code + "). Возможно, её использует другая программа.";
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.Message = "Не удалось удалить службу WinDivert: " + ex.Message;
                return result;
            }
        }

        private static bool IsNotInstalled(Exception ex)
        {
            Exception e = ex;
            for (int i = 0; i < 6 && e != null; i++)
            {
                Win32Exception w = e as Win32Exception;
                if (w != null && w.NativeErrorCode == 1060) return true;
                e = e.InnerException;
            }
            return false;
        }

        private static int RunScDelete()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = Path.Combine(Environment.SystemDirectory, "sc.exe");
                psi.Arguments = "delete " + ServiceName;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = new Process())
                {
                    p.StartInfo = psi;
                    p.Start();
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(15000))
                    {
                        try { p.Kill(); } catch { }
                        return -1;
                    }
                    return p.ExitCode;
                }
            }
            catch
            {
                return -1;
            }
        }

        /// <summary>
        /// Writes the exact uninstall plan and embedded helper script to %TEMP%, then launches the
        /// elevated helper. It waits for this process to exit and removes only the listed files,
        /// empty folders, the optional LocalAppData directory and the WinDivert service.
        /// </summary>
        public static bool TryScheduleUninstall(bool removeData, out string error)
        {
            error = null;
            string listPath = null;
            string scriptPath = null;
            try
            {
                string appDir = Path.GetFullPath(AppPaths.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                string root = Path.GetPathRoot(appDir);
                if (String.IsNullOrEmpty(root) || appDir.Length <= root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Length + 1)
                {
                    error = "Нельзя автоматически удалить корневую папку диска.";
                    return false;
                }
                string protectedReason = FindProtectedDirectory(appDir);
                if (protectedReason != null)
                {
                    error = "Автоматическое удаление этой папки запрещено: " + protectedReason + ". Удалите папку вручную.";
                    return false;
                }
                if (!File.Exists(Path.Combine(appDir, "Zapret2Auto.exe")))
                {
                    error = "В папке программы не найден Zapret2Auto.exe. Автоматическое удаление отменено.";
                    return false;
                }
                string engineDir = Path.Combine(appDir, "engine");
                if (!Directory.Exists(engineDir))
                {
                    error = "В папке программы не найдена папка engine. Чтобы не удалить лишнее, автоматическое удаление отменено.";
                    return false;
                }

                HashSet<string> rels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string installList = Path.Combine(appDir, "install-files.txt");
                if (File.Exists(installList))
                {
                    string[] lines = File.ReadAllLines(installList, Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string rel = EngineManifest.NormalizeRelative(lines[i].Trim());
                        if (rel.Length > 0 && EngineManifest.IsSafeRelative(rel)) rels.Add(rel);
                    }
                }
                // The engine folder is wholly owned by the app. Enumerate it directly (not only via
                // its manifest) so stale files from earlier engine versions are removed too.
                string enginePrefix = Path.GetFullPath(engineDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string[] engineFiles = Directory.GetFiles(engineDir, "*", SearchOption.AllDirectories);
                for (int i = 0; i < engineFiles.Length; i++)
                {
                    string full = Path.GetFullPath(engineFiles[i]);
                    if (!full.StartsWith(enginePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    string rel = "engine/" + EngineManifest.NormalizeRelative(full.Substring(enginePrefix.Length));
                    if (EngineManifest.IsSafeRelative(rel)) rels.Add(rel);
                }
                rels.Add("install-files.txt");
                rels.Add("engine/auto-active.cfg");
                rels.Add("engine/engine-info.ini");
                rels.Add("engine/engine-info.ini.tmp");
                if (rels.Count < 5)
                {
                    error = "Список файлов для удаления получился неполным. Автоматическое удаление отменено.";
                    return false;
                }

                string unique = Guid.NewGuid().ToString("N");
                string tempDir = Path.GetTempPath();
                listPath = Path.Combine(tempDir, "zapret2auto-uninstall-" + unique + ".list.txt");
                scriptPath = Path.Combine(tempDir, "zapret2auto-uninstall-" + unique + ".ps1");
                List<string> sorted = new List<string>(rels);
                sorted.Sort(StringComparer.OrdinalIgnoreCase);
                File.WriteAllLines(listPath, sorted.ToArray(), new UTF8Encoding(false));

                string script = LoadUninstallHelper();
                if (String.IsNullOrEmpty(script)) throw new InvalidOperationException("Встроенный помощник удаления не найден в EXE.");
                File.WriteAllText(scriptPath, script, new UTF8Encoding(true));

                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe");
                if (!File.Exists(ps)) ps = "powershell.exe";
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = ps;
                psi.Arguments = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File " +
                    Quote(scriptPath) + " " + Quote(listPath) + " " + Quote(appDir) + " " + Quote(Path.GetFullPath(AppPaths.DataDirectory)) +
                    " " + (removeData ? "1" : "0") + " " + Process.GetCurrentProcess().Id;
                psi.WorkingDirectory = tempDir;
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                using (Process p = Process.Start(psi))
                {
                    if (p == null) throw new InvalidOperationException("Не удалось запустить помощник удаления.");
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "Не удалось запустить удаление: " + ex.Message;
                TryDelete(listPath);
                TryDelete(scriptPath);
                return false;
            }
        }

        private static string LoadUninstallHelper()
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("Zapret2Auto.UninstallHelper.ps1"))
            {
                if (s == null) return null;
                using (StreamReader r = new StreamReader(s, Encoding.UTF8, true)) return r.ReadToEnd();
            }
        }

        private static string Quote(string s)
        {
            return "\"" + (s ?? "").Replace("\"", "") + "\"";
        }

        private static void TryDelete(string path)
        {
            try { if (!String.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { }
        }

        private static bool IsSameOrAncestor(string candidate, string target)
        {
            string a = Path.GetFullPath(candidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string b = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (String.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            return b.StartsWith(a + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static string FindProtectedDirectory(string appDir)
        {
            List<string> protectedPaths = new List<string>();
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            protectedPaths.Add(windows);
            protectedPaths.Add(Path.Combine(windows, "System32"));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            protectedPaths.Add(userProfile);
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
            protectedPaths.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
            protectedPaths.Add(Path.Combine(userProfile, "Downloads"));
            protectedPaths.Add(Path.GetTempPath());
            protectedPaths.Add(Path.GetPathRoot(appDir));
            for (int i = 0; i < protectedPaths.Count; i++)
            {
                string p = protectedPaths[i];
                if (String.IsNullOrEmpty(p)) continue;
                try { if (IsSameOrAncestor(appDir, p)) return p; }
                catch { }
            }
            return null;
        }
    }
}
