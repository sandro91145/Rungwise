using System;
using System.IO;
using System.Text;
using System.Threading;

namespace TiaMcpBridge
{
    /// <summary>
    /// Logging goes to stderr (stdout is reserved for the MCP protocol) and optionally to a file.
    /// </summary>
    internal static class Log
    {
        static readonly object Gate = new object();
        /// <summary>Process id on every line: Claude Desktop can run several bridges at once (chat and agent mode) that share one log.</summary>
        static readonly string Pid = "#" + System.Diagnostics.Process.GetCurrentProcess().Id;
        static readonly Encoding Utf8 = new UTF8Encoding(false);
        static FileStream stream;
        static string filePath;
        static Mutex shared;
        static long sinceCheck;

        /// <summary>
        /// Above this size the log is renamed to bridge.log.1 (one old file is kept) and a new one is started, like the activity
        /// journal: with --log a bridge writes about 200 KB an hour of steady work, and the file grew without limit.
        /// </summary>
        internal static long MaxBytes { get; set; } = 5 * 1024 * 1024;
        const long CheckEvery = 64 * 1024;

        public static void Init(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                lock (Gate)
                {
                    Close();
                    filePath = Path.GetFullPath(path);
                    shared = new Mutex(false, MutexName(filePath));
                    var owned = Take();
                    try
                    {
                        if (File.Exists(filePath) && new FileInfo(filePath).Length > MaxBytes) Roll(-1);
                        Open();
                    }
                    finally { if (owned) shared.ReleaseMutex(); }
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine("Could not open log file '" + path + "': " + e.Message);
            }
        }

        /// <summary>Tests only: stop writing to the file.</summary>
        internal static void Close()
        {
            try { stream?.Dispose(); } catch { /* ignore */ }
            try { shared?.Dispose(); } catch { /* ignore */ }
            stream = null;
            shared = null;
            filePath = null;
        }

        static void Open()
        {
            // shared, so a second bridge (e.g. while Claude Desktop restarts it) and the dashboard can still write / read it;
            // Delete sharing lets another bridge rename the file when it rolls it over
            stream = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            sinceCheck = 0;
        }

        /// <summary>The log's mutex, shared by every bridge writing the file. False when it could not be had in time.</summary>
        static bool Take()
        {
            try { return shared.WaitOne(1000); }
            catch (AbandonedMutexException) { return true; }    // a bridge was killed while writing: the file is still fine
        }

        /// <summary>Under Gate and the mutex, after writing: roll the file over when it is too big. Several bridges share it.</summary>
        static void RollIfBig()
        {
            if (sinceCheck < CheckEvery) return;
            sinceCheck = 0;
            var mine = stream.Length;                 // the size of the file this process writes to, whatever its name is now
            if (mine <= MaxBytes) return;
            stream.Dispose();
            stream = null;
            Roll(mine);
            Open();
        }

        /// <summary>The same for every bridge writing this file (string.GetHashCode differs between .NET 8 processes).</summary>
        internal static string MutexName(string path, string kind = "Log")
        {
            var name = path.ToUpperInvariant().Replace('\\', '_').Replace('/', '_').Replace(':', '_');
            if (name.Length > 200) name = name.Substring(name.Length - 200);
            return @"Local\TiaMcpBridge." + kind + "." + name;
        }

        /// <summary>
        /// Renames the log to .1. With <paramref name="mine"/> the size of the file this process wrote to: when the file at the
        /// path is smaller, another bridge already rolled it over, and this one just opens the new file.
        /// </summary>
        static void Roll(long mine)
        {
            try
            {
                var current = new FileInfo(filePath);
                if (mine >= 0 && (!current.Exists || current.Length < mine)) return;
                var old = filePath + ".1";
                if (File.Exists(old)) File.Delete(old);
                File.Move(filePath, old);
            }
            catch (Exception e) { Console.Error.WriteLine("Could not roll over the log file: " + e.Message); }
        }

        public static void Info(string message) => Write("INFO", message);
        public static void Warn(string message) => Write("WARN", message);
        public static void Error(string message) => Write("ERROR", message);

        static void Write(string level, string message)
        {
            var line = DateTime.Now.ToString("HH:mm:ss.fff") + " [" + level + "] " + Pid + " " + message;
            lock (Gate)
            {
                try { Console.Error.WriteLine(line); } catch { /* stderr closed */ }
                if (stream == null) return;
                var owned = false;
                try
                {
                    owned = Take();
                    // FileMode.Append moves to the end only when the file is opened: with two bridges each wrote at its own
                    // position, over the other's lines (the VM's shared log kept 182 of ~920 lines of one bridge). So: to the
                    // end, then the whole line in one write, while no other bridge writes.
                    var bytes = Utf8.GetBytes(line + Environment.NewLine);
                    stream.Seek(0, SeekOrigin.End);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush();
                    sinceCheck += bytes.Length;
                    RollIfBig();
                }
                catch { /* ignore */ }
                finally { if (owned) try { shared.ReleaseMutex(); } catch { /* ignore */ } }
            }
        }
    }

    /// <summary>An error caused by the request or the TIA project state; reported to the AI without a stack trace.</summary>
    internal sealed class UserError : Exception
    {
        public object Details { get; }

        /// <summary>The message says itself what became of the project, and that was looked at: it is right also after TIA Portal was asked to change something.</summary>
        public bool ProjectChecked { get; set; }

        /// <summary>A block was left unread because it is not compiled: why, in words that fit every such block (null otherwise).</summary>
        public string Uncompiled { get; set; }

        /// <summary>Refused before anything was changed, only because the disk is full: with room again the same call works.</summary>
        public bool NoRoom { get; set; }

        public UserError(string message, object details = null) : base(message)
        {
            Details = details;
        }
    }

    /// <summary>
    /// Work in small steps for the thread that talks to TIA Portal, done only while no call waits for it (Openness is not thread-safe, so
    /// there is no second thread for it). A step answers whether there is more. Set and run on that thread only.
    /// </summary>
    internal static class IdleWork
    {
        internal static Func<bool> Next;

        /// <summary>One step; an error ends the work.</summary>
        public static void Step()
        {
            var step = Next;
            var more = false;
            try { more = step != null && step(); }
            finally { if (!more && Next == step) Next = null; }
        }
    }

    /// <summary>What a long action is doing right now (shown by tia_status while it runs).</summary>
    internal static class JobProgress
    {
        static volatile string current;
        public static string Current => current;

        public static void Set(string text)
        {
            current = text;
            if (text != null) Log.Info(text);
            Seen?.Invoke(text);
        }

        /// <summary>Tests: sees every text as it is set.</summary>
        internal static Action<string> Seen;

        /// <summary>Puts back an earlier text without logging it again.</summary>
        public static void Restore(string text) => current = text;
    }
}
