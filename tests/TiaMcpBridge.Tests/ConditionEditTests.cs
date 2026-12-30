using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Backlog item 58: one condition more or less in a LAD/FBD network; the wires are built by the bridge.</summary>
    public class ConditionEditTests
    {
        // "tag:21=A" an operand, "Contact:24" a part, "A:25=2" with inputs, "!in2" behind it an inversion; then the wires, the source first
        static string Net(string language, string parts, string wires, bool lines = true)
        {
            const string ns = "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5";
            string Part(string p)
            {
                var m = Regex.Match(p, @"^(\w+):(\d+)(?:=([^!]+))?((?:!\w+)*)$");
                string kind = m.Groups[1].Value, uid = m.Groups[2].Value, value = m.Groups[3].Value;
                var not = string.Concat(m.Groups[4].Value.Split(new[] { '!' }, StringSplitOptions.RemoveEmptyEntries).Select(n => "\n<Negated Name=\"" + n + "\" />"));
                switch (kind)
                {
                    case "tag": return "<Access Scope=\"GlobalVariable\" UId=\"" + uid + "\">\n<Symbol>\n<Component Name=\"" + value + "\" />\n</Symbol>\n</Access>\n";
                    case "int": return "<Access Scope=\"LiteralConstant\" UId=\"" + uid + "\">\n<Constant>\n<ConstantType>Int</ConstantType>\n<ConstantValue>" + value + "</ConstantValue>\n</Constant>\n</Access>\n";
                    case "TON": return "<Part Name=\"TON\" Version=\"1.0\" UId=\"" + uid + "\">\n<Instance Scope=\"LocalVariable\" UId=\"" + value + "\">\n<Component Name=\"timer" + value + "\" />\n</Instance>" + not + "\n</Part>\n";
                    case "Call": return "<Call UId=\"" + uid + "\">\n<CallInfo Name=\"Mix\" BlockType=\"FC\">\n<Parameter Name=\"go\" Section=\"Input\" Type=\"Bool\" />\n<Parameter Name=\"n\" Section=\"Input\" Type=\"Int\" />\n</CallInfo>" + not + "\n</Call>\n";
                    default:
                        var inside = (value.Length > 0 ? "\n<TemplateValue Name=\"Card\" Type=\"Cardinality\">" + value + "</TemplateValue>" : "") + not;
                        return "<Part Name=\"" + kind + "\" UId=\"" + uid + "\"" + (inside.Length == 0 ? " />\n" : ">" + inside + "\n</Part>\n");
                }
            }
            string End(string e) => e == "rail" ? "<Powerrail />" : e == "open" ? "<OpenCon UId=\"99\" />" : e.Contains(".") ? "<NameCon UId=\"" + e.Split('.')[0] + "\" Name=\"" + e.Split('.')[1] + "\" />" : "<IdentCon UId=\"" + e + "\" />";
            var at = 60;
            var xml = "<Document>\n<SW.Blocks.FB ID=\"0\">\n<AttributeList>\n<Interface><Sections xmlns=\"i\">\n<Section Name=\"Static\">\n<Member Name=\"mine\" Datatype=\"Bool\" />\n</Section>\n</Sections></Interface>\n<Name>B</Name>\n<ProgrammingLanguage>" + language + "</ProgrammingLanguage>\n</AttributeList>\n<ObjectList>\n" +
                "<SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\">\n<AttributeList>\n<NetworkSource><FlgNet xmlns=\"" + ns + "\">\n<Parts>\n" + string.Concat(parts.Split(' ').Select(Part)) + "</Parts>\n<Wires>\n" +
                string.Concat(wires.Split(new[] { ", " }, StringSplitOptions.None).Select(w => "<Wire UId=\"" + at++ + "\">\n" + string.Concat(w.Split(' ').Select(e => End(e) + "\n")) + "</Wire>\n")) +
                "</Wires>\n</FlgNet></NetworkSource>\n<ProgrammingLanguage>" + language + "</ProgrammingLanguage>\n</AttributeList>\n</SW.Blocks.CompileUnit>\n</ObjectList>\n</SW.Blocks.FB>\n</Document>\n";
            return lines ? xml : xml.Replace("\n", "");
        }

        static readonly Dictionary<string, string> Nets = new Dictionary<string, string>
        {
            ["series"] = Net("LAD", "tag:21=A tag:22=B tag:23=M Contact:24 Contact:25!operand Coil:26", "rail 24.in, 21 24.operand, 24.out 25.in, 22 25.operand, 25.out 26.in, 23 26.operand"),
            // (A OR M) AND NOT B = M: a motor that holds itself
            ["parallel"] = Net("LAD", "tag:21=A tag:22=M tag:23=B tag:24=M Contact:25 Contact:26 O:27=2 Contact:28!operand Coil:29", "rail 25.in 26.in, 21 25.operand, 22 26.operand, 25.out 27.in1, 26.out 27.in2, 27.out 28.in, 23 28.operand, 28.out 29.in, 24 29.operand"),
            ["timer"] = Net("LAD", "tag:21=A tag:23=M Contact:24 TON:25=40 Coil:27", "rail 24.in, 21 24.operand, 24.out 25.IN, 25.Q 27.in, 23 27.operand"),
            // one line sets, one resets
            ["set"] = Net("LAD", "tag:21=A tag:22=M tag:23=B tag:24=M Contact:25 SCoil:26 Contact:27 RCoil:28", "rail 25.in 27.in, 21 25.operand, 25.out 26.in, 22 26.operand, 23 27.operand, 27.out 28.in, 24 28.operand"),
            ["two coils"] = Net("LAD", "tag:21=A tag:22=M tag:23=N Contact:24 Coil:25 Coil:26", "rail 24.in, 21 24.operand, 24.out 25.in 26.in, 22 25.operand, 23 26.operand"),
            ["coil inside"] = Net("LAD", "tag:21=A tag:22=M tag:23=N Contact:24 Coil:25 Coil:26", "rail 24.in, 21 24.operand, 24.out 25.in, 25.out 26.in, 22 25.operand, 23 26.operand"),
            ["edge"] = Net("LAD", "tag:21=A tag:22=B tag:23=M PContact:24 Coil:25", "rail 24.in, 21 24.operand, 22 24.bit, 24.out 25.in, 23 25.operand"),
            ["and"] = Net("FBD", "tag:21=A tag:22=B tag:23=M A:24=2!in2 Coil:25", "21 24.in1, 22 24.in2, 24.out 25.in, 23 25.operand"),
            ["or"] = Net("FBD", "tag:21=A tag:22=B tag:23=M O:24=2!in2 Coil:25", "21 24.in1, 22 24.in2, 24.out 25.in, 23 25.operand"),
            ["direct"] = Net("FBD", "tag:21=A tag:23=M Coil:25", "21 25.in, 23 25.operand"),
            ["inverted"] = Net("FBD", "tag:21=A tag:22=B tag:23=M A:24=2 Coil:25!in", "21 24.in1, 22 24.in2, 24.out 25.in, 23 25.operand"),
            ["shared and"] = Net("FBD", "tag:21=A tag:22=B tag:23=M tag:26=N A:24=2 Coil:25 Coil:27", "21 24.in1, 22 24.in2, 24.out 25.in 27.in, 23 25.operand, 26 27.operand"),
            ["memory"] = Net("FBD", "tag:21=A tag:22=B tag:23=M Sr:24", "21 24.s, 22 24.r1, 23 24.operand"),
            ["call"] = Net("FBD", "tag:21=A int:22=5 Call:24!go", "open 24.en, 21 24.go, 22 24.n"),
            ["two timers"] = Net("FBD", "tag:21=A tag:22=B TON:25=40 TON:26=41", "21 25.IN, 22 26.IN"),
        };

        static readonly OperandEdit.Lookup Project = new OperandEdit.Lookup
        {
            Global = name => name == "Speed" ? new OperandEdit.Global { Kind = "tag", Type = "Real" } : name == "On" ? new OperandEdit.Global { Kind = "constant", Type = "Bool" }
                : name == "Locked" ? new OperandEdit.Global { Kind = "db", Unread = "the DB is protected" } : name == "Gone" ? null : new OperandEdit.Global { Kind = "tag", Type = "Bool" },
            TypeMembers = name => null,
        };

        static JsonObject Add(string now, string? at = null) { var e = new JsonObject { ["action"] = "add", ["network"] = 1, ["new"] = now }; if (at != null) e["at"] = at; return e; }
        static JsonObject Take(string old) => new JsonObject { ["action"] = "remove", ["network"] = 1, ["old"] = old };
        static OperandEdit.Result Do(string xml, params JsonObject[] edits)
        {
            var result = OperandEdit.MergeConditions(xml, OperandEdit.ParseEdits(new JsonArray(edits)), Project);
            Assert.True(OperandEdit.InOrder(result.Xml), "TIA Portal refuses parts in another order than the targets of a wire");
            return result;
        }

        [Fact]
        public void A_new_contact_before_one_of_two_coils_stands_before_it_in_the_parts_list()
        {
            // TIA Portal V20 refused the import when the new contact stood at the end of the list (item 58, live trial)
            foreach (var lines in new[] { true, false })
            {
                var net = Net("LAD", "tag:21=A tag:22=M tag:23=N Contact:24 Coil:25 Coil:26", "rail 24.in, 21 24.operand, 24.out 25.in 26.in, 22 25.operand, 23 26.operand", lines);
                foreach (var coil in new[] { "\"M\" coil", "\"N\" coil" }) Assert.Single(Do(net, Add("\"G\"", coil)).Conditions);
            }
            Assert.False(OperandEdit.InOrder("<FlgNet><Parts><Part UId=\"1\"/><Part UId=\"2\"/></Parts><Wires><Wire><Powerrail/><NameCon UId=\"2\"/><NameCon UId=\"1\"/></Wire></Wires></FlgNet>"));
        }

        static string Said(OperandEdit.Result r) => string.Join(" | ", r.Conditions.Select(c => ((string)c["at"]).Replace("network 1, ", "") + ": " + c["before"] + " → " + c["after"]));

        [Theory]
        [InlineData("series", "\"G\"", null, "\"M\" coil: \"A\" AND NOT \"B\" → \"A\" AND NOT \"B\" AND \"G\"")]
        [InlineData("series", "NOT \"G\"", "\"M\"", "\"M\" coil: \"A\" AND NOT \"B\" → \"A\" AND NOT \"B\" AND NOT \"G\"")]
        [InlineData("series", "#mine", "\"M\" coil", "\"M\" coil: \"A\" AND NOT \"B\" → \"A\" AND NOT \"B\" AND #mine")]
        [InlineData("parallel", "\"G\"", "\"M\" coil", "\"M\" coil: (\"A\" OR \"M\") AND NOT \"B\" → ((\"A\" OR \"M\") AND NOT \"B\") AND \"G\"")]
        [InlineData("parallel", "\"G\"", "\"A\"", "\"M\" coil: (\"A\" OR \"M\") AND NOT \"B\" → ((\"A\" AND \"G\") OR \"M\") AND NOT \"B\"")]                // only that branch
        [InlineData("parallel", "\"G\"", "\"M\" contact", "\"M\" coil: (\"A\" OR \"M\") AND NOT \"B\" → (\"A\" OR (\"M\" AND \"G\")) AND NOT \"B\"")]
        [InlineData("timer", "\"G\"", "TON IN", "TON IN: \"A\" → \"A\" AND \"G\"")]
        [InlineData("set", "\"G\"", "\"M\" set coil", "\"M\" set coil: \"A\" → \"A\" AND \"G\"")]
        [InlineData("set", "NOT \"G\"", "\"M\" reset coil", "\"M\" reset coil: \"B\" → \"B\" AND NOT \"G\"")]
        [InlineData("two coils", "\"G\"", "\"N\"", "\"N\" coil: \"A\" → \"A\" AND \"G\"")]                                                               // the other coil stays as it is
        [InlineData("two coils", "\"G\"", "\"A\"", "\"M\" coil: \"A\" → \"A\" AND \"G\" | \"N\" coil: \"A\" → \"A\" AND \"G\"")]                            // both, and both are named
        [InlineData("edge", "\"G\"", "\"M\"", "\"M\" coil: \"A\" (rising edge) → \"A\" (rising edge) AND \"G\"")]
        [InlineData("and", "\"G\"", null, "\"M\" coil: \"A\" AND NOT \"B\" → \"A\" AND NOT \"B\" AND \"G\"")]
        [InlineData("and", "NOT \"G\"", "\"B\" AND in2", "\"M\" coil: \"A\" AND NOT \"B\" → \"A\" AND NOT \"B\" AND NOT \"G\"")]
        [InlineData("or", "\"G\"", "\"M\"", "\"M\" coil: \"A\" OR NOT \"B\" → (\"A\" OR NOT \"B\") AND \"G\"")]
        [InlineData("or", "\"G\"", "\"B\"", "\"M\" coil: \"A\" OR NOT \"B\" → \"A\" OR (NOT \"B\" AND \"G\")")]
        [InlineData("direct", "NOT \"G\"", null, "\"M\" coil: \"A\" → \"A\" AND NOT \"G\"")]
        [InlineData("inverted", "\"G\"", null, "\"M\" coil: NOT (\"A\" AND \"B\") → NOT (\"A\" AND \"B\") AND \"G\"")]                                       // the inversion stays with the old condition
        [InlineData("shared and", "\"G\"", "\"M\"", "\"M\" coil: \"A\" AND \"B\" → \"A\" AND \"B\" AND \"G\"")]
        [InlineData("memory", "\"G\"", "\"M\" s", "\"M\" s: \"A\" → \"A\" AND \"G\"")]
        [InlineData("call", "\"G\"", "\"Mix\" go", "\"Mix\" go: NOT \"A\" → NOT \"A\" AND \"G\"")]
        [InlineData("two timers", "\"G\"", "#timer41 IN", "#timer41 IN: \"B\" → \"B\" AND \"G\"")]
        public void One_condition_more_is_exactly_that(string net, string signal, string? at, string said)
        {
            foreach (var xml in new[] { Nets[net], Nets[net].Replace("\n", ""), Nets[net].Replace("\n", "\r\n") })
            {
                var result = Do(xml, Add(signal, at));
                Assert.Equal(said.Split('|').Select(s => s.Trim().Split(new[] { ": " }, 2, StringSplitOptions.None)[1]), result.Conditions.Select(c => c["before"] + " → " + c["after"]));
                Assert.Equal(said.Replace("\"M\" s:", "SR s:"), Said(result).Replace("\"M\" s:", "SR s:"));
                Sound(result.Xml);
                // only lines more, the inversion that moves and the ends of the wire that was opened
                if (!xml.Contains('\n')) continue;
                var old = xml.Split('\n').ToList();
                foreach (var line in result.Xml.Split('\n')) old.Remove(line);
                Assert.True(old.Count <= (net == "inverted" ? 4 : 2), string.Join("\n", old));
                Assert.All(old, l => Assert.Matches("NameCon|TemplateValue|Negated|<Part |</Part>", l));
            }
        }

        /// <summary>Numbers once each, every wire with two ends, every operand and box wired.</summary>
        static void Sound(string xml)
        {
            var net = XDocument.Parse(xml).Descendants().Single(e => e.Name.LocalName == "FlgNet");
            var ids = net.Descendants().Where(e => e.Name.LocalName is "Access" or "Part" or "Call" or "Wire" or "Instance").Select(e => (string?)e.Attribute("UId")).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.All(net.Descendants(), e => Assert.Equal(net.Name.Namespace, e.Name.Namespace));
            var parts = net.Elements().First();
            var wires = net.Elements().Last();
            Assert.All(wires.Elements(), w => Assert.True(w.Elements().Count() > 1));
            Assert.All(parts.Elements(), p => Assert.Contains(wires.Descendants(), e => (string?)e.Attribute("UId") == (string?)p.Attribute("UId")));
            Assert.All(wires.Elements().Elements().Where(e => e.Name.LocalName is "NameCon" or "IdentCon"), e => Assert.Contains(parts.Elements(), p => (string?)p.Attribute("UId") == (string?)e.Attribute("UId")));
            Assert.True(parts.Elements().SkipWhile(e => e.Name.LocalName == "Access").All(e => e.Name.LocalName != "Access"), "an operand behind a box");
        }

        [Theory]
        [InlineData("series", "\"B\"", "\"M\" coil: \"A\" AND NOT \"B\" → \"A\"")]
        [InlineData("series", "\"A\"", "\"M\" coil: \"A\" AND NOT \"B\" → NOT \"B\"")]
        [InlineData("parallel", "\"B\"", "\"M\" coil: (\"A\" OR \"M\") AND NOT \"B\" → \"A\" OR \"M\"")]
        [InlineData("and", "\"A\"", "\"M\" coil: \"A\" AND NOT \"B\" → NOT \"B\"")]
        [InlineData("and", "\"B\"", "\"M\" coil: \"A\" AND NOT \"B\" → \"A\"")]
        [InlineData("shared and", "\"A\"", "\"M\" coil: \"A\" AND \"B\" → \"B\" | \"N\" coil: \"A\" AND \"B\" → \"B\"")]
        public void One_condition_less(string net, string signal, string said)
        {
            foreach (var xml in new[] { Nets[net], Nets[net].Replace("\n", "") })
            {
                var result = Do(xml, Take(signal));
                Assert.Equal(said, Said(result));
                Sound(result.Xml);
            }
        }

        [Fact]
        public void Added_and_taken_out_again_and_several_in_one_call()
        {
            foreach (var net in new[] { "series", "parallel", "and" })
            {
                var there = Do(Nets[net], Add("\"G\"", "\"M\" coil"));
                var back = Do(there.Xml, Take("\"G\""));
                Assert.Equal(there.Conditions[0]["before"], back.Conditions[0]["after"]);
                // the same parts and wires as before; only the numbers of a wire that was opened differ
                string Plain(string x) => string.Join("\n", Regex.Replace(x, "<Wire UId=\"\\d+\">", "<Wire>").Split('\n').OrderBy(l => l, StringComparer.Ordinal));
                Assert.Equal(Plain(Nets[net]), Plain(back.Xml));
            }
            var both = Do(Nets["set"], Add("\"G\"", "\"M\" set coil"), Add("NOT \"H\"", "\"M\" set coil"));
            Assert.Equal("\"A\" AND \"G\" AND NOT \"H\"", both.Conditions.Last()["after"]);
            Sound(both.Xml);
        }

        [Theory]
        [InlineData("set", "\"G\"", null, "not clear where \"G\" belongs")]
        [InlineData("set", "\"G\"", "\"M\"", "\"M\" set coil, \"M\" reset coil")]
        [InlineData("parallel", "\"G\"", "\"M\"", "\"M\" normally open contact, \"M\" coil")]
        [InlineData("two timers", "\"G\"", "TON IN", "#timer40 IN, #timer41 IN")]
        [InlineData("series", "\"G\"", "\"X\"", "no coil, box input or signal \"X\" is in it. 'at' can be: \"M\" coil, ")]
        [InlineData("series", "\"A\"", null, "needs \"A\" already")]
        [InlineData("series", "\"B\"", null, "could never be fulfilled")]
        [InlineData("series", "\"Gone\"", null, "\"Gone\" does not exist")]
        [InlineData("series", "\"Speed\"", null, "\"Speed\" is Real, and a condition needs a Bool")]
        [InlineData("series", "\"On\"", null, "is a constant, not a signal")]
        [InlineData("series", "TRUE", null, "is a constant, not a signal")]
        [InlineData("coil inside", "\"G\"", "\"M\"", "behind \"M\" coil the line goes on, so \"G\" would also change \"N\" coil")]
        [InlineData("call", "\"G\"", "\"Mix\" en", "nothing is wired to \"Mix\" en")]
        public void When_the_place_or_the_signal_is_not_clear_nothing_is_changed(string net, string signal, string? at, string why) => Assert.Contains(why, Refused(() => Do(Nets[net], Add(signal, at))));

        [Theory]
        [InlineData("parallel", "\"A\"", "is the only signal of a parallel branch")]
        [InlineData("parallel", "\"M\"", "is the only signal of a parallel branch")]
        [InlineData("timer", "\"A\"", "is the only condition of TON IN")]
        [InlineData("or", "\"A\"", "is one of several ways")]
        [InlineData("edge", "\"A\"", "reads an edge")]
        [InlineData("series", "\"M\"", "is no contact and no input of an AND there, but at the coil")]
        [InlineData("series", "\"X\"", "\"X\" is not in it. It has \"A\", \"B\", \"M\"")]
        public void What_cannot_simply_be_taken_out(string net, string signal, string why) => Assert.Contains(why, Refused(() => Do(Nets[net], Take(signal))));

        [Fact]
        public void With_many_signals_every_changed_condition_is_still_named()
        {
            // an AND of 14 signals into two coils, one of them behind another AND of 14: hardly any state shows the difference
            string In(int from, int box) => string.Join(", ", Enumerable.Range(0, 14).Select(i => (from + i) + " " + box + ".in" + (i + 1)));
            string Of(int from) => string.Join(" ", Enumerable.Range(from, 14).Select(i => "tag:" + i + "=S" + i));
            var xml = Net("FBD", Of(100) + " " + Of(200) + " tag:23=M tag:26=N A:24=14 Coil:25 A:27=15 Coil:28", In(100, 24) + ", " + In(200, 27) + ", 24.out 25.in 27.in15, 27.out 28.in, 23 25.operand, 26 28.operand");
            var more = Do(xml, Add("\"G\"", "\"S105\""));
            Assert.Equal(new[] { "network 1, \"M\" coil", "network 1, \"N\" coil" }, more.Conditions.Select(c => c["at"]).OrderBy(x => (string)x));
            Assert.Equal(2, Do(more.Xml, Take("\"G\"")).Conditions.Count);
            Assert.Single(Do(xml, Add("\"G\"", "\"N\"")).Conditions);
        }

        static string Refused(Func<object> act)
        {
            var message = Assert.Throws<UserError>(act).Message;
            Assert.Contains("Nothing was changed.", message);
            return message;
        }

        [Fact]
        public void The_call_is_checked_and_the_user_is_told_what_else_it_means()
        {
            Assert.Contains("'add' needs 'new'", Refused(() => Do(Nets["series"], new JsonObject { ["action"] = "add", ["network"] = 1 })));
            Assert.Contains("'remove' needs 'old'", Refused(() => Do(Nets["series"], new JsonObject { ["action"] = "remove", ["network"] = 1 })));
            Assert.Contains("cannot stand in one call with operand or negate", Refused(() => Do(Nets["series"], Add("\"G\""), new JsonObject { ["action"] = "negate", ["network"] = 1, ["old"] = "\"A\"" })));
            Assert.Contains("this is the reset", string.Join(" ", Do(Nets["set"], Add("\"G\"", "\"M\" reset coil")).Notes));
            Assert.Contains("changes 2 conditions", string.Join(" ", Do(Nets["two coils"], Add("\"G\"", "\"A\"")).Notes));
            Assert.Contains("was not checked: the DB is protected", string.Join(" ", Do(Nets["series"], Add("\"Locked\".bit")).Notes));
        }
    }
}
