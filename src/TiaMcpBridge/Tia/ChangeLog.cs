using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcpBridge.Setup;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Exactly what Claude changed in the project, one line of JSON per block: created, changed, deleted, restored
    /// (and tag tables). The app reads it to mark changed blocks and networks; "backup" is the version before the change.
    /// </summary>
    internal static class ChangeLog
    {
        public const string FileName = "changes.jsonl";
        internal static long MaxBytes { get; set; } = 2 * 1024 * 1024;   // then one old file (.1); settable for tests
        static readonly object Gate = new object();
        static string path;

        public static string FilePath
        {
            get => path ?? Path.Combine(SetupPaths.DataDir, FileName);
            set => path = value;
        }

        public static bool Enabled { get; set; } = true;

        public const string Started = "started";
        /// <summary>A write that started and failed without changing anything: it closes the "started" line and is not listed itself.</summary>
        public const string NotDone = "not_done";

        /// <summary>
        /// Not a change: what was written to this PLC of this project from "from" to "to" was never saved, so it is not there any more (the marks
        /// in the app stayed on blocks that were as before, 2026-12-22). The backups stay, and tia_list_backups lists them.
        /// </summary>
        const string LostStatus = "lost";

        internal static void Lost(Staging.Item change, DateTime from, DateTime to)
        {
            if (!Enabled || string.IsNullOrEmpty(change.ProjectPath)) return;
            try
            {
                var o = new JsonObject
                {
                    ["time"] = DateTime.Now.ToString(TimeFormat), ["project"] = change.Project, ["project_path"] = change.ProjectPath, ["plc"] = change.Plc,
                    ["block"] = change.Targets.FirstOrDefault(), ["status"] = LostStatus, ["from"] = from.ToString(TimeFormat), ["to"] = to.ToString(TimeFormat), ["process"] = OwnProcess,
                };
                var line = o.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                lock (Gate) SharedFile.Append(FilePath, "ChangeLog", line, MaxBytes);
            }
            catch (Exception e) { Log.Warn("Could not write the change log: " + e.Message); }
        }

        const string TimeFormat = "yyyy-MM-ddTHH:mm:ss.fff";

        public static class Kinds
        {
            public const string Created = "created", Changed = "changed", Deleted = "deleted", Restored = "restored", Tags = "tags";
        }

        internal sealed class Entry
        {
            public DateTime Time { get; set; }
            public string Project { get; set; }
            /// <summary>The project file (null in lines before 2026-12-07): copies of a project share the name.</summary>
            public string ProjectPath { get; set; }
            public string Plc { get; set; }
            public string Block { get; set; }
            public string Kind { get; set; }
            public string BlockType { get; set; }
            /// <summary>Id of the backup made just before this change (null for new blocks and tag tables).</summary>
            public string Backup { get; set; }
            public string Tool { get; set; }
            /// <summary>"started": written before a change that takes several steps (tia_write_tags); the line written when it finished replaces it.</summary>
            public string Status { get; set; }

            public string Key => (Project ?? "") + "|" + (Plc ?? "") + "|" + (Block ?? "");
        }

        public static void Record(TiaSession session, PlcRef plc, string block, string kind, string blockType, string backupId, string tool, string status = null)
        {
            WhatChanged.Object(block, status == Started ? (bool?)null : status != NotDone);   // also when nothing is logged
            if (!Enabled || string.IsNullOrEmpty(block)) return;
            try
            {
                var o = new JsonObject
                {
                    ["time"] = DateTime.Now.ToString(TimeFormat),
                    ["project"] = SafeProject(session),
                    ["project_path"] = Backups.PathOf(session, plc),
                    ["plc"] = plc?.Label,
                    ["block"] = block,
                    ["kind"] = kind,
                    ["block_type"] = blockType,
                    ["backup"] = backupId,
                    ["tool"] = tool,
                    ["process"] = OwnProcess,
                };
                if (status != null) o["status"] = status;
                var line = o.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
                // several bridges write it (File.AppendAllText does not share writing: the second one's line was lost)
                lock (Gate) SharedFile.Append(FilePath, "ChangeLog", line, MaxBytes);
            }
            catch (Exception e) { Log.Warn("Could not write the change log: " + e.Message); }
        }

        static readonly int OwnProcess = System.Diagnostics.Process.GetCurrentProcess().Id;

        // where the last look at each change log ended
        static readonly Dictionary<string, long> Seen = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// What another bridge or the app changed in this project since the last look (two bridges on one project, 2026-12-22: the one that reads
        /// was not told), as one sentence; null when nothing. The first look only notes where the logs end. A change the user makes in TIA Portal itself
        /// is not in them.
        /// </summary>
        public static string ByOthers(string projectPath)
        {
            var names = new List<string>();
            string last = null;
            lock (Seen)
                foreach (var file in new[] { FilePath }.Concat(Files()).Distinct(StringComparer.OrdinalIgnoreCase))
                    try
                    {
                        var length = File.Exists(file) ? new FileInfo(file).Length : 0;
                        if (!Seen.TryGetValue(file, out var from)) { Seen[file] = length; continue; }
                        if (length == from || string.IsNullOrEmpty(projectPath)) continue;                // no project yet: from here on is watched
                        if (length < from) from = 0;                                                       // it became the .1 file; a new one began
                        using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        {
                            stream.Seek(from, SeekOrigin.Begin);
                            var bytes = new byte[(int)Math.Min(stream.Length - from, MaxBytes)];
                            var read = 0;
                            for (int n; read < bytes.Length && (n = stream.Read(bytes, read, bytes.Length - read)) > 0;) read += n;
                            var whole = Array.LastIndexOf(bytes, (byte)'\n', Math.Max(0, read - 1)) + 1;         // a line that is being written waits for the next look
                            Seen[file] = from + whole;
                            foreach (var line in Encoding.UTF8.GetString(bytes, 0, whole).Split('\n'))
                            {
                                if (line.Trim().Length == 0) continue;
                                JsonObject o;
                                try { o = JsonNode.Parse(line) as JsonObject; } catch (JsonException) { continue; }
                                if (o == null || o["status"] != null || o["process"]?.GetValue<int>() == OwnProcess || !ProjectFiles.Same(o["project_path"]?.GetValue<string>(), projectPath)) continue;
                                var name = o["block"]?.GetValue<string>();
                                names.RemoveAll(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
                                names.Add(name);
                                last = o["time"]?.GetValue<string>();
                            }
                        }
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { /* the next look reads it */ }
            if (names.Count == 0) return null;
            names.Reverse();
            return "Since your last call another bridge or the app changed " + string.Join(", ", names.Take(8).Select(n => "'" + n + "'")) + (names.Count > 8 ? " and " + (names.Count - 8) + " more" : "") +
                   (last != null && last.Length >= 19 ? " (last at " + last.Substring(11, 8) + ")" : "") + ": what was read of " + (names.Count == 1 ? "it" : "them") + " before may be out of date.";
        }

        /// <summary>Tests: as in a new bridge.</summary>
        internal static void ForgetSeen() { lock (Seen) Seen.Clear(); }

        static string SafeProject(TiaSession session)        {
            try { return session == null ? null : Backups.ProjectName(session); }
            catch { return null; }
        }

        /// <summary>All changes (oldest first) since a time, from one or more change logs (the Microsoft Store Claude Desktop keeps its own).</summary>
        /// <summary>
        /// Drops what was logged in another copy with the same name (reviewer, 2026-12-07): its changes are not this project's. Other
        /// projects' entries stay (they are listed under their own name); lines without a file go by the name, as before.
        /// </summary>
        public static List<Entry> OwnEntries(List<Entry> entries, string projectName, string projectPath) =>
            entries.Where(e => projectName == null || !string.Equals(e.Project, projectName, StringComparison.OrdinalIgnoreCase) ||
                               Staging.SameProject(e.Project, e.ProjectPath, projectName, projectPath)).ToList();

        public static List<Entry> Read(IEnumerable<string> files, DateTime since)
        {
            var list = new List<Entry>();
            var lost = new List<(string path, string plc, DateTime from, DateTime to)>();
            foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (var f in new[] { file + ".1", file })
                {
                    string text;
                    try
                    {
                        if (!File.Exists(f)) continue;
                        using (var stream = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                            text = reader.ReadToEnd();
                    }
                    catch { continue; }
                    foreach (var line in text.Split('\n'))
                    {
                        if (string.IsNullOrWhiteSpace(line)) continue;
                        try
                        {
                            if (!(JsonNode.Parse(line) is JsonObject o)) continue;
                            if (o["status"]?.GetValue<string>() == LostStatus)
                            {
                                if (DateTime.TryParse(o["from"]?.GetValue<string>(), out var from) && DateTime.TryParse(o["to"]?.GetValue<string>(), out var to))
                                    lost.Add((o["project_path"]?.GetValue<string>(), o["plc"]?.GetValue<string>(), from, to));
                                continue;
                            }
                            var e = new Entry
                            {
                                Time = DateTime.TryParse(o["time"]?.GetValue<string>(), out var t) ? t : DateTime.MinValue,
                                Project = o["project"]?.GetValue<string>(),
                                ProjectPath = o["project_path"]?.GetValue<string>(),
                                Plc = o["plc"]?.GetValue<string>(),
                                Block = o["block"]?.GetValue<string>(),
                                Kind = o["kind"]?.GetValue<string>(),
                                BlockType = o["block_type"]?.GetValue<string>(),
                                Backup = o["backup"]?.GetValue<string>(),
                                Tool = o["tool"]?.GetValue<string>(),
                                Status = o["status"]?.GetValue<string>(),
                            };
                            if (e.Time >= since) list.Add(e);
                        }
                        catch { /* a line that is being written */ }
                    }
                }
            }
            list.RemoveAll(e => e.ProjectPath != null && lost.Any(l => e.Time >= l.from && e.Time <= l.to && string.Equals(e.Plc, l.plc, StringComparison.OrdinalIgnoreCase) &&
                                                                       ProjectFiles.Same(e.ProjectPath, l.path)));
            list = list.OrderBy(e => e.Time).ToList();
            // a change that started and then finished is one change, one that failed without changing anything is none; a "started"
            // with nothing after it was cut off (the bridge was stopped) and stays: the block may have changed
            return list.Where((e, i) => e.Status != NotDone &&
                                        (e.Status != Started || !list.Skip(i + 1).Any(l => (l.Status == null || l.Status == NotDone) && l.Key == e.Key && l.Tool == e.Tool)))
                       .ToList();
        }

        /// <summary>The change logs to read: this machine's data folder and the Microsoft Store Claude Desktop's copy.</summary>
        public static List<string> Files() => SetupPaths.DataDirCandidates().Select(d => Path.Combine(d, FileName)).ToList();
    }
}
