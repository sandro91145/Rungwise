using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TiaMcpBridge.Setup;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// XML backups of blocks and PLC data types, taken automatically before they are replaced or deleted.
    /// Stored as &lt;id&gt;.xml (Openness export) plus &lt;id&gt;.json (where it came from) under
    /// %LOCALAPPDATA%\TiaMcpBridge\backups\&lt;project&gt;\&lt;PLC&gt;\. Backups are never deleted automatically.
    /// </summary>
    internal static class Backups
    {
        static string root;

        public static string Root
        {
            get => root ?? Environment.GetEnvironmentVariable("TIA_MCP_BACKUP_DIR") ?? Path.Combine(SetupPaths.DataDir, "backups");
            set => root = value;
        }

        internal sealed class Entry
        {
            [JsonPropertyName("id")] public string Id { get; set; }
            [JsonPropertyName("block")] public string Block { get; set; }
            [JsonPropertyName("kind")] public string Kind { get; set; }           // "block" or "type" (composition to import into)
            [JsonPropertyName("block_type")] public string BlockType { get; set; } // OB, FB, FC, GlobalDB, UDT, ...
            [JsonPropertyName("language")] public string Language { get; set; }
            [JsonPropertyName("folder")] public string Folder { get; set; }
            [JsonPropertyName("project")] public string Project { get; set; }
            /// <summary>The project file it was taken in (null in backups before 2026-12-07: then the name decides). Copies of a project share the name.</summary>
            [JsonPropertyName("project_path")] public string ProjectPath { get; set; }
            [JsonPropertyName("plc")] public string Plc { get; set; }
            [JsonPropertyName("reason")] public string Reason { get; set; }
            [JsonPropertyName("created")] public DateTime Created { get; set; }
            [JsonPropertyName("note")] public string Note { get; set; }
            /// <summary>null / "xml": an Openness XML export. "scl", "db", "udt", "awl": a generated source (when the XML export failed).</summary>
            [JsonPropertyName("format")] public string Format { get; set; }
            /// <summary>The backup file (.xml, or .scl/.db/.udt/.awl for a source backup).</summary>
            [JsonIgnore] public string XmlPath { get; set; }
            [JsonIgnore] public bool IsSource => !string.IsNullOrEmpty(Format) && Format != "xml";

            public Dictionary<string, object> Describe() => new Dictionary<string, object>
            {
                ["id"] = Id,
                ["block"] = Block,
                ["block_type"] = BlockType,
                ["language"] = Language,
                ["folder"] = string.IsNullOrEmpty(Folder) ? null : Folder,
                ["project"] = Project,
                ["project_file"] = ProjectPath,
                ["plc"] = Plc,
                ["reason"] = Reason,
                ["created"] = Created.ToString("yyyy-MM-dd HH:mm:ss"),
                ["file"] = XmlPath,
                ["note"] = Note,
                ["format"] = IsSource ? Format + " source" : "xml",
            };
        }

        /// <summary>A backup of something that is not a block (e.g. a tag table) from its exported XML.</summary>
        public static Entry CreateFromXml(TiaSession session, PlcRef plc, string name, string kind, string blockType, string folder, string xml, string reason)
        {
            var project = ProjectName(session);
            var dir = Path.Combine(Root, Safe(project), Safe(plc.Label));
            Directory.CreateDirectory(dir);
            var id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "_" + Safe(name);
            var entry = new Entry
            {
                Id = id, Block = name, Kind = kind, BlockType = blockType, Folder = folder, Project = project, ProjectPath = PathOf(session, plc), Plc = plc.Label,
                Reason = reason, Created = DateTime.Now, XmlPath = Path.Combine(dir, id + ".xml"),
            };
            File.WriteAllText(entry.XmlPath, xml, new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(dir, id + ".json"), JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = true }));
            Log.Info("Backed up " + name + " to " + entry.XmlPath + " (" + reason + ")");
            return entry;
        }

        // ------------------------------------------------------------- the XML the bridge imported last

        /// <summary>
        /// TIA Portal does not export a block that does not compile, and a LAD/FBD block has no text source: a network the bridge
        /// imported that breaks the block left it without any backup. So the bridge keeps the XML of each block it imports, with
        /// the block's ModifiedDate after the import, under backups\&lt;project&gt;\&lt;PLC&gt;\last-imported\ (no .json there:
        /// these are not backups in the list). It stands in for an export only while the block's ModifiedDate is unchanged.
        /// </summary>
        static string LastImportedPath(TiaSession session, PlcRef plc, string name) =>
            Path.Combine(Root, Safe(ProjectName(session)), Safe(plc.Label), "last-imported", Safe(name) + ".xml");

        static string Stamp(object item) => Late.TryGet(item, "ModifiedDate") is DateTime d ? d.ToUniversalTime().ToString("o") : null;

        public static void RememberImported(TiaSession session, PlcRef plc, object item, string xml)
        {
            try
            {
                var stamp = Stamp(item);
                var name = Late.Str(item, "Name");
                if (stamp == null || string.IsNullOrEmpty(name)) return;
                var path = LastImportedPath(session, plc, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                SharedFile.WriteWhole(path, xml, new UTF8Encoding(true));   // read as a backup: never half of it
                SharedFile.WriteWhole(Path.ChangeExtension(path, ".modified"), stamp);
            }
            catch (Exception e) { Log.Warn("Could not keep the imported XML: " + e.Message); }
        }

        /// <summary>The XML the bridge imported last for this block, if the block was not changed since (else null).</summary>
        public static string LastImported(TiaSession session, PlcRef plc, object item)
        {
            try
            {
                // a know-how protected block is not shown through the bridge's copy either (it may have been protected since)
                if (Late.TryGet(item, "IsKnowHowProtected") is bool protectedBlock && protectedBlock) return null;
                var path = LastImportedPath(session, plc, Late.Str(item, "Name"));
                var stampFile = Path.ChangeExtension(path, ".modified");
                if (!File.Exists(path) || !File.Exists(stampFile)) return null;
                var stamp = Stamp(item);
                return stamp != null && stamp == File.ReadAllText(stampFile).Trim() ? File.ReadAllText(path) : null;
            }
            catch { return null; }
        }

        /// <summary>A backup from the XML the bridge imported last (the block does not compile, so TIA Portal does not export it).</summary>
        public static Entry CreateFromLastImported(TiaSession session, PlcRef plc, PlcOps.Found found, string xml, string reason)
        {
            var name = Late.Str(found.Item, "Name");
            var project = ProjectName(session);
            var dir = Path.Combine(Root, Safe(project), Safe(plc.Label));
            Directory.CreateDirectory(dir);
            var id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "_" + Safe(name);
            var entry = new Entry
            {
                Id = id, Block = name, Kind = found.IsType ? "type" : "block",
                BlockType = found.IsType ? "UDT" : found.Item.GetType().Name,
                Language = found.IsType ? null : Late.Str(found.Item, "ProgrammingLanguage"),
                Folder = found.Folder, Project = project, ProjectPath = PathOf(session, plc), Plc = plc.Label, Reason = reason, Created = DateTime.Now,
                XmlPath = Path.Combine(dir, id + ".xml"),
                Note = "the version the bridge imported last (unchanged since), because TIA Portal does not export a block that does not compile",
            };
            File.WriteAllText(entry.XmlPath, xml, new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(dir, id + ".json"), JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = true }));
            Log.Info("Backed up " + name + " from its last imported XML to " + entry.XmlPath + " (" + reason + ")");
            return entry;
        }

        /// <summary>
        /// A backup as generated source (SCL, DB, UDT or STL), for a block whose XML export fails (e.g. it does not compile).
        /// Restored by writing the source again.
        /// </summary>
        public static Entry CreateFromSource(TiaSession session, PlcRef plc, PlcOps.Found found, string extension, string source, string reason)
        {
            var name = Late.Str(found.Item, "Name");
            var project = ProjectName(session);
            var dir = Path.Combine(Root, Safe(project), Safe(plc.Label));
            Directory.CreateDirectory(dir);
            var id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "_" + Safe(name);
            var entry = new Entry
            {
                Id = id, Block = name, Kind = found.IsType ? "type" : "block",
                BlockType = found.IsType ? "UDT" : found.Item.GetType().Name,
                Language = found.IsType ? null : Late.Str(found.Item, "ProgrammingLanguage"),
                Folder = found.Folder, Project = project, ProjectPath = PathOf(session, plc), Plc = plc.Label, Reason = reason, Created = DateTime.Now,
                Format = extension, XmlPath = Path.Combine(dir, id + "." + extension),
                Note = "saved as " + extension.ToUpperInvariant() + " source because TIA Portal could not export the block itself",
            };
            File.WriteAllText(entry.XmlPath, source, new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(dir, id + ".json"), JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = true }));
            Log.Info("Backed up " + name + " as source to " + entry.XmlPath + " (" + reason + ")");
            return entry;
        }

        /// <summary>Exports the block/type to the backup folder. Throws when the export fails.</summary>
        public static Entry Create(TiaSession session, PlcRef plc, PlcOps.Found found, string reason)
        {
            var name = Late.Str(found.Item, "Name");
            var project = ProjectName(session);
            var dir = Path.Combine(Root, Safe(project), Safe(plc.Label));
            Directory.CreateDirectory(dir);

            var id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "_" + Safe(name);
            var entry = new Entry
            {
                Id = id,
                Block = name,
                Kind = found.IsType ? "type" : "block",
                BlockType = found.IsType ? "UDT" : found.Item.GetType().Name,
                Language = found.IsType ? null : Late.Str(found.Item, "ProgrammingLanguage"),
                Folder = found.Folder,
                Project = project, ProjectPath = PathOf(session, plc),
                Plc = plc.Label,
                Reason = reason,
                Created = DateTime.Now,
                XmlPath = Path.Combine(dir, id + ".xml"),
            };

            string xml;
            var wasInconsistent = Late.TryGet(found.Item, "IsConsistent") is bool before && !before;
            try
            {
                xml = PlcOps.ExportXml(found.Item, withDefaults: false);   // compiles an inconsistent block itself
                if (wasInconsistent) entry.Note = "compiled before the backup because it was inconsistent";
            }
            catch (Exception e) when (!(e is LateBindingException) && Late.TryGet(found.Item, "IsConsistent") is bool consistent && !consistent &&
                                       PlcOps.LeaveUncompiled(found.Item) == null)
            {
                // TIA Portal cannot export an inconsistent block, e.g. an instance DB after its FB's interface changed.
                // Compiling just this block makes it consistent again; then the export is retried once.
                var compiler = Late.GetService(found.Item, OpennessNames.Compilable);
                if (compiler == null) throw;
                Log.Info(name + " is inconsistent and cannot be exported; compiling it before the backup.");
                WhatChanged.CompileToRead(name, () => Late.Call(compiler, "Compile"), () => PlcOps.StampOf(found.Item));
                xml = PlcOps.ExportXml(found.Item, withDefaults: false);
                entry.Note = "compiled before the backup because it was inconsistent";
            }
            File.WriteAllText(entry.XmlPath, xml, new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(dir, id + ".json"), JsonSerializer.Serialize(entry, new JsonSerializerOptions { WriteIndented = true }));
            Log.Info("Backed up " + name + " to " + entry.XmlPath + " (" + reason + ")");
            return entry;
        }

        /// <summary>
        /// Folders searched by List/Find: Root, plus (unless Root was set explicitly) the backups folder inside the
        /// Microsoft Store Claude Desktop container, so the dashboard finds backups made by the bridge running there.
        /// </summary>
        public static List<string> SearchRoots()
        {
            var roots = new List<string> { Root };
            if (root == null && Environment.GetEnvironmentVariable("TIA_MCP_BACKUP_DIR") == null)
                roots.AddRange(SetupPaths.DataDirCandidates().Select(d => Path.Combine(d, "backups")));
            return roots.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).ToList();
        }

        /// <summary>Backups, newest first. Filters are optional (case-insensitive).</summary>
        public static List<Entry> List(string project, string plc, string block, string projectPath = null)
        {
            // Backups are never deleted automatically, so there may be thousands: 5000 took 4 s to list and 1 s for every Find
            // (each read and parsed every .json). Entries read once are kept (by path and file time), new ones are read in
            // parallel, and whether the backup file exists comes from the same directory listing.
            var files = SearchRoots().SelectMany(r => new DirectoryInfo(r).EnumerateFiles("*", SearchOption.AllDirectories)).ToList();
            var present = new HashSet<string>(files.Select(f => f.FullName), StringComparer.OrdinalIgnoreCase);
            var jsons = files.Where(f => f.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase)).ToList();
            var read = new Entry[jsons.Count];
            System.Threading.Tasks.Parallel.For(0, jsons.Count, i => read[i] = Read(jsons[i]));

            var result = new List<Entry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in read)
            {
                if (e == null || string.IsNullOrEmpty(e.Id) || !present.Contains(e.XmlPath) || !seen.Add(e.Id)) continue;
                if (!Matches(e.Project, project) || !Matches(e.Plc, plc) || !Matches(e.Block, block)) continue;
                if (projectPath != null && !Staging.SameProject(e.Project, e.ProjectPath, project, projectPath)) continue;   // another copy with this name
                result.Add(e);
            }
            return result.OrderByDescending(e => e.Created).ThenByDescending(e => e.Id, StringComparer.Ordinal).ToList();
        }

        static int filesRead;
        /// <summary>Tests: how many backup .json files were read from disk (not from the cache), so a test counts reads, not time.</summary>
        internal static int FilesRead => System.Threading.Volatile.Read(ref filesRead);

        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime written, long length, Entry entry)> ReadCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime, long, Entry)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A backup's .json, from the cache while the file is unchanged; null when it cannot be read.</summary>
        static Entry Read(FileInfo json)
        {
            if (ReadCache.TryGetValue(json.FullName, out var cached) && cached.written == json.LastWriteTimeUtc && cached.length == json.Length)
                return cached.entry;
            System.Threading.Interlocked.Increment(ref filesRead);
            Entry e;
            try { e = JsonSerializer.Deserialize<Entry>(File.ReadAllText(json.FullName)); }
            catch { return null; }
            if (e != null) e.XmlPath = Path.ChangeExtension(json.FullName, e.IsSource ? "." + e.Format : ".xml");
            ReadCache[json.FullName] = (json.LastWriteTimeUtc, json.Length, e);
            return e;
        }

        /// <summary>Bytes of everything in the backup folders (backups and the last imported XML), for the dashboard.</summary>
        public static long FolderSize()
        {
            long total = 0;
            foreach (var r in SearchRoots())
                try { total += new DirectoryInfo(r).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
                catch (Exception e) { Log.Warn("Could not measure " + r + ": " + e.Message); }
            return total;
        }

        /// <summary>"10.2 MB", "850 KB".</summary>
        public static string SizeText(long bytes) =>
            bytes >= 1024L * 1024 * 1024 ? (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " GB"
            : bytes >= 1024L * 1024 ? (bytes / (1024.0 * 1024)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB"
            : Math.Max(1, (bytes + 1023) / 1024) + " KB";

        public static void Delete(Entry entry)
        {
            File.Delete(entry.XmlPath);
            var json = Path.ChangeExtension(entry.XmlPath, ".json");
            if (File.Exists(json)) File.Delete(json);
        }

        public static Entry Find(string id)
        {
            // the file is named after the id (<id>.json): look for it before reading every backup
            if (!string.IsNullOrWhiteSpace(id) && id.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && id.IndexOfAny(new[] { '*', '?' }) < 0)
                foreach (var r in SearchRoots())
                    foreach (var json in new DirectoryInfo(r).EnumerateFiles(id + ".json", SearchOption.AllDirectories))
                    {
                        var e = Read(json);
                        if (e != null && string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase) && File.Exists(e.XmlPath)) return e;
                    }
            return List(null, null, null).FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase))
                   ?? throw new UserError("No backup with id '" + id + "'. Use tia_list_backups.");
        }

        // ------------------------------------------------------------- folders a block should go back to

        internal static string WantedFile => Path.Combine(Root, "wanted-folders.json");
        static string WantedKey(TiaSession session, PlcRef plc, string block) => ProjectName(session) + "|" + plc.Label + "|" + block;

        /// <summary>The remembered folders, or null when the file is there but cannot be read: then nothing may be saved over it.</summary>
        internal static Dictionary<string, string> ReadWanted()
        {
            if (!File.Exists(WantedFile)) return new Dictionary<string, string>();
            try { return JsonSerializer.Deserialize<Dictionary<string, string>>(SharedFile.ReadShared(WantedFile)) ?? new Dictionary<string, string>(); }
            catch (Exception e)
            {
                Log.Warn("Could not read the remembered folders (" + WantedFile + "): " + e.Message + ". The file is left as it is.");
                return null;
            }
        }

        /// <summary>
        /// Load, change, save, one process at a time (several bridges and the app restore blocks): before, two of them each
        /// saved what they had loaded and one's entry was lost, and a file that could not be read was saved over as empty.
        /// </summary>
        internal static void UpdateWanted(Func<Dictionary<string, string>, bool> change)
        {
            try
            {
                SharedFile.Locked(WantedFile, "WantedFolders", 5000, () =>
                {
                    var map = ReadWanted();
                    if (map != null && change(map))
                        SharedFile.WriteWhole(WantedFile, JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true }));
                    return true;
                });
            }
            catch (Exception e) { Log.Warn("Could not save the remembered folders: " + e.Message); }
        }

        /// <summary>Remembers that a block restored into the root belongs in this folder (it is moved there once it compiles).</summary>
        public static void RememberFolder(TiaSession session, PlcRef plc, string block, string folder) =>
            UpdateWanted(map => { map[WantedKey(session, plc, block)] = folder; return true; });

        public static string RememberedFolder(TiaSession session, PlcRef plc, string block) =>
            ReadWanted() is Dictionary<string, string> map && map.TryGetValue(WantedKey(session, plc, block), out var f) ? f : null;

        public static void ForgetFolder(TiaSession session, PlcRef plc, string block)
        {
            UpdateWanted(map => map.Remove(WantedKey(session, plc, block)));
        }

        public static string ProjectName(TiaSession session) => Late.Str(session.Project, "Name") ?? "project";

        /// <summary>The open project's file: the PLC knows it; else asked from TIA Portal; null when unknown.</summary>
        public static string PathOf(TiaSession session, PlcRef plc)
        {
            if (!string.IsNullOrEmpty(plc?.ProjectPath)) return plc.ProjectPath;
            try { return session == null ? null : TiaSession.ProjectPath(session.CurrentProjectOrNull()); }
            catch { return null; }
        }

        static bool Matches(string value, string filter) =>
            string.IsNullOrWhiteSpace(filter) || string.Equals(value, filter.Trim(), StringComparison.OrdinalIgnoreCase);

        static string Safe(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var clean = new string((name ?? "item").Select(c => invalid.Contains(c) || c == '/' || c == '\\' ? '_' : c).ToArray()).Trim();
            return clean.Length == 0 ? "item" : clean;
        }
    }
}
