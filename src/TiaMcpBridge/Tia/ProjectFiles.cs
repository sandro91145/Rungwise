using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// One spelling per project file (reviewer, 2026-12-07): pending changes, backups, the change log, known uses and saved
    /// logons belong to a project file, so its path is compared as written here. Case, a trailing separator and ".." go
    /// through GetFullPath; an 8.3 short name (C:\PROGRA~1\...) is expanded; a mapped network drive or a SUBST drive is
    /// replaced by what it points to (Z:\Line1 and \\server\share\Line1 are one file).
    /// </summary>
    internal static class ProjectFiles
    {
        /// <summary>Tests: what a drive letter ("Z:") points to, or null for a local drive. Default: Windows.</summary>
        internal static Func<string, string> DriveTarget = WindowsDriveTarget;

        public static bool Same(string a, string b) =>
            string.Equals(Canonical(a), Canonical(b), StringComparison.OrdinalIgnoreCase);

        public static string Canonical(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            string full;
            try { full = Path.GetFullPath(path.Trim()); }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { return path.Trim(); }
            full = full.TrimEnd('\\', '/');
            if (!OpennessLocator.IsWindows) return full;
            full = LongName(full);
            var drive = Regex.Match(full, @"^([A-Za-z]:)(\\.*)?$");
            if (drive.Success)
            {
                string target = null;
                try { target = DriveTarget(drive.Groups[1].Value.ToUpperInvariant()); }
                catch (Exception e) { Log.Warn("Could not resolve drive " + drive.Groups[1].Value + ": " + e.Message); }
                if (!string.IsNullOrEmpty(target)) full = target.TrimEnd('\\') + drive.Groups[2].Value;
            }
            return full;
        }

        /// <summary>
        /// The long form of every part that exists (GetLongPathName needs the file or folder to exist: for a file that does not
        /// exist yet, its folder is expanded and the name kept).
        /// </summary>
        static string LongName(string full)
        {
            if (full.IndexOf('~') < 0) return full;
            var existing = full;
            var rest = "";
            while (!string.IsNullOrEmpty(existing) && !File.Exists(existing) && !Directory.Exists(existing))
            {
                rest = "\\" + Path.GetFileName(existing) + rest;
                existing = Path.GetDirectoryName(existing);
            }
            if (string.IsNullOrEmpty(existing)) return full;
            var buffer = new StringBuilder(1024);
            var length = GetLongPathName(existing, buffer, buffer.Capacity);
            return length > 0 && length < buffer.Capacity ? buffer.ToString() + rest : full;
        }

        static string WindowsDriveTarget(string drive)
        {
            // a mapped network drive: \\server\share
            var unc = new StringBuilder(1024);
            var size = unc.Capacity;
            if (WNetGetConnection(drive, unc, ref size) == 0 && unc.Length > 0) return unc.ToString();
            // a SUBST drive: \??\C:\folder
            var device = new StringBuilder(1024);
            if (QueryDosDevice(drive, device, device.Capacity) > 0)
            {
                var target = device.ToString();
                if (target.StartsWith(@"\??\", StringComparison.Ordinal) && target.Length > 4) return target.Substring(4);
            }
            return null;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int GetLongPathName(string shortPath, StringBuilder longPath, int size);

        [DllImport("mpr.dll", CharSet = CharSet.Unicode)]
        static extern int WNetGetConnection(string localName, StringBuilder remoteName, ref int length);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern int QueryDosDevice(string deviceName, StringBuilder targetPath, int max);
    }
}
