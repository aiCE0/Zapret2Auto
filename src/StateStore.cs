using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Zapret2Auto
{
    /// <summary>
    /// Small, human-readable settings file. Only built-in target IDs and built-in strategy IDs are
    /// accepted from disk. Command lines are never loaded from state: the app runs elevated, so
    /// persistent data must not be able to inject arbitrary engine arguments.
    /// </summary>
    internal sealed class StateStore
    {
        public readonly HashSet<string> Enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> Saved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool TelegramProxyEnabled;
        public bool WarpEnabled;

        public void Load()
        {
            Enabled.Clear();
            Saved.Clear();
            TelegramProxyEnabled = false;
            WarpEnabled = false;
            try
            {
                if (File.Exists(AppPaths.StateFile))
                {
                    string[] lines = File.ReadAllLines(AppPaths.StateFile, Encoding.UTF8);
                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i].Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        string key = line.Substring(0, eq).Trim();
                        string val = line.Substring(eq + 1).Trim();
                        if (String.Equals(key, "targets", StringComparison.OrdinalIgnoreCase))
                        {
                            string[] ids = val.Split(new char[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                            for (int j = 0; j < ids.Length; j++)
                            {
                                TargetDef t = TargetCatalog.Find(ids[j].Trim());
                                if (t != null) Enabled.Add(t.Id);
                            }
                        }
                        else if (key.StartsWith("saved.", StringComparison.OrdinalIgnoreCase))
                        {
                            string netKey = key.Substring(6);
                            CandidateDef c = StrategyCatalog.Find(val);
                            if (netKey.Length > 0 && netKey.Length <= 80 && c != null) Saved[netKey] = c.Id;
                        }
                        else if (String.Equals(key, "telegram_proxy", StringComparison.OrdinalIgnoreCase))
                        {
                            TelegramProxyEnabled = val == "1";
                        }
                        else if (String.Equals(key, "warp", StringComparison.OrdinalIgnoreCase))
                        {
                            WarpEnabled = val == "1";
                        }
                    }
                }
            }
            catch
            {
                Enabled.Clear();
                Saved.Clear();
                TelegramProxyEnabled = false;
                WarpEnabled = false;
            }
            if (Enabled.Count == 0)
            {
                for (int i = 0; i < TargetCatalog.DefaultEnabled.Length; i++) Enabled.Add(TargetCatalog.DefaultEnabled[i]);
            }
        }

        public void Save()
        {
            try
            {
                AppPaths.EnsureCreated();
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Zapret2 Auto: настройки проверки и сохранённые стратегии. Только встроенные ID.");
                sb.AppendLine("version=1");
                List<string> ids = new List<string>();
                for (int i = 0; i < TargetCatalog.All.Length; i++)
                {
                    if (Enabled.Contains(TargetCatalog.All[i].Id)) ids.Add(TargetCatalog.All[i].Id);
                }
                sb.AppendLine("targets=" + String.Join(",", ids.ToArray()));
                sb.AppendLine("telegram_proxy=" + (TelegramProxyEnabled ? "1" : "0"));
                sb.AppendLine("warp=" + (WarpEnabled ? "1" : "0"));
                List<string> nets = new List<string>(Saved.Keys);
                nets.Sort(StringComparer.Ordinal);
                for (int i = 0; i < nets.Count; i++)
                {
                    CandidateDef c = StrategyCatalog.Find(Saved[nets[i]]);
                    if (c != null) sb.AppendLine("saved." + nets[i] + "=" + c.Id);
                }
                string tmp = AppPaths.StateFile + ".tmp";
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(AppPaths.StateFile)) File.Delete(AppPaths.StateFile);
                File.Move(tmp, AppPaths.StateFile);
            }
            catch
            {
                // Settings persistence must never break the main workflow.
            }
        }

        public string GetSaved(string networkKey)
        {
            if (String.IsNullOrEmpty(networkKey)) return null;
            string id;
            if (Saved.TryGetValue(networkKey, out id)) return id;
            return null;
        }

        public void SetSaved(string networkKey, string candidateId)
        {
            if (String.IsNullOrEmpty(networkKey)) return;
            CandidateDef c = StrategyCatalog.Find(candidateId);
            if (c != null) Saved[networkKey] = c.Id;
        }

        public void ClearSaved()
        {
            Saved.Clear();
        }
    }
}
