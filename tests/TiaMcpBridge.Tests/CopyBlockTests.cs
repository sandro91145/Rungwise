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
    /// <summary>Findings of the first big-block test on a real project: copying, inconsistent blocks, discard after apply.</summary>
    public class CopyBlockTests : IDisposable
    {
        readonly string workDir;
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        public CopyBlockTests()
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
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "AlarmsContainer.xml")), ["folder"] = "Machine" });
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            ChangeLog.FilePath = null;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        (bool error, string text) CallRaw(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = server.HandleLine(request.ToJsonString())!["result"]!;
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        JsonNode Call(string tool, JsonObject args)
        {
            var (error, text) = CallRaw(tool, args);
            Assert.False(error, tool + ": " + text);
            return text.TrimStart().StartsWith("{") ? JsonNode.Parse(text) : JsonValue.Create(text);
        }

        PlcRef Plc => session.ResolvePlc(null);

        [Fact]
        public void Copy_block_inside_the_bridge_with_a_free_number_in_the_same_folder()
        {
            var copy = Call("tia_copy_block", new JsonObject { ["source"] = "AlarmsContainer", ["new_name"] = "ZZ_Copy_Alarms" })!;
            Assert.Equal(9000, copy["number"]!.GetValue<int>());
            var found = PlcOps.FindBlockOrType(Plc, "ZZ_Copy_Alarms");
            Assert.NotNull(found);
            Assert.Equal("Machine", found.Folder);
            Assert.Equal(9000, Late.TryGet(found.Item, "Number"));
            // same networks as the original, original untouched
            var original = SimaticMl.Parse(PlcOps.ExportXml(PlcOps.FindBlockOrType(Plc, "AlarmsContainer").Item, false));
            var copied = SimaticMl.Parse(PlcOps.ExportXml(found.Item, false));
            Assert.DoesNotContain(BlockDiff.Compare(original, copied).Parts, p => p.Kind != DiffKind.Same);
            Assert.Equal("AlarmsContainer", original.Name);
        }

        [Fact]
        public void Copy_refuses_used_names_and_numbers()
        {
            Assert.True(CallRaw("tia_copy_block", new JsonObject { ["source"] = "AlarmsContainer", ["new_name"] = "AlarmsContainer" }).error);
            var used = Late.TryGet(PlcOps.FindBlockOrType(Plc, "AlarmsContainer").Item, "Number");
            var (error, text) = CallRaw("tia_copy_block", new JsonObject { ["source"] = "AlarmsContainer", ["new_name"] = "ZZ_X", ["number"] = (int)used });
            Assert.True(error);
            Assert.Contains("already used", text);
        }

        [Fact]
        public void Copy_waits_in_review_mode()
        {
            Staging.Forced = true;
            Call("tia_copy_block", new JsonObject { ["source"] = "AlarmsContainer", ["new_name"] = "ZZ_Copy_Alarms", ["folder"] = "Tests" });
            Assert.Null(PlcOps.FindBlockOrType(Plc, "ZZ_Copy_Alarms"));
            var pending = Assert.Single(Staging.List(pendingOnly: true));
            Staging.Apply(session, pending);
            Assert.Equal("Tests", PlcOps.FindBlockOrType(Plc, "ZZ_Copy_Alarms").Folder);
        }


        [Fact]
        public void Copies_staged_in_a_row_get_different_numbers()
        {
            // seen on V20: three copies staged in a row all chose FB 9001; the second and third were refused
            Staging.Forced = true;
            var first = Call("tia_copy_block", new JsonObject { ["source"] = "AlarmsContainer", ["new_name"] = "ZZ_Copy_1" })!["number"]!.GetValue<int>();
            var second = Call("tia_copy_block", new JsonObject { ["source"] = "AlarmsContainer", ["new_name"] = "ZZ_Copy_2" })!["number"]!.GetValue<int>();
            Assert.NotEqual(first, second);
            foreach (var change in Staging.List(pendingOnly: true)) Staging.Apply(session, change);
            Assert.Equal(second, Late.TryGet(PlcOps.FindBlockOrType(Plc, "ZZ_Copy_2").Item, "Number"));
        }
        [Fact]
        public void An_inconsistent_block_is_compiled_before_it_is_read()
        {
            var item = PlcOps.FindBlockOrType(Plc, "AlarmsContainer").Item;
            item.GetType().GetProperty("IsConsistent")!.GetSetMethod(true)!.Invoke(item, new object[] { false });   // e.g. right after an import
            var overview = Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer" })!;
            Assert.Equal(3, overview["network_count"]!.GetValue<int>());
            Assert.Equal(true, Late.TryGet(item, "IsConsistent"));
        }

        [Fact]
        public void A_network_too_big_for_an_answer_still_says_which_asked_networks_are_missing()
        {
            // reviewer, 2026-12-22: networks 1-3 asked, the first too big: the answer did not say that 2 and 3 were not in it
            string Unit(int id, int size) => "<SW.Blocks.CompileUnit ID=\"" + id + "\"><AttributeList><NetworkSource><Part Name=\"" + new string('x', size) +
                                             "\"/></NetworkSource><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>";
            var xml = "<Document><SW.Blocks.FC ID=\"0\"><AttributeList><Name>Big</Name></AttributeList><ObjectList>" + Unit(1, 150000) + Unit(2, 10) + Unit(3, 10) + "</ObjectList></SW.Blocks.FC></Document>";
            System.Collections.Generic.Dictionary<string, object> Read(int from, int to) =>
                NetworkEdit.ReadUnits(new System.Collections.Generic.Dictionary<string, object> { ["name"] = "Big", ["language"] = "FBD" }, xml, System.Xml.Linq.XDocument.Parse(xml), "Big", from, to, false, null);
            Assert.EndsWith(" Networks 2–3 are not in this answer (too long for one answer): go on with from=2.", (string)Read(1, 3)["content_left_out"]);
            Assert.DoesNotContain("go on with", (string)Read(1, 1)["content_left_out"]);
            Assert.False(Read(2, 3).ContainsKey("content_left_out"));
        }

        [Theory]
        [InlineData("SCL", 40000, false, "tia_read_block returns the block's source, in parts.")]
        [InlineData("FBD", 40000, true, "overview=true with from=1 and to=1")]
        [InlineData("STL", 40000, true, "tia_read_block with from_line=1")]
        [InlineData("FBD", 150000, false, "A change in this network is made in TIA Portal.")]
        [InlineData("STL", 150000, false, "tia_read_block with from_line=1")]
        public void One_network_too_big_for_an_answer_says_what_to_read_instead(string language, int size, bool sent, string says)
        {
            // V20, a real project, 2026-12-22: an SCL block is one network, and its SimaticML came as 907 KB in one answer
            var xml = "<Document><SW.Blocks.FC ID=\"0\"><AttributeList><Name>Big</Name></AttributeList><ObjectList><SW.Blocks.CompileUnit ID=\"1\"><AttributeList><NetworkSource>" +
                      "<Part Name=\"" + new string('x', size) + "\"/>" + "</NetworkSource><ProgrammingLanguage>" + language + "</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FC></Document>";
            var answer = NetworkEdit.ReadUnits(new System.Collections.Generic.Dictionary<string, object> { ["name"] = "Big", ["language"] = language }, xml,
                                               System.Xml.Linq.XDocument.Parse(xml), "Big", 1, 999, false, null);
            var network = ((System.Collections.Generic.List<System.Collections.Generic.Dictionary<string, object>>)answer["networks"]).Single();
            Assert.Equal(sent, network.ContainsKey("xml"));
            Assert.Contains(says, (string)answer[sent ? "hint" : "content_left_out"]);
            Assert.True(sent || Mcp.McpServer.AnswerBytes(answer) < 2000);
        }

        [Fact]
        public void The_overview_of_a_block_with_hundreds_of_networks_comes_in_pages()
        {
            // seen on V20: a 383-network STL block; the overview listed every network in one answer
            var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "AlarmsContainer.xml"));   // 3 networks
            var copy = NetworkEdit.Units(System.Xml.Linq.XDocument.Parse(xml))[0].ToString();
            var edits = Enumerable.Range(0, 317).Select(_ => new NetworkEdit.Edit { Action = "insert_after", Network = 3, Xml = copy }).ToArray();
            var big = NetworkEdit.Merge(xml, edits, out _, out var count).Replace("<Name>AlarmsContainer</Name>", "<Name>ZZ_Big</Name>")
                                .Replace("<Number>200</Number>", "<Number>201</Number>");                     // its own number
            Assert.Equal(320, count);
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = big });

            var first = Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_Big" })!;
            Assert.Equal(320, first["network_count"]!.GetValue<int>());
            Assert.Equal(NetworkEdit.MaxOverviewRows, first["networks"]!.AsArray().Count);
            Assert.Contains("overview=true with from=151", first["hint"]!.GetValue<string>());

            var last = Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_Big", ["from"] = 301, ["overview"] = true })!;
            var rows = last["networks"]!.AsArray();
            Assert.Equal(20, rows.Count);
            Assert.Equal(301, rows[0]!["network"]!.GetValue<int>());
            Assert.Null(rows[0]!["xml"]);                                   // overview rows, not SimaticML
            Assert.DoesNotContain("not in this overview", last["hint"]!.GetValue<string>());

            // tia_read_block returned the whole block too (ZZ_Big_STL: about 20 KB); now it points to the networks
            var read = Call("tia_read_block", new JsonObject { ["name"] = "ZZ_Big" })!;
            Assert.Null(read["content"]);
            Assert.Contains("tia_read_networks with name='ZZ_Big'", read["content_left_out"]!.GetValue<string>());
            var everything = Call("tia_read_block", new JsonObject { ["name"] = "ZZ_Big", ["whole"] = true })!;
            Assert.True(everything["content"]!.GetValue<string>().Length > PlcOps.MaxReadChars);
            // a small block still comes whole
            var small = NetworkEdit.Merge(xml, new[] { 2, 3 }.Select(n => new NetworkEdit.Edit { Action = "delete", Network = n }).ToArray(), out _, out _);
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = small });
            Assert.NotNull(Call("tia_read_block", new JsonObject { ["name"] = "AlarmsContainer" })?["content"]);
        }

        [Fact]
        public void A_big_SCL_source_comes_in_parts_that_make_the_whole()
        {
            // two real projects, 2026-12-20: three SCL blocks came as answers of 86 to 93 KB, with nothing that said so
            var source = "FUNCTION_BLOCK \"ZZ_Long\"\r\nVERSION : 0.1\r\n   VAR_INPUT\r\n      Start : Bool;\r\n   END_VAR\r\nBEGIN\r\n" +
                         string.Concat(Enumerable.Range(1, 2500).Select(i => "   \"Tür_DB\".value[" + i + "] := #Start;  // " + i + "\r\n")) + "END_FUNCTION_BLOCK\r\n";
            Call("tia_write_source", new JsonObject { ["source"] = source, ["compile"] = false });
            var whole = Call("tia_read_block", new JsonObject { ["name"] = "ZZ_Long", ["whole"] = true })!;
            Assert.Null(whole["next"]);
            var all = whole["content"]!.GetValue<string>();
            Assert.Contains("value[2500]", all);

            var parts = new System.Collections.Generic.List<string>();
            int? from = null;
            while (true)
            {
                var ask = new JsonObject { ["name"] = "ZZ_Long" };
                if (from != null) ask["from_line"] = from;
                var part = Call("tia_read_block", ask)!;
                Assert.True(TiaMcpBridge.Mcp.McpServer.AnswerBytes(part) < 60000);
                parts.Add(part["content"]!.GetValue<string>());
                if (part["next"] == null) break;
                Assert.Contains("Only a part", part["next"]!.GetValue<string>());
                from = int.Parse(System.Text.RegularExpressions.Regex.Match(part["next"]!.GetValue<string>(), @"from_line=(\d+)").Groups[1].Value);
                Assert.True(parts.Count < 20, "the parts do not end");
            }
            Assert.True(parts.Count > 1);
            Assert.Equal(all, string.Join("\n", parts));
        }

        [Fact]
        public void A_block_whose_XML_grows_over_the_limit_when_sent_is_left_out_too()
        {
            // the same projects: FBD blocks under 60,000 characters of XML were answers of up to 64,677 bytes
            System.Collections.Generic.Dictionary<string, object> Read(string content) => PlcOps.Capped(new System.Collections.Generic.Dictionary<string, object>
                { ["name"] = "Big", ["language"] = "FBD", ["format"] = "xml", ["content"] = content }, whole: false);
            Assert.True(Read(new string('x', PlcOps.MaxReadXmlChars - 1000)).ContainsKey("content"));
            Assert.Contains("tia_read_networks with name='Big'", (string)Read(new string('"', PlcOps.MaxReadXmlChars - 1000))["content_left_out"]);
        }

        [Fact]
        public void Hundreds_of_identical_compile_messages_become_one()
        {
            // seen on V20: one undefined tag on 286 lines gave 200 copies of "Tag "ZZ_NoTag" not defined." (and 87 more cut off)
            Dictionary<string, object> M(string location, string description, string state = "Error") =>
                new Dictionary<string, object> { ["state"] = state, ["location"] = location, ["description"] = description };
            var messages = Enumerable.Range(2, 286).Select(line => M("PLC_1 > Program blocks > ZZ_Many (FC16) > " + line, "Tag \"ZZ_NoTag\" not defined.")).ToList();
            messages.Insert(100, M("PLC_1 > Program blocks > ZZ_Many (FC16) > 500", "Tag \"ZZ_NoTag\" not defined."));
            messages.Add(M("PLC_1 > Program blocks > ZZ_Other (FC17) > 4", "Data type Intt is unknown."));
            messages.Add(M("PLC_1 > General warnings", "Inputs or outputs are used that do not exist in the configured hardware.", "Warning"));

            var grouped = PlcOps.GroupMessages(messages);
            Assert.Equal(3, grouped.Count);
            Assert.Equal("PLC_1 > Program blocks > ZZ_Many (FC16)", grouped[0]["location"]);
            Assert.Equal(287, grouped[0]["count"]);
            Assert.Equal("2–101, 500, 102–287", grouped[0]["at"]);
            Assert.Equal("PLC_1 > Program blocks > ZZ_Other (FC17) > 4", grouped[1]["location"]);   // a single one stays as it was
            Assert.False(grouped[1].ContainsKey("count"));
            Assert.Equal("Warning", grouped[2]["state"]);
        }

        [Fact]
        public void An_applied_change_cannot_be_discarded_afterwards()
        {
            Staging.Forced = true;
            Call("tia_copy_block", new JsonObject { ["source"] = "AlarmsContainer", ["new_name"] = "ZZ_Copy_Alarms" });
            var seenInTheList = Staging.List(pendingOnly: true).Single();     // the app shows it as pending ...
            Staging.Apply(session, Staging.Find(seenInTheList.Id));           // ... while it is applied elsewhere
            Assert.Throws<UserError>(() => Staging.Discard(seenInTheList));
            Assert.Equal(Staging.States.Applied, Staging.Find(seenInTheList.Id).Status);
        }

        [Fact]
        public void Write_tools_refuse_a_graph_block_and_say_what_to_do_instead()
        {
            var xml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Document><SW.Blocks.FB ID=""0""><AttributeList><Name>Sequence_A</Name><Number>60</Number><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList>
<ObjectList><SW.Blocks.CompileUnit ID=""1"" CompositionName=""CompileUnits""><AttributeList><NetworkSource>
<Graph xmlns=""http://www.siemens.com/automation/Openness/SW/NetworkSource/Graph/v5""><Sequence><Steps><Step Number=""1"" Init=""true"" Name=""Home"" /></Steps>
<Transitions><Transition Name=""Start"" Number=""1"" ProgrammingLanguage=""FBD"" /></Transitions></Sequence></Graph>
</NetworkSource><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB></Document>";
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml });

            var call = CallRaw("tia_add_call", new JsonObject { ["block"] = "Sequence_A", ["call"] = "AlarmsContainer" });
            Assert.True(call.error);
            Assert.Contains("step action", call.text);                                  // not "write the call in SCL"
            Assert.True(CallRaw("tia_edit_networks", new JsonObject { ["name"] = "Sequence_A", ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 1 }) }).error);
            Assert.Equal("S1", Call("tia_read_networks", new JsonObject { ["name"] = "Sequence_A" })!["steps"]![0]!["step"]!.GetValue<string>());   // read since item 48
            Assert.True(CallRaw("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"Sequence_A\"\nVERSION : 0.1\nBEGIN\nEND_FUNCTION_BLOCK\n" }).error);
            Assert.Equal("GRAPH", Call("tia_read_block", new JsonObject { ["name"] = "Sequence_A" })!["language"]!.GetValue<string>());
        }

        [Fact]
        public void A_big_block_is_exported_like_it_is_read_not_whole()
        {
            // found while checking the tool descriptions: tia_read_block leaves the content of a big block out (a 248 KB GRAPH
            // export flooded the answer), but tia_export_xml still returned any block whole
            var xml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Document><SW.Blocks.FB ID=""0""><AttributeList><Name>Sequence_B</Name><Number>61</Number><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList>
<ObjectList><SW.Blocks.CompileUnit ID=""1"" CompositionName=""CompileUnits""><AttributeList><NetworkSource>
<Graph xmlns=""http://www.siemens.com/automation/Openness/SW/NetworkSource/Graph/v5""><Sequence><Steps><Step Number=""1"" Init=""true"" Name=""Home"" /></Steps>
<Transitions><Transition Name=""Start"" Number=""1"" ProgrammingLanguage=""FBD"" /></Transitions></Sequence></Graph>
</NetworkSource><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB></Document>"
                .Replace("<Sequence>", "<Sequence><!--" + new string('x', PlcOps.MaxReadXmlChars) + "-->");
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml });

            var capped = Call("tia_export_xml", new JsonObject { ["name"] = "Sequence_B" })!;
            Assert.Null(capped["content"]);
            Assert.Equal("1 Home", capped["steps"]![0]!["step"]!.GetValue<string>());
            Assert.Contains("whole=true", capped["content_left_out"]!.GetValue<string>());

            var whole = Call("tia_export_xml", new JsonObject { ["name"] = "Sequence_B", ["whole"] = true })!;
            Assert.True(whole["content"]!.GetValue<string>().Length > PlcOps.MaxReadXmlChars);
        }
    }
}
