using System;
using System.IO;
using System.Text;
using System.Threading;

namespace TiaMcpBridge
{
    /// <summary>
    /// Files in the data folder that more than one process writes: Claude Desktop starts more than one bridge, and the app
    /// runs next to them (reviewer, 2026-12-08: go through every such file). Three ways that lose nothing:
    /// <see cref="Append"/> for a log of lines, <see cref="Locked{T}"/> around a load-change-save, and
    /// <see cref="WriteWhole"/> so a reader never sees half a file.
    /// </summary>
    internal static class SharedFile
    {
        /// <summary>
        /// One process at a time (a named mutex per file), for the whole body. A bridge killed while holding it leaves an
        /// abandoned mutex, which counts as free; one that holds it longer than the wait is not waited for.
        /// </summary>
        public static T Locked<T>(string path, string kind, int waitMs, Func<T> body)
        {
            using (var mutex = new Mutex(false, Log.MutexName(path, kind)))
            {
                bool owned;
                try { owned = mutex.WaitOne(waitMs); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned) Log.Warn(Path.GetFileName(path) + ": another process holds it for more than " + waitMs / 1000.0 + " s; going on without waiting.");
                try { return body(); }
                finally { if (owned) mutex.ReleaseMutex(); }
            }
        }

        /// <summary>
        /// Adds a line at the end, one process at a time, sharing the file with readers and writers; a file over maxBytes is
        /// renamed to "&lt;name&gt;.1" first (the previous ".1" goes). File.AppendAllText does not share writing: with two
        /// bridges one of them lost its line with "being used by another process" (activity journal, VM, 2026-12-07).
        /// </summary>
        public static void Append(string path, string kind, string line, long maxBytes)
        {
            var bytes = new UTF8Encoding(false).GetBytes(line + "\n");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            Locked(path, kind, 2000, () =>
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > maxBytes)
                {
                    var old = path + ".1";
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(path, old);
                }
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        // no buffer: a disk that is full fails here, where the half line can still be taken away
                        using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, 1))
                        {
                            var end = stream.Seek(0, SeekOrigin.End);
                            try { Put(stream, path, bytes); }
                            // half a line at the end would swallow the next one too
                            catch { try { stream.SetLength(end); } catch { } throw; }
                        }
                        return true;
                    }
                    catch (IOException e) when (DiskRoom.IsFull(e)) { throw DiskRoom.Full(path, e); }
                    // an older bridge still opens it without sharing, for a moment
                    catch (IOException) when (attempt < 5) { Thread.Sleep(20 * attempt); }
                }
            });
        }

        /// <summary>Tests: how many bytes still fit on the disk a path is on (null: enough). The rest fails as Windows fails.</summary>
        internal static Func<string, int?> RoomForTest;

        static void Put(Stream stream, string path, byte[] bytes)
        {
            if (RoomForTest?.Invoke(path) is int fits && bytes.Length > fits)
            {
                stream.Write(bytes, 0, fits);
                throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
            }
            stream.Write(bytes, 0, bytes.Length);
        }

        /// <summary>A new file of its own name, whole or not at all: what a full disk cut off is taken away again.</summary>
        public static void WriteNew(string path, string text, Encoding encoding)
        {
            var start = encoding.GetPreamble();
            var body = encoding.GetBytes(text ?? "");
            var bytes = new byte[start.Length + body.Length];
            start.CopyTo(bytes, 0);
            body.CopyTo(bytes, start.Length);
            try { using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1)) Put(stream, path, bytes); }
            catch (Exception e)
            {
                try { File.Delete(path); } catch { }
                if (DiskRoom.IsFull(e)) throw DiskRoom.Full(path, e);
                throw;
            }
        }

        /// <summary>Two files that belong together: both have their room on the disk before the first one is replaced.</summary>
        public static void WriteBoth(string first, string firstText, string second, string secondText)
        {
            var encoding = new UTF8Encoding(false);
            var one = Prepare(first, firstText, encoding);
            string two;
            try { two = Prepare(second, secondText, encoding); }
            catch { try { File.Delete(one); } catch { } throw; }
            try { Place(one, first); }
            catch { try { File.Delete(two); } catch { } throw; }
            Place(two, second);
        }

        /// <summary>Writes a file so that a reader in another process sees either the old or the new content, never half of it.</summary>
        public static void WriteWhole(string path, string text) => WriteWhole(path, text, new UTF8Encoding(false));

        public static void WriteWhole(string path, string text, Encoding encoding) => Place(Prepare(path, text, encoding), path);

        /// <summary>The text in a temporary file next to its target; a half-written one is not left behind.</summary>
        static string Prepare(string path, string text, Encoding encoding)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            RemoveStaleTemps(path);
            var temp = Path.Combine(Path.GetDirectoryName(path), "~" + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
            WriteNew(temp, text, encoding);
            return temp;
        }

        static void Place(string temp, string path)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    MoveOver(temp, path);
                    return;
                }
                // an older bridge or app reading it without sharing: it holds the file only for a moment
                catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && attempt < 200) { Thread.Sleep(10); }
                catch { try { File.Delete(temp); } catch { } throw; }
            }
        }

        /// <summary>Temporary files of this file left by a bridge killed between writing and moving (older than a minute, so not another
        /// writer's file in flight).</summary>
        internal static void RemoveStaleTemps(string path)
        {
            try
            {
                foreach (var old in new DirectoryInfo(Path.GetDirectoryName(path)).EnumerateFiles("~" + Path.GetFileName(path) + ".*.tmp"))
                    if (old.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-1))
                        try { old.Delete(); } catch { /* another process has it: next time */ }
            }
            catch { /* the folder cannot be listed: nothing to clean */ }
        }

        /// <summary>
        /// Renames over the target in one step (NTFS), so the name never points to nothing. File.Replace is not: a reader saw
        /// the file missing or locked in between.
        /// </summary>
        static void MoveOver(string from, string to)
        {
#if NETFRAMEWORK
            if (!MoveFileEx(from, to, 0x1 | 0x8))                                  // MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH
            {
                var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                throw new IOException(new System.ComponentModel.Win32Exception(error).Message + " (" + to + ")", error);
            }
#else
            File.Move(from, to, overwrite: true);
#endif
        }

#if NETFRAMEWORK
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string existingFileName, string newFileName, int flags);
#endif

        /// <summary>Reads a file without keeping another process from replacing it meanwhile.</summary>
        public static string ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
        }
    }
}
