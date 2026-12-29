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
    /// <summary>A block or tag table that is still used is not deleted by mistake (backlog item 22).</summary>
    public class DeleteInUseTests : IDisposable
    {
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly string xref = XrefIndex.Root;

        public DeleteInUseTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            Staging.Root = Path.Combine(workDir, "staging");
            XrefIndex.Root = Path.Combine(workDir, "xref");
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Staging.Forced = false;
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            XrefIndex.Root = xref;
            XrefIndex.AfterLoad = null;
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

        string Refused(string name, string tool = "tia_delete_block")
        {
            var (error, text) = Raw(tool, new JsonObject { [tool == "tia_delete_block" ? "name" : "table"] = name });
            Assert.True(error, text);
            Assert.Contains("Nothing was deleted", text);
            return text;
        }

        JsonNode Delete(string name, bool anyway = false)
        {
            var args = new JsonObject { ["name"] = name };
            if (anyway) args["allow_in_use"] = true;
            return Call("tia_delete_block", args);
        }

        static string Id(JsonNode staged) => staged["pending_change"]!["id"]!.GetValue<string>();
        bool There(string name) => PlcOps.FindBlockOrType(session.ResolvePlc(null), name) != null;
        void Fc(string name, string body = "") => Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"" + name + "\" : Void\nBEGIN\n" + body + "\nEND_FUNCTION\n" });

        [Fact]
        public void A_used_block_stays_and_an_unused_one_goes_with_its_backup()
        {
            Fc("Target");
            for (var i = 1; i <= 12; i++) Fc("User" + i.ToString("00"), "\"Target\"();");
            var text = Refused("Target");
            Assert.Contains("FC 'Target' is still used by User01, User02,", text);
            Assert.Contains("User10 and 2 more", text);
            Assert.Contains("allow_in_use=true", text);
            Assert.True(There("Target"));

            var gone = Delete("User01");
            Assert.StartsWith("no known uses (", gone["uses"]!.GetValue<string>());
            Assert.NotNull(gone["backup"]!["id"]);
            Assert.False(There("User01"));

            Assert.StartsWith("STILL USED", Delete("Target", anyway: true)["uses"]!.GetValue<string>());
            Assert.False(There("Target"));
        }

        [Fact]
        public void A_tag_table_whose_tags_are_used_stays()
        {
            Call("tia_write_tags", new JsonObject { ["table"] = "Io", ["tags"] = new JsonArray(new JsonObject { ["name"] = "Fault", ["data_type"] = "Bool", ["address"] = "%M0.0" }) });
            Fc("Reader", "IF \"Fault\" THEN\n;\nEND_IF;");
            Assert.Contains("tag table 'Io' is still used by Reader", Refused("Io", "tia_delete_tag_table"));
            Delete("Reader");
            Assert.StartsWith("no known uses", Call("tia_delete_tag_table", new JsonObject { ["table"] = "Io" })["uses"]!.GetValue<string>());
        }

        [Fact]
        public void A_tag_table_whose_constants_are_used_stays()
        {
            // V21, 2026-12-29 (bug 157): only the tags were looked for, and a table with a used constant went with "no known uses"
            Call("tia_write_tags", new JsonObject { ["table"] = "Limits", ["tags"] = new JsonArray(new JsonObject { ["name"] = "Spare", ["data_type"] = "Bool", ["address"] = "%M0.0" }) });
            var table = PlcOps.AllTagTables(session.ResolvePlc(null)).First(t => Late.Str(t.item, "Name") == "Limits").item;
            Late.Call(Late.Get(table, "UserConstants"), "Create", "MAX_PUMPS", "Int", "5");
            Fc("Counts", "#n := \"MAX_PUMPS\";");
            Assert.Contains("tag table 'Limits' is still used by Counts", Refused("Limits", "tia_delete_tag_table"));
            Delete("Counts");
            var gone = Call("tia_delete_tag_table", new JsonObject { ["table"] = "Limits" });
            Assert.Equal(1, gone["constants"]!.GetValue<int>());
            Call("tia_restore_backup", new JsonObject { ["id"] = gone["backup"]!["id"]!.GetValue<string>() });
            var back = Call("tia_list_tags", new JsonObject { ["table"] = "Limits" })["tables"]![0]!;
            Assert.Equal("5", back["constants"]![0]!["value"]!.GetValue<string>());
        }

        [Fact]
        public void An_FB_with_only_its_instance_DB_says_to_delete_that_first()
        {
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"Motor\"\nBEGIN\nEND_FUNCTION_BLOCK\n" });
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"Motor_DB\"\n\"Motor\"\nBEGIN\nEND_DATA_BLOCK\n" });
            var text = Refused("Motor");
            Assert.Contains("used by Motor_DB", text);
            Assert.Contains("delete the DB first", text);
            Delete("Motor_DB");
            Delete("Motor");
            Assert.False(There("Motor"));
        }

        [Fact]
        public void Two_blocks_that_only_use_each_other_need_the_users_word_once()
        {
            Fc("Ping");
            Fc("Pong", "\"Ping\"();");
            Fc("Ping", "\"Pong\"();\n\"Ping\"();");                                                         // calls itself too: that is no use from outside
            Assert.Contains("used by Pong", Refused("Ping"));
            Assert.Contains("used by Ping", Refused("Pong"));
            Delete("Ping", anyway: true);
            Assert.StartsWith("no known uses", Delete("Pong")["uses"]!.GetValue<string>());
        }

        [Fact]
        public void What_cannot_be_read_is_said_and_not_taken_for_unused()
        {
            Fc("Target");
            Fc("Closed", "\"Target\"();");
            Late.Set(PlcOps.FindBlockOrType(session.ResolvePlc(null), "Closed").Item, "IsKnowHowProtected", true);
            var uses = Delete("Target")["uses"]!.GetValue<string>();
            Assert.StartsWith("no use found, but could not look everywhere: Closed: know-how protected", uses);
            Assert.DoesNotContain("no known uses", uses);
        }

        [Fact]
        public void When_the_index_cannot_be_made_nothing_is_deleted_without_the_users_word()
        {
            Fc("Target");
            XrefIndex.AfterLoad = _ => throw new InvalidOperationException("TIA Portal is busy");
            var text = Refused("Target");
            Assert.Contains("could not check whether FC 'Target' is still used", text);
            Assert.True(There("Target"));
            Assert.StartsWith("uses not checked", Delete("Target", anyway: true)["uses"]!.GetValue<string>());
        }

        [Fact]
        public void Waiting_changes_that_take_the_use_away_count_when_staging_and_must_go_first_when_applying()
        {
            Fc("Old");
            Fc("New");
            Fc("Main", "\"Old\"();");
            Fc("Other", "\"Old\"();");
            Staging.Forced = true;
            Assert.Contains("used by Main, Other", Refused("Old"));

            var main = Id(Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Main\" : Void\nBEGIN\n\"New\"();\nEND_FUNCTION\n" }));
            Assert.Contains("used by Other (", Refused("Old"));                                              // Main's waiting version no longer calls it
            var other = Id(Delete("Other"));
            var old = Id(Delete("Old"));
            Assert.Contains("a pending change takes that away", Staging.Find(old).Summary);

            Staging.Forced = false;
            var (error, text) = Raw("tia_apply_pending_change", new JsonObject { ["id"] = old });
            Assert.True(error, text);
            Assert.Contains("The pending changes of Main, Other take these uses away: apply them first", text);
            Assert.DoesNotContain("allow_in_use", text);                                                     // the app's user cannot pass it
            Assert.True(There("Old"));
        }

        [Fact]
        public void The_changes_apply_in_their_order_and_a_delete_wanted_anyway_says_so_on_the_review_page()
        {
            Fc("Old");
            Fc("Main", "\"Old\"();");
            Staging.Forced = true;
            var main = Id(Delete("Main"));
            var old = Id(Delete("Old"));
            Staging.Forced = false;
            Call("tia_apply_pending_change", new JsonObject { ["id"] = main });
            Call("tia_apply_pending_change", new JsonObject { ["id"] = old });
            Assert.False(There("Old") || There("Main"));

            Fc("Used");
            Fc("Caller", "\"Used\"();");
            Staging.Forced = true;
            var anyway = Id(Delete("Used", anyway: true));
            Assert.Contains("STILL USED, deleting it anyway was asked for; known uses: Caller", Staging.Find(anyway).Summary);
            Staging.Forced = false;
            Call("tia_apply_pending_change", new JsonObject { ["id"] = anyway });
            Assert.False(There("Used"));
        }

        [Fact]
        public void A_delete_staged_before_the_refusal_was_there_still_applies_when_its_page_named_the_uses()
        {
            Fc("Used");
            Fc("Caller", "\"Used\"();");
            Staging.Forced = true;
            var id = Id(Delete("Used", anyway: true));
            Staging.Forced = false;
            var file = Directory.GetFiles(Staging.Root, id + ".json").Single();
            var item = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            item.Remove("allow_in_use");
            item["summary"] = "delete FC Used · known uses: Caller (cross-reference index, brought up to date 2026-12-28 10:00)";
            File.WriteAllText(file, item.ToJsonString());
            Call("tia_apply_pending_change", new JsonObject { ["id"] = id });
            Assert.False(There("Used"));
        }
    }
}
