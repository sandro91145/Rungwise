using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TiaMcpBridge.Viewer
{
    /// <summary>
    /// What changed in one LAD/FBD network, in words: which box (AND, OR, a timer, a call, an assignment), which input or
    /// output, and what is wired to it before and after ("AND in2: "Door_Closed" → "Door_Locked"", "negation added on
    /// in1", "TON PT: T#2S → T#3S", "AND → OR (inputs unchanged)"). Reviewer, 2026-12-17: the owner's PLCs are mostly FBD, and
    /// "the drawing changed" left the technician to find the change.
    /// Boxes are paired by their element ID when it is the same kind on both sides, then by kind and order in the network;
    /// a box removed and one added with the same ID or the same inputs is one box swapped. What is wired from a paired box is
    /// named by its name on the right, so a swapped box does not show again in every box it feeds.
    /// </summary>
    internal static class FbdChanges
    {
        sealed class Box
        {
            public string UId;
            public int Order;
            public string Kind;
            public string Label;                    // "AND", "AND (2nd)": on its own side
            public string TypeInfo;
            public string Instance;
            public HashSet<string> Negated;
            public HashSet<string> Outputs = new HashSet<string>(StringComparer.Ordinal);   // pins that feed a wire
            public SortedDictionary<string, string> Pins = new SortedDictionary<string, string>(StringComparer.Ordinal);
        }

        /// <summary>The changes in words; empty when nothing could be named (then the caller says the drawing changed).</summary>
        public static List<string> Lines(Network before, Network after)
        {
            var lines = new List<string>();
            if (before?.Graph == null || after?.Graph == null) return lines;
            var a = Boxes(before.Graph);
            var b = Boxes(after.Graph);

            // what feeds each box, with any box as "a box": the same on both sides whatever the pairing
            Resolve(before.Graph, a, uid => "a box");
            Resolve(after.Graph, b, uid => "a box");
            var sig = a.Values.Concat(b.Values).Select(v => v).ToList()
                       .ToDictionary(v => v, v => string.Join("|", Inputs(v).Select(p => p.Key + "=" + p.Value)));

            // pair: the same ID and kind; the same kind and inputs; then by kind and order
            var pair = new Dictionary<string, string>(StringComparer.Ordinal);          // left UId → right UId
            bool Free(Box y) => !pair.ContainsValue(y.UId);
            foreach (var x in a.Values)
                if (b.TryGetValue(x.UId, out var y) && y.Kind == x.Kind) pair[x.UId] = y.UId;
            foreach (var x in a.Values.Where(x => !pair.ContainsKey(x.UId)).OrderBy(x => x.Order).ToList())
            {
                var y = b.Values.Where(v => Free(v) && v.Kind == x.Kind && sig[v].Length > 0 && sig[v] == sig[x]).OrderBy(v => v.Order).FirstOrDefault();
                if (y != null) pair[x.UId] = y.UId;
            }
            foreach (var kind in a.Values.Select(x => x.Kind).Distinct())
            {
                var left = a.Values.Where(x => x.Kind == kind && !pair.ContainsKey(x.UId)).OrderBy(x => x.Order).ToList();
                var right = b.Values.Where(y => y.Kind == kind && Free(y)).OrderBy(y => y.Order).ToList();
                // only when the counts match: one AND more or less is an added or removed box, not a shifted pairing
                if (left.Count == right.Count) for (var i = 0; i < left.Count; i++) pair[left[i].UId] = right[i].UId;
            }
            Resolve(before.Graph, a, uid => pair.TryGetValue(uid, out var r) ? b[r].Label : a[uid].Label);
            Resolve(after.Graph, b, uid => b[uid].Label);
            var lad = IsLad(before) || IsLad(after);

            // what is left: a box swapped (AND for OR) keeps its ID, or its inputs
            var swapped = 0;
            foreach (var x in a.Values.Where(x => !pair.ContainsKey(x.UId)).OrderBy(x => x.Order).ToList())
            {
                var y = b.Values.Where(Free).FirstOrDefault(v => v.UId == x.UId) ??
                        b.Values.Where(v => Free(v) && sig[v].Length > 0 && sig[v] == sig[x]).OrderBy(v => v.Order).FirstOrDefault();
                if (y == null) continue;
                pair[x.UId] = y.UId;
                swapped++;
            }
            if (swapped > 0) Resolve(before.Graph, a, uid => pair.TryGetValue(uid, out var r) ? b[r].Label : a[uid].Label);
            if (lad)
            {
                // LAD (reviewer, 2026-12-18): contacts and coils by their operand, "normally closed contact "Fault"", a branch
                // as a branch; named on their own side, and a paired element by its name on the right
                foreach (var box in a.Values.Concat(b.Values)) LadLabel(box);
                Resolve(before.Graph, a, uid => pair.TryGetValue(uid, out var r) ? b[r].Label : a[uid].Label);
                Resolve(after.Graph, b, uid => b[uid].Label);
            }

            foreach (var x in a.Values.Where(x => !pair.ContainsKey(x.UId)))
                lines.Add(x.Label + " removed" + (lad ? LadPlace(x, "was ") : InputText(x)));
            foreach (var y in b.Values.Where(y => !pair.ContainsValue(y.UId)))
                lines.Add(y.Label + " added" + (lad ? LadPlace(y, "") : InputText(y)));
            foreach (var p in pair.OrderBy(p => b[p.Value].Order))
            {
                var x = a[p.Key];
                var y = b[p.Value];
                var changes = new List<string>();
                if (x.Kind != y.Kind)
                    changes.Add(x.Label + " → " + y.Label + (Inputs(x).SequenceEqual(Inputs(y)) ? " (inputs unchanged)" : ""));
                if (x.Instance != y.Instance) changes.Add(y.Label + " instance: " + (x.Instance ?? "none") + " → " + (y.Instance ?? "none"));
                if (x.TypeInfo != y.TypeInfo) changes.Add(y.Label + " type: " + (x.TypeInfo ?? "none") + " → " + (y.TypeInfo ?? "none"));
                var ladElement = lad && LadWord(y, false) != null;
                foreach (var pin in x.Pins.Keys.Union(y.Pins.Keys).OrderBy(k => PinOrder(k, x, y)).ThenBy(k => k, StringComparer.Ordinal))
                {
                    x.Pins.TryGetValue(pin, out var was);
                    y.Pins.TryGetValue(pin, out var now);
                    if (was == now) continue;
                    if (ladElement && pin == "operand") changes.Add(LadWord(y, true) + " " + (was ?? "without operand") + " → " + (now ?? "without operand"));
                    else if (ladElement && pin == "in") changes.Add(y.Label + ": now after " + After(now) + " (was after " + After(was) + ")");
                    else if (ladElement && pin == "out" && !y.Outputs.Contains("out") && !x.Outputs.Contains("out")) continue;
                    else changes.Add(y.Label + " " + pin + ": " + (was ?? "not connected") + " → " + (now ?? "not connected"));
                }
                foreach (var pin in y.Negated.Except(x.Negated).OrderBy(k => k, StringComparer.Ordinal))
                    changes.Add(ladElement && pin == "operand" ? Named(y) + ": " + (IsContact(y) ? "normally open → normally closed" : "now negated") : y.Label + ": negation added on " + pin);
                foreach (var pin in x.Negated.Except(y.Negated).OrderBy(k => k, StringComparer.Ordinal))
                    changes.Add(ladElement && pin == "operand" ? Named(y) + ": " + (IsContact(y) ? "normally closed → normally open" : "no longer negated") : y.Label + ": negation removed on " + pin);
                lines.AddRange(changes);
            }
            return lines;
        }

        static readonly HashSet<string> Timers = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "TON", "TOF", "TP", "TONR", "TON_TIME", "TOF_TIME", "TP_TIME", "TONR_TIME", "S_PULSE", "S_PEXT", "S_ODT", "S_ODTS", "S_OFFDT", "F_TON", "F_TOF", "F_TP" };
        static readonly Dictionary<string, string> Compares = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            { ["Gt"] = ">", ["Lt"] = "<", ["Ge"] = ">=", ["Le"] = "<=", ["Eq"] = "==", ["Ne"] = "<>" };

        /// <summary>
        /// Timer presets and constants compared in one LAD/FBD network (reviewer, 2026-12-18, "timers and limits at a glance"):
        /// ("TON", "PT = T#2S"), ("compare", "\"Level\" > 50.0"); the first is the box as named in the network.
        /// </summary>
        public static List<KeyValuePair<string, string>> Values(Network net)
        {
            var found = new List<KeyValuePair<string, string>>();
            if (net?.Graph == null) return found;
            var boxes = Boxes(net.Graph);
            Resolve(net.Graph, boxes, uid => "a box");
            bool Constant(string text) => Offline.OfflineLimits.Constant(text);
            foreach (var box in boxes.Values.OrderBy(b => b.Order))
            {
                var e = net.Graph.Elements[box.UId];
                var name = e.IsCall ? e.Name : e.Name ?? "";
                if (Timers.Contains(name))
                {
                    foreach (var pin in new[] { "PT", "TV" })
                        if (box.Pins.TryGetValue(pin, out var v)) found.Add(new KeyValuePair<string, string>(box.Label, pin + " = " + v));
                    continue;
                }
                if (Compares.TryGetValue(name, out var op) && box.Pins.TryGetValue("in1", out var a) && box.Pins.TryGetValue("in2", out var b) && (Constant(a) || Constant(b)))
                    found.Add(new KeyValuePair<string, string>("compare", a + " " + op + " " + b));
                else if ((name == "InRange" || name == "OutRange") && box.Pins.TryGetValue("VAL", out var val))
                {
                    box.Pins.TryGetValue("MIN", out var min);
                    box.Pins.TryGetValue("MAX", out var max);
                    if (Constant(min) || Constant(max))
                        found.Add(new KeyValuePair<string, string>("compare", val + (name == "InRange" ? " in " : " outside ") + (min ?? "?") + " … " + (max ?? "?")));
                }
            }
            return found;
        }

        /// <summary>
        /// The boxes of one network whose instruction is in <paramref name="names"/> (ESTOP1, FDBACK, ACK_GL …), each with its
        /// instance and what is wired to each pin: inputs first, then outputs (reviewer, 2026-12-18, the safety program at a glance).
        /// </summary>
        public static List<(string kind, string instance, List<string> inputs, List<string> outputs)> BoxesNamed(Network net, ISet<string> names)
        {
            var found = new List<(string, string, List<string>, List<string>)>();
            if (net?.Graph == null) return found;
            var boxes = Boxes(net.Graph);
            Resolve(net.Graph, boxes, uid => boxes.TryGetValue(uid, out var b) ? b.Label : "a box");
            foreach (var box in boxes.Values.OrderBy(b => b.Order))
            {
                var e = net.Graph.Elements[box.UId];
                if (e.IsCall || !names.Contains(e.Name ?? "")) continue;
                var ins = box.Pins.Where(p => PinOrder(p.Key, box) < 2).Select(p => p.Key + " = " + p.Value).ToList();
                var outs = box.Pins.Where(p => PinOrder(p.Key, box) == 2).Select(p => p.Key + " → " + p.Value).ToList();
                found.Add((e.Name, box.Instance, ins, outs));
            }
            return found;
        }

        static List<KeyValuePair<string, string>> Inputs(Box box) =>
            box.Pins.Where(p => PinOrder(p.Key, box) < 2).OrderBy(p => PinOrder(p.Key, box)).ThenBy(p => p.Key, StringComparer.Ordinal).ToList();

        static string InputText(Box box)
        {
            var inputs = Inputs(box).Select(p => p.Key + " = " + p.Value).ToList();
            return inputs.Count == 0 ? "" : " (" + string.Join(", ", inputs) + ")";
        }

        /// <summary>Outputs by name, for a pin not wired on either side; a wired pin is an output when it feeds the wire.</summary>
        static bool IsOutput(string pin) => pin == "out" || pin == "Q" || pin == "ET" || pin == "eno" || pin == "Ret_Val" || pin.StartsWith("out", StringComparison.Ordinal) ||
                                            // safety boxes (ESTOP1, FDBACK, ACK_GL, TWO_HAND, MUTING, F-timers)
                                            pin.StartsWith("Q_", StringComparison.Ordinal) || pin == "ACK_REQ" || pin == "DIAG" || pin == "ERROR" || pin == "DISCF" ||
                                            pin == "FAULT" || pin == "MUTING" || pin == "STOP";

        static int PinOrder(string pin, params Box[] boxes) =>
            pin == "en" ? 0 : IsOutput(pin) || boxes.Any(b => b != null && b.Outputs.Contains(pin)) ? 2 : 1;

        /// <summary>The boxes of a network by element ID, with their kind and their name in the network ("AND", "AND (2nd)").</summary>
        static Dictionary<string, Box> Boxes(FlgNet net)
        {
            var result = new Dictionary<string, Box>(StringComparer.Ordinal);
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            var order = 0;
            foreach (var e in net.Elements.Values.OrderBy(e => int.TryParse(e.UId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue))
            {
                var kind = Kind(e);
                seen[kind] = seen.TryGetValue(kind, out var c) ? c + 1 : 1;
                result[e.UId] = new Box
                {
                    UId = e.UId, Order = order++, Kind = kind, Label = kind + (seen[kind] == 1 ? "" : " (" + Ordinal(seen[kind]) + ")"),
                    TypeInfo = e.TypeInfo, Instance = e.Instance, Negated = e.Negated,
                };
            }
            // a box gets its number only when the network has more than one of its kind: "AND" when it has one AND
            foreach (var box in result.Values)
                if (seen[box.Kind] > 1 && box.Label == box.Kind) box.Label = box.Kind + " (1st)";
            return result;
        }

        /// <summary>What each pin is wired to: an input by what feeds it, an output by the operands it feeds; a box by <paramref name="name"/>.</summary>
        static void Resolve(FlgNet net, Dictionary<string, Box> boxes, Func<string, string> name)
        {
            foreach (var box in boxes.Values) { box.Pins.Clear(); box.Outputs.Clear(); }
            string Describe(Endpoint end)
            {
                switch (end.Kind)
                {
                    case EndpointKind.Powerrail: return "power rail";
                    case EndpointKind.Open: return "open";
                    case EndpointKind.Operand: return net.Operands.TryGetValue(end.UId, out var o) ? o.Text : "?";
                    default: return boxes.ContainsKey(end.UId) ? name(end.UId) + " " + end.Pin : "?";
                }
            }
            foreach (var w in net.Wires)
            {
                foreach (var t in w.Targets.Where(t => t.Kind == EndpointKind.Pin && boxes.ContainsKey(t.UId)))
                    Set(boxes[t.UId], t.Pin, Describe(w.Source));
                if (w.Source.Kind == EndpointKind.Pin && boxes.ContainsKey(w.Source.UId))
                {
                    boxes[w.Source.UId].Outputs.Add(w.Source.Pin);
                    var operands = w.Targets.Where(t => t.Kind == EndpointKind.Operand).Select(Describe).ToList();
                    if (operands.Count > 0) Set(boxes[w.Source.UId], w.Source.Pin, string.Join(", ", operands));
                }
            }
        }

        static void Set(Box box, string pin, string text) =>
            box.Pins[pin] = box.Pins.TryGetValue(pin, out var known) && known != text ? known + ", " + text : text;

        static string Kind(Element e)
        {
            if (e.IsCall) return "call \"" + e.Name + "\"";
            switch (e.Name)
            {
                case "A": return "AND";
                case "O": return "OR";
                case "X": return "XOR";
                case "Coil": return "assignment";
                case "SCoil": return "set (S)";
                case "RCoil": return "reset (R)";
                case "Contact": return "contact";
                case "PContact": return "positive edge (P)";
                case "NContact": return "negative edge (N)";
                case "TrCoil": return "the transition";          // the end of a GRAPH condition
                case "IlCoil": return "the interlock";
                case "SvCoil": return "the supervision";
                case "Sr": return "SR";
                case "Rs": return "RS";
                default: return e.Name;
            }
        }

        // ------------------------------------------------------------- LAD

        static readonly HashSet<string> LadParts = new HashSet<string>(StringComparer.Ordinal) { "Contact", "PContact", "NContact", "Coil", "SCoil", "RCoil", "PCoil", "NCoil" };

        /// <summary>A LAD network: so its language says; else (no language read) a contact, which FBD has not (FBD uses Coil for = too).</summary>
        static bool IsLad(Network net) => net.Language != null ? string.Equals(net.Language, "LAD", StringComparison.OrdinalIgnoreCase)
            : net.Graph.Elements.Values.Any(e => !e.IsCall && (e.Name == "Contact" || e.Name == "PContact" || e.Name == "NContact"));

        static bool IsContact(Box box) => box.Kind == "contact" || box.Kind.EndsWith("edge (P)", StringComparison.Ordinal) || box.Kind.EndsWith("edge (N)", StringComparison.Ordinal);

        /// <summary>"contact", "normally closed contact", "set coil", ...; null for a box that is not a LAD element. withState: NC/NO included.</summary>
        static string LadWord(Box box, bool withState)
        {
            var closed = withState && box.Negated.Contains("operand");
            switch (box.Kind)
            {
                case "contact": return closed ? "normally closed contact" : "contact";
                case "positive edge (P)": return "positive edge contact (P)";
                case "negative edge (N)": return "negative edge contact (N)";
                case "assignment": return closed ? "negated coil" : "coil";
                case "set (S)": return "set coil (S)";
                case "reset (R)": return "reset coil (R)";
                case "the transition":
                case "the interlock":
                case "the supervision": return box.Kind;
                case "OR": return "parallel branch";
                default: return null;
            }
        }

        /// <summary>"contact "A"": the word without normally open / closed, for a line that says that change itself.</summary>
        static string Named(Box box) => LadWord(box, false) + (box.Pins.TryGetValue("operand", out var operand) ? " " + operand : "");

        static void LadLabel(Box box)
        {
            var word = LadWord(box, true);
            if (word == null) return;
            if (box.Kind == "OR") { box.Label = word + (box.Label.Length > 2 ? box.Label.Substring(2) : ""); return; }
            box.Label = word + (box.Pins.TryGetValue("operand", out var operand) ? " " + operand : "");
        }

        /// <summary>Where a LAD element sits: ", after contact "A"", ", at the power rail"; a branch: ": joins …".</summary>
        static string LadPlace(Box box, string was)
        {
            if (box.Kind == "OR")
                return ": joins " + string.Join(" and ", Inputs(box).Select(p => After(p.Value)));
            return box.Pins.TryGetValue("in", out var from) ? ", " + was + "after " + After(from) : "";
        }

        /// <summary>"contact "A" out" → "contact "A""; "power rail" → "the power rail".</summary>
        static string After(string wired) =>
            wired == null ? "nothing" : wired == "power rail" ? "the power rail" : wired.EndsWith(" out", StringComparison.Ordinal) ? wired.Substring(0, wired.Length - 4) : wired;

        static string Ordinal(int n) => n + (n % 100 >= 11 && n % 100 <= 13 ? "th" : n % 10 == 1 ? "st" : n % 10 == 2 ? "nd" : n % 10 == 3 ? "rd" : "th");
    }
}
