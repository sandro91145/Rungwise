using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// Six more things worth a look (the owner, 2026-12-29; docs/PLANTED-FAULTS.md): a timer with time 0, an output that is set and
    /// nowhere reset, a contact and its opposite in series, an output assigned twice in one SCL block, on and off limits that
    /// overlap, one timer or counter instance called in two places. A list to check, never a verdict.
    /// The blocks are read in the pass of <see cref="OfflineLimits"/>, which reads every code block anyway.
    /// </summary>
    internal static class OfflineOddLogic
    {
        internal sealed class Finding
        {
            public string Kind, Block, Place, Text;
            public override string ToString() => Block + ", " + Place + ": " + Text;
        }

        internal const string ZeroTime = "timer with time 0", NoReset = "set and nowhere reset", Never = "can never be on",
                              Twice = "assigned twice in one SCL block", Limits = "on and off limits overlap", Shared = "timer or counter called twice",
                              Both = "set and reset by the same condition", Holds = "holds itself, nothing switches it off", Exact = "measured value compared with =", NoBranch = "CASE goes to a value without a branch";
        /// <summary>How many kinds there are, for the texts.</summary>
        internal const string Checks = "ten checks";

        /// <summary>What the pass over the blocks collects.</summary>
        internal sealed class Collected
        {
            public readonly List<Finding> Found = new List<Finding>();
            /// <summary>Operands handed to a call in SCL or STL text: the called block may write them.</summary>
            public readonly HashSet<string> Passed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            /// <summary>Timer and counter calls: instance (a local with its block) → where.</summary>
            /// <summary>Coils that can only go off when they are off already, seen in their own network.</summary>
            public readonly List<(string operand, string block, string place)> Holding = new List<(string, string, string)>();
            public readonly List<(string instance, string block, string place, string shown, bool conditional)> Timers = new List<(string, string, string, string, bool)>();
        }

        const string Name = @"(?:""[^""\n]+""|[\p{L}_]\w*)";
        const string Op = @"(?:(?:""[^""\n]+""|#" + Name + @")(?:\." + Name + @"|\.%?[XBWD]?\d+|\[[^\]\n]*\])*|%[IQMEA][XBWD]?\d+(?:\.\d)?)";
        static readonly Regex TimerName = new Regex(@"^(TON|TOF|TP|TONR|CTU|CTD|CTUD)(_L?TIME|_[US]*D?INT)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex ZeroConstant = new Regex(@"^(?:(?:L?TIME|L?T|S5TIME|S5T)#)?-?0+(?:\.0+)?(?:ms|s|m|h|d|us|ns)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // a bit that is made to be always off, on purpose
        static readonly Regex MeantOff = new Regex(@"always|false|immer|(?<![a-z])(off|aus|null|zero|dummy|log_?0|vke_?0|rlo_?0)(?![a-z])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static bool IsZero(string constant) => ZeroConstant.IsMatch((OfflineLimits.UserConstant(constant) ?? constant ?? "").Trim().Replace("_", ""));

        // ------------------------------------------------------------ LAD / FBD

        sealed class Compare { public string Operand, Shown; public bool Below; public double Limit; }

        /// <summary>What must hold for a point of a network to be on, as far as it is certain.</summary>
        sealed class Need
        {
            public HashSet<string> Bits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);     // "+x" on, "-x" off
            public List<Compare> Compares = new List<Compare>();
            public bool Never;
            public string Clash;           // the operand asked both on and off
            public bool Whole = true;      // nothing else decides
        }

        static Need All(IEnumerable<Need> parts)
        {
            var result = new Need();
            foreach (var p in parts)
            {
                result.Bits.UnionWith(p.Bits);
                result.Compares.AddRange(p.Compares);
                result.Whole &= p.Whole;
                if (p.Never) { result.Never = true; result.Clash = result.Clash ?? p.Clash; }
            }
            if (result.Never) return result;
            var clash = result.Bits.FirstOrDefault(b => b[0] == '+' && result.Bits.Contains("-" + b.Substring(1)));
            if (clash != null) { result.Never = true; result.Clash = clash.Substring(1); }
            return result;
        }

        static Need Any(IEnumerable<Need> parts)
        {
            var all = parts.ToList();
            var open = all.Where(p => !p.Never).ToList();
            if (open.Count == 0) return all.FirstOrDefault(p => p.Clash != null) ?? all.FirstOrDefault() ?? new Need { Whole = false };
            if (open.Count == 1) return open[0];
            var result = new Need { Whole = false };
            result.Bits.UnionWith(open[0].Bits);
            foreach (var p in open.Skip(1)) result.Bits.IntersectWith(p.Bits);
            return result;
        }

        static readonly Dictionary<string, string> Opposite = new Dictionary<string, string> { ["Gt"] = "Le", ["Lt"] = "Ge", ["Ge"] = "Lt", ["Le"] = "Gt", ["Eq"] = "Ne", ["Ne"] = "Eq" };

        static Compare ToCompare(string left, string sign, string right)
        {
            if (sign != "Gt" && sign != "Lt" && sign != "Ge" && sign != "Le") return null;
            var below = sign[0] == 'L';
            if (Number(right) is double r && Number(left) == null) return new Compare { Operand = left, Below = below, Limit = r, Shown = left + (below ? " < " : " > ") + right };
            if (Number(left) is double l && Number(right) == null) return new Compare { Operand = right, Below = !below, Limit = l, Shown = right + (below ? " > " : " < ") + left };
            return null;
        }

        static double? Number(string text)
        {
            var t = (OfflineLimits.UserConstant(text) ?? text ?? "").Trim().Replace("_", "");
            t = Regex.Replace(t, @"^(L?REAL|[US]*D?L?INT)#", "", RegexOptions.IgnoreCase);
            return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : (double?)null;
        }

        sealed class Reader
        {
            readonly Viewer.FlgNet net;
            readonly Dictionary<string, Viewer.Endpoint> feeds = new Dictionary<string, Viewer.Endpoint>(StringComparer.OrdinalIgnoreCase);

            public Reader(Viewer.FlgNet net)
            {
                this.net = net;
                foreach (var wire in net.Wires)
                    foreach (var t in wire.Targets.Where(t => t.Kind == Viewer.EndpointKind.Pin)) feeds[t.UId + "." + t.Pin] = wire.Source;
            }

            static bool Inverted(Viewer.Element e, string pin) => e.Negated.Contains(pin, StringComparer.OrdinalIgnoreCase);

            public string Text(string uid, string pin) =>
                feeds.TryGetValue(uid + "." + pin, out var s) && s.Kind == Viewer.EndpointKind.Operand && net.Operands.TryGetValue(s.UId, out var o) ? o.Text : null;

            public Need Pin(Viewer.Element e, string pin, bool on = true, int depth = 0) =>
                feeds.TryGetValue(e.UId + "." + pin, out var from) ? At(from, on != Inverted(e, pin), depth + 1) : new Need { Whole = false };

            Need At(Viewer.Endpoint end, bool on, int depth)
            {
                var unknown = new Need { Whole = false };
                if (depth > 60) return unknown;
                if (end.Kind == Viewer.EndpointKind.Powerrail) return new Need { Never = !on };
                if (end.Kind == Viewer.EndpointKind.Operand)
                {
                    if (!net.Operands.TryGetValue(end.UId, out var o) || string.IsNullOrEmpty(o.Text)) return unknown;
                    if (bool.TryParse(o.Text.Trim('\u0022'), out var fix)) return new Need { Never = fix != on };
                    var bit = new Need();
                    bit.Bits.Add((on ? "+" : "-") + o.Text);
                    return bit;
                }
                if (end.Kind != Viewer.EndpointKind.Pin || !net.Elements.TryGetValue(end.UId, out var e) || e.IsCall) return unknown;
                if (Inverted(e, end.Pin)) on = !on;
                switch (e.Name)
                {
                    case "Contact":
                    {
                        var parts = new List<Need> { Pin(e, "operand", on, depth) };
                        if (feeds.ContainsKey(e.UId + ".in")) parts.Add(Pin(e, "in", on, depth));
                        return on ? All(parts) : Any(parts);
                    }
                    case "PContact":
                    case "NContact":
                        return on && feeds.ContainsKey(e.UId + ".in") ? All(new[] { Pin(e, "in", true, depth), unknown }) : unknown;
                    case "A":
                    case "O":
                    {
                        var ins = Enumerable.Range(1, Math.Max(2, e.Cardinality)).Select(i => "in" + i).Where(p => feeds.ContainsKey(e.UId + "." + p)).Select(p => Pin(e, p, on, depth)).ToList();
                        return ins.Count == 0 ? unknown : (e.Name == "A") == on ? All(ins) : Any(ins);
                    }
                    case "Not": return Pin(e, "in", !on, depth);
                    case "Coil": case "SCoil": case "RCoil": return Pin(e, "in", on, depth);
                    case "Gt": case "Lt": case "Ge": case "Le": case "Eq": case "Ne":
                    {
                        var c = ToCompare(Text(e.UId, "in1"), on ? e.Name : Opposite[e.Name], Text(e.UId, "in2"));
                        var me = c == null ? unknown : new Need { Compares = { c } };
                        if (!feeds.ContainsKey(e.UId + ".pre")) return me;
                        return on ? All(new[] { Pin(e, "pre", true, depth), me }) : Any(new[] { Pin(e, "pre", false, depth), me });
                    }
                    default: return unknown;
                }
            }
        }

        sealed class Switch { public string Operand, Place; public bool On; public Need When; }

        public static void Network(Collected c, string block, string place, Viewer.FlgNet net, List<object> switches)
        {
            var read = new Reader(net);
            foreach (var e in net.Elements.Values.Where(e => !e.IsCall))
            {
                if (TimerName.IsMatch(e.Name ?? ""))
                {
                    if (!string.IsNullOrEmpty(e.Instance)) c.Timers.Add((Instance(e.Instance, block), block, place, e.Instance, false));
                    if (e.Name[0] == 'T' || e.Name[0] == 't')
                    {
                        var time = read.Text(e.UId, "PT");
                        if (time != null && IsZero(time)) c.Found.Add(new Finding { Kind = ZeroTime, Block = block, Place = place, Text = Timer(e.Name, e.Instance, time) });
                    }
                    continue;
                }
                if (e.Name == "Eq" || e.Name == "Ne")
                {
                    var (left, right) = (read.Text(e.UId, "in1"), read.Text(e.UId, "in2"));
                    var fix = IsExact(left) ? left : IsExact(right) ? right : null;
                    if (fix != null) c.Found.Add(new Finding { Kind = Exact, Block = block, Place = place, Text = Equal(fix == left ? right : left, e.Name == "Eq" ? "=" : "<>", fix) });
                    continue;
                }
                if (e.Name == "Coil" || e.Name == "SCoil" || e.Name == "RCoil")
                {
                    var operand = read.Text(e.UId, "operand");
                    var need = read.Pin(e, "in");
                    if (operand == null) continue;
                    if (need.Never && need.Clash != null && e.Name != "RCoil" && !e.Negated.Contains("operand") && !MeantOff.IsMatch(operand))
                        c.Found.Add(new Finding { Kind = Never, Block = block, Place = place, Text = Clash(operand, need.Clash) });
                    // what must hold for it to be off: that it is off already
                    if (e.Name == "Coil" && !e.Negated.Contains("operand") && !need.Never && read.Pin(e, "in", false).Bits.Contains("-" + operand)) c.Holding.Add((operand, block, place));
                    if (e.Name != "Coil") switches.Add(new Switch { Operand = operand, Place = place, On = e.Name == "SCoil", When = need });
                }
                else if (e.Name == "Sr" || e.Name == "Rs")
                {
                    var operand = read.Text(e.UId, "operand");
                    if (operand == null) continue;
                    foreach (var (pins, on) in new[] { (new[] { "S", "S1" }, true), (new[] { "R", "R1" }, false) })
                        foreach (var pin in pins)
                        {
                            var need = read.Pin(e, pin);
                            if (need.Compares.Count > 0) switches.Add(new Switch { Operand = operand, Place = place, On = on, When = need });
                        }
                }
            }
        }

        static string Instance(string instance, string block) => instance.StartsWith("#", StringComparison.Ordinal) ? block + "|" + instance : instance;
        static string Timer(string type, string instance, string time) => "the time of " + type.ToUpperInvariant() + (string.IsNullOrEmpty(instance) ? "" : " " + instance) + " is the constant " + time;
        static string Clash(string operand, string bit) => operand + " can never be on: " + bit + " is asked both on and off in series";

        // ------------------------------------------------------------ SCL

        static readonly Regex Decimal = new Regex(@"^(?:L?REAL#)?[-+]?\d[\d_]*\.\d+(?:E[-+]?\d+)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        /// <summary>A number with a decimal point, not 0.0: a measured or calculated value is almost never exactly that.</summary>
        static bool IsExact(string text) { var t = (OfflineLimits.UserConstant(text) ?? text ?? "").Trim(); return Decimal.IsMatch(t) && Number(t) != 0; }
        static string Equal(string operand, string sign, string number) => (operand ?? "a calculated value") + " " + sign + " " + number + ": a measured or calculated value is almost never exactly this";

        static readonly Regex EqualTo = new Regex(@"(?<op>" + Op + @")\s*(?<s><>|(?<![:<>])=)\s*(?<n>(?:L?REAL#)?[-+]?\d[\d_]*\.\d+(?:E[-+]?\d+)?)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex CaseOf = new Regex(@"(?<![#\w""])CASE\s+(?<op>" + Op + @")\s+OF(?!\w)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex CaseToken = new Regex(@"""[^""\n]*""|#?[\p{L}_]\w*|;", RegexOptions.Compiled);
        static readonly Regex Label = new Regex(@"\G\s*(?<l>[^:;=()]+?)\s*:(?!=)", RegexOptions.Compiled);

        /// <summary>A CASE that gives its own variable a number none of its branches has: with no ELSE nothing happens there any more. Only with plain numbers everywhere.</summary>
        static void Branches(Collected c, string block, Func<int, string> place, string code)
        {
            foreach (Match head in CaseOf.Matches(code))
            {
                var op = head.Groups["op"].Value;
                var ranges = new List<(long from, long to)>();
                var (depth, end, plain) = (0, -1, true);
                void Read(int at)
                {
                    var label = Label.Match(code, at);
                    if (!label.Success) return;
                    foreach (var part in label.Groups["l"].Value.Split(','))
                    {
                        var ends = part.Split(new[] { ".." }, StringSplitOptions.None).Select(t => long.TryParse(t.Trim(), out var n) ? n : (long?)null).ToList();
                        if (ends.Any(n => n == null)) plain = false; else ranges.Add((ends[0].Value, ends[ends.Count - 1].Value));
                    }
                }
                Read(head.Index + head.Length);
                foreach (Match t in CaseToken.Matches(code, head.Index + head.Length))
                {
                    var word = t.Value.ToUpperInvariant();
                    if (word == "IF" || word == "CASE" || word == "FOR" || word == "WHILE" || word == "REPEAT") depth++;
                    else if (word == "END_CASE" && depth == 0) { end = t.Index; break; }
                    else if (word == "ELSE" && depth == 0) plain = false;
                    else if (word == "END_IF" || word == "END_CASE" || word == "END_FOR" || word == "END_WHILE" || word == "END_REPEAT") { depth--; if (depth == 0) Read(t.Index + t.Length); }
                    else if (word == ";" && depth == 0) Read(t.Index + 1);
                }
                if (end < 0 || !plain || ranges.Count < 2) continue;
                var own = Regex.Escape(op);
                foreach (var g in Regex.Matches(code.Substring(head.Index, end - head.Index), @"(?<![\w.""])" + own + @"\s*:=\s*(?<n>-?\d+)\s*;", RegexOptions.IgnoreCase).Cast<Match>().GroupBy(m => m.Groups["n"].Value))
                {
                    if (!long.TryParse(g.Key, out var n) || ranges.Any(r => r.from <= n && n <= r.to)) continue;
                    // handled outside the CASE: IF step = 30, or CASE again
                    if (Regex.IsMatch(code, own + @"\s*(?:=|<>|<=|>=|<|>)\s*" + g.Key + @"(?!\d)", RegexOptions.IgnoreCase) || CaseOf.Matches(code).Cast<Match>().Count(m => Same(m.Groups["op"].Value, op)) > 1) continue;
                    var line = code.Take(head.Index + g.First().Index).Count(x => x == '\n') + 1;
                    c.Found.Add(new Finding { Kind = NoBranch, Block = block, Place = place(line), Text = op + " becomes " + g.Key + ", and its CASE has no branch " + g.Key + " and no ELSE: nothing happens there" });
                }
            }
        }

        sealed class Statement { public string Text, Condition; public int At, End, Line, Depth; }

        static readonly Regex Token = new Regex(@"""[^""\n]*""|#?[\p{L}_]\w*|[();]", RegexOptions.Compiled);
        static readonly Regex Assignment = new Regex(@"^(?<to>" + Op + @")\s*:=\s*(?<value>[\s\S]+)$", RegexOptions.Compiled);
        static readonly Regex Called = new Regex(@"(?<!\w)(?!(?:AND|OR|XOR|NOT|MOD|DIV)\s*\()[\w""]+\s*\(", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        // "Block"(…), "Instance"(…) or #instance(…): what is in it can read a global tag. "T1".TON(…) and ABS(…) cannot.
        static readonly Regex CallsABlock = new Regex(@"(?:""[^""\n]+""|#[\p{L}_]\w*(?:\.[\p{L}_]\w*)*)\s*\(", RegexOptions.Compiled);
        static readonly Regex Leaves = new Regex(@"(?<![#\w""])(RETURN|GOTO|EXIT|CONTINUE)(?!\w)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>The statements with how deep they are nested, and the condition when a single IF is around them.</summary>
        static List<Statement> Statements(string code)
        {
            var result = new List<Statement>();
            var open = new Stack<(string kind, string condition)>();
            var (start, condition, brackets) = (0, 0, 0);
            void Replace(string with) { if (open.Count > 0) { var top = open.Pop(); open.Push((top.kind, with)); } }
            foreach (Match m in Token.Matches(code))
            {
                var after = m.Index + m.Length;
                switch (m.Value.ToUpperInvariant())
                {
                    case "(": brackets++; break;
                    case ")": brackets--; break;
                    case "IF": open.Push(("IF", null)); condition = after; break;
                    case "ELSIF": condition = after; break;
                    case "THEN": Replace(code.Substring(condition, m.Index - condition)); start = after; break;
                    case "ELSE": Replace(null); start = after; break;
                    case "CASE": case "FOR": case "WHILE": case "REPEAT": open.Push((m.Value, null)); start = after; break;
                    case "OF": case "DO": start = after; break;
                    case "END_IF": case "END_CASE": case "END_FOR": case "END_WHILE": case "END_REPEAT":
                        if (open.Count > 0) open.Pop();
                        start = after;
                        break;
                    case ";":
                        if (brackets > 0) break;
                        brackets = 0;
                        var raw = code.Substring(start, m.Index - start);
                        var text = raw.Trim();
                        if (text.Length > 0)
                        {
                            var at = start + raw.Length - raw.TrimStart().Length;
                            result.Add(new Statement { Text = text, At = at, End = m.Index, Depth = open.Count, Condition = open.Count == 1 ? open.Peek().condition : null });
                        }
                        start = after;
                        break;
                }
            }
            var (line, seen) = (1, 0);
            foreach (var s in result) { for (; seen < s.At; seen++) if (code[seen] == '\n') line++; s.Line = line; }
            return result;
        }

        /// <summary>A condition of bits and comparisons joined by AND only; anything else is not decided here.</summary>
        static Need Condition(string text)
        {
            if (Regex.IsMatch(Regex.Replace(text, @"""[^""]*""", "_"), @"\b(OR|XOR|MOD|DIV)\b|[()+*/\[]", RegexOptions.IgnoreCase)) return new Need { Whole = false };
            var parts = new List<Need>();
            foreach (var term in Regex.Split(text, @"(?<![#\w])AND(?!\w)|&", RegexOptions.IgnoreCase).Select(t => t.Trim()))
            {
                var bit = Regex.Match(term, @"^(?<not>NOT\s+)?(?<op>" + Op + @")$", RegexOptions.IgnoreCase);
                if (bit.Success) { var n = new Need(); n.Bits.Add((bit.Groups["not"].Success ? "-" : "+") + bit.Groups["op"].Value); parts.Add(n); continue; }
                var cmp = Regex.Match(term, @"^(?<a>[^<>=]+?)\s*(?<s><=|>=|<|>)\s*(?<b>[^<>=]+)$");
                var c = cmp.Success ? ToCompare(cmp.Groups["a"].Value.Trim(), new Dictionary<string, string> { [">"] = "Gt", ["<"] = "Lt", [">="] = "Ge", ["<="] = "Le" }[cmp.Groups["s"].Value], cmp.Groups["b"].Value.Trim()) : null;
                parts.Add(c == null ? new Need { Whole = false } : new Need { Compares = { c } });
            }
            return All(parts);
        }

        static readonly Regex Handed = new Regex(@"(?:^|[(,])\s*" + Name + @"\s*:=\s*(?<op>" + Op + @")\s*(?=[,)]|$)", RegexOptions.Compiled | RegexOptions.Multiline);
        static readonly Regex TimerCall = new Regex(@"(?<![\w.])(?<db>" + Op + @")(?:\.(?<t>TON|TOF|TP|TONR|CTU|CTD|CTUD))?\s*\(", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        static readonly Regex Preset = new Regex(@"\bPT\s*:=\s*(?<v>[^,)\s;]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static void Text(Collected c, string block, string before, string source, bool scl, List<object> switches)
        {
            var code = Regex.Replace(source.Replace("\r\n", "\n"), @"'(?:\$.|[^'$\n])*'|""[^""\n]*""|//[^\n]*|\(\*[\s\S]*?\*\)|/\*[\s\S]*?\*/|^[ \t]*(?:END_)?REGION\b[^\n]*",
                m => m.Value[0] == '\u0022' ? m.Value : Regex.Replace(m.Value, @"[^\n]", " "), RegexOptions.Multiline);
            foreach (Match m in Handed.Matches(code)) c.Passed.Add(m.Groups["op"].Value);
            if (!scl) return;
            var begin = Regex.Match(code, @"^\s*BEGIN\b", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            var declared = begin.Success ? code.Substring(0, begin.Index) : "";
            if (begin.Success) code = Regex.Replace(declared, @"[^\n]", " ") + Regex.Replace(begin.Value, @"[^\n]", " ") + code.Substring(begin.Index + begin.Length);
            string Place(int line) => before + "line " + line;
            var statements = Statements(code);
            Branches(c, block, Place, code);
            foreach (Match m in EqualTo.Matches(code))
                if (IsExact(m.Groups["n"].Value))
                    c.Found.Add(new Finding { Kind = Exact, Block = block, Place = Place(code.Take(m.Index).Count(x => x == '\n') + 1), Text = Equal(m.Groups["op"].Value, m.Groups["s"].Value, m.Groups["n"].Value) });

            foreach (var s in statements)
            {
                var call = TimerCall.Match(s.Text);
                if (call.Success && call.Index == 0)
                {
                    var db = call.Groups["db"].Value;
                    var type = call.Groups["t"].Value;
                    if (type.Length == 0)
                    {
                        var dot = db.LastIndexOf('.');
                        if (dot > 0 && TimerName.IsMatch(db.Substring(dot + 1))) { type = db.Substring(dot + 1); db = db.Substring(0, dot); }
                        else if (db[0] == '#') type = Regex.Match(declared, @"^\s*""?" + Regex.Escape(db.Substring(1).Trim('\u0022')) + @"""?\s*(?:\{[^}]*\})?\s*:\s*""?(\w+)", RegexOptions.Multiline | RegexOptions.IgnoreCase).Groups[1].Value;
                    }
                    if (!TimerName.IsMatch(type)) continue;
                    if (!db.Contains("[")) c.Timers.Add((Instance(db, block), block, Place(s.Line), db, s.Depth > 0));
                    var time = Preset.Match(s.Text);
                    if (time.Success && IsZero(time.Groups["v"].Value)) c.Found.Add(new Finding { Kind = ZeroTime, Block = block, Place = Place(s.Line), Text = Timer(type, db, time.Groups["v"].Value) });
                    continue;
                }
                var set = Assignment.Match(s.Text);
                if (!set.Success) continue;
                var (to, value) = (set.Groups["to"].Value, set.Groups["value"].Value.Trim());
                var fix = bool.TryParse(value, out var on);
                if (!fix)
                {
                    var need = Condition(value);
                    if (need.Never && need.Clash != null && !MeantOff.IsMatch(to)) c.Found.Add(new Finding { Kind = Never, Block = block, Place = Place(s.Line), Text = Clash(to, need.Clash) });
                }
                else if (s.Condition != null) switches.Add(new Switch { Operand = to, Place = Place(s.Line), On = on, When = Condition(s.Condition) });
            }

            // assigned twice, both always run, and nothing read the first value
            var last = new Dictionary<string, Statement>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in statements.Where(s => s.Depth == 0))
            {
                var set = Assignment.Match(s.Text);
                if (!set.Success) continue;
                var to = set.Groups["to"].Value;
                if (Regex.IsMatch(to, @"\[[^\]]*[^\d,\s\]]")) continue;                     // an element chosen by a variable
                if (last.TryGetValue(to, out var first))
                {
                    var value = Assignment.Match(first.Text).Groups["value"].Value.Trim();
                    var between = code.Substring(first.End, s.At - first.End) + " " + set.Groups["value"].Value;
                    // a function's return value: the call itself does something (three real PLCs, 2026-12-29)
                    if (!OfflineLimits.Constant(value) && !bool.TryParse(value, out _) && !Called.IsMatch(value) && !Reads(between, to) && !Leaves.IsMatch(between) && (to[0] == '#' || !CallsABlock.IsMatch(between)))
                        c.Found.Add(new Finding { Kind = Twice, Block = block, Place = Place(s.Line), Text = to + " is assigned here and in line " + first.Line + ", both always run: the first has no effect" });
                }
                last[to] = s;
            }
        }

        /// <summary>Does the code name the operand, or a structure it is part of?</summary>
        static bool Reads(string code, string operand)
        {
            if (code.IndexOf(operand, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            for (var dot = operand.LastIndexOf('.'); dot > 0; dot = operand.LastIndexOf('.', dot - 1))
                if (Regex.IsMatch(code, Regex.Escape(operand.Substring(0, dot)) + @"(?![\w.\[])", RegexOptions.IgnoreCase)) return true;
            return false;
        }

        // ------------------------------------------------------------ what needs the whole block, or the whole PLC

        static string Whole(Need n) => n.Whole && !n.Never && n.Bits.Count + n.Compares.Count > 0 ? string.Join("|", n.Bits.Concat(n.Compares.Select(x => x.Shown)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)) : null;

        /// <summary>One output of one block: on below A and off above B, with A above B, so both are asked in between.</summary>
        public static void Block(Collected c, string block, List<object> switches)
        {
            // set and reset by the very same condition, in LAD/FBD: the later one always wins
            foreach (var g in switches.Cast<Switch>().Where(s => !s.Place.Contains("line ") && Whole(s.When) != null).GroupBy(s => s.Operand + "\n" + Whole(s.When), StringComparer.OrdinalIgnoreCase))
            {
                var (on, off) = (g.FirstOrDefault(s => s.On), g.FirstOrDefault(s => !s.On));
                if (on != null && off != null) c.Found.Add(new Finding { Kind = Both, Block = block, Place = on.Place, Text = on.Operand + " is set here and reset in " + off.Place + " by the same condition: the later one always wins" });
            }
            foreach (var g in switches.Cast<Switch>().Where(s => s.When.Whole && s.When.Compares.Count == 1 && s.When.Bits.Count == 0).GroupBy(s => s.Operand, StringComparer.OrdinalIgnoreCase))
                foreach (var on in g.Where(s => s.On))
                    foreach (var off in g.Where(s => !s.On))
                    {
                        var (a, b) = (on.When.Compares[0], off.When.Compares[0]);
                        if (!Same(a.Operand, b.Operand) || a.Below == b.Below || !(a.Below ? a.Limit > b.Limit : a.Limit < b.Limit)) continue;
                        c.Found.Add(new Finding { Kind = Limits, Block = block, Place = on.Place, Text = g.Key + " is switched on when " + a.Shown + " and off (" + off.Place + ") when " + b.Shown + ": both hold in between" });
                    }
        }

        static readonly Regex SetOnly = new Regex(@"^(Set coil|STL S)$", RegexOptions.Compiled);

        internal static (List<Finding> found, int cannotTell) Finish(Collected c, OfflineExport export, string plc)
        {
            var found = new List<Finding>(c.Found);
            foreach (var g in c.Timers.GroupBy(t => t.instance, StringComparer.OrdinalIgnoreCase))
            {
                var places = g.Where(t => !t.conditional).Select(t => (t.block, t.place, t.shown)).Distinct().ToList();
                if (places.Count < 2) continue;
                found.Add(new Finding { Kind = Shared, Block = places[0].block, Place = places[0].place, Text = places[0].shown + " is called here and in " +
                    string.Join("; ", places.Skip(1).Take(3).Select(p => p.block + ", " + p.place)) + (places.Count > 4 ? "; …" : "") + ": the calls share one time or count" });
            }

            // set and nowhere reset: outputs only. A memory bit or DB member can be reset by the HMI: that cannot be told here
            var addresses = OfflineWhyOff.Tags(export, plc);
            string Address(string op) => op[0] == '%' ? op.Replace(" ", "") : op[0] == '\u0022' && addresses.TryGetValue(op.Trim('\u0022'), out var a) ? a : null;
            var writes = OfflineExports.AllUsages(export, plc).Where(u => !string.IsNullOrEmpty(u.Operand) && (u.Access == "W" || u.Access == "RW")).ToList();
            var written = writes.Select(u => (use: u, range: Bits(Address(u.Operand)))).Where(w => w.range != null).ToList();
            var passed = c.Passed.Select(p => Bits(Address(p))).Where(r => r != null).ToList();
            var cannot = 0;
            // a holding contact round everything that could switch it off. Outputs only, as below: the HMI can switch a memory bit off
            foreach (var h in c.Holding)
            {
                var own = Bits(Address(h.operand));
                if (own == null || own.Value.area != 'Q' || own.Value.length != 1) { cannot++; continue; }
                bool Hits((char area, int from, int length)? r) => r.Value.area == 'Q' && r.Value.from <= own.Value.from && own.Value.from < r.Value.from + r.Value.length;
                if (written.Count(w => Hits(w.range)) > 1 || passed.Any(Hits)) continue;
                found.Add(new Finding { Kind = Holds, Block = h.block, Place = h.place, Text = h.operand + " holds itself past every other condition: once on, nothing in this export switches it off" });
            }
            foreach (var g in writes.GroupBy(u => u.Operand, StringComparer.OrdinalIgnoreCase))
            {
                if (!g.All(u => u.Access == "W" && (SetOnly.IsMatch(u.Context ?? "") || u.Context == "SCL" && u.Value == "TRUE"))) continue;
                var range = Bits(Address(g.Key));
                if (range == null || range.Value.area != 'Q' || range.Value.length != 1) { cannot++; continue; }
                bool Covers((char area, int from, int length)? r) => r.Value.area == 'Q' && r.Value.from <= range.Value.from && range.Value.from < r.Value.from + r.Value.length;
                if (passed.Any(Covers) || written.Any(w => !Same(w.use.Operand, g.Key) && Covers(w.range))) { cannot++; continue; }
                var first = g.First();
                found.Add(new Finding { Kind = NoReset, Block = first.Block, Place = first.Where, Text = g.Key + " is set here and nothing in this export resets it" });
            }
            return (found, cannot);
        }

        /// <summary>%Q4.2 → bit 34, 1 long; %QW4 → bit 32, 16 long.</summary>
        static (char area, int from, int length)? Bits(string address)
        {
            var m = Regex.Match(address ?? "", @"^%([IQMEA])([XBWDL]?)(\d+)(?:\.(\d))?", RegexOptions.IgnoreCase);
            if (!m.Success || !int.TryParse(m.Groups[3].Value, out var b) || b > 1000000) return null;
            var area = char.ToUpperInvariant(m.Groups[1].Value[0]);
            area = area == 'A' ? 'Q' : area == 'E' ? 'I' : area;
            var length = m.Groups[2].Value.ToUpperInvariant() == "B" ? 8 : m.Groups[2].Value.ToUpperInvariant() == "W" ? 16 : m.Groups[2].Value.ToUpperInvariant() == "D" ? 32 : m.Groups[2].Value.ToUpperInvariant() == "L" ? 64 : 1;
            return (area, b * 8 + (m.Groups[4].Success ? int.Parse(m.Groups[4].Value) : 0), length);
        }
    }
}
