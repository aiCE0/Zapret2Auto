using System;

namespace Zapret2Auto
{
    internal static class AppInfo
    {
        public const string AppVersion = "5.0.1";
        public const string ProductName = "Zapret2 Auto";
        public const string UserAgent = "Zapret2Auto/" + AppVersion;
    }

    /// <summary>Small numeric dotted-version comparator, enough for zapret2 tags such as v1.0.9 / v1.0.10.</summary>
    internal static class VersionUtil
    {
        public static bool TryNormalize(string raw, out string normalized)
        {
            normalized = null;
            if (String.IsNullOrEmpty(raw)) return false;
            string s = raw.Trim();
            if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V')) s = s.Substring(1);
            int suffix = s.IndexOfAny(new char[] { '-', '+', ' ' });
            if (suffix >= 0) s = s.Substring(0, suffix);
            if (s.Length == 0 || s.Length > 32) return false;
            string[] parts = s.Split('.');
            if (parts.Length < 1 || parts.Length > 4) return false;
            int[] nums = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length == 0 || parts[i].Length > 9) return false;
                for (int j = 0; j < parts[i].Length; j++)
                {
                    if (parts[i][j] < '0' || parts[i][j] > '9') return false;
                }
                int n;
                if (!Int32.TryParse(parts[i], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out n)) return false;
                nums[i] = n;
            }
            normalized = String.Join(".", Array.ConvertAll(nums, delegate(int n) { return n.ToString(System.Globalization.CultureInfo.InvariantCulture); }));
            return true;
        }

        private static int[] ParseParts(string normalized)
        {
            string[] pieces = normalized.Split('.');
            int[] parts = new int[4];
            for (int i = 0; i < pieces.Length && i < 4; i++)
            {
                Int32.TryParse(pieces[i], System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture, out parts[i]);
            }
            return parts;
        }

        /// <summary>Returns &gt;0 if a is newer than b, &lt;0 if older, 0 if equal. Arguments must be normalized.</summary>
        public static int CompareNormalized(string a, string b)
        {
            int[] pa = ParseParts(a);
            int[] pb = ParseParts(b);
            for (int i = 0; i < 4; i++)
            {
                if (pa[i] > pb[i]) return 1;
                if (pa[i] < pb[i]) return -1;
            }
            return 0;
        }

        public static string Display(string normalized)
        {
            return String.IsNullOrEmpty(normalized) ? "—" : "v" + normalized;
        }

        public static bool IsSafeTag(string tag)
        {
            if (String.IsNullOrEmpty(tag) || tag.Length > 64) return false;
            for (int i = 0; i < tag.Length; i++)
            {
                char c = tag[i];
                bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') ||
                          c == '.' || c == '_' || c == '-';
                if (!ok) return false;
            }
            if (tag == "." || tag == ".." || tag.IndexOf("..", StringComparison.Ordinal) >= 0) return false;
            return true;
        }
    }
}
