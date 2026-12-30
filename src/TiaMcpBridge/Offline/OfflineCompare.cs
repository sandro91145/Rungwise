using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// offline_compare (*Offline 4*): two exports, or two PLCs of one, object by object; with a name, one object's differences
    /// in the words of the app's compare (Viewer/BlockDiff). Read only, like the other offline tools.
    /// </summary>
    internal static class OfflineCompare
    {
        /// <summary>Lines of one object's differences in one answer; the rest are counted.</summary>
        public const int MaxDetailLines = 60;

        enum Kind { Same, TextsOnly, Changed }

        /// <summary>One object of a compare, for the app's list of two export folders: both files, to open side by side.</summary>
        internal sealed class Row
        {
            public string State { get; set; }       // changed, texts only, only left, only right
            public string Type { get; set; }
            public string Folder { get; set; }
            public string Name { get; set; }
            public string Summary { get; set; }
            /// <summary>The change itself ("network 2: fct at the call of FC_Alarm: 1 → 3 and 2 more"); null when only the summary is known.</summary>
            public string Change { get; set; }
            /// <summary>What the app's list shows: the change, but for a tag table on fail-safe I/O the line that says so.</summary>
            public string Shown => Change == null || Safety && Type == "TagTable" ? Summary ?? "" : Change;
            public bool Safety { get; set; }
            public OfflineItem Left { get; set; }
            public OfflineItem Right { get; set; }
        }

        const int PageSize = 200;

        /// <param name="from">The first changed object to list (1-based); the lists of names, tags, data types and library versions come with the first page.</param>
        static readonly string[] StateOrder = { "changed", "only left", "only right", "texts only" };

        /// <summary>The rows as the app lists them: safety blocks whose content differs first, then changed, one side only, comments; by type and name.</summary>
        internal static List<Row> InOrder(IEnumerable<Row> rows) =>
            rows.OrderBy(r => r.Safety && r.State != "texts only" ? 0 : 1).ThenBy(r => Array.IndexOf(StateOrder, r.State))
                .ThenBy(r => r.Type, StringComparer.Ordinal).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();

        public static Dictionary<string, object> Compare(string left, string right, string leftPlc, string rightPlc, string name, string match, int? from = null, int? to = null, bool codeOnly = false, List<Row> objects = null, bool brief = false, string rename = null)
        {
            var map = OfflineExport.NameMap.Parse(rename);
            var before = OfflineExport.Renamed.Value;
            var language = OfflineLanguage.Both.Value;
            try { return CompareMapped(left, right, leftPlc, rightPlc, name, match, from, to, codeOnly, objects, brief, map); }
            finally { OfflineExport.Renamed.Value = before; OfflineLanguage.Both.Value = language; }
        }

        static bool Same(string x, string y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase);

        static Dictionary<string, object> CompareMapped(string left, string right, string leftPlc, string rightPlc, string name, string match, int? from, int? to, bool codeOnly, List<Row> objects, bool brief, OfflineExport.NameMap map)
        {
            var watch = Stopwatch.StartNew();
            var a = OfflineExports.FindOrOpen(left);          // a folder exported into again since is read again (finding, 2026-12-21)
            var b = string.IsNullOrWhiteSpace(right) ? a : OfflineExports.FindOrOpen(right);
            string pa, pb;
            if (ReferenceEquals(a, b))
            {
                if (string.IsNullOrWhiteSpace(leftPlc) && string.IsNullOrWhiteSpace(rightPlc) && a.Plcs.Count == 2) { pa = a.Plcs[0]; pb = a.Plcs[1]; }
                else if (string.IsNullOrWhiteSpace(leftPlc) || string.IsNullOrWhiteSpace(rightPlc))
                    throw new UserError("To compare two PLCs of the export " + a.Name + " name them with left_plc and right_plc (" + string.Join(", ", a.Plcs) +
                                        "); to compare two exports give 'right' (a second export folder).");
                else { pa = OfflineExports.ResolvePlc(a, leftPlc); pb = OfflineExports.ResolvePlc(b, rightPlc); }
                if (pa == pb) throw new UserError("left_plc and right_plc are the same PLC (" + pa + "): there is nothing to compare.");
            }
            else
            {
                pa = OfflineExports.ResolvePlc(a, leftPlc);
                pb = OfflineExports.ResolvePlc(b, string.IsNullOrWhiteSpace(rightPlc) && b.Plcs.Count > 1 ? leftPlc : rightPlc);
            }
            var byName = string.Equals(match, "name", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(match) && !byName && !string.Equals(match, "folder", StringComparison.OrdinalIgnoreCase))
                throw new UserError("'match' must be 'folder' (the default: same folder and name) or 'name' (the same name in any folder); got '" + match + "'.");

            string Key(OfflineItem i, bool mapped) => (i.IsTagTable ? "t" : i.IsDataType ? "d" : "b") + "|" +
                (byName ? "" : (mapped ? map.Apply(i.Folder) : i.Folder).ToLowerInvariant()) + "|" + (mapped ? map.Apply(i.Name) : i.Name).ToLowerInvariant();
            Dictionary<string, OfflineItem> Objects(OfflineExport e, string plc, bool mapped) =>
                e.Items.Where(i => i.Plc == plc).GroupBy(i => Key(i, mapped)).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var left1 = Objects(a, pa, map != null);
            var right1 = Objects(b, pb, false);
            var incomplete = OfflineIncomplete.OfCompare(a, pa, left1, b, pb, right1);      // before the renamed reading: it may build the index of uses, which is kept
            // two exports may each show another language (item 65): one for both, the left one's where the right has it too
            if (a.Language != b.Language)
            {
                bool Has(OfflineExport e, string l) => l != null && e.Items.Any(i => i.Texts.Contains(l, StringComparer.OrdinalIgnoreCase));
                OfflineLanguage.Both.Value = Has(b, a.Language) ? a.Language : Has(a, b.Language) ? b.Language : null;
            }
            var shownLanguage = OfflineLanguage.Both.Value ?? a.Language;
            if (map != null)
            {
                foreach (var i in left1.Values) map.Paths.Add(i.FullPath);
                OfflineExport.Renamed.Value = map;
            }
            var apart = OfflineIncomplete.TakeApart(a, pa, left1, b, pb, right1, byName, s => map == null ? s : map.Apply(s));
            var answer = new Dictionary<string, object>
            {
                ["left"] = a.Name + "/" + pa,
                ["right"] = b.Name + "/" + pb,
            };
            answer = OfflineIncomplete.Put(answer, incomplete);
            if (string.IsNullOrWhiteSpace(name)) answer["safety_program"] = null;      // what is checked first after a change: filled in below
            answer["read_only"] = "Compared from the exported files, without TIA Portal; nothing is changed.";
            if (a.Language != b.Language) answer["languages"] = OfflineLanguage.Both.Value != null ? OfflineLanguage.Both.Value + " for both; opened alone, " + (Same(OfflineLanguage.Both.Value, a.Language) ? b.Name + " shows " + (b.Language ?? "the first text") : a.Name + " shows " + (a.Language ?? "the first text")) + "."
                : (a.Language ?? "?") + " / " + (b.Language ?? "?") + ": comments and titles may differ by translation only (counted as texts_only).";
            if (codeOnly) answer["code_only"] = "Changes to comments and blank lines of SCL and STL code are left out; such objects count as texts_only.";
            if (!a.Versions.SequenceEqual(b.Versions))
            {
                answer["tia_portal"] = string.Join(", ", a.Versions) + " / " + string.Join(", ", b.Versions);
                if (a.Versions.Count > 0 && b.Versions.Count > 0)
                    answer["tia_portal_note"] = "The two exports come from different TIA Portal versions. The version written in each file does not count as a change.";
            }

            if (map != null)
                answer["rename"] = "The left side's names are read with " + string.Join(", ", map.Pairs.Select(p => "'" + p.from + "' as '" + p.to + "'")) +
                                   ", in object names and inside the files: objects, tags and operands that differ only so count as the same. Lists name the left side as exported.";
            if (!string.IsNullOrWhiteSpace(name) && apart.WhyNot(name.Trim().Trim('"')) is string why)
            {
                answer["name"] = name.Trim().Trim('"');
                answer["result"] = "not compared: " + why;
                return answer;
            }
            if (!string.IsNullOrWhiteSpace(name)) return Detail(answer, left1, right1, name.Trim().Trim('"'), codeOnly, map);

            var changed = new List<Dictionary<string, object>>();
            var textsOnly = new List<string>();
            var otherLanguage = new List<string>();
            var headerOnly = new List<string>();
            var same = 0;
            // in parallel: two real exports of 1,556 objects, where every file differs in its export time, took 14 s one by one
            var keys = left1.Keys.Intersect(right1.Keys).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var results = new (Kind kind, string summary)[keys.Count];
            System.Threading.Tasks.Parallel.For(0, keys.Count, i => results[i] = CompareSafely(left1[keys[i]], right1[keys[i]], codeOnly));
            var kindOf = new Dictionary<string, Kind>(StringComparer.Ordinal);
            for (var i = 0; i < keys.Count; i++) kindOf[keys[i]] = results[i].kind;
            for (var i = 0; i < keys.Count; i++)
            {
                var key = keys[i];
                var (kind, summary) = results[i];
                if (kind != Kind.Same && objects != null)
                    objects.Add(new Row { State = kind == Kind.TextsOnly ? "texts only" : "changed", Type = left1[key].Type, Folder = left1[key].Folder, Name = left1[key].Name,
                                       Summary = kind == Kind.TextsOnly ? "only comments or titles differ" : summary, Safety = left1[key].IsSafety || right1[key].IsSafety,
                                       Left = left1[key], Right = right1[key] });
                if (kind == Kind.Same && summary == OtherLanguage) otherLanguage.Add(left1[key].Name);
                if (kind == Kind.Same && summary == HeaderLeftOut) headerOnly.Add(left1[key].Name);
                if (kind == Kind.Same) same++;
                else if (kind == Kind.TextsOnly) textsOnly.Add(left1[key].Name);
                else
                {
                    var row = new Dictionary<string, object> { ["name"] = left1[key].Name, ["type"] = left1[key].Type };
                    if (left1[key].Folder.Length > 0) row["folder"] = left1[key].Folder;
                    row["summary"] = summary;
                    if (left1[key].IsSafety || right1[key].IsSafety) row["safety"] = true;
                    changed.Add(row);
                }
            }
            if (objects != null)
            {
                var changedRows = objects.Where(r => r.State == "changed" && !r.Left.IsLibraryLink && !r.Right.IsLibraryLink).Take(MaxChangesShown).ToList();
                System.Threading.Tasks.Parallel.ForEach(changedRows, r => r.Change = FirstChange(r.Left, r.Right, codeOnly));
                foreach (var k in left1.Keys.Except(right1.Keys))
                    objects.Add(new Row { State = "only left", Type = left1[k].Type, Folder = left1[k].Folder, Name = left1[k].Name, Safety = left1[k].IsSafety, Left = left1[k] });
                foreach (var k in right1.Keys.Except(left1.Keys))
                    objects.Add(new Row { State = "only right", Type = right1[k].Type, Folder = right1[k].Folder, Name = right1[k].Name, Safety = right1[k].IsSafety, Right = right1[k] });
            }
            var onlyLeft = left1.Keys.Except(right1.Keys).Select(k => left1[k].Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            var onlyRight = right1.Keys.Except(left1.Keys).Select(k => right1[k].Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            answer["same"] = same;
            if (otherLanguage.Count > 0)
                answer["same_but_another_language"] = otherLanguage.Count + " of them differ only in comments or titles in another language than " + shownLanguage + ": " +
                    string.Join(", ", otherLanguage.Take(20)) + (otherLanguage.Count > 20 ? ", …" : "");
            if (headerOnly.Count > 0)
                answer["same_but_author_missing"] = headerOnly.Count + " of them have an author, family and version only in the older TIA Portal's export. A newer TIA Portal leaves them out for some blocks, so this is not counted as a change: " +
                    string.Join(", ", headerOnly.Take(20)) + (headerOnly.Count > 20 ? ", …" : "");
            answer["changed"] = changed.Count;
            answer["texts_only"] = textsOnly.Count;
            answer["only_left"] = onlyLeft.Count;
            answer["only_right"] = onlyRight.Count;
            // a big compare: counts per kind first, then the changed objects a page at a time (reviewer, 2026-12-17)
            var byType = new SortedDictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            void CountAs(OfflineItem item, string what)
            {
                if (!byType.TryGetValue(item.Type, out var counts)) byType[item.Type] = counts = new Dictionary<string, object>();
                counts[what] = (counts.TryGetValue(what, out var n) ? (int)n : 0) + 1;
            }
            foreach (var k in keys) CountAs(left1[k], kindOf[k] == Kind.Same ? "same" : kindOf[k] == Kind.TextsOnly ? "texts_only" : "changed");
            foreach (var k in left1.Keys.Except(right1.Keys)) CountAs(left1[k], "only_left");
            foreach (var k in right1.Keys.Except(left1.Keys)) CountAs(right1[k], "only_right");
            answer["summary_by_type"] = byType.ToDictionary(t => t.Key, t => (object)t.Value);
            var first = Math.Max(1, from ?? 1);
            var last = Math.Max(first, to ?? first + PageSize - 1);
            if (first > changed.Count && changed.Count > 0)
                throw new UserError("from=" + first + " is past the end: " + changed.Count + " objects changed.");
            var firstPage = first == 1;
            var page = changed.Skip(first - 1).Take(last - first + 1).ToList();
            answer["changed_objects"] = page;
            var safetyProgram = OfflineSafety.Changed(left1, right1, k => kindOf[k] == Kind.Same ? 0 : kindOf[k] == Kind.TextsOnly ? 1 : 2);
            safetyProgram = apart.Safety(safetyProgram);
            if (safetyProgram != null)
            {
                var systemDbs = OfflineSafety.SystemBlockDbs(a, pa).Union(OfflineSafety.SystemBlockDbs(b, pb), StringComparer.OrdinalIgnoreCase)
                                             .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                if (systemDbs.Count > 0) safetyProgram = safetyProgram.Contains(". Compared by content") ? safetyProgram.Replace(". Compared by content", ". " + OfflineSafety.NotSeen(systemDbs) + ". Compared by content") : safetyProgram.TrimEnd('.') + ". " + OfflineSafety.NotSeen(systemDbs) + ".";
            }
            apart.AddTo(answer);
            if (safetyProgram != null) answer["safety_program"] = safetyProgram;
            else answer.Remove("safety_program");
            // a safety block that differs: said once, with the names (reviewer, 2026-12-17)
            var safetyDiffers = keys.Where(k => (left1[k].IsSafety || right1[k].IsSafety) && kindOf[k] != Kind.Same).Select(k => left1[k].Name)
                                    .Concat(left1.Keys.Except(right1.Keys).Where(k => left1[k].IsSafety).Select(k => left1[k].Name))
                                    .Concat(right1.Keys.Except(left1.Keys).Where(k => right1[k].IsSafety).Select(k => right1[k].Name))
                                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            if (safetyDiffers.Count > 0)
                answer["safety"] = safetyDiffers.Count + (safetyDiffers.Count == 1 ? " safety block differs (" : " safety blocks differ (") + string.Join(", ", safetyDiffers.Take(10)) + (safetyDiffers.Count > 10 ? ", …" : "") +
                                   (safetyDiffers.Count == 1 ? "): it is " : "): each is ") + OfflineExports.SafetyBlock + " " + OfflineExports.SafetyNote;
            if (firstPage && textsOnly.Count > 0) answer["texts_only_objects"] = textsOnly.Take(MaxNames).ToList();
            if (firstPage && onlyLeft.Count > 0) answer["only_left_names"] = onlyLeft.Take(MaxNames).ToList();
            if (firstPage && onlyRight.Count > 0) answer["only_right_names"] = onlyRight.Take(MaxNames).ToList();
            // tags and data type members one by one, grouped by table: for two mirror PLCs they matter as much as the blocks
            // (reviewer, 2026-12-17). Tags are paired by name across tables, so a tag moved to another table is "moved".
            bool Differs(string k) => !left1.ContainsKey(k) || !right1.ContainsKey(k) || kindOf[k] == Kind.Changed;
            if (firstPage && left1.Keys.Union(right1.Keys).Any(k => k.StartsWith("t|", StringComparison.Ordinal) && Differs(k)))
            {
                SafetyUse Use()
                {
                    var use = new SafetyUse();
                    try
                    {
                        use.Add(a, pa, left1.Values);
                        use.Add(b, pb, right1.Values);
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Warn("Which tags the safety program uses could not be read: " + e.Message); }
                    return use;
                }
                var (tables, count, failSafe) = TagChanges(left1.Values.Where(i => i.IsTagTable), right1.Values.Where(i => i.IsTagTable), Use);
                if (count > 0)
                {
                    answer["tag_changes_count"] = count;
                    answer["tag_changes"] = tables;
                }
                if (failSafe.Count > 0)
                {
                    var names = failSafe.Values.SelectMany(n => n).ToList();
                    answer["tag_changes_fail_safe"] = names.Count + (names.Count == 1 ? " tag change touches" : " tag changes touch") + " fail-safe I/O (" +
                        string.Join(", ", names.Take(10)) + (names.Count > 10 ? ", …" : "") + "): the safety program uses the tag or its address. Check the " +
                        "fail-safe module's F-address and wiring in TIA Portal; the hardware configuration is not in an export.";
                    // the headline too: "not changed" over two moved F-inputs was wrong (Project A's export, a copy, 2026-12-21)
                    if (answer.TryGetValue("safety_program", out var program) && program is string said)
                    {
                        var but = ". But " + names.Count + (names.Count == 1 ? " tag change touches" : " tag changes touch") + " the fail-safe I/O the safety program uses (" +
                                  string.Join(", ", names.Take(5)) + (names.Count > 5 ? ", …" : "") + "), listed first";
                        var at = new[] { ". Not seen by this compare", ". Compared by content" }.Select(s => said.IndexOf(s, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
                        answer["safety_program"] = at < 0 ? said.TrimEnd('.') + but + "." : said.Substring(0, at) + but + said.Substring(at);
                    }
                    // the app: such a table counts with the safety changes, and says which tags
                    foreach (var row in objects ?? new List<Row>())
                        if (row.Type == "TagTable" && failSafe.TryGetValue(row.Name, out var tags))
                        {
                            row.Safety = true;
                            row.Summary = (row.Summary == null ? "" : row.Summary + "; ") + (tags.Count == 1 ? "fail-safe I/O: " : tags.Count + " on fail-safe I/O: ") + string.Join(", ", tags.Take(5)) + (tags.Count > 5 ? ", …" : "");
                        }
                }
            }
            var types = !firstPage ? new List<string>() : keys.Where(k => k.StartsWith("d|", StringComparison.Ordinal) && left1[k].Type == "PlcStruct" && right1[k].Type == "PlcStruct" && Differs(k)).ToList();
            if (types.Count > 0)
            {
                var members = new Dictionary<string, object>();
                foreach (var k in types.Take(MaxTypes))
                {
                    var lines = MemberLines(left1[k].FullPath, right1[k].FullPath);
                    if (lines.Count > 0) members[left1[k].Name] = lines.Count > MaxLinesEach ? lines.Take(MaxLinesEach).Concat(new[] { "… " + (lines.Count - MaxLinesEach) + " more: offline_compare with name='" + left1[k].Name + "'" }).ToList() : lines;
                }
                if (members.Count > 0) answer["data_type_changes"] = members;
                if (types.Count > MaxTypes) answer["data_type_changes_left_out"] = (types.Count - MaxTypes) + " more data types differ; offline_compare with name=... shows each.";
            }
            // DB start values, grouped by DB: on mirror lines the code is the same and the values differ (reviewer, 2026-12-17)
            var dbs = !firstPage ? new List<string>() : keys.Where(k => (left1[k].Type == "GlobalDB" || left1[k].Type == "InstanceDB") && right1[k].Type == left1[k].Type && kindOf[k] == Kind.Changed).ToList();
            if (dbs.Count > 0)
            {
                var values = new Dictionary<string, object>();
                var count = 0;
                foreach (var k in dbs)
                {
                    List<string> lines;
                    try { lines = StartValueLines(left1[k].FullPath, right1[k].FullPath); }
                    catch (Exception e) when (!(e is OutOfMemoryException)) { lines = new List<string> { "could not be read: " + PlainWords.Why(e) }; }
                    if (lines.Count == 0) continue;
                    count++;
                    if (values.Count < MaxTypes)
                        values[left1[k].Name] = lines.Count > MaxLinesEach ? lines.Take(MaxLinesEach).Concat(new[] { "… " + (lines.Count - MaxLinesEach) + " more: offline_compare with name='" + left1[k].Name + "'" }).ToList() : lines;
                }
                if (count > 0)
                {
                    answer["start_value_changes"] = values;
                    if (count > values.Count) answer["start_value_changes_left_out"] = (count - values.Count) + " more DBs have other start values; offline_compare with name=... shows each.";
                }
            }
            // library links hold no code: say in one short part which versions differ and how much uses each (reviewer, 2026-12-17)
            bool IsLink(string k) => (left1.TryGetValue(k, out var l) && l.IsLibraryLink) || (right1.TryGetValue(k, out var r) && r.IsLibraryLink);
            var linkKeys = !firstPage ? new List<string>() : left1.Keys.Union(right1.Keys).Where(k => IsLink(k) && Differs(k)).ToList();
            if (linkKeys.Count > 0)
            {
                string Version(OfflineItem i) => i == null ? "not there" : !i.IsLibraryLink ? "not a library link" : Guid8(i.VersionGuid);
                var rows = linkKeys.Select(k =>
                {
                    left1.TryGetValue(k, out var x);
                    right1.TryGetValue(k, out var y);
                    var row = new Dictionary<string, object> { ["name"] = (x ?? y).Name, ["type"] = (y ?? x).Type, ["left"] = Version(x), ["right"] = Version(y) };
                    if (x != null && y != null && x.IsLibraryLink && y.IsLibraryLink && !string.Equals(x.TypeGuid, y.TypeGuid, StringComparison.OrdinalIgnoreCase))
                        row["note"] = "another library type of the same name";
                    row["used_by"] = y != null ? OfflineExports.UsedBy(b, pb, y.Name) : OfflineExports.UsedBy(a, pa, x.Name);
                    return row;
                }).OrderBy(r => (string)r["name"], StringComparer.OrdinalIgnoreCase).ToList();
                var versions = rows.Count(r => !((string)r["left"]).StartsWith("not ", StringComparison.Ordinal) && !((string)r["right"]).StartsWith("not ", StringComparison.Ordinal));
                answer["library_versions_summary"] = rows.Count + " library links differ: " + versions + " in version, " + (rows.Count - versions) +
                                                     " on one side only. 'used_by' counts the objects of the PLC that call or use each (on the right, or the left when only there).";
                answer["library_versions"] = rows.Take(MaxLinks).ToList();
                if (rows.Count > MaxLinks) answer["library_versions_left_out"] = (rows.Count - MaxLinks) + " more are not listed.";
            }
            if (brief && firstPage) return OfflineIncomplete.Put(Brief(answer, left1, right1, keys.Where(k => kindOf[k] == Kind.Changed).ToList(), codeOnly, watch), incomplete);
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            // under the size limit: the other parts give way first, the least needed first, until the changed objects have half of the
            // answer; then fewer of those. (The page was cut first: 1 of 235 changed objects of two real PLCs, 2026-12-22)
            var partsLeftOut = new List<string>();
            foreach (var part in new[] { "library_versions", "data_type_changes", "start_value_changes", "tag_changes", "only_right_names", "only_left_names", "texts_only_objects" })
            {
                var all = Mcp.McpServer.AnswerChars(answer);
                if (all <= Tia.PlcOps.MaxListChars || all - Mcp.McpServer.AnswerChars(page) <= Tia.PlcOps.MaxListChars / 2) break;
                if (answer.Remove(part)) partsLeftOut.Add(part);
            }
            Tia.PlcOps.FitAnswer(answer, page);
            if (partsLeftOut.Count > 0)
                answer["parts_left_out"] = string.Join(", ", partsLeftOut) + " left out to keep the answer short: their counts are above, and offline_compare with name=... shows one object.";
            if (first > 1 || first - 1 + page.Count < changed.Count)
            {
                answer["page"] = "changed objects " + (page.Count == 0 ? "none" : first + "–" + (first + page.Count - 1)) + " of " + changed.Count +
                                 (firstPage ? "" : "; the lists of names, tags, data types and library versions are on the first page");
                if (first - 1 + page.Count < changed.Count) answer["next"] = "from=" + (first + page.Count) + " for the next page";
            }
            answer["hint"] = "offline_compare with name=... shows one object's differences" + (byName ? "" : "; match='name' pairs objects of the same name in different folders") + ".";
            return answer;
        }

        /// <summary>Two PLCs that differ in more objects are no list to read line by line; the rest keeps its summary.</summary>
        const int MaxChangesShown = 400;

        /// <summary>The first change in words, and how many more; null when it cannot be told.</summary>
        static string FirstChange(OfflineItem x, OfflineItem y, bool codeOnly)
        {
            try
            {
                var lines = Differences(x, y, codeOnly, Kind.Changed);
                if (lines.Count == 0) return null;
                var first = System.Text.RegularExpressions.Regex.Replace(lines[0], @"(^|: )call ""([^""]+)"" ([\w.\[\]]+): ", "$1$3 at the call of $2: ");
                return first + (lines.Count == 1 ? "" : " and " + (lines.Count - 1) + " more");
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { return null; }
        }

        const string OtherLanguage = "only comments or titles in a language the project is not edited in differ";

        /// <summary>Two versions of one object: null when they are the same, "texts only" (also a comment in SCL or STL code) or "changed", and the change.</summary>
        internal static (string state, string change) Difference(OfflineItem x, OfflineItem y)
        {
            var (kind, summary) = CompareSafely(x, y, true);
            return kind == Kind.Same ? (null, null) : kind == Kind.TextsOnly ? ("texts only", null) : ("changed", (x.IsLibraryLink || y.IsLibraryLink ? null : FirstChange(x, y, true)) ?? summary);
        }

        static (Kind kind, string summary) CompareSafely(OfflineItem x, OfflineItem y, bool codeOnly)
        {
            try { return CompareItems(x, y, codeOnly); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { return (Kind.Changed, "could not be compared: " + PlainWords.Why(e)); }
        }

        static readonly System.Text.RegularExpressions.Regex ExportHeader = new System.Text.RegularExpressions.Regex(
            @"<DocumentInfo>.*?</DocumentInfo>|<Engineering [^>]*/>", System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.Compiled);

        static (Kind kind, string summary) CompareItems(OfflineItem x, OfflineItem y, bool codeOnly = false)
        {
            if (x.IsLibraryLink || y.IsLibraryLink)
            {
                if (!(x.IsLibraryLink && y.IsLibraryLink)) return (Kind.Changed, "a library link on one side, the object itself on the other");
                return string.Equals(x.VersionGuid, y.VersionGuid, StringComparison.OrdinalIgnoreCase) && string.Equals(x.TypeGuid, y.TypeGuid, StringComparison.OrdinalIgnoreCase)
                    ? (Kind.Same, null)
                    : (Kind.Changed, string.Equals(x.TypeGuid, y.TypeGuid, StringComparison.OrdinalIgnoreCase)
                        ? "library version differs (" + Short(x.VersionGuid) + " / " + Short(y.VersionGuid) + ")"
                        : "another library type (" + Short(x.TypeGuid) + " / " + Short(y.TypeGuid) + ")");
            }
            if (!string.Equals(Path.GetExtension(x.FullPath), Path.GetExtension(y.FullPath), StringComparison.OrdinalIgnoreCase))
                return (Kind.Changed, "exported differently (" + Path.GetExtension(x.FullPath) + " / " + Path.GetExtension(y.FullPath) + ")");
            if (OfflineExport.ReadBytes(x.FullPath).SequenceEqual(OfflineExport.ReadBytes(y.FullPath))) return (Kind.Same, null);
            // a new export of the same object differs only in its header (when and with what it was exported): text, without parsing
            if (!x.Lines.HasValue && ExportHeader.Replace(OfflineExport.ReadText(x.FullPath), "") == ExportHeader.Replace(OfflineExport.ReadText(y.FullPath), ""))
                return (Kind.Same, null);
            if (x.Lines.HasValue)
            {
                var (sx, sy) = (OfflineExport.ReadText(x.FullPath), OfflineExport.ReadText(y.FullPath));
                var lines = codeOnly ? Viewer.BlockDiff.Lines(CodeOf(sx).text, CodeOf(sy).text).Count(l => l.kind != Viewer.DiffKind.Same)
                                     : Viewer.BlockDiff.Lines(sx, sy).Count(l => l.kind != Viewer.DiffKind.Same);
                if (lines == 0) return sx == sy || !codeOnly ? (Kind.Same, null) : (Kind.TextsOnly, null);
                return (Kind.Changed, lines + (lines == 1 ? " line" : " lines") + (codeOnly ? " of code" : "") + (lines == 1 ? " differs" : " differ"));
            }
            var (docX, docY) = (Load(x.FullPath), Load(y.FullPath));
            var headerLeftOut = LeaveOutVersionDetails(docX, docY);
            var dx = Canonical(docX, x.TextLanguage);
            var dy = Canonical(docY, y.TextLanguage);
            if (dx.code == dy.code && dx.all == dy.all) return (Kind.Same, headerLeftOut ? HeaderLeftOut : null);
            // a comment changed in a language the project is not edited in: no change here, but said (reviewer, 2026-12-20)
            if (dx.code == dy.code && dx.shown != null && dx.shown == dy.shown) return (Kind.Same, OtherLanguage);
            if (dx.code == dy.code) return (Kind.TextsOnly, null);
            if (x.IsTagTable) return (Kind.Changed, TagSummary(TagLines(x, y)));
            var bx = Viewer.SimaticMl.Parse(OfflineExport.ReadText(x.FullPath), x.TextLanguage);
            var by = Viewer.SimaticMl.Parse(OfflineExport.ReadText(y.FullPath), y.TextLanguage);
            var diff = Viewer.BlockDiff.Compare(bx, by);
            diff.Properties.Clear();        // author, family and version are among the attributes, or left out on purpose
            var attributes = AttributeLines(x.FullPath, y.FullPath);
            // code_only: STL / SCL networks whose code is the same apart from comments and blank lines
            if (codeOnly && Viewer.BlockDiff.IsCode(bx) && Viewer.BlockDiff.IsCode(by) && diff.Interface.Count == 0 && attributes.Count == 0 &&
                CodeNetworkLines(bx, by, diff, true).All(l => l.StartsWith(CommentsOnly, StringComparison.Ordinal)))
                return (Kind.TextsOnly, null);
            var summary = diff.Any ? diff.Summary : null;
            // GRAPH: in steps and transitions, not "3 elements changed" (reviewer, 2026-12-17)
            if (bx.Graph != null && by.Graph != null)
            {
                var graph = GraphChanges(bx, by, diff);
                var own = OwnInterface(diff).Count;
                if (graph.Count > 0)
                    summary = string.Join(", ", graph.GroupBy(g => g.what).Select(g => g.Count() + " " + g.Key.Replace("{s}", g.Count() == 1 ? "" : "s"))) +
                              (own > 0 ? ", interface: " + own + (own == 1 ? " change" : " changes") : "");
            }
            if (attributes.Count > 0) summary = (summary == null ? "" : summary + "; ") + string.Join("; ", attributes.Take(3));
            if (headerLeftOut && summary != null) summary += "; " + HeaderLeftOut;
            return (Kind.Changed, summary ?? "the two files differ in a detail that is not shown here (the app's compare draws both)");
        }

        static string Short(string guid) => string.IsNullOrEmpty(guid) ? "?" : guid.Length > 4 ? guid.Substring(0, 4) + "…" : guid;

        static XDocument Load(string path)
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreWhitespace = true, IgnoreComments = true, CloseInput = true };
            using (var reader = XmlReader.Create(OfflineExport.OpenShared(path), settings)) return XDocument.Load(reader);
        }

        /// <summary>
        /// The file without what every export changes (when and by what it was exported, the element IDs): all of it, and the
        /// code alone, without comments and titles (a translation alone is not a code change).
        /// </summary>
        /// <summary>How a call shows and prefills a parameter. V20 wrote 223 of these flags for one PLC and V21 1,174, with empty lists beside them;
        /// the flags for access from an HMI were the same in both, so those still count.</summary>
        static readonly HashSet<string> PinDisplay = new HashSet<string>(StringComparer.Ordinal) { "S7_HiddenAssignment", "S7_PredefinedAssignment", "S7_ShowAssignmentIfParamsNotIdentical" };

        const string HeaderLeftOut = "author, family and version are only in the older TIA Portal's export (not counted as a change)";

        /// <summary>Takes out of both files what only the TIA Portal version makes different. One PLC of 936 objects, exported from V20
        /// and, upgraded, from V21 (2026-12-20): V21 wrote no author, family and version for 101 of the 122 code blocks that had them,
        /// always all three and never another value, and many more flags for the pins of calls (<see cref="PinDisplay"/>). True when the author, family and version
        /// were left out: the files do not say why they are missing, so the answer names those blocks.</summary>
        static bool LeaveOutVersionDetails(XDocument x, XDocument y)
        {
            int Version(XDocument d) => int.TryParse((d.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Engineering")?.Attribute("version")?.Value ?? "").TrimStart('V').Split('.')[0], out var v) ? v : 0;
            var (vx, vy) = (Version(x), Version(y));
            if (vx == 0 || vy == 0 || vx == vy) return false;
            foreach (var d in new[] { x, y })
            {
                d.Descendants().Where(e => PinDisplay.Contains((string)e.Attribute("Name") ?? "") && (string)e.Attribute("SystemDefined") == "true").ToList().ForEach(e => e.Remove());
                d.Descendants().Where(e => e.Name.LocalName == "AttributeList" && !e.HasElements && !e.HasAttributes).ToList().ForEach(e => e.Remove());
            }
            List<XElement> Header(XDocument d) =>
                d.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal))
                 ?.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList")
                 ?.Elements().Where(e => e.Name.LocalName == "HeaderAuthor" || e.Name.LocalName == "HeaderFamily" || e.Name.LocalName == "HeaderVersion").ToList() ?? new List<XElement>();
            var (older, newer) = vx < vy ? (Header(x), Header(y)) : (Header(y), Header(x));
            if (older.Count == 0 || newer.Count > 0) return false;
            older.ForEach(e => e.Remove());
            return true;
        }

        static (string all, string shown, string code) Canonical(XDocument doc, string culture)
        {
            doc.Root?.Elements().Where(e => e.Name.LocalName == "DocumentInfo" || e.Name.LocalName == "Engineering").ToList().ForEach(e => e.Remove());
            foreach (var e in doc.Descendants())
            {
                e.Attribute("ID")?.Remove();
                // the version of the file format (".../Graph/v5" from V20, "/v6" from V21) is no difference of the block
                e.Attributes().Where(a => a.IsNamespaceDeclaration).ToList().ForEach(a => a.Remove());
                e.Name = e.Name.LocalName;
            }
            // SCL code: the same source written into V20 and V21 (2026-12-18) came back with other layout: V20 drops a line's
            // indentation and breaks a long call over two lines, V21 keeps both and numbers more elements (UId). Blanks and
            // line breaks never change SCL code (text in 'strings' is a constant value, kept), and UIds are only references
            // between parts in LAD/FBD, so in SCL all three are left out.
            foreach (var st in doc.Descendants().Where(e => e.Name.LocalName == "StructuredText").ToList())
            {
                foreach (var e in st.Descendants()) e.Attribute("UId")?.Remove();
                st.Descendants().Where(e => e.Name.LocalName == "Blank" || e.Name.LocalName == "NewLine").ToList().ForEach(e => e.Remove());
            }
            var all = doc.ToString(SaveOptions.DisableFormatting);
            string shown = null;
            if (culture != null)
            {
                doc.Descendants().Where(e => Viewer.SimaticMl.CultureOf(e) is string c && !string.Equals(c, culture, StringComparison.OrdinalIgnoreCase)).ToList().ForEach(e => e.Remove());
                shown = doc.ToString(SaveOptions.DisableFormatting);
            }
            doc.Descendants().Where(e => e.Name.LocalName == "MultilingualText" || e.Name.LocalName == "Comment" || e.Name.LocalName == "LineComment")
               .ToList().ForEach(e => { if (e.Parent != null) e.Remove(); });
            return (all, shown, doc.ToString(SaveOptions.DisableFormatting));
        }

        /// <summary>The block attributes that differ (number, memory layout, ...), outside the interface and the code.</summary>
        static List<string> AttributeLines(string left, string right)
        {
            var (docLeft, docRight) = (Load(left), Load(right));
            LeaveOutVersionDetails(docLeft, docRight);
            Dictionary<string, string> Attributes(XDocument doc)
            {
                var sw = doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.", StringComparison.Ordinal));
                var list = sw?.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList");
                return list?.Elements().Where(e => e.Name.LocalName != "Interface" && !e.HasElements)
                           .GroupBy(e => e.Name.LocalName).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal)
                       ?? new Dictionary<string, string>();
            }
            var a = Attributes(docLeft);
            var b = Attributes(docRight);
            return a.Keys.Union(b.Keys).OrderBy(k => k, StringComparer.Ordinal)
                    .Where(k => !(a.TryGetValue(k, out var va) && b.TryGetValue(k, out var vb) && va == vb))
                    .Select(k => k + ": " + (a.TryGetValue(k, out var l) ? l : "(none)") + " → " + (b.TryGetValue(k, out var r) ? r : "(none)")).ToList();
        }

        const int MaxLinks = 50, MaxNames = 100;
        static string Guid8(string guid) => string.IsNullOrEmpty(guid) ? "?" : guid.Length > 8 ? guid.Substring(0, 8) : guid;

        const int MaxTagLines = 150, MaxTypes = 10, MaxLinesEach = 10;

        sealed class TagInfo { public string Table, Name, Type, Address, Value, Comment; }

        static List<TagInfo> TagInfos(string path, string table, string culture = null) =>
            Viewer.SimaticMl.PutFirst(Load(path), culture).Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcTag" || e.Name.LocalName == "SW.Tags.PlcUserConstant").Select(t =>
            {
                var list = t.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList");
                string A(string n) => list?.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value;
                return new TagInfo
                {
                    Table = table, Name = A("Name") ?? "?", Type = A("DataTypeName"), Address = A("LogicalAddress"), Value = A("Value"),
                    Comment = t.Descendants().Where(e => e.Name.LocalName == "Text").Select(e => e.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)),
                };
            }).ToList();

        /// <summary>The tags and constants of an exported tag table, by name, as the app's tag grid takes them; null when the file is no tag table.</summary>
        internal static List<Dictionary<string, object>> TagRows(string path) =>
            Load(path).Root?.Elements().Any(e => e.Name.LocalName == "SW.Tags.PlcTagTable") != true ? null
                : TagInfos(path, "", OfflineExport.LanguageFor(path)).OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(t => new Dictionary<string, object> { ["name"] = t.Name, ["data_type"] = t.Type, ["address"] = t.Address ?? t.Value, ["comment"] = t.Comment }).ToList();

        /// <summary>A tag table as text, one tag a line, to compare line by line; null when the file is no tag table.</summary>
        internal static string TagText(string path)
        {
            var rows = TagRows(path);
            return rows == null ? null : string.Join("\n", rows.Select(r => (r["name"] + ": " + r["data_type"] + " " + r["address"]).TrimEnd() + (r["comment"] == null ? "" : "   // " + r["comment"])));
        }

        static string Describe(TagInfo t) => ((t.Type + " " + (t.Address ?? t.Value)).Trim() + (t.Comment == null ? "" : " // " + t.Comment)).Trim();

        /// <summary>What differs in one tag: "Bool → Int", "%I4.0 → %I5.0", "value 10 → 12", the comment; null when nothing.</summary>
        static string TagChange(TagInfo a, TagInfo b)
        {
            var parts = new List<string>();
            if (a.Type != b.Type) parts.Add((a.Type ?? "?") + " → " + (b.Type ?? "?"));
            if (a.Address != b.Address) parts.Add((a.Address ?? "no address") + " → " + (b.Address ?? "no address"));
            if (a.Value != b.Value) parts.Add("value " + (a.Value ?? "none") + " → " + (b.Value ?? "none"));
            if (a.Comment != b.Comment) parts.Add("comment \"" + a.Comment + "\" → \"" + b.Comment + "\"");
            return parts.Count == 0 ? null : string.Join("; ", parts);
        }

        /// <summary>The mark of a tag change that touches fail-safe I/O; the brief and the app put such lines with the safety changes.</summary>
        internal const string FailSafeMark = " (fail-safe I/O: ";

        /// <summary>
        /// What the exported safety blocks use: tag names and absolute addresses. An export says nowhere which I/O is fail-safe (that is
        /// in the hardware configuration), but the safety program reads and writes only fail-safe I/O and its own DBs, so a tag it
        /// uses, or an address one of its tags has, is fail-safe I/O. Built only when a tag table differs: it reads every block.
        /// </summary>
        sealed class SafetyUse
        {
            public readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);       // tag → a block using it
            public readonly Dictionary<string, string> Addresses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // %I4.0 → how it is used

            public void Add(OfflineExport export, string plc, IEnumerable<OfflineItem> items)
            {
                var safety = new HashSet<string>(items.Where(i => i.IsSafety).Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
                if (safety.Count == 0) return;
                foreach (var u in OfflineExports.AllUsages(export, plc).Where(u => u.Block != null && safety.Contains(u.Block) && !string.IsNullOrEmpty(u.Operand)))
                {
                    var operand = u.Operand.Trim();
                    if (operand.StartsWith("%", StringComparison.Ordinal)) { if (!Addresses.ContainsKey(operand)) Addresses[operand] = "used directly by " + u.Block; }
                    else if (operand.StartsWith("\"", StringComparison.Ordinal) && operand.IndexOf('"', 1) is int end && end > 1)
                    {
                        var tag = operand.Substring(1, end - 1);
                        if (!Names.ContainsKey(tag)) Names[tag] = u.Block;
                    }
                }
            }

            /// <summary>Why a change of this tag touches fail-safe I/O, or null.</summary>
            public string Why(TagInfo x, TagInfo y)
            {
                var name = (x ?? y).Name;
                if (Names.TryGetValue(name, out var block)) return "the safety program uses this tag, in " + block;
                foreach (var address in new[] { x?.Address, y?.Address }.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.OrdinalIgnoreCase))
                    if (Addresses.TryGetValue(address.Trim(), out var how)) return address + " is " + how;
                return null;
            }

            /// <summary>The addresses of the tags the safety program uses, from both sides' tag tables.</summary>
            public void AddAddressesOf(IEnumerable<TagInfo> tags)
            {
                foreach (var t in tags)
                    if (!string.IsNullOrEmpty(t.Address) && Names.TryGetValue(t.Name, out var block) && !Addresses.ContainsKey(t.Address.Trim()))
                        Addresses[t.Address.Trim()] = "the address of \"" + t.Name + "\", which the safety program uses in " + block;
            }
        }

        /// <summary>
        /// Every tag added, removed, moved to another table or changed, grouped by table (the right side's table); a change that
        /// touches fail-safe I/O carries <see cref="FailSafeMark"/> and comes first, in its table and among the tables (reviewer, 2026-12-21).
        /// </summary>
        static (Dictionary<string, object> tables, int count, Dictionary<string, List<string>> failSafe) TagChanges(IEnumerable<OfflineItem> left, IEnumerable<OfflineItem> right, Func<SafetyUse> safetyUse = null)
        {
            List<TagInfo> Infos(IEnumerable<OfflineItem> side) => side.SelectMany(i => TagInfos(i.FullPath, i.Name, i.TextLanguage)).ToList();
            Dictionary<string, TagInfo> All(List<TagInfo> infos) => infos.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var (la, lb) = (Infos(left), Infos(right));
            var a = All(la);
            var b = All(lb);
            var changes = new List<(string table, string line, string failSafe)>();
            SafetyUse use = null;
            foreach (var name in a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                a.TryGetValue(name, out var x);
                b.TryGetValue(name, out var y);
                string table, line;
                if (y == null) (table, line) = (x.Table, x.Name + " only on the left: " + Describe(x));
                else if (x == null) (table, line) = (y.Table, y.Name + " only on the right: " + Describe(y));
                else
                {
                    var change = TagChange(x, y);
                    if (!string.Equals(x.Table, y.Table, StringComparison.OrdinalIgnoreCase))
                        change = "moved from table '" + x.Table + "'" + (change == null ? "" : "; " + change);
                    if (change == null) continue;
                    (table, line) = (y.Table, y.Name + ": " + change);
                }
                if (use == null && safetyUse != null)
                {
                    use = safetyUse() ?? new SafetyUse();
                    use.AddAddressesOf(la.Concat(lb));
                }
                changes.Add((table, line, use?.Why(x, y)));
            }
            var failSafe = changes.Where(c => c.failSafe != null).GroupBy(c => c.table, StringComparer.OrdinalIgnoreCase)
                                  .ToDictionary(g => g.Key, g => g.Select(c => c.line.Substring(0, c.line.IndexOf(c.line.Contains(" only on the ") ? " only on the " : ": ", StringComparison.Ordinal))).ToList(), StringComparer.OrdinalIgnoreCase);
            var groups = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var count = 0;
            foreach (var c in changes.OrderBy(c => c.failSafe == null ? 1 : 0).ThenBy(c => failSafe.ContainsKey(c.table) ? 0 : 1).ThenBy(c => c.table, StringComparer.OrdinalIgnoreCase))
            {
                if (count++ >= MaxTagLines) continue;
                if (!groups.TryGetValue(c.table, out var lines)) groups[c.table] = lines = new List<string>();
                lines.Add(c.failSafe == null ? c.line : c.line + FailSafeMark + c.failSafe + ")");
            }
            // the tables with a fail-safe change first, then by name; in each, the fail-safe changes first
            var tables = groups.OrderBy(g => failSafe.ContainsKey(g.Key) ? 0 : 1).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                               .ToDictionary(g => g.Key, g => (object)g.Value.OrderBy(l => l.Contains(FailSafeMark) ? 0 : 1).ToList());
            if (count > MaxTagLines) tables["…"] = new List<string> { (count - MaxTagLines) + " more tag changes left out; offline_compare with name='<table>' lists one table's." };
            return (tables, count, failSafe);
        }

        /// <summary>A data type's members, by path ("cfg.ramp"), with type and start value.</summary>
        static Dictionary<string, string> Members(string path) =>
            Load(path).Descendants().Where(e => e.Name.LocalName == "Member").Select(m =>
            (
                path: string.Join(".", m.AncestorsAndSelf().Where(x => x.Name.LocalName == "Member").Reverse().Select(x => (string)x.Attribute("Name"))),
                text: (string)m.Attribute("Datatype") + (m.Elements().FirstOrDefault(x => x.Name.LocalName == "StartValue") is XElement start ? " := " + start.Value : "")
            )).GroupBy(p => p.path).ToDictionary(g => g.Key, g => g.First().text, StringComparer.Ordinal);

        /// <summary>
        /// "How are the instances of X set?" (reviewer, 2026-12-17: 15 bypass instances of one library FB in one safety area):
        /// every instance DB of a block, and per DB the start values that differ from the most common value of that member, so
        /// an odd one out stands out. A member without a start value of its own counts as "(the block's default)".
        /// </summary>
        public static Dictionary<string, object> Instances(string exportName, string plcName, string name, int? limit)
        {
            var answer = InstancesOf(exportName, plcName, name, limit);
            var export = OfflineExports.FindOrOpen(exportName);
            return OfflineIncomplete.Put(answer, OfflineIncomplete.Line(export, OfflineExports.ResolvePlc(export, plcName)));
        }

        static Dictionary<string, object> InstancesOf(string exportName, string plcName, string name, int? limit)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new UserError("'name' must name a function block (or a library block) whose instance DBs to compare.");
            var export = OfflineExports.FindOrOpen(exportName);
            var plc = OfflineExports.ResolvePlc(export, plcName);
            var wanted = name.Trim().Trim('"');
            var items = export.Items.Where(i => i.Plc == plc).ToList();
            var block = items.FirstOrDefault(i => string.Equals(i.Name, wanted, StringComparison.OrdinalIgnoreCase) && i.InstanceOf == null && !i.IsTagTable);
            var dbs = items.Where(i => string.Equals(i.InstanceOf, wanted, StringComparison.OrdinalIgnoreCase)).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var answer = new Dictionary<string, object>
            {
                ["block"] = block?.Name ?? wanted,
                ["export"] = export.Name + "/" + plc,
                ["instance_dbs"] = dbs.Count,
                ["read_only"] = "Read from the exported files, without TIA Portal.",
            };
            if (block?.IsLibraryLink == true) answer["library_link"] = "a library block: its code is not in the export, its instance DBs are.";
            if (dbs.Count == 0)
            {
                answer["result"] = block == null ? "No block '" + wanted + "' and no instance DB of it in " + plc + "." : "No instance DB of " + block.Name + " in " + plc + " (multi-instances inside other blocks are not listed).";
                return answer;
            }
            const string byDefault = "(the block's default)";
            var values = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var unreadable = new List<string>();
            foreach (var db in dbs)
            {
                try { values[db.Name] = StartValues(db.FullPath).ToDictionary(v => v.Key, v => v.Value.start ?? byDefault, StringComparer.Ordinal); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { unreadable.Add(db.Name + ": " + PlainWords.Why(e)); }
            }
            var members = values.Values.SelectMany(v => v.Keys).Distinct(StringComparer.Ordinal).ToList();
            var common = new Dictionary<string, string>(StringComparer.Ordinal);
            var counts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var m in members)
            {
                var groups = values.Values.Select(v => v.TryGetValue(m, out var s) ? s : "(not in this DB)").GroupBy(s => s, StringComparer.Ordinal)
                                   .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
                if (groups.Count < 2) continue;
                common[m] = groups[0].Key;
                counts[m] = groups[0].Key + " in " + groups[0].Count() + " of " + values.Count;
            }
            var odd = new List<Dictionary<string, object>>();
            var alike = new List<string>();
            foreach (var db in values)
            {
                var differs = common.Keys.OrderBy(k => k, StringComparer.Ordinal)
                                    .Select(m => (m, value: db.Value.TryGetValue(m, out var s) ? s : "(not in this DB)"))
                                    .Where(x => x.value != common[x.m]).Select(x => x.m + ": " + x.value + " (most: " + common[x.m] + ")").ToList();
                if (differs.Count == 0) alike.Add(db.Key);
                else
                {
                    var row = new Dictionary<string, object> { ["db"] = db.Key };
                    var item = dbs.First(d => d.Name == db.Key);
                    if (item.Folder.Length > 0) row["folder"] = item.Folder;
                    row["differs"] = differs;
                    odd.Add(row);
                }
            }
            odd = odd.OrderBy(r => ((List<string>)r["differs"]).Count).ThenBy(r => (string)r["db"], StringComparer.OrdinalIgnoreCase).ToList();
            answer["result"] = common.Count == 0
                ? "All " + values.Count + " instance DBs have the same start values."
                : odd.Count + " of " + values.Count + " instance DBs differ from the most common values in " + common.Count + (common.Count == 1 ? " member" : " members") + " (fewest differences first: an odd one out comes first).";
            if (counts.Count > 0) answer["most_common"] = counts;
            var max = limit ?? 50;
            answer["instances_that_differ"] = odd.Take(max).ToList();
            if (odd.Count > max) answer["left_out"] = (odd.Count - max) + " more instance DBs differ: pass limit=N.";
            if (alike.Count > 0) answer["with_the_most_common_values"] = alike.Count <= 30 ? (object)alike : alike.Count;
            if (unreadable.Count > 0) answer["unreadable"] = unreadable;
            if (block?.IsSafety == true || dbs.Any(d => d.IsSafety)) answer["safety"] = OfflineExports.SafetyBlock + " " + OfflineExports.SafetyNote;
            if (limit == null) Tia.PlcOps.FitAnswer(answer, (List<Dictionary<string, object>>)answer["instances_that_differ"]);
            return answer;
        }

        /// <summary>In the line that explains why a DB's values differ; not a change of its own.</summary>
        internal const string NoStartValues = " DB has no start values of its own";
        const int BriefLines = 30;
        const int BriefObjects = 200;

        /// <summary>
        /// "What changed, most important first" (reviewer, 2026-12-17): two versions of one PLC in a short summary for the shift,
        /// at most 30 lines: safety first, then logic (networks, outputs, interlocks, objects added or removed, tag addresses),
        /// then timers, constants and start values, then structure (interface, data types, library versions, attributes), and
        /// comments last; with "and N more" and how to see all.
        /// </summary>
        static Dictionary<string, object> Brief(Dictionary<string, object> full, Dictionary<string, OfflineItem> left, Dictionary<string, OfflineItem> right,
                                                List<string> changedKeys, bool codeOnly, Stopwatch watch)
        {
            var lines = new List<(int rank, string text)>();
            string[] heads = { "safety", "logic", "values", "structure", "comments" };
            int Rank(string line, bool safety)
            {
                if (safety) return 0;
                if (System.Text.RegularExpressions.Regex.IsMatch(line, @"title or comment|comments or blank lines|comments or titles")) return 4;
                if (System.Text.RegularExpressions.Regex.IsMatch(line, @"\bT#|S5T#|\bPT\b|\bPV\b|start value|: -?\d+(\.\d+)? → -?\d+(\.\d+)?$|\(the block's default\)")) return 2;
                if (line.StartsWith("interface", StringComparison.Ordinal) || line.Contains(" interface ") || line.StartsWith("the block's", StringComparison.Ordinal)) return 3;
                return line.Contains("network") || line.Contains("line ") || line.Contains("step ") || line.Contains("transition ") ? 1 : 3;
            }
            var detailed = 0;
            foreach (var k in changedKeys.OrderBy(k => left[k].IsSafety || right[k].IsSafety ? 0 : 1).ThenBy(k => left[k].Name, StringComparer.OrdinalIgnoreCase))
            {
                var x = left[k];
                var y = right[k];
                if (x.IsTagTable || x.IsLibraryLink || (x.Type == "PlcStruct" && y.Type == "PlcStruct")) continue;   // in the tag, library and data type parts below
                var safety = x.IsSafety || y.IsSafety;
                if (detailed++ >= BriefObjects) { lines.Add((safety ? 0 : 1, x.Name + ": changed (not read for this summary: offline_compare with name='" + x.Name + "')")); continue; }
                List<string> found;
                try
                {
                    // SCL: a comment changed is a comment, not a line of logic
                    var one = Detail(new Dictionary<string, object> { ["left"] = full["left"], ["right"] = full["right"] }, left, right, x.Name, codeOnly || x.Lines.HasValue);
                    found = one.TryGetValue("differences", out var d) && d is List<string> l && l.Count > 0 ? l : new List<string> { (string)(one.TryGetValue("summary", out var s) ? s : "changed") };
                }
                catch (Exception e) when (!(e is OutOfMemoryException)) { found = new List<string> { "could not be read: " + PlainWords.Why(e) }; }
                var isDb = x.Type == "GlobalDB" || x.Type == "InstanceDB";
                // a DB's start values come once, from start_value_changes; its members added or removed stay
                var values = full.TryGetValue("start_value_changes", out var sv) && sv is System.Collections.IDictionary byDb && byDb.Contains(x.Name);
                if (isDb && values) found = found.Where(l => !(l.StartsWith("safety block, ", StringComparison.Ordinal) ? l.Substring(14) : l).StartsWith("interface", StringComparison.Ordinal) || l.Contains("(new)") || l.Contains("(removed)")).ToList();
                found = found.Select(l => l.Replace(" (left out: code_only)", "")).ToList();
                foreach (var line in found)
                    lines.Add((isDb && !safety ? Math.Max(Rank(line, false), 2) == 2 ? 2 : Rank(line, false) : Rank(line, safety), x.Name + ": " + line));
            }
            foreach (var name in Strings(full, "only_left_names")) lines.Add((left.Values.Any(i => i.Name == name && i.IsSafety) ? 0 : 1, name + ": only on the left (removed)"));
            foreach (var name in Strings(full, "only_right_names")) lines.Add((right.Values.Any(i => i.Name == name && i.IsSafety) ? 0 : 1, name + ": only on the right (added)"));
            foreach (var line in Flatten(full, "tag_changes")) lines.Add((line.Contains(FailSafeMark) ? 0 : 1, "tag " + line));      // fail-safe I/O with the safety changes (reviewer, 2026-12-21)
            // an F-DB's start value is a change to the safety program: it comes first, under safety (2026-12-21, a shift report)
            foreach (var line in Flatten(full, "start_value_changes"))
            {
                var db = line.Substring(0, Math.Max(0, line.IndexOf(": ", StringComparison.Ordinal)));
                lines.Add((left.Values.Concat(right.Values).Any(i => i.IsSafety && string.Equals(i.Name, db, StringComparison.OrdinalIgnoreCase)) ? 0 : 2, line));
            }
            foreach (var line in Flatten(full, "data_type_changes")) lines.Add((3, "data type " + line));
            if (full.TryGetValue("library_versions_summary", out var lib)) lines.Add((3, "library versions: " + lib));
            var texts = Strings(full, "texts_only_objects").ToList();
            if (texts.Count > 0)
            {
                var count = full["texts_only"] is int n ? n : texts.Count;
                lines.Add((4, (count == 1 ? "1 object differs" : count + " objects differ") + " only in comments or titles: " + string.Join(", ", texts.Take(10)) + (texts.Count > 10 ? ", …" : "")));
            }

            var ordered = lines.Select((l, i) => (l.rank, l.text, i)).OrderBy(l => l.rank).ThenBy(l => l.i).ToList();
            var (shown, told) = Spread(ordered.Select(l => (l.rank, l.text)).ToList(), heads.Length);
            var answer = new Dictionary<string, object>
            {
                ["left"] = full["left"],
                ["right"] = full["right"],
                ["safety_program"] = full.TryGetValue("safety_program", out var program) ? program : "no safety (F) block on either side",
                ["result"] = full["changed"] + " changed, " + full["texts_only"] + " only comments or titles, " + full["only_left"] + " only on the left, " +
                             full["only_right"] + " only on the right, " + full["same"] + " the same",
                ["most_important_first"] = shown.Select(l => heads[l.rank] + ": " + l.text).ToList(),
                ["read_only"] = full["read_only"],
            };
            if (full.TryGetValue("safety", out var safe)) answer["safety"] = safe;
            foreach (var key in new[] { "incomplete", "not_compared_count", "not_compared", "not_compared_note" })
                if (full.TryGetValue(key, out var gap)) answer[key] = gap;
            if (full.TryGetValue("rename", out var renamed)) answer["rename"] = renamed;
            int common = (int)full["same"] + (int)full["changed"] + (int)full["texts_only"], onlyLeft = (int)full["only_left"], onlyRight = (int)full["only_right"];
            if (common * 2 < Math.Min(common + onlyLeft, common + onlyRight))
                answer["different_plcs"] = "Only " + common + " objects are on both sides (" + onlyLeft + " only on the left, " + onlyRight + " only on the right): this looks like two " +
                                           "different PLCs, not two versions of one. For mirror lines whose names differ by a part, 'rename' pairs them; match='name' also pairs objects in different folders.";
            if (ordered.Count > told.Sum())
                answer["and_more"] = "and " + (ordered.Count - told.Sum()) + " more (" + string.Join(", ", ordered.GroupBy(l => l.rank).Where(g => g.Count() > told[g.Key]).Select(g => (g.Count() - told[g.Key]) + " " + heads[g.Key])) +
                                     "): offline_compare without brief lists every object, with name=... one object's differences.";
            // every single change, also the ones not listed; library links on one side only are among the objects added or removed
            int More(string text) => System.Text.RegularExpressions.Regex.Match(text, @": … (\d+) more: offline_compare") is var m && m.Success ? int.Parse(m.Groups[1].Value) : 1;
            var versions = lib == null ? 1 : int.Parse(System.Text.RegularExpressions.Regex.Match((string)lib, @": (\d+) in version").Groups[1].Value);
            answer["changes"] = ordered.Where(l => l.rank != 4 && !l.text.Contains(NoStartValues)).Sum(l => More(l.text)) + versions - 1;
            if (ordered.Count == 0) answer["most_important_first"] = new List<string> { "nothing changed" };
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return answer;
        }

        /// <summary>
        /// At most BriefLines of the lines, still most important first, but not all from one block (two real PLCs compared, 2026-12-18:
        /// 27 of the 30 lines were one safety block): three per object and "and N more", and room for each kind that has any.
        /// Also how many of the lines of each kind are told.
        /// </summary>
        static (List<(int rank, string text)> shown, int[] told) Spread(List<(int rank, string text)> lines, int ranks)
        {
            var told = new int[ranks];
            if (lines.Count <= BriefLines)
            {
                foreach (var l in lines) told[l.rank]++;
                return (lines, told);
            }
            string ObjectOf(string text)
            {
                if (text.StartsWith("tag ", StringComparison.Ordinal)) return "tags";
                var colon = text.IndexOf(": ", StringComparison.Ordinal);
                return colon < 0 ? text : text.Substring(0, colon);
            }
            const int each = 3;
            var byRank = Enumerable.Range(0, ranks).Select(r =>
                lines.Where(l => l.rank == r).GroupBy(l => ObjectOf(l.text)).SelectMany(g => g.Count() <= each + 1
                    ? g.Select(l => (l.text, real: true))
                    : g.Take(each).Select(l => (l.text, real: true)).Concat(new[] { (g.Key + ": and " + (g.Count() - each) + " more changes", false) })).ToList()).ToList();
            var shown = new List<(int, string)>();
            for (var r = 0; r < ranks; r++)
            {
                var keep = byRank.Skip(r + 1).Sum(l => Math.Min(l.Count, each + 1));          // for the kinds that follow
                foreach (var (text, real) in byRank[r].Take(Math.Max(0, BriefLines - shown.Count - keep)))
                {
                    shown.Add((r, text));
                    if (real) told[r]++;
                }
            }
            return (shown, told);
        }

        static IEnumerable<string> Strings(Dictionary<string, object> answer, string key) =>
            answer.TryGetValue(key, out var v) && v is IEnumerable<string> list ? list : Enumerable.Empty<string>();

        /// <summary>A part of the answer grouped by name ("Line_Data" → its lines) as "name: line" lines.</summary>
        static IEnumerable<string> Flatten(Dictionary<string, object> answer, string key)
        {
            if (!answer.TryGetValue(key, out var v) || !(v is System.Collections.IDictionary groups)) yield break;
            foreach (System.Collections.DictionaryEntry g in groups)
            {
                if (g.Value is string one) { yield return g.Key + ": " + one; continue; }
                if (!(g.Value is System.Collections.IEnumerable items)) continue;
                foreach (var item in items) yield return g.Key + ": " + item;
            }
        }

        /// <summary>A DB's members by path with their type and their own start value (null: none of its own).</summary>
        static Dictionary<string, (string type, string start)> StartValues(string path) =>
            Load(path).Descendants().Where(e => e.Name.LocalName == "Member").Select(m =>
            (
                path: string.Join(".", m.AncestorsAndSelf().Where(x => x.Name.LocalName == "Member").Reverse().Select(x => (string)x.Attribute("Name"))),
                type: (string)m.Attribute("Datatype"),
                start: m.Elements().FirstOrDefault(x => x.Name.LocalName == "StartValue")?.Value
            )).GroupBy(p => p.path).ToDictionary(g => g.Key, g => (g.First().type, g.First().start), StringComparer.Ordinal);

        /// <summary>
        /// The members of two DBs whose start value differs ("Speed: 100 → 120"; "(its type's default)" when a side has none of
        /// its own), and a line when one side has no start values of its own at all. Members added, removed or of another
        /// type are interface changes and stay in the summary.
        /// </summary>
        static List<string> StartValueLines(string left, string right)
        {
            var a = StartValues(left);
            var b = StartValues(right);
            const string none = "(its type's default)";
            var lines = new List<string>();
            foreach (var k in a.Keys.Intersect(b.Keys).OrderBy(k => k, StringComparer.Ordinal))
                if (a[k].type == b[k].type && a[k].start != b[k].start)
                    lines.Add(k + ": " + (a[k].start ?? none) + " → " + (b[k].start ?? none));
            if (lines.Count > 0)
            {
                if (a.Values.All(v => v.start == null)) lines.Add("the left DB has no start values of its own: every member starts with its type's default");
                if (b.Values.All(v => v.start == null)) lines.Add("the right DB has no start values of its own: every member starts with its type's default");
            }
            return lines;
        }

        static List<string> MemberLines(string left, string right)
        {
            var a = Members(left);
            var b = Members(right);
            var lines = new List<string>();
            foreach (var k in a.Keys.Union(b.Keys).OrderBy(k => k, StringComparer.Ordinal))
            {
                if (!b.ContainsKey(k)) lines.Add("member " + k + " only on the left: " + a[k]);
                else if (!a.ContainsKey(k)) lines.Add("member " + k + " only on the right: " + b[k]);
                else if (a[k] != b[k]) lines.Add("member " + k + ": " + a[k] + " → " + b[k]);
            }
            return lines;
        }

        static Dictionary<string, string> Tags(string path) =>
            Load(path).Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcTag" || e.Name.LocalName == "SW.Tags.PlcUserConstant").Select(t =>
            {
                var list = t.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList");
                string A(string n) => list?.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value;
                var comment = t.Descendants().Where(e => e.Name.LocalName == "Text").Select(e => e.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
                return (name: A("Name") ?? "?", text: (A("DataTypeName") + " " + (A("LogicalAddress") ?? A("Value"))).Trim() + (comment == null ? "" : " // " + comment));
            }).GroupBy(t => t.name).ToDictionary(g => g.Key, g => g.First().text, StringComparer.Ordinal);

        static List<string> TagLines(OfflineItem left, OfflineItem right)
        {
            var a = TagInfos(left.FullPath, "", left.TextLanguage).GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var b = TagInfos(right.FullPath, "", right.TextLanguage).GroupBy(t => t.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            var lines = new List<string>();
            foreach (var k in a.Keys.Union(b.Keys).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                if (!b.ContainsKey(k)) lines.Add("tag " + k + " only on the left: " + Describe(a[k]));
                else if (!a.ContainsKey(k)) lines.Add("tag " + k + " only on the right: " + Describe(b[k]));
                else if (TagChange(a[k], b[k]) is string change) lines.Add("tag " + k + ": " + change);
            }
            return lines;
        }

        static string TagSummary(List<string> lines) =>
            lines.Count == 0 ? "the two files differ in a detail that is not shown here (the app's compare draws both)" : lines.Count + (lines.Count == 1 ? " tag differs" : " tags differ");

        /// <summary>One object's differences.</summary>
        static Dictionary<string, object> Detail(Dictionary<string, object> answer, Dictionary<string, OfflineItem> left, Dictionary<string, OfflineItem> right, string name, bool codeOnly = false, OfflineExport.NameMap map = null)
        {
            OfflineItem Pick(Dictionary<string, OfflineItem> side) =>
                side.Values.FirstOrDefault(i => i.Name == name) ?? side.Values.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
            var x = Pick(left) ?? (map == null ? null : left.Values.FirstOrDefault(i => string.Equals(map.Apply(i.Name), name, StringComparison.OrdinalIgnoreCase)));
            var y = Pick(right) ?? (map == null ? null : right.Values.FirstOrDefault(i => x != null && string.Equals(i.Name, map.Apply(x.Name), StringComparison.OrdinalIgnoreCase)));
            answer["name"] = (x ?? y)?.Name ?? name;
            if ((x ?? y)?.IsSafety == true || y?.IsSafety == true) answer["safety"] = OfflineExports.SafetyBlock + " " + OfflineExports.SafetyNote;
            if (x == null && y == null) throw new UserError("No '" + name + "' on either side (" + answer["left"] + ", " + answer["right"] + ").");
            if (x == null || y == null)
            {
                answer["result"] = x == null ? "only on the right" : "only on the left";
                answer["source"] = (x ?? y).Source;
                return answer;
            }
            if (x.Folder != y.Folder) answer["folders"] = x.Folder + " / " + y.Folder;
            var (kind, summary) = CompareItems(x, y, codeOnly);
            answer["result"] = kind == Kind.Same ? "the same" : kind == Kind.TextsOnly ? "only comments or titles differ" : "changed";
            if (summary != null) answer["summary"] = summary;
            answer["sources"] = new[] { x.Source, y.Source };
            if (kind == Kind.Same || x.IsLibraryLink) return answer;

            var lines = Differences(x, y, codeOnly, kind);
            // each line of a safety block says so: a technician must not plan a change there (reviewer, 2026-12-17)
            if (x.IsSafety || y.IsSafety) lines = lines.Select(l => "safety block, " + l).ToList();
            if (lines.Count > MaxDetailLines)
            {
                answer["differences_left_out"] = (lines.Count - MaxDetailLines) + " more differences are not listed.";
                lines = lines.Take(MaxDetailLines).ToList();
            }
            answer["differences"] = lines;
            Tia.PlcOps.FitAnswer(answer, lines);
            return answer;
        }

        /// <summary>What differs between two objects, one line each.</summary>
        static List<string> Differences(OfflineItem x, OfflineItem y, bool codeOnly, Kind kind)
        {
            List<string> lines;
            if (x.Lines.HasValue) lines = SclLines(OfflineExport.ReadText(x.FullPath), OfflineExport.ReadText(y.FullPath), codeOnly);
            else if (x.IsTagTable) lines = TagLines(x, y);
            else
            {
                var bx = Viewer.SimaticMl.Parse(OfflineExport.ReadText(x.FullPath), x.TextLanguage);
                var by = Viewer.SimaticMl.Parse(OfflineExport.ReadText(y.FullPath), y.TextLanguage);
                var diff = Viewer.BlockDiff.Compare(bx, by);
                if (bx.Graph != null && by.Graph != null)
                    lines = GraphChanges(bx, by, diff).Select(g => g.line)
                                .Concat(OwnInterface(diff).Select(i => "interface " + i.Section + " " + i.Path + ": " + (i.Before ?? "(new)") + " → " + (i.After ?? "(removed)"))).ToList();
                else if (Viewer.BlockDiff.IsCode(bx) && Viewer.BlockDiff.IsCode(by))
                    lines = CodeNetworkLines(bx, by, diff, codeOnly);
                else
                    lines = Tia.NetworkEdit.ChangeLines(diff, " only on the left", " only on the right", "the app's compare draws it", bx, by);
                if (diff.HeaderChanged) lines.Add("the block's title or comment differs");
                lines.AddRange(AttributeLines(x.FullPath, y.FullPath));
                if (kind == Kind.TextsOnly && lines.Count == 0) lines.Add("comments or titles of networks or members differ (texts only, no code)");
            }
            return lines;
        }

        /// <summary>The lines of two SCL sources that differ, with their numbers on each side.</summary>
        /// <summary>
        /// A GRAPH block's interface changes without the step and transition structures TIA Portal keeps for each step
        /// (G7_StepPlus, G7_TransitionPlus): a renamed step gave 10 such lines, all saying the rename again.
        /// </summary>
        static List<Viewer.InterfaceChange> OwnInterface(Viewer.BlockDiff diff)
        {
            bool G7(string text) => text != null && text.TrimStart().StartsWith("G7_", StringComparison.Ordinal);
            var generated = new HashSet<string>(diff.Interface.Where(i => i.Path.IndexOf('.') < 0 && (G7(i.Before) || G7(i.After))).Select(i => i.Section + "|" + i.Path), StringComparer.Ordinal);
            return diff.Interface.Where(i => !generated.Contains(i.Section + "|" + (i.Path.IndexOf('.') < 0 ? i.Path : i.Path.Substring(0, i.Path.IndexOf('.'))))).ToList();
        }

        /// <summary>
        /// What changed, for the app's compare view: the lines Claude gets, each with its row in the drawing (from 1, the place in
        /// diff.Parts; 0: no row). Without the interface (the view lists it) and empty for code (compared line by line there).
        /// </summary>
        internal static List<(string line, int row)> Words(Viewer.BlockDocument before, Viewer.BlockDocument after, Viewer.BlockDiff diff)
        {
            if (before == null || after == null || Viewer.BlockDiff.IsCode(before) && Viewer.BlockDiff.IsCode(after)) return new List<(string, int)>();
            var lines = before.Graph != null && after.Graph != null
                ? GraphChanges(before, after, diff).Select(g => g.line.Replace(" (the app's compare draws it)", ""))
                : Tia.NetworkEdit.ChangeLines(diff, " removed", " added", "it is marked below", before, after).Where(l => !l.StartsWith("interface ", StringComparison.Ordinal));
            return lines.Select(line =>
            {
                var at = System.Text.RegularExpressions.Regex.Match(line, @"^(?:sequence \d+ )?(network|step|transition) (\d+)");
                var key = at.Success ? char.ToUpperInvariant(at.Groups[1].Value[0]) + at.Groups[2].Value : null;
                var changed = diff.Parts.Where(p => p.Kind != Viewer.DiffKind.Same && key != null);
                // a removed network has its number in the older version, where another one can have it now
                var removed = line.EndsWith(" removed", StringComparison.Ordinal) || line.EndsWith(" only on the left", StringComparison.Ordinal);
                var part = changed.FirstOrDefault(p => removed ? p.Kind == Viewer.DiffKind.Removed && p.OldKey == key : p.NewKey == key);
                return (line, part == null ? 0 : diff.Parts.IndexOf(part) + 1);
            }).ToList();
        }

        /// <summary>
        /// Two GRAPH blocks, step by step and transition by transition (paired by sequence and number): only on one side,
        /// renamed, actions, times, next steps; a condition, interlock or supervision in the words of FbdChanges, else by its
        /// tags, else (no tag and no word differs) from the drawing compare.
        /// </summary>
        static List<(string what, string line)> GraphChanges(Viewer.BlockDocument left, Viewer.BlockDocument right, Viewer.BlockDiff diff)
        {
            Dictionary<string, (string title, Dictionary<string, List<string>> fields)> Outline(Viewer.GraphBlock g, bool steps)
            {
                var rows = new Dictionary<string, (string, Dictionary<string, List<string>>)>(StringComparer.Ordinal);
                foreach (var q in g.Sequences)
                {
                    var prefix = g.Sequences.Count > 1 ? "sequence " + q.Index + " " : "";
                    var stepNames = q.Steps.GroupBy(s => s.Number).ToDictionary(x => x.Key, x => x.Key + " " + x.First().Name);
                    var transitionNames = q.Transitions.GroupBy(t => t.Number).ToDictionary(x => x.Key, x => x.Key + " " + x.First().Name);
                    if (steps)
                        foreach (var s in q.Steps)
                            rows[q.Index + "|" + s.Number] = (prefix + "step " + s.Number, new Dictionary<string, List<string>>
                            {
                                ["name"] = new List<string> { s.Name ?? "" },
                                ["initial step"] = new List<string> { s.Init ? "yes" : "no" },
                                ["actions"] = s.Actions.Select(Tia.PlcOps.ActionText).Where(a => !string.IsNullOrWhiteSpace(a)).ToList(),
                                ["interlock tags"] = Tia.PlcOps.Uses(s.Interlocks),
                                ["supervision tags"] = Tia.PlcOps.Uses(s.Supervisions),
                                ["times"] = new List<string> { "maximum " + s.MaximumStepTime + ", warning " + s.WarningTime },
                                ["next"] = Tia.PlcOps.After(q, Viewer.GraphNodeKind.Step, s.Number, Viewer.GraphNodeKind.Transition, transitionNames),
                            });
                    else
                        foreach (var t in q.Transitions)
                            rows[q.Index + "|" + t.Number] = (prefix + "transition " + t.Number, new Dictionary<string, List<string>>
                            {
                                ["name"] = new List<string> { t.Name ?? "" },
                                ["condition tags"] = Tia.PlcOps.Uses(new[] { t.Condition }),
                                ["to"] = Tia.PlcOps.After(q, Viewer.GraphNodeKind.Transition, t.Number, Viewer.GraphNodeKind.Step, stepNames),
                            });
                }
                return rows;
            }
            // what changed inside a condition, like any LAD/FBD network (reviewer, 2026-12-18); null: say the tags instead
            List<string> Words(string key, string field)
            {
                List<Viewer.Network> Nets(Viewer.GraphBlock g)
                {
                    var at = key.Split('|');
                    var q = g.Sequences.First(s => s.Index.ToString() == at[0]);
                    if (field == "condition tags") return q.Transitions.Where(t => t.Number.ToString() == at[1]).Select(t => t.Condition).Take(1).ToList();
                    var step = q.Steps.First(s => s.Number.ToString() == at[1]);
                    return field == "interlock tags" ? step.Interlocks : field == "supervision tags" ? step.Supervisions : new List<Viewer.Network>();
                }
                var l = Nets(left.Graph);
                var r = Nets(right.Graph);
                if (l.Count != r.Count) return null;
                var words = l.Zip(r, (x, y) => Viewer.FbdChanges.Lines(x, y)).SelectMany(w => w).ToList();
                return words.Count > 0 ? words : null;
            }
            var found = new List<(string what, string line)>();
            var named = new HashSet<string>(StringComparer.Ordinal);
            foreach (var steps in new[] { true, false })
            {
                var kind = steps ? "step" : "transition";
                var a = Outline(left.Graph, steps);
                var b = Outline(right.Graph, steps);
                foreach (var key in a.Keys.Union(b.Keys).OrderBy(k => int.Parse(k.Split('|')[0])).ThenBy(k => int.Parse(k.Split('|')[1])))
                {
                    a.TryGetValue(key, out var x);
                    b.TryGetValue(key, out var y);
                    string Title(Dictionary<string, List<string>> f, string t) => t + " " + f["name"][0];
                    if (y.fields == null) { found.Add((kind + "{s} only on the left", Title(x.fields, x.title) + " only on the left")); continue; }
                    if (x.fields == null) { found.Add((kind + "{s} only on the right", Title(y.fields, y.title) + " only on the right")); continue; }
                    var parts = new List<string>();
                    foreach (var field in x.fields.Keys)
                    {
                        var before = x.fields[field];
                        var after = y.fields[field];
                        if (field.EndsWith(" tags", StringComparison.Ordinal) && Words(key, field) is List<string> words)
                        {
                            parts.Add(field.Substring(0, field.Length - 5) + ": " + string.Join("; ", words));
                            continue;
                        }
                        if (before.SequenceEqual(after)) continue;
                        if (field == "name" || field == "initial step" || field == "times") { parts.Add(field + " " + before[0] + " → " + after[0]); continue; }
                        var gone = before.Except(after).ToList();
                        var come = after.Except(before).ToList();
                        parts.Add(field + ": " + (gone.Count == 0 && come.Count == 0 ? "the order changed" :
                                  (gone.Count > 0 ? string.Join(", ", gone) : "(nothing)") + " → " + (come.Count > 0 ? string.Join(", ", come) : "(nothing)")));
                    }
                    // the same tags, but drawn differently (a negated contact, AND instead of OR): the drawing compare sees it
                    var section = (steps ? "S" : "T") + key.Split('|')[1];
                    if (parts.Count == 0 && diff.Parts.Any(p => p.Kind == Viewer.DiffKind.Changed && (p.NewKey == section || p.OldKey == section)))
                        parts.Add((steps ? "an action or condition" : "the condition") + " is drawn differently, with the same tags (the app's compare draws it)");
                    if (parts.Count == 0) continue;
                    named.Add(section);
                    found.Add((kind + "{s} changed", Title(y.fields, y.title) + ": " + string.Join("; ", parts)));
                }
            }
            if (diff.Parts.Any(p => p.Kind != Viewer.DiffKind.Same && ((p.NewKey ?? p.OldKey) == "PRE" || (p.NewKey ?? p.OldKey) == "POST")))
                found.Add(("permanent instruction part{s} changed", "the permanent instructions (before or after the sequence) changed"));
            return found;
        }

        /// <summary>Two code blocks (STL, or SCL exported as XML): the lines that differ in each network.</summary>
        const string CommentsOnly = "comments or blank lines differ";

        static List<string> CodeNetworkLines(Viewer.BlockDocument left, Viewer.BlockDocument right, Viewer.BlockDiff diff, bool codeOnly = false)
        {
            var lines = new List<string>();
            int Index(string key) => key != null && key.Length > 1 && key[0] == 'N' && int.TryParse(key.Substring(1), out var n) ? n : 0;
            foreach (var p in diff.Parts.Where(p => p.Kind != Viewer.DiffKind.Same))
            {
                if (p.Kind == Viewer.DiffKind.Added) { lines.Add("network " + Index(p.NewKey) + " only on the right"); continue; }
                if (p.Kind == Viewer.DiffKind.Removed) { lines.Add("network " + Index(p.OldKey) + " only on the left"); continue; }
                var a = left.Networks[Index(p.OldKey) - 1];
                var b = right.Networks[Index(p.NewKey) - 1];
                var where = "network " + Index(p.NewKey) + (Index(p.OldKey) != Index(p.NewKey) ? " (" + Index(p.OldKey) + " on the left)" : "");
                var scl = (a.Language ?? left.Language) == "SCL" && (b.Language ?? right.Language) == "SCL";
                var changed = scl ? SclNetworkLines(a.Text, b.Text, codeOnly) : SclLines(a.Text, b.Text, codeOnly);
                if (changed.Count == 1 && changed[0].StartsWith(CommentsOnly, StringComparison.Ordinal)) lines.Add(CommentsOnly + ": " + where);
                else if (changed.Count == 0) lines.Add(where + ": the title or comment differs");
                else lines.AddRange(changed.Select(l => where + ", " + l));
            }
            return lines;
        }

        /// <summary>
        /// The lines that differ in an SCL network. TIA Portal V20 breaks a long call over two lines and V21 does not: when fewer
        /// lines differ with each call on one line, those are given (with the number of the line a call starts on).
        /// </summary>
        static List<string> SclNetworkLines(string left, string right, bool codeOnly)
        {
            if (Viewer.BlockDiff.Squeeze(left) == Viewer.BlockDiff.Squeeze(right)) return new List<string>();
            var asWritten = SclLines(left, right, codeOnly);
            var oneLine = SclLines(left, right, codeOnly, unfold: true);
            return oneLine.Count > 0 && oneLine.Count < asWritten.Count ? oneLine : asWritten;
        }

        /// <summary>Each call on one line: a line break inside brackets becomes a blank (not after a // comment). The numbers are those of the first line.</summary>
        static (string text, List<int> numbers) Unfold(string text, List<int> numbers)
        {
            var result = new List<string>();
            var starts = new List<int>();
            var depth = 0;
            var comment = false;
            var lines = (text ?? "").Replace("\r", "").Split('\n');
            for (var n = 0; n < lines.Length; n++)
            {
                if (depth > 0 && !comment && result.Count > 0) result[result.Count - 1] += " " + lines[n].Trim();
                else { result.Add(lines[n]); starts.Add(numbers == null ? n + 1 : n < numbers.Count ? numbers[n] : n + 1); }
                comment = false;
                char quote = '\0';
                for (var i = 0; i < lines[n].Length; i++)
                {
                    var c = lines[n][i];
                    if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
                    if (c == '\'' || c == '"') quote = c;
                    else if (c == '/' && i + 1 < lines[n].Length && lines[n][i + 1] == '/') { comment = true; break; }
                    else if (c == '(') depth++;
                    else if (c == ')' && depth > 0) depth--;
                }
            }
            return (string.Join("\n", result), starts);
        }

        /// <summary>
        /// The lines of two SCL / STL sources that differ, with their numbers on each side. code_only: comments and blank
        /// lines are left out (the numbers stay those of the source), and one last line says when they differ too.
        /// </summary>
        static List<string> SclLines(string left, string right, bool codeOnly = false, bool unfold = false)
        {
            var result = new List<string>();
            var (a, an, ac) = codeOnly ? CodeOf(left ?? "") : (left, null, null);
            var (b, bn, bc) = codeOnly ? CodeOf(right ?? "") : (right, null, null);
            if (unfold) { (a, an) = Unfold(a, an); (b, bn) = Unfold(b, bn); }
            int l = 0, r = 0;
            string L() => (an == null ? l : an[l - 1]).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string R() => (bn == null ? r : bn[r - 1]).ToString(System.Globalization.CultureInfo.InvariantCulture);
            foreach (var (kind, before, after) in Viewer.BlockDiff.Lines(a, b))
            {
                if (kind == Viewer.DiffKind.Same) { l++; r++; continue; }
                if (kind == Viewer.DiffKind.Changed && before.Trim() == after.Trim()) { l++; r++; continue; }      // indentation only
                if (kind == Viewer.DiffKind.Changed) { l++; r++; result.Add("line " + L() + (L() == R() ? "" : " / " + R()) + ": " + before.Trim() + " → " + after.Trim()); }
                else if (kind == Viewer.DiffKind.Removed) { l++; result.Add("line " + L() + " only on the left: " + before.Trim()); }
                else { r++; result.Add("line " + R() + " only on the right: " + after.Trim()); }
            }
            if (codeOnly && ac != bc) result.Add(CommentsOnly + " (left out: code_only)");
            return result;
        }

        /// <summary>
        /// SCL / STL code without comments (// …, (* … *), /* … */; not inside 'strings' or "names") and without blank lines:
        /// the code lines, the number of each in the source, and the comments and blank lines (to say whether they differ).
        /// </summary>
        internal static (string text, List<int> numbers, string rest) CodeOf(string source)
        {
            var code = new List<string>();
            var numbers = new List<int>();
            var rest = new System.Text.StringBuilder();
            var lines = source.Replace("\r\n", "\n").Split('\n');
            string block = null;                                       // the end of the block comment we are in
            for (var n = 0; n < lines.Length; n++)
            {
                var line = lines[n];
                var kept = new System.Text.StringBuilder();
                char quote = '\0';
                for (var i = 0; i < line.Length; i++)
                {
                    if (block != null)
                    {
                        if (string.CompareOrdinal(line, i, block, 0, 2) == 0) { rest.Append(block); i++; block = null; }
                        else rest.Append(line[i]);
                        continue;
                    }
                    var c = line[i];
                    if (quote != '\0') { kept.Append(c); if (c == quote) quote = '\0'; continue; }
                    if (c == '\'' || c == '"') { quote = c; kept.Append(c); continue; }
                    var two = i + 1 < line.Length ? line.Substring(i, 2) : "";
                    if (two == "//") { rest.Append(line.Substring(i)); break; }
                    if (two == "(*") { block = "*)"; rest.Append(two); i++; continue; }
                    if (two == "/*") { block = "*/"; rest.Append(two); i++; continue; }
                    kept.Append(c);
                }
                rest.Append('\n');
                var text = kept.ToString().Trim();
                if (text.Length == 0) continue;
                code.Add(text);
                numbers.Add(n + 1);
            }
            return (string.Join("\n", code), numbers, rest.ToString());
        }
    }
}
