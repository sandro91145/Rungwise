using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>A tag table's user constants, and comments in every project language (backlog item 23).</summary>
    public class TagConstantsTests : IDisposable
    {
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly string xref = XrefIndex.Root;

        public TagConstantsTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            Staging.Root = Path.Combine(workDir, "staging");
            Staging.Forced = false;
            XrefIndex.Root = Path.Combine(workDir, "xref");
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_tags", new JsonObject { ["table"] = "Limits", ["tags"] = new JsonArray(new JsonObject { ["name"] = "Pump", ["data_type"] = "Bool", ["address"] = "%M0.0", ["comment"] = "Pumpe" }) });
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            XrefIndex.Root = xref;
            ChangeLog.FilePath = null;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        (bool error, string text) Raw(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = JsonNode.Parse(server.HandleLine(request.ToJsonString())!.ToJsonString())!["result"]!;
            return (result["isError"]?.GetValue<bool>() ?? false, result["content"]![0]!["text"]!.GetValue<string>());
        }

        JsonNode Call(string tool, JsonObject args)
        {
            var (error, text) = Raw(tool, args);
            Assert.False(error, tool + " failed: " + text);
            return JsonNode.Parse(text);
        }

        JsonNode Table(bool languages = false) => Call("tia_list_tags", new JsonObject { ["table"] = "Limits", ["languages"] = languages })["tables"]![0]!;

        object Create(string name, string type, string value)
        {
            var table = PlcOps.AllTagTables(session.ResolvePlc(null)).First(t => Late.Str(t.item, "Name") == "Limits").item;
            return Late.Call(Late.Get(table, "UserConstants"), "Create", name, type, value);
        }

        [Fact]
        public void Many_constants_shorten_the_list_of_all_tables_as_many_tags_do()
        {
            for (var i = 0; i <= PlcOps.MaxListedTags; i++) Create("LIMIT_" + i, "Int", "5");
            var all = Call("tia_list_tags", new JsonObject());
            Assert.Contains((PlcOps.MaxListedTags + 1) + " constants", all["tags_left_out"]!.GetValue<string>());
            Assert.All(all["tables"]!.AsArray(), t => Assert.Null(t!["constants"]));
            Assert.NotNull(Table()["constants"]);
        }

        [Fact]
        public void The_list_has_the_constants_and_says_nothing_of_them_when_there_are_none()
        {
            Assert.Null(Table()["constants"]);
            Assert.Null(Table()["constant_count"]);
            Create("MAX_PUMPS", "Int", "5");
            var table = Table();
            Assert.Equal(1, table["constant_count"]!.GetValue<int>());
            Assert.Equal("Int", table["constants"]![0]!["data_type"]!.GetValue<string>());
            Assert.Equal("5", table["constants"]![0]!["value"]!.GetValue<string>());
        }

        [Fact]
        public void Comments_come_in_every_language_when_asked()
        {
            Assert.Equal("Pumpe", Table()["tags"]![0]!["comment"]!.GetValue<string>());
            var all = Table(languages: true)["tags"]![0]!["comment"]!;
            Assert.Equal("Pumpe", all["de-DE"]!.GetValue<string>());
            Assert.Equal("", all["en-US"]!.GetValue<string>());
        }

        [Fact]
        public void Many_constants_do_not_make_the_answer_too_long()
        {
            for (var i = 0; i < 800; i++) Create("LIMIT_OF_SOMETHING_" + i, "Int", i.ToString());
            var (_, text) = Raw("tia_list_tags", new JsonObject { ["table"] = "Limits" });
            Assert.True(text.Length < PlcOps.MaxListChars + 2000, text.Length.ToString());
            Assert.Contains("of 800 constants", text);
            Assert.Contains("Pump", text);
        }
    }
}
