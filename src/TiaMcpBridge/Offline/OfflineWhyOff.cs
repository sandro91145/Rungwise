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
    internal static class OfflineWhyOff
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
            public HashSet<string> Seen = new HashSet<string>(StringComparer.Ordinal);
            public List<string> Lines = new List<string>();
            public bool Cut;
        }

        public static Dictionary<string, object> Check(OfflineExport export, string plc, string operand)
        {
            if (string.IsNullOrWhiteSpace(operand))
                throw new UserError("what='why_off' needs 'operand': the output or memory bit to trace, e.g. \"Conveyor_Run\" or %Q10.0.");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var wanted = Normal(operand);
            var c = new Context
            {
                Export = export, Plc = plc,
                Writes = OfflineExports.AllUsages(export, plc).Where(u => u.Access == "W" || u.Access == "RW").ToList(),
                Instances = OfflineExports.AllUsages(export, plc).Where(u => u.Access == "Call" && (u.Context ?? "").EndsWith(" (instance)", StringComparison.Ordinal)).ToList(),
                Addresses = Tags(export, plc),
            };
            Trace(c, wanted, null, 0);
            var direct = c.Writes.Count(u => Same(u.Operand, wanted));
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "why_off",
                ["operand"] = wanted,
                ["result"] = direct == 0 ? wanted + " is not written by the PLC program in this export."
                    : wanted + " is written in " + direct + (direct == 1 ? " place" : " places") + "; what must be true for it to be on, and where each condition comes from (" + MaxDepth + " levels):",
                ["trace"] = c.Lines,
                ["no_live_values"] = "The export holds no live values: this shows what the program needs, not what is true now. Check the conditions online in TIA Portal (a watch table).",
                ["read_only"] = "Read from the exported files, without TIA Portal.",
            };
            if (c.Cut) answer["left_out"] = "The trace is cut at " + MaxLines + " lines; trace a condition on its own with operand=… .";
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return answer;
        }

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
            if (!c.Seen.Add(key)) { if (depth > 0) Add(c, depth, label + "traced above"); return; }
            var writes = c.Writes.Where(u => Same(u.Operand, operand) && (!operand.StartsWith("#", StringComparison.Ordinal) || string.Equals(u.Block, inBlock, StringComparison.OrdinalIgnoreCase)))
                                 .GroupBy(u => u.Block + "|" + u.Network + "|" + u.Line + "|" + u.Place).Select(g => g.First()).ToList();
            if (writes.Count == 0)
            {
                if (depth > 0) Add(c, depth, label + NotWritten(c, operand));
                return;
            }
            foreach (var w in writes)
            {
                var (text, operands) = Condition(c, w, operand);
                var where = w.Block + ", " + w.Where;
                Add(c, depth, label + where + ": " + text);
                if (depth + 1 >= MaxDepth) continue;
                foreach (var o in operands.Distinct(StringComparer.OrdinalIgnoreCase)) Trace(c, o, w.Block, depth + 1);
            }
        }

        static string NotWritten(Context c, string operand)
        {
            var address = operand.StartsWith("%", StringComparison.Ordinal) ? operand
                        : operand.StartsWith("\"", StringComparison.Ordinal) && c.Addresses.TryGetValue(operand.Trim('"'), out var a) ? a : null;
            if (address != null && Regex.IsMatch(address, @"^%[IE]", RegexOptions.IgnoreCase)) return "an input (" + address + "): it comes from the plant";
            // a member of a structured input tag ("Robot_In".status.ready at %I100.0): real PLC, 2026-12-18, 69 of 94 early stops
            var tag = Regex.Match(operand, @"^""([^""]+)""[.\[]");
            if (tag.Success && c.Addresses.TryGetValue(tag.Groups[1].Value, out var whole) && Regex.IsMatch(whole, @"^%[IE]", RegexOptions.IgnoreCase))
                return "an input: part of the input tag \"" + tag.Groups[1].Value + "\" (from " + whole + "): it comes from the plant or a device on the field bus";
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
            // a memory bit no block writes: often the CPU's system or clock memory (real PLC: "TRUE" at %M2.2), set in the CPU's
            // properties, which are not in an export
            if (address != null && Regex.IsMatch(address, @"^%M", RegexOptions.IgnoreCase))
                return "a memory bit (" + address + ") no block writes: the CPU's system or clock memory if it is set so in the CPU's properties (not in an export), else the HMI or online";
            if (db.Success)
            {
                var item = c.Export.Items.FirstOrDefault(i => i.Plc == c.Plc && string.Equals(i.Name, db.Groups[1].Value, StringComparison.OrdinalIgnoreCase) && !i.IsTagTable);
                if (item != null && item.IsSafety)
                    return "in the safety DB \"" + item.Name + "\", which no block here writes: the safety runtime or F-I/O fill it (not in an export)";
                if (item == null && !c.Addresses.ContainsKey(db.Groups[1].Value))
                    return "in \"" + db.Groups[1].Value + "\", which is not in this export (an F-I/O or system DB, or a library DB): look at it in TIA Portal";
            }
            return "not written by the PLC program here (written by the HMI, another PLC, or online)";
        }

        static Dictionary<string, string> Tags(OfflineExport export, string plc)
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
                if (net?.Graph != null) return Fbd(net.Graph, operand, w.Context);
                // by the network's language: STL calls have := too (a real PLC: 72 STL lines read as SCL)
                if (net?.Text != null) return string.Equals(net.Language, "SCL", StringComparison.OrdinalIgnoreCase) ? Scl(net.Text, w.Line, operand) : Stl(net.Text, operand, w.Line);
            }
            catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { return ("could not be read (" + PlainWords.Why(e) + ")", new List<string>()); }
            return ("(" + w.Context + ")", new List<string>());
        }

        static Viewer.BlockDocument Doc(Context c, OfflineItem item)
        {
            if (!c.Docs.TryGetValue(item.Name, out var doc)) c.Docs[item.Name] = doc = Viewer.SimaticMl.Parse(OfflineExport.ReadText(item.FullPath));
            return doc;
        }

        // ------------------------------------------------------------ LAD / FBD

        static (string, List<string>) Fbd(Viewer.FlgNet net, string operand, string context)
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
            string Feed(string uid, string pin) => feeds.TryGetValue(uid + "." + pin, out var src) ? Describe(src) : null;
            string Describe(Viewer.Endpoint end)
            {
                if (++depth > 200) return "…";
                switch (end.Kind)
                {
                    case Viewer.EndpointKind.Powerrail: return "TRUE";
                    case Viewer.EndpointKind.Open: return "(open)";
                    case Viewer.EndpointKind.Operand: return Op(end.UId);
                }
                if (!net.Elements.TryGetValue(end.UId, out var e)) return "?";
                var negated = e.Negated;
                string In(string pin) { var v = Feed(e.UId, pin) ?? "(open)"; return negated.Contains(pin) ? "NOT " + Wrap(v) : v; }
                switch (e.Name)
                {
                    case "Contact":
                    case "PContact":
                    case "NContact":
                    {
                        var op = Feed(e.UId, "operand") ?? "?";
                        var me = (negated.Contains("operand") ? "NOT " : "") + op + (e.Name == "PContact" ? " (rising edge)" : e.Name == "NContact" ? " (falling edge)" : "");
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
                    case "Not": return "NOT " + Wrap(In("in"));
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
            // the coil, or the box output, that writes the operand
            foreach (var wire in net.Wires.Where(w => w.Source.Kind == Viewer.EndpointKind.Operand && net.Operands.TryGetValue(w.Source.UId, out var o) && Same(o.Text, operand)))
                foreach (var t in wire.Targets.Where(t => t.Kind == Viewer.EndpointKind.Pin && t.Pin == "operand" && net.Elements.ContainsKey(t.UId)))
                {
                    var coil = net.Elements[t.UId];
                    if (coil.Name == "Sr" || coil.Name == "Rs")
                    {
                        var s = Feed(coil.UId, "S") ?? Feed(coil.UId, "S1") ?? "(open)";
                        var r = Feed(coil.UId, "R") ?? Feed(coil.UId, "R1") ?? "(open)";
                        return ("set when " + s + "; reset when " + r + (coil.Name == "Sr" ? " (reset wins)" : " (set wins)"), operands);
                    }
                    var when = Feed(coil.UId, "in") ?? "(open)";
                    var verb = coil.Name == "SCoil" ? "set (S) when " : coil.Name == "RCoil" ? "reset (R) when " : coil.Negated.Contains("operand") || coil.Name == "NCoil" ? "off when " : "on when ";
                    return (verb + when, operands);
                }
            foreach (var wire in net.Wires.Where(w => w.Source.Kind == Viewer.EndpointKind.Pin && w.Targets.Any(t => t.Kind == Viewer.EndpointKind.Operand && net.Operands.TryGetValue(t.UId, out var o) && Same(o.Text, operand))))
                return ("is " + Describe(wire.Source), operands);
            return ("(" + context + ")", operands);
        }

        static string Wrap(string text) => text.Contains(" OR ") || text.Contains(" XOR ") || (text.Contains(" AND ") && text.StartsWith("NOT ", StringComparison.Ordinal)) ? "(" + text + ")" : text;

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
            // the IF / ELSIF / CASE lines it sits in, outermost first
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
            var text = (at + 1 != line ? "line " + (at + 1) + ": " : "") + assignment + (conditions.Count > 0 ? "  inside: " + string.Join(" / ", conditions) : "");
            var right = assignment.Substring(Math.Max(0, assignment.IndexOf(":=", StringComparison.Ordinal) + 2));
            var operands = GlobalOrLocal.Matches(right + " " + string.Join(" ", conditions)).Cast<Match>().Select(m => m.Value).Where(o => !Same(o, operand)).ToList();
            return (text, operands);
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
