using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>Program blocks, PLC data types, tags, sources and compiling for one PLC.</summary>
    internal static class PlcOps
    {
        internal sealed class Found
        {
            public object Item;
            public string Folder;
            public bool IsType;
        }

        static readonly string[] SourceExtensions = { "scl", "db", "udt", "awl" };

        // ------------------------------------------------------------- walking groups

        /// <summary>All program blocks of a PLC with their folder path.</summary>
        internal static IEnumerable<(object item, string folder)> AllBlocks(PlcRef plc) =>
            CallMemo.Active ? CallMemo.Get("blocks|" + plc.Label, () => Walk(BlockRoot(plc), "Blocks", "").ToList()) : Walk(BlockRoot(plc), "Blocks", "");

        /// <summary>All blocks with name, number group (OB, FB, FC, DB) and number; read once per tool call (CallMemo).</summary>
        static List<(object item, string name, string group, int? number)> BlockNumbers(PlcRef plc) =>
            CallMemo.Get("numbers|" + plc.Label, () => AllBlocks(plc)
                .Select(b => (b.item, Late.Str(b.item, "Name"), NumberGroup(b.item), Late.TryGet(b.item, "Number") as int?)).ToList());

        /// <summary>All PLC data types of a PLC with their folder path.</summary>
        internal static IEnumerable<(object item, string folder)> AllTypes(PlcRef plc) => Walk(TypeRoot(plc), "Types", "");

        /// <summary>All tag tables of a PLC with their folder path.</summary>
        internal static IEnumerable<(object item, string folder)> AllTagTables(PlcRef plc) => Walk(TagRoot(plc), "TagTables", "");

        /// <param name="folders">Filled on the way, when given: every folder below the start ("A", "A/B", ...) with how many items are directly in it, empty ones too.</param>
        static IEnumerable<(object item, string folder)> Walk(object group, string itemsProperty, string path, List<(string path, int count)> folders = null)
        {
            if (group == null) yield break;
            var items = Late.Items(Late.TryGet(group, itemsProperty));
            if (path.Length > 0) folders?.Add((path, items.Count));
            foreach (var item in items) yield return (item, path);
            foreach (var sub in Late.Items(Late.TryGet(group, "Groups")))
            {
                var name = Late.Str(sub, "Name");
                foreach (var x in Walk(sub, itemsProperty, FolderPath.Below(path, name), folders)) yield return x;
            }
        }

        /// <summary>Finds an item by name using composition.Find in every group (much faster than reading every name).</summary>
        static Found FindIn(object group, string itemsProperty, string name, string path)
        {
            if (group == null) return null;
            var hit = Late.TryFind(Late.TryGet(group, itemsProperty), name);
            if (hit != null) return new Found { Item = hit, Folder = path };
            foreach (var sub in Late.Items(Late.TryGet(group, "Groups")))
            {
                var subName = Late.Str(sub, "Name");
                var found = FindIn(sub, itemsProperty, name, FolderPath.Below(path, subName));
                if (found != null) return found;
            }
            return null;
        }

        static object BlockRoot(PlcRef plc) => Late.Get(plc.Software, "BlockGroup");
        static object TypeRoot(PlcRef plc) => Late.TryGet(plc.Software, "TypeGroup");
        static object TagRoot(PlcRef plc) => Late.Get(plc.Software, "TagTableGroup");

        public static Found FindBlockOrType(PlcRef plc, string name) =>
            CallMemo.Get("find|" + plc?.Label + "|" + name, () => FindBlockOrTypeNow(plc, name));

        static Found FindBlockOrTypeNow(PlcRef plc, string name)
        {
            var block = FindIn(BlockRoot(plc), "Blocks", name, "");
            if (block != null) return block;
            var type = FindIn(TypeRoot(plc), "Types", name, "");
            if (type != null) type.IsType = true;
            return type;
        }

        /// <summary>
        /// A PLC data type only, not a block. The folder each type was found in is remembered, so the next lookup asks TIA Portal in
        /// that folder only; when the type is not there (moved, deleted, another project), all types are read in one pass per call.
        /// Finding each type folder by folder took about 0.5 s per type on the F-CPU copy (189 types), and the one pass about 1 s,
        /// in every tag list that needed a type's size.
        /// </summary>
        public static Found FindType(PlcRef plc, string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            var key = plc?.Label + "|" + name;
            if (TypeFolders.TryGetValue(key, out var folder))
            {
                try
                {
                    var hit = Late.TryFind(Late.TryGet(ResolveGroup(TypeRoot(plc), folder, false), "Types"), name);
                    if (hit != null) return new Found { Item = hit, Folder = folder, IsType = true };
                }
                catch (UserError) { /* the folder is gone: look everywhere */ }
            }
            if (!CallMemo.Active)                                    // outside a tool call (the app): one lookup, nothing to share
            {
                var one = FindIn(TypeRoot(plc), "Types", name, "");
                if (one != null) { one.IsType = true; TypeFolders[key] = one.Folder; }
                return one;
            }
            var all = CallMemo.Get("types|" + plc?.Label, () =>
            {
                var map = new Dictionary<string, Found>(StringComparer.OrdinalIgnoreCase);
                foreach (var (item, path) in Walk(TypeRoot(plc), "Types", ""))
                {
                    var n = Late.Str(item, "Name");
                    if (n != null && !map.ContainsKey(n)) map[n] = new Found { Item = item, Folder = path, IsType = true };
                }
                foreach (var t in map) TypeFolders[plc?.Label + "|" + t.Key] = t.Value.Folder;
                return map;
            });
            return all.TryGetValue(name, out var found) ? found : null;
        }

        static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> TypeFolders =
            new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static Found RequireBlockOrType(PlcRef plc, string name) =>
            FindBlockOrType(plc, name) ?? throw new UserError(Safety.GeneratedUnreadable(plc, name) ?? UnderSystemBlocks(plc, name) ??
                                                              "No block or PLC data type named '" + name + "' in " + plc.Label + ". Use tia_list_blocks.");

        /// <summary>
        /// The folder under System blocks that holds a block of this name, such as "System blocks/STEP 7 Safety/F-I/O data blocks", or null.
        /// TIA Portal fills those folders itself (F-I/O DBs, instance DBs of F-instructions, the safety compiler's blocks: 379 on a real
        /// F-CPU, 2026-12-21); the bridge walks only the user's folders, so "no block named" sent the user to tia_list_blocks, which lists none of them.
        /// </summary>
        public static string SystemBlockFolder(PlcRef plc, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            return CallMemo.Get("system block|" + plc?.Label + "|" + name, () =>
            {
                try
                {
                    foreach (var group in Late.Items(Late.TryGet(BlockRoot(plc), "SystemBlockGroups")))
                    {
                        var found = FindIn(group, "Blocks", name.Trim(), Late.Str(group, "Name"));
                        if (found != null) return found.Folder;   // the top group is called "System blocks" itself
                    }
                }
                catch (Exception e) { Log.Warn("The System blocks folders could not be read for " + name + ": " + e.Message); }
                return null;
            });
        }

        internal static string UnderSystemBlocks(PlcRef plc, string name) =>
            SystemBlockFolder(plc, name) is string folder
                ? "'" + name.Trim() + "' is in " + plc.Label + " under " + folder + ". " + Safety.SystemBlocks + ", and the bridge does not read or list " +
                  "them. Look at it in TIA Portal; tia_find_references shows where the program uses it."
                : null;

        /// <summary>Resolves "Folder/Sub" below a system group, optionally creating missing groups.</summary>
        static object ResolveGroup(object root, string folder, bool create, List<object> created = null)
        {
            var group = root;
            if (string.IsNullOrWhiteSpace(folder)) return group;
            foreach (var part in FolderPath.Names(folder))
            {
                var groups = Late.Get(group, "Groups");
                var next = Late.TryFind(groups, part);
                if (next == null)
                {
                    if (!create) throw new UserError("Folder '" + folder + "' does not exist. tia_list_blocks lists the folders (" + FolderPath.Hint + ").");
                    next = Late.Call(groups, "Create", part);
                    created?.Add(next);
                }
                group = next;
            }
            return group;
        }

        /// <summary>Removes folders this call created, deepest first, while they are still empty (a write that failed after
        /// creating its folder leaves none behind; reviewer, 2026-12-07). A folder something landed in stays.</summary>
        static void RemoveCreatedIfEmpty(List<object> created)
        {
            for (var i = created.Count - 1; i >= 0; i--)
            {
                var g = created[i];
                try
                {
                    var content = Late.TryGet(g, "Blocks") ?? Late.TryGet(g, "Types") ?? Late.TryGet(g, "TagTables");
                    if (Late.Items(content).Any() || Late.Items(Late.Get(g, "Groups")).Any()) return;   // its parents are not empty either
                    Late.Call(g, "Delete");
                }
                catch (Exception e) when (!(e is LateBindingException)) { Log.Warn("A folder created for the write could not be removed again: " + e.Message); return; }
            }
        }

        // ------------------------------------------------------------- describing

        internal const string OnlyThroughType = " (changes only through the type, in TIA Portal)";

        public static Dictionary<string, object> Describe(Found f, bool consistency = true, string language = null)
        {
            var item = f.Item;
            var d = new Dictionary<string, object> { ["name"] = Late.Str(item, "Name") };
            if (f.IsType)
            {
                d["kind"] = "UDT";
            }
            else
            {
                d["kind"] = item.GetType().Name; // OB, FB, FC, GlobalDB, InstanceDB, ArrayDB
                d["number"] = Phases.Timed("list: number", () => Late.TryGet(item, "Number"));
                d["language"] = language ?? Phases.Timed("list: language", () => Late.Str(item, "ProgrammingLanguage"));
            }
            if (!string.IsNullOrEmpty(f.Folder)) d["folder"] = f.Folder;
            if (consistency && Phases.Timed("list: consistent", () => Late.TryGet(item, "IsConsistent")) is bool b && !b) d["consistent"] = false;
            if (Phases.Timed("list: know-how protection", () => Late.TryGet(item, "IsKnowHowProtected")) is bool k && k) d["know_how_protected"] = true;
            var libraryType = Phases.Timed("list: library type", () => Safety.LibraryTypeOf(item));
            if (libraryType != null) d["library_type"] = libraryType + OnlyThroughType;
            return d;
        }

        /// <summary>
        /// About this many characters of rows in one list answer (found on V20: the whole PLC's block list was 110 KB, all tag
        /// tables 192 KB); the rest is left out with a note saying how to ask for it, as tia_read_block does for big blocks.
        /// </summary>
        public const int MaxListChars = 30000;      // 50,000 until 2026-12-22 (reviewer: over 30 KB an answer pages or points to a narrower call)

        /// <summary>The steps and transitions of a GRAPH sequence: more, since they cannot be asked for in parts and shortening drops conditions.</summary>
        public const int MaxGraphChars = 50000;

        /// <summary>
        /// tia_list_blocks reads whether a block is consistent only when asked, or for a list of at most this many items: it costs a
        /// call into TIA Portal a block (V20, F-CPU copy: 12 s of an 18.9 s list of 500 blocks, 2026-12-07; half of the first answer's
        /// list for 100 rows nobody had asked about, 2026-12-28). A longer list says that it was not read.
        /// </summary>
        public const int ConsistencyRows = 25;

        /// <summary>Drops rows from the end until the whole answer, measured as it is sent, fits MaxListChars. True when rows were dropped.</summary>
        internal static bool FitAnswer<T>(Dictionary<string, object> answer, List<T> rows)
        {
            var dropped = false;
            for (var chars = Mcp.McpServer.AnswerChars(answer); chars > MaxListChars && rows.Count > 1; chars = Mcp.McpServer.AnswerChars(answer))
            {
                var keep = Math.Max(1, (int)(rows.Count * (double)MaxListChars / chars * 0.97));
                rows.RemoveRange(keep, rows.Count - keep);
                dropped = true;
            }
            return dropped;
        }

        /// <summary>Whether a folder path is the wanted folder or below it: "Line 1" is not the start of "Line 10".</summary>
        static bool InFolder(string path, string wanted) =>
            wanted.Length == 0 || string.Equals(path, wanted, StringComparison.OrdinalIgnoreCase) || path.StartsWith(wanted + "/", StringComparison.OrdinalIgnoreCase);

        /// <param name="limit">Rows asked for; without it at most 500, and only as many as fit MaxListChars.</param>
        /// <param name="checkCompiled">Read for every row whether it is compiled; otherwise only for a short list.</param>
        public static object ListBlocks(PlcRef plc, string folder, string nameContains, bool includeTypes, int? limit, bool includeFolders = true, bool checkCompiled = false)
        {
            var maxRows = limit ?? 500;
            var wanted = FolderPath.Normal(folder);
            // one walk gives the blocks and the folders with their counts: two took 2.9 of 7.7 s on 921 blocks (V20, 2026-12-20)
            var blockFolders = new List<(string path, int count)>();
            var typeFolders = new List<(string path, int count)>();
            var blocks = Phases.Timed("list: walk the folders", () => Walk(BlockRoot(plc), "Blocks", "", blockFolders).ToList());
            var types = includeTypes ? Phases.Timed("list: walk the type folders", () => Walk(TypeRoot(plc), "Types", "", typeFolders).ToList()) : new List<(object item, string folder)>();
            if (wanted.Length > 0)
            {
                if (!blockFolders.Concat(typeFolders).Any(f => InFolder(f.path, wanted)))
                    throw new UserError("There is no folder '" + wanted + "'" + (includeTypes ? "" : " under Program blocks") + " (" + FolderPath.Hint + ").",
                        new Dictionary<string, object> { ["folders"] = blockFolders.Select(f => f.path).Take(300).ToList() });
            }
            var hits = new List<(object item, string path, bool isType, string language)>();
            var counts = new SortedDictionary<string, SortedDictionary<string, int>>(StringComparer.Ordinal);
            var blockHits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var typeHits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void Add(object item, string path, bool isType)
            {
                if (!InFolder(path, wanted)) return;
                if (!string.IsNullOrEmpty(nameContains) &&
                    (Late.Str(item, "Name") ?? "").IndexOf(nameContains, StringComparison.OrdinalIgnoreCase) < 0) return;
                var type = isType ? "UDT" : item.GetType().Name;
                var language = isType ? "-" : Phases.Timed("list: language", () => Late.Str(item, "ProgrammingLanguage")) ?? "-";
                if (!counts.TryGetValue(type, out var byLanguage)) counts[type] = byLanguage = new SortedDictionary<string, int>(StringComparer.Ordinal);
                byLanguage[language] = byLanguage.TryGetValue(language, out var c) ? c + 1 : 1;
                (isType ? typeHits : blockHits).Add(path ?? "");
                hits.Add((item, path, isType, language == "-" ? null : language));
            }

            foreach (var (b, path) in blocks) Add(b, path, false);
            foreach (var (t, path) in types) Add(t, path, true);
            var total = hits.Count;
            var readCompiled = checkCompiled || total <= ConsistencyRows;
            var rows = new List<Dictionary<string, object>>();

            var answer = new Dictionary<string, object>
            {
                ["plc"] = plc.Label,
                ["count"] = total,
                ["counts_by_type"] = counts.ToDictionary(kv => kv.Key, kv => (object)new Dictionary<string, object>(kv.Value.ToDictionary(x => x.Key, x => (object)x.Value)) { ["total"] = kv.Value.Values.Sum() }),
                ["folders"] = includeFolders ? ShownFolders(blockFolders, blockHits, "blocks") : null,
                ["type_folders"] = includeFolders ? ShownFolders(typeFolders, typeHits, "types") : null,
                ["items"] = rows,
            };
            foreach (var key in new[] { "folders", "type_folders" })
                if (answer[key] == null) answer.Remove(key);
            // only what is sent is described: 500 were, and the 155 that fit were sent (Line1, 2026-12-28, bug 128). FitAnswer below
            // still measures the whole answer.
            var chars = limit == null ? Mcp.McpServer.AnswerChars(answer) : 0;
            foreach (var hit in hits.Take(maxRows))
            {
                var row = Phases.Timed("list: describe", () => Describe(new Found { Item = hit.item, Folder = hit.path, IsType = hit.isType }, readCompiled, hit.language));
                rows.Add(row);
                if (limit != null) continue;
                chars += Mcp.McpServer.AnswerChars(row) + 1 - (row.TryGetValue("library_type", out var own) && ((string)own).EndsWith(OnlyThroughType, StringComparison.Ordinal) ? OnlyThroughType.Length : 0);
                if (chars > MaxListChars) break;
            }
            // said once, not on each of 34 rows (Line1, one long chat, 2026-12-21: 1.6 KB of a 19 KB list)
            var typed = rows.Where(r => r.TryGetValue("library_type", out var t) && t is string s && s.EndsWith(OnlyThroughType, StringComparison.Ordinal)).ToList();
            foreach (var r in typed) r["library_type"] = ((string)r["library_type"]).Substring(0, ((string)r["library_type"]).Length - OnlyThroughType.Length);
            if (typed.Count > 0) answer["library_type_note"] = "Items with library_type change only through the type, in TIA Portal.";
            var leftOutForSize = limit == null && (FitAnswer(answer, rows) || rows.Count < Math.Min(total, maxRows));
            if (!readCompiled)
                answer["consistency"] = "Not read whether these items are compiled (it takes TIA Portal long for many): pass check_compiled=true, or list one folder " +
                                        "(up to " + ConsistencyRows + " items are always checked). An item that is not compiled then has consistent=false.";
            if (total > rows.Count)
            {
                answer["truncated"] = true;
                answer["left_out"] = (total - rows.Count) + " of " + total + " items are left out" + (leftOutForSize ? " to keep the answer short" : "") +
                                     ": narrow the list with folder (the folders listed have their block counts) or name_contains, or pass limit=" + total + " for all of them.";
            }
            return answer;

            // only the folders the filter asked for: below 'folder', and with a name filter only folders holding a match
            // the total with all folders below next to a folder's own count: Claude added them up by itself, once wrongly (2026-12-28)
            List<Dictionary<string, object>> ShownFolders(List<(string path, int count)> all, HashSet<string> holding, string countName)
            {
                var totals = new Dictionary<string, (int count, bool parent)>(StringComparer.Ordinal);
                foreach (var f in all)
                    for (var (path, own) = (f.path, true); path.Length > 0; (path, own) = (path.LastIndexOf('/') is var cut && cut > 0 ? path.Substring(0, cut) : "", false))
                    {
                        totals.TryGetValue(path, out var sum);
                        totals[path] = (sum.count + f.count, sum.parent || !own);
                    }
                var shown = all
                    .Where(f => InFolder(f.path, wanted))
                    .Where(f => string.IsNullOrEmpty(nameContains) || holding.Contains(f.path))
                    .Take(300).Select(f =>
                    {
                        var row = new Dictionary<string, object> { ["folder"] = f.path, [countName] = f.count };
                        if (totals[f.path].parent) row["with_subfolders"] = totals[f.path].count;
                        return row;
                    }).ToList();
                return shown.Count == 0 ? null : shown;
            }
        }

        // ------------------------------------------------------------- reading

        /// <summary>
        /// Which members of a DB or FB keep their value through a power cycle, as one list (the source spreads them over
        /// VAR RETAIN sections next to a NON_RETAIN default; TIA Portal V20 writes both). A text instead of the list when the
        /// block is not compiled: exporting it would compile it as a side effect.
        /// </summary>
        static object RetainInfo(Found found)
        {
            if (found.IsType) return null;
            var kind = found.Item.GetType().Name;
            if (kind != "FB" && !kind.EndsWith("DB", StringComparison.Ordinal)) return null;
            // Said, not left out: without it a missing list looked like "no member is retentive" (seen on a real TIA Portal
            // after applying a staged source, which is generated without compiling).
            if (Late.TryGet(found.Item, "IsConsistent") is bool c && !c) return "unknown: the block is not compiled; compile it (" + (Switches.ReadOnly ? "in TIA Portal; the bridge is read-only" : "tia_compile") + ") and read it again";
            try
            {
                return RetainOf(System.Xml.Linq.XDocument.Parse(ExportOnce(found.Item, false)));
            }
            catch (Exception e) when (!(e is LateBindingException)) { return null; }
        }

        /// <summary>The retentive members in a block's XML, or the sentence that there is none (offline_read_networks says it for a DB too).</summary>
        internal static object RetainOf(System.Xml.Linq.XDocument doc)
        {
                var retentive = doc.Descendants().Where(e => e.Name.LocalName == "Member")
                    .Select(m => new { m, r = (string)m.Attribute("Remanence") })
                    .Where(x => x.r != null && x.r != "NonRetain")
                    .Select(x =>
                    {
                        var path = string.Join(".", x.m.AncestorsAndSelf().Where(e => e.Name.LocalName == "Member").Reverse().Select(e => (string)e.Attribute("Name")));
                        var section = (string)x.m.Ancestors().FirstOrDefault(e => e.Name.LocalName == "Section")?.Attribute("Name");
                        return (section != null ? section + "." : "") + path + (x.r == "Retain" ? "" : " (" + x.r + ")");
                    }).ToList();
                return retentive.Count > 0 ? (object)retentive : "no member is retentive";
        }

        /// <summary>Above this, a block with networks comes as an overview pointer instead of its whole text (ZZ_Big_STL, 383 networks: about 20 KB).</summary>
        public const int MaxReadChars = 16000;
        /// <summary>The same for an XML export (LAD/FBD), which is far more verbose: a real 3-network FBD block is 28 KB, MotorSoftstart 100 KB (60,000 until 2026-12-22).</summary>
        public const int MaxReadXmlChars = 30000;

        /// <summary>
        /// A big STL/LAD/FBD block in one answer floods the conversation, and it is changed network by network anyway
        /// (tia_read_networks / tia_edit_networks). SCL, DB and UDT sources over the limit come in parts (SourcePart).
        /// </summary>
        internal static Dictionary<string, object> Capped(Dictionary<string, object> result, bool whole, int? fromLine = null, string culture = null)
        {
            var language = result.TryGetValue("language", out var l) ? l as string : null;
            // the fail-safe languages too (F_FBD, F_FBD_LIB, ...): seen on V20 (2026-12-14), an F_FBD block came back as 699 KB in one answer
            if (language != null && language.StartsWith("F_", StringComparison.OrdinalIgnoreCase)) language = language.Substring(2).Split('_')[0];
            if (whole || !(result["content"] is string content)) return result;
            var networks = new[] { "STL", "LAD", "FBD", "GRAPH" }.Contains(language, StringComparer.OrdinalIgnoreCase);
            if ((string)result["format"] != "xml")
            {
                if (!networks || fromLine != null) return SourcePart(result, content, fromLine);
                if (content.Length <= MaxReadChars) return result;
            }
            // as it is sent: quotes and line ends take two characters there (two real projects, 2026-12-20: up to 64,677 bytes)
            else if (content.Length <= MaxReadXmlChars && Mcp.McpServer.AnswerBytes(result) <= MaxReadXmlChars) return result;
            else if (!networks)
            {
                result.Remove("content");
                result["size"] = content.Length + " characters (xml)";
                result["content_left_out"] = "'" + result["name"] + "' is too big for one answer as XML. tia_read_block with format='source' returns it in parts; whole=true returns the XML anyway.";
                return result;
            }
            result.Remove("content");
            result["size"] = content.Length + " characters (" + result["format"] + ")";
            if (string.Equals(language, "GRAPH", StringComparison.OrdinalIgnoreCase))
            {
                // seen on V20: a 33-step sequence is 248 KB of XML, more than a client takes in one answer; GRAPH has no
                // networks to read one by one, so list what is in it
                GraphOutline(content, result, culture: culture);
                result["content_left_out"] = "'" + result["name"] + "' is too big for one answer: its steps and transitions are listed here, with the tags each condition uses; " +
                                             "how a condition combines them (and, or, not) is in the XML, which whole=true returns. The bridge does not change GRAPH blocks.";
                return result;
            }
            var readOnly = result.ContainsKey("safety") || result.ContainsKey("library_type");   // no tool changes these
            result["content_left_out"] = "'" + result["name"] + "' is too big for one answer. Read it network by network: tia_read_networks with " +
                                         "name='" + result["name"] + "' (an overview of what each network does), then from/to for the networks you need" + (readOnly ? ". " : "; ") +
                                         (readOnly ? "" : "change them with tia_edit_networks. ") + "whole=true returns everything anyway.";
            return result;
        }

        /// <summary>
        /// Source text in parts of whole lines, each as much as one answer takes: three SCL blocks of a real project came as
        /// answers of 86 to 93 KB (2026-12-20). Every part says that it is one, so nobody writes it back as the whole block.
        /// </summary>
        static Dictionary<string, object> SourcePart(Dictionary<string, object> result, string content, int? fromLine)
        {
            if (fromLine == null && Mcp.McpServer.AnswerBytes(result) <= MaxListChars) return result;
            var lines = content.Split('\n');
            var first = Math.Max(1, fromLine ?? 1);
            if (first > lines.Length) throw new UserError("'" + result["name"] + "' has only " + lines.Length + " lines.");
            if (first > 1) { result.Remove("retain"); result.Remove("start_values"); }   // the first part has them
            for (var count = lines.Length - first + 1; ;)
            {
                var last = first + count - 1;
                result["content"] = string.Join("\n", lines.Skip(first - 1).Take(count));
                result["lines"] = first + "-" + last + " of " + lines.Length;
                if (last < lines.Length)
                    result["next"] = "Only a part of the source: tia_read_block with from_line=" + (last + 1) + " returns the next one. Read every part before writing this block back.";
                var bytes = Mcp.McpServer.AnswerBytes(result);
                if (bytes <= MaxListChars || count == 1) return result;
                count = Math.Max(1, Math.Min(count - 1, (int)(count * (double)MaxListChars / bytes * 0.97)));
            }
        }

        /// <summary>
        /// What a GRAPH sequence does, without its XML: each step with its actions, what its interlock and supervision use and the
        /// transitions after it; each transition with what it uses and the step(s) it leads to. Until 2026-12-14 only the names of
        /// the steps and transitions were listed, so nobody could tell from the answer what a big sequence does.
        /// </summary>
        /// <param name="rest">Where everything is when the answer had to be shortened ("whole=true has them"): the offline tool has no such argument.</param>
        internal static void GraphOutline(string xml, Dictionary<string, object> result, string rest = "whole=true has them", string culture = null)
        {
            Viewer.GraphBlock graph;
            try { graph = Viewer.SimaticMl.Parse(xml, culture).Graph; }
            catch (Exception e) { Log.Warn("The GRAPH export of " + result["name"] + " could not be read: " + e.Message); return; }
            if (graph == null) return;
            var steps = new List<object>();
            var transitions = new List<object>();
            foreach (var q in graph.Sequences)
            {
                var stepNames = q.Steps.GroupBy(s => s.Number).ToDictionary(g => g.Key, g => g.Key + " " + g.First().Name);
                var transitionNames = q.Transitions.GroupBy(t => t.Number).ToDictionary(g => g.Key, g => g.Key + " " + g.First().Name);
                foreach (var s in q.Steps)
                {
                    var row = new Dictionary<string, object> { ["step"] = s.Number + " " + s.Name };
                    if (graph.Sequences.Count > 1) row["sequence"] = q.Index;
                    if (s.Init) row["initial"] = true;
                    if (!string.IsNullOrWhiteSpace(s.Comment)) row["comment"] = s.Comment;
                    if (s.Actions.Count > 0) row["actions"] = s.Actions.Select(ActionText).ToList();
                    var interlock = Uses(s.Interlocks);
                    if (interlock.Count > 0) row["interlock_uses"] = interlock;
                    var supervision = Uses(s.Supervisions);
                    if (supervision.Count > 0) row["supervision_uses"] = supervision;
                    row["next"] = After(q, Viewer.GraphNodeKind.Step, s.Number, Viewer.GraphNodeKind.Transition, transitionNames);   // several: an alternative branch
                    steps.Add(row);
                }
                foreach (var t in q.Transitions)
                {
                    var row = new Dictionary<string, object> { ["transition"] = t.Number + " " + t.Name };
                    if (graph.Sequences.Count > 1) row["sequence"] = q.Index;
                    if (!string.IsNullOrWhiteSpace(t.Comment)) row["comment"] = t.Comment;
                    row["uses"] = Uses(new[] { t.Condition });
                    row["to"] = After(q, Viewer.GraphNodeKind.Transition, t.Number, Viewer.GraphNodeKind.Step, stepNames);           // several: a simultaneous branch
                    transitions.Add(row);
                }
            }
            if (graph.Sequences.Count > 1) result["sequences"] = graph.Sequences.Count;
            var always = Uses(graph.PreOperations.Concat(graph.PostOperations));
            if (always.Count > 0) result["permanent_instructions_use"] = always;
            result["steps"] = steps;
            result["transitions"] = transitions;
            if (Mcp.McpServer.AnswerChars(result) <= MaxGraphChars) return;
            // lists as they are while it fits (answers are compact since 2026-12-22), then each on one line; when that is not enough (sequences of 110 steps in a second
            // real project on V20, 2026-12-14) the least needed goes first, step by step, until it fits
            var rows = steps.Concat(transitions).Cast<Dictionary<string, object>>().ToList();
            var lists = rows.SelectMany(r => r.Where(p => p.Value is List<string>).Select(p => (row: r, key: p.Key, list: (List<string>)p.Value))).ToList();
            const int all = 1 << 20;   // more than any condition has
            bool Fits(string note)
            {
                if (note != null) result["steps_note"] = note;
                return Mcp.McpServer.AnswerChars(result) <= MaxGraphChars;
            }
            foreach (var atMost in new[] { all, 8, 4, 2 })
            {
                foreach (var (row, key, list) in lists)
                {
                    var cut = key.EndsWith("uses", StringComparison.Ordinal) && list.Count > atMost + 1;
                    row[key] = string.Join("; ", cut ? list.Take(atMost) : list) + (cut ? "; and " + (list.Count - atMost) + " more" : "");
                }
                if (Fits(atMost == all ? null : "Of long conditions only the first " + atMost + " tags are named (\"and N more\"); " + rest + " all.")) return;
            }
            var left = new List<string>();
            foreach (var (key, what) in new[] { ("comment", "comments"), ("supervision_uses", "supervisions"), ("interlock_uses", "interlocks"), ("uses", "conditions of the transitions"), ("actions", "actions") })
            {
                if (rows.Count(r => r.Remove(key)) == 0) continue;
                left.Add(what);
                if (Fits("Too long with everything. Left out: " + string.Join(", ", left) + "; " + rest +
                         (key != "uses" && key != "actions" ? ". Of long conditions only the first 2 tags are named (\"and N more\")." : "."))) return;
            }
        }

        internal static string ActionText(Viewer.GraphAction a) =>
            (string.IsNullOrEmpty(a.Event) ? "" : a.Event + " ") + (string.IsNullOrEmpty(a.Qualifier) ? "" : a.Qualifier + " ") + a.Text +
            (a.Interlock ? " (only while the interlock is fulfilled)" : "");

        /// <summary>The operands and called blocks of a condition (which tags it looks at; how they are combined is in the XML).</summary>
        internal static List<string> Uses(IEnumerable<Viewer.Network> networks) =>
            networks.Where(n => n?.Graph != null)
                    .SelectMany(n => n.Graph.Operands.Values.Select(o => o.Text).Concat(n.Graph.Elements.Values.Where(e => e.IsCall).Select(e => "\"" + e.Name + "\"")))
                    .Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList();

        /// <summary>The steps after a transition, or the transitions after a step, through any branches between them.</summary>
        internal static List<string> After(Viewer.GraphSequence q, Viewer.GraphNodeKind fromKind, int from, Viewer.GraphNodeKind wanted, Dictionary<int, string> names)
        {
            var found = new List<string>();
            var seen = new HashSet<string>();
            void Follow(Viewer.GraphNodeKind kind, int number)
            {
                if (!seen.Add(kind + "|" + number)) return;
                foreach (var c in q.Connections.Where(c => c.From.Kind == kind && c.From.Number == number))
                    if (c.To.Kind == wanted) found.Add((names.TryGetValue(c.To.Number, out var n) ? n : c.To.Number.ToString()) + (c.Jump ? " (jump)" : ""));
                    else if (c.To.Kind == Viewer.GraphNodeKind.End) found.Add("(end of the sequence)");
                    else if (c.To.Kind == Viewer.GraphNodeKind.Branch) Follow(c.To.Kind, c.To.Number);
            }
            Follow(fromKind, from);
            return found.Distinct().ToList();
        }

        /// <summary>What an instance DB belongs to, and whether that comes from a library (reviewer, 2026-12-14); null for other blocks.</summary>
        internal static string InstanceOf(PlcRef plc, Found found)
        {
            if (found.IsType || !(Late.TryGet(found.Item, "InstanceOfName") is string of) || of.Length == 0) return null;
            var owner = FindBlockOrType(plc, of);
            if (owner == null) return "\"" + of + "\" (not a block or data type of this PLC: a system or technology type)";
            var library = Safety.LibraryTypeOf(owner.Item);
            return (owner.IsType ? "data type" : owner.Item.GetType().Name) + " \"" + of + "\"" + (library == null ? "" : " (" + library + ")");
        }

        /// <summary>The text of an instance DB holds only the start values set in the DB itself: an empty BEGIN looked as if they were missing.</summary>
        static string StartValues(string source)
        {
            var begin = System.Text.RegularExpressions.Regex.Match(source ?? "", @"^\s*BEGIN\b(?<values>.*)", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.Singleline);
            var set = begin.Success ? System.Text.RegularExpressions.Regex.Matches(begin.Groups["values"].Value, ":=").Count : 0;
            return set == 0 ? "none is set in this DB: all are the ones in its type's interface (read that block for them)"
                            : set + " set in this DB (after BEGIN); all others are the ones in its type's interface";
        }

        public static object ReadBlock(PlcRef plc, string name, string format, bool whole = false, int? fromLine = null, string culture = null)
        {
            format = string.IsNullOrEmpty(format) ? "auto" : format.ToLowerInvariant();
            var found = RequireBlockOrType(plc, name);
            var result = Describe(found);
            RefuseGenerated(plc, found);
            var safety = found.IsType ? null : Safety.ReadNote(plc, found.Item);
            if (safety != null) result["safety"] = safety;
            var instanceOf = InstanceOf(plc, found);
            if (instanceOf != null) result["instance_of"] = instanceOf;
            var extension = SourceExtension(found);

            if (format != "xml" && extension != null)
            {
                try
                {
                    result["format"] = "source";
                    result["source_type"] = extension;
                    result["content"] = GenerateSource(plc, found.Item, extension);
                    var retain = RetainInfo(found);
                    if (retain != null) result["retain"] = retain;
                    if (instanceOf != null) result["start_values"] = StartValues((string)result["content"]);
                    return Capped(result, whole, fromLine);
                }
                catch (Exception e) when (format == "auto" && !(e is UserError))
                {
                    Log.Warn("Generating source for " + name + " failed, falling back to XML: " + e.Message);
                    result["note"] = "TIA Portal could not write its source text (" + Offline.PlainWords.Said(e).TrimEnd('.') + "); this is the exported block instead.";
                }
            }
            else if (format == "source")
            {
                throw new UserError("'" + name + "' is written in " + (result.TryGetValue("language", out var l) ? l : "a graphical language") +
                                    "; only an XML export is available. Use format='xml'.");
            }

            result.Remove("source_type");
            result["format"] = "xml";
            result["content"] = ExportXml(found.Item, withDefaults: false);
            return Capped(result, whole, culture: culture);
        }

        static string SourceExtension(Found f)
        {
            if (f.IsType) return "udt";
            var language = Late.Str(f.Item, "ProgrammingLanguage") ?? "";
            var kind = f.Item.GetType().Name;
            if (language == "SCL") return "scl";
            if (language == "STL") return "awl";
            if (language == "DB" || kind.EndsWith("DB", StringComparison.Ordinal)) return "db";
            return null; // LAD, FBD, GRAPH, ... are only available as XML
        }

        internal static string GenerateSource(PlcRef plc, object item, string extension) => GenerateSource(plc, new List<object> { item }, extension);

        /// <summary>One source file for several blocks or types (only those, not their dependencies).</summary>
        internal static string GenerateSource(PlcRef plc, List<object> items, string extension)
        {
            using (var tmp = new TempDir())
            {
                var file = new FileInfo(Path.Combine(tmp.Path, SafeFileName(items.Count == 1 ? Late.Str(items[0], "Name") : "batch") + "." + extension));
                var group = Late.Get(plc.Software, "ExternalSourceGroup");
                var list = items.ToArray();
                DiskRoom.Written(file.FullName, () =>
                {
                    try { Late.Call(group, "GenerateSource", list, file, "None"); }
                    catch (LateBindingException) { Late.Call(group, "GenerateSource", list, file); }
                });
                return File.ReadAllText(file.FullName);
            }
        }

        /// <summary>
        /// Exports a block / type as SimaticML. TIA Portal cannot export an inconsistent block (e.g. right after an import, or an
        /// instance DB after its FB changed): then just this block is compiled and the export is tried once more.
        /// </summary>
        /// <remarks>CompiledAt: the block's ModifiedDate that the last such compile on this thread left, read before the export.</remarks>
        public static string ExportXml(object item, bool withDefaults)
        {
            // seen on V20 with a know-how protected OB: Openness only says "The export of block 'X' is not permitted."
            if (Late.TryGet(item, "IsKnowHowProtected") is bool protectedBlock && protectedBlock)
                throw new UserError(KnowHowProtected(Late.Str(item, "Name")));
            try { return ExportOnce(item, withDefaults); }
            catch (Exception e) when (!(e is LateBindingException) && e.Message.IndexOf("is not permitted", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                throw new UserError("TIA Portal does not permit exporting '" + Late.Str(item, "Name") + "' (" + FirstLine(e.Message) + "). " +
                                    "Blocks with know-how protection and some system blocks cannot be read or copied through Openness.");
            }
            catch (Exception e) when (!(e is LateBindingException) && !DiskRoom.IsFull(e) && Late.TryGet(item, "IsConsistent") is bool consistent && !consistent)
            {
                if (LeaveUncompiled(item) is string why)
                    throw new UserError("'" + Late.Str(item, "Name") + "' was not read: " + why + ".") { Uncompiled = why };
                var compiler = Late.GetService(item, OpennessNames.Compilable);
                if (compiler == null) throw;
                Log.Info(Late.Str(item, "Name") + " is inconsistent and cannot be exported; compiling just this block first.");
                WhatChanged.CompileToRead(Late.Str(item, "Name"), () => Late.Call(compiler, "Compile"), () => StampOf(item));
                CompiledAt = Late.TryGet(item, "ModifiedDate") as DateTime?;
                try { return ExportOnce(item, withDefaults); }
                catch (Exception again) when (!(again is LateBindingException) && !DiskRoom.IsFull(again) && Late.TryGet(item, "IsConsistent") is bool still && !still)
                {
                    throw new UserError("TIA Portal cannot export '" + Late.Str(item, "Name") + "': it does not compile (e.g. it uses a block or tag " +
                                        "that does not exist yet). Run tia_compile with block='" + Late.Str(item, "Name") + "' to see the errors, fix them, then try again.");
                }
            }
        }

        [ThreadStatic] internal static DateTime? CompiledAt;

        /// <summary>
        /// Why a block that is not compiled is left unread instead of compiled first, or null when it may be compiled (reviewer,
        /// 2026-12-29: one search on a project just upgraded compiled 250 blocks, safety blocks among them, also with --read-only).
        /// A safety block never is, in any mode, nor one whose language cannot be read; with read-only on, nothing is.
        /// </summary>
        internal static string LeaveUncompiled(object item)
        {
            if (Late.Has(item, "ProgrammingLanguage"))
            {
                var language = Late.TryGet(item, "ProgrammingLanguage")?.ToString();
                if (string.IsNullOrEmpty(language) || Safety.IsFLanguage(language))
                    return "a safety block that is not compiled, and the bridge never compiles a safety block to read it; compile the safety program in TIA Portal first";
            }
            return Switches.ReadOnly ? "not compiled, and a read-only bridge compiles nothing to read it; compile the PLC in TIA Portal first" : null;
        }

        static readonly Regex RejectedWord = new Regex(@"The specified value \\?""(?<w>[A-Za-z_][A-Za-z0-9_]*)\\?"" is invalid|after '+(?<w>[A-Za-z_][A-Za-z0-9_]*) '+");

        /// <summary>
        /// A member named like a word of the source language (seen on V20: counter, timer, name, title, version, author, family,
        /// time, type; label, value and block are fine) makes generation fail with "The specified value "counter" is invalid",
        /// and the next lines fail after it. TIA Portal itself writes such members in quotes ("counter" : Int;), which works.
        /// </summary>
        internal static string KeywordMemberHint(string source, string error)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(error)) return null;
            var words = RejectedWord.Matches(error).Cast<Match>().Select(m => m.Groups["w"].Value).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(w => Regex.IsMatch(source, @"^[ \t]*" + Regex.Escape(w) + @"[ \t]*(\{[^}]*\})?[ \t]*:(?!=)", RegexOptions.Multiline | RegexOptions.IgnoreCase))
                .ToList();
            if (words.Count == 0) return null;
            var list = string.Join(", ", words.Select(w => "'" + w + "'"));
            var declared = Regex.Match(source, @"^[ \t]*" + Regex.Escape(words[0]) + @"[ \t]*(\{[^}]*\})?[ \t]*:[ \t]*(?<t>[^;\r\n]+?)[ \t]*(:=[^;\r\n]*)?;",
                                       RegexOptions.Multiline | RegexOptions.IgnoreCase);
            var type = declared.Success ? declared.Groups["t"].Value : "Int";
            return (words.Count == 1 ? "The member " + list + " is named like a keyword" : "The members " + list + " are named like keywords") +
                   " of the source language, which TIA Portal does not accept as a plain name (the errors on the lines after it follow from that). " +
                   "Write the name in quotes, as TIA Portal itself does: \"" + words[0] + "\" : " + type + "; or rename it (e.g. '" + words[0] + "Value').";
        }

        /// <summary>
        /// Whether a block is know-how protected; a state TIA Portal does not answer refuses (reviewer, 2026-12-07: every guard fails
        /// closed). Its code cannot be exported, so a replaced protected block could never be brought back.
        /// </summary>
        internal static bool IsKnowHowProtected(Found found)
        {
            if (found == null || !Late.Has(found.Item, "IsKnowHowProtected")) return false;
            try { return Late.Get(found.Item, "IsKnowHowProtected") is bool k && k; }
            catch (Exception e)
            {
                var inner = e is System.Reflection.TargetInvocationException t && t.InnerException != null ? t.InnerException : e;
                throw new UserError("Nothing was changed: whether '" + Late.Str(found.Item, "Name") + "' is know-how protected could not be read (" + inner.Message +
                                    "). Check the connection with tia_status and try again, or ask the user to make this change in TIA Portal.");
            }
        }

        /// <summary>Refuses replacing a know-how protected block: its code would be lost, and no backup of it can be made.</summary>
        internal static void RefuseKnowHowProtected(Found found, string what)
        {
            if (found == null || found.IsType || !IsKnowHowProtected(found)) return;
            throw new UserError("Nothing was changed: " + KnowHowProtected(Late.Str(found.Item, "Name")) + " The bridge never " + what + " it: its " +
                                "protected code would be lost, and TIA Portal does not export it for a backup.");
        }

        /// <summary>A read of the F-OB and the other blocks TIA Portal protects itself: says so instead of asking for a password nobody has.</summary>
        internal static void RefuseGenerated(PlcRef plc, Found found)
        {
            if (found.IsType || !(Late.TryGet(found.Item, "IsKnowHowProtected") is bool k && k)) return;
            var why = Safety.GeneratedUnreadable(plc, Late.Str(found.Item, "Name"));
            if (why != null) throw new UserError(why);
        }

        internal static string KnowHowProtected(string name) =>
            "'" + name + "' is know-how protected: TIA Portal does not let anyone read, export or change its code without the " +
            "protection password. Its name, type and number are in tia_list_blocks; to work on its code, someone with the password " +
            "has to remove the protection in TIA Portal first.";

        static string FirstLine(string message)
        {
            var lines = (message ?? "").Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            return lines.LastOrDefault(l => l.IndexOf("not permitted", StringComparison.OrdinalIgnoreCase) >= 0) ?? lines.FirstOrDefault() ?? "";
        }

        static string ExportOnce(object item, bool withDefaults)
        {
            using (var tmp = new TempDir())
            {
                var file = new FileInfo(Path.Combine(tmp.Path, "export.xml"));
                DiskRoom.Written(file.FullName, () => Late.Call(item, "Export", file, withDefaults ? "WithDefaults" : "None"));
                return File.ReadAllText(file.FullName);
            }
        }

        // ------------------------------------------------------------- copying

        /// <summary>The longest block name TIA Portal V20 takes (126 characters: "The block name ... is invalid").</summary>
        internal const int MaxBlockName = 125;

        /// <summary>
        /// Why TIA Portal would refuse this name for a new block, or null. Seen on V20: a quote ("invalid character") and 126
        /// characters fail only when the import runs, i.e. in review mode only when the user applies the change.
        /// </summary>
        internal static string BlockNameProblem(string name)
        {
            if (name.Length > MaxBlockName) return "is too long: TIA Portal allows at most " + MaxBlockName + " characters for a block name (this one has " + name.Length + ").";
            if (name.IndexOf('"') >= 0) return "contains a quote (\"), which TIA Portal does not allow in a block name.";
            if (name.Any(char.IsControl)) return "contains a control character (e.g. a line break), which TIA Portal does not allow in a block name.";
            return null;
        }

        /// <summary>
        /// The longest tag, interface member and folder name TIA Portal V20 takes (2026-12-07: 128 went in; 129 failed only when
        /// the change was applied, with "values that are not allowed" for tags and folders and "is not unique or is a reserved
        /// keyword" for a member).
        /// </summary>
        internal const int MaxName = 128;

        /// <summary>"is too long: ..." when a tag, member or folder name is over TIA Portal's limit, else null.</summary>
        internal static string LongNameProblem(string name, string what) =>
            name != null && name.Trim().Length > MaxName
                ? "is too long: TIA Portal allows at most " + MaxName + " characters for a " + what + " name (this one has " + name.Trim().Length + ")"
                : null;

        /// <summary>The first 40 characters of a name, for messages about names that are too long.</summary>
        internal static string Shown(string name) => name == null || name.Length <= 40 ? name : name.Substring(0, 40) + "…";

        /// <summary>Refuses a folder path with a part over TIA Portal's limit before anything is staged or created.</summary>
        internal static void CheckFolderName(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            foreach (var part in FolderPath.Names(folder))
                if (LongNameProblem(part, "folder") is string problem)
                    throw new UserError("Nothing was changed: folder '" + Shown(part) + "' " + problem + ".");
        }

        /// <summary>
        /// Copies a block or PLC data type inside TIA Portal: export, new name (and number), import into a folder.
        /// Nothing goes through the chat, so big blocks copy as easily as small ones.
        /// </summary>
        public static object CopyBlock(TiaSession session, PlcRef plc, string source, string newName, int? number, string folder, bool review)
        {
            CheckFolderName(folder);
            if (string.IsNullOrWhiteSpace(newName)) throw new UserError("'new_name' is required.");
            newName = newName.Trim();
            var nameProblem = BlockNameProblem(newName);
            if (nameProblem != null) throw new UserError("'" + newName + "' " + nameProblem);
            if (FindBlockOrType(plc, newName) != null) throw new UserError("A block or data type named '" + newName + "' already exists. Choose another new_name.");
            var found = RequireBlockOrType(plc, source);
            Phases.Mark("find names");
            Safety.RefuseExisting(plc, source, "copies");
            Phases.Mark("safety");
            if (Late.TryGet(found.Item, "IsKnowHowProtected") is bool k && k) throw new UserError(KnowHowProtected(source));

            var doc = System.Xml.Linq.XDocument.Parse(ExportXml(found.Item, withDefaults: false), System.Xml.Linq.LoadOptions.PreserveWhitespace);
            Phases.Mark("export");
            var block = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal) || e.Name.LocalName.StartsWith("SW.Types.", StringComparison.Ordinal))
                        ?? throw new UserError("The export of '" + source + "' contains no block.");
            var attributes = block.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList") ?? throw new UserError("The export of '" + source + "' has no attributes.");
            var nameElement = attributes.Elements().FirstOrDefault(e => e.Name.LocalName == "Name") ?? throw new UserError("The export of '" + source + "' has no name.");
            nameElement.Value = newName;

            int? usedNumber = null;
            var numberElement = attributes.Elements().FirstOrDefault(e => e.Name.LocalName == "Number");
            if (numberElement != null)
            {
                var group = NumberGroup(found.Item);
                var taken = new HashSet<int>(BlockNumbers(plc).Where(b => b.group == group && b.number.HasValue).Select(b => b.number.Value));
                // seen on V20: three copies staged in a row all chose FB 9001; numbers of new blocks that wait count too
                if (review)
                    foreach (var t in group == "DB" ? new[] { "GlobalDB", "InstanceDB" } : new[] { found.Item.GetType().Name })
                        taken.UnionWith(NewBlock.PendingNumbers(plc, t));
                if (number.HasValue && taken.Contains(number.Value))
                    throw new UserError(group + " " + number + " is already used" + (review ? " (or waits as a pending change)" : "") +
                                        ". Leave 'number' out to take a free one.");
                usedNumber = number ?? Enumerable.Range(9000, 50000).First(n => !taken.Contains(n));
                Phases.Mark("free number");
                numberElement.Value = usedNumber.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var auto = attributes.Elements().FirstOrDefault(e => e.Name.LocalName == "AutoNumber");
                if (auto != null) auto.Value = "false";
            }

            var target = string.IsNullOrWhiteSpace(folder) ? found.Folder : FolderPath.Normal(folder);
            var xml = doc.Declaration != null ? doc.Declaration + Environment.NewLine + doc.Root : doc.ToString(System.Xml.Linq.SaveOptions.None);
            var result = ImportXml(session, plc, found.IsType ? "type" : "block", xml, target, review: review, tool: "tia_copy_block") as Dictionary<string, object>
                         ?? new Dictionary<string, object>();
            result["copy_of"] = source;
            result["name"] = newName;
            if (usedNumber.HasValue) result["number"] = usedNumber.Value;
            result["folder"] = string.IsNullOrEmpty(target) ? null : target;
            if (!review) result["hint"] = "The copy is not called anywhere. It may still use the original's instance DBs and tags.";
            return result;
        }

        /// <summary>Blocks that share a number range: OB, FB, FC, and all DBs together.</summary>
        static string NumberGroup(object item) => NumberGroup(item.GetType().Name);

        static string NumberGroup(string type) => type.EndsWith("DB", StringComparison.Ordinal) ? "DB" : type;

        /// <summary>
        /// TIA Portal V20 imports a block whose number another block already has without a word, also with AutoNumber=true
        /// (seen: a second FB 48 next to ZZ_MI_LadCaller, still there after compiling and saving). Refuse that up front.
        /// Replacing a block of the same name with its own number is fine. withPending: also numbers new blocks wait for as
        /// pending changes (when staging; not when such a change is applied, as it would find itself).
        /// </summary>
        static void CheckNumberFree(PlcRef plc, string xml, bool withPending)
        {
            System.Xml.Linq.XElement block;
            try { block = System.Xml.Linq.XDocument.Parse(xml).Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal)); }
            catch (System.Xml.XmlException) { return; }
            var attributes = block?.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList");
            var numberText = attributes?.Elements().FirstOrDefault(e => e.Name.LocalName == "Number")?.Value;
            if (!int.TryParse(numberText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number)) return;
            var type = block.Name.LocalName.Substring("SW.Blocks.".Length);
            var group = NumberGroup(type);
            var name = attributes.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value;

            // Usually the number is free, and that needs no names: only the numbers of this range are read, and a name where the number is the same.
            // (Every name and number of the PLC took about 3 s on a real project, when staging and again when applying, 2026-12-22.)
            var same = AllBlocks(plc).Where(b => NumberGroup(b.item) == group && Late.TryGet(b.item, "Number") as int? == number)
                                     .Any(b => !string.Equals(Late.Str(b.item, "Name"), name, StringComparison.OrdinalIgnoreCase));
            if (!same && (!withPending || !PendingNumbersOf(plc, group, type).Contains(number))) return;

            var others = BlockNumbers(plc).Where(b => b.group == group && !string.Equals(b.name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            var taken = new HashSet<int>(others.Where(b => b.number.HasValue).Select(b => b.number.Value));
            var pending = withPending ? PendingNumbersOf(plc, group, type) : new HashSet<int>();
            if (!taken.Contains(number) && !pending.Contains(number)) return;

            var owner = others.FirstOrDefault(b => b.number == number);
            var free = Enumerable.Range(number + 1, 60000 - number).FirstOrDefault(n => !taken.Contains(n) && !pending.Contains(n));
            throw new UserError(group + " " + number + " is already " +
                                (owner.item != null ? "'" + owner.name + "'" : "taken by a new block that waits as a pending change") +
                                ". TIA Portal would import a second " + group + " " + number + " without a word. Change <Number> in the XML" +
                                (free > 0 ? " to " + free + " (the next free one)" : "") + " and import it again.");
        }

        static HashSet<int> PendingNumbersOf(PlcRef plc, string group, string type)
        {
            var pending = new HashSet<int>();
            foreach (var t in group == "DB" ? new[] { "GlobalDB", "InstanceDB" } : new[] { type }) pending.UnionWith(NewBlock.PendingNumbers(plc, t));
            return pending;
        }

        /// <summary>
        /// Refuses a 'number' that cannot be given, before TIA Portal generates anything: this was noticed only afterwards, with the
        /// blocks already there (reviewer, 2026-12-14). False when the one block exists with that number: nothing to renumber.
        /// </summary>
        static bool CheckNumberForSource(PlcRef plc, List<Dictionary<string, object>> units, int number)
        {
            var names = units.Select(u => (string)u["name"]).Distinct().ToList();
            var fresh = names.Where(n => FindBlockOrType(plc, n) == null).ToList();
            if (fresh.Count == 0 && names.Count == 1 && Late.TryGet(FindBlockOrType(plc, names[0]).Item, "Number") is int has && has == number) return false;
            if (fresh.Count != 1)
                throw new UserError("Nothing was changed: 'number' can only be used when the source creates exactly one new block (it creates " + fresh.Count + "). " +
                                    "Leave 'number' out, or write the new block in a call of its own.");
            var kind = ((string)units.First(u => (string)u["name"] == fresh[0])["kind"]).ToUpperInvariant();
            var group = kind == "FUNCTION" ? "FC" : kind == "FUNCTION_BLOCK" ? "FB" : kind == "ORGANIZATION_BLOCK" ? "OB" : kind == "DATA_BLOCK" ? "DB" : null;
            if (group == null) throw new UserError("Nothing was changed: '" + fresh[0] + "' is a PLC data type, which has no number. Leave 'number' out.");
            var owner = BlockNumbers(plc).FirstOrDefault(b => b.group == group && b.number == number);
            if (owner.item != null)
                throw new UserError("Nothing was changed: " + group + " " + number + " is already '" + owner.name + "'. Leave 'number' out to take a free one.");
            return true;
        }

        // ------------------------------------------------------------- writing source

        static readonly Regex UnitPattern = new Regex(
            @"^\s*(FUNCTION_BLOCK|ORGANIZATION_BLOCK|DATA_BLOCK|FUNCTION|TYPE)\s+(?:""([^""]+)""|([A-Za-z_][\w]*))",
            RegexOptions.Multiline | RegexOptions.IgnoreCase);

        /// <summary>The blocks/types a source declares, e.g. [{kind: FUNCTION_BLOCK, name: Motor}].</summary>
        public static List<Dictionary<string, object>> DeclaredUnits(string source) =>
            UnitPattern.Matches(source ?? "").Cast<Match>()
                .Select(m => new Dictionary<string, object>
                {
                    ["kind"] = m.Groups[1].Value.ToUpperInvariant(),
                    ["name"] = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value,
                }).ToList();

        /// <summary>
        /// Blocks the source would replace in a way that loses work: a different language (e.g. LAD/FBD/GRAPH networks
        /// rewritten as SCL), a different block type (FC vs FB), or a know-how protected block.
        /// </summary>
        public static List<Dictionary<string, object>> FindRiskyReplacements(PlcRef plc, List<Dictionary<string, object>> units, string extension)
        {
            var risky = new List<Dictionary<string, object>>();
            foreach (var unit in units)
            {
                var kind = (string)unit["kind"];
                if (kind == "TYPE") continue; // PLC data types have no networks to lose

                var name = (string)unit["name"];
                var existing = FindBlockOrType(plc, name);                 // remembered from the safety check (CallMemo)
                if (existing == null || existing.IsType) continue;

                var info = Describe(existing);
                var language = Late.Str(existing.Item, "ProgrammingLanguage") ?? "";
                var existingKind = existing.Item.GetType().Name;
                var newLanguage = kind == "DATA_BLOCK" ? "DB" : extension == "awl" ? "STL" : "SCL";
                var newKind = kind == "FUNCTION_BLOCK" ? "FB" : kind == "FUNCTION" ? "FC" : kind == "ORGANIZATION_BLOCK" ? "OB" : "DB";

                string reason = null;
                if (IsKnowHowProtected(existing))
                    reason = "it is know-how protected";
                else if (newKind == "DB" ? !existingKind.EndsWith("DB", StringComparison.Ordinal) : existingKind != newKind)
                    reason = "it is a " + existingKind + ", the source declares a " + newKind;
                else if (!string.Equals(language, newLanguage, StringComparison.OrdinalIgnoreCase) &&
                         !(newLanguage == "DB" && language.EndsWith("DB", StringComparison.OrdinalIgnoreCase) && !language.StartsWith("F_", StringComparison.OrdinalIgnoreCase)))
                    reason = "it is written in " + (language.Length > 0 ? language : "another language") + " and would be rewritten as " + newLanguage +
                             " (its existing networks would be lost)";

                if (reason == null) continue;
                info["reason"] = reason;
                risky.Add(info);
            }
            return risky;
        }

        public static object WriteSource(TiaSession session, PlcRef plc, string source, string sourceName, string extension, bool keepSource, bool compile,
                                         bool allowLanguageChange = false, bool review = false, string folder = null, int? number = null, bool compileAll = false, bool allowWithoutBackup = false,
                                         string tool = "tia_write_source", string reviewSummary = null, string basedOn = null)
        {
            CheckFolderName(folder);
            extension = (extension ?? "scl").Trim().TrimStart('.').ToLowerInvariant();
            if (!SourceExtensions.Contains(extension))
                throw new UserError("source_type must be one of: " + string.Join(", ", SourceExtensions) + ".");
            if (string.IsNullOrWhiteSpace(source)) throw new UserError("The source is empty. Nothing was changed. Give the whole block, from FUNCTION_BLOCK to END_FUNCTION_BLOCK.");

            var units = DeclaredUnits(source);
            if (units.Count == 0)
                throw new UserError("The source declares no block. It must contain FUNCTION_BLOCK, FUNCTION, ORGANIZATION_BLOCK, DATA_BLOCK or TYPE.");
            foreach (var unit in units) Safety.RefuseExisting(plc, unit["name"] as string);
            Phases.Mark("safety");

            // Safeguard: never silently convert an existing LAD/FBD/GRAPH/STL block (e.g. Main/OB1) to SCL.
            var risky = FindRiskyReplacements(plc, units, extension);
            Phases.Mark("language check");
            if (risky.Count > 0)
            {
                // Know-how protected blocks cannot be regenerated at all.
                var protectedBlocks = risky.Where(r => ((string)r["reason"]).Contains("know-how")).ToList();
                if (protectedBlocks.Count > 0 || !allowLanguageChange)
                {
                    throw new UserError(
                        "Nothing was changed. The source would replace existing block(s) in a way that loses work: " +
                        string.Join("; ", risky.Select(r => "'" + r["name"] + "' (" + r["reason"] + ")")) + ". " +
                        (protectedBlocks.Count > 0
                            ? "Know-how protected blocks cannot be replaced."
                            : "Prefer writing the new code under a NEW block name (and calling it from the existing block). " +
                              "Only if the user explicitly confirms that the existing block may be replaced, call tia_write_source again with allow_language_change=true."),
                        new Dictionary<string, object> { ["blocks"] = risky });
                }
            }

            if (number.HasValue && !CheckNumberForSource(plc, units, number.Value)) number = null;   // the block has it already

            if (review)
            {
                // review mode: the checks above ran; the change waits in the app
                var names = units.Select(u => (string)u["name"]).Distinct().ToList();
                var texts = new List<(string name, string xml)>();
                foreach (var n in names)
                {
                    if (!(FindBlockOrType(plc, n) is Found replaced)) continue;
                    if (BackupFailure(session, plc, replaced, out var xmlNow) is string noBackup && !allowWithoutBackup) throw NoBackup(n, noBackup, "tia_write_source");
                    texts.Add((n, xmlNow));
                }
                var languagesLost = OtherLanguagesLost(session, texts, staged: true);
                var staged = Staging.Stage(session, plc, tool, Staging.Kinds.Source, source, i =>
                {
                    i.AllowWithoutBackup = allowWithoutBackup;
                    i.Targets = names;
                    i.SourceType = extension;
                    i.AllowLanguageChange = allowLanguageChange;
                    i.Number = number;
                    i.Compile = compile;
                    i.CompileAll = compileAll;
                    i.Folder = string.IsNullOrWhiteSpace(folder) ? null : FolderPath.Normal(folder);
                    i.BasedOn = basedOn;
                    i.Summary = (reviewSummary ?? string.Join(", ", names.Select(n => n + (FindBlockOrType(plc, n) != null ? " (replaces the existing one)" : " (new)")))) +
                                (languagesLost == null ? "" : " · " + languagesLost);
                });
                Phases.Mark("staged");
                var stagedAnswer = Staging.Staged(staged);
                if (languagesLost != null) stagedAnswer["other_languages_lost"] = languagesLost;
                return stagedAnswer;
            }

            sourceName = string.IsNullOrWhiteSpace(sourceName) ? "mcp_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") : SafeFileName(sourceName);

            var result = new Dictionary<string, object>
            {
                ["plc"] = plc.Label,
                ["declared"] = units,
            };
            if (risky.Count > 0) result["replaced_with_language_change"] = risky;

            // Back up every existing block/type the source will replace. Required for language changes (the original
            // networks are otherwise lost for good); best-effort for normal SCL updates, so that e.g. an inconsistent
            // block that cannot be exported can still be fixed.
            var riskyNames = new HashSet<string>(risky.Select(r => (string)r["name"]), StringComparer.Ordinal);
            var backups = new List<Dictionary<string, object>>();
            var backupWarnings = new List<string>();
            var textsBefore = new List<(string name, string xml)>();
            var existedBefore = new HashSet<string>(StringComparer.Ordinal);
            var stampsBefore = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var unitName in units.Select(u => (string)u["name"]).Distinct())
            {
                var existing = FindBlockOrType(plc, unitName);
                if (existing == null) continue;
                existedBefore.Add(unitName);
                stampsBefore[unitName] = StampOf(existing);
                var mandatory = riskyNames.Contains(unitName);
                var entry = Backup(session, plc, existing, mandatory ? "before language change by " + tool : "before replacement by " + tool, out var failure);
                if (entry != null)
                {
                    backups.Add(entry.Describe());
                    if (!entry.IsSource) textsBefore.Add((unitName, File.ReadAllText(entry.XmlPath)));
                }
                else if (mandatory)
                    throw new UserError("Nothing was changed: '" + unitName + "' could not be backed up before replacing it (" + failure + ").");
                else if (!allowWithoutBackup) throw NoBackup(unitName, failure, "tia_write_source");
                else backupWarnings.Add("'" + unitName + "' was not backed up, as the user allowed: " + failure);
            }
            if (backups.Count > 0) result["backups"] = backups;
            if (backupWarnings.Count > 0) result["backup_warnings"] = backupWarnings;

            // from here on TIA Portal is changed: a bridge stopped half way leaves this line, so the change log names the call although
            // it never finished (reviewer, 2026-12-07); it is closed below, as changed or as not done
            var writing = units.Select(u => (string)u["name"]).Distinct().ToList();
            string BackupIdOf(string n) => backups.FirstOrDefault(x => Equals(x["block"], n))?["id"] as string;
            string KindOf(string n) => existedBefore.Contains(n) ? ChangeLog.Kinds.Changed : ChangeLog.Kinds.Created;
            foreach (var n in writing) ChangeLog.Record(session, plc, n, KindOf(n), null, BackupIdOf(n), tool, ChangeLog.Started);

            // the folder the new objects are generated into: the block folder when the source makes a new block, else the
            // data type folder; new data types next to new blocks are still moved afterwards (one folder per generation)
            object into = null;
            var createdFolders = new List<object>();
            if (!string.IsNullOrWhiteSpace(folder))
            {
                var newKinds = units.Where(u => !existedBefore.Contains((string)u["name"])).Select(u => (string)u["kind"]).ToList();
                var path = FolderPath.Normal(folder);
                try
                {
                    if (newKinds.Any(k => k != "TYPE")) into = ResolveGroup(BlockRoot(plc), path, create: true, createdFolders);
                    else if (newKinds.Count > 0) into = ResolveGroup(TypeRoot(plc), path, create: true, createdFolders);
                    if (into != null) result["folder_created_or_found"] = path;
                }
                catch (Exception e) when (!(e is UserError)) { into = null; Log.Warn("Folder '" + path + "' not ready before generating, the blocks are moved afterwards: " + e.Message); }
            }
            Phases.Mark("folder");

            try
            {
            using (var tmp = new TempDir())
            {
                var path = Path.Combine(tmp.Path, sourceName + "." + extension);
                SharedFile.WriteNew(path, source, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

                var sources = Late.Get(Late.Get(plc.Software, "ExternalSourceGroup"), "ExternalSources");
                var old = Late.TryFind(sources, sourceName);
                if (old != null) Late.Call(old, "Delete");

                var external = Late.Call(sources, "CreateFromFile", sourceName, path);
                string error = null;
                try
                {
                    if (into != null)
                    {
                        // V20 and V21 generate new blocks straight into a block folder (new data types into a type folder): no
                        // export, delete and import of each new block to move it there afterwards, which on the F-CPU copy was
                        // most of a 26 s write (tools/GenProbe, 2026-12-07); objects that exist already stay where they are
                        try { Late.Call(external, "GenerateBlocksFromSource", into, "None"); }
                        catch (LateBindingException) { into = null; Late.Call(external, "GenerateBlocksFromSource"); }   // an Openness without that overload
                    }
                    else Late.Call(external, "GenerateBlocksFromSource");
                    Phases.Mark("generate from source");
                }
                catch (LateBindingException) { throw; }
                catch (Exception e)
                {
                    error = Offline.PlainWords.Said(e);
                }
                finally
                {
                    if (!keepSource)
                    {
                        try { Late.Call(external, "Delete"); }
                        catch (Exception e) { Log.Warn("Could not delete external source " + sourceName + ": " + e.Message); }
                    }
                }

                if (keepSource) result["external_source"] = sourceName;

                if (error != null)
                {
                    foreach (var n in writing)
                        RecordAfterFailure(session, plc, n, KindOf(n), existedBefore.Contains(n), stampsBefore.TryGetValue(n, out var s) ? s : null, null, BackupIdOf(n), tool);
                    result["generated"] = false;
                    result["error"] = error;
                    var keywords = KeywordMemberHint(source, error);
                    throw new UserError("TIA Portal could not generate blocks from the source. " + (keywords != null ? keywords + " " : "") +
                                        "Fix the source and call tia_write_source again." +
                                        (keepSource ? "" : " (Set keep_source=true to inspect it under 'External source files' in TIA Portal.)"), result);
                }
            }
            }
            catch when (createdFolders.Count > 0)
            {
                // nothing was generated: a folder made for it is not left behind, and the answer does not name it
                RemoveCreatedIfEmpty(createdFolders);
                result.Remove("folder_created_or_found");
                throw;
            }

            result["generated"] = true;
            var unitNames = units.Select(u => (string)u["name"]).Distinct().ToList();
            // generated: logged now, so a later step that fails (moving, numbering, compiling) does not leave the change unlogged
            foreach (var n in unitNames)
            {
                var f = FindBlockOrType(plc, n);
                if (f != null) ChangeLog.Record(session, plc, n, KindOf(n), Describe(f)["kind"] as string, BackupIdOf(n), tool);
                else ChangeLog.Record(session, plc, n, KindOf(n), null, BackupIdOf(n), tool, ChangeLog.NotDone);
            }
            // TIA Portal gave no error, yet a block is not there: none at all is a failure, not a success (reviewer, 2026-12-14)
            var missing = unitNames.Where(n => FindBlockOrType(plc, n) == null).ToList();
            if (missing.Count > 0)
            {
                // a name written in another case than the block has is no missing block
                var there = new HashSet<string>(AllBlocks(plc).Select(b => Late.Str(b.item, "Name"))
                    .Concat(Walk(TypeRoot(plc), "Types", "").Select(t => Late.Str(t.item, "Name"))), StringComparer.OrdinalIgnoreCase);
                missing.RemoveAll(there.Contains);
            }
            if (missing.Count > 0)
            {
                var names = string.Join(", ", missing.Select(n => "'" + n + "'"));
                if (missing.Count == unitNames.Count)
                {
                    RemoveCreatedIfEmpty(createdFolders);
                    result.Remove("folder_created_or_found");
                    result["generated"] = false;
                    throw new UserError("TIA Portal reported no error, but generated nothing from the source: " + names + (missing.Count == 1 ? " does" : " do") +
                                        " not exist. Check the source and call tia_write_source again.", result);
                }
                result["not_generated"] = missing;
                result["message"] = "TIA Portal reported no error, but did not generate " + names + ". Check that part of the source and write it again.";
            }

            // New blocks land in the root with the next free number: create the folder first, then move them there / give them
            // the number asked for. A replaced block that is in another folder than the one asked for is moved as well.
            var newNames = unitNames.Where(n => !existedBefore.Contains(n)).ToList();
            var target = string.IsNullOrWhiteSpace(folder) ? null : FolderPath.Normal(folder);
            var toMove = new List<(Found found, string to, bool back)>();
            var generatedInto = new List<string>();   // new blocks TIA Portal generated straight into the folder asked for
            foreach (var f in unitNames.Select(n => FindBlockOrType(plc, n)).Where(f => f != null))
            {
                var n = Late.Str(f.Item, "Name");
                // a block restored into the root because it did not compile goes back to its folder once it is written again
                var remembered = target == null && string.IsNullOrEmpty(f.Folder) && existedBefore.Contains(n) ? Backups.RememberedFolder(session, plc, n) : null;
                var to = target ?? remembered;
                if (newNames.Contains(n) && (target != null || number.HasValue))
                {
                    if (number.HasValue || !string.Equals((f.Folder ?? "").Trim('/'), target, StringComparison.OrdinalIgnoreCase)) toMove.Add((f, target, false));
                    else generatedInto.Add(n);
                }
                else if (to != null && !string.Equals((f.Folder ?? "").Trim('/'), to, StringComparison.OrdinalIgnoreCase)) toMove.Add((f, to, remembered != null));
            }
            var moved = new List<string>();
            var movedTo = new List<string>();   // where each moved block went (null: stayed in its folder, only renumbered)
            var warnings = new List<string>();
            // seen on V20: an FC using a DB from the same source could not be moved (not compiled yet, so no export) and
            // stayed in the root, although the compile right after had no errors; such moves are tried again after it
            var retry = new List<(Found found, string to, bool back, string warning)>();
            void MoveResult()
            {
                var folders = movedTo.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (moved.Count > 0) result["moved_to"] = new Dictionary<string, object> { ["blocks"] = moved, ["folder"] = folders.Count == 1 ? folders[0] : folders.Count == 0 ? null : (object)folders, ["number"] = number };
                else result.Remove("moved_to");
                if (warnings.Count > 0) result["move_warning"] = warnings.Count == 1 ? (object)warnings[0] : warnings;
                else result.Remove("move_warning");
            }
            foreach (var n in generatedInto) { moved.Add(n); movedTo.Add(target); }   // where they are is what the answer says
            if (generatedInto.Count > 0) MoveResult();
            if (toMove.Count > 0)
            {
                foreach (var g in toMove.Where(m => m.to != null).GroupBy(m => (m.to, m.found.IsType)))
                {
                    try { ResolveGroup(g.Key.IsType ? TypeRoot(plc) : BlockRoot(plc), g.Key.to, create: true); result["folder_created_or_found"] = g.Key.to; }
                    catch (Exception e) when (!(e is LateBindingException)) { warnings.Add("The folder '" + g.Key.to + "' could not be created: " + Offline.PlainWords.Said(e)); }
                }
                foreach (var (f, to, back) in toMove)
                {
                    var n = Late.Str(f.Item, "Name");
                    var isNew = newNames.Contains(n);
                    try
                    {
                        var from = f.Folder;
                        Relocate(session, plc, f, to, isNew ? number : null);
                        moved.Add(n);
                        movedTo.Add(to ?? (string.IsNullOrEmpty(from) ? null : from));
                        if (back) result["moved_back"] = n + " was moved back into its original folder '" + to + "'";
                        Backups.ForgetFolder(session, plc, n);
                    }
                    catch (Exception e) when (!(e is LateBindingException))
                    {
                        var inconsistent = Late.TryGet(f.Item, "IsConsistent") is bool c && !c;
                        var warning = n + " stayed in " + (string.IsNullOrEmpty(f.Folder) ? "the root of Program blocks" : "'" + f.Folder + "'") + ": " + Offline.PlainWords.Said(e) +
                                      (inconsistent
                                          ? " (TIA Portal can only move a block that compiles. Fix the errors and write the block again" + (back ? "" : " with the same 'folder'") + ": then it is moved.)"
                                          : "");
                        warnings.Add(warning);
                        if (inconsistent && to != null) retry.Add((f, to, back, warning));
                    }
                }
                MoveResult();
            }

            // before the compile: the second import makes the block inconsistent again
            var languages = new LanguagesBack(session, plc, textsBefore);
            languages.PutBack();

            // compile first, then describe: otherwise a block that compiled fine is still reported as inconsistent
            if (compile)
            {
                result["compile"] = compileAll ? Compile(plc, null, includeInfo: false) : CompileBlocks(plc, unitNames.Where(n => FindBlockOrType(plc, n) != null).ToList());
                Phases.Mark("compile");   // F-CPU copy, 2026-12-07: 17.7 s for two new blocks, logged as "rest" before
                foreach (var (f, to, back, warning) in retry)
                {
                    var n = Late.Str(f.Item, "Name");
                    if (!(Late.TryGet(f.Item, "IsConsistent") is bool ok && ok)) continue;    // still has errors: the warning stays
                    try
                    {
                        Relocate(session, plc, f, to, newNames.Contains(n) ? number : null);
                        moved.Add(n);
                        movedTo.Add(to);
                        warnings.Remove(warning);
                        if (back) result["moved_back"] = n + " was moved back into its original folder '" + to + "'";
                        Backups.ForgetFolder(session, plc, n);
                    }
                    catch (Exception e) when (!(e is LateBindingException)) { Log.Warn("Moving " + n + " after the compile failed: " + e.Message); }
                }
                if (retry.Count > 0) MoveResult();
                // a block that could not be read before what it uses was compiled
                if (languages.Waiting && languages.PutBack() is List<string> late && late.Count > 0)
                    result["compile"] = compileAll ? Compile(plc, null, includeInfo: false) : CompileBlocks(plc, late);
            }
            languages.Say(result);

            var generated = unitNames.Select(n => FindBlockOrType(plc, n)).Where(f => f != null).Select(f => Describe(f)).ToList();
            result["blocks"] = generated;
            // seen on V20: a new UDT stayed "consistent: false" although the DB and FB using it compiled without errors, when only
            // the blocks were compiled. Now the types are compiled too; one that still is not (no compiler for it) is marked
            // consistent by the next compile of the whole PLC.
            var typesPending = generated.Where(b => Equals(b["kind"], "UDT") && Equals(b.TryGetValue("consistent", out var c) ? c : null, false))
                                        .Select(b => (string)b["name"]).ToList();
            // seen on V20: removing a member from a UDT silently dropped the start value a global DB had set for it
            var changedTypes = units.Where(u => Equals(u["kind"], "TYPE") && existedBefore.Contains((string)u["name"])).Select(u => (string)u["name"]).ToList();
            if (changedTypes.Count > 0)
                result["type_change_note"] = string.Join(", ", changedTypes) + " changed. The blocks that use " + (changedTypes.Count == 1 ? "it" : "them") +
                    " take the new structure at the next compile (errors there are in 'compile'). Start values that DBs set for members " +
                    "that no longer exist (or whose type changed incompatibly) are dropped without a message: read the DBs that use " +
                    (changedTypes.Count == 1 ? "it" : "them") + " with tia_read_block to see which start values are left.";
            if (typesPending.Count > 0 && compile && !compileAll && result["compile"] is Dictionary<string, object> cr && Equals(cr["errors"], 0))
                result["types_note"] = string.Join(", ", typesPending) + (typesPending.Count == 1 ? " is" : " are") + " marked consistent only by a " +
                                       "compile of the whole PLC (tia_compile without 'block'); nothing is wrong with " + (typesPending.Count == 1 ? "it." : "them.");
            return result;
        }

        /// <summary>
        /// Compiles just these blocks (fast, and does not touch the rest of the program or the safety program) and sums the results.
        /// Callers of changed blocks are checked by a compile of the whole PLC (tia_compile without a block).
        /// </summary>
        public static Dictionary<string, object> CompileBlocks(PlcRef plc, List<string> names)
        {
            // data types too, first (seen on V20, 2026-12-09: a new UDT compiled on its own in 10 s on the F-CPU copy and was then
            // consistent; left out, it stayed "consistent: false" until a compile of the whole PLC, and a source with only a type
            // compiled the whole PLC: 137 s). One whose TIA Portal offers no compiler for it is checked with the blocks using it.
            names = names.Select(n => FindBlockOrType(plc, n))
                         .Where(f => f != null && Late.GetService(f.Item, OpennessNames.Compilable) != null)
                         .OrderBy(f => f.IsType ? 0 : 1)
                         .Select(f => Late.Str(f.Item, "Name"))
                         .ToList();
            if (names.Count == 0) return Compile(plc, null, includeInfo: false);
            if (names.Count == 1) return Compile(plc, names[0], includeInfo: false);
            var parts = names.Select(n => Compile(plc, n, includeInfo: false)).ToList();
            var states = parts.Select(p => p["state"] as string).ToList();
            // each block's compile repeats the PLC's general messages (seen on V20: "Inputs or outputs are used that do not
            // exist in the configured hardware" once per block): list and count every message once
            var all = parts.SelectMany(p => (IEnumerable<Dictionary<string, object>>)p["messages"]).ToList();
            object Field(Dictionary<string, object> m, string key) => m.TryGetValue(key, out var v) ? v : null;
            var groups = all.GroupBy(m => Field(m, "state") + "|" + Field(m, "location") + "|" + Field(m, "description")).ToList();
            int Repeats(string state) => groups.Where(g => Equals(Field(g.First(), "state"), state)).Sum(g => g.Count() - 1);
            int Sum(string key) => parts.Sum(p => p[key] is int i ? i : 0);
            return new Dictionary<string, object>
            {
                ["plc"] = plc.Label,
                ["scope"] = "blocks " + string.Join(", ", names),
                ["state"] = states.Contains("Error") ? "Error" : states.Contains("Warning") ? "Warning" : states.FirstOrDefault(),
                ["errors"] = Math.Max(0, Sum("errors") - Repeats("Error")),
                ["warnings"] = Math.Max(0, Sum("warnings") - Repeats("Warning")),
                ["messages"] = groups.Select(g => g.First()).Take(200).ToList(),
            };
        }

        /// <summary>Moves a new block into a folder and / or gives it a number: export, delete, import there (Openness cannot move blocks).</summary>
        static void Relocate(TiaSession session, PlcRef plc, Found found, string folder, int? number)
        {
            var original = ExportXml(found.Item, withDefaults: false);   // throws (and nothing is touched) when the block does not compile
            Phases.Mark("move: export");          // compiles a new block first: on the big F-CPU copy most of a source write (2026-12-07)
            var doc = System.Xml.Linq.XDocument.Parse(original, System.Xml.Linq.LoadOptions.PreserveWhitespace);
            if (number.HasValue)
            {
                var attributes = doc.Descendants().First(e => e.Name.LocalName == "AttributeList");
                var numberElement = attributes.Elements().FirstOrDefault(e => e.Name.LocalName == "Number");
                if (numberElement != null)
                {
                    var group = NumberGroup(found.Item);
                    if (AllBlocks(plc).Any(b => b.item != found.Item && NumberGroup(b.item) == group && Late.TryGet(b.item, "Number") is int n && n == number.Value))
                        throw new UserError(group + " " + number + " is already used. Choose another number.");
                    numberElement.Value = number.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var auto = attributes.Elements().FirstOrDefault(e => e.Name.LocalName == "AutoNumber");
                    if (auto != null) auto.Value = "false";
                }
            }
            var xml = doc.Declaration != null ? doc.Declaration + Environment.NewLine + doc.Root : doc.ToString(System.Xml.Linq.SaveOptions.None);
            var kind = found.IsType ? "type" : "block";
            var name = Late.Str(found.Item, "Name");
            var blockType = found.IsType ? "UDT" : found.Item.GetType().Name;
            Late.Call(found.Item, "Delete");
            Phases.Mark("move: delete");
            try
            {
                ImportXml(session, plc, kind, xml, string.IsNullOrWhiteSpace(folder) ? found.Folder : folder, backup: false, logChange: false);
            }
            catch (Exception e) when (!(e is LateBindingException))
            {
                // never lose the block: put it back where it was
                try { ImportXml(session, plc, kind, original, found.Folder, backup: false, logChange: false); }
                catch (Exception back) when (!(back is LateBindingException))
                {
                    string id = null;
                    try { id = Backups.CreateFromXml(session, plc, name, kind, blockType, found.Folder, original, "moving it failed and it could not be put back").Id; } catch { }
                    throw new UserError("'" + name + "' could not be moved (" + Offline.PlainWords.Said(e) + ") nor put back (" + Offline.PlainWords.Said(back) + "). " +
                                        (id != null ? "It is saved in backup " + id + ": restore it with tia_restore_backup." : "It could not be saved either."));
                }
                throw new UserError("could not be moved (" + Offline.PlainWords.Said(e) + "); it was put back where it was");
            }
        }

        /// <summary>When the block was last changed, to tell after a failed write whether it changed after all (null: not readable).</summary>
        internal static string StampOf(Found found) => StampOf(found?.Item);

        internal static string StampOf(object item)
        {
            var at = item == null ? null : Late.TryGet(item, "ModifiedDate");
            return at is DateTime d ? d.ToString("o", System.Globalization.CultureInfo.InvariantCulture) : at?.ToString();   // not to the second: two writes fit in one
        }

        /// <summary>For an exception filter: logs as <see cref="RecordAfterFailure"/> and lets the exception go on.</summary>
        static bool RecordAfterFailureFalse(TiaSession session, PlcRef plc, string name, string kind, bool existed, string stampBefore,
                                            string blockType, string backupId, string tool)
        {
            RecordAfterFailure(session, plc, name, kind, existed, stampBefore, blockType, backupId, tool);
            return false;
        }

        /// <summary>
        /// After a write that failed: closes its "started" change-log line. Changed after all (a new block that exists now, a
        /// deleted one that is gone, another or an unreadable change time) is logged as the change; else as not done, so the app
        /// does not mark a block Claude only tried to change (reviewer, 2026-12-07: killed during a direct write).
        /// </summary>
        internal static void RecordAfterFailure(TiaSession session, PlcRef plc, string name, string kind, bool existed, string stampBefore,
                                                string blockType, string backupId, string tool)
        {
            bool changed;
            try
            {
                var now = FindBlockOrType(plc, name);
                var stampNow = StampOf(now);
                changed = !existed ? now != null : now == null || stampNow == null || stampNow != stampBefore;
            }
            catch { changed = true; }
            ChangeLog.Record(session, plc, name, kind, blockType, backupId, tool, changed ? null : ChangeLog.NotDone);
        }

        /// <summary>
        /// Backs up a block / type: as XML, or, when TIA Portal cannot export it (e.g. it does not compile), as generated source.
        /// Returns null (and the reason) when neither works.
        /// </summary>
        /// <summary>
        /// Whether a backup of this block could be made now, without writing one: null when it could, else why not (the same three ways
        /// as <see cref="Backup"/>). Review mode asks this when staging, so a replace that would have no backup is refused before the
        /// user sees it waiting (reviewer, 2026-12-07).
        /// </summary>
        internal static string BackupFailure(TiaSession session, PlcRef plc, Found found) => BackupFailure(session, plc, found, out _);

        /// <param name="xml">The export it made to find out, or null.</param>
        static string BackupFailure(TiaSession session, PlcRef plc, Found found, out string xml)
        {
            xml = null;
            string xmlError, sourceError;
            try { xml = ExportXml(found.Item, false); if (!string.IsNullOrWhiteSpace(xml)) return null; xmlError = "TIA Portal exported nothing"; }
            catch (Exception e) when (DiskRoom.IsFull(e)) { throw NoRoom(Late.Str(found.Item, "Name"), e); }
            catch (Exception e) when (!(e is LateBindingException)) { xmlError = Offline.PlainWords.Said(e); }
            var extension = SourceExtension(found);
            if (extension == null) sourceError = (Late.Str(found.Item, "ProgrammingLanguage") ?? "these") + " blocks have no text source";
            else
            {
                try { if (!string.IsNullOrWhiteSpace(GenerateSource(plc, found.Item, extension))) return null; sourceError = "TIA Portal generated an empty source"; }
                catch (Exception e) when (DiskRoom.IsFull(e)) { throw NoRoom(Late.Str(found.Item, "Name"), e); }
                catch (Exception e) when (!(e is LateBindingException)) { sourceError = Offline.PlainWords.Said(e); }
            }
            if (Backups.LastImported(session, plc, found.Item) != null) return null;
            return "Export: " + xmlError + "; source: " + sourceError +
                   ". The bridge has no copy of it either (it was not imported by the bridge, or was changed since), so no copy of its current version can be kept";
        }

        /// <summary>The languages with at least one comment or title in this SimaticML.</summary>
        static List<string> FilledLanguages(string xml)
        {
            if (string.IsNullOrWhiteSpace(xml)) return new List<string>();
            try
            {
                return System.Xml.Linq.XDocument.Parse(xml).Descendants()
                    .Where(e => Viewer.SimaticMl.CultureOf(e) != null && !string.IsNullOrWhiteSpace(Viewer.SimaticMl.CultureText(e)))
                    .Select(Viewer.SimaticMl.CultureOf).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.Ordinal).ToList();
            }
            catch (System.Xml.XmlException) { return new List<string>(); }
        }

        /// <summary>The same for XML that replaces a block or data type (reviewer, 2026-12-24): the languages it has texts in now and the new XML has none in.</summary>
        static string LanguagesNotInXml(string name, string before, string xml)
        {
            var gone = FilledLanguages(before).Except(FilledLanguages(xml), StringComparer.OrdinalIgnoreCase).ToList();
            return gone.Count == 0 ? null : "What is imported has no comments or titles in " + string.Join(", ", gone) + ": the texts '" + name + "' has in " + (gone.Count == 1 ? "that language" : "those languages") + " are lost.";
        }

        /// <summary>
        /// Says which languages' comments and titles go when a source replaces these blocks, or null. Seen on V20 with three project
        /// languages (2026-12-24): a source has one language, the editing language, and TIA Portal drops the others without a word.
        /// </summary>
        static string OtherLanguagesLost(TiaSession session, IEnumerable<(string name, string xml)> before, bool staged = false)
        {
            string editing = null;
            try { editing = session.EditingCulture(); } catch { /* optional */ }
            var parts = new List<string>();
            foreach (var (name, xml) in before)
            {
                if (string.IsNullOrWhiteSpace(xml)) continue;
                var filled = FilledLanguages(xml);
                // without a known editing language, one language alone may be the one the source is written in
                var others = editing != null ? filled.Where(c => !string.Equals(c, editing, StringComparison.OrdinalIgnoreCase)).ToList() : filled.Count > 1 ? filled : new List<string>();
                if (others.Count > 0) parts.Add("'" + name + "' (" + string.Join(", ", others) + ")");
            }
            return parts.Count == 0 ? null
                : staged && editing != null ? "A source has comments and titles in one language only, " + editing + ". The texts in other languages are put back where the member or network and its " + editing +
                  " text stay the same, the others are lost: " + string.Join(", ", parts) + "."
                : "A source has comments and titles in one language only" + (editing == null ? "" : ", " + editing) + ": the texts in other languages are lost in " +
                  string.Join(", ", parts) + ".";
        }

        /// <summary>Puts a replaced block's texts in the other languages back in a second import, and says what came back and what did not (item 24).</summary>
        sealed class LanguagesBack
        {
            readonly TiaSession session;
            readonly PlcRef plc;
            readonly string editing;
            List<(string name, string xml)> waiting;
            readonly Dictionary<string, string> failed = new Dictionary<string, string>(StringComparer.Ordinal);
            readonly List<string> back = new List<string>(), left = new List<string>();

            public LanguagesBack(TiaSession session, PlcRef plc, List<(string name, string xml)> before)
            {
                this.session = session;
                this.plc = plc;
                try { editing = session.EditingCulture(); } catch { /* then nothing is put back: which text the source has is not known */ }
                waiting = before.Where(b => OtherLanguagesLost(session, new[] { b }) != null).ToList();
            }

            public bool Waiting => editing != null && waiting.Count > 0;

            /// <summary>The blocks that were imported again. A block that fails waits for another try; it stays as the source made it.</summary>
            public List<string> PutBack()
            {
                var done = new List<string>();
                if (!Waiting) return done;
                foreach (var (name, xml) in waiting.ToList())
                {
                    try
                    {
                        if (!(FindBlockOrType(plc, name) is Found found)) { failed[name] = "it is not there any more"; continue; }
                        var texts = OtherLanguages.PutBack(xml, ExportXml(found.Item, withDefaults: false), editing);
                        if (texts.Xml != null)
                        {
                            ImportXml(session, plc, found.IsType ? "type" : "block", texts.Xml, found.Folder, backup: false, logChange: false);
                            done.Add(name);
                            back.Add("'" + name + "' (" + texts.Back + " in " + string.Join(", ", texts.Languages) + ")");
                        }
                        if (texts.Left.Count > 0) left.Add("'" + name + "': " + FirstTen(texts.Left));
                        waiting.RemoveAll(w => w.name == name);
                        failed.Remove(name);
                    }
                    catch (Exception e) when (!(e is LateBindingException) && !(e is OutOfMemoryException))
                    {
                        Log.Warn("The texts in other languages of " + name + " were not put back: " + e.Message);
                        failed[name] = Offline.PlainWords.Said(e);
                    }
                }
                Phases.Mark("other languages");
                return done;
            }

            public void Say(Dictionary<string, object> result)
            {
                if (back.Count > 0) result["other_languages_kept"] = "Comments and titles in other languages were put back: " + string.Join(", ", back) + ".";
                var lost = new List<string>();
                if (left.Count > 0) lost.Add("Not put back, because it is not certain that they still fit: " + string.Join("; ", left) + ".");
                foreach (var w in waiting)
                    lost.Add(OtherLanguagesLost(session, new[] { w }) + (failed.TryGetValue(w.name, out var why) ? " They could not be put back: " + why.TrimEnd('.') + ". The block is as the source made it." : ""));
                if (lost.Count > 0) result["other_languages_lost"] = string.Join(" ", lost) + " The backup still has them.";
            }
        }

        /// <summary>The tools that take allow_without_backup: a replace without a backup only when the user agreed (reviewer, 2026-12-07).</summary>
        static readonly string[] AllowWithoutBackupTools = { "tia_import_xml", "tia_write_source", "tia_restore_backup" };

        /// <summary>No backup because the disk is full: refused also when the user allowed to go without one, which was for a block TIA Portal cannot export.</summary>
        static UserError NoRoom(string name, Exception e) =>
            new UserError("Nothing was changed: '" + name + "' could not be backed up first: " + e.Message.TrimEnd('.') + ".") { NoRoom = true };

        /// <summary>Refuses replacing a block no backup can be made of, worded as tia_delete_block does.</summary>
        internal static UserError NoBackup(string name, string failure, string tool) =>
            new UserError("Nothing was changed: '" + name + "' could not be backed up first (" + failure + "). " +
                          (AllowWithoutBackupTools.Contains(tool)
                              ? "Only if the user explicitly agrees that it may be replaced WITHOUT a backup, call " + tool + " again with allow_without_backup=true."
                              : "Ask the user to make this change in TIA Portal, or check the connection with tia_status and try again."));

        /// <summary>A tag table by name with its folder, or (null, null).</summary>
        static (object item, string folder) FindTagTable(PlcRef plc, string name) =>
            name == null ? (null, null) : AllTagTables(plc).FirstOrDefault(t => string.Equals(Late.Str(t.item, "Name"), name, StringComparison.OrdinalIgnoreCase));

        /// <summary>A tag table's content for comparing it before and after a write: "" when there is none, null when it cannot be read.</summary>
        static string TagTableState(PlcRef plc, string name)
        {
            try
            {
                var table = FindTagTable(plc, name).item;
                return table == null ? "" : Regex.Replace(ExportXml(table, withDefaults: false), "<DocumentInfo>.*?</DocumentInfo>", "", RegexOptions.Singleline);
            }
            catch (Exception e) when (!(e is LateBindingException)) { return null; }
        }

        /// <summary>
        /// Backs up the tag table an import or a restore replaces; null when there is none. Found on 2026-12-14: both replaced a
        /// table without one, as only blocks and data types were looked for.
        /// </summary>
        static Backups.Entry BackupTagTable(TiaSession session, PlcRef plc, string name, string reason, out string failure)
        {
            failure = null;
            var (table, folder) = FindTagTable(plc, name);
            if (table == null) return null;
            try { return Backups.CreateFromXml(session, plc, Late.Str(table, "Name"), "tagtable", "TagTable", folder, ExportXml(table, withDefaults: false), reason); }
            catch (Exception e) when (DiskRoom.IsFull(e)) { throw NoRoom(name, e); }
            catch (Exception e) when (!(e is LateBindingException)) { failure = Offline.PlainWords.Said(e); return null; }
        }

        /// <summary>After a failed write of a tag table: looks whether it changed, and says and logs that. Always false (an exception filter).</summary>
        static bool RecordTagTableAfterFailure(TiaSession session, PlcRef plc, string name, string kind, string stateBefore, string backupId, string tool)
        {
            var now = TagTableState(plc, name);
            var changed = stateBefore == null || now == null ? (bool?)null : now != stateBefore;
            ChangeLog.Record(session, plc, name, kind, "TagTable", backupId, tool, changed == false ? ChangeLog.NotDone : null);
            if (changed == null) WhatChanged.Object(name, null);
            return false;
        }

        internal static Backups.Entry Backup(TiaSession session, PlcRef plc, Found found, string reason, out string failure)
        {
            failure = null;
            string xmlError, sourceError;
            try { return Backups.Create(session, plc, found, reason); }
            catch (Exception e) when (DiskRoom.IsFull(e)) { throw NoRoom(Late.Str(found.Item, "Name"), e); }
            catch (Exception e) when (!(e is LateBindingException)) { xmlError = Offline.PlainWords.Said(e); }
            var extension = SourceExtension(found);
            if (extension == null) sourceError = (Late.Str(found.Item, "ProgrammingLanguage") ?? "these") + " blocks have no text source";
            else
            {
                try
                {
                    var source = GenerateSource(plc, found.Item, extension);
                    if (string.IsNullOrWhiteSpace(source)) throw new InvalidOperationException("TIA Portal generated an empty source");
                    return Backups.CreateFromSource(session, plc, found, extension, source, reason);
                }
                catch (Exception e) when (DiskRoom.IsFull(e)) { throw NoRoom(Late.Str(found.Item, "Name"), e); }
                catch (Exception e) when (!(e is LateBindingException)) { sourceError = Offline.PlainWords.Said(e); }
            }
            var imported = Backups.LastImported(session, plc, found.Item);
            if (imported != null)
            {
                try { return Backups.CreateFromLastImported(session, plc, found, imported, reason); }
                catch (Exception e) when (DiskRoom.IsFull(e)) { throw NoRoom(Late.Str(found.Item, "Name"), e); }
                catch (Exception e) when (!(e is LateBindingException)) { sourceError += "; the version imported last: " + Offline.PlainWords.Said(e); }
            }
            failure = "Export: " + xmlError + "; source: " + sourceError +
                      ". The bridge has no copy of it either (it was not imported by the bridge, or was changed since), so no copy of its current version can be kept";
            return null;
        }

        /// <summary>
        /// Refuses to delete what is still used, or what could not be checked (backlog item 22), unless the user wants it anyway
        /// (allowInUse); else gives what the answer and the staged change's summary say about the uses. Brings the cross-reference index
        /// up to date first, or builds it. A user that waits to be deleted itself, or to be replaced by a version that no longer names it,
        /// does not count when the delete is staged; when it is applied, it must have gone first.
        /// </summary>
        /// <param name="applying">A staged delete is being applied: nobody can pass allow_in_use there.</param>
        static string RefuseInUse(TiaSession session, PlcRef plc, string what, string self, List<string> names, bool allowInUse, bool review, bool applying)
        {
            XrefIndex.KnownUses known;
            try { known = XrefIndex.Known(session, plc, names, self); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Warn("Known uses not read: " + e.Message); known = null; }
            var anyway = applying ? "Discard this change; if the user wants it deleted anyway, ask Claude to delete it although it is still used."
                                  : "Only if the user wants it deleted anyway, call again with allow_in_use=true.";
            if (known == null || !known.Refreshed)
            {
                var old = known == null || known.UsedBy.Count == 0 ? "" : " Known from " + At(known) + ": used by " + FirstTen(known.UsedBy) + ".";
                if (!allowInUse)
                    throw new UserError("Nothing was deleted: the bridge could not check whether " + what + " is still used: the list of who uses what could not be " +
                                        (known == null ? "made" : "brought up to date") + "." + old + " Look at tia_status and try again. " + anyway);
                return "uses not checked, deleted anyway as asked." + old;
            }
            var when = "cross-reference index, brought up to date " + At(known);
            var users = known.UsedBy;
            var going = users.Count == 0 ? new List<string>() : Staging.GoneAfter(plc, users, names);
            var left = review ? users.Where(u => !going.Contains(u, StringComparer.OrdinalIgnoreCase)).ToList() : users;
            if (left.Count > 0 && !allowInUse)
            {
                var onlyInstances = left.All(u => known.Instances.Contains(u, StringComparer.OrdinalIgnoreCase));
                var hint = !review && left.All(u => going.Contains(u, StringComparer.OrdinalIgnoreCase)) ? "The pending changes of " + FirstTen(left) + " take these uses away: apply them first. "
                         : onlyInstances ? (left.Count == 1 ? "That is its instance DB: delete the DB first, if nothing uses it. " : "These are its instance DBs: delete them first, if nothing uses them. ")
                         : "They would not compile any more. tia_find_references shows each place; change those first. ";
                throw new UserError("Nothing was deleted: " + what + " is still used by " + FirstTen(left) + " (" + when + "). " + hint + anyway,
                                    new Dictionary<string, object> { ["used_by"] = left.Take(100).ToList(), ["used_by_count"] = left.Count });
            }
            if (left.Count > 0) return "STILL USED, deleting it anyway was asked for; known uses: " + FirstTen(left) + " (" + when + "). They will not compile until it is back: tia_restore_backup brings it back";
            var waiting = users.Count > 0 ? "; " + FirstTen(users) + " used it, and a pending change takes that away" : "";
            return known.NotRead.Count == 0
                ? "no known uses (" + when + waiting + "; HMI and calls by number are not in it)"
                : "no use found, but could not look everywhere: " + string.Join("; ", XrefIndex.NotIndexed(known.NotRead)) + " (" + when + waiting + "; HMI and calls by number are not in it)";
        }

        static string At(XrefIndex.KnownUses known) => known.Built.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        internal static string FirstTen(List<string> names) => string.Join(", ", names.Take(10)) + (names.Count > 10 ? " and " + (names.Count - 10) + " more" : "");

        /// <summary>
        /// Deletes a block or type after a backup: an XML export, or, when TIA Portal cannot export it (a block that does not compile),
        /// its generated SCL/DB/UDT/STL source. Without any backup only when the user explicitly allowed it (allowWithoutBackup).
        /// </summary>
        public static object DeleteBlock(TiaSession session, PlcRef plc, string name, bool review = false, bool allowWithoutBackup = false, bool allowInUse = false, bool applying = false)
        {
            var found = RequireBlockOrType(plc, name);
            Safety.RefuseExisting(plc, name, "deletes");
            var info = Describe(found);
            var uses = RefuseInUse(session, plc, info["kind"] + " '" + info["name"] + "'", (string)info["name"], new List<string> { (string)info["name"] }, allowInUse, review, applying);
            if (review)
                return Staging.Staged(Staging.Stage(session, plc, "tia_delete_block", Staging.Kinds.Delete, "", i =>
                {
                    i.Targets = new List<string> { (string)info["name"] };
                    i.AllowWithoutBackup = allowWithoutBackup;
                    i.AllowInUse = allowInUse;
                    i.Summary = "delete " + info["kind"] + " " + info["name"] + (allowWithoutBackup ? " (without a backup if none can be made)" : "") + " · " + uses;
                }));
            var backup = Backup(session, plc, found, "before tia_delete_block", out var failure);
            if (backup == null && !allowWithoutBackup)
                throw new UserError("Nothing was deleted: '" + name + "' could not be backed up first (" + failure + "). " +
                                    "Only if the user explicitly agrees that it may be deleted WITHOUT a backup, call tia_delete_block again with allow_without_backup=true.",
                                    new Dictionary<string, object> { ["block"] = info });
            // a bridge stopped during the delete leaves this line (reviewer, 2026-12-07)
            var deleting = (string)info["name"];
            var deletingStamp = StampOf(found);
            ChangeLog.Record(session, plc, deleting, ChangeLog.Kinds.Deleted, info["kind"] as string, backup?.Id, "tia_delete_block", ChangeLog.Started);
            try { Late.Call(found.Item, "Delete"); }
            catch (Exception) when (RecordAfterFailureFalse(session, plc, deleting, ChangeLog.Kinds.Deleted, true, deletingStamp, info["kind"] as string, backup?.Id, "tia_delete_block"))
            {
                throw;   // not reached: the filter only logs
            }
            info["deleted"] = true;
            info["uses"] = uses;
            if (backup != null) info["backup"] = backup.Describe();
            else info["backup"] = "none: deleted without a backup, as allowed (" + failure + ")";
            ChangeLog.Record(session, plc, (string)info["name"], ChangeLog.Kinds.Deleted, info["kind"] as string, backup?.Id, "tia_delete_block");
            return info;
        }

        /// <summary>Deletes a tag table (not the default one), after an XML backup of it.</summary>
        public static object DeleteTagTable(TiaSession session, PlcRef plc, string table, bool review = false, bool allowInUse = false, bool applying = false)
        {
            if (string.IsNullOrWhiteSpace(table)) throw new UserError("'table' is required.");
            var target = Walk(TagRoot(plc), "TagTables", "").Select(x => x.item)
                             .FirstOrDefault(t => string.Equals(Late.Str(t, "Name"), table.Trim(), StringComparison.OrdinalIgnoreCase))
                         ?? throw new UserError("Tag table '" + table + "' was not found. tia_list_tags lists the tag tables.");
            var name = Late.Str(target, "Name");
            if (Late.TryGet(target, "IsDefault") is bool d && d) throw new UserError("The default tag table cannot be deleted: TIA Portal always keeps it. Nothing was deleted.");
            var count = Late.Items(Late.TryGet(target, "Tags")).Count;
            var constants = Late.Items(Late.TryGet(target, "UserConstants"));   // blocks use them as well (V21, 2026-12-29)
            var constantsText = constants.Count == 0 ? "" : constants.Count == 1 ? ", 1 constant" : ", " + constants.Count + " constants";
            RefuseSafetyTags(session, plc, Enumerable.Empty<(string, string, string)>(), name, "deletes");
            TagConstants.Guard(session, plc, TagConstants.Changes(plc, name, new List<TagConstants.Constant>(), replaces: true), TagConstants.TagChanges(plc, name, Enumerable.Empty<(string, string, string)>()), "deletes");
            var uses = RefuseInUse(session, plc, "tag table '" + name + "'", "tag table " + name,
                                   Late.Items(Late.TryGet(target, "Tags")).Concat(constants).Select(t => Late.Str(t, "Name")).ToList(), allowInUse, review, applying);
            if (review)
                return Staging.Staged(Staging.Stage(session, plc, "tia_delete_tag_table", Staging.Kinds.Delete, "", i =>
                {
                    i.Targets = new List<string> { name };
                    i.XmlKind = "tagtable";
                    i.AllowInUse = allowInUse;
                    i.Summary = "delete tag table " + name + " (" + count + (count == 1 ? " tag" : " tags") + constantsText + ") · " + uses;
                }));
            Backups.Entry backup;
            try { backup = Backups.CreateFromXml(session, plc, name, "tagtable", "TagTable", FindTagTable(plc, name).folder, ExportXml(target, withDefaults: false), "before tia_delete_tag_table"); }
            catch (Exception e) { throw new UserError("Nothing was deleted: tag table '" + name + "' could not be backed up first (" + Offline.PlainWords.Said(e) + ").") { NoRoom = DiskRoom.IsFull(e) }; }
            WhatChanged.Object(name, null);
            Late.Call(target, "Delete");
            ChangeLog.Record(session, plc, name, ChangeLog.Kinds.Deleted, "TagTable", backup.Id, "tia_delete_tag_table");
            return new Dictionary<string, object> { ["deleted"] = true, ["tag_table"] = name, ["tags"] = count, ["constants"] = constants.Count == 0 ? null : (object)constants.Count, ["backup"] = backup.Describe(), ["uses"] = uses };
        }

        /// <summary>Deletes an empty folder of program blocks. Blocks in it must be deleted first (each with its own backup).</summary>
        public static object DeleteFolder(TiaSession session, PlcRef plc, string folder, bool review = false)
        {
            if (string.IsNullOrWhiteSpace(folder)) throw new UserError("'folder' is required (e.g. 'Tests' or 'Machine/Tests').");
            var group = ResolveGroup(BlockRoot(plc), folder, create: false);
            var path = FolderPath.Normal(folder);
            if (path.Length == 0) throw new UserError("'folder' is required (e.g. 'Tests' or 'Machine/Tests').");
            Safety.RefuseFolder(plc, group, path);
            // read strictly: a folder whose contents do not answer is not an empty one (Safety.RefuseFolder has refused that already)
            var blocks = Late.Items(Late.Get(group, "Blocks")).Select(b => Late.Str(b, "Name")).ToList();
            var subfolders = Late.Items(Late.Get(group, "Groups")).Select(g => Late.Str(g, "Name")).ToList();
            // blocks and subfolders that already wait as pending deletes (review mode) are as good as gone
            var pending = Staging.Pending(plc)
                .Where(i => i.Kind == Staging.Kinds.Delete).ToList();
            bool PendingBlock(string b) => pending.Any(i => (i.XmlKind == null || i.XmlKind == "block") && i.Targets.Contains(b, StringComparer.OrdinalIgnoreCase));
            bool PendingFolder(string sub) => pending.Any(i => i.XmlKind == "folder" && i.Targets.Contains(FolderPath.Below(path, sub), StringComparer.OrdinalIgnoreCase));
            var waiting = blocks.Where(PendingBlock).Concat(subfolders.Where(PendingFolder).Select(s => FolderPath.Below(path, s))).ToList();
            var left = blocks.Where(b => !PendingBlock(b)).ToList();
            var leftFolders = subfolders.Where(s => !PendingFolder(s)).ToList();
            if (left.Count > 0 || leftFolders.Count > 0)
                throw new UserError("Folder '" + folder + "' is not empty. Delete its blocks with tia_delete_block (each one is backed up) and its subfolders first." +
                                    (waiting.Count > 0 ? " (" + string.Join(", ", waiting) + " already wait" + (waiting.Count == 1 ? "s" : "") + " to be deleted.)" : ""),
                    new Dictionary<string, object> { ["blocks"] = left, ["subfolders"] = leftFolders, ["waiting_to_be_deleted"] = waiting });
            if (waiting.Count > 0 && !review)
                throw new UserError("Folder '" + folder + "' still holds " + string.Join(", ", waiting) + ", which wait" + (waiting.Count == 1 ? "s" : "") +
                                    " to be deleted as pending changes. Apply those first (in the app, or tia_apply_pending_change), then delete the folder.",
                    new Dictionary<string, object> { ["waiting_to_be_deleted"] = waiting });
            if (review)
                return Staging.Staged(Staging.Stage(session, plc, "tia_delete_folder", Staging.Kinds.Delete, "", i =>
                {
                    i.Targets = new List<string> { path };
                    i.XmlKind = "folder";
                    i.Summary = waiting.Count > 0 ? "delete the folder " + path + " (after the pending deletes of " + string.Join(", ", waiting) + ")"
                                                  : "delete the empty folder " + path;
                }));
            WhatChanged.Object("folder " + path, null);
            Late.Call(group, "Delete");
            Log.Info("Deleted the empty folder " + folder);
            return new Dictionary<string, object> { ["deleted"] = true, ["folder"] = path };
        }

        // ------------------------------------------------------------- backups

        public static object ListBackups(TiaSession session, PlcRef plc, string block, bool allProjects)
        {
            var project = allProjects ? null : Backups.ProjectName(session);
            var plcLabel = allProjects ? null : plc?.Label;
            var projectPath = allProjects ? null : Backups.PathOf(session, plc);   // this file's backups, not another copy's with the same name
            var entries = Backups.List(project, plcLabel, block, projectPath);
            var rows = entries.Take(200).Select(e => e.Describe()).ToList();
            var answer = new Dictionary<string, object>
            {
                ["folder"] = Backups.Root,
                ["project"] = project,
                ["project_file"] = projectPath,
                ["plc"] = plcLabel,
                ["count"] = entries.Count,
                ["backups"] = rows,
            };
            // newest first, so the oldest are left out (V20: 48 backups were 28 KB; a few days of work pass 50 KB)
            FitAnswer(answer, rows);
            if (entries.Count > rows.Count)
                answer["left_out"] = "The " + (entries.Count - rows.Count) + " oldest of " + entries.Count + " backups are left out to keep the answer short" +
                                     (string.IsNullOrWhiteSpace(block) ? ": ask for one block's backups with block='<name>'." : ".");
            return answer;
        }

        /// <summary>
        /// The PLC to restore into: the one given, else the one the backup was taken in (seen with two PLCs: restore without
        /// 'plc' was refused although the backup knows its PLC), else the only one.
        /// </summary>
        public static PlcRef BackupPlc(TiaSession session, string id, string plc)
        {
            if (!string.IsNullOrWhiteSpace(plc)) return session.ResolvePlc(plc);
            var entry = Backups.Find(id);
            return session.Plcs.FirstOrDefault(p => string.Equals(p.Label, entry.Plc, StringComparison.OrdinalIgnoreCase)) ?? session.ResolvePlc(null);
        }

        public static object RestoreBackup(TiaSession session, PlcRef plc, string id, bool allowOtherProject, bool review = false, bool compile = true, bool allowWithoutBackup = false)
        {
            var entry = Backups.Find(id);
            var project = Backups.ProjectName(session);
            var projectPath = Backups.PathOf(session, plc);
            // by the project file: another copy with the same name is another project (reviewer, 2026-12-07)
            if (!allowOtherProject && !Staging.SameProject(entry.Project, entry.ProjectPath, project, projectPath))
                throw new UserError("Nothing was restored: backup '" + id + "' belongs to project '" + entry.Project + "'" + (string.IsNullOrEmpty(entry.ProjectPath) ? "" : " (" + entry.ProjectPath + ")") +
                                    ", but '" + project + "'" + (string.IsNullOrEmpty(projectPath) ? "" : " (" + projectPath + ")") + " is open. " +
                                    "Pass allow_other_project=true only if the user wants to import it into this project.");
            // seen with two PLCs: a backup of PLC_2 was staged for PLC_1 without a word, where it would replace another block
            if (!allowOtherProject && !string.IsNullOrEmpty(entry.Plc) && !string.Equals(entry.Plc, plc.Label, StringComparison.OrdinalIgnoreCase))
                throw new UserError("Nothing was restored: backup '" + id + "' was taken in PLC '" + entry.Plc + "', not in '" + plc.Label + "'. Leave 'plc' out to restore it " +
                                    "where it came from; pass allow_other_project=true only if the user wants it in '" + plc.Label + "'.");
            Safety.RefuseExisting(plc, entry.Block, "restores");
            string constantsChanged = null;
            if (entry.Kind != "tagtable") RefuseKnowHowProtected(FindBlockOrType(plc, entry.Block), "replaces");
            if (!entry.IsSource && entry.Kind != "tagtable") Safety.RefuseXml(plc, File.ReadAllText(entry.XmlPath), entry.Block);
            if (entry.Kind == "tagtable")
            {
                var restoredXml = File.ReadAllText(entry.XmlPath);
                RefuseSafetyTags(session, plc, TagsInXml(restoredXml), entry.Block, "restores", TagConstants.Values(TagConstants.InXml(restoredXml)));
                CheckTags(plc, entry.Block, TagsInXml(restoredXml), addresses: false);   // before it waits for review, too
                if (review) constantsChanged = TagConstants.Guard(session, plc, TagConstants.Changes(plc, entry.Block, TagConstants.InXml(restoredXml), replaces: true),
                                                                         TagConstants.TagChanges(plc, entry.Block, TagsInXml(restoredXml)), "changes");
            }
            if (review && !allowWithoutBackup && entry.Kind != "tagtable" && FindBlockOrType(plc, entry.Block) is Found replacedNow &&
                BackupFailure(session, plc, replacedNow) is string noBackupNow)
                throw NoBackup(entry.Block, noBackupNow, "tia_restore_backup");
            if (review)
                return Staging.Staged(Staging.Stage(session, plc, "tia_restore_backup", Staging.Kinds.Restore, File.ReadAllText(entry.XmlPath), i =>
                {
                    i.AllowWithoutBackup = allowWithoutBackup;
                    i.Targets = new List<string> { entry.Block };
                    i.Backup = entry.Id;
                    i.AllowOtherProject = allowOtherProject;
                    i.XmlKind = entry.Kind;
                    if (entry.IsSource) i.SourceType = entry.Format;
                    i.Summary = "restore " + entry.Block + " from the backup of " + entry.Created.ToString("yyyy-MM-dd HH:mm") + (constantsChanged == null ? "" : " · constants: " + constantsChanged);
                }));

            if (entry.IsSource)
            {
                // a source backup: written again like tia_write_source (which backs up the current block), into its folder
                var here = FindBlockOrType(plc, entry.Block);
                var written = WriteSource(session, plc, File.ReadAllText(entry.XmlPath), null, entry.Format, keepSource: false, compile: compile,
                                          folder: here != null ? here.Folder : entry.Folder, allowWithoutBackup: allowWithoutBackup);
                var restored = new Dictionary<string, object> { ["restored_from"] = entry.Describe(), ["written"] = written };
                var back = FindBlockOrType(plc, entry.Block);
                restored["restored_to"] = back == null ? null : string.IsNullOrEmpty(back.Folder) ? "root" : back.Folder;
                var wanted = here != null ? here.Folder : entry.Folder;
                if (back != null && !string.IsNullOrEmpty(wanted) && !string.Equals(back.Folder ?? "", wanted, StringComparison.OrdinalIgnoreCase))
                {
                    Backups.RememberFolder(session, plc, entry.Block, wanted);
                    restored["original_folder"] = wanted;
                    restored["folder_note"] = "Restored into the root of Program blocks, not '" + wanted + "': it was backed up as source because it did not compile, " +
                                              "and TIA Portal only moves blocks that compile. The bridge remembers the folder: once the block is written again " +
                                              "with tia_write_source and compiles, it is moved back into '" + wanted + "' (no 'folder' needed).";
                }
                return restored;
            }

            var result = new Dictionary<string, object> { ["restored_from"] = entry.Describe() };

            // Back up what is there now, so the restore can itself be undone.
            var current = FindBlockOrType(plc, entry.Block);
            if (current != null)
            {
                var before = Backup(session, plc, current, "before tia_restore_backup " + id, out var failure);
                if (before != null) result["backup_of_replaced_version"] = before.Describe();
                else if (!allowWithoutBackup) throw NoBackup(entry.Block, failure, "tia_restore_backup");
                else result["backup_warning"] = "The current '" + entry.Block + "' was not backed up, as the user allowed: " + failure;
            }
            var isTable = entry.Kind == "tagtable";
            if (isTable && FindTagTable(plc, entry.Block).item != null)
            {
                var before = BackupTagTable(session, plc, entry.Block, "before tia_restore_backup " + id, out var failure);
                if (before != null) result["backup_of_replaced_version"] = before.Describe();
                else if (!allowWithoutBackup) throw NoBackup(entry.Block, failure, "tia_restore_backup");
                else result["backup_warning"] = "The current '" + entry.Block + "' was not backed up, as the user allowed: " + failure;
            }
            var tableState = isTable ? TagTableState(plc, entry.Block) : null;

            // Import where the block is now (it may have been moved since the backup); otherwise into its original folder.
            var folder = current != null ? current.Folder : (isTable ? FindTagTable(plc, entry.Block).folder : null) ?? entry.Folder;
            var beforeIdNow = result.TryGetValue("backup_of_replaced_version", out var bb) ? (bb as Dictionary<string, object>)?["id"] as string : null;
            var restoringStamp = StampOf(current);
            ChangeLog.Record(session, plc, entry.Block, ChangeLog.Kinds.Restored, entry.BlockType, beforeIdNow, "tia_restore_backup", ChangeLog.Started);
            object imported;
            try { imported = ImportXml(session, plc, entry.Kind, File.ReadAllText(entry.XmlPath), folder, backup: false, logChange: false, restoring: true); }
            catch (Exception) when (isTable ? RecordTagTableAfterFailure(session, plc, entry.Block, ChangeLog.Kinds.Restored, tableState, beforeIdNow, "tia_restore_backup")
                : RecordAfterFailureFalse(session, plc, entry.Block, ChangeLog.Kinds.Restored, current != null, restoringStamp, entry.BlockType, beforeIdNow, "tia_restore_backup"))
            {
                throw;   // not reached: the filter only logs
            }
            result["imported"] = imported;
            var now = FindBlockOrType(plc, entry.Block);
            if (now != null && compile && !now.IsType && Late.GetService(now.Item, OpennessNames.Compilable) != null)
            {
                try { result["compile"] = Compile(plc, entry.Block, includeInfo: false); }
                catch (Exception e) when (!(e is LateBindingException)) { result["compile_warning"] = "Not compiled: " + Offline.PlainWords.Said(e); }
                now = FindBlockOrType(plc, entry.Block);
            }
            if (now != null) { result["block"] = Describe(now); result["restored_to"] = string.IsNullOrEmpty(now.Folder) ? "root" : now.Folder; }
            var beforeId = result.TryGetValue("backup_of_replaced_version", out var b) ? (b as Dictionary<string, object>)?["id"] as string : null;
            ChangeLog.Record(session, plc, entry.Block, ChangeLog.Kinds.Restored, entry.BlockType, beforeId, "tia_restore_backup");
            return result;
        }

        /// <summary>The dashboard's Restore: the backup into its own PLC, then the whole PLC compiled. A failure knows what it changed (<see cref="WhatChanged.Say"/>).</summary>
        public static Dictionary<string, object> RestoreAndCompile(TiaSession session, Backups.Entry backup)
        {
            using (WhatChanged.Watch())
            {
                try
                {
                    var plc = session.ResolvePlc(backup.Plc);
                    var result = (Dictionary<string, object>)RestoreBackup(session, plc, backup.Id, allowOtherProject: false);
                    result["compile"] = Compile(plc, null, includeInfo: false);
                    return result;
                }
                catch (Exception e) when (WhatChanged.Keep(e)) { throw; }   // not reached: the filter only keeps what was changed
            }
        }

        // ------------------------------------------------------------- compiling

        public static Dictionary<string, object> Compile(PlcRef plc, string blockName, bool includeInfo)
        {
            object target = plc.Software;
            var scope = "software";
            if (!string.IsNullOrWhiteSpace(blockName))
            {
                target = RequireBlockOrType(plc, blockName).Item;
                scope = "block " + blockName;
            }

            var compiler = Late.GetService(target, OpennessNames.Compilable);
            if (compiler == null && string.IsNullOrWhiteSpace(blockName))
            {
                compiler = Late.GetService(plc.DeviceItem, OpennessNames.Compilable);
                scope = "device";
            }
            if (compiler == null) throw new UserError("This TIA Portal version cannot compile " + scope + " through Openness. Ask the user to compile it in TIA Portal.");

            Log.Info("Compiling " + plc.Label + " (" + scope + ")...");
            var result = Late.Call(compiler, "Compile");

            var flat = new List<Dictionary<string, object>>();
            Flatten(Late.TryGet(result, "Messages"), flat, includeInfo, "");
            var messages = GroupMessages(flat);
            const int max = 100;

            var summary = new Dictionary<string, object>
            {
                ["plc"] = plc.Label,
                ["scope"] = scope,
                ["state"] = Late.Str(result, "State"),
                ["errors"] = Late.TryGet(result, "ErrorCount"),
                ["warnings"] = Late.TryGet(result, "WarningCount"),
                ["messages"] = messages.Take(max).ToList(),
            };
            if (messages.Count < flat.Count)
                summary["note"] = "Identical messages of one block are shown once: 'count' says how often, 'at' where (lines or networks).";
            if (messages.Count > max) summary["messages_truncated"] = messages.Count - max;
            return summary;
        }

        static readonly Regex LocationTail = new Regex(@"^(?<block>.+) > (?<at>[^>]{1,40})$");

        /// <summary>
        /// One undefined tag used on 286 lines gave 286 messages that differ only in the line number (seen on V20); the
        /// answer was 200 copies and the point was lost. Messages with the same state, block and description become one,
        /// with how often and where. Order: where each group first appeared.
        /// </summary>
        internal static List<Dictionary<string, object>> GroupMessages(List<Dictionary<string, object>> messages)
        {
            var groups = new List<(string block, List<string> at, List<Dictionary<string, object>> members)>();
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var m in messages)
            {
                var location = m.TryGetValue("location", out var l) ? l as string : null;
                var tail = location == null ? null : LocationTail.Match(location);
                var block = tail != null && tail.Success ? tail.Groups["block"].Value : location;
                var key = m["state"] + "\n" + block + "\n" + m["description"];
                if (!index.TryGetValue(key, out var i))
                {
                    index[key] = i = groups.Count;
                    groups.Add((block, new List<string>(), new List<Dictionary<string, object>>()));
                }
                if (tail != null && tail.Success) groups[i].at.Add(tail.Groups["at"].Value.Trim());
                groups[i].members.Add(m);
            }
            var result = new List<Dictionary<string, object>>();
            foreach (var g in groups)
            {
                if (g.members.Count < 3 || g.at.Count < g.members.Count) { result.AddRange(g.members); continue; }   // a few are clearer as they are
                result.Add(new Dictionary<string, object>
                {
                    ["state"] = g.members[0]["state"],
                    ["location"] = g.block,
                    ["description"] = g.members[0]["description"],
                    ["count"] = g.members.Count,
                    ["at"] = Ranges(g.at),
                });
            }
            return result;
        }

        /// <summary>"2, 3, 4, 5, 9, Network 3" → "2–5, 9, Network 3" (at most 20 parts).</summary>
        static string Ranges(List<string> at)
        {
            var parts = new List<string>();
            for (int i = 0; i < at.Count; i++)
            {
                if (int.TryParse(at[i], out var start))
                {
                    var end = start; var j = i;
                    while (j + 1 < at.Count && int.TryParse(at[j + 1], out var next) && next == end + 1) { end = next; j++; }
                    parts.Add(end > start ? start + "–" + end : start.ToString());
                    i = j;
                }
                else parts.Add(at[i]);
            }
            return parts.Count <= 20 ? string.Join(", ", parts) : string.Join(", ", parts.Take(20)) + ", … (" + (parts.Count - 20) + " more)";
        }

        static readonly Regex CompileSummaryLine = new Regex(@"\(\s*[^\d()]*\d+\s*;\s*[^\d()]*\d+\s*\)\s*$");

        static void Flatten(object messages, List<Dictionary<string, object>> output, bool includeInfo, string location)
        {
            foreach (var m in Late.Items(messages))
            {
                var state = Late.Str(m, "State") ?? "";
                var path = Late.Str(m, "Path");
                var description = Late.Str(m, "Description");
                var here = string.IsNullOrEmpty(path) ? location : (string.IsNullOrEmpty(location) ? path : location + " > " + path);
                var children = Late.Items(Late.TryGet(m, "Messages"));

                var isProblem = state == "Error" || state == "Warning";
                // skip TIA's own summary line, e.g. "Compiling finished (errors: 0; warnings: 1)" (any language)
                var summaryLine = string.IsNullOrEmpty(here) && description != null && CompileSummaryLine.IsMatch(description);
                if (children.Count == 0 && (isProblem || includeInfo) && !string.IsNullOrEmpty(description) && !summaryLine)
                {
                    output.Add(new Dictionary<string, object>
                    {
                        ["state"] = state,
                        ["location"] = string.IsNullOrEmpty(here) ? null : here,
                        ["description"] = description,
                    });
                }
                Flatten(children, output, includeInfo, here);
            }
        }

        // ------------------------------------------------------------- tags

        /// <summary>
        /// Refuses tag changes that touch the fail-safe I/O: an incoming tag on an F address, an existing tag of the same name
        /// that is on one now (moved or retyped), and (replacedTable) any F tag in a table that is replaced or deleted.
        /// </summary>
        static void RefuseSafetyTags(TiaSession session, PlcRef plc, IEnumerable<(string name, string address, string type)> incoming,
                                     string replacedTable, string what, List<KeyValuePair<string, string>> newConstants = null)
        {
            // the hardware walk takes seconds on big projects: only when an I/O address is involved
            var ranges = new Lazy<List<Safety.FRange>>(() => Safety.FIoRanges(session, plc));
            var sizes = new Lazy<TypeSizes>(() => TypeSizes.For(plc, newConstants));
            void Check(string name, string address, string type)
            {
                if (!Safety.IsIoAddress(address)) return;
                Safety.RefuseUncheckedIo(plc, ranges.Value, name, address);                                  // fails closed
                var range = Safety.Overlap(ranges.Value, address, type, t => sizes.Value.Bytes(t), out var sizeUnknown);
                if (range != null)
                    throw new UserError(sizeUnknown ? Safety.UnknownSizeRefusal(name, address, type, range, what) : Safety.TagRefusal(name, address, range, what));
            }
            var list = incoming.ToList();
            foreach (var (name, address, type) in list) Check(name, address, type);
            var names = new HashSet<string>(list.Select(t => t.name).Where(n => !string.IsNullOrEmpty(n)), StringComparer.OrdinalIgnoreCase);
            foreach (var (tableName, _, tag, name) in AllTags(plc))
            {
                var whole = replacedTable != null && string.Equals(tableName, replacedTable, StringComparison.OrdinalIgnoreCase);
                if (!whole && !names.Contains(name ?? "")) continue;
                Check(name, Late.Str(tag, "LogicalAddress"), Late.Str(tag, "DataTypeName"));
            }
            // a constant with a new value changes the size of the tags whose type names it (Array[0.."MAX_X"], or a data type with one)
            if (newConstants == null || newConstants.Count == 0) return;
            var sizesNow = new Lazy<TypeSizes>(() => TypeSizes.For(plc));
            foreach (var (_, _, tag, name) in AllTags(plc))
            {
                var type = Late.Str(tag, "DataTypeName") ?? "";
                var address = Late.Str(tag, "LogicalAddress");
                if (type.IndexOf('"') >= 0 && Safety.IsIoAddress(address) && sizes.Value.Bytes(type) != sizesNow.Value.Bytes(type)) Check(name, address, type);
            }
        }

        /// <summary>The tags a tag table's SimaticML declares (name, address, data type).</summary>
        static IEnumerable<(string name, string address, string type)> TagsInXml(string xml)
        {
            System.Xml.Linq.XDocument doc;
            try { doc = System.Xml.Linq.XDocument.Parse(xml); } catch (System.Xml.XmlException) { yield break; }
            foreach (var tag in doc.Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcTag"))
            {
                string Value(string n) => tag.Descendants().FirstOrDefault(e => e.Name.LocalName == n)?.Value;
                yield return (Value("Name"), Value("LogicalAddress"), Value("DataTypeName"));
            }
        }

        /// <summary>The table's name as TIA Portal reads it. Read as text it was "Pumps &amp;amp; Valves", no table of the project, and the guards found nothing replaced (reviewer, 2026-12-29).</summary>
        static string TableNameInXml(string xml)
        {
            try
            {
                return System.Xml.Linq.XDocument.Parse(xml ?? "").Descendants().FirstOrDefault(e => e.Name.LocalName == "SW.Tags.PlcTagTable")?
                    .Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList")?.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value.Trim() is string name && name.Length > 0 ? name : null;
            }
            catch (System.Xml.XmlException) { return null; }
        }

        /// <summary>Above this many tags in all tables, tia_list_tags without 'table' lists the tables and their counts only (V20: 947 tags, 192 KB).</summary>
        public const int MaxListedTags = 300;

        public static object ListTags(PlcRef plc, string table, bool includeTags, TiaSession session = null, bool whole = false, int? from = null, bool languages = false)
        {
            // the hardware walk takes seconds on big projects (about 20 s on V20 with ~30 stations): only for I/O addresses, and the list waits for a part of it only
            string pending = null;
            var walk = new System.Diagnostics.Stopwatch();
            var ranges = new Lazy<List<Safety.FRange>>(() =>
            {
                walk.Start();
                try { return Safety.FIoRangesForList(session, plc, out pending); }
                finally { walk.Stop(); }
            });
            var tagSizes = new Lazy<TypeSizes>(() => TypeSizes.For(plc));
            var tables = new List<Dictionary<string, object>>();
            var found = Walk(TagRoot(plc), "TagTables", "")
                .Where(x => string.IsNullOrEmpty(table) || string.Equals(Late.Str(x.item, "Name"), table, StringComparison.OrdinalIgnoreCase))
                .Select(x => (t: x.item, x.folder, tags: Late.Items(Late.TryGet(x.item, "Tags")))).ToList();
            string culture = null;
            try { culture = session?.EditingCulture(); } catch { /* optional */ }
            object Comment(object of) => languages ? (object)CommentsByLanguage(Late.TryGet(of, "Comment")) : ReadComment(Late.TryGet(of, "Comment"), culture);
            string tagsLeftOut = null;
            var allTags = found.Sum(x => x.tags.Count);
            // constants fill an answer as tags do: many tables with a few hundred each had no limit together (reviewer, 2026-12-29)
            var allConstants = includeTags && !whole && string.IsNullOrEmpty(table) ? found.Sum(x => Late.Items(Late.TryGet(x.t, "UserConstants")).Count) : 0;
            if (from > 1 && string.IsNullOrEmpty(table)) throw new UserError("'from' goes on inside one tag table: name it with 'table'.");
            var skip = Math.Max(1, from ?? 1) - 1;
            if (includeTags && !whole && string.IsNullOrEmpty(table) && allTags + allConstants > MaxListedTags)
            {
                includeTags = false;
                tagsLeftOut = allTags + " tags " + (allConstants > 0 ? "and " + allConstants + " constants " : "") + "in " + found.Count + " tables are too many for one answer, so only the tables and their tag counts " +
                              "are listed. Call tia_list_tags with table='<name>' for the tags of one table, or whole=true for all of them.";
            }
            foreach (var (t, folder, tags) in found)
            {
                var name = Late.Str(t, "Name");
                var row = new Dictionary<string, object> { ["name"] = name };
                if (!string.IsNullOrEmpty(folder)) row["folder"] = folder;
                if (Late.TryGet(t, "IsDefault") is bool isDefault && isDefault) row["default"] = true;
                row["tag_count"] = tags.Count;
                var constants = Late.Items(Late.TryGet(t, "UserConstants"));
                if (constants.Count > 0) row["constant_count"] = constants.Count;
                var room = MaxListChars;
                if (includeTags && constants.Count > 0 && skip == 0)
                {
                    var rows = constants.Select(c => new Dictionary<string, object>
                    {
                        ["name"] = Late.Str(c, "Name"), ["data_type"] = Late.Str(c, "DataTypeName"), ["value"] = Late.Str(c, "Value"), ["comment"] = Comment(c),
                    }).ToList();
                    if (!whole)
                    {
                        var used = 0;
                        var fit = rows.TakeWhile(r => (used += Mcp.McpServer.AnswerChars(r)) <= MaxListChars / 2).Count();
                        if (fit < rows.Count)
                        {
                            rows = rows.Take(fit).ToList();
                            row["constants_left_out"] = "The first " + fit + " of " + constants.Count + " constants are listed to keep the answer short: whole=true lists every one.";
                        }
                        room -= Math.Min(used, MaxListChars / 2);
                    }
                    row["constants"] = rows;
                }
                if (includeTags)
                {
                    if (skip > 0 && skip >= tags.Count) throw new UserError("Tag table '" + name + "' has only " + tags.Count + " tags.");
                    row["tags"] = tags.Skip(skip).Select(tag =>
                    {
                        var d = new Dictionary<string, object>
                        {
                            ["name"] = Phases.Timed("tags: name, type, address", () => Late.Str(tag, "Name")),
                            ["data_type"] = Phases.Timed("tags: name, type, address", () => Late.Str(tag, "DataTypeName")),
                            ["address"] = Phases.Timed("tags: name, type, address", () => Late.Str(tag, "LogicalAddress")),
                            ["comment"] = Phases.Timed("tags: comment", () => Comment(tag)),
                        };
                        // fail-safe I/O: read-only for the bridge
                        if (Safety.IsIoAddress((string)d["address"]) &&
                            Phases.Timed("tags: F-I/O check", () => Safety.Overlap(ranges.Value, (string)d["address"], (string)d["data_type"], t => tagSizes.Value.Bytes(t), out var unknown) is Safety.FRange hit ? (hit, unknown) : ((Safety.FRange)null, false)) is var (f, sizeUnknown) && f != null)
                            d[sizeUnknown ? "safety_io_possible" : "safety_io"] = sizeUnknown
                                ? "size of " + d["data_type"] + " not known: may reach " + f + "; changing it is refused"
                                : f.ToString();
                        else if (pending != null && Safety.IsIoAddress((string)d["address"])) d["safety_io_possible"] = "not checked yet";
                        return d;
                    }).ToList();
                    if (!whole)
                    {
                        var list = (List<Dictionary<string, object>>)row["tags"];
                        var keep = list.Count;
                        var shown = new Dictionary<string, object> { ["tables"] = new[] { new Dictionary<string, object> { ["tags"] = list } } };
                        for (var chars = Mcp.McpServer.AnswerChars(shown); chars > room && keep > 1; )
                        {
                            keep = Math.Max(1, (int)(keep * (double)room / chars * 0.97));
                            shown = new Dictionary<string, object> { ["tables"] = new[] { new Dictionary<string, object> { ["tags"] = list.Take(keep).ToList() } } };
                            chars = Mcp.McpServer.AnswerChars(shown);
                        }
                        if (keep < list.Count)
                        {
                            row["tags"] = list.Take(keep).ToList();
                            row["tags_left_out"] = "Tags " + (skip + 1) + "–" + (skip + keep) + " of " + tags.Count + " are listed to keep the answer short: go on with table='" + name + "' and from=" + (skip + keep + 1) + ".";
                        }
                    }
                }
                tables.Add(row);
            }
            if (!string.IsNullOrEmpty(table) && tables.Count == 0) throw new UserError("Tag table '" + table + "' not found in " + plc.Label + ". tia_list_tags without 'table' lists the tag tables.");
            var answer = new Dictionary<string, object> { ["plc"] = plc.Label, ["tables"] = tables };
            if (tagsLeftOut != null) answer["tags_left_out"] = tagsLeftOut;
            if (pending != null)
                answer["safety_io_pending"] = "Which I/O addresses are fail-safe is still being read from the hardware (" + pending + "), so a tag marked 'not checked yet' may be fail-safe. " +
                                              "It goes on between the calls: call this again in a moment. A change of an I/O tag waits for the whole check.";
            // the guard fails closed: say so here, where nothing is changed (reading stays possible)
            if (pending == null && ranges.IsValueCreated && (ranges.Value == null || ranges.Value.Count == 0))
            {
                string note = null;
                try { if (Safety.HasSafetyProgram(plc)) note = Safety.UncheckedIo(plc, ranges.Value); }
                catch (UserError e) { note = e.Message; }
                if (note != null) answer["safety_io_note"] = note + " Changes to %I/%Q tags are refused; reading works.";
            }
            if (ranges.IsValueCreated && walk.Elapsed > Safety.LongWalk)
                answer["took_long"] = Math.Round(walk.Elapsed.TotalSeconds) + " s of this went into looking through the hardware for fail-safe I/O. Lists in the next 15 minutes do not wait for it again.";
            if (ranges.IsValueCreated && Safety.OlderIoCheck(session, plc) is DateTime read)
                answer["safety_io_read"] = "The fail-safe I/O modules were read at " + read.ToString("HH:mm") + "; one added since then is not marked yet. Every change is checked against the hardware anew.";
            return answer;
        }

        public static object WriteTags(TiaSession session, PlcRef plc, string table, JsonArray tags, bool review = false, JsonArray constants = null)
        {
            tags = tags ?? new JsonArray();
            constants = constants ?? new JsonArray();
            if (tags.Count == 0 && constants.Count == 0) throw new UserError("Nothing was written: 'tags' or 'constants' must contain at least one entry.");
            // a tag that is no object was skipped by the checks and staged as it was (reviewer, 2026-12-14)
            for (var i = 0; i < tags.Count; i++)
                if (!(tags[i] is JsonObject))
                    throw new UserError("Nothing was written: tag " + (i + 1) + " must be an object ({\"name\", \"data_type\", \"address\", \"comment\"}), not " +
                                        (tags[i] is JsonArray ? "a list" : "the value " + (tags[i]?.ToJsonString() ?? "null")) + ".");
            // noticed only at the tag itself, after the table was made and the tags before it were written (reviewer, 2026-12-14)
            for (var i = 0; i < tags.Count; i++) RefuseWrongValues((JsonObject)tags[i], "tag " + (i + 1), "address");
            for (var i = 0; i < constants.Count; i++)
                if (constants[i] is JsonObject one) RefuseWrongValues(one, "constant " + (i + 1), "value");
                else throw new UserError("Nothing was written: constant " + (i + 1) + " must be an object ({\"name\", \"data_type\", \"value\", \"comment\"}), not " + (constants[i]?.ToJsonString() ?? "null") + ".");
            RefuseOtherLanguages(session, tags.Concat(constants));
            var newConstants = TagConstants.Written(constants);
            RefuseSafetyTags(session, plc, tags.OfType<JsonObject>().Select(o => (o["name"]?.ToString(), o["address"]?.ToString(), o["data_type"]?.ToString())),
                             null, "changes or moves", TagConstants.Values(newConstants));
            Phases.Mark("safety");
            var addressNote = CheckTags(plc, table, tags.OfType<JsonObject>().Select(o => (o["name"]?.ToString(), o["address"]?.ToString(), o["data_type"]?.ToString())),
                      constants: TagConstants.All(plc).Select(c => c.Name));
            string constantsChanged = null;
            if (constants.Count > 0)
            {
                TagConstants.Check(plc, table, constants, tags.OfType<JsonObject>().Select(o => o["name"]?.ToString()));
            }
            constantsChanged = TagConstants.Guard(session, plc, TagConstants.Changes(plc, table, newConstants, replaces: false),
                TagConstants.TagChanges(plc, null, tags.OfType<JsonObject>().Select(o => (o["name"]?.ToString(), o["address"]?.ToString(), o["data_type"]?.ToString()))), "changes");
            var counted = (tags.Count == 0 ? "" : tags.Count + (tags.Count == 1 ? " tag" : " tags")) + (tags.Count > 0 && constants.Count > 0 ? " and " : "") +
                          (constants.Count == 0 ? "" : constants.Count + (constants.Count == 1 ? " constant" : " constants"));
            Phases.Mark("tag checks");
            if (review)
            {
                var stagedTable = string.IsNullOrWhiteSpace(table)
                    ? Walk(TagRoot(plc), "TagTables", "").Select(x => x.item).Where(t => Late.TryGet(t, "IsDefault") is bool d && d).Select(t => Late.Str(t, "Name")).FirstOrDefault() ?? "Default tag table"
                    : table;
                var staged = Staging.Staged(Staging.Stage(session, plc, "tia_write_tags", Staging.Kinds.Tags,
                    constants.Count == 0 ? tags.ToJsonString() : "{\"tags\":" + tags.ToJsonString() + ",\"constants\":" + constants.ToJsonString() + "}", i =>
                {
                    i.Targets = new List<string> { stagedTable };
                    i.Table = string.IsNullOrWhiteSpace(table) ? null : table;
                    i.Summary = counted + " in " + stagedTable + (constantsChanged == null ? "" : " · " + constantsChanged);
                }));
                if (addressNote != null) staged["not_checked"] = addressNote;
                return staged;
            }

            var root = TagRoot(plc);
            var all = Walk(root, "TagTables", "").Select(x => x.item).ToList();
            object target;
            var created = false;
            if (string.IsNullOrWhiteSpace(table))
            {
                target = all.FirstOrDefault(t => Late.TryGet(t, "IsDefault") is bool d && d) ?? all.FirstOrDefault()
                         ?? throw new UserError("The PLC has no tag table; pass 'table' to create one.");
            }
            else
            {
                target = all.FirstOrDefault(t => string.Equals(Late.Str(t, "Name"), table, StringComparison.OrdinalIgnoreCase));
                if (target == null)
                {
                    target = Late.Call(Late.Get(root, "TagTables"), "Create", table);
                    created = true;
                }
            }

            string culture = null;
            try { culture = session.EditingCulture(); } catch { /* optional */ }

            var composition = Late.Get(target, "Tags");
            var constantsThere = constants.Count == 0 ? null : Late.Get(target, "UserConstants");
            var tableName = Late.Str(target, "Name");
            var kind = created ? ChangeLog.Kinds.Created : ChangeLog.Kinds.Tags;

            // Existing tags change one by one: back the table up first, as for a deleted table (reviewer, 2026-12-07). New tags
            // alone need no backup. The change log says "started" before the first write, so a write cut off half way (the
            // bridge killed) still shows in the app with the table as it was before.
            Backups.Entry backup = null;
            if (!created && (tags.OfType<JsonObject>().Any(o => o["name"]?.ToString() is string n && !string.IsNullOrWhiteSpace(n) && Late.TryFind(composition, n) != null) || newConstants.Any(c => Late.TryFind(constantsThere, c.Name) != null)))
            {
                try { backup = Backups.CreateFromXml(session, plc, tableName, "tagtable", "TagTable", FindTagTable(plc, tableName).folder, ExportXml(target, withDefaults: false), "before tia_write_tags"); }
                catch (Exception e) when (!(e is LateBindingException))
                { throw new UserError("Nothing was written: tag table '" + tableName + "' could not be backed up first (" + Offline.PlainWords.Said(e) + ").") { NoRoom = DiskRoom.IsFull(e) }; }
                Phases.Mark("backup");
            }
            ChangeLog.Record(session, plc, tableName, kind, "TagTable", backup?.Id, "tia_write_tags", ChangeLog.Started);

            var results = new List<Dictionary<string, object>>();
            var touched = 0;
            // first the constants: a tag of this call may have a type with one of them
            foreach (var o in constants.OfType<JsonObject>())
            {
                var row = new Dictionary<string, object> { ["name"] = o["name"].ToString() };
                results.Add(row);
                if (WriteConstant(constantsThere, o, row, culture)) touched++;
            }
            foreach (var node in tags)
            {
                var o = node as JsonObject;
                var name = o?["name"]?.GetValue<string>();
                var row = new Dictionary<string, object> { ["name"] = name };
                results.Add(row);
                var done = new List<string>();   // what TIA Portal did for this tag before it refused something
                (string type, string address, string comments)? before = null;
                try
                {
                    if (string.IsNullOrWhiteSpace(name)) throw new UserError("Every tag needs a 'name'. This one was not written.");
                    var dataType = o["data_type"]?.GetValue<string>();
                    var address = o["address"]?.GetValue<string>();
                    var comment = o["comment"];

                    var tag = Late.TryFind(composition, name);
                    before = TagState(tag);
                    if (tag == null)
                    {
                        if (string.IsNullOrWhiteSpace(dataType)) throw new UserError("'data_type' is required for a new tag, e.g. Bool or Int.");
                        tag = Late.Call(composition, "Create", name, dataType, address ?? "");
                        done.Add("the tag was created");
                        row["status"] = "created";
                    }
                    else
                    {
                        if (!string.IsNullOrWhiteSpace(dataType)) { Late.Set(tag, "DataTypeName", dataType); done.Add("its data type was set"); }
                        if (!string.IsNullOrWhiteSpace(address)) { Late.Set(tag, "LogicalAddress", address); done.Add("its address was set"); }
                        row["status"] = "updated";
                        var existingName = Late.Str(tag, "Name");
                        if (existingName != null && existingName != name)
                            row["note"] = "updated the existing tag '" + existingName + "' (tag names are not case-sensitive); its name stays '" + existingName + "'";
                    }
                    if (comment != null) { WriteComment(Late.TryGet(tag, "Comment"), comment, culture); done.Add("its comment was set"); }
                    row["address"] = Late.Str(tag, "LogicalAddress");
                }
                catch (Exception e) when (!(e is LateBindingException))
                {
                    row["status"] = "error";
                    row["error"] = Offline.PlainWords.Said(e);
                    // an error is no proof that nothing happened: look
                    if (!string.IsNullOrWhiteSpace(name)) AddWhatElseChanged(done, before, TagState(Late.TryFind(composition, name)));
                    if (done.Count > 0) row["done_before_the_error"] = string.Join(", ", done);
                }
                if (done.Count > 0) touched++;
            }

            // TIA Portal can still refuse a tag the checks let through (reviewer, 2026-12-14): the answer says which, and a call
            // that wrote none is a failure, not a success, and leaves no change mark on a table that is as it was
            var refused = results.Where(r => Equals(r["status"], "error")).ToList();
            ChangeLog.Record(session, plc, tableName, kind, "TagTable", backup?.Id, "tia_write_tags", touched == 0 && !created ? ChangeLog.NotDone : null);
            var reasons = string.Join("; ", refused.Take(5).Select(r => "'" + r["name"] + "' (" + LastLine(r["error"] as string) + ")" +
                                                                  (r.TryGetValue("done_before_the_error", out var part) ? ", but " + part : ""))) +
                          (refused.Count > 5 ? "; and " + (refused.Count - 5) + " more" : "");
            var things = constants.Count == 0 ? " tags" : tags.Count == 0 ? " constants" : " tags and constants";
            if (refused.Count > 0) Log.Warn("tia_write_tags " + tableName + ": TIA Portal refused " + refused.Count + " of " + results.Count + things + ": " + reasons);
            if (touched == 0)
                throw new UserError((created ? "No tag was written" : "Nothing was written") + ": TIA Portal refused " + reasons + "." +
                                    (created ? " The new tag table '" + tableName + "' was created and is empty." : ""),
                                    new Dictionary<string, object> { ["table"] = tableName, ["tags"] = results }) { ProjectChecked = true };
            return new Dictionary<string, object>
            {
                ["message"] = refused.Count == 0 ? null
                    : "TIA Portal refused " + refused.Count + " of " + results.Count + things + ": " + reasons + "." +
                      (refused.Count == results.Count ? "" : " Written: " + string.Join(", ", results.Where(r => !refused.Contains(r)).Select(r => "'" + r["name"] + "'")) + "."),
                ["plc"] = plc.Label,
                ["table"] = tableName,
                ["table_created"] = created ? true : (object)null,
                ["tags"] = tags.Count == 0 ? null : results.Skip(constants.Count).ToList(),
                ["constants"] = constants.Count == 0 ? null : results.Take(constants.Count).ToList(),
                ["constants_changed"] = constantsChanged,
                ["not_checked"] = addressNote,
                ["backup"] = backup?.Describe(),
            };
        }

        /// <summary>Writes one constant and says in its row what happened; true when something was changed in TIA Portal.</summary>
        static bool WriteConstant(object constants, JsonObject o, Dictionary<string, object> row, string culture)
        {
            string Given(string key) => string.IsNullOrWhiteSpace(o[key]?.ToString()) ? null : o[key].ToString().Trim();
            var done = new List<string>();
            try
            {
                var constant = Late.TryFind(constants, Given("name"));
                if (constant == null)
                {
                    constant = Late.Call(constants, "Create", Given("name"), Given("data_type"), Given("value"));
                    done.Add("the constant was created");
                    row["status"] = "created";
                }
                else
                {
                    if (Given("data_type") is string type && type != Late.Str(constant, "DataTypeName")) { Late.Set(constant, "DataTypeName", type); done.Add("its data type was set"); }
                    if (Given("value") is string value) { Late.Set(constant, "Value", value); done.Add("its value was set"); }
                    row["status"] = "updated";
                }
                if (o["comment"] is JsonNode comment) { WriteComment(Late.TryGet(constant, "Comment"), comment, culture); done.Add("its comment was set"); }
                row["value"] = Late.Str(constant, "Value");
            }
            catch (Exception e) when (!(e is LateBindingException))
            {
                row["status"] = "error";
                row["error"] = Offline.PlainWords.Said(e);
                if (done.Count > 0) row["done_before_the_error"] = string.Join(", ", done);
            }
            return done.Count > 0;
        }

        /// <summary>Everything is text; a comment can also be one text per language ({"de-DE": "...", "en-US": "..."}).</summary>
        static void RefuseWrongValues(JsonObject o, string which, string fourth)
        {
            bool Text(JsonNode node) => node is JsonValue v && v.TryGetValue<string>(out _);
            foreach (var key in new[] { "name", "data_type", fourth, "comment" })
                if (o[key] is JsonNode value && !Text(value) && !(key == "comment" && value is JsonObject by && by.Count > 0 && by.All(l => Text(l.Value))))
                    throw new UserError("Nothing was written: '" + key + "' of " + which + " must be text, not " + value.ToJsonString() + "." + (key == "comment" ? " A comment can also be one text per language: {\"de-DE\": \"...\"}." : ""));
        }

        /// <summary>A comment in a language the project does not have is refused before anything is written, with those it has.</summary>
        static void RefuseOtherLanguages(TiaSession session, IEnumerable<JsonNode> entries)
        {
            var wanted = entries.Select(e => e["comment"]).OfType<JsonObject>().SelectMany(c => c.Select(l => l.Key)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (wanted.Count == 0) return;
            var has = session.ProjectCultures();
            if (has.Count == 0) return;      // not told: TIA Portal's own list at the comment decides
            var not = wanted.Where(w => !has.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList();
            if (not.Count > 0)
                throw new UserError("Nothing was written: the project has no language " + string.Join(", ", not) + " for the comments. It has " + string.Join(", ", has) +
                                    "; another one is added in TIA Portal under Languages & resources > Project languages.");
        }

        /// <summary>A tag as it is now, with its comment in every language, to see after an error whether it changed (null: no such tag).</summary>
        static (string type, string address, string comments)? TagState(object tag)
        {
            if (tag == null) return null;
            var comments = Late.Items(Late.TryGet(Late.TryGet(tag, "Comment"), "Items")).Select(i => Late.Str(i, "Text") ?? "");
            return (Late.Str(tag, "DataTypeName"), Late.Str(tag, "LogicalAddress"), string.Join("\n", comments).Trim('\n'));
        }

        static void AddWhatElseChanged(List<string> done, (string type, string address, string comments)? before, (string type, string address, string comments)? now)
        {
            void Changed(bool differs, string what) { if (differs && !done.Contains(what + " was set")) done.Add(what + " was changed"); }
            if (now == null) { if (before != null) done.Add("the tag is gone"); return; }
            if (before == null)
            {
                if (!done.Contains("the tag was created")) done.Add("the tag was created");
                Changed(now.Value.comments != "", "its comment");
                return;
            }
            Changed(now.Value.type != before.Value.type, "its data type");
            Changed(now.Value.address != before.Value.address, "its address");
            Changed(now.Value.comments != before.Value.comments, "its comment");
        }

        /// <summary>TIA Portal puts the reason last: "Error when calling method 'Create' ...\r\n\r\nAn attempt was made ...".</summary>
        static string LastLine(string error) =>
            (error ?? "").Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).LastOrDefault()?.TrimEnd('.') ?? "";

        /// <summary>
        /// Refuses tags TIA Portal would store but reject at the first use (seen on V20: "The entered address does not match
        /// the data type Int" for an Int at %M541.3, a Bool without address, an LReal at %MB520), and names that exist in
        /// another tag table (Openness only says "an object that already exists"). Nothing is written then.
        /// </summary>
        /// <summary>
        /// Every tag of the PLC with its table, read once per tool call (CallMemo): the safety check and the name check
        /// both need them (seen on V20: 947 tags, each walk 0.6 s, 3.3 s right after other writes).
        /// </summary>
        internal static List<(string table, bool isDefault, object tag, string name)> AllTags(PlcRef plc) =>
            CallMemo.Get("tags|" + plc.Label, () =>
            {
                var list = new List<(string, bool, object, string)>();
                foreach (var (t, _) in Walk(TagRoot(plc), "TagTables", ""))
                {
                    var tableName = Late.Str(t, "Name");
                    var isDefault = Late.TryGet(t, "IsDefault") is bool d && d;
                    foreach (var tag in Late.Items(Late.TryGet(t, "Tags"))) list.Add((tableName, isDefault, tag, Late.Str(tag, "Name")));
                }
                return list;
            });

        /// <param name="addresses">False when a backup is restored: it puts back what TIA Portal had, also an address no block can use.</param>
        /// <returns>What the person should know about addresses that could not be checked, or null.</returns>
        static string CheckTags(PlcRef plc, string table, IEnumerable<(string name, string address, string type)> tags, bool addresses = true, IEnumerable<string> constants = null)
        {
            var constantNames = new HashSet<string>(constants ?? new string[0], StringComparer.OrdinalIgnoreCase);
            var existing = new Dictionary<string, (string table, object tag)>(StringComparer.OrdinalIgnoreCase);
            foreach (var (tableName, isDefault, tag, n) in AllTags(plc))
            {
                var isTarget = string.IsNullOrWhiteSpace(table) ? isDefault : string.Equals(tableName, table, StringComparison.OrdinalIgnoreCase);
                if (n != null && !existing.ContainsKey(n)) existing[n] = (isTarget ? null : tableName, tag);
            }
            var problems = new List<string>();
            // seen on V20: "ZZ_case" and "ZZ_CASE" in one call left one tag, the second updating the first (TIA Portal's names
            // are not case-sensitive), and the answer said "created" and "updated" as if both existed
            foreach (var same in tags.Where(x => !string.IsNullOrWhiteSpace(x.name)).GroupBy(x => x.name.Trim(), StringComparer.OrdinalIgnoreCase)
                                     .Where(g => g.Count() > 1))
                problems.Add(string.Join(" and ", same.Select(x => "'" + x.name + "'").Distinct()) + " are " +
                             (same.Select(x => x.name).Distinct().Count() > 1 ? "one tag (TIA Portal's tag names are not case-sensitive)" : "the same tag twice") +
                             ": give each tag a name of its own");
            // the whole run, 2026-12-10: a tag with an empty name and address was staged in review mode (and only an error row
            // of the answer directly): every tag is checked here, before anything is staged or written
            var number = 0;
            string order = null;
            var notes = new List<string>();
            foreach (var (name, givenAddress, givenType) in tags)
            {
                number++;
                if (string.IsNullOrWhiteSpace(name)) { problems.Add("tag " + number + " has no name (every tag needs a 'name')"); continue; }
                if (LongNameProblem(name, "tag") is string tooLong) { problems.Add("'" + Shown(name.Trim()) + "' " + tooLong); continue; }
                if (constantNames.Contains(name)) { problems.Add("'" + name + "' is already a user constant: choose another name"); continue; }
                existing.TryGetValue(name, out var have);
                if (have.table != null)
                {
                    problems.Add("'" + name + "' already exists in tag table '" + have.table + "' (tag names are unique in the PLC): " +
                                 "pass table='" + have.table + "' to change it there, or choose another name");
                    continue;
                }
                if (!addresses) continue;
                var type = givenType;
                var address = givenAddress;
                if (have.tag != null)
                {
                    if (string.IsNullOrWhiteSpace(type) && string.IsNullOrWhiteSpace(address)) continue;   // only the comment
                    if (string.IsNullOrWhiteSpace(type)) type = Late.Str(have.tag, "DataTypeName");
                    if (string.IsNullOrWhiteSpace(address)) address = Late.Str(have.tag, "LogicalAddress");
                }
                else if (string.IsNullOrWhiteSpace(type)) { problems.Add("'" + name + "' is a new tag: 'data_type' is required"); continue; }
                var problem = TagAddressProblem(type, address) ??
                              (string.IsNullOrWhiteSpace(address) ? "a PLC tag needs an address (e.g. %M10.0, %MW10)" : null);
                // a tag that is there already keeps the address it has, also one its CPU does not have (a table imported again, a new type)
                if (problem == null && !(have.tag != null && SameAddress(address, Late.Str(have.tag, "LogicalAddress"))) && AddressEnd(type, address) is (char area, long first, int length))
                {
                    var (beyond, note) = CpuMemory.Check(order = order ?? Hardware.OrderNumber(plc.DeviceItem).order ?? "", area, first, length, address.Trim());
                    problem = beyond;
                    if (note != null) notes.Add("'" + name + "' " + note);
                }
                if (problem != null) problems.Add("'" + name + "': " + problem);
            }
            if (problems.Count > 0)
                throw new UserError("Nothing was written: " + string.Join("; ", problems) + ".");
            return notes.Count == 0 ? null : string.Join("; ", notes.Take(3)) + (notes.Count > 3 ? "; and " + (notes.Count - 3) + " more" : "") + ".";
        }

        static readonly Regex TagAddressPattern = new Regex(@"^%?(?<area>I|E|Q|A|M)(?<size>X|B|W|D|L)?\s*(?<byte>\d+)(?:\.(?<bit>\d+))?(?::P)?$", RegexOptions.IgnoreCase);

        static bool SameAddress(string a, string b)
        {
            string Plain(string s) => (s ?? "").Trim().TrimStart('%').Replace(" ", "").ToUpperInvariant().Replace('E', 'I').Replace('A', 'Q');
            return Plain(a) == Plain(b);
        }

        /// <summary>The area, the first byte and how many bytes a tag at this address takes; null for a timer or counter. Of a PLC data type only the start is known.</summary>
        internal static (char area, long first, int length)? AddressEnd(string dataType, string address)
        {
            var m = TagAddressPattern.Match((address ?? "").Trim());
            if (!m.Success || !long.TryParse(m.Groups["byte"].Value, out var first)) return null;
            var type = (dataType ?? "").Trim().ToLowerInvariant();
            var size = m.Groups["size"].Success ? char.ToUpperInvariant(m.Groups["size"].Value[0]) : 'X';
            var length = size == 'W' ? 2 : size == 'D' ? 4 : size == 'L' || type == "lword" || type == "lint" || type == "ulint" || type == "lreal" || type == "ltime" || type == "ltod" || type == "ldt" ? 8 : 1;
            return (m.Groups["area"].Value[0], first, length);
        }

        static readonly Regex TimerCounterAddress = new Regex(@"^%?(?<area>T|C|Z)\s*(?<number>\d+)$", RegexOptions.IgnoreCase);

        /// <summary>Why this address does not fit this elementary data type, or null (of an unknown type only the address itself is checked).</summary>
        internal static string TagAddressProblem(string dataType, string address)
        {
            var type = (dataType ?? "").Trim().Trim('"');
            var lower = type.ToLowerInvariant();
            var addr = (address ?? "").Trim();
            // seen on V20 (table ZZ_Tag_Types, 2026-12-06): TIA Portal stores all of these, and the first block using the tag
            // fails to compile ("Invalid data type", "The entered address does not match the data type ...")
            if (lower == "string" || lower == "wstring" || lower == "dtl" || lower == "date_and_time" || lower == "dt" ||
                lower.StartsWith("string[") || lower.StartsWith("wstring["))
                return type + " is not a data type for PLC tags (TIA Portal reports \"Invalid data type\" where the tag is used): declare it in a global DB instead";
            if (addr.EndsWith(":P", StringComparison.OrdinalIgnoreCase))
                return address + ": write the address without :P (" + addr.Substring(0, addr.Length - 2) + ") and read the peripheral in the program as \"name\":P";
            var timerCounter = TimerCounterAddress.Match(addr);
            if (lower == "timer" || lower == "counter")
            {
                var wanted = lower == "timer" ? "T" : "C";
                var given = timerCounter.Success ? timerCounter.Groups["area"].Value.ToUpperInvariant().Replace("Z", "C") : null;
                return given == wanted ? null : address + " does not fit " + type + ": use a " + (lower == "timer" ? "timer address like %T5" : "counter address like %C5");
            }
            if (timerCounter.Success)
                return address + " is a " + (char.ToUpperInvariant(timerCounter.Groups["area"].Value[0]) == 'T' ? "timer" : "counter") +
                       " address: only a tag of type " + (char.ToUpperInvariant(timerCounter.Groups["area"].Value[0]) == 'T' ? "Timer" : "Counter") + " can be there";
            // seen on V20 (2026-12-14): "abc", %Z1.0, %DB1.DBX0.0 and %M501.8 are stored, and the first block using the tag fails to compile
            if (addr.Length > 0)
            {
                var shape = TagAddressPattern.Match(addr);
                if (!shape.Success)
                    return address + " is not an address for a PLC tag: use an input, output or bit memory address like %I0.0, %QW4 or %MD10" +
                           (addr.TrimStart('%').StartsWith("DB", StringComparison.OrdinalIgnoreCase) ? " (a DB's members are used by name, without a tag)" : "");
                if (shape.Groups["bit"].Success && shape.Groups["bit"].Value.TrimStart('0').Length > 0 &&
                    (shape.Groups["bit"].Value.TrimStart('0').Length > 1 || shape.Groups["bit"].Value.TrimStart('0')[0] > '7'))
                    return address + ": the bit number goes from 0 to 7";
            }
            int bytes;
            switch (type.ToLowerInvariant())
            {
                case "bool": bytes = 0; break;
                case "byte": case "sint": case "usint": case "char": bytes = 1; break;
                case "word": case "int": case "uint": case "wchar": case "s5time": case "date": bytes = 2; break;
                case "dword": case "dint": case "udint": case "real": case "time": case "tod": case "time_of_day": bytes = 4; break;
                case "lword": case "lint": case "ulint": case "lreal": case "ltime": case "ltod": case "ldt": bytes = 8; break;
                default: return null;
            }
            if (string.IsNullOrWhiteSpace(address))
                return "a PLC tag needs an address (e.g. " + (bytes == 0 ? "%M10.0" : bytes == 1 ? "%MB10" : bytes == 2 ? "%MW10" : bytes == 4 ? "%MD10" : "%M10.0") + ")";
            var m = TagAddressPattern.Match(address.Trim());
            var size = m.Groups["size"].Success ? char.ToUpperInvariant(m.Groups["size"].Value[0]) : 'X';
            var hasBit = m.Groups["bit"].Success;
            var area = m.Groups["area"].Value.ToUpperInvariant();
            string Suggest(char s) => "%" + area + (s == 'X' ? "" : s.ToString()) + m.Groups["byte"].Value + (s == 'X' ? ".0" : "");
            if (long.TryParse(m.Groups["byte"].Value, out var byteNumber) && byteNumber > 65535)
                return address + " is beyond any CPU's address range (byte addresses stop at 65535)";
            if (m.Groups["size"].Success && size == 'X')
                return address + ": write a bit address without X, like %" + area + m.Groups["byte"].Value + "." + (hasBit ? m.Groups["bit"].Value : "0") + " (TIA Portal does not accept %MX/%IX/%QX where the tag is used)";
            if (bytes == 0)
                return size == 'X' && hasBit ? null : address + " does not fit Bool: a bit address like " + Suggest('X') + " is needed";
            var want = bytes == 1 ? 'B' : bytes == 2 ? 'W' : bytes == 4 ? 'D' : 'L';
            // seen on V20: an LReal at %MB520 or %ML520 is rejected at the first use, at %M520.0 it compiles
            if (bytes == 8) return size == 'X' && hasBit && m.Groups["bit"].Value == "0" ? null
                : address + " does not fit " + type + " (8 bytes): use " + Suggest('X') + " (TIA Portal writes 64-bit tags with a bit address)";
            return size == want && !hasBit ? null : address + " does not fit " + type + " (" + bytes + (bytes == 1 ? " byte" : " bytes") + "): use " + Suggest(want);
        }

        /// <summary>The comment in the project's editing language, else the first one that has a text.</summary>
        internal static string ReadComment(object multilingualText, string culture)
        {
            string first = null;
            foreach (var item in Late.Items(Late.TryGet(multilingualText, "Items")))
            {
                var text = Late.Str(item, "Text");
                if (string.IsNullOrEmpty(text)) continue;
                if (culture == null || string.Equals(Late.TryGet(Late.TryGet(item, "Language"), "Culture")?.ToString(), culture, StringComparison.OrdinalIgnoreCase)) return text;
                first = first ?? text;
            }
            return first;
        }

        /// <summary>The comment in every language of the project, an empty text where it has none; null when it is empty everywhere.</summary>
        static Dictionary<string, object> CommentsByLanguage(object multilingualText)
        {
            var all = new Dictionary<string, object>();
            foreach (var item in Late.Items(Late.TryGet(multilingualText, "Items")))
                if (Late.TryGet(Late.TryGet(item, "Language"), "Culture")?.ToString() is string culture) all[culture] = Late.Str(item, "Text") ?? "";
            return all.Values.All(t => (string)t == "") ? null : all;
        }

        /// <summary>One text (in the editing language), or a text per language: languages not named stay as they are.</summary>
        static void WriteComment(object multilingualText, JsonNode comment, string culture)
        {
            if (!(comment is JsonObject byLanguage)) { WriteComment(multilingualText, comment.GetValue<string>(), culture); return; }
            var items = Late.Items(Late.TryGet(multilingualText, "Items"));
            foreach (var language in byLanguage)
            {
                var item = items.FirstOrDefault(i => string.Equals(Late.TryGet(Late.TryGet(i, "Language"), "Culture")?.ToString(), language.Key, StringComparison.OrdinalIgnoreCase))
                           ?? throw new UserError("The project has no language " + language.Key + " for this comment.");
                Late.Set(item, "Text", language.Value.GetValue<string>());
            }
        }

        static void WriteComment(object multilingualText, string text, string culture)
        {
            var items = Late.Items(Late.TryGet(multilingualText, "Items"));
            if (items.Count == 0) throw new UserError("Comments cannot be written through this Openness version. Ask the user to enter the comment in TIA Portal.");
            var item = items.FirstOrDefault(i => culture != null &&
                                                 string.Equals(Late.TryGet(Late.TryGet(i, "Language"), "Culture")?.ToString(), culture, StringComparison.OrdinalIgnoreCase))
                       ?? items[0];
            Late.Set(item, "Text", text);
        }

        // ------------------------------------------------------------- XML import / export

        public static object ExportXmlByName(PlcRef plc, string kind, string name, bool withDefaults, bool whole = false, string culture = null)
        {
            Dictionary<string, object> result;
            if (kind == "tagtable")
            {
                var table = Walk(TagRoot(plc), "TagTables", "").Select(x => x.item)
                                .FirstOrDefault(t => string.Equals(Late.Str(t, "Name"), name, StringComparison.OrdinalIgnoreCase))
                            ?? throw new UserError("Tag table '" + name + "' not found. tia_list_tags lists the tag tables.");
                result = new Dictionary<string, object> { ["name"] = name, ["content"] = ExportXml(table, withDefaults) };
            }
            else
            {
                var found = RequireBlockOrType(plc, name);
                result = Describe(found);
                RefuseGenerated(plc, found);
                var safety = found.IsType ? null : Safety.ReadNote(plc, found.Item);
                if (safety != null) result["safety"] = safety;
                result["content"] = ExportXml(found.Item, withDefaults);
            }
            result["plc"] = plc.Label;
            result["format"] = "xml";
            // found while checking the tool descriptions: tia_read_block was capped after a 248 KB GRAPH export flooded the
            // answer, but this tool still returned any block whole
            result = Capped(result, whole, culture: culture);
            if (!whole && result.TryGetValue("content", out var c) && c is string content && content.Length > MaxReadXmlChars)
            {
                result.Remove("content");
                result["size"] = content.Length + " characters (xml)";
                result["content_left_out"] = "'" + name + "' is too big for one answer as XML. " +
                                             (kind == "tagtable" ? "tia_list_tags with table='" + name + "' lists its tags" : "tia_read_block returns it as source") +
                                             "; whole=true returns the XML anyway.";
            }
            return result;
        }

        static readonly Regex XmlNameElement = new Regex(@"<AttributeList>.*?<Name>([^<]+)</Name>", RegexOptions.Singleline);
        static readonly Regex XmlNameAttribute = new Regex(@"<SW\.[A-Za-z.]+[^>]*\sName=""([^""]+)""");

        /// <summary>Name of the block/type/tag table in a SimaticML document (best effort).</summary>
        internal static string NameInXml(string xml)
        {
            var m = XmlNameElement.Match(xml);
            if (m.Success) return System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
            m = XmlNameAttribute.Match(xml);
            return m.Success ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value) : null;
        }

        public static object ImportXml(TiaSession session, PlcRef plc, string kind, string xml, string folder, bool backup = true, bool logChange = true, bool review = false,
                                       string reviewSummary = null, string tool = "tia_import_xml", bool allowWithoutBackup = false, bool restoring = false)
        {
            if (string.IsNullOrWhiteSpace(xml)) throw new UserError("'xml' is empty.");
            CheckFolderName(folder);
            // checked now, not only when the user applies it in review mode
            try { System.Xml.Linq.XDocument.Parse(xml); }
            catch (System.Xml.XmlException e) { throw new UserError("The XML is not valid: " + e.Message); }
            string constantsChanged = null;
            if (kind != "tagtable") Safety.RefuseXml(plc, xml, null);
            else
            {
                var written = TagConstants.InXml(xml);
                RefuseSafetyTags(session, plc, TagsInXml(xml), TableNameInXml(xml), "changes or replaces", TagConstants.Values(written));
                CheckTags(plc, TableNameInXml(xml), TagsInXml(xml), addresses: !restoring);                                      // seen on V20: imported as is
                if (!restoring)
                {
                    var wrong = written.Select(c => (c.Name, problem: TagConstants.ValueProblem(c.Type, c.Value))).Where(c => c.problem != null).Select(c => "'" + c.Name + "': " + c.problem).ToList();
                    if (wrong.Count > 0) throw new UserError("Nothing was imported: " + string.Join("; ", wrong.Take(10)) + (wrong.Count > 10 ? "; and " + (wrong.Count - 10) + " more" : "") + ". TIA Portal would store it without a word.");
                }
                // seen on V21 (2026-12-29): an import without a table's constants removes them without a word
                if (TableNameInXml(xml) is string tableInXml) constantsChanged = TagConstants.Guard(session, plc, TagConstants.Changes(plc, tableInXml, written, replaces: true), TagConstants.TagChanges(plc, tableInXml, TagsInXml(xml)), "changes");
            }
            Phases.Mark("import: safety");
            string fitted = null;
            if (kind == "block") xml = FitToProject(plc, xml, out fitted);
            Phases.Mark("import: fit to project");
            if (kind == "block") CheckNumberFree(plc, xml, withPending: review);
            Phases.Mark("import: number free");
            if (!string.IsNullOrWhiteSpace(folder)) folder = FolderPath.Normal(folder);
            // replacing an existing block: keep it in its folder (an import without folder would put a second copy into the root)
            if (string.IsNullOrEmpty(folder) && kind != "tagtable")
            {
                var existingName = NameInXml(xml);
                var existingBlock = existingName == null ? null : FindBlockOrType(plc, existingName);
                if (existingBlock != null && !string.IsNullOrEmpty(existingBlock.Folder)) folder = existingBlock.Folder;
            }
            else if (string.IsNullOrEmpty(folder)) folder = FindTagTable(plc, NameInXml(xml)).folder;
            // a know-how protected block is never replaced: refused before it waits for review, and before anything is imported
            if (kind != "tagtable" && NameInXml(xml) is string replaced) RefuseKnowHowProtected(FindBlockOrType(plc, replaced), "replaces");
            if (review)
            {
                if (kind != "block" && kind != "type" && kind != "tagtable") throw new UserError("kind must be 'block', 'type' or 'tagtable'.");
                var name = NameInXml(xml) ?? "(unnamed)";
                string xmlNow = null;
                if (backup && kind != "tagtable" && FindBlockOrType(plc, name) is Found toReplace && BackupFailure(session, plc, toReplace, out xmlNow) is string noBackup && !allowWithoutBackup)
                    throw NoBackup(name, noBackup, tool);
                var languagesGone = tool == "tia_import_xml" ? LanguagesNotInXml(name, xmlNow, xml) : null;
                var stagedResult = Staging.Staged(Staging.Stage(session, plc, tool, Staging.Kinds.Xml, xml, i =>
                {
                    i.AllowWithoutBackup = allowWithoutBackup;
                    i.Targets = new List<string> { name };
                    i.XmlKind = kind;
                    i.Folder = string.IsNullOrEmpty(folder) ? null : folder;
                    i.Summary = reviewSummary ?? name + ((kind == "tagtable" ? FindTagTable(plc, name).item != null : FindBlockOrType(plc, name) != null) ? " (replaces the existing one)" : " (new)") + (languagesGone == null ? "" : " · " + languagesGone);
                    if (constantsChanged != null) i.Summary += " · constants: " + constantsChanged;
                }));
                Phases.Mark("import: staged");
                if (constantsChanged != null) stagedResult["constants_changed"] = constantsChanged;
                if (languagesGone != null) stagedResult["other_languages_lost"] = languagesGone;
                if (fitted != null) stagedResult["fitted"] = fitted;
                return stagedResult;
            }
            object backupInfo = null;
            string backupId = null, languagesLost = null;
            var existedBefore = false;
            string stampBefore = null;
            var importName = NameInXml(xml);
            if (kind != "tagtable")
            {
                var existing = importName == null ? null : FindBlockOrType(plc, importName);
                existedBefore = existing != null;
                stampBefore = StampOf(existing);
                if (backup && existing != null)
                {
                    var entry = Backup(session, plc, existing, "before replacement by " + tool, out var failure);
                    if (entry != null)
                    {
                        backupInfo = entry.Describe();
                        backupId = entry.Id;
                        if (tool == "tia_import_xml" && entry.XmlPath != null && File.Exists(entry.XmlPath) && LanguagesNotInXml(importName, File.ReadAllText(entry.XmlPath), xml) is string gone)
                            languagesLost = gone + " The backup still has them.";
                    }
                    else if (!allowWithoutBackup) throw NoBackup(importName, failure, tool);
                    else backupInfo = "not backed up, as the user allowed: " + failure;
                }
            }
            string tableBefore = null;
            if (kind == "tagtable")
            {
                existedBefore = FindTagTable(plc, importName).item != null;
                if (backup && existedBefore)
                {
                    var entry = BackupTagTable(session, plc, importName, "before replacement by " + tool, out var failure);
                    if (entry != null) { backupInfo = entry.Describe(); backupId = entry.Id; }
                    else if (!allowWithoutBackup) throw NoBackup(importName, failure, tool);
                    else backupInfo = "not backed up, as the user allowed: " + failure;
                }
                tableBefore = TagTableState(plc, importName);
            }
            object root;
            string compositionName;
            switch (kind)
            {
                case "block": root = BlockRoot(plc); compositionName = "Blocks"; break;
                case "type": root = TypeRoot(plc); compositionName = "Types"; break;
                case "tagtable": root = TagRoot(plc); compositionName = "TagTables"; break;
                default: throw new UserError("kind must be 'block', 'type' or 'tagtable'.");
            }

            var createdFolders = new List<object>();
            try
            {
            var group = ResolveGroup(root, folder, create: true, createdFolders);
            using (var tmp = new TempDir())
            {
                var file = new FileInfo(Path.Combine(tmp.Path, "import.xml"));
                SharedFile.WriteNew(file.FullName, xml, new UTF8Encoding(true));
                object imported;
                var changeKind = !existedBefore ? ChangeLog.Kinds.Created : kind == "tagtable" ? ChangeLog.Kinds.Tags : ChangeLog.Kinds.Changed;
                var logged = logChange && importName != null;
                // from here on TIA Portal is changed: a bridge stopped half way leaves this line (reviewer, 2026-12-07)
                if (logged) ChangeLog.Record(session, plc, importName, changeKind, kind == "tagtable" ? "TagTable" : null, backupId, tool, ChangeLog.Started);
                bool LoggedAfterFailure()
                {
                    if (kind == "tagtable") RecordTagTableAfterFailure(session, plc, importName, changeKind, tableBefore, backupId, tool);
                    else RecordAfterFailure(session, plc, importName, changeKind, existedBefore, stampBefore, null, backupId, tool);
                    return false;
                }
                try { imported = Late.Call(Late.Get(group, compositionName), "Import", file, "Override"); }
                catch (Exception) when (logged && LoggedAfterFailure())
                {
                    throw;   // not reached: the filter only logs and is false, so the exception goes on as before
                }
                catch (Exception e) when (e.Message.IndexOf("Namespace", StringComparison.OrdinalIgnoreCase) >= 0 && e.Message.IndexOf("Missing", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    throw new UserError(e.Message + " – TIA Portal V20 and newer need a <Namespace /> element in the block's AttributeList. " +
                                        "Export an existing block of this project with tia_export_xml to see the exact format.");
                }
                var importedItems = Late.Items(imported);
                var names = importedItems.Select(x => Late.Str(x, "Name")).ToList();
                if (names.Count == 0)
                {
                    // no error, but nothing imported either (reviewer, 2026-12-14): a failure, not a success
                    if (logged) LoggedAfterFailure();
                    throw new UserError("TIA Portal reported no error, but imported nothing" + (importName == null ? "" : " for '" + importName + "'") + ". Check the XML.");
                }
                if (kind != "tagtable" && importedItems.Count == 1) Backups.RememberImported(session, plc, importedItems[0], xml);
                if (logChange)
                    foreach (var n in names)
                        ChangeLog.Record(session, plc, n, changeKind,
                            kind == "tagtable" ? "TagTable" : null, backupId, tool);
                var done = new Dictionary<string, object>
                {
                    ["plc"] = plc.Label,
                    ["folder"] = string.IsNullOrEmpty(folder) ? null : folder,
                    ["imported"] = names,
                    ["backup"] = backupInfo,
                };
                if (fitted != null) done["fitted"] = fitted;
                if (languagesLost != null) done["other_languages_lost"] = languagesLost;
                if (constantsChanged != null) done["constants_changed"] = constantsChanged;
                return done;
            }
            }
            catch when (createdFolders.Count > 0)
            {
                RemoveCreatedIfEmpty(createdFolders);   // as tia_write_source does: nothing was imported into it
                throw;
            }
        }

        // ------------------------------------------------------------- fitting imported XML to the TIA Portal version

        /// <summary>How this project exports its code blocks: the attribute order, the version header and the interface namespace.</summary>
        internal sealed class ExportStyle
        {
            public List<string> AttributeOrder;
            public string EngineeringVersion;
            public string InterfaceNamespace;
        }

        // per PLC software object (a new project, or another TIA Portal, gets its own entry)
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, ExportStyle> exportStyles = new System.Runtime.CompilerServices.ConditionalWeakTable<object, ExportStyle>();

        /// <summary>Read once per PLC from one of its own FB/FC (or any consistent block). Null when the PLC has none.</summary>
        internal static ExportStyle StyleOf(PlcRef plc)
        {
            if (exportStyles.TryGetValue(plc.Software, out var known)) return known;
            ExportStyle style = null;
            try
            {
                bool Usable(object b) => !(Late.TryGet(b, "IsConsistent") is bool c && !c) && !(Late.TryGet(b, "IsKnowHowProtected") is bool k && k);
                var blocks = AllBlocks(plc).Select(b => b.item).ToList();
                var sample = blocks.FirstOrDefault(b => Usable(b) && (b.GetType().Name == "FB" || b.GetType().Name == "FC")) ?? blocks.FirstOrDefault(Usable);
                if (sample != null)
                {
                    var doc = System.Xml.Linq.XDocument.Parse(ExportOnce(sample, false));
                    var block = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal));
                    style = new ExportStyle
                    {
                        AttributeOrder = block?.Element(block.Name.Namespace + "AttributeList")?.Elements().Select(e => e.Name.LocalName).ToList(),
                        EngineeringVersion = (string)doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Engineering")?.Attribute("version"),
                        InterfaceNamespace = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Sections")?.Name.NamespaceName,
                    };
                }
            }
            catch (Exception e) when (!(e is LateBindingException)) { Log.Warn("Could not read how this project exports its blocks: " + e.Message); }
            if (style != null)
                lock (exportStyles)
                {
                    exportStyles.Remove(plc.Software);   // (AddOrUpdate does not exist in .NET Framework 4.8)
                    exportStyles.Add(plc.Software, style);
                }
            return style;
        }

        static List<string> AttributeOrder(PlcRef plc) => (StyleOf(plc) ?? DefaultStyle(OpennessRuntime.Loaded?.Major ?? 0))?.AttributeOrder;

        /// <summary>
        /// The export format of a TIA Portal version, for a PLC that has no block to copy it from (e.g. a new project). V20 and
        /// newer refuse a block without &lt;Namespace /&gt; ("Missing 'Namespace' identifier attribute"); this is the order of
        /// a V20 FB export (alphabetical). Null for older versions: the plain format works there.
        /// </summary>
        internal static ExportStyle DefaultStyle(int major) =>
            major >= 20
                ? new ExportStyle
                {
                    AttributeOrder = new List<string> { "AutoNumber", "Interface", "MemoryLayout", "MemoryReserve", "Name", "Namespace", "Number", "ProgrammingLanguage", "SetENOAutomatically" },
                    EngineeringVersion = "V" + major,
                    InterfaceNamespace = "http://www.siemens.com/automation/Openness/SW/Interface/v5",
                }
                : null;

        /// <summary>
        /// Adds what this TIA Portal version requires but hand-written XML often lacks: &lt;Namespace /&gt; in the block's attributes
        /// (TIA Portal V20 and newer), placed like in this project's own exports.
        /// </summary>
        static string FitToProject(PlcRef plc, string xml, out string fitted)
        {
            fitted = null;
            System.Xml.Linq.XDocument doc;
            try { doc = System.Xml.Linq.XDocument.Parse(xml, System.Xml.Linq.LoadOptions.PreserveWhitespace); }
            catch { return xml; }
            var block = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal));
            var attributes = block?.Element(block.Name.Namespace + "AttributeList");
            if (attributes == null || attributes.Elements().Any(e => e.Name.LocalName == "Namespace")) return xml;
            var order = AttributeOrder(plc);
            var at = order?.IndexOf("Namespace") ?? -1;
            if (at < 0) return xml;   // this version does not use it
            var element = new System.Xml.Linq.XElement(attributes.Name.Namespace + "Namespace");
            var before = order.Take(at).Reverse().Select(n => attributes.Elements().FirstOrDefault(e => e.Name.LocalName == n)).FirstOrDefault(e => e != null);
            var after = order.Skip(at + 1).Select(n => attributes.Elements().FirstOrDefault(e => e.Name.LocalName == n)).FirstOrDefault(e => e != null);
            if (before != null) before.AddAfterSelf(element);
            else if (after != null) after.AddBeforeSelf(element);
            else attributes.Add(element);
            fitted = "added <Namespace /> to the block's attributes, as this TIA Portal version requires";
            return doc.Declaration != null ? doc.Declaration + Environment.NewLine + doc.Root : doc.ToString(System.Xml.Linq.SaveOptions.None);
        }

        // ------------------------------------------------------------- helpers

        static string SafeFileName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var clean = new string((name ?? "item").Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
            return clean.Length == 0 ? "item" : clean;
        }

        sealed class TempDir : IDisposable
        {
            public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "TiaMcpBridge", Guid.NewGuid().ToString("N"));

            public TempDir() => Directory.CreateDirectory(Path);

            public void Dispose()
            {
                try { Directory.Delete(Path, recursive: true); } catch { /* best effort */ }
            }
        }
    }
}
