using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Viewer
{
    /// <summary>One foldable part of a GRAPH block in the viewer (chart, step, transition, permanent instruction).</summary>
    internal sealed class GraphSection
    {
        public string Header { get; set; }
        /// <summary>What the navigation selects for this section: PRE, S3, T3, POST, CHART1.</summary>
        public string Key { get; set; }
        public string Place { get; set; }                 // cross-reference location, e.g. "step S2 (Fill)"
        public GraphSequence Chart { get; set; }          // the sequence chart
        public GraphStep Step { get; set; }               // step details: actions, interlocks, supervisions
        public List<Network> Networks { get; } = new List<Network>();   // LAD/FBD conditions shown in this section
        public string Language { get; set; }
    }

    /// <summary>Lays out GRAPH blocks like TIA Portal: the step sequence chart plus foldable detail sections.</summary>
    /// <summary>A clickable step or transition of the navigation chart.</summary>
    internal sealed class GraphHit
    {
        public string Key { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float W { get; set; }
        public float H { get; set; }
        public bool Contains(float x, float y) => x >= X && x <= X + W && y >= Y && y <= Y + H;
    }

    internal static class GraphLayout
    {
        /// <summary>
        /// The sections in display order. The viewer shows section i as part i (after the block header), and
        /// cross-references use the same numbering to jump there.
        /// </summary>
        public static List<GraphSection> Sections(BlockDocument block)
        {
            var g = block.Graph;
            var list = new List<GraphSection>();
            if (g == null) return list;
            foreach (var n in g.PreOperations.Where(HasLogic))
                list.Add(Single("Permanent pre-instruction " + n.Index, "pre-instruction " + n.Index, n, "PRE"));
            foreach (var seq in g.Sequences)
            {
                list.Add(new GraphSection
                {
                    Header = "Sequence" + (g.Sequences.Count > 1 ? " " + seq.Index : "") + (string.IsNullOrWhiteSpace(seq.Title) ? "" : ":  " + seq.Title),
                    Place = "sequence chart",
                    Key = "CHART" + seq.Index,
                    Chart = seq,
                });
                foreach (var step in seq.Steps.OrderBy(s => s.Number)) list.Add(StepSection(step));
                foreach (var t in seq.Transitions.OrderBy(t => t.Number)) list.Add(TransitionSection(t));
            }
            foreach (var n in g.PostOperations.Where(HasLogic))
                list.Add(Single("Permanent post-instruction " + n.Index, "post-instruction " + n.Index, n, "POST"));
            return list;
        }

        static GraphSection StepSection(GraphStep step)
        {
            var section = new GraphSection
            {
                Header = "Step S" + step.Number + ":  " + step.Name + (step.Init ? "  (initial step)" : ""),
                Place = "step S" + step.Number + " (" + step.Name + ")",
                Key = "S" + step.Number,
                Step = step,
            };
            section.Networks.AddRange(step.Interlocks.Where(HasLogic));
            section.Networks.AddRange(step.Supervisions.Where(HasLogic));
            return section;
        }

        static GraphSection TransitionSection(GraphTransition t) =>
            Single("Transition T" + t.Number + ":  " + t.Name, "transition T" + t.Number + " (" + t.Name + ")", t.Condition, "T" + t.Number);

        static GraphSection Single(string header, string place, Network network, string key)
        {
            var s = new GraphSection { Header = header, Place = place, Key = key };
            if (network != null) s.Networks.Add(network);
            return s;
        }

        /// <summary>True when a network contains more than its final coil (operands, contacts, boxes).</summary>
        internal static bool HasLogic(Network n) =>
            n?.Graph != null && (n.Graph.Operands.Count > 0 || n.Graph.Elements.Values.Any(e => !e.Name.EndsWith("Coil", StringComparison.Ordinal)));

        public static Diagram BuildSection(GraphSection section)
        {
            var d = BuildSectionCore(section);
            d.Key = section.Key;
            return d;
        }

        static Diagram BuildSectionCore(GraphSection section)
        {
            if (section.Chart != null) return Chart(section);
            var d = new Diagram();
            d.Text(0, 0, 2000, section.Header, TextStyle.Header);
            float y = 24;
            if (section.Step != null)
            {
                var step = section.Step;
                var times = new List<string>();
                if (!string.IsNullOrEmpty(step.MaximumStepTime)) times.Add("max. step time " + step.MaximumStepTime);
                if (!string.IsNullOrEmpty(step.WarningTime)) times.Add("warning time " + step.WarningTime);
                if (times.Count > 0) { d.Text(8, y, 2000, string.Join(" · ", times), TextStyle.Muted); y += 18; }
                if (!string.IsNullOrWhiteSpace(step.Comment)) { d.Text(8, y, 2000, step.Comment, TextStyle.Comment); y += 18; }
                if (step.Actions.Count == 0) { d.Text(8, y, 600, "No actions.", TextStyle.Muted); y += 20; }
                else
                {
                    d.Text(8, y, 120, "Actions", TextStyle.BoxTitle);
                    y += 20;
                    foreach (var a in step.Actions)
                    {
                        d.Text(16, y, 40, (a.Interlock ? "C " : "") + a.Event, TextStyle.Pin);
                        d.Text(56, y, 50, a.Qualifier, TextStyle.BoxTitle);
                        d.Text(108, y, 1600, a.Text, TextStyle.Operand);
                        y += 18;
                    }
                    y += 6;
                }
            }
            if (section.Networks.Count == 0 && section.Step == null)
            {
                d.Text(8, y, 600, "No condition (always true).", TextStyle.Muted);
                y += 22;
            }
            foreach (var n in section.Networks)
            {
                var label = section.Step == null ? null : (n.Title ?? "Condition");
                if (label != null) { d.Text(8, y, 600, label + (label == "Interlock" ? "  (C)" : label == "Supervision" ? "  (V)" : ""), TextStyle.BoxTitle); y += 20; }
                var body = NetworkLayout.Build(n, n.Language, headerless: true);
                foreach (var item in body.Items) d.Items.Add(Shift(item, 8, y));
                d.Width = Math.Max(d.Width, body.Width + 8);
                y += body.Height;
            }
            d.Width = Math.Max(d.Width, Math.Max(400, NetworkLayout.TextWidth(section.Header, TextStyle.Header)));
            d.Height = y + 10;
            d.Kind = "GRAPH";
            return d;
        }

        static Prim Shift(Prim p, float dx, float dy)
        {
            switch (p)
            {
                case LinePrim l: return new LinePrim { X1 = l.X1 + dx, Y1 = l.Y1 + dy, X2 = l.X2 + dx, Y2 = l.Y2 + dy, Thick = l.Thick };
                case RectPrim r: return new RectPrim { X = r.X + dx, Y = r.Y + dy, W = r.W, H = r.H, Fill = r.Fill };
                case ArcPrim a: return new ArcPrim { X = a.X + dx, Y = a.Y + dy, W = a.W, H = a.H, Start = a.Start, Sweep = a.Sweep };
                case CirclePrim c: return new CirclePrim { CX = c.CX + dx, CY = c.CY + dy, R = c.R };
                case TextPrim t: return new TextPrim { X = t.X + dx, Y = t.Y + dy, W = t.W, Text = t.Text, Style = t.Style, Align = t.Align };
                default: return p;
            }
        }

        // ================================================================== single step view (TIA Portal's navigation)

        /// <summary>The small sequence chart of the navigation pane; hits are the clickable steps and transitions.</summary>
        public static Diagram NavigationChart(GraphSequence seq, List<GraphHit> hits)
        {
            var st = new ChartStyle { AxisX = 42, StepW = 76, StepH = 30, TransH = 28, Gap = 6, Compact = true, Hits = hits };
            var d = new Diagram { Kind = "GRAPH" };
            float x = 4, top = 6, height = 0;
            foreach (var chain in Chains(seq))
            {
                var size = Measure(chain, st);
                Draw(d, chain, x, top, st);
                x += size.w + 14;
                height = Math.Max(height, size.h);
            }
            if (seq.Steps.Count == 0) { d.Text(4, top, 200, "No steps.", TextStyle.Muted); height = 20; }
            d.Width = x;
            d.Height = top + height + 10;
            return d;
        }

        /// <summary>
        /// What the right side shows for a selection: a step with its actions, interlock and supervision, followed by the transitions
        /// after it (a transition selects its step); PRE / POST: the permanent instructions.
        /// </summary>
        public static List<Diagram> SelectionView(BlockDocument block, string key)
        {
            var parts = new List<Diagram>();
            var g = block.Graph;
            if (g == null || string.IsNullOrEmpty(key)) return parts;
            if (key == "PRE" || key == "POST")
            {
                var networks = key == "PRE" ? g.PreOperations : g.PostOperations;
                var name = key == "PRE" ? "Permanent pre-instruction" : "Permanent post-instruction";
                foreach (var n in networks.Where(HasLogic)) parts.Add(BuildSection(Single(name + " " + n.Index, null, n, key)));
                if (parts.Count == 0) parts.Add(Note((key == "PRE" ? "No permanent pre-instructions." : "No permanent post-instructions.")));
                return parts;
            }
            foreach (var seq in g.Sequences)
            {
                GraphStep step = null;
                if (key[0] == 'S') step = seq.Steps.FirstOrDefault(x => "S" + x.Number == key);
                else if (key[0] == 'T' && seq.Transitions.Any(x => "T" + x.Number == key))
                {
                    var number = int.Parse(key.Substring(1));
                    step = StepBefore(seq, number);
                    if (step == null)
                    {
                        parts.Add(BuildSection(TransitionSection(seq.Transitions.First(x => x.Number == number))));
                        return parts;
                    }
                }
                if (step == null) continue;
                parts.Add(BuildSection(StepSection(step)));
                foreach (var t in TransitionsAfter(seq, step.Number)) parts.Add(BuildSection(TransitionSection(t)));
                return parts;
            }
            return parts;
        }

        /// <summary>The steps and transitions shown for a selection (marked in the navigation chart).</summary>
        public static HashSet<string> SelectionKeys(BlockDocument block, string key)
        {
            var keys = new HashSet<string>();
            if (block.Graph == null || string.IsNullOrEmpty(key)) return keys;
            keys.Add(key);
            foreach (var seq in block.Graph.Sequences)
            {
                GraphStep step = null;
                if (key[0] == 'S') step = seq.Steps.FirstOrDefault(x => "S" + x.Number == key);
                else if (key[0] == 'T' && int.TryParse(key.Substring(1), out var n) && seq.Transitions.Any(x => x.Number == n)) step = StepBefore(seq, n);
                if (step == null) continue;
                keys.Add("S" + step.Number);
                foreach (var t in TransitionsAfter(seq, step.Number)) keys.Add("T" + t.Number);
            }
            return keys;
        }

        static Diagram Note(string text)
        {
            var d = new Diagram { Width = 400, Height = 30, Kind = "GRAPH" };
            d.Text(0, 0, 2000, text, TextStyle.Muted);
            return d;
        }

        /// <summary>The transitions that follow a step, also through alternative / simultaneous branches.</summary>
        public static List<GraphTransition> TransitionsAfter(GraphSequence seq, int step)
        {
            var result = new List<GraphTransition>();
            var seen = new HashSet<string>();
            var queue = new Queue<string>();
            queue.Enqueue("S" + step);
            while (queue.Count > 0)
            {
                var key = queue.Dequeue();
                foreach (var c in seq.Connections.Where(c => !c.Jump && c.From.Key == key).OrderBy(c => c.From.Port))
                {
                    var to = c.To.Key;
                    if (!seen.Add(to)) continue;
                    if (to[0] == 'T') { var t = seq.Transitions.FirstOrDefault(x => "T" + x.Number == to); if (t != null) result.Add(t); }
                    else if (to[0] == 'B') queue.Enqueue(to);
                }
            }
            return result;
        }

        /// <summary>The step a transition belongs to (the step before it, also through branches), or null.</summary>
        public static GraphStep StepBefore(GraphSequence seq, int transition)
        {
            var seen = new HashSet<string>();
            var queue = new Queue<string>();
            queue.Enqueue("T" + transition);
            while (queue.Count > 0)
            {
                var key = queue.Dequeue();
                foreach (var c in seq.Connections.Where(c => !c.Jump && c.To.Key == key))
                {
                    var from = c.From.Key;
                    if (!seen.Add(from)) continue;
                    if (from[0] == 'S') return seq.Steps.FirstOrDefault(x => "S" + x.Number == from);
                    if (from[0] == 'B') queue.Enqueue(from);
                }
            }
            return null;
        }

        /// <summary>Steps with a supervision (alarm) condition, for the "Alarms" group.</summary>
        public static List<GraphStep> SupervisedSteps(BlockDocument block) =>
            block.Graph?.Sequences.SelectMany(s => s.Steps).Where(s => s.Supervisions.Any(HasLogic)).OrderBy(s => s.Number).ToList() ?? new List<GraphStep>();

        // ================================================================== sequence chart

        abstract class GNode { }
        sealed class GStep : GNode { public GraphStep Step; }
        sealed class GTrans : GNode { public GraphTransition T; }
        sealed class GJump : GNode { public string Target; }
        sealed class GEnd : GNode { }
        sealed class GChain : GNode { public List<GNode> Items = new List<GNode>(); public bool Open => Items.Count > 0 && !(Items.Last() is GJump) && !(Items.Last() is GEnd); }
        sealed class GBranch : GNode { public bool Simultaneous; public List<GChain> Columns = new List<GChain>(); }

        /// <summary>Sizes of the chart: the full chart (with action tables) or the small navigation chart.</summary>
        sealed class ChartStyle
        {
            public float AxisX = 70, StepW = 112, StepH = 42, TransH = 38, Gap = 14, ActionLine = 17;
            public bool Compact;
            public List<GraphHit> Hits;
        }

        static readonly ChartStyle Full = new ChartStyle();

        static string Short(string text, int max) => string.IsNullOrEmpty(text) || text.Length <= max ? text : text.Substring(0, max - 1) + "…";

        sealed class ChartBuilder
        {
            readonly GraphSequence seq;
            readonly Dictionary<string, List<GraphConnection>> direct;
            readonly Dictionary<string, string> jumps;
            public readonly HashSet<string> Visited = new HashSet<string>();
            /// <summary>Ends of branches where paths meet that cannot be drawn together: what follows them is drawn on its own.</summary>
            public readonly Queue<string> Left = new Queue<string>();
            readonly Dictionary<string, int> inputs;

            public ChartBuilder(GraphSequence seq)
            {
                this.seq = seq;
                direct = seq.Connections.Where(c => !c.Jump).GroupBy(c => c.From.Key).ToDictionary(g => g.Key, g => g.OrderBy(c => c.From.Port).ToList());
                inputs = seq.Connections.GroupBy(c => c.To.Key).ToDictionary(g => g.Key, g => g.Count());
                jumps = seq.Connections.Where(c => c.Jump).GroupBy(c => c.From.Key).ToDictionary(g => g.Key, g => g.First().To.Key);
            }

            public string NextOf(string key) => direct.TryGetValue(key, out var list) && list.Count > 0 ? list[0].To.Key : null;

            /// <summary>A path drawn on its own: when it runs into the end of a branch, it says what follows there.</summary>
            public GChain Whole(string key)
            {
                var chain = Chain(key, out var end, out _);
                if (end != null) Leave(chain, end);
                return chain;
            }

            void Leave(GChain chain, string end)
            {
                Left.Enqueue(end);
                var next = NextOf(end);
                while (next != null && next[0] == 'B' && NextOf(next) != null) next = NextOf(next);
                chain.Items.Add(next == null || next == "END" ? (GNode)new GEnd() : new GJump { Target = next });
            }

            /// <summary>
            /// The paths of a branch. They need not meet at one place (bug 189): neighbours that meet earlier become one path, and a path that meets one from elsewhere says where it goes on.
            /// </summary>
            GBranch Join(List<(GChain chain, string end, int count)> paths, bool simultaneous, out string end, out int count)
            {
                while (true)
                {
                    var ends = paths.Where(p => p.end != null).Select(p => p.end).Distinct().ToList();
                    if (ends.Count <= 1)
                    {
                        end = ends.FirstOrDefault();
                        count = paths.Where(p => p.end != null).Sum(p => p.count);
                        var node = new GBranch { Simultaneous = simultaneous };
                        node.Columns.AddRange(paths.Select(p => p.chain));
                        return node;
                    }
                    var merged = false;
                    foreach (var e in ends)
                    {
                        int first = paths.FindIndex(p => p.end == e), last = paths.FindLastIndex(p => p.end == e);
                        var group = paths.GetRange(first, last - first + 1);
                        if (NextOf(e) == null || group.Any(p => p.end != null && p.end != e) || group.Where(p => p.end != null).Sum(p => p.count) != inputs[e]) continue;
                        var one = group[0].chain;
                        if (group.Count > 1)
                        {
                            var inner = new GBranch { Simultaneous = simultaneous };
                            inner.Columns.AddRange(group.Select(p => p.chain));
                            one = new GChain { Items = { inner } };
                        }
                        Visited.Add(e);
                        var on = Chain(NextOf(e), out var further, out var n);
                        one.Items.AddRange(on.Items);
                        paths.RemoveRange(first, group.Count);
                        paths.Insert(first, (one, further, n));
                        merged = true;
                        break;
                    }
                    if (merged) continue;
                    for (var i = 0; i < paths.Count; i++)
                        if (paths[i].end != null) { Leave(paths[i].chain, paths[i].end); paths[i] = (paths[i].chain, null, 0); }
                }
            }

            GChain Chain(string key, out string reachedEnd, out int count)
            {
                var chain = new GChain();
                reachedEnd = null;
                count = 0;
                var guard = 0;
                while (key != null && guard++ < 10000)
                {
                    if (key == "END") { chain.Items.Add(new GEnd()); return chain; }
                    if (key[0] == 'B')
                    {
                        var branch = seq.Branches.FirstOrDefault(b => "B" + b.Number == key);
                        var type = branch?.Type ?? "AltBegin";
                        if (type.EndsWith("End", StringComparison.Ordinal)) { reachedEnd = key; count = 1; return chain; }
                        if (!Visited.Add(key)) { chain.Items.Add(new GJump { Target = key }); return chain; }
                        var paths = new List<(GChain, string, int)>();
                        foreach (var c in direct.TryGetValue(key, out var outs) ? outs : new List<GraphConnection>()) paths.Add((Chain(c.To.Key, out var e, out var n1), e, n1));
                        chain.Items.Add(Join(paths, type.StartsWith("Sim", StringComparison.Ordinal), out var end, out var reached));
                        if (end == null) return chain;
                        if (reached < inputs[end]) { reachedEnd = end; count = reached; return chain; }      // others from further out meet here too
                        Visited.Add(end);
                        key = NextOf(end);
                        continue;
                    }

                    if (!Visited.Add(key)) { chain.Items.Add(new GJump { Target = key }); return chain; }
                    if (key[0] == 'S')
                    {
                        var step = seq.Steps.FirstOrDefault(s => "S" + s.Number == key);
                        if (step != null) chain.Items.Add(new GStep { Step = step });
                    }
                    else if (key[0] == 'T')
                    {
                        var t = seq.Transitions.FirstOrDefault(x => "T" + x.Number == key);
                        if (t != null) chain.Items.Add(new GTrans { T = t });
                    }

                    var nexts = direct.TryGetValue(key, out var n) ? n : null;
                    if (nexts == null || nexts.Count == 0)
                    {
                        if (jumps.TryGetValue(key, out var target)) chain.Items.Add(new GJump { Target = target });
                        return chain;
                    }
                    if (nexts.Count == 1) { key = nexts[0].To.Key; continue; }

                    // several direct successors without a branch element: draw them side by side
                    var beside = new List<(GChain, string, int)>();
                    foreach (var c in nexts) beside.Add((Chain(c.To.Key, out var e, out var n2), e, n2));
                    chain.Items.Add(Join(beside, false, out var meet, out var sum));
                    if (meet == null) return chain;
                    if (sum < inputs[meet]) { reachedEnd = meet; count = sum; return chain; }
                    Visited.Add(meet);
                    key = NextOf(meet);
                }
                return chain;
            }
        }

        static List<GChain> Chains(GraphSequence seq)
        {
            var builder = new ChartBuilder(seq);
            var chains = new List<GChain>();
            var start = seq.Steps.FirstOrDefault(s => s.Init) ?? seq.Steps.OrderBy(s => s.Number).FirstOrDefault();
            void Add(string key)
            {
                chains.Add(builder.Whole(key));
                while (builder.Left.Count > 0)
                    if (builder.Left.Dequeue() is string end && builder.Visited.Add(end) && builder.NextOf(end) is string next && next != "END" && !builder.Visited.Contains(next)) chains.Add(builder.Whole(next));
            }
            if (start != null) Add("S" + start.Number);
            // steps that the walk from the initial step did not reach (e.g. only reached by jumps) start their own column
            foreach (var step in seq.Steps.OrderBy(s => s.Number)) if (!builder.Visited.Contains("S" + step.Number)) Add("S" + step.Number);
            foreach (var t in seq.Transitions.OrderBy(t => t.Number)) if (!builder.Visited.Contains("T" + t.Number)) Add("T" + t.Number);
            return chains;
        }

        static Diagram Chart(GraphSection section)
        {
            var seq = section.Chart;
            var chains = Chains(seq);

            var d = new Diagram();
            d.Text(0, 0, 2000, section.Header, TextStyle.Header);
            float x = 8, top = 30, height = 0;
            foreach (var chain in chains)
            {
                var size = Measure(chain, Full);
                Draw(d, chain, x, top, Full);
                x += size.w + 30;
                height = Math.Max(height, size.h);
            }
            if (chains.Count == 0) { d.Text(8, top, 400, "The sequence has no steps.", TextStyle.Muted); height = 20; }
            d.Width = Math.Max(x, NetworkLayout.TextWidth(section.Header, TextStyle.Header));
            d.Height = top + height + 20;
            d.Kind = "GRAPH";
            return d;
        }

        static string TransLabel(GraphTransition t, bool compact) => "T" + t.Number + "  " + (compact ? Short(t.Name, 11) : t.Name);

        static string ActionText(GraphAction a) => (a.Interlock ? "C " : "") + (string.IsNullOrEmpty(a.Event) ? "" : a.Event + " ") + a.Qualifier;

        static float ActionsWidth(GraphStep s) =>
            s.Actions.Count == 0 ? 0 : s.Actions.Max(a => 46 + NetworkLayout.TextWidth(a.Text)) + 12;

        static (float w, float h) Measure(GNode node, ChartStyle st)
        {
            switch (node)
            {
                case GStep s when st.Compact:
                    return (st.AxisX + st.StepW / 2 + 8, st.StepH);
                case GTrans t when st.Compact:
                    return (st.AxisX + 16 + NetworkLayout.TextWidth(TransLabel(t.T, true), TextStyle.Pin) + 8, st.TransH);
                case GStep s:
                    return (st.AxisX + st.StepW / 2 + 16 + ActionsWidth(s.Step) + 10, Math.Max(st.StepH, s.Step.Actions.Count * st.ActionLine + 6));
                case GTrans t:
                    return (st.AxisX + 20 + NetworkLayout.TextWidth("T" + t.T.Number + "  " + t.T.Name) + 10, st.TransH);
                case GJump _: return (st.AxisX + (st.Compact ? 50 : 90), st.Compact ? 22 : 30);
                case GEnd _: return (st.AxisX + 60, 20);
                case GBranch b:
                {
                    var cols = b.Columns.Select(c => Measure(c, st)).ToList();
                    return (cols.Sum(c => c.w) + 10 * Math.Max(0, cols.Count - 1), 14 + (cols.Count == 0 ? 0 : cols.Max(c => c.h)) + 14);
                }
                case GChain c:
                {
                    if (c.Items.Count == 0) return (st.AxisX + 20, 0);
                    var items = c.Items.Select(i => Measure(i, st)).ToList();
                    return (items.Max(i => i.w), items.Sum(i => i.h) + st.Gap * (items.Count - 1));
                }
                default: return (0, 0);
            }
        }

        static void Draw(Diagram d, GNode node, float x, float y, ChartStyle st)
        {
            var axis = x + st.AxisX;
            switch (node)
            {
                case GChain c:
                {
                    var cy = y;
                    for (var i = 0; i < c.Items.Count; i++)
                    {
                        if (i > 0) { d.Line(axis, cy, axis, cy + st.Gap); cy += st.Gap; }
                        Draw(d, c.Items[i], x, cy, st);
                        cy += Measure(c.Items[i], st).h;
                    }
                    break;
                }
                case GStep s when st.Compact:
                {
                    var step = s.Step;
                    var left = axis - st.StepW / 2;
                    d.Rect(left, y, st.StepW, st.StepH, fill: true);
                    if (step.Init) d.Rect(left + 2, y + 2, st.StepW - 4, st.StepH - 4);
                    d.Text(left, y + 1, st.StepW, "S" + step.Number, TextStyle.Pin, Align.Center);
                    d.Text(left + 2, y + 14, st.StepW - 4, Short(step.Name, 12), TextStyle.Pin, Align.Center);
                    st.Hits?.Add(new GraphHit { Key = "S" + step.Number, X = left, Y = y, W = st.StepW, H = st.StepH });
                    break;
                }
                case GTrans t when st.Compact:
                {
                    d.Line(axis, y, axis, y + st.TransH);
                    d.Line(axis - 9, y + st.TransH / 2, axis + 9, y + st.TransH / 2, thick: true);
                    var label = TransLabel(t.T, true);
                    d.Text(axis + 12, y + st.TransH / 2 - 8, 300, label, TextStyle.Pin);
                    st.Hits?.Add(new GraphHit { Key = "T" + t.T.Number, X = axis - 12, Y = y + 4, W = 26 + NetworkLayout.TextWidth(label, TextStyle.Pin), H = st.TransH - 8 });
                    break;
                }
                case GStep s:
                {
                    var step = s.Step;
                    var h = Measure(s, st).h;
                    var left = axis - st.StepW / 2;
                    d.Rect(left, y, st.StepW, st.StepH, fill: true);
                    if (step.Init) d.Rect(left + 3, y + 3, st.StepW - 6, st.StepH - 6);
                    d.Text(left, y + 4, st.StepW, "S" + step.Number, TextStyle.BoxTitle, Align.Center);
                    d.Text(left + 4, y + 21, st.StepW - 8, step.Name, TextStyle.Pin, Align.Center);
                    if (h > st.StepH) d.Line(axis, y + st.StepH, axis, y + h);
                    if (step.Interlocks.Any(GraphLayout.HasLogic)) Marker(d, left - 20, y + 4, "C");
                    if (step.Supervisions.Any(GraphLayout.HasLogic)) Marker(d, left - 20, y + 22, "V");
                    if (step.Actions.Count > 0)
                    {
                        var ax = axis + st.StepW / 2 + 16;
                        var aw = ActionsWidth(step);
                        d.Line(axis + st.StepW / 2, y + st.StepH / 2, ax, y + st.StepH / 2);
                        d.Rect(ax, y, aw, step.Actions.Count * st.ActionLine + 6);
                        for (var i = 0; i < step.Actions.Count; i++)
                        {
                            var a = step.Actions[i];
                            var ay = y + 3 + i * st.ActionLine;
                            d.Text(ax + 4, ay, 40, ActionText(a), TextStyle.BoxTitle);
                            d.Line(ax + 44, y, ax + 44, y + step.Actions.Count * st.ActionLine + 6);
                            d.Text(ax + 48, ay, aw - 50, a.Text, TextStyle.Operand);
                        }
                    }
                    break;
                }
                case GTrans t:
                    d.Line(axis, y, axis, y + st.TransH);
                    d.Line(axis - 13, y + st.TransH / 2, axis + 13, y + st.TransH / 2, thick: true);
                    d.Text(axis + 18, y + st.TransH / 2 - 9, 600, "T" + t.T.Number + "  " + t.T.Name, TextStyle.Operand);
                    break;
                case GJump j:
                {
                    d.Line(axis, y, axis, y + 16);
                    d.Line(axis - 5, y + 10, axis, y + 16);
                    d.Line(axis + 5, y + 10, axis, y + 16);
                    var target = j.Target.StartsWith("S", StringComparison.Ordinal) ? "S" + j.Target.Substring(1) : j.Target;
                    d.Text(axis + 9, y + (st.Compact ? 2 : 6), 120, "→ " + target, st.Compact ? TextStyle.Pin : TextStyle.BoxTitle);
                    break;
                }
                case GEnd _:
                    d.Text(axis - 30, y + 2, 60, "(end)", TextStyle.Muted, Align.Center);
                    break;
                case GBranch b:
                {
                    var cols = b.Columns.Select(c => Measure(c, st)).ToList();
                    if (cols.Count == 0) break;
                    var axes = new List<float>();
                    var cx = x;
                    foreach (var c in cols) { axes.Add(cx + st.AxisX); cx += c.w + 10; }
                    var maxH = cols.Max(c => c.h);
                    var endY = y + 14 + maxH + 8;
                    d.Line(axis, y, axis, y + 6);
                    BranchLine(d, axes.First(), axes.Last(), y + 6, b.Simultaneous);
                    cx = x;
                    for (var i = 0; i < b.Columns.Count; i++)
                    {
                        d.Line(axes[i], y + 6, axes[i], y + 14);
                        Draw(d, b.Columns[i], cx, y + 14, st);
                        if (b.Columns[i].Open) d.Line(axes[i], y + 14 + cols[i].h, axes[i], endY);
                        cx += cols[i].w + 10;
                    }
                    var open = Enumerable.Range(0, b.Columns.Count).Where(i => b.Columns[i].Open).Select(i => axes[i]).ToList();
                    if (open.Count > 0)
                    {
                        BranchLine(d, Math.Min(axes[0], open.Min()), open.Max(), endY, b.Simultaneous);
                        d.Line(axes[0], endY, axes[0], y + Measure(b, st).h);
                    }
                    break;
                }
            }
        }

        static void BranchLine(Diagram d, float x1, float x2, float y, bool simultaneous)
        {
            if (Math.Abs(x2 - x1) < 1) return;
            if (simultaneous)
            {
                d.Line(x1 - 10, y - 2, x2 + 10, y - 2);
                d.Line(x1 - 10, y + 2, x2 + 10, y + 2);
            }
            else d.Line(x1, y, x2, y);
        }

        static void Marker(Diagram d, float x, float y, string letter)
        {
            d.Rect(x, y, 14, 14);
            d.Text(x, y, 14, letter, TextStyle.Pin, Align.Center);
        }
    }
}
