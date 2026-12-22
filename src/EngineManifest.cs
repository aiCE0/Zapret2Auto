using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Zapret2Auto
{
    internal sealed class EngineManifestEntry
    {
        public string RelativePath;
        public string Sha256;
    }

    /// <summary>
    /// Manifest of an installed engine. A fresh v2 package and every successful update write one.
    /// A legacy v1.0.9 engine without engine-info.ini is still accepted via the built-in hashes in
    /// EngineService. The manifest protects against corruption/mixed files; the trust anchor for
    /// updates is the official GitHub release plus its published SHA-256 values.
    /// </summary>
    internal sealed class EngineManifest
    {
        public const string FileName = "engine-info.ini";
        public const int CurrentFormat = 1;
        public int Format = CurrentFormat;
        public string Version = "";
        public string InstalledUtc = "";
        public string Source = "";
        public readonly List<EngineManifestEntry> Files = new List<EngineManifestEntry>();

        public static readonly string[] RequiredPaths = new string[]
        {
            "winws2.exe",
            "cygwin1.dll",
            "WinDivert.dll",
            "WinDivert64.sys",
            "lua/zapret-lib.lua",
            "lua/zapret-antidpi.lua",
            "zapret2auto/init.lua",
            "files/fake/tls_clienthello_www_google_com.bin",
            "files/fake/tls_clienthello_vk_com.bin",
            "files/fake/tls_clienthello_sberbank_ru.bin",
            "files/fake/quic_initial_www_google_com.bin",
            "files/fake/quic_initial_vk_com.bin",
            "files/fake/stun.bin",
            "windivert.filter/windivert_part.stun.txt",
            "windivert.filter/windivert_part.quic_initial_ietf.txt"
        };

        public static string NormalizeRelative(string path)
        {
            return (path ?? "").Replace('\\', '/').TrimStart('/');
        }

        public static bool IsSafeRelative(string rel)
        {
            if (String.IsNullOrEmpty(rel) || rel.Length > 240) return false;
            if (rel.IndexOf('\0') >= 0 || rel.IndexOf(':') >= 0) return false;
            if (Path.IsPathRooted(rel.Replace('/', Path.DirectorySeparatorChar))) return false;
            string[] parts = rel.Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0 || parts[i] == "." || parts[i] == "..") return false;
                if (parts[i].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            }
            return true;
        }

        public static string ResolvePath(string engineDir, string rel)
        {
            return Path.GetFullPath(Path.Combine(engineDir, rel.Replace('/', Path.DirectorySeparatorChar)));
        }

        public static string Sha256File(string path)
        {
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(fs);
                StringBuilder sb = new StringBuilder(hash.Length * 2);
                for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
                return sb.ToString();
            }
        }

        public static EngineManifest CreateForDirectory(string engineDir, string version, string source)
        {
            EngineManifest m = new EngineManifest();
            m.Format = CurrentFormat;
            m.Version = version;
            m.InstalledUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            m.Source = source ?? "";
            string root = Path.GetFullPath(engineDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string[] files = Directory.GetFiles(engineDir, "*", SearchOption.AllDirectories);
            List<string> rels = new List<string>();
            for (int i = 0; i < files.Length; i++)
            {
                string full = Path.GetFullPath(files[i]);
                string rel = NormalizeRelative(full.Substring(root.Length));
                if (String.Equals(rel, FileName, StringComparison.OrdinalIgnoreCase)) continue;
                if (String.Equals(rel, "auto-active.cfg", StringComparison.OrdinalIgnoreCase)) continue;
                if (rel.StartsWith("auto-verify", StringComparison.OrdinalIgnoreCase)) continue;
                // zapret2auto is our preserved custom folder: init.lua, the z2k dynamic-TTL
                // module, bundled/auto-updated hostlists and auto-mode runtime state. It is
                // not part of the official engine integrity manifest and may legitimately
                // change (hostlist updates, dynamic TTL settings) without corrupting winws2.
                if (rel.StartsWith("zapret2auto/", StringComparison.OrdinalIgnoreCase)) continue;
                if (!IsSafeRelative(rel)) throw new InvalidOperationException("Небезопасный путь в папке движка: " + rel);
                rels.Add(rel);
            }
            rels.Sort(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < rels.Count; i++)
            {
                EngineManifestEntry e = new EngineManifestEntry();
                e.RelativePath = rels[i];
                e.Sha256 = Sha256File(ResolvePath(engineDir, rels[i]));
                m.Files.Add(e);
            }
            return m;
        }

        public static EngineManifest Load(string engineDir, out string error)
        {
            error = null;
            string path = Path.Combine(engineDir, FileName);
            try
            {
                if (!File.Exists(path)) { error = "Не найден engine\\" + FileName + "."; return null; }
                EngineManifest m = new EngineManifest();
                string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    if (line.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
                    {
                        string rest = line.Substring(7).Trim();
                        int sp = rest.IndexOf(' ');
                        if (sp != 64 || rest.Length < 66) { error = "Повреждена строка SHA-256 в engine-info.ini."; return null; }
                        string hash = rest.Substring(0, sp);
                        string rel = NormalizeRelative(rest.Substring(sp + 1).Trim());
                        if (!IsHex64(hash) || !IsSafeRelative(rel)) { error = "Повреждена запись файла в engine-info.ini."; return null; }
                        EngineManifestEntry e = new EngineManifestEntry();
                        e.RelativePath = rel;
                        e.Sha256 = hash.ToLowerInvariant();
                        m.Files.Add(e);
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim();
                    string val = line.Substring(eq + 1).Trim();
                    if (String.Equals(key, "format", StringComparison.OrdinalIgnoreCase))
                    {
                        int fmt;
                        if (!Int32.TryParse(val, out fmt) || fmt != CurrentFormat) { error = "Неподдерживаемый формат engine-info.ini."; return null; }
                        m.Format = fmt;
                    }
                    else if (String.Equals(key, "version", StringComparison.OrdinalIgnoreCase)) m.Version = val;
                    else if (String.Equals(key, "installed_utc", StringComparison.OrdinalIgnoreCase)) m.InstalledUtc = val;
                    else if (String.Equals(key, "source", StringComparison.OrdinalIgnoreCase)) m.Source = val;
                }
                string norm;
                if (!VersionUtil.TryNormalize(m.Version, out norm) || norm != m.Version)
                {
                    error = "Некорректная версия движка в engine-info.ini.";
                    return null;
                }
                if (m.Files.Count < 10) { error = "Список файлов в engine-info.ini неполный."; return null; }
                return m;
            }
            catch (Exception ex)
            {
                error = "Не удалось прочитать engine-info.ini: " + ex.Message;
                return null;
            }
        }

        public static bool IsHex64(string s)
        {
            if (s == null || s.Length != 64) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        public bool ValidateFiles(string engineDir, out string error)
        {
            error = null;
            string root = Path.GetFullPath(engineDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            for (int i = 0; i < Files.Count; i++)
            {
                EngineManifestEntry e = Files[i];
                string full;
                try { full = ResolvePath(engineDir, e.RelativePath); }
                catch { error = "Некорректный путь в engine-info.ini: " + e.RelativePath; return false; }
                if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) { error = "Путь вне папки движка в engine-info.ini: " + e.RelativePath; return false; }
                if (!File.Exists(full)) { error = "Не найден файл engine\\" + e.RelativePath + "."; return false; }
                string actual;
                try { actual = Sha256File(full); }
                catch (Exception ex) { error = "Не удалось прочитать engine\\" + e.RelativePath + ": " + ex.Message; return false; }
                if (!String.Equals(actual, e.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    error = "Файл engine\\" + e.RelativePath + " повреждён или не соответствует установленной версии.";
                    return false;
                }
            }
            return true;
        }

        public bool RequiredFilesPresent(string engineDir, out string missing)
        {
            missing = null;
            for (int i = 0; i < RequiredPaths.Length; i++)
            {
                string path = ResolvePath(engineDir, RequiredPaths[i]);
                if (!File.Exists(path)) { missing = RequiredPaths[i]; return false; }
            }
            return true;
        }

        public bool Write(string engineDir, out string error)
        {
            error = null;
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("# Zapret2 Auto engine manifest. Generated by the installer/build; do not edit.");
                sb.AppendLine("format=" + CurrentFormat);
                sb.AppendLine("version=" + Version);
                sb.AppendLine("installed_utc=" + InstalledUtc);
                sb.AppendLine("source=" + (Source ?? ""));
                for (int i = 0; i < Files.Count; i++)
                {
                    sb.AppendLine("sha256=" + Files[i].Sha256 + " " + Files[i].RelativePath);
                }
                string tmp = Path.Combine(engineDir, FileName + ".tmp");
                File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
                File.Copy(tmp, Path.Combine(engineDir, FileName), true);
                File.Delete(tmp);
                return true;
            }
            catch (Exception ex)
            {
                error = "Не удалось записать engine-info.ini: " + ex.Message;
                return false;
            }
        }
    }
}
