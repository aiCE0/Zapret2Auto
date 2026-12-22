using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;

namespace Zapret2Auto
{
    /// <summary>
    /// Runtime files used by the automatic DPI + split-WARP mode. Paths are relative to
    /// engine\ when referenced from winws2 configs; these absolute paths are for the C# side.
    /// The whole zapret2auto folder is preserved by the engine updater.
    /// </summary>
    internal static class AutoModeFiles
    {
        public static readonly string AutoDirectory = Path.Combine(AppPaths.EngineDirectory, "zapret2auto", "auto");
        public static readonly string RknHostlist = Path.Combine(AppPaths.EngineDirectory, "zapret2auto", "lists", "rkn-domains.txt");
        public static readonly string TelegramIps = Path.Combine(AppPaths.EngineDirectory, "zapret2auto", "lists", "telegram-ips.txt");
        public static readonly string AutoHostlist = Path.Combine(AutoDirectory, "autohost-domains.txt");
        public static readonly string ProbeDomains = Path.Combine(AutoDirectory, "probe-domains.txt");
        public static readonly string WarpExcludeIps = Path.Combine(AutoDirectory, "warp-exclude-ips.txt");
        public static readonly string WarpExcludeDomains = Path.Combine(AutoDirectory, "warp-exclude-domains.txt");

        public static void EnsureRuntimeFiles()
        {
            try
            {
                Directory.CreateDirectory(AutoDirectory);
                if (!File.Exists(AutoHostlist)) File.WriteAllText(AutoHostlist, "", new UTF8Encoding(false));
                if (!File.Exists(WarpExcludeIps)) File.WriteAllText(WarpExcludeIps, "", new UTF8Encoding(false));
                if (!File.Exists(WarpExcludeDomains)) File.WriteAllText(WarpExcludeDomains, "", new UTF8Encoding(false));
                // The probe list is owned by the app and rewritten on every start.
                File.WriteAllLines(ProbeDomains, AutoModeCatalog.DefaultProbeDomains, new UTF8Encoding(false));
            }
            catch
            {
                // A missing optional list will surface as a normal engine error and be logged.
            }
        }

        public static string[] ReadDomainLines(string path)
        {
            List<string> result = new List<string>();
            try
            {
                if (!File.Exists(path)) return result.ToArray();
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string s = lines[i].Trim().TrimStart('\uFEFF');
                    if (s.Length == 0 || s.StartsWith("#")) continue;
                    if (s.StartsWith("!")) continue;
                    // Hostlist comments/whitelists and URL-looking junk are not domains.
                    if (s.IndexOf(' ') >= 0 || s.IndexOf('/') >= 0) continue;
                    s = s.ToLowerInvariant();
                    if (!result.Contains(s)) result.Add(s);
                }
            }
            catch { }
            return result.ToArray();
        }

