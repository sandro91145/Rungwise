using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// Blocks built alike, and where one differs (item 47). A block is read as places (an input of a called block, a written operand) with what stands there. Blocks with mostly the same
    /// places are a group; what follows from a block's own name is replaced first. Listed is what nearly all have and a few do not. A difference is no mistake: "differs", never "wrong".
    /// </summary>
    internal static class OfflineAlike
    {
        const double Alike = 0.7, Nearly = 0.5;
        const int VariantFrom = 9;           // so many differences are another variant, told in one line

        internal sealed class Fact
        {
            public string Key, Box, Exact, Rough, Shown;     // Rough: numbers left out; Box: the box this is an input of (itself for a box or a write)
            public int Network;
            /// <summary>Each single condition as template, "NOT " before it when inverted, with its real text.</summary>
            public Dictionary<string, string> Terms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        internal sealed class Member
        {
            public string Name;
            public bool Safety;
            public Dictionary<string, Fact> Facts = new Dictionary<string, Fact>(StringComparer.OrdinalIgnoreCase);
            public HashSet<string> Places;
        }

        internal sealed class Difference
        {
            public List<string> Blocks = new List<string>();
            public int Of, Network;
            public string Place, Text;
            public double Share => Blocks.Count / (double)Of;
            public bool OnlyHere => Text == "only here";
            public override string ToString() => string.Join(", ", Blocks.Take(6)) + (Blocks.Count > 6 ? " and " + (Blocks.Count - 6) + " more" : "") + (Network > 0 ? ", network " + Network : "") + ": " + Place + ": " + Text + " (" + Blocks.Count + " of " + Of + " built alike)";
        }

        internal sealed class Group
        {
            public List<Member> Members;
            public List<Difference> Differences = new List<Difference>();
            public List<string> Variants = new List<string>();
            public List<string> NearlyFit = new List<string>();
            /// <summary>Copies of one thing have a number in their name. Without one they are mostly different functions in the same frame, and differ on purpose: last in the list.</summary>
            public bool Counted => Members.Count(m => m.Name.Any(char.IsDigit)) * 2 >= Members.Count;
            public override string ToString() => Members.Count + ": " + string.Join(", ", Members.Take(4).Select(m => m.Name)) + (Members.Count > 4 ? ", …" : "") + (NearlyFit.Count > 0 ? "; nearly like them: " + string.Join(", ", NearlyFit.Take(5)) + (NearlyFit.Count > 5 ? " and " + (NearlyFit.Count - 5) + " more" : "") : "");
        }

        internal sealed class Result
        {
            public List<Group> Groups = new List<Group>();
            public int Compared, OtherLanguage, OfLibrary;
            public List<string> Unread = new List<string>();
            /// <summary>Copies before frames, what stands in all of them before what only one has, the rarest first.</summary>
            public List<Difference> Ranked() => Groups.SelectMany(g => g.Differences.Select(d => (g, d))).OrderBy(x => !x.g.Counted).ThenBy(x => x.d.OnlyHere).ThenBy(x => x.d.Share).ThenBy(x => x.d.Blocks[0], StringComparer.OrdinalIgnoreCase).Select(x => x.d).ToList();
        }

        // ------------------------------------------------------------ what follows from the name

        /// <summary>Replaces what follows from the block's own name: "010AB001-QM10_Call" gives ‹own›, ‹device› 010AB001, ‹part› QM10 and ‹station› 010.</summary>
        static List<(string text, string put)> Parts(string block)
        {
            var own = Regex.Replace(block ?? "", @"(?:[_\-. ][^\d_\-. ]+)+$", "");
            var parts = new List<(string text, string put)>();
            if (!own.Any(char.IsDigit)) return parts;
            parts.Add((own, "‹own›"));
            var cut = own.IndexOf('-');
            if (cut < 0) cut = own.LastIndexOf('_');
            if (cut > 0 && cut < own.Length - 1)
            {
                var (left, right) = (own.Substring(0, cut), own.Substring(cut + 1));
                if (left.Any(char.IsDigit) && left.Any(char.IsLetter)) parts.Add((left, "‹device›"));
                if (right.Any(char.IsDigit) && right.Any(char.IsLetter)) parts.Add((right, "‹part›"));
            }
            var station = Regex.Match(own, @"^\d{3,}");      // not a number at the end: the 11 of QM11 is also in BG11
            if (station.Success) parts.Add((station.Value, "‹station›"));
            return parts;
        }

        internal static Func<string, string> Template(string block)
        {
            var parts = Parts(block);
            if (parts.Count == 0) return t => t;
            // "-" in one name is "_" in another; QM1 is not in QM10, 010 is not in 1010
            var pattern = new Regex(string.Join("|", parts.Select((p, i) => "(?<p" + i + ">" + (char.IsDigit(p.text[0]) ? @"(?<!\d)" : @"(?<!\p{L})") + Regex.Escape(p.text).Replace("_", "[-_]").Replace(@"\-", "[-_]").Replace("-", "[-_]").Replace("[[-_]_]", "[-_]") +
                                    (char.IsDigit(p.text[p.text.Length - 1]) ? @"(?!\d)" : @"(?!\p{L})") + ")")), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return t => pattern.Replace(t ?? "", m => { for (var i = 0; i < parts.Count; i++) if (m.Groups["p" + i].Success) return parts[i].put; return m.Value; });
        }

        static string Rough(string text) => Regex.Replace(text, @"\d+", "#");

        // ------------------------------------------------------------ a network as places

        static readonly HashSet<string> Logic = new HashSet<string>(StringComparer.Ordinal) { "A", "O", "X", "Not", "Contact", "PContact", "NContact", "PBox", "NBox", "Gt", "Lt", "Ge", "Le", "Eq", "Ne" };
        static readonly Dictionary<string, string> Coils = new Dictionary<string, string>(StringComparer.Ordinal) { ["Coil"] = "", ["SCoil"] = "set ", ["RCoil"] = "reset " };

        sealed class Reader
        {
            readonly FlgNet net;
            readonly Func<string, string> template;
            readonly Dictionary<string, Endpoint> feeds = new Dictionary<string, Endpoint>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> terms;
            int depth;

            public Reader(FlgNet net, Func<string, string> template)
            {
                this.net = net;
                this.template = template;
                foreach (var wire in net.Wires) foreach (var t in wire.Targets.Where(t => t.Kind == EndpointKind.Pin)) feeds[t.UId + "." + t.Pin] = wire.Source;
            }

            static bool Inverted(Element e, string pin) => pin != null && e.Negated.Contains(pin, StringComparer.OrdinalIgnoreCase);

            string Term(string shown, string exact, bool not)
            {
                terms[(not ? "NOT " : "") + exact] = (not ? "NOT " : "") + shown;
                return (not ? "NOT " : "") + exact;
            }

            (string shown, string exact) Operand(string uid)
            {
                if (!net.Operands.TryGetValue(uid, out var o)) return ("?", "?");
                // a tag named TRUE is meant as one: for this comparison the same as the constant
                if (Regex.IsMatch(o.Text ?? "", @"^""?(TRUE|FALSE)""?$", RegexOptions.IgnoreCase)) return (o.Text, o.Text.Trim('"').ToUpperInvariant());
                return (o.Text, (o.Scope ?? "").EndsWith("Constant", StringComparison.Ordinal) ? o.Text : template(o.Text));
            }

            public (string shown, string exact) Pin(Element e, string pin, bool not = false)
            {
                if (!feeds.TryGetValue(e.UId + "." + pin, out var src)) return (null, null);
                return From(src, not != Inverted(e, pin));
            }

            /// <summary>What arrives, inputs of AND and OR sorted by their template: their order in the drawing means nothing.</summary>
            (string shown, string exact) From(Endpoint end, bool not)
            {
                if (++depth > 400) return ("…", "…");
                if (end.Kind == EndpointKind.Powerrail) return not ? ("FALSE", "FALSE") : ("TRUE", "TRUE");
                if (end.Kind == EndpointKind.Open) return ("(open)", "(open)");
                if (end.Kind == EndpointKind.Operand) { var o = Operand(end.UId); return (not ? "NOT " + o.shown : o.shown, Term(o.shown, o.exact, not)); }
                if (!net.Elements.TryGetValue(end.UId, out var e)) return ("?", "?");
                if (Inverted(e, end.Pin)) not = !not;
                (string shown, string exact) Both(string a, string b) => (a, b);
                switch (e.Name)
                {
                    case "A": case "O":
                    {
                        // NOT (a AND b) is NOT a OR NOT b: one way to write it, so that both drawings are the same
                        var and = e.Name == "A" != not;
                        var ins = Enumerable.Range(1, Math.Max(1, e.Cardinality)).Select(i => Pin(e, "in" + i, not)).Where(v => v.exact != null).OrderBy(v => v.exact, StringComparer.OrdinalIgnoreCase).ToList();
                        if (ins.Count == 1) return ins[0];
                        return Both("(" + string.Join(and ? " AND " : " OR ", ins.Select(v => v.shown)) + ")", "(" + string.Join(and ? " AND " : " OR ", ins.Select(v => v.exact)) + ")");
                    }
                    case "Contact": case "PContact": case "NContact":
                    {
                        var me = Pin(e, "operand", e.Name == "Contact" && not);
                        var before = Pin(e, "in", e.Name == "Contact" && not);
                        var edge = e.Name == "Contact" ? "" : e.Name == "PContact" ? " (rising edge)" : " (falling edge)";
                        if (edge.Length > 0) me = (me.shown + edge, me.exact + edge);
                        if (before.exact == null || before.exact == "TRUE" || (edge.Length == 0 && not && before.exact == "FALSE")) return edge.Length > 0 && not ? Both("NOT " + me.shown, "NOT " + me.exact) : me;
                        var word = edge.Length == 0 && not ? " OR " : " AND ";
                        var head = edge.Length > 0 && not ? "NOT " : "";
                        return Both(head + "(" + before.shown + word + me.shown + ")", head + "(" + before.exact + word + me.exact + ")");
                    }
                    case "Not": return Pin(e, "in", !not);
                    case "Gt": case "Lt": case "Ge": case "Le": case "Eq": case "Ne":
                    {
                        var outer = terms;
                        terms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        var (a, b) = (Pin(e, "in1"), Pin(e, "in2"));
                        terms = outer;
                        var sign = new Dictionary<string, string> { ["Gt"] = ">", ["Lt"] = "<", ["Ge"] = ">=", ["Le"] = "<=", ["Eq"] = "==", ["Ne"] = "<>" }[e.Name];
                        var text = Term(a.shown + " " + sign + " " + b.shown, a.exact + " " + sign + " " + b.exact, not);
                        var before = Pin(e, "pre", not);
                        var me = ((not ? "NOT " : "") + a.shown + " " + sign + " " + b.shown, text);
                        if (before.exact == null || before.exact == "TRUE" || before.exact == "FALSE" && not) return me;
                        return Both("(" + before.shown + (not ? " OR " : " AND ") + me.Item1 + ")", "(" + before.exact + (not ? " OR " : " AND ") + me.Item2 + ")");
                    }
                    case "PBox": case "NBox":
                    {
                        var v = Pin(e, "in");
                        var edge = e.Name == "PBox" ? " (rising edge)" : " (falling edge)";
                        return Both((not ? "NOT " : "") + v.shown + edge, (not ? "NOT " : "") + v.exact + edge);
                    }
                }
                if (Coils.ContainsKey(e.Name)) return Pin(e, "in", not);                      // a coil in the middle passes its input on
                var name = "output " + end.Pin + " of " + e.Name;
                return ((not ? "NOT " : "") + name, Term(name, name, not));
            }

            public IEnumerable<(string key, string pin, Fact fact)> Read(int number)
            {
                Fact Made(Func<(string shown, string exact)> value)
                {
                    terms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    depth = 0;
                    var v = value();
                    return v.exact == null ? null : new Fact { Shown = v.shown, Exact = v.exact, Rough = Rough(v.exact), Terms = terms, Network = number };
                }
                foreach (var e in net.Elements.Values)
                {
                    if (Logic.Contains(e.Name)) continue;
                    if (Coils.TryGetValue(e.Name, out var verb))
                    {
                        var to = Made(() => Pin(e, "operand"));
                        var when = Made(() => Pin(e, "in"));
                        if (to != null && when != null) yield return (verb + to.Exact + " is written", null, when);
                        continue;
                    }
                    var outputs = net.Wires.Where(w => w.Source.Kind == EndpointKind.Pin && w.Source.UId == e.UId)
                                           .SelectMany(w => w.Targets.Where(t => t.Kind == EndpointKind.Operand).Select(t => (pin: w.Source.Pin, uid: t.UId))).ToList();
                    // a box of TIA Portal is known by its instance or by what it writes, a called block by its name
                    var id = e.IsCall ? "\"" + e.Name + "\"" : e.Name + (!string.IsNullOrEmpty(e.Instance) ? " " + template(e.Instance) : outputs.Count > 0 ? " to " + Operand(outputs[0].uid).exact : feeds.TryGetValue(e.UId + ".operand", out var on) && on.Kind == EndpointKind.Operand ? " " + Operand(on.UId).exact : "");
                    if (e.IsCall && !string.IsNullOrEmpty(e.Instance)) yield return (id, "instance", new Fact { Shown = e.Instance, Exact = template(e.Instance), Rough = Rough(template(e.Instance)), Network = number });
                    else yield return (id, "", new Fact { Shown = "", Exact = "", Rough = "", Network = number });
                    foreach (var pin in feeds.Keys.Where(k => k.StartsWith(e.UId + ".", StringComparison.Ordinal)).Select(k => k.Substring(e.UId.Length + 1)).ToList())
                    {
                        var fact = Made(() => Pin(e, pin));
                        if (fact != null && !(pin.Equals("en", StringComparison.OrdinalIgnoreCase) && fact.Exact == "TRUE")) yield return (id, pin, fact);
                    }
                    foreach (var (pin, uid) in outputs)
                    {
                        var o = Operand(uid);
                        yield return (id, pin + " (output)", new Fact { Shown = o.shown, Exact = o.exact, Rough = Rough(o.exact), Network = number });
                    }
                }
            }
        }

        internal static Member Read(string name, BlockDocument doc, bool safety = false)
        {
            var member = new Member { Name = name, Safety = safety };
            var template = Template(name);
            var times = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var net in doc.Networks.Where(n => n.Graph != null))
            {
                string full = null;
                foreach (var (key, pin, fact) in new Reader(net.Graph, template).Read(net.Index))
                {
                    if (pin == null || pin == "" || pin == "instance")
                    {
                        times[key] = times.TryGetValue(key, out var n) ? n + 1 : 1;
                        full = times[key] == 1 ? key : key + " no. " + times[key];
                    }
                    fact.Key = pin == null || pin == "" ? full : full + "." + pin;
                    fact.Box = full;
                    if (!member.Facts.ContainsKey(fact.Key)) member.Facts[fact.Key] = fact;
                }
            }
            member.Places = new HashSet<string>(member.Facts.Keys.Select(Rough), StringComparer.OrdinalIgnoreCase);
            return member;
        }

        // ------------------------------------------------------------ groups

        static double Likeness(Member a, Member b)
        {
            var (small, big) = a.Places.Count < b.Places.Count ? (a.Places, b.Places) : (b.Places, a.Places);
            if (big.Count == 0 || small.Count < Nearly * big.Count) return 0;
            var both = small.Count(big.Contains);
            return both / (double)(small.Count + big.Count - both);
        }

        internal static List<Group> Grouped(List<Member> members)
        {
            // one coil is enough: a place names what is written, less the block's own name, so two blocks are not alike by chance
            // (from 3 places on, small copies were left out; planted faults 31, 32 and 34; no other line on three real exports)
            var open = members.Where(m => m.Places.Count > 0).ToList();
            var like = new Dictionary<Member, List<(Member other, double much)>>();
            foreach (var m in open) like[m] = new List<(Member, double)>();
            for (var i = 0; i < open.Count; i++)
                for (var j = i + 1; j < open.Count; j++)
                {
                    var much = Likeness(open[i], open[j]);
                    if (much < Nearly) continue;
                    like[open[i]].Add((open[j], much));
                    like[open[j]].Add((open[i], much));
                }
            var groups = new List<Group>();
            var free = new HashSet<Member>(open);
            var centres = new List<Member>();
            while (true)
            {
                // around the block that has most like it; sizes, then names, so that the same export gives the same groups
                var centre = free.Select(m => (m, n: like[m].Count(l => l.much >= Alike && free.Contains(l.other)))).Where(x => x.n >= 2)
                                 .OrderByDescending(x => x.n).ThenBy(x => x.m.Name, StringComparer.OrdinalIgnoreCase).Select(x => x.m).FirstOrDefault();
                if (centre == null) break;
                var group = new Group { Members = like[centre].Where(l => l.much >= Alike && free.Contains(l.other)).Select(l => l.other).Concat(new[] { centre }).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList() };
                foreach (var m in group.Members) free.Remove(m);
                groups.Add(group);
                centres.Add(centre);
            }
            foreach (var m in free)
            {
                var best = like[m].Where(l => centres.Contains(l.other)).OrderByDescending(l => l.much).FirstOrDefault();
                if (best.other != null) groups[centres.IndexOf(best.other)].NearlyFit.Add(m.Name);
            }
            foreach (var g in groups) Compare(g);
            return groups;
        }

        /// <summary>How many of n may differ to be the odd ones: one of three to nine, a tenth of more.</summary>
        static int Few(int n) => Math.Max(1, n / 10);

        static void Compare(Group group)
        {
            var n = group.Members.Count;
            var few = Few(n);
            var found = new List<(Member who, string box, Fact at, string place, string text)>();
            foreach (var key in group.Members.SelectMany(m => m.Facts.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                var have = group.Members.Where(m => m.Facts.ContainsKey(key)).ToList();
                var box = have[0].Facts[key].Box;
                if (have.Count <= few)
                {
                    // only whole boxes and writes: each of their inputs would say the same again
                    if (box == key || key == box + ".instance") foreach (var m in have) found.Add((m, box, m.Facts[key], box, "only here"));
                    continue;
                }
                if (n - have.Count > 0 && n - have.Count <= few)
                    foreach (var m in group.Members.Where(m => !m.Facts.ContainsKey(key)))
                        found.Add((m, box, null, key, m.Facts.Values.Any(f => f.Box.Equals(box, StringComparison.OrdinalIgnoreCase)) ? "not wired here; the others have " + Example(have, key) : "missing here"));
                if (n - have.Count > few) continue;
                var facts = have.Select(m => (who: m, fact: m.Facts[key])).ToList();
                if (Odd(facts, f => f.Rough, few, found, box, key)) continue;
                if (Odd(facts, f => f.Exact, few, found, box, key)) continue;
                // nothing most agree on: at least the single conditions nearly all ask for
                foreach (var term in facts.SelectMany(f => f.fact.Terms.Keys).GroupBy(t => t, StringComparer.OrdinalIgnoreCase).Where(t => t.Count() < facts.Count && facts.Count - t.Count() <= few).Select(t => t.Key).ToList())
                {
                    var opposite = term.StartsWith("NOT ", StringComparison.Ordinal) ? term.Substring(4) : "NOT " + term;
                    foreach (var (who, fact) in facts.Where(f => !f.fact.Terms.ContainsKey(term)))
                        found.Add((who, box, fact, key, fact.Terms.ContainsKey(opposite) ? "asks for " + opposite + "; the others for the opposite" : "does not ask for " + term + "; the others do"));
                }
            }
            // a missing box says it once, not for every input
            var whole = new HashSet<(Member, string)>(found.Where(f => f.text == "missing here").Select(f => (f.who, f.box)));
            found = found.Where(f => f.text != "missing here").Concat(whole.Select(w => (who: w.Item1, box: w.Item2, at: (Fact)null, place: w.Item2, text: "missing here"))).ToList();
            foreach (var variant in found.GroupBy(f => f.who).Where(g => g.Count() >= VariantFrom).ToList())
            {
                group.Variants.Add(variant.Key.Name + " differs in " + variant.Count() + " places, e.g. " + variant.First().place + ": " + variant.First().text);
                found.RemoveAll(f => f.who == variant.Key);
            }
            // where many have something of their own, that is the pattern and no difference
            foreach (var own in found.Where(f => f.text == "only here").GroupBy(f => f.place.EndsWith(" is written", StringComparison.Ordinal)).Where(g => g.Select(f => f.who).Distinct().Count() > few).ToList())
                found.RemoveAll(f => f.text == "only here" && f.place.EndsWith(" is written", StringComparison.Ordinal) == own.Key);
            // the same words for several blocks are one line, and so are several places of one block that differ in the same way
            var lines = found.GroupBy(f => (f.place, f.text)).Select(same => new Difference { Of = n, Place = same.Key.place, Text = same.Key.text, Network = same.Count() == 1 ? same.First().at?.Network ?? 0 : 0,
                Blocks = same.Select(f => f.who.Name + (f.who.Safety ? " [safety]" : "")).Distinct().OrderBy(b => b, StringComparer.OrdinalIgnoreCase).ToList() });
            foreach (var same in lines.GroupBy(l => (string.Join("|", l.Blocks), l.Text)).ToList())
            {
                var first = same.First();
                if (same.Count() > 1) first.Place += " (and " + (same.Count() == 2 ? same.Last().Place : (same.Count() - 1) + " more places") + ")";
                // what stands in one block, with its real name
                var cut = first.Text.IndexOf(" here; the others ", StringComparison.Ordinal);
                if (first.Blocks.Count == 1 && cut > 0) first.Text = Parts(first.Blocks[0].Replace(" [safety]", "")).Aggregate(first.Text.Substring(0, cut), (t, p) => t.Replace(p.put, p.text)) + first.Text.Substring(cut);
                group.Differences.Add(first);
            }
        }

        static string Example(List<Member> have, string key) => Short(have.GroupBy(m => m.Facts[key].Exact, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).First().First().Facts[key].Exact);

        static string Short(string text) => text.Length > 160 ? text.Substring(0, 160) + "…" : text;

        /// <summary>True when nearly all agree; the others are added.</summary>
        static bool Odd(List<(Member who, Fact fact)> facts, Func<Fact, string> by, int few, List<(Member, string, Fact, string, string)> found, string box, string key)
        {
            var most = facts.GroupBy(f => by(f.fact), StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).First();
            var others = facts.Where(f => !string.Equals(by(f.fact), most.Key, StringComparison.OrdinalIgnoreCase)).ToList();
            if (others.Count > few || most.Count() < 2) return false;
            if (others.Count == 0) return false;                                       // the same without the numbers: the numbers are looked at next
            var usual = most.GroupBy(f => f.fact.Exact, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).First().First().fact;
            foreach (var (who, fact) in others) found.Add((who, box, fact, key, Told(fact, usual, by)));
            return true;
        }

        static string Told(Fact here, Fact usual, Func<Fact, string> by)
        {
            // the same conditions, some more or fewer: name only those
            string Bare(string t) => by(new Fact { Exact = t, Rough = Rough(t) });
            if (here.Terms.Count + usual.Terms.Count > 2)
            {
                var (mine, theirs) = (new HashSet<string>(here.Terms.Keys.Select(Bare), StringComparer.OrdinalIgnoreCase), new HashSet<string>(usual.Terms.Keys.Select(Bare), StringComparer.OrdinalIgnoreCase));
                var more = here.Terms.Where(t => !theirs.Contains(Bare(t.Key))).Select(t => t.Key).ToList();
                var less = usual.Terms.Keys.Where(t => !mine.Contains(Bare(t))).ToList();
                if (more.Count + less.Count > 0 && more.Count + less.Count <= 4 && mine.Overlaps(theirs))
                    return (less.Count > 0 ? "without " + string.Join(", ", less) : "") + (less.Count > 0 && more.Count > 0 ? "; " : "") + (more.Count > 0 ? "with " + string.Join(", ", more) : "") + "; the others " + (less.Count > 0 && more.Count > 0 ? "the other way round" : less.Count > 0 ? "ask for it" : "do not");
            }
            return Short(here.Exact) + " here; the others " + Short(usual.Exact);
        }

        // ------------------------------------------------------------ the export

        static readonly ConditionalWeakTable<OfflineExport, Dictionary<string, Result>> Cache = new ConditionalWeakTable<OfflineExport, Dictionary<string, Result>>();

        internal static Result Find(OfflineExport export, string plc)
        {
            var known = Cache.GetOrCreateValue(export);
            lock (known) return known.TryGetValue(plc, out var r) ? r : known[plc] = ReadAll(export, plc);
        }

        public static Dictionary<string, object> Check(OfflineExport export, string plc, int? limit)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var r = Find(export, plc);
            var rows = r.Ranked().Select(d => d.ToString()).ToList();
            var max = limit ?? 60;
            var answer = new Dictionary<string, object>
            {
                ["export"] = export.Name + "/" + plc,
                ["check"] = "built_alike",
                ["result"] = r.Compared + " LAD and FBD blocks compared: " + (r.Groups.Count == 0 ? "no three of them are built alike." : r.Groups.Count + (r.Groups.Count == 1 ? " group" : " groups") + " of three or more built alike, with " + r.Groups.Sum(g => g.Members.Count) + " blocks; " +
                             rows.Count + (rows.Count == 1 ? " difference." : " differences.")),
            };
            if (r.Groups.Count > 0) answer["how_to_read"] = "It differs, which can be on purpose. ‹own›, ‹device›, ‹part› and ‹station› stand for the block's own name and its parts, (open) for an input nobody wired.";
            if (rows.Count > 0) answer["differences"] = rows.Take(max).ToList();
            if (rows.Count > max) answer["more_differences"] = (rows.Count - max) + " more (limit=N)";
            if (r.Groups.Count > 0) answer["groups"] = r.Groups.OrderBy(g => !g.Counted).ThenByDescending(g => g.Members.Count).Select(g => g.ToString()).ToList();
            var variants = r.Groups.SelectMany(g => g.Variants).ToList();
            if (variants.Count > 0) answer["other_variants"] = variants.Take(20).Concat(variants.Count > 20 ? new[] { "… " + (variants.Count - 20) + " more" } : new string[0]).ToList();
            var not = new List<string>();
            if (r.OtherLanguage > 0) not.Add(r.OtherLanguage + " blocks in GRAPH, SCL or STL");
            if (r.OfLibrary > 0) not.Add(r.OfLibrary + " blocks of library types");
            if (r.Unread.Count > 0) not.Add(r.Unread.Count + " blocks that could not be read, e.g. " + r.Unread[0]);
            if (not.Count > 0) answer["not_compared"] = not;
            answer["read_only"] = "Read from the exported files, without TIA Portal.";
            answer["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 1);
            if (limit == null && answer.TryGetValue("differences", out var list) && Tia.PlcOps.FitAnswer(answer, (List<string>)list)) answer["more_differences"] = (rows.Count - ((List<string>)list).Count) + " more (limit=N)";
            return answer;
        }

        static Result ReadAll(OfflineExport export, string plc)
        {
            var result = new Result();
            var members = new List<Member>();
            foreach (var item in export.Items.Where(i => i.Plc == plc && !i.IsLibraryLink && (i.Type == "FB" || i.Type == "FC" || i.Type == "OB")).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var doc = item.Lines.HasValue ? null : SimaticMl.Parse(OfflineExport.ReadText(item.FullPath), item.TextLanguage);
                    if (item.TypeGuid != null) { result.OfLibrary++; continue; }        // each does something else, and it changes only through its type
                    if (doc == null || doc.Graph != null || doc.Networks.All(n => n.Graph == null)) { result.OtherLanguage++; continue; }
                    members.Add(Read(item.Name, doc, item.IsSafety));
                }
                catch (Exception e) when (!(e is OutOfMemoryException) && !(e is UserError)) { result.Unread.Add(item.Name + ": " + PlainWords.Why(e)); }
            }
            result.Compared = members.Count;
            result.Groups = Grouped(members);
            return result;
        }
    }
}
