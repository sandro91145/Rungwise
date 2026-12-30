using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaMcpBridge.Offline;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>offline_check what='odd_logic' (backlog item 14): six kinds of code worth a look, and code that only looks like them, which must stay silent.</summary>
    public class OfflineOddLogicTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        string Blocks => Path.Combine(dir, "PLC_1", "Program blocks");
        int number = 100;

        public OfflineOddLogicTests()
        {
            Directory.CreateDirectory(Blocks);
            Directory.CreateDirectory(Path.Combine(dir, "PLC_1", "PLC tags"));
            var tags = new[] { ("Horn", "Bool", "%Q4.0"), ("Lamp", "Bool", "%Q4.1"), ("Fan", "Bool", "%Q5.0"), ("Outputs_5", "Byte", "%QB5"), ("Valve", "Bool", "%Q6.0"), ("Flag", "Bool", "%M4.0") };
            File.WriteAllText(Path.Combine(dir, "PLC_1", "PLC tags", "Tags.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Tags</Name></AttributeList><ObjectList>" +
                string.Concat(tags.Select((t, i) => "<SW.Tags.PlcTag ID=\"" + (i + 1) + "\" CompositionName=\"Tags\"><AttributeList><DataTypeName>" + t.Item2 + "</DataTypeName><LogicalAddress>" + t.Item3 + "</LogicalAddress><Name>" + t.Item1 +
                                                    "</Name></AttributeList></SW.Tags.PlcTag>")) + "</ObjectList></SW.Tags.PlcTagTable></Document>");
        }

        public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

        void Scl(string name, string code, string declared = "") =>
            File.WriteAllText(Path.Combine(Blocks, name + ".scl"), "FUNCTION_BLOCK \"" + name + "\"\nVERSION : 0.1\n" + declared + "BEGIN\n" + code + "\nEND_FUNCTION_BLOCK\n");

        /// <summary>A LAD/FBD block. Each network: "coil kind, operand, branches", a branch being contacts in series ("!X" normally closed); several branches are parallel.</summary>
        void Fbd(string name, params (string coil, string operand, string[] branches)[] networks)
        {
            const string ns = "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5";
            var units = "";
            foreach (var (coil, operand, branches) in networks)
            {
                var (uid, parts, wires, ends) = (20, "", "", new List<string>());
                string Access(string tag) { parts += "<Access Scope=\"GlobalVariable\" UId=\"" + ++uid + "\"><Symbol><Component Name=\"" + tag + "\" /></Symbol></Access>"; return "<IdentCon UId=\"" + uid + "\" />"; }
                void Wire(string from, string to) => wires += "<Wire UId=\"" + ++uid + "\">" + from + to + "</Wire>";
                string Pin(int part, string pin) => "<NameCon UId=\"" + part + "\" Name=\"" + pin + "\" />";
                foreach (var branch in branches)
                {
                    var from = "<Powerrail />";
                    foreach (var contact in branch.Split(' '))
                    {
                        var bit = Access(contact.TrimStart('!'));
                        parts += "<Part Name=\"Contact\" UId=\"" + ++uid + "\">" + (contact[0] == '!' ? "<Negated Name=\"operand\" />" : "") + "</Part>";
                        var me = uid;
                        Wire(from, Pin(me, "in"));
                        Wire(bit, Pin(me, "operand"));
                        from = Pin(me, "out");
                    }
                    ends.Add(from);
                }
                if (ends.Count > 1)
                {
                    parts += "<Part Name=\"O\" UId=\"" + ++uid + "\"><TemplateValue Name=\"Card\" Type=\"Cardinality\">" + ends.Count + "</TemplateValue></Part>";
                    var or = uid;
                    for (var i = 0; i < ends.Count; i++) Wire(ends[i], Pin(or, "in" + (i + 1)));
                    ends = new List<string> { Pin(or, "out") };
                }
                var target = Access(operand);
                parts += "<Part Name=\"" + coil + "\" UId=\"" + ++uid + "\" />";
                var end = uid;
                Wire(ends[0], Pin(end, "in"));
                Wire(target, Pin(end, "operand"));
                units += "<SW.Blocks.CompileUnit ID=\"" + ++number + "\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"" + ns + "\"><Parts>" + parts + "</Parts><Wires>" + wires +
                         "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>";
            }
            File.WriteAllText(Path.Combine(Blocks, name + ".xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks.FC ID=\"0\"><AttributeList><Name>" + name + "</Name><Number>" + ++number +
                "</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList>" + units + "</ObjectList></SW.Blocks.FC></Document>");
        }

        (string[] found, int cannotTell) Look()
        {
            var export = OfflineExports.FindOrOpen(dir);
            var (found, cannotTell) = OfflineLimits.Odd(export, "PLC_1");
            return (found.Select(f => f.Kind + " | " + f).OrderBy(x => x, StringComparer.Ordinal).ToArray(), cannotTell);
        }

        [Fact]
        public void Each_of_the_first_six_is_named_with_its_place()
        {
            Scl("Times", "\"T1\".TON(IN := \"Start\", PT := T#0s);\n#t2(IN := \"Start\", PT := T#0ms);", "VAR\n  t2 : TOF_TIME;\nEND_VAR\n");
            Fbd("Horns", ("SCoil", "Horn", new[] { "Fault" }));
            Fbd("Belts", ("Coil", "Belt", new[] { "Start Auto !Auto" }));
            Scl("Motors", "\"Motor\" := \"Start\" AND \"Auto\";\n#x := 1;\n\"Motor\" := \"Jog\";\n\"Dead\" := \"Start\" AND NOT \"Start\";");
            Scl("Tank", "IF \"Level\" < 80.0 THEN\n  \"Fill\" := TRUE;\nELSIF \"Level\" > 20.0 THEN\n  \"Fill\" := FALSE;\nEND_IF;");
            Scl("Two_Belts", "\"T9\".TON(IN := \"Start\", PT := T#1s);\n\"T9\".TON(IN := \"Jog\", PT := T#2s);");
            var (found, _) = Look();
            Assert.Equal(new[]
            {
                "assigned twice in one SCL block | Motors, line 6: \"Motor\" is assigned here and in line 4, both always run: the first has no effect",
                "can never be on | Belts, network 1: \"Belt\" can never be on: \"Auto\" is asked both on and off in series",
                "can never be on | Motors, line 7: \"Dead\" can never be on: \"Start\" is asked both on and off in series",
                "on and off limits overlap | Tank, line 5: \"Fill\" is switched on when \"Level\" < 80.0 and off (line 7) when \"Level\" > 20.0: both hold in between",
                "set and nowhere reset | Horns, network 1: \"Horn\" is set here and nothing in this export resets it",
                "timer or counter called twice | Two_Belts, line 4: \"T9\" is called here and in Two_Belts, line 5: the calls share one time or count",
                "timer with time 0 | Times, line 7: the time of TON \"T1\" is the constant T#0s",
                "timer with time 0 | Times, line 8: the time of TOF_TIME #t2 is the constant T#0ms",
            }, found);
        }

        [Fact]
        public void The_four_of_the_second_round_are_named_with_their_place()
        {
            Fbd("Horns", ("SCoil", "Horn", new[] { "Hot Auto" }), ("Coil", "Lamp", new[] { "Start !Stop", "Lamp" }), ("RCoil", "Horn", new[] { "Auto Hot" }));
            Scl("Axis", "\"InPlace\" := \"Position\" = 100.0;\nIF #speed <> REAL#-2.5 THEN\n  #x := 1;\nEND_IF;");
            Scl("Steps", "CASE #step OF\n  0, 10:\n    IF \"Start\" THEN\n      #step := 20;\n    END_IF;\n  20..25:\n    #step := 30;\n  40:\n    #step := 0;\nEND_CASE;");
            Assert.Equal(new[]
            {
                "CASE goes to a value without a branch | Steps, line 10: #step becomes 30, and its CASE has no branch 30 and no ELSE: nothing happens there",
                "holds itself, nothing switches it off | Horns, network 2: \"Lamp\" holds itself past every other condition: once on, nothing in this export switches it off",
                "measured value compared with = | Axis, line 4: \"Position\" = 100.0: a measured or calculated value is almost never exactly this",
                "measured value compared with = | Axis, line 5: #speed <> REAL#-2.5: a measured or calculated value is almost never exactly this",
                "set and reset by the same condition | Horns, network 1: \"Horn\" is set here and reset in network 3 by the same condition: the later one always wins",
            }, Look().found);
        }

        [Fact]
        public void Code_that_only_looks_like_the_four_is_not_named()
        {
            // held after the stop; one more condition in the reset; reset elsewhere; a memory bit, which the HMI can switch off
            Fbd("Holds", ("SCoil", "Horn", new[] { "Hot" }), ("RCoil", "Horn", new[] { "Hot Ack" }), ("Coil", "Flag", new[] { "Start !Stop", "Flag" }), ("Coil", "Lamp", new[] { "Start !Stop", "Lamp !Stop" }));
            Fbd("Valves", ("Coil", "Valve", new[] { "Start", "Valve" }), ("RCoil", "Valve", new[] { "Stop" }));
            // zero, whole numbers, an assignment, a comparison that is no equal
            Scl("Axis", "#a := \"Position\" = 0.0;\n#b := \"Count\" = 100;\n#c := 100.5;\n#d := \"Position\" >= 100.0;");
            // an ELSE; a named branch; asked outside the CASE; a CASE inside, with its own numbers
            Scl("Steps", "CASE #step OF\n  0: #step := 30;\n  1: ;\n  ELSE #step := 0;\nEND_CASE;");
            Scl("Named", "CASE #step OF\n  0: #step := 30;\n  #LAST: ;\nEND_CASE;");
            Scl("After", "CASE #step OF\n  0: #step := 30;\n  1: ;\nEND_CASE;\nIF #step = 30 THEN\n  #step := 0;\nEND_IF;");
            Scl("Inner", "CASE #step OF\n  0:\n    CASE #mode OF\n      1: #step := 5;\n      2: #mode := 1;\n    END_CASE;\n  5: #step := 0;\nEND_CASE;");
            var (found, cannotTell) = Look();
            Assert.Empty(found);
            Assert.Equal(1, cannotTell);
        }

        [Fact]
        public void A_bit_that_holds_itself_is_explained_by_its_coil_and_not_by_its_contact()
        {
            Fbd("Pumps", ("Coil", "Lamp", new[] { "Start !Stop", "Lamp" }));
            var trace = string.Join("\n", (IEnumerable<string>)OfflineWhyOff.Check(OfflineExports.FindOrOpen(dir), "PLC_1", "Lamp")["trace"]);
            Assert.Contains("on when (\"Start\" AND NOT \"Stop\") OR \"Lamp\"", trace);
        }

        [Fact]
        public void A_timer_called_inside_an_IF_is_explained_with_the_IF()
        {
            Scl("Pump", "IF \"Auto\" THEN\n  \"T1\".TON(IN := \"Start\",\n            PT := T#5s);\nEND_IF;\n\"T2\".TON(IN := \"Start\", PT := T#1s);\n\"Lamp\" := \"T1\".Q AND \"T2\".Q;");
            var trace = string.Join("\n", (IEnumerable<string>)OfflineWhyOff.Check(OfflineExports.FindOrOpen(dir), "PLC_1", "Lamp")["trace"]);
            Assert.Contains("is output Q of TON (PT T#5s), started by \"Start\"; called only inside: IF \"Auto\" THEN, else it keeps its last state", trace);
            Assert.Contains("is output Q of TON (PT T#1s), started by \"Start\"\n", trace);
            Assert.Contains("    \"Auto\": ", trace);
        }

        [Fact]
        public void Copies_with_a_single_coil_are_compared_and_different_ones_are_not_mixed()
        {
            foreach (var s in new[] { "S110", "S120", "S130", "S140" })
                Fbd(s + "_Gate", ("Coil", s + "_Open", new[] { s + "_Start " + (s == "S120" ? "" : "!") + s + "_Fault" }));
            Fbd("Horns", ("Coil", "Horn", new[] { "Fault" })); Fbd("Lamps", ("Coil", "Lamp", new[] { "Fault" })); Fbd("Fans", ("Coil", "Fan", new[] { "Fault" }));
            var group = Assert.Single(OfflineAlike.Find(OfflineExports.FindOrOpen(dir), "PLC_1").Groups);
            Assert.Equal(4, group.Members.Count);
            Assert.StartsWith("S120_Gate, network 1: ", Assert.Single(group.Differences).ToString());
        }

        [Theory]
        [InlineData("\"Sequence_DB\"();", "", "called in Main, line 4")]
        [InlineData("#Seq();", "VAR\n  Seq : \"Sequence\";\nEND_VAR\n", "called in Main")]
        [InlineData("#x := 1;", "", "no block in this export calls it")]
        public void A_block_called_by_its_instance_is_called(string call, string declared, string said)
        {
            Scl("Sequence", "\"Lamp\" := \"Start\";");
            Scl("Main", call, declared);
            File.WriteAllText(Path.Combine(Blocks, "Sequence_DB.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks.InstanceDB ID=\"0\"><AttributeList><InstanceOfName>Sequence</InstanceOfName><InstanceOfType>FB</InstanceOfType><Name>Sequence_DB</Name><Number>7</Number><ProgrammingLanguage>DB</ProgrammingLanguage></AttributeList></SW.Blocks.InstanceDB></Document>");
            var called = string.Join("\n", (IEnumerable<string>)OfflineWhyOff.Check(OfflineExports.FindOrOpen(dir), "PLC_1", "Lamp")["called"]);
            Assert.Contains(said, called);
        }

        [Fact]
        public void A_timer_a_function_or_a_local_does_not_hide_a_double_assignment()
        {
            Scl("Motors", "\"A\" := \"Start\";\n\"T1\".TON(IN := \"Start\", PT := T#1s);\n#y := ABS(#z);\n\"A\" := \"Jog\";\n#b := \"Start\";\n\"Sender\"();\n#b := \"Jog\";");
            Assert.Equal(2, Look().found.Count(f => f.StartsWith("assigned twice")));
        }

        [Fact]
        public void Correct_code_that_looks_like_them_is_not_named()
        {
            Scl("Times", "\"T1\".TON(IN := \"Start\", PT := T#100ms);\n\"T2\".TON(IN := \"Start\", PT := #wait);");
            // reset in another block; reset with the whole byte; handed to a block; a memory bit the HMI may reset
            Fbd("Sets", ("SCoil", "Lamp", new[] { "Fault" }), ("SCoil", "Fan", new[] { "Fault" }), ("SCoil", "Valve", new[] { "Fault" }), ("SCoil", "Flag", new[] { "Fault" }));
            Fbd("Resets", ("RCoil", "Lamp", new[] { "Ack" }));
            Scl("Clear", "\"Outputs_5\" := 0;\n\"Valve_Box\"(Start := TRUE,\n  Coil := \"Valve\");");
            // the bit and its opposite in parallel branches; a bit meant to be off
            Fbd("Belts", ("Coil", "Belt", new[] { "Auto Start", "!Auto Jog" }), ("Coil", "AlwaysFALSE", new[] { "Auto !Auto" }));
            // read in between; IF and ELSE; a default first; a function's return value; an array element chosen by a variable
            Scl("Motors", "\"A\" := \"Start\";\n\"B\" := \"A\";\n\"A\" := \"Jog\";\nIF \"Auto\" THEN \"C\" := \"Start\"; ELSE \"C\" := \"Jog\"; END_IF;\n\"D\" := FALSE;\n\"D\" := \"Start\";\n" +
                          "#ret := RD_LOC_T(#now);\n#ret := 0;\n\"DB\".x[#i] := \"Start\";\n\"DB\".x[#i] := \"Jog\";");
            // a block called in between can read the global tag: it gets the first value (reviewer, 2026-12-29)
            Scl("Handshake", "\"Req\" := \"Start\";\n\"Sender\"();\n\"Req\" := \"Jog\";\n\"Req_2\" := \"Start\";\n#sender(Go := TRUE);\n\"Req_2\" := \"Jog\";");
            // on below 20, off above 80: the usual two limits
            Scl("Tank", "IF \"Level\" < 20.0 THEN\n  \"Fill\" := TRUE;\nELSIF \"Level\" > 80.0 THEN\n  \"Fill\" := FALSE;\nEND_IF;");
            // one timer in two branches that never run together; the same local name in two blocks
            Scl("Branches", "IF \"Auto\" THEN\n  \"T9\".TON(IN := \"Start\", PT := T#1s);\nELSE\n  \"T9\".TON(IN := \"Jog\", PT := T#2s);\nEND_IF;\n#t(IN := \"Start\", PT := T#1s);", "VAR\n  t : TON_TIME;\nEND_VAR\n");
            Scl("Branches_2", "#t(IN := \"Start\", PT := T#1s);", "VAR\n  t : TON_TIME;\nEND_VAR\n");
            var (found, cannotTell) = Look();
            Assert.Empty(found);
            Assert.Equal(3, cannotTell);
        }
    }
}
