using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using TiaMcpBridge.Setup;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// The button "Clean up old backups" in the dashboard (the owner, 2026-12-29). Never automatic and not a tool for Claude: only a person's click deletes.
    /// Per project file, PLC and block: everything of the last 30 days stays, and of the older ones the newest 20. So the newest backup of a block always stays,
    /// also when the block is gone. What a pending change or an undo still needs stays too.
    /// </summary>
    internal static class BackupCleanup
    {
        public const int KeepDays = 30, KeepOlder = 20;

        internal sealed class Plan
        {
            /// <summary>What would be deleted, oldest first. Making a plan deletes nothing.</summary>
            public List<Backups.Entry> Go = new List<Backups.Entry>();
            public long GoBytes;
            public int StayCount;
            /// <summary>Everything that is left in the backup folders, also what is not a backup in the list (the last imported versions).</summary>
            public long StayBytes;
        }

        internal sealed class Result
        {
            public int Deleted;
            public long Bytes;
            /// <summary>What was shown and is still there, each with the reason.</summary>
            public List<string> Skipped = new List<string>();
        }

        /// <summary>The rule alone, without any file: which of these backups may go, oldest first.</summary>
        public static List<Backups.Entry> Choose(IEnumerable<Backups.Entry> backups, ISet<string> needed, DateTime now)
        {
            var from = now.AddDays(-KeepDays);
            return backups
                // copies of a project share its name, and a tag table can be called like a block. A backup without the project file (before 2026-12-07) is a group of its own: more stays
                .GroupBy(b => string.Join("\n", b.Project, b.ProjectPath, b.Plc, b.Kind, b.Block), StringComparer.OrdinalIgnoreCase)
                .SelectMany(g => g.Where(b => b.Created < from)                                   // a date in the future (the clock was set back) is not old
                                  .OrderByDescending(b => b.Created).ThenByDescending(b => b.Id, StringComparer.Ordinal).Skip(KeepOlder))
                .Where(b => !needed.Contains(b.Id))
                .OrderBy(b => b.Created).ThenBy(b => b.Id, StringComparer.Ordinal).ToList();
        }

        public static Plan Make(DateTime? now = null)
        {
            var all = Backups.List(null, null, null);
            var roots = Backups.SearchRoots();
            var plan = new Plan { Go = Choose(all.Where(b => IsOurs(b, roots)), Needed(), now ?? DateTime.Now) };
            plan.GoBytes = plan.Go.Sum(Size);
            plan.StayCount = all.Count - plan.Go.Count;
            plan.StayBytes = Math.Max(0, Backups.FolderSize() - plan.GoBytes);
            return plan;
        }

        /// <summary>
        /// Deletes what was shown, and of that only what the rule still lets go now: another bridge may have made backups or staged a restore since.
        /// What became old enough in the meantime was not shown, so it stays. A file that cannot be deleted is named, and the rest goes on.
        /// </summary>
        public static Result Delete(Plan shown, DateTime? now = null)
        {
            var still = new HashSet<string>(Make(now).Go.Select(b => b.XmlPath), StringComparer.OrdinalIgnoreCase);
            var result = new Result();
            foreach (var b in shown.Go)
            {
                var name = b.Block + " from " + b.Created.ToString("yyyy-MM-dd HH:mm:ss");
                if (!still.Contains(b.XmlPath))
                {
                    result.Skipped.Add(name + ": " + (File.Exists(b.XmlPath) ? "it is needed now, so it stays" : "it was gone already"));
                    continue;
                }
                var json = Path.ChangeExtension(b.XmlPath, ".json");
                try
                {
                    var size = Size(b);
                    // both or none: half a backup is not listed and would lie there for ever
                    foreach (var file in new[] { b.XmlPath, json })
                        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    Backups.Delete(b);
                    result.Deleted++;
                    result.Bytes += size;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    result.Skipped.Add(name + ": " + e.Message);
                }
            }
            Log.Info("Clean-up of old backups (asked for in the dashboard): " + result.Deleted + " deleted, " + Backups.SizeText(result.Bytes) + "; " + result.Skipped.Count + " skipped" +
                     (result.Skipped.Count > 0 ? ": " + string.Join("; ", result.Skipped.Take(20)) : "") + ".");
            return result;
        }

        static long Size(Backups.Entry b)
        {
            long total = 0;
            foreach (var file in new[] { b.XmlPath, Path.ChangeExtension(b.XmlPath, ".json") })
                try { total += new FileInfo(file).Length; } catch (IOException) { }
            return total;
        }

        // ------------------------------------------------------------- only what Rungwise wrote, and only inside its folder

        static readonly Regex OurId = new Regex(@"^\d{8}-\d{6}-\d{3}_", RegexOptions.CultureInvariant);
        static readonly string[] Formats = { "xml", "scl", "db", "udt", "awl" };

        /// <summary>&lt;root&gt;\&lt;project&gt;\&lt;PLC&gt;\&lt;id&gt;.json with its file, named as the bridge names them, and no link on the way.</summary>
        internal static bool IsOurs(Backups.Entry b, IEnumerable<string> roots)
        {
            try
            {
                if (b.Id == null || !OurId.IsMatch(b.Id) || string.IsNullOrEmpty(b.Block) || b.Created.Year < 2000) return false;
                if (!Formats.Contains(string.IsNullOrEmpty(b.Format) ? "xml" : b.Format, StringComparer.OrdinalIgnoreCase)) return false;
                var file = Path.GetFullPath(b.XmlPath);
                if (!string.Equals(Path.GetFileNameWithoutExtension(file), b.Id, StringComparison.OrdinalIgnoreCase)) return false;
                var plc = Path.GetDirectoryName(file);
                var project = Path.GetDirectoryName(plc);
                var root = Path.GetDirectoryName(project);
                if (root == null || !roots.Any(r => string.Equals(Path.GetFullPath(r).TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))) return false;
                return new[] { project, plc, file, Path.ChangeExtension(file, ".json") }.All(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is NotSupportedException) { return false; }
        }

        // ------------------------------------------------------------- what is still needed

        static ISet<string> Needed()
        {
            var settings = SetupSettings.Load();
            return Needed(Staging.Roots(), new[] { ChangeLog.FilePath }.Concat(ChangeLog.Files()), settings.ChangesSince ?? DateTime.Now.AddHours(-12), settings.SeenChanges);
        }

        /// <summary>
        /// The backups a staged restore would put back (also a failed one, and an applied one that is not known to be saved: it may wait again), and the ones
        /// "Compare with before" shows for changes not marked as seen. A file that cannot be opened stops the clean-up: nobody knows what it needs.
        /// </summary>
        internal static ISet<string> Needed(IEnumerable<string> stagingRoots, IEnumerable<string> changeLogs, DateTime since, IDictionary<string, DateTime> seen)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in stagingRoots.Where(Directory.Exists).SelectMany(r => Directory.GetFiles(r, "*.json")))
            {
                var text = ReadOrStop(file);
                if (text == null) continue;
                try
                {
                    var item = JsonSerializer.Deserialize<Staging.Item>(text);
                    if (item?.Backup != null && item.Status != Staging.States.Discarded && !(item.Status == Staging.States.Applied && item.Saved != null)) ids.Add(item.Backup);
                }
                catch (JsonException)
                {
                    foreach (Match m in Regex.Matches(text, "\"backup\"\\s*:\\s*\"([^\"]+)\"")) ids.Add(Regex.Unescape(m.Groups[1].Value));   // half a file: what it names stays
                }
            }
            var logs = changeLogs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var log in logs.SelectMany(l => new[] { l + ".1", l })) ReadOrStop(log);      // ChangeLog.Read passes over one it cannot open
            foreach (var change in ChangeLog.Read(logs, since))
                if (change.Backup != null && (seen == null || !seen.TryGetValue(change.Key, out var until) || change.Time > until)) ids.Add(change.Backup);
            return ids;
        }

        static string ReadOrStop(string file)
        {
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
            }
            catch (Exception e) when (e is FileNotFoundException || e is DirectoryNotFoundException) { return null; }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new UserError("Nothing was deleted: " + file + " cannot be read (" + e.Message + "), so it is not known which backups are still needed. Try again in a moment.");
            }
        }
    }
}
