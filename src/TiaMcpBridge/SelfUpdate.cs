using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace TiaMcpBridge
{
    /// <summary>
    /// A bridge that keeps running after an update (Claude Desktop not restarted): its program file was moved aside and a new
    /// one copied in. When it attaches, TIA Portal asks for Openness access for a program nobody should allow, and may write an
    /// allow-list entry for it (VM, 2026-12-07). So before each attach the file now at the start path is compared with the one
    /// the bridge was started from; a different one means it was updated while running, and the bridge no longer attaches
    /// (reviewer, 2026-12-08). Not the process's image path: Windows may keep reporting the name the exe was loaded from.
    /// </summary>
    internal static class SelfUpdate
    {
        static string path;
        static long length;
        static DateTime written;
        static byte[] hash;

        /// <summary>The program file this bridge was started from (null: not checked, e.g. in tests that do not set it).</summary>
        public static string StartPath => path;

        /// <summary>Remembers the program file as it is when the bridge starts.</summary>
        public static void Remember(string programFile)
        {
            path = null;
            if (string.IsNullOrEmpty(programFile) || !File.Exists(programFile)) return;
            var info = new FileInfo(programFile);
            length = info.Length;
            written = info.LastWriteTimeUtc;
            hash = Hash(programFile);
            path = programFile;
        }

        public static void Forget() => path = null;

        /// <summary>Why this bridge must not attach to TIA Portal any more, or null when its program file is unchanged.</summary>
        public static string Replaced()
        {
            if (path == null) return null;
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return Message("was removed (" + path + ")");
                if (info.Length == length && info.LastWriteTimeUtc == written) return null;
                if (Hash(path).SequenceEqual(hash)) return null;   // copied again, same program
                return Message("is now another version (" + path + ")");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                // an install is copying the new program in right now: that is the moment the check exists for (reviewer,
                // 2026-12-08), so it refuses like every other guard instead of letting the attach through
                return BeingReplaced;
            }
        }

        /// <summary>The program file changed and cannot be read: an install is copying it.</summary>
        internal const string BeingReplaced =
            "The bridge is being updated: its program file is being replaced at this moment, so it does not connect to TIA Portal. Nothing was changed in TIA Portal. " +
            "Try again in a moment; if this stays, restart Claude Desktop (right-click its tray icon > Quit, then start it again), " +
            "type /mcp in Claude Code to reconnect, or close and reopen the TIA MCP Bridge app.";

        internal static string Message(string what) =>
            "This bridge was updated while it was running: its program file " + what + ". It no longer connects to TIA Portal, " +
            "so that TIA Portal does not ask for Openness access for the old program. Nothing was changed in TIA Portal. Restart Claude Desktop (right-click its tray " +
            "icon > Quit, then start it again), type /mcp in Claude Code to reconnect, or close and reopen the TIA MCP Bridge app.";

        static byte[] Hash(string file)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return sha.ComputeHash(stream);
        }
    }
}
