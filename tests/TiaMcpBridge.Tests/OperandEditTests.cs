using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Backlog item 57: one operand, constant or contact of a LAD/FBD network changed, everything else character for character as before.</summary>
    public class OperandEditTests : IDisposable
    {
        readonly string workDir;
        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", name + ".xml"));

        public OperandEditTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            Staging.Root = Path.Combine(workDir, "staging");
            XrefIndex.Root = Path.Combine(workDir, "xref");
            Staging.Forced = false;
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            ChangeLog.FilePath = null;
            XrefIndex.Root = null;
            try { Directory.Delete(workDir, true); } catch { }
        }

        // two contacts in series and a coil; a timer; #run read twice; an AND with a word box; a comparison
        const string Ns = "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5";
        static string Tag(int uid, params string[] names) => "    <Access Scope=\"GlobalVariable\" UId=\"" + uid + "\">\n      <Symbol>\n" + string.Concat(names.Select(n => "        <Component Name=\"" + n + "\" />\n")) + "      </Symbol>\n    </Access>\n";
        static string Local(int uid, string name) => Tag(uid, name).Replace("GlobalVariable", "LocalVariable");
        static string Typed(int uid, string value) => "    <Access Scope=\"TypedConstant\" UId=\"" + uid + "\">\n      <Constant>\n        <ConstantValue>" + value + "</ConstantValue>\n      </Constant>\n    </Access>\n";
        static string Literal(int uid, string type, string value) => "    <Access Scope=\"LiteralConstant\" UId=\"" + uid + "\">\n      <Constant>\n        <ConstantType>" + type + "</ConstantType>\n        <ConstantValue>" + value + "</ConstantValue>\n      </Constant>\n    </Access>\n";
        static string Wire(int uid, string a, string b)
        {
            string End(string e) => e == "rail" ? "<Powerrail />" : e.Contains(".") ? "<NameCon UId=\"" + e.Split('.')[0] + "\" Name=\"" + e.Split('.')[1] + "\" />" : "<IdentCon UId=\"" + e + "\" />";
            return "    <Wire UId=\"" + uid + "\">\n      " + End(a) + "\n      " + End(b) + "\n    </Wire>\n";
        }
        static string Unit(int id, string language, string parts, string wires) =>
            "      <SW.Blocks.CompileUnit ID=\"" + id + "\" CompositionName=\"CompileUnits\">\n        <AttributeList>\n          <NetworkSource><FlgNet xmlns=\"" + Ns + "\">\n  <Parts>\n" + parts + "  </Parts>\n  <Wires>\n" + wires +
            "  </Wires>\n</FlgNet></NetworkSource>\n          <ProgrammingLanguage>" + language + "</ProgrammingLanguage>\n        </AttributeList>\n      </SW.Blocks.CompileUnit>\n";

        static readonly string Block =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Document>\n  <SW.Blocks.FB ID=\"0\">\n    <AttributeList>\n      <Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\">\n" +
            "  <Section Name=\"Input\">\n    <Member Name=\"start\" Datatype=\"Bool\" />\n    <Member Name=\"level\" Datatype=\"Int\" />\n    <Member Name=\"mask\" Datatype=\"Word\" />\n  </Section>\n" +
            "  <Section Name=\"Static\">\n    <Member Name=\"run\" Datatype=\"Bool\" />\n    <Member Name=\"timer\" Datatype=\"TON_TIME\" />\n    <Member Name=\"motor\" Datatype=\"&quot;UDT_Motor&quot;\" />\n    <Member Name=\"set\" Datatype=\"Struct\">\n      <Member Name=\"on\" Datatype=\"Bool\" />\n    </Member>\n" +
            "    <Member Name=\"list\" Datatype=\"Array[0..9] of Bool\" />\n    <Member Name=\"i\" Datatype=\"Int\" />\n    <Member Name=\"wait\" Datatype=\"Time\" />\n  </Section>\n" +
            "  <Section Name=\"Constant\">\n    <Member Name=\"MAX\" Datatype=\"Int\">\n      <StartValue>9</StartValue>\n    </Member>\n  </Section>\n</Sections></Interface>\n" +
            "      <Name>ZZ_Op</Name>\n      <Number>1</Number>\n      <ProgrammingLanguage>LAD</ProgrammingLanguage>\n    </AttributeList>\n    <ObjectList>\n" +
            // 1: "Sensor_A" --] [-- "Door" --]/[-- ( "Motor" )
            Unit(1, "LAD", Tag(21, "Sensor_A") + Tag(22, "Door") + Tag(23, "Motor") + "    <Part Name=\"Contact\" UId=\"24\" />\n    <Part Name=\"Contact\" UId=\"25\">\n      <Negated Name=\"operand\" />\n    </Part>\n    <Part Name=\"Coil\" UId=\"26\" />\n",
                 Wire(27, "rail", "24.in") + Wire(28, "21", "24.operand") + Wire(29, "24.out", "25.in") + Wire(30, "22", "25.operand") + Wire(31, "25.out", "26.in") + Wire(32, "23", "26.operand")) +
            // 2: AND(#run, #run, "DB".bit) = #set.on
            Unit(2, "FBD", Local(21, "run") + Local(22, "run") + Tag(23, "Data", "bit") + Local(24, "set\" />\n        <Component Name=\"on") + "    <Part Name=\"A\" UId=\"25\">\n      <TemplateValue Name=\"Card\" Type=\"Cardinality\">3</TemplateValue>\n      <Negated Name=\"in2\" />\n    </Part>\n    <Part Name=\"Coil\" UId=\"26\" />\n",
                 Wire(27, "21", "25.in1") + Wire(28, "22", "25.in2") + Wire(29, "23", "25.in3") + Wire(30, "25.out", "26.in") + Wire(31, "24", "26.operand")) +
            // 3: TON PT T#2S; #level > 10
            Unit(3, "FBD", Typed(21, "T#2S") + Local(22, "level") + Literal(23, "Int", "10") + "    <Part Name=\"TON\" Version=\"1.0\" UId=\"24\">\n      <Instance Scope=\"LocalVariable\" UId=\"25\">\n        <Component Name=\"timer\" />\n      </Instance>\n    </Part>\n    <Part Name=\"Gt\" UId=\"26\" />\n",
                 Wire(27, "21", "24.PT") + Wire(28, "22", "26.in1") + Wire(29, "23", "26.in2")) +
            "    </ObjectList>\n  </SW.Blocks.FB>\n</Document>\n";

        static XElement M(string name, string type, params XElement[] inside) => new XElement("Member", new XAttribute("Name", name), new XAttribute("Datatype", type), inside);

        static readonly OperandEdit.Lookup Project = new OperandEdit.Lookup
        {
            Global = name =>
            {
                switch (name)
                {
                    case "Sensor_A": case "Sensor_B": case "Door": case "Motor": case "Motor_2": return new OperandEdit.Global { Kind = "tag", Type = "Bool" };
                    case "Speed": return new OperandEdit.Global { Kind = "tag", Type = "Real" };
                    case "Limit": return new OperandEdit.Global { Kind = "constant", Type = "Int" };
                    case "On": return new OperandEdit.Global { Kind = "constant", Type = "Bool" };
                    case "Data": return new OperandEdit.Global { Kind = "db", Members = new List<XElement> { M("bit", "Bool"), M("bits", "Array[1..4] of Bool"), M("motor", "\"UDT_Motor\"", new XElement("Sections", new XElement("Section", new XAttribute("Name", "None"), M("speed", "Int")))), M("t", "IEC_TIMER"), M("a.bit", "Bool"), M("name", "String[8]"), M("odd", "\"UDT_Gone\"", M("x", "Bool")) } };
                    case "Safe": return new OperandEdit.Global { Kind = "db", Safety = true, Members = new List<XElement> { M("bit", "Bool") } };
                    case "Locked": return new OperandEdit.Global { Kind = "db", Unread = "the DB is protected" };
                    default: return null;
                }
            },
            TypeMembers = name => name == "UDT_Motor" ? new List<XElement> { M("ready", "Bool"), M("speed", "Int") } : null,
        };

        static OperandEdit.Result Do(string xml, params JsonObject[] edits) => OperandEdit.Merge(xml, OperandEdit.ParseEdits(new JsonArray(edits)), Project);
        static JsonObject Op(int network, string old, string now, bool all = false) => new JsonObject { ["action"] = "operand", ["network"] = network, ["old"] = old, ["new"] = now, ["all"] = all };
        static JsonObject Not(int network, string old, bool all = false) => new JsonObject { ["action"] = "negate", ["network"] = network, ["old"] = old, ["all"] = all };
        static string Refused(Func<object> act)
        {
            var message = Assert.Throws<UserError>(act).Message;
            Assert.Contains("Nothing was changed.", message);
            return message;
        }

        [Theory]
        [InlineData(1, "\"Sensor_A\"", "\"Sensor_B\"", "\"Sensor_A\"", "\"Sensor_B\"")]
        [InlineData(1, "\"sensor_a\"", "#start", "\"Sensor_A\"", "#start")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".bits[ 2 ]", "\"Sensor_A\"", "\"Data\".bits[2]")]
        [InlineData(1, "\"Sensor_A\"", "#list[#i]", "\"Sensor_A\"", "#list[#i]")]
        [InlineData(1, "\"Sensor_A\"", "#mask.%X3", "\"Sensor_A\"", "#mask.%X3")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".motor.ready", "\"Sensor_A\"", "\"Data\".motor.ready")]
        [InlineData(1, "\"Motor\"", "\"Motor_2\"", "\"Motor\"", "\"Motor_2\"")]
        [InlineData(2, "\"Data\".bit", "#motor.ready", "\"Data\".bit", "#motor.ready")]
        [InlineData(2, "#set.on", "#start", "#set.on", "#start")]
        [InlineData(3, "t#2s", "T#3s", "T#2S", "T#3s")]
        [InlineData(3, "T#2S", "#wait", "T#2S", "#wait")]
        [InlineData(3, "10", "25", "10", "25")]
        [InlineData(3, "10", "#MAX", "10", "#MAX")]
        [InlineData(3, "10", "\"Limit\"", "10", "\"Limit\"")]
        [InlineData(3, "#level", "\"Data\".motor.speed", "#level", "\"Data\".motor.speed")]
        public void Only_the_named_place_changes(int network, string old, string now, string was, string shown)
        {
            foreach (var xml in new[] { Block, Block.Replace("\n", "\r\n"), Regex.Replace(Block, ">\n *<", "><") })
            {
                var after = Do(xml, Op(network, old, now));
                Assert.Empty(after.Notes);
                XDocument.Parse(after.Xml);
                // the text around the one element is the old one, character for character
                var head = 0;
                while (xml[head] == after.Xml[head]) head++;
                var tail = 0;
                while (xml[xml.Length - 1 - tail] == after.Xml[after.Xml.Length - 1 - tail] && tail < after.Xml.Length - head && tail < xml.Length - head) tail++;
                Assert.DoesNotContain("<Part ", xml.Substring(head, xml.Length - tail - head));
                Assert.True(Regex.Matches(xml.Substring(head, xml.Length - tail - head), "<Access ").Count <= 1);
                Assert.Equal(xml.Contains("\r\n"), after.Xml.Contains("\r\n"));
                Assert.False(xml.Contains("\r\n") && Regex.IsMatch(after.Xml, "[^\r]\n"));

                SimaticMlSame(xml, after.Xml, network, was, shown);
                // and back again it is the very first text, except how the old one was written
                if (was == old && !shown.StartsWith("T#")) Assert.Equal(xml, Do(after.Xml, Op(network, shown, old)).Xml);
            }
        }

        static void SimaticMlSame(string before, string after, int network, string was, string shown)
        {
            var a = SimaticMl.Parse(before);
            var b = SimaticMl.Parse(after);
            for (var n = 0; n < a.Networks.Count; n++)
                foreach (var o in a.Networks[n].Graph.Operands)
                    Assert.Equal(n == network - 1 && o.Value.Text == was ? shown : o.Value.Text, b.Networks[n].Graph.Operands[o.Key].Text);
        }

        [Fact]
        public void Constants_are_written_as_TIA_Portal_exports_them()
        {
            Assert.Contains("Scope=\"LocalConstant\" UId=\"23\">\n      <Constant Name=\"MAX\" />", Do(Block, Op(3, "10", "#max")).Xml.Replace("\"max\"", "\"MAX\""));
            Assert.Contains("Scope=\"GlobalConstant\" UId=\"23\">\n      <Constant Name=\"Limit\" />", Do(Block, Op(3, "10", "\"Limit\"")).Xml);
            Assert.Contains("<ConstantType>Int</ConstantType>\n        <ConstantValue>16#1F</ConstantValue>", Do(Block, Op(3, "10", "16#1F")).Xml);
            Assert.Contains("<Component Name=\"mask\" SliceAccessModifier=\"x3\" />", Do(Block, Op(1, "\"Door\"", "#mask.%X3")).Xml);
            // a constant takes the data type of the variable it replaces
            Assert.Contains("Scope=\"LiteralConstant\" UId=\"22\">\n      <Constant>\n        <ConstantType>Int</ConstantType>\n        <ConstantValue>5</ConstantValue>", Do(Block, Op(3, "#level", "5")).Xml);
        }

        [Fact]
        public void A_contact_or_an_input_turns_into_its_opposite_and_back()
        {
            var closed = Do(Block, Not(1, "\"Sensor_A\""));
            Assert.Equal(Block.Replace("<Part Name=\"Contact\" UId=\"24\" />", "<Part Name=\"Contact\" UId=\"24\">\n      <Negated Name=\"operand\" />\n    </Part>"), closed.Xml);
            Assert.Equal("network 1: \"Sensor_A\" at the normally open contact → normally closed", closed.Done.Single());
            Assert.Equal(Block, Do(closed.Xml, Not(1, "\"Sensor_A\"")).Xml);

            var open = Do(Block, Not(1, "\"Door\""));
            Assert.Contains("<Part Name=\"Contact\" UId=\"25\" />", open.Xml);
            Assert.Equal(Block, Do(open.Xml, Not(1, "\"Door\"")).Xml);

            var input = Do(Block, Not(2, "\"Data\".bit"));
            Assert.Contains("<Negated Name=\"in2\" />\n      <Negated Name=\"in3\" />\n    </Part>", input.Xml);
            Assert.Equal(Block, Do(input.Xml, Not(2, "\"Data\".bit")).Xml);

            // both inputs of one box in one call, one negated before and one not
            var both = SimaticMl.Parse(Do(Block, Not(2, "#run", all: true)).Xml).Networks[1].Graph.Elements["25"].Negated;
            Assert.Equal(new[] { "in1" }, both);
            // put back between the others, not behind them
            var three = Do(Do(Block, Not(2, "\"Data\".bit")).Xml, Not(2, "#run", all: true)).Xml;
            Assert.Matches("<Negated Name=\"in1\" />\n      <Negated Name=\"in3\" />\n    </Part>", three);
            Assert.Matches("<Negated Name=\"in2\" />\n      <Negated Name=\"in3\" />\n    </Part>", Do(three, Not(2, "#run", all: true)).Xml);
            // operand and negation of the same place together
            var together = SimaticMl.Parse(Do(Block, Op(1, "\"Sensor_A\"", "\"Sensor_B\""), Not(1, "\"Sensor_A\"")).Xml).Networks[0].Graph;
            Assert.Equal("\"Sensor_B\"", together.Operands["21"].Text);
            Assert.Contains("operand", together.Elements["24"].Negated);
        }

        [Fact]
        public void An_operand_is_found_by_the_text_that_is_shown()
        {
            // a member whose name has a dot is shown without its quotes, and a constant such as P#DB1.DBX0.0 is no operand the bridge writes
            var dotted = Block.Replace("<Component Name=\"bit\" />", "<Component Name=\"a.bit\" />");
            Assert.Contains("#start", SimaticMl.Parse(Do(dotted, Op(2, "\"Data\".a.bit", "#start")).Xml).Networks[1].Graph.Operands.Values.Select(o => o.Text));
            Assert.Contains("#start", SimaticMl.Parse(Do(dotted, Op(2, "\"Data\".\"a.bit\"", "#start")).Xml).Networks[1].Graph.Operands.Values.Select(o => o.Text));
            Assert.Contains("#MAX", SimaticMl.Parse(Do(Block.Replace(">10<", ">-1.5E+3<"), Op(3, "-1.5E+3", "#MAX")).Xml).Networks[2].Graph.Operands.Values.Select(o => o.Text));
        }

        [Fact]
        public void Two_operands_change_places_in_one_call()
        {
            var g = SimaticMl.Parse(Do(Block, Op(1, "\"Sensor_A\"", "\"Door\""), Op(1, "\"Door\"", "\"Sensor_A\"")).Xml).Networks[0].Graph;
            Assert.Equal("\"Door\"", g.Operands["21"].Text);
            Assert.Equal("\"Sensor_A\"", g.Operands["22"].Text);
        }

        [Fact]
        public void Several_places_are_listed_and_only_changed_when_all_are_asked_for()
        {
            var message = Refused(() => Do(Block, Op(2, "#run", "#start")));
            Assert.Contains("at 2 places: AND in1, AND in2", message);
            Assert.Contains("all=true", message);
            var g = SimaticMl.Parse(Do(Block, Op(2, "#run", "#start", all: true)).Xml).Networks[1].Graph;
            Assert.Equal(new[] { "#start", "#start", "\"Data\".bit", "#set.on" }, g.Operands.Values.Select(o => o.Text));
            Assert.Contains("at 2 places", Refused(() => Do(Block, Not(2, "#run"))));
        }

        [Theory]
        [InlineData(1, "\"Sensor_A\"", "\"Speed\"", "\"Speed\" is Real, but \"Sensor_A\" in network 1 is Bool")]
        [InlineData(3, "10", "#wait", "#wait is Time, but 10 in network 3 is Int")]
        [InlineData(1, "\"Sensor_A\"", "\"Sensor_C\"", "there is no tag, constant or DB 'Sensor_C'")]
        [InlineData(1, "\"Sensor_A\"", "#sensor", "the block's interface has no 'sensor'")]
        [InlineData(1, "\"Sensor_A\"", "\"run\"", "there is no tag, constant or DB 'run'")]                // a local name written as a tag
        [InlineData(1, "\"Sensor_A\"", "Sensor_B", "in quotes")]
        [InlineData(1, "\"Sensor_A\"", "%I0.0", "symbolic name")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".gone", "\"Data\" has no 'gone'")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".motor.gone", "\"UDT_Motor\" has no 'gone'")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".bit.x", "is Bool and has no members")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".a.bit", "a name with a dot needs quotes: \"a.bit\"")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".name[2]", "is Char, but")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".bits[5]", "has no element 5")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".bits[1,2]", "needs 1 number in its brackets")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".bit[1]", "not an array")]
        [InlineData(1, "\"Sensor_A\"", "\"Data\".bits", "is Array[1..4] of Bool, but")]
        [InlineData(1, "\"Sensor_A\"", "#list[#list[1]]", "itself an array element")]
        [InlineData(1, "\"Sensor_A\"", "#mask.%B1", "is Byte, but")]
        [InlineData(1, "\"Sensor_A\"", "\"Sensor_A\"", "already")]
        [InlineData(1, "\"Motor\"", "TRUE", "a constant cannot be written")]
        [InlineData(1, "\"Motor\"", "\"On\"", "is a constant")]
        [InlineData(1, "\"Motor\"", "\"Safe\".bit", "safety program")]
        [InlineData(3, "10", "1.5", "1.5 is not a value for Int")]
        [InlineData(3, "10", "40000", "40000 is not a value for Int")]
        [InlineData(3, "T#2S", "5", "5 is not a value for Time")]
        [InlineData(3, "10", "'a'", "cannot be written here")]
        [InlineData(3, "#timer", "#wait", "It is the instance of TON")]
        [InlineData(1, "\"Gone\"", "\"Door\"", "\"Gone\" is not in it. It has \"Sensor_A\", \"Door\", \"Motor\".")]
        [InlineData(4, "10", "11", "Network 4 does not exist (the block has 3)")]
        [InlineData(0, "10", "11", "Network 0 does not exist")]
        public void Refused_before_anything_changes(int network, string old, string now, string why) => Assert.Contains(why, Refused(() => Do(Block, Op(network, old, now))));

        [Fact]
        public void Refused_edits_of_another_shape()
        {
            Assert.Contains("It only stands in the brackets of an array there: give the whole operand, #list[#i]", Refused(() => Do(Do(Block, Op(1, "\"Sensor_A\"", "#list[#i]")).Xml, Op(1, "#i", "#level"))));
            Assert.Contains("changed twice", Refused(() => Do(Block, Op(1, "\"Door\"", "\"Sensor_A\""), Op(1, "\"door\"", "\"Sensor_B\""))));
            Assert.Contains("changed twice", Refused(() => Do(Block, Not(1, "\"Door\""), Not(1, "\"Door\""))));
            Assert.Contains("coil cannot be turned", Refused(() => Do(Block, Not(1, "\"Motor\""))));
            Assert.Contains("GT in1 cannot be turned", Refused(() => Do(Block, Not(3, "#level"))));
            Assert.Contains("a call of their own", Refused(() => Do(Block, Op(1, "\"Door\"", "\"Sensor_B\""), new JsonObject { ["action"] = "delete", ["network"] = 2 })));
            Assert.Contains("needs 'old'", Refused(() => Do(Block, new JsonObject { ["action"] = "negate", ["network"] = 1 })));
            Assert.Contains("needs 'new'", Refused(() => Do(Block, new JsonObject { ["action"] = "operand", ["network"] = 1, ["old"] = "\"Door\"" })));
            Assert.Contains("needs 'network'", Refused(() => Do(Block, new JsonObject { ["action"] = "negate", ["old"] = "\"Door\"" })));
            var scl = Regex.Replace(Block, "<FlgNet xmlns.*?</FlgNet>", "<StructuredText xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/StructuredText/v3\" />", RegexOptions.Singleline);
            Assert.Contains("not a LAD or FBD network", Refused(() => Do(scl, Op(1, "\"Door\"", "\"Sensor_B\""))));
        }

        [Fact]
        public void What_was_not_checked_is_said()
        {
            Assert.Contains("\"Locked\".x was not checked: the DB is protected", Do(Block, Op(1, "\"Door\"", "\"Locked\".x")).Notes.Single());
            Assert.Contains("the members of \"UDT_Gone\" are not in the export", Do(Block, Op(1, "\"Door\"", "\"Data\".odd.y")).Notes.Single());
            Assert.Contains("the members of IEC_TIMER are not in the export", Do(Block, Op(1, "\"Door\"", "\"Data\".t.Q")).Notes.Single());
        }

        [Fact]
        public void Another_place_that_writes_the_new_output_is_named()
        {
            var merged = Do(Block, Op(1, "\"Motor\"", "#set.on"));
            Assert.Equal(("#set.on", 1), merged.Written.Single());
            Assert.Equal(new[] { "this block, network 2" }, OperandEdit.OtherWriters("#set.on", 1, "ZZ_Op", SimaticMl.Parse(merged.Xml), new Usage[0]));

            merged = Do(Block, Op(1, "\"Motor\"", "\"Motor_2\""));
            var index = new[]
            {
                new Usage { Operand = "\"Motor_2\"", Block = "Main", Network = 4, Access = "W" }, new Usage { Operand = "\"Motor_2\"", Block = "Main", Network = 5, Access = "R" },
                new Usage { Operand = "#Motor_2", Block = "Other", Network = 1, Access = "W" }, new Usage { Operand = "\"Motor_2\"", Block = "ZZ_Op", Network = 9, Access = "W" },
            };
            Assert.Equal(new[] { "Main, network 4" }, OperandEdit.OtherWriters("\"Motor_2\"", 1, "ZZ_Op", SimaticMl.Parse(merged.Xml), index));
            Assert.Empty(Do(Block, Op(1, "\"Door\"", "\"Sensor_B\"")).Written);       // only read: nothing to look up
        }

        [Fact]
        public void The_tool_changes_one_operand_with_backup_and_in_a_pending_change()
        {
            using (var session = new TiaSession())
            {
                var server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
                JsonNode Call(string tool, JsonObject args, bool fails = false)
                {
                    var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                    var result = server.HandleLine(request.ToJsonString())!["result"]!;
                    var text = result["content"]![0]!["text"]!.GetValue<string>();
                    Assert.True(fails == result["isError"]!.GetValue<bool>(), tool + ": " + text);
                    return fails ? JsonValue.Create(text) : JsonNode.Parse(text);
                }
                Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
                Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture("V20_ZZ_Test_LAD") });
                var plc = session.ResolvePlc(null);
                string Now() => PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "ZZ_Test_LAD").Item, false);
                JsonObject Edit(JsonObject edit) => new JsonObject { ["name"] = "ZZ_Test_LAD", ["edits"] = new JsonArray(edit) };

                Assert.Contains("there is no tag, constant or DB 'Nothing'", Call("tia_edit_networks", Edit(Op(1, "#Enable", "\"Nothing\"")), fails: true)!.ToString());
                var answer = Call("tia_edit_networks", Edit(Op(1, "#list[#i]", "#speed")))!;
                Assert.NotNull(answer["backup"]);
                Assert.Contains("#list[#i] → #speed (\"ZZ_Callee\" OutVal)", answer["edits"]![0]!.ToString());
                Assert.Contains(SimaticMl.Parse(Now()).Networks[0].Graph.Operands.Values, o => o.Text == "#speed");

                Staging.Forced = true;                                               // review mode: nothing in the project until it is applied
                var before = Now();
                Assert.Contains("In LAD only contacts can", Call("tia_edit_networks", Edit(Not(1, "#Enable")), fails: true)!.ToString());
                Call("tia_edit_networks", Edit(Op(1, "#Enable", "TRUE")));
                var second = Call("tia_edit_networks", Edit(Op(1, "#speed", "#Index")))!;
                Assert.True(second["updated_pending_change"]!.GetValue<bool>());
                Assert.Equal(before, Now());
                var waiting = SimaticMl.Parse(Staging.Payload(Staging.Pending(plc).Single())).Networks[0].Graph;
                Assert.Contains(waiting.Operands.Values, o => o.Text == "TRUE");
                Assert.Contains(waiting.Operands.Values, o => o.Text == "#Index");
            }
        }
    }
}
