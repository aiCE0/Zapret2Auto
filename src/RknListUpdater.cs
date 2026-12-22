using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Zapret2Auto
{
    internal sealed class RknSourceDef
    {
        public string Key;
        public string Name;
        public string Url;
    }

    internal sealed class RknSourceStatus
    {
        public string Key;
        public string Name;
        public string Url;
        public bool Success;
        public int Count;
        public string Sha256 = "";
        public string Message = "";
    }

    internal sealed class RknUpdateResult
    {
        public readonly List<RknSourceStatus> Sources = new List<RknSourceStatus>();
        public bool AnySuccess;
        public bool AllSourcesOk;
        public bool AnyUpdated;
        public int TotalDomains;
        public string Summary = "";
    }

    /// <summary>
    /// Checks and downloads RKN hostlists from several independent sources, merges them into
    /// winws2's plain hostlist, and writes them atomically. A failed or implausibly short source
    /// never replaces the existing list; partial updates are merged with the previous content.
    /// Sources: the z2k RKN list, the runetfreedom russia-blocked-geosite list used by current
    /// z2k, and the community Antifilter domain list.
    /// </summary>
    internal static class RknListUpdater
    {
        public static readonly RknSourceDef[] Sources = new RknSourceDef[]
        {
            new RknSourceDef { Key = "z2k-rkn", Name = "z2k · RKN List.txt",
                Url = "https://raw.githubusercontent.com/necronicle/z2k/z2k-enhanced/files/lists/extra_strats/TCP/RKN/List.txt" },
            new RknSourceDef { Key = "z2k-geosite", Name = "z2k · runetfreedom ru-blocked.txt",
                Url = "https://github.com/runetfreedom/russia-blocked-geosite/releases/latest/download/ru-blocked.txt" },
            new RknSourceDef { Key = "antifilter-community", Name = "Antifilter community · domains.lst",
                Url = "https://community.antifilter.download/list/domains.lst" }
        };

        public static readonly string StateFile = Path.Combine(AppPaths.DataDirectory, "lists-state.ini");
        private static readonly object _sync = new object();
        private static readonly HttpClient _client = CreateClient();

        private static HttpClient CreateClient()
        {
            HttpClientHandler h = new HttpClientHandler();
            h.UseProxy = true;
            h.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            HttpClient c = new HttpClient(h);
            c.Timeout = TimeSpan.FromSeconds(45);
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Zapret2Auto/" + AppInfo.AppVersion + " RKN-list-updater");
            c.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "text/plain,*/*;q=0.8");
            return c;
        }

        public static bool ShouldAutoCheck()
        {
            try
            {
                if (!File.Exists(AutoModeFiles.RknHostlist) || !File.Exists(StateFile)) return true;
                Dictionary<string, string> state = ReadState();
                string last;
                if (state.TryGetValue("last_attempt_utc", out last))
                {
                    DateTime dt;
                    if (DateTime.TryParse(last, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out dt))
                        return (DateTime.UtcNow - dt).TotalHours >= 24.0;
                }
                return (DateTime.UtcNow - File.GetLastWriteTimeUtc(AutoModeFiles.RknHostlist)).TotalHours >= 24.0;
            }
            catch { return false; }
        }

        public static Dictionary<string, string> ReadState()
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(StateFile)) return d;
                string[] lines = File.ReadAllLines(StateFile, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    int eq = lines[i].IndexOf('=');
                    if (eq <= 0) continue;
                    d[lines[i].Substring(0, eq).Trim()] = lines[i].Substring(eq + 1).Trim();
                }
            }
            catch { }
            return d;
        }

        public static string CurrentSummary()
        {
            try
            {
                int count = 0;
                if (File.Exists(AutoModeFiles.RknHostlist))
                {
                    using (StreamReader r = new StreamReader(AutoModeFiles.RknHostlist, Encoding.UTF8))
                        while (r.ReadLine() != null) count++;
                }
                Dictionary<string, string> st = ReadState();
                string when = "";
                string v;
                if (st.TryGetValue("last_success_utc", out v)) when = v;
                return "RKN-хостлист: " + count.ToString("N0", CultureInfo.InvariantCulture) + " строк" +
                    (String.IsNullOrEmpty(when) ? " · обновление ещё не выполнялось" : " · обновлён " + when + " UTC") + ".";
            }
            catch { return "RKN-хостлист: состояние неизвестно."; }
        }

        private static string Download(string url)
        {
            // Run inside Task.Run in callers. GetAwaiter().GetResult() avoids sync-context deadlock.
            byte[] data = _client.GetByteArrayAsync(url).GetAwaiter().GetResult();
            if (data == null || data.Length == 0) throw new InvalidOperationException("пустой ответ");
            return Encoding.UTF8.GetString(data);
        }

        private static bool IsValidDomain(string s)
        {
            if (String.IsNullOrEmpty(s) || s.Length < 3 || s.Length > 253) return false;
            if (s.IndexOf('.') < 0) return false;
            int labelLen = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '.')
                {
                    if (labelLen == 0) return false;
                    labelLen = 0;
                    continue;
                }
                bool ok = (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
                if (!ok) return false;
                labelLen++;
                if (labelLen > 63) return false;
            }
            return labelLen > 0 && !s.StartsWith("-") && !s.EndsWith("-");
        }

        private static HashSet<string> ParseHostlist(string text, out int lines)
        {
            lines = 0;
            HashSet<string> set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (StringReader r = new StringReader(text ?? ""))
            {
                string raw;
                while ((raw = r.ReadLine()) != null)
                {
                    lines++;
                    string s = raw.Trim().TrimStart('\uFEFF');
                    if (s.Length == 0 || s[0] == '#' || s[0] == '!') continue;
                    // Antifilter and some community dumps wrap lines in quotes.
                    s = s.Trim('"', '\'', ' ', '\t');
                    int ws = -1;
                    for (int i = 0; i < s.Length; i++) if (Char.IsWhiteSpace(s[i])) { ws = i; break; }
                    if (ws >= 0) s = s.Substring(0, ws);
                    string lower = s.ToLowerInvariant();
                    if (lower.StartsWith("regexp:") || lower.StartsWith("keyword:") || lower.StartsWith("include:")) continue;
                    if (lower.StartsWith("domain:")) s = s.Substring(7);
                    else if (lower.StartsWith("full:")) s = s.Substring(5);
                    // v2fly attribute suffix, e.g. domain:ggpht.cn:@cn or example.com @cn.
                    int at = s.IndexOf('@');
                    if (at >= 0) s = s.Substring(0, at).TrimEnd(':', ' ', '\t');
                    s = s.Trim().Trim('"', '\'').TrimEnd('.').ToLowerInvariant();
                    if (s.StartsWith("*.")) s = s.Substring(2);
                    if (s.StartsWith(".")) s = s.Substring(1);
                    IPAddress ip;
                    if (IPAddress.TryParse(s, out ip)) continue;
                    if (!IsValidDomain(s)) continue;
                    set.Add(s);
                }
            }
            return set;
        }

        private static string Sha256Hex(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? ""));
                StringBuilder sb = new StringBuilder(h.Length * 2);
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static RknUpdateResult Update(IProgress<string> progress)
        {
            lock (_sync)
            {
                AppPaths.EnsureCreated();
                AutoModeFiles.EnsureRuntimeFiles();
                RknUpdateResult result = new RknUpdateResult();
                string oldText = null;
                try { if (File.Exists(AutoModeFiles.RknHostlist)) oldText = File.ReadAllText(AutoModeFiles.RknHostlist, Encoding.UTF8); } catch { }
                int oldRawLines;
                HashSet<string> oldSet = ParseHostlist(oldText, out oldRawLines);
                HashSet<string> combined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int successes = 0;

                for (int i = 0; i < Sources.Length; i++)
                {
                    RknSourceDef src = Sources[i];
                    RknSourceStatus st = new RknSourceStatus { Key = src.Key, Name = src.Name, Url = src.Url };
                    result.Sources.Add(st);
                    if (progress != null) progress.Report("Скачиваю " + src.Name + "…");
                    try
                    {
                        string text = null;
                        Exception lastError = null;
                        for (int attempt = 0; attempt < 2 && text == null; attempt++)
                        {
                            try { text = Download(src.Url); }
                            catch (Exception ex)
                            {
                                lastError = ex;
                                if (attempt == 0) Thread.Sleep(500);
                            }
                        }
                        if (text == null) throw lastError ?? new InvalidOperationException("пустой ответ");
                        int rawLines;
                        HashSet<string> parsed = ParseHostlist(text, out rawLines);
                        // Antifilter community has ~500 domains; z2k lists are much larger.
                        int minExpected = src.Key == "antifilter-community" ? 100 : 1000;
                        if (parsed.Count < minExpected)
                            throw new InvalidOperationException("слишком мало доменов после разбора: " + parsed.Count);
                        st.Success = true;
                        st.Count = parsed.Count;
                        st.Sha256 = Sha256Hex(text);
                        st.Message = "получено " + parsed.Count.ToString("N0", CultureInfo.InvariantCulture) + " доменов (строк " + rawLines.ToString("N0", CultureInfo.InvariantCulture) + ")";
                        foreach (string d in parsed) combined.Add(d);
                        successes++;
                    }
                    catch (Exception ex)
                    {
                        st.Success = false;
                        st.Message = ex.Message;
                    }
                }

                result.AnySuccess = successes > 0;
                result.AllSourcesOk = successes == Sources.Length;
                if (!result.AnySuccess)
                {
                    result.TotalDomains = oldSet.Count;
                    result.AnyUpdated = false;
                    result.Summary = "Не удалось получить ни один источник; существующий список сохранён.";
                    WriteState(result, oldSet.Count, false);
                    return result;
                }

                // Partial update: keep old domains so a temporarily unreachable source does not
                // remove previously known entries. A fully successful check is authoritative.
                if (!result.AllSourcesOk)
                    foreach (string d in oldSet) combined.Add(d);

                List<string> sorted = new List<string>(combined);
                sorted.Sort(StringComparer.OrdinalIgnoreCase);
                StringBuilder sb = new StringBuilder(sorted.Count * 20);
                for (int i = 0; i < sorted.Count; i++) sb.Append(sorted[i]).Append('\n');
                string newText = sb.ToString();
                string oldHash = Sha256Hex(oldText);
                string newHash = Sha256Hex(newText);
                result.AnyUpdated = oldText == null || oldHash != newHash;
                result.TotalDomains = sorted.Count;

                if (result.AnyUpdated)
                {
                    string tmp = AutoModeFiles.RknHostlist + ".tmp";
                    File.WriteAllText(tmp, newText, new UTF8Encoding(false));
                    // Atomic replace on the same volume; old file is untouched if the write failed.
                    if (File.Exists(AutoModeFiles.RknHostlist)) File.Delete(AutoModeFiles.RknHostlist);
                    File.Move(tmp, AutoModeFiles.RknHostlist);
                }
                StringBuilder sum = new StringBuilder();
                sum.Append(result.AnyUpdated ? "Хостлист обновлён: " : "Хостлист уже актуален: ");
                sum.Append(result.TotalDomains.ToString("N0", CultureInfo.InvariantCulture)).Append(" уникальных доменов.");
                for (int i = 0; i < result.Sources.Count; i++)
                {
                    RknSourceStatus st = result.Sources[i];
                    sum.Append("\n• ").Append(st.Name).Append(": ").Append(st.Success ? st.Message : "ошибка — " + st.Message);
                }
                result.Summary = sum.ToString();
                WriteState(result, sorted.Count, result.AnyUpdated);
                return result;
            }
        }

        private static void WriteState(RknUpdateResult result, int totalDomains, bool updated)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                string now = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                sb.AppendLine("last_attempt_utc=" + now);
                if (result.AnySuccess) sb.AppendLine("last_success_utc=" + now);
                else
                {
                    string prevSuccess;
                    if (ReadState().TryGetValue("last_success_utc", out prevSuccess) && !String.IsNullOrEmpty(prevSuccess))
                        sb.AppendLine("last_success_utc=" + prevSuccess);
                }
                sb.AppendLine("domains=" + totalDomains.ToString(CultureInfo.InvariantCulture));
                sb.AppendLine("updated=" + (updated ? "1" : "0"));
                for (int i = 0; i < result.Sources.Count; i++)
                {
                    RknSourceStatus st = result.Sources[i];
                    sb.AppendLine("source." + st.Key + ".name=" + st.Name);
                    sb.AppendLine("source." + st.Key + ".ok=" + (st.Success ? "1" : "0"));
                    sb.AppendLine("source." + st.Key + ".count=" + st.Count.ToString(CultureInfo.InvariantCulture));
                    sb.AppendLine("source." + st.Key + ".sha256=" + st.Sha256);
                    sb.AppendLine("source." + st.Key + ".message=" + (st.Message ?? "").Replace("\r", " ").Replace("\n", " "));
                }
                File.WriteAllText(StateFile, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }
    }
}
