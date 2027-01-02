using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Item 48: one step or transition of a GRAPH block is exchanged, everything else stays character for character.</summary>
    public class GraphEditTests : IDisposable
    {
        readonly string workDir;
        static string Fixture(string version = "V20") => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Offline", "Versions", version, "PLC_1", "Program blocks", "ZZ_Versions", "ZZ_Run_Graph.xml"));

        public GraphEditTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            Staging.Root = Path.Combine(workDir, "staging");
            Staging.Forced = false;
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            ChangeLog.FilePath = null;
            try { Directory.Delete(workDir, true); } catch { }
        }

        static string Part(string xml, string part) =>
            (string)((List<Dictionary<string, object>>)GraphEdit.Read(new Dictionary<string, object>(), xml, "ZZ_Run_Graph", part, null)["parts"]).Single()["xml"];

        static GraphEdit.Result Merge(string xml, string part, string now) => GraphEdit.Merge(xml, new[] { new GraphEdit.Edit { Part = part, Xml = now } });

        static string Refused(string xml, string part, string now)
        {
            var message = Assert.Throws<UserError>(() => Merge(xml, part, now)).Message;
            Assert.Contains("Nothing was changed", message);
            return message;
        }

        /// <summary>Text in the other language than the file's own: put into the export by hand, as three languages came back on V20 and V21.</summary>
        static string WithComment(string xml) => xml.Replace("Name=\"Full\" Number=\"3\" ProgrammingLanguage=\"LAD\">",
            "Name=\"Full\" Number=\"3\" ProgrammingLanguage=\"LAD\"><Comment><MultiLanguageText Lang=\"en-US\">Tank full</MultiLanguageText><MultiLanguageText Lang=\"de-DE\">Tank voll</MultiLanguageText></Comment>");

        [Theory]
        [InlineData("V20")]
        [InlineData("V21")]
        public void One_operand_of_a_transition_changes_and_every_other_character_stays(string version)
        {
            var xml = Fixture(version);
            var old = Part(xml, "T3");
            Assert.StartsWith("<Transition ", old);
            var merged = Merge(xml, "T3", old.Replace("Level_High", "Level_Max"));
            Assert.Equal(xml.Replace("\r\n", "\n").Replace("Level_High", "Level_Max"), merged.Xml.Replace("\r\n", "\n"));
            Assert.Equal(new[] { "T3 (Full)" }, merged.Parts);
            Assert.Contains(NetworkEdit.Changes(xml, merged.Xml), l => l.Contains("Level_Max"));
        }

        [Theory]
        [InlineData("V20")]
        [InlineData("V21")]
        public void A_steps_time_and_action_change_and_the_line_ends_of_the_actions_stay(string version)
        {
            var xml = Fixture(version);
            var now = Part(xml, "S2").Replace("MaximumStepTime=\"T#10S\"", "MaximumStepTime=\"T#25S\"").Replace("Valve_In", "Valve_Main");
            var merged = Merge(xml, "s2", now).Xml;
            Assert.Equal(now.Replace("\r\n", "\n"), Part(merged, "S2").Replace("\r\n", "\n"));
            Assert.Contains("<Token Text=\"&#xA;\" />", Part(merged, "S2"));
            Assert.Equal(Part(xml, "S6"), Part(merged, "S6"));                     // uses Valve_In too, and keeps it
            Assert.Equal(xml.Length + "Valve_Main".Length - "Valve_In".Length, merged.Replace("\r\n", "\n").Length + xml.Length - xml.Replace("\r\n", "\n").Length);
        }

        [Fact]
        public void A_part_sent_with_its_namespace_fits_too()
        {
            var xml = Fixture();
            var now = Part(xml, "T3").Replace("<Transition ", "<Transition xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/Graph/v5\" ").Replace("Level_High", "Level_Max");
            Assert.Equal(Merge(xml, "T3", Part(xml, "T3").Replace("Level_High", "Level_Max")).Xml, Merge(xml, "T3", now).Xml);
        }

        [Fact]
        public void A_renamed_step_takes_its_structure_in_the_interface_along()
        {
            // V20 and V21, 2026-12-30: renamed only in the sequence, the old structure stayed beside the new one, and the block compiled
            var xml = Fixture();
            var merged = Merge(xml, "S2", Part(xml, "S2").Replace("Name=\"Fill\"", "Name=\"Fill_Tank\""));
            Assert.Equal(new[] { "Fill → Fill_Tank" }, merged.Renamed);
            Assert.Contains("sequence: Fill → Fill_Tank", NetworkEdit.Changes(xml, merged.Xml));      // "CHART1" says nothing to a technician
            Assert.Contains("<Member Name=\"Fill_Tank\" Datatype=\"G7_StepPlus_V6\"", merged.Xml);
            Assert.DoesNotContain("Name=\"Fill\"", merged.Xml);
            Assert.Equal(2, merged.Xml.Split(new[] { "\"Fill_Tank\"" }, StringSplitOptions.None).Length - 1);
        }

        [Fact]
        public void A_name_that_is_taken_or_read_by_the_block_itself_is_refused()
        {
            var xml = Fixture();
            string Named(string from, string name) => Part(from, "S2").Replace("Name=\"Fill\"", "Name=\"" + name + "\"");
            Assert.Contains("already uses that name", Refused(xml, "S2", Named(xml, "drain")));
            Assert.Contains("already uses that name", Refused(xml, "S2", Named(xml, "OFF_SQ")));
            var reads = xml.Replace("<Access Scope=\"GlobalVariable\" UId=\"21\">\r\n", "<Access Scope=\"GlobalVariable\" UId=\"21\">\n")
                           .Replace("<Component Name=\"Level_Low\" />", "<Component Name=\"Fill\" /><Component Name=\"X\" />");
            var at = reads.LastIndexOf("GlobalVariable", reads.IndexOf("<Component Name=\"Fill\" />", StringComparison.Ordinal), StringComparison.Ordinal);
            reads = reads.Substring(0, at) + "LocalVariable" + reads.Substring(at + "GlobalVariable".Length);
            Assert.Contains("own logic reads #Fill", Refused(reads, "S2", Named(reads, "Fill_Tank")));
            var token = xml.Replace("&quot;Mixer&quot;", "#Fill.X");
            Assert.Contains("own logic reads #Fill", Refused(token, "S2", Named(token, "Fill_Tank")));
        }

        [Fact]
        public void The_structure_of_the_sequence_is_not_changed()
        {
            var xml = Fixture();
            string s2 = Part(xml, "S2"), t3 = Part(xml, "T3");
            Assert.Contains("Number cannot change", Refused(xml, "S2", s2.Replace("Number=\"2\"", "Number=\"9\"")));
            Assert.Contains("Init cannot change", Refused(xml, "S2", s2.Replace("Init=\"false\"", "Init=\"true\"")));
            Assert.Contains("must be one <Step>", Refused(xml, "S2", t3));
            Assert.Contains("There is no step S77", Refused(xml, "S77", s2));
            Assert.Contains("not valid XML", Refused(xml, "S2", s2 + s2));
            Assert.Contains("exactly one TrCoil", Refused(xml, "T3", t3.Replace("TrCoil", "Coil")));
            Assert.Contains("exactly one IlCoil", Refused(xml, "S2", s2.Replace("IlCoil", "SvCoil")));
            Assert.Contains("must keep its <Interlocks>", Refused(xml, "S2", s2.Replace("Interlocks>", "Interlocked>")));
            Assert.Contains("<Actions>", Refused(xml, "S2", s2.Replace("Actions>", "Action_s>")));
            Assert.Contains("the same as in the block", Refused(xml, "S2", s2));
        }

        /// <summary>A step and its transition as Claude makes them: a neighbour's, with other names and without the number.</summary>
        static string NewStep(string xml, string step = "Rinse", string transition = "Rinsed") =>
            Part(xml, "S3").Replace("Name=\"Drain\"", "Name=\"" + step + "\"").Replace(" Number=\"3\"", "") +
            Part(xml, "T4").Replace("Name=\"Empty\"", "Name=\"" + transition + "\"").Replace(" Number=\"4\"", "");

        static GraphEdit.Result Put(string xml, string after, string step) => GraphEdit.Merge(xml, new[] { new GraphEdit.Edit { Part = after, Xml = step, Action = "insert_after" } });
        static GraphEdit.Result Take(string xml, string part) => GraphEdit.Merge(xml, new[] { new GraphEdit.Edit { Part = part, Action = "delete" } });
        static string No(Func<GraphEdit.Result> edit) { var message = Assert.Throws<UserError>(() => edit()).Message; Assert.Contains("Nothing was changed", message); return message; }

        static List<string> Ways(string xml) => System.Text.RegularExpressions.Regex.Matches(xml, "<Connection>.*?</Connection>", System.Text.RegularExpressions.RegexOptions.Singleline).Cast<System.Text.RegularExpressions.Match>()
            .Select(m => string.Join(">", System.Text.RegularExpressions.Regex.Matches(m.Value, "<([STB])\\w+Ref Number=\"(\\d+)\"").Cast<System.Text.RegularExpressions.Match>().Select(r => r.Groups[1].Value + r.Groups[2].Value))).ToList();

        static List<string> Structures(string xml) => System.Text.RegularExpressions.Regex.Matches(xml, "<Member Name=\"([^\"]*)\" Datatype=\"G7_(Step|Transition)").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).ToList();

        [Theory]
        [InlineData("V20", "T2", "T2", "S3")]
        [InlineData("V21", "T2", "T2", "S3")]
        [InlineData("V20", "S2", "T3", "B2")]       // after a step: after its transition, here the last of its path
        [InlineData("V21", "T5", "T5", "B3")]
        public void A_step_and_its_transition_are_put_in_and_taken_out_again(string version, string after, string from, string to)
        {
            var xml = Fixture(version);
            var put = Put(xml, after, NewStep(xml));
            Assert.Equal("S7 (Rinse) and T7 (Rinsed) added after " + from, put.Structure);
            var ways = Ways(xml);
            var at = ways.IndexOf(from + ">" + to);
            ways.RemoveAt(at);
            ways.InsertRange(at, new[] { from + ">S7", "S7>T7", "T7>" + to });
            Assert.Equal(ways, Ways(put.Xml));
            Assert.Equal(Structures(xml).Concat(new[] { "Rinse", "Rinsed" }).OrderBy(n => n), Structures(put.Xml).OrderBy(n => n));
            Assert.Contains(NetworkEdit.Changes(xml, put.Xml), l => l.Contains("Rinse"));
            Assert.Equal(xml, Take(put.Xml, "S7").Xml);
        }

        [Theory]
        [InlineData("V20")]
        [InlineData("V21")]
        public void A_new_step_is_retentive_when_the_others_are(string version)
        {
            // the owner's real sequence, 2027-01-02: "The internal parameters have different retentivity settings"
            static string[] Kept(string x) => System.Text.RegularExpressions.Regex.Matches(x, "<Member Name=\"[^\"]*\" Datatype=\"(?:&quot;)?G7_(?:Step|Transition)[^<>]*>").Cast<System.Text.RegularExpressions.Match>()
                .Select(m => m.Value.Contains(" Remanence=\"Retain\"") ? "Retain" : "").ToArray();
            var plain = Fixture(version);
            Assert.All(Kept(Put(plain, "T2", NewStep(plain)).Xml), k => Assert.Equal("", k));
            var xml = System.Text.RegularExpressions.Regex.Replace(plain, "(<Member Name=\"[^\"]*\" Datatype=\"G7_[^\"]*\"(?: Version=\"[^\"]*\")?)", "$1 Remanence=\"Retain\"");
            var put = Put(xml, "T2", NewStep(xml)).Xml;
            Assert.Equal(Kept(xml).Length + 2, Kept(put).Length);
            Assert.All(Kept(put), k => Assert.Equal("Retain", k));
            Assert.Equal(xml, Take(put, "S7").Xml);
        }

        [Fact]
        public void A_step_that_was_there_is_taken_out_with_its_structures()
        {
            var xml = Fixture();
            var gone = Take(xml, "S2");
            Assert.Equal("S2 (Fill) and its transition T3 (Full) taken out", gone.Structure);
            Assert.Equal(Ways(xml).Where(w => w != "S2>T3" && w != "T3>B2").Select(w => w == "T1>S2" ? "T1>B2" : w), Ways(gone.Xml));
            Assert.Equal(Structures(xml).Where(n => n != "Fill" && n != "Full"), Structures(gone.Xml));
            Assert.DoesNotContain("Level_High", gone.Xml);
        }

        [Fact]
        public void A_free_number_is_taken_and_a_given_one_is_checked()
        {
            var xml = Fixture();
            string With(string number) => NewStep(xml).Replace("<Step ", "<Step Number=\"" + number + "\" ");
            Assert.StartsWith("S31 ", Put(xml, "T2", With("31")).Structure);
            Assert.Contains("S4 is already", No(() => Put(xml, "T2", With("4"))));
            Assert.Contains("1 to 999", No(() => Put(xml, "T2", With("1000"))));
            var full = Put(xml, "T2", With("999")).Xml;
            Assert.StartsWith("S7 (Again) and T8 (Again_Done)", Put(full, "T2", NewStep(xml, "Again", "Again_Done")).Structure);
        }

        [Fact]
        public void Where_a_step_cannot_go_in_it_says_why()
        {
            var xml = Fixture();
            var step = NewStep(xml);
            Assert.Contains("no single connection", No(() => Put(xml.Replace("<TransitionRef Number=\"2\" />", "<TransitionRef Number=\"1\" />"), "T1", step)));
            Assert.Contains("a branch begins", No(() => Put(xml, "S1", step)));
            Assert.Contains("a jump", No(() => Put(Jump(xml), "T6", step)));
            Assert.Contains("no transition T77", No(() => Put(xml, "T77", step)));
            Assert.Contains("already uses that name", No(() => Put(xml, "T2", NewStep(xml, "Fill"))));
            Assert.Contains("already uses that name", No(() => Put(xml, "T2", NewStep(xml, "Rinse", "rinse"))));
            Assert.Contains("needs a Name", No(() => Put(xml, "T2", NewStep(xml, ""))));
            Assert.Contains("Init", No(() => Put(xml, "T2", step.Replace("Init=\"false\"", "Init=\"true\""))));
            Assert.Contains("one <Step> and", No(() => Put(xml, "T2", Part(xml, "S3"))));
            Assert.Contains("not valid XML", No(() => Put(xml, "T2", step + "<")));
            Assert.Contains("exactly one TrCoil", No(() => Put(xml, "T2", step.Replace("TrCoil", "Coil"))));
        }

        /// <summary>The last transition jumps back to the initial step, as real sequences do.</summary>
        static string Jump(string xml)
        {
            var at = xml.LastIndexOf("<LinkType>Direct", StringComparison.Ordinal);
            return xml.Substring(0, at) + "<LinkType>Jump" + xml.Substring(at + "<LinkType>Direct".Length);
        }

        [Fact]
        public void Which_step_stays_in_it_says_why()
        {
            var xml = Fixture();
            Assert.Contains("initial step", No(() => Take(xml, "S1")));
            Assert.Contains("branch begins or ends before", No(() => Take(xml, "S4")));
            Assert.Contains("name that step", No(() => Take(xml, "T3")));
            Assert.Contains("no step S77", No(() => Take(xml, "S77")));
            var longer = Put(xml, "T2", NewStep(xml)).Xml;
            var at = longer.LastIndexOf("<StepRef Number=\"1\" />", StringComparison.Ordinal);
            Assert.Contains("a jump goes to it (from T6)", No(() => Take(Jump(longer.Substring(0, at) + "<StepRef Number=\"7\" />" + longer.Substring(at + 23)), "S7")));
            Assert.Contains("reads #Fill", No(() => Take(xml.Replace("Token Text=\"&quot;Mixer&quot;\"", "Token Text=\"#Fill.X\""), "S2")));
            Assert.Contains("reads #Full", No(() => Take(xml.Replace("<Access Scope=\"GlobalVariable\" UId=\"21\"><Symbol><Component Name=\"Temp_OK\"", "").Replace("Token Text=\"&quot;Mixer&quot;\"", "Token Text=\"#Full.TT\""), "S2")));
            Assert.Contains("names it (S2)", No(() => Take(xml.Replace("Token Text=\"&quot;Mixer&quot;\"", "Token Text=\"S2\""), "S2")));
            // what only the step itself reads goes with it
            Assert.NotNull(Take(xml.Replace("Token Text=\"&quot;Fill_Timeout&quot;\"", "Token Text=\"#Fill.X\""), "S2").Structure);
        }

        [Fact]
        public void A_step_is_added_or_taken_out_alone()
        {
            JsonObject Edit(string action, string part) => new JsonObject { ["action"] = action, ["part"] = part, ["xml"] = "<x/>" };
            Assert.Contains("a call of its own", Assert.Throws<UserError>(() => GraphEdit.ParseEdits(new JsonArray(Edit("delete", "S2"), Edit("replace", "S3")))).Message);
            Assert.Contains("one <Step> and", Assert.Throws<UserError>(() => GraphEdit.ParseEdits(new JsonArray(new JsonObject { ["action"] = "insert_after", ["part"] = "T2" }))).Message);
        }

        [Fact]
        public void Languages_the_new_xml_does_not_name_are_kept()
        {
            var xml = WithComment(Fixture());
            var changed = Part(xml, "T3").Replace("Level_High", "Level_Max");
            var german = "<MultiLanguageText Lang=\"de-DE\">Tank voll</MultiLanguageText>";
            Assert.Contains(german, Part(Merge(xml, "T3", changed.Replace(german, "")).Xml, "T3"));
            var without = changed.Substring(0, changed.IndexOf("<Comment>", StringComparison.Ordinal)) + changed.Substring(changed.IndexOf("</Comment>", StringComparison.Ordinal) + 10);
            Assert.Contains("Tank full</MultiLanguageText>" + german, Part(Merge(xml, "T3", without).Xml, "T3"));
            Assert.DoesNotContain("Tank voll", Merge(xml, "T3", changed.Replace("Tank voll", "")).Xml);      // sent empty: emptied
        }

        [Fact]
        public void The_tools_read_the_sequence_and_change_one_transition()
        {
            using (var session = new TiaSession())
            {
                var server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
                (bool error, string text) Raw(string tool, JsonObject args)
                {
                    var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                    var result = server.HandleLine(request.ToJsonString())!["result"]!;
                    return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
                }
                JsonNode Call(string tool, JsonObject args) { var (error, text) = Raw(tool, args); Assert.False(error, tool + ": " + text); return JsonNode.Parse(text)!; }
                string Error(string tool, JsonObject args) { var (error, text) = Raw(tool, args); Assert.True(error, tool + ": " + text); return text; }
                JsonObject Edit(string part, string xml, string action = "replace") =>
                    new JsonObject { ["name"] = "ZZ_Run_Graph", ["edits"] = new JsonArray(new JsonObject { ["action"] = action, ["part"] = part, ["xml"] = xml }) };

                Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
                Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture() });

                var overview = Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_Run_Graph" });
                Assert.Equal(6, overview["steps"]!.AsArray().Count);
                var fill = overview["steps"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "Fill")!;
                Assert.Equal("T3", fill["transitions_after"]!.AsArray().Single()!.GetValue<string>());
                Assert.Contains("Tank_Lid_Closed", fill["interlock"]![0]!.GetValue<string>());
                Assert.Contains("Level_High", overview["transitions"]!.AsArray().Single(t => t!["transition"]!.GetValue<string>() == "T3")!["operands"]![0]!.GetValue<string>());

                var parts = Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_Run_Graph", ["part"] = "S2, T3" })["parts"]!.AsArray();
                Assert.Equal(new[] { "S2", "T3" }, parts.Select(p => p!["part"]!.GetValue<string>()));
                var t3 = parts[1]!["xml"]!.GetValue<string>();

                Assert.Contains("use part", Error("tia_read_networks", new JsonObject { ["name"] = "ZZ_Run_Graph", ["from"] = 1 }));
                Assert.Contains("give 'part'", Error("tia_edit_networks", new JsonObject { ["name"] = "ZZ_Run_Graph", ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 1 }) }));
                Assert.Contains("name that step", Error("tia_edit_networks", Edit("T3", t3, "delete")));
                Assert.Contains("'insert_after' and 'delete' work", Error("tia_edit_networks", Edit("T3", t3, "insert_before")));
                Assert.Contains("for example S7 or T3", Error("tia_edit_networks", Edit("7", t3)));

                var edited = Call("tia_edit_networks", Edit("T3", t3.Replace("Level_High", "Level_Max")));
                Assert.Equal("T3 (Full)", edited["edits"]![0]!.GetValue<string>());
                Assert.NotNull(edited["backup"]);
                Assert.Null(edited["interface_changed"]);
                Assert.Contains("Level_Max", edited["changes"]!.ToJsonString());

                var s2 = parts[0]!["xml"]!.GetValue<string>();
                Assert.Contains("sequence starts anew", Call("tia_edit_networks", Edit("S2", s2.Replace("Name=\"Fill\"", "Name=\"Fill_Tank\"")))["interface_changed"]!.GetValue<string>());

                // one step more and less: the block is the one before again
                var before = Call("tia_export_xml", new JsonObject { ["name"] = "ZZ_Run_Graph", ["whole"] = true })["content"]!.GetValue<string>();
                var more = Call("tia_edit_networks", Edit("T2", NewStep(Fixture()), "insert_after"));
                Assert.Equal(new[] { "S7 (Rinse)", "T7 (Rinsed)" }, more["edits"]!.AsArray().Select(e => e!.GetValue<string>()));
                Assert.Contains("starts anew", more["interface_changed"]!.GetValue<string>());
                Assert.Contains("Rinse", more["changes"]!.ToJsonString());
                var seven = Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_Run_Graph" })["steps"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "Rinse")!;
                Assert.Equal("T7", seven["transitions_after"]!.AsArray().Single()!.GetValue<string>());
                Call("tia_edit_networks", new JsonObject { ["name"] = "ZZ_Run_Graph", ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["part"] = "S7" }) });
                Assert.Equal(before, Call("tia_export_xml", new JsonObject { ["name"] = "ZZ_Run_Graph", ["whole"] = true })["content"]!.GetValue<string>());

                // review mode: a second change goes into the one that waits
                Staging.Forced = true;
                Assert.True(Call("tia_edit_networks", Edit("T3", t3.Replace("Level_High", "Level_Top")))["staged"]!.GetValue<bool>());
                Assert.True(Call("tia_edit_networks", Edit("S2", s2.Replace("Name=\"Fill\"", "Name=\"Fill_Now\"")))["updated_pending_change"]!.GetValue<bool>());
                var waiting = Staging.Payload(Staging.Pending(session.ResolvePlc(null)).Single());
                Assert.Contains("Level_Top", waiting);
                Assert.Contains("<Member Name=\"Fill_Now\"", waiting);
            }
        }
    }
}
