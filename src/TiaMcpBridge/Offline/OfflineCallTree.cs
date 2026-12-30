using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// The call tree (reviewer, 2026-12-18): which OB calls which FB or FC, down to the last block, with each call's instance
    /// DB and whether a block is a library link or a safety block; cycles and blocks called from more than one OB named.
    /// </summary>
    internal static class OfflineCallTree
    {
        sealed class Edge
        {
            public string Callee;
            public string Instance;
        }

        public static Dictionary<string, object> Check(OfflineExport export, string plc, int? limit, int? from)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var items = export.Items.Where(i => i.Plc == plc).ToList();
            var blocks = items.Where(i => i.Type == "OB" || i.Type == "FB" || i.Type == "FC" || i.Type == OfflineItem.LibraryBlock)
                              .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var instanceOf = items.Where(i => i.Type == "InstanceDB" && !string.IsNullOrEmpty(i.InstanceOf))
                                  .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().InstanceOf, StringComparer.OrdinalIgnoreCase);
            var edges = Edges(export, plc, blocks, instanceOf);

            var lines = new List<string>();
            var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var reachedFrom = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var cycles = new List<string>();
            string Label(string name)
            {
                if (!blocks.TryGetValue(name, out var b)) return name;
                var kind = b.IsLibraryLink ? "library block" : b.Type + (string.IsNullOrEmpty(b.Number) ? "" : " " + b.Number);
                return name + " (" + kind + (b.IsSafety ? ", safety block" : "") + ")";
            }
            void Walk(string name, int depth, string ob, List<string> path)
            {
                foreach (var e in edges.TryGetValue(name, out var list) ? list : new List<Edge>())
                {
                    var line = new string(' ', depth * 2) + Label(e.Callee) + (e.Instance == null ? "" : ", instance " + e.Instance);
                    if (!reachedFrom.TryGetValue(e.Callee, out var obs)) reachedFrom[e.Callee] = obs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    obs.Add(ob);
                    if (path.Contains(e.Callee, StringComparer.OrdinalIgnoreCase))
                    {
                        lines.Add(line + "  (calls back: a cycle)");
                        cycles.Add(string.Join(" → ", path.SkipWhile(p => !string.Equals(p, e.Callee, StringComparison.OrdinalIgnoreCase)).Concat(new[] { e.Callee })));
                        continue;
                    }
                    var more = edges.TryGetValue(e.Callee, out var sub) && sub.Count > 0;
                    if (more && !expanded.Add(e.Callee)) { lines.Add(line + "  (its calls are shown above)"); MarkBelow(e.Callee, ob, new HashSet<string>(StringComparer.OrdinalIgnoreCase)); continue; }
                    lines.Add(line);
                    Walk(e.Callee, depth + 1, ob, path.Concat(new[] { e.Callee }).ToList());
                }
            }
            // a block shown above is also reached from this OB, and so is everything it calls
            void MarkBelow(string name, string ob, HashSet<string> seen)
            {
                if (!seen.Add(name)) return;
                foreach (var e in edges.TryGetValue(name, out var list) ? list : new List<Edge>())
                {
                    if (!reachedFrom.TryGetValue(e.Callee, out var obs)) reachedFrom[e.Callee] = obs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    obs.Add(ob);
                    MarkBelow(e.Callee, ob, seen);
                }
            }
            var obsInPlc = blocks.Values.Where(b => b.Type == "OB").OrderBy(b => int.TryParse(b.Number, out var n) ? n : int.MaxValue).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var ob in obsInPlc)
            {
                lines.Add(Label(ob.Name));
                Walk(ob.Name, 1, ob.Name, new List<string> { ob.Name });
            }
            // the safety program's main block is called by its F-runtime group, which an export does not hold as a call
            // (a real PLC: its whole safety part, 23 blocks, hidden without this)
            var calledAtAll = new HashSet<string>(edges.Values.SelectMany(l => l).Select(e => e.Callee), StringComparer.OrdinalIgnoreCase);
            var safetyRoots = blocks.Values.Where(b => b.Type != "OB" && b.IsSafety && !calledAtAll.Contains(b.Name) && edges.ContainsKey(b.Name))
                                    .OrderBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var root in safetyRoots)
            {
                lines.Add(Label(root.Name) + ": called by the safety runtime group (not in an export)");
                reachedFrom[root.Name] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "safety runtime" };
                Walk(root.Name, 1, "safety runtime", new List<string> { root.Name });
            }

            var max = limit ?? 200;
            var first = Math.Max(1, from ?? 1);
            if (first > lines.Count && lines.Count > 0) throw new UserError("from=" + first + " is past the end: the call tree has " + lines.Count + " lines.");
            var page = lines.Skip(first - 1).Take(max).ToList();
            var called = new HashSet<string>(edges.Values.SelectMany(l => l).Select(e => e.Callee), StringComparer.OrdinalIgnoreCase);
            var notReached = blocks.Values.Where(b => b.Type != "OB" && !reachedFrom.ContainsKey(b.Name)).Select(b => b.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "call_tree",
                ["result"] = obsInPlc.Count + " OBs" + (safetyRoots.Count > 0 ? " and the safety runtime" : "") + " call " + reachedFrom.Count + " blocks (" + edges.Values.Sum(l => l.Count) + " calls); " + lines.Count + " lines.",
                ["tree"] = page,
                ["read_only"] = "Read from the exported files, without TIA Portal. Calls inside library blocks are not in an export (only links).",
            };
            var shared = reachedFrom.Where(r => r.Value.Count > 1).OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
                                    .Select(r => r.Key + " (" + string.Join(", ", r.Value.OrderBy(o => o, StringComparer.OrdinalIgnoreCase)) + ")").ToList();
            if (shared.Count > 0) answer["called_from_more_than_one_ob"] = shared.Take(50).ToList();
            if (cycles.Count > 0) answer["cycles"] = cycles.Distinct().ToList();
            if (notReached.Count > 0)
                answer["not_reached_from_an_ob"] = notReached.Count + (notReached.Count == 1 ? " block (" : " blocks (") + string.Join(", ", notReached.Take(10)) + (notReached.Count > 10 ? ", …" : "") +
                                                   "): never called, or called only by the safety runtime or from inside a library block; offline_check what='never_used' lists them.";
            if (first > 1 || first - 1 + page.Count < lines.Count)
            {
                answer["page"] = "lines " + first + "–" + (first + page.Count - 1) + " of " + lines.Count;
                if (first - 1 + page.Count < lines.Count) answer["next"] = "from=" + (first + page.Count) + " for the next lines";
            }
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return answer;
        }

        static readonly Regex SclMember = new Regex(@"^\s*(?<name>[A-Za-z_]\w*)\s*(\{[^}]*\})?\s*:\s*""(?<type>[^""]+)""", RegexOptions.Compiled | RegexOptions.Multiline);

        /// <summary>The blocks that call this one in any way the export shows, also as a member of their own (#Sequence();).</summary>
        internal static List<string> CallersOf(OfflineExport export, string plc, string name)
        {
            var items = export.Items.Where(i => i.Plc == plc).ToList();
            var blocks = items.Where(i => i.Type == "OB" || i.Type == "FB" || i.Type == "FC" || i.Type == OfflineItem.LibraryBlock)
                              .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var instanceOf = items.Where(i => i.Type == "InstanceDB" && !string.IsNullOrEmpty(i.InstanceOf))
                                  .GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().InstanceOf, StringComparer.OrdinalIgnoreCase);
            return Edges(export, plc, blocks, instanceOf).Where(e => !string.Equals(e.Key, name, StringComparison.OrdinalIgnoreCase) && e.Value.Any(x => string.Equals(x.Callee, name, StringComparison.OrdinalIgnoreCase)))
                                                         .Select(e => e.Key).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Caller → the blocks it calls in order, each once per instance; from the cross-reference the export already has.</summary>
        static Dictionary<string, List<Edge>> Edges(OfflineExport export, string plc, Dictionary<string, OfflineItem> blocks, Dictionary<string, string> instanceOf)
        {
            var edges = new Dictionary<string, List<Edge>>(StringComparer.OrdinalIgnoreCase);
            var types = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);     // block → its multi-instances' types
            Dictionary<string, string> Locals(string block)
            {
                if (types.TryGetValue(block, out var known)) return known;
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (blocks.TryGetValue(block, out var item) && !item.IsLibraryLink)
                {
                    try
                    {
                        var text = OfflineExport.ReadText(item.FullPath);
                        if (item.Lines.HasValue) { foreach (Match m in SclMember.Matches(text)) map[m.Groups["name"].Value] = m.Groups["type"].Value; }
                        else
                            foreach (var member in Viewer.SimaticMl.Parse(text).Interface.Where(x => x.Depth == 1 && (x.Datatype ?? "").StartsWith("\"", StringComparison.Ordinal)))
                                map[member.Name] = member.Datatype.Trim('"');
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException)) { }
                }
                return types[block] = map;
            }
            string Root(string operand)
            {
                var o = (operand ?? "").Trim();
                if (o.StartsWith("\"", StringComparison.Ordinal)) { var end = o.IndexOf('"', 1); return end > 1 ? o.Substring(1, end - 1) : null; }
                return null;
            }
            foreach (var u in OfflineExports.AllUsages(export, plc).Where(u => u.Access == "Call"))
            {
                string callee = null, instance = null;
                var root = Root(u.Operand);
                var context = u.Context ?? "";
                if (context.EndsWith(" (instance)", StringComparison.Ordinal))
                {
                    // LAD/FBD: the instance of a call; the call itself is listed by name
                    callee = context.Substring(0, context.Length - " (instance)".Length).Trim('"');
                    instance = u.Operand;
                    if (!blocks.ContainsKey(callee)) continue;
                }
                else if (root != null && blocks.ContainsKey(root)) callee = root;
                else if (root != null && instanceOf.TryGetValue(root, out var fb)) { callee = fb; instance = u.Operand; }
                else if ((u.Operand ?? "").StartsWith("#", StringComparison.Ordinal))
                {
                    var name = u.Operand.Substring(1).Split('.', '[')[0];
                    if (!Locals(u.Block).TryGetValue(name, out var type) || !blocks.ContainsKey(type)) continue;
                    callee = type;
                    instance = u.Operand;
                }
                if (callee == null || string.Equals(callee, u.Block, StringComparison.OrdinalIgnoreCase) && instance == null) continue;
                if (!edges.TryGetValue(u.Block, out var list)) edges[u.Block] = list = new List<Edge>();
                var same = list.FirstOrDefault(e => string.Equals(e.Callee, callee, StringComparison.OrdinalIgnoreCase));
                if (same != null && (instance == null || same.Instance == null || string.Equals(same.Instance, instance, StringComparison.OrdinalIgnoreCase)))
                {
                    if (same.Instance == null) same.Instance = instance;
                    continue;
                }
                list.Add(new Edge { Callee = callee, Instance = instance });
            }
            // a GRAPH block calls its extension block (an attribute, not a call: a real PLC, 26 GRAPH blocks, one shared extension FB)
            foreach (var graph in blocks.Values.Where(b => !b.IsLibraryLink && string.Equals(b.Language, "GRAPH", StringComparison.OrdinalIgnoreCase)))
            {
                string ext;
                try { ext = Extension.Match(OfflineExport.ReadText(graph.FullPath)).Groups["name"].Value; }
                catch (Exception e) when (!(e is OutOfMemoryException)) { continue; }
                if (string.IsNullOrEmpty(ext) || !blocks.ContainsKey(ext)) continue;
                var member = Locals(graph.Name).FirstOrDefault(m => string.Equals(m.Value, ext, StringComparison.OrdinalIgnoreCase)).Key;
                if (!edges.TryGetValue(graph.Name, out var list)) edges[graph.Name] = list = new List<Edge>();
                if (!list.Any(e => string.Equals(e.Callee, ext, StringComparison.OrdinalIgnoreCase)))
                    list.Add(new Edge { Callee = ext, Instance = (member != null ? "#" + member + " " : "") + "(the GRAPH extension)" });
            }
            return edges;
        }

        static readonly Regex Extension = new Regex(@"<ExtensionBlockName>\s*(&quot;|"")?(?<name>[^<""&]+)(&quot;|"")?\s*</ExtensionBlockName>", RegexOptions.Compiled);
    }
}
