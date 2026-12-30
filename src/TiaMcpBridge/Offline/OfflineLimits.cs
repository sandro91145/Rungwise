using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// "Timers and limits at a glance" (reviewer, 2026-12-18): every timer preset and every constant a value is compared with,
    /// per block, in one list, so two mirror lines can be compared by eye and an odd value stands out; with a second PLC or
    /// export, the same values side by side.
    /// </summary>
    internal static class OfflineLimits
    {
        static readonly Regex SclCompare = new Regex(
            @"(?<a>[#""%\w][\w.""#\[\]%]*)\s*(?<op><=|>=|<>|(?<![:<>=])=(?!=)|<|>)\s*(?<b>-?\d[\w.#:+\-]*|[A-Za-z_0-9]+#[\w.:+\-]+|""[^""]+"")", RegexOptions.Compiled);
        static readonly Regex SclCompareLeft = new Regex(
            @"(?<b>-?\d[\w.#:+\-]*|[A-Za-z_0-9]+#[\w.:+\-]+|""[^""]+"")\s*(?<op><=|>=|<>|(?<![:<>=])=(?!=)|<|>)\s*(?<a>[#""%][\w.""#\[\]%]*)", RegexOptions.Compiled);
        static readonly Regex Preset = new Regex(@"\b(?<pin>PT|TV)\s*:=\s*(?<v>[^,)\s;]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex StlLoad = new Regex(@"^\s*L\s+(?<v>\S+)", RegexOptions.Compiled);
        static readonly Regex StlCompare = new Regex(@"^\s*(?<op>==|<>|>=|<=|>|<)(?<t>[IDR])\b", RegexOptions.Compiled);
        static readonly Regex StlTimer = new Regex(@"^\s*(?<op>SP|SE|SD|SS|SF)\s+(?<t>\S+)", RegexOptions.Compiled);

        /// <summary>A declaration with its comment in an exported source: "Pressure : Real;   // in bar".</summary>
        static readonly Regex SclMember = new Regex(@"^[ \t]*""?(?<name>\w+)""?[ \t]*(?:\{[^}\n]*\}[ \t]*)?:(?!=)[^;\n]*;[ \t]*//[ \t]*(?<comment>[^\r\n]+)", RegexOptions.Compiled | RegexOptions.Multiline);

        const int Repeated = 5;

        /// <summary>A number or a typed literal (T#5S, UINT#65_295, DW#16#FF); not an expression such as (DINT_TO_TIME(#x)) (a real PLC: 16 such lines).</summary>
        internal static bool Constant(string text) =>
            !string.IsNullOrEmpty(text) && (Regex.IsMatch(text.Trim(), @"^(-?\d[\w.:+\-]*|[A-Za-z_0-9]+#[\w.:+\-#]+)$") || UserConstant(text) != null);

        /// <summary>The PLC constants of the PLC being read (MAX_SPEED → 1500); set while ReadAll runs on this thread.</summary>
        [ThreadStatic] static Dictionary<string, string> userConstants;

        /// <summary>The value of a user constant named by the text ("MAX_SPEED" or MAX_SPEED), or null.</summary>
        internal static string UserConstant(string text)
        {
            if (userConstants == null || userConstants.Count == 0 || string.IsNullOrWhiteSpace(text)) return null;
            var name = text.Trim();
            if (name.Length > 1 && name[0] == '"' && name[name.Length - 1] == '"') name = name.Substring(1, name.Length - 2);
            return userConstants.TryGetValue(name, out var value) ? value : null;
        }

        static readonly Regex Number = new Regex(@"-?\d[\d_.]*(?:[eE][+\-]?\d+)?$|[A-Za-z_]+#[\w.:+\-]+$", RegexOptions.Compiled);

        /// <summary>
        /// A limit, not a state check: on a real PLC 2,202 comparisons, most "x &lt;&gt; 0", "state == 2" or "message == 13000".
        /// Kept: an ordering comparison (&lt; &gt; &lt;= &gt;=) or any comparison with a time or a real number; left out: a
        /// comparison with zero, and = == &lt;&gt; with a whole number or a bit pattern.
        /// </summary>
        static bool IsLimit(string text)
        {
            var m = Regex.Match(text, @"^(?<a>.+?) (?<op>==|<>|>=|<=|=|>|<|in|outside) (?<b>.+)$");
            if (!m.Success) return true;
            var constants = new[] { m.Groups["a"].Value, m.Groups["b"].Value }.SelectMany(s => s.Split(new[] { " … " }, StringSplitOptions.None)).Where(Constant)
                .Select(c => UserConstant(c) ?? c).ToList();
            if (constants.Any(IsZeroValue)) return false;
            var op = m.Groups["op"].Value;
            if (op != "==" && op != "=" && op != "<>") return true;
            return constants.Any(c => c.Contains(".") && !c.Contains("#") || Regex.IsMatch(c, @"^(L?TIME|L?T|S5T|DATE|TOD|TIME_OF_DAY|LTOD|DT|REAL|LREAL)#", RegexOptions.IgnoreCase));
        }

        static bool IsZeroValue(string c)
        {
            var digits = c.Contains("#") ? c.Substring(c.LastIndexOf('#') + 1) : c;
            digits = Regex.Replace(digits, @"(ms|s|m|h|d)$", "", RegexOptions.IgnoreCase).Replace("_", "");
            return Regex.IsMatch(digits, @"^-?0+(\.0+)?$");
        }

        sealed class Value
        {
            public string Block;
            public string Place;         // "network 2", "line 14", "transition T3", "step 4"
            public string Label;         // "TON", "compare", "supervision time"
            public string Text;
            public string Note;          // the comment of the tag or member that is compared: often its unit
            public string Key;           // block|place|label|n: pairs the same value of two PLCs
        }

        public static Dictionary<string, object> Check(OfflineExport export, string plc, int? limit, string otherExport, string otherPlc)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var left = Read(export, plc);
            var max = limit ?? 100;
            if (string.IsNullOrWhiteSpace(otherExport) && string.IsNullOrWhiteSpace(otherPlc))
            {
                // the same line in many blocks is generated or copied code (a real PLC: "#x >= UINT#65_295" in 56 blocks), not a
                // plant limit: said once with its count, so an odd value is not lost among them
                string Line(Value v) => (v.Label == "compare" ? "" : v.Label + " ") + v.Text;
                var repeated = left.GroupBy(Line).Where(g => g.Select(v => v.Block).Distinct().Count() >= Repeated)
                                   .OrderByDescending(g => g.Select(v => v.Block).Distinct().Count()).ToList();
                var common = new HashSet<string>(repeated.Select(g => g.Key), StringComparer.Ordinal);
                var byBlock = left.Where(v => !common.Contains(Line(v))).GroupBy(v => v.Block).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
                var answer = new Dictionary<string, object>
                {
                    ["export"] = export.Name + "/" + plc,
                    ["check"] = "timers_and_limits",
                    ["result"] = left.Count(v => v.Label != "compare") + " timer presets and supervision times and " + left.Count(v => v.Label == "compare") +
                                 " compared constants in " + left.Select(v => v.Block).Distinct().Count() + " blocks.",
                    ["by_block"] = byBlock.Take(max).ToDictionary(g => g.Key, g => (object)g.Select(v => v.Place + ": " + Line(v) + (v.Note == null ? "" : " // " + v.Note)).ToList()),
                    ["read_only"] = "Read from the exported files, without TIA Portal. The values are those of the program, not online values.",
                    ["comments"] = "After // stands the comment of the compared tag or member, for a person to check the unit; the bridge does not judge it.",
                    ["state_checks_left_out"] = stateChecks + " comparisons with zero, or equal / not equal to a whole number or bit pattern (a state, a step, a message number), are not limits and not listed.",
                    ["not_listed"] = "GRAPH step times left at TIA Portal's defaults (T#10S, T#7S); constants in the networks of library blocks (only links in the export).",
                };
                if (repeated.Count > 0)
                    answer["in_many_blocks"] = repeated.Take(max).ToDictionary(g => g.Key, g =>
                    {
                        var blocks = g.Select(v => v.Block).Distinct().ToList();
                        return (object)("in " + blocks.Count + " blocks (" + string.Join(", ", blocks.Take(3)) + (blocks.Count > 3 ? ", …" : "") + ")");
                    });
                if (byBlock.Count > max) answer["left_out"] = (byBlock.Count - max) + " more blocks: pass limit=N.";
                answer["hint"] = "other_plc or other_export shows the same values of a second PLC side by side.";
                answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
                if (limit == null) Tia.PlcOps.FitAnswer(answer, new List<Dictionary<string, object>>());
                return answer;
            }

            var other = string.IsNullOrWhiteSpace(otherExport) ? export : OfflineExports.FindOrOpen(otherExport);
            var plc2 = OfflineExports.ResolvePlc(other, otherPlc ?? (other == export ? null : plc));
            if (other == export && plc2 == plc)
                throw new UserError("other_plc names the same PLC (" + plc + "): name a second PLC of the export, or give other_export (a second export folder).");
            var right = Read(other, plc2);
            var l = left.GroupBy(v => v.Key).ToDictionary(g => g.Key, g => g.First());
            var r = right.GroupBy(v => v.Key).ToDictionary(g => g.Key, g => g.First());
            string Where(Value v) => v.Block + ", " + v.Place + ": " + (v.Label == "compare" ? "" : v.Label + " ");
            var differ = l.Keys.Where(r.ContainsKey).Where(k => l[k].Text != r[k].Text).OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                          .Select(k => Where(l[k]) + l[k].Text + "  |  " + r[k].Text).ToList();
            var same = l.Keys.Count(k => r.ContainsKey(k) && l[k].Text == r[k].Text);
            var onlyLeft = l.Keys.Where(k => !r.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Select(k => Where(l[k]) + l[k].Text).ToList();
            var onlyRight = r.Keys.Where(k => !l.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase).Select(k => Where(r[k]) + r[k].Text).ToList();
            var two = new Dictionary<string, object>
            {
                ["left"] = export.Name + "/" + plc,
                ["right"] = other.Name + "/" + plc2,
                ["check"] = "timers_and_limits",
                ["result"] = differ.Count + " differ, " + same + " the same, " + onlyLeft.Count + " only on the left, " + onlyRight.Count + " only on the right " +
                             "(paired by block name and place).",
                ["differ"] = differ.Take(max).ToList(),
                ["read_only"] = "Read from the exported files, without TIA Portal. The values are those of the program, not online values.",
            };
            if (differ.Count > max) two["differ_left_out"] = (differ.Count - max) + " more: pass limit=N.";
            if (onlyLeft.Count > 0) two["only_left"] = onlyLeft.Take(max).ToList();
            if (onlyRight.Count > 0) two["only_right"] = onlyRight.Take(max).ToList();
            two["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            if (limit == null) Tia.PlcOps.FitAnswer(two, (List<string>)two["differ"]);
            return two;
        }

        [ThreadStatic] static int stateChecks;

        /// <summary>
        /// What one export's PLC holds, read once per opened export (reviewer, 2026-12-18: 3 to 4 s on every call on a real PLC,
        /// 7 to 9 s on one twice that size, and what='all' asks it each time). A new offline_open makes a new export, so a new read.
        /// </summary>
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OfflineExport, Dictionary<string, (List<Value> values, int stateChecks, List<OfflineOddLogic.Finding> odd, int cannotTell)>> Cache =
            new System.Runtime.CompilerServices.ConditionalWeakTable<OfflineExport, Dictionary<string, (List<Value>, int, List<OfflineOddLogic.Finding>, int)>>();

        /// <summary>The findings of OfflineOddLogic, collected in the same pass; cannotTell: bits only set that the HMI, a word or a called block may reset.</summary>
        internal static (List<OfflineOddLogic.Finding> found, int cannotTell) Odd(OfflineExport export, string plc)
        {
            Read(export, plc);
            var byPlc = Cache.GetOrCreateValue(export);
            lock (byPlc) { var hit = byPlc[plc ?? ""]; return (hit.odd, hit.cannotTell); }
        }

        static List<Value> Read(OfflineExport export, string plc)
        {
            var byPlc = Cache.GetOrCreateValue(export);
            lock (byPlc)
            {
                if (byPlc.TryGetValue(plc ?? "", out var hit)) { stateChecks = hit.stateChecks; return hit.values; }
                var values = ReadAll(export, plc, out var odd, out var cannotTell);
                byPlc[plc ?? ""] = (values, stateChecks, odd, cannotTell);
                return values;
            }
        }

        static List<Value> ReadAll(OfflineExport export, string plc, out List<OfflineOddLogic.Finding> odd, out int cannotTell)
        {
            var values = new List<Value>();
            var collected = new OfflineOddLogic.Collected();
            stateChecks = 0;
            userConstants = OfflineTagNotes.ConstantsOf(export, plc);
            try { ReadBlocks(export, plc, values, collected); }
            finally { userConstants = null; }
            (odd, cannotTell) = OfflineOddLogic.Finish(collected, export, plc);
            return values;
        }

        static void ReadBlocks(OfflineExport export, string plc, List<Value> values, OfflineOddLogic.Collected odd)
        {
            foreach (var item in export.Items.Where(i => i.Plc == plc && !i.IsLibraryLink && (i.Type == "FB" || i.Type == "FC" || i.Type == "OB"))
                                             .OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                var block = item.Name + (item.IsSafety ? " (safety block)" : "");
                var counts = new Dictionary<string, int>(StringComparer.Ordinal);
                var own = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                void Add(string place, string label, string text)
                {
                        if (label == "compare" && !IsLimit(text)) { stateChecks++; return; }
                    var k = block + "|" + place + "|" + label;
                    counts[k] = counts.TryGetValue(k, out var n) ? n + 1 : 1;
                    values.Add(new Value { Block = block, Place = place, Label = label, Text = OfflineTagNotes.WithValues(text, userConstants), Note = label == "compare" ? OfflineTagNotes.CommentIn(text, export, plc, own) : null, Key = k + "|" + counts[k] });
                }
                try
                {
                    var text = OfflineExport.ReadText(item.FullPath);
                    var switches = new List<object>();
                    if (item.Lines.HasValue)
                    {
                        foreach (Match m in SclMember.Matches(text)) own[m.Groups["name"].Value] = m.Groups["comment"].Value.Trim();
                        Code(text, "line ", 0, Add);
                        OfflineOddLogic.Text(odd, item.Name, "", text, !string.Equals(item.Language, "STL", StringComparison.OrdinalIgnoreCase), switches);
                        OfflineOddLogic.Block(odd, item.Name, switches);
                        continue;
                    }
                    var doc = Viewer.SimaticMl.Parse(text, item.TextLanguage);
                    OfflineTagNotes.MemberComments(doc, own);
                    foreach (var net in doc.Networks)
                    {
                        Network(net, "network " + net.Index, Add);
                        if (net.Graph != null) OfflineOddLogic.Network(odd, item.Name, "network " + net.Index, net.Graph, switches);
                        else if (!string.IsNullOrEmpty(net.Text)) OfflineOddLogic.Text(odd, item.Name, "network " + net.Index + ", ", net.Text, string.Equals(net.Language, "SCL", StringComparison.OrdinalIgnoreCase), switches);
                    }
                    OfflineOddLogic.Block(odd, item.Name, switches);
                    foreach (var seq in doc.Graph?.Sequences ?? new List<Viewer.GraphSequence>())
                    {
                        foreach (var step in seq.Steps)
                        {
                            // TIA Portal gives every step T#10S and T#7S: only a time someone set is a limit
                            if (Constant(step.MaximumStepTime) && !IsZero(step.MaximumStepTime) && !Same(step.MaximumStepTime, "T#10S")) Add("step " + step.Number, "supervision time", step.MaximumStepTime);
                            if (Constant(step.WarningTime) && !IsZero(step.WarningTime) && !Same(step.WarningTime, "T#7S")) Add("step " + step.Number, "warning time", step.WarningTime);
                            foreach (var s in step.Supervisions) Network(s, "step " + step.Number + " supervision", Add);
                        }
                        foreach (var t in seq.Transitions) Network(t.Condition, "transition T" + t.Number, Add);
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { /* a block that cannot be read: offline_open lists it */ }
            }
        }

        static bool Same(string a, string b) => string.Equals(a.Replace("_", ""), b, StringComparison.OrdinalIgnoreCase);

        static bool IsZero(string time) => Regex.IsMatch(time, @"^T#0(ms|s)?$", RegexOptions.IgnoreCase);

        static void Network(Viewer.Network net, string place, Action<string, string, string> add)
        {
            if (net == null) return;
            if (net.Graph != null)
            {
                foreach (var v in Viewer.FbdChanges.Values(net)) add(place, v.Key, v.Value);
                return;
            }
            if (!string.IsNullOrEmpty(net.Text)) Code(net.Text, place + " line ", 0, add);
        }

        /// <summary>SCL and STL code: comparisons with a constant, PT/TV presets of timer calls, STL loads before a compare or an S5 timer.</summary>
        static void Code(string text, string place, int first, Action<string, string, string> add)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var loads = new List<string>();
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var cut = line.IndexOf("//", StringComparison.Ordinal);
                if (cut >= 0) line = line.Substring(0, cut);
                if (line.Trim().Length == 0) continue;
                var where = place + (first + i + 1);
                var stl = StlLoad.Match(line);
                if (stl.Success) { loads.Add(stl.Groups["v"].Value.TrimEnd(';')); if (loads.Count > 2) loads.RemoveAt(0); continue; }
                var cmp = StlCompare.Match(line);
                if (cmp.Success)
                {
                    if (loads.Count == 2 && (Constant(loads[0]) || Constant(loads[1]))) add(where, "compare", loads[0] + " " + cmp.Groups["op"].Value + " " + loads[1]);
                    continue;
                }
                var timer = StlTimer.Match(line);
                if (timer.Success)
                {
                    if (loads.Count > 0 && Constant(loads[loads.Count - 1])) add(where, timer.Groups["op"].Value + " " + timer.Groups["t"].Value.TrimEnd(';'), "= " + loads[loads.Count - 1]);
                    continue;
                }
                foreach (Match m in Preset.Matches(line))
                    if (Constant(m.Groups["v"].Value)) add(where, "timer", m.Groups["pin"].Value.ToUpperInvariant() + " = " + m.Groups["v"].Value);
                var code = Preset.Replace(line, "");
                foreach (Match m in SclCompare.Matches(code))
                    if (!Constant(m.Groups["a"].Value) && Constant(m.Groups["b"].Value)) add(where, "compare", m.Groups["a"].Value + " " + m.Groups["op"].Value + " " + m.Groups["b"].Value);
                foreach (Match m in SclCompareLeft.Matches(code))
                    if (Constant(m.Groups["b"].Value)) add(where, "compare", m.Groups["b"].Value + " " + m.Groups["op"].Value + " " + m.Groups["a"].Value);
            }
        }
    }
}
