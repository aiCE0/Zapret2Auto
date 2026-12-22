using System;
using System.IO;
using System.Text;

namespace Zapret2Auto
{
    internal sealed class SessionLog : IDisposable
    {
        private readonly object _lock = new object();
        private StreamWriter _writer;
        public readonly string FilePath;

        public SessionLog(string logsDirectory)
        {
            try
            {
                Directory.CreateDirectory(logsDirectory);
                string name = "session-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log";
                FilePath = Path.Combine(logsDirectory, name);
                FileStream fs = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(fs, new UTF8Encoding(false));
                _writer.AutoFlush = true;
            }
            catch
            {
                _writer = null;
                FilePath = "";
            }
        }

        public void Write(string source, string message)
        {
            lock (_lock)
            {
                if (_writer == null) return;
                try
                {
                    string[] lines = (message ?? "").Replace("\r", "").Split('\n');
                    for (int i = 0; i < lines.Length; i++)
                    {
                        if (lines[i].Length == 0 && lines.Length > 1) continue;
                        _writer.WriteLine("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] [" + source + "] " + lines[i]);
                    }
                }
                catch
                {
                    // Logging is best-effort only.
                }
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_writer != null)
                {
                    try { _writer.Dispose(); } catch { }
                    _writer = null;
                }
            }
        }
    }
}
