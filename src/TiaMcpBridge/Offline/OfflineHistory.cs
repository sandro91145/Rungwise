using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// The change history of a PLC on the office PC (backlog item 16): offline_file_export keeps a checked copy of each export, offline_history says what
    /// changed since the one before and when a block last changed. Folders and small text files only: no service, no connection, nothing on the plant.
    ///   history\TIA-export-history.txt        what this folder is; without it a folder that is not empty is refused
    ///   history\PLC_1\2026-12-29_0612\        the copy, as TIA Portal exported it: any offline tool opens it
    ///   history\PLC_1\2026-12-29_0612.json    its record, written last: a copy without one was never finished and does not count
    /// </summary>
    internal static class OfflineHistory
    {
        public const string Marker = "TIA-export-history.txt";
        const string Stamp = "yyyy-MM-dd_HHmm", Said = "yyyy-MM-dd HH:mm", Temp = ".filing-";
        const int MostRows = 200;

        /// <summary>Tests: how long a second person waits for the first.</summary>
        internal static TimeSpan LockWait = TimeSpan.FromSeconds(30);

        /// <summary>One filed export, as its record says.</summary>
        sealed class Filed
        {
            public string Name, Folder, Plc, Source, Hash, Incomplete, Against;
            public DateTime Exported, At;
            /// <summary>The newest file's own date, also when the user gave another day: the same folder filed again is known by it.</summary>
            public string Newest;
            public int Files;
            public long Bytes;
            /// <summary>Objects may be missing from it that nobody deleted: files that could not be read, no blocks, or only a part of the PLC.</summary>
            public bool MayLack;
            /// <summary>Blocks its code names that are not in it: not there is not "deleted" for these.</summary>
            public HashSet<string> Named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, Thing> Things = new Dictionary<string, Thing>(StringComparer.Ordinal);
            public List<Step> Steps;
            OfflineExport read;
            /// <summary>Read without opening it: the user's list of open exports stays as it is.</summary>
            public OfflineExport Export => read ?? (read = OfflineExport.Read(Folder));
            public string Date => Exported.ToString(Said, CultureInfo.InvariantCulture);
        }

        sealed class Thing { public string Name, Type; public bool Safety; }

        /// <summary>What a compare with the export before found for one object that is in both.</summary>
        sealed class Step { public string Key, Change; public bool TextsOnly; }

        sealed class Event { public Filed In; public string What, Change; public Filed Before; public bool Counts; }

        static string Key(OfflineItem i) => Key(i.IsTagTable ? "t" : i.IsDataType ? "d" : "b", i.Name);
        static string Key(string kind, string name) => kind + "|" + name.ToLowerInvariant();

        // ---------------------------------------------------------------- filing

        public static Dictionary<string, object> File(string exportName, string plcName, string history, string filedAs, string date, bool complete)
        {
            var export = OfflineExports.FindOrOpen(exportName);
            var plc = OfflineExports.ResolvePlc(export, plcName);
            var root = Root(history, create: false);
            if (Inside(root, export.Folder) || Inside(export.Folder, root))
                throw new UserError("The history must be a folder of its own, not in the export folder and not around it: " + root + " and " + export.Folder + ".");
            var name = (string.IsNullOrWhiteSpace(filedAs) ? plc : filedAs).Trim();
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.StartsWith(".", StringComparison.Ordinal) || name.EndsWith(".", StringComparison.Ordinal))
                throw new UserError("'" + name + "' cannot be a folder's name: give another name for this PLC with 'as'.");
            var exported = DateOf(export, plc, date);
            var files = FilesOf(export, plc);
            Root(history, create: true);
            var folder = Path.Combine(root, name);
            Directory.CreateDirectory(OfflineExport.Io(folder));
            using (Locked(folder))
            {
                var all = Read(folder, out _);
                var hash = HashOf(files.Select(f => (f.from, f.to)), "Reading the export");
                // the same content is not enough: a PLC put back to an older state has the files of that older export again
                var newest = NewestOf(export, plc).ToString("s", CultureInfo.InvariantCulture);
                var older = all.LastOrDefault(f => f.Exported <= exported);
                var newer = all.FirstOrDefault(f => f.Exported > exported);
                var same = all.Where(f => f.Hash == hash).ToList();
                var twice = same.FirstOrDefault(f => f == older || f == newer || f.Date == exported.ToString(Said, CultureInfo.InvariantCulture) || string.IsNullOrWhiteSpace(date) && f.Newest == newest);
                if (twice != null)
                    return new Dictionary<string, object>
                    {
                        ["result"] = "Already in the history: the same files were filed on " + twice.At.ToString(Said, CultureInfo.InvariantCulture) + " as the export of " + twice.Date + ". Nothing was added.",
                        ["plc"] = name, ["exported"] = twice.Date, ["folder"] = twice.Folder,
                    };
                var filed = new Filed
                {
                    Plc = plc, Source = export.Name, Exported = exported, At = DateTime.Now, Files = files.Count, Hash = hash, Newest = newest, Incomplete = OfflineIncomplete.ForPeople(OfflineIncomplete.Line(export, plc)),
                    Named = new HashSet<string>(OfflineIncomplete.NamedButNotThere(export, plc), StringComparer.OrdinalIgnoreCase),
                    MayLack = OfflineIncomplete.HasUnreadable(export, plc) || !export.Items.Any(i => i.Plc == plc && i.IsBlock),
                };
                foreach (var i in export.Items.Where(i => i.Plc == plc)) filed.Things[Key(i)] = new Thing { Name = i.Name, Type = i.Type, Safety = i.IsSafety };
                var before = all.LastOrDefault(f => f.Exported <= exported);
                var near = before ?? all.FirstOrDefault();
                if (near != null)
                {
                    var shared = near.Things.Keys.Count(filed.Things.ContainsKey);
                    var fewer = Math.Min(near.Things.Count, filed.Things.Count);
                    if (string.IsNullOrWhiteSpace(filedAs) && (shared == 0 || shared * 4 < fewer))
                        throw new UserError("This looks like another PLC of the same name: only " + shared + " of its " + filed.Things.Count + " objects are also in the export of " + near.Date +
                                            " under " + name + ". Nothing was filed. Ask the user; then give 'as' a name of its own for this PLC, or as='" + name + "' if it is the same PLC.");
                    var gone = near.Things.Keys.Count(k => !filed.Things.ContainsKey(k));
                    if (!complete && gone >= 5 && gone * 4 > near.Things.Count)
                    {
                        filed.MayLack = true;
                        filed.Incomplete = (filed.Incomplete == null ? "" : filed.Incomplete + " ") + "It looks like a part of the PLC: " + gone + " of the " + near.Things.Count + " objects of the export of " + near.Date + " are not in it.";
                    }
                }

                Copy(files, folder, filed, exported);
                if (before != null) filed.Steps = StepsOf(before, filed);
                filed.Against = before?.Name;
                Save(filed);

                var answer = new Dictionary<string, object>();
                if (filed.Incomplete != null)
                    answer["incomplete"] = filed.Incomplete + (filed.MayLack ? " What is not in it counts as missing, not as deleted." +
                        (filed.Incomplete.Contains("looks like a part") ? " If those objects were really deleted: delete " + filed.Folder + " and its .json file, then file it again with complete=true." : "") : "");
                answer["result"] = "Filed: " + files.Count + " files (" + (filed.Bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB), the copy was checked against the export. The export itself was only read.";
                if (same.Count > 0)
                    answer["same_as"] = "Exactly the files of the export of " + same[same.Count - 1].Date + ": the PLC is back as it was then, or an old export was filed again under a new date. Ask the user; if it is an old one, delete " +
                        filed.Folder + " and its .json file.";
                answer["plc"] = name;
                answer["exported"] = filed.Date;
                if (string.IsNullOrWhiteSpace(date)) answer["exported_note"] = "The date of its newest file. Some ways of copying change it: if it is wrong, tell the user; 'date' sets it when filing.";
                answer["folder"] = filed.Folder;
                all = Read(folder, out _);
                var at = all.FindIndex(f => f.Name == filed.Name);
                answer["since_the_one_before"] = at == 0 ? "the first of this PLC" : (object)Counts(EventsOf(all), all[at], all[at - 1]);
                if (at < all.Count - 1) answer["order"] = "Older than " + (all.Count - 1 - at) + " that were filed before: it is put in its place by its date.";
                answer["next"] = "offline_history with export='" + filed.Name + "' gives the report for a ticket.";
                return answer;
            }
        }

        static DateTime NewestOf(OfflineExport export, string plc) =>
            export.Items.Where(i => i.Plc == plc).Select(i => System.IO.File.GetLastWriteTime(OfflineExport.Io(i.FullPath))).DefaultIfEmpty(DateTime.MinValue).Max();

        static DateTime DateOf(OfflineExport export, string plc, string date)
        {
            if (!string.IsNullOrWhiteSpace(date))
            {
                if (DateTime.TryParseExact(date.Trim(), new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var given) && given < DateTime.Now.AddDays(1)) return given;
                throw new UserError("'date' is the day of the export, as 2026-12-29 or 2026-12-29 14:30, not in the future; got '" + date + "'.");
            }
            var newest = NewestOf(export, plc);
            if (newest.Year < 1990 || newest > DateTime.Now.AddDays(1))
                throw new UserError("The files' date (" + newest.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ") cannot be the day of the export. Ask the user for it and give it with 'date'. Nothing was filed.");
            return newest;
        }

        /// <summary>The PLC's files and the export's own settings (its language), with their places in the copy. A link is not followed, as when reading.</summary>
        static List<(string from, string to)> FilesOf(OfflineExport export, string plc)
        {
            var files = new List<(string, string)>();
            var own = Path.Combine(export.Folder, plc);
            var inFolder = export.Items.Any(i => i.Plc == plc && i.Source.StartsWith(plc + "/", StringComparison.OrdinalIgnoreCase)) && Directory.Exists(OfflineExport.Io(own));
            void Walk(DirectoryInfo dir, string to)
            {
                FileSystemInfo[] inside;
                // one that cannot be listed is under 'unreadable' of the export already: the copy is filed as incomplete
                try { inside = dir.GetFileSystemInfos(); }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return; }
                foreach (var x in inside.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if ((x.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (x is DirectoryInfo d) { if (!d.Name.StartsWith(".", StringComparison.Ordinal)) Walk(d, to + "/" + d.Name); }
                    else files.Add((OfflineExport.Plain(x.FullName), to + "/" + x.Name));
                }
            }
            Walk(new DirectoryInfo(OfflineExport.Io(inFolder ? own : export.Folder)), plc);
            var settings = new DirectoryInfo(OfflineExport.Io(Path.Combine(export.Folder, ".vci")));
            if (settings.Exists) Walk(settings, ".vci");
            return files;
        }

        static string HashOf(IEnumerable<(string path, string name)> files, string doing)
        {
            var list = files.OrderBy(f => f.name, StringComparer.Ordinal).ToList();
            var text = new StringBuilder();
            using (var sha = SHA256.Create())
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (i % 100 == 0) JobProgress.Set(doing + ": file " + (i + 1) + " of " + list.Count);
                    try { using (var stream = OfflineExport.OpenShared(list[i].path)) text.Append(list[i].name).Append('|').Append(Convert.ToBase64String(sha.ComputeHash(stream))).Append('\n'); }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { throw new UserError(list[i].path + " cannot be read (" + PlainWords.Why(e) + "). Nothing was filed."); }
                }
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text.ToString())));
            }
        }

        /// <summary>Into a folder of another name first; it gets its own when the copy is whole and the export did not change meanwhile.</summary>
        static void Copy(List<(string from, string to)> files, string folder, Filed filed, DateTime exported)
        {
            var temp = Path.Combine(folder, Temp + Guid.NewGuid().ToString("N").Substring(0, 8));
            try
            {
                for (var i = 0; i < files.Count; i++)
                {
                    if (i % 50 == 0) JobProgress.Set("Copying the export into the history: file " + (i + 1) + " of " + files.Count);
                    var to = Path.Combine(temp, files[i].to.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(OfflineExport.Io(Path.GetDirectoryName(to)));
                    System.IO.File.Copy(OfflineExport.Io(files[i].from), OfflineExport.Io(to));
                    filed.Bytes += new FileInfo(OfflineExport.Io(to)).Length;
                }
                if (HashOf(files.Select(f => (Path.Combine(temp, f.to.Replace('/', Path.DirectorySeparatorChar)), f.to)), "Checking the copy") != filed.Hash)
                    throw new UserError(HashOf(files.Select(f => (f.from, f.to)), "Checking the export") != filed.Hash
                        ? "The export changed while it was copied: wait until TIA Portal has finished, then file it again. Nothing was filed."
                        : "The copy in the history is not the same as the export: the disk or the network drive may be failing. Nothing was filed; try again.");
                var name = exported.ToString(Stamp, CultureInfo.InvariantCulture);
                for (var n = 1; ; n++)
                {
                    filed.Name = n == 1 ? name : name + "_" + n;
                    filed.Folder = Path.Combine(folder, filed.Name);
                    if (!Directory.Exists(OfflineExport.Io(filed.Folder)) && !System.IO.File.Exists(OfflineExport.Io(filed.Folder + ".json"))) break;
                }
                Directory.Move(OfflineExport.Io(temp), OfflineExport.Io(filed.Folder));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is UserError)
            {
                // its own unfinished copy, never anything else
                try { if (Directory.Exists(OfflineExport.Io(temp))) Directory.Delete(OfflineExport.Io(temp), true); }
                catch (Exception left) when (left is IOException || left is UnauthorizedAccessException) { Log.Warn("Unfinished copy left in " + temp + ": " + left.Message); }
                if (e is UserError) throw;
                throw new UserError("The export could not be copied into the history: " + (DiskRoom.IsFull(e) ? DiskRoom.Full(Path.Combine(folder, "x"), e).Message : PlainWords.Why(e)) + ". Nothing was filed.");
            }
        }

        /// <summary>One at a time per PLC, also from two PCs on one network drive. Windows lets go of the file when its owner ends, however it ends.</summary>
        static FileStream Locked(string folder)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                try { return new FileStream(OfflineExport.Io(Path.Combine(folder, ".lock")), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
                catch (Exception e) when (e is IOException && !(e is DirectoryNotFoundException) && !DiskRoom.IsFull(e) || e is UnauthorizedAccessException)
                {
                    if (watch.Elapsed >= LockWait)
                        throw new UserError(e is UnauthorizedAccessException ? "This Windows user may not write into " + folder + ". Nothing was filed."
                            : "Somebody else is filing an export of this PLC just now. Nothing was filed; try again in a minute.");
                    System.Threading.Thread.Sleep(200);
                }
            }
        }

        // ---------------------------------------------------------------- the history folder

        static string Root(string history, bool create)
        {
            if (string.IsNullOrWhiteSpace(history)) throw new UserError("'history' is missing: the folder that keeps the exports. Ask the user which one.");
            string root;
            try
            {
                var text = history.Trim().Trim('"');
                if (!Path.IsPathRooted(text)) throw new ArgumentException();
                root = Path.GetFullPath(text);
                if (root.Length > 3) root = root.TrimEnd('\\', '/');
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { throw new UserError("'history' must be the full path of a folder, e.g. D:\\Exports\\History; got '" + history + "'."); }
            var marker = Path.Combine(root, Marker);
            if (System.IO.File.Exists(OfflineExport.Io(marker))) return root;
            if (Directory.Exists(OfflineExport.Io(root)) && Directory.EnumerateFileSystemEntries(OfflineExport.Io(root)).Any())
                throw new UserError(root + " is not a history folder and not empty. Give an empty or a new folder: the history keeps a folder of its own.");
            if (!create) return root;
            try
            {
                Directory.CreateDirectory(OfflineExport.Io(root));
                System.IO.File.WriteAllText(OfflineExport.Io(marker), "This folder keeps exports of TIA Portal PLC programs, one folder per PLC and export, filed by the TIA MCP Bridge.\r\n" +
                    "Each folder is an unchanged copy; the .json file next to it says when it was exported and filed. A copy without a .json file was not finished.\r\n");
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { throw new UserError("The history folder " + root + " cannot be written: " + PlainWords.Why(e) + ". Nothing was filed."); }
            return root;
        }

        static bool Inside(string folder, string other) =>
            (folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar).StartsWith(other.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

        static void Save(Filed f)
        {
            var steps = new JsonArray();
            foreach (var s in f.Steps ?? new List<Step>()) steps.Add(new JsonObject { ["key"] = s.Key, ["texts_only"] = s.TextsOnly, ["change"] = s.Change });
            var things = new JsonArray();
            foreach (var t in f.Things) things.Add(new JsonArray { t.Key.Substring(0, 1), t.Value.Name, t.Value.Type, t.Value.Safety });
            var json = new JsonObject
            {
                ["format"] = 1, ["plc_folder"] = f.Plc, ["export_folder"] = f.Source, ["exported"] = f.Exported.ToString("s", CultureInfo.InvariantCulture), ["filed"] = f.At.ToString("s", CultureInfo.InvariantCulture),
                ["files"] = f.Files, ["bytes"] = f.Bytes, ["sha256"] = f.Hash, ["newest_file"] = f.Newest, ["incomplete"] = f.Incomplete, ["may_lack_objects"] = f.MayLack,
                ["named_but_not_there"] = new JsonArray(f.Named.Select(n => (JsonNode)n).ToArray()), ["compared_with"] = f.Against, ["changes"] = steps, ["objects"] = things,
            };
            var path = f.Folder + ".json";
            try
            {
                System.IO.File.WriteAllText(OfflineExport.Io(path + ".new"), json.ToJsonString());
                System.IO.File.Move(OfflineExport.Io(path + ".new"), OfflineExport.Io(path));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                throw new UserError("The copy is in " + f.Folder + ", but its record could not be written (" + PlainWords.Why(e) + "), so it does not count. Delete that folder and file the export again.");
            }
        }

        /// <summary>The filed exports of one PLC, by the date they were exported. A copy whose record is not there or cannot be read is named, never guessed at.</summary>
        static List<Filed> Read(string folder, out List<string> unfinished)
        {
            var found = new List<Filed>();
            unfinished = new List<string>();
            foreach (var dir in Directory.GetDirectories(OfflineExport.Io(folder)).Select(OfflineExport.Plain))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith(Temp, StringComparison.Ordinal)) continue;
                try
                {
                    var j = JsonNode.Parse(System.IO.File.ReadAllText(OfflineExport.Io(dir + ".json")));
                    DateTime Date(string key) => DateTime.ParseExact((string)j[key], "s", CultureInfo.InvariantCulture);
                    var f = new Filed
                    {
                        Name = name, Folder = dir, Plc = (string)j["plc_folder"], Source = (string)j["export_folder"], Exported = Date("exported"), At = Date("filed"), Files = (int)j["files"], Bytes = (long)j["bytes"],
                        Hash = (string)j["sha256"], Newest = (string)j["newest_file"], Incomplete = (string)j["incomplete"], MayLack = (bool)j["may_lack_objects"], Against = (string)j["compared_with"],
                        Named = new HashSet<string>(j["named_but_not_there"].AsArray().Select(n => (string)n), StringComparer.OrdinalIgnoreCase),
                        Steps = j["changes"].AsArray().Select(s => new Step { Key = (string)s["key"], TextsOnly = (bool)s["texts_only"], Change = (string)s["change"] }).ToList(),
                    };
                    foreach (var t in j["objects"].AsArray()) f.Things[Key((string)t[0], (string)t[1])] = new Thing { Name = (string)t[1], Type = (string)t[2], Safety = (bool)t[3] };
                    found.Add(f);
                }
                catch (Exception e) when (!(e is OutOfMemoryException)) { unfinished.Add(name); }
            }
            return found.OrderBy(f => f.Exported).ThenBy(f => f.At).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
        }

        // ---------------------------------------------------------------- what changed, and when

        static List<Step> StepsOf(Filed before, Filed after)
        {
            JobProgress.Set("Comparing with the export of " + before.Date);
            var rows = new List<OfflineCompare.Row>();
            // by name in any folder: a block that was moved to another folder did not change
            OfflineExports.KeepingOpen(() => OfflineCompare.Compare(before.Folder, after.Folder, before.Plc, after.Plc, null, "name", codeOnly: true, objects: rows));
            return rows.Where(r => r.Left != null && r.Right != null).Select(r => new Step { Key = Key(r.Right), TextsOnly = r.State == "texts only", Change = r.State == "texts only" ? null : r.Shown }).ToList();
        }

        /// <summary>For each object what happened to it, oldest first.</summary>
        static Dictionary<string, List<Event>> EventsOf(List<Filed> all, string only = null)
        {
            var events = new Dictionary<string, List<Event>>(StringComparer.Ordinal);
            var last = new Dictionary<string, Filed>(StringComparer.Ordinal);             // where each was seen last
            var removed = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < all.Count; i++)
            {
                var (now, before) = (all[i], i == 0 ? null : all[i - 1]);
                // one filed later between two others: what was compared at filing is not its neighbour any more
                var steps = before == null ? new Dictionary<string, Step>()
                    : (now.Against == before.Name && now.Steps != null ? now.Steps : now.Steps = StepsOf(before, now)).GroupBy(s => s.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
                now.Against = before?.Name;
                void Add(string key, string what, Filed since, string change = null, bool counts = true)
                {
                    if (!events.TryGetValue(key, out var list)) events[key] = list = new List<Event>();
                    list.Add(new Event { In = now, What = what, Before = since, Change = change, Counts = counts });
                }
                foreach (var key in now.Things.Keys.Where(k => only == null || k.EndsWith("|" + only, StringComparison.Ordinal)))
                {
                    if (!last.TryGetValue(key, out var seen)) Add(key, before == null ? "in the first export" : "added", before, counts: before != null);
                    else if (removed.Remove(key)) Add(key, "added again", before);
                    else if (seen == before) { if (steps.TryGetValue(key, out var s)) Add(key, s.TextsOnly ? "only comments or titles changed" : "changed", before, s.Change, !s.TextsOnly); }
                    else
                    {
                        // it was missing from an incomplete export in between: compared with where it was seen last
                        var (state, change) = OfflineCompare.Difference(Item(seen, key), Item(now, key));
                        Add(key, state == null ? "there again, unchanged" : state == "texts only" ? "there again, only comments or titles changed" : "changed", seen, change, state == "changed");
                    }
                    last[key] = now;
                }
                if (before == null) continue;
                foreach (var key in before.Things.Keys.Where(k => !now.Things.ContainsKey(k) && (only == null || k.EndsWith("|" + only, StringComparison.Ordinal))))
                    if (now.MayLack || now.Named.Contains(before.Things[key].Name)) Add(key, "not in this export, which is not complete: not counted as deleted", before, counts: false);
                    else { removed.Add(key); Add(key, "deleted", before); }
                // still missing from this one, but it was missing before too: now a complete export says that it is gone
                foreach (var gone in last.Where(l => l.Value != before && l.Value != now && !removed.Contains(l.Key) && !now.MayLack && (only == null || l.Key.EndsWith("|" + only, StringComparison.Ordinal))).Select(l => l.Key).ToList())
                    if (!now.Named.Contains(last[gone].Things[gone].Name)) { removed.Add(gone); Add(gone, "deleted", last[gone]); }
            }
            return events;
        }

        static OfflineItem Item(Filed f, string key) => f.Export.Items.First(i => i.Plc == f.Plc && Key(i) == key);

        static Dictionary<string, object> Counts(Dictionary<string, List<Event>> events, Filed now, Filed before)
        {
            var here = events.SelectMany(e => e.Value.Where(x => x.In == now).Select(x => (key: e.Key, x))).ToList();
            var row = new Dictionary<string, object> { ["compared_with"] = before.Date };
            var safety = here.Where(h => h.x.Counts && ThingOf(h.key, now, before)?.Safety == true).Select(h => ThingOf(h.key, now, before).Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (safety.Count > 0) row["safety_blocks_changed"] = safety.Take(20).ToList();
            foreach (var (what, name) in new[] { ("changed", "changed"), ("added", "added"), ("added again", "added_again"), ("deleted", "deleted") })
                if (here.Count(h => h.x.What == what) is var n && (n > 0 || what == "changed")) row[name] = n;
            if (here.Count(h => !h.x.Counts && h.x.What.Contains("comments or titles")) is var texts && texts > 0) row["only_comments_or_titles"] = texts;
            if (here.Count(h => h.x.What.StartsWith("not in this export", StringComparison.Ordinal)) is var missing && missing > 0) row["missing_not_counted_as_deleted"] = missing;
            return row;
        }

        static Thing ThingOf(string key, params Filed[] places) => places.Select(p => p.Things.TryGetValue(key, out var t) ? t : null).FirstOrDefault(t => t != null);

        // ---------------------------------------------------------------- the questions

        public static object History(string history, string plcName, string export, string block, int? from)
        {
            var root = Root(history, create: false);
            if (!Directory.Exists(OfflineExport.Io(root)) || !System.IO.File.Exists(OfflineExport.Io(Path.Combine(root, Marker)))) throw new UserError("There is no history in " + root + " yet: offline_file_export files the first export.");
            var plcs = Directory.GetDirectories(OfflineExport.Io(root)).Select(OfflineExport.Plain).Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal)).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
            var folder = string.IsNullOrWhiteSpace(plcName) ? (plcs.Count == 1 ? plcs[0] : null)
                : plcs.FirstOrDefault(p => string.Equals(Path.GetFileName(p), plcName.Trim(), StringComparison.OrdinalIgnoreCase))
                  ?? throw new UserError("No PLC '" + plcName + "' in this history. It holds: " + string.Join(", ", plcs.Select(Path.GetFileName)) + ".");
            if (folder == null)
            {
                if (!string.IsNullOrWhiteSpace(export) || !string.IsNullOrWhiteSpace(block)) throw new UserError("Name the PLC with 'plc': " + string.Join(", ", plcs.Select(Path.GetFileName)) + ".");
                return new Dictionary<string, object>
                {
                    ["history"] = root,
                    ["plcs"] = plcs.Select(p => { var f = Read(p, out _); return new Dictionary<string, object> { ["plc"] = Path.GetFileName(p), ["exports"] = f.Count, ["newest"] = f.LastOrDefault()?.Date }; }).ToList(),
                    ["next"] = "Name one with 'plc' for its exports.",
                };
            }
            var name = Path.GetFileName(folder);
            var all = Read(folder, out var unfinished);
            if (all.Count == 0) throw new UserError("No finished export of " + name + " in this history" + (unfinished.Count > 0 ? "; not finished: " + string.Join(", ", unfinished) : "") + ". File the export again with offline_file_export.");
            if (!string.IsNullOrWhiteSpace(export)) return Report(all, export.Trim());

            var answer = new Dictionary<string, object> { ["plc"] = name };
            if (unfinished.Count > 0) answer["not_finished"] = string.Join(", ", unfinished) + ": copies without a record, left out. File those exports again.";
            var first = Math.Max(1, from ?? 1) - 1;
            if (string.IsNullOrWhiteSpace(block))
            {
                var events = EventsOf(all);
                var rows = new List<Dictionary<string, object>>();
                for (var i = all.Count - 1; i >= 0; i--)
                {
                    var f = all[i];
                    var row = new Dictionary<string, object> { ["export"] = f.Name, ["exported"] = f.Date, ["filed"] = f.At.ToString(Said, CultureInfo.InvariantCulture), ["files"] = f.Files, ["objects"] = f.Things.Count };
                    if (f.Incomplete != null) row[f.MayLack ? "incomplete" : "note"] = f.Incomplete;
                    if (i > 0) foreach (var c in Counts(events, f, all[i - 1])) row[c.Key] = c.Value;
                    rows.Add(row);
                }
                Page(answer, "exports", rows, first);
                answer["next"] = "export='latest' is the report against the one before, for a ticket; block='<name>' says when it changed, block='*' when each last changed.";
                return answer;
            }
            answer["how_to_read"] = "A change happened some time between the two exports named, not on the day of the export.";
            string Between(Event e) => e.Before == null ? e.In.Date : "between " + e.Before.Date + " and " + e.In.Date;
            if (block.Trim() == "*")
            {
                var rows = EventsOf(all).Select(e =>
                {
                    var change = e.Value.LastOrDefault(x => x.Counts);
                    var thing = ThingOf(e.Key, Enumerable.Reverse(all).ToArray());
                    var row = new Dictionary<string, object> { ["name"] = thing.Name, ["type"] = thing.Type };
                    if (thing.Safety) row["safety"] = true;
                    row["last_change"] = change == null ? "none since " + all[0].Date : change.What + " " + Between(change);
                    return (row, at: change?.In.Exported ?? DateTime.MinValue, name: thing.Name);
                }).OrderByDescending(r => r.at).ThenBy(r => r.name, StringComparer.OrdinalIgnoreCase).Select(r => r.row).ToList();
                Page(answer, "objects", rows, first);
                return answer;
            }
            var wanted = block.Trim().Trim('"');
            var own = EventsOf(all, wanted.ToLowerInvariant());
            if (own.Count == 0) throw new UserError("No block, data type or tag table '" + wanted + "' in any of the " + all.Count + " exports of " + name + ". Check the name: block='*' lists them all.");
            var most = own.OrderByDescending(o => o.Value.Count).ThenBy(o => o.Key, StringComparer.Ordinal).ToList();
            answer["name"] = ThingOf(most[0].Key, Enumerable.Reverse(all).ToArray()).Name;
            var lines = new List<Dictionary<string, object>>();
            foreach (var one in most)
            {
                var thing = ThingOf(one.Key, Enumerable.Reverse(all).ToArray());
                var change = one.Value.LastOrDefault(x => x.Counts);
                var row = new Dictionary<string, object> { ["type"] = thing.Type };
                if (thing.Safety) row["safety"] = OfflineExports.SafetyBlock;
                row["last_change"] = change == null ? "none since the first export of " + all[0].Date : change.What + " " + Between(change);
                row["history"] = Enumerable.Reverse(one.Value).Select(e =>
                {
                    var line = new Dictionary<string, object> { ["when"] = Between(e), ["what"] = e.What };
                    if (e.Change != null) line["change"] = e.Change;
                    if (e.What == "changed") { line["left"] = e.Before.Folder; line["right"] = e.In.Folder; }
                    return line;
                }).ToList();
                lines.Add(row);
            }
            answer["objects"] = lines;
            answer["exports"] = all.Count + ", from " + all[0].Date + " to " + all[all.Count - 1].Date;
            if (lines.SelectMany(l => (List<Dictionary<string, object>>)l["history"]).Any(h => h.ContainsKey("left"))) answer["next"] = "offline_compare with that left, right and name='" + wanted + "' shows the whole change.";
            return answer;
        }

        static void Page(Dictionary<string, object> answer, string things, List<Dictionary<string, object>> rows, int first)
        {
            if (first > 0 && first >= rows.Count) throw new UserError("from=" + (first + 1) + " is past the end: there are " + rows.Count + ". Start again without 'from'.");
            var page = rows.Skip(first).Take(MostRows).ToList();
            answer[things + "_count"] = rows.Count;
            answer[things] = page;
            PlcOps.FitAnswer(answer, page);
            if (first + page.Count < rows.Count) answer["left_out"] = "Listed: " + (first + 1) + " to " + (first + page.Count) + " of " + rows.Count + "; go on with from=" + (first + page.Count + 1) + ".";
        }

        /// <summary>The ticket table of one export against the one before, as offline_compare makes it.</summary>
        static Dictionary<string, object> Report(List<Filed> all, string export)
        {
            var at = string.Equals(export, "latest", StringComparison.OrdinalIgnoreCase) ? all.Count - 1
                : all.FindLastIndex(f => string.Equals(f.Name, export, StringComparison.OrdinalIgnoreCase) || f.Date.StartsWith(export, StringComparison.Ordinal));
            if (at < 0) throw new UserError("No export '" + export + "'. There are: " + string.Join(", ", all.Skip(Math.Max(0, all.Count - 10)).Select(f => f.Name)) + ".");
            if (at == 0) throw new UserError("The export of " + all[0].Date + " is the first of this PLC: there is none before it to compare with.");
            var (before, now) = (all[at - 1], all[at]);
            return OfflineExports.KeepingOpen(() =>
            {
                // by name, as the history counts: a block moved to another folder is not removed
                var brief = OfflineCompare.Compare(before.Folder, now.Folder, before.Plc, now.Plc, null, "name", brief: true);
                var answer = OfflineReport.OfCompare(brief, before.Folder, now.Folder);
                answer["left"] = before.Folder;
                answer["right"] = now.Folder;
                if (now.Incomplete != null && now.MayLack && !answer.ContainsKey("incomplete")) return OfflineIncomplete.Put(answer, now.Incomplete);
                return answer;
            });
        }

        /// <summary>The day a filed copy was exported, as its record says (the user may have given it); null for any other folder.</summary>
        internal static DateTime? ExportedOn(string folder)
        {
            var record = folder + ".json";
            if (!Regex.IsMatch(Path.GetFileName(folder) ?? "", @"^\d{4}-\d\d-\d\d_\d{4}(_\d+)?$") || !System.IO.File.Exists(OfflineExport.Io(record))) return null;
            try { return DateTime.ParseExact((string)JsonNode.Parse(System.IO.File.ReadAllText(OfflineExport.Io(record)))["exported"], "s", CultureInfo.InvariantCulture); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { return null; }
        }
    }
}
