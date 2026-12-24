using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>Changing single networks of big blocks: Claude sends only the changed networks; the bridge merges them.</summary>
    public class NetworkEditTests : IDisposable
    {
        readonly string workDir;
        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", name + ".xml"));

        public NetworkEditTests()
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

        static string Unit(string xml, int network) => NetworkEdit.Units(XDocument.Parse(xml))[network - 1].ToString();

        [Fact]
        public void Replace_insert_and_delete_networks()
        {
            var xml = Fixture("AlarmsContainer");                          // 3 networks
            var changed = Unit(xml, 2).Replace("<Component Name=\"Reset\" />", "<Component Name=\"Acknowledge\" />");
            var edits = new[]
            {
                new NetworkEdit.Edit { Action = "replace", Network = 2, Xml = changed },
                new NetworkEdit.Edit { Action = "insert_after", Network = 3, Xml = Unit(xml, 2) },   // a copy at the end
                new NetworkEdit.Edit { Action = "delete", Network = 1 },
            };
            var merged = NetworkEdit.Merge(xml, edits, out var before, out var after);
            Assert.Equal(3, before);
            Assert.Equal(3, after);

            var doc = SimaticMl.Parse(merged);
            Assert.Equal(3, doc.Networks.Count);
            Assert.Contains(doc.Networks[0].Graph.Operands.Values, o => o.Text.Contains("Acknowledge"));   // old network 2, changed
            Assert.Contains(doc.Networks[2].Graph.Operands.Values, o => o.Text.Contains("Reset"));         // the copy

            // IDs stay unique (TIA Portal rejects duplicates)
            var ids = XDocument.Parse(merged).Descendants().Select(e => (string)e.Attribute("ID")).Where(i => i != null).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());

            // the compare sees exactly that: one changed, one added, one removed
            var diff = BlockDiff.Compare(SimaticMl.Parse(xml), doc);
            Assert.Equal(1, diff.Removed);
            Assert.Equal(1, diff.Added);
        }

        [Fact]
        public void Deleting_a_network_does_not_mark_the_following_ones_as_changed()
        {
            var xml = Fixture("AlarmsContainer");
            var merged = NetworkEdit.Merge(xml, new[] { new NetworkEdit.Edit { Action = "delete", Network = 1 } }, out _, out _);
            var diff = BlockDiff.Compare(SimaticMl.Parse(xml), SimaticMl.Parse(merged));
            Assert.Equal(1, diff.Removed);
            Assert.Equal(0, diff.Changed);       // networks 2 and 3 are now 1 and 2, but unchanged
            Assert.Equal(0, diff.Added);
        }

        [Fact]
        public void Wrong_edits_are_refused_before_anything_changes()
        {
            var xml = Fixture("AlarmsContainer");
            Assert.Throws<UserError>(() => NetworkEdit.Merge(xml, new[] { new NetworkEdit.Edit { Action = "delete", Network = 7 } }, out _, out _));
            Assert.Throws<UserError>(() => NetworkEdit.Merge(xml, new[] { new NetworkEdit.Edit { Action = "replace", Network = 1, Xml = "<FlgNet />" } }, out _, out _));
            Assert.Throws<UserError>(() => NetworkEdit.Merge(xml, new[] { new NetworkEdit.Edit { Action = "replace", Network = 1, Xml = "<SW.Blocks.CompileUnit" } }, out _, out _));
            Assert.Throws<UserError>(() => NetworkEdit.Merge(xml, Enumerable.Range(1, 3).Select(i => new NetworkEdit.Edit { Action = "delete", Network = i }).ToList(), out _, out _));
        }

        [Fact]
        public void Tools_read_an_overview_and_change_one_network()
        {
            using (var session = new TiaSession())
            {
                var server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
                JsonNode Call(string tool, JsonObject args)
                {
                    var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                    var result = server.HandleLine(request.ToJsonString())!["result"]!;
                    var text = result["content"]![0]!["text"]!.GetValue<string>();
                    Assert.False(result["isError"]!.GetValue<bool>(), tool + ": " + text);
                    return JsonNode.Parse(text);
                }
                Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
                Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture("AlarmsContainer") });

                var overview = Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer" })!;
                Assert.Equal(3, overview["network_count"]!.GetValue<int>());
                Assert.Equal(3, overview["networks"]!.AsArray().Count);
                Assert.Null(overview["networks"]![0]!["xml"]);                       // overview only: small

                var one = Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer", ["from"] = 2 })!;
                var unit = one["networks"]!.AsArray().Single()!["xml"]!.GetValue<string>();
                Assert.StartsWith("<SW.Blocks.CompileUnit", unit);

                var edited = Call("tia_edit_networks", new JsonObject
                {
                    ["name"] = "AlarmsContainer",
                    ["edits"] = new JsonArray(new JsonObject { ["action"] = "replace", ["network"] = 2, ["xml"] = unit.Replace("<Component Name=\"Reset\" />", "<Component Name=\"Acknowledge\" />") }),
                })!;
                Assert.Equal(3, edited["networks_after"]!.GetValue<int>());
                Assert.NotNull(edited["backup"]);                                    // backed up before the import

                var plc = session.ResolvePlc(null);
                var now = SimaticMl.Parse(PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "AlarmsContainer").Item, false));
                Assert.Contains(now.Networks[1].Graph.Operands.Values, o => o.Text.Contains("Acknowledge"));
                Assert.Single(PlcOps.AllBlocks(plc), b => Late.Str(b.item, "Name") == "AlarmsContainer");
            }
        }

        [Fact]
        public void Compare_of_big_code_is_fast()
        {
            var lines = string.Join("\n", Enumerable.Range(1, 20000).Select(i => "x" + i + " := " + i + ";"));
            var changed = lines.Replace("x10000 := 10000;", "x10000 := 0;");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var diff = BlockDiff.Lines(lines, changed);
            Assert.True(watch.ElapsedMilliseconds < 3000, "took " + watch.ElapsedMilliseconds + " ms");
            Assert.Single(diff, d => d.kind == DiffKind.Changed);
        }

        static string Texts(string composition, params string[] cultureAndText) =>
            "<MultilingualText ID=\"1\" CompositionName=\"" + composition + "\"><ObjectList>" + string.Concat(Enumerable.Range(0, cultureAndText.Length / 2).Select(i =>
                "<MultilingualTextItem ID=\"2\" CompositionName=\"Items\"><AttributeList><Culture>" + cultureAndText[2 * i] + "</Culture><Text>" + cultureAndText[2 * i + 1] +
                "</Text></AttributeList></MultilingualTextItem>")) + "</ObjectList></MultilingualText>";

        static string UnitWith(string texts) =>
            "<SW.Blocks.CompileUnit ID=\"3\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource /><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList>" +
            (texts.Length == 0 ? "" : "<ObjectList>" + texts + "</ObjectList>") + "</SW.Blocks.CompileUnit>";

        [Fact]
        public void A_replaced_network_keeps_the_texts_in_the_languages_the_new_xml_does_not_name()
        {
            // seen on V20 with three project languages, 2026-12-24: XML with only the English texts emptied the German and Portuguese ones
            var block = "<Document><SW.Blocks.FC ID=\"0\"><AttributeList><Name>ZZ_L3</Name></AttributeList><ObjectList>" +
                        UnitWith(Texts("Comment", "de-DE", "Hinweis", "en-US", "Note", "pt-PT", "Nota") + Texts("Title", "de-DE", "Titel", "en-US", "Title", "pt-PT", "")) +
                        "</ObjectList></SW.Blocks.FC></Document>";
            string After(string texts)
            {
                var merged = XDocument.Parse(NetworkEdit.Merge(block, new[] { new NetworkEdit.Edit { Action = "replace", Network = 1, Xml = UnitWith(texts) } }, out _, out _));
                var ids = merged.Descendants().Select(e => (string)e.Attribute("ID")).Where(i => i != null).ToList();
                Assert.Equal(ids.Count, ids.Distinct().Count());
                return string.Join("; ", merged.Descendants("MultilingualText").OrderBy(t => (string)t.Attribute("CompositionName")).Select(t => (string)t.Attribute("CompositionName") + " " +
                    string.Join(", ", t.Descendants("MultilingualTextItem").OrderBy(SimaticMl.CultureOf, StringComparer.Ordinal).Select(i => SimaticMl.CultureOf(i) + "=" + SimaticMl.CultureText(i)))));
            }
            Assert.Equal("Comment de-DE=Hinweis, en-US=New note, pt-PT=Nota; Title de-DE=Titel, en-US=New title",
                         After(Texts("Comment", "en-US", "New note") + Texts("Title", "en-US", "New title")));
            // sent empty with its language: emptied, as asked; not sent at all: as it was
            Assert.Equal("Comment de-DE=, en-US=New note, pt-PT=Nota; Title de-DE=Titel, en-US=Title, pt-PT=",
                         After(Texts("Comment", "de-DE", "", "en-US", "New note")));
            Assert.Equal("Comment de-DE=Hinweis, en-US=Note, pt-PT=Nota; Title de-DE=Titel, en-US=Title, pt-PT=", After(""));
        }
    }
}
