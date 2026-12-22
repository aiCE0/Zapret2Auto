using System;
using System.IO;

namespace Zapret2Auto
{
    internal static class AppPaths
    {
        public static readonly string BaseDirectory = AppDomain.CurrentDomain.BaseDirectory;
        public static readonly string EngineDirectory = Path.Combine(BaseDirectory, "engine");
        public static readonly string DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zapret2Auto");
        public static readonly string LogsDirectory = Path.Combine(DataDirectory, "logs");
        public static readonly string UpdatesDirectory = Path.Combine(DataDirectory, "updates");
        public static readonly string BackupsDirectory = Path.Combine(DataDirectory, "backups");
        public static readonly string StateFile = Path.Combine(DataDirectory, "state.ini");
        public static readonly string ActiveConfig = Path.Combine(EngineDirectory, "auto-active.cfg");

        public static void EnsureCreated()
        {
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(LogsDirectory);
            Directory.CreateDirectory(UpdatesDirectory);
            Directory.CreateDirectory(BackupsDirectory);
        }
    }
}
