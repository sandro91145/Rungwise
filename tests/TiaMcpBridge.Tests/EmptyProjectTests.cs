using System;
using System.IO;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// A project with no PLC, a PLC with no blocks and an empty tag table: every read tool answers plainly instead of an
    /// error or an empty answer that looks like a failure (reviewer, 2026-12-14).
    /// </summary>
    public class EmptyProjectTests : IDisposable
    {
        readonly TiaSession session;
        readonly McpServer server;
        readonly string workDir;
        int nextId = 1;

        public EmptyProjectTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            session = new TiaSession();
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            Call("tia_connect", "{\"mode\":\"start\",\"with_ui\":false}");
            Call("tia_create_project", "{\"directory\":" + JsonValue.Create(workDir).ToJsonString() + ",\"name\":\"Empty\"}");
        }

        public void Dispose()
        {
            ChangeLog.FilePath = null;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        (bool isError, string text) CallRaw(string tool, string args)
        {
            var line = "{\"jsonrpc\":\"2.0\",\"id\":" + nextId++ + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + args + "}}";
            var result = Assert.IsType<JsonObject>(server.HandleLine(line))["result"]!;
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        JsonNode Call(string tool, string args = "{}")
        {
            var (error, text) = CallRaw(tool, args);
            Assert.False(error, tool + ": " + text);
            return JsonNode.Parse(text)!;
        }

        [Theory]
        [InlineData("tia_list_plcs", "plcs")]
        [InlineData("tia_list_blocks", "items")]
        [InlineData("tia_list_tags", "tables")]
        [InlineData("tia_compile", "messages")]
        [InlineData("tia_find_references", "usages")]
        public void A_project_with_no_PLC_is_said_plainly_by_every_listing_tool(string tool, string list)
        {
            var answer = Call(tool, tool == "tia_find_references" ? "{\"operand\":\"Motor\"}" : "{}");
            Assert.Equal(0, answer["count"]!.GetValue<int>());
            Assert.Empty(answer[list]!.AsArray());
            Assert.Contains("The project 'Empty' has no PLC", answer["note"]!.GetValue<string>());
            Assert.Contains("tia_add_device", answer["note"]!.GetValue<string>());
        }

        [Fact]
        public void A_project_with_no_PLC_lists_its_backups_and_names_the_missing_PLC_for_one_block()
        {
            Assert.Equal(0, Call("tia_list_backups")["count"]!.GetValue<int>());
            foreach (var tool in new[] { "tia_read_block", "tia_read_networks", "tia_export_xml" })
            {
                var (error, text) = CallRaw(tool, "{\"name\":\"Motor\"}");
                Assert.True(error);
                Assert.StartsWith("The project 'Empty' has no PLC (no device with PLC software)", text);
            }
            var (named, why) = CallRaw("tia_list_blocks", "{\"plc\":\"PLC_9\"}");     // a PLC that was named stays an error
            Assert.True(named);
            Assert.Contains("has no PLC", why);
        }

        [Fact]
        public void A_PLC_with_no_blocks_and_an_empty_tag_table_answer_with_a_count_of_zero()
        {
            Call("tia_add_device", "{\"type_identifier\":\"OrderNumber:6ES7 516-3AN02-0AB0/V2.9\",\"name\":\"PLC_1\"}");
            var plcs = Call("tia_list_plcs").AsArray();                               // with a PLC: the usual list
            Assert.Single(plcs);
            var blocks = Call("tia_list_blocks");
            Assert.Equal("PLC_1", blocks["plc"]!.GetValue<string>());
            Assert.Equal(0, blocks["count"]!.GetValue<int>());
            Assert.Null(blocks["note"]);
            var table = Call("tia_list_tags")["tables"]!.AsArray()[0]!;                 // the default tag table, empty
            Assert.Equal(0, table["tag_count"]!.GetValue<int>());
            Assert.Empty(table["tags"]!.AsArray());
            Assert.Equal("Success", Call("tia_compile")["state"]!.GetValue<string>());
            Assert.Equal(0, Call("tia_find_references", "{\"operand\":\"Motor\"}")["count"]!.GetValue<int>());
            var (error, text) = CallRaw("tia_read_block", "{\"name\":\"Motor\"}");
            Assert.True(error);
            Assert.Contains("No block or PLC data type named 'Motor' in PLC_1", text);
        }
    }
}
