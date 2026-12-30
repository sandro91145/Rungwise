using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// Finding a place by words (backlog item 52): "door station 3" in the names, titles and comments of an export, in every language.
    /// A place is a block, a network, a step, a transition, a line, a member or a tag, with everything written on it.
    /// </summary>
    internal static class OfflineWords
    {
        internal enum Kind { Block, Network, Step, Line, Tag, Member, NameOnly }

        internal sealed class Place
        {
            public OfflineItem Item;
            public Kind Kind;
            public string Where, Name;
            public List<(string language, string text)> Texts = new List<(string, string)>();
            public string Plain;                // every text as Plainly writes it, with | between
        }

        internal sealed class Hit { public Place Place; public int Own, With; }

        internal sealed class Found
        {
            public OfflineItem Item;
            public int Tier;                    // 1 all words in one place, 2 with the block's name or title, 3 in one network, 4 only some in one network
            public int Here;                    // the words found anywhere in the block, as bits
            public double Weight;
            public List<Hit> Hits = new List<Hit>();
        }

        internal sealed class Answer
        {
            public List<string> Words = new List<string>(), Ignored = new List<string>(), Nowhere = new List<string>();
            public List<Found> Blocks = new List<Found>();
            public int Everything;
        }

        // ------------------------------------------------------------ writing alike

        /// <summary>Lower case, ä as ae, no accents, everything that is no letter or digit as one space, and a space before a capital inside a word.</summary>
        internal static string Plainly(string text)
        {
            var b = new StringBuilder((text ?? "").Length + 8);
            var before = ' ';
            foreach (var c in (text ?? "").Normalize(NormalizationForm.FormC))
            {
                if (char.IsUpper(c) && char.IsLower(before)) b.Append(' ');
                before = c;
                switch (char.ToLowerInvariant(c))
                {
                    case 'ä': b.Append("ae"); continue;
                    case 'ö': b.Append("oe"); continue;
                    case 'ü': b.Append("ue"); continue;
                    case 'ß': b.Append("ss"); continue;
                }
                if (c < 128) { if (char.IsLetterOrDigit(c)) b.Append(char.ToLowerInvariant(c)); else if (b.Length > 0 && b[b.Length - 1] != ' ') b.Append(' '); continue; }
                foreach (var d in c.ToString().Normalize(NormalizationForm.FormD))
                    if (char.IsLetterOrDigit(d)) b.Append(char.ToLowerInvariant(d));
                    else if (CharUnicodeInfo.GetUnicodeCategory(d) != UnicodeCategory.NonSpacingMark && b.Length > 0 && b[b.Length - 1] != ' ') b.Append(' ');
            }
            return b.ToString().Trim();
        }

        // words that say nothing about the place; only left out when others remain
        static readonly HashSet<string> Small = new HashSet<string>(("the a an of in on at is are and or for to where which what when how does do with from handled " +
            "der die das den dem des ein eine einer und oder in im am an auf ist sind wo wird werden welche welcher was wann wie fuer von vom zu zum zur mit bei " +
            "o os as um uma de do da dos das em no na e ou para com onde qual quando").Split(' '), StringComparer.Ordinal);

        internal static bool Has(string plain, string word)
        {
            if (word.All(char.IsDigit))
            {
                // a number is a whole number: 3 is in "Station 3" and "ST03", not in "Station 30"
                var number = word.TrimStart('0');
                if (number.Length == 0) number = "0";
                for (var i = plain.IndexOf(number, StringComparison.Ordinal); i >= 0; i = plain.IndexOf(number, i + 1, StringComparison.Ordinal))
                {
                    if (i + number.Length < plain.Length && char.IsDigit(plain[i + number.Length])) continue;
                    var j = i;
                    while (j > 0 && plain[j - 1] == '0') j--;
                    if (j == 0 || !char.IsDigit(plain[j - 1])) return true;
                }
                return false;
            }
            if (word.Length < 4) return plain.StartsWith(word, StringComparison.Ordinal) || plain.IndexOf(" " + word, StringComparison.Ordinal) >= 0;
            // 12ab_100, not-halt or eStop: written together, apart or with another sign between
            if (word.IndexOf('-') >= 0) return Apart(plain, word.Replace("-", ""));
            return plain.IndexOf(word, StringComparison.Ordinal) >= 0 || word.Length >= 5 && Apart(plain, word);
        }

        /// <summary>The word with or without spaces in it; '|' between two texts is never skipped, and a number at its end is a whole one.</summary>
        static bool Apart(string plain, string word)
        {
            for (var i = plain.IndexOf(word[0]); i >= 0; i = plain.IndexOf(word[0], i + 1))
            {
                int p = i, w = 0;
                while (p < plain.Length && w < word.Length)
                    if (plain[p] == word[w]) { p++; w++; }
                    else if (plain[p] == ' ') p++;
                    else break;
                if (w == word.Length && !(char.IsDigit(word[w - 1]) && p < plain.Length && char.IsDigit(plain[p]))) return true;
            }
            return false;
        }

        // ------------------------------------------------------------ reading

        static string L(XElement e) => e.Name.LocalName;
        /// <summary>A long description says a little about everything: its lines are places of their own, so that words far apart are not taken for one statement.</summary>
        static IEnumerable<Place> Parts(OfflineItem item, Kind kind, string where, string name, IEnumerable<(string language, string text)> texts)
        {
            const int Long = 200;
            var all = texts.Select(t => (t.language, text: t.text ?? "")).ToList();
            yield return New(item, kind, where, name, all.Where(t => t.text.Length <= Long).Select(t => (t.language, Clean(t.text))));
            foreach (var t in all.Where(t => t.text.Length > Long))
                foreach (var part in Regex.Split(t.text, @"\r?\n|(?<=[.;!?])\s+").Select(Clean).Where(p => p.Length > 1))
                    yield return New(item, Kind.Line, where ?? "the block's description", null, new[] { (t.language, part) });
        }

        static string Clean(string text) => Regex.Replace((text ?? "").Trim(), @"\s+", " ");

        /// <summary>The texts right below an element: MultilingualText of an object, or MultiLanguageText in a comment or title.</summary>
        static IEnumerable<(string, string)> TextsOf(XElement e)
        {
            foreach (var t in e.Descendants())
                if (L(t) == "MultiLanguageText") yield return ((string)t.Attribute("Lang"), t.Value);
                else if (L(t) == "MultilingualTextItem")
                    yield return (t.Descendants().FirstOrDefault(x => L(x) == "Culture")?.Value, t.Descendants().FirstOrDefault(x => L(x) == "Text")?.Value ?? "");
        }

        static Place New(OfflineItem item, Kind kind, string where, string name, IEnumerable<(string language, string text)> texts)
        {
            var p = new Place { Item = item, Kind = kind, Where = where, Name = name };
            foreach (var t in texts.Select(t => (t.language, text: Clean(t.text)))) if (t.text.Length > 0 && !p.Texts.Contains(t)) p.Texts.Add(t);
            if (string.IsNullOrEmpty(name) && p.Texts.Count == 0) return null;
            p.Plain = string.Join(" | ", new[] { name }.Concat(p.Texts.Select(t => t.text).Distinct()).Select(Plainly));
            return p;
        }

        internal static List<Place> Read(OfflineItem item)
        {
            var places = new List<Place>();
            void Add(Place p) { if (p != null) places.Add(p); }
            if (item.IsLibraryLink) { Add(New(item, Kind.NameOnly, null, item.Name, new (string, string)[0])); return places; }
            if (item.Lines.HasValue) { Source(item, Add); return places; }
            var root = OfflineExport.LoadXml(item.FullPath).Root;
            var self = root?.Elements().FirstOrDefault(e => L(e).StartsWith("SW.", StringComparison.Ordinal));
            if (self == null) return places;
            IEnumerable<(string, string)> Own(XElement e) =>
                (e.Elements().FirstOrDefault(x => L(x) == "ObjectList")?.Elements() ?? Enumerable.Empty<XElement>()).Where(x => L(x) == "MultilingualText").SelectMany(TextsOf);
            if (item.Type != "InstanceDB") foreach (var p in Parts(item, Kind.Block, null, item.Name, Own(self))) Add(p);
            else { Add(New(item, Kind.NameOnly, null, item.Name, new (string, string)[0])); return places; }                  // its members are those of the FB
            if (item.IsTagTable)
            {
                foreach (var t in self.Descendants().Where(e => L(e) == "SW.Tags.PlcTag" || L(e) == "SW.Tags.PlcUserConstant"))
                {
                    string Attribute(string n) => t.Elements().FirstOrDefault(x => L(x) == "AttributeList")?.Elements().FirstOrDefault(x => L(x) == n)?.Value;
                    Add(New(item, Kind.Tag, (Attribute("LogicalAddress") ?? "constant").Replace(" ", ""), Attribute("Name"), Own(t)));
                }
                return places;
            }
            foreach (var section in self.Descendants().Where(e => L(e) == "Section" && L(e.Parent) == "Sections" && L(e.Parent.Parent) == "Interface")) Members(item, section, "", Add);
            var network = 0;
            foreach (var unit in self.Descendants().Where(e => L(e) == "SW.Blocks.CompileUnit"))
            {
                network++;
                var graph = unit.Descendants().FirstOrDefault(e => L(e) == "Graph");
                if (graph == null) foreach (var p in Parts(item, Kind.Network, "network " + network, null, Own(unit))) Add(p);
                else Graph(item, graph, Add);
                var where = graph == null ? "network " + network : "in the sequence";
                foreach (var t in unit.Descendants().Where(e => L(e) == "Text" && (L(e.Parent) == "LineComment" || L(e.Parent) == "StructuredText")))
                    Add(New(item, Kind.Line, where, null, new[] { ((string)null, Clean(t.Value)) }));
            }
            return places;
        }

        static void Members(OfflineItem item, XElement parent, string path, Action<Place> add)
        {
            foreach (var m in parent.Elements().Where(e => L(e) == "Member"))
            {
                var name = path + (string)m.Attribute("Name");
                var type = (string)m.Attribute("Datatype");
                add(New(item, Kind.Member, type, name, m.Elements().Where(e => L(e) == "Comment").SelectMany(TextsOf)));
                foreach (var s in m.Elements().Where(e => L(e) == "Subelement" && e.Elements().Any(x => L(x) == "Comment")))
                    add(New(item, Kind.Member, null, name + "[" + (string)s.Attribute("Path") + "]", s.Elements().Where(e => L(e) == "Comment").SelectMany(TextsOf)));
                // the members of a data type used here are found in the data type itself
                if (type == null || !type.Contains("\"")) Members(item, m, name + ".", add);
            }
        }

        static void Graph(OfflineItem item, XElement graph, Action<Place> add)
        {
            foreach (var e in graph.Descendants())
                switch (L(e))
                {
                    case "Step":
                        add(New(item, Kind.Step, "step " + (string)e.Attribute("Number"), (string)e.Attribute("Name"),
                                e.Elements().Where(x => L(x) == "Comment").Concat(e.Elements().Where(x => L(x) == "Actions").Elements().Where(x => L(x) == "Title")).SelectMany(TextsOf)));
                        break;
                    case "Transition":
                        add(New(item, Kind.Step, "transition " + (string)e.Attribute("Number"), (string)e.Attribute("Name"), e.Elements().Where(x => L(x) == "Comment").SelectMany(TextsOf)));
                        break;
                    case "Sequence":
                    case "PermanentOperation":
                    case "PreOperations":
                    case "PostOperations":
                        var texts = e.Elements().Where(x => L(x) == "Title" || L(x) == "Comment").SelectMany(TextsOf).ToList();
                        if (texts.Count > 0) add(New(item, Kind.Network, L(e) == "Sequence" ? "sequence" : "permanent instructions", null, texts));
                        break;
                }
        }

        static readonly Regex Remark = new Regex(@"'(?:\$.|[^'$\n])*'|""[^""\n]*""|//(?<t>[^\n]*)|\(\*(?<t>[\s\S]*?)\*\)|/\*(?<t>[\s\S]*?)\*/", RegexOptions.Compiled);
        static readonly Regex Declared = new Regex(@"^\s*""?(?<n>[\p{L}_]\w*)""?\s*(?:\{[^}]*\})?\s*:\s*(?!=)(?<t>[^;:=]+)", RegexOptions.Compiled);
        static readonly Regex Title = new Regex(@"(?m)^\s*TITLE\s*=\s*(?<t>.+)$", RegexOptions.Compiled);

        static void Source(OfflineItem item, Action<Place> add)
        {
            var text = OfflineExport.ReadText(item.FullPath).Replace("\r\n", "\n");
            var title = Title.Match(text);
            add(New(item, item.Type == "InstanceDB" ? Kind.NameOnly : Kind.Block, null, item.Name, title.Success ? new[] { ((string)null, Clean(title.Groups["t"].Value)) } : new (string, string)[0]));
            if (item.Type == "InstanceDB") return;
            var remarks = new Dictionary<int, string>();
            foreach (Match m in Remark.Matches(text).Cast<Match>().Where(m => m.Groups["t"].Success))
            {
                var line = 1;
                for (var i = 0; i < m.Index; i++) if (text[i] == '\n') line++;
                remarks[line] = (remarks.TryGetValue(line, out var had) ? had + " " : "") + Clean(m.Groups["t"].Value);
            }
            var lines = text.Split('\n');
            var code = false;
            for (var i = 0; i < lines.Length; i++)
            {
                if (Regex.IsMatch(lines[i], @"^\s*BEGIN\s*$", RegexOptions.IgnoreCase)) code = true;
                var declared = code ? Match.Empty : Declared.Match(lines[i]);
                var remark = remarks.TryGetValue(i + 1, out var r) ? new[] { ((string)null, r) } : new (string, string)[0];
                if (declared.Success && !Regex.IsMatch(declared.Groups["n"].Value, "^(VERSION|TITLE|AUTHOR|FAMILY|NAME)$", RegexOptions.IgnoreCase)) add(New(item, Kind.Member, declared.Groups["t"].Value.Trim(), declared.Groups["n"].Value, remark));
                else if (remark.Length > 0) add(New(item, Kind.Line, "line " + (i + 1), null, remark));
            }
        }

        // ------------------------------------------------------------ one index per PLC

        internal sealed class Index { public List<Place> Places = new List<Place>(); public List<string> Unread = new List<string>(); }

        static readonly ConditionalWeakTable<OfflineExport, Dictionary<string, Index>> Cache = new ConditionalWeakTable<OfflineExport, Dictionary<string, Index>>();

        internal static Index Of(OfflineExport export, string plc)
        {
            var known = Cache.GetValue(export, _ => new Dictionary<string, Index>(StringComparer.OrdinalIgnoreCase));
            lock (known)
            {
                if (known.TryGetValue(plc, out var index)) return index;
                var items = export.Items.Where(i => i.Plc == plc).ToList();
                var read = new List<Place>[items.Count];
                var failed = new string[items.Count];
                Parallel.For(0, items.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, Environment.ProcessorCount - 1)) }, i =>
                {
                    try { read[i] = Read(items[i]); }
                    catch (Exception e) when (!(e is OutOfMemoryException)) { failed[i] = items[i].Name + ": " + PlainWords.Why(e); }
                });
                index = new Index { Places = read.Where(r => r != null).SelectMany(r => r).ToList(), Unread = failed.Where(f => f != null).ToList() };
                return known[plc] = index;
            }
        }

        // ------------------------------------------------------------ asking

        internal static List<string> Words(string query, List<string> ignored)
        {
            // what is written together with - _ . or + stays together: Not-Halt, 12AB_100
            var all = Regex.Split(query ?? "", @"[^\p{L}\p{M}\d\-_.+]+").Select(w => string.Join("-", w.Split('-', '_', '.', '+').Select(p => Plainly(p).Replace(" ", "")).Where(p => p.Length > 0)))
                           .Where(w => w.Length > 0).Distinct().ToList();
            var telling = all.Where(w => !Small.Contains(w) && (w.Length > 1 || char.IsDigit(w[0]))).ToList();
            if (telling.Count == 0) return all;
            ignored.AddRange(all.Except(telling));
            return telling;
        }

        internal static Answer Ask(List<Place> places, string query)
        {
            var answer = new Answer();
            answer.Words = Words(query, answer.Ignored);
            // a word written together that is nowhere like that: its parts
            answer.Words = answer.Words.SelectMany(w => w.IndexOf('-') < 0 || places.Any(p => Has(p.Plain, w)) ? new[] { w } : w.Split('-')).Distinct().ToList();
            var n = Math.Min(answer.Words.Count, 30);
            if (n == 0) return answer;
            var everything = (1 << n) - 1;
            var count = new int[n];
            int Bits(string plain) { var bits = 0; for (var i = 0; i < n; i++) if (Has(plain, answer.Words[i])) bits |= 1 << i; return bits; }

            foreach (var block in places.GroupBy(p => p.Item))
            {
                var titles = block.Where(p => p.Kind == Kind.Block).SelectMany(p => p.Texts).Select(t => t.text).Where(t => t.Length <= 100).Distinct();
                var around = string.Join(" | ", new[] { block.Key.Name, block.Key.Folder }.Concat(titles).Select(Plainly));
                var context = Bits(around);
                var found = new Found { Item = block.Key };
                var union = 0;
                foreach (var p in block)
                {
                    var own = Bits(p.Plain);
                    if (own == 0) continue;
                    union |= own;
                    found.Hits.Add(new Hit { Place = p, Own = own, With = own | context });
                }
                if (found.Hits.Count == 0) continue;
                for (var i = 0; i < n; i++) if ((union & 1 << i) != 0) count[i]++;
                found.Tier = found.Hits.Any(h => h.Own == everything) ? 1 : found.Hits.Any(h => h.With == everything) ? 2
                    : found.Hits.Where(h => (h.Place.Where ?? "").StartsWith("network ", StringComparison.Ordinal)).GroupBy(h => h.Place.Where).Any(g => g.Aggregate(context, (b, h) => b | h.Own) == everything) ? 3 : 4;
                found.Here = union | context;
                answer.Blocks.Add(found);
            }
            for (var i = 0; i < n; i++) if (count[i] == 0) answer.Nowhere.Add(answer.Words[i]);
            // a word that is in few blocks says more than one that is everywhere
            var rare = count.Select(c => Math.Log((answer.Blocks.Count + 2.0) / (c + 1.0)) + 0.1).ToArray();
            double Worth(int bits) { var sum = 0.0; for (var i = 0; i < n; i++) if ((bits & 1 << i) != 0) sum += rare[i]; return sum; }
            foreach (var f in answer.Blocks)
            {
                f.Hits = f.Hits.OrderByDescending(h => Worth(h.Own)).ThenBy(h => h.Place.Kind).ThenBy(h => h.Place.Plain.Length).ToList();
                f.Weight = (f.Hits.Max(h => Worth(h.With) + Worth(h.Own)) + 0.2 * Worth(f.Here)) * (f.Item.IsDataType || (f.Item.Type ?? "").EndsWith("DB", StringComparison.Ordinal) ? 0.85 : 1);      // a data type repeats the members of the block it is for
            }
            answer.Everything = everything;
            answer.Blocks = answer.Blocks.OrderBy(f => f.Tier).ThenByDescending(f => Math.Round(f.Weight, 6)).ThenBy(f => f.Hits[0].Place.Kind)
                                         .ThenByDescending(f => f.Hits.Count(h => h.Own == f.Hits[0].Own)).ThenBy(f => f.Item.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return answer;
        }

        /// <summary>One hit as a line: where, the name, and the text in the language that has most of the words.</summary>
        internal static string Line(Place p, List<string> words, string language)
        {
            var text = p.Texts.OrderByDescending(t => { var plain = Plainly(t.text); return words.Count(w => Has(plain, w)); })
                              .ThenByDescending(t => string.Equals(t.language, language, StringComparison.OrdinalIgnoreCase)).Select(t => t.text).FirstOrDefault();
            if (text != null && text.Length > 160)
            {
                // the part round the first word found, not the beginning of a long comment
                var plainWords = Regex.Matches(text, @"[\p{L}\d]+").Cast<Match>().FirstOrDefault(m => { var x = Plainly(m.Value); return words.Any(w => Has(x, w)); });
                var from = Math.Max(0, Math.Min((plainWords?.Index ?? 0) - 50, text.Length - 160));
                text = (from > 0 ? "…" : "") + text.Substring(from, 160) + (from + 160 < text.Length ? "…" : "");
            }
            var said = text == null ? "" : " // " + text;
            switch (p.Kind)
            {
                case Kind.Block: return "the block itself" + said;
                case Kind.NameOnly: return "its name";
                case Kind.Step: return p.Where + " '" + p.Name + "'" + said;
                case Kind.Tag: return p.Name + " (" + p.Where + ")" + said;
                case Kind.Member: return "member " + p.Name + (p.Where == null ? "" : " : " + p.Where) + said;
                default: return p.Where + said;
            }
        }
    }
}
