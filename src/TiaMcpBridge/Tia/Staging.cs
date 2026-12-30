using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using TiaMcpBridge.Setup;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Review mode: instead of changing TIA Portal, the write tools put their change here as a "pending change".
    /// The user reviews it in the app and applies it (or discards it). Stored as &lt;id&gt;.json + &lt;id&gt;.payload in
    /// %LOCALAPPDATA%\TiaMcpBridge\staging (inside the Microsoft Store Claude Desktop's folder for the extension;
    /// the app reads and updates both places). Finished ones go to its folder "done".
    /// </summary>
    internal static class Staging
    {
        public static class Kinds
        {
            public const string Source = "source", Xml = "xml", Tags = "tags", Delete = "delete", Restore = "restore", Module = "module", Network = "network", IoSystem = "iosystem", Port = "port";
        }

        public static class States
        {
            public const string Pending = "pending", Applied = "applied", Discarded = "discarded", Failed = "failed";
        }

        internal sealed class Item
        {
            [JsonPropertyName("id")] public string Id { get; set; }
            [JsonPropertyName("time")] public DateTime Time { get; set; }
            [JsonPropertyName("project")] public string Project { get; set; }
            /// <summary>The project file it was made for (null in changes staged before 2026-12-07: then the name decides).</summary>
            [JsonPropertyName("project_path")] public string ProjectPath { get; set; }
            [JsonPropertyName("plc")] public string Plc { get; set; }
            [JsonPropertyName("tool")] public string Tool { get; set; }
            [JsonPropertyName("kind")] public string Kind { get; set; }
            /// <summary>The blocks / types / tag table this change creates or replaces (or deletes).</summary>
            [JsonPropertyName("targets")] public List<string> Targets { get; set; } = new List<string>();
            [JsonPropertyName("source_type")] public string SourceType { get; set; }   // scl, db, udt, awl
            [JsonPropertyName("xml_kind")] public string XmlKind { get; set; }         // block, type, tagtable
            [JsonPropertyName("folder")] public string Folder { get; set; }
            [JsonPropertyName("table")] public string Table { get; set; }
            [JsonPropertyName("backup")] public string Backup { get; set; }             // restore: backup id
            [JsonPropertyName("allow_language_change")] public bool AllowLanguageChange { get; set; }
            [JsonPropertyName("allow_without_backup")] public bool AllowWithoutBackup { get; set; }
            /// <summary>A delete the user wants although it is still used. A change staged before 2026-12-29 has it in its summary only.</summary>
            [JsonPropertyName("allow_in_use")] public bool AllowInUse { get; set; }
            [JsonPropertyName("allow_other_project")] public bool AllowOtherProject { get; set; }   // restore: allowed from another project or PLC
            /// <summary>tia_write_source: the number asked for, and whether to compile after Apply (null in changes staged before: compile).</summary>
            [JsonPropertyName("number")] public int? Number { get; set; }
            [JsonPropertyName("compile")] public bool? Compile { get; set; }
            [JsonPropertyName("compile_all")] public bool CompileAll { get; set; }
            /// <summary>tia_edit_source: what the block looked like when the change was made (<see cref="SourceEdit.Fingerprint"/>); another one by now is refused.</summary>
            [JsonPropertyName("based_on")] public string BasedOn { get; set; }
            /// <summary>Chosen by a person in the app (the Ports tab), not proposed by Claude.</summary>
            [JsonPropertyName("by_person")] public bool ByPerson { get; set; }
            [JsonPropertyName("summary")] public string Summary { get; set; }
            [JsonPropertyName("status")] public string Status { get; set; } = States.Pending;
            [JsonPropertyName("result")] public string Result { get; set; }
            [JsonPropertyName("done")] public DateTime? Done { get; set; }
            /// <summary>When its apply began (null in changes applied before 2026-12-24): what the change log has from then to Done is this change's.</summary>
            [JsonPropertyName("applying")] public DateTime? Applying { get; set; }
            // whether an applied change was saved: see "applied, but was the project saved?"
            [JsonPropertyName("file_time")] public long? FileTime { get; set; }
            [JsonPropertyName("portal")] public string Portal { get; set; }
            [JsonPropertyName("saved")] public DateTime? Saved { get; set; }
            /// <summary>An applied change that is not known to be saved: NotSaved or MayBeLost; else null.</summary>
            [JsonIgnore] public string SaveState { get; set; }
            [JsonIgnore] public string Dir { get; set; }
            public string JsonPath => Path.Combine(Dir, Id + ".json");
            public string PayloadPath => Path.Combine(Dir, Id + ".payload");

            public Dictionary<string, object> Describe()
            {
                var d = Described();
                if (SaveState != null) d["saved"] = SaveState;
                return d;
            }

            Dictionary<string, object> Described() => new Dictionary<string, object>
            {
                ["id"] = Id,
                ["time"] = Time.ToString("yyyy-MM-dd HH:mm:ss"),
                ["plc"] = Plc,
                ["kind"] = Kind,
                ["targets"] = Targets,
                ["summary"] = Summary,
                ["status"] = Status,
                ["result"] = Result,
            };
        }

        static string root;

        /// <summary>This process's staging folder (tests set it).</summary>
        public static string Root
        {
            get => root ?? Path.Combine(SetupPaths.DataDir, "staging");
            set => root = value;
        }

        /// <summary>All staging folders: this one and, unless set explicitly, the Microsoft Store Claude Desktop's copy.</summary>
        public static List<string> Roots()
        {
            var roots = new List<string> { Root };
            if (root == null) roots.AddRange(SetupPaths.DataDirCandidates().Select(d => Path.Combine(d, "staging")));
            return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ------------------------------------------------------------- review mode switch

        const string ModeFile = "review-mode.on";
        static bool? forced;

        /// <summary>Tests: force the mode on or off (null = from the extension setting / the app's switch).</summary>
        public static bool? Forced { get => forced; set => forced = value; }

        /// <summary>
        /// On when the extension setting says so (TIA_MCP_REVIEW), or when the app's "Review first" switch is on
        /// (a marker file in every data folder, so the bridge inside Claude Desktop sees it too).
        /// </summary>
        public static bool ReviewMode
        {
            get
            {
                if (forced.HasValue) return forced.Value;
                if (ReviewModeFromSetting) return true;
                return Roots().Any(r => File.Exists(Path.Combine(r, ModeFile)));
            }
        }

        /// <summary>True when the extension setting turns it on (the app's switch cannot turn it off then).</summary>
        public static bool ReviewModeFromSetting
        {
            get
            {
                return Switches.On(Environment.GetEnvironmentVariable("TIA_MCP_REVIEW"), "TIA_MCP_REVIEW");
            }
        }

        public static void SetReviewMode(bool on)
        {
            foreach (var r in Roots())
            {
                try
                {
                    var file = Path.Combine(r, ModeFile);
                    if (on) { Directory.CreateDirectory(r); File.WriteAllText(file, "Claude's changes wait in the TIA MCP Bridge app until they are applied."); }
                    else if (File.Exists(file)) File.Delete(file);
                }
                catch (Exception e) { Log.Warn("Could not switch review mode in " + r + ": " + e.Message); }
            }
        }

        // ------------------------------------------------------------- store

        public static Item Stage(TiaSession session, PlcRef plc, string tool, string kind, string payload, Action<Item> fill)
        {
            WhatChanged.ChangeStaged();
            var item = new Item
            {
                Id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "_" + Guid.NewGuid().ToString("N").Substring(0, 6),
                Time = DateTime.Now,
                Project = SafeProject(session),
                ProjectPath = plc?.ProjectPath ?? SafeProjectPath(session),
                Plc = plc?.Label,
                Tool = tool,
                Kind = kind,
                Dir = Root,
            };
            fill?.Invoke(item);
            Phases.Mark("staging: describe");
            Directory.CreateDirectory(item.Dir);
            try
            {
                var needs = DependsOn(item, payload).Select(o => o.Id).ToList();
                if (needs.Count > 0) item.Summary = (item.Summary ?? "") + " – needs " + string.Join(", ", needs) + " applied first";
            }
            catch { /* only a hint */ }
            Phases.Mark("staging: depends on");
            SharedFile.WriteBoth(item.PayloadPath, payload ?? "", item.JsonPath, Json(item));
            Log.Info("Staged " + kind + " for review: " + string.Join(", ", item.Targets) + " (" + item.Id + ")");
            return item;
        }

        static string SafeProject(TiaSession session)
        {
            try { return session == null ? null : Backups.ProjectName(session); }
            catch { return null; }
        }

        static string SafeProjectPath(TiaSession session)
        {
            try { return session == null ? null : TiaSession.ProjectPath(session.CurrentProjectOrNull()); }
            catch { return null; }
        }

        /// <summary>
        /// Whether a change belongs to this project: the same project file when both are known (two copies of a project, or a
        /// project and its upgrade, can have the same name), else the same name; unknown on either side counts as the same.
        /// </summary>
        public static bool SameProject(string name, string path, string otherName, string otherPath)
        {
            if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(otherPath)) return SamePath(path, otherPath);
            return string.IsNullOrEmpty(name) || string.IsNullOrEmpty(otherName) || string.Equals(name, otherName, StringComparison.OrdinalIgnoreCase);
        }

        static bool SamePath(string a, string b)
        {
            return ProjectFiles.Same(a, b);
        }

        static string Describe(string name, string path) =>
            "'" + (name ?? "?") + "'" + (string.IsNullOrEmpty(path) ? "" : " (" + path + ")");

        static bool SameProject(Item a, Item b) => SameProject(a.Project, a.ProjectPath, b.Project, b.ProjectPath);

        /// <summary>The changes waiting for review for this PLC of this project (the write tools ask: a pending block, its number).</summary>
        public static List<Item> Pending(PlcRef plc) =>
            List(pendingOnly: true).Where(i => string.Equals(i.Plc, plc.Label, StringComparison.OrdinalIgnoreCase) &&
                                               SameProject(i.Project, i.ProjectPath, plc.Project, plc.ProjectPath)).ToList();

        /// <summary>A further change to a block that is still pending (e.g. a network added to a new block): the payload is replaced.</summary>
        public static void UpdatePayload(Item item, string payload, string addition)
        {
            using (Claim(item)) UpdatePayloadClaimed(item, payload, addition);
        }

        static void UpdatePayloadClaimed(Item item, string payload, string addition)
        {
            var current = Current(item.Id) ?? item;
            if (current.Status != States.Pending) throw new UserError("Change " + item.Id + " is " + current.Status + "; it cannot be extended.");
            var summary = Regex.Replace(item.Summary ?? "", @" – needs .* applied first$", "");
            summary += (string.IsNullOrEmpty(addition) ? "" : ", then " + addition);
            try
            {
                var needs = DependsOn(item, payload).Select(o => o.Id).ToList();
                if (needs.Count > 0) summary += " – needs " + string.Join(", ", needs) + " applied first";
            }
            catch { /* only a hint */ }
            var before = item.Summary;
            item.Summary = summary;
            try { SharedFile.WriteBoth(item.PayloadPath, payload ?? "", item.JsonPath, Json(item)); }
            catch { item.Summary = before; throw; }
        }

        // ------------------------------------------------------------- two processes, one folder
        // The app and the server (and a second server) share this folder. Seen in a stress test: a save failed with "used by
        // another process" while the other side was reading the file (a status lost: an applied change stayed pending), a
        // reader saw half a file (the change vanished from the list), and both sides could apply the same change at once.

        [ThreadStatic] static HashSet<string> claimedHere;

        /// <summary>
        /// Only one process applies, discards or extends a change at a time: a lock file next to it, held while working and
        /// deleted on close. The other process is refused at once (an apply can take minutes in TIA Portal).
        /// </summary>
        internal static IDisposable Claim(Item item)
        {
            claimedHere = claimedHere ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!claimedHere.Add(item.Id)) return new Released(null, null);            // this thread holds it already
            Directory.CreateDirectory(item.Dir);
            try
            {
                var lockFile = new FileStream(Path.Combine(item.Dir, item.Id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite,
                                              FileShare.None, 1, FileOptions.DeleteOnClose);
                return new Released(lockFile, item.Id);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                claimedHere.Remove(item.Id);
                throw new UserError("Change " + item.Id + " is being applied or discarded right now in another window (the TIA MCP Bridge app or " +
                                    "Claude). Nothing was done; tia_pending_changes shows its status in a moment.");
            }
        }

        sealed class Released : IDisposable
        {
            readonly FileStream lockFile;
            readonly string id;
            public Released(FileStream lockFile, string id) { this.lockFile = lockFile; this.id = id; }
            public void Dispose()
            {
                if (id == null) return;
                claimedHere?.Remove(id);
                lockFile.Dispose();
            }
        }

        /// <summary>Written to a temporary file first, then renamed over in one step (<see cref="SharedFile.WriteWhole"/>).</summary>
        static void WriteWhole(string path, string text) => SharedFile.WriteWhole(path, text);

        /// <summary>Reads a file without keeping the other process from replacing it meanwhile.</summary>
        static string ReadShared(string path)
        {
            FilesRead++;
            return SharedFile.ReadShared(path);
        }

        /// <summary>Staged files this thread has read: a test counts them (a clock measured the disk instead).</summary>
        [ThreadStatic] internal static int FilesRead;

        public static void Save(Item item) => WriteWhole(item.JsonPath, Json(item));

        static string Json(Item item) => JsonSerializer.Serialize(item, new JsonSerializerOptions { WriteIndented = true });

        public static string Payload(Item item)
        {
            // While another process replaces the payload, its name can be missing or delete-pending for a moment: the
            // .NET Framework concurrency test read "" about once in 300 reads (2026-12-14). Read again for up to 0.5 s, but
            // only while it is being written (its temp file is there, or the name is back); a file that is really gone is
            // answered at once (reviewer, 2026-12-14: 20 broken changes must not cost 10 s).
            for (var attempt = 0; ; attempt++)
            {
                try { return ReadShared(item.PayloadPath); }
                catch (DirectoryNotFoundException) { return ""; }
                catch (FileNotFoundException) when (PutAwayMeanwhile(item)) { }                        // read again there
                catch (FileNotFoundException) when (attempt < 50 && BeingWritten(item)) { System.Threading.Thread.Sleep(10); }
                catch (FileNotFoundException) { return ""; }
                catch (Exception e) when ((e is UnauthorizedAccessException || e is IOException) && attempt < 50) { System.Threading.Thread.Sleep(10); }
            }
        }

        static bool BeingWritten(Item item)
        {
            try
            {
                return File.Exists(item.PayloadPath) ||
                       Directory.GetFiles(item.Dir, "~" + Path.GetFileName(item.PayloadPath) + ".*.tmp").Length > 0;
            }
            catch { return false; }
        }

        /// <summary>A pending change whose file is gone (deleted by hand, a disk tool): it cannot be shown or applied, only discarded.</summary>
        public static bool IsBroken(Item item) =>
            item?.Dir != null && !BeingWritten(item);

        static string BrokenText(Item item) =>
            "broken: the file of this change (" + Path.GetFileName(item.PayloadPath) + ") is missing, so it cannot be shown or applied. " +
            "Nothing was changed in TIA Portal; discard it.";

        /// <summary>Staged changes, oldest first. Without filters all of them.</summary>
        public static List<Item> List(string project = null, bool pendingOnly = false, string projectPath = null) => List(project, pendingOnly, projectPath, settle: true);

        static List<Item> List(string project, bool pendingOnly, string projectPath, bool settle)
        {
            var all = new List<Item>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in Roots().Where(Directory.Exists))
                foreach (var json in Directory.GetFiles(dir, "*.json"))
                {
                    Item item;
                    try { item = JsonSerializer.Deserialize<Item>(ReadShared(json)); }
                    catch { continue; }
                    if (item == null || string.IsNullOrEmpty(item.Id) || !seen.Add(item.Id)) continue;
                    item.Dir = dir;
                    if (TooOld(item)) { Forget(item); continue; }
                    all.Add(item);
                }
            if (settle) Settle(all);
            PutAway(all);
            Sweep();
            var list = new List<Item>();
            foreach (var item in all)
            {
                if (item.Status == States.Pending) MarkIfInterrupted(item);
                if (item.Status == States.Pending && IsBroken(item)) item.Result = BrokenText(item);
                if (pendingOnly && item.Status != States.Pending) continue;
                if (project != null && item.Project != null && !string.Equals(item.Project, project, StringComparison.OrdinalIgnoreCase)) continue;
                if (projectPath != null && !SameProject(item.Project, item.ProjectPath, project, projectPath)) continue;
                list.Add(item);
            }
            return list.OrderBy(i => i.Time).ToList();
        }

        /// <summary>
        /// An applied or discarded change is kept this long after it finished, then deleted (a week of tests left 1,700 of them, and the
        /// app read them all on every refresh, 2026-12-21). Pending and failed changes stay until someone applies or discards them; the
        /// backups and the change log, which undo and the history use, are not touched.
        /// </summary>
        internal static TimeSpan KeepFinished { get; set; } = TimeSpan.FromDays(30);

        static bool TooOld(Item item) =>
            (item.Status == States.Applied || item.Status == States.Discarded) && item.Done.HasValue && item.Done.Value < DateTime.Now - KeepFinished;

        // ------------------------------------------------------------- finished ones out of the way
        // Every listing read every change ever staged (2,324 on the test VM, 2026-12-29). What is finished for good goes to staging\done:
        // discarded, or applied and saved (or it can never be known). Failed ones stay, someone has to decide; so do applied ones that are not
        // saved yet, they may wait again. Nobody may take "not in the folder" for "still pending": Current looks in both places.

        internal const string DoneFolder = "done";
        /// <summary>How many finished ones are listed after the waiting ones, and how many one listing puts away at most (the app lists on its window's thread).</summary>
        internal const int Few = 10, MostMoves = 100;
        static DateTime restUntil, swept;

        static bool Finished(Item i) => i.Status == States.Discarded || i.Status == States.Applied && (i.Saved.HasValue || i.FileTime == null || string.IsNullOrEmpty(i.ProjectPath));

        static void PutAway(List<Item> items)
        {
            if (DateTime.UtcNow < restUntil) return;
            foreach (var item in items.Where(Finished).Take(MostMoves))
            {
                try { using (Claim(item)) PutAwayClaimed(item); }
                catch (UserError) { }                                                          // another process has it just now
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    restUntil = DateTime.UtcNow.AddMinutes(1);
                    Log.Warn("Could not move the finished change " + item.Id + " to " + DoneFolder + ": " + e.Message);
                    return;
                }
            }
        }

        /// <summary>The payload first: cut off in between, the .json is still in its old place and the next listing finishes the move.</summary>
        static void PutAwayClaimed(Item item)
        {
            if (!File.Exists(item.JsonPath)) return;                                            // the other process was quicker
            var done = Path.Combine(item.Dir, DoneFolder);
            Directory.CreateDirectory(done);
            var name = item.Id;
            // an older version of the app, with a list from before, can have written the .json once more: both are kept
            for (var n = 2; File.Exists(Path.Combine(done, name + ".json")); n++) name = item.Id + "_" + n;
            if (File.Exists(item.PayloadPath)) File.Move(item.PayloadPath, Path.Combine(done, name + ".payload"));
            File.Move(item.JsonPath, Path.Combine(done, name + ".json"));
            if (name == item.Id) item.Dir = done;
        }

        /// <summary>The caller's copy is from before the move: it now points to the new place.</summary>
        static bool PutAwayMeanwhile(Item item)
        {
            var done = Path.Combine(item.Dir, DoneFolder);
            if (!File.Exists(Path.Combine(done, item.Id + ".payload"))) return false;
            item.Dir = done;
            return true;
        }

        /// <summary>A change as it is on disk now, waiting or finished; null when there is none. First the staging folder, then done: a change only ever moves that way.</summary>
        static Item Current(string id)
        {
            var waiting = List().FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));
            if (waiting != null) return waiting;
            if (string.IsNullOrEmpty(id) || !Regex.IsMatch(id, @"^[\w\-]+$")) return null;
            return Roots().Select(r => ReadDone(new FileInfo(Path.Combine(r, DoneFolder, id + ".json")))).FirstOrDefault(i => i != null);
        }

        // finished changes do not change any more: each is read once
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Item> doneRead = new System.Collections.Concurrent.ConcurrentDictionary<string, Item>(StringComparer.OrdinalIgnoreCase);

        static Item ReadDone(FileInfo json)
        {
            if (doneRead.TryGetValue(json.FullName, out var known)) return known;
            try
            {
                if (!json.Exists) return null;
                var item = JsonSerializer.Deserialize<Item>(ReadShared(json.FullName));
                if (string.IsNullOrEmpty(item?.Id)) return null;
                item.Dir = json.DirectoryName;
                return doneRead[json.FullName] = item;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException) { return null; }
        }

        static List<FileInfo> DoneFiles() =>
            Roots().Select(r => new DirectoryInfo(Path.Combine(r, DoneFolder))).Where(d => d.Exists).SelectMany(d => d.GetFiles("*.json")).OrderByDescending(f => f.LastWriteTimeUtc).ToList();

        /// <summary>
        /// What the app and tia_pending_changes list, the same rule for both: the waiting ones first (oldest first), then the failed ones, then
        /// the last few others, newest first. all: every finished one too; since: every one finished since then.
        /// </summary>
        public static List<Item> Listed(string project, string projectPath, bool all = false, DateTime? since = null, List<Item> here = null)
        {
            here = here ?? List(project, projectPath: projectPath);
            var ids = new HashSet<string>(here.Select(i => i.Id), StringComparer.OrdinalIgnoreCase);
            var files = DoneFiles();
            // for the last few, a project's own may lie behind those of others: looked for among the newest 200
            if (!all) files = since.HasValue ? files.Where(f => f.LastWriteTime >= since.Value).ToList() : files.Take(200).ToList();
            var others = files.Select(ReadDone).Where(i => i != null && ids.Add(i.Id) && !TooOld(i) && (project == null || i.Project == null || string.Equals(i.Project, project, StringComparison.OrdinalIgnoreCase)) &&
                                                           (projectPath == null || SameProject(i.Project, i.ProjectPath, project, projectPath)));
            int Rank(Item i) => i.Status == States.Pending ? 0 : i.Status == States.Failed ? 1 : i.SaveState == MayBeLost ? 2 : 3;
            var ranked = here.Concat(others).OrderBy(Rank).ThenBy(i => Rank(i) == 0 ? i.Time.Ticks : -(i.Done ?? i.Time).Ticks).ToList();
            if (all) return ranked;
            var finished = ranked.Where(i => Rank(i) == 3).ToList();
            var keep = new HashSet<Item>(since.HasValue ? finished.Where(i => (i.Done ?? i.Time) >= since.Value) : finished.Take(Few));
            return ranked.Where(i => Rank(i) < 3 || keep.Contains(i)).ToList();
        }

        /// <summary>The 30 days hold in done too: looked at once a day, by the files' dates.</summary>
        static void Sweep()
        {
            if (DateTime.UtcNow < swept.AddDays(1)) return;
            swept = DateTime.UtcNow;
            try { foreach (var f in DoneFiles().Where(f => f.LastWriteTime < DateTime.Now - KeepFinished)) if (ReadDone(f) is Item old && TooOld(old)) { doneRead.TryRemove(f.FullName, out _); Forget(old); } }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { Log.Warn("Could not look through " + DoneFolder + ": " + e.Message); }
        }

        /// <summary>Tests: as a process that has just started.</summary>
        internal static void ForgetDone() { doneRead.Clear(); swept = default; restUntil = default; }

        static void Forget(Item item)
        {
            try
            {
                if (File.Exists(item.PayloadPath)) File.Delete(item.PayloadPath);
                File.Delete(item.JsonPath);
            }
            catch (Exception e) { Log.Warn("Could not delete the finished change " + item.Id + ": " + e.Message); }
        }

        // ------------------------------------------------------------- applied, but was the project saved?
        // An applied change is in TIA Portal's memory until someone saves there. V20 and V21 (measured 2026-12-22): the project file's
        // time changes with every save, by the bridge or the user, and with nothing else: not when it is opened, changed, compiled or closed
        // without saving. So: another time than at the apply = saved; the same time and that TIA Portal gone (or the project closed) = never saved.

        public const string NotSaved = "not saved in TIA Portal yet";
        public const string MayBeLost = "may be lost: TIA Portal has closed, and the project file cannot be read to see whether it was saved before";

        /// <summary>What one listing asks Windows once: file times and running TIA Portals.</summary>
        sealed class Look
        {
            readonly Dictionary<string, long?> times = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
            readonly Dictionary<string, bool> ended = new Dictionary<string, bool>(StringComparer.Ordinal);
            public long? Time(string file) => times.TryGetValue(file, out var t) ? t : times[file] = FileTimeSoon(file);
            public bool Ended(string portal) => ended.TryGetValue(portal, out var e) ? e : ended[portal] = TiaSession.HasEnded(portal);
        }

        /// <summary>How long a listing waits for a project file, and how long it then leaves a file alone that did not answer.</summary>
        internal static TimeSpan FileWait { get; set; } = TimeSpan.FromSeconds(1);
        static readonly TimeSpan FileRest = TimeSpan.FromMinutes(1);
        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> silent =
            new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        internal static Func<string, long?> ReadFileTime { get; set; } = FileTimeOf;

        /// <summary>
        /// The app lists every 2 seconds on its window's thread, and Windows takes many seconds to give up on a server that is off: the
        /// listing waits a moment, then says "not known" (reviewer, 2026-12-22).
        /// </summary>
        static long? FileTimeSoon(string file)
        {
            if (silent.TryGetValue(file, out var until) && DateTime.UtcNow < until) return null;
            var read = System.Threading.Tasks.Task.Run(() => ReadFileTime(file));
            if (read.Wait(FileWait)) { silent.TryRemove(file, out _); return read.Result; }
            silent[file] = DateTime.UtcNow + FileRest;
            return null;
        }

        static long? FileTimeOf(string file)
        {
            try { var f = new FileInfo(file); return f.Exists ? f.LastWriteTimeUtc.Ticks : (long?)null; }
            catch (Exception e) when (!(e is OutOfMemoryException)) { return null; }
        }

        static void Settle(List<Item> all)
        {
            var look = new Look();
            var open = all.Where(NotSettled).ToList();
            foreach (var (item, by) in open.Select(i => (i, ReplacedBy(i, open))).ToList()) Settle(item, by, look);
        }

        static bool NotSettled(Item i) => i.Status == States.Applied && !i.Saved.HasValue && i.FileTime != null && !string.IsNullOrEmpty(i.ProjectPath);

        /// <summary>
        /// A later applied change that wrote (or deleted) the whole of the same blocks: only that one is worth offering again (two bridges, 2026-12-22:
        /// 103 changes waited again, all of the same six blocks). Tags are written one by one, so a later change of a table replaces nothing.
        /// </summary>
        static Item ReplacedBy(Item item, List<Item> applied)
        {
            if (item.Kind != Kinds.Source && item.Kind != Kinds.Xml) return null;
            bool Table(Item i) => i.XmlKind == "tagtable";
            return applied.Where(o => o != item && o.Done > item.Done && (o.Kind == Kinds.Source || o.Kind == Kinds.Xml || o.Kind == Kinds.Restore || (o.Kind == Kinds.Delete && o.XmlKind != "folder")) &&
                                      Table(o) == Table(item) && string.Equals(o.Plc, item.Plc, StringComparison.OrdinalIgnoreCase) && SameProject(o, item) &&
                                      item.Targets.Count > 0 && item.Targets.All(t => o.Targets.Contains(t, StringComparer.OrdinalIgnoreCase)))
                          .OrderByDescending(o => o.Done).FirstOrDefault();
        }

        static void Settle(Item item, Item by, Look look)
        {
            var ended = item.Portal != null && look.Ended(item.Portal);                     // before the file: it may be saved in between
            var time = look.Time(item.ProjectPath);
            if (time != null && time != item.FileTime) Change(item, i => i.Saved = DateTime.Now);
            else if (!ended) item.SaveState = NotSaved;
            else if (time == null) item.SaveState = MayBeLost;
            else WaitAgain(item, by, "TIA Portal closed before the project was saved");
        }

        /// <summary>An applied change that was never saved waits again; it is never applied by itself. Its backups stay.</summary>
        static bool WaitAgain(Item item, Item by, string why)
        {
            var (from, to) = (item.Applying, item.Done);
            if (!MarkWaiting(item, by, why)) return false;
            if (from.HasValue && to.HasValue) ChangeLog.Lost(item, from.Value, to.Value);        // the app marks it as changed no longer
            return true;
        }

        static bool MarkWaiting(Item item, Item by, string why) => Change(item, i =>
        {
            if (by != null)
            {
                i.Result = "applied, then replaced by the later change " + by.Id + ", and never saved: " + why;
                i.Status = States.Discarded;
                i.FileTime = null;
                return;
            }            i.Result = "applied " + (i.Done?.ToString("yyyy-MM-dd HH:mm") ?? "") + ", but never saved: " + why + ". It waits again: apply it again if it is still wanted, or discard it.";
            i.Status = States.Pending;
            i.Done = null;
            i.FileTime = null;
            i.Portal = null;
        });

        /// <summary>Changes a finished item on disk and here, unless another process works on it or has done it.</summary>
        static bool Change(Item item, Action<Item> change)
        {
            try
            {
                using (Claim(item))
                {
                    var onDisk = JsonSerializer.Deserialize<Item>(ReadShared(item.JsonPath));
                    if (onDisk.Status != States.Applied || onDisk.Saved.HasValue) return false;
                    onDisk.Dir = item.Dir;
                    change(onDisk);
                    Save(onDisk);
                }
                change(item);
                return true;
            }
            catch (Exception e) when (e is UserError || e is IOException || e is UnauthorizedAccessException || e is JsonException) { return false; }   // the next listing does it
        }

        /// <summary>
        /// The applied and never saved changes of this TIA Portal, for which <paramref name="lost"/> says so (their project closed there, or TIA Portal
        /// ended), wait again. Answers a sentence that names them, or "".
        /// </summary>
        public static string WaitAgainAfter(string portal, string why, Func<Item, bool> lost)
        {
            if (portal == null) return "";
            // not settled by the listing itself: this names them
            var gone = List(null, false, null, settle: false).Where(i => NotSettled(i) && i.Portal == portal && lost(i) && FileTimeOf(i.ProjectPath) == i.FileTime).ToList();
            var again = gone.Select(i => (item: i, by: ReplacedBy(i, gone))).ToList().Where(x => WaitAgain(x.item, x.by, why) && x.by == null).Select(x => x.item).ToList();            return Again(again);
        }

        static string Again(List<Item> again) => again.Count == 0 ? "" :
            " " + (again.Count == 1 ? "One change was" : again.Count + " changes were") + " applied there and never saved, so " + (again.Count == 1 ? "it is" : "they are") + " lost too: " +
            string.Join(", ", again.SelectMany(i => i.Targets).Distinct(StringComparer.OrdinalIgnoreCase).Take(10).Select(t => "'" + t + "'")) + (again.SelectMany(i => i.Targets).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 10 ? ", …" : "") +
            ". " + (again.Count == 1 ? "It waits" : "They wait") + " again under Pending changes (tia_pending_changes).";

        // ------------------------------------------------------------- an apply that was cut off
        /// <summary>Written before an apply touches TIA Portal, deleted after its status is saved.</summary>
        static string ApplyingPath(Item item) => Path.Combine(item.Dir, item.Id + ".applying");
        const int RoomForStatus = 64 * 1024;

        /// <summary>Frees the room the marker kept; its text and its time stay.</summary>
        static void GiveRoom(string marker)
        {
            try
            {
                var time = File.GetLastWriteTimeUtc(marker);
                using (var stream = new FileStream(marker, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    stream.SetLength(Math.Max(0, stream.Length - RoomForStatus));
                File.SetLastWriteTimeUtc(marker, time);
            }
            catch (Exception e) { Log.Warn("Could not free the room of " + marker + ": " + e.Message); }
        }

        static string LockPath(Item item) => Path.Combine(item.Dir, item.Id + ".lock");

        /// <summary>
        /// A change still pending whose apply began but never saved a status: the bridge or the app was stopped in the middle
        /// (reviewer, 2026-12-07). Its marker is there and nobody holds its lock (the lock file is deleted when the process that
        /// held it ends). It may be in TIA Portal already, so it is shown as failed with what to check, and can be applied again
        /// (which is safe: the same blocks or tags are written once more) or discarded.
        /// </summary>
        static void MarkIfInterrupted(Item item)
        {
            var marker = ApplyingPath(item);
            if (!File.Exists(marker) || File.Exists(LockPath(item))) return;   // not started, or running in another process now
            var started = File.GetLastWriteTime(marker);
            item.Status = States.Failed;
            item.Done = started;
            item.Result = "interrupted: an apply started " + started.ToString("yyyy-MM-dd HH:mm:ss") + " stopped before it finished (the bridge or " +
                          "the app was closed or crashed). It may be in TIA Portal already: look at " + string.Join(", ", item.Targets) +
                          " there, then apply it again or discard it.";
        }

        static void Forget(string path)
        {
            try { File.Delete(path); }
            catch (Exception e) { Log.Warn("Could not delete " + path + ": " + e.Message); }
        }

        public static Item Find(string id) =>
            Current(id) ?? throw new UserError("No pending change with id '" + id + "'. tia_pending_changes lists them with their ids.");

        /// <summary>Throws a pending (or failed) change away. A change that was applied meanwhile stays applied.</summary>
        public static void Discard(Item item)
        {
            using (Claim(item)) DiscardClaimed(item);
        }

        static void DiscardClaimed(Item item)
        {
            var current = Current(item.Id) ?? item;   // read again: it may have been applied meanwhile
            if (current.Status == States.Applied || current.Status == States.Discarded)
            {
                item.Status = current.Status;
                throw new UserError("This change was already " + current.Status + "; it cannot be discarded." + (current.Status == States.Applied ? " To undo it, restore the backup made before it (tia_list_backups, tia_restore_backup)." : ""));
            }
            current.Status = States.Discarded;
            current.Done = DateTime.Now;
            Save(current);
            Forget(ApplyingPath(current));
            item.Status = current.Status;
        }

        // ------------------------------------------------------------- applying (in the app, or by Claude when asked)

        /// <summary>Carries out a pending change in TIA Portal, with the usual backups and change log. Updates its status.</summary>
        public static object Apply(TiaSession session, Item item)
        {
            RefuseIfReadOnly("pending changes are not applied");
            using (WhatChanged.Watch())                                       // the app has no tool call around it
            {
                try { using (Claim(item)) return ApplyClaimed(session, item); }
                catch (Exception e) when (WhatChanged.Keep(e) || LogFailure(item, e)) { throw; }      // not reached: the filter only keeps what was changed and logs it
            }
        }

        /// <summary>Applies them in this order, going on after a failure; returns what failed and whether it changed anything, for the app's message.</summary>
        public static List<string> ApplyAll(TiaSession session, IEnumerable<Item> items)
        {
            var failed = new List<string>();
            foreach (var i in items)
            {
                var attached = session.AttachedTo;
                try { Apply(session, i); }
                catch (Exception e)
                {
                    failed.Add(string.Join(", ", i.Targets) + ": " + Failure(e));
                    if (attached != null && session.AttachedTo == null) break;            // TIA Portal is gone: the others still wait
                }
            }
            return failed;
        }

        /// <summary>Read-only (the extension's setting or --read-only) also holds for the app and the dashboard (reviewer, 2026-12-10).</summary>
        internal static void RefuseIfReadOnly(string what)
        {
            if (Switches.ReadOnly)
                throw new UserError("The bridge is read-only (" + Switches.ReadOnlyBecause + "): " + what + ". Nothing was changed in TIA Portal. " +
                                    "To change the project, " + Switches.HowToSwitchReadOnlyOff + ".");
        }

        static object ApplyClaimed(TiaSession session, Item item)
        {
            var onDisk = Current(item.Id);   // read again under the claim: finished meanwhile?
            if (onDisk != null && onDisk.Status != States.Pending && !(onDisk.Status == States.Failed && item.Status == States.Pending))
                item.Status = onDisk.Status;   // applied or discarded meanwhile (e.g. in another window or by Claude)
            else if (onDisk?.Status == States.Pending)
                item.Status = States.Pending;  // listed as interrupted before the claim; under it (the lock is ours) it is pending again
            if (item.Status != States.Pending) throw new UserError("Change " + item.Id + " is " + item.Status + ", not pending. tia_pending_changes lists the ones that wait.");
            // only finished ones are in done: never a second time, also when its .json there cannot be read just now
            if (onDisk == null && string.Equals(Path.GetFileName(item.Dir), DoneFolder, StringComparison.OrdinalIgnoreCase))
                throw new UserError("Change " + item.Id + " was finished before, so it is not applied again. Nothing was changed.");
            // a change applies only to the project it was made for: found by id among every staged change, it once went into
            // whatever project was open, also another copy or the other TIA Portal version's upgrade of it (reviewer, 2026-12-07)
            var openName = SafeProject(session);
            var openPath = SafeProjectPath(session);
            if (!SameProject(item.Project, item.ProjectPath, openName, openPath))
                throw new UserError("Change " + item.Id + " was made for project " + Describe(item.Project, item.ProjectPath) + ", but " +
                                    Describe(openName, openPath) + " is open in TIA Portal." +
                                    (string.Equals(item.Project, openName, StringComparison.OrdinalIgnoreCase) ? " They have the same name but are different files." : "") +
                                    " Nothing was changed. Open that project to apply it, or discard it.");
            if (IsBroken(item)) throw new UserError("Change " + item.Id + " is " + BrokenText(item));
            var plc = item.Kind == Kinds.Module || item.Kind == Kinds.Network || item.Kind == Kinds.IoSystem || item.Kind == Kinds.Port ? null : session.ResolvePlc(item.Plc);      // a station may have no PLC
            if (plc != null) CheckOrder(plc, item);
            var marker = ApplyingPath(item);
            var again = File.Exists(marker);
            // it also keeps the room for the status that is written afterwards: with none left the apply does not begin
            try { WriteWhole(marker, DateTime.Now.ToString("o") + " process " + System.Diagnostics.Process.GetCurrentProcess().Id + new string(' ', RoomForStatus)); }
            catch (IOException e) when (DiskRoom.IsFull(e))
            { throw new UserError("Nothing was changed: change " + item.Id + " was not applied, because " + e.Message + ". It still waits."); }
            object result;
            var began = DateTime.Now;
            try
            {
                var payload = Payload(item);
                switch (item.Kind)
                {
                    case Kinds.Source:
                        SourceEdit.RefuseChangedSince(plc, item);
                        // compiled as tia_write_source does without review mode: a block left uncompiled made the next call into it fail
                        result = PlcOps.WriteSource(session, plc, payload, null, item.SourceType, keepSource: false, compile: item.Compile ?? true,
                                                    allowLanguageChange: item.AllowLanguageChange, folder: item.Folder, number: item.Number, compileAll: item.CompileAll,
                                                    allowWithoutBackup: item.AllowWithoutBackup, tool: item.Tool ?? "tia_write_source");
                        break;
                    case Kinds.Xml:
                        result = PlcOps.ImportXml(session, plc, item.XmlKind, payload, item.Folder, tool: item.Tool ?? "tia_import_xml", allowWithoutBackup: item.AllowWithoutBackup);
                        break;
                    case Kinds.Tags:
                        var parts = JsonNode.Parse(payload);      // the tags, or since 2026-12-29 the tags and the constants
                        result = PlcOps.WriteTags(session, plc, item.Table, parts as JsonArray ?? parts["tags"] as JsonArray, constants: (parts as JsonObject)?["constants"] as JsonArray);
                        break;
                    case Kinds.Delete:
                        result = item.XmlKind == "tagtable" ? PlcOps.DeleteTagTable(session, plc, item.Targets.FirstOrDefault(), allowInUse: InUseAllowed(item), applying: true)
                               : item.XmlKind == "folder" ? PlcOps.DeleteFolder(session, plc, item.Targets.FirstOrDefault())
                               : PlcOps.DeleteBlock(session, plc, item.Targets.FirstOrDefault(), allowWithoutBackup: item.AllowWithoutBackup, allowInUse: InUseAllowed(item), applying: true);
                        break;
                    case Kinds.Restore:
                        result = PlcOps.RestoreBackup(session, plc, item.Backup, allowOtherProject: item.AllowOtherProject, allowWithoutBackup: item.AllowWithoutBackup);
                        break;
                    case Kinds.Module:
                        result = ModulePlug.Plug(session, ModulePlug.Plan.Read(payload));
                        break;
                    case Kinds.Network:
                        result = NetworkSettings.Apply(session, NetworkSettings.Plan.Read(payload));
                        break;
                    case Kinds.IoSystem:
                        result = IoSystems.Apply(session, IoSystems.Plan.Read(payload));
                        break;
                    case Kinds.Port:
                        result = PortSettings.Apply(session, PortSettings.Plan.Read(payload));
                        break;
                    default:
                        throw new UserError("Unknown kind of change: " + item.Kind);
                }
            }
            catch (Exception e)
            {
                // TIA Portal ended in the middle: what was not saved there is gone, this change with it, so it still waits (V20, 2026-12-22)
                if (session.LostDuring(e) is string lost)
                {
                    item.Result = "not applied: TIA Portal closed while it was being applied (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "); it waits to be applied again";
                    GiveRoom(marker);
                    Save(item);
                    Forget(marker);
                    ChangeLog.Lost(item, began, DateTime.Now);
                    throw new UserError(lost + " The pending change " + item.Id + " was not kept there: it still waits. Open the project again, then apply it again.") { ProjectChecked = true };
                }
                // no room for the backup: nothing was changed, and with room again it can go in (V20, a really full disk, 2026-12-29: it said
                // "try again" and was marked failed, so it had to be staged again)
                if (e is UserError full && full.NoRoom)
                {
                    item.Result = "not applied: no room on the disk for the backup (" + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + "); it waits to be applied again";
                    GiveRoom(marker);
                    Save(item);
                    Forget(marker);
                    throw new UserError(e.Message + " The change " + item.Id + " still waits.") { NoRoom = true };
                }
                item.Status = States.Failed;
                item.Result = Failure(e);
                item.Done = DateTime.Now;
                GiveRoom(marker);
                Save(item);
                Forget(marker);
                throw;
            }
            item.Status = States.Applied;
            item.FileTime = item.ProjectPath == null ? null : FileTimeOf(item.ProjectPath);
            item.Portal = session.PortalKey;
            item.Saved = null;
            item.Applying = began;
            item.Result = (again ? "applied again after an interrupted apply: " : "") + Mcp.ActivityJournal.Summarize(result);
            item.Done = DateTime.Now;
            GiveRoom(marker);
            try { Save(item); }
            catch (IOException e) when (DiskRoom.IsFull(e))
            {
                // TIA Portal has it: no failure, or it would be applied once more. The marker stays, so the list says "interrupted"
                Log.Warn("Change " + item.Id + " is applied, but its status could not be saved: " + e.Message);
                if (result is Dictionary<string, object> answer)
                    answer["status_not_saved"] = "The change is in TIA Portal, but that could not be noted: " + e.Message + ". The list will show it as interrupted: discard it there.";
                return result;
            }
            Forget(marker);
            return result;
        }

        /// <summary>Staged before the refusal was there, a delete named its uses in the summary the user saw on the review page: that stays enough.</summary>
        static bool InUseAllowed(Item item) => item.AllowInUse || (item.Summary ?? "").Contains(" · known uses: ");

        /// <summary>
        /// Of these users of some names (blocks, or "tag table " and its name): those that no longer use them once the waiting changes are
        /// applied, because they are deleted, or replaced by a version that does not mention any of the names.
        /// </summary>
        internal static List<string> GoneAfter(PlcRef plc, List<string> users, List<string> names)
        {
            var pending = Pending(plc).ToList();
            return users.Where(user =>
            {
                const string table = "tag table ";
                var isTable = user.StartsWith(table, StringComparison.OrdinalIgnoreCase);
                var name = isTable ? user.Substring(table.Length) : user;
                var last = pending.LastOrDefault(i => (i.XmlKind == "tagtable") == isTable && i.XmlKind != "folder" && i.Kind != Kinds.Tags && i.Kind != Kinds.Restore &&
                                                      i.Targets.Contains(name, StringComparer.OrdinalIgnoreCase));
                if (last == null) return false;
                if (last.Kind == Kinds.Delete) return true;
                string text;
                try { text = Payload(last); } catch (Exception e) { Log.Warn("Pending change " + last.Id + " not read: " + e.Message); return false; }
                return !string.IsNullOrEmpty(text) && !names.Any(n => text.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                                                      text.IndexOf(System.Security.SecurityElement.Escape(n), StringComparison.OrdinalIgnoreCase) >= 0);
            }).ToList();
        }

        /// <summary>
        /// Refuses to apply a change that uses a block another pending change creates (e.g. a network calling a new FB):
        /// importing it first would leave a call to a block that does not exist yet.
        /// </summary>
        static void CheckOrder(PlcRef plc, Item item)
        {
            if (item.Kind == Kinds.Delete || item.Kind == Kinds.Restore) return;
            var payload = Payload(item);
            // Failed changes count too: Apply all goes on after a failure, and the changes that need the failed one must not be applied.
            foreach (var other in DependsOn(item, payload, includeFailed: true).OrderBy(o => o.Status == States.Failed))   // a pending retry first
                foreach (var t in other.Targets)
                    if (!item.Targets.Contains(t, StringComparer.OrdinalIgnoreCase) && PlcOps.FindBlockOrType(plc, t) == null && Mentions(payload, t))
                        throw new UserError(other.Status == States.Failed
                            ? "Not applied: this change uses '" + t + "', which the change " + other.Id + " should have created, but that one failed (" +
                              other.Result + "). Fix it first."
                            : "Not applied yet: this change uses '" + t + "', which the pending change " + other.Id + " (" + other.Summary + ") creates. " +
                              "Apply that one first (or use Apply all, which goes in order).");
        }

        /// <summary>A failed change in full, as the log, the activity list and the pending change keep it: the reason, TIA Portal's own error, what to check.</summary>
        internal static string Failure(Exception e) => WhatChanged.Say(e, FailureText(e));

        static bool LogFailure(Item item, Exception e) { Log.Warn("Pending change " + item.Id + " (" + string.Join(", ", item.Targets) + ") not applied: " + Failure(e)); return false; }

        /// <summary>The error, with TIA Portal's own message when it gave one (e.g. why it could not generate blocks from a source).</summary>
        internal static string FailureText(Exception e)
        {
            if (FunctionRights.Explain(e) is string missingRight) return missingRight + " TIA Portal: " + e.Message.Trim();
            if ((e as UserError)?.Details is IDictionary<string, object> details && details.TryGetValue("error", out var tia) &&
                tia != null && !string.IsNullOrWhiteSpace(tia.ToString()))
                return e.Message + " TIA Portal: " + tia.ToString().Trim();
            return Offline.PlainWords.Said(e);
        }

        /// <summary>
        /// The order to apply several changes in: each after the changes it uses (e.g. a new FB before the network calling it),
        /// otherwise oldest first.
        /// </summary>
        public static List<Item> InApplyOrder(IEnumerable<Item> items)
        {
            var left = items.OrderBy(i => i.Time).ToList();
            // each change's dependencies once: asked again in every round, DependsOn read every staged file each time
            // (38 changes took 0.5 s with an empty history, and the history grows by every change ever staged)
            var needs = new Dictionary<string, HashSet<string>>();
            var pending = List(pendingOnly: true);
            foreach (var i in left)
            {
                try { needs[i.Id] = new HashSet<string>(DependsOn(i, Payload(i), pending).Select(d => d.Id)); }
                catch { needs[i.Id] = new HashSet<string>(); }
            }
            var ordered = new List<Item>();
            while (left.Count > 0)
            {
                var ids = new HashSet<string>(left.Select(i => i.Id));
                var next = left.FirstOrDefault(i => !needs[i.Id].Overlaps(ids)) ?? left[0];   // a cycle: keep the time order
                ordered.Add(next);
                left.Remove(next);
            }
            return ordered;
        }

        /// <summary>
        /// The app's question before Apply all: at most 15 changes, each summary on one short line. With every change and its
        /// whole summary (a network edit's runs to hundreds of characters), 38 changes made a box taller than the screen, its
        /// OK button out of reach.
        /// </summary>
        public static string ApplyAllQuestion(IList<Item> items)
        {
            const int shown = 15, width = 110;
            string Line(Item i)
            {
                var s = (i.Summary ?? string.Join(", ", i.Targets)).Replace("\r", " ").Replace("\n", " ");
                return "• " + (s.Length > width ? s.Substring(0, width - 1) + "…" : s);
            }
            var lines = items.Take(items.Count > shown ? shown - 1 : shown).Select(Line).ToList();
            if (items.Count > shown) lines.Add("… and " + (items.Count - (shown - 1)) + " more (all in the Pending changes list)");
            return "Apply all " + items.Count + " pending changes to TIA Portal?\n\n" + string.Join("\n", lines);
        }

        /// <summary>Other pending (with <paramref name="includeFailed"/> also failed) changes this one uses (by the names they create).</summary>
        public static List<Item> DependsOn(Item item, string payload = null, bool includeFailed = false) =>
            DependsOn(item, payload ?? Payload(item),
                      includeFailed ? List().Where(o => o.Status == States.Pending || o.Status == States.Failed).ToList() : List(pendingOnly: true));

        static List<Item> DependsOn(Item item, string payload, IEnumerable<Item> candidates)
        {
            return candidates
                .Where(o => o.Id != item.Id && string.Equals(o.Plc, item.Plc, StringComparison.OrdinalIgnoreCase) && SameProject(o, item) && o.Kind != Kinds.Delete)
                .Where(o => o.Targets.Any(t => !item.Targets.Contains(t, StringComparer.OrdinalIgnoreCase) && Mentions(payload, t)))
                .ToList();
        }

        static bool Mentions(string payload, string name) =>
            !string.IsNullOrEmpty(name) && payload != null &&
            (payload.IndexOf("\"" + name + "\"", StringComparison.OrdinalIgnoreCase) >= 0 || payload.IndexOf(">" + name + "<", StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>What a write tool answers in review mode.</summary>
        public static Dictionary<string, object> Staged(Item item) => new Dictionary<string, object>
        {
            ["staged"] = true,
            ["pending_change"] = item.Describe(),
            ["message"] = "Review mode: nothing was changed in TIA Portal. The change waits in the TIA MCP Bridge app under 'Pending changes', " +
                          "where the user compares it and applies it (or discards it). Tell the user it is ready for review. " +
                          "Do not read back, compile or change these blocks again until tia_pending_changes shows it applied.",
        };
    }
}
