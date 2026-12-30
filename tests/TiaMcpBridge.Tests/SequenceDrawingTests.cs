using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>A sequence drawn to print (backlog item 64): the lines of the drawing lead where the connections of the block lead, over all pages. Made-up sequences.</summary>
    public class SequenceDrawingTests
    {
        static GraphNodeRef Ref(string key) => key == "END" ? new GraphNodeRef { Kind = GraphNodeKind.End }
            : new GraphNodeRef { Kind = key[0] == 'S' ? GraphNodeKind.Step : key[0] == 'T' ? GraphNodeKind.Transition : GraphNodeKind.Branch, Number = int.Parse(key.Substring(1)) };

        /// <summary>"S1>T1 T1>S2!" with "!" for a jump; branches as "B1:AltBegin".</summary>
        static GraphSequence Sequence(string links, string branches = "", int more = 0)
        {
            var q = new GraphSequence();
            var ports = new Dictionary<string, int>();
            foreach (var l in links.Split(' '))
            {
                var ends = l.TrimEnd('!').Split('>');
                var c = new GraphConnection { From = Ref(ends[0]), To = Ref(ends[1]), Jump = l.EndsWith("!") };
                c.From.Port = ports[ends[0] + "o"] = ports.TryGetValue(ends[0] + "o", out var o) ? o + 1 : 0;
                c.To.Port = ports[ends[1] + "i"] = ports.TryGetValue(ends[1] + "i", out var i) ? i + 1 : 0;
                q.Connections.Add(c);
            }
            var keys = q.Connections.SelectMany(c => new[] { c.From, c.To }).ToList();
            foreach (var n in keys.Where(k => k.Kind == GraphNodeKind.Step).Select(k => k.Number).Distinct().OrderBy(n => n)) q.Steps.Add(new GraphStep { Number = n, Name = "Step name " + n, Init = n == 1 });
            foreach (var n in keys.Where(k => k.Kind == GraphNodeKind.Transition).Select(k => k.Number).Distinct().OrderBy(n => n)) q.Transitions.Add(new GraphTransition { Number = n, Name = "Trans" + n });
            foreach (var b in branches.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)) q.Branches.Add(new GraphBranch { Number = int.Parse(b.Substring(1, b.IndexOf(':') - 1)), Type = b.Substring(b.IndexOf(':') + 1) });
            return q;
        }

        static SequenceWords Words(GraphSequence q, int long_ = 0)
        {
            var w = new SequenceWords();
            foreach (var s in q.Steps) w.Does["S" + s.Number] = new List<string> { "Motor " + s.Number, string.Concat(Enumerable.Repeat("a long comment ", long_)) }.Where(t => t.Length > 0).ToList();
            foreach (var t in q.Transitions) w.When["T" + t.Number] = (ConditionPart.One("Sensor " + t.Number + string.Concat(Enumerable.Repeat(" AND another one", long_))), false);
            return w;
        }

        static List<string> Draw(GraphSequence q, SequenceWords? w = null) => SequenceDrawing.Draw(q, w ?? Words(q), "Seq", "made up", "Not shown here: nothing.", "", 1).Select(p => p.svg).ToList();

        sealed class Groups
        {
            readonly Dictionary<string, string> of = new Dictionary<string, string>();
            public string Find(string k) { if (!of.ContainsKey(k)) of[k] = k; while (of[k] != k) k = of[k]; return k; }
            public void Join(string a, string b) => of[Find(a)] = Find(b);
            public string Of(IEnumerable<string> keys) => string.Join("\n", keys.GroupBy(Find).Select(g => string.Join(" ", g.OrderBy(x => x, StringComparer.Ordinal))).OrderBy(x => x, StringComparer.Ordinal));
        }

        static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);

        /// <summary>What is joined by lines in the drawing is what is joined by connections in the block: above and below each step and transition.</summary>
        static List<string> Check(GraphSequence q, List<string> pages)
        {
            var keys = q.Steps.Select(s => "S" + s.Number).Concat(q.Transitions.Select(t => "T" + t.Number)).ToList();
            var ports = keys.SelectMany(k => new[] { k + "^", k + "_" }).ToList();
            var ends = q.Connections.Any(c => c.To.Key == "END");
            if (ends) ports.Add("END");
            var want = new Groups();
            string Side(GraphNodeRef n, string side) => n.Key == "END" || n.Key[0] == 'B' ? n.Key : n.Key + side;
            foreach (var c in q.Connections) want.Join(Side(c.From, "_"), Side(c.To, "^"));
            var have = new Groups();
            for (var p = 0; p < pages.Count; p++)
            {
                var lines = Regex.Matches(pages[p], @"<path class=""l"" d=""M(\S+) (\S+)L(\S+) (\S+)""/>").Cast<Match>().Select(m => (x1: F(m.Groups[1].Value), y1: F(m.Groups[2].Value), x2: F(m.Groups[3].Value), y2: F(m.Groups[4].Value))).ToList();
                var ticks = Regex.Matches(pages[p], @"<path id=""(T\d+)"" class=""t"" d=""M(\S+) (\S+)H(\S+)""/>").Cast<Match>().Select(m => (key: m.Groups[1].Value, x: (F(m.Groups[2].Value) + F(m.Groups[4].Value)) / 2, y: F(m.Groups[3].Value))).ToList();
                bool Near(float a, float b) => Math.Abs(a - b) < .2f;
                for (var i = 0; i < lines.Count; i++)
                    for (var k = 0; k < i; k++)
                    {
                        var (a, b) = (lines[i], lines[k]);
                        if (Math.Max(Math.Min(a.x1, a.x2), Math.Min(b.x1, b.x2)) > Math.Min(Math.Max(a.x1, a.x2), Math.Max(b.x1, b.x2)) + .15f || Math.Max(Math.Min(a.y1, a.y2), Math.Min(b.y1, b.y2)) > Math.Min(Math.Max(a.y1, a.y2), Math.Max(b.y1, b.y2)) + .15f) continue;
                        if (ticks.Any(t => Near(a.x1, t.x) && Near(b.x1, t.x) && (Near(a.y2, t.y) && Near(b.y1, t.y) || Near(b.y2, t.y) && Near(a.y1, t.y)))) continue;       // a transition stands between
                        have.Join(p + "/" + i, p + "/" + k);
                    }
                void At(float x, float y, string what, int side)
                {
                    for (var i = 0; i < lines.Count; i++)
                        if (x >= Math.Min(lines[i].x1, lines[i].x2) - .2f && x <= Math.Max(lines[i].x1, lines[i].x2) + .2f && y >= lines[i].y1 - .2f && y <= lines[i].y2 + .2f && (side == 0 || Near(side < 0 ? lines[i].y2 : lines[i].y1, y))) have.Join(what, p + "/" + i);
                }
                foreach (var t in ticks) { At(t.x, t.y, t.key + "^", -1); At(t.x, t.y, t.key + "_", 1); }
                foreach (Match m in Regex.Matches(pages[p], @"<g id=""(S\d+)"" class=""step""><rect class=""s"" x=""(\S+)"" y=""(\S+)"" width=""(\S+)"" height=""(\S+)""/>"))
                {
                    float x = F(m.Groups[2].Value) + F(m.Groups[4].Value) / 2, y = F(m.Groups[3].Value);
                    At(x, y, m.Groups[1].Value + "^", -1);
                    At(x, y + F(m.Groups[5].Value), m.Groups[1].Value + "_", 1);
                }
                foreach (Match m in Regex.Matches(pages[p], @"<g data-(\w+)=""([^""]*)"" data-at=""(\S+) (\S+)""/>"))
                {
                    var me = m.Groups[1].Value == "cont" ? "page" + Regex.Match(m.Groups[2].Value, @"\d+").Value : "mark" + p + "/" + m.Index;
                    At(F(m.Groups[3].Value), F(m.Groups[4].Value), me, 0);
                    if (m.Groups[1].Value != "cont") foreach (var to in m.Groups[2].Value.Split(' ')) have.Join(me, to == "END" ? to : to + "^");
                }
            }
            Assert.Equal(keys.OrderBy(k => k, StringComparer.Ordinal), pages.SelectMany(p => Regex.Matches(p, @"id=""([ST]\d+)""").Cast<Match>()).Select(m => m.Groups[1].Value).OrderBy(k => k, StringComparer.Ordinal));
            Assert.Equal(want.Of(ports), have.Of(ports));
            return pages;
        }

        internal static void CheckChart(GraphSequence q) => Check(q, new List<string> { Chart(q) });

        /// <summary>The chart of the app, its lines written as the drawing has them, so that the same check follows them.</summary>
        internal static string Chart(GraphSequence q)
        {
            var d = GraphLayout.NavigationChart(q, new List<GraphHit>());
            var b = new System.Text.StringBuilder();
            string N(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
            var thick = d.Items.OfType<LinePrim>().Where(l => l.Thick).ToList();
            foreach (var l in d.Items.OfType<LinePrim>().Where(l => !l.Thick))
            {
                float top = Math.Min(l.Y1, l.Y2), bottom = Math.Max(l.Y1, l.Y2);
                foreach (var t in thick.Where(t => l.X1 == l.X2 && Math.Abs((t.X1 + t.X2) / 2 - l.X1) < .2f && t.Y1 > top + 1 && t.Y1 < bottom - 1))
                {
                    b.Append($"<path class=\"l\" d=\"M{N(l.X1)} {N(top)}L{N(l.X1)} {N(t.Y1)}\"/>");
                    top = t.Y1;
                }
                b.Append(l.X1 == l.X2 ? $"<path class=\"l\" d=\"M{N(l.X1)} {N(top)}L{N(l.X1)} {N(bottom)}\"/>" : l.Y1 == l.Y2 ? $"<path class=\"l\" d=\"M{N(l.X1)} {N(l.Y1)}L{N(l.X2)} {N(l.Y2)}\"/>" : "");
            }
            var texts = d.Items.OfType<TextPrim>().ToList();
            foreach (var t in thick) b.Append($"<path id=\"{texts.Where(x => Regex.IsMatch(x.Text, @"^T\d+  ") && x.X > t.X1 && x.X < t.X2 + 8 && Math.Abs(x.Y + 8 - t.Y1) < 1).Select(x => x.Text.Split(' ')[0]).Single()}\" class=\"t\" d=\"M{N(t.X1)} {N(t.Y1)}H{N(t.X2)}\"/>");
            foreach (var r in d.Items.OfType<RectPrim>().Where(r => r.Fill)) b.Append($"<g id=\"{texts.Single(x => x.X == r.X && x.Y == r.Y + 1).Text}\" class=\"step\"><rect class=\"s\" x=\"{N(r.X)}\" y=\"{N(r.Y)}\" width=\"{N(r.W)}\" height=\"{N(r.H)}\"/></g>");
            // a jump: the arrow ends 16 below where it starts, its text 9 beside the line; the end has no arrow
            foreach (var j in texts.Where(x => x.Text.StartsWith("→ "))) b.Append($"<g data-goto=\"{j.Text.Substring(2)}\" data-at=\"{N(j.X - 9)} {N(j.Y - 2)}\"/>");
            foreach (var j in texts.Where(x => x.Text == "(end)")) b.Append($"<g data-goto=\"END\" data-at=\"{N(j.X + 30)} {N(j.Y - 2)}\"/>");
            return b.ToString();
        }

        static string Texts(string svg) => string.Join("\n", Regex.Matches(svg, "<text[^>]*>([^<]*)</text>").Cast<Match>().Select(m => m.Groups[1].Value));

        [Fact]
        public void Alternative_and_parallel_paths_stand_side_by_side_and_a_jump_names_its_step()
        {
            var q = Sequence("S1>T1 T1>S2 S2>B1 B1>T2 B1>T3 T2>S3 T3>S8 S8>T8 T8>S1! S3>T4 T4>B2 B2>S4 B2>S5 S4>B3 S5>B3 B3>T5 T5>S6 S6>T6 T6>END", "B1:AltBegin B2:SimBegin B3:SimEnd");
            var page = Assert.Single(Check(q, Draw(q)));
            var text = Texts(page);
            Assert.Contains("to step 1 Step name 1", text);
            Assert.DoesNotContain("to step 1 Step name 1, page", text);
            Assert.Contains("all at the same time", text);
            Assert.Contains("end of the sequence", text);
            Assert.Contains("href=\"#S1\"", page);
            Assert.DoesNotContain("class=\"x\"", page);
        }

        [Fact]
        public void A_long_sequence_is_split_between_steps_and_says_where_it_goes_on()
        {
            var q = Sequence(string.Join(" ", Enumerable.Range(1, 29).Select(n => "S" + n + ">T" + n + " T" + n + ">S" + (n + 1))) + " S30>T30 T30>S2!");
            var pages = Check(q, Draw(q));
            Assert.InRange(pages.Count, 3, 5);
            Assert.Contains("continues on page 2", Texts(pages[0]));
            Assert.Contains("from page 1", Texts(pages[1]));
            Assert.Contains("to step 2 Step name 2, page 1", Texts(pages.Last()));
            Assert.Contains("Not shown here: nothing.", Texts(pages.Last()));
        }

        [Fact]
        public void Paths_without_room_side_by_side_go_on_as_parts_and_say_from_where()
        {
            // seven ways, each with two steps, all meeting again
            var ways = Enumerable.Range(1, 7).ToList();
            var q = Sequence("S1>B1 " + string.Join(" ", ways.Select(n => $"B1>T{n} T{n}>S{n * 10} S{n * 10}>T{n * 10} T{n * 10}>S{n * 10 + 1} S{n * 10 + 1}>T{n * 10 + 1} T{n * 10 + 1}>B2")) + " B2>S99 S99>T99 T99>S1!", "B1:AltBegin B2:AltEnd");
            var pages = Check(q, Draw(q));
            var text = string.Join("\n", pages.Select(Texts));
            Assert.Contains("one of these ways, the first that is true:", text);
            Assert.Matches(@"to step 70 Step name 70, page \d", text);
            Assert.Matches(@"from step 1 by T7, page 1", text);
            Assert.Matches(@"and from T\d+, T\d+, T\d+", text);

            var parallel = Sequence("S1>T1 T1>B1 " + string.Join(" ", ways.Select(n => $"B1>S{n * 10} S{n * 10}>B2")) + " B2>T2 T2>S1!", "B1:SimBegin B2:SimEnd");
            text = string.Join("\n", Check(parallel, Draw(parallel)).Select(Texts));
            Assert.Contains("all of these at the same time:", text);
            Assert.Contains("where the parallel paths end", text);
            Assert.Contains("the parallel paths end here: all of these steps must be active", text);
        }

        [Fact]
        public void Paths_of_one_branch_may_end_at_different_places()
        {
            // the first two meet early, the third only later
            var nested = Sequence("S1>B1 B1>T1 B1>T2 B1>T3 T1>B2 T2>B2 B2>S2 S2>T4 T4>B3 T3>B3 B3>S3 S3>T5 T5>S1!", "B1:AltBegin B2:AltEnd B3:AltEnd");
            Assert.DoesNotContain("page", Texts(Check(nested, Draw(nested)).Single()).Replace("page 1", ""));
            Check(nested, new List<string> { Chart(nested) });                                    // bug 189: the app's chart let all three meet at one place
            // the first and the third meet, the second goes elsewhere: no line may cross, so the place is named
            var crossed = Sequence("S1>B1 B1>T1 B1>T2 B1>T3 T1>B2 T3>B2 B2>S2 S2>T4 T4>B3 T2>B3 B3>S3 S3>T5 T5>S1!", "B1:AltBegin B2:AltEnd B3:AltEnd");
            Assert.Contains("to step 3 Step name 3", string.Join("\n", Check(crossed, Draw(crossed)).Select(Texts)));
            // without branch elements
            var plain = Sequence("S1>T1 S1>T2 T1>S2 T2>S3 S2>T3 S3>T4 T3>S4 T4>S4 S4>T5 T5>S1!");
            Check(plain, Draw(plain));
            Check(crossed, new List<string> { Chart(crossed) });
            Check(plain, new List<string> { Chart(plain) });
        }

        [Fact]
        public void Faults_are_marked_and_not_only_by_a_colour()
        {
            var q = Sequence("S1>T1 T1>S2 S4>T3 T3>S1!");
            q.Steps.Add(new GraphStep { Number = 7 });
            q.Transitions.Add(new GraphTransition { Number = 9 });
            var w = Words(q);
            w.When["T1"] = (ConditionPart.One("never true: a fixed FALSE"), true);
            var pages = Check(q, Draw(q, w));
            var text = string.Join("\n", pages.Select(Texts));
            Assert.Contains("never true: a fixed FALSE", text);
            Assert.Contains("no transition follows: once active it", text);
            Assert.Contains("no transition leads to it: it never becomes active", text);
            Assert.Contains("no step before it", text);
            Assert.Contains("no step follows", text);
            Assert.True(Regex.Matches(string.Concat(pages), "class=\"x\"").Count >= 6);
        }

        [Fact]
        public void Made_up_sequences_of_any_shape_keep_their_connections()
        {
            for (var seed = 1; seed <= 60; seed++)
            {
                var any = new Random(seed);
                int s = 1, t = 0, b = 0;
                var links = new List<string>();
                var branches = new List<string>();
                // from a step on; gives the last transition, or null after a jump
                string? Path(string from, int depth)
                {
                    var step = from;
                    for (var n = any.Next(1, 5); ; n--)
                    {
                        var kind = depth > 2 ? 0 : any.Next(5);
                        if (kind == 1)
                        {
                            string begin = "B" + ++b, end = "B" + ++b;
                            branches.Add(begin + ":AltBegin"); branches.Add(end + ":AltEnd");
                            links.Add(step + ">" + begin);
                            var open = 0;
                            for (var w = any.Next(2, 5); w > 0; w--)
                            {
                                var way = "T" + ++t;
                                links.Add(begin + ">" + way);
                                if (any.Next(4) == 0) { links.Add(way + ">S1!"); continue; }
                                if (any.Next(3) > 0) { links.Add(way + ">S" + ++s); way = Path("S" + s, depth + 1); }
                                if (way != null) { links.Add(way + ">" + end); open++; }
                            }
                            if (open == 0) { branches.RemoveAt(branches.FindIndex(x => x.StartsWith(end + ":"))); return null; }
                            links.Add(end + ">S" + ++s);
                        }
                        else
                        {
                            var next = "T" + ++t;
                            links.Add(step + ">" + next);
                            if (kind == 2)
                            {
                                string begin = "B" + ++b, end = "B" + ++b;
                                branches.Add(begin + ":SimBegin"); branches.Add(end + ":SimEnd");
                                links.Add(next + ">" + begin);
                                for (var w = any.Next(2, 5); w > 0; w--) { links.Add(begin + ">S" + ++s); links.Add("S" + s + ">" + end); }
                                next = "T" + ++t;
                                links.Add(end + ">" + next);
                            }
                            if (n <= 0) return next;
                            links.Add(next + ">S" + ++s);
                        }
                        step = "S" + s;
                    }
                }
                var last = Path("S1", 0);
                if (last != null) links.Add(last + (seed % 2 == 0 ? ">S1!" : ">END"));
                var q = Sequence(string.Join(" ", links), string.Join(" ", branches));
                Check(q, Draw(q, Words(q, seed % 9)));
                Check(q, new List<string> { Chart(q) });
            }
        }

        [Fact]
        public void Text_is_measured_wrapped_without_loss_and_escaped()
        {
            Assert.Equal(13 * (.667f + .557f), SequenceDrawing.Width("A1", 13, false), 3);
            Assert.True(SequenceDrawing.Width("Übergröße", 13, true) > SequenceDrawing.Width("Übergröße", 13, false));
            foreach (var text in new[] { "“Cylinder forward” (\"DB_ACTIONS\".A_QM5_MB11) AND NOT “äöü ß”", "OneVeryLongNameWithoutAnyBlankOrOtherPlaceToBreakItInTwo", "W", "漢字 and more" })
                foreach (var width in new[] { 5f, 60f, 140f })
                {
                    var lines = SequenceDrawing.Wrap(text, 13, false, width);
                    Assert.Equal(text.Replace(" ", ""), string.Concat(lines).Replace(" ", ""));
                    if (width > 20) Assert.All(lines, l => Assert.True(SequenceDrawing.Width(l, 13, false) <= width, l));
                }
            var q = Sequence("S1>T1 T1>S1!");
            var w = Words(q);
            w.When["T1"] = (ConditionPart.One("a < b & \"c\" > \u0001 ä"), false);
            q.Steps[0].Name = "<Größe>";
            var html = SequenceDrawing.Html("T & <x>", SequenceDrawing.Draw(q, w, "T & <x>", "", "", "", 1));
            Assert.Contains("a &lt; b &amp; \"c\" &gt;   ä", html.Replace("&gt; ä", "&gt;   ä"));
            Assert.Contains("&lt;Größe&gt;", html);
            Assert.DoesNotContain("<x>", html);
            Assert.DoesNotContain("http", html.Replace("http://www.w3.org/2000/svg", ""));
        }

        static ConditionPart P(string text, bool not = false) => new ConditionPart { Text = text, Not = not };
        static ConditionPart Box(string box, bool not, int more, params ConditionPart[] parts) => new ConditionPart { Box = box, Not = not, More = more, Parts = parts.ToList() };

        static (string first, string t1) Drawn(string links, string branches, ConditionPart part)
        {
            var q = Sequence(links, branches);
            var w = Words(q);
            w.When["T1"] = (part, false);
            var svg = Draw(q, w)[0];
            var from = svg.IndexOf("id=\"T1\"", StringComparison.Ordinal);
            return (svg, svg.Substring(from, svg.IndexOf("id=\"S", from, StringComparison.Ordinal) - from));
        }

        static List<(float x, float y, string css, string text)> Marks(string svg) => Regex.Matches(svg, "<text x=\"([^\"]*)\" y=\"([^\"]*)\"[^>]* class=\"([com])\">([^<]*)").Cast<Match>()
            .Select(m => (F(m.Groups[1].Value), F(m.Groups[2].Value), m.Groups[3].Value, System.Net.WebUtility.HtmlDecode(m.Groups[4].Value))).ToList();
        static List<(float x, float y, float w, float h)> Boxes(string svg) => Regex.Matches(svg, "<rect [^>]*class=\"b\"[^>]*>").Cast<Match>().Select(m =>
        {
            float A(string n) => F(Regex.Match(m.Value, " " + n + "=\"([^\"]*)\"").Groups[1].Value);
            return (A("x"), A("y"), A("width"), A("height"));
        }).ToList();
        static List<(float x, float y)> Circles(string svg) => Regex.Matches(svg, "<circle class=\"n\" cx=\"([^\"]*)\" cy=\"([^\"]*)\"").Cast<Match>().Select(m => (F(m.Groups[1].Value), F(m.Groups[2].Value))).ToList();

        [Fact]
        public void A_condition_is_drawn_as_FBD_boxes_with_the_signals_to_the_right()
        {
            var (page, t) = Drawn("S1>T1 T1>S2 S2>T2 T2>S1!", "", Box("&", false, 2, P("Part there"), P("Robot in area " + string.Concat(Enumerable.Repeat("of the long name ", 8)), true), Box("≥1", true, 0, P("a"), P("b"))));
            var texts = Marks(t);
            var there = texts.Single(x => x.text == "Part there");
            var robot = texts.Single(x => x.text.StartsWith("Robot in area"));
            Assert.Equal(there.x, robot.x);
            Assert.Equal(there.x, texts[texts.IndexOf(robot) + 1].x);                                        // a long one goes on below its own beginning
            Assert.Equal(there.x, texts.Single(x => x.text == "+ 2 more signals").x);
            Assert.Equal(new[] { "≥1", "&" }, texts.Where(x => x.css == "o").Select(x => x.text));
            var boxes = Boxes(t);
            Assert.Equal(2, boxes.Count);
            var (inner, outer) = (boxes[0], boxes[1]);
            Assert.True(inner.x > outer.x + outer.w && inner.y >= outer.y && inner.y + inner.h <= outer.y + outer.h);
            var circles = Circles(t);
            Assert.Equal(2, circles.Count);
            Assert.All(circles, c => Assert.Equal(outer.x + outer.w + 3.5f, c.x, 1));                         // both stand at the outer box: one signal, one group
            Assert.InRange(circles[0].y, robot.y - 10, robot.y);
            Assert.InRange(circles[1].y, inner.y, inner.y + inner.h);
            Assert.True(texts.Single(x => x.text == "a").x > there.x);
            Assert.Contains("&amp;: all of these signals are needed.  ≥1: one of them is enough.  Small circle: NOT.", page);
        }

        [Fact]
        public void One_signal_has_no_box_and_an_inverted_condition_has_its_circle_at_the_transition()
        {
            const string links = "S1>T1 T1>S2 S2>T2 T2>S1!";
            var (page, one) = Drawn(links, "", P("Part there"));
            Assert.Empty(Boxes(one));
            Assert.Empty(Circles(one));
            Assert.DoesNotContain("Small circle", page);                                                      // nothing to explain
            var (_, not) = Drawn(links, "", P("Part there", true));
            Assert.Empty(Boxes(not));
            Assert.True(Assert.Single(Circles(not)).x < Marks(not).Single(x => x.text == "Part there").x);
            var (odd, all) = Drawn(links, "", Box("X", true, 0, P("a"), P("b")));
            Assert.True(Assert.Single(Circles(all)).x < Assert.Single(Boxes(all)).x);
            Assert.Contains("X: an odd number of them.", odd);
        }

        [Fact]
        public void One_step_longer_than_a_page_is_made_smaller_and_not_cut_off()
        {
            var q = Sequence("S1>T1 T1>S2 S2>T2 T2>S1!");
            var pages = SequenceDrawing.Draw(q, Words(q, 700), "Seq", "", "", "", 1);
            Assert.Contains(pages, p => p.height > SequenceDrawing.PageH);
            foreach (var (svg, height) in pages) Assert.All(Regex.Matches(svg, @"<text x=""\S+"" y=""(\S+)""").Cast<Match>(), m => Assert.True(F(m.Groups[1].Value) <= height));
            Check(q, pages.Select(p => p.svg).ToList());
        }
    }
}
