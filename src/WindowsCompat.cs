using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace Zapret2Auto
{
    /// <summary>
    /// Operating-system capabilities used to choose the Windows 7-compatible Telegram proxy
    /// build and to keep the Go 1.27 WARP engine disabled on systems it does not support.
    /// The manifest declares Windows 7/8/8.1/10 supportedOS GUIDs, so Environment.OSVersion
    /// is not sufficient here: compatibility shims and the manifest-supportedOS layer can
    /// report a fake Windows 10 version (observed in the test Windows 7 VM). RtlGetVersion
    /// asks the NT kernel directly and returns 6.1.7601 on that same VM.
    /// </summary>
    internal static class WindowsCompat
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct OSVERSIONINFOEXW
        {
            public int dwOSVersionInfoSize;
            public int dwMajorVersion;
            public int dwMinorVersion;
            public int dwBuildNumber;
            public int dwPlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
            public string szCSDVersion;
            public short wServicePackMajor;
            public short wServicePackMinor;
            public short wSuiteMask;
            public byte wProductType;
            public byte wReserved;
        }

        [DllImport("ntdll.dll")]
        private static extern int RtlGetVersion(ref OSVERSIONINFOEXW info);

        private static Version DetectOsVersion()
        {
            Version kernel = null;
            Version rtl = null;
            try
            {
                OSVERSIONINFOEXW v = new OSVERSIONINFOEXW();
                v.dwOSVersionInfoSize = Marshal.SizeOf(typeof(OSVERSIONINFOEXW));
                if (RtlGetVersion(ref v) == 0 && v.dwMajorVersion > 0)
                    rtl = new Version(v.dwMajorVersion, v.dwMinorVersion, v.dwBuildNumber);
            }
            catch { }
            try
            {
                // Some Windows 7 compatibility shims (including the test VM's legacy hardware
                // kit) present a fake Windows 10 version to manifested apps, even through
                // RtlGetVersion. The kernel image's real file version bypasses that shim.
                string kernelPath = Path.Combine(Environment.SystemDirectory, "ntoskrnl.exe");
                FileVersionInfo fi = FileVersionInfo.GetVersionInfo(kernelPath);
                if (fi.ProductMajorPart > 0)
                    kernel = new Version(fi.ProductMajorPart, fi.ProductMinorPart, fi.ProductBuildPart);
            }
            catch { }
            if (kernel != null && kernel.Major < 10) return kernel;
            if (rtl != null) return rtl;
            if (kernel != null) return kernel;
            try { return Environment.OSVersion.Version; } catch { return new Version(0, 0); }
        }

        public static readonly Version OsVersion = DetectOsVersion();

        public static bool IsWindows7
        {
            get { return OsVersion.Major == 6 && OsVersion.Minor == 1; }
        }

        public static bool IsLegacyWindows
        {
            get { return OsVersion.Major < 6 || (OsVersion.Major == 6 && OsVersion.Minor <= 1); }
        }

        /// <summary>z2k-warpd is built with Go 1.27 and its PE subsystem is Windows 10.</summary>
        public static bool SupportsWarp
        {
            get { return OsVersion.Major >= 10; }
        }

        /// <summary>
        /// winws2 sandboxes itself by assigning its own Job Object. Windows 7 does not allow
        /// a process that is already in a job to join another one; nested jobs start in Win8.
        /// Our kill-on-close job must therefore not be used for winws2 on Windows 7.
        /// </summary>
        public static bool SupportsNestedJobs
        {
            get { return OsVersion.Major > 6 || (OsVersion.Major == 6 && OsVersion.Minor >= 2); }
        }

        public static string DisplayVersion
        {
            get { return OsVersion.ToString(); }
        }
    }
}
