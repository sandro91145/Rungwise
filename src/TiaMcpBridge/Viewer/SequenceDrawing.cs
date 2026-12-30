using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace TiaMcpBridge.Viewer
{
    /// <summary>What the drawing writes beside a step and a transition. Fault: marked with "!" and not only by a colour, it is printed in black and white too.</summary>
    internal sealed class SequenceWords
    {
        /// <summary>By "S7": its actions, one line each; the last one may say how many are not shown.</summary>
        public readonly Dictionary<string, List<string>> Does = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        /// <summary>By "T7": the condition; a fault is one text.</summary>
        public readonly Dictionary<string, (ConditionPart part, bool fault)> When = new Dictionary<string, (ConditionPart, bool)>(StringComparer.Ordinal);
    }

    /// <summary>A signal of a condition, or a box with what it needs (item 67). Not: turned round.</summary>
    internal sealed class ConditionPart
    {
        /// <summary>"&amp;", "≥1", "X"; null for one signal (or what is said in words).</summary>
        public string Box;
        public string Text;
        public bool Not;
        public List<ConditionPart> Parts = new List<ConditionPart>();
        /// <summary>Signals of this box that are not shown.</summary>
        public int More;
        public static ConditionPart One(string text) => new ConditionPart { Text = text };
    }

    /// <summary>
    /// A GRAPH sequence as pages to print (backlog item 64): steps, transitions, branches and jumps as in the editor, as SVG. A page is A4 upright. What does not fit side by side on
    /// a page (more than three paths, or longer than the page) is not made smaller and not cut off: each path goes on as a part of its own, and both ends name the step and the page.
    /// The structure comes from the connections of the block and not from the order of its branches: paths of one branch can end at different places.
    /// </summary>
    internal sealed class SequenceDrawing
    {
        public const float PageW = 700, PageH = 1022;
        const float Top = 34, Bottom = PageH - 24, Joint = 8, Foot = 30;

        // ------------------------------------------------------------ the structure

        enum Kind { Step, Transition, Branch, Goto, End, Fault }

        sealed class Node
        {
            public Kind Kind;
            public string Key;                                      // S7, T7
            public bool Parallel, Rows;                             // Rows: the paths one below the other, each going on elsewhere
            public List<List<Node>> Paths;
            public List<string> To;                                 // where a Goto leads: a step, or the transitions (steps) behind a branch
            public string Text;
        }

        sealed class Part { public List<Node> Nodes; public List<string> Start; }

        readonly GraphSequence q;
        readonly SequenceWords words;
        readonly Dictionary<string, GraphStep> steps;
        readonly Dictionary<string, List<GraphConnection>> outs, ins;
        readonly Dictionary<string, string> types;
        readonly HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        readonly Queue<string> later = new Queue<string>();          // ends of branches whose paths do not all come from one branch
        readonly string prefix;
        readonly int firstPage;
        readonly Dictionary<string, int> pageOf = new Dictionary<string, int>(StringComparer.Ordinal);

        SequenceDrawing(GraphSequence sequence, SequenceWords words, string prefix, int firstPage)
        {
            q = sequence;
            this.words = words;
            this.prefix = prefix;
            this.firstPage = firstPage;
            steps = q.Steps.GroupBy(s => "S" + s.Number).ToDictionary(g => g.Key, g => g.First());
            outs = q.Connections.GroupBy(c => c.From.Key).ToDictionary(g => g.Key, g => g.OrderBy(c => c.From.Port).ToList());
            ins = q.Connections.GroupBy(c => c.To.Key).ToDictionary(g => g.Key, g => g.OrderBy(c => c.To.Port).ToList());
            types = q.Branches.GroupBy(b => "B" + b.Number).ToDictionary(g => g.Key, g => g.First().Type ?? "AltBegin");
        }

        List<GraphConnection> Out(string key) => outs.TryGetValue(key, out var l) ? l : new List<GraphConnection>();
        List<GraphConnection> In(string key) => ins.TryGetValue(key, out var l) ? l : new List<GraphConnection>();
        bool IsEnd(string key) => key[0] == 'B' && types.TryGetValue(key, out var t) && t.EndsWith("End", StringComparison.Ordinal);
        bool IsParallel(string key) => types.TryGetValue(key, out var t) && t.StartsWith("Sim", StringComparison.Ordinal);

        /// <summary>The steps and transitions a connection to this place arrives at: through branches, forward.</summary>
        List<string> Behind(string key)
        {
            var found = new List<string>();
            var been = new HashSet<string>(StringComparer.Ordinal);
            void Go(string k)
            {
                if (k[0] != 'B') { if (!found.Contains(k)) found.Add(k); return; }
                if (been.Add(k)) foreach (var c in Out(k)) Go(c.To.Key);
            }
            Go(key);
            return found;
        }

        List<string> Before(string key)
        {
            var found = new List<string>();
            var been = new HashSet<string>(StringComparer.Ordinal);
            void Go(string k) { foreach (var c in In(k)) if (c.From.Key[0] != 'B') { if (!found.Contains(c.From.Key)) found.Add(c.From.Key); } else if (been.Add(c.From.Key)) Go(c.From.Key); }
            Go(key);
            return found;
        }

        Node GoTo(string key)
        {
            var to = Behind(key);
            return to.Count == 0 ? new Node { Kind = Kind.Fault, Text = "nothing follows here" } : to.All(t => t == "END") ? new Node { Kind = Kind.End } : new Node { Kind = Kind.Goto, To = to };
        }

        sealed class Path { public List<Node> Nodes; public string Exit; public int Count; }

        /// <summary>From one place down to where this path ends. Exit: the end of a branch it runs into, with the number of its inputs that come from here.</summary>
        Path Walk(string key, bool jump)
        {
            var nodes = new List<Node>();
            Path Done(string exit = null, int count = 0) => new Path { Nodes = nodes, Exit = exit, Count = count };
            while (true)
            {
                if (key == "END") { nodes.Add(new Node { Kind = Kind.End }); return Done(); }
                if (IsEnd(key) && !jump) return Done(key, 1);
                if (jump || !seen.Add(key)) { nodes.Add(GoTo(key)); return Done(); }
                var next = Out(key);
                var branch = key[0] == 'B';
                if (!branch) nodes.Add(new Node { Kind = key[0] == 'S' ? Kind.Step : Kind.Transition, Key = key });
                if (next.Count == 0)
                {
                    nodes.Add(new Node { Kind = Kind.Fault, Text = key[0] == 'S' ? "no transition follows: once active it stays active" : "no step follows" });
                    return Done();
                }
                if (!branch && next.Count == 1) { key = next[0].To.Key; jump = next[0].Jump; continue; }
                var paths = next.Select(c => Walk(c.To.Key, c.Jump)).ToList();
                var (exit, count) = Join(paths, branch ? IsParallel(key) : key[0] == 'T', nodes);
                if (exit == null) return Done();
                if (count < In(exit).Count) return Done(exit, count);
                seen.Add(exit);
                if (Out(exit).Count == 0) { nodes.Add(GoTo(exit)); return Done(); }
                key = Out(exit)[0].To.Key;
                jump = Out(exit)[0].Jump;
            }
        }

        /// <summary>Puts the paths side by side. Neighbours that meet earlier than the others become one path; paths that meet with one from elsewhere name the place.</summary>
        (string exit, int count) Join(List<Path> paths, bool parallel, List<Node> nodes)
        {
            while (true)
            {
                var exits = paths.Where(p => p.Exit != null).Select(p => p.Exit).Distinct().ToList();
                if (exits.Count <= 1)
                {
                    nodes.Add(new Node { Kind = Kind.Branch, Parallel = parallel, Paths = paths.Select(p => p.Nodes).ToList() });
                    return (exits.FirstOrDefault(), paths.Where(p => p.Exit != null).Sum(p => p.Count));
                }
                var merged = false;
                foreach (var exit in exits)
                {
                    int first = paths.FindIndex(p => p.Exit == exit), last = paths.FindLastIndex(p => p.Exit == exit);
                    var group = paths.GetRange(first, last - first + 1);
                    if (group.Any(p => p.Exit != null && p.Exit != exit) || group.Where(p => p.Exit != null).Sum(p => p.Count) != In(exit).Count || Out(exit).Count == 0) continue;
                    var inner = new List<Node>();
                    if (group.Count == 1) inner.AddRange(group[0].Nodes); else inner.Add(new Node { Kind = Kind.Branch, Parallel = parallel, Paths = group.Select(p => p.Nodes).ToList() });
                    seen.Add(exit);
                    var on = Walk(Out(exit)[0].To.Key, Out(exit)[0].Jump);
                    inner.AddRange(on.Nodes);
                    paths.RemoveRange(first, group.Count);
                    paths.Insert(first, new Path { Nodes = inner, Exit = on.Exit, Count = on.Count });
                    merged = true;
                    break;
                }
                if (merged) continue;
                foreach (var p in paths.Where(p => p.Exit != null)) { Leave(p); }
            }
        }

        void Leave(Path p)
        {
            later.Enqueue(p.Exit);
            p.Nodes.Add(GoTo(p.Exit));
            p.Exit = null;
        }

        List<Part> Structure()
        {
            var parts = new List<Part>();
            void Add(string key)
            {
                var start = Behind(key);
                var p = Walk(key, false);
                if (p.Exit != null) Leave(p);
                if (p.Nodes.Count > 0) parts.Add(new Part { Nodes = p.Nodes, Start = start });
            }
            void Ends()
            {
                while (later.Count > 0)
                    if (later.Dequeue() is string end && seen.Add(end))
                        foreach (var c in Out(end)) if (!c.Jump && c.To.Key != "END" && !IsEnd(c.To.Key) && !seen.Contains(c.To.Key)) Add(c.To.Key);
            }
            foreach (var s in q.Steps.Where(s => s.Init).OrderBy(s => s.Number)) if (!seen.Contains("S" + s.Number)) { Add("S" + s.Number); Ends(); }
            while (true)
            {
                var left = steps.Keys.OrderBy(k => steps[k].Number).Concat(q.Transitions.Select(t => "T" + t.Number)).Where(k => !seen.Contains(k)).ToList();
                if (left.Count == 0) return parts;
                // first one that is not in the middle of a path that is still to come
                Add(left.FirstOrDefault(k => Before(k).All(seen.Contains)) ?? left.FirstOrDefault(k => In(k).All(c => c.Jump)) ?? left[0]);
                Ends();
            }
        }

        // ------------------------------------------------------------ sizes

        /// <summary>How a path is drawn: by the number of paths beside each other.</summary>
        sealed class Style
        {
            public float W, Axis, StepW, Font, Line;
            public static Style For(int lanes, float width) => lanes <= 2 ? new Style { W = width / lanes, Axis = 85, StepW = 160, Font = 13, Line = 16 } : new Style { W = width / lanes, Axis = 64, StepW = 116, Font = 11, Line = 13.5f };
            public float Actions => Axis + StepW / 2 + 12;
            public float Text => Axis + 22;
        }

        static int Lanes(Node n) => n.Kind != Kind.Branch || n.Rows ? 1 : n.Paths.Sum(Lanes);
        static int Lanes(List<Node> path) => Math.Max(1, path.Select(Lanes).DefaultIfEmpty(1).Max());
        static bool Open(List<Node> path) => path.Count == 0 || (path[path.Count - 1] is Node last && (last.Kind == Kind.Step || last.Kind == Kind.Transition || last.Kind == Kind.Branch && !last.Rows && last.Paths.Any(Open)));

        string NameOf(string key) => steps.TryGetValue(key, out var s) && !string.IsNullOrWhiteSpace(s.Name) && s.Name.Trim() != key ? s.Name.Trim() : "";
        static string Words(string key) => key == "END" ? "end" : key[0] == 'S' ? "step " + key.Substring(1) : key;

        string GotoText(Node n, bool measure)
        {
            // measured with the longest page number, so that the place is there whatever page it is
            string One(string key, string name = "") => Words(key) + (name.Length == 0 ? "" : " " + name) + (!pageOf.TryGetValue(key, out var p) || measure ? ", page 888" : p == page ? "" : ", page " + p);
            var text = n.To.Count == 1 ? "to " + One(n.To[0], NameOf(n.To[0])) : "to " + string.Join(n.To[0][0] == 'S' ? " and " : " or ", n.To.Select(t => One(t)));
            return text + (n.To[0][0] == 'T' && Before(n.To[0]).Count(k => k[0] == 'S') > 1 && !Before(n.To[0]).Any(k => k[0] == 'T') && Meets(n.To[0]) ? ", where the parallel paths end" : "");
        }

        /// <summary>True for a transition behind parallel paths: all steps before it must be active.</summary>
        bool Meets(string transition) => In(transition).Any(c => c.From.Key[0] == 'B' && types.TryGetValue(c.From.Key, out var t) && t == "SimEnd");

        List<string> StepName(string key, Style st, out bool beside)
        {
            var name = NameOf(key);
            float number = Width(key.Substring(1), 17, true) + 8, room = st.StepW - 16;
            beside = Width(name, st.Font, true) <= room - number;
            return name.Length == 0 ? new List<string>() : Wrap(name, st.Font, true, beside ? room - number : room);
        }

        List<List<string>> Doing(string key, Style st) => words.Does.TryGetValue(key, out var l) ? l.Select(a => Wrap(a, st.Font, false, st.W - st.Actions - 20)).ToList() : new List<List<string>>();

        float StepH(string key, Style st) => StepName(key, st, out var beside) is var name && (beside || name.Count == 0) ? 38 : 30 + name.Count * st.Line;

        /// <summary>A condition as FBD boxes, the other way round than in the editor: the box stands at the transition and its signals to the right of it, so the names stand below each other.</summary>
        sealed class Fbd
        {
            public readonly List<(string kind, float x, float y, float x2, float y2, string text)> Pieces = new List<(string, float, float, float, float, string)>();
            public float Height, Left;
            public bool Boxed;
        }

        Fbd When(string key, Style st, out bool fault)
        {
            var (part, bad) = words.When.TryGetValue(key, out var w) ? w : (ConditionPart.One(""), false);
            fault = bad;
            var d = new Fbd();
            float boxW = st.Font < 13 ? 20 : 30, wire = st.Font < 13 ? 11 : 14, right = st.W - 8, y = 0;
            void Signal(string text, float x)
            {
                foreach (var t in Wrap(text, st.Font, true, Math.Max(40, right - x))) { y += st.Line; d.Pieces.Add(("text", x, y - 3, 0, 0, t)); }
            }
            void Wire(float x, float at, float to, bool not)
            {
                if (not) d.Pieces.Add(("not", x + 3.5f, at, 0, 0, null));
                d.Pieces.Add(("wire", x + (not ? 7 : 0), at, to, at, null));
            }
            void Box(ConditionPart p, float x)
            {
                float top = y, inside = x + boxW;
                foreach (var c in p.Parts)
                {
                    var from = y;
                    if (c.Box != null)
                    {
                        Box(c, inside + wire);
                        Wire(inside, (from + y) / 2, inside + wire, c.Not);
                        continue;
                    }
                    Wire(inside, y + st.Line - 7, inside + wire, c.Not);
                    Signal(c.Text, inside + wire + 5);
                    y += 3;
                }
                if (p.More > 0)
                {
                    y += st.Line;
                    foreach (var t in Wrap("+ " + p.More + (p.More == 1 ? " more signal" : " more signals"), st.Font, false, Math.Max(40, right - inside - wire - 5))) { d.Pieces.Add(("more", inside + wire + 5, y - 3, 0, 0, t)); y += st.Line; }
                    y += 3 - st.Line;
                }
                d.Pieces.Add(("box", x, top + 1, x + boxW, y - 1, p.Box));
            }
            if (part.Box != null)
            {
                d.Boxed = true;
                d.Left = st.Text + 4;
                Box(part, d.Left);
                if (part.Not) d.Pieces.Add(("not", d.Left - 3.5f, y / 2, 0, 0, null));
                d.Pieces.Add(("wire", st.Axis + 14, y / 2, d.Left - (part.Not ? 7 : 0), y / 2, null));
            }
            else
            {
                if (part.Not) { Wire(st.Axis + 14, st.Line / 2, st.Axis + 25, true); d.Boxed = true; }
                Signal(part.Text, part.Not ? st.Text + 8 : st.Text + (fault ? 20 : 0));
            }
            d.Height = y;
            return d;
        }

        float Height(Node n, Style st)
        {
            switch (n.Kind)
            {
                case Kind.Step: { var does = Doing(n.Key, st); return Math.Max(StepH(n.Key, st), ActionsH(does, st)); }
                case Kind.Transition: return Math.Max(34, When(n.Key, st, out _).Height + 12);
                case Kind.Goto: return Math.Max(24, 8 + Wrap(GotoText(n, true), st.Font, false, st.W - st.Text - 8).Count * st.Line);
                case Kind.End: return 24;
                case Kind.Fault: return Math.Max(24, 8 + Wrap(n.Text, st.Font, true, st.W - st.Text - 28).Count * st.Line);
                default:
                    if (n.Rows) return 22 + n.Paths.Sum(p => RowH(p)) + 4;
                    return BranchTop(n) + n.Paths.Max(p => Height(p, st)) + (n.Paths.Any(Open) ? 16 : 0);
            }
        }

        static float ActionsH(List<List<string>> does, Style st) => does.Count == 0 ? 0 : does.Sum(a => a.Count) * st.Line + 5 * does.Count + 3;
        static float BranchTop(Node n) => n.Parallel ? 32 : 18;
        static readonly Style RowStyle = new Style { W = PageW - 60, Axis = 76, StepW = 100, Font = 13, Line = 16 };
        float RowH(List<Node> path) => 10 + Height(path, RowStyle) + 10;
        float Height(List<Node> path, Style st) => path.Sum(n => Height(n, st)) + Joint * Math.Max(0, path.Count - 1);

        // ------------------------------------------------------------ pages

        readonly List<StringBuilder> pages = new List<StringBuilder>();
        readonly List<float> heights = new List<float>();
        /// <summary>What names a page is written when all pages are known.</summary>
        readonly List<Action> last = new List<Action>();
        StringBuilder svg;
        /// <summary>Whether a box or a circle was drawn, and an X: then the first page explains them.</summary>
        bool signs, odd;
        int page;
        float y;

        void NewPage()
        {
            pages.Add(svg = new StringBuilder());
            heights.Add(PageH);
            page = firstPage + pages.Count - 1;
            y = Top;
        }

        /// <summary>What stays together on a page: a step with what follows it, up to the next step.</summary>
        static List<List<Node>> Units(List<Node> nodes)
        {
            var units = new List<List<Node>>();
            foreach (var n in nodes)
            {
                if (units.Count == 0 || n.Kind == Kind.Step || n.Kind == Kind.Branch && n.Parallel) units.Add(new List<Node>());
                units[units.Count - 1].Add(n);
            }
            return units;
        }

        static Style StyleOf(List<Node> unit) => Style.For(Lanes(unit), PageW);

        /// <summary>Paths that have no room side by side: each becomes a part of its own, and so does what follows them.</summary>
        List<Part> Apart(Node branch, List<Node> after)
        {
            var parts = new List<Part>();
            List<string> StartOf(List<Node> nodes) => nodes[0].Kind == Kind.Goto ? nodes[0].To : nodes[0].Kind == Kind.Branch ? nodes[0].Paths.SelectMany(StartOf).ToList() : new List<string> { nodes[0].Key ?? "END" };
            Node To(List<Node> nodes) => nodes[0].Kind == Kind.Goto || nodes[0].Kind == Kind.End || nodes[0].Kind == Kind.Fault ? new Node { Kind = nodes[0].Kind, To = nodes[0].To, Text = nodes[0].Text } : new Node { Kind = Kind.Goto, To = StartOf(nodes) };
            var rows = new List<List<Node>>();
            foreach (var path in branch.Paths)
            {
                var row = path.TakeWhile(n => n.Kind == Kind.Transition).Take(1).ToList();
                var rest = path.Skip(row.Count).ToList();
                if (rest.Count > 0 && Open(path)) rest.Add(To(after));
                if (rest.Count == 0) row.Add(To(after));
                else
                {
                    row.Add(To(rest));
                    if (rest.Count > 1 || rest[0].Kind == Kind.Step || rest[0].Kind == Kind.Branch) parts.Add(new Part { Nodes = rest, Start = StartOf(rest) });
                }
                rows.Add(row);
            }
            if (branch.Paths.Any(Open) && after.Count > 0 && (after[0].Kind == Kind.Step || after[0].Kind == Kind.Transition || after[0].Kind == Kind.Branch)) parts.Add(new Part { Nodes = after, Start = StartOf(after) });
            branch.Rows = true;
            branch.Paths = rows;
            return parts;
        }

        /// <summary>The pages of one sequence, each the inside of an SVG of PageW by the height given with it.</summary>
        public static List<(string svg, float height)> Draw(GraphSequence sequence, SequenceWords words, string title, string subtitle, string foot, string prefix, int firstPage)
        {
            var d = new SequenceDrawing(sequence, words, prefix, firstPage);
            d.NewPage();
            d.y = 20;
            foreach (var line in Wrap(title, 20, true, PageW - 6)) { d.Text(2, d.y, line, 20, true); d.y += 25; }
            foreach (var line in Wrap(subtitle, 12, false, PageW - 6)) { d.Text(2, d.y - 4, line, 12, false, "m"); d.y += 15; }
            d.y += 14;
            var left = Wrap(foot, 11, false, PageW - 6);
            var open = new LinkedList<Part>(d.Structure());
            var first = true;
            while (open.Count > 0)
            {
                var part = open.First.Value;
                open.RemoveFirst();
                foreach (var p in d.Put(part, first, open.Count == 0 ? 10 + 14 * left.Count : 0).AsEnumerable().Reverse()) open.AddFirst(p);
                first = false;
            }
            if (sequence.Steps.Count == 0) { d.Text(0, d.y, "The sequence has no steps.", 13, false); d.y += 20; }
            if (d.y + 10 + left.Count * 14 > Bottom + 8) d.NewPage();
            d.y += 10;
            d.Line(0, d.y, PageW, d.y, "r");
            foreach (var line in left) { d.y += 14; d.Text(2, d.y, line, 11, false, "m"); }
            foreach (var act in d.last) act();
            for (var i = 0; i < d.pages.Count; i++)
            {
                d.svg = d.pages[i];
                var of = "page " + (firstPage + i);
                d.Text(PageW - 3 - Width(of, 11, false), d.heights[i] - 4, of, 11, false, "m");
                if (i == 0 && d.signs) d.Text(2, d.heights[i] - 4, "&: all of these signals are needed.  ≥1: one of them is enough.  " + (d.odd ? "X: an odd number of them.  " : "") + "Small circle: NOT.", 11, false, "m");
                if (i > 0) d.Text(2, 12, Wrap(title, 11, false, PageW - 20)[0], 11, false, "m");
            }
            return d.pages.Select((p, i) => (p.ToString(), d.heights[i])).ToList();
        }

        /// <summary>Under: what must have room below the last part, so that the last lines do not stand on a page of their own.</summary>
        List<Part> Put(Part part, bool first, float under)
        {
            var more = new List<Part>();
            var nodes = part.Nodes;
            // what does not fit is taken apart first, from the top: then every unit fits a page
            for (var i = 0; i < nodes.Count; i++)
            {
                if (nodes[i].Kind != Kind.Branch || nodes[i].Rows) continue;
                var unit = Units(nodes.Take(i + 1).ToList()).Last();
                if (Lanes(nodes[i]) <= 3 && Height(unit, StyleOf(unit)) <= Bottom - Top - 3 * Foot) continue;
                var after = nodes.Skip(i + 1).ToList();
                more = Apart(nodes[i], after);
                nodes = nodes.Take(i + 1).ToList();
                break;
            }
            var units = Units(nodes);
            var from = StartLines(part, first);
            float axis = 0;
            for (var u = 0; u < units.Count; u++)
            {
                var st = StyleOf(units[u]);
                var h = Height(units[u], st);
                var head = u == 0 ? from.Count * 16 + (from.Count > 0 ? 34 : 0) : Joint;
                var foot = u == units.Count - 1 ? 0 : Foot;
                if (y + head + h + (u == units.Count - 1 && more.Count == 0 && under > 0 ? under + 18 : foot) > Bottom && y > Top + 60)
                {
                    if (u > 0) Break(axis, units[u]); else NewPage();
                    head = u == 0 ? head : Foot;
                    if (u > 0)
                    {
                        var back = page - 1;
                        Text(st.Axis + 12, y + 4, "from page " + back, 12, false, "m");
                        Line(st.Axis, y - 8, st.Axis, y + Foot - 10);
                        Mark("cont", "in" + page, st.Axis, y - 8);
                        y += Foot - 10;
                    }
                    else Start(from, st, part);
                }
                else if (u == 0) Start(from, st, part);
                else { Line(axis, y, axis, y + Joint / 2); if (axis != st.Axis) Line(axis, y + Joint / 2, st.Axis, y + Joint / 2); Line(st.Axis, y + Joint / 2, st.Axis, y + Joint); y += Joint; }
                if (y + h + foot > Bottom) heights[heights.Count - 1] = Math.Max(heights[heights.Count - 1], y + h + foot + 24);      // one step longer than a page: that page is made smaller
                Chain(units[u], 0, y, st);
                y += h;
                axis = st.Axis;
            }
            y += 26;
            return more;
        }

        void Break(float axis, List<Node> next)
        {
            Line(axis, y, axis, y + 18);
            Arrow(axis, y + 18);
            Mark("cont", "out" + (page + 1), axis, y + 18);
            Text(axis + 12, y + 18, "continues on page " + (page + 1), 12, false, "m");
            NewPage();
        }

        /// <summary>Where a part comes from; for one nothing leads to, that it never runs.</summary>
        List<(string key, string text)> StartLines(Part part, bool first)
        {
            var lines = new List<(string, string)>();
            if (part.Start.Count == 0 || steps.TryGetValue(part.Start[0], out var s) && s.Init) return lines;
            var before = part.Start.SelectMany(Before).Distinct().ToList();
            if (before.Count == 0) { lines.Add(("!", part.Start[0][0] == 'S' ? "no transition leads to it: it never becomes active" : "no step before it")); return lines; }
            foreach (var k in before.Take(before.Count > 5 ? 4 : 5)) lines.Add((k, null));
            if (before.Count > 5) lines.Add((null, "and from " + string.Join(", ", before.Skip(4).Select(Words))));
            return lines;
        }

        void Start(List<(string key, string text)> from, Style st, Part part)
        {
            if (from.Count == 0) return;
            if (y > Top + 10) { Line(0, y, PageW, y, "r"); y += 8; }
            var top = y;
            y += 14;
            foreach (var (key, text) in from)
            {
                float x = st.Axis + 14, at = y;
                if (key == "!") { Bang(x + 7, y - 4); Text(x + 20, y, text, 13, true); }
                else if (key == null) Text(x, y, Wrap(text, 12, false, PageW - x - 4)[0], 12, false, "m");
                else
                {
                    var here = page;
                    var on = svg;
                    last.Add(() =>
                    {
                        svg = on;
                        var step = key[0] == 'T' ? Before(key).Where(k => k[0] == 'S').ToList() : new List<string>();
                        var with = pageOf.TryGetValue(key, out var p) && p != here ? ", page " + p : "";
                        Text(x, at, Wrap("from " + (step.Count > 0 ? string.Join(" and ", step.Take(4).Select(Words)) + (step.Count > 4 ? " and others" : "") + " by " : "") + Words(key) + with, 12, false, PageW - x - 4)[0], 12, false, "m");
                    });
                }
                y += 16;
            }
            y -= 6;
            if (part.Start.Any(t => t[0] == 'T' && Meets(t))) Text(st.Axis + 200, top + 14, "the parallel paths end here: all of these steps must be active", 12, false, "m");
            if (from[0].key != "!") { Line(st.Axis, top + 4, st.Axis, y + 8); Mark("start", string.Join(" ", part.Start), st.Axis, top + 4); }
            y += 8;
        }

        // ------------------------------------------------------------ drawing

        void Chain(List<Node> path, float x, float at, Style st)
        {
            for (var i = 0; i < path.Count; i++)
            {
                if (i > 0) { Line(x + st.Axis, at, x + st.Axis, at + Joint); at += Joint; }
                One(path[i], x, at, st);
                at += Height(path[i], st);
            }
        }

        void One(Node n, float x, float at, Style st)
        {
            float axis = x + st.Axis, h = Height(n, st);
            switch (n.Kind)
            {
                case Kind.Step:
                {
                    pageOf[n.Key] = page;
                    float left = axis - st.StepW / 2, box = StepH(n.Key, st);
                    svg.Append("<g id=\"" + prefix + n.Key + "\" class=\"step\">");
                    Rect(left, at, st.StepW, box, "s");
                    if (steps[n.Key].Init) Rect(left + 3, at + 3, st.StepW - 6, box - 6, "i");
                    var name = StepName(n.Key, st, out var beside);
                    var number = n.Key.Substring(1);
                    Text(left + 8, at + (beside || name.Count == 0 ? 25 : 20), number, 17, true);
                    if (beside && name.Count > 0) Text(left + 16 + Width(number, 17, true), at + 24, name[0], st.Font, true);
                    else for (var i = 0; i < name.Count; i++) Text(left + 8, at + 22 + (i + 1) * st.Line - 3, name[i], st.Font, true);
                    svg.Append("</g>");
                    var does = Doing(n.Key, st);
                    if (does.Count > 0)
                    {
                        float ax = x + st.Actions, ah = ActionsH(does, st), line = at + 3;
                        Line(left + st.StepW, at + 19, ax, at + 19, "r2");
                        Rect(ax, at, st.W - st.Actions - 4, ah, "a");
                        for (var i = 0; i < does.Count; i++)
                        {
                            if (i > 0) { line += 5; Line(ax, line, x + st.W - 4, line, "r"); }
                            foreach (var t in does[i]) { line += st.Line; Text(ax + 7, line - 3, t, st.Font, false); }
                        }
                    }
                    if (h > box) Line(axis, at + box, axis, at + h);
                    break;
                }
                case Kind.Transition:
                {
                    pageOf[n.Key] = page;
                    var drawn = When(n.Key, st, out var fault);
                    var mid = at + h / 2;
                    Line(axis, at, axis, mid);
                    Line(axis, mid, axis, at + h);
                    svg.Append("<path id=\"" + prefix + n.Key + "\" class=\"t\" d=\"M" + N(axis - 14) + " " + N(mid) + "H" + N(axis + 14) + "\"/>");
                    Text(axis - 17 - Width(n.Key, 10, false), mid + 3.5f, n.Key, 10, false, "m");
                    if (fault) Bang(x + st.Text + 7, mid);
                    var top = mid - drawn.Height / 2;
                    signs |= drawn.Boxed;
                    foreach (var p in drawn.Pieces)
                        switch (p.kind)
                        {
                            case "text": Text(x + p.x, top + p.y, p.text, st.Font, true, "c"); break;
                            case "more": Text(x + p.x, top + p.y, p.text, st.Font, false, "m"); break;
                            case "wire": Line(x + p.x, top + p.y, x + p.x2, top + p.y2, "f"); break;
                            case "not": svg.Append("<circle class=\"n\" cx=\"" + N(x + p.x) + "\" cy=\"" + N(top + p.y) + "\" r=\"3.5\"/>"); break;
                            default:
                                odd |= p.text == "X";
                                Rect(x + p.x, top + p.y, p.x2 - p.x, p.y2 - p.y, "b");
                                Text(x + (p.x + p.x2 - Width(p.text == "≥1" ? "=1" : p.text, 12, true)) / 2, top + p.y + 13, p.text, 12, true, "o");
                                break;
                        }
                    break;
                }
                case Kind.Goto:
                {
                    Line(axis, at, axis, at + 16);
                    Arrow(axis, at + 16);
                    Mark("goto", string.Join(" ", n.To), axis, at + 16);
                    var on = svg;
                    var here = page;
                    last.Add(() =>
                    {
                        svg = on;
                        page = here;
                        var line = at + 4;
                        svg.Append("<a href=\"#" + prefix + n.To[0] + "\">");
                        foreach (var t in Wrap(GotoText(n, false), st.Font, false, st.W - st.Text - 8)) { line += st.Line; Text(x + st.Text, line - 2, t, st.Font, false, "m"); }
                        svg.Append("</a>");
                    });
                    break;
                }
                case Kind.End:
                    Line(axis, at, axis, at + 14);
                    Line(axis - 10, at + 14, axis + 10, at + 14, "e");
                    Mark("goto", "END", axis, at + 14);
                    Text(x + st.Text, at + 18, "end of the sequence", st.Font, false, "m");
                    break;
                case Kind.Fault:
                {
                    Line(axis, at, axis, at + 14);
                    Line(axis - 10, at + 14, axis + 10, at + 14, "e");
                    Bang(x + st.Text + 7, at + 13);
                    var line = at + 4;
                    foreach (var t in Wrap(n.Text, st.Font, true, st.W - st.Text - 28)) { line += st.Line; Text(x + st.Text + 20, line - 2, t, st.Font, true); }
                    break;
                }
                default:
                    if (n.Rows) Rows(n, x, at, st); else SideBySide(n, x, at, st, h);
                    break;
            }
        }

        void SideBySide(Node n, float x, float at, Style st, float h)
        {
            var axis = x + st.Axis;
            var top = at + BranchTop(n) - 8;
            var axes = new List<float>();
            var cx = x;
            foreach (var p in n.Paths) { axes.Add(cx + st.Axis); cx += st.W * Lanes(p); }
            Line(axis, at, axis, top);
            if (n.Parallel) Text(axis + 12, top - 8, "all at the same time", st.Font, false, "m");
            Bar(axes[0], axes[axes.Count - 1], top, n.Parallel);
            var end = at + h - 8;
            for (var i = 0; i < n.Paths.Count; i++)
            {
                var left = axes[i] - st.Axis;
                Line(axes[i], top, axes[i], top + 8);
                Chain(n.Paths[i], left, top + 8, st);
                if (Open(n.Paths[i])) Line(axes[i], top + 8 + Height(n.Paths[i], st), axes[i], end);
            }
            var open = axes.Where((a, i) => Open(n.Paths[i])).ToList();
            if (open.Count == 0) return;
            Bar(Math.Min(axis, open[0]), open[open.Count - 1], end, n.Parallel && open.Count > 1);
            Line(axis, end, axis, at + h);
        }

        void Rows(Node n, float x, float at, Style st)
        {
            var axis = x + st.Axis;
            Line(axis, at, axis, at + 16);
            Text(axis + 12, at + 13, n.Parallel ? "all of these at the same time:" : "one of these ways, the first that is true:", 12, false, "m");
            var line = at + 22;
            var left = x + 60;
            for (var i = 0; i < n.Paths.Count; i++)
            {
                Line(axis, i == 0 ? at + 16 : line - RowH(n.Paths[i - 1]), axis, line);
                Line(axis, line, left + RowStyle.Axis, line);
                if (n.Parallel) { Line(axis + 4, line + 4, left + RowStyle.Axis, line + 4, "w"); if (i < n.Paths.Count - 1) Line(axis + 4, line + 4, axis + 4, line + RowH(n.Paths[i]), "w"); }
                Line(left + RowStyle.Axis, line, left + RowStyle.Axis, line + 10);
                Chain(n.Paths[i], left, line + 10, RowStyle);
                line += RowH(n.Paths[i]);
            }
        }

        void Bar(float x1, float x2, float at, bool parallel)
        {
            if (x2 - x1 < 1) return;
            Line(x1 - (parallel ? 14 : 0), at, x2 + (parallel ? 14 : 0), at);
            if (parallel) Line(x1 - 14, at + 4, x2 + 14, at + 4, "w");
        }

        static string N(float v) => Math.Round(v, 1).ToString(CultureInfo.InvariantCulture);
        void Line(float x1, float y1, float x2, float y2, string css = "l") => svg.Append("<path class=\"" + css + "\" d=\"M" + N(x1) + " " + N(y1) + "L" + N(x2) + " " + N(y2) + "\"/>");
        void Rect(float x, float at, float w, float h, string css) => svg.Append("<rect class=\"" + css + "\" x=\"" + N(x) + "\" y=\"" + N(at) + "\" width=\"" + N(w) + "\" height=\"" + N(h) + "\"/>");
        void Arrow(float x, float at) => svg.Append("<path class=\"w\" d=\"M" + N(x - 6) + " " + N(at - 7) + "L" + N(x) + " " + N(at) + "L" + N(x + 6) + " " + N(at - 7) + "\"/>");
        void Bang(float x, float at) { svg.Append("<circle cx=\"" + N(x) + "\" cy=\"" + N(at) + "\" r=\"7.5\"/>"); svg.Append("<text class=\"x\" x=\"" + N(x) + "\" y=\"" + N(at + 4.5f) + "\">!</text>"); }
        /// <summary>For the check of the drawing: where a line goes on elsewhere, and where.</summary>
        void Mark(string what, string to, float x, float at) => svg.Append("<g data-" + what + "=\"" + to + "\" data-at=\"" + N(x) + " " + N(at) + "\"/>");

        void Text(float x, float at, string text, float size, bool bold, string css = null) =>
            svg.Append("<text x=\"" + N(x) + "\" y=\"" + N(at) + "\" font-size=\"" + N(size) + "\"" + (bold ? " font-weight=\"700\"" : "") + (css == null ? "" : " class=\"" + css + "\"") + ">" + Escape(text) + "</text>");

        /// <summary>For XML too: a control character in a comment would make the page unreadable.</summary>
        static string Escape(string text)
        {
            var b = new StringBuilder();
            foreach (var c in text) if (c == '&') b.Append("&amp;"); else if (c == '<') b.Append("&lt;"); else if (c == '>') b.Append("&gt;"); else if (c >= ' ' && c != '\uFFFE' && c != '\uFFFF') b.Append(c); else b.Append(' ');
            return b.ToString();
        }

        // ------------------------------------------------------------ the width of a text

        /// <summary>The widths of Arial in thousandths of the size, from its own table, for the letters from the blank on (Liberation Sans and Helvetica have the same).</summary>
        static readonly int[] Plain = Table("278,278,355,557,557,890,667,191,334,334,390,584,278,334,278,278,557,557,557,557,557,557,557,557,557,557,278,278,584,584,584,557,1016,667,667,723,723,667,611,778,723,278,500,667,557,834,723,778,667,778,723,667,611,723,667,944,667,667,611,278,278,278,470,557,334,557,557,500,557,557,278,557,557,223,223,500,223,834,557,557,557,557,334,500,278,557,500,723,500,500,500,334,260,334,584", "278,334,557,557,557,557,260,557,334,737,371,557,584,334,737,553,400,549,334,334,334,577,538,334,334,334,366,557,834,834,834,611,667,667,667,667,667,667,1000,723,667,667,667,667,278,278,278,278,723,723,778,778,778,778,778,584,778,723,723,723,723,667,667,611,557,557,557,557,557,557,890,500,557,557,557,557,278,278,278,278,557,557,557,557,557,557,557,549,611,557,557,557,557,500,557,500"), Bold = Table("278,334,475,557,557,890,723,238,334,334,390,584,278,334,278,278,557,557,557,557,557,557,557,557,557,557,334,334,584,584,584,611,976,723,723,723,723,667,611,778,723,278,557,723,611,834,723,778,667,778,723,667,611,723,667,944,667,667,611,334,278,334,584,557,334,557,611,557,611,557,334,611,611,278,278,557,278,890,611,611,611,611,390,557,334,611,557,778,557,557,500,390,280,390,584", "278,334,557,557,557,557,280,557,334,737,371,557,584,334,737,553,400,549,334,334,334,577,557,334,334,334,366,557,834,834,834,611,723,723,723,723,723,723,1000,723,667,667,667,667,278,278,278,278,723,723,778,778,778,778,778,584,778,723,723,723,723,667,667,611,557,557,557,557,557,557,890,557,557,557,557,557,278,278,278,278,611,611,611,611,611,611,611,549,611,611,611,611,611,557,611,557");

        static int[] Table(string first, string second)
        {
            var w = Enumerable.Repeat(1000, 256).ToArray();
            var i = 32;
            foreach (var v in first.Split(',')) w[i++] = int.Parse(v, CultureInfo.InvariantCulture);
            i = 160;
            foreach (var v in second.Split(',')) w[i++] = int.Parse(v, CultureInfo.InvariantCulture);
            return w;
        }

        internal static float Width(string text, float size, bool bold)
        {
            var sum = 0;
            // a letter not in the table counts as the widest: a little too much room, never too little
            foreach (var c in text) sum += c < 256 ? (bold ? Bold : Plain)[c] : c == '“' || c == '”' || c == '„' ? (bold ? 500 : 334) : 1000;
            return sum * size / 1000f;
        }

        /// <summary>In lines of at most this width: at a blank, else behind _ . - / or a bracket, else anywhere. Nothing is left out.</summary>
        internal static List<string> Wrap(string text, float size, bool bold, float width)
        {
            var lines = new List<string>();
            text = System.Text.RegularExpressions.Regex.Replace(text ?? "", @"\s+", " ").Trim();
            while (text.Length > 0)
            {
                var fits = 0;
                var used = 0f;
                while (fits < text.Length && (used += Width(text.Substring(fits, 1), size, bold)) <= width) fits++;
                if (fits == text.Length) { lines.Add(text); break; }
                fits = Math.Max(1, fits);
                var cut = text.LastIndexOf(' ', Math.Min(fits, text.Length - 1));
                if (cut < fits / 3) { var soft = text.LastIndexOfAny(new[] { '_', '.', '-', '/', ')', ',' }, fits - 1); cut = soft >= fits / 3 ? soft + 1 : fits; }
                if (cut < text.Length && char.IsLowSurrogate(text[cut]) && cut > 1) cut--;
                lines.Add(text.Substring(0, cut).TrimEnd());
                text = text.Substring(cut).TrimStart();
            }
            return lines;
        }

        /// <summary>The page with all sequences: one file, nothing from the internet.</summary>
        public static string Html(string title, IEnumerable<(string svg, float height)> pages)
        {
            var b = new StringBuilder("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>" + Escape(title) + "</title><style>" +
                "body{margin:0;background:#dfe3e6}svg{display:block;box-sizing:content-box;width:186mm;height:271.5mm;margin:6mm auto;padding:12mm;background:#fff}" +
                "text{font-family:Arial,'Liberation Sans',Helvetica,sans-serif;font-kerning:none;fill:#111}.m{fill:#4a545b}.c{fill:#0b4d30}.o{fill:#111}.b{fill:#f3f6f4;stroke:#0b4d30;stroke-width:1.4}.f{stroke:#0b4d30;stroke-width:1.4}.n{fill:#fff;stroke:#111;stroke-width:1.4}a:hover .m{text-decoration:underline}" +
                "path{fill:none;stroke:#111;stroke-width:1.5}.t{stroke-width:4;stroke:#0b4d30}.e{stroke-width:3}.r{stroke:#b4bcc1;stroke-width:.8}.r2{stroke-width:1}" +
                "rect{fill:#fff;stroke:#111}.s{fill:#e6efe9;stroke-width:1.6}.i{fill:none;stroke-width:1}.a{stroke:#6d7a82}.x{fill:#fff;font-weight:700;font-size:12px;text-anchor:middle}g:target .s{stroke-width:4}" +
                "@page{size:A4;margin:12mm}@media print{body{background:#fff}svg{margin:0;padding:0;break-after:page}svg:last-of-type{break-after:auto}*{print-color-adjust:exact;-webkit-print-color-adjust:exact}}</style></head><body>\n");
            foreach (var (svg, height) in pages) b.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 " + N(PageW) + " " + N(height) + "\">" + svg + "</svg>\n");
            return b.Append("</body></html>\n").ToString();
        }
    }
}
