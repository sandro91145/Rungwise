using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// "Why is this output off?" (reviewer, 2026-12-18), the question a technician asks most: for one output or memory bit, the
    /// networks that write it with their conditions in words, and for each condition where it is written in turn, up to 3 levels
    /// deep, as an indented list. It never claims a live value: the export has none.
    /// </summary>
    internal static partial class OfflineWhyOff
    {
        const int MaxDepth = 3;
        const int MaxLines = 80;

        sealed class Context
        {
            public OfflineExport Export;
            public string Plc;
            public List<Viewer.Usage> Writes;
            public List<Viewer.Usage> Instances;        // FB calls by their instance DB, for "set inside that FB"
            public Dictionary<string, string> Addresses;     // tag name → address, for "an input"
            public Dictionary<string, Viewer.BlockDocument> Docs = new Dictionary<string, Viewer.BlockDocument>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, string> Sources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, int> Seen = new Dictionary<string, int>(StringComparer.Ordinal);     // operand → the level it was shown at
            public List<string> Lines = new List<string>();
            public bool Cut;
        }

        public static Dictionary<string, object> Check(OfflineExport export, string plc, string operand)
        {
            if (string.IsNullOrWhiteSpace(operand))
                throw new UserError("what='why_off' needs 'operand': the output or memory bit to trace, e.g. \"Conveyor_Run\" or %Q10.0.");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (inBlock, wanted) = OwnName(export, plc, operand.Trim());
            wanted = Normal(wanted);
            var c = new Context
            {
                Export = export, Plc = plc,
                Writes = OfflineExports.AllUsages(export, plc).Where(u => u.Access == "W" || u.Access == "RW").ToList(),
                Instances = OfflineExports.AllUsages(export, plc).Where(u => u.Access == "Call" && (u.Context ?? "").EndsWith(" (instance)", StringComparison.Ordinal)).ToList(),
                Addresses = Tags(export, plc),
            };
            if (StepOf(c, inBlock, wanted) is var step && step != null) return Waits(c, step.Value.item, step.Value.sequence, step.Value.step, watch);
            // the name as the project writes it, not as the user typed it (2026-12-21: "LAMPE DÉFAUT" for "Lampe défaut")
            var local = wanted.StartsWith("#", StringComparison.Ordinal);
            if (local && inBlock == null)
            {
                // a block's own name (ten real blocks read, 2026-12-29: "written in 38 places", then "set by its caller")
                var blocks = c.Writes.Where(u => Same(u.Operand, wanted)).Select(u => u.Block).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(b => b, StringComparer.OrdinalIgnoreCase).ToList();
                if (blocks.Count > 1)
                    throw new UserError(wanted + " is a block's own name, and " + blocks.Count + " blocks write one of that name: say which, e.g. operand='" + blocks[0] + wanted + "' (" +
                                        string.Join(", ", blocks.Take(10)) + (blocks.Count > 10 ? ", …" : "") + ").");
                inBlock = blocks.FirstOrDefault();
            }
            wanted = c.Writes.FirstOrDefault(u => Same(u.Operand, wanted) && (!local || InScope(u, wanted, inBlock)))?.Operand
                     ?? c.Addresses.Keys.Where(k => Same("\"" + k + "\"", wanted)).Select(k => "\"" + k + "\"").FirstOrDefault() ?? wanted;
            Trace(c, wanted, inBlock, 0);
            var direct = c.Writes.Count(u => Same(u.Operand, wanted) && InScope(u, wanted, inBlock));
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "why_off",
                ["operand"] = local ? inBlock + wanted : wanted,
                ["result"] = direct == 0 && Whole(c, wanted, inBlock).Count + Bits(c, wanted, inBlock).Count > 0 ? wanted + " is not written under its own name, but as part of its word or bit by bit:"
                    : direct == 0 ? wanted + " is not written by the PLC program in this export."
                    : wanted + " is written in " + direct + (direct == 1 ? " place" : " places") + "; what must be true for it to be on, and where each condition comes from (" + MaxDepth + " levels):",
                ["trace"] = c.Lines,
                ["no_live_values"] = "The export holds no live values: this shows what the program needs, not what is true now. Check the conditions online in TIA Portal (a watch table).",
                ["read_only"] = "Read from the exported files, without TIA Portal.",
            };
            var called = c.Writes.Where(u => Same(u.Operand, wanted) && InScope(u, wanted, inBlock)).Select(u => u.Block).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).Select(b => Called(c, b)).Where(t => t != null).ToList();
            if (called.Count > 0) answer["called"] = called;
            if (c.Cut) answer["left_out"] = "The trace is cut at " + MaxLines + " lines; trace a condition on its own with operand=… .";
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return answer;
        }

        /// <summary>"Counter#fault" or "Counter".#fault: the name #fault of the block Counter; else the operand as it is.</summary>
        static (string block, string operand) OwnName(OfflineExport export, string plc, string operand)
        {
            var at = operand.IndexOf('#');
            if (at <= 0) return (null, operand);
            var name = operand.Substring(0, at).TrimEnd('.').Trim('\u0022', ' ');
            var block = export.Items.FirstOrDefault(i => i.Plc == plc && !i.IsTagTable && !i.IsLibraryLink && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase));
            return block == null ? (null, operand) : (block.Name, operand.Substring(at));
        }

        static readonly Regex BitOfWord = new Regex(@"^([""#].*)\.(?:%[XBWD])?\d+$", RegexOptions.IgnoreCase);

        static bool InScope(Viewer.Usage u, string operand, string inBlock) =>
            !operand.StartsWith("#", StringComparison.Ordinal) || inBlock == null || string.Equals(u.Block, inBlock, StringComparison.OrdinalIgnoreCase);

        /// <summary>For a bit, byte or word of an operand (#mask.%X3): the writes of the whole operand, which set it too.</summary>
        static List<Viewer.Usage> Whole(Context c, string operand, string inBlock)
        {
            var bit = BitOfWord.Match(operand);
            return bit.Success ? c.Writes.Where(u => Same(u.Operand, bit.Groups[1].Value) && InScope(u, operand, inBlock)).ToList() : new List<Viewer.Usage>();
        }

        /// <summary>For a word that is written in parts: the writes of its bits, bytes or words.</summary>
        static List<Viewer.Usage> Bits(Context c, string operand, string inBlock) =>
            c.Writes.Where(u => { var bit = BitOfWord.Match(u.Operand ?? ""); return bit.Success && Same(bit.Groups[1].Value, operand) && InScope(u, operand, inBlock); }).ToList();

        static string Normal(string operand)
        {
            var text = operand.Trim();
            if (text.Length > 0 && text[0] != '"' && text[0] != '%' && text[0] != '#') text = "\"" + text + "\"";
            return text;
        }

        static bool Same(string a, string b) => string.Equals((a ?? "").Replace(" ", ""), (b ?? "").Replace(" ", ""), StringComparison.OrdinalIgnoreCase);

        static void Add(Context c, int depth, string text)
        {
            if (c.Lines.Count >= MaxLines) { c.Cut = true; return; }
            c.Lines.Add(new string(' ', depth * 2) + text);
        }

        /// <summary>The writes of one operand (a local only in its own block), each with its condition, then each condition's operands.</summary>
        static void Trace(Context c, string operand, string inBlock, int depth)
        {
            var key = (operand.StartsWith("#", StringComparison.Ordinal) ? inBlock + "|" : "") + operand;
            var label = depth == 0 ? "" : operand + ": ";
            // shown at the last level only, its own conditions were left out: show it again where there is room for them
            if (c.Seen.TryGetValue(key, out var shown) && (shown <= depth || shown + 1 < MaxDepth)) { if (depth > 0) Add(c, depth, label + "traced above"); return; }
            c.Seen[key] = depth;
            var writes = c.Writes.Where(u => Same(u.Operand, operand) && (!operand.StartsWith("#", StringComparison.Ordinal) || string.Equals(u.Block, inBlock, StringComparison.OrdinalIgnoreCase)))
                                 .GroupBy(u => u.Block + "|" + u.Network + "|" + u.Line + "|" + u.Place).Select(g => g.First()).ToList();
            // the export names a bit of a word on its own since 2026-12-22 (#mask.%X3); a write of the whole word sets it too
            var whole = Whole(c, operand, inBlock);
            if (whole.Count > 0)
            {
                var word = BitOfWord.Match(operand).Groups[1].Value;
                Add(c, depth, label + (writes.Count > 0 ? "also " : "") + "written as part of " + word + ", in " +
                              string.Join("; ", whole.Select(u => u.Block + ", " + u.Where).Distinct().Take(5)));
                if (depth + 1 < MaxDepth) Trace(c, word, inBlock, depth + 1);
                if (writes.Count == 0) return;
            }
            var bits = writes.Count > 0 ? new List<Viewer.Usage>() : Bits(c, operand, inBlock);
            if (bits.Count > 0)
            {
                Add(c, depth, label + "written bit by bit: " + string.Join("; ", bits.Select(u => u.Operand + " in " + u.Block + ", " + u.Where).Distinct().Take(8)) +
                              ". Trace the one you need with operand=… .");
                return;
            }
            if (writes.Count == 0)
            {
                // a timer's output is written by the timer itself (real PLC, 2026-12-20: "IDB_x_TON".Q read "not in this export")
                var (at, text, operands) = InstanceOutput(c, operand, inBlock);
                // an input of the block: the call says what is wired to it (item 45)
                var wired = text == null && operand.StartsWith("#", StringComparison.Ordinal) ? WiredTo(c, operand, inBlock) : new List<(Viewer.Usage at, string text, List<string> operands)>();
                if (wired.Count > 0)
                {
                    foreach (var w in wired.Take(4)) Add(c, depth, label + "an input of the block, wired to " + w.text + " at its call in " + w.at.Block + ", " + w.at.Where);
                    if (wired.Count > 4) Add(c, depth, label + "and " + (wired.Count - 4) + " more calls");
                    if (depth + 1 < MaxDepth && wired.Count == 1) foreach (var o in wired[0].operands.Distinct(StringComparer.OrdinalIgnoreCase)) Trace(c, o, wired[0].at.Block, depth + 1);
                    return;
                }
                Add(c, depth, label + (text != null ? at.Block + ", " + at.Where + ": " + text : OwnValue(c, operand, inBlock) ?? NotWritten(c, operand)));
                if (text == null || depth + 1 >= MaxDepth) return;
                foreach (var o in operands.Distinct(StringComparer.OrdinalIgnoreCase)) Trace(c, o, at.Block, depth + 1);
                return;
            }
            // a sensor that a simulation block writes too (real PLC, 2026-12-20) was traced into that block only
            var input = InputText(c, operand);
            if (input != null) Add(c, depth, label + input + ". The program writes it too (a simulation or test block, for example):");
            var found = writes.Select(w => (write: w, condition: Condition(c, w, operand))).ToList();
            if (input == null && found.All(f => f.condition.text.StartsWith("reset (R) ", StringComparison.Ordinal)))
                Add(c, depth, label + "the program only resets it; what sets it is not in this export (the HMI, another PLC, or a write of the whole structure)");
            // one structure on the in/out parameters of a dozen calls filled a trace with the same line (real PLC, 2026-12-30)
            var passed = found.Where(f => f.condition.text.StartsWith("is wired to the in/out parameter ", StringComparison.Ordinal)).Skip(3).ToList();
            foreach (var (w, condition) in found)
            {
                if (passed.Any(p => p.write == w))
                {
                    if (passed[0].write == w) Add(c, depth, label + "and is wired to an in/out parameter of " + passed.Count + (passed.Count == 1 ? " more call: " : " more calls: ") +
                                                  string.Join("; ", passed.Select(p => p.write.Block + ", " + p.write.Where).Distinct().Take(12)));
                    continue;
                }
                Add(c, depth, label + w.Block + ", " + w.Where + ": " + condition.text);
                if (depth + 1 >= MaxDepth) continue;
                foreach (var o in condition.operands.Distinct(StringComparer.OrdinalIgnoreCase)) Trace(c, o, w.Block, depth + 1);
            }
        }

        static OfflineItem Block(Context c, string name) =>
            c.Export.Items.FirstOrDefault(i => i.Plc == c.Plc && string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase) && !i.IsLibraryLink && !i.IsTagTable);

        /// <summary>Where a block that writes the operand is called, and when: a block that is not called writes nothing.</summary>
        static string Called(Context c, string name)
        {
            var item = Block(c, name);
            if (item == null || item.Type == "OB") return null;
            // SCL and STL name only the instance DB: "Sequence_DB"(); (planted fault 29: "it never runs" was said of a block that is called)
            var instances = new HashSet<string>(c.Export.Items.Where(i => i.Plc == c.Plc && Same(i.InstanceOf, name)).Select(i => "\"" + i.Name + "\"").Concat(new[] { "\"" + name + "\"" }), StringComparer.OrdinalIgnoreCase);
            var calls = OfflineExports.AllUsages(c.Export, c.Plc).Where(u => u.Access == "Call" && instances.Contains(u.Operand ?? ""))
                                      .GroupBy(u => u.Block + "|" + u.Where).Select(g => g.First()).ToList();
            if (calls.Count == 0)
            {
                // as a member of another block: #Sequence();
                var callers = OfflineCallTree.CallersOf(c.Export, c.Plc, name);
                if (callers.Count > 0) return name + ": called in " + string.Join(", ", callers.Take(3)) + (callers.Count > 3 ? " and " + (callers.Count - 3) + " more blocks" : "");
                return name + ": " + (item.IsSafety ? "no call in this export; the safety program's main block is called by its F-OB"
                                                    : "no block in this export calls it: unless a library block does, it never runs");
            }
            return name + ": called in " + string.Join("; ", calls.Take(3).Select(u => u.Block + ", " + u.Where + CalledWhen(c, u, name))) + (calls.Count > 3 ? " and " + (calls.Count - 3) + " more places" : "");
        }

        static string CalledWhen(Context c, Viewer.Usage call, string name)
        {
            try
            {
                var item = Block(c, call.Block);
                if (item == null || item.Lines.HasValue || call.Network == 0) return "";
                var net = Doc(c, item).Networks.FirstOrDefault(n => n.Index == call.Network)?.Graph;
                var element = net?.Elements.Values.FirstOrDefault(e => e.IsCall && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
                var en = element == null ? null : Feeding(net, element.UId, "en");
                var when = en == null || en.Kind == Viewer.EndpointKind.Powerrail || en.Kind == Viewer.EndpointKind.Open ? "" : " when " + (Inverted(element, "en") ? Not(Fbd(net, null, "", en).Item1) : Fbd(net, null, "", en).Item1);
                return (when == " when TRUE" ? "" : when) + SkippedWhen(c, item, call.Network).text;
            }
            catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { return ""; }
        }

        static Viewer.Endpoint Feeding(Viewer.FlgNet net, string uid, string pin) =>
            net.Wires.FirstOrDefault(w => w.Targets.Any(t => t.Kind == Viewer.EndpointKind.Pin && t.UId == uid && string.Equals(t.Pin, pin, StringComparison.OrdinalIgnoreCase)))?.Source;

        /// <summary>
        /// The jumps of a LAD/FBD block that pass over a network: the bit then keeps its last value, whatever the network says
        /// (real PLC, 2026-12-20: a simulation block that jumps to its end while simulation is off).
        /// </summary>
        static (string text, List<string> operands) SkippedWhen(Context c, OfflineItem item, int network)
        {
            var text = "";
            var operands = new List<string>();
            var doc = Doc(c, item);
            foreach (var n in doc.Networks.Where(n => n.Index < network && n.Graph != null))
                foreach (var jump in n.Graph.Elements.Values.Where(e => !e.IsCall && (e.Name == "Jump" || e.Name == "JumpNot")))
                {
                    var to = Feeding(n.Graph, jump.UId, "label");
                    if (to == null || !n.Graph.Operands.TryGetValue(to.UId, out var label)) continue;
                    if (!doc.Networks.Any(x => x.Index > network && x.Graph != null && x.Graph.Labels.Contains(label.Text, StringComparer.OrdinalIgnoreCase))) continue;
                    var feed = Feeding(n.Graph, jump.UId, "in");
                    var (when, used) = feed == null ? ("TRUE", new List<string>()) : Fbd(n.Graph, null, "", feed);
                    text += "; skipped " + (when == "TRUE" && !Inverted(jump, "in") ? "always" : "when " + (jump.Name == "JumpNot" != Inverted(jump, "in") ? Not(when) : when)) +
                            " (network " + n.Index + " jumps over it to " + label.Text + ")";
                    operands.AddRange(used);
                }
            return (text, operands);
        }

        /// <summary>An output of a timer or counter box: what starts it, from the network the box is in.</summary>
        static (Viewer.Usage at, string text, List<string> operands) InstanceOutput(Context c, string operand, string inBlock)
        {
            var member = Regex.Match(operand, @"^(.+)\.([A-Za-z_]\w*)$");
            if (!member.Success) return (null, null, null);
            var name = member.Groups[1].Value;
            foreach (var u in c.Instances.Where(u => Same(u.Operand, name) && (name[0] != '#' || string.Equals(u.Block, inBlock, StringComparison.OrdinalIgnoreCase))))
            {
                var item = Block(c, u.Block);
                if (item == null || item.Lines.HasValue || u.Network == 0) continue;
                try
                {
                    var net = Doc(c, item).Networks.FirstOrDefault(n => n.Index == u.Network)?.Graph;
                    var box = net?.Elements.Values.FirstOrDefault(e => !e.IsCall && Same(e.Instance, name));
                    if (box == null) continue;
                    var (text, operands) = Fbd(net, null, "", new Viewer.Endpoint { Kind = Viewer.EndpointKind.Pin, UId = box.UId, Pin = member.Groups[2].Value }, inside: true);
                    return (u, "is " + text, operands);
                }
                catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { }
            }
            return SclInstanceOutput(c, name, member.Groups[2].Value, inBlock);
        }

        static readonly Regex TimerType = new Regex(@"^(TON|TOF|TP|TONR|CTU|CTD|CTUD|R_TRIG|F_TRIG)(_L?TIME|_[US]*D?INT)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// The same for a timer, counter or edge called in SCL: "T1".TON(IN := …, PT := …), or #t1(IN := …) of a type the block or the DB
        /// names (planted faults, 2026-12-28: the trace sent the user to "a library block" for a timer called two lines above).
        /// </summary>
        static (Viewer.Usage at, string text, List<string> operands) SclInstanceOutput(Context c, string name, string output, string inBlock)
        {
            var local = name[0] == '#';
            var db = local ? null : c.Export.Items.FirstOrDefault(i => i.Plc == c.Plc && string.Equals("\"" + i.Name + "\"", name, StringComparison.OrdinalIgnoreCase));
            var call = new Regex((local ? "" : @"(?<!\w)") + Regex.Escape(name) + @"(?:\.(?<t>[A-Za-z_]+))?\s*\(", RegexOptions.IgnoreCase);
            foreach (var item in c.Export.Items.Where(i => i.Plc == c.Plc && i.Lines.HasValue && !i.IsLibraryLink && !i.IsTagTable &&
                                                           (!local || string.Equals(i.Name, inBlock, StringComparison.OrdinalIgnoreCase))))
            {
                string code;
                try
                {
                    if (!c.Sources.TryGetValue(item.Name, out code)) c.Sources[item.Name] = code = OfflineExport.ReadText(item.FullPath);
                }
                catch (Exception e) when (!(e is OutOfMemoryException)) { continue; }
                if (code.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0) continue;
                code = WithoutComments(code);
                foreach (Match m in call.Matches(code))
                {
                    var type = m.Groups["t"].Success ? m.Groups["t"].Value
                        : local ? Regex.Match(code, @"(?m)^\s*""?" + Regex.Escape(name.Substring(1)) + @"""?\s*(\{[^}]*\})?\s*:\s*""?(?<t>\w+)", RegexOptions.IgnoreCase).Groups["t"].Value
                        : db?.InstanceOf ?? "";
                    var kind = TimerType.Match(type);
                    if (!kind.Success) continue;
                    var arguments = Arguments(code, m.Index + m.Length);
                    string Argument(string pin) => arguments.TryGetValue(pin, out var v) ? v : null;
                    var preset = Argument("PT") ?? Argument("PV");
                    var starts = new[] { "IN", "CU", "CD", "CLK" }.Select(Argument).Where(v => !string.IsNullOrEmpty(v)).ToList();
                    if (starts.Count == 0) continue;
                    var line = code.Substring(0, m.Index).Count(ch => ch == '\n') + 1;
                    // not called, a timer stands still and its output keeps its last state (planted fault 26: the IF round the call was not named)
                    var around = Around(code.Replace("\r\n", "\n").Split('\n'), line - 1);
                    return (new Viewer.Usage { Block = item.Name, Line = line },
                            "is output " + output + " of " + kind.Groups[1].Value.ToUpperInvariant() + (preset == null ? "" : " (" + (Argument("PT") != null ? "PT " : "PV ") + preset + ")") +
                            ", started by " + string.Join(" / ", starts) + (around.Count == 0 ? "" : "; called only inside: " + string.Join(" / ", around) + ", else it keeps its last state"),
                            starts.Concat(around).SelectMany(v => GlobalOrLocal.Matches(v).Cast<Match>().Select(x => x.Value)).ToList());
                }
            }
            return (null, null, null);
        }

        /// <summary>SCL without its comments, every character else at its place (so the line numbers stay).</summary>
        static string WithoutComments(string code) =>
            Regex.Replace(code, @"'(?:\$.|[^'$\n])*'|""[^""\n]*""|//[^\n]*|\(\*[\s\S]*?\*\)|/\*[\s\S]*?\*/",
                          m => m.Value[0] == '/' || m.Value[0] == '(' ? Regex.Replace(m.Value, @"[^\n]", " ") : m.Value);

        /// <summary>The arguments of a call by pin, from just after its opening bracket: "IN := #a AND (#b), PT := T#2S)".</summary>
        static Dictionary<string, string> Arguments(string code, int from)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var (depth, start, quote) = (0, from, '\0');
            void Add(int end)
            {
                var pair = Regex.Match(code.Substring(start, end - start), @"^\s*(\w+)\s*:=\s*([\s\S]+?)\s*$");
                if (pair.Success) result[pair.Groups[1].Value] = Regex.Replace(pair.Groups[2].Value, @"\s+", " ");
            }
            for (var i = from; i < code.Length; i++)
            {
                var ch = code[i];
                if (quote != '\0') { if (ch == quote) quote = '\0'; continue; }
                if (ch == '\u0022' || ch == '\'') quote = ch;       // " or '
                else if (ch == '(' || ch == '[') depth++;
                else if (ch == ',' && depth == 0) { Add(i); start = i + 1; }
                else if (ch == ')' && depth == 0) { Add(i); break; }
                else if (ch == ')' || ch == ']') depth--;
            }
            return result;
        }

        /// <summary>"an input (%I1.0): it comes from the plant", or null when the operand is no input.</summary>
        static string InputText(Context c, string operand)
        {
            var address = Address(c, operand);
            if (address != null && Regex.IsMatch(address, @"^%[IE]", RegexOptions.IgnoreCase)) return "an input (" + address + "): it comes from the plant";
            // a member of a structured input tag ("Robot_In".status.ready at %I100.0): real PLC, 2026-12-18, 69 of 94 early stops
            var tag = Regex.Match(operand, @"^""([^""]+)""[.\[]");
            if (tag.Success && c.Addresses.TryGetValue(tag.Groups[1].Value, out var whole) && Regex.IsMatch(whole, @"^%[IE]", RegexOptions.IgnoreCase))
                return "an input: part of the input tag \"" + tag.Groups[1].Value + "\" (from " + whole + "): it comes from the plant or a device on the field bus";
            return null;
        }

        static string Address(Context c, string operand) =>
            operand.StartsWith("%", StringComparison.Ordinal) ? operand
            : operand.StartsWith("\"", StringComparison.Ordinal) && c.Addresses.TryGetValue(operand.Trim('"'), out var a) ? a : null;

        static string NotWritten(Context c, string operand)
        {
            var address = Address(c, operand);
            var input = InputText(c, operand);
            if (input != null) return input;
            if (operand.StartsWith("#", StringComparison.Ordinal)) return "a parameter or local of the block: set by its caller or kept from the last cycle";
            // a member of an instance DB is set inside its FB (real PLC, 2026-12-18: traces stopped at "not written" for timers
            // and flags of the function-group FBs)
            var db = Regex.Match(operand, @"^""([^""]+)""[.\[]");
            var instance = db.Success ? c.Export.Items.FirstOrDefault(i => i.Plc == c.Plc && string.Equals(i.Name, db.Groups[1].Value, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(i.InstanceOf)) : null;
            if (instance != null)
            {
                var fb = c.Export.Items.FirstOrDefault(i => i.Plc == c.Plc && string.Equals(i.Name, instance.InstanceOf, StringComparison.OrdinalIgnoreCase) && !i.IsTagTable);
                var call = c.Instances.FirstOrDefault(u => Same(u.Operand, "\"" + instance.Name + "\""));
                return "a value inside \"" + instance.Name + "\", the instance DB of \"" + instance.InstanceOf + "\": set inside that FB" +
                       (call != null ? ", called in " + call.Block + ", " + call.Where : "") +
                       (fb == null || fb.IsLibraryLink ? " (a library block: only a link in the export, look inside it in TIA Portal)" : "; offline_read_networks name='" + instance.InstanceOf + "' shows where");
            }
            // a word is no clock or system memory (planted faults, 2026-12-28: a level at %MD104 was "a memory bit")
            if (address != null && Regex.IsMatch(address, @"^%M[WDL]", RegexOptions.IgnoreCase))
                return "a memory value (" + address + ") no block writes: the HMI, another PLC or online";
            // a memory bit no block writes: often the CPU's system or clock memory (real PLC: "TRUE" at %M2.2), set in the CPU's
            // properties, which are not in an export
            if (address != null && Regex.IsMatch(address, @"^%M", RegexOptions.IgnoreCase))
                return "a memory bit (" + address + ") no block writes: the CPU's system or clock memory if it is set so in the CPU's properties (not in an export), else the HMI or online";
            if (db.Success)
            {
                var item = c.Export.Items.FirstOrDefault(i => i.Plc == c.Plc && string.Equals(i.Name, db.Groups[1].Value, StringComparison.OrdinalIgnoreCase) && !i.IsTagTable);
                if (item != null && item.IsSafety)
                    return "in the safety DB \"" + item.Name + "\", which no block here writes: the safety runtime or F-I/O fill it (not in an export)";
                var inside = item != null ? null : c.Instances.FirstOrDefault(u => Same(u.Operand, "\"" + db.Groups[1].Value + "\""));
                if (inside != null)
                    return "a value inside \"" + db.Groups[1].Value + "\", an instance of " + inside.Context.Replace(" (instance)", "") + " called in " + inside.Block + ", " + inside.Where + ": set inside that block";
                if (item == null && !c.Addresses.ContainsKey(db.Groups[1].Value))
                    return "in \"" + db.Groups[1].Value + "\", which is not in this export (an F-I/O or system DB, or a library DB): look at it in TIA Portal";
            }
            return "not written by the PLC program here (written by the HMI, another PLC, or online)";
        }

        internal static Dictionary<string, string> Tags(OfflineExport export, string plc)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in export.Items.Where(i => i.Plc == plc && i.IsTagTable && !i.IsLibraryLink))
            {
                try
                {
                    foreach (var t in OfflineExport.LoadXml(table.FullPath).Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcTag"))
                    {
                        var list = t.Elements().FirstOrDefault(x => x.Name.LocalName == "AttributeList");
                        var name = list?.Elements().FirstOrDefault(x => x.Name.LocalName == "Name")?.Value;
                        var address = list?.Elements().FirstOrDefault(x => x.Name.LocalName == "LogicalAddress")?.Value?.Replace(" ", "");
                        if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(address)) result[name] = address;
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException)) { }
            }
            return result;
        }

        static readonly Regex GlobalOrLocal = new Regex(@"""[^""]+""(\.[A-Za-z_][\w]*|\[[^\]]*\])*|#[A-Za-z_][\w]*(\.[A-Za-z_][\w]*)*|%[IQMEA][XBWD]?\d+(\.\d)?", RegexOptions.Compiled);

        /// <summary>What must be true for the write: in words, and the operands it depends on.</summary>
        static (string text, List<string> operands) Condition(Context c, Viewer.Usage w, string operand)
        {
            var item = c.Export.Items.FirstOrDefault(i => i.Plc == c.Plc && string.Equals(i.Name, w.Block, StringComparison.OrdinalIgnoreCase) && !i.IsLibraryLink);
            if (item == null) return ("(" + w.Context + ")", new List<string>());
            if (w.Place != null) return ("set by a step action (" + w.Context + "): on while that step is active", new List<string>());
            try
            {
                if (item.Lines.HasValue || w.Network == 0)
                {
                    if (!c.Sources.TryGetValue(item.Name, out var source)) c.Sources[item.Name] = source = OfflineExport.ReadText(item.FullPath);
                    if (!item.Lines.HasValue)
                    {
                        var doc0 = Doc(c, item);
                        source = string.Join("\n", doc0.Networks.Select(n => n.Text ?? ""));
                    }
                    return Scl(source, w.Line, operand);
                }
                var doc = Doc(c, item);
                var net = doc.Networks.FirstOrDefault(n => n.Index == w.Network);
                if (net?.Graph != null)
                {
                    var (condition, uses) = Fbd(net.Graph, operand, w.Context);
                    var skipped = SkippedWhen(c, item, w.Network);
                    return (condition + skipped.text, uses.Concat(skipped.operands).ToList());
                }
                // by the network's language: STL calls have := too (a real PLC: 72 STL lines read as SCL)
                if (net?.Text != null) return string.Equals(net.Language, "SCL", StringComparison.OrdinalIgnoreCase) ? Scl(net.Text, w.Line, operand) : Stl(net.Text, operand, w.Line);
            }
            catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { return ("could not be read (" + PlainWords.Why(e) + ")", new List<string>()); }
            return ("(" + w.Context + ")", new List<string>());
        }

        static Viewer.BlockDocument Doc(Context c, OfflineItem item)
        {
            if (!c.Docs.TryGetValue(item.Name, out var doc)) c.Docs[item.Name] = doc = Viewer.SimaticMl.Parse(OfflineExport.ReadText(item.FullPath), item.TextLanguage);
            return doc;
        }

        // ------------------------------------------------------------ LAD / FBD

        /// <param name="only">Describe just this point of the network (a pin, what feeds a jump) instead of what writes the operand.</param>
        /// <param name="inside">With only: the box's own value (its instance's member), without an inversion drawn at its output.</param>
        static (string, List<string>) Fbd(Viewer.FlgNet net, string operand, string context, Viewer.Endpoint only = null, bool inside = false)
        {
            // pins by name in any case: TIA Portal writes the SR box's pins as s and r1 (real PLC: "set when (open)")
            var feeds = new Dictionary<string, Viewer.Endpoint>(StringComparer.OrdinalIgnoreCase);       // "uid.pin" → what feeds it
            foreach (var wire in net.Wires)
                foreach (var t in wire.Targets.Where(t => t.Kind == Viewer.EndpointKind.Pin))
                    feeds[t.UId + "." + t.Pin] = wire.Source;
            var operands = new List<string>();
            string Op(string uid)
            {
                var text = net.Operands.TryGetValue(uid, out var o) ? o.Text : "?";
                if (o != null && (o.Scope ?? "").EndsWith("Constant", StringComparison.Ordinal) && (o.Scope != "GlobalConstant" || Regex.IsMatch(text, @"^""(TRUE|FALSE)""$", RegexOptions.IgnoreCase)))
                    return text.Trim('"');                                                       // TRUE on a pin is no tag to trace
                if (!Constant(text)) operands.Add(text);
                return text;
            }
            var depth = 0;
            // what arrives at a pin: with the pin's own inversion (real PLCs, 2026-12-29: 80 coils with an inverted input read "on when X"
            // where it is "on when NOT X")
            string Feed(string uid, string pin)
            {
                if (!feeds.TryGetValue(uid + "." + pin, out var src)) return null;
                var v = Describe(src);
                return v != "(open)" && net.Elements.TryGetValue(uid, out var to) && Inverted(to, pin) ? Not(v) : v;
            }
            // what leaves a pin: with the inversion at the box's output
            string Describe(Viewer.Endpoint end) =>
                end.Kind == Viewer.EndpointKind.Pin && net.Elements.TryGetValue(end.UId, out var from) && Inverted(from, end.Pin) ? Not(Inside(end)) : Inside(end);
            string Inside(Viewer.Endpoint end)
            {
                if (++depth > 200) return "…";
                switch (end.Kind)
                {
                    case Viewer.EndpointKind.Powerrail: return "TRUE";
                    case Viewer.EndpointKind.Open: return "(open)";
                    case Viewer.EndpointKind.Operand: return Op(end.UId);
                }
                if (!net.Elements.TryGetValue(end.UId, out var e)) return "?";
                string In(string pin) => Feed(e.UId, pin) ?? "(open)";
                switch (e.Name)
                {
                    case "Contact":
                    case "PContact":
                    case "NContact":
                    {
                        var me = (Feed(e.UId, "operand") ?? "?") + (e.Name == "PContact" ? " (rising edge)" : e.Name == "NContact" ? " (falling edge)" : "");
                        var before = Feed(e.UId, "in");
                        return before == null || before == "TRUE" ? me : Wrap(before) + " AND " + me;
                    }
                    case "A":
                    case "O":
                    case "X":
                    {
                        var word = e.Name == "A" ? " AND " : e.Name == "O" ? " OR " : " XOR ";
                        var ins = Enumerable.Range(1, Math.Max(2, e.Cardinality)).Select(i => "in" + i).Where(p => feeds.ContainsKey(e.UId + "." + p)).Select(p => In(p)).Select(v => e.Name != "A" && (v.Contains(" AND ") || v.Contains(" OR ") || v.Contains(" XOR ")) ? "(" + v + ")" : Wrap(v)).ToList();
                        return string.Join(word, ins);
                    }
                    case "Not": return Not(In("in"));
                    case "Gt": case "Lt": case "Ge": case "Le": case "Eq": case "Ne":
                    {
                        var sign = new Dictionary<string, string> { ["Gt"] = ">", ["Lt"] = "<", ["Ge"] = ">=", ["Le"] = "<=", ["Eq"] = "==", ["Ne"] = "<>" }[e.Name];
                        var cmp = In("in1") + " " + sign + " " + In("in2");
                        var before = Feed(e.UId, "pre");
                        return before == null || before == "TRUE" ? cmp : Wrap(before) + " AND " + cmp;
                    }
                    case "Coil": case "SCoil": case "RCoil":
                        return Feed(e.UId, "in") ?? "(open)";                                         // a coil in the middle passes its input on
                    case "PBox": case "NBox":
                        return Wrap(In("in")) + (e.Name == "PBox" ? " (rising edge)" : " (falling edge)");
                    case "Sr": case "Rs":
                    {
                        var s = Feed(e.UId, "S") ?? Feed(e.UId, "S1") ?? "(open)";
                        var r = Feed(e.UId, "R") ?? Feed(e.UId, "R1") ?? "(open)";
                        return "the memory of an " + e.Name.ToUpperInvariant() + " box (set when " + s + "; reset when " + r + (e.Name == "Sr" ? ", reset wins)" : ", set wins)");
                    }
                    default:
                    {
                        var name = e.IsCall ? "\"" + e.Name + "\"" : e.Name;
                        if (e.IsCall)
                        {
                            // the FB decides inside; what feeds its inputs is where to look next
                            var en = Feed(e.UId, "en");
                            var inputs = e.Parameters.Where(p => p.Section == "Input" || p.Section == "InOut")
                                                     .Select(p => (p.Name, value: feeds.ContainsKey(e.UId + "." + p.Name) ? Feed(e.UId, p.Name) : null))
                                                     .Where(p => p.value != null && p.value != "(open)").ToList();
                            return "output " + end.Pin + " of " + name + (string.IsNullOrEmpty(e.Instance) ? "" : " (instance " + e.Instance + ")") +
                                   (en != null && en != "TRUE" && en != "(open)" ? ", called when " + Wrap(en) : "") +
                                   (inputs.Count == 0 ? "" : "; its inputs: " + string.Join(", ", inputs.Take(6).Select(p => p.Name + " = " + p.value)) + (inputs.Count > 6 ? " and " + (inputs.Count - 6) + " more" : ""));
                        }
                        var start = Feed(e.UId, "IN") ?? Feed(e.UId, "en") ?? Feed(e.UId, "S") ?? Feed(e.UId, "in");
                        var preset = Feed(e.UId, "PT");
                        return "output " + end.Pin + " of " + name + (preset != null ? " (PT " + preset + ")" : "") + (start != null && start != "TRUE" ? ", started by " + Wrap(start) : "");
                    }
                }
            }
            // a constant that decides the whole condition: "… AND false" looked like one more thing to check (real PLC, 2026-12-20)
            bool? Fixed(Viewer.Endpoint end, int level = 0)
            {
                var v = FixedInside(end, level);
                return end?.Kind == Viewer.EndpointKind.Pin && net.Elements.TryGetValue(end.UId, out var from) && Inverted(from, end.Pin) ? !v : v;
            }
            bool? FixedInside(Viewer.Endpoint end, int level)
            {
                if (end == null || level > 50) return null;
                if (end.Kind == Viewer.EndpointKind.Powerrail) return true;
                if (end.Kind == Viewer.EndpointKind.Operand)
                    return net.Operands.TryGetValue(end.UId, out var o) && (o.Scope ?? "").EndsWith("Constant", StringComparison.Ordinal) && bool.TryParse((o.Text ?? "").Trim('"'), out var b) ? b : (bool?)null;
                if (end.Kind != Viewer.EndpointKind.Pin || !net.Elements.TryGetValue(end.UId, out var e) || e.IsCall) return null;
                bool? Pin(string pin)
                {
                    var v = feeds.TryGetValue(e.UId + "." + pin, out var src) ? Fixed(src, level + 1) : null;
                    return Inverted(e, pin) ? !v : v;
                }
                switch (e.Name)
                {
                    case "A":
                    case "O":
                    {
                        var ins = Enumerable.Range(1, Math.Max(1, e.Cardinality)).Select(i => "in" + i).Where(p => feeds.ContainsKey(e.UId + "." + p)).Select(Pin).ToList();
                        var decides = e.Name == "O";
                        return ins.Contains(decides) ? decides : ins.Count > 0 && ins.All(v => v == !decides) ? !decides : (bool?)null;
                    }
                    case "Contact":
                    {
                        var before = feeds.ContainsKey(e.UId + ".in") ? Pin("in") : true;
                        var op = Pin("operand");
                        return before == false || op == false ? false : before == true && op == true ? true : (bool?)null;
                    }
                    case "Not": return !Pin("in");
                    case "Coil": case "SCoil": case "RCoil": return Pin("in");
                    default: return null;
                }
            }
            if (only != null) return (inside ? Inside(only) : Describe(only), operands);
            // the coil, or the box output, that writes the operand
            foreach (var wire in net.Wires.Where(w => w.Source.Kind == Viewer.EndpointKind.Operand && net.Operands.TryGetValue(w.Source.UId, out var o) && Same(o.Text, operand)))
                foreach (var t in wire.Targets.Where(t => t.Kind == Viewer.EndpointKind.Pin && t.Pin == "operand" && net.Elements.ContainsKey(t.UId)))
                {
                    var coil = net.Elements[t.UId];
                    if (coil.Name == "Contact" || coil.Name == "PContact" || coil.Name == "NContact") continue;      // it holds itself: its contact only reads it (planted fault 22)
                    if (coil.Name == "Sr" || coil.Name == "Rs")
                    {
                        var s = Feed(coil.UId, "S") ?? Feed(coil.UId, "S1") ?? "(open)";
                        var r = Feed(coil.UId, "R") ?? Feed(coil.UId, "R1") ?? "(open)";
                        return ("set when " + s + "; reset when " + r + (coil.Name == "Sr" ? " (reset wins)" : " (set wins)"), operands);
                    }
                    var when = Feed(coil.UId, "in") ?? "(open)";
                    var verb = coil.Name == "SCoil" ? "set (S) when " : coil.Name == "RCoil" ? "reset (R) when " : coil.Negated.Contains("operand") || coil.Name == "NCoil" ? "off when " : "on when ";
                    var never = feeds.TryGetValue(coil.UId + ".in", out var wired) && Fixed(wired) == Inverted(coil, "in") && when != "FALSE";
                    return (verb + when + (never ? " (a fixed FALSE is wired in: this is never true)" : ""), operands);
                }
            foreach (var wire in net.Wires.Where(w => w.Source.Kind == Viewer.EndpointKind.Pin && w.Targets.Any(t => t.Kind == Viewer.EndpointKind.Operand && net.Operands.TryGetValue(t.UId, out var o) && Same(o.Text, operand))))
                return ("is " + Describe(wire.Source), operands);
            // an in/out parameter: the called block reads and writes the operand itself (real PLC, 2026-12-29: only "(FB.finished)" was said)
            foreach (var wire in net.Wires.Where(w => w.Source.Kind == Viewer.EndpointKind.Operand && net.Operands.TryGetValue(w.Source.UId, out var o) && Same(o.Text, operand)))
                foreach (var t in wire.Targets.Where(t => t.Kind == Viewer.EndpointKind.Pin && net.Elements.TryGetValue(t.UId, out var to) && to.IsCall))
                {
                    var call = net.Elements[t.UId];
                    if (!call.Parameters.Any(p => p.Section == "InOut" && string.Equals(p.Name, t.Pin, StringComparison.OrdinalIgnoreCase))) continue;
                    return ("is wired to the in/out parameter " + t.Pin + " of \"" + call.Name + "\", which can write it inside; offline_check what='why_off' operand='" +
                            call.Name + "#" + t.Pin + "' shows where", operands);
                }
            return ("(" + context + ")", operands);
        }

        /// <summary>What arrives at one pin of a network, in the words of this check.</summary>
        internal static string ConditionAt(Viewer.FlgNet net, string uid, string pin)
        {
            var from = Feeding(net, uid, pin);
            if (from == null) return "(open)";
            var text = Fbd(net, null, "", from).Item1;
            return text != "(open)" && net.Elements.TryGetValue(uid, out var e) && Inverted(e, pin) ? Not(text) : text;
        }

        static bool Inverted(Viewer.Element e, string pin) => pin != null && e.Negated.Contains(pin, StringComparer.OrdinalIgnoreCase);

        /// <summary>The opposite: NOT "a", but NOT ("a" AND "b"): without the brackets it reads as (NOT "a") AND "b".</summary>
        static string Not(string text)
        {
            if (text == "TRUE") return "FALSE";                                                   // the power rail
            var plain = Regex.Replace(text, @"""[^""]*""", "_");
            return Regex.IsMatch(plain, @" (AND|OR|XOR|==|<>|<=|>=|<|>|of) |^NOT |, ") ? "NOT (" + text + ")" : "NOT " + text;
        }

        /// <summary>NOT (…) as a whole: it needs no more brackets.</summary>
        static bool IsWholeNot(string text)
        {
            if (!text.StartsWith("NOT (", StringComparison.Ordinal) || text[text.Length - 1] != ')') return false;
            var (level, quoted) = (0, false);
            for (var i = 4; i < text.Length; i++)
            {
                if (text[i] == '\u0022') quoted = !quoted;
                else if (!quoted && text[i] == '(') level++;
                else if (!quoted && text[i] == ')' && --level == 0) return i == text.Length - 1;
            }
            return false;
        }

        static string Wrap(string text) => IsWholeNot(text) ? text : text.Contains(" OR ") || text.Contains(" XOR ") || (text.Contains(" AND ") && text.StartsWith("NOT ", StringComparison.Ordinal)) ? "(" + text + ")" : text;

        static bool Constant(string text) => string.IsNullOrEmpty(text) || !(text[0] == '"' || text[0] == '#' || text[0] == '%');

        // ------------------------------------------------------------ SCL / STL

        static (string, List<string>) Scl(string source, int line, string operand)
        {
            var lines = source.Replace("\r\n", "\n").Split('\n');
            var bare = operand.Replace(" ", "");
            var at = line > 0 && line <= lines.Length && lines[line - 1].Replace(" ", "").Contains(bare) ? line - 1
                   : Array.FindIndex(lines, l => Regex.IsMatch(l.Replace(" ", ""), Regex.Escape(bare) + @":="));
            if (at < 0) return ("(SCL)", new List<string>());
            var assignment = lines[at].Trim();
            var conditions = Around(lines, at);
            var text = (at + 1 != line ? "line " + (at + 1) + ": " : "") + assignment + (conditions.Count > 0 ? "  inside: " + string.Join(" / ", conditions) : "");
            var right = assignment.Substring(Math.Max(0, assignment.IndexOf(":=", StringComparison.Ordinal) + 2));
            var operands = GlobalOrLocal.Matches(right + " " + string.Join(" ", conditions)).Cast<Match>().Select(m => m.Value).Where(o => !Same(o, operand)).ToList();
            return (text, operands);
        }

        /// <summary>The IF / ELSIF / CASE lines a line of SCL sits in, by its indent, outermost first.</summary>
        static List<string> Around(string[] lines, int at)
        {
            var conditions = new List<string>();
            var indent = Indent(lines[at]);
            for (var i = at - 1; i >= 0 && indent > 0; i--)
            {
                var l = lines[i];
                if (l.Trim().Length == 0 || Indent(l) >= indent) continue;
                var t = l.Trim();
                if (Regex.IsMatch(t, @"^(IF|ELSIF|WHILE|CASE|FOR)\b", RegexOptions.IgnoreCase)) conditions.Insert(0, t.TrimEnd());
                else if (Regex.IsMatch(t, @"^ELSE\b", RegexOptions.IgnoreCase)) conditions.Insert(0, "ELSE (of the IF above)");
                indent = Indent(l);
            }
            return conditions;
        }

        static int Indent(string line) => line.Length - line.TrimStart(' ', '\t').Length + line.Take(line.Length - line.TrimStart(' ', '\t').Length).Count(ch => ch == '\t') * 3;

        // what makes the result an assignment uses: bit logic, brackets, edges, compares and the loads before them
        static readonly Regex StlLogic = new Regex(@"^\s*((A|AN|O|ON|X|XN|U|UN)\(?|\)|NOT|FP|FN|SET|CLR|L|(==|<>|>=|<=|>|<)[IDR])(\s|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        static (string, List<string>) Stl(string text, string operand, int line)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n').Select(l => { var cut = l.IndexOf("//", StringComparison.Ordinal); return (cut >= 0 ? l.Substring(0, cut) : l).Trim(); }).ToList();
            var bare = operand.Replace(" ", "");
            var written = new Regex(@"^(=|S|R)\s+", RegexOptions.IgnoreCase);
            var at = line > 0 && line <= lines.Count && written.IsMatch(lines[line - 1]) && lines[line - 1].Replace(" ", "").Contains(bare) ? line - 1
                   : lines.FindIndex(l => written.IsMatch(l) && l.Substring(1).Replace(" ", "").TrimEnd(';').Equals(bare, StringComparison.OrdinalIgnoreCase));
            if (at < 0)
                return (line > 0 && line <= lines.Count && lines[line - 1].Length > 0 ? "written by '" + lines[line - 1] + "'" : "(STL)", new List<string>());
            // = S R in a row share one result (a real PLC: "A x; = y; S z"): step over them, then take the logic back to the last assignment
            var end = at;
            while (end > 0 && (written.IsMatch(lines[end - 1]) || lines[end - 1].Length == 0)) end--;
            var first = end;
            while (first > 0 && (StlLogic.IsMatch(lines[first - 1]) || lines[first - 1].Length == 0)) first--;
            var chain = lines.Skip(first).Take(end - first).Where(l => l.Length > 0).ToList();
            var verb = lines[at].StartsWith("S", StringComparison.OrdinalIgnoreCase) ? "set (S)" : lines[at].StartsWith("R", StringComparison.OrdinalIgnoreCase) ? "reset (R)" : "assigned (=)";
            var operands = GlobalOrLocal.Matches(string.Join(" ", chain)).Cast<Match>().Select(m => m.Value).ToList();
            return (verb + " after: " + (chain.Count == 0 ? "(the result of the lines before)" : string.Join("; ", chain)), operands);
        }
    }
}
