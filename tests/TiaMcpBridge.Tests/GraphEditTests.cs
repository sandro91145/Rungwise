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
                Assert.Contains("only action 'replace'", Error("tia_edit_networks", Edit("T3", t3, "delete")));
                Assert.Contains("for example S7 or T3", Error("tia_edit_networks", Edit("7", t3)));

                var edited = Call("tia_edit_networks", Edit("T3", t3.Replace("Level_High", "Level_Max")));
                Assert.Equal("T3 (Full)", edited["edits"]![0]!.GetValue<string>());
                Assert.NotNull(edited["backup"]);
                Assert.Null(edited["interface_changed"]);
                Assert.Contains("Level_Max", edited["changes"]!.ToJsonString());

                var s2 = parts[0]!["xml"]!.GetValue<string>();
                Assert.Contains("sequence starts anew", Call("tia_edit_networks", Edit("S2", s2.Replace("Name=\"Fill\"", "Name=\"Fill_Tank\"")))["interface_changed"]!.GetValue<string>());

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
