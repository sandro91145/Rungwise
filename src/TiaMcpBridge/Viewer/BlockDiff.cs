using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace TiaMcpBridge.Viewer
{
    internal enum DiffKind { Same, Changed, Added, Removed }

    /// <summary>One network (or GRAPH step / transition / permanent instruction) compared between two versions.</summary>
    internal sealed class PartChange
    {
        public DiffKind Kind { get; set; }
        /// <summary>Part key in the old / new version ("N3" = network 3, "S2", "T4", "PRE"...), null when missing there.</summary>
        public string OldKey { get; set; }
        public string NewKey { get; set; }
        public Diagram Old { get; set; }
        public Diagram New { get; set; }
        public string Title { get; set; }
        /// <summary>Changed parts: texts (operands, instructions, code lines) that are only in the old / only in the new version.</summary>
        public HashSet<string> RemovedTexts { get; } = new HashSet<string>();
        public HashSet<string> AddedTexts { get; } = new HashSet<string>();
        /// <summary>Changed parts: boxes, contacts and wires that are only in the old / only in the new drawing (when the layout stayed mostly the same).</summary>
        public HashSet<Prim> RemovedPrims { get; } = new HashSet<Prim>();
        public HashSet<Prim> AddedPrims { get; } = new HashSet<Prim>();

        internal void FindChangedTexts()
        {
            if (Kind != DiffKind.Changed || Old == null || New == null) return;
            FindChangedPrims();
            var before = Texts(Old);
            var after = Texts(New);
            foreach (var t in before.Keys) if (!after.TryGetValue(t, out var n) || n < before[t]) RemovedTexts.Add(t);
            foreach (var t in after.Keys) if (!before.TryGetValue(t, out var n) || n < after[t]) AddedTexts.Add(t);
        }

        /// <summary>
        /// Drawing elements that are only on one side. If most of the drawing moved (a branch was inserted and everything shifted),
        /// nothing is marked this way: then the network bar and the changed operands show the change better.
        /// </summary>
        void FindChangedPrims()
        {
            string Key(Prim p) => BlockDiff.Signature(new Diagram { Items = { p } });
            var oldGeo = Old.Items.Where(p => !(p is TextPrim)).ToList();
            var newGeo = New.Items.Where(p => !(p is TextPrim)).ToList();
            var oldCount = oldGeo.GroupBy(Key).ToDictionary(g => g.Key, g => g.Count());
            var newCount = newGeo.GroupBy(Key).ToDictionary(g => g.Key, g => g.Count());
            var added = new List<Prim>();
            var seen = new Dictionary<string, int>();
            foreach (var p in newGeo)
            {
                var k = Key(p);
                seen[k] = seen.TryGetValue(k, out var c) ? c + 1 : 1;
                if (!oldCount.TryGetValue(k, out var o) || seen[k] > o) added.Add(p);
            }
            var removed = new List<Prim>();
            seen.Clear();
            foreach (var p in oldGeo)
            {
                var k = Key(p);
                seen[k] = seen.TryGetValue(k, out var c) ? c + 1 : 1;
                if (!newCount.TryGetValue(k, out var n) || seen[k] > n) removed.Add(p);
            }
            var total = Math.Max(1, Math.Max(oldGeo.Count, newGeo.Count));
            if (added.Count + removed.Count > total * 0.6) return;   // everything moved: not useful
            foreach (var p in added) AddedPrims.Add(p);
            foreach (var p in removed) RemovedPrims.Add(p);
        }

        static Dictionary<string, int> Texts(Diagram d)
        {
            var counts = new Dictionary<string, int>();
            foreach (var t in d.Items.OfType<TextPrim>())
                counts[t.Text] = counts.TryGetValue(t.Text, out var c) ? c + 1 : 1;
            return counts;
        }
    }

    internal sealed class InterfaceChange
    {
        public DiffKind Kind { get; set; }
        public string Section { get; set; }
        public string Path { get; set; }
        public string Before { get; set; }
        public string After { get; set; }
    }

    /// <summary>
    /// Compares two versions of a block, network by network, like a code review: networks that are drawn exactly the same are
    /// equal; others are changed, added or removed (longest common subsequence, like a text diff). GRAPH steps and transitions
    /// are matched by their number. The interface is compared member by member.
    /// </summary>
    internal sealed class BlockDiff
    {
        public List<PartChange> Parts { get; } = new List<PartChange>();
        public List<InterfaceChange> Interface { get; } = new List<InterfaceChange>();
        public bool HeaderChanged { get; private set; }
        /// <summary>Author, family and version: "author: Test → Service".</summary>
        public List<string> Properties { get; } = new List<string>();
        /// <summary>A title or comment differs in some language, perhaps not in the one shown.</summary>
        public bool TextsChanged { get; private set; }
        public bool IsGraph { get; private set; }

        public int Changed => Parts.Count(p => p.Kind == DiffKind.Changed);
        public int Added => Parts.Count(p => p.Kind == DiffKind.Added);
        public int Removed => Parts.Count(p => p.Kind == DiffKind.Removed);
        public bool Any => Changed + Added + Removed + Interface.Count + Properties.Count > 0 || HeaderChanged || TextsChanged;

        /// <summary>Changed and added parts of the new version, by part key (for marking the block view).</summary>
        public Dictionary<string, DiffKind> NewMarks =>
            Parts.Where(p => p.NewKey != null && p.Kind != DiffKind.Same).ToDictionary(p => p.NewKey, p => p.Kind);

        /// <summary>In changed parts of the new version: the texts that are new (to highlight exactly what changed).</summary>
        public Dictionary<string, HashSet<string>> NewTexts =>
            Parts.Where(p => p.NewKey != null && p.AddedTexts.Count > 0).ToDictionary(p => p.NewKey, p => p.AddedTexts);

        public string Summary
        {
            get
            {
                var unit = IsGraph ? "element" : "network";
                var parts = new List<string>();
                if (Changed > 0) parts.Add(Changed + " " + unit + (Changed == 1 ? "" : "s") + " changed");
                if (Added > 0) parts.Add(Added + " added");
                if (Removed > 0) parts.Add(Removed + " removed");
                if (Interface.Count > 0) parts.Add("interface: " + Interface.Count + (Interface.Count == 1 ? " change" : " changes"));
                if (HeaderChanged) parts.Add("title/comment changed");
                parts.AddRange(Properties);
                if (parts.Count == 0 && TextsChanged) parts.Add("only titles or comments in another language changed");
                return parts.Count == 0 ? "no differences" : string.Join(", ", parts);
            }
        }

        public static BlockDiff Compare(BlockDocument before, BlockDocument after)
        {
            var diff = new BlockDiff { IsGraph = (after ?? before)?.Graph != null };
            var oldParts = Collect(before);
            var newParts = Collect(after);
            if (diff.IsGraph) MatchByKey(diff, oldParts, newParts);
            else MatchBySequence(diff, oldParts, newParts);
            foreach (var p in diff.Parts) p.FindChangedTexts();
            CompareInterface(diff, before, after);
            diff.HeaderChanged = before != null && after != null &&
                                 (Norm(before.Title) != Norm(after.Title) || Norm(before.Comment) != Norm(after.Comment));
            if (before != null && after != null)
            {
                void Property(string name, string old, string now)
                {
                    if (Norm(old) != Norm(now)) diff.Properties.Add(name + ": " + (string.IsNullOrEmpty(old) ? "(empty)" : old) + " → " + (string.IsNullOrEmpty(now) ? "(empty)" : now));
                }
                Property("author", before.Author, after.Author);
                Property("family", before.Family, after.Family);
                Property("version", before.Version ?? "0.1", after.Version ?? "0.1");
                diff.TextsChanged = (before.AllTexts ?? "") != (after.AllTexts ?? "");
            }
            return diff;
        }

        // ------------------------------------------------------------- parts

        sealed class Part
        {
            public string Key, Title, Signature;
            public string Name;   // network title without its number (to pair moved / renumbered networks)
            public Diagram Diagram;
        }

        static List<Part> Collect(BlockDocument block)
        {
            var list = new List<Part>();
            if (block == null) return list;
            if (block.Graph != null)
            {
                foreach (var s in GraphLayout.Sections(block))
                {
                    var d = Safe(() => GraphLayout.BuildSection(s));
                    d.Key = s.Key;
                    list.Add(new Part { Key = s.Key, Title = s.Header, Diagram = d, Signature = Signature(d) });
                }
                return list;
            }
            for (var i = 0; i < block.Networks.Count; i++)
            {
                var n = block.Networks[i];
                var d = Safe(() => NetworkLayout.Build(n, block.Language));
                d.Key = "N" + (i + 1);
                list.Add(new Part { Key = d.Key, Title = "Network " + (i + 1) + (string.IsNullOrWhiteSpace(n.Title) ? "" : ":  " + n.Title), Name = (n.Title ?? "").Trim(), Diagram = d,
                                    Signature = SameLayout(n, block) is Network plain ? Signature(Safe(() => NetworkLayout.Build(plain, block.Language))) : Signature(d) });
            }
            return list;
        }

        static Diagram Safe(Func<Diagram> build)
        {
            try { return build(); }
            catch (Exception e)
            {
                var d = new Diagram { Width = 600, Height = 40 };
                d.Text(0, 0, 2000, "could not be drawn (" + Offline.PlainWords.Why(e) + ")", TextStyle.Muted);
                return d;
            }
        }

        static readonly System.Text.RegularExpressions.Regex NetworkNumber = new System.Text.RegularExpressions.Regex(@"^Network \d+");

        /// <summary>Everything that is drawn: equal signature = the network looks exactly the same.</summary>
        internal static string Signature(Diagram d)
        {
            var sb = new StringBuilder();
            string F(float v) => Math.Round(v, 1).ToString(CultureInfo.InvariantCulture);
            foreach (var item in d.Items)
            {
                switch (item)
                {
                    case TextPrim t:
                        // the network number in the title is not content: after an insert or delete every following network gets a new one
                        var text = t.Style == TextStyle.Header ? NetworkNumber.Replace(t.Text, "Network #") : t.Text;
                        sb.Append("T").Append(F(t.X)).Append(',').Append(F(t.Y)).Append(',').Append((int)t.Style).Append(':').Append(text).Append('\n');
                        break;
                    case LinePrim l: sb.Append("L").Append(F(l.X1)).Append(',').Append(F(l.Y1)).Append(',').Append(F(l.X2)).Append(',').Append(F(l.Y2)).Append(l.Thick ? "!" : "").Append('\n'); break;
                    case RectPrim r: sb.Append("R").Append(F(r.X)).Append(',').Append(F(r.Y)).Append(',').Append(F(r.W)).Append(',').Append(F(r.H)).Append('\n'); break;
                    case ArcPrim a: sb.Append("A").Append(F(a.X)).Append(',').Append(F(a.Y)).Append(',').Append(F(a.Start)).Append('\n'); break;
                    case CirclePrim c: sb.Append("C").Append(F(c.CX)).Append(',').Append(F(c.CY)).Append('\n'); break;
                }
            }
            return sb.ToString();
        }

        static void MatchByKey(BlockDiff diff, List<Part> oldParts, List<Part> newParts)
        {
            var oldByKey = oldParts.GroupBy(p => p.Key ?? "").ToDictionary(g => g.Key, g => new Queue<Part>(g));
            var used = new HashSet<Part>();
            foreach (var n in newParts)
            {
                Part o = null;
                if (oldByKey.TryGetValue(n.Key ?? "", out var q) && q.Count > 0) o = q.Dequeue();
                if (o == null) { diff.Parts.Add(new PartChange { Kind = DiffKind.Added, NewKey = n.Key, New = n.Diagram, Title = n.Title }); continue; }
                used.Add(o);
                diff.Parts.Add(new PartChange
                {
                    Kind = o.Signature == n.Signature ? DiffKind.Same : DiffKind.Changed,
                    OldKey = o.Key, NewKey = n.Key, Old = o.Diagram, New = n.Diagram, Title = n.Title,
                });
            }
            // removed elements go where they were in the old order
            foreach (var o in oldParts.Where(p => !used.Contains(p)))
            {
                var at = diff.Parts.FindIndex(p => p.OldKey != null && oldParts.FindIndex(x => x.Key == p.OldKey) > oldParts.IndexOf(o));
                var change = new PartChange { Kind = DiffKind.Removed, OldKey = o.Key, Old = o.Diagram, Title = o.Title };
                if (at < 0) diff.Parts.Add(change); else diff.Parts.Insert(at, change);
            }
        }

        static void MatchBySequence(BlockDiff diff, List<Part> oldParts, List<Part> newParts)
        {
            int n = oldParts.Count, m = newParts.Count;
            var pairs = Matches(n, m, (i, j) => oldParts[i].Signature == newParts[j].Signature);
            pairs.Add((n, m)); // sentinel

            int oi = 0, ni = 0;
            foreach (var (po, pn) in pairs)
            {
                // the gap before this pair: networks at the same place count as changed, the rest as removed / added
                var oldGap = Enumerable.Range(oi, po - oi).ToList();
                var newGap = Enumerable.Range(ni, pn - ni).ToList();
                // networks with the same title are the same network, changed; the rest pair up by position
                var partner = new Dictionary<int, int>();
                var usedOld = new HashSet<int>();
                foreach (var k in newGap)
                {
                    var name = newParts[k].Name;
                    if (string.IsNullOrEmpty(name)) continue;
                    var match = oldGap.Where(o => !usedOld.Contains(o) && oldParts[o].Name == name).Select(o => (int?)o).FirstOrDefault();
                    if (match.HasValue) { partner[k] = match.Value; usedOld.Add(match.Value); }
                }
                var restOld = new Queue<int>(oldGap.Where(o => !usedOld.Contains(o)));
                var restNew = newGap.Where(k => !partner.ContainsKey(k)).ToList();
                foreach (var k in restNew.Take(Math.Min(restOld.Count, restNew.Count)).ToList())
                {
                    // pair by position only networks that both have no title or the same kind; otherwise they are removed + added
                    var o = restOld.Peek();
                    if (!string.IsNullOrEmpty(oldParts[o].Name) && !string.IsNullOrEmpty(newParts[k].Name) && oldParts[o].Name != newParts[k].Name) continue;
                    partner[k] = restOld.Dequeue();
                }
                foreach (var o in restOld) diff.Parts.Add(Change(DiffKind.Removed, oldParts[o], null));
                foreach (var k in newGap)
                    diff.Parts.Add(partner.TryGetValue(k, out var o) ? Change(DiffKind.Changed, oldParts[o], newParts[k]) : Change(DiffKind.Added, null, newParts[k]));
                if (po < n && pn < m) diff.Parts.Add(Change(DiffKind.Same, oldParts[po], newParts[pn]));
                oi = po + 1;
                ni = pn + 1;
            }
        }

        /// <summary>
        /// Index pairs of equal elements (longest common subsequence). The equal start and end are matched first, so a change
        /// in a big block only compares the part in between (fast, little memory even for thousands of lines).
        /// </summary>
        static List<(int o, int n)> Matches(int n, int m, Func<int, int, bool> equal)
        {
            var pairs = new List<(int o, int n)>();
            var pre = 0;
            while (pre < n && pre < m && equal(pre, pre)) { pairs.Add((pre, pre)); pre++; }
            var suf = 0;
            while (suf < n - pre && suf < m - pre && equal(n - 1 - suf, m - 1 - suf)) suf++;
            int a = n - pre - suf, b = m - pre - suf;
            if (a > 0 && b > 0)
            {
                if ((long)a * b > 25_000_000)
                {
                    // too big for the table: follow the few differences instead; with too many of them, pair what is equal at the same place
                    // (never call equal lines changed: 50 new start values in a DB of 10,650 lines read "10648 lines changed", 2026-12-24)
                    var few = FewDifferences(a, b, (i, j) => equal(pre + i, pre + j), 3000);
                    if (few != null) pairs.AddRange(few.Select(p => (pre + p.o, pre + p.n)));
                    else for (var i = 0; i < Math.Min(a, b); i++) if (equal(pre + i, pre + i)) pairs.Add((pre + i, pre + i));
                }
                else
                {
                    var lcs = new int[a + 1, b + 1];
                    for (var i = a - 1; i >= 0; i--)
                        for (var j = b - 1; j >= 0; j--)
                            lcs[i, j] = equal(pre + i, pre + j) ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
                    for (int i = 0, j = 0; i < a && j < b;)
                    {
                        if (equal(pre + i, pre + j)) { pairs.Add((pre + i, pre + j)); i++; j++; }
                        else if (lcs[i + 1, j] >= lcs[i, j + 1]) i++;
                        else j++;
                    }
                }
            }
            for (var k = 0; k < suf; k++) pairs.Add((n - suf + k, m - suf + k));
            return pairs;
        }

        /// <summary>The equal pairs of two long lists that differ in at most <paramref name="most"/> places (Myers' shortest edit), or null.</summary>
        internal static List<(int o, int n)> FewDifferences(int n, int m, Func<int, int, bool> equal, int most)
        {
            // reach[k + most + 1]: how far down the old list the diagonal k (old - new) got with d differences; before[d]: as it was before step d
            var reach = new int[2 * most + 3];
            var before = new List<int[]>();
            for (var d = 0; d <= most; d++)
            {
                var kept = new int[2 * d + 3];                                                      // the diagonals -d-1 .. d+1
                Array.Copy(reach, most - d, kept, 0, kept.Length);
                before.Add(kept);
                for (var k = -d; k <= d; k += 2)
                {
                    var down = k == -d || k != d && kept[k - 1 + d + 1] < kept[k + 1 + d + 1];
                    var x = down ? kept[k + 1 + d + 1] : kept[k - 1 + d + 1] + 1;
                    var y = x - k;
                    while (x >= 0 && y >= 0 && x < n && y < m && equal(x, y)) { x++; y++; }
                    reach[k + most + 1] = x;
                    if (x >= n && y >= m) return Back(before, n, m);
                }
            }
            return null;
        }

        static List<(int o, int n)> Back(List<int[]> before, int x, int y)
        {
            var pairs = new List<(int o, int n)>();
            for (var d = before.Count - 1; d >= 0; d--)
            {
                var kept = before[d];
                var k = x - y;
                var down = k == -d || k != d && kept[k - 1 + d + 1] < kept[k + 1 + d + 1];
                var fromX = d == 0 ? 0 : down ? kept[k + 1 + d + 1] : kept[k - 1 + d + 1];
                var fromY = d == 0 ? 0 : fromX - (down ? k + 1 : k - 1);
                var startX = d == 0 ? 0 : down ? fromX : fromX + 1;
                while (x > startX) { x--; y--; pairs.Add((x, y)); }
                x = fromX;
                y = fromY;
            }
            pairs.Reverse();
            return pairs;
        }

        static PartChange Change(DiffKind kind, Part o, Part n) => new PartChange
        {
            Kind = kind, OldKey = o?.Key, NewKey = n?.Key, Old = o?.Diagram, New = n?.Diagram, Title = (n ?? o).Title,
        };

        // ------------------------------------------------------------- interface

        static void CompareInterface(BlockDiff diff, BlockDocument before, BlockDocument after)
        {
            var oldMembers = Members(before);
            var newMembers = Members(after);
            foreach (var kv in newMembers)
            {
                if (!oldMembers.TryGetValue(kv.Key, out var o))
                    diff.Interface.Add(new InterfaceChange { Kind = DiffKind.Added, Section = kv.Value.section, Path = kv.Value.path, After = kv.Value.text });
                else if (o.text != kv.Value.text)
                    diff.Interface.Add(new InterfaceChange { Kind = DiffKind.Changed, Section = kv.Value.section, Path = kv.Value.path, Before = o.text, After = kv.Value.text });
            }
            foreach (var kv in oldMembers.Where(kv => !newMembers.ContainsKey(kv.Key)))
                diff.Interface.Add(new InterfaceChange { Kind = DiffKind.Removed, Section = kv.Value.section, Path = kv.Value.path, Before = kv.Value.text });
        }

        static Dictionary<string, (string section, string path, string text)> Members(BlockDocument block)
        {
            var result = new Dictionary<string, (string, string, string)>();
            if (block == null) return result;
            var stack = new List<string>();
            foreach (var m in block.Interface)
            {
                if (m.IsSection) { stack.Clear(); continue; }
                var depth = Math.Max(1, m.Depth);
                while (stack.Count >= depth) stack.RemoveAt(stack.Count - 1);
                stack.Add(m.Name);
                var path = string.Join(".", stack);
                var key = (m.Section ?? "") + "|" + path;
                var text = (m.Datatype ?? "") + (string.IsNullOrEmpty(m.StartValue) ? "" : " := " + m.StartValue) + (string.IsNullOrEmpty(m.Comment) ? "" : "  // " + m.Comment);
                if (!result.ContainsKey(key)) result[key] = (m.Section, path, text);
            }
            return result;
        }

        static string Norm(string s) => (s ?? "").Replace("\r", "").Trim();

        // ------------------------------------------------------------- code (SCL / STL)

        /// <summary>An SCL network with its layout evened out, to compare with: V20 drops the indentation and breaks a long call, V21 keeps both.</summary>
        static Network SameLayout(Network n, BlockDocument block) =>
            n.Graph == null && n.Text != null && (n.Language ?? block.Language) == "SCL"
                ? new Network { Index = n.Index, Title = n.Title, Comment = n.Comment, Language = n.Language, Text = Squeeze(n.Text) }
                : null;

        /// <summary>
        /// SCL without its layout: blanks and line breaks go, except in 'strings' and "names", between two words (one blank) and
        /// after a // comment (one line break). Two sources with the same result are the same code.
        /// </summary>
        internal static string Squeeze(string code)
        {
            var sb = new StringBuilder();
            char quote = '\0';
            var gap = false;
            var lineComment = false;
            bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
            foreach (var c in (code ?? "").Replace("\r", ""))
            {
                if (quote != '\0') { sb.Append(c); if (c == quote || c == '\n') quote = '\0'; continue; }
                if (char.IsWhiteSpace(c))
                {
                    if (c == '\n' && lineComment) { sb.Append('\n'); lineComment = false; gap = false; }
                    else gap = true;
                    continue;
                }
                if (gap && sb.Length > 0 && Word(sb[sb.Length - 1]) && Word(c)) sb.Append(' ');
                gap = false;
                if (!lineComment && (c == '\'' || c == '"')) quote = c;
                if (!lineComment && c == '/' && sb.Length > 0 && sb[sb.Length - 1] == '/') lineComment = true;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        /// <summary>The code of a textual block (SCL/STL): all code networks, with a separator line per network.</summary>
        public static string CodeOf(BlockDocument block)
        {
            if (block == null) return "";
            var sb = new StringBuilder();
            foreach (var n in block.Networks)
            {
                if (block.Networks.Count > 1) sb.Append("// ---- Network " + n.Index + (string.IsNullOrWhiteSpace(n.Title) ? "" : ": " + n.Title)).Append('\n');
                sb.Append((n.Text ?? "").Replace("\r", "")).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>True when the block is code only (SCL/STL networks), so a line compare is clearer than diagrams.</summary>
        public static bool IsCode(BlockDocument block) =>
            block != null && block.Graph == null && block.Networks.Count > 0 && block.Networks.All(n => n.Graph == null && n.Text != null);

        /// <summary>Line by line compare (longest common subsequence); lines at the same place count as changed.</summary>
        public static List<(DiffKind kind, string before, string after)> Lines(string before, string after)
        {
            var a = (before ?? "").Replace("\r", "").Split('\n').ToList();
            var b = (after ?? "").Replace("\r", "").Split('\n').ToList();
            if (a.Count > 0 && a[a.Count - 1] == "") a.RemoveAt(a.Count - 1);
            if (b.Count > 0 && b[b.Count - 1] == "") b.RemoveAt(b.Count - 1);
            int n = a.Count, m = b.Count;
            var pairs = Matches(n, m, (i, j) => a[i] == b[j]);
            pairs.Add((n, m));
            var result = new List<(DiffKind, string, string)>();
            var oldGap = new List<string>();
            var newGap = new List<string>();
            void Flush()
            {
                var common = Math.Min(oldGap.Count, newGap.Count);
                for (var k = 0; k < common; k++) result.Add((DiffKind.Changed, oldGap[k], newGap[k]));
                foreach (var l in oldGap.Skip(common)) result.Add((DiffKind.Removed, l, null));
                foreach (var l in newGap.Skip(common)) result.Add((DiffKind.Added, null, l));
                oldGap.Clear();
                newGap.Clear();
            }
            int x = 0, y = 0;
            foreach (var (po, pn) in pairs)
            {
                while (x < po) oldGap.Add(a[x++]);
                while (y < pn) newGap.Add(b[y++]);
                Flush();
                if (po < n && pn < m) { result.Add((DiffKind.Same, a[po], b[pn])); x = po + 1; y = pn + 1; }
            }
            return result;
        }
    }
}
