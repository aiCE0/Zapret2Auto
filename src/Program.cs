using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Zapret2Auto
{
    internal static class Program
    {
        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string lpString);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        internal static readonly uint RestoreMessage = RegisterWindowMessage("Zapret2Auto.RestoreFromTray");

        [STAThread]
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length >= 2 && String.Equals(args[0], "--dump-configs", StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(args[1]);
                    for (int i = 0; i < StrategyCatalog.Candidates.Length; i++)
                    {
                        CandidateDef c = StrategyCatalog.Candidates[i];
                        File.WriteAllLines(Path.Combine(args[1], c.Id + ".cfg"), StrategyCatalog.BuildConfig(c), new UTF8Encoding(false));
                    }
                    return 0;
                }
                if (args.Length >= 2 && String.Equals(args[0], "--dump-auto-configs", StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(args[1]);
                    AutoModeFiles.EnsureRuntimeFiles();
                    for (int i = 0; i < StrategyCatalog.Candidates.Length; i++)
                    {
                        CandidateDef c = StrategyCatalog.Candidates[i];
                        File.WriteAllLines(Path.Combine(args[1], "auto-" + c.Id + ".cfg"), StrategyCatalog.BuildAutoConfig(c), new UTF8Encoding(false));
                    }
                    return 0;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                ServicePointManager.DefaultConnectionLimit = 32;
                ServicePointManager.Expect100Continue = false;
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;

                bool createdNew;
                using (Mutex mutex = new Mutex(true, @"Local\Zapret2Auto.SingleInstance", out createdNew))
                {
                    if (!createdNew)
                    {
                        ActivateExistingWindow();
                        return 0;
                    }
                    AppPaths.EnsureCreated();
                    Application.ThreadException += OnThreadException;
                    AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
                    Application.Run(new MainForm());
                    GC.KeepAlive(mutex);
                }
                return 0;
            }
            catch (Exception ex)
            {
                TryWriteCrash(ex);
                try
                {
                    MessageBox.Show("Не удалось запустить Zapret2 Auto.\n\n" + ex.Message + "\n\nПодробности: " + AppPaths.LogsDirectory,
                        "Zapret2 Auto", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                catch { }
                return 1;
            }
        }

        private static void ActivateExistingWindow()
        {
            try
            {
                // The existing instance may be hidden in the notification area. A broadcast
                // message reaches its hidden window and restores it from the tray.
                PostMessage(new IntPtr(0xffff), RestoreMessage, IntPtr.Zero, IntPtr.Zero);
            }
            catch { }
        }

        private static void OnThreadException(object sender, ThreadExceptionEventArgs e)
        {
            HandleFatalUiException(e.Exception);
        }

        private static void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Exception ex = e.ExceptionObject as Exception;
            if (ex != null) TryWriteCrash(ex);
        }

        private static void HandleFatalUiException(Exception ex)
        {
            TryWriteCrash(ex);
            try
            {
                MessageBox.Show("Произошла непредвиденная ошибка. Обход DPI будет остановлен при закрытии программы.\n\n" +
                    ex.Message + "\n\nЖурнал: " + AppPaths.LogsDirectory, "Zapret2 Auto", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch { }
        }

        private static void TryWriteCrash(Exception ex)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.LogsDirectory);
                string file = Path.Combine(AppPaths.LogsDirectory, "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".txt");
                File.WriteAllText(file, DateTime.Now.ToString("O") + Environment.NewLine + ex, new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
