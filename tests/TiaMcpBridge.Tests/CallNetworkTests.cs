using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>tia_add_call: call networks built from the called block's interface.</summary>
    public class CallNetworkTests : IDisposable
    {
        const string V5 = "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5";
        const string RunTime =
            "FUNCTION_BLOCK \"ZZ_RunTime\"\n{ S7_Optimized_Access := 'TRUE' }\nVERSION : 0.1\n" +
            "   VAR_INPUT\n      Running : Bool;   // Motor/drive is running (feedback)\n   END_VAR\n\n" +
            "   VAR_OUTPUT\n      Hours : DInt;   // Total run time, full hours\n      Minutes : Int;   // minutes within the hour (0..59)\n   END_VAR\n\n" +
            "   VAR\n      tonSecond {InstructionName := 'TON_TIME'; LibVersion := '1.0'} : TON_TIME;   // 1 s pulse\n   END_VAR\n" +
            "   VAR RETAIN\n      statSeconds : Int;\n      statMinutes : Int;\n      statHours : DInt;\n   END_VAR\n\n" +
            "BEGIN\n   #tonSecond(IN := #Running AND NOT #tonSecond.Q, PT := T#1S);\nEND_FUNCTION_BLOCK\n";

        readonly string workDir;
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        public CallNetworkTests()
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

        void ProjectWithLadBlock()
        {
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "MotorSoftstart.xml"));
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml });
        }

        static List<CallNetwork.Pin> RunTimePins() => CallNetwork.InterfaceFromSource(RunTime, "ZZ_RunTime");

        /// <summary>The same document with IDs removed and UIds numbered by first appearance (so only the structure is compared).</summary>
        static string Canonical(string xml)
        {
            var doc = XElement.Parse(xml);
            var map = new Dictionary<string, string>();
            foreach (var e in doc.DescendantsAndSelf())
            {
                e.Attribute("ID")?.Remove();
                var uid = e.Attribute("UId");
                if (uid != null) uid.Value = map.TryGetValue(uid.Value, out var m) ? m : map[uid.Value] = (map.Count + 1).ToString();
            }
            return doc.ToString(SaveOptions.DisableFormatting);
        }

        [Fact]
        public void The_interface_is_read_from_the_scl_source()
        {
            var pins = RunTimePins();
            Assert.Equal(new[] { "Running:Input:Bool", "Hours:Output:DInt", "Minutes:Output:Int" }, pins.Select(p => p.Name + ":" + p.Section + ":" + p.Type));
            var fc = CallNetwork.InterfaceFromSource("FUNCTION \"Scale\" : Real\nVAR_INPUT In : Int; END_VAR\nVAR_IN_OUT Cfg : \"UDT_Cfg\"; END_VAR\nBEGIN\nEND_FUNCTION\n", "Scale");
            Assert.Equal(new[] { "In:Input:Int", "Cfg:InOut:\"UDT_Cfg\"", "Ret_Val:Return:Real" }, fc.Select(p => p.Name + ":" + p.Section + ":" + p.Type));
        }

        [Fact]
        public void The_fbd_network_is_built_like_the_one_tia_portal_exported()
        {
            // network 35 of the real test (FBD, TIA Portal V19), tag names anonymised
            var exported = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "CallNetwork_FBD.xml"));
            var built = CallNetwork.Build(V5, "FBD", "ZZ_RunTime", "FB", "ZZ_RunTime_DB", false, RunTimePins(),
                new Dictionary<string, string> { ["Running"] = "\"FGDB_Drive@PROTEC_PLUS\".busy" }, "en-US", "ZZ Run-time counter", "Run-time counter", out var open);
            Assert.Equal(Canonical(exported), Canonical(built));
            Assert.Equal(new[] { "Hours", "Minutes" }, open);
        }

        [Fact]
        public void In_lad_the_call_is_fed_from_the_power_rail()
        {
            var built = XElement.Parse(CallNetwork.Build(V5, "LAD", "ZZ_RunTime", "FB", "C_RunTime", true, RunTimePins(),
                new Dictionary<string, string> { ["Running"] = "#motorRunning", ["Hours"] = "\"Stats\".hours" }, "de-DE", "t", null, out _));
            XNamespace ns = V5;
            var en = built.Descendants(ns + "Wire").First();
            Assert.NotNull(en.Element(ns + "Powerrail"));
            Assert.Equal("LocalVariable", (string)built.Descendants(ns + "Instance").Single().Attribute("Scope"));
            Assert.Equal("LAD", built.Descendants("ProgrammingLanguage").Single().Value);
            Assert.Contains(built.Descendants(ns + "Component"), c => (string)c.Attribute("Name") == "hours");
        }

        [Fact]
        public void Constants_and_wrong_operands()
        {
            XNamespace ns = V5;
            var literal = CallNetwork.Access(ns, "true", "Bool", 1);
            Assert.Equal("LiteralConstant", (string)literal.Attribute("Scope"));
            Assert.Equal("TRUE", literal.Descendants(ns + "ConstantValue").Single().Value);
            Assert.Equal("TypedConstant", (string)CallNetwork.Access(ns, "T#5s", "Time", 2).Attribute("Scope"));
            Assert.Contains("symbolic", Assert.Throws<UserError>(() => CallNetwork.Access(ns, "%M10.0", "Bool", 3)).Message);
            Assert.Throws<UserError>(() => CallNetwork.Access(ns, "Running", "Bool", 4));   // neither quoted nor #

            var unknown = Assert.Throws<UserError>(() => CallNetwork.Build(V5, "LAD", "ZZ_RunTime", "FB", "X", false, RunTimePins(),
                new Dictionary<string, string> { ["Run"] = "TRUE" }, "en-US", null, null, out _));
            Assert.Contains("Running (Input, Bool)", unknown.Message);                         // lists the real parameters
            var fcPins = new List<CallNetwork.Pin> { new CallNetwork.Pin { Name = "In", Section = "Input", Type = "Int" } };
            Assert.Throws<UserError>(() => CallNetwork.Build(V5, "LAD", "Scale", "FC", null, false, fcPins, new Dictionary<string, string>(), "en-US", null, null, out _));
        }

        [Fact]
        public void A_call_is_added_at_the_end_with_its_instance_db()
        {
            ProjectWithLadBlock();
            var plc = session.ResolvePlc(null);
            var before = Call("tia_read_networks", new JsonObject { ["name"] = "MotorSoftstart" })!["network_count"]!.GetValue<int>();
            Call("tia_write_source", new JsonObject { ["source"] = RunTime });   // (the simulation forgets the source of a moved block)

            var added = Call("tia_add_call", new JsonObject
            {
                ["block"] = "MotorSoftstart",
                ["call"] = "ZZ_RunTime",
                ["parameters"] = new JsonObject { ["Running"] = "#motorConfirmed" },
                ["title"] = "ZZ Run-time counter",
                ["instance_folder"] = "ZZ_Claude_Test",
            })!;
            Assert.Equal(before + 1, added["new_network"]!.GetValue<int>());
            Assert.Equal("ZZ_Claude_Test", PlcOps.FindBlockOrType(plc, "ZZ_RunTime_DB").Folder);   // instance DB created where asked
            Assert.Equal(new[] { "Hours", "Minutes" }, added["left_open"]!.AsArray().Select(x => x!.GetValue<string>()));

            var last = Call("tia_read_networks", new JsonObject { ["name"] = "MotorSoftstart", ["from"] = before + 1 })!;
            var xml = last["networks"]![0]!["xml"]!.GetValue<string>();
            Assert.Contains("CallInfo Name=\"ZZ_RunTime\"", xml);
            Assert.Contains("ZZ Run-time counter", xml);
            Assert.Contains("Powerrail", xml);                                                      // MotorSoftstart is LAD
        }

        [Fact]
        public void In_review_mode_the_call_waits_for_its_fb_and_instance_db()
        {
            ProjectWithLadBlock();
            Staging.Forced = true;
            Call("tia_write_source", new JsonObject { ["source"] = RunTime });                     // FB only pending
            var added = Call("tia_add_call", new JsonObject
            {
                ["block"] = "MotorSoftstart", ["call"] = "ZZ_RunTime", ["parameters"] = new JsonObject { ["Running"] = "#motorConfirmed" },
            })!;
            Assert.True(added["staged"]!.GetValue<bool>());
            var pending = Staging.List(pendingOnly: true);
            Assert.Equal(3, pending.Count);                                                          // FB, instance DB, network
            var network = pending.Single(i => i.Targets.Contains("MotorSoftstart"));
            Assert.Contains("+1 network", network.Summary);
            Assert.Throws<UserError>(() => Staging.Apply(session, network));                         // FB and DB first

            foreach (var item in Staging.List(pendingOnly: true).OrderBy(i => i.Time)) Staging.Apply(session, Staging.Find(item.Id));
            Assert.NotNull(PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_RunTime_DB"));
            Assert.Contains("CallInfo Name=\"ZZ_RunTime\"", PlcOps.ExportXml(PlcOps.FindBlockOrType(session.ResolvePlc(null), "MotorSoftstart").Item, false));
        }

        [Fact]
        public void The_backup_names_the_tool_that_replaced_the_block()
        {
            ProjectWithLadBlock();
            Call("tia_write_source", new JsonObject { ["source"] = RunTime });
            var added = Call("tia_add_call", new JsonObject
            {
                ["block"] = "MotorSoftstart", ["call"] = "ZZ_RunTime", ["parameters"] = new JsonObject { ["Running"] = "#motorConfirmed" },
            })!;
            Assert.Equal("before replacement by tia_add_call", added["backup"]!["reason"]!.GetValue<string>());     // was: tia_import_xml

            // applied from review mode too
            Staging.Forced = true;
            var last = Call("tia_read_networks", new JsonObject { ["name"] = "MotorSoftstart", ["overview"] = true })!["network_count"]!.GetValue<int>();
            var network = Call("tia_read_networks", new JsonObject { ["name"] = "MotorSoftstart", ["from"] = last })!["networks"]![0]!["xml"]!.GetValue<string>();
            Call("tia_edit_networks", new JsonObject { ["name"] = "MotorSoftstart",
                ["edits"] = new JsonArray(new JsonObject { ["action"] = "insert_after", ["network"] = last, ["xml"] = network }) });
            var applied = Staging.Apply(session, Staging.List(pendingOnly: true).Single()) as Dictionary<string, object>;
            Assert.Equal("before replacement by tia_edit_networks", ((Backups.Entry)Backups.Find(((Dictionary<string, object>)applied!["backup"])["id"]!.ToString())).Reason);
        }

        [Fact]
        public void Title_and_comment_go_into_the_editing_language_only()
        {
            // as TIA Portal: seen on V20 (2026-12-06), its SCL import and tag comments filled only the editing language (de-DE)
            // and left en-US empty; the bridge's own networks filled both, which looked translated when they were not
            var built = XElement.Parse(CallNetwork.Build(V5, "FBD", "ZZ_RunTime", "FB", "X_DB", false, RunTimePins(), new Dictionary<string, string>(),
                new[] { "de-DE", "en-US" }, "ZZ Test", "Kommentar", out _));
            var title = built.Descendants("MultilingualText").Single(t => (string)t.Attribute("CompositionName") == "Title");
            Assert.Equal(new[] { "de-DE:ZZ Test", "en-US:" }, title.Descendants("AttributeList").Select(a => a.Element("Culture")!.Value + ":" + a.Element("Text")!.Value));
            var ids = built.DescendantsAndSelf().Select(e => (string)e.Attribute("ID")).Where(i => i != null).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
        }

        [Fact]
        public void A_call_can_go_into_a_block_that_is_still_pending()
        {
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Staging.Forced = true;
            var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "MotorSoftstart.xml"));
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml });             // the LAD block itself is new and pending
            Call("tia_write_source", new JsonObject { ["source"] = RunTime });
            var added = Call("tia_add_call", new JsonObject
            {
                ["block"] = "MotorSoftstart", ["call"] = "ZZ_RunTime", ["parameters"] = new JsonObject { ["Running"] = "#motorConfirmed" },
            })!;
            Assert.True(added["updated_pending_change"]!.GetValue<bool>());
            var pending = Staging.List(pendingOnly: true);
            Assert.Equal(3, pending.Count);                                                          // block (with the call), FB, instance DB
            var block = pending.Single(i => i.Targets.Contains("MotorSoftstart"));
            Assert.Contains("then +1 network", block.Summary);
            Assert.Contains("needs", block.Summary);
            Assert.Contains("CallInfo Name=\"ZZ_RunTime\"", Staging.Payload(block));

            var order = Staging.InApplyOrder(Staging.List(pendingOnly: true));                        // like "Apply all" in the app
            Assert.Equal("MotorSoftstart", order.Last().Targets.Single());                            // oldest, but needs the FB and the DB
            foreach (var item in order) Staging.Apply(session, Staging.Find(item.Id));
            Assert.Contains("CallInfo Name=\"ZZ_RunTime\"", PlcOps.ExportXml(PlcOps.FindBlockOrType(session.ResolvePlc(null), "MotorSoftstart").Item, false));
        }

        [Fact]
        public void Imported_xml_is_checked_and_gets_the_namespace_this_version_needs()
        {
            ProjectWithLadBlock();                                                                     // a real V20 export: has <Namespace /> after <Name>
            var plc = session.ResolvePlc(null);
            var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "MotorSoftstart.xml"));
            var withoutNamespace = System.Text.RegularExpressions.Regex.Replace(xml, @"\s*<Namespace\s*/>|\s*<Namespace>[^<]*</Namespace>", "")
                                        .Replace("<Name>MotorSoftstart</Name>", "<Name>ZZ_NoNamespace</Name>")
                                        .Replace("<Number>8889</Number>", "<Number>8890</Number>");          // its own number
            Assert.DoesNotContain("<Namespace", withoutNamespace);

            Staging.Forced = true;
            var staged = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = withoutNamespace })!;
            Assert.Contains("Namespace", staged["fitted"]!.GetValue<string>());
            var payload = Staging.Payload(Staging.List(pendingOnly: true).Single());
            Assert.Matches(@"<Name>ZZ_NoNamespace</Name>\s*<Namespace />", payload);                  // placed like in the project's own export

            var (error, text) = CallRaw("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = "<Document><SW.Blocks.FC>" });
            Assert.True(error);                                                                        // broken XML is refused before it is staged
            Assert.Contains("not valid", text);
            Assert.Single(Staging.List(pendingOnly: true));
        }

        [Fact]
        public void Array_elements_are_written_like_tia_portal_exports_them()
        {
            XNamespace ns = V5;
            // the same as in the real export Inputs_FB.xml: "Simulation_DB".DigitalInputs.ContactorON[1]
            var access = CallNetwork.Access(ns, "\"Simulation_DB\".DigitalInputs.ContactorON[1]", "Bool", 24);
            var exported = XDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "Inputs_FB.xml")))
                .Descendants(ns + "Access").First(a => a.Descendants(ns + "Component").Any(c => (string)c.Attribute("Name") == "ContactorON"));
            Assert.Equal(Canonical(exported.ToString()), Canonical(access.ToString()));

            var variable = CallNetwork.Access(ns, "#list[#i, 2].x", "Int", 5);
            var list = variable.Descendants(ns + "Component").First();
            Assert.Equal("Array", (string)list.Attribute("AccessModifier"));
            Assert.Equal(new[] { "LocalVariable", "LiteralConstant" }, list.Elements(ns + "Access").Select(a => (string)a.Attribute("Scope")));
            Assert.Equal("x", (string)variable.Element(ns + "Symbol")!.Elements(ns + "Component").Last().Attribute("Name"));
            Assert.Throws<UserError>(() => CallNetwork.Access(ns, "#list[#i", "Int", 6));
            Assert.Throws<UserError>(() => CallNetwork.Access(ns, "#list[#a[1]]", "Int", 7));
        }
    }
}
