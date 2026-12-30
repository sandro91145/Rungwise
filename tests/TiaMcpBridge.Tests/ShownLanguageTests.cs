using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.App;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Connected, titles and comments come in the project's editing language, not in the first one of the export (item 68, bug 192).</summary>
    public class ShownLanguageTests : IDisposable
    {
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly string xref = XrefIndex.Root;

        public ShownLanguageTests()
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

        JsonNode Call(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = JsonNode.Parse(server.HandleLine(request.ToJsonString())!.ToJsonString())!["result"]!;
            var text = result["content"]![0]!["text"]!.GetValue<string>();
            Assert.False(result["isError"]?.GetValue<bool>() ?? false, tool + " failed: " + text);
            return JsonNode.Parse(text)!;
        }

        void Language(string culture) => Late.Call(Late.Get(session.CurrentProjectOrNull(), "LanguageSettings"), "Use", culture);

        static string Item(string lang, string text) =>
            "<MultilingualTextItem ID=\"9\" CompositionName=\"Items\"><AttributeList><Culture>" + lang + "</Culture><Text>" + text + "</Text></AttributeList></MultilingualTextItem>";
        static string Block(string titles, string operand = "ZZ_Start") =>
            "<Document><SW.Blocks.FC ID=\"0\" Name=\"ZZ_Belt\" Language=\"LAD\"><AttributeList><Name>ZZ_Belt</Name><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList>" +
            "<SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5\"><Parts>" +
            "<Access Scope=\"GlobalVariable\" UId=\"21\"><Symbol><Component Name=\"" + operand + "\" /></Symbol></Access><Access Scope=\"GlobalVariable\" UId=\"22\"><Symbol><Component Name=\"ZZ_Motor\" /></Symbol></Access>" +
            "<Part Name=\"Contact\" UId=\"23\" /><Part Name=\"Coil\" UId=\"24\" /></Parts><Wires><Wire UId=\"25\"><Powerrail /><NameCon UId=\"23\" Name=\"in\" /></Wire><Wire UId=\"26\"><IdentCon UId=\"21\" /><NameCon UId=\"23\" Name=\"operand\" /></Wire>" +
            "<Wire UId=\"27\"><NameCon UId=\"23\" Name=\"out\" /><NameCon UId=\"24\" Name=\"in\" /></Wire><Wire UId=\"28\"><IdentCon UId=\"22\" /><NameCon UId=\"24\" Name=\"operand\" /></Wire></Wires></FlgNet></NetworkSource>" +
            "<ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList><MultilingualText ID=\"2\" CompositionName=\"Title\"><ObjectList>" + titles + "</ObjectList></MultilingualText></ObjectList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FC></Document>";
        // the template's English text stands first in the export
        static readonly string Both = Item("en-US", "Gluing 2 finished") + Item("de-DE", "Motor läuft");

        string Title() => (string)Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_Belt", ["overview"] = true })["networks"]![0]!["title"]!;
        string Where() => Call("tia_find_references", new JsonObject { ["operand"] = "\"ZZ_Start\"" }).ToJsonString();

        [Fact]
        public void Networks_and_places_of_use_follow_the_editing_language_also_when_it_is_changed()
        {
            Language("de-DE,en-US");
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(Both) });
            Assert.Equal("Motor läuft", Title());
            Assert.Contains("Motor l", Where());
            Assert.DoesNotContain("Gluing", Where());
            Language("en-US");
            Assert.Equal("Gluing 2 finished", Title());
            Assert.Contains("Gluing 2 finished", Where());                                             // the saved index is read again for it
            Language("de-DE");
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(Item("en-US", "Only English") + Item("de-DE", "")) });
            Assert.Equal("Only English", Title());                                                     // no German text: the one there is
        }

        [Fact]
        public void Without_a_readable_language_setting_the_first_text_is_shown()
        {
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(Both) });
            Assert.Null(session.ShownCulture());
            Assert.Equal("Gluing 2 finished", Title());
        }

        [Fact]
        public void What_is_written_back_keeps_the_order_of_the_export()
        {
            Language("de-DE,en-US");
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(Both) });
            Title();
            Assert.Contains(Both, PlcOps.ExportXml(PlcOps.RequireBlockOrType(session.ResolvePlc(null), "ZZ_Belt").Item, withDefaults: false));
        }

#if NETFRAMEWORK
        [Fact]
        public void The_app_shows_a_block_its_backup_and_a_waiting_change_in_the_editing_language()
        {
            Language("de-DE,en-US");
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(Both) });
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(Both, "ZZ_Other") });
            var opened = ProjectTree.Open(session, new TreeItem { Kind = TreeKind.Block, Name = "ZZ_Belt", Plc = "PLC_1" });
            Assert.Equal("de-DE", opened.Language);
            ProjectTree.AttachChange(session, opened, Backups.List(Backups.ProjectName(session), "PLC_1", "ZZ_Belt", null).First().Id);
            Assert.Null(opened.CompareError);
            Assert.Equal(new[] { "Motor läuft", "Motor läuft" }, new[] { opened.Before.Networks[0].Title, opened.After.Networks[0].Title });

            Staging.Forced = true;
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(Both) });
            var preview = PendingPreview.Build(session, Assert.Single(Staging.List(pendingOnly: true)));
            Assert.Null(preview.Error);
            Assert.Equal(new[] { "Motor läuft", "Motor läuft" }, new[] { preview.Before.Networks[0].Title, preview.After.Networks[0].Title });
        }
#endif
    }
}
