using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// Interlocks wired to a constant (reviewer, 2026-12-20): a bypass left in the code. Every call where a Bool input that
    /// looks like an interlock, release, enable or bypass (by its name or comment) is always TRUE or FALSE, or left open.
    /// </summary>
    internal static class OfflineInterlocks
    {
        // English and German, as plants name them; "disable" does not hold "enabl"
        static readonly Regex Looks = new Regex("interlock|intlk|verrieg|releas|freigabe|(?<![a-z])frg(?![a-z])|enabl|permi(t|ss)|bypass|überbr|ueberbr|override|safety|e_?stop|muting",
                                                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // system memory bits and the usual self-made ones: constant by their name
        static readonly Regex Always = new Regex(@"^""?(always_?(?<t>true|on|1)|always_?(?<f>false|off|0))""?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // a bypass that is FALSE is switched off, as it should be: counted only (two real PLCs, 2026-12-20: 33 of 216 rows)
        static readonly Regex Bypass = new Regex("bypass|überbr|ueberbr|override|muting", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // a message or communication block that is always enabled is only switched on: counted, not listed. Switched off, it is listed.
        // (a real PLC, 2026-12-22: 51 of 114 rows were the enable of one alarm block, wired to a tag in its 68 other calls)
        static readonly Regex Message = new Regex("alarm|messag|(?<!r(ü|ue)ck)meldung|diagnos|mqtt|(?<![a-z])iot|publish|logg(er|ing)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex Enable = new Regex("enabl|freigabe|(?<![a-z])frg(?![a-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal sealed class Finding
        {
            public OfflineItem Block;
            public string Called, Pin, Text;      // Text: the whole line, for a constant; null for an open pin
            public bool Off;                      // a bypass that is always FALSE
            public bool On;                       // a message or communication block that is always enabled
            // an open pin: its network and instance, how many calls of this block have the pin and how many of them wire it, and what it keeps
            public string Name, Where, Instance, Value;  // Value: "TRUE", "FALSE" or null when the export does not say
            public int Calls, Wired;
            public bool Written;                   // the program writes the pin in the instance DB
            /// <summary>
            /// Worth a look in what='all': most other calls wire it, or it keeps TRUE, so it never blocks. Three real PLCs, 2026-12-29:
            /// 5 of 538 open inputs; nearly all others are unused places of a block for many (enable_2 … enable_16), so a numbered input needs two calls that wire it.
            /// </summary>
            public bool OpenToCheck => Text == null && !Written && (Value == "TRUE" || Wired >= (Regex.IsMatch(Name, @"\d$") ? 2 : 1) && Wired * 2 >= Calls && !(Value == "FALSE" && Bypass.IsMatch(Pin)));
            public string Keeps => Written ? "the program writes it in the instance DB" : Value == null ? "its start value is not in the export" : "keeps " + Value;
            public string OpenText => Where + ", " + Called + (string.IsNullOrEmpty(Instance) ? "" : " (" + Instance + ")") + ": the input " + Pin + " is not wired, " + Keeps +
                                      (Wired > 0 ? "; " + Wired + " of its " + Calls + " calls wire it" : "");
            public bool Listed => Text != null && !Off && !On;
        }

        public static Dictionary<string, object> Check(OfflineExport export, string plc, int? limit)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var (found, unread) = Find(export, plc);
            var max = limit ?? 100;
            var wired = found.Where(f => f.Listed).ToList();
            var off = found.Count(f => f.Off);
            var open = found.Where(f => f.Text == null).GroupBy(f => f.Called + "|" + f.Pin, StringComparer.OrdinalIgnoreCase)
                            .OrderByDescending(g => g.Any(f => f.Block.IsSafety)).ThenBy(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
            var safe = wired.Count(f => f.Block.IsSafety);
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "interlocks",
                ["result"] = wired.Count == 0 ? "No input that looks like an interlock, release, enable or bypass is wired to TRUE or FALSE."
                    : Count(wired.Count, "input") + " that look" + (wired.Count == 1 ? "s" : "") + " like an interlock, release, enable or bypass " + (wired.Count == 1 ? "is" : "are") + " always TRUE or FALSE, in " +
                      Count(wired.Select(f => f.Block).Distinct().Count(), "block") + (safe > 0 ? " (" + safe + " in safety blocks, listed first)" : "") + ".",
                ["to_check"] = "Found by the input's name or comment, so a list to check, not faults: many are fixed on purpose.",
            };
            if (wired.Count > 0)
                answer["by_block"] = wired.Take(max).GroupBy(f => f.Block).ToDictionary(g => g.Key.Name + (g.Key.IsSafety ? " (safety)" : ""), g => (object)g.Select(f => f.Text).ToList());
            if (wired.Count > max) answer["left_out"] = (wired.Count - max) + " more: limit=" + wired.Count + " lists all.";
            if (off > 0) answer["bypasses_off"] = Count(off, "bypass input") + " always FALSE, so switched off: not listed.";
            var on = found.Where(f => f.On).GroupBy(f => f.Called + ": " + f.Pin, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ToList();
            if (on.Count > 0)
                answer["messages_on"] = Count(on.Sum(g => g.Count()), "enable input") + " of message or communication blocks always TRUE, so switched on: not listed (" +
                                        string.Join(", ", on.Take(5).Select(g => g.Key + " in " + Count(g.Count(), "call"))) + (on.Count > 5 ? ", …" : "") + ").";
            if (open.Count > 0)
            {
                answer["left_open"] = open.Take(max).Select(g => g.First().Called + ": " + g.First().Pin + " not wired in " + Count(g.Count(), "call") + ", " + string.Join(" or ", g.Select(f => f.Keeps).Distinct().Take(3)) + (g.First().Wired > 0 ? "; wired in " + g.First().Wired : "") + " (" +
                    string.Join(", ", g.Select(f => f.Block.Name).Distinct().Take(3)) + (g.Select(f => f.Block.Name).Distinct().Count() > 3 ? ", …" : "") + ")").ToList();
                answer["left_open_note"] = "An FB input left open keeps the value of its instance DB: named here is the start value, not the online value.";
                if (open.Count > max) answer["left_open_left_out"] = (open.Count - max) + " more: limit=" + open.Count + " lists all.";
            }
            if (found.Any(f => f.Block.IsSafety)) answer["review_only"] = OfflineSafety.ReviewOnly;
            if (unread.Count > 0) answer["not_read"] = Count(unread.Count, "block") + " could not be read and " + (unread.Count == 1 ? "is" : "are") + " not checked: " + string.Join(", ", unread.Take(10)) + (unread.Count > 10 ? ", …" : "");
            answer["not_in_export"] = "Not seen: calls inside library blocks (only links in an export), calls in GRAPH steps, and inputs left out of an SCL or STL call.";
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            return answer;
        }

        static string Count(int n, string what) => n + " " + what + (n == 1 ? "" : "s");

        // kept until the folder is opened again, as the timers and limits are: every code block is read for it
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<OfflineExport, Dictionary<string, (List<Finding> found, List<string> unread)>> Cache =
            new System.Runtime.CompilerServices.ConditionalWeakTable<OfflineExport, Dictionary<string, (List<Finding>, List<string>)>>();

        /// <summary>The findings, safety blocks first, then by block name and network.</summary>
        internal static (List<Finding> found, List<string> unread) Find(OfflineExport export, string plc)
        {
            var byPlc = Cache.GetOrCreateValue(export);
            lock (byPlc)
                return byPlc.TryGetValue(plc ?? "", out var hit) ? hit : byPlc[plc ?? ""] = Read(export, plc);
        }

        static (List<Finding> found, List<string> unread) Read(OfflineExport export, string plc)
        {
            var found = new List<Finding>();
            var unread = new List<string>();
            var blocks = export.Items.Where(i => i.Plc == plc && !i.IsLibraryLink && (i.Type == "OB" || i.Type == "FB" || i.Type == "FC")).ToList();
            var byName = blocks.GroupBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var docs = new Dictionary<string, Viewer.BlockDocument>(StringComparer.OrdinalIgnoreCase);
            Viewer.BlockDocument Doc(OfflineItem item)
            {
                if (docs.TryGetValue(item.Name, out var known)) return known;
                Viewer.BlockDocument doc = null;
                try { doc = Viewer.SimaticMl.Parse(OfflineExport.ReadText(item.FullPath)); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { }
                return docs[item.Name] = doc;
            }
            var comments = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
            var wired = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            string Comment(string called, string pin)
            {
                if (!comments.TryGetValue(called ?? "", out var pins))
                {
                    pins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (called != null && byName.TryGetValue(called, out var item) && !item.Lines.HasValue)
                        foreach (var m in Doc(item)?.Interface.Where(m => m.Depth == 1 && m.Section == "Input" && !string.IsNullOrWhiteSpace(m.Comment)) ?? Enumerable.Empty<Viewer.InterfaceMember>())
                            pins[m.Name] = m.Comment.Trim();
                    comments[called ?? ""] = pins;
                }
                return pins.TryGetValue(pin, out var text) ? text : null;
            }

            foreach (var item in blocks.OrderByDescending(b => b.IsSafety).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase))
            {
                if (item.Lines.HasValue)
                {
                    try { InText(item, "", OfflineExport.ReadText(item.FullPath), true, found); }
                    catch (Exception e) when (!(e is OutOfMemoryException)) { unread.Add(item.Name); }
                    continue;
                }
                var doc = Doc(item);
                if (doc == null) { unread.Add(item.Name); continue; }
                foreach (var net in doc.Networks)
                {
                    var where = "network " + net.Index + ", ";
                    if (net.Text != null) InText(item, where, net.Text, string.Equals(net.Language, "SCL", StringComparison.OrdinalIgnoreCase), found);
                    if (net.Graph == null) continue;
                    foreach (var call in net.Graph.Elements.Values.Where(e => e.IsCall))
                        foreach (var pin in call.Parameters.Where(p => p.Section == "Input" && string.Equals(p.Type, "Bool", StringComparison.OrdinalIgnoreCase) && p.Name != null))
                        {
                            var comment = Looks.IsMatch(pin.Name) ? null : Comment(call.Name, pin.Name);
                            if (comment == null ? !Looks.IsMatch(pin.Name) : !Looks.IsMatch(comment)) continue;
                            var named = pin.Name + (comment == null ? "" : " (" + (comment.Length > 60 ? comment.Substring(0, 60) + "…" : comment) + ")");
                            var source = net.Graph.Wires.FirstOrDefault(w => w.Targets.Any(t => t.Kind == Viewer.EndpointKind.Pin && t.UId == call.UId && t.Pin == pin.Name))?.Source;
                            if (source == null || source.Kind == Viewer.EndpointKind.Open)
                            {
                                found.Add(new Finding { Block = item, Called = call.Name, Pin = named, Name = pin.Name, Where = "network " + net.Index, Instance = call.Instance });
                                continue;
                            }
                            var both = call.Name + "|" + pin.Name;
                            wired[both] = wired.TryGetValue(both, out var n) ? n + 1 : 1;
                            string through = null;
                            bool value;
                            if (source.Kind == Viewer.EndpointKind.Powerrail) value = true;
                            else if (source.Kind != Viewer.EndpointKind.Operand || !net.Graph.Operands.TryGetValue(source.UId, out var operand) || !Fixed(operand.Text, out value, out through)) continue;
                            var inverted = call.Negated.Contains(pin.Name);
                            Add(found, item, where, call.Name, call.Instance, named, inverted ? !value : value, through, inverted);
                        }
                }
            }
            Open(found.Where(f => f.Text == null).ToList());
            return (found, unread);

            void Open(List<Finding> open)
            {
                if (open.Count == 0) return;
                var writes = new HashSet<string>(OfflineExports.AllUsages(export, plc).Where(u => u.Access != "R" && u.Operand != null).Select(u => u.Operand.Replace("\"", "")), StringComparer.OrdinalIgnoreCase);
                var dbs = export.Items.Where(i => i.Plc == plc && i.Type == "InstanceDB" && !i.Lines.HasValue).GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                foreach (var g in open.GroupBy(f => f.Called + "|" + f.Name, StringComparer.OrdinalIgnoreCase))
                {
                    wired.TryGetValue(g.Key, out var n);
                    var inBlock = g.First().Called != null && byName.TryGetValue(g.First().Called, out var fb) && !fb.Lines.HasValue ? Doc(fb) : null;
                    foreach (var f in g)
                    {
                        (f.Calls, f.Wired) = (n + g.Count(), n);
                        var db = (f.Instance ?? "").Trim('"');
                        f.Written = db.Length > 0 && writes.Contains(db + "." + f.Name);
                        string Start(Viewer.BlockDocument doc) => doc?.Interface.FirstOrDefault(m => m.Depth == 1 && m.Section == "Input" && string.Equals(m.Name, f.Name, StringComparison.OrdinalIgnoreCase))?.StartValue;
                        var own = dbs.TryGetValue(db, out var file) ? Start(Doc(file)) : null;
                        var value = string.IsNullOrWhiteSpace(own) ? inBlock == null ? null : Start(inBlock) ?? "FALSE" : own;
                        f.Value = string.IsNullOrWhiteSpace(value) ? (inBlock == null ? null : "FALSE") : value.Trim().ToUpperInvariant();
                    }
                }
            }
        }

        static void Add(List<Finding> found, OfflineItem item, string where, string called, string instance, string pin, bool value, string through, bool inverted) =>
            found.Add(new Finding
            {
                Block = item, Called = called, Pin = pin, Off = !value && Bypass.IsMatch(pin),
                On = value && !item.IsSafety && called != null && Message.IsMatch(called) && Enable.IsMatch(pin) && !Bypass.IsMatch(pin),
                Text = where + called + (string.IsNullOrEmpty(instance) ? "" : " (" + instance + ")") + ": the input " + pin + " is always " + (value ? "TRUE" : "FALSE") +
                       (through == null && !inverted ? "" : " (" + (through == null ? "" : "wired to " + through) + (through != null && inverted ? ", " : "") + (inverted ? "inverted at the input" : "") + ")"),
            });

        /// <summary>Is the operand a Bool constant, or a bit that is constant by its name ("AlwaysTRUE")? through: that bit.</summary>
        static bool Fixed(string operand, out bool value, out string through)
        {
            through = null;
            if (bool.TryParse(operand, out value)) return true;
            var bit = Always.Match(operand ?? "");
            if (!bit.Success) return false;
            through = operand;
            value = bit.Groups["t"].Success;
            return true;
        }

        static readonly Regex Argument = new Regex(@"(?<=[(,]\s*)""?(?<pin>\w+)""?\s*:=\s*(?<value>TRUE|FALSE|""?always_?(?:true|false|on|off|0|1)""?)(?=\s*[,)])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>SCL and STL: a call's argument that is a constant, with the line and the call it is in.</summary>
        static void InText(OfflineItem item, string where, string text, bool scl, List<Finding> found)
        {
            // comments and string literals blanked out, so positions and lines stay
            var code = Regex.Replace(text, scl ? @"//[^\n]*|\(\*.*?\*\)|/\*.*?\*/|'[^'\n]*'" : @"//[^\n]*|'[^'\n]*'", m => Regex.Replace(m.Value, @"[^\n]", " "), RegexOptions.Singleline);
            foreach (Match m in Argument.Matches(code))
            {
                var pin = m.Groups["pin"].Value;
                if (!Looks.IsMatch(pin) || !Fixed(m.Groups["value"].Value, out var value, out var through)) continue;
                var depth = 0;
                var at = m.Index - 1;
                for (; at >= 0; at--)
                    if (code[at] == ')') depth++;
                    else if (code[at] == '(' && depth-- == 0) break;
                if (at < 0) continue;
                var called = Regex.Match(code.Substring(0, at), @"(?:CALL\s+)?(?<name>#?(?:""[^""\n]+""|\w+)(?:\[[^\]\n]*\])?(?:\.(?:""[^""\n]+""|\w+)(?:\[[^\]\n]*\])?)*)(?:\s*,\s*(?<db>""[^""\n]+""))?\s*$", RegexOptions.IgnoreCase);
                if (!called.Success) continue;
                Add(found, item, where + "line " + (code.Take(m.Index).Count(c => c == '\n') + 1) + ", ", called.Groups["name"].Value, called.Groups["db"].Value, pin, value, through, false);
            }
        }
    }
}
