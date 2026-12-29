using System;
using System.IO;

namespace TiaMcpBridge
{
    /// <summary>
    /// The disk is full (batch 3, item 10): told from every other failure, and said with what to do. A full disk is no reason to go on
    /// without a backup, so nothing falls back to a smaller copy or offers allow_without_backup for it.
    /// </summary>
    internal static class DiskRoom
    {
        /// <summary>Less than this left after TIA Portal wrote a file: the file may be cut, so it is not used.</summary>
        const long TooLittle = 1024 * 1024;

        /// <summary>Tests: the free bytes of the disk a path is on.</summary>
        internal static Func<string, long?> FreeForTest;

        /// <summary>Windows' disk full (112), disk full for a handle (39) or quota used up (1295), also inside another exception.</summary>
        public static bool IsFull(Exception e)
        {
            for (; e != null; e = e.InnerException)
                if (e is IOException && unchecked((uint)e.HResult) is uint code && (code == 0x80070070 || code == 0x80070027 || code == 0x8007050F)) return true;
            return false;
        }

        /// <summary>Free bytes for this user (a quota counts), or null when Windows does not say (a network path).</summary>
        internal static long? Free(string path)
        {
            if (FreeForTest != null) return FreeForTest(path);
            try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))).AvailableFreeSpace; }
            catch { return null; }
        }

        public static IOException Full(string path, Exception inner = null)
        {
            var folder = Path.GetDirectoryName(path);
            string drive = null;
            try { drive = Path.GetPathRoot(Path.GetFullPath(path)).TrimEnd('\\', '/'); } catch { /* said without it */ }
            return new IOException("there is no room left on the disk" + (string.IsNullOrEmpty(drive) ? "" : " " + drive) + " for a file in " + folder +
                                   ". Free some space there, then try again", unchecked((int)0x80070070)) { Source = inner?.Source };
        }

        /// <summary>Runs a call in which TIA Portal writes this file. With the disk full it fails with an error of its own or may leave half a file: both are said as a full disk.</summary>
        public static void Written(string path, Action write)
        {
            try { write(); }
            catch (Exception e) when (!(e is Tia.LateBindingException) && (IsFull(e) || Free(path) < TooLittle)) { Log.Warn("No room for " + path + ": " + e.Message); throw Full(path, e); }
            if (Free(path) < TooLittle) throw Full(path);
        }
    }
}
