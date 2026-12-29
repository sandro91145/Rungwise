using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// A project archive (.zap17 ... .zap21) and the folder it is to be unpacked into. Everything that can be known beforehand is checked
    /// before TIA Portal is asked: it unpacks for minutes and leaves what it has written so far when it fails. The archive is only read.
    /// </summary>
    internal sealed class ProjectArchive
    {
        public readonly FileInfo File;
        public readonly DirectoryInfo Target;
        public readonly int? Major;
        int files;   // in the archive

        /// <summary>Windows' limit for a path, which TIA Portal keeps to.</summary>
        const int LongestPath = 259;
        /// <summary>Left free next to the unpacked project: TIA Portal writes more while it opens it.</summary>
        const long Spare = 500L * 1024 * 1024;

        public static bool Is(string path) => MajorOf(path) != null;

        public static int? MajorOf(string path)
        {
            var m = Regex.Match(Path.GetExtension(path ?? ""), @"^\.zap(\d+)$", RegexOptions.IgnoreCase);
            return m.Success ? int.Parse(m.Groups[1].Value) : (int?)null;
        }

        /// <summary>Refuses, with what to do, whatever would fail or mix with other files later.</summary>
        public ProjectArchive(FileInfo archive, string target)
        {
            File = archive;
            Major = MajorOf(archive.Name);
            const string nothing = " Nothing was unpacked.";
            if (string.IsNullOrWhiteSpace(target))
                throw new UserError("'" + archive.Name + "' is a TIA Portal project archive: it has to be unpacked into a folder first. Ask the user for a new or empty folder and call " +
                                    "again with retrieve_to='<that folder>' (or, in TIA Portal: Project > Retrieve). The archive itself is not changed.");
            target = target.Trim().Trim('"');
            string full;
            try { full = Path.GetFullPath(target); }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { throw new UserError("retrieve_to is not a folder path: " + target + "." + nothing); }
            if (!Regex.IsMatch(target, @"^([A-Za-z]:[\\/]|\\\\|/)")) throw new UserError("retrieve_to must be a full path, e.g. C:\\Projects\\Line1_Retrieved, not '" + target + "'." + nothing);
            Target = new DirectoryInfo(full);
            if (System.IO.File.Exists(full)) throw new UserError("retrieve_to names a file, not a folder: " + full + "." + nothing);
            if (Target.Exists && Target.EnumerateFileSystemInfos().Any())
                throw new UserError("The folder " + full + " is not empty, and an archive is only unpacked into a new or empty one, so that it never mixes with other files." + nothing + " Ask the user for another folder.");

            var (longest, size) = Contents();
            // TIA Portal puts the project into a folder of its own below the target, with the name the project had when it was archived
            // (V20, 2026-12-29). The archive does not tell that name; its own name is the best guess
            var length = full.TrimEnd('\\', '/').Length + 1 + Path.GetFileNameWithoutExtension(archive.Name).Length + 1 + longest;
            if (length > LongestPath)
                throw new UserError("The path " + full + " is too long for this archive: its longest file would get " + length + " characters, and Windows allows " + LongestPath + "." + nothing +
                                    " Choose a folder whose path is at least " + (length - LongestPath) + " characters shorter, e.g. C:\\Projects\\P1.");
            if (DiskRoom.Free(full) is long free && free < size + Spare)
                throw new UserError("There is not enough room on the disk for this archive: unpacked it takes " + Megabytes(size) + ", plus " + Megabytes(Spare) + " that TIA Portal needs to work with it, and " +
                                    Megabytes(free) + " are free in " + Path.GetPathRoot(full) + "." + nothing) { NoRoom = true };
        }

        static string Megabytes(long bytes) => (bytes + 1024 * 1024 - 1) / (1024 * 1024) + " MB";

        /// <summary>The longest path inside and the unpacked size, from the archive's list of files (nothing is unpacked).</summary>
        (int longest, long size) Contents()
        {
            try
            {
                using (var stream = new FileStream(File.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    if (zip.Entries.Count == 0) throw new InvalidDataException("no files in it");
                    files = zip.Entries.Count(e => !e.FullName.EndsWith("/", StringComparison.Ordinal) && !e.FullName.EndsWith("\\", StringComparison.Ordinal));
                    return (zip.Entries.Max(e => e.FullName.Length), zip.Entries.Sum(e => e.Length));
                }
            }
            catch (InvalidDataException e)
            {
                Log.Warn("Archive not read: " + e.Message);
                throw new UserError("'" + File.Name + "' is damaged or not a TIA Portal project archive: its list of files cannot be read. Nothing was unpacked. " +
                                    "Perhaps it was not copied completely: compare its size with the original's.");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { throw new UserError("The archive cannot be read: " + Offline.PlainWords.Said(e).TrimEnd('.') + ". Nothing was unpacked."); }
        }

        /// <summary>
        /// Reads every file in the archive and compares it with its checksum. TIA Portal does not (V20, 2026-12-29): an archive with 400 changed
        /// bytes in the project's data was unpacked and opened without a word.
        /// </summary>
        public void Verify()
        {
            JobProgress.Set("Checking that " + File.Name + " is not damaged");
            var name = "";
            try
            {
                using (var stream = new FileStream(File.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    var buffer = new byte[81920];
                    foreach (var entry in zip.Entries)
                    {
                        name = entry.FullName;
                        var crc = 0xFFFFFFFFu;
                        long length = 0;
                        using (var from = entry.Open())
                            for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0; length += n)
                                for (var i = 0; i < n; i++) crc = Table[(crc ^ buffer[i]) & 0xFF] ^ (crc >> 8);
                        if (length != entry.Length || ~crc != Expected(entry)) throw new InvalidDataException("checksum");
                    }
                }
            }
            catch (InvalidDataException)
            {
                throw new UserError("'" + File.Name + "' is damaged: '" + name + "' in it is not as it was archived. Nothing was unpacked: TIA Portal would open such a project without a word. " +
                                    "Copy the archive again from where it came from, or use another one.");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { throw new UserError("The archive cannot be read: " + Offline.PlainWords.Said(e).TrimEnd('.') + ". Nothing was unpacked."); }
        }

        static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
        {
            var c = (uint)n;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            return c;
        }).ToArray();

        /// <summary>The checksum in the archive's list: public in .NET, a private field in the .NET Framework.</summary>
        static uint Expected(ZipArchiveEntry entry) => (uint)(typeof(ZipArchiveEntry).GetProperty("Crc32")?.GetValue(entry)
            ?? typeof(ZipArchiveEntry).GetField("_crc32", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(entry));

        /// <summary>The project file in the target when every file of the archive is there, else null.</summary>
        public FileInfo Unpacked()
        {
            try
            {
                Target.Refresh();
                if (!Target.Exists || Target.EnumerateFiles("*", SearchOption.AllDirectories).Count() < files) return null;
                var found = Target.EnumerateDirectories().SelectMany(d => d.EnumerateFiles("*.ap*")).Where(f => Regex.IsMatch(f.Extension, @"^\.ap\d+$", RegexOptions.IgnoreCase)).ToList();
                // made again from the full path: in the .NET Framework a listed file calls itself by its bare name, and TIA Portal
                // then refuses it ("The argument 'path' cannot be a relative path", V20, 2026-12-29)
                return found.Count == 1 ? new FileInfo(found[0].FullName) : null;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        /// <summary>After a failure: what is in the target, which was empty before. It is not deleted here; the user is told.</summary>
        public string LeftBehind()
        {
            if (Unpacked() is FileInfo project) return " The project was unpacked completely: next time open " + project.FullName + ", not the archive.";
            try
            {
                Target.Refresh();
                var files = Target.Exists ? Target.EnumerateFiles("*", SearchOption.AllDirectories).Count() : 0;
                return files == 0 ? "" : " " + Target.FullName + " now holds an incomplete project (" + files + " files), all from this attempt: it cannot be used. Delete it, or name another folder for the next try.";
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return " Look into " + Target.FullName + " before trying again: it may hold an incomplete project."; }
        }
    }
}
