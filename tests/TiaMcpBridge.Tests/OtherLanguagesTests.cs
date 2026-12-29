using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Siemens.Engineering.SW.ExternalSources;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>A replaced block keeps its comments and titles in the other languages where they surely fit (backlog item 24).</summary>
    public class OtherLanguagesTests : IDisposable
    {
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly string xref = XrefIndex.Root;

        public OtherLanguagesTests()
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
            Late.Call(Late.Get(session.CurrentProjectOrNull(), "LanguageSettings"), "Use", "en-US,de-DE,pt-PT");
        }

        public void Dispose()
        {
            PlcExternalSource.ExportAs = null;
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
            return JsonNode.Parse(text);
        }

        static string Text(string lang, string text) => "<MultiLanguageText Lang=\"" + lang + "\">" + text + "</MultiLanguageText>";
        static string Member(string name, string type, string comment, string inside = "") =>
            "<Member Name=\"" + name + "\" Datatype=\"" + type + "\">" + (comment == null ? "" : "<Comment>" + comment + "</Comment>") + inside + "</Member>";
        static string Titled(string kind, string texts) => "<MultilingualText ID=\"9\" CompositionName=\"" + kind + "\"><ObjectList>" + texts + "</ObjectList></MultilingualText>";
        static string Item(string lang, string text) =>
            "<MultilingualTextItem ID=\"9\" CompositionName=\"Items\"><AttributeList><Culture>" + lang + "</Culture><Text>" + text + "</Text></AttributeList></MultilingualTextItem>";
        static string Unit(string code, string texts = "") =>
            "<SW.Blocks.CompileUnit ID=\"3\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource>" + code + "</NetworkSource></AttributeList><ObjectList>" + texts + "</ObjectList></SW.Blocks.CompileUnit>";
        static string Block(string members, string objects = "") =>
            "<Document><SW.Blocks.FB ID=\"0\"><AttributeList><Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"Static\">" + members +
            "</Section></Sections></Interface><Name>ZZ_Pump</Name><Number>20</Number><ProgrammingLanguage>SCL</ProgrammingLanguage></AttributeList><ObjectList>" + objects + "</ObjectList></SW.Blocks.FB></Document>";

        static OtherLanguages.Result Back(string before, string after) => OtherLanguages.PutBack(before, after, "en-US");

        [Fact]
        public void Only_an_unchanged_member_gets_its_other_texts_back()
        {
            string Both(string en, string de) => Text("en-US", en) + Text("de-DE", de);
            var before = Block(
                Member("speed", "Int", Both("Speed", "Drehzahl") + Text("pt-PT", "Velocidade")) + Member("renamed", "Int", Both("Old", "Alt")) + Member("meaning", "Int", Both("Start", "Start de")) +
                Member("type", "Int", Both("Type", "Typ")) + Member("a", "Struct", null, Member("on", "Bool", Both("On", "Ein A"))) + Member("b", "Struct", null, Member("on", "Bool", Both("On", "Ein B"))) +
                Member("silent", "Int", Text("de-DE", "Nur deutsch")));
            var after = Block(
                Member("b", "Struct", null, Member("on", "Bool", Text("en-US", "On"))) + Member("speed", "Int", Text("en-US", "Speed")) + Member("renamed2", "Int", Text("en-US", "Old")) +
                Member("meaning", "Int", Text("en-US", "Stop")) + Member("type", "Real", Text("en-US", "Type")) + Member("silent", "Int", null) + Member("on", "Bool", Text("en-US", "On")));
            var result = Back(before, after);
            Assert.Equal(4, result.Back);
            Assert.Equal(new[] { "de-DE", "pt-PT" }, result.Languages);
            Assert.Contains("<Member Name=\"on\" Datatype=\"Bool\"><Comment><MultiLanguageText Lang=\"en-US\">On</MultiLanguageText><MultiLanguageText Lang=\"de-DE\">Ein B</MultiLanguageText></Comment></Member></Member>", result.Xml);
            Assert.Contains("Nur deutsch", result.Xml);
            foreach (var wrong in new[] { "Alt", "Start de", "Typ<", "Ein A" }) Assert.DoesNotContain(wrong, result.Xml);
            Assert.Equal(new[]
            {
                "renamed (not in the new block, or not certain which one it is)", "meaning (its en-US text is another one now)",
                "type (its data type is another one now)", "a.on (not in the new block, or not certain which one it is)",
            }, result.Left);
        }

        [Fact]
        public void Titles_come_back_to_the_block_and_to_networks_known_by_their_content()
        {
            string Title(string en, string de) => Titled("Title", Item("en-US", en) + (de == null ? "" : Item("de-DE", de)));
            var before = Block("", Title("Pump", "Pumpe") + Unit("<A UId=\"1\"/>", Title("One", "Eins")) + Unit("<B/>", Title("Two", "Zwei")) + Unit("<C/>", Title("Same", "Gleich 1")) + Unit("<C/>", Title("Same", "Gleich 2")));
            var after = Block("", Title("Pump", null) + Unit("<New/>") + Unit("<B/>", Title("Two", null)) + Unit("<A UId=\"7\"/>", Title("One", null)) + Unit("<C/>", Title("Same", null)) + Unit("<C/>", Title("Same", null)));
            var result = Back(before, after);
            Assert.Equal(3, result.Back);
            var units = XDocument.Parse(result.Xml).Descendants("SW.Blocks.CompileUnit").Select(u => u.ToString()).ToList();
            Assert.Contains("Zwei", units[1]);
            Assert.Contains("Eins", units[2]);
            Assert.Equal(new[] { "title of network 3", "title of network 4" }, result.Left.Select(l => l.Split(new[] { " (" }, StringSplitOptions.None)[0]));
            var ids = XDocument.Parse(result.Xml).Descendants().Attributes("ID").Select(a => a.Value).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());

            // the one network of an SCL block may have other code; a title the source dropped is another text
            Assert.Equal(1, Back(Block("", Unit("<A/>", Title("One", "Eins"))), Block("", Unit("<B/>", Title("One", null)))).Back);
            var dropped = Back(Block("", Title("Pump", "Pumpe")), Block(""));
            Assert.Null(dropped.Xml);
            Assert.Equal("title of the block (its en-US text is another one now)", Assert.Single(dropped.Left));
        }

        [Fact]
        public void Texts_of_a_data_type_and_those_already_there_are_left_alone()
        {
            const string informative = "<Comment Informative=\"true\"><MultiLanguageText Lang=\"de-DE\">vom Typ</MultiLanguageText></Comment>";
            var udt = Member("m", "\"T\"", null, "<Sections><Section Name=\"None\">" + Member("x", "Int", Text("de-DE", "Typtext")) + "</Section></Sections>").Replace("\"\"T\"\"", "\"&quot;T&quot;\"");
            var before = Block(udt + "<Member Name=\"i\" Datatype=\"Int\">" + informative + "</Member>" + Member("k", "Int", Text("de-DE", "alt")));
            var result = Back(before, Block(udt + Member("i", "Int", null) + Member("k", "Int", Text("de-DE", "neu"))));
            Assert.Null(result.Xml);
            Assert.Empty(result.Left);
        }

        JsonNode Replace(string before, string after, string source = null)
        {
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = before });
            PlcExternalSource.ExportAs = (name, text) => after;
            return Call("tia_write_source", new JsonObject { ["source"] = source ?? "FUNCTION_BLOCK \"ZZ_Pump\"\nBEGIN\nEND_FUNCTION_BLOCK\n" });
        }

        string Exported() => Call("tia_export_xml", new JsonObject { ["kind"] = "block", ["name"] = "ZZ_Pump" })!["content"]!.GetValue<string>();

        [Fact]
        public void A_replaced_block_has_its_texts_back_and_the_answer_says_which()
        {
            var before = Block(Member("speed", "Int", Text("en-US", "Speed") + Text("de-DE", "Drehzahl")) + Member("old", "Int", Text("en-US", "Old") + Text("de-DE", "Alt")));
            var answer = Replace(before, Block(Member("speed", "Int", Text("en-US", "Speed")) + Member("fresh", "Int", null)));
            Assert.Equal("Comments and titles in other languages were put back: 'ZZ_Pump' (1 in de-DE).", answer["other_languages_kept"]!.GetValue<string>());
            Assert.Equal("Not put back, because it is not certain that they still fit: 'ZZ_Pump': old (not in the new block, or not certain which one it is). The backup still has them.", answer["other_languages_lost"]!.GetValue<string>());
            Assert.Contains("Drehzahl", Exported());
            Assert.Contains("name=\"fresh\"", Exported().ToLowerInvariant());
            Assert.Null(answer["blocks"]![0]!["consistent"]);                                                 // said only when it is not
        }

        [Fact]
        public void When_the_second_import_fails_the_block_stays_as_the_source_made_it()
        {
            var before = Block(Member("speed", "Int", Text("en-US", "Speed") + Text("de-DE", "Drehzahl")));
            var after = Block(Member("speed", "Int", Text("en-US", "Speed")));
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = before });
            PlcExternalSource.ExportAs = (name, text) => after;
            Siemens.Engineering.FakeHooks.Changing = what => { if (what == "import") throw new Siemens.Engineering.EngineeringTargetInvocationException("The import failed"); };
            JsonNode answer;
            try { answer = Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"ZZ_Pump\"\nBEGIN\nEND_FUNCTION_BLOCK\n" }); }
            finally { Siemens.Engineering.FakeHooks.Changing = null; }
            Assert.Null(answer["other_languages_kept"]);
            var lost = answer["other_languages_lost"]!.GetValue<string>();
            Assert.Contains("'ZZ_Pump' (de-DE). They could not be put back: ", lost);
            Assert.EndsWith("The block is as the source made it. The backup still has them.", lost);
            Assert.DoesNotContain("Drehzahl", Exported());
            Assert.NotNull(answer["backups"]);
        }
    }
}
