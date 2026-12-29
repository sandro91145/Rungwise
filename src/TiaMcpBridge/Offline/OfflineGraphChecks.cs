using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// GRAPH sequence checks (reviewer, 2026-12-18): steps no transition leads to, steps with no way out, transitions that are
    /// always true, always false or empty, steps with no actions. A list to check in TIA Portal's GRAPH editor, not a verdict.
    /// </summary>
    internal static class OfflineGraphChecks
    {
        public static Dictionary<string, object> Check(OfflineExport export, string plc, int? limit)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var found = new Dictionary<string, object>();
            var kinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var graphs = 0;
            var steps = 0;
            var unreadable = new List<string>();
            foreach (var item in export.Items.Where(i => i.Plc == plc && !i.IsLibraryLink && string.Equals(i.Language, "GRAPH", StringComparison.OrdinalIgnoreCase))
                                             .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                Viewer.BlockDocument doc;
                try { doc = Viewer.SimaticMl.Parse(OfflineExport.ReadText(item.FullPath), item.TextLanguage); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { unreadable.Add(item.Name); continue; }
                if (doc.Graph == null) continue;
                graphs++;
                var lines = new List<string>();
                foreach (var seq in doc.Graph.Sequences)
                {
                    steps += seq.Steps.Count;
                    var prefix = doc.Graph.Sequences.Count > 1 ? "sequence " + seq.Index + ", " : "";
                    foreach (var line in Sequence(seq))
                    {
                        lines.Add(prefix + line.text);
                        var count = line.kind == "steps with no actions" ? line.text.Split(',').Length : 1;
                        kinds[line.kind] = kinds.TryGetValue(line.kind, out var n) ? n + count : count;
                    }
                }
                if (lines.Count > 0) found[item.Name] = lines;
            }
            var max = limit ?? 100;
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "graph",
                ["result"] = graphs == 0 ? "No GRAPH block in this PLC."
                    : kinds.Values.Sum() == 0 ? "Nothing found in " + graphs + " GRAPH blocks (" + steps + " steps)."
                    : kinds.Values.Sum() + " findings in " + found.Count + " of " + graphs + " GRAPH blocks (" + steps + " steps): " +
                      string.Join(", ", kinds.Select(k => k.Value + " " + k.Key)) + ".",
                ["by_block"] = found.Take(max).ToDictionary(f => f.Key, f => f.Value),
                ["not_checked"] = "The alarm texts of supervisions and interlocks are not in an export (only the block's alarm categories), so a " +
                                  "supervision with no message cannot be told here; check it in TIA Portal. Whether a condition can ever be true at " +
                                  "run time depends on the plant: only conditions that are constant in the code are named.",
                ["read_only"] = "Read from the exported files, without TIA Portal.",
            };
            if (found.Count > max) answer["left_out"] = (found.Count - max) + " more blocks: pass limit=N.";
            if (unreadable.Count > 0) answer["unreadable"] = unreadable;
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            if (limit == null) Tia.PlcOps.FitAnswer(answer, new List<Dictionary<string, object>>());
            return answer;
        }

        static IEnumerable<(string kind, string text)> Sequence(Viewer.GraphSequence seq)
        {
            var next = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            var back = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var c in seq.Connections)
            {
                Add(next, c.From.Key, c.To.Key);
                Add(back, c.To.Key, c.From.Key);
            }
            // through branches, the first step or transition on each side
            HashSet<string> Reach(string from, Dictionary<string, List<string>> map)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var result = new HashSet<string>(StringComparer.Ordinal);
                var todo = new Stack<string>(map.TryGetValue(from, out var first) ? first : new List<string>());
                while (todo.Count > 0)
                {
                    var k = todo.Pop();
                    if (!seen.Add(k)) continue;
                    if (k.StartsWith("B", StringComparison.Ordinal) && map.TryGetValue(k, out var more)) foreach (var m in more) todo.Push(m);
                    else result.Add(k);
                }
                return result;
            }
            string Step(Viewer.GraphStep s) => "step " + s.Number + (string.IsNullOrEmpty(s.Name) ? "" : " '" + s.Name + "'");
            foreach (var s in seq.Steps.OrderBy(s => s.Number))
            {
                var key = "S" + s.Number;
                if (!s.Init && !Reach(key, back).Any(k => k.StartsWith("T", StringComparison.Ordinal)))
                    yield return ("steps no transition leads to", Step(s) + ": no transition leads to it, and it is not an initial step: it never becomes active");
                if (!Reach(key, next).Any(k => k.StartsWith("T", StringComparison.Ordinal)))
                    yield return ("steps with no way out", Step(s) + ": no transition after it: once active it stays active");
            }
            // waiting steps are common (a real PLC: 215 of 841 steps): one line, the numbers only
            var idle = seq.Steps.Where(s => !s.Actions.Any(a => !string.IsNullOrWhiteSpace(a.Qualifier) || !string.IsNullOrWhiteSpace(a.Text) || a.Operands.Count > 0))
                                .Select(s => s.Number).OrderBy(n => n).ToList();
            if (idle.Count > 0)
                yield return ("steps with no actions", "steps with no actions (fine for a waiting step): " + string.Join(", ", idle));
            foreach (var t in seq.Transitions.OrderBy(t => t.Number))
            {
                var name = "transition T" + t.Number + (string.IsNullOrEmpty(t.Name) ? "" : " '" + t.Name + "'");
                var verdict = Constant(t.Condition);
                if (verdict != null) yield return (verdict.Value.kind, name + ": " + verdict.Value.text);
                if (!Reach("T" + t.Number, back).Any(k => k.StartsWith("S", StringComparison.Ordinal)))
                    yield return ("transitions no step leads to", name + ": no step before it");
            }
        }

        static void Add(Dictionary<string, List<string>> map, string from, string to)
        {
            if (!map.TryGetValue(from, out var list)) map[from] = list = new List<string>();
            list.Add(to);
        }

        /// <summary>A condition that is the same whatever the plant does: none, the power rail straight to the transition, or constant contacts.</summary>
        static (string kind, string text)? Constant(Viewer.Network condition)
        {
            var net = condition?.Graph;
            var coil = net?.Elements.Values.FirstOrDefault(e => e.Name == "TrCoil");
            if (net == null || coil == null || !net.Wires.Any(w => w.Targets.Any(t => t.Kind == Viewer.EndpointKind.Pin && t.UId == coil.UId)))
                return ("empty transitions", "no condition is programmed: check in TIA Portal what it does");
            var feed = net.Wires.First(w => w.Targets.Any(t => t.Kind == Viewer.EndpointKind.Pin && t.UId == coil.UId && t.Pin == "in")).Source;
            if (feed.Kind == Viewer.EndpointKind.Powerrail && coil.Negated.Contains("in"))
                return ("transitions always false", "the power rail is wired to its inverted input: never true, the sequence stops here");
            if (feed.Kind == Viewer.EndpointKind.Powerrail) return ("transitions always true", "the power rail is wired straight to it: always true, the step after it follows at once");
            if (feed.Kind == Viewer.EndpointKind.Open) return ("transitions always false", "its input is open: never true");
            // contacts on constants: TRUE/FALSE as an operand; with an OR in the network a constant may not decide it, so only AND chains
            var contacts = net.Elements.Values.Where(e => e.Name == "Contact").ToList();
            if (contacts.Count == 0 || net.Elements.Values.Any(e => e.Name == "O" || (e.Name != "Contact" && e.Name != "A" && e.Name != "TrCoil"))) return null;
            // an inversion elsewhere turns a constant round: not decided here
            if (net.Elements.Values.Any(e => e.Negated.Any(pin => e.Name != "Contact" || pin != "operand"))) return null;
            bool? Value(Viewer.Element contact)
            {
                var wire = net.Wires.FirstOrDefault(w => w.Targets.Any(t => t.Kind == Viewer.EndpointKind.Pin && t.UId == contact.UId && t.Pin == "operand"));
                if (wire?.Source.Kind != Viewer.EndpointKind.Operand || !net.Operands.TryGetValue(wire.Source.UId, out var op)) return null;
                var text = (op.Text ?? "").Trim();
                var value = text.Equals("TRUE", StringComparison.OrdinalIgnoreCase) || text == "1" ? true
                          : text.Equals("FALSE", StringComparison.OrdinalIgnoreCase) || text == "0" ? false : (bool?)null;
                return value == null ? null : value.Value ^ contact.Negated.Contains("operand");
            }
            var values = contacts.Select(Value).ToList();
            if (values.Any(v => v == false)) return ("transitions always false", "a contact on a constant that is false: never true, the sequence stops here");
            if (values.All(v => v == true)) return ("transitions always true", "only contacts on constants that are true: always true");
            return null;
        }
    }
}
