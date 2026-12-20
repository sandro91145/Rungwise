using System;
using System.IO;
using System.Linq;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class GraphTests
    {
        static BlockDocument Load(string folder, string name) =>
            SimaticMl.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", folder, name + ".xml")));

        static BlockDocument Tank() => Load("Synthetic", "Tank_Sequence_GRAPH");

        [Fact]
        public void Real_graph_export_is_parsed()
        {
            var b = Load("SimaticML", "StateMachine");
            Assert.NotNull(b.Graph);
            Assert.Empty(b.Networks);
            var seq = Assert.Single(b.Graph.Sequences);
            Assert.Equal(new[] { 1, 2 }, seq.Steps.Select(s => s.Number));
            Assert.True(seq.Steps[0].Init);
            Assert.Equal("T#10S", seq.Steps[0].MaximumStepTime);
            Assert.Equal(new[] { "Trans1", "Trans2" }, seq.Transitions.Select(t => t.Name));
            Assert.Contains(seq.Connections, c => c.Jump && c.From.Key == "T2" && c.To.Key == "S1");
            Assert.Contains("\"InputValues_DB\".InputsDigital", seq.Transitions[0].Condition.Graph.Operands.Values.Single().Text);
        }

        [Fact]
        public void Steps_actions_branches_and_connections_are_parsed()
        {
            var seq = Tank().Graph.Sequences.Single();
            Assert.Equal(6, seq.Steps.Count);
            Assert.Equal(6, seq.Transitions.Count);
            Assert.Equal(new[] { "AltBegin", "AltEnd", "SimBegin", "SimEnd" }, seq.Branches.Select(b => b.Type));
            var fill = seq.Steps.Single(s => s.Name == "Fill");
            Assert.Equal(new[] { "S", "D" }, fill.Actions.Select(a => a.Qualifier));
            Assert.Equal("\"Fill_Timeout\", T#30S", fill.Actions[1].Text);
            var drain = seq.Steps.Single(s => s.Name == "Drain");
            Assert.True(drain.Actions.Single().Interlock);
            Assert.Equal("S1", seq.Steps.Single(s => s.Name == "Heat").Actions[1].Event);
            Assert.Contains(seq.Connections, c => c.From.Key == "B1" && c.From.Port == 1 && c.To.Key == "T2");
        }

        [Fact]
        public void Viewer_shows_chart_steps_and_transitions_as_foldable_sections()
        {
            var view = new BlockView(Tank());
            var headers = view.Parts.Skip(1).Select(p => p.Items.OfType<TextPrim>().First().Text).ToList();
            Assert.Equal("Sequence", headers[0]);
            Assert.Equal(13, headers.Count); // chart + 6 steps + 6 transitions (empty permanent instructions are skipped)
            Assert.Contains("Step S1:  Init  (initial step)", headers);
            Assert.Contains("Transition T4:  Empty", headers);
            Assert.All(view.Parts.Skip(1), p => Assert.Equal("GRAPH", p.Kind));

            var chart = view.Parts[1].Items.OfType<TextPrim>().ToList();
            float X(string text) => chart.First(t => t.Text == text).X;
            float Y(string text) => chart.First(t => t.Text == text).Y;
            Assert.True(X("S3") > X("S2") + 100);          // alternative branch: side by side
            Assert.Equal(Y("S2"), Y("S3"));
            Assert.True(X("S6") > X("S5") + 100);          // simultaneous branch
            Assert.True(Y("S4") > Y("S2"));                // after the branches rejoin
            Assert.Equal(X("S1"), X("S4"));                // the main line continues under the first column
            Assert.Contains(chart, t => t.Text == "→ S1"); // jump back
            Assert.Contains(chart, t => t.Text == "C N");      // interlocked action
            Assert.Contains(chart, t => t.Text == "S1 N");     // action with event
            // simultaneous branch: double lines
            var lines = view.Parts[1].Items.OfType<LinePrim>().Where(l => l.Y1 == l.Y2 && l.X2 - l.X1 > 100).ToList();
            Assert.Contains(lines, a => lines.Any(b => b != a && Math.Abs(b.Y1 - a.Y1 - 4) < 0.1 && b.X1 == a.X1));
        }

        [Fact]
        public void Cross_references_cover_actions_and_conditions()
        {
            var u = CrossReference.FromBlock(Tank());
            var valveIn = u.Where(x => x.Operand == "\"Valve_In\"").ToList();
            Assert.Equal(2, valveIn.Count);                                   // S in Fill, R in Cool
            Assert.All(valveIn, x => Assert.Equal("W", x.Access));
            Assert.Contains(valveIn, x => x.Where == "step S2 (Fill)" && x.Context == "GRAPH action S");
            var start = u.Single(x => x.Operand == "\"Start\"");
            Assert.Equal("R", start.Access);
            Assert.Equal("transition T1 (Start_Fill)", start.Where);
            Assert.Equal(start.Place, start.NetworkTitle); // shown once: callers must not append the title to a GRAPH place
            Assert.Contains(u, x => x.Operand == "\"Tank_Lid_Closed\"" && x.Where == "step S2 (Fill)");   // interlock
            Assert.Contains(u, x => x.Operand == "\"Overtemperature\"" && x.Where == "step S4 (Heat)");  // supervision
            Assert.DoesNotContain(u, x => x.Operand == "T#30S");

            // the network number points at the viewer section, so double-click jumps to the right place
            var sections = GraphLayout.Sections(Tank());
            Assert.Equal("transition T1 (Start_Fill)", sections[start.Network - 1].Place);
        }
    
        [Fact]
        public void Cross_references_read_actions_that_are_exported_as_text()
        {
            // seen on V20: all 448 actions with a global operand in the real project's 20 sequences were text tokens, no Access,
            // "DB".member or "DB".a := "Other".b; tia_find_references missed every one of them
            var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Synthetic", "Tank_Sequence_GRAPH.xml"))
                .Replace("<Action Qualifier=\"N\"><Access Scope=\"GlobalVariable\"><Symbol><Component Name=\"Heater\" /></Symbol></Access></Action>",
                         "<Action Qualifier=\"N\"><Token Text=\"&quot;DB_Steps&quot;.\" /><Token Text=\"&quot;Heat on&quot;\" /><Token Text=\"&#xA;\" /></Action>")
                .Replace("<Action Qualifier=\"N\"><Access Scope=\"GlobalVariable\"><Symbol><Component Name=\"Mixer\" /></Symbol></Access></Action>",
                         "<Action Qualifier=\"N\"><Token Text=\"&quot;DB_Batch@AddOn&quot;.Recipe.Id:= &quot;DB_Orders&quot;.Next.Id\" /><Token Text=\"&#xA;\" /></Action>");
            var u = CrossReference.FromBlock(SimaticMl.Parse(xml));

            var heat = u.Single(x => x.Operand == "\"DB_Steps\".\"Heat on\"");
            Assert.Equal("W", heat.Access);
            Assert.Equal("step S4 (Heat)", heat.Where);
            Assert.Equal("GRAPH action N", heat.Context);
            Assert.Equal("W", u.Single(x => x.Operand == "\"DB_Batch@AddOn\".Recipe.Id").Access);
            Assert.Equal("R", u.Single(x => x.Operand == "\"DB_Orders\".Next.Id").Access);
            Assert.Equal("step S5 (Stir)", u.Single(x => x.Operand == "\"DB_Orders\".Next.Id").Where);
            Assert.Single(CrossReference.Search(u, "DB_Orders"));
        }

        // ------------------------------------------------------------- single step view (navigation)

        [Fact]
        public void Transitions_after_a_step_follow_branches()
        {
            var seq = Tank().Graph.Sequences.Single();
            Assert.Equal(new[] { 1, 2 }, GraphLayout.TransitionsAfter(seq, 1).Select(t => t.Number));   // alternative branch
            Assert.Equal(new[] { 3 }, GraphLayout.TransitionsAfter(seq, 2).Select(t => t.Number));
            Assert.Equal(new[] { 6 }, GraphLayout.TransitionsAfter(seq, 5).Select(t => t.Number));      // through the simultaneous end
        }

        [Fact]
        public void A_transition_belongs_to_the_step_before_it()
        {
            var seq = Tank().Graph.Sequences.Single();
            Assert.Equal(1, GraphLayout.StepBefore(seq, 2).Number);
            Assert.Equal(3, GraphLayout.StepBefore(seq, 4).Number);
            Assert.Contains(GraphLayout.StepBefore(seq, 6).Number, new[] { 5, 6 });
        }

        [Fact]
        public void Navigation_chart_has_a_clickable_box_for_every_step_and_transition()
        {
            var seq = Tank().Graph.Sequences.Single();
            var hits = new System.Collections.Generic.List<GraphHit>();
            var chart = GraphLayout.NavigationChart(seq, hits);
            foreach (var s in seq.Steps) Assert.Contains(hits, h => h.Key == "S" + s.Number);
            foreach (var t in seq.Transitions) Assert.Contains(hits, h => h.Key == "T" + t.Number);
            Assert.True(chart.Width < 400, "the navigation chart stays narrow: " + chart.Width);
            // the hit boxes do not overlap
            var steps = hits.Where(h => h.Key[0] == 'S').ToList();
            Assert.All(steps, a => Assert.DoesNotContain(steps, b => b != a && a.Contains(b.X + 1, b.Y + 1)));
        }

        [Fact]
        public void Clicking_a_step_shows_the_step_and_its_transitions()
        {
            var block = Tank();
            var parts = GraphLayout.SelectionView(block, "S1");
            Assert.Equal(3, parts.Count);   // step S1 + T1 + T2
            Assert.Contains(parts[0].Items.OfType<TextPrim>(), t => t.Text.StartsWith("Step S1"));
            Assert.Contains(parts[1].Items.OfType<TextPrim>(), t => t.Text.StartsWith("Transition T1"));
            Assert.Contains(parts[2].Items.OfType<TextPrim>(), t => t.Text.StartsWith("Transition T2"));
            Assert.Contains(parts[1].Items.OfType<TextPrim>(), t => t.Text.Contains("Start"));   // the condition is drawn
        }

        [Fact]
        public void Clicking_a_transition_shows_its_step_too()
        {
            var parts = GraphLayout.SelectionView(Tank(), "T3");
            Assert.Contains(parts[0].Items.OfType<TextPrim>(), t => t.Text.StartsWith("Step S2"));
            Assert.Contains(parts.Skip(1).SelectMany(p => p.Items.OfType<TextPrim>()), t => t.Text.StartsWith("Transition T3"));
        }

        [Fact]
        public void A_transition_selection_marks_its_step_and_sibling_transitions()
        {
            Assert.Equal(new[] { "S1", "T1", "T2" }, GraphLayout.SelectionKeys(Tank(), "T2").OrderBy(k => k));
        }

        [Fact]
        public void Sections_have_navigation_keys()
        {
            var keys = GraphLayout.Sections(Tank()).Select(s => s.Key).ToList();
            Assert.Contains("CHART1", keys);
            Assert.Contains("S4", keys);
            Assert.Contains("T6", keys);
        }

        [Fact]
        public void Steps_with_supervision_are_listed_as_alarms()
        {
            Assert.Equal(new[] { 4 }, GraphLayout.SupervisedSteps(Tank()).Select(s => s.Number));
        }
}
}
