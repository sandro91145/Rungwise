using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using TiaMcpBridge.Setup;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Cross-reference index: every operand usage in the OBs, FBs and FCs of a PLC, and every declaration that names a PLC data
    /// type or FB (interfaces, global DBs, instance DBs, data types, tag tables). Blocks are read once
    /// (LAD/FBD via XML export, SCL/STL via generated source) and cached on disk per project and PLC;
    /// later searches only re-read blocks whose ModifiedDate changed.
    /// </summary>
    internal static class XrefIndex
    {
        static string root;

        public static string Root
        {
            get => root ?? Path.Combine(SetupPaths.DataDir, "xref");
            set => root = value;
        }

        internal sealed class BlockEntry
        {
            public string Name { get; set; }
            public string BlockType { get; set; }
            public string Folder { get; set; }
            public string Modified { get; set; }
            public string Error { get; set; }
            /// <summary>When reading it failed (Error): it is tried again after RetryFailedAfter, or when it changes.</summary>
            public DateTime? Tried { get; set; }
            /// <summary>Left unread because it is not compiled: read as soon as it is, or by a bridge that may compile it.</summary>
            public bool NotCompiled { get; set; }
            public List<Usage> Usages { get; set; } = new List<Usage>();
            /// <summary>A tag table's tags with their addresses (null in an index written before 2026-12-20: the table is read again).</summary>
            public Dictionary<string, TagAt> Tags { get; set; }
        }

        internal sealed class PlcIndex
        {
            /// <summary>What the usages contain; a cache of another format is read again (2: operands in array indexes).</summary>
            public int Format { get; set; }
            public string Project { get; set; }
            /// <summary>The project file it was built from: copies of a project (or its upgrade) with the same name share the file name.</summary>
            public string ProjectPath { get; set; }
            public string Plc { get; set; }
            public DateTime Updated { get; set; }
            /// <summary>Of the network titles: the project's editing language when they were read (null in an index written before 2026-12-31).</summary>
            public string Language { get; set; }
            public Dictionary<string, BlockEntry> Blocks { get; set; } = new Dictionary<string, BlockEntry>(StringComparer.Ordinal);
        }

        internal sealed class Result
        {
            public PlcIndex Index;
            public int Read;          // blocks (re)read now
            public int FromCache;
            public string NotSaved;   // why the index file could not be written, or null
            public List<string> Failed = new List<string>();
            public int NoRoom;        // of these, not read only because the disk is full
            public Dictionary<string, object> BlockItems = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);   // TIA Portal's blocks by name
            public IEnumerable<Usage> Usages => Index.Blocks.Values.SelectMany(b => b.Usages);
            public IEnumerable<KeyValuePair<string, TagAt>> Tags => Index.Blocks.Values.Where(b => b.Tags != null).SelectMany(b => b.Tags);
        }

        const int CurrentFormat = 9;   // 9: constants used by name in LAD, FBD and STL; 8: a bit of a word is its own operand (#mask.%X0); 3: pointers of STL indirect addresses are reads; 4: STL networks of LAD/FBD blocks as real STL; 5: quoted SCL locals, names starting with any letter; 6: declarations (DBs, data types, tag tables too); 7: GRAPH actions exported as text

        static string FilePath(string project, string plc) => Path.Combine(Root, Safe(project), Safe(plc) + ".json");

        static string Safe(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            return new string((name ?? "x").Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray());
        }

        /// <summary>Tests: runs after the cache file was read, while the search goes on (to delete it in between).</summary>
        internal static Action<string> AfterLoad;

        internal static int ListAgainAfter = 300;

        /// <summary>How often a long read says how far it is (tests set it lower).</summary>
        internal static TimeSpan ProgressEvery = TimeSpan.FromSeconds(3);

        /// <summary>Brings the index of one PLC up to date and returns it.</summary>
        public static Result Update(TiaSession session, PlcRef plc, Action<string> progress = null)
        {
            var project = Backups.ProjectName(session);
            var path = FilePath(project, plc.Label);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var old = Load(path);
            AfterLoad?.Invoke(path);
            if (old != null && old.Format != CurrentFormat) old = null;
            var loaded = clock.Elapsed;

            // what a call waits for, in the progress text of an answer that goes on in the background and of tia_status
            // (reviewer, 2026-12-08: a delete waited 37 s here in a new bridge, without saying why); the app passes its own
            var progressBefore = JobProgress.Current;
            var what = old == null ? "Building the cross-reference index" : "Bringing the cross-reference index up to date";
            void Say(string text) { if (progress != null) progress(text); else JobProgress.Set(text); }
            Say(what + ": listing the blocks, data types and tag tables of " + plc.Label);

            var result = new Result { Index = new PlcIndex { Project = project, ProjectPath = plc.ProjectPath, Plc = plc.Label, Updated = DateTime.Now, Format = CurrentFormat, Language = session.ShownCulture() } };
            // code blocks (their code and interface), DBs, PLC data types and tag tables (declarations naming a type or FB)
            List<(object item, string folder, string kind, string name)> Listed() => PlcOps.AllBlocks(plc).Select(x => (x.item, x.folder, kind: x.item.GetType().Name))
                .Concat(PlcOps.AllTypes(plc).Select(x => (x.item, x.folder, kind: "PlcType")))
                .Concat(PlcOps.AllTagTables(plc).Select(x => (x.item, x.folder, kind: "PlcTagTable")))
                .Where(x => !x.kind.EndsWith("DB", StringComparison.Ordinal) || x.kind == "GlobalDB" || x.kind == "InstanceDB" || x.kind == "ArrayDB")
                .Select(x => (x.item, x.folder, x.kind, name: Late.Str(x.item, "Name"))).ToList();
            // a block that another bridge, the app or the user replaces during this walk has no name any more: list again, or it would be missing
            // from the answer without a word (two bridges on V20, 2026-12-22: "The bridge made an error of its own")
            var items = Listed();
            // and one that is moved to its folder just now is in neither of the two: a block of the last index that is not there is looked for once more
            List<string> Missing()
            {
                if (old == null) return new List<string>();
                var now = new HashSet<string>(items.Where(x => x.name != null).Select(x => x.kind == "PlcTagTable" ? "tag table " + x.name : x.name), StringComparer.OrdinalIgnoreCase);
                return old.Blocks.Keys.Where(k => !now.Contains(k)).ToList();
            }
            for (var again = 0; again < 3 && (items.Any(x => x.name == null) || (again == 0 && Missing().Count > 0)); again++)
            {
                System.Threading.Thread.Sleep(ListAgainAfter);
                CallMemo.Forget();
                items = Listed();
            }
            // replaced again during the second look (one search of 62): a few are asked for by name, which is quicker than a whole list; what is
            // still not there was deleted or renamed
            var missing = Missing().Where(k => !k.StartsWith("tag table ", StringComparison.Ordinal)).ToList();
            for (var again = 0; again < 3 && missing.Count > 0 && missing.Count <= 10; again++)
            {
                if (again > 0) System.Threading.Thread.Sleep(ListAgainAfter);
                CallMemo.Forget();
                foreach (var key in missing.ToList())
                {
                    var found = PlcOps.FindBlockOrType(plc, key);
                    if (found == null || !(Late.Str(found.Item, "Name") is string there)) continue;
                    items.Add((found.Item, found.Folder, found.IsType ? "PlcType" : found.Item.GetType().Name, there));
                    missing.Remove(key);
                }
            }
            var gone = items.RemoveAll(x => x.name == null);
            if (gone > 0) result.Failed.Add(gone + (gone == 1 ? " block" : " blocks") + " being replaced right now: search again in a moment");
            Say(what + ": " + items.Count + " objects, comparing them with the last time");
            var toRead = new List<(object item, string folder, string type, string name, string key, string modified)>();
            foreach (var (item, folder, type, name) in items)
            {
                if (type != "PlcTagTable" && type != "PlcType") result.BlockItems[name] = item;
                var key = type == "PlcTagTable" ? "tag table " + name : name;   // blocks and data types share one namespace, tag tables not
                var modified = Late.TryGet(item, type == "PlcTagTable" ? "ModifiedTimeStamp" : "ModifiedDate") is DateTime dt ? dt.ToString("o") : null;

                // a failure is tried again only after a while: on V21 without a STEP 7 licence 561 sources failed, and
                // trying them all again made every search take 5 minutes; an unchanged know-how protected block fails anyway
                // a title in another language than TIA Portal shows now: only the blocks that have titles are read again
                bool OtherLanguage(BlockEntry b) => old.Language != result.Index.Language && b.Usages.Any(u => !string.IsNullOrEmpty(u.NetworkTitle));
                if (modified != null && old != null && old.Blocks.TryGetValue(key, out var cached) && cached.Modified == modified && !OtherLanguage(cached) &&
                    (cached.Error == null ? type != "PlcTagTable" || cached.Tags != null : cached.NotCompiled ? PlcOps.LeaveUncompiled(item) != null && Late.TryGet(item, "IsConsistent") is bool consistent && !consistent
                                          : cached.Tried > DateTime.Now - RetryFailedAfter))
                {
                    result.Index.Blocks[key] = cached;
                    result.FromCache++;
                    if (cached.Error != null) result.Failed.Add(name + ": " + cached.Error);
                    continue;
                }
                toRead.Add((item, folder, type, name, key, modified));
            }

            // data types and global DBs: one generated source per batch instead of one per object (296 calls on the test
            // copy made the first index twice as slow); whatever a batch leaves out is generated on its own below
            var listed = clock.Elapsed;
            // it said "reading 934 of 934 objects" at the start and nothing more for 48 s on V20: as if it was nearly done
            var compiled = 0;
            string Reading(int n) => what + ": reading " + n + " of " + toRead.Count + (toRead.Count < items.Count ? " new or changed objects" : " objects") +
                                     (compiled > 0 ? " (" + compiled + (compiled == 1 ? " was" : " were") + " not compiled: TIA Portal compiles each of them before it can be read, a second or more each)" :
                                      old == null && items.Count > 300 ? " (about a minute for 1000 objects; only the first search reads them all)" : "");
            if (toRead.Count > 0) Say(Reading(1));
            var said = clock.Elapsed;
            progress?.Invoke("Reading PLC data types and global DBs");
            var sources = BatchSources(plc, toRead.Where(r => r.type == "PlcType").Select(r => r.item).ToList(), "udt")
                .Concat(BatchSources(plc, toRead.Where(r => r.type == "GlobalDB" || r.type == "ArrayDB").Select(r => r.item).ToList(), "db"))
                .GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
            var batched = clock.Elapsed - listed;

            var perKind = new Dictionary<string, (int count, TimeSpan time)>();
            var done = 0;
            foreach (var (item, folder, type, name, key, modified) in toRead)
            {
                done++;
                var started = clock.Elapsed;
                progress?.Invoke("Reading " + name + " (" + done + "/" + toRead.Count + ")");
                if (progress == null && started - said >= ProgressEvery) { said = started; Say(Reading(done)); }
                var entry = new BlockEntry { Name = name, BlockType = type, Folder = folder, Modified = modified };
                PlcOps.CompiledAt = null;
                try
                {
                    entry.Usages = (type == "PlcType" || type == "GlobalDB" || type == "ArrayDB") && sources.TryGetValue(name, out var source)
                                       ? CrossReference.FromDeclarationSource(source, name, type)
                                 : type == "PlcType" ? ReadDeclarations(plc, item, name, type, "udt")
                                 : type == "GlobalDB" || type == "ArrayDB" ? ReadDeclarations(plc, item, name, type, "db")
                                 : type == "InstanceDB" ? InstanceOf(item, name)
                                 : type == "PlcTagTable" ? TagDeclarations(item, name, entry.Tags = new Dictionary<string, TagAt>(StringComparer.OrdinalIgnoreCase))
                                 : ReadBlock(plc, item, name, type, result.Index.Language);
                }
                catch (UserError e) when (e.Uncompiled != null)
                {
                    entry.Error = e.Uncompiled;
                    entry.NotCompiled = true;
                    result.Failed.Add(name + ": " + e.Uncompiled);
                }
                catch (Exception e)
                {
                    entry.Error = Offline.PlainWords.Said(e);
                    if (DiskRoom.IsFull(e)) result.NoRoom++;      // read again by the next search: there may be room by then
                    else entry.Tried = DateTime.Now;
                    result.Failed.Add(name + ": " + Offline.PlainWords.Said(e));
                }
                if (PlcOps.CompiledAt is DateTime at)
                {
                    // compiled so that it could be read, which moves its date: with the date from before, every search compiled and
                    // read the same 26 blocks again, 90 s each time (V21, right after an upgrade, 2026-12-29)
                    entry.Modified = at.ToString("o");
                    compiled++;
                }
                result.Index.Blocks[key] = entry;
                result.Read++;
                var kind = type == "PlcType" || type == "GlobalDB" || type == "ArrayDB" || type == "InstanceDB" || type == "PlcTagTable" ? type : "code block";
                perKind.TryGetValue(kind, out var sum);
                perKind[kind] = (sum.count + 1, sum.time + (clock.Elapsed - started));
            }
            NameDeclarations(result.Index);
            // written only when something changed: the file of a big project is ~17 MB
            // ... or when the file went away while the search ran (Line1, 2026-12-21: deleted mid-search, it stayed gone and the
            // next search read all 937 blocks again, 48 s)
            var changed = old == null || result.Read > 0 || old.Blocks.Count != result.Index.Blocks.Count || old.ProjectPath != result.Index.ProjectPath || old.Language != result.Index.Language ||
                          !File.Exists(path);
            var beforeSave = clock.Elapsed;
            if (changed) result.NotSaved = Save(path, result.Index);
            else result.Index = old;
            Log.Info(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "Cross-reference index of {0}: {1:0.0} s, cache loaded {2:0.0} s, listing {3} objects {4:0.0} s, sources in batches {5:0.0} s, {6}, {7}",
                plc.Label, clock.Elapsed.TotalSeconds, loaded.TotalSeconds, items.Count, (listed - loaded).TotalSeconds, batched.TotalSeconds,
                perKind.Count == 0 ? "nothing read" : string.Join(", ", perKind.Select(k => string.Format(System.Globalization.CultureInfo.InvariantCulture, "{0} x{1} {2:0.0} s", k.Key, k.Value.count, k.Value.time.TotalSeconds))),
                changed ? string.Format(System.Globalization.CultureInfo.InvariantCulture, "saved {0:0.0} s", (clock.Elapsed - beforeSave).TotalSeconds) : "not saved (unchanged)"));
            if (progress == null) JobProgress.Restore(progressBefore);   // the call goes on with something else
            return result;
        }

        // the last index of each cache file, while the file is unchanged: a search does not parse 17 MB of JSON again
        static readonly Dictionary<string, (DateTime written, long length, PlcIndex index)> Loaded =
            new Dictionary<string, (DateTime, long, PlcIndex)>(StringComparer.OrdinalIgnoreCase);

        internal static PlcIndex Load(string path)
        {
            try
            {
                var file = new FileInfo(path);
                Tidy(path);
                if (!file.Exists) return null;
                MarkUsed(file);
                lock (Loaded)
                    if (Loaded.TryGetValue(path, out var kept) && kept.written == file.LastWriteTimeUtc && kept.length == file.Length) return kept.index;
                PlcIndex index;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) index = JsonSerializer.Deserialize<PlcIndex>(stream);
                // JSON that reads but is not a whole index (written by hand, or by another program): built again, not trusted
                // (reviewer, 2026-12-21: entries without uses made a search fail with the bridge's own error)
                if (Damaged(index) is string why) { Log.Warn("Ignoring a damaged cross-reference cache " + path + ": " + why); return null; }
                lock (Loaded) Loaded[path] = (file.LastWriteTimeUtc, file.Length, index);
                return index;
            }
            catch (Exception e) { Log.Warn("Ignoring a damaged cross-reference cache " + path + ": " + e.Message); return null; }
        }

        /// <summary>What is missing from an index read from a file, or null when it is whole.</summary>
        static string Damaged(PlcIndex index)
        {
            if (index == null) return "empty";
            if (index.Blocks == null) return "no blocks";
            foreach (var entry in index.Blocks)
            {
                if (entry.Value == null) return "no entry for " + entry.Key;
                if (entry.Value.Usages == null || entry.Value.Usages.Any(u => u == null)) return "no uses for " + entry.Key;
                if (entry.Value.Tags != null && entry.Value.Tags.Values.Any(t => t == null)) return "a tag without its place in " + entry.Key;
            }
            return null;
        }

        /// <summary>A project's cache unused this long is deleted; the next search there builds it again (about a minute for a big PLC).</summary>
        internal static TimeSpan KeepUnused { get; set; } = TimeSpan.FromDays(60);
        static readonly HashSet<string> Marked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool tidied;

        /// <summary>Notes that a cache file was used, once per bridge and file: Windows often does not keep the time of a read itself.</summary>
        static void MarkUsed(FileInfo file)
        {
            lock (Marked) if (!Marked.Add(file.FullName)) return;
            try { File.SetLastAccessTimeUtc(file.FullName, DateTime.UtcNow); } catch (Exception e) { Log.Warn("Could not mark the cross-reference cache as used: " + e.Message); }
        }

        /// <summary>
        /// Once per bridge: deletes the cache of each project whose files were neither written nor used for KeepUnused (a week of tests
        /// left 147 MB of caches for project copies long gone, 2026-12-21). Only a cache: nothing a user needs to undo a change is in it.
        /// </summary>
        internal static void Tidy(string inUse, bool always = false)
        {
            lock (Marked) { if (tidied && !always) return; tidied = true; }
            try
            {
                if (!Directory.Exists(Root)) return;
                var limit = DateTime.UtcNow - KeepUnused;
                var keep = inUse == null ? null : Path.GetDirectoryName(Path.GetFullPath(inUse));
                foreach (var dir in Directory.GetDirectories(Root))
                {
                    if (keep != null && string.Equals(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar), keep.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) continue;
                    var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
                    if (files.Count > 0 && files.Any(f => f.LastWriteTimeUtc > limit || f.LastAccessTimeUtc > limit)) continue;
                    try { Directory.Delete(dir, true); Log.Info("Deleted the cross-reference cache " + Path.GetFileName(dir) + ", unused for " + (int)KeepUnused.TotalDays + " days."); }
                    catch (Exception e) { Log.Warn("Could not delete the old cross-reference cache " + dir + ": " + e.Message); }
                }
            }
            catch (Exception e) { Log.Warn("Could not tidy the cross-reference cache: " + e.Message); }
        }

        /// <summary>Writes the index; null when it was written, else why not (the answer says it: each search then reads the changed
        /// blocks again, reviewer 2026-12-21).</summary>
        internal static string Save(string path, PlcIndex index)
        {
            try
            {
                // two bridges saving at once shared one ".tmp" and left the file deleted in between: each its own temp
                // file, renamed over in one step (only a cache: a damaged one is built again, but that takes a minute)
                SharedFile.WriteWhole(path, JsonSerializer.Serialize(index));
                var file = new FileInfo(path);
                lock (Loaded) Loaded[path] = (file.LastWriteTimeUtc, file.Length, index);
                return null;
            }
            catch (Exception e) { Log.Warn("Could not save the cross-reference cache: " + e.Message); return Offline.PlainWords.Said(e); }
        }

        static List<Usage> ReadBlock(PlcRef plc, object item, string name, string type, string culture)
        {
            if (Late.TryGet(item, "IsKnowHowProtected") is bool khp && khp) throw new UserError("know-how protected");
            var language = Late.Str(item, "ProgrammingLanguage") ?? "";
            if (language == "SCL" || language == "STL" || language == "F_STL")
            {
                var stl = language != "SCL";
                var source = PlcOps.GenerateSource(plc, item, stl ? "awl" : "scl");
                var code = stl ? CrossReference.FromStl(source, name, type) : CrossReference.FromSource(source, name, type);
                return CrossReference.WithIndexOperands(code).Concat(CrossReference.FromDeclarationSource(source, name, type)).ToList();
            }
            var block = SimaticMl.Parse(PlcOps.ExportXml(item, withDefaults: false), culture);
            var usages = CrossReference.FromBlock(block);
            foreach (var u in usages) { u.Block = name; u.BlockType = type; }
            return CrossReference.WithIndexOperands(usages).Concat(CrossReference.FromInterface(block.Interface, name, type)).ToList();
        }

        const int SourceBatch = 50;
        static readonly System.Text.RegularExpressions.Regex SourceUnit = new System.Text.RegularExpressions.Regex(
            "^\\s*(?:TYPE|DATA_BLOCK)\\s+\"([^\"]+)\"", System.Text.RegularExpressions.RegexOptions.Multiline);

        /// <summary>
        /// Generated sources of many data types or DBs, by name, in batches of SourceBatch. Know-how protected ones are left
        /// out (they cannot be generated and would fail the batch); a batch that fails is left out as a whole.
        /// </summary>
        static Dictionary<string, string> BatchSources(PlcRef plc, List<object> items, string extension)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var open = items.Where(i => !(Late.TryGet(i, "IsKnowHowProtected") is bool khp && khp)).ToList();
            for (var start = 0; start < open.Count; start += SourceBatch)
            {
                string text;
                try { text = PlcOps.GenerateSource(plc, open.Skip(start).Take(SourceBatch).ToList(), extension); }
                catch (Exception e) { Log.Info("Generating " + extension + " sources in one batch failed, one by one instead: " + e.Message); continue; }
                var units = SourceUnit.Matches(text);
                for (var u = 0; u < units.Count; u++)
                {
                    var end = u + 1 < units.Count ? units[u + 1].Index : text.Length;
                    result[units[u].Groups[1].Value] = text.Substring(units[u].Index, end - units[u].Index);
                }
            }
            return result;
        }

        /// <summary>A global DB's or PLC data type's members whose data type names a PLC data type or FB.</summary>
        static List<Usage> ReadDeclarations(PlcRef plc, object item, string name, string type, string extension)
        {
            if (Late.TryGet(item, "IsKnowHowProtected") is bool khp && khp) throw new UserError("know-how protected");
            return CrossReference.FromDeclarationSource(PlcOps.GenerateSource(plc, item, extension), name, type);
        }

        /// <summary>The FB of an instance DB, or the PLC data type a DB is derived from (TIA Portal makes both InstanceDBs).</summary>
        static List<Usage> InstanceOf(object item, string name)
        {
            var of = Late.TryGet(item, "InstanceOfName") as string;
            if (string.IsNullOrEmpty(of)) return new List<Usage>();
            return new List<Usage> { new Usage { Operand = "\"" + of + "\"", Access = "InstanceDB", Block = name, BlockType = "InstanceDB", Context = of } };
        }

        /// <summary>Tags whose data type is a PLC data type.</summary>
        static List<Usage> TagDeclarations(object table, string tableName, Dictionary<string, TagAt> tags)
        {
            var result = new List<Usage>();
            foreach (var tag in Late.Items(Late.TryGet(table, "Tags")))
            {
                var type = Late.TryGet(tag, "DataTypeName") as string;
                tags[Late.Str(tag, "Name")] = new TagAt { Address = Late.TryGet(tag, "LogicalAddress") as string, Type = type };
                if (string.IsNullOrEmpty(type) || type.IndexOf('"') < 0) continue;
                result.AddRange(CrossReference.FromTag(Late.Str(tag, "Name"), type, tableName));
            }
            return result;
        }

        /// <summary>
        /// Access as in TIA Portal's own list, once all FBs are known: a declaration naming an FB is a "Multiinstance", an
        /// InstanceDB of an FB an "InstanceDB", and of a PLC data type a "Declaration" (a DB derived from the type).
        /// </summary>
        internal static void NameDeclarations(PlcIndex index)
        {
            var fbs = new HashSet<string>(index.Blocks.Values.Where(b => b.BlockType == "FB").Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var u in index.Blocks.Values.SelectMany(b => b.Usages))
            {
                if (u.Access != "Declaration" && u.Access != "Multiinstance" && u.Access != "InstanceDB") continue;
                var fb = fbs.Contains((u.Operand ?? "").Trim('"'));
                if (u.BlockType == "InstanceDB")
                {
                    u.Access = fb ? "InstanceDB" : "Declaration";
                    u.Place = fb ? "instance DB" : "DB derived from the data type";
                }
                else if (u.BlockType == "ArrayDB") u.Access = "InstanceDB";   // as TIA Portal V20 lists an Array DB of a data type
                else u.Access = fb ? "Multiinstance" : "Declaration";
            }
        }

        /// <summary>
        /// When the operand is the name of a block or data type: whether it comes from a library and whether it is a safety block
        /// (reviewer, 2026-12-14). The main safety block had "0 uses": its only caller, the F-OB, cannot be read.
        /// </summary>
        static Dictionary<string, object> About(PlcRef plc, string query)
        {
            var text = query.Trim();
            if (text.StartsWith("#", StringComparison.Ordinal) || text.StartsWith("%", StringComparison.Ordinal)) return null;
            // of a member ("DB".x) the DB is meant: a fault bit of a library FB's instance DB did not say whose it is (2026-12-14)
            var end = text.StartsWith("\"", StringComparison.Ordinal) ? text.IndexOf('"', 1) : -1;
            var name = end > 0 ? text.Substring(1, end - 1) : text.Trim('"');
            if (name.Length == 0) return null;
            var found = PlcOps.FindBlockOrType(plc, name);
            if (found == null && end < 0 && name.IndexOf('.') > 0) found = PlcOps.FindBlockOrType(plc, name.Substring(0, name.IndexOf('.')));
            if (found == null) return null;
            var type = Safety.LibraryTypeOf(found.Item);
            var safety = found.IsType ? null : Safety.ReadNote(plc, found.Item);
            var instanceOf = PlcOps.InstanceOf(plc, found);
            if (type == null && safety == null && instanceOf == null) return null;
            var about = new Dictionary<string, object> { ["name"] = Late.Str(found.Item, "Name"), ["plc"] = plc.Label };
            if (type != null) about["library_type"] = type + PlcOps.OnlyThroughType;
            if (instanceOf != null) about["instance_of"] = instanceOf;
            if (safety != null) about["safety"] = safety;
            return about;
        }

        /// <summary>The tia_find_references tool: usages of an operand in one or all PLCs.</summary>
        /// <param name="limit">Uses asked for; without it at most 200, and only as many as keep the answer under PlcOps.MaxListChars.</param>
        public static object Find(TiaSession session, string plcName, string query, bool contains, int? limit)
        {
            if (string.IsNullOrWhiteSpace(query)) throw new UserError("'operand' must not be empty.");
            var plcs = string.IsNullOrWhiteSpace(plcName) ? session.Plcs : new List<PlcRef> { session.ResolvePlc(plcName) };
            var items = new Dictionary<string, (PlcRef plc, Dictionary<string, object> blocks)>();
            var answer = Answer(query, contains, limit, plcs.Select(plc =>
            {
                var r = Update(session, plc);
                items[plc.Label] = (plc, r.BlockItems);
                return new SearchPart
                {
                    Plc = plc.Label, Usages = r.Usages, Tags = r.Tags, About = About(plc, query), NoRoom = r.NoRoom,
                    Index = new Dictionary<string, object>
                    {
                        ["plc"] = plc.Label,
                        ["blocks_indexed"] = r.Index.Blocks.Count,
                        ["read_now"] = r.Read,
                        ["not_indexed"] = NotIndexed(r.Failed),
                        ["not_saved"] = r.NotSaved == null ? null :
                            "The cross-reference index could not be saved (" + r.NotSaved + "). " + (r.NoRoom == 0 ? "This answer is complete; until" : "Until") + " it can be saved, each " +
                            "search reads again the blocks changed since it was last saved. The file is " + FilePath(Backups.ProjectName(session), plc.Label) +
                            " (a read-only file, a full disk or an antivirus can stop it).",
                    },
                };
            }).ToList(), plcs.Count);
            // only the blocks listed are asked, each once
            var asked = new Dictionary<string, bool>();
            MarkSafety(answer, (plc, block) =>
            {
                if (block == null || !items.TryGetValue(plc, out var known) || !known.blocks.TryGetValue(block, out var item)) return false;
                if (!asked.TryGetValue(plc + "|" + block, out var safe)) asked[plc + "|" + block] = safe = Safety.ReadNote(known.plc, item) != null;
                return safe;
            });
            return answer;
        }

        /// <summary>
        /// Marks the uses inside safety blocks: a technician must not plan a change there. The same for tia_find_references and
        /// offline_find_references (only the offline answer said it until 2026-12-19).
        /// </summary>
        internal static void MarkSafety(Dictionary<string, object> answer, Func<string, string, bool> isSafety)
        {
            var count = 0;
            foreach (var row in (List<Dictionary<string, object>>)answer["usages"])
                if (isSafety((row.TryGetValue("plc", out var plc) ? plc : answer.TryGetValue("plc", out var only) ? only : null) as string, row["block"] as string)) { row["safety"] = true; count++; }
            if (count > 0)
                answer["safety"] = count + " of the uses listed are in safety blocks (marked safety): " + Offline.OfflineExports.SafetyBlock;
        }

        /// <summary>One PLC's part of a search: its uses, what the searched name is, and how its index was made.</summary>
        internal sealed class SearchPart
        {
            public string Plc;
            public IEnumerable<Usage> Usages;
            public IEnumerable<KeyValuePair<string, TagAt>> Tags;
            public Dictionary<string, object> About;
            public int NoRoom;
            public Dictionary<string, object> Index;
        }

        /// <summary>The answer of tia_find_references and offline_find_references, from the uses of each PLC searched.</summary>
        internal static Dictionary<string, object> Answer(string query, bool contains, int? limit, IEnumerable<SearchPart> parts, int plcCount)
        {
            var maxRows = limit ?? 200;
            var accesses = new List<string>();
            var byBlock = new Dictionary<string, List<string>>();
            var onlyContain = 0;
            var addresses = new List<string>();
            var rows = new List<Dictionary<string, object>>();
            var info = new List<Dictionary<string, object>>();
            var blocks = new List<Dictionary<string, object>>();
            var total = 0;
            var noRoom = 0;
            foreach (var part in parts)
            {
                noRoom += part.NoRoom;
                var found = TagAddress.Search(part.Usages, query, contains, part.Tags, out var address);
                if (address != null) addresses.Add((plcCount > 1 ? part.Plc + ": " : "") + address.Text());
                total += found.Count;
                accesses.AddRange(found.Select(u => u.Access));
                onlyContain += found.Count(u => !CrossReference.Matches(u, query, false) && address?.IsUse(u) != true);
                foreach (var g in found.GroupBy(u => u.Block + (plcCount > 1 ? " (" + part.Plc + ")" : "")))
                    byBlock[g.Key] = g.Select(u => u.Access).ToList();
                foreach (var u in found.Take(Math.Max(0, maxRows - rows.Count)))
                {
                    var row = new Dictionary<string, object>
                    {
                        ["operand"] = u.Operand,
                        ["access"] = u.Access,
                        ["block"] = u.Block,
                        ["where"] = u.Where + (string.IsNullOrEmpty(u.NetworkTitle) || u.Place != null ? "" : " (" + u.NetworkTitle + ")"),
                        ["instruction"] = u.Context,
                    };
                    if (plcCount > 1) row["plc"] = part.Plc;   // one PLC: named once above the rows (Line1, 2026-12-21: 122 times in one answer)
                    rows.Add(row);
                }
                if (part.About != null) blocks.Add(part.About);
                info.Add(part.Index);
            }
            var answer = new Dictionary<string, object>
            {
                ["query"] = query,
                ["plc"] = parts.FirstOrDefault()?.Plc,
                ["count"] = total,
                // all uses, also those left out (it counted only the listed ones: "149x read, 51x written" of 307)
                ["summary"] = total == 0 ? null : Counts(accesses),
                // V20, a really full disk, 2026-12-29: count 0 while no block could be read
                ["incomplete"] = noRoom == 0 ? null : noRoom + (noRoom == 1 ? " block or table" : " blocks and tables") + " could not be read because the disk is full: uses are missing here, also when count is 0. " +
                                 "Free some space, then search again.",
                ["usages"] = rows,
                ["index"] = info,
            };
            if (plcCount != 1 || answer["plc"] == null) answer.Remove("plc");
            if (noRoom == 0) answer.Remove("incomplete");
            if (addresses.Count > 0) answer["address"] = string.Join(" ", addresses);
            if (blocks.Count > 0) answer["searched_block"] = blocks;
            // seen on V20: "Main" gave 240 uses, all of them of members like maint_switch; the block itself has none
            if (onlyContain > 0)
                answer["other_names"] = (onlyContain == total ? "None of these uses is of '" + query + "' itself: the names only contain that text"
                                                              : onlyContain + " of the " + total + " uses are of other names that only contain '" + query + "' (listed last)") +
                                        ". contains=false leaves them out.";
            // a DB with 1332 uses listed 148 of them, all in the first few blocks: say at least where the others are
            if (total > rows.Count || PlcOps.MaxListChars < Mcp.McpServer.AnswerChars(answer))
            {
                answer["used_in_blocks"] = byBlock.Count;
                answer["used_in"] = byBlock.OrderByDescending(b => b.Value.Count).ThenBy(b => b.Key, StringComparer.OrdinalIgnoreCase)
                                           .Take(MaxUsedIn).ToDictionary(b => b.Key, b => (object)Counts(b.Value));
                if (byBlock.Count > MaxUsedIn) answer["used_in_left_out"] = "The " + MaxUsedIn + " blocks with the most uses are named, of " + byBlock.Count + ".";
            }
            // seen on V20: a DB used everywhere came back as 62 KB
            var leftOutForSize = limit == null && PlcOps.FitAnswer(answer, rows);
            if (total > rows.Count)
            {
                answer["truncated"] = true;
                answer["left_out"] = (total - rows.Count) + " of " + total + " uses are left out" + (leftOutForSize ? " to keep the answer short" : "") +
                                     "; 'used_in' counts all of them by block. Ask for one member or a longer name (e.g. \"DB\".member.sub), or pass limit=" + total + " for all of them.";
            }
            return answer;
        }

        /// <summary>The users of some names, from the index brought up to date (or built) for it.</summary>
        internal sealed class KnownUses
        {
            public DateTime Built;
            public bool Refreshed;   // brought up to date just now (else: as it was when last built)
            public List<string> UsedBy = new List<string>();
            /// <summary>Of these, the instance DBs that are there only because the block is an FB: "Motor_DB" of Motor.</summary>
            public List<string> Instances = new List<string>();
            /// <summary>What could not be read, so a use in it is not seen (know-how protected, not compiled ...).</summary>
            public List<string> NotRead = new List<string>();
            /// <summary>The users of other names, from the same index.</summary>
            public Func<List<string>, List<string>> UsersOf = _ => new List<string>();
        }

        /// <summary>
        /// The blocks, DBs, data types and tag tables that use any of these names (a block, DB or tag; also their members), as
        /// the index of this PLC knows them after re-reading what changed since it was built, or building it (about a minute for 1000 objects; the
        /// progress text says so). When that fails: what an earlier index knew, or null. Uses in <paramref name="self"/> (a block name, or "tag table " and its name) itself and of locals (#name) are left out.
        /// </summary>
        public static KnownUses Known(TiaSession session, PlcRef plc, IEnumerable<string> names, string self)
        {
            PlcIndex index = null;
            var notRead = new List<string>();
            // blocks changed since it was built: a call added a minute ago must be named too (reviewer, 2026-12-07). Only the
            // changed ones are read again (7 s on the 500-block F-CPU copy with nothing changed); if that fails, what it knew
            var refreshed = false;
            try
            {
                var now = Update(session, plc);
                index = now.Index;
                refreshed = true;
                notRead = now.Failed.Where(f => !f.StartsWith(self + ": ", StringComparison.OrdinalIgnoreCase)).ToList();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                Log.Warn("Known uses: the index was not brought up to date: " + e.Message);
                index = Load(FilePath(Backups.ProjectName(session), plc.Label));
                // built from another project with this name (a copy, or the other TIA Portal version's upgrade): not this project's uses
                if (index == null || index.Format != CurrentFormat || !Staging.SameProject(index.Project, index.ProjectPath, Backups.ProjectName(session), plc.ProjectPath)) return null;
            }
            var (users, instances) = Users(index, names, self);
            return new KnownUses { Built = index.Updated, Refreshed = refreshed, UsedBy = users, Instances = instances, NotRead = notRead, UsersOf = of => Users(index, of, null).users };
        }

        static (List<string> users, List<string> instances) Users(PlcIndex index, IEnumerable<string> names, string self)
        {
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var n in names.Where(n => !string.IsNullOrWhiteSpace(n)))
            {
                wanted.Add(CrossReference.Normalize(n));
                wanted.Add(CrossReference.Normalize("\"" + n.Trim().Trim('"') + "\""));      // a tag may be called M10: not the address %M10
            }
            var users = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            var instances = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in index.Blocks.Values.SelectMany(b => b.Usages))
            {
                if (u.Block == null) continue;
                var user = u.BlockType == "PlcTagTable" ? "tag table " + u.Block : u.Block;   // tag tables and blocks may share a name
                if (string.Equals(user, self, StringComparison.OrdinalIgnoreCase)) continue;
                if ((u.Operand ?? "").TrimStart().StartsWith("#", StringComparison.Ordinal)) continue;
                var o = CrossReference.Normalize(u.Operand);
                var cut = o.IndexOfAny(new[] { '.', '[' });
                // "Line.Start".x: the name itself has a dot
                var quoted = System.Text.RegularExpressions.Regex.Match(u.Operand ?? "", "^\\s*\"([^\"]+)\"");
                if (wanted.Contains(o) || (cut > 0 && wanted.Contains(o.Substring(0, cut))) || (quoted.Success && wanted.Contains(quoted.Groups[1].Value.Trim().ToLowerInvariant()))) users.Add(user); else continue;
                if (u.BlockType == "InstanceDB") instances.Add(user);
            }
            return (users.ToList(), instances.ToList());
        }

        internal static TimeSpan RetryFailedAfter = TimeSpan.FromMinutes(10);

        /// <summary>
        /// What could not be read, grouped by reason and capped: 561 entries of the same licence error made a 118 KB answer.
        /// "FOB_RTG1: know-how protected", or "561 items (e.g. A, B, C): Necessary license ... is missing."
        /// </summary>
        internal static List<string> NotIndexed(List<string> failed)
        {
            if (failed == null || failed.Count == 0) return null;
            const int maxLines = 10;
            var groups = failed
                .Select(f => { var i = f.IndexOf(": ", StringComparison.Ordinal); return (name: i < 0 ? f : f.Substring(0, i), why: i < 0 ? "" : f.Substring(i + 2)); })
                .Select(x => (x.name, why: System.Text.RegularExpressions.Regex.Replace(x.why, @"\s+", " ").Trim()))
                .GroupBy(x => x.why).OrderByDescending(g => g.Count()).ToList();
            var lines = groups.Take(maxLines).Select(g => g.Count() == 1
                ? g.First().name + ": " + g.Key
                : g.Count() + " items (e.g. " + string.Join(", ", g.Take(3).Select(x => x.name)) + "): " + g.Key).ToList();
            if (groups.Count > maxLines) lines.Add("... and " + groups.Skip(maxLines).Sum(g => g.Count()) + " more, for other reasons");
            return lines;
        }

        const int MaxUsedIn = 100;

        static string Counts(IEnumerable<string> accesses) => string.Join(", ", accesses.GroupBy(a => a).Select(g => g.Count() + "x " + AccessName(g.Key)));

        static string AccessName(string access) =>
            access == "R" ? "read" : access == "W" ? "written" : access == "RW" ? "read/written" : access == "Call" ? "called" : access == "Param" ? "passed to a call" :
            access == "Declaration" ? "declared" : access == "Multiinstance" ? "multi-instance" : access == "InstanceDB" ? "instance DB" : access;
    }
}
