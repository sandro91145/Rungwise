using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// One object of an export folder: a block, a PLC data type, a tag table or a library link (docs/OFFLINE-MODE.md).
    /// Read from the file alone: no TIA Portal and no Openness DLL is involved.
    /// </summary>
    internal sealed class OfflineItem
    {
        public const string LibraryBlock = "library block";
        public const string LibraryType = "library type";

        public string Plc { get; set; }
        public string Name { get; set; }
        /// <summary>OB, FB, FC, GlobalDB, InstanceDB, ArrayDB, PlcStruct, TagTable, "library block", "library type", or what else the XML names.</summary>
        public string Type { get; set; }
        public string Number { get; set; }
        public string Language { get; set; }
        /// <summary>The folder below "Program blocks", "PLC data types" or "PLC tags", with '/' ("Line A/Conveyors"); "" at the top.</summary>
        public string Folder { get; set; }
        /// <summary>The first folder below the PLC's folder: "Program blocks", "PLC data types", "PLC tags".</summary>
        public string Area { get; set; }
        /// <summary>The file, relative to the export folder, with '/'.</summary>
        public string Source { get; set; }
        public string FullPath { get; set; }
        public string InstanceOf { get; set; }
        public string TypeGuid { get; set; }
        public string VersionGuid { get; set; }
        public int? Networks { get; set; }
        public int? Steps { get; set; }
        public int? Transitions { get; set; }
        public int? Lines { get; set; }
        public int? Tags { get; set; }
        public int? Constants { get; set; }

        /// <summary>The export's editing language (en-US), whose comments and titles are shown; null when the export does not say.</summary>
        public string TextLanguage { get => OfflineLanguage.Both.Value ?? own; set => own = value; }
        string own;
        /// <summary>The languages this object has comments or titles in.</summary>
        public List<string> Texts { get; set; } = new List<string>();
        public List<string> OtherTexts => TextLanguage == null ? new List<string>() : Texts.Where(t => !string.Equals(t, TextLanguage, StringComparison.OrdinalIgnoreCase)).ToList();

        public bool IsLibraryLink => Type == LibraryBlock || Type == LibraryType;
        public bool IsTagTable => Type == "TagTable";
        public bool IsDataType => Type == "PlcStruct" || Type == LibraryType;
        public bool IsBlock => !IsTagTable && !IsDataType;
        public bool IsSafety => Language != null && Language.StartsWith("F_", StringComparison.OrdinalIgnoreCase);

        /// <summary>The row offline_list_blocks gives, in tia_list_blocks' words.</summary>
        public Dictionary<string, object> Row()
        {
            var row = new Dictionary<string, object> { ["name"] = Name, ["type"] = Type };
            if (int.TryParse(Number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) row["number"] = n;
            if (Language != null) row["language"] = Language;
            row["folder"] = Folder;
            if (InstanceOf != null) row["instance_of"] = InstanceOf;
            if (Steps.HasValue) { row["steps"] = Steps; row["transitions"] = Transitions; }
            else if (Networks.HasValue) row["networks"] = Networks;
            if (Lines.HasValue) row["lines"] = Lines;
            if (Tags.HasValue) row["tags"] = Tags;
            if (Constants > 0) row["constants"] = Constants;
            if (IsSafety) row["safety"] = true;
            if (IsLibraryLink) row["inside"] = "not available: only a link to the library";
            row["source"] = Source;
            return row;
        }
    }

    /// <summary>A folder of files TIA Portal exported (VCI / source control export), read once by offline_open.</summary>
    internal sealed class OfflineExport
    {
        /// <summary>More files than this is not an export folder (e.g. a whole drive given by mistake): refused before reading.</summary>
        public const int MaxFiles = 30000;

        public string Folder { get; private set; }
        public string Name { get; private set; }
        public string Language { get; private set; }
        public List<string> Versions { get; } = new List<string>();
        public List<string> Plcs { get; } = new List<string>();
        public List<OfflineItem> Items { get; } = new List<OfflineItem>();
        /// <summary>Files it could not read: (file relative to the folder, why).</summary>
        public List<KeyValuePair<string, string>> Unreadable { get; } = new List<KeyValuePair<string, string>>();
        public Dictionary<string, int> OtherFiles { get; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Exported objects that are not the PLC program (HMI, watch tables, technology objects …), by what they are.</summary>
        public Dictionary<string, int> NotRead { get; } = new Dictionary<string, int>(StringComparer.Ordinal);
        /// <summary>Folders taken for PLCs that held only such objects (an HMI device): not PLCs after all.</summary>
        public List<string> NotPlcs { get; } = new List<string>();
        internal HashSet<string> NotReadIn { get; } = new HashSet<string>(StringComparer.Ordinal);
        public double Seconds { get; private set; }

        /// <summary>The folder's files as they were when it was read (see <see cref="FingerprintOf"/>); null when it could not be taken.</summary>
        internal string Fingerprint { get; private set; }

        /// <summary>
        /// The number of files in the folder, their newest write time, their total size and their names, as one text: it changes when
        /// TIA Portal exports into the folder again, or a file is added, deleted, renamed or changed. Null when the folder cannot be
        /// walked. About 30 ms for the 1,557 files of a real export.
        /// </summary>
        internal static string FingerprintOf(string folder)
        {
            try
            {
                long count = 0, size = 0, newest = 0, names = 0;
                foreach (var file in new DirectoryInfo(Io(folder)).EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    count++;
                    size += file.Length;
                    newest = Math.Max(newest, file.LastWriteTimeUtc.Ticks);
                    names += StringComparer.OrdinalIgnoreCase.GetHashCode(file.FullName);
                }
                return count + "|" + size + "|" + newest + "|" + names;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is System.Security.SecurityException) { return null; }
        }

        /// <summary>The cross-reference index of each PLC, built by the first offline_find_references (kept while the folder's fingerprint stays the same).</summary>
        internal Dictionary<string, (Tia.XrefIndex.PlcIndex index, List<string> failed, double seconds)> Xref { get; } =
            new Dictionary<string, (Tia.XrefIndex.PlcIndex, List<string>, double)>(StringComparer.Ordinal);

        static readonly string[] Areas = { "Program blocks", "PLC data types", "PLC tags" };

        /// <summary>The language the user asked for in offline_open, kept when the folder is read again; else null.</summary>
        internal string AskedLanguage { get; private set; }
        /// <summary>Why this language is shown, with the counts; null when there was nothing to choose.</summary>
        internal string LanguageWhy { get; private set; }

        public static OfflineExport Read(string folder, string language = null)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new UserError("'folder' is missing: the folder TIA Portal exported the PLC into.");
            string root;
            try { root = Path.GetFullPath(folder.Trim().Trim('"')).TrimEnd('\\', '/'); }
            catch (Exception) { throw new UserError("'" + folder + "' is not a folder path: give the full path of the export folder, e.g. C:\\Exports\\Line_A."); }
            if (File.Exists(Io(root)))
                throw new UserError(ProjectHint(root) ?? root + " is a file. Give the folder TIA Portal exported into (the one with the PLC folders and '.vci').");
            if (!Directory.Exists(Io(root)))
                throw new UserError("The folder " + root + " does not exist (or this user cannot see it): check the path; a network drive must be connected.");

            var watch = Stopwatch.StartNew();
            // taken before the files are read: a file written while they are read makes the next look read the folder again
            var export = new OfflineExport { Folder = root, Name = Path.GetFileName(root), Fingerprint = FingerprintOf(root) };
            export.AskedLanguage = string.IsNullOrWhiteSpace(language) ? null : language.Trim();

            // the folder is one PLC when it holds the areas or files itself; otherwise every folder in it is a PLC
            var plcFolders = IsPlcFolder(root)
                ? new List<string> { root }
                : SafeDirectories(root).Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal) && !IsLink(d, export, root))
                                       .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
            if (SeveralExports(root, plcFolders) is string several) throw new UserError(several);
            var files = new List<(string plc, string path)>();
            foreach (var plcFolder in plcFolders)
            {
                var found = new List<string>();
                Walk(plcFolder, found, export, root);
                if (found.Count == 0) continue;
                export.Plcs.Add(Path.GetFileName(plcFolder));
                files.AddRange(found.Select(f => (Path.GetFileName(plcFolder), f)));
                if (files.Count > MaxFiles)
                    throw new UserError(root + " holds more than " + MaxFiles + " files: that is not one export folder. Give the folder TIA Portal exported the PLC into.");
            }
            if (export.Plcs.Count == 0 && ProjectHint(root) is string project) throw new UserError(project);
            if (export.Plcs.Count == 0)
                throw new UserError("No exported PLC in " + root + ": expected a folder per PLC with 'Program blocks', 'PLC data types' or 'PLC tags' " +
                                    "(TIA Portal's export for source control) and .xml, .scl or .liblink files in it. Export the PLC with TIA Portal's Version Control " +
                                    "Interface (docs/OFFLINE-MODE.md, 'Making the export') and give that folder.");

            var choice = OfflineLanguage.Choose(files.Select(x => x.path).ToList(), ReadLanguage(root), export.AskedLanguage);
            export.Language = choice.Language;
            export.LanguageWhy = choice.Why;

            var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (plc, path) in files)
            {
                var plcFolder = plcFolders.First(d => Path.GetFileName(d) == plc);
                var item = ReadFile(export, plc, plcFolder, path, versions);
                if (item != null) export.Items.Add(item);
            }
            // a folder of HMI screens or other objects that are not the program is not a PLC (reviewer, 2026-12-17)
            foreach (var plc in export.Plcs.ToList())
                if (!export.Items.Any(i => i.Plc == plc) && export.NotReadIn.Contains(plc) && !export.Unreadable.Any(u => u.Key.StartsWith(plc + "/", StringComparison.Ordinal)))
                {
                    export.Plcs.Remove(plc);
                    export.NotPlcs.Add(plc);
                }
            if (export.Plcs.Count == 0 && export.NotRead.Count > 0)
                throw new UserError(root + " holds no PLC program, only " + string.Join(", ", export.NotRead.Select(n => n.Value + " " + n.Key)) +
                                    ": offline mode reads the PLC program (blocks, data types, tag tables). Export the PLC with TIA Portal's Version Control " +
                                    "Interface (docs/OFFLINE-MODE.md, 'Making the export') and give that folder.");
            // reviewer, 2026-12-17: a folder of other XML files answered with an empty list instead of saying what it is
            if (export.Items.Count == 0)
                throw new UserError(root + " is not a TIA Portal export folder: none of its " + files.Count + " .xml, .scl or .liblink files is an exported " +
                                    "block, data type, tag table or library link (" + string.Join("; ", export.Unreadable.Take(3).Select(u => u.Key + ": " + u.Value)) + ").");
            export.Versions.AddRange(versions.OrderBy(v => v, StringComparer.OrdinalIgnoreCase));
            export.Seconds = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return export;
        }

        static readonly System.Text.RegularExpressions.Regex ProjectFile = new System.Text.RegularExpressions.Regex(@"^\.(z?)ap\d{2}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>
        /// When a TIA Portal project or project archive was given instead of an export (reviewer, 2026-12-17: "this folder is a
        /// project, not an export: export it with …"): what it is and what to do; null otherwise.
        /// </summary>
        internal static string ProjectHint(string path)
        {
            string found = null;
            if (File.Exists(Io(path))) found = path;
            else
                foreach (var dir in new[] { path }.Concat(SafeDirectories(path).Take(50)))
                    if ((found = SafeFiles(dir).FirstOrDefault(f => ProjectFile.IsMatch(Path.GetExtension(f)))) != null) break;
            if (found == null) return null;
            var m = ProjectFile.Match(Path.GetExtension(found));
            if (!m.Success) return null;
            const string export = "export the PLC with TIA Portal's Version Control Interface (docs/OFFLINE-MODE.md, 'Making the export') and give that folder. " +
                                  "Offline mode reads only exported files; it never opens a project.";
            return m.Groups[1].Value.Length > 0
                ? found + " is a TIA Portal project archive, not an export: retrieve it in TIA Portal (Project > Retrieve), then " + export
                : found + " is a TIA Portal project, not an export: open it in TIA Portal, then " + export;
        }

        /// <summary>
        /// Dated exports side by side in one folder (reviewer, 2026-12-18): each would have been read as a PLC, with the blocks of
        /// its PLCs mixed. What is there and how to compare two of them; null for one export.
        /// </summary>
        static string SeveralExports(string root, List<string> folders)
        {
            if (folders.Any(IsPlcFolder)) return null;
            List<(string folder, List<string> plcs)> Exports(List<string> of, Func<string, bool> isPlc) =>
                of.Select(f => (folder: f, plcs: SafeDirectories(f).Where(isPlc).Select(Path.GetFileName).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()))
                  .Where(e => e.plcs.Count > 0).ToList();
            var exports = Exports(folders, IsPlcFolder);
            // a zip unpacked into a folder in a folder: two levels down the first folder passed for a PLC, and a compare called
            // the whole safety program changed (2026-12-20). Deeper down only the area folders count, not any .xml file.
            for (var level = 0; exports.Count == 0 && level < 5 && folders.Count > 0 && folders.Count <= 1000; level++)
            {
                folders = folders.SelectMany(SafeDirectories).Where(d => !Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal) && !IsLinked(d)).ToList();
                exports = Exports(folders, d => Areas.Any(a => Directory.Exists(Io(Path.Combine(d, a)))));
            }
            if (exports.Count == 0) return null;
            if (exports.Count == 1) return root + " is not the export itself, the export is the folder in it: give " + exports[0].folder + ".";
            var twice = exports.SelectMany(e => e.plcs).GroupBy(p => p, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            // dated names sort by date: the last two are the newest
            var pair = (twice.Count > 0 ? exports.Where(e => e.plcs.Contains(twice[0], StringComparer.OrdinalIgnoreCase)) : exports).Select(e => e.folder).ToList();
            return root + " holds " + exports.Count + " exports, not one" + (twice.Count > 0 ? " (several of the same PLC: " + string.Join(", ", twice) + ")" : "") + ": " +
                   string.Join(", ", exports.Take(10).Select(e => Path.GetFileName(e.folder) + " (" + string.Join(", ", e.plcs) + ")")) +
                   (exports.Count > 10 ? " and " + (exports.Count - 10) + " more" : "") + ". Nothing was opened. Open one of them with offline_open" +
                   (twice.Count > 0 ? ", or see what changed between two with offline_compare, e.g. left='" + pair[pair.Count - 2] + "', right='" + pair[pair.Count - 1] + "'." : ".");
        }

        static bool IsLinked(string dir)
        {
            try { return (File.GetAttributes(Io(dir)) & FileAttributes.ReparsePoint) != 0; }
            catch { return true; }
        }

        static bool IsPlcFolder(string dir) =>
            Areas.Any(a => Directory.Exists(Io(Path.Combine(dir, a)))) ||
            SafeFiles(dir).Any(f => IsExported(f));

        static bool IsExported(string file)
        {
            var ext = Path.GetExtension(file);
            return ext.Equals(".xml", StringComparison.OrdinalIgnoreCase) || ext.Equals(".scl", StringComparison.OrdinalIgnoreCase) ||
                   ext.Equals(".liblink", StringComparison.OrdinalIgnoreCase);
        }

        static void Walk(string dir, List<string> found, OfflineExport export, string root)
        {
            foreach (var f in SafeFiles(dir))
            {
                if (IsExported(f)) found.Add(f);
                else
                {
                    var ext = Path.GetExtension(f);
                    export.OtherFiles[ext.Length == 0 ? "(none)" : ext.ToLowerInvariant()] = export.OtherFiles.TryGetValue(ext.Length == 0 ? "(none)" : ext.ToLowerInvariant(), out var c) ? c + 1 : 1;
                }
                if (found.Count > MaxFiles) return;
            }
            string[] dirs;
            try { dirs = Directory.GetDirectories(Io(dir)).Select(Plain).ToArray(); }
            catch (Exception e) { export.Unreadable.Add(new KeyValuePair<string, string>(Relative(root, dir) + "/", NotReadable(e))); return; }
            foreach (var d in dirs.OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                if (Path.GetFileName(d).StartsWith(".", StringComparison.Ordinal) || IsLink(d, export, root)) continue;
                Walk(d, found, export, root);
                if (found.Count > MaxFiles) return;
            }
        }

        /// <summary>
        /// A junction or symbolic link is not followed (reviewer, 2026-12-17): one that points back up, common on shared drives,
        /// would loop without end, as there may be no files on the way to stop it. It is named under 'unreadable'.
        /// </summary>
        static bool IsLink(string dir, OfflineExport export, string root)
        {
            try
            {
                if ((File.GetAttributes(Io(dir)) & FileAttributes.ReparsePoint) == 0) return false;
            }
            catch (Exception e)
            {
                export.Unreadable.Add(new KeyValuePair<string, string>(Relative(root, dir) + "/", NotReadable(e)));
                return true;
            }
            export.Unreadable.Add(new KeyValuePair<string, string>(Relative(root, dir) + "/",
                "a link to another folder (junction or symbolic link): not followed, so a link back up cannot loop; open its target folder itself if it holds an export"));
            return true;
        }

        static string NotReadable(Exception e) =>
            "folder could not be read (" + PlainWords.Why(e) + "): check that this Windows user may read it, or copy the export to a local folder; objects in it are missing";

        /// <summary>
        /// Export folders deep in shared folders (reviewer, 2026-12-18): .NET Framework reaches a path of 260 characters or more
        /// only with the \\?\ prefix when Windows' own long-path setting is off (the default; .NET 8 adds it itself). Added for
        /// file system calls only; answers show the path as written (Plain).
        /// </summary>
        internal static string Io(string path)
        {
#if NETFRAMEWORK
            if (path != null && path.Length >= 240 && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && Path.IsPathRooted(path))
            {
                var full = path.Replace('/', '\\');
                return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full.Substring(2) : @"\\?\" + full;
            }
#endif
            return path;
        }

        internal static string Plain(string path) =>
            path == null ? null
            : path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + path.Substring(8)
            : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path.Substring(4) : path;

        /// <summary>A file opened for reading while another program may have it open for writing (TIA Portal exporting, an editor).</summary>
        internal static Stream OpenShared(string path)
        {
            var map = Renamed.Value;
            if (map != null && map.Paths.Contains(path)) return map.Open(path);
            return new FileStream(Io(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        /// <summary>
        /// offline_compare with rename (reviewer, 2026-12-18: mirror lines "L1_Conveyor" / "L2_Conveyor"): while it runs, the
        /// left side's files are read with each 'from' replaced by its 'to', so names that differ only by the map compare equal.
        /// Flows into the compare's parallel workers; nothing is cached from such a read.
        /// </summary>
        internal static readonly System.Threading.AsyncLocal<NameMap> Renamed = new System.Threading.AsyncLocal<NameMap>();

        internal sealed class NameMap
        {
            public List<(string from, string to)> Pairs = new List<(string, string)>();
            public HashSet<string> Paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public string Apply(string text)
            {
                if (string.IsNullOrEmpty(text)) return text;
                foreach (var (from, to) in Pairs) text = text.Replace(from, to);
                return text;
            }

            public Stream Open(string path)
            {
                byte[] bytes;
                using (var file = new FileStream(Io(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var copy = new MemoryStream()) { file.CopyTo(copy); bytes = copy.ToArray(); }
                var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                var text = System.Text.Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
                var mapped = System.Text.Encoding.UTF8.GetBytes(Apply(text));
                return new MemoryStream(bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(mapped).ToArray() : mapped);
            }

            /// <summary>"L1_=L2_; Line1=Line2" (also → or ->); null when empty.</summary>
            public static NameMap Parse(string spec)
            {
                if (string.IsNullOrWhiteSpace(spec)) return null;
                var map = new NameMap();
                foreach (var part in spec.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var pair = part.Split(new[] { "→", "->", "=" }, 2, StringSplitOptions.None);
                    var from = pair[0].Trim().Trim('"');
                    var to = pair.Length == 2 ? pair[1].Trim().Trim('"') : null;
                    if (pair.Length != 2 || from.Length == 0 || to.Length == 0 || from == to)
                        throw new UserError("'rename' pairs a part of the left side's names with the right side's: 'L1_=L2_' (several with ';'); got '" + part.Trim() + "'. Nothing was compared.");
                    map.Pairs.Add((from, to));
                }
                return map;
            }
        }

        internal static string ReadText(string path)
        {
            using (var reader = new StreamReader(OpenShared(path), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true)) return reader.ReadToEnd();
        }

        internal static byte[] ReadBytes(string path)
        {
            using (var stream = OpenShared(path))
            using (var copy = new MemoryStream())
            {
                stream.CopyTo(copy);
                return copy.ToArray();
            }
        }

        static IEnumerable<string> SafeFiles(string dir)
        {
            try { return Directory.GetFiles(Io(dir)).Select(Plain).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList(); }
            catch { return Enumerable.Empty<string>(); }
        }

        static IEnumerable<string> SafeDirectories(string dir)
        {
            try { return Directory.GetDirectories(Io(dir)).Select(Plain).ToArray(); }
            catch { return Enumerable.Empty<string>(); }
        }

        internal static string Relative(string root, string path) =>
            (path.Length > root.Length ? path.Substring(root.Length) : "").TrimStart('\\', '/').Replace('\\', '/');

        /// <summary>The language of the export a single file lies in (the app opens files, not exports); null outside an export.</summary>
        internal static string LanguageFor(string file)
        {
            try
            {
                var path = Path.GetFullPath(file);
                if (OfflineExports.OpenedWith(path) is OfflineExport opened) return opened.Language;      // as the user chose it there
                string plc = null;
                for (var dir = Path.GetDirectoryName(path); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                {
                    if (Directory.Exists(Io(Path.Combine(dir, ".vci")))) return LanguageOf(dir);
                    if (plc == null && Areas.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase)) plc = Path.GetDirectoryName(dir);
                }
                if (plc != null) return LanguageOf(plc);
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { /* the first language then */ }
            return null;
        }

        static readonly Dictionary<string, (string fingerprint, string language)> Chosen = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The language of a folder nobody opened as an export, counted once as long as its files stay the same.</summary>
        static string LanguageOf(string root)
        {
            var now = FingerprintOf(root);
            lock (Chosen) if (now != null && Chosen.TryGetValue(root, out var known) && known.fingerprint == now) return known.language;
            var files = Directory.EnumerateFiles(Io(root), "*.xml", SearchOption.AllDirectories).Select(Plain).Take(MaxFiles).ToList();
            var language = OfflineLanguage.Choose(files, ReadLanguage(root), null).Language;
            lock (Chosen) Chosen[root] = (now, language);
            return language;
        }

        /// <summary>The export's language from .vci/workspace.vci.config (e.g. en-US); null when it is not there.</summary>
        static string ReadLanguage(string root)
        {
            var config = Path.Combine(root, ".vci", "workspace.vci.config");
            if (!File.Exists(Io(config))) return null;
            try
            {
                var m = Regex.Match(OfflineExport.ReadText(config), @"\b[a-z]{2}-[A-Z]{2}\b");
                return m.Success ? m.Value : null;
            }
            catch { return null; }
        }

        static OfflineItem ReadFile(OfflineExport export, string plc, string plcFolder, string path, HashSet<string> versions)
        {
            var source = Relative(export.Folder, path);
            var inPlc = Relative(plcFolder, path).Split('/');
            var area = inPlc.Length > 1 ? inPlc[0] : "";
            var folder = inPlc.Length > 2 ? string.Join("/", inPlc.Skip(1).Take(inPlc.Length - 2)) : "";
            var item = new OfflineItem
            {
                Plc = plc, Area = area, Folder = folder, Source = source, FullPath = path,
                Name = Path.GetFileNameWithoutExtension(path), TextLanguage = export.Language,
            };
            try
            {
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    case ".liblink": ReadLibLink(item, path); break;
                    case ".scl": ReadScl(item, path); break;
                    default: ReadXml(item, path, versions); break;
                }
                return item;
            }
            catch (NotProgramException e)
            {
                export.NotRead[e.Message] = export.NotRead.TryGetValue(e.Message, out var n) ? n + 1 : 1;
                export.NotReadIn.Add(plc);
                return null;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                export.Unreadable.Add(new KeyValuePair<string, string>(source, e is IOException || e is UnauthorizedAccessException
                    ? "could not be opened (" + PlainWords.Why(e) + "): if TIA Portal or another program is still writing it, wait and call offline_open again"
                    : e is XmlException ? PlainWords.Why(e) + ", e.g. by an export that did not finish: export this object again"
                    : PlainWords.Why(e) + "; it is left out (export it again if it should be there)"));
                return null;
            }
        }

        static void ReadLibLink(OfflineItem item, string path)
        {
            foreach (var line in OfflineExport.ReadText(path).Split('\n'))
            {
                var m = Regex.Match(line, @"^\s*(TypeGuid|VersionGuid)\s*:\s*(\S+)\s*$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                if (m.Groups[1].Value.Equals("TypeGuid", StringComparison.OrdinalIgnoreCase)) item.TypeGuid = m.Groups[2].Value;
                else item.VersionGuid = m.Groups[2].Value;
            }
            if (item.TypeGuid == null && item.VersionGuid == null)
                throw new UserError("a library link without 'TypeGuid:' or 'VersionGuid:'");
            item.Type = item.Area.IndexOf("type", StringComparison.OrdinalIgnoreCase) >= 0 ? OfflineItem.LibraryType : OfflineItem.LibraryBlock;
        }

        static readonly Regex SclUnit = new Regex(@"^\s*(FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK|DATA_BLOCK|TYPE)\s+(""(?<name>[^""]+)""|(?<name>[A-Za-z_]\w*))",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);

        static void ReadScl(OfflineItem item, string path)
        {
            var text = OfflineExport.ReadText(path);
            var m = SclUnit.Match(text);
            if (!m.Success) throw new UserError("no FUNCTION, FUNCTION_BLOCK, ORGANIZATION_BLOCK, DATA_BLOCK or TYPE in the SCL source");
            // half a file read as a whole block: "7 lines differ" (copied badly, 2026-12-20)
            if (text.IndexOf("END_" + m.Groups[1].Value, m.Index + m.Length, StringComparison.OrdinalIgnoreCase) < 0)
                throw new UserError("the file is cut or damaged: END_" + m.Groups[1].Value.ToUpperInvariant() + " is missing at its end");
            item.Name = m.Groups["name"].Value;
            switch (m.Groups[1].Value.ToUpperInvariant())
            {
                case "FUNCTION_BLOCK": item.Type = "FB"; break;
                case "FUNCTION": item.Type = "FC"; break;
                case "ORGANIZATION_BLOCK": item.Type = "OB"; break;
                case "DATA_BLOCK": item.Type = "GlobalDB"; break;
                default: item.Type = "PlcStruct"; break;
            }
            item.Language = item.Type == "GlobalDB" ? "DB" : item.Type == "PlcStruct" ? null : "SCL";
            item.Lines = text.TrimEnd('\r', '\n').Split('\n').Length;
        }

        /// <summary>An exported file as XML, never with a DTD or anything it points to (the folder is not ours).</summary>
        internal static XDocument LoadXml(string path)
        {
            // without the layout whitespace, as XDocument.Parse reads it online: a network's XML was indented differently from
            // tia_read_networks' and 12% longer (the same block online and offline, 2026-12-17)
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true, CloseInput = true };
            using (var reader = XmlReader.Create(OfflineExport.OpenShared(path), settings)) return XDocument.Load(reader);
        }

        static string L(XElement e) => e.Name.LocalName;

        /// <summary>An exported object that is not the PLC program: skipped and named once under "not read" (reviewer, 2026-12-17).</summary>
        internal sealed class NotProgramException : Exception
        {
            public NotProgramException(string what) : base(what) { }
        }

        /// <summary>What an exported object is when it is not a block, data type or tag table; null when it is one.</summary>
        static string NotProgram(string kind)
        {
            if (kind.StartsWith("SW.Blocks.", StringComparison.Ordinal) || kind.StartsWith("SW.Types.", StringComparison.Ordinal) || kind == "SW.Tags.PlcTagTable") return null;
            if (kind.StartsWith("Hmi", StringComparison.Ordinal)) return "HMI objects (screens, HMI tags, text lists …)";
            if (kind.StartsWith("SW.WatchAndForceTables", StringComparison.Ordinal)) return "watch and force tables";
            if (kind.StartsWith("SW.TechnologicalObjects", StringComparison.Ordinal)) return "technology objects";
            if (kind.IndexOf("TextList", StringComparison.Ordinal) >= 0) return "text lists";
            if (kind.IndexOf("Alarm", StringComparison.Ordinal) >= 0) return "alarm classes and alarms";
            if (kind.StartsWith("SW.Units", StringComparison.Ordinal) || kind.StartsWith("SW.Software", StringComparison.Ordinal)) return "software units";
            if (kind.StartsWith("SW.", StringComparison.Ordinal)) return "other PLC objects (" + kind.Substring(3) + ")";
            return null;
        }

        static void ReadXml(OfflineItem item, string path, HashSet<string> versions)
        {
            var doc = LoadXml(path);
            var version = doc.Root?.Elements().FirstOrDefault(e => L(e) == "Engineering")?.Attribute("version")?.Value;
            if (!string.IsNullOrEmpty(version)) versions.Add(version);
            var obj = doc.Root?.Elements().FirstOrDefault(e => L(e) != "Engineering" && L(e) != "DocumentInfo");
            if (obj != null && NotProgram(L(obj)) is string what) throw new NotProgramException(what);
            var sw = doc.Root?.Elements().FirstOrDefault(e => L(e).StartsWith("SW.", StringComparison.Ordinal))
                     ?? throw new UserError("no TIA Portal object in it (not a file TIA Portal exported)");
            var attributes = sw.Elements().FirstOrDefault(e => L(e) == "AttributeList");
            string Attr(string name) => attributes?.Elements().FirstOrDefault(e => L(e) == name)?.Value;
            var name = Attr("Name");
            if (!string.IsNullOrEmpty(name)) item.Name = name;
            item.Number = Attr("Number");
            item.Texts = sw.Descendants().Select(e => (culture: Viewer.SimaticMl.CultureOf(e), e)).Where(x => x.culture != null && !string.IsNullOrWhiteSpace(Viewer.SimaticMl.CultureText(x.e)))
                           .Select(x => x.culture).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
            item.Language = Attr("ProgrammingLanguage");
            item.InstanceOf = Attr("InstanceOfName");
            var kind = L(sw);
            if (kind == "SW.Tags.PlcTagTable")
            {
                item.Type = "TagTable";
                item.Tags = sw.Descendants().Count(e => L(e) == "SW.Tags.PlcTag");
                item.Constants = sw.Descendants().Count(e => L(e) == "SW.Tags.PlcUserConstant");
                return;
            }
            item.Type = kind.StartsWith("SW.Blocks.", StringComparison.Ordinal) || kind.StartsWith("SW.Types.", StringComparison.Ordinal)
                ? kind.Substring(kind.LastIndexOf('.') + 1)
                : kind.Substring(3);
            var units = sw.Descendants().Where(e => L(e) == "SW.Blocks.CompileUnit").ToList();
            if (string.Equals(item.Language, "GRAPH", StringComparison.OrdinalIgnoreCase) || units.Any(u => u.Descendants().Any(e => L(e) == "Graph")))
            {
                var graph = units.SelectMany(u => u.Descendants()).FirstOrDefault(e => L(e) == "Graph");
                item.Steps = graph?.Descendants().Count(e => L(e) == "Step" && L(e.Parent) == "Steps") ?? 0;
                item.Transitions = graph?.Descendants().Count(e => L(e) == "Transition" && L(e.Parent) == "Transitions") ?? 0;
            }
            else if (units.Count > 0 || item.Type == "OB" || item.Type == "FB" || item.Type == "FC") item.Networks = units.Count;
        }
    }

    /// <summary>The export folders opened in this bridge (offline_open), and the answers of the offline tools.</summary>
    internal static class OfflineExports
    {
        static readonly object sync = new object();
        static readonly List<OfflineExport> open = new List<OfflineExport>();

        internal static void CloseAll() { lock (sync) open.Clear(); }

        /// <summary>The opened export a file lies in, or null.</summary>
        internal static OfflineExport OpenedWith(string path)
        {
            lock (sync) return open.FirstOrDefault(e => path.StartsWith(e.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Work that opens exports of its own (the history's copies): the user's list is as before afterwards.</summary>
        internal static T KeepingOpen<T>(Func<T> work)
        {
            List<OfflineExport> before;
            lock (sync) before = open.ToList();
            try { return work(); }
            finally { lock (sync) open.RemoveAll(e => !before.Any(b => string.Equals(b.Folder, e.Folder, StringComparison.OrdinalIgnoreCase))); }
        }

        /// <summary>The open export folders, for tia_status (online and offline side by side, reviewer 2026-12-18).</summary>
        internal static List<Dictionary<string, object>> Opened()
        {
            lock (sync)
                return open.Select(e => new Dictionary<string, object> { ["export"] = e.Name, ["folder"] = e.Folder, ["plcs"] = e.Plcs.ToList() }).ToList();
        }

        /// <summary>What an export never holds: said by the tools whose questions may need it (reviewer, 2026-12-17).</summary>
        public const string NotInExport = "An export holds the PLC program (blocks, data types, tag tables, library links). Not in it: the hardware " +
                                          "configuration, HMI screens and the HMI's use of tags, online values and the PLC's state; for those, use the project " +
                                          "in TIA Portal (the tia_ tools).";

        /// <summary>TIA Portal keeps the F-I/O DBs and the instance DBs of F-instructions under System blocks, which the bridge and a block-by-block
        /// export never see (Line1, V20, 2026-12-21: 60 F-I/O DBs, 8 instance DBs, 255 blocks of the safety compiler).</summary>
        public const string SafetyNote = "Exported safety blocks show their code. Not in an export: the safety program's signatures, its F-runtime groups and the " +
                                         "F-parameters of the modules. " + Tia.Safety.SystemBlocks + ", and an export does not hold them; check them in TIA Portal.";

        /// <summary>What every answer about a safety block says, in the words of tia_read_block (reviewer, 2026-12-17).</summary>
        public const string SafetyBlock = "a fail-safe block of the safety program. The bridge only reads it and never changes it; " +
                                          "a person changes it in TIA Portal with the safety password.";

        public static Dictionary<string, object> Open(string folder, string language = null)
        {
            var export = OfflineExport.Read(folder, language);
            lock (sync)
            {
                open.RemoveAll(e => string.Equals(e.Folder, export.Folder, StringComparison.OrdinalIgnoreCase));
                open.Add(export);
            }
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name,
                ["folder"] = export.Folder,
                ["read_only"] = "Offline: read from the exported files, without TIA Portal. Nothing is written into the folder or imported into TIA Portal.",
                ["language"] = export.Language,
                ["comment_languages"] = CommentLanguages(export),
                ["tia_portal"] = export.Versions.Count == 1 ? (object)export.Versions[0] : export.Versions.Count == 0 ? null : export.Versions,
                ["plcs"] = export.Plcs.Select(p => Describe(export, p)).ToList(),
                ["seconds"] = export.Seconds,
            };
            if (export.Unreadable.Count > 0)
            {
                answer["unreadable_count"] = export.Unreadable.Count;
                answer["unreadable"] = export.Unreadable.Take(50).Select(u => new Dictionary<string, object> { ["file"] = u.Key, ["reason"] = u.Value }).ToList();
                if (export.Unreadable.Count > 50) answer["unreadable_note"] = "The first 50 of " + export.Unreadable.Count + " are listed.";
            }
            if (export.OtherFiles.Count > 0)
                answer["other_files"] = export.OtherFiles.OrderBy(kv => kv.Key).ToDictionary(kv => kv.Key, kv => (object)kv.Value);
            var notRead = export.NotRead.ToDictionary(n => n.Key, n => (object)n.Value);
            if (export.OtherFiles.TryGetValue(".aml", out var aml)) notRead["hardware configuration (AutomationML .aml files)"] = aml;
            if (export.NotPlcs.Count > 0) notRead["folders that are not a PLC"] = string.Join(", ", export.NotPlcs);
            if (notRead.Count > 0) answer["not_read"] = notRead;
            answer["not_in_export"] = NotInExport;
            if (export.Items.Any(i => i.IsSafety)) answer["safety_note"] = SafetyNote;
            if (export.Items.Any(i => i.IsLibraryLink))
                answer["library_note"] = "Library blocks and types are only links (.liblink): their code and interface are not in the export. " +
                                         "Their callers and instance DBs are.";
            else
                answer["library_note"] = "No library links in this export. An export made block by block saves a library block or type like any other " +
                                         "and does not say that it comes from a library: TIA Portal shows that, and tia_list_blocks (library_type).";
            answer["next"] = "offline_list_blocks lists the blocks, data types, tag tables and library links" +
                             (export.Plcs.Count > 1 ? " of one PLC (plc=...)" : "") + ".";
            return answer;
        }

        /// <summary>Which languages the comments and titles are in, and which one the offline tools show; null without any.</summary>
        static string CommentLanguages(OfflineExport export)
        {
            var all = export.Items.SelectMany(i => i.Texts).GroupBy(t => t, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => g.Key).ToList();
            if (all.Count == 0) return null;
            if (all.Count == 1) return all[0];
            return string.Join(", ", all) + (export.Language == null
                ? ": the export does not say which one is the project's editing language, so the first one with a text is shown"
                : ": " + export.Language + " is shown, " + (export.LanguageWhy == null ? "the export's language" : export.LanguageWhy) + "; where it has no text, another one. Another language: offline_open with language");
        }

        static Dictionary<string, object> Describe(OfflineExport export, string plc)
        {
            var items = export.Items.Where(i => i.Plc == plc).ToList();
            var blocks = items.Where(i => i.IsBlock && !i.IsLibraryLink).ToList();
            var d = new Dictionary<string, object>
            {
                ["name"] = plc,
                ["blocks"] = blocks.Count,
                ["counts_by_type"] = blocks.GroupBy(i => i.Type).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (object)g.Count()),
                ["networks_by_language"] = blocks.Where(i => i.Language != null && (i.Networks > 0 || i.Steps.HasValue))
                    .GroupBy(i => i.Language).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => (object)g.Sum(i => i.Steps.HasValue ? 1 : i.Networks ?? 0)),
                ["data_types"] = items.Count(i => i.Type == "PlcStruct"),
                ["tag_tables"] = items.Count(i => i.IsTagTable),
                ["tags"] = items.Where(i => i.IsTagTable).Sum(i => i.Tags ?? 0),
                ["library_links"] = items.Count(i => i.IsLibraryLink),
            };
            var scl = blocks.Count(i => i.Lines.HasValue);
            if (scl > 0) d["scl_files"] = scl;
            if (!items.Any(i => i.IsBlock)) d["note"] = "No program blocks in this folder. If this PLC has blocks, the export or its copy is not complete.";
            return d;
        }

        /// <summary>The exports this tool call read again because their folder changed (said once, in this call's answer).</summary>
        [ThreadStatic] static List<string> readAgain;

        /// <summary>A tool call starts: nothing read again yet.</summary>
        internal static void StartCall() => readAgain = null;

        /// <summary>One plain line when this call read an export again because its files changed (reviewer, 2026-12-21); else null.</summary>
        internal static string ReadAgainNote()
        {
            var names = readAgain;
            if (names == null || names.Count == 0) return null;
            if (names.Count == 1) return "The export changed since it was opened; this answer is from the new files.";
            return "The exports " + string.Join(" and ", names) + " changed since they were opened; this answer is from the new files.";
        }

        /// <summary>An open export by name or path, or a folder read now and kept open (offline_compare takes folders too); fresh: read
        /// again if its files changed since, as every offline tool does.</summary>
        public static OfflineExport FindOrOpen(string exportOrFolder)
        {
            if (string.IsNullOrWhiteSpace(exportOrFolder)) return Find(null);
            OfflineExport known;
            lock (sync)
            {
                var wanted = Wanted(exportOrFolder);
                known = open.LastOrDefault(e => string.Equals(e.Folder, wanted, StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name, wanted, StringComparison.OrdinalIgnoreCase));
            }
            if (known != null) return Fresh(known);      // outside the lock: reading a changed folder again takes seconds
            if (!Directory.Exists(OfflineExport.Io(exportOrFolder.Trim().Trim('"')))) return Find(exportOrFolder);
            Open(exportOrFolder);
            return Find(exportOrFolder);
        }

        /// <summary>An export's name, or its folder as offline_open keeps it: C:/Exports/Line_A (forward slashes) or a relative path
        /// named the folder it had just opened, then "No open export" (seen 2026-12-18).</summary>
        static string Wanted(string exportOrFolder)
        {
            var text = exportOrFolder.Trim().Trim('"');
            if (text.IndexOfAny(new[] { '\\', '/', ':' }) >= 0)
                try { text = Path.GetFullPath(text); } catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { }
            return text.TrimEnd('\\', '/');
        }

        /// <summary>The export named (its folder name or path), or the only one open.</summary>
        public static OfflineExport Find(string export)
        {
            OfflineExport found;
            lock (sync)
            {
                if (open.Count == 0) throw new UserError("No export folder is open: call offline_open with the folder TIA Portal exported into first.");
                if (string.IsNullOrWhiteSpace(export))
                {
                    if (open.Count != 1) throw new UserError("Several export folders are open: name one with 'export' (" + string.Join(", ", open.Select(e => e.Name)) + ").");
                    found = open[0];
                }
                else
                {
                    var wanted = Wanted(export);
                    found = open.LastOrDefault(e => string.Equals(e.Folder, wanted, StringComparison.OrdinalIgnoreCase))
                            ?? open.LastOrDefault(e => string.Equals(e.Name, wanted, StringComparison.OrdinalIgnoreCase))
                            ?? throw new UserError("No open export '" + export + "'. Open: " + string.Join(", ", open.Select(e => e.Name)) + "; offline_open opens another.");
                }
            }
            return Fresh(found);   // a changed folder is read again, in every offline tool (reviewer, 2026-12-21; until then the export as opened)
        }

        /// <summary>
        /// The export as its folder is now: read again when its files changed since it was read (a technician exports into the same
        /// folder again and compares; the first reading was kept, finding 2026-12-21). A folder that cannot be walked now keeps the
        /// reading there is (reading its files says then what is wrong); one that cannot be read again says why. Every offline tool
        /// (reviewer, 2026-12-21: an answer about an old reading is worse than a slower one); its answer says so in one line.
        /// </summary>
        static OfflineExport Fresh(OfflineExport known)
        {
            var now = OfflineExport.FingerprintOf(known.Folder);
            if (now == null || now == known.Fingerprint) return known;
            OfflineExport again;
            try { again = OfflineExport.Read(known.Folder, known.AskedLanguage); }
            catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { Log.Warn("The export folder " + known.Folder + " changed and could not be read again: " + e.Message); return known; }
            Log.Info("The export folder " + known.Folder + " changed since it was read: read again (" + again.Items.Count + " objects, " + again.Seconds + " s)");
            (readAgain ?? (readAgain = new List<string>())).Add(again.Name);
            lock (sync)
            {
                var at = open.IndexOf(known);
                if (at >= 0) open[at] = again;
            }
            return again;
        }

        internal static string ResolvePlc(OfflineExport export, string plc)
        {
            if (string.IsNullOrWhiteSpace(plc))
            {
                if (export.Plcs.Count == 1) return export.Plcs[0];
                throw new UserError("The export " + export.Name + " holds " + export.Plcs.Count + " PLCs: name one with 'plc' (" + string.Join(", ", export.Plcs) + ").");
            }
            return export.Plcs.FirstOrDefault(p => string.Equals(p, plc.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw new UserError("No PLC '" + plc + "' in the export " + export.Name + ". Its PLCs: " + string.Join(", ", export.Plcs) + ".");
        }

        static string NormalFolder(string folder) => (folder ?? "").Replace('\\', '/').Trim().Trim('/');

        public static Dictionary<string, object> ListBlocks(string exportName, string plcName, string folder, string nameContains,
                                                            bool includeTypes, bool includeTagTables, int? limit)
        {
            var export = Find(exportName);
            var plc = ResolvePlc(export, plcName);
            var wantedFolder = NormalFolder(folder);
            var items = export.Items.Where(i => i.Plc == plc)
                .Where(i => includeTypes || !i.IsDataType)
                .Where(i => includeTagTables || !i.IsTagTable)
                .ToList();
            if (wantedFolder.Length > 0)
            {
                bool In(OfflineItem i) => string.Equals(i.Folder, wantedFolder, StringComparison.OrdinalIgnoreCase) ||
                                          i.Folder.StartsWith(wantedFolder + "/", StringComparison.OrdinalIgnoreCase);
                var inFolder = items.Where(In).ToList();
                if (inFolder.Count == 0 && !export.Items.Any(i => i.Plc == plc && In(i)))
                {
                    var folders = export.Items.Where(i => i.Plc == plc && i.Folder.Length > 0).Select(i => i.Folder).Distinct(StringComparer.OrdinalIgnoreCase)
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).Take(100).ToList();
                    throw new UserError("No folder '" + folder + "' in " + plc + ".", new Dictionary<string, object> { ["folders"] = folders });
                }
                items = inFolder;
            }
            if (!string.IsNullOrEmpty(nameContains))
                items = items.Where(i => i.Name.IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

            int Order(OfflineItem i) => i.IsTagTable ? 2 : i.IsDataType ? 1 : 0;
            items = items.OrderBy(Order).ThenBy(i => i.Folder, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var total = items.Count;
            var rows = items.Take(Math.Max(1, limit ?? 500)).Select(i => i.Row()).ToList();
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name,
                ["plc"] = plc,
                ["count"] = total,
                ["counts_by_type"] = items.GroupBy(i => i.Type).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => (object)g.Count()),
                ["items"] = rows,
            };
            // as tia_list_blocks: a limit asked for is given in full; only the default list is kept short (seen on a real export:
            // limit=5000 gave 155 of 1,556 items, 2026-12-17)
            if (rows.Any(r => r.ContainsKey("safety"))) answer["safety"] = "Objects marked safety are " + SafetyBlock;
            answer = OfflineIncomplete.Put(answer, OfflineIncomplete.Line(export, plc, names: false));
            var dropped = limit == null && Tia.PlcOps.FitAnswer(answer, rows);
            if (rows.Count < total)
            {
                answer["truncated"] = true;
                answer["left_out"] = (total - rows.Count) + " of " + total + " items are left out" + (dropped ? " to keep the answer short" : "") +
                                     ": narrow the list with folder or name_contains, or pass limit=" + total + " for all of them.";
            }
            return answer;
        }

        public const string OnlyRead = "Offline mode only reads the export: changes are made in TIA Portal.";

        /// <summary>One object of the PLC by name; an unknown name is refused with the names that come close.</summary>
        static OfflineItem RequireItem(OfflineExport export, string plc, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new UserError("'name' is missing: the block, data type, tag table or library link to read.");
            var wanted = name.Trim().Trim('"');
            var items = export.Items.Where(i => i.Plc == plc).ToList();
            var item = items.FirstOrDefault(i => i.Name == wanted) ?? items.FirstOrDefault(i => string.Equals(i.Name, wanted, StringComparison.OrdinalIgnoreCase));
            if (item != null) return item;
            var close = items.Where(i => i.Name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0 || wanted.IndexOf(i.Name, StringComparison.OrdinalIgnoreCase) >= 0)
                .Select(i => i.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Take(10).ToList();
            var unreadable = export.Unreadable.Where(u => Path.GetFileNameWithoutExtension(u.Key).Equals(wanted, StringComparison.OrdinalIgnoreCase)).ToList();
            throw new UserError("No '" + wanted + "' in " + plc + " of the export " + export.Name + "." +
                                (unreadable.Count > 0 ? " Its file could not be read: " + unreadable[0].Value + "." : "") +
                                (close.Count > 0 ? " Close: " + string.Join(", ", close) + "." : " offline_list_blocks lists what is there."));
        }

        /// <summary>offline_read_networks: what tia_read_networks gives (and tia_read_block for GRAPH), read from the export.</summary>
        public static Dictionary<string, object> ReadNetworks(string exportName, string plcName, string name, int? from, int? to, bool overview, int? fromLine = null)
        {
            var export = Find(exportName);
            var plc = ResolvePlc(export, plcName);
            var item = RequireItem(export, plc, name);
            var result = new Dictionary<string, object> { ["export"] = export.Name, ["plc"] = plc, ["name"] = item.Name, ["type"] = item.Type };
            if (int.TryParse(item.Number, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)) result["number"] = number;
            if (item.Language != null) result["language"] = item.Language;
            result["folder"] = item.Folder;
            result["source"] = item.Source;
            if (item.InstanceOf != null) result["instance_of"] = item.InstanceOf;
            if (item.IsSafety) { result["safety"] = SafetyBlock; result["safety_note"] = SafetyNote; }

            if (item.IsLibraryLink)
            {
                result["type_guid"] = item.TypeGuid;
                result["version_guid"] = item.VersionGuid;
                result["inside"] = "not available: the export holds only a link to the library, not the " + (item.Type == OfflineItem.LibraryType ? "type's members" : "block's code or interface") +
                                   "; that needs the library";
                var instances = export.Items.Where(i => i.Plc == plc && string.Equals(i.InstanceOf, item.Name, StringComparison.OrdinalIgnoreCase)).Select(i => i.Name).ToList();
                if (instances.Count > 0)
                {
                    result["instance_dbs"] = instances.Take(50).ToList();
                    result["hint"] = "Its instance DBs are exported in full: offline_read_networks on one shows the block's interface as it was when the instance was made.";
                }
                return result;
            }
            if (item.Lines.HasValue) return SclLines(result, OfflineExport.ReadText(item.FullPath), from ?? fromLine, to, OfflineTagNotes.ConstantsOf(export, plc));

            XDocument doc;
            string xml;
            try { xml = OfflineExport.ReadText(item.FullPath); doc = OfflineExport.LoadXml(item.FullPath); }
            catch (Exception e) { throw new UserError("The file " + item.Source + " could not be read (" + PlainWords.Why(e) + "): if another program is writing it, wait and try again; if it is damaged, export this object again."); }
            if (item.OtherTexts.Count > 0) result["comment_languages"] = "shown in " + item.TextLanguage + "; also in the export: " + string.Join(", ", item.OtherTexts);
            if (item.IsTagTable) return TagRows(result, Viewer.SimaticMl.PutFirst(doc, item.TextLanguage), from, to);

            Viewer.BlockDocument parsed = null;
            try { parsed = Viewer.SimaticMl.Parse(xml, item.TextLanguage); } catch { /* the networks below still come from the XML */ }
            var members = parsed?.Interface.Where(m => !m.IsSection).Select(Member).ToList() ?? new List<string>();
            var constants = OfflineTagNotes.ConstantsOf(export, plc);     // Array[1.."MAX_LEN"] → its value next to it
            if (constants.Count > 0) members = members.Select(m => m.IndexOf("Array", StringComparison.OrdinalIgnoreCase) >= 0 ? OfflineTagNotes.WithValues(m, constants) : m).ToList();
            if (!item.IsBlock || item.Type.EndsWith("DB", StringComparison.Ordinal))
            {
                // a data type or a DB: its members are what it holds
                var all = members.Count;
                var first = Math.Max(1, from ?? 1);
                if (all > 0 && first > all) throw new UserError("'" + item.Name + "' has only " + all + " members.");
                if (to < first) throw new UserError("'to' must not be smaller than 'from'.");
                members = members.Skip(first - 1).Take(Math.Min(all, to ?? all) - first + 1).ToList();
                result["members"] = members;
                // the rest could not be asked for (until 2026-12-22)
                if (Tia.PlcOps.FitAnswer(result, members) || members.Count < all)
                {
                    var last = first + members.Count - 1;
                    result["member_count"] = all;
                    result["from"] = first;
                    result["to"] = last;
                    if (last < all) result["left_out"] = "Members " + (last + 1) + "–" + all + " are not in this answer: go on with from=" + (last + 1) + ".";
                }
                if (item.IsBlock) result["retain"] = Tia.PlcOps.RetainOf(doc);      // as tia_read_block says it
                return result;
            }
            if (string.Equals(item.Language, "GRAPH", StringComparison.OrdinalIgnoreCase))
            {
                // the sequence first, the interface in the room that is left: with the interface first, a big sequence lost its
                // conditions, which tia_read_block gives (a real 60-step sequence, 2026-12-19)
                Tia.PlcOps.GraphOutline(item.TextLanguage == null ? xml : Viewer.SimaticMl.PutFirst(doc, item.TextLanguage).ToString(SaveOptions.DisableFormatting), result, "the exported file (source) has them");
                if (from != null || to != null) { result["note"] = "A GRAPH block has steps and transitions, not networks: from/to do not apply; all of them are listed."; return result; }
                var shown = members.Take(MaxInterfaceRows).ToList();
                result["interface"] = shown;
                Tia.PlcOps.FitAnswer(result, shown);
                if (shown.Count < members.Count) result["interface_left_out"] = (members.Count - shown.Count) + " more members are not listed; the exported file (source) has them all.";
                return result;
            }
            if (overview || (from == null && to == null))
            {
                result["interface"] = members.Take(MaxInterfaceRows).ToList();
                if (members.Count > MaxInterfaceRows) result["interface_left_out"] = (members.Count - MaxInterfaceRows) + " more members are not listed; the exported file (source) has them all.";
            }
            result["network_count"] = Tia.NetworkEdit.Units(doc).Count;
            return Tia.NetworkEdit.ReadUnits(result, xml, doc, item.Name, from, to, overview, OnlyRead, codeLines: true, culture: item.TextLanguage, fromLine: fromLine);
        }

        /// <summary>The interface rows a block's overview shows at most (a DB or data type lists all members that fit).</summary>
        public const int MaxInterfaceRows = 150;

        static string Member(Viewer.InterfaceMember m) =>
            m.Section + " " + new string(' ', Math.Max(0, m.Depth - 1) * 2) + m.Name + ": " + m.Datatype +
            (string.IsNullOrEmpty(m.StartValue) ? "" : " := " + m.StartValue) +
            (string.IsNullOrWhiteSpace(m.Comment) ? "" : " // " + m.Comment.Trim());

        static readonly System.Text.RegularExpressions.Regex ArrayBound = new System.Text.RegularExpressions.Regex(@"\bArray\s*\[", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static Dictionary<string, object> SclLines(Dictionary<string, object> result, string text, int? from, int? to, Dictionary<string, string> constants = null)
        {
            var all = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            var first = Math.Max(1, from ?? 1);
            if (first > all.Length) throw new UserError("'" + result["name"] + "' has only " + all.Length + " lines.");
            var last = Math.Min(all.Length, to ?? all.Length);
            if (last < first) throw new UserError("'to' must not be smaller than 'from'.");
            var lines = Enumerable.Range(first, last - first + 1).Select(i => i + ": " + all[i - 1]).ToList();
            // a declaration sized by a PLC constant shows its value (Array[1.."MAX_LEN" (=10)])
            if (constants?.Count > 0) lines = lines.Select(l => ArrayBound.IsMatch(l) ? OfflineTagNotes.WithValues(l, constants) : l).ToList();
            result["line_count"] = all.Length;
            result["lines"] = lines;
            if (Tia.PlcOps.FitAnswer(result, lines) || first > 1 || last < all.Length)
            {
                last = first + lines.Count - 1;
                result["from"] = first;
                result["to"] = last;
                if (last < all.Length) result["hint"] = "Lines " + (last + 1) + "–" + all.Length + " are not in this answer: go on with from=" + (last + 1) + ".";
            }
            return result;
        }

        static string Text(XElement owner, string composition)
        {
            var texts = owner?.Descendants().Where(e => L(e) == "MultilingualText" && (string)e.Attribute("CompositionName") == composition)
                .SelectMany(e => e.Descendants().Where(x => L(x) == "Text")).Select(x => x.Value).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            return texts?.FirstOrDefault();
        }

        static string L(XElement e) => e.Name.LocalName;

        static string AttributeOf(XElement e, string name) =>
            e.Elements().FirstOrDefault(x => L(x) == "AttributeList")?.Elements().FirstOrDefault(x => L(x) == name)?.Value;

        static Dictionary<string, object> TagRows(Dictionary<string, object> result, XDocument doc, int? from, int? to)
        {
            var table = doc.Root?.Elements().FirstOrDefault(e => L(e) == "SW.Tags.PlcTagTable");
            var tags = table?.Descendants().Where(e => L(e) == "SW.Tags.PlcTag").Select(t =>
            {
                var row = new Dictionary<string, object> { ["name"] = AttributeOf(t, "Name"), ["data_type"] = AttributeOf(t, "DataTypeName"), ["address"] = AttributeOf(t, "LogicalAddress") };
                var comment = Text(t, "Comment");
                if (comment != null) row["comment"] = comment;
                return row;
            }).ToList() ?? new List<Dictionary<string, object>>();
            var first = Math.Max(1, from ?? 1);
            var last = Math.Min(tags.Count, to ?? tags.Count);
            if (tags.Count > 0 && first > tags.Count) throw new UserError("'" + result["name"] + "' has only " + tags.Count + " tags.");
            var rows = tags.Skip(first - 1).Take(Math.Max(0, last - first + 1)).ToList();
            result["tag_count"] = tags.Count;
            result["tags"] = rows;
            var constants = table?.Descendants().Where(e => L(e) == "SW.Tags.PlcUserConstant").Select(c => new Dictionary<string, object>
            {
                ["name"] = AttributeOf(c, "Name"), ["data_type"] = AttributeOf(c, "DataTypeName"), ["value"] = AttributeOf(c, "Value"),
            }).ToList();
            if (constants?.Count > 0) result["constants"] = constants;
            if (Tia.PlcOps.FitAnswer(result, rows) || first > 1 || first + rows.Count - 1 < tags.Count)
            {
                last = first + rows.Count - 1;
                result["from"] = first;
                result["to"] = last;
                if (last < tags.Count) result["hint"] = "Tags " + (last + 1) + "–" + tags.Count + " are not in this answer: go on with from=" + (last + 1) + ".";
            }
            return result;
        }

        // ------------------------------------------------------------- where is it used

        /// <summary>offline_find_references: tia_find_references' answer, from the export's files.</summary>
        public static Dictionary<string, object> FindReferences(string exportName, string plcName, string query, bool contains, int? limit)
        {
            if (string.IsNullOrWhiteSpace(query)) throw new UserError("'operand' is missing: the tag, DB member, #local, %address or block to look for.");
            var export = Find(exportName);
            var plcs = string.IsNullOrWhiteSpace(plcName) ? export.Plcs.ToList() : new List<string> { ResolvePlc(export, plcName) };
            var answer = Tia.XrefIndex.Answer(query, contains, limit, plcs.Select(plc =>
            {
                var (index, _, _) = IndexOf(export, plc);
                return new Tia.XrefIndex.SearchPart { Plc = plc, Usages = index.Blocks.Values.SelectMany(b => b.Usages), Tags = OfflineTagNotes.AddressesOf(export, plc), About = About(export, plc, query), Index = IndexInfo(export, plc) };
            }).ToList(), plcs.Count);
            answer["export"] = export.Name;
            answer["not_in_export"] = "Uses by the HMI, by other PLCs and online values are not in an export: a tag used only there shows no use here.";
            // uses inside safety blocks are marked: a technician must not plan a change there (reviewer, 2026-12-17)
            var safetyBlocks = new HashSet<string>(export.Items.Where(i => plcs.Contains(i.Plc) && i.IsSafety).Select(i => i.Plc + "|" + i.Name), StringComparer.OrdinalIgnoreCase);
            Tia.XrefIndex.MarkSafety(answer, (plc, block) => safetyBlocks.Contains(plc + "|" + block));
            var links = export.Items.Where(i => plcs.Contains(i.Plc) && i.Type == OfflineItem.LibraryBlock).Select(i => i.Name).Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (links.Count > 0)
                answer["not_visible"] = links.Count + " library blocks (" + string.Join(", ", links.Take(5)) + (links.Count > 5 ? ", …" : "") +
                                        ") are only links: uses inside them are not listed.";
            answer = OfflineIncomplete.Put(answer, plcs.Select(p => OfflineIncomplete.Line(export, p)).ToArray());
            if (limit == null) Tia.PlcOps.FitAnswer(answer, (List<Dictionary<string, object>>)answer["usages"]);   // not_visible came after the fitting
            if (plcs.Count == 1) OfflineTagNotes.Add(answer, export, plcs[0]);
            return answer;
        }

        /// <summary>A GRAPH sequence as a table (backlog item 54).</summary>
        public static Dictionary<string, object> SequenceTable(string exportName, string plcName, string name, string file, bool overwrite, bool full = false)
        {
            var export = Find(exportName);
            return OfflineWhyOff.Sequence(export, ResolvePlc(export, plcName), name, file, overwrite, full);
        }

        /// <summary>Places by words (backlog item 52): names, titles and comments in every language, best first, by block.</summary>
        public static Dictionary<string, object> FindWords(string exportName, string plcName, string query, int? limit)
        {
            const int Blocks = 15, Lines = 4, AtLeast = 5;
            if (string.IsNullOrWhiteSpace(query)) throw new UserError("'operand' is missing: the words to look for, for example: door station 3.");
            var watch = Stopwatch.StartNew();
            var export = Find(exportName);
            var plcs = string.IsNullOrWhiteSpace(plcName) ? export.Plcs.ToList() : new List<string> { ResolvePlc(export, plcName) };
            var read = plcs.Select(p => OfflineWords.Of(export, p)).ToList();
            var found = OfflineWords.Ask(read.SelectMany(r => r.Places).ToList(), query);
            if (found.Words.Count == 0) throw new UserError("There is no word in '" + query + "' to look for.");
            var whole = found.Blocks.Where(b => b.Tier < 4).ToList();
            // a few with only some of the words as well when there are hardly any with all
            var from = whole.Count >= AtLeast ? whole : found.Blocks;
            var shown = from.Take(limit ?? (whole.Count >= AtLeast ? Blocks : Math.Max(AtLeast, 10))).ToList();
            var uses = new Dictionary<string, List<Viewer.Usage>>(StringComparer.OrdinalIgnoreCase);
            string UsedIn(string plc, string tag)
            {
                if (!uses.TryGetValue(plc, out var all)) uses[plc] = all = AllUsages(export, plc).Where(u => u.BlockType != "PlcTagTable" && u.Access != "Declaration").ToList();
                var own = all.Where(u => string.Equals(u.Operand, "\"" + tag + "\"", StringComparison.OrdinalIgnoreCase) || (u.Operand ?? "").StartsWith("\"" + tag + "\".", StringComparison.OrdinalIgnoreCase)).ToList();
                return own.Count == 0 ? "; no use found" : "; used in " + own[0].Block + ", " + own[0].Where + (own.Count > 1 ? " and " + (own.Count - 1) + " more" : "");
            }
            var rows = shown.Select(b =>
            {
                var row = new Dictionary<string, object> { [b.Item.IsTagTable ? "tag_table" : b.Item.IsDataType ? "data_type" : "block"] = b.Item.Name };
                if (plcs.Count > 1) row["plc"] = b.Item.Plc;
                row["type"] = b.Item.Type;
                if (!string.IsNullOrEmpty(b.Item.Folder)) row["folder"] = b.Item.Folder;
                if (b.Item.IsSafety) row["safety"] = true;
                if (b.Tier == 2) row["words_from"] = "the place and the block's name, title or folder together";
                if (b.Tier == 3) row["words_from"] = "different lines of one network";
                if (b.Tier == 4) row["words_here"] = b.Here == found.Everything ? "all, but far apart" : string.Join(", ", found.Words.Where((w, i) => i < 30 && (b.Here & 1 << i) != 0));
                row["places"] = b.Hits.Take(Lines).Select(h => OfflineWords.Line(h.Place, found.Words, export.Language) + (h.Place.Kind == OfflineWords.Kind.Tag && h.Place.Where != "constant" ? UsedIn(b.Item.Plc, h.Place.Name) : "")).ToList();
                if (b.Hits.Count > Lines) row["more_places"] = b.Hits.Count - Lines;
                return row;
            }).ToList();
            string Count(int n) => n + (n == 1 ? " block, data type or tag table" : " blocks, data types and tag tables");
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name,
                ["words"] = found.Words,
                ["result"] = found.Blocks.Count == 0 ? "None of the words is in a name, title or comment."
                    : whole.Count > 0 ? "All words together in " + Count(whole.Count) + ", best first" + (from == whole ? "." : "; then some with only a part of them.") : "No place has all words; " + Count(found.Blocks.Count) + " with some of them, best first.",
                ["found"] = rows,
            };
            if (found.Ignored.Count > 0) answer["words_ignored"] = found.Ignored;
            if (found.Nowhere.Count > 0) answer["words_nowhere"] = found.Nowhere;
            var left = new List<string>();
            if (from.Count > shown.Count) left.Add(Count(from.Count - shown.Count) + " more: use a more telling word, or limit");
            if (from == whole && found.Blocks.Count > whole.Count) left.Add(Count(found.Blocks.Count - whole.Count) + " with only some of the words");
            if (left.Count > 0) answer["left_out"] = left;
            var unread = read.SelectMany(r => r.Unread).ToList();
            if (unread.Count > 0) answer["not_read"] = unread.Take(10).ToList();
            answer["note"] = "Names, titles and comments say what somebody wrote, perhaps long ago: read the network before relying on one. Words are not translated: try those the plant uses, in its language.";
            answer["next"] = "offline_read_networks shows a network; offline_find_references without words=true where a tag is used.";
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return OfflineIncomplete.Put(answer, plcs.Select(p => OfflineIncomplete.Line(export, p)).ToArray());
        }

        /// <summary>
        /// Where is it used, on two lines (reviewer, 2026-12-17): two PLCs of one export, or the same PLC of two exports, side
        /// by side per block: how many uses both have (the same block, access and instruction), and each use only one side has,
        /// with its place, so a missing interlock on one line stands out. Network numbers may differ between the lines.
        /// </summary>
        public static Dictionary<string, object> FindReferencesOnTwo(string exportName, string plcName, string otherExport, string otherPlc, string query, bool contains, int? limit)
        {
            if (string.IsNullOrWhiteSpace(query)) throw new UserError("'operand' is missing: the tag, DB member, #local, %address or block to look for.");
            var a = FindOrOpen(exportName);
            var b = string.IsNullOrWhiteSpace(otherExport) ? a : FindOrOpen(otherExport);
            string pa, pb;
            if (ReferenceEquals(a, b))
            {
                if (string.IsNullOrWhiteSpace(otherPlc)) throw new UserError("Name the second PLC with other_plc (" + string.Join(", ", a.Plcs) + "), or a second export with other_export.");
                pb = ResolvePlc(a, otherPlc);
                pa = string.IsNullOrWhiteSpace(plcName) ? (a.Plcs.Count == 2 ? a.Plcs.First(p => p != pb) : null) : ResolvePlc(a, plcName);
                if (pa == null) throw new UserError("Name the first PLC with plc (" + string.Join(", ", a.Plcs) + ").");
                if (pa == pb) throw new UserError("plc and other_plc are the same PLC (" + pa + "): name two different PLCs, or a second export with other_export.");
            }
            else
            {
                pa = ResolvePlc(a, plcName);
                pb = ResolvePlc(b, string.IsNullOrWhiteSpace(otherPlc) && b.Plcs.Count > 1 ? plcName : otherPlc);
            }
            List<Viewer.Usage> Uses(OfflineExport e, string plc, out Viewer.TagAddress address) =>
                Viewer.TagAddress.Search(IndexOf(e, plc).index.Blocks.Values.SelectMany(x => x.Usages), query, contains, OfflineTagNotes.AddressesOf(e, plc), out address);
            var left = Uses(a, pa, out var addressLeft);
            var right = Uses(b, pb, out var addressRight);
            string Way(Viewer.Usage u) => u.Access + " " + (u.Context ?? "") + " " + u.Operand;
            string Place(Viewer.Usage u) => u.Where + ": " + u.Operand + " " + u.Access + (string.IsNullOrEmpty(u.Context) ? "" : " (" + u.Context + ")");
            var blocks = new List<Dictionary<string, object>>();
            var sameBlocks = new List<string>();
            int both = 0, onlyLeft = 0, onlyRight = 0;
            var names = left.Select(u => u.Block).Concat(right.Select(u => u.Block)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase);
            foreach (var block in names)
            {
                var l = left.Where(u => string.Equals(u.Block, block, StringComparison.OrdinalIgnoreCase)).ToList();
                var r = right.Where(u => string.Equals(u.Block, block, StringComparison.OrdinalIgnoreCase)).ToList();
                // pair the uses of the same way (access, instruction, operand), in order; what is left over is on one side only
                var extraLeft = new List<Viewer.Usage>();
                var pool = r.GroupBy(Way).ToDictionary(g => g.Key, g => new Queue<Viewer.Usage>(g), StringComparer.Ordinal);
                var paired = 0;
                foreach (var u in l)
                    if (pool.TryGetValue(Way(u), out var q) && q.Count > 0) { q.Dequeue(); paired++; }
                    else extraLeft.Add(u);
                var extraRight = pool.Values.SelectMany(q => q).ToList();
                both += paired; onlyLeft += extraLeft.Count; onlyRight += extraRight.Count;
                if (extraLeft.Count == 0 && extraRight.Count == 0) { sameBlocks.Add(block); continue; }
                var row = new Dictionary<string, object> { ["block"] = block, ["on_both"] = paired };
                if (l.Count == 0) row["block_note"] = "no use of it in this block on the left" + (a.Items.Any(i => i.Plc == pa && string.Equals(i.Name, block, StringComparison.OrdinalIgnoreCase)) ? "" : " (the block is not there)");
                if (r.Count == 0) row["block_note"] = "no use of it in this block on the right" + (b.Items.Any(i => i.Plc == pb && string.Equals(i.Name, block, StringComparison.OrdinalIgnoreCase)) ? "" : " (the block is not there)");
                if (extraLeft.Count > 0) row["only_left"] = extraLeft.Select(Place).ToList();
                if (extraRight.Count > 0) row["only_right"] = extraRight.Select(Place).ToList();
                blocks.Add(row);
            }
            var max = limit ?? 50;
            var answer = new Dictionary<string, object>
            {
                ["query"] = query,
                ["left"] = a.Name + "/" + pa,
                ["right"] = b.Name + "/" + pb,
                ["result"] = onlyLeft + onlyRight == 0
                    ? (both == 0 ? "used on neither side" : "used the same way on both sides: " + Count(both, "use") + " in " + Count(sameBlocks.Count, "block"))
                    : Count(onlyLeft + onlyRight, "use") + (onlyLeft + onlyRight == 1 ? " differs in " : " differ in ") + Count(blocks.Count, "block") + ": " + onlyLeft + " only on the left, " + onlyRight + " only on the right; " + both + " on both",
                ["blocks_that_differ"] = blocks.Take(max).ToList(),
                ["read_only"] = "Searched in the exported files, without TIA Portal.",
            };
            if (addressLeft != null) answer["address"] = "Left: " + addressLeft.Text() + " Right: " + addressRight.Text();
            if (blocks.Count > max) answer["left_out"] = (blocks.Count - max) + " more blocks differ: pass limit=N.";
            if (sameBlocks.Count > 0) answer["same_in_blocks"] = sameBlocks.Count <= 20 ? (object)sameBlocks : sameBlocks.Count;
            var safety = blocks.Select(x => (string)x["block"]).Where(n => a.Items.Concat(b.Items).Any(i => i.IsSafety && (i.Plc == pa || i.Plc == pb) && string.Equals(i.Name, n, StringComparison.OrdinalIgnoreCase))).ToList();
            if (safety.Count > 0) answer["safety"] = "Safety blocks among them (" + string.Join(", ", safety) + "): " + SafetyBlock;
            if (left.Count == 0 && right.Count == 0) answer["hint"] = "No use of '" + query + "' on either side; check the name (contains=true finds names that contain it).";
            answer = OfflineIncomplete.Put(answer, OfflineIncomplete.Line(a, pa), OfflineIncomplete.Line(b, pb));
            if (limit == null) Tia.PlcOps.FitAnswer(answer, (List<Dictionary<string, object>>)answer["blocks_that_differ"]);
            return answer;
        }

        static string Count(int n, string what) => n + " " + what + (n == 1 ? "" : "s");

        static Dictionary<string, object> IndexInfo(OfflineExport export, string plc)
        {
            var (index, failed, seconds) = IndexOf(export, plc);
            var info = new Dictionary<string, object> { ["plc"] = plc, ["blocks_indexed"] = index.Blocks.Count, ["seconds"] = seconds };
            var notIndexed = Tia.XrefIndex.NotIndexed(failed);
            if (notIndexed != null) info["not_indexed"] = notIndexed;
            return info;
        }

        /// <summary>When the operand names an object of the export: a library link, an instance DB or a safety block.</summary>
        static Dictionary<string, object> About(OfflineExport export, string plc, string query)
        {
            var text = query.Trim();
            if (text.StartsWith("#", StringComparison.Ordinal) || text.StartsWith("%", StringComparison.Ordinal)) return null;
            var end = text.StartsWith("\"", StringComparison.Ordinal) ? text.IndexOf('"', 1) : -1;
            var name = end > 0 ? text.Substring(1, end - 1) : text.Trim('"');
            var items = export.Items.Where(i => i.Plc == plc).ToList();
            var item = items.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
            if (item == null && end < 0 && name.IndexOf('.') > 0) item = items.FirstOrDefault(i => string.Equals(i.Name, name.Substring(0, name.IndexOf('.')), StringComparison.OrdinalIgnoreCase));
            if (item == null || !(item.IsLibraryLink || item.IsSafety || item.InstanceOf != null)) return null;
            var about = new Dictionary<string, object> { ["name"] = item.Name, ["plc"] = plc };
            if (item.IsLibraryLink)
            {
                about["library_link"] = "only a link to the library: its own code is not in the export, so uses inside it are not listed; its callers and instance DBs are.";
                var instances = items.Count(i => string.Equals(i.InstanceOf, item.Name, StringComparison.OrdinalIgnoreCase));
                if (instances > 0) about["instance_dbs"] = instances;
            }
            if (item.InstanceOf != null) about["instance_of"] = item.InstanceOf;
            if (item.IsSafety) { about["safety"] = SafetyBlock; about["safety_note"] = SafetyNote; }
            return about;
        }

        /// <summary>How many objects of the PLC use this name (call it, are its instance DB, declare it), itself left out.</summary>
        internal static int UsedBy(OfflineExport export, string plc, string name)
        {
            var (index, _, _) = IndexOf(export, plc);
            return Viewer.CrossReference.Search(index.Blocks.Values.SelectMany(b => b.Usages), "\"" + name + "\"", false)
                         .Select(u => u.Block).Where(b => !string.Equals(b, name, StringComparison.OrdinalIgnoreCase))
                         .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        }

        /// <summary>Every use in the PLC's blocks, from its cross-reference index (built on the first search).</summary>
        internal static List<Viewer.Usage> AllUsages(OfflineExport export, string plc) =>
            IndexOf(export, plc).index.Blocks.Values.SelectMany(b => b.Usages ?? Enumerable.Empty<Viewer.Usage>()).ToList();

        static (Tia.XrefIndex.PlcIndex index, List<string> failed, double seconds) IndexOf(OfflineExport export, string plc)
        {
            lock (export.Xref)
            {
                if (export.Xref.TryGetValue(plc, out var known)) return known;
                var watch = Stopwatch.StartNew();
                var index = new Tia.XrefIndex.PlcIndex { Project = export.Name, ProjectPath = export.Folder, Plc = plc, Updated = DateTime.Now };
                var failed = new List<string>();
                var items = export.Items.Where(i => i.Plc == plc).ToList();
                foreach (var item in items)
                {
                    var type = item.Type == "PlcStruct" ? "PlcType" : item.IsTagTable ? "PlcTagTable" : item.Type;
                    var entry = new Tia.XrefIndex.BlockEntry { Name = item.Name, BlockType = type, Folder = item.Folder };
                    if (item.IsLibraryLink)
                    {
                        // a library FB with instance DBs counts as an FB, so a declaration of it is a multi-instance, as in TIA Portal
                        if (item.Type == OfflineItem.LibraryBlock && items.Any(i => string.Equals(i.InstanceOf, item.Name, StringComparison.OrdinalIgnoreCase))) entry.BlockType = "FB";
                        else continue;
                    }
                    else
                    {
                        try { entry.Usages = UsagesOf(item, type); }
                        catch (Exception e) when (!(e is OutOfMemoryException)) { entry.Error = PlainWords.Why(e); failed.Add(item.Name + ": " + entry.Error); }
                    }
                    var key = item.IsTagTable ? "tag table " + item.Name : item.Name;
                    if (!index.Blocks.ContainsKey(key)) index.Blocks[key] = entry;
                }
                Tia.XrefIndex.NameDeclarations(index);
                var built = (index, failed, Math.Round(watch.Elapsed.TotalSeconds, 1));
                export.Xref[plc] = built;
                return built;
            }
        }

        static List<Viewer.Usage> UsagesOf(OfflineItem item, string type)
        {
            if (item.Lines.HasValue)
            {
                var source = OfflineExport.ReadText(item.FullPath);
                var declarations = Viewer.CrossReference.FromDeclarationSource(source, item.Name, type);
                if (type != "FB" && type != "FC" && type != "OB") return declarations;
                return Viewer.CrossReference.WithIndexOperands(Viewer.CrossReference.FromSource(source, item.Name, type)).Concat(declarations).ToList();
            }
            if (item.IsTagTable)
                return OfflineExport.LoadXml(item.FullPath).Descendants().Where(e => L(e) == "SW.Tags.PlcTag")
                    .Select(t => (name: AttributeOf(t, "Name"), type: AttributeOf(t, "DataTypeName")))
                    .Where(t => !string.IsNullOrEmpty(t.type) && t.type.IndexOf('"') >= 0)
                    .SelectMany(t => Viewer.CrossReference.FromTag(t.name, t.type, item.Name)).ToList();
            if (type == "InstanceDB")
                return string.IsNullOrEmpty(item.InstanceOf) ? new List<Viewer.Usage>()
                    : new List<Viewer.Usage> { new Viewer.Usage { Operand = "\"" + item.InstanceOf + "\"", Access = "InstanceDB", Block = item.Name, BlockType = "InstanceDB", Context = item.InstanceOf } };
            var parsed = Viewer.SimaticMl.Parse(OfflineExport.ReadText(item.FullPath), item.TextLanguage);
            if (!item.IsBlock || type.EndsWith("DB", StringComparison.Ordinal))
                return Viewer.CrossReference.FromInterface(parsed.Interface, item.Name, type);
            var usages = Viewer.CrossReference.FromBlock(parsed);
            foreach (var u in usages) { u.Block = item.Name; u.BlockType = type; }
            return Viewer.CrossReference.WithIndexOperands(usages).Concat(Viewer.CrossReference.FromInterface(parsed.Interface, item.Name, type)).ToList();
        }
    }
}