        public static string[] ReadCidrLines(string path)
        {
            List<string> result = new List<string>();
            try
            {
                if (!File.Exists(path)) return result.ToArray();
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string s = lines[i].Trim().TrimStart('\uFEFF');
                    if (s.Length == 0 || s.StartsWith("#")) continue;
                    if (s.IndexOf(' ') >= 0) continue;
                    if (!result.Contains(s)) result.Add(s);
                }
            }
            catch { }
            return result.ToArray();
        }

        public static void WriteLines(string path, IEnumerable<string> values)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                List<string> lines = new List<string>(values);
                lines.Sort(StringComparer.OrdinalIgnoreCase);
                string tmp = path + ".tmp";
                File.WriteAllLines(tmp, lines.ToArray(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Delete(path);
                File.Move(tmp, path);
            }
            catch { }
        }
    }

    /// <summary>
    /// Additional probe destinations for the fully automatic mode. The RKN hostlist itself has
    /// 125k domains and is not probed over the network; it is applied as a DPI filter hostlist.
    /// These representative resources cover Telegram/Instagram/Facebook/RuTracker and Patreon
    /// (the geo-block case), plus the user's enabled targets in TargetCatalog.
    /// </summary>
    internal static class AutoModeCatalog
    {
        public static readonly TargetDef[] ExtraProbes = new TargetDef[]
        {
            new TargetDef("auto-telegram", "Telegram", "TG", "https://telegram.org/", "Telegram",
                Color.FromArgb(48, 170, 225), "Сайт Telegram (проверка маршрута до Telegram)"),
            new TargetDef("auto-instagram", "Instagram", "IG", "https://www.instagram.com/", "Instagram",
                Color.FromArgb(220, 120, 160), "Instagram"),
            new TargetDef("auto-patreon", "Patreon", "PT", "https://www.patreon.com/", null,
                Color.FromArgb(255, 108, 92), "Patreon — проверка геоблокировки")
        };

        public static readonly string[] DefaultProbeDomains = new string[]
        {
            "youtube.com", "discord.com", "x.com", "rutracker.org",
            "telegram.org", "instagram.com", "patreon.com"
        };

        public static TargetDef[] BuildProbes(IList<TargetDef> activeTargets)
        {
            List<TargetDef> result = new List<TargetDef>();
            HashSet<string> ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (activeTargets != null)
            {
                for (int i = 0; i < activeTargets.Count; i++)
                {
                    TargetDef t = activeTargets[i];
                    if (t != null && ids.Add(t.Id)) result.Add(t);
                }
            }
            // Always include the representative blocked resources, even if the user's own
            // target checkboxes are different.
            for (int i = 0; i < ExtraProbes.Length; i++)
            {
                TargetDef t = ExtraProbes[i];
                if (ids.Add(t.Id)) result.Add(t);
            }
            // RuTracker is a known RKN-blocked resource and a useful DPI/WARP fallback probe.
            TargetDef rt = TargetCatalog.Find("rutracker");
            if (rt != null && ids.Add(rt.Id)) result.Add(rt);
            return result.ToArray();
        }

        public static string[] ProbeDomains(IList<TargetDef> activeTargets)
        {
            TargetDef[] probes = BuildProbes(activeTargets);
            List<string> hosts = new List<string>();
            for (int i = 0; i < probes.Length; i++)
            {
                try
                {
                    string host = new Uri(probes[i].Url).Host.ToLowerInvariant();
                    if (host.StartsWith("www.")) host = host.Substring(4);
                    if (!hosts.Contains(host)) hosts.Add(host);
                }
                catch { }
            }
            return hosts.ToArray();
        }

        public static string HostOfUrl(string url)
        {
            try
            {
                string host = new Uri(url).Host.ToLowerInvariant();
                if (host.StartsWith("www.")) host = host.Substring(4);
                return host;
            }
            catch { return ""; }
        }
    }

    internal sealed class GeoBlockResult
    {
        public bool Accessible;
        public bool GeoBlocked;
        public int StatusCode;
        public string Detail = "";
    }

    /// <summary>
    /// Conservative geo-block detector: HTTP 451 is a legal geo-block; HTTP 403/200 pages are
    /// classified only when their text explicitly says the service is unavailable in the
    /// visitor's country/region. Generic Cloudflare challenges and unrelated 403s are reported
    /// as ordinary failures (the auto mode still treats a DPI failure as a WARP candidate).
    /// </summary>
    internal static class GeoBlockDetector
    {
        private static readonly string[] Markers = new string[]
        {
            "not available in your country", "not available in your region",
            "unavailable in your country", "unavailable in your region",
            "not supported in your country", "not supported in your region",
            "access from your country", "access from your region",
            "not available from your location", "unavailable in your location",
            "guests from your country", "country not supported",
            "недоступно в вашей стране", "недоступно в вашем регионе",
            "недоступен в вашем регионе", "нет доступа из вашей страны",
            "доступ из вашей страны", "недоступно из вашей страны",
            "geo-block", "geoblocked", "geo blocked", "geo-restricted", "geo restricted"
        };

        public static bool TextLooksGeoBlocked(string html)
        {
            if (String.IsNullOrEmpty(html)) return false;
            string lower = html.ToLowerInvariant();
            for (int i = 0; i < Markers.Length; i++)
                if (lower.IndexOf(Markers[i], StringComparison.Ordinal) >= 0) return true;
            return false;
        }

        public static GeoBlockResult Check(string url)
        {
            GeoBlockResult result = new GeoBlockResult();
            try
            {
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                System.Net.HttpWebRequest req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 8000;
                req.ReadWriteTimeout = 8000;
                req.AllowAutoRedirect = true;
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
                req.Accept = "text/html,application/xhtml+xml,application/json;q=0.9,*/*;q=0.8";
                req.AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate;
                req.Proxy = null;
                using (System.Net.HttpWebResponse resp = (System.Net.HttpWebResponse)req.GetResponse())
                {
                    result.StatusCode = (int)resp.StatusCode;
                    result.Accessible = result.StatusCode >= 200 && result.StatusCode < 400;
                    string body = "";
                    try
                    {
                        using (Stream s = resp.GetResponseStream())
                        using (StreamReader r = new StreamReader(s, Encoding.UTF8))
                        {
                            char[] buf = new char[65536];
                            int n = r.Read(buf, 0, buf.Length);
                            if (n > 0) body = new string(buf, 0, n);
                        }
                    }
                    catch { }
                    result.GeoBlocked = result.StatusCode == 451 || TextLooksGeoBlocked(body);
                    result.Detail = "HTTP " + result.StatusCode + (result.GeoBlocked ? " · признак геоблокировки" : "");
                    return result;
                }
            }
            catch (System.Net.WebException wex)
            {
                try
                {
                    System.Net.HttpWebResponse er = wex.Response as System.Net.HttpWebResponse;
                    if (er != null)
                    {
                        result.StatusCode = (int)er.StatusCode;
                        string body = "";
                        try
                        {
                            using (Stream s = er.GetResponseStream())
                            using (StreamReader r = new StreamReader(s, Encoding.UTF8)) body = r.ReadToEnd();
                        }
                        catch { }
                        result.GeoBlocked = result.StatusCode == 451 || TextLooksGeoBlocked(body);
                        result.Detail = "HTTP " + result.StatusCode + (result.GeoBlocked ? " · признак геоблокировки" : "");
                        er.Close();
                        return result;
                    }
                }
                catch { }
                result.Detail = wex.Status == System.Net.WebExceptionStatus.Timeout ? "таймаут" : "ошибка сети";
                return result;
            }
            catch (Exception ex)
            {
                result.Detail = ex.Message;
                return result;
            }
        }
    }

    internal static class TelegramIpList
    {
        public static string[] ReadRanges()
        {
            string[] all = AutoModeFiles.ReadCidrLines(AutoModeFiles.TelegramIps);
            List<string> v4 = new List<string>();
            for (int i = 0; i < all.Length; i++)
            {
                // The Windows WARP wrapper is IPv4-only; skip the IPv6 ranges in the z2k list.
                if (all[i].IndexOf(':') >= 0) continue;
                v4.Add(all[i]);
            }
            return v4.ToArray();
        }
    }
}
