using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>tia_create_block: new LAD/FBD blocks without hand-written SimaticML.</summary>
    public class NewBlockTests : IDisposable
    {
        const string RunTime = "FUNCTION_BLOCK \"ZZ_RunTime\"\nVERSION : 0.1\n   VAR_INPUT\n      Running : Bool;\n   END_VAR\n" +
                               "   VAR_OUTPUT\n      Hours : DInt;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n";

        readonly string workDir;
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        public NewBlockTests()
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

        JsonNode Call(string tool, JsonObject args = null)
        {
            var (error, text) = CallRaw(tool, args ?? new JsonObject());
            Assert.False(error, tool + ": " + text);
            return text.TrimStart().StartsWith("{") ? JsonNode.Parse(text) : JsonValue.Create(text);
        }

        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", name + ".xml"));

        /// <summary>A project whose PLC has one real V21 export (MotorSoftstart), so the bridge can copy its export format.</summary>
        void ProjectWithRealBlock()
        {
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture("MotorSoftstart") });
        }

        static PlcOps.ExportStyle StyleOf(string xml)
        {
            var doc = XDocument.Parse(xml);
            var block = doc.Root!.Elements().First(e => e.Name.LocalName.StartsWith("SW.Blocks."));
            return new PlcOps.ExportStyle
            {
                AttributeOrder = block.Element("AttributeList")!.Elements().Select(e => e.Name.LocalName).ToList(),
                EngineeringVersion = (string)doc.Root.Element("Engineering")!.Attribute("version"),
                InterfaceNamespace = doc.Descendants().First(e => e.Name.LocalName == "Sections").Name.NamespaceName,
            };
        }

        [Fact]
        public void Interface_entries_are_read_like_scl_declarations()
        {
            var members = NewBlock.ParseMembers(new JsonArray("Speed : Int := 100 // rpm", "Cfg : \"UDT_Motor\"", "Values : Array[0..9] of Int;",
                new JsonObject { ["name"] = "Count", ["type"] = "DInt", ["retain"] = true }), "static");
            Assert.Equal(new[] { "Speed:Int", "Cfg:\"UDT_Motor\"", "Values:Array[0..9] of Int", "Count:DInt" }, members.Select(m => m.Name + ":" + m.Type));
            Assert.Equal("100", members[0].StartValue);
            Assert.Equal("rpm", members[0].Comment);
            Assert.True(members[3].Retain);
            Assert.Throws<UserError>(() => NewBlock.ParseMembers(new JsonArray("Start Bool"), "input"));
            Assert.Throws<UserError>(() => NewBlock.ParseMembers(new JsonArray("Bad name : Bool"), "input"));   // a space needs quotes

            // seen on V20: TIA Portal takes umlauts, ß, spaces and dots in member names (not quotes)
            var hard = NewBlock.ParseMembers(new JsonArray("Länge : Int", "Maß.x : Int := 3", "\"Mit Lücke\" : Bool // mit Kommentar",
                new JsonObject { ["name"] = "Freigabe ä", ["type"] = "Bool" }), "input");
            Assert.Equal(new[] { "Länge", "Maß.x", "Mit Lücke", "Freigabe ä" }, hard.Select(m => m.Name));
            Assert.Equal("mit Kommentar", hard[2].Comment);
            Assert.Equal("\"Mit Lücke\" : Bool // mit Kommentar", NewBlock.Describe(hard[2], "input"));
            Assert.Throws<UserError>(() => NewBlock.ParseMembers(new JsonArray(new JsonObject { ["name"] = "Q\"uote", ["type"] = "Bool" }), "input"));
        }

        [Fact]
        public void The_block_is_built_like_this_projects_exports()
        {
            var style = StyleOf(Fixture("MotorSoftstart"));                                    // a real V21 export
            var sections = new Dictionary<string, List<NewBlock.Member>>
            {
                ["input"] = NewBlock.ParseMembers(new JsonArray("Enable : Bool // start request"), "input"),
                ["static"] = NewBlock.ParseMembers(new JsonArray("Count : DInt := 0"), "static"),
            };
            var xml = NewBlock.Build("FB", "LAD", "ZZ_New", 12, false, sections, null, new[] { "de-DE", "en-US" }, "Titel", "Kommentar", style);
            var doc = XDocument.Parse(xml);
            Assert.Equal("V21", (string)doc.Root!.Element("Engineering")!.Attribute("version"));
            var attributes = doc.Root.Element("SW.Blocks.FB")!.Element("AttributeList")!.Elements().Select(e => e.Name.LocalName).ToList();
            Assert.Equal(new[] { "AutoNumber", "Interface", "MemoryLayout", "Name", "Namespace", "Number", "ProgrammingLanguage", "SetENOAutomatically" }, attributes);
            Assert.Equal(style.AttributeOrder.Where(attributes.Contains), attributes);                // same order as TIA Portal's own export
            var objects = doc.Root.Element("SW.Blocks.FB")!.Element("ObjectList")!.Elements().Select(e => (string)e.Attribute("CompositionName")).ToList();
            Assert.Equal(new[] { "Comment", "CompileUnits", "Title" }, objects);
            var ids = doc.Descendants().Select(e => (string)e.Attribute("ID")).Where(i => i != null).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());

            // the app's own viewer reads it: interface with comments and start values, one empty network
            var parsed = SimaticMl.Parse(xml);
            Assert.Equal("ZZ_New", parsed.Name);
            Assert.Single(parsed.Networks);
            var enable = parsed.Interface.Single(m => m.Name == "Enable");
            Assert.Equal("Input", enable.Section);
            Assert.Equal("start request", enable.Comment);
            Assert.Equal("0", parsed.Interface.Single(m => m.Name == "Count").StartValue);
            Assert.Equal(new[] { "Input", "Output", "InOut", "Static", "Temp", "Constant" },
                doc.Descendants().Where(e => e.Name.LocalName == "Section").Select(e => (string)e.Attribute("Name")));

            // texts in the editing language (the first) only, as TIA Portal writes them (seen on V20, 2026-12-06)
            Assert.Equal(new[] { "de-DE:Titel", "en-US:" }, doc.Root.Element("SW.Blocks.FB")!.Element("ObjectList")!.Elements("MultilingualText")
                .Where(t => (string)t.Attribute("CompositionName") == "Title")
                .Descendants("AttributeList").Select(a => a.Element("Culture")!.Value + ":" + a.Element("Text")!.Value));
            Assert.Equal(new[] { "de-DE:start request" }, doc.Descendants().Where(e => e.Name.LocalName == "MultiLanguageText")
                .Select(e => (string)e.Attribute("Lang") + ":" + e.Value));
        }

        [Fact]
        public void Without_a_sample_block_V20_and_newer_still_get_their_format()
        {
            // seen on TIA Portal V20 in a new project (no block to copy from): "Missing 'Namespace' identifier attribute"
            var style = PlcOps.DefaultStyle(20);
            var xml = NewBlock.Build("FB", "LAD", "ZZ_Fresh", 1, true, new Dictionary<string, List<NewBlock.Member>>(), null, new[] { "en-US" }, null, null, style);
            var doc = XDocument.Parse(xml);
            Assert.Equal("V20", (string)doc.Root!.Element("Engineering")!.Attribute("version"));
            var attributes = doc.Root.Element("SW.Blocks.FB")!.Element("AttributeList")!.Elements().Select(e => e.Name.LocalName).ToList();
            Assert.Equal(new[] { "AutoNumber", "Interface", "MemoryLayout", "Name", "Namespace", "Number", "ProgrammingLanguage", "SetENOAutomatically" }, attributes);
            var real = StyleOf(Fixture("MotorSoftstart")).AttributeOrder;                              // a real V21 export
            Assert.Equal(real.Where(attributes.Contains), attributes.Where(real.Contains));
            Assert.Null(PlcOps.DefaultStyle(19));
        }

        [Fact]
        public void Interface_entries_are_echoed_with_start_value_comment_and_retain()
        {
            var statics = NewBlock.ParseMembers(new JsonArray(new JsonObject { ["name"] = "total", ["type"] = "DInt", ["start_value"] = "5", ["comment"] = "kept", ["retain"] = true }), "static");
            Assert.Equal("total : DInt := 5 // kept (retain)", NewBlock.Describe(statics[0], "static"));
            var inputs = NewBlock.ParseMembers(new JsonArray(new JsonObject { ["name"] = "Speed", ["type"] = "Int", ["retain"] = true }), "input");
            Assert.Equal("Speed : Int (retain)", NewBlock.Describe(inputs[0], "input"));          // an FB input can be retentive too
        }

        [Fact]
        public void An_fc_gets_a_return_value_and_no_static_section()
        {
            var xml = NewBlock.Build("FC", "FBD", "ZZ_Scale", 5, true, new Dictionary<string, List<NewBlock.Member>>(), "Real", new[] { "en-US" }, null, null, null);
            var doc = XDocument.Parse(xml);
            Assert.Equal(new[] { "Input", "Output", "InOut", "Temp", "Constant", "Return" },
                doc.Descendants().Where(e => e.Name.LocalName == "Section").Select(e => (string)e.Attribute("Name")));
            Assert.Equal("Real", (string)doc.Descendants().Single(e => e.Name.LocalName == "Member").Attribute("Datatype"));
            Assert.Null(doc.Root!.Element("Engineering"));                                           // no sample: no version header
        }

        [Fact]
        public void A_new_block_is_created_and_the_first_call_fills_its_empty_network()
        {
            ProjectWithRealBlock();
            var plc = session.ResolvePlc(null);
            Call("tia_write_source", new JsonObject { ["source"] = RunTime });
            var created = Call("tia_create_block", new JsonObject
            {
                ["name"] = "ZZ_LAD_Test", ["type"] = "FC", ["language"] = "LAD", ["folder"] = "ZZ_Claude_Test",
                ["interface"] = new JsonObject { ["input"] = new JsonArray("Enable : Bool // run the counter") },
                ["title"] = "ZZ test block",
            })!;
            // the answer shows everything that went into the block (seen on V20: start values and comments looked lost)
            Assert.Equal("Enable : Bool // run the counter", created["interface"]!["input"]![0]!.GetValue<string>());
            Assert.Equal("Void", created["return_type"]!.GetValue<string>());
            Assert.Equal("ZZ_Claude_Test", PlcOps.FindBlockOrType(plc, "ZZ_LAD_Test").Folder);
            var exported = PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "ZZ_LAD_Test").Item, false);
            Assert.Contains("<Namespace", exported);                                                   // like the project's own V21 export
            Assert.Contains("Enable", exported);

            var call = Call("tia_add_call", new JsonObject
            {
                ["block"] = "ZZ_LAD_Test", ["call"] = "ZZ_RunTime", ["parameters"] = new JsonObject { ["Running"] = "#Enable" },
            })!;
            Assert.True(call["filled_empty_network"]!.GetValue<bool>());
            Assert.Equal(1, call["new_network"]!.GetValue<int>());
            var networks = Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_LAD_Test" })!;
            Assert.Equal(1, networks["network_count"]!.GetValue<int>());                            // no empty network left in front of it
        }

        [Fact]
        public void A_multi_instance_call_declares_its_static_variable_when_missing()
        {
            // seen on TIA Portal V20: without the static the block was imported but did not compile ("Missing instance DB")
            ProjectWithRealBlock();
            var plc = session.ResolvePlc(null);
            Call("tia_write_source", new JsonObject { ["source"] = RunTime });
            Call("tia_create_block", new JsonObject { ["name"] = "ZZ_FBD_Test", ["type"] = "FB", ["language"] = "FBD",
                                                      ["interface"] = new JsonObject { ["static"] = new JsonArray("count : Int") } });
            var first = Call("tia_add_call", new JsonObject { ["block"] = "ZZ_FBD_Test", ["call"] = "ZZ_RunTime", ["multi_instance"] = true, ["instance"] = "#run1" })!;
            Assert.Equal("run1 : \"ZZ_RunTime\"", first["static_added"]!.GetValue<string>());
            Assert.Equal("#run1", first["instance"]!.GetValue<string>());
            var second = Call("tia_add_call", new JsonObject { ["block"] = "ZZ_FBD_Test", ["call"] = "ZZ_RunTime", ["multi_instance"] = true, ["instance"] = "run1" })!;
            Assert.Null(second["static_added"]);                                                       // the second call uses the same instance

            var doc = XDocument.Parse(PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "ZZ_FBD_Test").Item, false));
            var statics = doc.Descendants().Single(e => e.Name.LocalName == "Section" && (string)e.Attribute("Name") == "Static")
                             .Elements().Select(m => (string)m.Attribute("Name") + ":" + (string)m.Attribute("Datatype"));
            Assert.Equal(new[] { "count:Int", "run1:\"ZZ_RunTime\"" }, statics);

            var (error, text) = CallRaw("tia_add_call", new JsonObject { ["block"] = "ZZ_FBD_Test", ["call"] = "ZZ_RunTime", ["multi_instance"] = true, ["instance"] = "count" });
            Assert.True(error);
            Assert.Contains("of type Int", text);

            // a multi-instance of itself: seen on V20, the static was declared and TIA Portal reported a recursion
            var before = PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "ZZ_FBD_Test").Item, false);
            (error, text) = CallRaw("tia_add_call", new JsonObject { ["block"] = "ZZ_FBD_Test", ["call"] = "\"ZZ_FBD_Test\"", ["multi_instance"] = true, ["instance"] = "self" });
            Assert.True(error);
            Assert.Contains("cannot hold a multi-instance of itself", text);
            Assert.Contains("leave out multi_instance", text);
            Assert.Equal(before, PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "ZZ_FBD_Test").Item, false));
        }

        [Fact]
        public void The_static_is_added_to_a_real_export_like_TIA_Portal_writes_it()
        {
            var xml = CallNetwork.DeclareMultiInstance(Fixture("MotorSoftstart"), "ramp1", "ZZ_Ramp");
            var doc = XDocument.Parse(xml);
            var section = doc.Descendants().Single(e => e.Name.LocalName == "Section" && (string)e.Attribute("Name") == "Static");
            var member = section.Elements().Last();
            Assert.Equal(section.Name.Namespace, member.Name.Namespace);
            Assert.Equal("ramp1", (string)member.Attribute("Name"));
            Assert.Equal("\"ZZ_Ramp\"", (string)member.Attribute("Datatype"));
            Assert.Equal("\"ZZ_Ramp\"", CallNetwork.MultiInstanceType(doc, "RAMP1"));
            Assert.Equal(xml, CallNetwork.DeclareMultiInstance(xml, "ramp1", "ZZ_Ramp"));               // only once
        }

        [Fact]
        public void In_review_mode_the_new_block_and_its_call_are_one_pending_change()
        {
            ProjectWithRealBlock();
            Staging.Forced = true;
            Call("tia_write_source", new JsonObject { ["source"] = RunTime });
            Call("tia_create_block", new JsonObject { ["name"] = "ZZ_LAD_Test", ["interface"] = new JsonObject { ["input"] = new JsonArray("Enable : Bool") } });
            Call("tia_add_call", new JsonObject { ["block"] = "ZZ_LAD_Test", ["call"] = "ZZ_RunTime", ["parameters"] = new JsonObject { ["Running"] = "#Enable" } });
            var pending = Staging.List(pendingOnly: true);
            Assert.Equal(3, pending.Count);                                                           // FB, its instance DB, the new block with the call
            var block = pending.Single(i => i.Targets.Contains("ZZ_LAD_Test"));
            Assert.Contains("new LAD FC", block.Summary);
            Assert.Contains("CallInfo Name=\"ZZ_RunTime\"", Staging.Payload(block));

            foreach (var item in Staging.InApplyOrder(Staging.List(pendingOnly: true))) Staging.Apply(session, Staging.Find(item.Id));
            Assert.Contains("CallInfo Name=\"ZZ_RunTime\"", PlcOps.ExportXml(PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_LAD_Test").Item, false));
        }

        [Fact]
        public void A_block_the_bridge_broke_is_backed_up_from_the_XML_it_imported_last()
        {
            ProjectWithRealBlock();
            Call("tia_create_block", new JsonObject { ["name"] = "ZZ_Broken", ["type"] = "FC" });
            var plc = session.ResolvePlc(null);
            var good = PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "ZZ_Broken").Item, false);
            // a network that does not compile (in TIA Portal: e.g. an FC output read in LAD): no export, and LAD has no source
            var broken = good.Replace("</Document>", "<!-- MAKE_INCONSISTENT --></Document>");
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = broken });
            Assert.Throws<UserError>(() => PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "ZZ_Broken").Item, false));

            // replacing it again keeps the broken version: the XML the bridge imported, as the block is unchanged since
            var replaced = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = good });
            var backup = replaced!["backup"] as JsonObject;
            Assert.NotNull(backup);
            Assert.Contains("imported last", backup!["note"]!.GetValue<string>());
            Assert.Contains("MAKE_INCONSISTENT", File.ReadAllText(backup["file"]!.GetValue<string>()));
            Assert.Contains(Backups.List(null, null, "ZZ_Broken"), e => e.Id == backup["id"]!.GetValue<string>());
            Assert.DoesNotContain(Backups.List(null, null, null), e => e.XmlPath.Contains("last-imported"));

            // changed by hand after the bridge's import: that XML is not the block any more, and the answer says no copy was kept
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = broken });
            var item = PlcOps.FindBlockOrType(plc, "ZZ_Broken").Item;
            TestIsolation.ChangedByHand(item);
            // nothing is replaced without a backup now (reviewer, 2026-12-07), unless the user agreed
            var (refused, why) = CallRaw("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = good });
            Assert.True(refused);
            Assert.Contains("could not be backed up first", why);
            Assert.Contains("no copy of its current version can be kept", why);
            Assert.Contains("allow_without_backup=true", why);
            var again = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = good, ["allow_without_backup"] = true });
            Assert.Contains("not backed up, as the user allowed", again!["backup"]!.GetValue<string>());
        }

        [Fact]
        public void A_block_broken_by_an_inserted_network_can_be_read_and_repaired()
        {
            // as in the VM: a network inserted into ZZ_Direct_Lad read an FC output, the block no longer compiled, and
            // tia_edit_networks could not fix it because TIA Portal does not export a block that does not compile
            ProjectWithRealBlock();
            Call("tia_create_block", new JsonObject { ["name"] = "ZZ_Repair", ["type"] = "FC" });
            var network = Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_Repair", ["from"] = 1 })!["networks"]![0]!["xml"]!.GetValue<string>();
            var good = network.Replace("</SW.Blocks.CompileUnit>", "<!-- good --></SW.Blocks.CompileUnit>");
            var broken = network.Replace("</SW.Blocks.CompileUnit>", "<!-- MAKE_INCONSISTENT --></SW.Blocks.CompileUnit>");
            Call("tia_edit_networks", new JsonObject { ["name"] = "ZZ_Repair",
                ["edits"] = new JsonArray(new JsonObject { ["action"] = "insert_after", ["network"] = 1, ["xml"] = broken }) });
            var plc = session.ResolvePlc(null);
            Assert.Throws<UserError>(() => PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "ZZ_Repair").Item, false));

            var read = Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_Repair", ["from"] = 2 })!;
            Assert.Contains("imported last", read["note"]!.GetValue<string>());
            Assert.Contains("MAKE_INCONSISTENT", read["networks"]![0]!["xml"]!.GetValue<string>());

            var repaired = Call("tia_edit_networks", new JsonObject { ["name"] = "ZZ_Repair",
                ["edits"] = new JsonArray(new JsonObject { ["action"] = "replace", ["network"] = 2, ["xml"] = good }) })!;
            Assert.Contains("imported last", repaired["note"]!.GetValue<string>());
            Assert.Contains("imported last", repaired["backup"]!["note"]!.GetValue<string>());       // the broken version is kept too
            var now = PlcOps.ExportXml(PlcOps.FindBlockOrType(plc, "ZZ_Repair").Item, false);          // exports again
            Assert.DoesNotContain("MAKE_INCONSISTENT", now);

            // broken and then changed outside the bridge: no copy, so the answer names the backup to restore
            Call("tia_edit_networks", new JsonObject { ["name"] = "ZZ_Repair",
                ["edits"] = new JsonArray(new JsonObject { ["action"] = "replace", ["network"] = 2, ["xml"] = broken }) });
            TestIsolation.ChangedByHand(PlcOps.FindBlockOrType(plc, "ZZ_Repair").Item);
            var (error, text) = CallRaw("tia_edit_networks", new JsonObject { ["name"] = "ZZ_Repair",
                ["edits"] = new JsonArray(new JsonObject { ["action"] = "replace", ["network"] = 2, ["xml"] = good }) });
            Assert.True(error);
            Assert.Contains("call tia_restore_backup with id=", text);
        }

        [Fact]
        public void Retain_is_written_for_FB_parameters_and_refused_where_nothing_is_kept()
        {
            ProjectWithRealBlock();
            JsonObject Retained(string name) => new JsonObject { ["name"] = name, ["type"] = "Int", ["retain"] = true };
            Call("tia_create_block", new JsonObject
            {
                ["name"] = "ZZ_RetainFb", ["type"] = "FB",
                ["interface"] = new JsonObject
                {
                    ["input"] = new JsonArray(Retained("inR"), "inN : Int"), ["output"] = new JsonArray(Retained("outR")),
                    ["in_out"] = new JsonArray(Retained("ioR")), ["static"] = new JsonArray(Retained("stR")),
                },
            });
            // as TIA Portal V20 exports an SCL FB with VAR_INPUT RETAIN / VAR_OUTPUT RETAIN / VAR_IN_OUT RETAIN / VAR RETAIN
            var doc = XDocument.Parse(PlcOps.ExportXml(PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_RetainFb").Item, false));
            var retained = doc.Descendants().Where(e => e.Name.LocalName == "Member" && (string)e.Attribute("Remanence") == "Retain")
                              .Select(e => e.Parent!.Attribute("Name")!.Value + "." + e.Attribute("Name")!.Value);
            Assert.Equal(new[] { "Input.inR", "Output.outR", "InOut.ioR", "Static.stR" }, retained);

            var (e1, t1) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_RetainFc", ["type"] = "FC",
                ["interface"] = new JsonObject { ["input"] = new JsonArray(Retained("a")) } });
            Assert.True(e1);
            Assert.Contains("input.a", t1);
            Assert.Contains("an FC has no instance DB", t1);
            var (e2, t2) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_RetainTemp", ["type"] = "FB",
                ["interface"] = new JsonObject { ["temp"] = new JsonArray(Retained("t")) } });
            Assert.True(e2);
            Assert.Contains("temp.t", t2);
        }

        [Fact]
        public void New_blocks_staged_one_after_the_other_get_different_numbers()
        {
            ProjectWithRealBlock();
            Staging.Forced = true;
            var numbers = new[] { "ZZ_N1", "ZZ_N2", "ZZ_N3" }
                .Select(n => (int)Call("tia_create_block", new JsonObject { ["name"] = n, ["type"] = "FC" })["number"]).ToList();
            Assert.Equal(3, numbers.Distinct().Count());
            var fb = (int)Call("tia_create_block", new JsonObject { ["name"] = "ZZ_N4", ["type"] = "FB" })["number"];
            Assert.Equal(numbers[0], fb);                                                            // FB numbers are their own

            var (error, text) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_N5", ["type"] = "FC", ["number"] = numbers[1] });
            Assert.True(error);
            Assert.Contains("pending change", text);
        }

        [Fact]
        public void Wrong_requests_are_refused_before_anything_is_created()
        {
            ProjectWithRealBlock();
            var (e1, t1) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_X", ["type"] = "FC", ["interface"] = new JsonObject { ["static"] = new JsonArray("A : Int") } });
            Assert.True(e1);
            Assert.Contains("no static", t1);
            var (e2, t2) = CallRaw("tia_create_block", new JsonObject { ["name"] = "MotorSoftstart" });
            Assert.True(e2);
            Assert.Contains("already exists", t2);
            var (e3, _) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_Y", ["language"] = "SCL" });
            Assert.True(e3);
            var (e4, t4) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_Z", ["interface"] = new JsonObject { ["input"] = new JsonArray("A : Bool"), ["output"] = new JsonArray("a : Int") } });
            Assert.True(e4);
            Assert.Contains("more than once", t4);
            // TIA Portal V20 refuses these on import ("The value cannot be changed"); seen on the real test project
            var (e5, t5) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_V", ["type"] = "FC",
                ["interface"] = new JsonObject { ["input"] = new JsonArray("Setpoint : Real := 1.5"), ["constant"] = new JsonArray("MAX : Int := 100") } });
            Assert.True(e5);
            Assert.Contains("input.Setpoint", t5);
            Assert.DoesNotContain("MAX", t5);
            var (e6, t6) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_W", ["type"] = "FB",
                ["interface"] = new JsonObject { ["in_out"] = new JsonArray("io : Int := 3"), ["temp"] = new JsonArray("t : Int := 3") } });
            Assert.True(e6);
            Assert.Contains("temp.t", t6);
            Assert.DoesNotContain("in_out.io", t6);
            Assert.Null(PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_X"));
            Assert.Null(PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_V"));
        }

        [Fact]
        public void A_mistyped_or_unquoted_data_type_gets_a_warning_right_away()
        {
            // seen on V20: "a : Intt" was imported without complaint; only the compile said "Data type Intt is unknown."
            ProjectWithRealBlock();
            var answer = Call("tia_create_block", new JsonObject
            {
                ["name"] = "ZZ_Types", ["type"] = "FB",
                ["interface"] = new JsonObject
                {
                    ["input"] = new JsonArray("a : Intt", "b : Array[0..3] of Boool", "c : String[20]", "d : IEC_TIMER", "e : DTL", "f : Timer"),
                    ["static"] = new JsonArray("m : MotorSoftstart", "q : \"MotorSoftstart\"", "t : TON_TIME", "u : TON", "v : TOF", "w : CTU", "x : R_TRIG",
                                              "hw : HW_IO := 257", "ob : OB_ANY", "p : PORT", "conn : TCON_IP_v4", "e1 : EVENT_ANY"),
                },
            });
            var warnings = answer!["warnings"]!.AsArray().Select(w => w!.GetValue<string>()).ToList();
            Assert.Equal(3, warnings.Count);
            Assert.Contains(warnings, w => w.Contains("'Intt'") && w.Contains("Int?"));
            Assert.Contains(warnings, w => w.Contains("'Boool'") && w.Contains("Bool?"));
            Assert.Contains(warnings, w => w.Contains("m : MotorSoftstart") && w.Contains("\"MotorSoftstart\""));

            var clean = Call("tia_create_block", new JsonObject { ["name"] = "ZZ_Clean", ["interface"] = new JsonObject { ["input"] = new JsonArray("x : LReal", "y : WString[10]") } });
            Assert.Null(clean!["warnings"]);

            // seen on V20 in an empty project: a name that exists nowhere passed without a word
            var unknown = Call("tia_create_block", new JsonObject { ["name"] = "ZZ_Unknown", ["type"] = "FB",
                ["interface"] = new JsonObject { ["static"] = new JsonArray("cfg : ZZ_NoSuchUdt", "t : TON_TIME", "i : IEC_COUNTER") } });
            var unknownWarnings = unknown!["warnings"]!.AsArray().Select(w => w!.GetValue<string>()).ToList();
            Assert.Equal(new[] { "cfg" }, unknownWarnings.Select(w => Regex.Match(w, @"'(\w+) :").Groups[1].Value));
            Assert.Contains("neither an S7 data type nor a PLC data type or FB", unknownWarnings[0]);

            // ... and with a start value TIA Portal V20 refused the whole import when it was applied: refused up front now
            var (refused, why) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_Delay", ["type"] = "FB",
                ["interface"] = new JsonObject { ["input"] = new JsonArray("Delay : Tme := T#2s") } });
            Assert.True(refused);
            Assert.Contains("Nothing was created", why);
            Assert.Contains("Delay : Tme' := T#2s", why);
            Assert.Contains("Did you mean Time?", why);
            Assert.Null(PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_Delay"));
        }

        [Fact]
        public void A_know_how_protected_block_is_named_as_such_instead_of_a_raw_export_error()
        {
            // seen on V20 (a protected OB): Openness only said "The export of block '...' is not permitted."
            ProjectWithRealBlock();
            var item = PlcOps.FindBlockOrType(session.ResolvePlc(null), "MotorSoftstart").Item;
            item.GetType().GetProperty("IsKnowHowProtected")!.SetValue(item, true);
            var calls = new (string tool, JsonObject args)[]
            {
                ("tia_read_block", new JsonObject { ["name"] = "MotorSoftstart" }),
                ("tia_export_xml", new JsonObject { ["name"] = "MotorSoftstart" }),
                ("tia_read_networks", new JsonObject { ["name"] = "MotorSoftstart" }),
                ("tia_copy_block", new JsonObject { ["source"] = "MotorSoftstart", ["new_name"] = "ZZ_Copy" }),
                ("tia_edit_networks", new JsonObject { ["name"] = "MotorSoftstart", ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 1 }) }),
            };
            foreach (var (tool, args) in calls)
            {
                var (error, text) = CallRaw(tool, args);
                Assert.True(error, tool + ": " + text);
                Assert.Contains("know-how protected", text);
                Assert.True(text.Contains("password"), tool + ": " + text);
                Assert.DoesNotContain("exception", text);
            }
        }

        [Fact]
        public void Reading_a_block_lists_its_retentive_members()
        {
            ProjectWithRealBlock();
            var sections = new Dictionary<string, List<NewBlock.Member>>
            {
                ["static"] = NewBlock.ParseMembers(new JsonArray(new JsonObject { ["name"] = "Hours", ["type"] = "DInt", ["retain"] = true }, "Pulse : Bool"), "static"),
            };
            var xml = NewBlock.Build("FB", "LAD", "ZZ_Retain", 77, false, sections, null, new[] { "en-US" }, null, null, null);
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml });
            var read = Call("tia_read_block", new JsonObject { ["name"] = "ZZ_Retain", ["format"] = "xml" })!;
            Assert.Contains("Remanence=\"Retain\"", read["content"]!.GetValue<string>());
            Assert.Null(read["retain"]);                                                              // xml shows it itself

            var info = typeof(PlcOps).GetMethod("RetainInfo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .Invoke(null, new object[] { PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_Retain") });
            Assert.Equal(new[] { "Static.Hours" }, (List<string>)info!);
        }

        [Fact]
        public void Names_TIA_Portal_refuses_are_refused_before_anything_waits()
        {
            // seen on V20: 126 characters ("The block name ... is invalid") and a quote ("invalid character at Position 4") failed
            // only when the staged change was applied
            ProjectWithRealBlock();
            Staging.Forced = true;
            var tooLong = "ZZ_Long_" + new string('x', 118);                                         // 126 characters
            var (e1, t1) = CallRaw("tia_create_block", new JsonObject { ["name"] = tooLong });
            Assert.True(e1);
            Assert.Contains("at most 125 characters", t1);
            var (e2, t2) = CallRaw("tia_create_block", new JsonObject { ["name"] = "ZZ_Q\"uote" });
            Assert.True(e2);
            Assert.Contains("quote", t2);
            var (e3, t3) = CallRaw("tia_copy_block", new JsonObject { ["source"] = "MotorSoftstart", ["new_name"] = tooLong });
            Assert.True(e3, t3);
            Assert.Contains("at most 125 characters", t3);
            Assert.Empty(Staging.List(pendingOnly: true));

            Call("tia_create_block", new JsonObject { ["name"] = tooLong.Substring(0, 125) });          // the longest that works
            Call("tia_create_block", new JsonObject { ["name"] = "ZZ_LAD Größe.2" });                   // spaces, dots, umlauts are fine
            Assert.Equal(2, Staging.List(pendingOnly: true).Count);
        }
    }
}
