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
            // TIA Portal puts the project into a folder of its own below the target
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
                    return (zip.Entries.Max(e => e.FullName.Length), zip.Entries.Sum(e => e.Length));
                }
            }
            catch (InvalidDataException e)
            {
                throw new UserError("'" + File.Name + "' is damaged or not a TIA Portal project archive: its list of files cannot be read (" + e.Message.Trim().TrimEnd('.') + "). Nothing was unpacked. " +
                                    "Perhaps it was not copied completely: compare its size with the original's.");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { throw new UserError("The archive cannot be read: " + Offline.PlainWords.Said(e).TrimEnd('.') + ". Nothing was unpacked."); }
        }

        /// <summary>After a failure: what is in the target, which was empty before. It is not deleted here; the user is told.</summary>
        public string LeftBehind()
        {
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
