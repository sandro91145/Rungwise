using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcpBridge.Tia;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class GraphReadTests
    {
        // the shape of a V20 GRAPH export, cut down (names made up)
        const string Graph = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Document><SW.Blocks.FB ID=""0""><AttributeList><Name>Sequence_A</Name></AttributeList><ObjectList>
<SW.Blocks.CompileUnit ID=""1"" CompositionName=""CompileUnits""><AttributeList><NetworkSource>
<Graph xmlns=""http://www.siemens.com/automation/Openness/SW/NetworkSource/Graph/v5""><PreOperations /><Sequence><Title /><Comment />
<Steps>
  <Step Number=""1"" Init=""true"" Name=""Home"" MaximumStepTime=""T#10S"" WarningTime=""T#7S""><Actions /></Step>
  <Step Number=""2"" Init=""false"" Name=""Close gripper""><Actions /></Step>
</Steps>
<Transitions>
  <Transition IsMissing=""false"" Name=""Start"" Number=""1"" ProgrammingLanguage=""FBD"" />
  <Transition IsMissing=""false"" Name=""Gripper closed"" Number=""2"" ProgrammingLanguage=""FBD"" />
</Transitions>
<Branches /><Connections /></Sequence><PostOperations /></Graph>
</NetworkSource><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>
</ObjectList></SW.Blocks.FB></Document>";

        static Dictionary<string, object> Read(string content) => new Dictionary<string, object>
        {
            ["name"] = "Sequence_A", ["language"] = "GRAPH", ["format"] = "xml", ["content"] = content,
        };

        [Fact]
        public void A_big_graph_block_comes_as_its_steps_and_transitions()
        {
            // seen on V20: a 33-step sequence came back whole, 248 KB, more than the client takes in one answer
            var big = Graph.Replace("<Title />", "<Title />" + new string(' ', PlcOps.MaxReadXmlChars));
            var r = PlcOps.Capped(Read(big), whole: false);
            Assert.False(r.ContainsKey("content"));
            Assert.Equal(new[] { "1 Home", "2 Close gripper" }, Rows(r, "steps").Select(s => (string)s["step"]));
            Assert.True((bool)Rows(r, "steps")[0]["initial"]);
            Assert.Equal(new[] { "1 Start", "2 Gripper closed" }, Rows(r, "transitions").Select(t => (string)t["transition"]));
            Assert.Contains("whole=true", (string)r["content_left_out"]);
        }

        static List<Dictionary<string, object>> Rows(Dictionary<string, object> r, string key) => ((List<object>)r[key]).Cast<Dictionary<string, object>>().ToList();

        [Fact]
        public void A_big_graph_block_shows_actions_conditions_branches_and_the_jump_back()
        {
            // reviewer, 2026-12-14: "show all of it"; a big sequence came back as the names of its steps and transitions only
            var xml = File.ReadAllText(Path.Combine(System.AppContext.BaseDirectory, "Fixtures", "Synthetic", "Tank_Sequence_GRAPH.xml"));
            var r = PlcOps.Capped(Read(xml + new string(' ', PlcOps.MaxReadXmlChars)), whole: false);
            var steps = Rows(r, "steps").ToDictionary(s => (string)s["step"]);
            var transitions = Rows(r, "transitions").ToDictionary(t => (string)t["transition"]);
            Assert.Equal(new[] { "1 Start_Fill", "2 Start_Drain" }, (List<string>)steps["1 Init"]["next"]);                  // alternative branch
            Assert.Equal(new[] { "S \"Valve_In\"", "D \"Fill_Timeout\", T#30S" }, (List<string>)steps["2 Fill"]["actions"]);
            Assert.Equal(new[] { "\"Tank_Lid_Closed\"" }, (List<string>)steps["2 Fill"]["interlock_uses"]);
            Assert.Equal("N \"Valve_Out\" (only while the interlock is fulfilled)", ((List<string>)steps["3 Drain"]["actions"]).Single());
            Assert.Equal("S1 N \"Pump\"", ((List<string>)steps["4 Heat"]["actions"])[1]);                                     // an event
            Assert.Equal(new[] { "\"Overtemperature\"" }, (List<string>)steps["4 Heat"]["supervision_uses"]);
            Assert.False(steps["1 Init"].ContainsKey("supervision_uses"));                                                    // an empty supervision is not one
            Assert.Equal(new[] { "\"Level_Low\"" }, (List<string>)transitions["4 Empty"]["uses"]);
            Assert.Equal(new[] { "4 Heat" }, (List<string>)transitions["4 Empty"]["to"]);                                     // through the end of the alternative branch
            Assert.Equal(new[] { "5 Stir", "6 Cool" }, (List<string>)transitions["5 Hot"]["to"]);                             // simultaneous branch
            Assert.Equal(new[] { "6 Done" }, (List<string>)steps["5 Stir"]["next"]);
            Assert.Equal(new[] { "1 Init (jump)" }, (List<string>)transitions["6 Done"]["to"]);
        }

        /// <summary>A GRAPH export with its sequence replaced by 110 steps in a ring, each condition using this many tags.</summary>
        internal static string With110Steps(string xml, int tags, int nameLength)
        {
            // V20, a second real project (2026-12-14): sequences of 110 and 115 steps still came back as names only
            const int n = 110;
            var name = new string('x', nameLength);
            var steps = string.Concat(Enumerable.Range(1, n).Select(i => "<Step Number=\"" + i + "\" Init=\"" + (i == 1 ? "true" : "false") + "\" Name=\"" + name + i +
                "\"><Actions><Action Qualifier=\"N\"><Token Text=\"&quot;DB_ACTIONS&quot;." + name + i + "\" /></Action></Actions></Step>"));
            var transitions = string.Concat(Enumerable.Range(1, n).Select(i => "<Transition IsMissing=\"false\" Name=\"" + name + i + "\" Number=\"" + i + "\" ProgrammingLanguage=\"LAD\"><FlgNet><Parts>" +
                string.Concat(Enumerable.Range(1, tags).Select(k => "<Access UId=\"2" + k + "\" Scope=\"GlobalVariable\"><Symbol><Component Name=\"Signal_" + i + "_" + k + "\" /></Symbol></Access>")) +
                "</Parts><Wires /></FlgNet></Transition>"));
            string Node(string kind, int i) => "<" + kind + "Ref Number=\"" + i + "\" />";
            var connections = string.Concat(Enumerable.Range(1, n).Select(i =>
                "<Connection><NodeFrom>" + Node("Step", i) + "</NodeFrom><NodeTo>" + Node("Transition", i) + "</NodeTo><LinkType>Direct</LinkType></Connection>" +
                "<Connection><NodeFrom>" + Node("Transition", i) + "</NodeFrom><NodeTo>" + Node("Step", i % n + 1) + "</NodeTo><LinkType>" + (i == n ? "Jump" : "Direct") + "</LinkType></Connection>"));
            return System.Text.RegularExpressions.Regex.Replace(xml, "(?s)<Steps>.*(<Connections />|</Connections>)",
                "<Steps>" + steps + "</Steps><Transitions>" + transitions + "</Transitions><Branches /><Connections>" + connections + "</Connections>");
        }

        static string Joined(object value) => value is List<string> list ? string.Join("; ", list) : (string)value;

        [Theory]
        [InlineData(3, 30, 0)]        // everything fits, as lists
        [InlineData(20, 30, 1)]       // conditions with many tags: shortened
        [InlineData(3, 62, 2)]       // long names: the conditions go, the rest stays
        public void A_sequence_of_110_steps_keeps_as_much_as_fits(int tags, int nameLength, int shortened)
        {
            const int n = 110;
            var name = new string('x', nameLength);
            var r = PlcOps.Capped(Read(With110Steps(Graph, tags, nameLength)), whole: false);
            Assert.True(Mcp.McpServer.AnswerChars(r) < PlcOps.MaxGraphChars + 1000);
            if (shortened == 0)
            {
                Assert.False(r.ContainsKey("steps_note"));
                Assert.Equal(new List<string> { "\"Signal_7_1\"", "\"Signal_7_2\"", "\"Signal_7_3\"" }, Rows(r, "transitions")[6]["uses"]);   // compact answers: the list itself fits (2026-12-22)
            }
            else if (shortened == 1)
            {
                Assert.StartsWith("Of long conditions only the first ", (string)r["steps_note"]);
                Assert.Matches("^\"Signal_7_1\"; \"Signal_7_2\".*; and \\d+ more$", (string)Rows(r, "transitions")[6]["uses"]);
            }
            else Assert.StartsWith("Too long with everything. Left out: conditions of the transitions", (string)r["steps_note"]);
            if (shortened == 0) Assert.Equal(new List<string> { "N \"DB_ACTIONS\"." + name + "7" }, Rows(r, "steps")[6]["actions"]);
            if (shortened == 1) Assert.Equal("N \"DB_ACTIONS\"." + name + "7", Rows(r, "steps")[6]["actions"]);
            Assert.Equal("1 " + name + "1 (jump)", Joined(Rows(r, "transitions")[n - 1]["to"]));   // a list when everything fits (compact answers)
        }

        /// <summary>The same sequence as Tank_Sequence_GRAPH.xml, imported into TIA Portal V20, compiled without errors and exported again (2026-12-14).</summary>
        static string V20Export() => File.ReadAllText(Path.Combine(System.AppContext.BaseDirectory, "Fixtures", "Synthetic", "Tank_Sequence_V20_export.xml"));

        [Fact]
        public void A_sequence_exported_by_V20_reads_the_same_as_the_one_it_was_made_from()
        {
            var made = PlcOps.Capped(Read(File.ReadAllText(Path.Combine(System.AppContext.BaseDirectory, "Fixtures", "Synthetic", "Tank_Sequence_GRAPH.xml")) + new string(' ', PlcOps.MaxReadXmlChars)), whole: false);
            var exported = PlcOps.Capped(Read(V20Export() + new string(' ', PlcOps.MaxReadXmlChars)), whole: false);
            string Json(object o) => System.Text.Json.JsonSerializer.Serialize(o);
            foreach (var key in new[] { "steps", "transitions" })
                Assert.Equal(Rows(made, key).Select(Json).OrderBy(t => t), Rows(exported, key).Select(Json).OrderBy(t => t));
        }

        [Fact]
        public void The_compare_shows_a_changed_action_supervision_and_condition_of_a_V20_sequence()
        {
            string Once(string text, string old, string now)
            {
                var i = text.IndexOf(old, System.StringComparison.Ordinal);
                Assert.True(i >= 0, old);
                return text.Substring(0, i) + now + text.Substring(i + old.Length);
            }
            var after = Once(V20Export(), "&quot;Mixer&quot;", "&quot;Fan&quot;");         // action of step 5
            after = Once(after, "T#30S", "T#45S");                                         // delay of an action of step 2
            after = Once(after, "Name=\"Overtemperature\"", "Name=\"Level_High\"");        // supervision of step 4
            after = Once(after, "Name=\"Temp_OK\"", "Name=\"Cycle_Done\"");                // condition of transition 5
            var diff = Viewer.BlockDiff.Compare(Viewer.SimaticMl.Parse(V20Export()), Viewer.SimaticMl.Parse(after));
            // and the drawing of the whole sequence, which shows them too
            Assert.Equal(new[] { "Changed CHART1", "Changed S2", "Changed S4", "Changed S5", "Changed T5" },
                         diff.Parts.Where(p => p.Kind != Viewer.DiffKind.Same).Select(p => p.Kind + " " + p.NewKey).OrderBy(t => t, System.StringComparer.Ordinal));
        }

        [Fact]
        public void A_small_graph_block_or_whole_true_comes_whole()
        {
            Assert.Equal(Graph, PlcOps.Capped(Read(Graph), whole: false)["content"]);
            var big = Graph + new string(' ', PlcOps.MaxReadXmlChars);
            Assert.Equal(big, PlcOps.Capped(Read(big), whole: true)["content"]);
        }
    }
}
