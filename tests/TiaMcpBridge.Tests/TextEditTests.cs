using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Item 60: title, comment, author, family and version of a block, title and comment of a network; the rest stays as it was.</summary>
    public class TextEditTests : IDisposable
    {
        readonly string workDir;
        static readonly string[] Languages = { "en-US", "de-DE" };

        static string Fixture(string name, string version = "V20") => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Offline", "Versions", version, "PLC_1", "Program blocks", "ZZ_Versions", name + ".xml"));

        public TextEditTests()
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

        static JsonObject Text(string at, string now, int? network = null)
        {
            var o = new JsonObject { ["action"] = "text", ["at"] = at, ["new"] = now };
            if (network != null) o["network"] = network;
            return o;
        }

        static TextEdit.Result Merge(string xml, params JsonObject[] edits) => TextEdit.Merge(xml, TextEdit.ParseEdits(new JsonArray(edits)), "en-US", Languages);

        static string No(string xml, params JsonObject[] edits)
        {
            var message = Assert.Throws<UserError>(() => Merge(xml, edits)).Message;
            Assert.Contains("Nothing was changed", message);
            return message;
        }

        /// <summary>The block without what this tool may change: titles, comments, the three header attributes, and the running IDs.</summary>
        static string Logic(string xml) =>
            Regex.Replace(Regex.Replace(Regex.Replace(Regex.Replace(xml, "<MultilingualText .*?</MultilingualText>", "", RegexOptions.Singleline), "<Header(Author|Family|Version)>.*?</Header\\1>", ""), " ID=\"\\w+\"", ""), @">\s*<", "><");

        [Theory]
        [InlineData("ZZ_Scale")]            // SCL
        [InlineData("ZZ_Conveyor")]
        [InlineData("ZZ_Calls")]            // LAD
        [InlineData("Door_Logic")]          // FBD
        [InlineData("Lamp_Logic")]          // STL
        [InlineData("ZZ_Run_Graph")]
        [InlineData("ZZ_Line_Data")]        // global DB
        [InlineData("ZZ_Conveyor_DB")]      // instance DB
        public void Every_kind_of_block_takes_them_and_its_logic_stays(string name)
        {
            foreach (var version in new[] { "V20", "V21" })
            {
                var xml = Fixture(name, version);
                var now = Merge(xml, Text("title", "New title"), Text("comment de-DE", "Erste Zeile\nzweite <Zeile>"), Text("author", "O'Neil ä"), Text("family", "Conv"), Text("version", "01.20"));
                Assert.Equal(Logic(xml), Logic(now.Xml));
                Assert.Equal(new[] { "title en-US: (empty) → \"New title\"", "comment de-DE: (empty) → \"Erste Zeile zweite <Zeile>\"", "author: (empty) → \"O'Neil ä\"", "family: (empty) → \"Conv\"", "version: \"0.1\" → \"1.20\"" }, now.Done);
                var read = TextEdit.Read(NetworkEdit.BlockElement(System.Xml.Linq.XDocument.Parse(now.Xml)));
                Assert.Equal("New title", ((Dictionary<string, object>)read["title"])["en-US"]);
                Assert.Equal("Erste Zeile\nzweite <Zeile>", ((Dictionary<string, object>)read["comment"])["de-DE"]);
                Assert.Equal(new object[] { "O'Neil ä", "Conv", "1.20" }, new[] { read["author"], read["family"], read["version"] });
                var ids = Regex.Matches(now.Xml, " ID=\"(\\w+)\"").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
                Assert.Equal(ids.Count, ids.Distinct().Count());
                // the attributes stand in the order of their names
                var names = NetworkEdit.BlockElement(System.Xml.Linq.XDocument.Parse(now.Xml)).Elements().First().Elements().Select(e => e.Name.LocalName).ToList();
                Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), names);
                // and taken away again
                var back = Merge(now.Xml, Text("author", ""), Text("family", ""), Text("version", "0.1"), Text("title", ""), Text("comment de-DE", ""));
                Assert.Equal(new[] { "version" }, TextEdit.Read(NetworkEdit.BlockElement(System.Xml.Linq.XDocument.Parse(back.Xml))).Keys);
            }
        }

        [Fact]
        public void A_network_gets_its_texts_and_the_other_languages_stay()
        {
            var first = Merge(Fixture("Door_Logic"), Text("title", "Guard", 2), Text("title de-DE", "Schutztür", 2), Text("comment", "Why", 2)).Xml;
            var now = Merge(first, Text("title", "Guard door", 2));
            Assert.Equal(new[] { "network 2 title en-US: \"Guard\" → \"Guard door\"" }, now.Done);
            Assert.Equal(first.Replace(">Guard<", ">Guard door<"), now.Xml);
            Assert.Equal("Schutztür", SimaticMl.Parse(now.Xml, "de-DE").Networks[1].Title);
            Assert.NotEqual("Guard door", SimaticMl.Parse(now.Xml, "en-US").Networks[0].Title);
        }

        [Fact]
        public void What_does_not_fit_is_refused_with_its_reason()
        {
            var xml = Fixture("Door_Logic");
            Assert.Contains("no language 'fr-FR'. It has: en-US, de-DE", No(xml, Text("title fr-FR", "Titre")));
            Assert.Contains("at most 125", No(xml, Text("author", new string('A', 126))));
            Assert.Contains("at most 125", No(xml, Text("family", new string('A', 126))));
            Merge(xml, Text("author", new string('A', 125)));
            foreach (var version in new[] { "1", "abc", "1.2.3", "", "1,2" }) Assert.Contains("is not a version", No(xml, Text("version", version)));
            Assert.Contains("too high", No(xml, Text("version", "255.255")));
            Assert.Contains("Network 3 does not exist", No(xml, Text("title", "x", 3)));
            Assert.Contains("does not exist", No(Fixture("ZZ_Line_Data"), Text("title", "x", 1)));
            Assert.Contains("not a network", No(xml, Text("author", "x", 1)));
            Assert.Contains("has no language", No(xml, Text("version de-DE", "1.0")));
            Assert.Contains("one line", No(xml, Text("title", "a\nb")));
            Assert.Contains("given twice", No(xml, Text("title", "a"), Text("title en-US", "b")));
            Assert.Contains("says that already", No(xml, Text("version", "0.1")));
            Assert.Contains("needs 'at'", No(xml, Text("number", "5")));
            Assert.Contains("cannot be written", No(xml, Text("comment", "a\u0001")));
            Assert.Contains("needs 'new'", No(xml, new JsonObject { ["action"] = "text", ["at"] = "title" }));
            Assert.Contains("a call of its own", No(xml, Text("title", "a"), new JsonObject { ["action"] = "delete", ["network"] = 1 }));
            Assert.Contains("name it", Assert.Throws<UserError>(() => TextEdit.Merge(xml, TextEdit.ParseEdits(new JsonArray(Text("title", "a"))), null, new string[0])).Message);
        }

        [Fact]
        public void The_compare_says_what_changed_also_in_a_language_that_is_not_shown()
        {
            var xml = Merge(Fixture("Door_Logic"), Text("title", "Doors"), Text("title", "Guard", 1)).Xml;
            string Said(params JsonObject[] edits) => BlockDiff.Compare(SimaticMl.Parse(xml, "en-US"), SimaticMl.Parse(Merge(xml, edits).Xml, "en-US")).Summary;
            Assert.Equal("author: (empty) → Test, version: 0.1 → 1.2", Said(Text("author", "Test"), Text("version", "1.2")));
            Assert.Equal("title/comment changed", Said(Text("title", "New")));
            Assert.Equal("only titles or comments in another language changed", Said(Text("title de-DE", "Neu")));
            Assert.Equal("only titles or comments in another language changed", Said(Text("title de-DE", "Neu", 1)));
            Assert.Equal("no differences", BlockDiff.Compare(SimaticMl.Parse(xml, "en-US"), SimaticMl.Parse(xml, "de-DE")).Summary);
        }

        [Fact]
        public void The_tool_sets_and_reads_them_back()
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
                JsonObject Edit(string name, params JsonObject[] edits) => new JsonObject { ["name"] = name, ["edits"] = new JsonArray(edits) };

                Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
                Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
                Late.Call(Late.Get(session.CurrentProjectOrNull(), "LanguageSettings"), "Use", "de-DE,en-US");
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture("Door_Logic") });

                var done = Call("tia_edit_networks", Edit("Door_Logic", Text("comment", "Türlogik"), Text("author", "Test")));
                Assert.Equal("comment de-DE: (empty) → \"Türlogik\"", done["changes"]![0]!.GetValue<string>());
                Assert.NotNull(done["backup"]);
                var read = Call("tia_read_networks", new JsonObject { ["name"] = "Door_Logic" })["properties"]!;
                Assert.Equal("Türlogik", read["comment"]!["de-DE"]!.GetValue<string>());
                Assert.Equal("Test", read["author"]!.GetValue<string>());
                Assert.Equal("0.1", read["version"]!.GetValue<string>());
                Assert.Null(Call("tia_read_networks", new JsonObject { ["name"] = "Door_Logic", ["from"] = 1 })["properties"]);
                var (failed, why) = Raw("tia_edit_networks", Edit("Door_Logic", Text("title fr-FR", "Titre")));
                Assert.True(failed);
                Assert.Contains("no language 'fr-FR'", why);

                // review mode: it goes into the change that waits; next to a source that waits it is refused
                Staging.Forced = true;
                Assert.True(Call("tia_edit_networks", Edit("Door_Logic", Text("version", "1.2")))["staged"]!.GetValue<bool>());
                Assert.True(Call("tia_edit_networks", Edit("Door_Logic", Text("title", "Tür")))["updated_pending_change"]!.GetValue<bool>());
                var item = Staging.Pending(session.ResolvePlc(null)).Single();
                Assert.Contains("<HeaderVersion>1.2</HeaderVersion>", Staging.Payload(item));
                Assert.Contains("Tür", Staging.Payload(item));
                Assert.Contains("version", item.Summary);
                Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_New\" : Void\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n" });
                (failed, why) = Raw("tia_edit_networks", Edit("ZZ_New", Text("title", "x")));
                Assert.True(failed);
                Assert.Contains("waits under Pending changes", why);
            }
        }
    }
}
