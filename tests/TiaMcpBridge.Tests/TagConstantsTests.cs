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

        static JsonObject C(string name, string type, string value, JsonNode comment = null)
        {
            var o = new JsonObject { ["name"] = name };
            if (type != null) o["data_type"] = type;
            if (value != null) o["value"] = value;
            if (comment != null) o["comment"] = comment;
            return o;
        }

        JsonObject Args(params JsonObject[] constants) => new JsonObject { ["table"] = "Limits", ["constants"] = new JsonArray(constants) };
        string Refused(JsonObject args)
        {
            var (error, text) = Raw("tia_write_tags", args);
            Assert.True(error, text);
            Assert.Contains("Nothing was", text);
            return text;
        }
        void Fc(string name, string body) => Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"" + name + "\" : Void\nBEGIN\n" + body + "\nEND_FUNCTION\n" });
        static string Id(JsonNode staged) => staged["pending_change"]!["id"]!.GetValue<string>();

        [Fact]
        public void Constants_are_created_changed_with_their_uses_named_and_restored()
        {
            var made = Call("tia_write_tags", Args(C("MAX_PUMPS", "Int", "5", "most pumps"), C("RUN_ON", "Time", "T#5s")));
            Assert.Equal("created", made["constants"]![0]!["status"]!.GetValue<string>());
            Assert.Null(made["backup"]);                                                                     // nothing there was changed
            Fc("Counts", "#n := \"MAX_PUMPS\";");

            var changed = Call("tia_write_tags", Args(C("max_pumps", null, "6")));
            Assert.Contains("MAX_PUMPS 5 -> 6; used by Counts", changed["constants_changed"]!.GetValue<string>());
            var row = Table()["constants"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == "MAX_PUMPS")!;
            Assert.Equal("6", row["value"]!.GetValue<string>());
            Assert.Equal("most pumps", row["comment"]!.GetValue<string>());                                  // not given: stays

            Call("tia_restore_backup", new JsonObject { ["id"] = changed["backup"]!["id"]!.GetValue<string>() });
            Assert.Equal("5", Table()["constants"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == "MAX_PUMPS")!["value"]!.GetValue<string>());
            Assert.Null(Call("tia_write_tags", Args(C("MAX_PUMPS", null, null, "other text")))["constants_changed"]);
        }

        [Theory]
        [InlineData("Int", "abc")]
        [InlineData("Int", "70000")]
        [InlineData("Int", "16#1FFFF")]
        [InlineData("Int", "Real#5")]
        [InlineData("USInt", "-1")]
        [InlineData("Bool", "2")]
        [InlineData("Real", "1,5")]
        [InlineData("Time", "5s")]
        [InlineData("Byte", "2#111111111")]
        [InlineData("Int", "8#9")]
        public void A_value_that_does_not_fit_is_refused(string type, string value)
        {
            Assert.Contains(value + " is not a value for " + type, Refused(Args(C("GOOD", "Int", "1"), C("BAD", type, value))));
            Assert.Null(Table()["constants"]);                                                               // the good one neither
        }

        [Theory]
        [InlineData("Int", "-32768")]
        [InlineData("Int", "INT#7")]
        [InlineData("Word", "16#FF_FF")]
        [InlineData("Word", "255")]
        [InlineData("LWord", "16#FFFF_FFFF_FFFF_FFFF")]
        [InlineData("ULInt", "18446744073709551615")]
        [InlineData("Bool", "false")]
        [InlineData("Real", "-1.5E3")]
        [InlineData("Time", "T#1h_30m")]
        [InlineData("Time", "T#-5ms")]
        [InlineData("Char", "'x'")]
        public void A_value_that_fits_is_not(string type, string value) => Assert.Null(TagConstants.ValueProblem(type, value));

        [Fact]
        public void A_name_that_is_taken_or_a_missing_type_is_refused()
        {
            Call("tia_write_tags", Args(C("MAX_PUMPS", "Int", "5")));
            Assert.Contains("'Pump' is already a tag (in tag table 'Limits')", Refused(Args(C("Pump", "Int", "1"))));
            Assert.Contains("'data_type' and 'value' are required", Refused(Args(C("NEW", "Int", null))));
            Assert.Contains("is given twice", Refused(Args(C("A", "Int", "1"), C("a", "Int", "2"))));
            var other = Args(C("MAX_PUMPS", "Int", "6"));
            other["table"] = "Other";
            Assert.Contains("already exists in tag table 'Limits'", Refused(other));
            Assert.Contains("already a user constant", Refused(new JsonObject { ["table"] = "Limits", ["tags"] = new JsonArray(new JsonObject { ["name"] = "MAX_PUMPS", ["data_type"] = "Bool", ["address"] = "%M1.0" }) }));
            Assert.Contains("must contain at least one", Refused(new JsonObject { ["table"] = "Limits" }));
            Assert.Contains("'value' of constant 1 must be text", Refused(new JsonObject { ["table"] = "Limits", ["constants"] = new JsonArray(new JsonObject { ["name"] = "N", ["data_type"] = "Int", ["value"] = 5 }) }));
        }

        [Fact]
        public void A_comment_per_language_leaves_the_others_as_they_are()
        {
            Late.Call(Late.Get(session.Project, "LanguageSettings"), "Use", "de-DE,en-US");
            JsonObject Tag(JsonNode comment) => new JsonObject { ["table"] = "Limits", ["tags"] = new JsonArray(new JsonObject { ["name"] = "Pump", ["comment"] = comment }) };
            Call("tia_write_tags", Tag(new JsonObject { ["en-US"] = "Pump on" }));
            var all = Table(languages: true)["tags"]![0]!["comment"]!;
            Assert.Equal("Pumpe", all["de-DE"]!.GetValue<string>());
            Assert.Equal("Pump on", all["en-US"]!.GetValue<string>());
            Call("tia_write_tags", Tag("Pumpe ein"));                                                        // one text: the editing language only
            Assert.Equal("Pump on", Table(languages: true)["tags"]![0]!["comment"]!["en-US"]!.GetValue<string>());

            Assert.Contains("the project has no language fr-FR for the comments. It has de-DE, en-US", Refused(Tag(new JsonObject { ["fr-FR"] = "Pompe" })));
            Assert.Contains("one text per language", Refused(Tag(new JsonObject { ["de-DE"] = 5 })));

            Call("tia_write_tags", Args(C("MAX_PUMPS", "Int", "5", new JsonObject { ["de-DE"] = "Pumpen", ["en-US"] = "pumps" })));
            Assert.Equal("pumps", Table(languages: true)["constants"]![0]!["comment"]!["en-US"]!.GetValue<string>());
        }

        [Fact]
        public void In_review_mode_the_page_shows_the_constants_and_who_uses_them()
        {
            Call("tia_write_tags", Args(C("MAX_PUMPS", "Int", "5")));
            Fc("Counts", "#n := \"MAX_PUMPS\";");
            Staging.Forced = true;
            var both = Args(C("MAX_PUMPS", null, "6"), C("MIN_PUMPS", "Int", "1"));
            both["tags"] = new JsonArray(new JsonObject { ["name"] = "Spare", ["data_type"] = "Bool", ["address"] = "%M1.0", ["comment"] = new JsonObject { ["de-DE"] = "Reserve" } });
            var id = Id(Call("tia_write_tags", both));
            var item = Staging.Find(id);
            Assert.StartsWith("1 tag and 2 constants in Limits · MAX_PUMPS 5 -> 6; used by Counts", item.Summary);
#if NETFRAMEWORK
            var page = App.PendingPreview.Build(session, item);
            Assert.Contains("constant MAX_PUMPS  :  Int  = 5", page.BeforeText);
            Assert.Contains("constant MAX_PUMPS  :  Int  = 6", page.AfterText);
            Assert.Contains("Spare  :  Bool  @ %M1.0   // de-DE: Reserve", page.AfterText);
#endif
            Assert.Equal("5", Table()["constants"]![0]!["value"]!.GetValue<string>());
            Staging.Forced = false;
            Call("tia_apply_pending_change", new JsonObject { ["id"] = id });
            Assert.StartsWith("1 tag and 2 constants written to Limits", Staging.Find(id).Result);
            Assert.Equal(2, Table()["constant_count"]!.GetValue<int>());
            Assert.Equal(2, Table()["tag_count"]!.GetValue<int>());
        }

        /// <summary>A LAD block that gives a constant to a call, as TIA Portal V21 exports it (2026-12-29).</summary>
        static string LadWith(string scope) =>
            "<Document><SW.Blocks.FC ID=\"0\"><AttributeList><Name>Lad_Counts</Name><Number>4</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList>" +
            "<SW.Blocks.CompileUnit ID=\"3\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5\"><Parts>" +
            "<Access Scope=\"" + scope + "\" UId=\"21\"><Constant Name=\"MAX_PUMPS\" /></Access><Call UId=\"22\"><CallInfo Name=\"Called\" BlockType=\"FC\"><Parameter Name=\"n\" Section=\"Input\" Type=\"Int\" /></CallInfo></Call></Parts>" +
            "<Wires><Wire UId=\"23\"><Powerrail /><NameCon UId=\"22\" Name=\"en\" /></Wire><Wire UId=\"24\"><IdentCon UId=\"21\" /><NameCon UId=\"22\" Name=\"n\" /></Wire></Wires></FlgNet></NetworkSource>" +
            "<ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FC></Document>";

        [Fact]
        public void A_constant_used_in_a_LAD_network_is_found()
        {
            Call("tia_write_tags", Args(C("MAX_PUMPS", "Int", "5")));
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = LadWith("GlobalConstant") });
            Assert.Contains("MAX_PUMPS 5 -> 6; used by Lad_Counts", Call("tia_write_tags", Args(C("MAX_PUMPS", null, "6")))["constants_changed"]!.GetValue<string>());
            var (error, text) = Raw("tia_delete_tag_table", new JsonObject { ["table"] = "Limits" });
            Assert.True(error, text);
            Assert.Contains("Lad_Counts", text);
            // the block's own constant of the same name is another one
            Assert.Equal("#MAX_PUMPS", Viewer.SimaticMl.Parse(LadWith("LocalConstant")).Networks[0].Graph.Operands.Values.Single().Text);
        }

        [Fact]
        public void Replacing_a_table_never_loses_its_constants_without_a_word()
        {
            var before = Call("tia_export_xml", new JsonObject { ["kind"] = "tagtable", ["name"] = "Limits" })["content"]!.GetValue<string>();
            Call("tia_write_tags", Args(C("MAX_PUMPS", "Int", "5")));
            Fc("Counts", "#n := \"MAX_PUMPS\";");
            Staging.Forced = true;
            var staged = Call("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = before });
            Assert.Contains("MAX_PUMPS (5) is removed; used by Counts", staged["constants_changed"]!.GetValue<string>());
            Assert.Contains("MAX_PUMPS (5) is removed", Staging.Find(Id(staged)).Summary);
            Staging.Forced = false;
            var direct = Call("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = before });
            Assert.Contains("MAX_PUMPS (5) is removed", direct["constants_changed"]!.GetValue<string>());

            // TIA Portal imports a value that does not fit as it is (V21, 2026-12-29)
            Call("tia_write_tags", Args(C("MAX_PUMPS", "Int", "5")));
            var with = Call("tia_export_xml", new JsonObject { ["kind"] = "tagtable", ["name"] = "Limits" })["content"]!.GetValue<string>();
            var (error, text) = Raw("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = with.Replace("<Value>5</Value>", "<Value>abc</Value>") });
            Assert.True(error, text);
            Assert.Contains("Nothing was imported: 'MAX_PUMPS': abc is not a value for Int", text);
        }
    }
}
