using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// Checks over a whole export, from the cross-reference it already has (reviewer, 2026-12-17). Each answer is a list to
    /// check, not a verdict: the export holds the PLC program only (no HMI, no hardware, no online values).
    /// </summary>
    internal static class OfflineChecks
    {
        public static Dictionary<string, object> Check(string exportName, string plcName, string what, int? limit, bool includeValues = false, string otherExport = null, string otherPlc = null, string operand = null, int? from = null)
        {
            var export = OfflineExports.FindOrOpen(exportName);
            var plc = OfflineExports.ResolvePlc(export, plcName);
            var answer = Run(export, plc, what, limit, includeValues, otherExport, otherPlc, operand, from);
            var line = OfflineIncomplete.Line(export, plc);
            if (string.IsNullOrWhiteSpace(otherExport) && string.IsNullOrWhiteSpace(otherPlc)) return OfflineIncomplete.Put(answer, line);
            var other = string.IsNullOrWhiteSpace(otherExport) ? export : OfflineExports.FindOrOpen(otherExport);
            var two = OfflineExports.ResolvePlc(other, string.IsNullOrWhiteSpace(otherPlc) && other.Plcs.Count > 1 ? plc : otherPlc);
            return OfflineIncomplete.Put(answer, line, OfflineIncomplete.Line(other, two));
        }

        static Dictionary<string, object> Run(OfflineExport export, string plc, string what, int? limit, bool includeValues, string otherExport, string otherPlc, string operand, int? from)
        {
            switch ((what ?? "").Trim().ToLowerInvariant())
            {
                case "written_twice": return OfflineTagNotes.Add(WrittenTwice(export, plc, limit, includeValues), export, plc);
                case "never_used": return OfflineTagNotes.Add(NeverUsed(export, plc, limit), export, plc);
                case "timers_and_limits": return OfflineLimits.Check(export, plc, limit, otherExport, otherPlc);
                case "graph": return OfflineGraphChecks.Check(export, plc, limit);
                case "why_off": return OfflineTagNotes.Add(OfflineWhyOff.Check(export, plc, operand), export, plc);
                case "call_tree": return OfflineCallTree.Check(export, plc, limit, from);
                case "safety": return OfflineSafety.Check(export, plc, limit);
                case "interlocks": return OfflineInterlocks.Check(export, plc, limit);
                case "odd_logic": return OddLogic(export, plc, limit);
                case "built_alike": return OfflineAlike.Check(export, plc, limit);
                case "all": return All(export, plc);
                default:
                    throw new UserError("'what' must be 'written_twice' (an output or memory written in more than one place) , 'never_used' " +
                                        "(tags, blocks, DBs and data types the PLC program does not use), 'timers_and_limits' (timer presets and " +
                                        "compared constants per block), 'graph' (GRAPH sequence checks), 'why_off' (what an output needs to be on), 'call_tree' (which OB calls which block), 'safety' (the safety program at a glance), 'interlocks' (interlock, release and bypass inputs wired to TRUE or FALSE), 'odd_logic' (six kinds of odd code, such as an output that is set and nowhere reset) or 'all' (every check in one short answer); got '" + what + "'.");
            }
        }

        /// <summary>One kind of finding: its head with the number, why it matters, and all its findings.</summary>
        internal sealed class Group
        {
            public string Head, Why, See;
            public List<string> Rows = new List<string>();
            /// <summary>How many what='all' shows; the app shows all.</summary>
            public int Room;
        }

        /// <summary>
        /// Every check, in the owner's order (2026-12-23): fixed interlocks of safety blocks, other fixed interlocks, written in more
        /// than one place, GRAPH, then the kinds that are no findings, and what is never used last.
        /// </summary>
        internal static List<Group> Groups(OfflineExport export, string plc)
        {
            var groups = new List<Group>();
            string Number(int n) => n == 0 ? "none" : n.ToString();

            // interlocks and bypasses wired to a constant, and open ones that stand out (the others only counted)
            var inputs = OfflineInterlocks.Find(export, plc).found;
            var wired = inputs.Where(x => x.Listed).ToList();
            List<string> Lines(bool safety) => wired.Where(x => x.Block.IsSafety == safety).Select(x => x.Block.Name + (safety ? " (safety)" : "") + ", " + x.Text).ToList();
            var (safe, others) = (Lines(true), Lines(false));
            groups.Add(new Group { Head = "safety blocks with an interlock, release or bypass input wired to TRUE or FALSE: " + Number(safe.Count), Rows = safe, Room = 8, See = "what='interlocks'",
                Why = "A safety interlock fixed to TRUE never stops the machine. Check each one with the person responsible for safety." });
            groups.Add(new Group { Head = "interlock, release, enable or bypass inputs wired to TRUE or FALSE: " + Number(others.Count), Rows = others, Room = 5, See = "what='interlocks'",
                Why = "An interlock fixed to TRUE never blocks. Check that this is on purpose." });
            var open = inputs.Where(x => x.Text == null && !x.Own).ToList();
            var quiet = open.Count(x => x.LeftOut);
            var openRows = open.Where(x => x.OpenToCheck).Select(x => x.Block.Name + (x.Block.IsSafety ? " (safety)" : "") + ", " + x.OpenText).ToList();
            groups.Add(new Group { Head = "interlock, release, enable or bypass inputs not wired, though most calls wire them or they keep TRUE: " + Number(openRows.Count) +
                                          (open.Count > openRows.Count ? " (" + (open.Count - openRows.Count) + " more left open" + (quiet > 0 ? "; " + quiet + " of them not named because the calls that wire the input do not change it, as far as the export shows: an HMI or another PLC can" : "") +
                                           "). offline_check what='interlocks' lists them." : ""), Rows = openRows, Room = 5, See = "what='interlocks'",
                Why = "An input nobody wired keeps its start value. Check that this is on purpose." });

            // the last write wins: a real fault on a machine
            var twice = WrittenTwice(export, plc, int.MaxValue, false);
            var twiceRows = ((List<Dictionary<string, object>>)twice["written_twice"])
                .Select(r => r["operand"] + ": " + string.Join("; ", ((List<string>)r["places"]).Take(3)) + (((List<string>)r["places"]).Count > 3 ? "; …" : "")).ToList();
            groups.Add(new Group { Head = "written in more than one place: " + Number(twiceRows.Count), Rows = twiceRows, Room = 8, See = "what='written_twice'",
                Why = "The last write in the cycle wins, so the other one may have no effect. Check which one should." });

            // GRAPH: steps that never start or never end, constant transitions (steps with no actions only counted)
            var graph = OfflineGraphChecks.Check(export, plc, int.MaxValue);
            var graphRows = new List<string>();
            var idle = 0;
            if (graph.TryGetValue("by_block", out var gb) && gb is Dictionary<string, object> byBlock)
                foreach (var b in byBlock)
                    foreach (var line in (List<string>)b.Value)
                        if (line.Contains("steps with no actions")) idle += line.Substring(line.IndexOf(':') + 1).Split(',').Length;
                        else graphRows.Add(b.Key + ": " + line);
            if (!((string)graph["result"]).StartsWith("No GRAPH", StringComparison.Ordinal))
                groups.Add(new Group { Head = "GRAPH sequences: " + (graphRows.Count == 0 ? "no step or transition that cannot work" : graphRows.Count + " findings") +
                                              (idle > 0 ? " (" + idle + " steps with no actions, fine for waiting steps)" : ""), Rows = graphRows, Room = 5, See = "what='graph'",
                    Why = "A step with no way in never runs, and one with no way out stops the sequence there." });

            var (odd, cannotTell) = OfflineLimits.Odd(export, plc);
            groups.Add(new Group { Head = "odd logic (" + OfflineOddLogic.Checks + "): " + Number(odd.Count), // one block with the same thing 16 times (three real PLCs, 2026-12-29) must not hide the others
                Rows = odd.GroupBy(o => o.Kind + "|" + o.Block).SelectMany(g => g.Select((o, i) => (o, i))).OrderBy(x => x.i).Select(x => x.o.ToString()).ToList(), Room = 8, See = "what='odd_logic'",
                Why = "A list to check: each of these can be on purpose." });

            var alike = OfflineAlike.Find(export, plc);
            if (alike.Groups.Count > 0)
            {
                var differs = alike.Ranked().Select(d => d.ToString()).ToList();
                groups.Add(new Group { Head = "blocks built alike (" + alike.Groups.Count + (alike.Groups.Count == 1 ? " group" : " groups") + "), where one differs: " + Number(differs.Count), Rows = differs, Room = 5, See = "what='built_alike'",
                    Why = "It differs from its sisters, which can be on purpose. ‹own› stands for the block's own name." });
            }

            // timers and limits: values, not faults; counted here
            var limits = OfflineLimits.Check(export, plc, int.MaxValue, null, null);
            groups.Add(new Group { Head = "timers and limits: " + limits["result"] + " offline_check what='timers_and_limits' lists them; with other_plc or other_export two lines side by side." });

            var never = NeverUsed(export, plc, int.MaxValue);
            var counts = (Dictionary<string, object>)never["counts"];
            var names = (Dictionary<string, object>)never["never_used"];
            var neverRows = new List<string>();
            foreach (var key in new[] { "blocks", "dbs", "data_types", "tags" })
                if (names.TryGetValue(key, out var unused)) neverRows.AddRange(((List<string>)unused).Select(n => key.TrimEnd('s').Replace("data_type", "data type").Replace("db", "DB") + " " + n));
            groups.Add(new Group { Head = "never used by the PLC program: " + string.Join(", ", counts.Select(c => c.Key.Replace("_", " ").Replace("dbs", "DBs") + " " + c.Value)), Rows = neverRows, Room = 5, See = "what='never_used'",
                Why = "Not used by the PLC program does not mean not needed: an HMI or another PLC may use it." });
            return groups;
        }

        static Dictionary<string, object> OddLogic(OfflineExport export, string plc, int? limit)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (found, cannotTell) = OfflineLimits.Odd(export, plc);
            var max = limit ?? 100;
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "odd_logic",
                ["result"] = found.Count == 0 ? "Nothing found by the " + OfflineOddLogic.Checks + "." : found.Count + (found.Count == 1 ? " place" : " places") + " to check; each can be on purpose.",
                ["by_kind"] = found.GroupBy(f => f.Kind).ToDictionary(g => g.Key, g => (object)g.Take(max).Select(f => f.ToString()).Concat(g.Count() > max ? new[] { "… " + (g.Count() - max) + " more (limit=N)" } : new string[0]).ToList()),
                ["read_only"] = "Read from the exported files, without TIA Portal.",
            };
            if (cannotTell > 0) answer["cannot_tell"] = cannotTell + " bits are only set in this export; the HMI, a write of the whole word or DB, or a called block may reset them: not listed.";
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            if (limit == null) Tia.PlcOps.FitAnswer(answer, new List<Dictionary<string, object>>());
            return answer;
        }

        /// <summary>
        /// Every check in one answer (reviewer, 2026-12-18): Groups, most important first, at most about 40 lines, each check with
        /// "and N more" and how to see all of it.
        /// </summary>
        static Dictionary<string, object> All(OfflineExport export, string plc)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var lines = new List<string>();
            var more = new List<string>();
            foreach (var group in Groups(export, plc))
            {
                lines.Add(group.Head);
                foreach (var row in group.Rows.Take(group.Room)) lines.Add("  " + row);
                if (group.Rows.Count <= group.Room) continue;
                lines.Add("  … and " + (group.Rows.Count - group.Room) + " more: offline_check " + group.See);
                if (!more.Contains(group.See)) more.Add(group.See);
            }

            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "all",
                ["most_important_first"] = lines,
                ["not_in_export"] = "Writes and uses by the HMI, other PLCs and online access, and the insides of library blocks, are not in an export.",
                ["read_only"] = "Read from the exported files, without TIA Portal.",
            };
            if (more.Count > 0) answer["see_all"] = "offline_check with " + string.Join(", ", more) + " lists all of each.";
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return answer;
        }

        /// <summary>Outputs, memory, global DB members and addresses: what two blocks can both write. A block's own locals (#…) are
        /// its own, and temporaries are written in many networks on purpose (a real PLC: 1,399 of 1,525 rows were locals).</summary>
        static bool IsGlobal(string operand) => !string.IsNullOrEmpty(operand) && (operand[0] == '"' || operand[0] == '%');

        const string NotInExport = "\"Never used\" means not used by the PLC program in this export: the HMI, the hardware configuration, " +
                                   "other PLCs, online access and the insides of library blocks (only links in the export) are not in it.";

        /// <summary>
        /// "What is never used" (reviewer, 2026-12-17): tags no block uses (by name or by address), blocks nothing calls (OBs
        /// apart: the PLC calls them), DBs nothing reads or writes, data types nothing declares; grouped and counted. A name used
        /// only by its own object (a block calling itself, a DB's own members) does not count as used.
        /// </summary>
        static Dictionary<string, object> NeverUsed(OfflineExport export, string plc, int? limit)
        {
            var usages = OfflineExports.AllUsages(export, plc);
            var users = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);     // "Name" → the objects using it
            var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in usages)
            {
                var op = (u.Operand ?? "").Trim();
                if (op.StartsWith("%", StringComparison.Ordinal)) { addresses.Add(op.Replace(" ", "")); continue; }
                if (!op.StartsWith("\"", StringComparison.Ordinal)) continue;
                var end = op.IndexOf('"', 1);
                if (end <= 1) continue;
                var root = op.Substring(1, end - 1);
                if (!users.TryGetValue(root, out var set)) users[root] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(u.Block ?? "");
            }
            bool Used(string name) => users.TryGetValue(name, out var by) && by.Any(b => !string.Equals(b, name, StringComparison.OrdinalIgnoreCase));

            var items = export.Items.Where(i => i.Plc == plc).ToList();
            var max = limit ?? 100;
            var groups = new Dictionary<string, object>();
            var counts = new Dictionary<string, object>();
            void Group(string key, List<string> names, int of)
            {
                counts[key] = names.Count + " of " + of;
                if (names.Count == 0) return;
                groups[key] = names.Count <= max ? (object)names : names.Take(max).Concat(new[] { "… " + (names.Count - max) + " more (limit=N)" }).ToList();
            }

            // tags: by name, or by address (an STL or absolute use)
            var tags = new List<string>();
            var tagCount = 0;
            foreach (var table in items.Where(i => i.IsTagTable && !i.IsLibraryLink))
            {
                System.Xml.Linq.XDocument doc;
                try { doc = OfflineExport.LoadXml(table.FullPath); } catch (Exception e) when (!(e is OutOfMemoryException)) { continue; }
                foreach (var t in doc.Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcTag"))
                {
                    var list = t.Elements().FirstOrDefault(x => x.Name.LocalName == "AttributeList");
                    var name = list?.Elements().FirstOrDefault(x => x.Name.LocalName == "Name")?.Value;
                    var address = list?.Elements().FirstOrDefault(x => x.Name.LocalName == "LogicalAddress")?.Value?.Replace(" ", "");
                    if (string.IsNullOrEmpty(name)) continue;
                    tagCount++;
                    if (users.ContainsKey(name) || (!string.IsNullOrEmpty(address) && addresses.Contains(address))) continue;
                    tags.Add(name + (string.IsNullOrEmpty(address) ? "" : " (" + address + ")") + ", " + table.Name);
                }
            }
            Group("tags", tags, tagCount);
            // safety blocks and F-DBs are called by the safety runtime group, which the export does not show as calls: apart
            // (on a real PLC all 14 "unused" blocks and DBs were safety ones)
            List<string> Unused(List<OfflineItem> of) => of.Where(i => !i.IsSafety && !Used(i.Name)).Select(Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            var blocks = items.Where(i => i.Type == "FB" || i.Type == "FC" || i.Type == OfflineItem.LibraryBlock).ToList();
            var dbs = items.Where(i => i.Type == "GlobalDB" || i.Type == "InstanceDB" || i.Type == "ArrayDB").ToList();
            var types = items.Where(i => i.Type == "PlcStruct" || i.Type == OfflineItem.LibraryType).ToList();
            var unusedBlocks = Unused(blocks);
            var unusedDbs = Unused(dbs);
            var unusedTypes = Unused(types);
            Group("blocks", unusedBlocks, blocks.Count(i => !i.IsSafety));
            Group("dbs", unusedDbs, dbs.Count(i => !i.IsSafety));
            Group("data_types", unusedTypes, types.Count(i => !i.IsSafety));
            var safety = blocks.Concat(dbs).Where(i => i.IsSafety && !Used(i.Name)).Select(Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();

            var total = tags.Count + unusedBlocks.Count + unusedDbs.Count + unusedTypes.Count;
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "never_used",
                ["result"] = total == 0 ? "Every tag, block, DB and data type is used by the PLC program." : total + " objects and tags are not used by the PLC program (counts: never used of all).",
                ["counts"] = counts,
                ["never_used"] = groups,
                ["not_in_export"] = NotInExport,
                ["read_only"] = "Read from the exported files, without TIA Portal.",
            };
            if (safety.Count > 0)
                answer["safety_not_called_here"] = new Dictionary<string, object>
                {
                    ["count"] = safety.Count,
                    ["names"] = safety.Take(max).ToList(),
                    ["note"] = "Safety blocks and F-DBs no block calls or uses in the export: the safety runtime group calls its main safety block, " +
                               "and F-DBs belong to it, which the export does not show; check them in TIA Portal, not counted above.",
                };
            var links = items.Count(i => i.Type == OfflineItem.LibraryBlock);
            if (links > 0) answer["library_blocks"] = links + " library blocks are only links: a tag or DB used only inside one shows as never used.";
            Tia.PlcOps.FitAnswer(answer, tags);
            return answer;
        }

        static string Name(OfflineItem i) => i.Name + (i.Folder.Length > 0 ? " (" + i.Folder + ")" : "") + (i.IsSafety ? " [safety]" : "");

        static readonly HashSet<string> SetOrReset = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Set coil", "Reset coil", "SR", "RS", "S", "R", "SetCoil", "ResetCoil", "STL S", "STL R" };

        /// <summary>
        /// "An output written in two places": a common real bug is a bit assigned in two networks or two blocks, so the last one
        /// wins. Every operand written (coil, assignment, a box's or call's output, SCL, STL) in more than one place, where a
        /// place is a network, a whole SCL block or a whole GRAPH block (IF/ELSE branches and step actions write one thing in
        /// several lines on purpose). Operands only set and reset are left out; an assignment and a set elsewhere are listed.
        /// </summary>
        static readonly System.Text.RegularExpressions.Regex ValueOutput = new System.Text.RegularExpressions.Regex(
            @"^(STL T|GRAPH action .*:=|.*\.(OUT\d*|CNT|RET_VAL|DEST))$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>A write that can only be a bit: a coil, set or reset, STL =, a GRAPH action that is not a copy.</summary>
        static readonly System.Text.RegularExpressions.Regex BitWrite = new System.Text.RegularExpressions.Regex(
            @"^(.*coil|Coil|STL [=SR]|SR|RS|S|R|SetCoil|ResetCoil|GRAPH action (?!.*:=).*)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>An array element chosen by a variable ("DB".FG[#idx].x): each call may point at another element (real PLC: 16 of 44 rows).</summary>
        static readonly System.Text.RegularExpressions.Regex VariableIndex = new System.Text.RegularExpressions.Regex(@"\[[^\]]*[^\d,\s\]][^\]]*\]");

        /// <summary>
        /// A block fill or move writes a whole area from its first element (FILL_BLK, FillBlockI, MOVE_BLK, BLKMOV): mostly a
        /// reset or a copy of an array, on purpose next to the element's own writes. Real PLC (2026-12-18): 3 of 17 rows.
        /// </summary>
        static readonly System.Text.RegularExpressions.Regex AreaWrite = new System.Text.RegularExpressions.Regex(
            @"^(U?FILL\w*|U?MOVE_BLK\w*|BLKMOV|SCATTER\w*|GATHER\w*)\.\w+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static Dictionary<string, object> WrittenTwice(OfflineExport export, string plc, int? limit, bool includeValues)
        {
            var usages = OfflineExports.AllUsages(export, plc);
            var writes = usages.Where(u => u.Access == "W" && IsGlobal(u.Operand)).ToList();
            // a write that keeps the old value: "A x; O y; = x" in STL or "x := x OR y" in SCL only adds conditions (real PLC,
            // 2026-12-18: three alarm FCs each OR their fault into one bit)
            var reads = new HashSet<string>(usages.Where(u => u.Access == "R" && (u.Context == "STL A" || u.Context == "STL O" || u.Context == "SCL") && IsGlobal(u.Operand))
                                                  .Select(u => u.Block + "\n" + u.Network + "\n" + u.Line + "\n" + u.Operand), StringComparer.Ordinal);
            bool Collects(Viewer.Usage w) => w.Context == "SCL"
                ? reads.Contains(w.Block + "\n" + w.Network + "\n" + w.Line + "\n" + w.Operand)
                : w.Context == "STL =" && Enumerable.Range(1, Math.Max(0, Math.Min(w.Line - 1, 30))).Any(back => reads.Contains(w.Block + "\n" + w.Network + "\n" + (w.Line - back) + "\n" + w.Operand));
            string Key(Viewer.Usage u) => u.Operand;
            string Place(Viewer.Usage u) => u.Block + (u.Place != null ? " (GRAPH)" : u.Network == 0 ? "" : ", network " + u.Network);
            bool IsSetOrReset(Viewer.Usage u) => (u.Context ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries).All(c => SetOrReset.Contains(c.Trim()));
            var rows = new List<(int places, Dictionary<string, object> row)>();
            var valuesOnly = 0;
            var indexed = 0;
            var areas = 0;
            var cleared = 0;
            var collected = 0;
            foreach (var all in writes.GroupBy(Key, StringComparer.Ordinal))
            {
                // set aside: a fill or move over an area, and a constant (CLR then =, := FALSE): a reset at the start of the cycle
                // before the real writes is how faults are collected (real PLC, 2026-12-18: 33 bits of one word, cleared in one
                // network and set or assigned in others). Left out when what remains is written in one place only.
                var area = all.Where(u => AreaWrite.IsMatch((u.Context ?? "").Trim())).ToList();
                var constant = all.Where(u => u.Value != null && !area.Contains(u)).ToList();
                var collecting = all.Where(u => !area.Contains(u) && !constant.Contains(u) && Collects(u)).ToList();
                var g = all.Except(area).Except(constant).Except(collecting).ToList();
                if (all.Select(Place).Distinct(StringComparer.Ordinal).Count() >= 2 && g.Select(Place).Distinct(StringComparer.Ordinal).Count() < 2)
                {
                    if (collecting.Count > 0) collected++; else if (constant.Count > 0) cleared++; else if (area.Count > 0) areas++;
                    continue;
                }
                // a word written by moves and arithmetic in several places is often on purpose (a step number set in each step):
                // on a real PLC 66 of 110 rows; they are counted, and listed with include_values=true
                // SCL and a block's output pin can be a bit or a word: a word move with no bit write makes it a word (real PLC: counters in SCL and STL T)
                var contexts = g.SelectMany(u => (u.Context ?? "").Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries)).Select(c => c.Trim()).ToList();
                var values = contexts.Any(c => ValueOutput.IsMatch(c)) && !contexts.Any(c => BitWrite.IsMatch(c));
                var plain = g.Where(u => !IsSetOrReset(u)).Select(Place).Distinct(StringComparer.Ordinal).ToList();
                var sr = g.Where(IsSetOrReset).Select(Place).Distinct(StringComparer.Ordinal).ToList();
                var places = plain.Union(sr, StringComparer.Ordinal).Count();
                if (!(plain.Count >= 2 || (plain.Count >= 1 && sr.Except(plain).Any()))) continue;
                if (values && !includeValues) { valuesOnly++; continue; }
                if (VariableIndex.IsMatch(all.Key) && !includeValues) { indexed++; continue; }
                var list = g.GroupBy(Place, StringComparer.Ordinal)
                            .Select(p => p.Key + " (" + string.Join(", ", p.Select(u => u.Context).Where(c => !string.IsNullOrEmpty(c)).Distinct()) + ")").ToList();
                var row = new Dictionary<string, object> { ["operand"] = g.First().Operand, ["places"] = list };
                if (sr.Count > 0) row["note"] = "assigned in " + plain.Count + (plain.Count == 1 ? " place" : " places") + " and also set or reset: the assignment wins where it runs last";
                rows.Add((places, row));
            }
            var ordered = rows.OrderByDescending(r => r.places).ThenBy(r => (string)r.row["operand"], StringComparer.OrdinalIgnoreCase).Select(r => r.row).ToList();
            var max = limit ?? 100;
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "written_twice",
                ["result"] = ordered.Count == 0
                    ? "No operand is written in more than one place (set/reset pairs and step actions of one GRAPH block left out)."
                    : ordered.Count + (ordered.Count == 1 ? " operand is" : " operands are") + " written in more than one place: check whether only one of them should write it (the last write in a cycle wins).",
                ["written_twice"] = ordered.Take(max).ToList(),
                ["not_counted"] = "Operands only set and reset (S/R pairs), several lines of one SCL block (IF/ELSE) and actions of one GRAPH block count as one place. " +
                                  "Writes by the HMI, by online values and inside library blocks (only links in the export) are not in the export.",
                ["read_only"] = "Read from the exported files, without TIA Portal.",
            };
            if (valuesOnly > 0)
                answer["values_left_out"] = valuesOnly + (valuesOnly == 1 ? " operand is" : " operands are") + " written in more than one place only by word moves, arithmetic and step-action copies " +
                                            "(MOVE, STL T, ADD …, \"A\".x := \"B\".y), often on purpose (a step number set in each step); include_values=true lists them.";
            if (indexed > 0)
                answer["indexed_left_out"] = indexed + (indexed == 1 ? " operand is" : " operands are") + " written at a place in an array that a variable chooses ([#idx], [\"Counter\"]): " +
                                             "each call may write another place, which the export cannot tell; include_values=true lists them.";
            if (collected > 0)
                answer["collected_left_out"] = collected + (collected == 1 ? " operand is" : " operands are") + " written in several places that each keep its old value " +
                                               "(STL A x, O …, = x; SCL x := x OR …): each place adds a condition, none overwrites another.";
            if (cleared > 0)
                answer["cleared_left_out"] = cleared + (cleared == 1 ? " operand is" : " operands are") + " written in one place and also given a constant elsewhere " +
                                             "(STL CLR or SET then =, := FALSE): mostly a reset at the start of the cycle before faults are collected, on purpose.";
            if (areas > 0)
                answer["area_writes_left_out"] = areas + (areas == 1 ? " operand is" : " operands are") + " written in one place and also by a block fill or move over an area " +
                                                  "(FILL_BLK, MOVE_BLK …), mostly a reset or copy of a whole array, on purpose.";
            if (ordered.Count > max) answer["left_out"] = (ordered.Count - max) + " more operands: pass limit=N.";
            if (limit == null) Tia.PlcOps.FitAnswer(answer, (List<Dictionary<string, object>>)answer["written_twice"]);
            return answer;
        }
    }
}
