using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Offline;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// Offline mode (*Offline 1*, the owner, 2026-12-17): an export folder is read with no TIA Portal and no project, and
    /// nothing is written into it. The export is the made-up one in Fixtures/Offline/Line_Export.
    /// </summary>
    public class OfflineTests : IDisposable
    {
        static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Offline", "Line_Export");

        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", "offline-" + Guid.NewGuid().ToString("N"));
        int nextId = 1;

        public OfflineTests()
        {
            OfflineExports.CloseAll();
            // read-only: the offline tools are offered there too
            server = new McpServer(ToolCatalog.Build(session, readOnly: true), ToolCatalog.InstructionsFor(true));
        }

        public void Dispose()
        {
            OfflineExports.CloseAll();
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        (bool isError, string text) CallRaw(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = nextId++, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var response = Assert.IsType<JsonObject>(server.HandleLine(request.ToJsonString()));
            Assert.Null(response["error"]);
            return (response["result"]!["isError"]!.GetValue<bool>(), response["result"]!["content"]![0]!["text"]!.GetValue<string>());
        }

        JsonNode Call(string tool, JsonObject args)
        {
            var (isError, text) = CallRaw(tool, args);
            Assert.False(isError, tool + " failed: " + text);
            return JsonNode.Parse(text);
        }

        static JsonNode Item(JsonNode list, string name) =>
            list["items"]!.AsArray().Single(i => i!["name"]!.GetValue<string>() == name);

        string CopyFixture()
        {
            foreach (var file in Directory.GetFiles(Fixture, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(workDir, "Line_Export", file.Substring(Fixture.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
            return Path.Combine(workDir, "Line_Export");
        }

        [Fact]
        public void An_export_folder_is_read_without_TIA_Portal_or_a_project()
        {
            var open = Call("offline_open", new JsonObject { ["folder"] = Fixture });
            // backlog item 52: the same tool finds places by words
            var byWords = Call("offline_find_references", new JsonObject { ["operand"] = "zzz nowhere", ["words"] = true });
            Assert.Equal(2, byWords["words_nowhere"].AsArray().Count);
            Assert.False(session.IsConnected);
            Assert.Equal("Line_Export", open["export"]!.GetValue<string>());
            Assert.Equal("en-US", open["language"]!.GetValue<string>());
            Assert.Equal("V20", open["tia_portal"]!.GetValue<string>());
            Assert.Null(open["unreadable"]);
            var plc = open["plcs"]!.AsArray().Single()!;
            Assert.Equal("PLC_Line_A", plc["name"]!.GetValue<string>());
            Assert.Equal(10, plc["blocks"]!.GetValue<int>());
            Assert.Equal(3, plc["counts_by_type"]!["FB"]!.GetValue<int>());
            Assert.Equal(2, plc["counts_by_type"]!["FC"]!.GetValue<int>());
            Assert.Equal(2, plc["counts_by_type"]!["InstanceDB"]!.GetValue<int>());
            Assert.Equal(2, plc["counts_by_type"]!["GlobalDB"]!.GetValue<int>());
            Assert.Equal(1, plc["data_types"]!.GetValue<int>());
            Assert.Equal(1, plc["tag_tables"]!.GetValue<int>());
            Assert.Equal(2, plc["tags"]!.GetValue<int>());
            Assert.Equal(2, plc["library_links"]!.GetValue<int>());
            Assert.Equal(1, plc["scl_files"]!.GetValue<int>());
            Assert.Equal(3, plc["networks_by_language"]!["F_FBD"]!.GetValue<int>());
            Assert.Contains("signatures", open["safety_note"]!.GetValue<string>());
            Assert.Contains("only links", open["library_note"]!.GetValue<string>());
        }

        [Fact]
        public void The_list_gives_folder_type_number_language_and_networks()
        {
            Call("offline_open", new JsonObject { ["folder"] = Fixture });
            var list = Call("offline_list_blocks", new JsonObject());
            Assert.Equal("PLC_Line_A", list["plc"]!.GetValue<string>());
            Assert.Equal(14, list["count"]!.GetValue<int>());

            var fb = Item(list, "Conveyor_Ctrl");
            Assert.Equal("FB", fb["type"]!.GetValue<string>());
            Assert.Equal(120, fb["number"]!.GetValue<int>());
            Assert.Equal("FBD", fb["language"]!.GetValue<string>());
            Assert.Equal("Line A/Conveyors", fb["folder"]!.GetValue<string>());
            Assert.Equal(1, fb["networks"]!.GetValue<int>());
            Assert.Equal("PLC_Line_A/Program blocks/Line A/Conveyors/Conveyor_Ctrl.xml", fb["source"]!.GetValue<string>());

            var graph = Item(list, "Lift_Sequence");
            Assert.Equal("GRAPH", graph["language"]!.GetValue<string>());
            Assert.True(graph["steps"]!.GetValue<int>() > 3);
            Assert.True(graph["transitions"]!.GetValue<int>() > 3);
            Assert.Null(graph["networks"]);

            var safety = Item(list, "F_Guard");
            Assert.Equal("F_FBD", safety["language"]!.GetValue<string>());
            Assert.True(safety["safety"]!.GetValue<bool>());
            Assert.Equal("Safety", safety["folder"]!.GetValue<string>());

            var scl = Item(list, "Line_Diag");
            Assert.Equal("FC", scl["type"]!.GetValue<string>());
            Assert.Equal("SCL", scl["language"]!.GetValue<string>());
            Assert.True(scl["lines"]!.GetValue<int>() > 10);

            Assert.Equal("Conveyor_Ctrl", Item(list, "Conveyor_Ctrl_DB")["instance_of"]!.GetValue<string>());
            Assert.Equal("libValve_Ctrl", Item(list, "libValve_Ctrl_DB1")["instance_of"]!.GetValue<string>());
            var link = Item(list, "libValve_Ctrl");
            Assert.Equal("library block", link["type"]!.GetValue<string>());
            Assert.Equal("Line A/Valves", link["folder"]!.GetValue<string>());
            Assert.Contains("not available", link["inside"]!.GetValue<string>());
            Assert.Equal("library type", Item(list, "libDrive_Type")["type"]!.GetValue<string>());
            Assert.Equal("PlcStruct", Item(list, "Motor_Data")["type"]!.GetValue<string>());
            Assert.Equal(2, Item(list, "Outputs Line A")["tags"]!.GetValue<int>());

            // the filters of tia_list_blocks
            var inLineA = Call("offline_list_blocks", new JsonObject { ["folder"] = "Line A" });
            Assert.Equal(new[] { "Belt_Calc", "Conveyor_Ctrl", "Conveyor_Ctrl_DB", "Lift_Sequence", "libValve_Ctrl", "libValve_Ctrl_DB1" },
                inLineA["items"]!.AsArray().Select(i => i!["name"]!.GetValue<string>()).OrderBy(n => n, StringComparer.Ordinal).ToArray());
            Assert.Equal("Belt_Calc", Call("offline_list_blocks", new JsonObject { ["name_contains"] = "calc" })["items"]![0]!["name"]!.GetValue<string>());
            Assert.Equal(12, Call("offline_list_blocks", new JsonObject { ["include_types"] = false })["count"]!.GetValue<int>());
            Assert.Equal(13, Call("offline_list_blocks", new JsonObject { ["include_tag_tables"] = false })["count"]!.GetValue<int>());
            var (isError, text) = CallRaw("offline_list_blocks", new JsonObject { ["folder"] = "Line B" });
            Assert.True(isError);
            Assert.Contains("No folder 'Line B'", text);
            Assert.Contains("Line A/Conveyors", text);
        }

        [Fact]
        public void A_block_is_read_from_the_export_as_tia_read_networks_reads_it()
        {
            Call("offline_open", new JsonObject { ["folder"] = Fixture });
            JsonNode Read(string name, JsonObject more = null)
            {
                var args = more ?? new JsonObject();
                args["name"] = name;
                return Call("offline_read_networks", args);
            }

            // FBD: the interface, then an overview row per network with its calls and operands
            var fbd = Read("Conveyor_Ctrl");
            Assert.Equal("FBD", fbd["language"]!.GetValue<string>());
            Assert.Equal(1, fbd["network_count"]!.GetValue<int>());
            var members = fbd["interface"]!.AsArray().Select(m => m!.GetValue<string>()).ToList();
            Assert.Contains("Input Start: Bool := TRUE // start", members);
            Assert.Contains("Static callee1: \"Belt_Calc\"", members);
            var row = fbd["networks"]![0]!;
            Assert.Contains(row["calls"]!.AsArray(), c => c!.GetValue<string>().Contains("\"Belt_Calc\""));
            Assert.NotEmpty(row["operands"]!.AsArray());
            Assert.DoesNotContain("tia_edit_networks", fbd.ToJsonString());
            var one = Read("Conveyor_Ctrl", new JsonObject { ["from"] = 1 });
            Assert.StartsWith("<SW.Blocks.CompileUnit", one["networks"]![0]!["xml"]!.GetValue<string>());
            Assert.Contains("only reads", one["hint"]!.GetValue<string>());
            Assert.Null(one["interface"]);

            // F_FBD: its code, and what an export does not hold
            var safety = Read("F_Guard");
            Assert.Equal(2, safety["networks"]!.AsArray().Count);
            Assert.Contains("signatures", safety["safety_note"]!.GetValue<string>());

            // GRAPH: the same step and transition rows as tia_read_block gives
            var graph = Read("Lift_Sequence");
            var expected = new System.Collections.Generic.Dictionary<string, object> { ["name"] = "Lift_Sequence" };
            PlcOps.GraphOutline(File.ReadAllText(Path.Combine(Fixture, "PLC_Line_A", "Program blocks", "Line A", "Lift_Sequence.xml")), expected);
            var outline = JsonNode.Parse(McpServerJson(expected))!;
            Assert.True(graph["steps"]!.AsArray().Count > 3);
            Assert.Equal(outline["steps"]!.ToJsonString(), graph["steps"]!.ToJsonString());
            Assert.Equal(outline["transitions"]!.ToJsonString(), graph["transitions"]!.ToJsonString());
            Assert.Null(graph["network_count"]);

            // SCL in an .xml file: networks of code lines; an .scl file: numbered lines
            Assert.True(Read("Belt_Calc")["networks"]![0]!["code_lines"]!.GetValue<int>() > 1);
            var scl = Read("Line_Diag");
            Assert.Equal("1: FUNCTION \"Line_Diag\" : Void", scl["lines"]![0]!.GetValue<string>());
            var part = Read("Line_Diag", new JsonObject { ["from"] = 15, ["to"] = 16 });
            Assert.Equal(2, part["lines"]!.AsArray().Count);
            Assert.StartsWith("15: ", part["lines"]![0]!.GetValue<string>());
            Assert.Contains("from=17", part["hint"]!.GetValue<string>());

            // DBs and data types: their members
            Assert.Contains(Read("Line_Data")["members"]!.AsArray(), m => m!.GetValue<string>() == "Static cycleCount: DInt");
            var instance = Read("Conveyor_Ctrl_DB");
            Assert.Equal("Conveyor_Ctrl", instance["instance_of"]!.GetValue<string>());
            Assert.Contains(instance["members"]!.AsArray(), m => m!.GetValue<string>().StartsWith("Input Start: Bool"));
            Assert.NotEmpty(Read("Motor_Data")["members"]!.AsArray());

            // a tag table: its tags
            var tags = Read("Outputs Line A");
            Assert.Equal(2, tags["tag_count"]!.GetValue<int>());
            Assert.Equal("%Q10.0", tags["tags"]![0]!["address"]!.GetValue<string>());
            Assert.Equal("Belt 1 on", tags["tags"]![0]!["comment"]!.GetValue<string>());

            // a library link: no code, but its instance DBs
            var link = Read("libValve_Ctrl");
            Assert.Contains("not available", link["inside"]!.GetValue<string>());
            Assert.Equal("b81e4d02-77a3-4f5e-8c21-90d4e6a1f3b2", link["version_guid"]!.GetValue<string>());
            Assert.Equal("libValve_Ctrl_DB1", link["instance_dbs"]![0]!.GetValue<string>());

            var (isError, text) = CallRaw("offline_read_networks", new JsonObject { ["name"] = "Conveyor" });
            Assert.True(isError);
            Assert.Contains("Conveyor_Ctrl, Conveyor_Ctrl_DB", text);
        }

        static string McpServerJson(object value) =>
            System.Text.Json.JsonSerializer.Serialize(value, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        [Fact]
        public void Where_is_it_used_is_answered_from_the_export_as_tia_find_references_answers()
        {
            Call("offline_open", new JsonObject { ["folder"] = Fixture });
            JsonNode Find(string operand, bool contains = false) =>
                Call("offline_find_references", new JsonObject { ["operand"] = operand, ["contains"] = contains });

            // a tag in an SCL file: the line, read
            var tag = Find("Conveyor_Run");
            Assert.Equal(1, tag["count"]!.GetValue<int>());
            var use = tag["usages"]![0]!;
            Assert.Equal("Line_Diag", use["block"]!.GetValue<string>());
            Assert.Equal("R", use["access"]!.GetValue<string>());
            Assert.StartsWith("line ", use["where"]!.GetValue<string>());
            Assert.Equal("1x read", tag["summary"]!.GetValue<string>());

            // a DB member: read and written
            var member = Find("\"Line_Data\".cycleCount");
            Assert.Contains(member["usages"]!.AsArray(), u => u!["access"]!.GetValue<string>() == "W" && u["block"]!.GetValue<string>() == "Line_Diag");

            // an FB: called in an FBD network and declared as a multi-instance
            var fb = Find("Belt_Calc");
            Assert.Contains(fb["usages"]!.AsArray(), u => u!["block"]!.GetValue<string>() == "Conveyor_Ctrl" && u["access"]!.GetValue<string>() == "Multiinstance");
            Assert.Contains(fb["usages"]!.AsArray(), u => u!["block"]!.GetValue<string>() == "Conveyor_Ctrl" && u["where"]!.GetValue<string>().StartsWith("network 1"));

            // a GRAPH sequence's tag: the step or transition
            var graph = Find("Level_High");
            Assert.Contains(graph["usages"]!.AsArray(), u => u!["block"]!.GetValue<string>() == "Lift_Sequence" &&
                                                            (u["where"]!.GetValue<string>().StartsWith("transition") || u["where"]!.GetValue<string>().StartsWith("step")));

            // a library block: through its instance DB; what is inside it cannot be seen
            var library = Find("libValve_Ctrl");
            Assert.Contains(library["usages"]!.AsArray(), u => u!["block"]!.GetValue<string>() == "libValve_Ctrl_DB1" && u["access"]!.GetValue<string>() == "InstanceDB");
            Assert.Contains("only a link", library["searched_block"]![0]!["library_link"]!.GetValue<string>());
            Assert.Contains("libValve_Ctrl", library["not_visible"]!.GetValue<string>());
            Assert.Equal("PLC_Line_A", library["index"]![0]!["plc"]!.GetValue<string>());
            Assert.Equal(13, library["index"]![0]!["blocks_indexed"]!.GetValue<int>());   // 10 blocks, the data type, the tag table and the library FB (the library type has nothing to index)

            Assert.Equal(0, Find("Nothing_Like_This")["count"]!.GetValue<int>());
        }

        static void Replace(string file, string from, string to, bool all = false)
        {
            var text = File.ReadAllText(file);
            if (!text.Contains("\r\n")) { from = from.Replace("\r\n", "\n"); to = to.Replace("\r\n", "\n"); }   // a checkout with LF line ends (Linux, or core.autocrlf off)
            var at = text.IndexOf(from, StringComparison.Ordinal);
            Assert.True(at >= 0, from + " not in " + file);
            File.WriteAllText(file, all ? text.Replace(from, to) : text.Substring(0, at) + to + text.Substring(at + from.Length));
        }

        [Fact]
        public void Safety_blocks_F_DBs_and_the_safety_OB_are_read_searched_and_compared_and_each_answer_says_the_bridge_never_changes_them()
        {
            // reviewer, 2026-12-17: the owner's exports are mostly FBD with an F_FBD safety program
            var left = CopyFixture();
            const string never = "never changes it";
            Call("offline_open", new JsonObject { ["folder"] = left });
            var list = Call("offline_list_blocks", new JsonObject());
            foreach (var name in new[] { "F_Guard", "F_Guard_Data", "FOB_RTG1" })
                Assert.True(Item(list, name)["safety"]!.GetValue<bool>(), name);
            Assert.Contains(never, list["safety"]!.GetValue<string>());

            // read: the code, and the words
            var ob = Call("offline_read_networks", new JsonObject { ["name"] = "FOB_RTG1" });
            Assert.Equal("OB", ob["type"]!.GetValue<string>());
            Assert.Contains("F_Guard", ob["networks"]!.ToJsonString());
            var db = Call("offline_read_networks", new JsonObject { ["name"] = "F_Guard_Data" });
            Assert.Contains("limit", db.ToJsonString());
            foreach (var answer in new[] { ob, db, Call("offline_read_networks", new JsonObject { ["name"] = "F_Guard" }) })
            {
                Assert.Contains(never, answer["safety"]!.GetValue<string>());
                Assert.Contains("signatures", answer["safety_note"]!.GetValue<string>());
            }

            // where-used: the F-DB is used in the safety OB, which calls the safety block; both answers say so
            var uses = Call("offline_find_references", new JsonObject { ["operand"] = "\"F_Guard_Data\".limit" });
            var use = Assert.Single(uses["usages"]!.AsArray());
            Assert.Equal("FOB_RTG1", use!["block"]!.GetValue<string>());
            Assert.True(use["safety"]!.GetValue<bool>());
            Assert.Contains(never, uses["safety"]!.GetValue<string>());
            var calls = Call("offline_find_references", new JsonObject { ["operand"] = "F_Guard", ["contains"] = false });
            Assert.Contains(calls["usages"]!.AsArray(), u => u!["block"]!.GetValue<string>() == "FOB_RTG1" && u["access"]!.GetValue<string>() == "Call");
            Assert.Contains(never, calls["searched_block"]![0]!["safety"]!.GetValue<string>());
            // a use outside the safety program is not marked
            var plain = Call("offline_find_references", new JsonObject { ["operand"] = "\"Line_Data\".cycleCount" });
            Assert.DoesNotContain(plain["usages"]!.AsArray(), u => u!["safety"] != null);
            Assert.Null(plain["safety"]);

            // compare: a changed F-DB start value and a changed safety OB are named as safety blocks
            var right = Path.Combine(workDir, "Line_Export_Safety");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                var target = right + file.Substring(left.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
            var safety = Path.Combine(right, "PLC_Line_A", "Program blocks", "Safety");
            Replace(Path.Combine(safety, "F_Guard_Data.xml"), "<StartValue>10</StartValue>", "<StartValue>12</StartValue>");
            Replace(Path.Combine(safety, "FOB_RTG1.xml"), "<Component Name=\"limit\" />", "<Component Name=\"release\" />");
            var all = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            Assert.Equal(2, all["changed"]!.GetValue<int>());
            Assert.All(all["changed_objects"]!.AsArray(), c => Assert.True(c!["safety"]!.GetValue<bool>()));
            Assert.StartsWith("2 safety blocks differ (FOB_RTG1, F_Guard_Data)", all["safety"]!.GetValue<string>());
            Assert.StartsWith("CHANGED. 2 changed: FOB_RTG1, F_Guard_Data. Not seen by this compare: 1 DB the safety blocks use that the exports do not hold (Belt_Calc_DB).", all["safety_program"]!.GetValue<string>());
            Assert.Contains(". Compared by content: an export holds no safety signature", all["safety_program"]!.GetValue<string>());
            Assert.Contains(never, all["safety"]!.GetValue<string>());
            var one = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["name"] = "F_Guard_Data" });
            Assert.Equal("changed", one["result"]!.GetValue<string>());
            Assert.Contains("12", one["differences"]!.ToJsonString());
            Assert.Contains(never, one["safety"]!.GetValue<string>());
        }

        [Fact]
        public void Tags_and_data_type_members_are_compared_one_by_one_grouped_by_table()
        {
            // reviewer, 2026-12-17: for two mirror PLCs the tags matter as much as the blocks
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Line_Export_Tags");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                var target = right + file.Substring(left.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
            var tags = Path.Combine(right, "PLC_Line_A", "PLC tags");
            var outputs = Path.Combine(tags, "Outputs Line A.xml");
            var text = File.ReadAllText(outputs);
            var conveyorRun = System.Text.RegularExpressions.Regex.Match(text, "\\s*<SW.Tags.PlcTag ID=\"1\".*?</SW.Tags.PlcTag>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
            File.WriteAllText(outputs, text.Replace(conveyorRun, "").Replace("%Q10.1", "%Q10.2"));                                  // removed here, an address changed
            File.WriteAllText(Path.Combine(tags, "Inputs Line A.xml"), text.Replace("Outputs Line A", "Inputs Line A")              // moved here, with a new address,
                .Replace(System.Text.RegularExpressions.Regex.Match(text, "\\s*<SW.Tags.PlcTag ID=\"4\".*?</SW.Tags.PlcTag>", System.Text.RegularExpressions.RegexOptions.Singleline).Value,
                         "<SW.Tags.PlcTag ID=\"4\" CompositionName=\"Tags\"><AttributeList><DataTypeName>Bool</DataTypeName><LogicalAddress>%I4.1</LogicalAddress><Name>Start_Button</Name></AttributeList></SW.Tags.PlcTag>")
                .Replace("%Q10.0", "%I4.0"));                                                                                       // and a new tag
            var type = Path.Combine(right, "PLC_Line_A", "PLC data types", "Motor_Data.xml");
            Replace(type, "<Member Name=\"speed\" Datatype=\"Int\">", "<Member Name=\"speed\" Datatype=\"DInt\">");
            Replace(type, "<StartValue>100</StartValue>", "<StartValue>120</StartValue>");
            Replace(type, "<Member Name=\"label\" Datatype=\"String[20]\" />", "");

            var all = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            Assert.Equal(3, all["tag_changes_count"]!.GetValue<int>());
            string[] Lines(JsonNode node) => node.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Equal(new[] { "Conveyor_Run: moved from table 'Outputs Line A'; %Q10.0 → %I4.0", "Start_Button only on the right: Bool %I4.1" },
                Lines(all["tag_changes"]!["Inputs Line A"]!));
            Assert.Equal(new[] { "Lamp_Fault: %Q10.1 → %Q10.2" }, Lines(all["tag_changes"]!["Outputs Line A"]!));
            Assert.Equal(new[] { "member cfg.label only on the left: String[20]", "member speed: Int := 100 → DInt := 120" },
                Lines(all["data_type_changes"]!["Motor_Data"]!));
            Assert.Contains("Inputs Line A", Lines(all["only_right_names"]!));

            // nothing to say when the tags are the same
            var copy = Path.Combine(workDir, "Line_Export_Same");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy + file.Substring(left.Length)));
                File.Copy(file, copy + file.Substring(left.Length));
            }
            var same = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = copy });
            Assert.Null(same["tag_changes"]);
            Assert.Null(same["data_type_changes"]);
        }

        [Fact]
        public void A_tag_change_on_fail_safe_IO_comes_first_with_the_safety_changes_in_the_compare_the_shift_report_and_the_app()
        {
            // reviewer, 2026-12-21: a changed tag table shows each tag on one line, and an address moved onto fail-safe I/O first. An export
            // does not say which I/O is fail-safe; the safety program uses only fail-safe I/O, so its tags and their addresses are.
            var left = CopyFixture();
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "F_Stop.xml"), Path.Combine(left, "PLC_Line_A", "Program blocks", "Safety", "F_Stop.xml"));   // uses "EStop_Channel"
            string Tag(int id, string name, string address, string comment = null) => "<SW.Tags.PlcTag ID=\"" + id + "\" CompositionName=\"Tags\"><AttributeList><DataTypeName>Bool" +
                "</DataTypeName><LogicalAddress>" + address + "</LogicalAddress><Name>" + name + "</Name></AttributeList>" + (comment == null ? "" : "<ObjectList><MultilingualText ID=\"" + (id + 10) +
                "\" CompositionName=\"Comment\"><ObjectList><MultilingualTextItem ID=\"" + (id + 20) + "\" CompositionName=\"Items\"><AttributeList><Culture>en-US</Culture><Text>" + comment +
                "</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList>") + "</SW.Tags.PlcTag>";
            void Table(string folder, string name, string tags) => File.WriteAllText(Path.Combine(folder, "PLC_Line_A", "PLC tags", name + ".xml"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>" + name +
                "</Name></AttributeList><ObjectList>" + tags + "</ObjectList></SW.Tags.PlcTagTable></Document>");
            Table(left, "Station inputs", Tag(1, "EStop_Channel", "%I8.0", "E-stop, channel 1") + Tag(2, "Spare_In", "%I9.0") + Tag(3, "Door_Closed", "%I9.1"));
            var right = Path.Combine(workDir, "Line_Export_Moved");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length))!);
                File.Copy(file, right + file.Substring(left.Length));
            }
            // the safety tag moved, a standard tag moved onto its old address, another standard tag moved elsewhere; and an output elsewhere
            Table(right, "Station inputs", Tag(1, "EStop_Channel", "%I8.1", "E-stop, channel 2") + Tag(2, "Spare_In", "%I8.0") + Tag(3, "Door_Closed", "%I9.2"));
            Replace(Path.Combine(right, "PLC_Line_A", "PLC tags", "Outputs Line A.xml"), "%Q10.1", "%Q10.2");

            var all = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            string[] Lines(JsonNode node) => node.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Equal(new[]
            {
                "EStop_Channel: %I8.0 → %I8.1; comment \"E-stop, channel 1\" → \"E-stop, channel 2\" (fail-safe I/O: the safety program uses this tag, in F_Stop)",
                "Spare_In: %I9.0 → %I8.0 (fail-safe I/O: %I8.0 is the address of \"EStop_Channel\", which the safety program uses in F_Stop)",
                "Door_Closed: %I9.1 → %I9.2",
            }, Lines(all["tag_changes"]!["Station inputs"]!));
            Assert.Equal(new[] { "Lamp_Fault: %Q10.1 → %Q10.2" }, Lines(all["tag_changes"]!["Outputs Line A"]!));
            Assert.Equal("Station inputs", all["tag_changes"]!.AsObject().First().Key);                     // the table with fail-safe I/O first
            Assert.StartsWith("2 tag changes touch fail-safe I/O (EStop_Channel, Spare_In)", all["tag_changes_fail_safe"]!.GetValue<string>());
            // and the headline does not say "not changed" alone (Project A's export, a copy, 2026-12-21)
            Assert.Contains("hold the same code and values on both sides. But 2 tag changes touch the fail-safe I/O the safety program uses (EStop_Channel, Spare_In), listed first. ",
                all["safety_program"]!.GetValue<string>());

            // the brief and the shift report: with the safety changes, before the logic
            var brief = Lines(Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["brief"] = true })["most_important_first"]!);
            Assert.StartsWith("safety: tag Station inputs: EStop_Channel: %I8.0 → %I8.1", brief[0]);
            Assert.StartsWith("safety: tag Station inputs: Spare_In: %I9.0 → %I8.0", brief[1]);
            Assert.Contains("logic: tag Station inputs: Door_Closed: %I9.1 → %I9.2", brief);
            var report = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["brief"] = true, ["format"] = "markdown" })["markdown"]!.GetValue<string>();
            Assert.True(report.IndexOf("Spare_In", StringComparison.Ordinal) < report.IndexOf("Door_Closed", StringComparison.Ordinal), report);
            Assert.Contains("fail-safe I/O", report);
            Assert.Contains("But 2 tag changes touch the fail-safe I/O", report);
            Assert.DoesNotContain("..", report);

            // the app's list: the table counts with the safety changes and names the tags
            var rows = new List<Offline.OfflineCompare.Row>();
            Offline.OfflineCompare.Compare(left, right, null, null, null, null, objects: rows);
            var first = Offline.OfflineCompare.InOrder(rows).First();
            Assert.Equal("Station inputs", first.Name);
            Assert.True(first.Safety);
            Assert.Equal("3 tags differ; 2 on fail-safe I/O: EStop_Channel, Spare_In", first.Summary);
            Assert.False(rows.Single(r => r.Name == "Outputs Line A").Safety);

            // no safety block uses a tag: no mark
            var (left2, right2) = (Path.Combine(workDir, "Plain_Left"), Path.Combine(workDir, "Plain_Right"));
            foreach (var (from, to) in new[] { (left, left2), (right, right2) })
                foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories).Where(f => !f.EndsWith("F_Stop.xml", StringComparison.Ordinal)))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to + file.Substring(from.Length))!);
                    File.Copy(file, to + file.Substring(from.Length));
                }
            var plain = Call("offline_compare", new JsonObject { ["left"] = left2, ["right"] = right2 });
            Assert.DoesNotContain("fail-safe I/O", plain["tag_changes"]!.ToJsonString());
            Assert.Null(plain["tag_changes_fail_safe"]);
        }

        [Fact]
        public void One_long_STL_network_and_a_big_DB_are_read_in_parts_that_join_to_the_whole()
        {
            // 2026-12-22: one STL network of a block two real plants share came as 80 KB, and no from/to made it shorter; the
            // members of a big DB that did not fit could not be asked for at all
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            const string one = "    <StlStatement><StlToken Text=\"O\" /><Access Scope=\"GlobalVariable\"><Symbol><Component Name=\"Lamp_Test\" /></Symbol></Access></StlStatement>";
            var stl = File.ReadAllText(Path.Combine(Fixture, "..", "Stl", "Lamp_Logic.xml")).Replace("\r\n", "\n");
            Assert.Contains(one, stl);
            File.WriteAllText(Path.Combine(blocks, "Lamp_Logic.xml"), stl.Replace(one,
                string.Join("\n", Enumerable.Range(1, 3000).Select(i => one.Replace("Lamp_Test", "Lamp_Test_" + i)))));
            Call("offline_open", new JsonObject { ["folder"] = export });

            var lines = new List<string>();
            for (int next = 1, parts = 0; next > 0; parts++)
            {
                Assert.True(parts < 10, "it never ends");
                var text = CallRaw("offline_read_networks", new JsonObject { ["name"] = "Lamp_Logic", ["from"] = 2, ["from_line"] = next }).text;
                Assert.True(text.Length < PlcOps.MaxListChars + 1000, "part of " + text.Length);
                var part = JsonNode.Parse(text)!;
                var network = part["networks"]!.AsArray().Single()!;
                lines.AddRange(network["lines"]!.AsArray().Select(l => l!.GetValue<string>()));
                Assert.Equal(next + "–" + lines.Count + " of 3002", network["lines_shown"]!.GetValue<string>());
                var go = System.Text.RegularExpressions.Regex.Match(part["hint"]!.GetValue<string>(), "go on with from=2 and from_line=(\\d+)");
                next = go.Success ? int.Parse(go.Groups[1].Value) : 0;
            }
            Assert.Equal(Enumerable.Range(1, 3002), lines.Select(l => int.Parse(l.Split(':')[0])));
            Assert.Contains("from=2 and from_line=", Call("offline_read_networks", new JsonObject { ["name"] = "Lamp_Logic", ["from"] = 2 })["hint"]!.GetValue<string>());
            Assert.Contains("has only 3002 lines", CallRaw("offline_read_networks", new JsonObject { ["name"] = "Lamp_Logic", ["from"] = 2, ["from_line"] = 4000 }).text);

            var type = Path.Combine(export, "PLC_Line_A", "PLC data types", "Motor_Data.xml");
            var xml = File.ReadAllText(type);
            var at = xml.IndexOf("<Member ", StringComparison.Ordinal);
            File.WriteAllText(type, xml.Insert(at, string.Concat(Enumerable.Range(1, 2500).Select(i => "<Member Name=\"Spare_" + i + "\" Datatype=\"Bool\" />"))));
            var members = new List<string>();
            int total = 0, from = 1;
            do
            {
                var text = CallRaw("offline_read_networks", new JsonObject { ["name"] = "Motor_Data", ["from"] = from }).text;
                Assert.True(text.Length < PlcOps.MaxListChars + 1000, "part of " + text.Length);
                var part = JsonNode.Parse(text)!;
                members.AddRange(part["members"]!.AsArray().Select(m => m!.GetValue<string>()));
                total = part["member_count"]!.GetValue<int>();
                Assert.Equal(members.Count, part["to"]!.GetValue<int>());
                if (members.Count < total) Assert.Contains("go on with from=" + (members.Count + 1) + ".", part["left_out"]!.GetValue<string>());
                from = members.Count + 1;
            } while (members.Count < total);
            Assert.True(total > 2500);
            Assert.Equal(total, members.Distinct().Count());
            Assert.Contains("has only " + total + " members", CallRaw("offline_read_networks", new JsonObject { ["name"] = "Motor_Data", ["from"] = 9999 }).text);
        }

        [Fact]
        public void Answers_are_compact_JSON_without_indentation_and_the_ticket_table_keeps_its_lines()
        {
            // reviewer, 2026-12-21: indentation was 36 of 241 KB in 40 questions on Line1; compact for every tool, online and offline
            var export = CopyFixture();
            var answers = new List<string>
            {
                CallRaw("offline_open", new JsonObject { ["folder"] = export }).text,
                CallRaw("offline_list_blocks", new JsonObject()).text,
                CallRaw("offline_find_references", new JsonObject { ["operand"] = "Lamp_Fault" }).text,
                CallRaw("offline_compare", new JsonObject { ["left"] = Fixture, ["right"] = export }).text,
                CallRaw("tia_status", new JsonObject()).text,
            };
            foreach (var text in answers)
            {
                Assert.StartsWith("{\"", text);
                Assert.DoesNotContain("\n", text);              // a whole answer on one line: no indentation, no line breaks
                Assert.NotNull(JsonNode.Parse(text));
            }
            // a text meant to be copied keeps its own lines, inside the value
            var table = JsonNode.Parse(CallRaw("offline_compare", new JsonObject { ["left"] = Fixture, ["right"] = export, ["brief"] = true, ["format"] = "markdown" }).text)!;
            Assert.Contains("\n\n**No change found.** Safety program: ", table["markdown"]!.GetValue<string>());
        }

        [Fact]
        public void A_folder_exported_into_again_is_read_again_by_the_next_compare()
        {
            // finding, 2026-12-21: a folder compared once stayed as first read; a file deleted since was still counted
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Line_Export_Again");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length))!);
                File.Copy(file, right + file.Substring(left.Length));
            }
            var first = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            Assert.Equal(0, first["changed"]!.GetValue<int>());
            Assert.Equal(0, first["only_left"]!.GetValue<int>());
            var blocks = Call("offline_list_blocks", new JsonObject { ["export"] = right })!.ToJsonString();
            Assert.Contains("\"name\":\"Conveyor_Ctrl\"", blocks);

            // exported again into the same folder: a block gone, a tag moved
            File.Delete(Directory.GetFiles(right, "Conveyor_Ctrl.xml", SearchOption.AllDirectories).Single());
            Replace(Path.Combine(right, "PLC_Line_A", "PLC tags", "Outputs Line A.xml"), "%Q10.1", "%Q10.2");
            var again = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            Assert.Equal(1, again["only_left"]!.GetValue<int>());
            Assert.Equal(1, again["changed"]!.GetValue<int>());
            Assert.Equal(new[] { "Lamp_Fault: %Q10.1 → %Q10.2" }, again["tag_changes"]!["Outputs Line A"]!.AsArray().Select(l => l!.GetValue<string>()));
            Assert.Equal("The export changed since it was opened; this answer is from the new files.", again["export_changed"]!.GetValue<string>());
            Assert.DoesNotContain("\"name\":\"Conveyor_Ctrl\"", Call("offline_list_blocks", new JsonObject { ["export"] = right })!.ToJsonString());

            // a file renamed, nothing else: read again too (the table keeps its name from inside the file, so the compare stays the same)
            var lamp = Path.Combine(right, "PLC_Line_A", "PLC tags", "Outputs Line A.xml");
            File.Move(lamp, Path.Combine(right, "PLC_Line_A", "PLC tags", "Outputs Line B.xml"));
            Assert.NotNull(Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right })["export_changed"]);
            Assert.Contains(OfflineExports.FindOrOpen(right).Items, i => i.FullPath.EndsWith("Outputs Line B.xml", StringComparison.Ordinal));

            // unchanged: the same reading, not read again
            Assert.Equal(OfflineExport.FingerprintOf(right), OfflineExports.FindOrOpen(right).Fingerprint);
            Assert.Same(OfflineExports.FindOrOpen(right), OfflineExports.FindOrOpen(right));
        }

        [Fact]
        public void Library_versions_that_differ_are_listed_in_one_short_part_with_how_much_uses_each()
        {
            // reviewer, 2026-12-17: .liblink files hold no code to compare
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Line_Export_Libraries");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                File.Copy(file, right + file.Substring(left.Length));
            }
            var valves = Path.Combine(right, "PLC_Line_A", "Program blocks", "Line A", "Valves");
            Replace(Path.Combine(valves, "libValve_Ctrl.liblink"), "b81e4d02", "4c07aaaa");                                     // a new version
            File.WriteAllText(Path.Combine(valves, "libPump_Ctrl.liblink"), "TypeGuid: 11111111-2222-3333-4444-555555555555\nVersionGuid: 9a9a9a9a-0000-0000-0000-000000000000\n");
            File.Delete(Path.Combine(right, "PLC_Line_A", "PLC data types", "Library", "libDrive_Type.liblink"));     // gone

            var all = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            Assert.StartsWith("3 library links differ: 1 in version, 2 on one side only. ", all["library_versions_summary"]!.GetValue<string>());
            var rows = all["library_versions"]!.AsArray();
            Assert.Equal(new[] { "libDrive_Type", "libPump_Ctrl", "libValve_Ctrl" }, rows.Select(r => r!["name"]!.GetValue<string>()).ToArray());
            var valve = rows[2]!;
            Assert.Equal("b81e4d02", valve["left"]!.GetValue<string>());
            Assert.Equal("4c07aaaa", valve["right"]!.GetValue<string>());
            Assert.Equal(1, valve["used_by"]!.GetValue<int>());                 // its instance DB
            Assert.Equal("not there", rows[0]!["right"]!.GetValue<string>());
            Assert.Equal("library type", rows[0]!["type"]!.GetValue<string>());
            Assert.Equal("not there", rows[1]!["left"]!.GetValue<string>());
            Assert.Equal("9a9a9a9a", rows[1]!["right"]!.GetValue<string>());
            Assert.Equal(0, rows[1]!["used_by"]!.GetValue<int>());

            var copy = Path.Combine(workDir, "Line_Export_Same_Libraries");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(copy + file.Substring(left.Length)));
                File.Copy(file, copy + file.Substring(left.Length));
            }
            Assert.Null(Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = copy })["library_versions"]);
        }

        [Fact]
        public void A_link_in_one_export_and_the_block_in_the_other_is_no_other_version_and_a_system_type_is_not_missing()
        {
            // bugs 108 and 109: a VCI export (links) compared with one made block by block (the blocks themselves)
            var left = CopyFixture();
            var right = CopyOf(left, "Line_Export_Blocks");
            string Valve(string export) => Path.Combine(export, "PLC_Line_A", "Program blocks", "Line A", "Valves", "libValve_Ctrl");
            string Safety(string l, string r) => Call("offline_compare", new JsonObject { ["left"] = l, ["right"] = r })["safety_program"]!.GetValue<string>();
            File.Delete(Valve(right) + ".liblink");
            File.WriteAllText(Valve(right) + ".scl", "FUNCTION_BLOCK \"libValve_Ctrl\"\nVERSION : 1.0\nBEGIN\nEND_FUNCTION_BLOCK\n");
            var said = Safety(left, right);
            Assert.DoesNotContain("have another version", said);
            Assert.Contains("1 library block is only a link in one of the exports, so whether it changed cannot be seen", said);
            var newer = CopyOf(left, "Line_Export_Newer");
            Replace(Valve(newer) + ".liblink", "b81e4d02", "4c07aaaa");
            said = Safety(left, newer);
            Assert.Contains("1 library blocks have another version", said);                    // two links: as before
            Assert.DoesNotContain("only a link in one", said);

            string Missing(string type)
            {
                var export = CopyOf(left, "Line_Types_" + type.Length);
                Replace(Path.Combine(export, "PLC_Line_A", "Program blocks", "Line A", "Conveyors", "Conveyor_Ctrl.xml"), "<Section Name=\"Static\">",
                        "<Section Name=\"Static\">\r\n    <Member Name=\"zzTimer\" Datatype=\"&quot;" + type + "&quot;\" />");
                Call("offline_open", new JsonObject { ["folder"] = export });
                return Call("offline_find_references", new JsonObject { ["export"] = "Line_Types_" + type.Length, ["operand"] = "No_Such_Tag" })["incomplete"]?.GetValue<string>() ?? "";
            }
            Assert.DoesNotContain("IEC_COUNTER", Missing("IEC_COUNTER"));
            // a complete export straight from TIA Portal lacked 11 safety blocks of a library (2026-12-24): "export it again" is no advice there
            var safe = CopyOf(left, "Line_No_F");
            File.WriteAllText(Path.Combine(safe, "PLC_Line_A", "Program blocks", "Line A", "ZZ_F_Gate_DB.xml"),
                "<Document><SW.Blocks.InstanceDB ID=\"0\"><AttributeList><InstanceOfName>ZZ_F_Gate</InstanceOfName><InstanceOfType>FB</InstanceOfType><Name>ZZ_F_Gate_DB</Name><Number>900</Number><ProgrammingLanguage>F_DB</ProgrammingLanguage></AttributeList></SW.Blocks.InstanceDB></Document>");
            File.Copy(Path.Combine(Fixture, "..", "Versions", "V20", "PLC_1", "Program blocks", "ZZ_Versions", "ZZ_Scale.xml"), Path.Combine(safe, "PLC_Line_A", "Program blocks", "ZZ_Scale.xml"));
            Call("offline_open", new JsonObject { ["folder"] = safe });
            var line = Call("offline_find_references", new JsonObject { ["export"] = "Line_No_F", ["operand"] = "No_Such_Tag" })["incomplete"]!.GetValue<string>();
            Assert.Contains("ZZ_F_Gate", line);
            Assert.Contains("a safety block, as its instance DB shows", line);
            Assert.EndsWith("Look at those blocks in TIA Portal; when a new export lacks them too, it leaves them out.", line);
            Assert.EndsWith("Copy or export the folder again to be sure.", Missing("TON_Motors"));

            Assert.Contains("TON_Motor (in Conveyor_Ctrl)", Missing("TON_Motor"));               // a block of the project
        }

        [Fact]
        public void With_very_much_different_the_changed_objects_keep_half_of_the_first_page()
        {
            // two real PLCs against each other, 2026-12-22: the long lists beside them left 1 of 235 changed objects on the first page
            var db = File.ReadAllText(Path.Combine(Fixture, "PLC_Line_A", "Program blocks", "Line_Data.xml"));
            var table = File.ReadAllText(Path.Combine(Fixture, "PLC_Line_A", "PLC tags", "Outputs Line A.xml"));
            string Make(string side)
            {
                var plc = Path.Combine(workDir, "Very_" + side, "PLC_Big");
                Directory.CreateDirectory(Path.Combine(plc, "Program blocks"));
                Directory.CreateDirectory(Path.Combine(plc, "PLC tags"));
                for (var i = 0; i < 235; i++)
                    File.WriteAllText(Path.Combine(plc, "Program blocks", "Data_" + i + ".xml"), db.Replace("<Name>Line_Data</Name>", "<Name>Data_" + i + "</Name>")
                        .Replace("<Number>10</Number>", "<Number>" + (1000 + i) + "</Number>").Replace("Retain\" />", side == "Left" ? "Retain\" />" : "NonRetain\" />"));
                for (var i = 0; i < 400; i++)
                    File.WriteAllText(Path.Combine(plc, "PLC tags", "Lamps_" + i + ".xml"), table.Replace("Outputs Line A", "Lamps of a station with a rather long name in the plant, number " + i).Replace("Lamp_Fault", "Lamp_Fault_" + i)
                        .Replace("%Q10.1", side == "Left" ? "%Q10.1" : "%Q10.2"));
                for (var i = 0; i < 100; i++)
                    File.WriteAllText(Path.Combine(plc, "Program blocks", side + "_" + i + ".xml"), db.Replace("<Name>Line_Data</Name>", "<Name>A block that only the PLC on this side has, on the " + side + ", number " + i + "</Name>").Replace("<Number>10</Number>", "<Number>" + (3000 + i) + "</Number>"));
                return Path.GetDirectoryName(plc);
            }
            var text = CallRaw("offline_compare", new JsonObject { ["left"] = Make("Left"), ["right"] = Make("Right") }).text;
            Assert.True(text.Length < PlcOps.MaxListChars + 1000, text.Length + " characters");
            var answer = JsonNode.Parse(text)!;
            Assert.Contains("tag_changes", answer["parts_left_out"]!.GetValue<string>());
            Assert.InRange(answer["changed_objects"]!.AsArray().Count, 30, 235);
            Assert.StartsWith("from=" + (answer["changed_objects"]!.AsArray().Count + 1) + " ", answer["next"]!.GetValue<string>());
        }

        [Fact]
        public void A_big_compare_with_many_differences_stays_under_the_size_limit_with_a_summary_and_pages()
        {
            // reviewer, 2026-12-17: about 1,500 objects a side, many differences; a summary first, then pages with from/to
            var db = File.ReadAllText(Path.Combine(Fixture, "PLC_Line_A", "Program blocks", "Line_Data.xml"));
            var table = File.ReadAllText(Path.Combine(Fixture, "PLC_Line_A", "PLC tags", "Outputs Line A.xml"));
            var tag = System.Text.RegularExpressions.Regex.Match(table, "<SW.Tags.PlcTag ID=\"4\".*?</SW.Tags.PlcTag>", System.Text.RegularExpressions.RegexOptions.Singleline).Value;
            string Make(string side, Func<int, string> change)
            {
                var plc = Path.Combine(workDir, "Big_" + side, "PLC_Big");
                for (var i = 0; i < 1500; i++)
                {
                    var folder = Path.Combine(plc, "Program blocks", "Area_" + (i % 15));
                    Directory.CreateDirectory(folder);
                    var name = "Generated_Data_Block_With_A_Long_Name_" + i;
                    var text = change(i);
                    if (text == "") continue;
                    File.WriteAllText(Path.Combine(folder, name + ".xml"), db.Replace("<Name>Line_Data</Name>", "<Name>" + name + "</Name>").Replace("<Number>10</Number>", "<Number>" + (1000 + i) + "</Number>").Replace("Retain\" />", text));
                }
                Directory.CreateDirectory(Path.Combine(plc, "PLC tags"));
                var tags = string.Concat(Enumerable.Range(0, 400).Select(i => tag.Replace("Lamp_Fault", "Lamp_" + i).Replace("%Q10.1", side == "Right" && i % 2 == 0 ? "%Q" + (100 + i) + ".2" : "%Q" + (100 + i) + ".1")));
                File.WriteAllText(Path.Combine(plc, "PLC tags", "Lamps.xml"), table.Replace("Outputs Line A", "Lamps").Replace(System.Text.RegularExpressions.Regex.Match(table, "<SW.Tags.PlcTag ID=\"1\".*?</SW.Tags.PlcTag>\\s*<SW.Tags.PlcTag ID=\"4\".*?</SW.Tags.PlcTag>", System.Text.RegularExpressions.RegexOptions.Singleline).Value, tags));
                return Path.GetDirectoryName(plc);
            }
            // left: 1,400 objects; right: 1,000 of them changed, 100 gone, 100 new (the last 100 numbers), 200 tags moved to another address
            var left = Make("Left", i => i >= 1400 ? "" : "Retain\" />");
            var right = Make("Right", i => i < 100 ? "" : i < 1100 ? "NonRetain\" />" : "Retain\" />");

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var answer = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            var seconds = watch.Elapsed.TotalSeconds;
            Assert.True(answer.ToJsonString().Length <= TiaMcpBridge.Tia.PlcOps.MaxListChars + 2000, "first page: " + answer.ToJsonString().Length + " chars");
            Assert.True(seconds < 60, seconds + " s");
            Assert.Equal(1001, answer["changed"]!.GetValue<int>());
            Assert.Equal(1000, answer["summary_by_type"]!["GlobalDB"]!["changed"]!.GetValue<int>());
            Assert.Equal(300, answer["summary_by_type"]!["GlobalDB"]!["same"]!.GetValue<int>());
            Assert.Equal(100, answer["summary_by_type"]!["GlobalDB"]!["only_left"]!.GetValue<int>());
            Assert.Equal(100, answer["summary_by_type"]!["GlobalDB"]!["only_right"]!.GetValue<int>());
            Assert.Equal(200, answer["tag_changes_count"]!.GetValue<int>());

            // every changed object exactly once, page by page (1,000 DBs and the tag table)
            var seen = new System.Collections.Generic.List<string>();
            var page = answer;
            for (var pages = 1; ; pages++)
            {
                Assert.True(page.ToJsonString().Length <= TiaMcpBridge.Tia.PlcOps.MaxListChars + 2000, "page " + pages);
                seen.AddRange(page["changed_objects"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()));
                if (page["next"] == null) break;
                Assert.True(pages < 50);
                var from = int.Parse(page["next"]!.GetValue<string>().Split(' ')[0].Substring("from=".Length));
                page = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["from"] = from });
                Assert.Null(page["tag_changes"]);           // the other lists come with the first page
                Assert.Contains("of 1001", page["page"]!.GetValue<string>());
            }
            Assert.Equal(1001, seen.Count);
            Assert.Equal(1001, seen.Distinct().Count());

            // a page asked for with to
            var some = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["from"] = 11, ["to"] = 20 });
            Assert.Equal(10, some["changed_objects"]!.AsArray().Count);
            Assert.Equal(seen[10], some["changed_objects"]![0]!["name"]!.GetValue<string>());
            Assert.Equal("from=21 for the next page", some["next"]!.GetValue<string>());
            Console.WriteLine("big compare: " + seconds.ToString("0.0") + " s");
        }

        [Fact]
        public void GRAPH_blocks_are_compared_step_by_step_and_STL_blocks_line_by_line_per_network()
        {
            // reviewer, 2026-12-17: not just "network changed"
            var left = CopyFixture();
            var stl = File.ReadAllText(Path.Combine(Fixture, "..", "Stl", "Lamp_Logic.xml"));
            File.WriteAllText(Path.Combine(left, "PLC_Line_A", "Program blocks", "Lamp_Logic.xml"), stl);
            var right = Path.Combine(workDir, "Line_Export_Graph");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                File.Copy(file, right + file.Substring(left.Length));
            }
            var graph = Path.Combine(right, "PLC_Line_A", "Program blocks", "Line A", "Lift_Sequence.xml");
            var text = File.ReadAllText(graph);
            text = text.Replace("Name=\"Drain\"", "Name=\"Empty_Tank\"")                                         // a step renamed
                       .Replace("Name=\"Stir\" MaximumStepTime=\"T#10S\"", "Name=\"Stir\" MaximumStepTime=\"T#20S\"");   // a step's time
            var s = text.IndexOf("<Action Qualifier=\"S\">", StringComparison.Ordinal);
            text = text.Substring(0, s) + "<Action Qualifier=\"R\">" + text.Substring(s + "<Action Qualifier=\"S\">".Length);   // an action
            var t = text.IndexOf("<Component Name=\"Start\" />", text.IndexOf("Name=\"Start_Fill\"", StringComparison.Ordinal), StringComparison.Ordinal);
            text = text.Substring(0, t) + "<Component Name=\"Start_Button\" />" + text.Substring(t + "<Component Name=\"Start\" />".Length);   // a condition
            File.WriteAllText(graph, text);
            Replace(Path.Combine(right, "PLC_Line_A", "Program blocks", "Lamp_Logic.xml"), "Lamp_Test", "Lamp_Check");

            var all = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            string Summary(string name) => all["changed_objects"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == name)!["summary"]!.GetValue<string>();
            JsonNode One(string name) => Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["name"] = name });
            string[] Lines(string name) => One(name)["differences"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Equal("3 steps changed, 2 transitions changed", Summary("Lift_Sequence"));
            Assert.Equal(new[]
            {
                "step 2 Fill: actions: S \"Valve_In\" → R \"Valve_In\"",
                "step 3 Empty_Tank: name Drain → Empty_Tank",
                "step 5 Stir: times maximum T#10S, warning T#7S → maximum T#20S, warning T#7S",
                "transition 1 Start_Fill: condition: contact \"Start\" → \"Start_Button\"",
                "transition 2 Start_Drain: to: 3 Drain → 3 Empty_Tank",
            }, Lines("Lift_Sequence"));
            Assert.Equal("1 network changed", Summary("Lamp_Logic"));
            Assert.Equal(new[] { "network 2, line 2: O \"Lamp_Test\" → O \"Lamp_Check\"" }, Lines("Lamp_Logic"));
        }

        [Fact]
        public void A_changed_GRAPH_condition_interlock_or_supervision_is_said_in_words()
        {
            // reviewer, 2026-12-18: like FBD and LAD networks, not only its tags or "drawn differently"
            var left = Fixture;
            var right = CopyFixture();
            var file = Directory.GetFiles(right, "Lift_Sequence.xml", SearchOption.AllDirectories).Single();
            var doc = System.Xml.Linq.XDocument.Parse(File.ReadAllText(file));
            System.Xml.Linq.XElement Named(string kind, string name) => doc.Descendants().Single(e => e.Name.LocalName == kind && (string)e.Attribute("Name") == name);
            System.Xml.Linq.XElement In(System.Xml.Linq.XElement e, string kind) => e.Descendants().First(d => d.Name.LocalName == kind);
            System.Xml.Linq.XElement Part(System.Xml.Linq.XElement e, string name) => e.Descendants().First(d => d.Name.LocalName == "Part" && (string)d.Attribute("Name") == name);

            In(Named("Transition", "Empty"), "Negated").Remove();                                                                  // the same tag
            In(In(Named("Step", "Fill"), "Interlock"), "Component").SetAttributeValue("Name", "Lid_Locked");
            Part(In(Named("Step", "Heat"), "Supervision"), "Contact").Add(System.Xml.Linq.XElement.Parse("<Negated xmlns=\"" + doc.Descendants().First(e => e.Name.LocalName == "FlgNet").Name.NamespaceName + "\" Name=\"operand\" />"));
            // a second contact in series in front of the transition
            var full = Named("Transition", "Full");
            var ns = In(full, "Part").Name.Namespace;
            In(full, "Parts").Add(System.Xml.Linq.XElement.Parse("<Access xmlns=\"" + ns + "\" UId=\"30\" Scope=\"GlobalVariable\"><Symbol><Component Name=\"Door_Closed\" /></Symbol></Access>"),
                                  System.Xml.Linq.XElement.Parse("<Part xmlns=\"" + ns + "\" Name=\"Contact\" UId=\"31\" />"));
            In(full, "Wires").Elements().Single(w => (string)w.Attribute("UId") == "26").Elements().Last().SetAttributeValue("UId", "31");
            In(full, "Wires").Add(System.Xml.Linq.XElement.Parse("<Wire xmlns=\"" + ns + "\" UId=\"32\"><IdentCon UId=\"30\" /><NameCon UId=\"31\" Name=\"operand\" /></Wire>"),
                                  System.Xml.Linq.XElement.Parse("<Wire xmlns=\"" + ns + "\" UId=\"33\"><NameCon UId=\"31\" Name=\"out\" /><NameCon UId=\"23\" Name=\"in\" /></Wire>"));
            File.WriteAllText(file, doc.ToString());

            var lines = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["name"] = "Lift_Sequence" })["differences"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Equal(new[]
            {
                "step 2 Fill: interlock: contact \"Tank_Lid_Closed\" → \"Lid_Locked\"",
                "step 4 Heat: supervision: contact \"Overtemperature\": normally open → normally closed",
                "transition 3 Full: condition: contact \"Door_Closed\" added, after contact \"Level_High\"; " +
                    "the transition: now after contact \"Door_Closed\" (was after contact \"Level_High\")",
                "transition 4 Empty: condition: contact \"Level_Low\": normally closed → normally open",
            }, lines);
        }

        [Fact]
        public void An_export_at_a_glance_names_the_object_each_finding_is_about()
        {
            // reviewer, 2026-12-18: the app lists offline_check what='all'; a double-click on a finding opens its block
            var folder = CopyFixture();
            var blocks = Path.Combine(folder, "PLC_Line_A", "Program blocks");
            var door = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"));
            File.WriteAllText(Path.Combine(blocks, "Door_Logic.xml"), door);
            File.WriteAllText(Path.Combine(blocks, "Door_Logic D.xml"), door.Replace("<Name>Door_Logic</Name>", "<Name>Door_Logic D</Name>").Replace("<Number>410</Number>", "<Number>413</Number>"));
            OfflineExports.Open(folder);
            var export = OfflineExports.FindOrOpen(folder);
            var rows = OfflineGlance.Rows(export);
            Assert.Equal(export.Plcs, rows.Select(r => r.Plc).Distinct());
            Assert.All(rows, r => Assert.DoesNotContain("offline_check", r.Text)); Assert.All(rows, r => Assert.DoesNotContain("what='", r.Text));
            var first = rows.First(r => r.Plc == "PLC_Line_A");
            Assert.True(first.IsHead && first.Item == null && first.Text.StartsWith("safety blocks with an interlock, release or bypass input wired to TRUE or FALSE: ", StringComparison.Ordinal), first.Text);
            // the owner's order (2026-12-23), a reason on every head with findings, and all findings, also what what='all' cuts
            var heads = rows.Where(r => r.Plc == "PLC_Line_A" && r.IsHead).Select(r => r.Text.Substring(0, 12)).ToList();
            Assert.Equal(new[] { "safety block", "interlock, r", "interlock, r", "written in m", "odd logic (t", "timers and l", "never used b" }, heads.Where(h => !h.StartsWith("GRAPH", StringComparison.Ordinal)));
            Assert.All(rows.Where(r => !r.IsHead), r => Assert.DoesNotContain("… and ", r.Text));
            Assert.NotNull(rows.Single(r => r.Plc == "PLC_Line_A" && r.Text == "written in more than one place: 2").Why);
            var twice = rows.First(r => r.Text.StartsWith("\"Release\": ", StringComparison.Ordinal));
            Assert.StartsWith("\"Release\": Door_Logic D, network 1", twice.Text);                        // the first place it names
            Assert.Equal("Door_Logic D", twice.Item.Name);
            Assert.Equal(1, twice.Network);
            Assert.Equal((9, 0), OfflineGlance.PlaceOf("Door_Logic (safety), network 9, Valve_Box (\"DB\"): the input Interlock is always TRUE", "Door_Logic"));
            Assert.Equal((0, 7), OfflineGlance.PlaceOf("Valves_Text, line 7, \"Valve_5_DB\": the input Interlock is always TRUE", "Valves_Text"));
            Assert.Equal((0, 0), OfflineGlance.PlaceOf("Lift: step 3 never becomes active, see network 2", "Lift"));       // only the place itself
            Assert.Contains(rows, r => r.Text.StartsWith("block Line_Diag", StringComparison.Ordinal) && r.Item?.Name == "Line_Diag");

            OfflineItem Of(string finding) => OfflineGlance.ItemOf(export, "PLC_Line_A", finding);
            Assert.Equal("Door_Logic D", Of("block Door_Logic D").Name);                              // the longer name, with a space
            Assert.Equal("Door_Logic", Of("block Door_Logic (Line A)").Name);
            Assert.Null(Of("block Door_Logic_2"));                                                    // not the block it starts like
            Assert.Null(Of("tag Door_Logic"));
            Assert.Null(Of("… and 12 more"));
        }

        [Fact]
        public void The_apps_compare_lists_changed_safety_blocks_first()
        {
            OfflineCompare.Row R(string state, string type, string name, bool safety = false) => new OfflineCompare.Row { State = state, Type = type, Name = name, Safety = safety };
            var rows = new[] { R("texts only", "FB", "A_Text", true), R("only right", "FC", "New"), R("changed", "FC", "Belt"), R("changed", "FB", "Pump"), R("only left", "FB", "F_Old", true), R("changed", "OB", "F_Guard", true) };
            Assert.Equal(new[] { "F_Guard", "F_Old", "Pump", "Belt", "New", "A_Text" }, OfflineCompare.InOrder(rows).Select(r => r.Name));
        }

        [Theory]
        [InlineData(3)]       // everything fits
        [InlineData(20)]      // long conditions are shortened, the same way
        public void A_big_GRAPH_sequence_reads_the_same_online_and_offline(int tags)
        {
            // a real project read both ways, 2026-12-19: the interface came first offline, so the conditions no longer fitted
            var folder = CopyFixture();
            var file = Path.Combine(folder, "PLC_Line_A", "Program blocks", "Line A", "Lift_Sequence.xml");
            var members = string.Concat(Enumerable.Range(1, 150).Select(i => "<Member Name=\"Signal_" + i + "_" + new string('m', 300) + "\" Datatype=\"Bool\" />"));
            var xml = GraphReadTests.With110Steps(File.ReadAllText(file), tags, 30);
            xml = new System.Text.RegularExpressions.Regex("<Section Name=\"Static\">").Replace(xml, m => m.Value + members, 1);      // the block's own, not the empty one of its base
            Assert.Contains("Signal_150_", xml);
            File.WriteAllText(file, xml);
            var online = new System.Collections.Generic.Dictionary<string, object> { ["name"] = "Lift_Sequence" };
            PlcOps.GraphOutline(xml, online);
            var expected = JsonNode.Parse(McpServerJson(online))!;
            Call("offline_open", new JsonObject { ["folder"] = folder });
            var read = Call("offline_read_networks", new JsonObject { ["export"] = folder, ["plc"] = "PLC_Line_A", ["name"] = "Lift_Sequence" });
            Assert.NotNull(read["transitions"]![5]!["uses"]);
            Assert.Equal(expected["steps"]!.ToJsonString(), read["steps"]!.ToJsonString());
            Assert.Equal(expected["transitions"]!.ToJsonString(), read["transitions"]!.ToJsonString());
            Assert.NotEmpty(read["interface"]!.AsArray());
            Assert.Contains("more members are not listed; the exported file (source) has them all", read["interface_left_out"]!.GetValue<string>());
            if (tags > 3) Assert.Contains("the exported file (source) has them all", read["steps_note"]!.GetValue<string>());   // whole=true is online only
        }

        [Fact]
        public void An_exported_tag_names_its_data_type_as_tia_list_tags_does()
        {
            Call("offline_open", new JsonObject { ["folder"] = Fixture });
            var table = Call("offline_list_blocks", new JsonObject { ["plc"] = "PLC_Line_A" })["items"]!.AsArray().First(i => i!["tags"] != null)!["name"]!.GetValue<string>();
            var tag = Call("offline_read_networks", new JsonObject { ["plc"] = "PLC_Line_A", ["name"] = table })["tags"]![0]!;
            Assert.NotNull(tag["data_type"]);
            Assert.Null(tag["type"]);
        }

        [Fact]
        public void A_DB_read_offline_names_its_retentive_members()
        {
            JsonNode Retain(string name) => Call("offline_read_networks", new JsonObject { ["export"] = Fixture, ["plc"] = "PLC_Line_A", ["name"] = name })["retain"];
            Call("offline_open", new JsonObject { ["folder"] = Fixture });
            Assert.Contains(Retain("Line_Data")!.AsArray(), m => m!.GetValue<string>() == "Static.cycleCount");
            Assert.Null(Retain("Motor_Data"));                                   // a data type has none of its own
        }

        [Fact]
        public void An_export_without_library_links_says_that_it_cannot_tell_library_blocks()
        {
            // two real exports made block by block, 2026-12-19: 278 and 281 library instances in TIA Portal, "library_links: 0" here
            var plain = Call("offline_open", new JsonObject { ["folder"] = Path.Combine(Fixture, "..", "Versions", "V20") })["library_note"]!.GetValue<string>();
            Assert.Contains("does not say that it comes from a library", plain);
            Assert.StartsWith("Library blocks and types are only links", Call("offline_open", new JsonObject { ["folder"] = Fixture })["library_note"]!.GetValue<string>());
        }

        [Fact]
        public void An_exported_tag_table_is_shown_and_compared_by_its_tags()
        {
            // seen on a real export, 2026-12-19: the compare said "1 tag differs", and opening it said "no differences"
            var table = Directory.GetFiles(Fixture, "Outputs Line A.xml", SearchOption.AllDirectories).Single();
            var rows = OfflineCompare.TagRows(table);
            Assert.NotEmpty(rows);
            Assert.All(rows, r => Assert.StartsWith("%", (string)r["address"]));
            Directory.CreateDirectory(workDir);
            var changed = Path.Combine(workDir, "Outputs Line A.xml");
            var address = (string)rows[0]["address"];
            File.WriteAllText(changed, File.ReadAllText(table).Replace(">" + address + "<", ">%Q99.7<"));
            var line = Assert.Single(TiaMcpBridge.Viewer.BlockDiff.Lines(OfflineCompare.TagText(table), OfflineCompare.TagText(changed)), l => l.kind != TiaMcpBridge.Viewer.DiffKind.Same);
            Assert.StartsWith(rows[0]["name"] + ": " + rows[0]["data_type"] + " " + address, line.before);
            Assert.Contains(" %Q99.7", line.after);
            Assert.Null(OfflineCompare.TagRows(Directory.GetFiles(Fixture, "Belt_Calc.xml", SearchOption.AllDirectories).Single()));
        }

#if NETFRAMEWORK
        [Fact]
        public void The_side_by_side_view_of_a_text_begins_at_the_start_of_the_lines()
        {
            var before = string.Join("\n", Enumerable.Range(1, 200).Select(i => "Tag_" + i + ": Bool %M" + i + ".0   // " + new string('c', 160)));
            var starts = new System.Collections.Generic.List<int>();
            Exception failed = null;
            var ui = new System.Threading.Thread(() =>
            {
                try
                {
                    using (var form = new System.Windows.Forms.Form { ClientSize = new System.Drawing.Size(1000, 500), ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-3000, -3000) })
                    {
                        var view = new App.CompareView("Tags", before, before.Replace("%M190.0", "%M999.0"), "one", "two") { Dock = System.Windows.Forms.DockStyle.Fill };
                        form.Controls.Add(view);
                        form.Show();
                        for (var i = 0; i < 20; i++) { System.Windows.Forms.Application.DoEvents(); System.Threading.Thread.Sleep(20); }
                        System.Collections.Generic.IEnumerable<System.Windows.Forms.Control> All(System.Windows.Forms.Control c) => c.Controls.Cast<System.Windows.Forms.Control>().SelectMany(x => new[] { x }.Concat(All(x)));
                        foreach (var box in All(view).OfType<System.Windows.Forms.RichTextBox>())
                        {
                            foreach (var far in new[] { true, false })
                            {
                                if (far) { box.Select(box.GetFirstCharIndexFromLine(189) + 150, 0); box.ScrollToCaret(); continue; }      // as a long line leaves it
                                typeof(App.CompareView).GetMethod("ScrollCodeTo", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(view, new object[] { 189 });
                                starts.Add(box.GetPositionFromCharIndex(box.GetFirstCharIndexFromLine(189)).X);
                            }
                        }
                    }
                }
                catch (Exception e) { failed = e; }
            });
            ui.SetApartmentState(System.Threading.ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
            Assert.Equal(2, starts.Count);
            Assert.All(starts, x => Assert.True(x >= 0, "the line starts at " + x));
        }

        [Fact]
        public void The_side_by_side_view_gives_both_sides_the_same_width()
        {
            int left = 0, right = 0;
            Exception failed = null;
            var ui = new System.Threading.Thread(() =>
            {
                try
                {
                    using (var form = new System.Windows.Forms.Form { ClientSize = new System.Drawing.Size(1200, 700), ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-3000, -3000) })
                    using (var page = new System.Windows.Forms.Panel { Dock = System.Windows.Forms.DockStyle.Fill })
                    {
                        form.Controls.Add(page);
                        form.Show();
                        var view = new App.CompareView("Tags", "a\nb", "a\nc", "one", "two") { Dock = System.Windows.Forms.DockStyle.Fill };
                        page.Controls.Add(view);
                        System.Windows.Forms.Application.DoEvents();
                        System.Collections.Generic.IEnumerable<System.Windows.Forms.Control> All(System.Windows.Forms.Control c) => c.Controls.Cast<System.Windows.Forms.Control>().SelectMany(x => new[] { x }.Concat(All(x)));
                        var split = All(view).OfType<System.Windows.Forms.SplitContainer>().First(x => x.Orientation == System.Windows.Forms.Orientation.Vertical);
                        (left, right) = (split.Panel1.Width, split.Panel2.Width);
                    }
                }
                catch (Exception e) { failed = e; }
            });
            ui.SetApartmentState(System.Threading.ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
            Assert.True(left > 400 && Math.Abs(left - right) < 20, "left " + left + ", right " + right);
        }

        [Fact]
        public void The_export_tree_leaves_the_wider_part_to_the_findings()
        {
            // seen on a real export, 2026-12-19: put into an open window, as the app does, the tree took two thirds
            var folder = CopyFixture();
            OfflineExports.Open(folder);
            var export = OfflineExports.FindOrOpen(folder);
            int tree = 0, findings = 0, wider = 0;
            Exception failed = null;
            var ui = new System.Threading.Thread(() =>
            {
                try
                {
                    using (var form = new System.Windows.Forms.Form { ClientSize = new System.Drawing.Size(1200, 700), ShowInTaskbar = false, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Location = new System.Drawing.Point(-3000, -3000) })
                    using (var page = new System.Windows.Forms.Panel { Dock = System.Windows.Forms.DockStyle.Fill })
                    {
                        form.Controls.Add(page);
                        form.Show();
                        var view = new App.ExportView(export, OfflineGlance.Rows(export), null, (i, network, line) => { }) { Dock = System.Windows.Forms.DockStyle.Fill };
                        page.Controls.Add(view);
                        System.Windows.Forms.Application.DoEvents();
                        tree = view.Tree.Width;
                        findings = view.Findings.Width;
                        form.ClientSize = new System.Drawing.Size(1500, 700);
                        System.Windows.Forms.Application.DoEvents();
                        wider = view.Tree.Width;
                    }
                }
                catch (Exception e) { failed = e; }
            });
            ui.SetApartmentState(System.Threading.ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
            Assert.InRange(tree, 300, 380);
            Assert.True(findings > 700, "findings " + findings);
            Assert.Equal(tree, wider);                                   // a wider window gives the findings the room
        }

        [Fact]
        public void The_app_shows_an_export_as_a_tree_with_its_findings_and_opens_an_object()
        {
            var folder = CopyFixture();
            OfflineExports.Open(folder);
            var export = OfflineExports.FindOrOpen(folder);
            // a group with more findings than the 8 the app showed before, one of them in network 9
            var item = export.Items.First(i => i.Name == "Conveyor_Ctrl");
            var rows = OfflineGlance.Rows(export);
            rows.Add(new OfflineGlance.Row { Plc = item.Plc, Text = "many: 12", IsHead = true, Why = "Why it matters." });
            for (var n = 1; n <= 12; n++) rows.Add(new OfflineGlance.Row { Plc = item.Plc, Text = "Conveyor_Ctrl, network " + n + ": x", Item = item, Network = n });
            Exception failed = null;
            var ui = new System.Threading.Thread(() =>
            {
                try
                {
                    var opened = new System.Collections.Generic.List<OfflineItem>();
                    var places = new System.Collections.Generic.List<int>();
                    using (var form = new System.Windows.Forms.Form { ClientSize = new System.Drawing.Size(1200, 700) })
                    using (var view = new App.ExportView(export, rows, null, (i, network, line) => { opened.Add(i); places.Add(network); }) { Dock = System.Windows.Forms.DockStyle.Fill })
                    {
                        form.Controls.Add(view);
                        form.CreateControl();
                        Assert.Equal(export.Plcs, view.Tree.Nodes.Cast<System.Windows.Forms.TreeNode>().Select(n => n.Text));
                        System.Collections.Generic.IEnumerable<System.Windows.Forms.TreeNode> All(System.Windows.Forms.TreeNodeCollection nodes) =>
                            nodes.Cast<System.Windows.Forms.TreeNode>().SelectMany(n => new[] { n }.Concat(All(n.Nodes)));
                        Assert.Equal(new[] { "Program blocks", "PLC tags", "PLC data types" }, view.Tree.Nodes[0].Nodes.Cast<System.Windows.Forms.TreeNode>().Select(n => n.Text));
                        var nodes = All(view.Tree.Nodes).ToList();
                        Assert.Equal(export.Items.Count, nodes.Count(n => n.Tag is OfflineItem));      // each object once
                        var ctrl = nodes.Single(n => n.Tag is OfflineItem i && i.Plc == "PLC_Line_A" && i.Name == "Conveyor_Ctrl");
                        Assert.Equal("Conveyors", ctrl.Parent.Text);
                        Assert.Equal("Line A", ctrl.Parent.Parent.Text);
                        Assert.Equal("Program blocks", ctrl.Parent.Parent.Parent.Text);
                        // one closed line per group; opened, the reason first and then every finding (the owner, 2026-12-23)
                        Assert.Equal(rows.Count(r => r.IsHead), view.Findings.Nodes.Count);
                        Assert.All(view.Findings.Nodes.Cast<System.Windows.Forms.TreeNode>(), n => Assert.False(n.IsExpanded));
                        var many = view.Findings.Nodes[view.Findings.Nodes.Count - 1];
                        Assert.Equal(13, many.Nodes.Count);
                        Assert.Equal("Why it matters.", many.Nodes[0].Text);
                        view.OpenFinding(many.Nodes[0]);                                               // the reason opens nothing
                        Assert.Empty(opened);
                        view.OpenFinding(many.Nodes[9]);
                        Assert.Equal(9, Assert.Single(places));
                        opened.Clear();
                        view.OpenItem((OfflineItem)ctrl.Tag);
                        view.OpenItem(export.Items.First(i => i.IsLibraryLink));                       // nothing to open inside a link
                        Assert.Equal("Conveyor_Ctrl", Assert.Single(opened).Name);
                    }
                }
                catch (Exception e) { failed = e; }
            });
            ui.SetApartmentState(System.Threading.ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
        }
#endif

        [Fact]
        public void A_folder_with_dated_exports_of_one_PLC_says_so_and_how_to_compare_two()
        {
            // reviewer, 2026-12-18: technicians keep dated exports side by side; opened together, their blocks were mixed
            var copy = CopyFixture();
            var parent = Path.Combine(workDir, "Exports");
            Directory.CreateDirectory(parent);
            void Dated(string name)
            {
                foreach (var file in Directory.GetFiles(copy, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(parent, name) + file.Substring(copy.Length);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(file, to);
                }
            }
            Dated("Line_A_2026-12-01");
            var one = Error("offline_open", new JsonObject { ["folder"] = parent });                   // one folder too high
            Assert.Contains("give " + Path.Combine(parent, "Line_A_2026-12-01"), one);

            Dated("Line_A_2026-12-18");
            var several = Error("offline_open", new JsonObject { ["folder"] = parent });
            Assert.Contains("holds 2 exports, not one (several of the same PLC: PLC_Line_A)", several);
            Assert.Contains("Line_A_2026-12-01 (PLC_Line_A), Line_A_2026-12-18 (PLC_Line_A)", several);
            Assert.Contains("Nothing was opened", several);
            var older = Path.Combine(parent, "Line_A_2026-12-01");
            var newer = Path.Combine(parent, "Line_A_2026-12-18");
            Assert.Contains("left='" + older + "', right='" + newer + "'", several);

            // what it says to do works
            Replace(Path.Combine(newer, "PLC_Line_A", "Program blocks", "Line A", "Conveyors", "Conveyor_Ctrl_DB.xml"), "<StartValue>100</StartValue>", "<StartValue>120</StartValue>");
            var answer = Call("offline_compare", new JsonObject { ["left"] = older, ["right"] = newer });
            Assert.Equal(1, answer["changed"]!.GetValue<int>());
            Assert.Equal("Conveyor_Ctrl_DB", Assert.Single(answer["changed_objects"]!.AsArray())!["name"]!.GetValue<string>());
        }

        [Fact]
        public void An_address_finds_the_uses_of_its_tag_offline()
        {
            Call("offline_open", new JsonObject { ["folder"] = CopyFixture() });
            JsonNode Find(string operand) => Call("offline_find_references", new JsonObject { ["operand"] = operand, ["plc"] = "PLC_Line_A" })!;
            var byName = Find("\"Conveyor_Run\"")["count"]!.GetValue<int>();
            Assert.True(byName > 0);
            foreach (var address in new[] { "%Q10.0", "A 10.0" })
            {
                var found = Find(address);
                Assert.Equal(byName, found["count"]!.GetValue<int>());
                Assert.Contains("\"Conveyor_Run\" (%Q10.0", found["address"]!.GetValue<string>());
            }
            Assert.True(Find("%Q")["count"]!.GetValue<int>() >= byName);
            Assert.Contains("No tag in the tag tables has the address %I77.7", Find("%I77.7")["address"]!.GetValue<string>());
        }

        [Theory]
        [InlineData("%I11.3", "a structure that starts before it")]        // a structure's size is not in the tag table
        [InlineData("%IB20", "shares bits with it")]
        [InlineData("%IW20", "is the tag \"Word\"")]
        [InlineData("%IW24", "shares bits with it")]                       // the second word of a double word
        [InlineData("%I35.0", "shares bits with it")]                      // inside an LReal
        [InlineData("%M20.0", "No tag")]
        [InlineData("%I9000.0", "only uses of the address itself are counted.")]
        public void An_address_inside_a_bigger_tag_names_that_tag(string address, string said)
        {
            var tags = new Dictionary<string, Viewer.TagAt>
            {
                ["Robot"] = new Viewer.TagAt { Address = "%I10.0", Type = "\"Robot_In\"" },
                ["Word"] = new Viewer.TagAt { Address = "%IW20", Type = "Word" },
                ["Double"] = new Viewer.TagAt { Address = "%ID22", Type = "DWord" },
                ["Long"] = new Viewer.TagAt { Address = "%I30.0", Type = "LReal" },
            };
            var text = Viewer.TagAddress.Of(address, tags).Text();
            Assert.Contains(said, text);
            if (address == "%I9000.0") Assert.EndsWith(said, text);       // no structure from thousands of bytes before
        }

        [Fact]
        public void A_brief_compare_of_many_changes_shows_each_kind_and_says_when_it_looks_like_two_PLCs()
        {
            // two real PLCs, 2026-12-18: 27 of the 30 lines came from one safety block, and no logic, timer or value was shown
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Line_B");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length))!);
                File.Copy(file, right + file.Substring(left.Length));
            }
            string Many(string value) => "FUNCTION \"Many\" : Void\r\nVERSION : 0.1\r\nBEGIN\r\n" + string.Concat(Enumerable.Range(1, 40).Select(i => "  \"Line_Data\".V" + i + " := " + value + i + ";\r\n  // keep " + i + "\r\n")) + "END_FUNCTION\r\n";
            File.WriteAllText(Path.Combine(left, "PLC_Line_A", "Program blocks", "Many.scl"), Many("1"));
            File.WriteAllText(Path.Combine(right, "PLC_Line_A", "Program blocks", "Many.scl"), Many("2"));
            Replace(Path.Combine(right, "PLC_Line_A", "Program blocks", "Line A", "Conveyors", "Conveyor_Ctrl_DB.xml"), "<StartValue>100</StartValue>", "<StartValue>120</StartValue>");
            File.WriteAllText(Path.Combine(right, "PLC_Line_A", "Program blocks", "Zz_New.scl"), "FUNCTION \"Zz_New\" : Void\r\nVERSION : 0.1\r\nBEGIN\r\nEND_FUNCTION\r\n");

            JsonNode Brief() => Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["brief"] = true });
            var brief = Brief();
            var lines = brief["most_important_first"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
            Assert.Equal(new[] { "logic: Many: and 37 more changes", "logic: Zz_New: only on the right (added)", "values: Conveyor_Ctrl_DB: Speed: 100 → 120" }, lines.Skip(3));
            Assert.StartsWith("and 37 more (37 logic)", brief["and_more"]!.GetValue<string>());      // every change is told or counted, once
            Assert.Null(brief["different_plcs"]);

            foreach (var i in Enumerable.Range(0, 40))                                              // now mostly other blocks on each side
            {
                File.WriteAllText(Path.Combine(left, "PLC_Line_A", "Program blocks", "L_" + i + ".scl"), "FUNCTION \"L_" + i + "\" : Void\r\nVERSION : 0.1\r\nBEGIN\r\nEND_FUNCTION\r\n");
                File.WriteAllText(Path.Combine(right, "PLC_Line_A", "Program blocks", "R_" + i + ".scl"), "FUNCTION \"R_" + i + "\" : Void\r\nVERSION : 0.1\r\nBEGIN\r\nEND_FUNCTION\r\n");
            }
            Call("offline_open", new JsonObject { ["folder"] = left });
            Call("offline_open", new JsonObject { ["folder"] = right });
            brief = Brief();
            lines = brief["most_important_first"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
            Assert.Equal(30, lines.Count);
            Assert.Equal("values: Conveyor_Ctrl_DB: Speed: 100 → 120", lines.Last());                  // not pushed out by 80 added and removed blocks
            Assert.Contains("looks like two different PLCs", brief["different_plcs"]!.GetValue<string>());
        }

        [Fact]
        public void STL_networks_are_read_offline_as_code_lines_numbered_as_the_search_and_the_compare_count_them()
        {
            // real exports, 2026-12-18: 41 networks with STL came as 385 KB of SimaticML, which nothing offline can edit
            var folder = CopyFixture();
            File.Copy(Path.Combine(Fixture, "..", "Stl", "Lamp_Logic.xml"), Path.Combine(folder, "PLC_Line_A", "Program blocks", "Lamp_Logic.xml"));
            Call("offline_open", new JsonObject { ["folder"] = folder });
            var networks = Call("offline_read_networks", new JsonObject { ["name"] = "Lamp_Logic", ["from"] = 1, ["to"] = 2 })["networks"]!.AsArray();
            string[] Lines(int i) => networks[i]!["lines"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Equal(new[] { "1: A \"Conveyor_Run\"", "2: AN \"Lamp_Fault\"", "3: = \"Belt_Lamp\"" }, Lines(0));
            Assert.Equal(new[] { "1: O \"Lamp_Fault\"", "2: O \"Lamp_Test\"", "3: = \"Fault_Lamp\"" }, Lines(1));
            Assert.All(networks, n => Assert.Null(n!["xml"]));
            var use = Call("offline_find_references", new JsonObject { ["operand"] = "Fault_Lamp" })["usages"]!.AsArray().Single(u => u!["block"]!.GetValue<string>() == "Lamp_Logic");
            Assert.StartsWith("network 2, line 3", use!["where"]!.GetValue<string>().ToLowerInvariant());
            Assert.NotNull(Call("offline_read_networks", new JsonObject { ["name"] = "Conveyor_Ctrl", ["from"] = 1 })["networks"]![0]!["xml"]);   // FBD stays as it was
        }

        [Fact]
        public void A_compare_says_first_whether_the_safety_program_changed_and_in_which_blocks()
        {
            // reviewer, 2026-12-18: what a technician checks first after a change
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Line_Export_After");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length))!);
                File.Copy(file, right + file.Substring(left.Length));
            }
            string Blocks(string side) => Path.Combine(side, "PLC_Line_A", "Program blocks");
            Replace(Path.Combine(Blocks(right), "Line A", "Conveyors", "Conveyor_Ctrl_DB.xml"), "<StartValue>100</StartValue>", "<StartValue>120</StartValue>");
            JsonNode Compare(bool brief) => Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["brief"] = brief });
            foreach (var brief in new[] { false, true })
            {
                var answer = Compare(brief);
                Assert.StartsWith("not changed: all 3 safety blocks and F-DBs in the exports hold the same code and values on both sides", answer["safety_program"]!.GetValue<string>());
                Assert.Equal(new[] { "left", "right", "safety_program" }, answer.AsObject().Take(3).Select(p => p.Key));      // first after what was compared
            }
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "F_Stop.xml"), Path.Combine(Blocks(right), "Safety", "F_Stop.xml"));
            File.Delete(Path.Combine(Blocks(right), "Safety", "F_Guard_Data.xml"));
            Call("offline_open", new JsonObject { ["folder"] = right });
            Assert.StartsWith("CHANGED. 1 only on the right (added): F_Stop; 1 only on the left (removed): F_Guard_Data.", Compare(true)["safety_program"]!.GetValue<string>());
        }

        [Fact]
        public void A_compare_says_it_cannot_see_the_DBs_under_System_blocks_instead_of_not_changed()
        {
            // reviewer, 2026-12-21: two exports that differ only in an F-I/O DB's parameters compared as "not changed"; the DB is under System
            // blocks, which an export does not hold. Made up as in the real export (Line1, V20): an ACK_GL instance DB and an F-I/O DB's QBAD.
            var left = CopyFixture();
            var stop = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "F_Stop.xml"))
                .Replace("<Instance Scope=\"LocalVariable\" UId=\"23\"><Component Name=\"Ack1\" /></Instance>",
                         "<Instance Scope=\"GlobalVariable\" UId=\"23\"><Component Name=\"ACK_GL_DB\" /></Instance>")
                .Replace("<Symbol><Component Name=\"EStop_Channel\" /></Symbol>", "<Symbol><Component Name=\"F00010_F-DI_1\" /><Component Name=\"QBAD\" /></Symbol>");
            File.WriteAllText(Path.Combine(left, "PLC_Line_A", "Program blocks", "Safety", "F_Stop.xml"), stop);
            var right = Path.Combine(workDir, "Line_Export_Same");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length))!);
                File.Copy(file, right + file.Substring(left.Length));
            }
            foreach (var brief in new[] { false, true })
            {
                var program = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["brief"] = brief })["safety_program"]!.GetValue<string>();
                Assert.StartsWith("not changed: all 4 safety blocks and F-DBs in the exports hold the same code and values on both sides. Not seen by this compare: " +
                                  "3 DBs the safety blocks use that the exports do not hold (ACK_GL_DB, Belt_Calc_DB, F00010_F-DI_1).", program);
                Assert.Contains(Safety.SystemBlocks + ", and an export does not hold them: a change to them", program);      // the online words too
                Assert.Contains(". Compared by content: an export holds no safety signature", program);
            }
            // the shift report keeps it: it cuts only the paragraph on signatures
            var report = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["brief"] = true, ["format"] = "markdown" })["markdown"]!.GetValue<string>();
            Assert.Contains("\n**No change found.** Safety program: no change found. Check the F-signature in TIA Portal.\n\n*Not compared: 3 DBs that TIA Portal makes itself, such as the F-I/O DBs.*\n", report);
            Assert.DoesNotContain("| What |", report);                        // no empty table
            Assert.DoesNotContain("TIA Portal..", report);                    // the shift report ended the sentence twice (Project A, 2026-12-21)
        }

        [Fact]
        public void A_network_XML_read_offline_is_laid_out_as_tia_read_networks_gives_it()
        {
            // the same block online and offline (2026-12-17): offline kept the file's indentation, online re-indents
            var folder = CopyFixture();
            Call("offline_open", new JsonObject { ["folder"] = folder });
            var file = Path.Combine(folder, "PLC_Line_A", "Program blocks", "Line A", "Conveyors", "Conveyor_Ctrl.xml");
            var unit = System.Xml.Linq.XDocument.Parse(File.ReadAllText(file)).Descendants().First(e => e.Name.LocalName == "SW.Blocks.CompileUnit");
            var page = Call("offline_read_networks", new JsonObject { ["name"] = "Conveyor_Ctrl", ["from"] = 1, ["to"] = 1 });
            Assert.Equal(unit.ToString(), page["networks"]![0]!["xml"]!.GetValue<string>());
        }

        [Fact]
        public void DB_start_values_that_differ_are_listed_by_DB_with_the_value_on_each_side()
        {
            // reviewer, 2026-12-17: on mirror lines the code is the same and the DB start values differ
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Line_Export_Values");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                File.Copy(file, right + file.Substring(left.Length));
            }
            var blocks = Path.Combine(right, "PLC_Line_A", "Program blocks");
            var instance = Path.Combine(blocks, "Line A", "Conveyors", "Conveyor_Ctrl_DB.xml");
            Replace(instance, "<StartValue>100</StartValue>", "<StartValue>120</StartValue>");                      // an instance DB parameter
            Replace(instance, "<StartValue>50</StartValue>", "");                                                    // back to the type's default
            Replace(Path.Combine(blocks, "Line_Data.xml"), "<Member Name=\"cycleCount\" Datatype=\"DInt\" Remanence=\"Retain\" />",
                    "<Member Name=\"cycleCount\" Datatype=\"DInt\" Remanence=\"Retain\"><StartValue>5</StartValue></Member>");   // a global DB without values of its own

            var all = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            string[] Lines(string db) => all["start_value_changes"]![db]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Equal(new[] { "LIMIT: 50 → (its type's default)", "Speed: 100 → 120" }, Lines("Conveyor_Ctrl_DB"));
            Assert.Equal(new[] { "cycleCount: (its type's default) → 5", "the left DB has no start values of its own: every member starts with its type's default" },
                Lines("Line_Data"));
            Assert.Equal(2, all["start_value_changes"]!.AsObject().Count);
        }

        [Fact]
        public void FBD_changes_are_named_in_words_the_box_the_pin_and_the_operand_before_and_after()
        {
            // reviewer, 2026-12-17: "the drawing changed (a contact, a negation or a connection)" left the technician to find it
            var left = CopyFixture();
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"), Path.Combine(left, "PLC_Line_A", "Program blocks", "Door_Logic.xml"));
            var right = Path.Combine(workDir, "Line_Export_Fbd");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                File.Copy(file, right + file.Substring(left.Length));
            }
            var door = Path.Combine(right, "PLC_Line_A", "Program blocks", "Door_Logic.xml");
            Replace(door, "<Component Name=\"Guard_Ok\" />", "<Component Name=\"Guard_Locked\" />");                       // an AND input
            Replace(door, "<Part Name=\"O\" UId=\"26\">", "<Part Name=\"O\" UId=\"26\"><Negated Name=\"in2\" />");         // a negation
            Replace(door, "<ConstantValue>T#2S</ConstantValue>", "<ConstantValue>T#3S</ConstantValue>");                   // a timer's time

            var one = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["name"] = "Door_Logic" });
            Assert.Equal(new[]
            {
                "network 1: AND in2: \"Guard_Ok\" → \"Guard_Locked\"",
                "network 1: OR: negation added on in2",
                "network 2: TON PT: T#2S → T#3S",
            }, one["differences"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray());
        }

        [Fact]
        public void With_code_only_comment_and_blank_line_changes_of_SCL_and_STL_are_left_out()
        {
            // reviewer, 2026-12-17: a technician wants to see logic changes first
            var left = CopyFixture();
            File.Copy(Path.Combine(Fixture, "..", "Stl", "Lamp_Logic.xml"), Path.Combine(left, "PLC_Line_A", "Program blocks", "Lamp_Logic.xml"));
            var right = Path.Combine(workDir, "Line_Export_Comments");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                File.Copy(file, right + file.Substring(left.Length));
            }
            var blocks = Path.Combine(right, "PLC_Line_A", "Program blocks");
            var scl = Path.Combine(blocks, "Diagnostics", "Line_Diag.scl");
            Replace(scl, "// made-up diagnostics for the offline tests", "// made-up diagnostics (* reworded *)\n\n");   // a comment and two blank lines
            Replace(scl, "\"Lamp_Fault\" := NOT #running;", "\"Lamp_Fault\" := NOT #running; // the lamp");               // a comment after code
            Replace(scl, ".cycleCount + 1;", ".cycleCount + 2;");                                                        // and one logic change
            Replace(Path.Combine(blocks, "Lamp_Logic.xml"), "<StlToken Text=\"O\" /><Access Scope=\"GlobalVariable\"><Symbol><Component Name=\"Lamp_Test\" />",
                    "<StlToken Text=\"O\" /><LineComment><Text>lamp test button</Text></LineComment><Access Scope=\"GlobalVariable\"><Symbol><Component Name=\"Lamp_Test\" />");  // STL: a comment only

            JsonNode Compare(bool codeOnly, string? name = null)
            {
                var args = new JsonObject { ["left"] = left, ["right"] = right, ["code_only"] = codeOnly };
                if (name != null) args["name"] = name;
                return Call("offline_compare", args)!;
            }
            string[] Lines(JsonNode n) => n["differences"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();

            Assert.Equal(new[] { "line 19 / 21: \"Lamp_Fault\" := NOT #running; → \"Lamp_Fault\" := NOT #running; // the lamp", },
                Lines(Compare(false, "Line_Diag")).Where(l => l.Contains("Lamp_Fault")).ToArray());                  // without: every line
            Assert.Equal(new[] { "line 17 / 19: \"Line_Data\".cycleCount := \"Line_Data\".cycleCount + 1; → \"Line_Data\".cycleCount := \"Line_Data\".cycleCount + 2;",
                                 "comments or blank lines differ (left out: code_only)" }, Lines(Compare(true, "Line_Diag")));
            Assert.Equal(new[] { "comments or blank lines differ: network 2" }, Lines(Compare(true, "Lamp_Logic")));

            var all = Compare(true);
            Assert.Contains("comment", all["code_only"]!.GetValue<string>());
            Assert.Contains(all["changed_objects"]!.AsArray(), c => c!["name"]!.GetValue<string>() == "Line_Diag" && c["summary"]!.GetValue<string>() == "1 line of code differs");
            Assert.Contains("Lamp_Logic", all["texts_only_objects"]!.AsArray().Select(t => t!.GetValue<string>()));
            Assert.DoesNotContain(Compare(false)["changed_objects"]!.AsArray(), c => c!["name"]!.GetValue<string>() == "Line_Diag" && c["summary"]!.GetValue<string>() == "1 line of code differs");
        }

        [Fact]
        public void Where_a_tag_is_used_on_two_lines_is_shown_side_by_side_with_the_use_one_line_misses()
        {
            // reviewer, 2026-12-17: "is this signal used the same way on both lines?"; a missing interlock must stand out
            var export = CopyFixture();
            var lineB = Path.Combine(export, "PLC_Line_B");
            foreach (var file in Directory.GetFiles(Path.Combine(export, "PLC_Line_A"), "*", SearchOption.AllDirectories))
            {
                var to = lineB + file.Substring(Path.Combine(export, "PLC_Line_A").Length);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(file, to);
            }
            Replace(Path.Combine(lineB, "Program blocks", "Diagnostics", "Line_Diag.scl"), "IF #running AND NOT #Reset THEN", "IF #running AND NOT #Reset AND \"Conveyor_Run\" THEN");
            Call("offline_open", new JsonObject { ["folder"] = export });

            var same = Call("offline_find_references", new JsonObject { ["operand"] = "Lamp_Fault", ["plc"] = "PLC_Line_A", ["other_plc"] = "PLC_Line_B" });
            Assert.StartsWith("used the same way on both sides: ", same["result"]!.GetValue<string>());
            Assert.Empty(same["blocks_that_differ"]!.AsArray());

            var two = Call("offline_find_references", new JsonObject { ["operand"] = "Conveyor_Run", ["other_plc"] = "PLC_Line_B" });
            Assert.EndsWith("/PLC_Line_A", two["left"]!.GetValue<string>());       // the other PLC of the two
            Assert.Equal("1 use differs in 1 block: 0 only on the left, 1 only on the right; 1 on both", two["result"]!.GetValue<string>());
            var block = two["blocks_that_differ"]!.AsArray().Single()!;
            Assert.Equal("Line_Diag", block["block"]!.GetValue<string>());
            Assert.Equal(1, block["on_both"]!.GetValue<int>());
            var only = block["only_right"]!.AsArray().Single()!.GetValue<string>();
            Assert.StartsWith("line 16: \"Conveyor_Run\" R", only);
            Assert.Null(block["only_left"]);

            // the other way round, and a second export instead of a second PLC
            var other = Path.Combine(workDir, "Line_Export_B");
            foreach (var file in Directory.GetFiles(lineB, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(other, "PLC_Line_A") + file.Substring(lineB.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(to));
                File.Copy(file, to);
            }
            var exports = Call("offline_find_references", new JsonObject { ["operand"] = "Conveyor_Run", ["export"] = other, ["other_export"] = export, ["other_plc"] = "PLC_Line_A" });
            Assert.Equal("1 use differs in 1 block: 1 only on the left, 0 only on the right; 1 on both", exports["result"]!.GetValue<string>());
        }

        [Fact]
        public void The_apps_compare_of_two_export_folders_lists_each_object_that_differs_with_both_files()
        {
            // reviewer, 2026-12-17: Compare two export folders in the app; a double-click opens both files side by side
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Line_Export_App");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                File.Copy(file, right + file.Substring(left.Length));
            }
            var blocks = Path.Combine(right, "PLC_Line_A", "Program blocks");
            Replace(Path.Combine(blocks, "Diagnostics", "Line_Diag.scl"), ".cycleCount + 1;", ".cycleCount + 2;");
            File.Delete(Path.Combine(blocks, "Safety", "F_Guard_Data.xml"));
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"), Path.Combine(blocks, "Door_Logic.xml"));

            var objects = new System.Collections.Generic.List<TiaMcpBridge.Offline.OfflineCompare.Row>();
            var answer = TiaMcpBridge.Offline.OfflineCompare.Compare(left, right, null, null, null, null, objects: objects);
            Assert.Equal((int)answer["changed"] + (int)answer["texts_only"] + (int)answer["only_left"] + (int)answer["only_right"], objects.Count);
            var diag = Assert.Single(objects, o => o.Name == "Line_Diag");
            Assert.Equal("changed", diag.State);
            Assert.Equal("1 line differs", diag.Summary);
            Assert.StartsWith("line ", diag.Shown);                                       // the line itself, not only their number
            Assert.True(File.Exists(diag.Left!.FullPath) && File.Exists(diag.Right!.FullPath));
            Assert.StartsWith(right, diag.Right.FullPath);
            var gone = Assert.Single(objects, o => o.Name == "F_Guard_Data");
            Assert.Equal("only left", gone.State);
            Assert.True(gone.Safety);
            Assert.Null(gone.Right);
            Assert.Equal("only right", Assert.Single(objects, o => o.Name == "Door_Logic").State);
        }

        [Fact]
        public void Safety_boxes_are_named_in_words_and_each_line_says_it_is_a_safety_block()
        {
            // reviewer, 2026-12-17: F_FBD uses its own boxes (ESTOP1, ACK_GL, TWO_HAND ...)
            var left = CopyFixture();
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "F_Stop.xml"), Path.Combine(left, "PLC_Line_A", "Program blocks", "Safety", "F_Stop.xml"));
            var right = Path.Combine(workDir, "Line_Export_FStop");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                File.Copy(file, right + file.Substring(left.Length));
            }
            var stop = Path.Combine(right, "PLC_Line_A", "Program blocks", "Safety", "F_Stop.xml");
            Replace(stop, "<Component Name=\"Ack_Button\" />", "<Component Name=\"Ack_Key\" />");          // ESTOP1 ACK
            Replace(stop, "<ConstantValue>T#0S</ConstantValue>", "<ConstantValue>T#2S</ConstantValue>");  // ESTOP1 TIME_DEL
            Replace(stop, "<Wire UId=\"34\"><NameCon UId=\"26\" Name=\"Q\" /><IdentCon UId=\"25\" /></Wire>",
                    "<Wire UId=\"34\"><NameCon UId=\"26\" Name=\"Q\" /><IdentCon UId=\"25\" /></Wire><Wire UId=\"35\"><NameCon UId=\"26\" Name=\"Q_DELAY\" /><IdentCon UId=\"21\" /></Wire>");  // an output wired
            Replace(stop, "<ConstantValue>T#500MS</ConstantValue>", "<ConstantValue>T#400MS</ConstantValue>"); // TWO_HAND DISTIME

            var one = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["name"] = "F_Stop" });
            Assert.Equal(new[]
            {
                "safety block, network 1: ESTOP1 ACK: \"Ack_Button\" → \"Ack_Key\"",
                "safety block, network 1: ESTOP1 TIME_DEL: T#0S → T#2S",
                "safety block, network 1: ESTOP1 Q_DELAY: not connected → \"EStop_Channel\"",
                "safety block, network 3: TWO_HAND DISTIME: T#500MS → T#400MS",
            }, one["differences"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray());
            Assert.NotNull(one["safety"]);
        }

        [Fact]
        public void The_instances_of_one_block_are_listed_with_the_start_values_that_differ_from_the_most_common()
        {
            // reviewer, 2026-12-17: 15 bypass instances of one library FB; the odd one out must stand out
            var export = CopyFixture();
            var folder = Path.Combine(export, "PLC_Line_A", "Program blocks", "Line A", "Conveyors");
            var original = File.ReadAllText(Path.Combine(folder, "Conveyor_Ctrl_DB.xml"));
            for (var n = 2; n <= 5; n++)
            {
                var text = original.Replace("<Name>Conveyor_Ctrl_DB</Name>", "<Name>Conveyor_Ctrl_DB" + n + "</Name>").Replace("<Number>121</Number>", "<Number>" + (120 + n) + "</Number>");
                if (n == 4) text = text.Replace("<StartValue>100</StartValue>", "<StartValue>120</StartValue>").Replace("<StartValue>50</StartValue>", "");
                if (n == 5) text = text.Replace("<StartValue>100</StartValue>", "<StartValue>90</StartValue>");
                File.WriteAllText(Path.Combine(folder, "Conveyor_Ctrl_DB" + n + ".xml"), text);
            }
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_instances", new JsonObject { ["name"] = "Conveyor_Ctrl" });
            Assert.Equal(5, answer["instance_dbs"]!.GetValue<int>());
            Assert.StartsWith("2 of 5 instance DBs differ from the most common values in 2 members", answer["result"]!.GetValue<string>());
            Assert.Equal("100 in 3 of 5", answer["most_common"]!["Speed"]!.GetValue<string>());
            var odd = answer["instances_that_differ"]!.AsArray();
            Assert.Equal("Conveyor_Ctrl_DB5", odd[0]!["db"]!.GetValue<string>());                  // one difference: first
            Assert.Equal(new[] { "Speed: 90 (most: 100)" }, odd[0]!["differs"]!.AsArray().Select(d => d!.GetValue<string>()).ToArray());
            Assert.Equal(new[] { "LIMIT: (the block's default) (most: 50)", "Speed: 120 (most: 100)" },
                odd[1]!["differs"]!.AsArray().Select(d => d!.GetValue<string>()).ToArray());
            Assert.Equal(3, answer["with_the_most_common_values"]!.AsArray().Count);

            var none = Call("offline_instances", new JsonObject { ["name"] = "Belt_Calc" });
            Assert.Equal(0, none["instance_dbs"]!.GetValue<int>());
        }

        [Fact]
        public void A_box_swapped_for_another_is_one_line_with_the_same_or_a_new_element_id()
        {
            // a real export: "AND removed, OR added, assignment in: AND out → OR out" for one swapped box (2026-12-18)
            var left = CopyFixture();
            var door = Path.Combine(left, "PLC_Line_A", "Program blocks", "Door_Logic.xml");
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"), door);
            string[] Compare(Func<string, string> change)
            {
                var right = Path.Combine(workDir, "Line_Export_Swap" + Guid.NewGuid().ToString("N").Substring(0, 6));
                foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                    File.Copy(file, right + file.Substring(left.Length));
                }
                var target = right + door.Substring(left.Length);
                File.WriteAllText(target, change(File.ReadAllText(target)));
                return Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["name"] = "Door_Logic" })["differences"]!
                    .AsArray().Select(l => l!.GetValue<string>()).ToArray();
            }
            // the same element ID
            Assert.Equal(new[] { "network 1: OR → AND (2nd) (inputs unchanged)" },
                Compare(x => x.Replace("<Part Name=\"O\" UId=\"26\">", "<Part Name=\"A\" UId=\"26\">")));
            // a new element ID, as TIA Portal may give a new box: only network 1 is touched
            Assert.Equal(new[] { "network 1: OR → AND (2nd) (inputs unchanged)" },
                Compare(x =>
                {
                    var cut = x.IndexOf("CompileUnit ID=\"2\"", StringComparison.Ordinal);
                    return x.Substring(0, cut).Replace("<Part Name=\"O\" UId=\"26\">", "<Part Name=\"A\" UId=\"28\">").Replace("UId=\"26\" Name=", "UId=\"28\" Name=") + x.Substring(cut);
                }));
            // a box swapped and an input changed
            Assert.Equal(new[] { "network 1: OR → AND (2nd)", "network 1: AND (2nd) in2: \"Manual\" → \"Manual_Key\"" },
                Compare(x => x.Replace("<Part Name=\"O\" UId=\"26\">", "<Part Name=\"A\" UId=\"26\">").Replace("<Component Name=\"Manual\" />", "<Component Name=\"Manual_Key\" />")));
        }

        [Fact]
        public void Operands_written_in_more_than_one_place_are_listed_with_the_places_set_reset_pairs_left_out()
        {
            // reviewer, 2026-12-17: an output assigned in two networks or two blocks, so the last one wins
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            var door = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"));
            string Block(string name, int number, Func<string, string> change) =>
                change(door.Replace("<Name>Door_Logic</Name>", "<Name>" + name + "</Name>").Replace("<Number>410</Number>", "<Number>" + number + "</Number>"));
            File.WriteAllText(Path.Combine(blocks, "Door_Logic.xml"), door);                         // Release (network 1), Released_Delayed (network 2)
            File.WriteAllText(Path.Combine(blocks, "Door_Logic_B.xml"), Block("Door_Logic_B", 411, x => x
                .Replace("<Part Name=\"Coil\" UId=\"27\" />", "<Part Name=\"SCoil\" UId=\"27\" />")     // Release set here
                .Replace("<Component Name=\"Released_Delayed\" />", "<Component Name=\"Latch\" />")
                .Replace("<Part Name=\"Coil\" UId=\"26\" />", "<Part Name=\"SCoil\" UId=\"26\" />")));  // Latch set here ...
            File.WriteAllText(Path.Combine(blocks, "Door_Logic_C.xml"), Block("Door_Logic_C", 412, x => x
                .Replace("<Component Name=\"Release\" />", "<Component Name=\"Other_Out\" />")
                .Replace("<Component Name=\"Released_Delayed\" />", "<Component Name=\"Latch\" />")
                .Replace("<Part Name=\"Coil\" UId=\"26\" />", "<Part Name=\"RCoil\" UId=\"26\" />")));  // ... and reset here: a pair
            File.WriteAllText(Path.Combine(blocks, "Door_Logic_D.xml"), Block("Door_Logic_D", 413, x => x));   // the same two coils again
            Replace(Path.Combine(blocks, "Diagnostics", "Line_Diag.scl"), "\"Lamp_Fault\" := NOT #running;",
                    "IF #running THEN \"Lamp_Fault\" := FALSE; ELSE \"Lamp_Fault\" := TRUE; END_IF;");     // IF/ELSE in one SCL block: one place
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "written_twice" });
            var rows = answer["written_twice"]!.AsArray();
            string[] Places(string operand) => rows.Single(r => r!["operand"]!.GetValue<string>() == operand)!["places"]!.AsArray().Select(p => p!.GetValue<string>()).ToArray();
            Assert.Equal(new[] { "\"Release\"", "\"Released_Delayed\"" }, rows.Select(r => r!["operand"]!.GetValue<string>()).ToArray());
            Assert.Equal(new[] { "Door_Logic, network 1 (Coil)", "Door_Logic_B, network 1 (Set coil)", "Door_Logic_D, network 1 (Coil)" }, Places("\"Release\""));
            Assert.StartsWith("assigned in 2 places and also set or reset", rows[0]!["note"]!.GetValue<string>());
            Assert.Equal(new[] { "Door_Logic, network 2 (Coil)", "Door_Logic_D, network 2 (Coil)" }, Places("\"Released_Delayed\""));
            Assert.StartsWith("2 operands are written in more than one place", answer["result"]!.GetValue<string>());
            Assert.Contains("HMI", answer["not_counted"]!.GetValue<string>());
        }

        [Fact]
        public void Copies_in_step_actions_and_elements_chosen_by_a_variable_are_counted_apart_not_listed()
        {
            // a real PLC, 2026-12-18: 44 rows, 16 of them an array element chosen by a variable ("DB".FG[#idx].x) and 7 a step
            // action copying data ("A".x := "B".y); neither is one bit written twice
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            var sequence = File.ReadAllText(Path.Combine(blocks, "Line A", "Lift_Sequence.xml"))
                .Replace("<Token Text=\"&quot;Lamp_Ready&quot;\" />",
                         "<Token Text=\"&quot;Line_Data&quot;.handover\" /><Token Text=\":=\" /><Token Text=\"&quot;Line_Data&quot;.incoming\" />");
            File.WriteAllText(Path.Combine(blocks, "Line A", "Lift_Sequence.xml"), sequence);
            File.WriteAllText(Path.Combine(blocks, "Line A", "Lift_Sequence_B.xml"),
                sequence.Replace("<Name>Lift_Sequence</Name>", "<Name>Lift_Sequence_B</Name>").Replace("<Number>200</Number>", "<Number>201</Number>"));
            var diag = File.ReadAllText(Path.Combine(blocks, "Diagnostics", "Line_Diag.scl")).Replace("\"Lamp_Fault\" := NOT #running;", "\"Line_Data\".fault[#Reset] := #running;");
            File.WriteAllText(Path.Combine(blocks, "Diagnostics", "Line_Diag.scl"), diag);
            File.WriteAllText(Path.Combine(blocks, "Diagnostics", "Line_Diag_B.scl"), diag.Replace("FUNCTION \"Line_Diag\"", "FUNCTION \"Line_Diag_B\""));
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "written_twice" });
            string[] Operands(JsonNode a) => a["written_twice"]!.AsArray().Select(r => r!["operand"]!.GetValue<string>()).ToArray();
            Assert.DoesNotContain("\"Line_Data\".handover", Operands(answer));
            Assert.DoesNotContain("\"Line_Data\".fault[#Reset]", Operands(answer));
            Assert.StartsWith("1 operand is written at a place in an array that a variable chooses", answer["indexed_left_out"]!.GetValue<string>());
            Assert.NotNull(answer["values_left_out"]);
            var all = Call("offline_check", new JsonObject { ["what"] = "written_twice", ["include_values"] = true });
            Assert.Contains("\"Line_Data\".handover", Operands(all));
            Assert.Contains("\"Line_Data\".fault[#Reset]", Operands(all));
        }

        [Fact]
        public void Timers_and_limits_are_listed_per_block_and_side_by_side_for_two_lines()
        {
            // reviewer, 2026-12-18: every timer preset and compared constant per block, so an odd value on a mirror line stands out
            var left = CopyFixture();
            var blocks = Path.Combine(left, "PLC_Line_A", "Program blocks");
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"), Path.Combine(blocks, "Door_Logic.xml"));      // TON PT T#2S
            Replace(Path.Combine(blocks, "Diagnostics", "Line_Diag.scl"), "IF #running AND NOT #Reset THEN", "IF #running AND NOT #Reset AND \"Line_Data\".cycleCount < 1000 THEN");
            var graph = Path.Combine(blocks, "Line A", "Lift_Sequence.xml");
            var text = File.ReadAllText(graph);
            var at = text.IndexOf("MaximumStepTime=\"T#10S\"", StringComparison.Ordinal);
            File.WriteAllText(graph, text.Substring(0, at) + "MaximumStepTime=\"T#25S\"" + text.Substring(at + "MaximumStepTime=\"T#10S\"".Length));
            var right = Path.Combine(workDir, "Line_Export_Mirror");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                File.Copy(file, right + file.Substring(left.Length));
            }
            Replace(Path.Combine(right, "PLC_Line_A", "Program blocks", "Door_Logic.xml"), "<ConstantValue>T#2S</ConstantValue>", "<ConstantValue>T#20S</ConstantValue>");
            Call("offline_open", new JsonObject { ["folder"] = left });

            var one = Call("offline_check", new JsonObject { ["export"] = left, ["what"] = "timers_and_limits" });
            string[] Lines(string block) => one["by_block"]![block]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Equal(new[] { "network 2: TON PT = T#2S" }, Lines("Door_Logic"));
            Assert.Equal(new[] { "line 16: \"Line_Data\".cycleCount < 1000" }, Lines("Line_Diag"));
            Assert.Contains(Lines("Lift_Sequence"), l => l.EndsWith(": supervision time T#25S", StringComparison.Ordinal));
            Assert.DoesNotContain(Lines("Lift_Sequence"), l => l.Contains("T#10S") || l.Contains("T#7S"));   // TIA Portal's defaults

            var two = Call("offline_check", new JsonObject { ["export"] = left, ["what"] = "timers_and_limits", ["other_export"] = right });
            Assert.Equal(new[] { "Door_Logic, network 2: TON PT = T#2S  |  PT = T#20S" }, two["differ"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray());
            Assert.StartsWith("1 differ, ", two["result"]!.GetValue<string>());
        }

        [Fact]
        public void Graph_sequences_are_checked_for_steps_and_transitions_that_cannot_work()
        {
            // reviewer, 2026-12-18: steps no transition leads to, steps with no way out, transitions always true or always false,
            // steps with no actions; supervision messages are not in an export and the answer says so
            var export = CopyFixture();
            var graph = Path.Combine(export, "PLC_Line_A", "Program blocks", "Line A", "Lift_Sequence.xml");
            var text = File.ReadAllText(graph);
            string Transition(int number, Func<string, string> change)
            {
                var at = text.IndexOf("<Transition IsMissing=\"false\" Name=", StringComparison.Ordinal);
                while (!text.Substring(at, 120).Contains("Number=\"" + number + "\"")) at = text.IndexOf("<Transition IsMissing=\"false\" Name=", at + 1, StringComparison.Ordinal);
                var end = text.IndexOf("</Transition>", at, StringComparison.Ordinal);
                return text.Substring(0, at) + change(text.Substring(at, end - at)) + text.Substring(end);
            }
            text = Transition(1, t => System.Text.RegularExpressions.Regex.Replace(t, @"<Symbol>\s*<Component Name=""Start"" />\s*</Symbol>", "<Constant><ConstantValue>FALSE</ConstantValue></Constant>")
                                       .Replace("Scope=\"GlobalVariable\"", "Scope=\"LiteralConstant\""));             // never true
            text = Transition(2, t => System.Text.RegularExpressions.Regex.Replace(t, @"<NameCon UId=""22"" Name=""out"" />(\s*)<NameCon UId=""23"" Name=""in"" />",
                                                                                 "<Powerrail />$1<NameCon UId=\"23\" Name=\"in\" />"));   // always true
            var lastStep = text.LastIndexOf("</Step>", StringComparison.Ordinal) + "</Step>".Length;
            text = text.Insert(lastStep, "\r\n        <Step Number=\"99\" Init=\"false\" Name=\"Orphan\" MaximumStepTime=\"T#10S\" WarningTime=\"T#7S\"><Actions /><Supervisions /><Interlocks /></Step>");
            File.WriteAllText(graph, text);
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "graph" });
            var lines = answer["by_block"]!["Lift_Sequence"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Contains(lines, l => l.StartsWith("step 99 'Orphan': no transition leads to it", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("step 99 'Orphan': no transition after it", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("transition T1 'Start_Fill': a contact on a constant that is false", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("transition T2 'Start_Drain': the power rail is wired straight to it", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("steps with no actions", StringComparison.Ordinal) && l.EndsWith("99", StringComparison.Ordinal));
            Assert.DoesNotContain(lines, l => l.StartsWith("step 1 ", StringComparison.Ordinal));                        // the initial step
            Assert.Contains("supervision with no message", answer["not_checked"]!.GetValue<string>());

            // the power rail on an inverted transition is never true, not always (2026-12-29)
            File.WriteAllText(graph, Transition(2, t => System.Text.RegularExpressions.Regex.Replace(t, @"<Part Name=""TrCoil"" UId=""(\d+)"" />", "<Part Name=\"TrCoil\" UId=\"$1\"><Negated Name=\"in\" /></Part>")));
            Call("offline_open", new JsonObject { ["folder"] = export });
            lines = Call("offline_check", new JsonObject { ["what"] = "graph" })["by_block"]!["Lift_Sequence"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Contains(lines, l => l.StartsWith("transition T2 'Start_Drain': the power rail is wired to its inverted input: never true", StringComparison.Ordinal));
        }

        [Fact]
        public void The_one_of_several_blocks_built_alike_that_differs_is_named()
        {
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            string Tag(int uid, params string[] path) => "<Access Scope=\"GlobalVariable\" UId=\"" + uid + "\"><Symbol>" + string.Concat(path.Select(c => "<Component Name=\"" + c + "\" />")) + "</Symbol></Access>";
            for (var i = 1; i <= 4; i++)
            {
                var own = "010XV0" + i;
                File.WriteAllText(Path.Combine(blocks, own + "_Call.xml"),
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks.FC ID=\"0\"><AttributeList><Name>" + own + "_Call</Name><Number>" + (600 + i) + "</Number><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList><ObjectList>" +
                    "<SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v4\"><Parts>" +
                    Tag(21, i == 3 ? "Door_Open" : "Guard_Closed") + Tag(22, own + "_S1") + Tag(23, own + "_Y1") +
                    "<Call UId=\"50\"><CallInfo Name=\"Valve_Box\" BlockType=\"FC\"><Parameter Name=\"Guard\" Section=\"Input\" Type=\"Bool\" /><Parameter Name=\"Sensor\" Section=\"Input\" Type=\"Bool\" /><Parameter Name=\"Valve\" Section=\"Output\" Type=\"Bool\" /></CallInfo></Call></Parts><Wires>" +
                    "<Wire UId=\"60\"><IdentCon UId=\"21\" /><NameCon UId=\"50\" Name=\"Guard\" /></Wire><Wire UId=\"61\"><IdentCon UId=\"22\" /><NameCon UId=\"50\" Name=\"Sensor\" /></Wire><Wire UId=\"62\"><NameCon UId=\"50\" Name=\"Valve\" /><IdentCon UId=\"23\" /></Wire>" +
                    "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FC></Document>");
            }
            Call("offline_open", new JsonObject { ["folder"] = export });
            var answer = Call("offline_check", new JsonObject { ["what"] = "built_alike" });
            const string line = "010XV03_Call, network 1: \"Valve_Box\".Guard: \"Door_Open\" here; the others \"Guard_Closed\" (1 of 4 built alike)";
            Assert.Equal(new[] { line }, answer["differences"]!.AsArray().Select(l => l!.GetValue<string>()));
            Assert.StartsWith("4: 010XV01_Call, 010XV02_Call, 010XV03_Call, 010XV04_Call", answer["groups"]![0]!.GetValue<string>());
            Assert.Contains("can be on purpose", answer["how_to_read"]!.GetValue<string>());
            var all = Call("offline_check", new JsonObject { ["what"] = "all" })["most_important_first"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
            Assert.Contains("blocks built alike (1 group), where one differs: 1", all);
            Assert.Contains("  " + line, all);
        }

        [Fact]
        public void Why_a_sequence_stands_still_is_answered_for_one_step()
        {
            // item 45: the transitions after a step in words, traced like an output; the branches, the supervision, the interlock and what switches the sequence from outside
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            var tank = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Synthetic", "Tank_Sequence_GRAPH.xml"));
            string Local(params string[] parts) => "<Access UId=\"21\" Scope=\"LocalVariable\"><Symbol>" + string.Concat(parts.Select(p => "<Component Name=\"" + p + "\" />")) + "</Symbol></Access>";
            string Wide(string tag) => "<Access UId=\"21\" Scope=\"GlobalVariable\"><Symbol><Component Name=\"" + tag + "\" /></Symbol></Access>";
            Assert.Contains(Wide("Level_High"), tank);
            File.WriteAllText(Path.Combine(blocks, "Tank_Sequence.xml"), tank.Replace(Wide("Level_High"), Local("full")).Replace(Wide("Temp_OK"), Local("Heat", "U")).Replace(Wide("Start"), Wide("TRUE")));
            string Global(int uid, params string[] parts) => "<Access Scope=\"GlobalVariable\" UId=\"" + uid + "\"><Symbol>" + string.Concat(parts.Select(p => "<Component Name=\"" + p + "\" />")) + "</Symbol></Access>";
            string Wire(int id, string a, string b) => "<Wire UId=\"" + id + "\">" + a + b + "</Wire>";
            string Con(int uid, string pin) => "<NameCon UId=\"" + uid + "\" Name=\"" + pin + "\" />";
            string Op(int uid) => "<IdentCon UId=\"" + uid + "\" />";
            string Unit(int id, string parts, params string[] wires) => "<SW.Blocks.CompileUnit ID=\"" + id + "\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5\"><Parts>" +
                parts + "</Parts><Wires>" + string.Concat(wires) + "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>";
            var name = System.Text.RegularExpressions.Regex.Match(tank, "<Name>([^<]+)</Name>").Groups[1].Value;
            File.WriteAllText(Path.Combine(blocks, "Tank_Call.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks.FC ID=\"0\"><AttributeList><Name>Tank_Call</Name><Number>431</Number><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList><ObjectList>" +
                Unit(1, Global(21, "Float_Switch") + Global(22, "Level_Ok") + "<Part Name=\"Coil\" UId=\"31\" />", Wire(50, Op(21), Con(31, "in")), Wire(51, Op(22), Con(31, "operand"))) +
                Unit(2, Global(21, "Level_Ok") + Global(22, "Stop_All") + "<Call UId=\"31\"><CallInfo Name=\"" + name + "\" BlockType=\"FB\"><Instance Scope=\"GlobalVariable\" UId=\"32\"><Component Name=\"Tank_DB\" /></Instance>" +
                        "<Parameter Name=\"OFF_SQ\" Section=\"Input\" Type=\"Bool\" /><Parameter Name=\"full\" Section=\"Input\" Type=\"Bool\" /></CallInfo></Call>", Wire(50, Op(21), Con(31, "full")), Wire(51, Op(22), Con(31, "OFF_SQ"))) +
                Unit(3, Global(21, "Manual") + Global(22, "Tank_DB", "SW_MAN") + "<Part Name=\"Coil\" UId=\"31\" />", Wire(50, Op(21), Con(31, "in")), Wire(51, Op(22), Con(31, "operand"))) +
                "</ObjectList></SW.Blocks.FC></Document>");
            Call("offline_open", new JsonObject { ["folder"] = export });
            JsonNode Ask(string step) => Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = name + "#" + step });
            string[] Lines(JsonNode answer, string key) => answer[key]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            const string nothing = ": not written by the PLC program here (written by the HMI, another PLC, or online)";

            var first = Ask("S1");                                                                       // an alternative branch
            Assert.Equal(new[] { "T1 'Start_Fill', to S2 'Fill': needs \"TRUE\"", "T2 'Start_Drain', to S3 'Drain': needs \"Drain_Request\"" }, Lines(first, "goes_on"));
            Assert.Contains("one of 2 transitions", first["result"]!.GetValue<string>());
            Assert.Equal(name + ", S1 'Init' (initial step)", first["step"]!.GetValue<string>());
            Assert.Contains("\"TRUE\"" + nothing, Lines(first, "trace"));                                 // a tag with that name is no constant
            Assert.Null(first["held_by"]);                                                                // the power rail straight to the coil is no condition

            var fill = Ask("Fill");                                                                       // by name; an input of the block, followed to its call
            Assert.Equal(new[] { "T3 'Full', to S4 'Heat': needs #full" }, Lines(fill, "goes_on"));
            Assert.Equal(new[] { "Interlock: fulfilled while \"Tank_Lid_Closed\"; no action of this step depends on it" }, Lines(fill, "held_by"));
            Assert.Equal(new[]
            {
                "#full: an input of the block, wired to \"Level_Ok\" at its call in Tank_Call, network 2",
                "  \"Level_Ok\": Tank_Call, network 1: on when \"Float_Switch\"",
                "\"Tank_Lid_Closed\"" + nothing,
            }, Lines(fill, "trace"));
            Assert.Equal(new[] { "Tank_Call, network 2: OFF_SQ = \"Stop_All\"", "Tank_Call, network 3: \"Tank_DB\".SW_MAN on when \"Manual\"" }, Lines(fill, "switched_from_outside"));
            Assert.Equal("T#10S, warning after T#7S", fill["supervision_time"]!.GetValue<string>());

            var heat = Ask("4");                                                                          // a supervision, and two steps at once after it
            Assert.Equal(new[] { "T5 'Hot', to S5 'Stir' and S6 'Cool': needs #Heat.U" }, Lines(heat, "goes_on"));
            Assert.Equal(new[] { "Supervision: a supervision error while \"Overtemperature\"; the sequence then does not go on from this step" }, Lines(heat, "held_by"));
            Assert.Equal("#Heat.U: how long step S4 'Heat' has been active without a disturbance", Lines(heat, "trace")[0]);

            Assert.Equal(new[] { "T6 'Done', to S1 'Init': needs \"Cycle_Done\"; it switches only when S6 'Cool' is active too" }, Lines(Ask("Stir"), "goes_on"));      // the end of a simultaneous branch, and the jump back
            Assert.Contains("NOT \"Level_Low\"", Lines(Ask("Drain"), "goes_on").Single());
            Assert.Contains("has no step S77. Give one of its steps by number or name, e.g. " + name + "#S1: S1 'Init', S2 'Fill'", Error("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = name + "#S77" }));
        }

        [Fact]
        public void Why_an_output_is_off_is_traced_back_three_levels_in_words()
        {
            // reviewer, 2026-12-18: for one output, the networks that write it with their conditions, and where each condition is
            // written in turn, up to 3 levels deep; never a live value
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            var door = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"));
            File.Copy(Path.Combine(Fixture, "..", "Stl", "Lamp_Logic.xml"), Path.Combine(blocks, "Lamp_Logic.xml"));
            File.WriteAllText(Path.Combine(blocks, "Door_Logic.xml"), door);
            File.WriteAllText(Path.Combine(blocks, "Guard_Logic.xml"), door                                 // writes "Guard_Ok" from three inputs
                .Replace("<Name>Door_Logic</Name>", "<Name>Guard_Logic</Name>").Replace("<Number>410</Number>", "<Number>414</Number>")
                .Replace("Name=\"Guard_Ok\"", "Name=\"Light_Curtain\"").Replace("Name=\"Door_Closed\"", "Name=\"Gate_Locked\"").Replace("Name=\"Manual\"", "Name=\"Override\"")
                .Replace("Name=\"Released_Delayed\"", "Name=\"Guard_Ok_Delayed\"").Replace("Name=\"Release\"", "Name=\"Guard_Ok\""));
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = "Released_Delayed" });
            Assert.Equal(new[]
            {
                "Door_Logic, network 2: on when output Q of TON (PT T#2S), started by \"Release\"",
                "  \"Release\": Door_Logic, network 1: on when (\"Door_Closed\" AND \"Guard_Ok\") OR \"Manual\"",
                "    \"Door_Closed\": not written by the PLC program here (written by the HMI, another PLC, or online)",
                "    \"Guard_Ok\": Guard_Logic, network 1: on when (\"Gate_Locked\" AND \"Light_Curtain\") OR \"Override\"",
                "    \"Manual\": not written by the PLC program here (written by the HMI, another PLC, or online)",
            }, answer["trace"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray());
            Assert.StartsWith("\"Released_Delayed\" is written in 1 place", answer["result"]!.GetValue<string>());
            Assert.Contains("no live values", answer["no_live_values"]!.GetValue<string>());

            var scl = Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = "\"Lamp_Fault\"" });     // an SCL block
            Assert.Equal("Line_Diag, line 19: \"Lamp_Fault\" := NOT #running;", scl["trace"]![0]!.GetValue<string>());
            var stl = Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = "Fault_Lamp" });                // STL: the lines after the last =
            Assert.Equal("Lamp_Logic, network 2, line 3: assigned (=) after: O \"Lamp_Fault\"; O \"Lamp_Test\"", stl["trace"]![0]!.GetValue<string>());
            Assert.Contains("needs 'operand'", Error("offline_check", new JsonObject { ["what"] = "why_off" }));
        }

        [Fact]
        public void A_limit_found_in_many_blocks_is_said_once_and_an_expression_is_not_a_preset()
        {
            // a real PLC, 2026-12-18: "#x >= UINT#65_295" in 9 blocks hid the odd values; 22 SCL presets were expressions
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            var door = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"));
            for (var i = 0; i < 5; i++)
                File.WriteAllText(Path.Combine(blocks, "Door_" + i + ".xml"), door.Replace("<Name>Door_Logic</Name>", "<Name>Door_" + i + "</Name>").Replace("<Number>410</Number>", "<Number>" + (420 + i) + "</Number>"));
            File.WriteAllText(Path.Combine(blocks, "Door_Odd.xml"), door.Replace("<Name>Door_Logic</Name>", "<Name>Door_Odd</Name>").Replace("<Number>410</Number>", "<Number>430</Number>")
                                                                     .Replace("<ConstantValue>T#2S</ConstantValue>", "<ConstantValue>T#20S</ConstantValue>"));
            Replace(Path.Combine(blocks, "Diagnostics", "Line_Diag.scl"), "\"Lamp_Fault\" := NOT #running;", "\"Lamp_Fault\" := NOT #running;\r\n\t#Delay(IN := #running, PT := (DINT_TO_TIME(#Reset)));\r\n\t\"Line_Data\".cycleCount := TIME_TO_DINT(T#5S);");
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "timers_and_limits" });
            Assert.StartsWith("in 5 blocks (Door_0, Door_1, Door_2, …)", answer["in_many_blocks"]!["TON PT = T#2S"]!.GetValue<string>());
            Assert.Equal(new[] { "network 2: TON PT = T#20S" }, answer["by_block"]!["Door_Odd"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray());
            Assert.Null(answer["by_block"]!["Door_0"]);
            Assert.Null(answer["by_block"]!["Line_Diag"]);                                                // no preset, no compare
        }

        [Fact]
        public void The_call_tree_shows_which_ob_calls_which_block_with_instances()
        {
            // reviewer, 2026-12-18: which OB calls which FB or FC, down to the last block, with instance DBs; cycles and blocks
            // called from more than one OB named
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            string Ob(string name, string body) =>
                "ORGANIZATION_BLOCK \"" + name + "\"\r\n{ S7_Optimized_Access := 'TRUE' }\r\nVERSION : 0.1\r\n\r\nBEGIN\r\n" + body + "\r\nEND_ORGANIZATION_BLOCK\r\n";
            string Fc(string name, string body) =>
                "FUNCTION \"" + name + "\" : Void\r\n{ S7_Optimized_Access := 'TRUE' }\r\nVERSION : 0.1\r\n\r\nBEGIN\r\n" + body + "\r\nEND_FUNCTION\r\n";
            File.WriteAllText(Path.Combine(blocks, "Main.scl"), Ob("Main", "\t\"Conveyor_Ctrl_DB\"();\r\n\t\"Line_Diag\"(Reset := FALSE);\r\n\t\"Cyc_A\"();\r\n\t\"Lift_Sequence\"();"));
            File.WriteAllText(Path.Combine(blocks, "Cyclic_100ms.scl"), Ob("Cyclic_100ms", "\t\"Line_Diag\"(Reset := TRUE);"));
            File.WriteAllText(Path.Combine(blocks, "Cyc_A.scl"), Fc("Cyc_A", "\t\"Cyc_B\"();"));
            File.WriteAllText(Path.Combine(blocks, "Cyc_B.scl"), Fc("Cyc_B", "\t\"Cyc_A\"();"));
            // the safety program's main block: called by its F-runtime group, not by an OB of the export
            File.WriteAllText(Path.Combine(blocks, "Safety", "F_Main.xml"), File.ReadAllText(Path.Combine(blocks, "Safety", "F_Guard.xml"))
                .Replace("<Name>F_Guard</Name>", "<Name>F_Main</Name>").Replace("<Number>300</Number>", "<Number>301</Number>"));
            // a GRAPH block calls its extension block: an attribute, not a call
            var graph = Path.Combine(blocks, "Line A", "Lift_Sequence.xml");
            var text = File.ReadAllText(graph);
            var attributes = text.IndexOf("<AttributeList>", StringComparison.Ordinal) + "<AttributeList>".Length;
            File.WriteAllText(graph, text.Insert(attributes, "<ExtensionBlockName>\"Belt_Calc\"</ExtensionBlockName>"));
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "call_tree" });
            Assert.Equal(new[]
            {
                "FOB_RTG1 (OB 123, safety block)",
                "  F_Guard (FC 300, safety block)",
                "    Belt_Calc (FB 42), instance \"Belt_Calc_DB\"",
                "Cyclic_100ms (OB)",
                "  Line_Diag (FC)",
                "Main (OB)",
                "  Conveyor_Ctrl (FB 120), instance \"Conveyor_Ctrl_DB\"",
                "    Belt_Calc (FB 42), instance #callee1",
                "  Line_Diag (FC)",
                "  Cyc_A (FC)",
                "    Cyc_B (FC)",
                "      Cyc_A (FC)  (calls back: a cycle)",
                "  Lift_Sequence (FB 200)",
                "    Belt_Calc (FB 42), instance (the GRAPH extension)",
                "F_Main (FC 301, safety block): called by the safety runtime group (not in an export)",
                "  Belt_Calc (FB 42), instance \"Belt_Calc_DB\"",
            }, answer["tree"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray());
            Assert.Equal("Cyc_A → Cyc_B → Cyc_A", answer["cycles"]![0]!.GetValue<string>());
            Assert.Equal(new[] { "Belt_Calc (FOB_RTG1, Main, safety runtime)", "Line_Diag (Cyclic_100ms, Main)" }, answer["called_from_more_than_one_ob"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray());
            Assert.StartsWith("1 block (libValve_Ctrl)", answer["not_reached_from_an_ob"]!.GetValue<string>());
            var page = Call("offline_check", new JsonObject { ["what"] = "call_tree", ["limit"] = 5, ["from"] = 6 });
            Assert.Equal("Main (OB)", page["tree"]![0]!.GetValue<string>());
            Assert.Equal("from=11 for the next lines", page["next"]!.GetValue<string>());
        }

        [Fact]
        public void The_safety_program_is_summed_up_for_review_only()
        {
            // reviewer, 2026-12-18: the safety OB and main block, the F-blocks they call, the ESTOP/ACK/two-hand boxes with their
            // tags, and where acknowledgement comes from; always "for review only"
            var export = CopyFixture();
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "F_Stop.xml"), Path.Combine(export, "PLC_Line_A", "Program blocks", "Safety", "F_Stop.xml"));
            var tags = Path.Combine(export, "PLC_Line_A", "PLC tags", "Outputs Line A.xml");
            var text = File.ReadAllText(tags);
            var first = text.IndexOf("<SW.Tags.PlcTag ", StringComparison.Ordinal);
            var tag = text.Substring(first, text.IndexOf("</SW.Tags.PlcTag>", first, StringComparison.Ordinal) + "</SW.Tags.PlcTag>".Length - first);
            File.WriteAllText(tags, text.Insert(first, tag.Replace(">Conveyor_Run<", ">Ack_Button<").Replace("%Q10.0", "%I20.0").Replace("ID=\"", "ID=\"9")));
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "safety" });
            string[] All(JsonNode n) => n.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.StartsWith("For review only; the bridge never changes safety blocks.", answer["review_only"]!.GetValue<string>());
            Assert.Equal("3 safety blocks and 1 F-DBs in the export; the safety blocks also use 1 DB that is not in it (used_but_not_exported).", answer["result"]!.GetValue<string>());
            Assert.StartsWith("Not in the export: an export holds no safety signature or checksum", answer["signature"]!.GetValue<string>());
            Assert.Equal(new[] { "FOB_RTG1 (OB 123, F_FBD)", "F_Guard (FC 300, F_FBD)", "F_Stop (FB 420, F_FBD)" }, All(answer["safety_blocks"]!));
            Assert.Equal("F_Guard_Data (DB 301, F_DB)", Assert.Single(All(answer["f_dbs"]!)));
            Assert.Equal(new[] { "FOB_RTG1 (OB 123, safety block)", "  F_Guard (FC 300, safety block)", "    Belt_Calc (FB 42), instance \"Belt_Calc_DB\"" }, All(answer["calls"]!));
            Assert.StartsWith("F_Stop: no OB or safety main block of the export calls it", answer["not_in_the_calls"]!.GetValue<string>());
            Assert.Equal(new[]
            {
                "network 1: ESTOP1 (#Stop1): ACK = \"Ack_Button\", ACK_NEC = \"Ack_Needed\", E_STOP = \"EStop_Channel\", TIME_DEL = T#0S; Q → \"Drive_Release\"",
                "network 2: ACK_GL (#Ack1): ACK_GLOB = \"Global_Ack\"",
                "network 3: TWO_HAND (#Hands1): DISTIME = T#500MS, IN1 = \"Button_Left\", IN2 = \"Button_Right\"; Q → \"Press_Release\"",
            }, All(answer["boxes"]!["F_Stop"]!));
            Assert.Equal(new[]
            {
                "\"Ack_Button\" (F_Stop, network 1, ESTOP1 ACK): an input (%I20.0): a button or key in the plant",
                "\"Global_Ack\" (F_Stop, network 2, ACK_GL ACK_GLOB): not written by the PLC program here (the HMI, another PLC, or online)",
            }, All(answer["acknowledgement"]!));
            Assert.Contains("signatures", answer["not_in_export"]!.GetValue<string>());
            Assert.Equal("Belt_Calc_DB (instance DB of Belt_Calc)", Assert.Single(All(answer["used_but_not_exported"]!)));   // missing from the made-up export
        }

        [Fact]
        public void An_acknowledgement_that_is_an_input_of_its_block_is_followed_to_the_calls()
        {
            // a real safety program, 2026-12-22: "#ack: not written by the PLC program here", though every call of the block wires it
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            var stop = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "F_Stop.xml"));
            var ack = System.Text.RegularExpressions.Regex.Match(stop, "<Access Scope=\"GlobalVariable\"( UId=\"\\d+\")><Symbol><Component Name=\"Ack_Button\" /></Symbol></Access>");
            Assert.True(ack.Success);
            File.WriteAllText(Path.Combine(blocks, "F_Stop.xml"), stop.Replace(ack.Value, "<Access Scope=\"LocalVariable\"" + ack.Groups[1].Value + "><Symbol><Component Name=\"ack\" /></Symbol></Access>")
                .Replace("<Section Name=\"Input\" />", "<Section Name=\"Input\"><Member Name=\"ack\" Datatype=\"Bool\" /></Section>"));
            string Call1(int network, string db, string wire) =>
                "<SW.Blocks.CompileUnit ID=\"" + network + "\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v4\"><Parts>" +
                "<Access Scope=\"GlobalVariable\" UId=\"21\"><Symbol><Component Name=\"Conveyor_Run\" /></Symbol></Access><Access Scope=\"GlobalVariable\" UId=\"22\"><Symbol><Component Name=\"Global_Ack\" /></Symbol></Access>" +
                "<Call UId=\"50\"><CallInfo Name=\"F_Stop\" BlockType=\"FB\"><Instance Scope=\"GlobalVariable\" UId=\"51\"><Component Name=\"" + db + "\" /></Instance><Parameter Name=\"ack\" Section=\"Input\" Type=\"Bool\" /></CallInfo></Call>" +
                "</Parts><Wires>" + wire + "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>F_FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>";
            File.WriteAllText(Path.Combine(blocks, "F_Calls.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks.FC ID=\"0\"><AttributeList><Name>F_Calls</Name><Number>431</Number>" +
                "<ProgrammingLanguage>F_FBD</ProgrammingLanguage></AttributeList><ObjectList>" +
                Call1(1, "Stop_1", "<Wire UId=\"60\"><IdentCon UId=\"22\" /><NameCon UId=\"50\" Name=\"ack\" /></Wire>") +
                Call1(2, "Stop_2", "<Wire UId=\"60\"><IdentCon UId=\"22\" /><NameCon UId=\"50\" Name=\"ack\" /></Wire>") +
                Call1(3, "Stop_3", "<Wire UId=\"60\"><OpenCon UId=\"61\" /><NameCon UId=\"50\" Name=\"ack\" /></Wire>") + "</ObjectList></SW.Blocks.FC></Document>");
            Call("offline_open", new JsonObject { ["folder"] = export });
            var lines = Call("offline_check", new JsonObject { ["what"] = "safety" })["acknowledgement"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
            Assert.Equal("#ack (F_Stop, network 1, ESTOP1 ACK): an input of the block, given by its 3 calls: \"Global_Ack\" [not written by the PLC program here (the HMI, another PLC, or online)] " +
                         "in F_Calls, network 1 (\"Stop_1\"), F_Calls, network 2 (\"Stop_2\"); nothing (left open) in F_Calls, network 3 (\"Stop_3\")", lines[0]);
            Assert.StartsWith("\"Global_Ack\" (F_Stop, network 2, ACK_GL ACK_GLOB): not written", lines[1]);      // no input: as before
        }

        [Fact]
        public void The_safety_check_names_the_DBs_it_uses_that_TIA_Portal_keeps_under_System_blocks()
        {
            // Line1, V20, 2026-12-21: the instance DBs of F-instructions (TON, ACK_GL, RCVDP) and the 60 F-I/O DBs live under System blocks,
            // which a block-by-block export does not hold; the check said "89 F-DBs" as if that were all. Written as in the real export.
            var export = CopyFixture();
            var stop = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "F_Stop.xml"))
                .Replace("<Instance Scope=\"LocalVariable\" UId=\"23\"><Component Name=\"Ack1\" /></Instance>",
                         "<Instance Scope=\"GlobalVariable\" UId=\"23\"><Component Name=\"ACK_GL_DB\" /></Instance>")
                .Replace("<Symbol><Component Name=\"EStop_Channel\" /></Symbol>", "<Symbol><Component Name=\"F00010_F-DI_1\" /><Component Name=\"QBAD\" /></Symbol>");
            File.WriteAllText(Path.Combine(export, "PLC_Line_A", "Program blocks", "Safety", "F_Stop.xml"), stop);
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "safety" });
            Assert.Equal("3 safety blocks and 1 F-DBs in the export; the safety blocks also use 3 DBs that are not in it (used_but_not_exported).",
                         answer["result"]!.GetValue<string>());
            Assert.Equal(new[] { "ACK_GL_DB (instance DB of ACK_GL)", "Belt_Calc_DB (instance DB of Belt_Calc)", "F00010_F-DI_1" },
                         answer["used_but_not_exported"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray());
            Assert.Contains("under System blocks", answer["used_but_not_exported_why"]!.GetValue<string>());
            // the same words as online (tia_read_block, a refused write) and offline_compare: one story (reviewer, 2026-12-21)
            Assert.StartsWith(Safety.SystemBlocks + ", and an export made block by block does not hold them", answer["used_but_not_exported_why"]!.GetValue<string>());
            Assert.Contains("does not show in a compare", answer["used_but_not_exported_why"]!.GetValue<string>());
            Assert.Contains(Safety.SystemBlocks + ", and an export does not hold them; check them in TIA Portal.", answer["not_in_export"]!.GetValue<string>());
        }

        [Fact]
        public void Every_check_in_one_short_answer_most_important_first()
        {
            // reviewer, 2026-12-18: written twice, never used, GRAPH, timers and limits in one answer, about 40 lines at most,
            // with "and N more" per check and how to see all
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            var door = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"));
            File.WriteAllText(Path.Combine(blocks, "Door_Logic.xml"), door);
            File.WriteAllText(Path.Combine(blocks, "Door_Logic_D.xml"), door.Replace("<Name>Door_Logic</Name>", "<Name>Door_Logic_D</Name>").Replace("<Number>410</Number>", "<Number>413</Number>"));
            for (var i = 0; i < 12; i++)                                                                  // 12 FCs nothing calls
                File.WriteAllText(Path.Combine(blocks, "Spare_" + i + ".scl"), "FUNCTION \"Spare_" + i + "\" : Void\r\nVERSION : 0.1\r\nBEGIN\r\nEND_FUNCTION\r\n");
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "all" });
            var lines = answer["most_important_first"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.True(lines.Length <= 40, lines.Length + " lines");
            Assert.StartsWith("safety blocks with an interlock", lines[0]);                              // the owner's order (2026-12-23)
            var others = Array.FindIndex(lines, l => l.StartsWith("interlock, release, enable or bypass", StringComparison.Ordinal));
            Assert.All(lines.Skip(1).Take(others - 1), l => Assert.Contains(" (safety), ", l));
            var twice = Array.IndexOf(lines, "written in more than one place: 2");
            Assert.True(0 < others && others < twice, string.Join(" | ", lines));
            Assert.StartsWith("  \"Release\": Door_Logic, network 1 (Coil); Door_Logic_D, network 1 (Coil)", lines[twice + 1]);
            var graph = Array.FindIndex(lines, l => l.StartsWith("GRAPH sequences: ", StringComparison.Ordinal));
            var never = Array.FindIndex(lines, l => l.StartsWith("never used by the PLC program: ", StringComparison.Ordinal));
            var limits = Array.FindIndex(lines, l => l.StartsWith("timers and limits: ", StringComparison.Ordinal));
            Assert.True(twice < graph && graph < limits && limits < never, string.Join(" | ", lines));
            Assert.Contains("  … and ", lines[never + 6]);                                                // 5 shown, then the rest counted
            Assert.EndsWith("more: offline_check what='never_used'", lines[never + 6]);
            Assert.Equal("offline_check with what='never_used' lists all of each.", answer["see_all"]!.GetValue<string>());

            // the same as a table to paste (reviewer, 2026-12-18)
            foreach (var f in Directory.GetFiles(export, "*", SearchOption.AllDirectories)) File.SetLastWriteTime(f, new DateTime(2026, 12, 17, 12, 0, 0));
            var text = Call("offline_check", new JsonObject { ["what"] = "all", ["format"] = "markdown" })["markdown"]!.GetValue<string>();
            Assert.StartsWith("## Check of " + Path.GetFileName(export) + "/PLC_Line_A\n\nExported files dated 2026-12-17.\n\n**INCOMPLETE: ", text);      // Door_Logic names blocks this export does not have
            Assert.Contains("**\n\n| Check | Finding |\n|---|---|\n| **Safety blocks with an interlock", text);
            Assert.Contains("\n| **Written in more than one place** | 2 |\n" +
                              "| | \"Release\": Door_Logic, network 1 (Coil); Door_Logic_D, network 1 (Coil)", text);
            Assert.DoesNotContain("offline_check", text);                                              // for a reader without the tools
            Assert.DoesNotContain(workDir, text);
            var table = text.Split('\n').Where(l => l.StartsWith("|", StringComparison.Ordinal)).ToList();
            Assert.Equal(lines.Length + 2, table.Count);
            Assert.All(table, l => Assert.Equal(3, l.Replace("\\|", "").Count(c => c == '|')));
            Assert.Contains("what='all'", Error("offline_check", new JsonObject { ["what"] = "graph", ["format"] = "markdown" }));
            Assert.Contains("'name'", Error("offline_compare", new JsonObject { ["left"] = export, ["right"] = Fixture, ["name"] = "Conveyor_Ctrl", ["format"] = "markdown" }));
            Assert.Contains("'markdown'", Error("offline_check", new JsonObject { ["what"] = "all", ["format"] = "html" }));
        }

        [Fact]
        public void Bits_of_one_word_a_reset_first_and_or_into_itself_are_not_written_twice()
        {
            // reviewer, 2026-12-18, false alarms on a real export: 33 STL writes of single bits of one DWord ("DB".IFC.6) were
            // taken as one operand; a bit cleared at the start (CLR, = x) and then set elsewhere, three FCs each ORing their
            // fault into one bit (A x, O #f, = x), and a FILL over an array next to its elements' own writes
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            var stl = File.ReadAllText(Path.Combine(Fixture, "..", "Stl", "Lamp_Logic.xml"));
            string Statement(string token, params string[] parts) => "<StlStatement><StlToken Text=\"" + token + "\" />" + (parts.Length == 0 ? "" :
                "<Access Scope=\"GlobalVariable\"><Symbol>" + string.Concat(parts.Select(p => "<Component Name=\"" + p + "\" />")) + "</Symbol></Access>") + "</StlStatement>";
            string Block(string name, int number, string first, string second)
            {
                var text = stl.Replace("<Name>Lamp_Logic</Name>", "<Name>" + name + "</Name>");
                text = System.Text.RegularExpressions.Regex.Replace(text, "<Number>\\d+</Number>", "<Number>" + number + "</Number>");
                var lists = System.Text.RegularExpressions.Regex.Matches(text, "(?<=<StatementList[^>]*>)(.*?)(?=\\s*</StatementList>)", System.Text.RegularExpressions.RegexOptions.Singleline);
                return text.Substring(0, lists[0].Index) + first + text.Substring(lists[0].Index + lists[0].Length, lists[1].Index - lists[0].Index - lists[0].Length) + second + text.Substring(lists[1].Index + lists[1].Length);
            }
            File.WriteAllText(Path.Combine(blocks, "Lamp_Logic.xml"), stl);                       // = Belt_Lamp (nw 1), = Fault_Lamp (nw 2)
            // the same with slices (#w.%X3), which were read as the whole word until 2026-12-22
            string Slice(int bit) => Statement("A", "Conveyor_Run") + Statement("Assign", "Line_Data", "mask").Replace("Name=\"mask\"", "Name=\"mask\" SliceAccessModifier=\"x" + bit + "\"");
            File.WriteAllText(Path.Combine(blocks, "Lamp_Slices.xml"), Block("Lamp_Slices", 303, Slice(0), Slice(1)));
            File.WriteAllText(Path.Combine(blocks, "Lamp_Slices_B.xml"), Block("Lamp_Slices_B", 304, Slice(2), Slice(5)));
            File.WriteAllText(Path.Combine(blocks, "Lamp_Bits.xml"), Block("Lamp_Bits", 301,
                Statement("A", "Conveyor_Run") + Statement("Assign", "Line_Data", "flags", "3"),
                Statement("O", "Belt_Lamp") + Statement("O", "Lamp_Test") + Statement("Assign", "Belt_Lamp")));
            File.WriteAllText(Path.Combine(blocks, "Lamp_Bits_B.xml"), Block("Lamp_Bits_B", 302,
                Statement("A", "Lamp_Test") + Statement("Assign", "Line_Data", "flags", "4"),
                Statement("CLR") + Statement("Assign", "Fault_Lamp")));
            var door = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"));
            File.WriteAllText(Path.Combine(blocks, "Door_Logic.xml"), door);
            File.WriteAllText(Path.Combine(blocks, "Door_Fill.xml"), door.Replace("<Name>Door_Logic</Name>", "<Name>Door_Fill</Name>").Replace("<Number>410</Number>", "<Number>414</Number>")
                .Replace("<Part Name=\"TON\" Version=\"1.0\"", "<Part Name=\"FILL_BLK\" Version=\"1.0\"")
                .Replace("<Wire UId=\"32\"><NameCon UId=\"24\" Name=\"Q\" /><NameCon UId=\"26\" Name=\"in\" /></Wire>", "<Wire UId=\"32\"><NameCon UId=\"24\" Name=\"OUT\" /><IdentCon UId=\"23\" /></Wire>")
                .Replace("<Wire UId=\"33\"><IdentCon UId=\"23\" /><NameCon UId=\"26\" Name=\"operand\" /></Wire>", ""));
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "written_twice" });
            var operands = answer["written_twice"]!.AsArray().Select(r => r!["operand"]!.GetValue<string>()).ToArray();
            Assert.DoesNotContain(operands, o => o.StartsWith("\"Line_Data\".flags", StringComparison.Ordinal));   // .3 and .4 are two bits
            // why_off (reviewer, 2026-12-22): a bit is also written with its whole word, and a word bit by bit; neither is "not written"
            (string result, string trace) Why(string operand)
            {
                var why = Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = operand });
                return (why["result"]!.GetValue<string>(), string.Join("\n", why["trace"]!.AsArray().Select(l => l!.GetValue<string>())));
            }
            var word = Why("\"Line_Data\".mask");
            Assert.DoesNotContain("not written by the PLC program", word.result + word.trace);
            Assert.Contains("bit by bit", word.trace);
            Assert.Contains("\"Line_Data\".mask.%X5 in Lamp_Slices_B", word.trace);
            Assert.StartsWith("\"Line_Data\".mask.%X0 is written in 1 place", Why("\"Line_Data\".mask.%X0").result);
            Assert.Contains("is not written by the PLC program", Why("\"Line_Data\".mask.%X9").result);
            File.WriteAllText(Path.Combine(blocks, "Lamp_Word.xml"), Block("Lamp_Word", 305, Statement("L", "Line_Data", "source") + Statement("T", "Line_Data", "mask"), Statement("CLR")));
            Call("offline_open", new JsonObject { ["folder"] = export });
            var bit = Why("\"Line_Data\".mask.%X9");
            Assert.DoesNotContain("not written by the PLC program", bit.result + bit.trace);
            Assert.Contains("part of \"Line_Data\".mask", bit.trace);
            Assert.Contains("Lamp_Word", bit.trace);
            Assert.Contains("Lamp_Word", Why("\"Line_Data\".mask.%X0").trace);                       // set on its own and with the word
            Assert.DoesNotContain(operands, o => o.StartsWith("\"Line_Data\".mask", StringComparison.Ordinal));    // .%X0, .%X1, .%X2 and .%X5
            Assert.DoesNotContain("\"Belt_Lamp\"", operands);
            Assert.DoesNotContain("\"Fault_Lamp\"", operands);
            Assert.DoesNotContain("\"Released_Delayed\"", operands);
            Assert.Contains("\"Release\"", operands);                                                // a real one is still listed
            Assert.StartsWith("1 operand is written in several places that each keep its old value", answer["collected_left_out"]!.GetValue<string>());
            Assert.StartsWith("1 operand is written in one place and also given a constant elsewhere", answer["cleared_left_out"]!.GetValue<string>());
            Assert.StartsWith("1 operand is written in one place and also by a block fill or move", answer["area_writes_left_out"]!.GetValue<string>());
            var bits = Call("offline_find_references", new JsonObject { ["operand"] = "\"Line_Data\".flags.3" });
            Assert.Contains("Lamp_Bits", bits.ToJsonString());
            Assert.DoesNotContain("Lamp_Bits_B", bits.ToJsonString());
        }

        [Fact]
        public void Why_off_says_where_to_look_next_instead_of_open()
        {
            // reviewer, 2026-12-18, 20 real outputs traced: 24 of 56 lines said "(open)" (an FB called with EN open, an SR box's
            // pins s and r1), and members of structured input tags, instance DBs and the CPU's system memory read "not written"
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            string Unit(int id, string parts, string wires) =>
                "<SW.Blocks.CompileUnit ID=\"" + id + "\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v4\">" +
                "<Parts>" + parts + "</Parts><Wires>" + wires + "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>";
            string Global(int uid, params string[] parts) => "<Access Scope=\"GlobalVariable\" UId=\"" + uid + "\"><Symbol>" + string.Concat(parts.Select(p => "<Component Name=\"" + p + "\" />")) + "</Symbol></Access>";
            var call = Unit(1,
                Global(21, "Robot_In", "ready") + "<Access Scope=\"LiteralConstant\" UId=\"22\"><Constant><ConstantType>Bool</ConstantType><ConstantValue>TRUE</ConstantValue></Constant></Access>" + Global(23, "Belt_On") +
                "<Call UId=\"24\"><CallInfo Name=\"Conveyor_Ctrl\" BlockType=\"FB\"><Instance Scope=\"GlobalVariable\" UId=\"25\"><Component Name=\"Conveyor_Ctrl_DB\" /></Instance>" +
                "<Parameter Name=\"Start\" Section=\"Input\" Type=\"Bool\" /><Parameter Name=\"Reset\" Section=\"Input\" Type=\"Bool\" /><Parameter Name=\"Running\" Section=\"Output\" Type=\"Bool\" /></CallInfo></Call>",
                "<Wire UId=\"30\"><NameCon UId=\"24\" Name=\"en\" /></Wire><Wire UId=\"31\"><IdentCon UId=\"21\" /><NameCon UId=\"24\" Name=\"Start\" /></Wire>" +
                "<Wire UId=\"32\"><IdentCon UId=\"22\" /><NameCon UId=\"24\" Name=\"Reset\" /></Wire><Wire UId=\"33\"><NameCon UId=\"24\" Name=\"Running\" /><IdentCon UId=\"23\" /></Wire>");
            var latch = Unit(2,
                Global(21, "Always_On") + Global(22, "Conveyor_Ctrl_DB", "t") + Global(23, "Latch") + "<Part Name=\"Sr\" UId=\"24\" />",
                "<Wire UId=\"30\"><IdentCon UId=\"21\" /><NameCon UId=\"24\" Name=\"s\" /></Wire><Wire UId=\"31\"><IdentCon UId=\"22\" /><NameCon UId=\"24\" Name=\"r1\" /></Wire>" +
                "<Wire UId=\"32\"><IdentCon UId=\"23\" /><NameCon UId=\"24\" Name=\"operand\" /></Wire>");
            File.WriteAllText(Path.Combine(blocks, "Robot_Logic.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks.FC ID=\"0\"><AttributeList>" +
                "<Name>Robot_Logic</Name><Number>415</Number><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList><ObjectList>" + call + latch + "</ObjectList></SW.Blocks.FC></Document>");
            string Tag(int id, string name, string type, string address) => "<SW.Tags.PlcTag ID=\"" + id + "\" CompositionName=\"Tags\"><AttributeList><DataTypeName>" + type +
                "</DataTypeName><LogicalAddress>" + address + "</LogicalAddress><Name>" + name + "</Name></AttributeList></SW.Tags.PlcTag>";
            File.WriteAllText(Path.Combine(export, "PLC_Line_A", "PLC tags", "Robot tags.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" />" +
                "<SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Robot tags</Name></AttributeList><ObjectList>" +
                Tag(1, "Robot_In", "&quot;Motor_Data&quot;", "%I200.0") + Tag(2, "Always_On", "Bool", "%M2.2") + "</ObjectList></SW.Tags.PlcTagTable></Document>");
            Call("offline_open", new JsonObject { ["folder"] = export });

            string[] Trace(string operand) => Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = operand })["trace"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Equal(new[]
            {
                "Robot_Logic, network 1: is output Running of \"Conveyor_Ctrl\" (instance \"Conveyor_Ctrl_DB\"); its inputs: Start = \"Robot_In\".ready, Reset = TRUE",
                "  \"Robot_In\".ready: an input: part of the input tag \"Robot_In\" (from %I200.0): it comes from the plant or a device on the field bus",
            }, Trace("Belt_On"));
            Assert.Equal(new[]
            {
                "Robot_Logic, network 2: set when \"Always_On\"; reset when \"Conveyor_Ctrl_DB\".t (reset wins)",
                "  \"Always_On\": a memory bit (%M2.2) no block writes: the CPU's system or clock memory if it is set so in the CPU's properties (not in an export), else the HMI or online",
                "  \"Conveyor_Ctrl_DB\".t: a value inside \"Conveyor_Ctrl_DB\", the instance DB of \"Conveyor_Ctrl\": set inside that FB, called in Robot_Logic, network 1; offline_read_networks name='Conveyor_Ctrl' shows where",
            }, Trace("Latch"));
        }

        [Fact]
        public void Why_off_names_inputs_timers_jumps_fixed_values_and_the_call()
        {
            // ten coils of a real export checked against their networks and callers, 2026-12-20: a sensor a simulation block writes too
            // was traced into that block only, its jump was not named, a timer's output read "not in this export", "AND false" looked like
            // one more thing to check, a bit that is only reset did not say so, and nothing told whether the block runs at all
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            string Global(int uid, params string[] parts) => "<Access Scope=\"GlobalVariable\" UId=\"" + uid + "\"><Symbol>" + string.Concat(parts.Select(p => "<Component Name=\"" + p + "\" />")) + "</Symbol></Access>";
            string Con(int uid, string pin) => "<NameCon UId=\"" + uid + "\" Name=\"" + pin + "\" />";
            string Op(int uid) => "<IdentCon UId=\"" + uid + "\" />";
            string Unit(int id, string parts, string label, params string[] wires) =>
                "<SW.Blocks.CompileUnit ID=\"" + id + "\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5\">" +
                (label == null ? "" : "<Labels><LabelDeclaration UId=\"90\"><Label Name=\"" + label + "\" /></LabelDeclaration></Labels>") + "<Parts>" + parts + "</Parts><Wires>" +
                string.Concat(wires.Select((w, i) => "<Wire UId=\"" + (50 + i) + "\">" + w + "</Wire>")) + "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>";
            void Fc(string name, int number, params string[] units) => File.WriteAllText(Path.Combine(blocks, name + ".xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" />" +
                "<SW.Blocks.FC ID=\"0\"><AttributeList><Name>" + name + "</Name><Number>" + number + "</Number><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList><ObjectList>" + string.Concat(units) + "</ObjectList></SW.Blocks.FC></Document>");
            const string and2 = "<Part Name=\"A\" UId=\"30\"><TemplateValue Name=\"Card\" Type=\"Cardinality\">2</TemplateValue></Part>";
            Fc("Sim_Logic", 416,
                Unit(1, Global(21, "Sim_On") + "<Access Scope=\"Label\" UId=\"22\"><Label Name=\"SIM_END\" /></Access><Part Name=\"JumpNot\" UId=\"31\" />", null, Op(21) + Con(31, "in"), Op(22) + Con(31, "label")),
                Unit(2, Global(21, "Sim_On") + Global(22, "Part_Present") + "<Part Name=\"Coil\" UId=\"31\" />", null, Op(21) + Con(31, "in"), Op(22) + Con(31, "operand")),
                Unit(3, Global(21, "Enable_TON", "Q") + Global(22, "Only_Reset") + "<Part Name=\"RCoil\" UId=\"31\" />", "SIM_END", Op(21) + Con(31, "in"), Op(22) + Con(31, "operand")),
                Unit(4, Global(21, "Enable_Key") + "<Access Scope=\"TypedConstant\" UId=\"22\"><Constant><ConstantValue>T#3S</ConstantValue></Constant></Access>" +
                        "<Part Name=\"TON\" UId=\"31\"><Instance Scope=\"GlobalVariable\" UId=\"32\"><Component Name=\"Enable_TON\" /></Instance></Part>", null, Op(21) + Con(31, "IN"), Op(22) + Con(31, "PT")),
                Unit(5, Global(21, "Part_Present") + "<Access Scope=\"LiteralConstant\" UId=\"22\"><Constant><ConstantType>Bool</ConstantType><ConstantValue>false</ConstantValue></Constant></Access>" + Global(23, "Never_On") +
                        and2 + "<Part Name=\"Coil\" UId=\"31\" />", null, Op(21) + Con(30, "in1"), Op(22) + Con(30, "in2"), Con(30, "out") + Con(31, "in"), Op(23) + Con(31, "operand")),
                Unit(6, Global(21, "Late_Start") + "<Access Scope=\"TypedConstant\" UId=\"22\"><Constant><ConstantValue>T#3S</ConstantValue></Constant></Access>" +
                        "<Part Name=\"TON\" UId=\"31\"><Instance Scope=\"GlobalVariable\" UId=\"32\"><Component Name=\"Late_TON\" /></Instance></Part>", null, Op(21) + Con(31, "IN"), Op(22) + Con(31, "PT")),
                Unit(7, Global(21, "Late_TON", "Q") + Global(22, "Late_Start") + Global(23, "Late_Output") + and2 + "<Part Name=\"Coil\" UId=\"31\" />", null,
                        Op(21) + Con(30, "in1"), Op(22) + Con(30, "in2"), Con(30, "out") + Con(31, "in"), Op(23) + Con(31, "operand")),
                Unit(8, Global(21, "Enable_Key") + Global(22, "Late_Start") + "<Part Name=\"Coil\" UId=\"31\" />", null, Op(21) + Con(31, "in"), Op(22) + Con(31, "operand")));
            Fc("Sim_Caller", 417, Unit(1, Global(21, "Sim_Allowed") + "<Call UId=\"31\"><CallInfo Name=\"Sim_Logic\" BlockType=\"FC\" /></Call>", null, Op(21) + Con(31, "en")));
            File.WriteAllText(Path.Combine(export, "PLC_Line_A", "PLC tags", "Sim tags.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Sim tags</Name></AttributeList>" +
                "<ObjectList><SW.Tags.PlcTag ID=\"1\" CompositionName=\"Tags\"><AttributeList><DataTypeName>Bool</DataTypeName><LogicalAddress>%I5.0</LogicalAddress><Name>Part_Present</Name></AttributeList></SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable></Document>");
            Call("offline_open", new JsonObject { ["folder"] = export });
            JsonNode Ask(string operand) => Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = operand });
            string[] Lines(JsonNode answer, string key) => answer[key]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();

            const string nothing = ": not written by the PLC program here (written by the HMI, another PLC, or online)";
            var never = Ask("Never_On");
            Assert.Equal(new[]
            {
                "Sim_Logic, network 5: on when \"Part_Present\" AND false (a fixed FALSE is wired in: this is never true)",
                "  \"Part_Present\": an input (%I5.0): it comes from the plant. The program writes it too (a simulation or test block, for example):",
                "  \"Part_Present\": Sim_Logic, network 2: on when \"Sim_On\"; skipped when NOT \"Sim_On\" (network 1 jumps over it to SIM_END)",
                "    \"Sim_On\"" + nothing,
            }, Lines(never, "trace"));
            Assert.Equal(new[] { "Sim_Logic: called in Sim_Caller, network 1 when \"Sim_Allowed\"" }, Lines(never, "called"));
            Assert.Equal(new[]
            {
                "the program only resets it; what sets it is not in this export (the HMI, another PLC, or a write of the whole structure)",
                "Sim_Logic, network 3: reset (R) when \"Enable_TON\".Q",                              // the label's own network is not jumped over
                "  \"Enable_TON\".Q: Sim_Logic, network 4: is output Q of TON (PT T#3S), started by \"Enable_Key\"",
                "    \"Enable_Key\"" + nothing,
            }, Lines(Ask("Only_Reset"), "trace"));
            // first met at the last level (through the timer), then again one level up: there its own conditions are listed
            Assert.Equal(new[]
            {
                "Sim_Logic, network 7: on when \"Late_TON\".Q AND \"Late_Start\"",
                "  \"Late_TON\".Q: Sim_Logic, network 6: is output Q of TON (PT T#3S), started by \"Late_Start\"",
                "    \"Late_Start\": Sim_Logic, network 8: on when \"Enable_Key\"",
                "  \"Late_Start\": Sim_Logic, network 8: on when \"Enable_Key\"",
                "    \"Enable_Key\"" + nothing,
            }, Lines(Ask("Late_Output"), "trace"));
            Assert.Equal(new[] { "an input (%I5.0): it comes from the plant. The program writes it too (a simulation or test block, for example):" }, Lines(Ask("Part_Present"), "trace").Take(1));
            Assert.Equal(new[] { "not written by the PLC program here (written by the HMI, another PLC, or online)" }, Lines(Ask("Sim_Allowed"), "trace"));

            File.Delete(Path.Combine(blocks, "Sim_Caller.xml"));
            Call("offline_open", new JsonObject { ["folder"] = export });
            Assert.Equal(new[] { "Sim_Logic: no block in this export calls it: unless a library block does, it never runs" }, Lines(Ask("Never_On"), "called"));
        }

        [Fact]
        public void An_inversion_at_any_pin_is_said_and_drawn_and_a_blocks_own_name_is_traced_in_its_block()
        {
            // ten real blocks checked statement by statement, 2026-12-29: a coil with an inverted input read "on when X" where it is "on when NOT X"
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            string Acc(int uid, string name, string scope = "GlobalVariable") => "<Access Scope=\"" + scope + "\" UId=\"" + uid + "\"><Symbol><Component Name=\"" + name + "\" /></Symbol></Access>";
            string Con(int uid, string pin) => "<NameCon UId=\"" + uid + "\" Name=\"" + pin + "\" />";
            string Op(int uid) => "<IdentCon UId=\"" + uid + "\" />";
            string Part(string name, int uid, string negated = null, string inside = "") => "<Part Name=\"" + name + "\" UId=\"" + uid + "\">" + inside + (negated == null ? "" : "<Negated Name=\"" + negated + "\" />") + "</Part>";
            const string two = "<TemplateValue Name=\"Card\" Type=\"Cardinality\">2</TemplateValue>";
            string Unit(int id, string parts, string label, params string[] wires) =>
                "<SW.Blocks.CompileUnit ID=\"" + id + "\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5\">" +
                (label == null ? "" : "<Labels><LabelDeclaration UId=\"90\"><Label Name=\"" + label + "\" /></LabelDeclaration></Labels>") + "<Parts>" + parts + "</Parts><Wires>" +
                string.Concat(wires.Select((w, i) => "<Wire UId=\"" + (60 + i) + "\">" + w + "</Wire>")) + "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>";
            void Fc(string name, int number, params string[] units) => File.WriteAllText(Path.Combine(blocks, name + ".xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" />" +
                "<SW.Blocks.FC ID=\"0\"><AttributeList><Name>" + name + "</Name><Number>" + number + "</Number><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList><ObjectList>" + string.Concat(units) + "</ObjectList></SW.Blocks.FC></Document>");
            // two inputs, an AND with an inversion somewhere, a coil with one somewhere
            string And(int id, string output, string andPin, string coilPin, string label = null) => Unit(id, Acc(21, "ZZ_A") + Acc(22, "ZZ_B") + Acc(23, output) + Part("A", 31, andPin, two) + Part("Coil", 32, coilPin), label,
                Op(21) + Con(31, "in1"), Op(22) + Con(31, "in2"), Con(31, "out") + Con(32, "in"), Op(23) + Con(32, "operand"));
            Fc("ZZ_Inverted", 940,
                Unit(1, Acc(21, "ZZ_A") + Acc(22, "ZZ_Q1") + Part("Coil", 31, "in"), null, Op(21) + Con(31, "in"), Op(22) + Con(31, "operand")),
                And(2, "ZZ_Q2", null, "in"),
                And(3, "ZZ_Q3", "out", null),
                And(4, "ZZ_Q4", "out", "in"),
                Unit(5, Acc(21, "ZZ_A") + Acc(22, "ZZ_B") + Acc(23, "ZZ_Q5") + Part("Sr", 31, "r1"), null, Op(21) + Con(31, "s"), Op(22) + Con(31, "r1"), Op(23) + Con(31, "operand")),
                Unit(6, Acc(21, "ZZ_A") + Acc(22, "ZZ_Q6") + "<Access Scope=\"TypedConstant\" UId=\"23\"><Constant><ConstantValue>T#3S</ConstantValue></Constant></Access>" +
                        Part("TON", 31, "IN", "<Instance Scope=\"GlobalVariable\" UId=\"33\"><Component Name=\"ZZ_T\" /></Instance>") + Part("Coil", 32), null, Op(21) + Con(31, "IN"), Op(23) + Con(31, "PT"), Con(31, "Q") + Con(32, "in"), Op(22) + Con(32, "operand")),
                Unit(7, Acc(21, "ZZ_A") + "<Access Scope=\"Label\" UId=\"22\"><Label Name=\"ZEND\" /></Access>" + Part("Jump", 31, "in"), null, Op(21) + Con(31, "in"), Op(22) + Con(31, "label")),
                Unit(8, Acc(21, "ZZ_B") + Acc(22, "ZZ_Q8") + Part("Coil", 31), null, Op(21) + Con(31, "in"), Op(22) + Con(31, "operand")),
                And(9, "ZZ_Q9", null, null, "ZEND"));
            Fc("ZZ_Caller", 941, Unit(1, Acc(21, "ZZ_A") + "<Call UId=\"31\"><CallInfo Name=\"ZZ_Inverted\" BlockType=\"FC\" /><Negated Name=\"en\" /></Call>", null, Op(21) + Con(31, "en")));
            string Own(int id, string from) => Unit(id, Acc(21, from) + Acc(22, "fault", "LocalVariable") + Part("Coil", 31), null, Op(21) + Con(31, "in"), Op(22) + Con(31, "operand"));
            Fc("ZZ_InOut", 944, Unit(1, Acc(21, "ZZ_Q10") + "<Call UId=\"31\"><CallInfo Name=\"ZZ_Robot\" BlockType=\"FC\"><Parameter Name=\"finished\" Section=\"InOut\" Type=\"Bool\" /></CallInfo></Call>", null, Op(21) + Con(31, "finished")));
            Fc("ZZ_Own_1", 942, Own(1, "ZZ_A"));
            Fc("ZZ_Own_2", 943, Own(1, "ZZ_B"));
            Call("offline_open", new JsonObject { ["folder"] = export });
            JsonNode Ask(string operand) => Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = operand });
            string First(string operand) => Ask(operand)["trace"]![0]!.GetValue<string>();

            Assert.Equal("ZZ_Inverted, network 1: on when NOT \"ZZ_A\"", First("ZZ_Q1"));
            Assert.Equal("ZZ_Inverted, network 2: on when NOT (\"ZZ_A\" AND \"ZZ_B\")", First("ZZ_Q2"));
            Assert.Equal("ZZ_Inverted, network 3: on when NOT (\"ZZ_A\" AND \"ZZ_B\")", First("ZZ_Q3"));
            Assert.Equal("ZZ_Inverted, network 4: on when NOT (NOT (\"ZZ_A\" AND \"ZZ_B\"))", First("ZZ_Q4"));
            Assert.Equal("ZZ_Inverted, network 5: set when \"ZZ_A\"; reset when NOT \"ZZ_B\" (reset wins)", First("ZZ_Q5"));
            Assert.Equal("ZZ_Inverted, network 6: on when output Q of TON (PT T#3S), started by NOT \"ZZ_A\"", First("ZZ_Q6"));
            Assert.Equal("ZZ_Inverted, network 8: on when \"ZZ_B\"; skipped when NOT \"ZZ_A\" (network 7 jumps over it to ZEND)", First("ZZ_Q8"));
            Assert.Equal("ZZ_Inverted: called in ZZ_Caller, network 1 when NOT \"ZZ_A\"", Assert.Single(Ask("ZZ_Q1")["called"]!.AsArray())!.GetValue<string>());

            Assert.Equal("ZZ_InOut, network 1: is wired to the in/out parameter finished of \"ZZ_Robot\", which can write it inside; offline_check what='why_off' operand='ZZ_Robot#finished' shows where", First("ZZ_Q10"));

            // drawn: a circle at the inverted output as at the inverted input
            var drawn = TiaMcpBridge.Viewer.SimaticMl.Parse(File.ReadAllText(Path.Combine(blocks, "ZZ_Inverted.xml"))).Networks;
            int Circles(int network) => TiaMcpBridge.Viewer.NetworkLayout.Build(drawn[network - 1], "FBD").Items.OfType<TiaMcpBridge.Viewer.CirclePrim>().Count();
            Assert.Equal(new[] { 1, 1, 1, 2, 0 }, new[] { 1, 2, 3, 4, 9 }.Select(Circles));

            // #fault is every block's own
            var (isError, which) = CallRaw("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = "#fault" });
            Assert.True(isError);
            Assert.Contains("operand='ZZ_Own_1#fault' (ZZ_Own_1, ZZ_Own_2)", which);
            foreach (var said in new[] { "ZZ_Own_2#fault", "\"ZZ_Own_2\".#fault" })
            {
                var own = Ask(said);
                Assert.Equal("ZZ_Own_2#fault", own["operand"]!.GetValue<string>());
                Assert.StartsWith("#fault is written in 1 place;", own["result"]!.GetValue<string>());
                Assert.Equal("ZZ_Own_2, network 1: on when \"ZZ_B\"", own["trace"]![0]!.GetValue<string>());
            }
        }

        [Fact]
        public void Why_off_follows_a_timer_called_in_SCL_to_what_starts_it()
        {
            // planted faults, 2026-12-28: "set inside that FB (a library block … look inside it in TIA Portal)" for a timer two lines above
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            string Db(string name, string of) => "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks.InstanceDB ID=\"0\"><AttributeList><InstanceOfName>" + of +
                "</InstanceOfName><Name>" + name + "</Name><Number>950</Number><ProgrammingLanguage>DB</ProgrammingLanguage></AttributeList></SW.Blocks.InstanceDB></Document>";
            File.WriteAllText(Path.Combine(blocks, "ZZ_T1.xml"), Db("ZZ_T1", "TON_TIME"));
            File.WriteAllText(Path.Combine(blocks, "ZZ_Own_DB.xml"), Db("ZZ_Own_DB", "ZZ_Own"));
            File.WriteAllText(Path.Combine(blocks, "ZZ_Own.scl"), "FUNCTION_BLOCK \"ZZ_Own\"\nVERSION : 0.1\nBEGIN\n   ;\nEND_FUNCTION_BLOCK\n");
            File.WriteAllText(Path.Combine(blocks, "ZZ_Timers.scl"),
                "FUNCTION_BLOCK \"ZZ_Timers\"\nVERSION : 0.1\n   VAR\n      late {InstructionName := 'TOF_TIME'; LibVersion := '1.0'} : TOF_TIME;\n   END_VAR\nBEGIN\n" +
                "   // \"ZZ_T1\".TP(IN := \"ZZ_Old\", PT := T#9S);\n" +
                "   \"ZZ_T1\".TON(IN := \"ZZ_Start\" AND (\"ZZ_Door\" OR #late.Q),   // the door\n               PT := T#0S);\n" +
                "   #late(IN := \"ZZ_Start\", PT := T#2S);\n" +
                "   \"ZZ_Own_DB\"(IN := \"ZZ_Start\", PT := T#5S);\n" +
                "   \"ZZ_Fan\" := \"ZZ_T1\".Q;\n   \"ZZ_Lamp\" := \"ZZ_Own_DB\".Q;\nEND_FUNCTION_BLOCK\n");
            File.WriteAllText(Path.Combine(export, "PLC_Line_A", "PLC tags", "ZZ tags.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>ZZ tags</Name></AttributeList>" +
                "<ObjectList><SW.Tags.PlcTag ID=\"1\" CompositionName=\"Tags\"><AttributeList><DataTypeName>Real</DataTypeName><LogicalAddress>%MD104</LogicalAddress><Name>ZZ_Level</Name></AttributeList></SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable></Document>");
            Call("offline_open", new JsonObject { ["folder"] = export });
            string[] Trace(string operand) => Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = operand })["trace"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();

            var fan = Trace("ZZ_Fan");
            Assert.Equal("  \"ZZ_T1\".Q: ZZ_Timers, line 8: is output Q of TON (PT T#0S), started by \"ZZ_Start\" AND (\"ZZ_Door\" OR #late.Q)", fan[1]);
            Assert.Contains("    #late.Q: ZZ_Timers, line 10: is output Q of TOF (PT T#2S), started by \"ZZ_Start\"", fan);
            Assert.DoesNotContain(fan, l => l.Contains("ZZ_Old") || l.Contains("library block"));
            Assert.Contains("the instance DB of \"ZZ_Own\": set inside that FB", Trace("ZZ_Lamp")[1]);      // an own FB with the same pins is no timer
            Assert.Equal(new[] { "a memory value (%MD104) no block writes: the HMI, another PLC or online" }, Trace("ZZ_Level"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Interlock_inputs_wired_to_a_constant_or_left_open_are_listed_safety_first(bool messages)
        {
            // reviewer, 2026-12-20: a bypass left in the code
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            string Document(string name, string language, string type, string attributes, string objects) =>
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks." + type + " ID=\"0\"><AttributeList>" + attributes +
                "<Name>" + name + "</Name><Number>430</Number><ProgrammingLanguage>" + language + "</ProgrammingLanguage></AttributeList><ObjectList>" + objects + "</ObjectList></SW.Blocks." + type + "></Document>";
            string Network(string language, string parts, string wires) =>
                "<SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v4\">" +
                "<Parts>" + parts + "</Parts><Wires>" + wires + "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>" + language + "</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>";
            string Bool(int uid, string value) => "<Access Scope=\"LiteralConstant\" UId=\"" + uid + "\"><Constant><ConstantType>Bool</ConstantType><ConstantValue>" + value + "</ConstantValue></Constant></Access>";
            string Global(int uid, string name) => "<Access Scope=\"GlobalVariable\" UId=\"" + uid + "\"><Symbol><Component Name=\"" + name + "\" /></Symbol></Access>";
            string Wire(int uid, string pin) => "<Wire UId=\"" + (uid + 100) + "\"><IdentCon UId=\"" + uid + "\" /><NameCon UId=\"50\" Name=\"" + pin + "\" /></Wire>";
            string Open(int uid, string pin) => "<Wire UId=\"" + uid + "\"><OpenCon UId=\"" + (uid + 100) + "\" /><NameCon UId=\"50\" Name=\"" + pin + "\" /></Wire>";
            string Pin(string name, string type = "Bool", string section = "Input") => "<Parameter Name=\"" + name + "\" Section=\"" + section + "\" Type=\"" + type + "\" />";
            string ValveCall(string instance, string negated = "") =>
                "<Call UId=\"50\"><CallInfo Name=\"Valve_Box\" BlockType=\"FB\"><Instance Scope=\"GlobalVariable\" UId=\"51\"><Component Name=\"" + instance + "\" /></Instance>" +
                Pin("Start") + Pin("Interlock") + Pin("Release_Open") + Pin("In7") + Pin("Enable_Time", "Time") + Pin("Bypass_Active", "Bool", "Output") + "</CallInfo>" + negated + "</Call>";
            File.WriteAllText(Path.Combine(blocks, "Valve_Box.xml"), Document("Valve_Box", "FBD", "FB",
                "<Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"Input\"><Member Name=\"In7\" Datatype=\"Bool\"><Comment>" +
                "<MultiLanguageText Lang=\"en-US\">Door bypass</MultiLanguageText></Comment></Member></Section></Sections></Interface>", ""));
            File.WriteAllText(Path.Combine(blocks, "Valves_Call.xml"), Document("Valves_Call", "FBD", "FC", "",
                // 1: Start is no interlock, the release is wired to a real tag, In7 is a bypass by its comment
                Network("FBD", Bool(21, "TRUE") + Bool(22, "TRUE") + Global(23, "Door_Closed") + Bool(24, "FALSE") + ValveCall("Valve_3_DB"),
                        Wire(21, "Start") + Wire(22, "Interlock") + Wire(23, "Release_Open") + Wire(24, "In7")) +
                // 2: constant by its name, inverted at the input, one left open
                Network("FBD", Global(21, "AlwaysTRUE") + Bool(22, "true") + ValveCall("Valve_4_DB", "<Negated Name=\"Release_Open\" />"),
                        Wire(21, "Interlock") + Wire(22, "Release_Open") + Open(60, "In7"))));
            File.WriteAllText(Path.Combine(blocks, "F_Valves.xml"), Document("F_Valves", "F_FBD", "FC", "",
                Network("F_FBD", Bool(21, "TRUE") + Global(22, "Door_Closed") + ValveCall("F_Valve_DB"), Wire(21, "Interlock") + Wire(22, "Release_Open") + Wire(22, "In7"))));
            // a message block's enable: TRUE only switches it on (counted, not listed); FALSE switches it off (listed); a release of it stays
            string Alarm(string pin, string value, string called = "Send_Alarm") => Network("FBD", Bool(21, value) + "<Call UId=\"50\"><CallInfo Name=\"" + called + "\" BlockType=\"FC\">" + Pin(pin) + "</CallInfo></Call>", Wire(21, pin));
            if (messages) File.WriteAllText(Path.Combine(blocks, "Messages.xml"), Document("Messages", "FBD", "FC", "", Alarm("enableIn", "TRUE") + Alarm("enableIn", "TRUE") + Alarm("enableIn", "FALSE") + Alarm("Release", "TRUE") +
                Alarm("enableIn", "TRUE", "Pilot_Valve") + Alarm("enableIn", "TRUE", "Rückmeldung_Ventil")));     // "iot" and "Meldung" inside a word: no message blocks
            File.WriteAllText(Path.Combine(blocks, "Valves_Text.scl"),
                "FUNCTION \"Valves_Text\" : Void\nVERSION : 0.1\nBEGIN\n   // \"Valve_Box\"(Interlock := TRUE);\n   #Enable := TRUE;\n   \"Valve_5_DB\"(Start := (#a AND #b),\n" +
                "                Interlock := TRUE,   // until the sensor is there\n                Release_Open := \"Door_Closed\");\nEND_FUNCTION\n");
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "interlocks" });
            if (messages)
            {
                Assert.StartsWith("10 inputs that look", answer["result"]!.GetValue<string>());
                Assert.Equal("2 enable inputs of message or communication blocks always TRUE, so switched on: not listed (Send_Alarm: enableIn in 2 calls).", answer["messages_on"]!.GetValue<string>());
                Assert.Equal(new[] { "network 3, Send_Alarm: the input enableIn is always FALSE", "network 4, Send_Alarm: the input Release is always TRUE",
                                     "network 5, Pilot_Valve: the input enableIn is always TRUE", "network 6, Rückmeldung_Ventil: the input enableIn is always TRUE" },
                             answer["by_block"]!["Messages"]!.AsArray().Select(l => l!.GetValue<string>()));
                return;
            }
            Assert.Null(answer["messages_on"]);
            Assert.StartsWith("6 inputs that look like an interlock, release, enable or bypass are always TRUE or FALSE, in 4 blocks (2 in safety blocks, listed first).", answer["result"]!.GetValue<string>());
            var by = answer["by_block"]!.AsObject();
            Assert.Equal(new[] { "F_Guard (safety)", "F_Valves (safety)", "Valves_Call", "Valves_Text" }, by.Select(b => b.Key));
            string[] Lines(string block) => by[block]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.EndsWith("the input Enable is always TRUE", Assert.Single(Lines("F_Guard (safety)")));                  // the fixture's own
            Assert.Equal(new[] { "network 1, Valve_Box (\"F_Valve_DB\"): the input Interlock is always TRUE" }, Lines("F_Valves (safety)"));
            Assert.Equal(new[]
            {
                "network 1, Valve_Box (\"Valve_3_DB\"): the input Interlock is always TRUE",
                "network 2, Valve_Box (\"Valve_4_DB\"): the input Interlock is always TRUE (wired to \"AlwaysTRUE\")",
                "network 2, Valve_Box (\"Valve_4_DB\"): the input Release_Open is always FALSE (inverted at the input)",
            }, Lines("Valves_Call"));
            Assert.Equal(new[] { "line 7, \"Valve_5_DB\": the input Interlock is always TRUE" }, Lines("Valves_Text"));      // not the comment, not the assignment
            Assert.Equal(new[] { "Valve_Box: In7 (Door bypass) not wired in 1 call, keeps FALSE; wired in 2 (Valves_Call)" }, answer["left_open"]!.AsArray().Select(l => l!.GetValue<string>()));
            Assert.Equal("1 bypass input always FALSE, so switched off: not listed.", answer["bypasses_off"]!.GetValue<string>());      // In7, a bypass by its comment
            Assert.Contains("For review only", answer["review_only"]!.GetValue<string>());

            var two = Call("offline_check", new JsonObject { ["what"] = "interlocks", ["limit"] = 2 });
            Assert.Equal("4 more: limit=6 lists all.", two["left_out"]!.GetValue<string>());
            var all = Call("offline_check", new JsonObject { ["what"] = "all" })["most_important_first"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
            Assert.Equal("safety blocks with an interlock, release or bypass input wired to TRUE or FALSE: 2", all[0]);
            Assert.Contains("interlock, release, enable or bypass inputs wired to TRUE or FALSE: 4", all);
            Assert.Contains("  F_Valves (safety), network 1, Valve_Box (\"F_Valve_DB\"): the input Interlock is always TRUE", all);
            // an open bypass that keeps FALSE is off: only counted
            Assert.Contains("interlock, release, enable or bypass inputs not wired, though most calls wire them or they keep TRUE: none (1 more left open). offline_check what='interlocks' lists them.", all);

            // a planted fault, 2026-12-28: a valve's release left open. Two other calls wire it; and In7 now keeps TRUE in the instance DB
            var calls = Path.Combine(blocks, "Valves_Call.xml");
            Replace(calls, Wire(22, "Release_Open"), Open(61, "Release_Open"));
            File.WriteAllText(Path.Combine(blocks, "Valves_Call_2.xml"), Document("Valves_Call_2", "FBD", "FC", "", Network("FBD", Global(23, "Door_Closed") + ValveCall("Valve_6_DB"), Wire(23, "Interlock") + Wire(23, "Release_Open") + Wire(23, "In7"))));
            File.WriteAllText(Path.Combine(blocks, "Valve_4_DB.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks.InstanceDB ID=\"0\"><AttributeList><InstanceOfName>Valve_Box</InstanceOfName>" +
                "<Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"Input\"><Member Name=\"In7\" Datatype=\"Bool\"><StartValue>true</StartValue></Member></Section></Sections></Interface>" +
                "<Name>Valve_4_DB</Name><Number>77</Number><ProgrammingLanguage>DB</ProgrammingLanguage></AttributeList></SW.Blocks.InstanceDB></Document>");
            OfflineExports.CloseAll();
            Call("offline_open", new JsonObject { ["folder"] = export });
            all = Call("offline_check", new JsonObject { ["what"] = "all" })["most_important_first"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
            var at = all.IndexOf("interlock, release, enable or bypass inputs not wired, though most calls wire them or they keep TRUE: 2");
            Assert.True(at > 0, string.Join("\n", all));
            Assert.Equal(new[]
            {
                "  Valves_Call, network 2, Valve_Box (\"Valve_4_DB\"): the input Release_Open is not wired, keeps FALSE; 3 of its 4 calls wire it",
                "  Valves_Call, network 2, Valve_Box (\"Valve_4_DB\"): the input In7 (Door bypass) is not wired, keeps TRUE; 3 of its 4 calls wire it",
            }, all.Skip(at + 1).Take(2));
        }

        /// <summary>
        /// Item 38: on a real PLC 23 of 26 calls wire an input only to the same member of their own instance DB, which nothing writes. The three open ones were reported, though all 26 behave alike.
        /// Each case: how the two other calls wire Release, what is in the third's DB, and what is said about the third, whose Release is open.
        /// </summary>
        [Theory]
        [InlineData("own", "", "left out")]                              // the same as open
        [InlineData("own", "TRUE", "keeps TRUE; 2 more wire it to what it keeps anyway")]      // nobody changes it, but it never blocks
        [InlineData("own", "written", "keeps FALSE; 2 of its 3 calls wire it (2 through the instance DB, which the program writes)")]
        [InlineData("own", "block writes", "Lock_Box, network 1 writes it in the instance DB; 2 of its 3 calls wire it (2 through the instance DB, which the program writes)")]
        [InlineData("own", "open written", "Writer, network 1 writes it in the instance DB; 2 more wire it to what it keeps anyway", false)]
        [InlineData("own", "no DBs", "keeps FALSE; 2 of its 3 calls wire it")]                  // not known whether they differ: said
        [InlineData("own inverted", "", "keeps FALSE; 2 of its 3 calls wire it")]
        [InlineData("another's", "", "keeps FALSE; 2 of its 3 calls wire it")]
        [InlineData("FALSE", "", "left out")]                            // a constant equal to the start value
        [InlineData("TRUE", "", "keeps FALSE; 2 of its 3 calls wire it")]
        [InlineData("tag", "", "keeps FALSE; 2 of its 3 calls wire it")]
        [InlineData("own", "safety", "keeps FALSE; 2 of its 3 calls wire it")]                  // never taken out
        [InlineData("own", "multi", "left out")]
        [InlineData("own", "multi, no DBs", "keeps FALSE; 2 of its 3 calls wire it")]
        [InlineData("own", "multi, written", "keeps FALSE; 2 of its 3 calls wire it (2 through the instance DB, which the program writes)")]
        public void An_open_input_is_worth_a_look_only_when_the_other_calls_can_differ(string others, string how, string said, bool listed = true)
        {
            var export = CopyFixture();
            var blocks = Path.Combine(export, "PLC_Line_A", "Program blocks");
            bool multi = how.StartsWith("multi"), safety = how == "safety";
            var language = safety ? "F_FBD" : "FBD";
            const string V5 = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
            void Block(string name, string type, string lang, string attributes, string networks) => File.WriteAllText(Path.Combine(blocks, name + ".xml"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks." + type + " ID=\"0\"><AttributeList>" + attributes + "<Name>" + name +
                "</Name><Number>430</Number><ProgrammingLanguage>" + lang + "</ProgrammingLanguage></AttributeList><ObjectList>" + networks + "</ObjectList></SW.Blocks." + type + "></Document>");
            string Network(string parts, string wires) =>
                "<SW.Blocks.CompileUnit ID=\"1\" CompositionName=\"CompileUnits\"><AttributeList><NetworkSource><FlgNet xmlns=\"http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v4\">" +
                "<Parts>" + parts + "</Parts><Wires>" + wires + "</Wires></FlgNet></NetworkSource><ProgrammingLanguage>" + language + "</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit>";
            string Sections(string section, string members) => "<Interface><Sections xmlns=\"" + V5 + "\"><Section Name=\"" + section + "\">" + members + "</Section></Sections></Interface>";
            string Release(string start = "") => "<Member Name=\"Release\" Datatype=\"Bool\">" + (start == "" ? "" : "<StartValue>" + start + "</StartValue>") + "</Member>";
            string Symbol(int uid, bool local, params string[] path) => "<Access Scope=\"" + (local ? "LocalVariable" : "GlobalVariable") + "\" UId=\"" + uid + "\"><Symbol>" + string.Concat(path.Select(c => "<Component Name=\"" + c + "\" />")) + "</Symbol></Access>";
            string Coil(bool local, params string[] path) => Network(Symbol(21, local, path) + "<Part Name=\"Coil\" UId=\"22\" />",
                "<Wire UId=\"31\"><Powerrail /><NameCon UId=\"22\" Name=\"in\" /></Wire><Wire UId=\"32\"><IdentCon UId=\"21\" /><NameCon UId=\"22\" Name=\"operand\" /></Wire>");
            string Lock(string instance, string wiring)
            {
                var call = "<Call UId=\"50\"><CallInfo Name=\"Lock_Box\" BlockType=\"FB\"><Instance Scope=\"" + (multi ? "LocalVariable" : "GlobalVariable") + "\" UId=\"51\"><Component Name=\"" + instance +
                           "\" /></Instance><Parameter Name=\"Release\" Section=\"Input\" Type=\"Bool\" /></CallInfo>" + (wiring == "own inverted" ? "<Negated Name=\"Release\" />" : "") + "</Call>";
                if (wiring == "open") return Network(call, "<Wire UId=\"60\"><OpenCon UId=\"61\" /><NameCon UId=\"50\" Name=\"Release\" /></Wire>");
                var from = wiring.StartsWith("own") ? Symbol(21, multi, instance, "Release") : wiring == "another's" ? Symbol(21, multi, "Other_DB", "Release") : wiring == "tag" ? Symbol(21, false, "Door_Closed")
                         : "<Access Scope=\"LiteralConstant\" UId=\"21\"><Constant><ConstantType>Bool</ConstantType><ConstantValue>" + wiring + "</ConstantValue></Constant></Access>";
                return Network(from + call, "<Wire UId=\"60\"><IdentCon UId=\"21\" /><NameCon UId=\"50\" Name=\"Release\" /></Wire>");
            }
            Block("Lock_Box", "FB", language, Sections("Input", Release(how == "TRUE" ? "true" : "")), how == "block writes" ? Coil(true, "Release") : "");
            var calls = Lock("Lock_1", others) + Lock("Lock_2", others) + Lock("Lock_3", "open");
            string Inside(string name) => "<Member Name=\"" + name + "\" Datatype=\"&quot;Lock_Box&quot;\"><Sections><Section Name=\"Input\">" + Release() + "</Section></Sections></Member>";
            Block("Locks", multi ? "FB" : "FC", language, multi ? Sections("Static", Inside("Lock_1") + Inside("Lock_2") + Inside("Lock_3")) : "", calls);
            void Db(string name, string of, string sections) => Block(name, "InstanceDB", "DB", "<InstanceOfName>" + of + "</InstanceOfName>" + sections, "");
            if (multi && how != "multi, no DBs") Db("Locks_DB", "Locks", Sections("Static", Inside("Lock_1") + Inside("Lock_2") + Inside("Lock_3")));
            if (!multi && how != "no DBs") foreach (var db in new[] { "Lock_1", "Lock_2", "Lock_3" }) Db(db, "Lock_Box", Sections("Input", Release()));
            var written = how == "written" ? Coil(false, "Lock_1", "Release") + Coil(false, "Lock_2", "Release") : how == "open written" ? Coil(false, "Lock_3", "Release")
                        : how == "multi, written" ? Coil(false, "Locks_DB", "Lock_1", "Release") + Coil(false, "Locks_DB", "Lock_2", "Release") : "";
            if (written != "") Block("Writer", "FC", language, "", written);

            Call("offline_open", new JsonObject { ["folder"] = export });
            var all = Call("offline_check", new JsonObject { ["what"] = "all" })["most_important_first"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
            var line = all.SingleOrDefault(l => l.Contains("Lock_Box") && l.Contains("the input Release is not wired"));
            var head = all.Single(l => l.StartsWith("interlock, release, enable or bypass inputs not wired"));
            var interlocks = Call("offline_check", new JsonObject { ["what"] = "interlocks" });
            var open = interlocks["left_open"]!.AsArray().Select(l => l!.GetValue<string>()).Single(l => l.StartsWith("Lock_Box: Release"));
            if (said == "left out")
            {
                Assert.Null(line);
                // still counted, with the reason, and once per block in the full list
                Assert.Contains("1 of them not named because the calls that wire the input do not change it, as far as the export shows: an HMI or another PLC can", head);
                Assert.Equal("Lock_Box: Release not wired in 1 call" + (others == "own" ? " and wired only to its own instance DB in 2 calls, keeps FALSE" : ", keeps FALSE; wired to a constant equal to that in 2") + " (Locks)", open);
                Assert.Contains("an HMI or another PLC can", interlocks["same_as_open_note"]!.GetValue<string>());
                return;
            }
            Assert.DoesNotContain("not named because", listed ? head : "");
            if (!listed) { Assert.Null(line); Assert.Contains("Writer, network 1 writes it in the instance DB", open); return; }
            Assert.EndsWith("the input Release is not wired, " + said, line);
        }

        /// <summary>What the network says about the input stands beside the finding.</summary>
        [Fact]
        public void The_comment_that_names_an_open_input_is_shown()
        {
            var net = new TiaMcpBridge.Viewer.Network { Title = "Gate 3", Comment = "Lock of the gate\nRelease: only from the robot, else open\nReleased is another word" };
            Assert.Equal("Release: only from the robot, else open", TiaMcpBridge.Offline.OfflineInterlocks.Says(net, "Release"));
            Assert.Null(TiaMcpBridge.Offline.OfflineInterlocks.Says(net, "Enable"));
        }

        [Fact]
        public void A_limit_shows_the_comment_of_what_it_is_compared_with()
        {
            // a planted fault, 2026-12-28: the tag's comment says bar, the code compares with 6000.0 (mbar)
            var export = CopyFixture();
            var plc = Path.Combine(export, "PLC_Line_A");
            var tags = Path.Combine(plc, "PLC tags", "Outputs Line A.xml");
            var text = File.ReadAllText(tags);
            var end = text.LastIndexOf("</ObjectList>", StringComparison.Ordinal);
            File.WriteAllText(tags, text.Substring(0, end) + "<SW.Tags.PlcTag ID=\"F01\" CompositionName=\"Tags\"><AttributeList><DataTypeName>Real</DataTypeName><LogicalAddress>%MD900</LogicalAddress><Name>Air_Pressure</Name></AttributeList><ObjectList>" +
                "<MultilingualText ID=\"F02\" CompositionName=\"Comment\"><ObjectList><MultilingualTextItem ID=\"F03\" CompositionName=\"Items\"><AttributeList><Culture>en-US</Culture><Text>Air pressure in bar</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList></SW.Tags.PlcTag>" + text.Substring(end));
            File.WriteAllText(Path.Combine(plc, "Program blocks", "Limits.scl"),
                "FUNCTION \"Limits\" : Void\nVERSION : 0.1\n   VAR_INPUT \n      Level : Real;   // Level in mm\n      Plain : Real;\n   END_VAR\nBEGIN\n   \"Ok\" := \"Air_Pressure\" > 6000.0;\n   \"Low\" := 12.5 > #Level;\n   \"High\" := #Plain > 3.0;\n   \"Slow\" := \"Tank_DB\".tank.level < 40;\nEND_FUNCTION\n");
            File.WriteAllText(Path.Combine(plc, "Program blocks", "Tank_DB.xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document><Engineering version=\"V20\" /><SW.Blocks.GlobalDB ID=\"0\"><AttributeList>" +
                "<Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\"><Section Name=\"Static\"><Member Name=\"tank\" Datatype=\"Struct\"><Member Name=\"level\" Datatype=\"Int\"><Comment>" +
                "<MultiLanguageText Lang=\"en-US\">Fill level in %</MultiLanguageText></Comment></Member></Member></Section></Sections></Interface>" +
                "<Name>Tank_DB</Name><Number>78</Number><ProgrammingLanguage>DB</ProgrammingLanguage></AttributeList></SW.Blocks.GlobalDB></Document>");
            Call("offline_open", new JsonObject { ["folder"] = export });
            var answer = Call("offline_check", new JsonObject { ["what"] = "timers_and_limits" });
            Assert.Equal(new[] { "line 8: \"Air_Pressure\" > 6000.0 // Air pressure in bar", "line 9: 12.5 > #Level // Level in mm", "line 10: #Plain > 3.0", "line 11: \"Tank_DB\".tank.level < 40 // Fill level in %" },
                         answer["by_block"]!["Limits"]!.AsArray().Select(l => l!.GetValue<string>()));
            Assert.Contains("does not judge", answer["comments"]!.GetValue<string>());
        }

        [Fact]
        public void Timers_and_limits_are_read_once_per_reading_of_the_export_and_again_when_its_files_change()
        {
            // reviewer, 2026-12-18: 3 to 4 s on every call on a real PLC, 7 to 9 s on one twice that size, and what='all' asks it
            // each time; read once per reading of the export, as the cross-reference is, and anew when its files change (2026-12-21)
            var export = CopyFixture();
            var file = Path.Combine(export, "PLC_Line_A", "Program blocks", "Door_Logic.xml");
            File.WriteAllText(file, File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml")));
            Call("offline_open", new JsonObject { ["folder"] = export });
            string Presets() => Call("offline_check", new JsonObject { ["what"] = "timers_and_limits" }).ToJsonString();
            Assert.Contains("T#2S", Presets());

            File.WriteAllText(file, File.ReadAllText(file).Replace("T#2S", "T#5S"));
            var changed = Call("offline_check", new JsonObject { ["what"] = "timers_and_limits" });     // read again: the folder changed (reviewer, 2026-12-21)
            Assert.Contains("T#5S", changed.ToJsonString());
            Assert.DoesNotContain("T#2S", changed.ToJsonString());
            Assert.Equal("The export changed since it was opened; this answer is from the new files.", changed["export_changed"]!.GetValue<string>());
            Assert.Null(Call("offline_check", new JsonObject { ["what"] = "timers_and_limits" })["export_changed"]);   // said once
            Call("offline_open", new JsonObject { ["folder"] = export });
            Assert.Contains("T#5S", Presets());
            Assert.DoesNotContain("T#2S", Presets());
        }

        [Fact]
        public void Exports_from_TIA_Portal_V20_and_V21_read_alike_and_compare_without_version_noise()
        {
            // reviewer, 2026-12-17: plants keep projects in several versions. The same made-up blocks, written into empty
            // projects and exported by TIA Portal V20 and V21 on the VM (2026-12-18); V21 adds UIds and other details
            foreach (var version in new[] { "V20", "V21" })
            {
                var folder = Path.Combine(Fixture, "..", "Versions", version);
                var open = Call("offline_open", new JsonObject { ["folder"] = folder });
                Assert.Contains(version, open.ToJsonString());
                Assert.Empty(open["unreadable"]?.AsArray() ?? new JsonArray());
                var list = Call("offline_list_blocks", new JsonObject { ["export"] = version });
                foreach (var name in new[] { "ZZ_Calls", "ZZ_Conveyor", "ZZ_Conveyor_DB", "ZZ_Line_Data", "ZZ_Scale", "ZZ_Motor_Data", "Door_Logic", "Lamp_Logic", "ZZ_Run_Graph" })
                    Assert.NotNull(Item(list, name));
                // 2026-12-19: an FBD, an STL and a GRAPH block too (V21 writes GRAPH as format v6, V20 as v5)
                Assert.Contains("Door_Logic", Call("offline_find_references", new JsonObject { ["export"] = version, ["operand"] = "Released_Delayed" }).ToJsonString());
                Assert.Contains("Lamp_Logic", Call("offline_find_references", new JsonObject { ["export"] = version, ["operand"] = "Lamp_Test" }).ToJsonString());
                Assert.Contains("ZZ_Run_Graph", Call("offline_find_references", new JsonObject { ["export"] = version, ["operand"] = "Valve_In" }).ToJsonString());
                var scale = Call("offline_read_networks", new JsonObject { ["export"] = version, ["name"] = "ZZ_Scale" });
                Assert.Equal("SCL", scale["networks"]![0]!["language"]!.GetValue<string>());
                Assert.Equal(5, scale["networks"]![0]!["code_lines"]!.GetValue<int>());
                var uses = Call("offline_find_references", new JsonObject { ["export"] = version, ["operand"] = "\"ZZ_Line_Data\".Count" }).ToJsonString();
                Assert.Contains("ZZ_Conveyor", uses);
                Assert.Contains("\"W\"", uses);
                var calls = Call("offline_check", new JsonObject { ["export"] = version, ["what"] = "call_tree" }).ToJsonString();
                Assert.Contains("ZZ_Conveyor", calls);
            }
            var compare = Call("offline_compare", new JsonObject { ["left"] = "V20", ["right"] = "V21" });
            Assert.Equal("V20 / V21", compare["tia_portal"]!.GetValue<string>());
            Assert.Contains("different TIA Portal versions", compare["tia_portal_note"]!.GetValue<string>());
            Assert.Equal(0, compare["changed"]!.GetValue<int>());
            Assert.Equal(0, compare["only_left"]?.GetValue<int>() ?? 0);
            Assert.Equal(0, compare["only_right"]?.GetValue<int>() ?? 0);

            // a real change is still one: the V21 export with 0.1 made 0.2
            var changedCopy = Path.Combine(workDir, "V21_changed");
            foreach (var file in Directory.GetFiles(Path.Combine(Fixture, "..", "Versions", "V21"), "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(changedCopy, file.Substring(Path.Combine(Fixture, "..", "Versions", "V21").Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllText(target, File.ReadAllText(file).Replace(">0.1</ConstantValue>", ">0.2</ConstantValue>"));
            }
            var real = Call("offline_compare", new JsonObject { ["left"] = "V20", ["right"] = changedCopy });
            Assert.Equal(1, real["changed"]!.GetValue<int>());
            Assert.Equal("ZZ_Scale", real["changed_objects"]![0]!["name"]!.GetValue<string>());
        }

        [Fact]
        public void A_project_upgraded_to_a_newer_TIA_Portal_shows_only_real_changes()
        {
            // reviewer, 2026-12-20: a real PLC exported from V20 and, upgraded, from V21 showed 102 changed blocks and a changed safety
            // program; nothing had changed. V21 leaves out the author, family and version of some blocks and marks more hidden pins
            const string header = "<HeaderAuthor>Maker</HeaderAuthor><HeaderFamily>Conv</HeaderFamily><HeaderVersion>1.0</HeaderVersion>";
            const string hidden = "<AttributeList><StringAttribute Name=\"S7_HiddenAssignment\" SystemDefined=\"true\">HideIfNoParamAssigned</StringAttribute>" +
                "<StringAttribute Name=\"S7_PredefinedAssignment\" SystemDefined=\"true\">false</StringAttribute><BooleanAttribute Name=\"S7_ShowAssignmentIfParamsNotIdentical\" SystemDefined=\"true\">true</BooleanAttribute></AttributeList>";
            string Copy(string version, string name, string headerOf, string flag = null)
            {
                var source = Path.Combine(Fixture, "..", "Versions", version);
                foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
                {
                    var target = Path.Combine(workDir, name, file.Substring(source.Length + 1));
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    var text = File.ReadAllText(file);
                    if (Path.GetFileName(file) == "ZZ_Scale.xml")
                    {
                        Assert.DoesNotContain("<HeaderAuthor>", text);
                        var at = text.IndexOf("<Interface>", StringComparison.Ordinal);
                        if (headerOf != null) text = text.Insert(at, headerOf);
                        if (flag != null)
                        {
                            var changed = System.Text.RegularExpressions.Regex.Replace(text, "(<Member Name=\"[^\"]*\" Datatype=\"[^\"]*\"[^>/]*)(/>|>)",
                                m => m.Groups[1].Value + ">" + flag + (m.Groups[2].Value == "/>" ? "</Member>" : ""));
                            Assert.NotEqual(text, changed);
                            text = changed;
                        }
                    }
                    File.WriteAllText(target, text);
                }
                return Path.Combine(workDir, name);
            }
            JsonNode Compare(string left, string right, string name = null)
            {
                var args = new JsonObject { ["left"] = left, ["right"] = right };
                if (name != null) args["name"] = name;
                return Call("offline_compare", args);
            }
            var old = Copy("V20", "Old", header);
            var upgraded = Copy("V21", "Upgraded", null, flag: hidden);
            foreach (var (left, right) in new[] { (old, upgraded), (upgraded, old) })
            {
                var compare = Compare(left, right);
                Assert.Equal(0, compare["changed"]!.GetValue<int>());
                Assert.Contains("ZZ_Scale", compare["same_but_author_missing"]!.GetValue<string>());
                var one = Compare(left, right, "ZZ_Scale");
                Assert.Equal("the same", one["result"]!.GetValue<string>());
                Assert.Contains("author", one["summary"]!.GetValue<string>());
            }
            Assert.Equal(0, Compare(old, Copy("V21", "Empty_lists", null, flag: "<AttributeList />"))["changed"]!.GetValue<int>());
            // access from an HMI is a setting someone makes: still a change
            Assert.Equal(1, Compare(old, Copy("V21", "Hmi", null, flag: "<AttributeList><BooleanAttribute Name=\"ExternalWritable\" SystemDefined=\"true\">false</BooleanAttribute></AttributeList>"))["changed"]!.GetValue<int>());
            // still changes: another value, one field less, the fields only in the newer export, and the same version on both sides
            Assert.Equal(1, Compare(old, Copy("V21", "Other_value", header.Replace("1.0", "1.1")))["changed"]!.GetValue<int>());
            Assert.Equal(1, Compare(old, Copy("V21", "One_less", header.Replace("<HeaderFamily>Conv</HeaderFamily>", "")))["changed"]!.GetValue<int>());
            Assert.Equal(1, Compare(Copy("V20", "Old_without", null), Copy("V21", "New_with", header))["changed"]!.GetValue<int>());
            Assert.Equal(1, Compare(old, Path.Combine(workDir, "Old_without"))["changed"]!.GetValue<int>());
        }

        [Fact]
        public void An_export_changed_on_disk_is_read_again_by_every_tool_and_the_answer_says_so()
        {
            // reviewer, 2026-12-18 (memory over a long day): no answer from an old cache once the export is opened again; and
            // 2026-12-21: read again as soon as its files change. A second writer of "ZZ_Line_Data".Count added on disk.
            var source = Path.Combine(Fixture, "..", "Versions", "V21");
            var export = Path.Combine(workDir, "Line_V21");
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(export, file.Substring(source.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
            string Uses() => Call("offline_find_references", new JsonObject { ["operand"] = "\"ZZ_Line_Data\".Count" }).ToJsonString();
            string Check(string what) => Call("offline_check", new JsonObject { ["what"] = what }).ToJsonString();
            Call("offline_open", new JsonObject { ["folder"] = export });
            Assert.DoesNotContain("ZZ_Conveyor_B", Uses());
            Assert.DoesNotContain("ZZ_Conveyor_B", Check("never_used"));
            Assert.DoesNotContain("ZZ_Conveyor_B", Check("written_twice"));
            Assert.DoesNotContain("ZZ_Conveyor_B", Check("all"));

            var blocks = Path.Combine(export, "PLC_1", "Program blocks", "ZZ_Versions");
            File.WriteAllText(Path.Combine(blocks, "ZZ_Conveyor_B.xml"), File.ReadAllText(Path.Combine(blocks, "ZZ_Conveyor.xml"))
                .Replace("<Name>ZZ_Conveyor</Name>", "<Name>ZZ_Conveyor_B</Name>").Replace("<Number>3</Number>", "<Number>30</Number>"));
            var uses = Call("offline_find_references", new JsonObject { ["operand"] = "\"ZZ_Line_Data\".Count" });   // read again (reviewer, 2026-12-21)
            Assert.Contains("ZZ_Conveyor_B", uses.ToJsonString());
            Assert.Equal("The export changed since it was opened; this answer is from the new files.", uses["export_changed"]!.GetValue<string>());
            Assert.Contains("ZZ_Conveyor_B", Check("written_twice"));
            Assert.Null(Call("offline_check", new JsonObject { ["what"] = "written_twice" })["export_changed"]);   // said once

            for (var i = 0; i < 20; i++) Call("offline_open", new JsonObject { ["folder"] = export });   // opened again and again: still one export
            Assert.Contains("ZZ_Conveyor_B", Uses());
            Assert.Contains("ZZ_Conveyor_B", Check("never_used"));
            Assert.Contains("ZZ_Conveyor_B", Check("written_twice"));
            Assert.Contains("ZZ_Conveyor_B", Check("all"));
            Assert.Contains("ZZ_Conveyor_B", Call("offline_list_blocks", new JsonObject()).ToJsonString());
        }

        [Fact]
        public void Offline_answers_that_name_a_tag_give_its_address_and_comment_once()
        {
            // reviewer, 2026-12-18: technicians read tag comments; once per tag, not on every line
            Call("offline_open", new JsonObject { ["folder"] = Fixture });
            var uses = Call("offline_find_references", new JsonObject { ["operand"] = "Conveyor_Run" });
            Assert.Equal("%Q10.0 // Belt 1 on", uses["tag_notes"]!["Conveyor_Run"]!.GetValue<string>());
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(uses.ToJsonString(), "Belt 1 on"));

            var never = Call("offline_check", new JsonObject { ["what"] = "never_used" }).ToJsonString();
            var whyOff = Call("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = "\"Conveyor_Run\"" });
            Assert.StartsWith("%Q10.0", whyOff["tag_notes"]!["Conveyor_Run"]!.GetValue<string>());
            foreach (var answer in new[] { never, whyOff.ToJsonString() })
                Assert.DoesNotContain("\"tag_notes\":{}", answer);

            // never_used lists "Name (%Q10.7), table": the comment comes once, under tag_notes
            var copy = CopyFixture();
            var table = Path.Combine(copy, "PLC_Line_A", "PLC tags", "Outputs Line A.xml");
            var doc = System.Xml.Linq.XDocument.Load(table);
            var first = doc.Descendants().First(e => e.Name.LocalName == "SW.Tags.PlcTag");
            var spare = new System.Xml.Linq.XElement(first);
            foreach (var e in spare.DescendantsAndSelf().Where(e => e.Attribute("ID") != null)) e.SetAttributeValue("ID", "F" + e.Attribute("ID")!.Value);
            spare.Descendants().First(e => e.Name.LocalName == "Name").Value = "Spare_Lamp";
            spare.Descendants().First(e => e.Name.LocalName == "LogicalAddress").Value = "%Q10.7";
            spare.Descendants().First(e => e.Name.LocalName == "Text").Value = "spare lamp, cabinet door";
            first.AddAfterSelf(spare);
            doc.Save(table);
            Call("offline_open", new JsonObject { ["folder"] = copy });
            var unused = Call("offline_check", new JsonObject { ["export"] = copy, ["what"] = "never_used", ["plc"] = "PLC_Line_A" });
            Assert.Contains("Spare_Lamp", unused["never_used"]!["tags"]!.ToJsonString());
            Assert.Equal("%Q10.7 // spare lamp, cabinet door", unused["tag_notes"]!["Spare_Lamp"]!.GetValue<string>());

            // a block search that names no tag adds nothing
            var block = Call("offline_find_references", new JsonObject { ["export"] = copy, ["operand"] = "Line_Diag" });
            Assert.True(block["tag_notes"] == null || block["tag_notes"]!.AsObject().Count > 0);
        }

        [Fact]
        public void Online_and_offline_side_by_side_each_answer_says_where_it_comes_from()
        {
            // reviewer, 2026-12-18: a project open in TIA Portal and an export opened offline in the same bridge; a name in
            // both (Conveyor_Run) is never mixed up. The online side is a stand-in tia_find_references with its own answer.
            var tools = ToolCatalog.Build(new TiaSession(), readOnly: false)
                .Where(t => t.Name.StartsWith("offline_", StringComparison.Ordinal) || t.Name == "tia_status").ToList();
            tools.Add(new Tool { Name = "tia_find_references", Title = "uses", Description = "uses", InputSchema = new Schema().Build(),
                                 Handler = a => new System.Collections.Generic.Dictionary<string, object> { ["operand"] = "Conveyor_Run", ["usages"] = new[] { "Main_Online network 4" } } });
            var server = new McpServer(tools, "test");
            JsonNode Ask(string tool, JsonObject args)
            {
                var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                var response = Assert.IsType<JsonObject>(server.HandleLine(request.ToJsonString()));
                Assert.False(response["result"]!["isError"]!.GetValue<bool>(), response.ToJsonString());
                return JsonNode.Parse(response["result"]!["content"]![0]!["text"]!.GetValue<string>())!;
            }

            // before any export is open, online answers stay as they were
            Assert.Null(Ask("tia_find_references", new JsonObject())["answer_from"]);
            Assert.Null(Ask("tia_status", new JsonObject())["offline_exports"]);

            Ask("offline_open", new JsonObject { ["folder"] = Fixture });
            var online = Ask("tia_find_references", new JsonObject { ["operand"] = "Conveyor_Run" });
            var offline = Ask("offline_find_references", new JsonObject { ["operand"] = "Conveyor_Run" });
            Assert.StartsWith("online: the project open in TIA Portal", online["answer_from"]!.GetValue<string>());
            Assert.StartsWith("offline: the export folder Line_Export", offline["answer_from"]!.GetValue<string>());
            Assert.Contains("Main_Online", online.ToJsonString());
            Assert.DoesNotContain("Main_Online", offline.ToJsonString());
            Assert.DoesNotContain("Line_Diag", online.ToJsonString());
            Assert.Contains("Line_Diag", offline.ToJsonString());
            foreach (var call in new[] { ("offline_list_blocks", new JsonObject()), ("offline_check", new JsonObject { ["what"] = "never_used" }),
                                         ("offline_read_networks", new JsonObject { ["name"] = "Line_Diag" }) })
                Assert.StartsWith("offline: ", Ask(call.Item1, call.Item2)["answer_from"]!.GetValue<string>());

            var status = Ask("tia_status", new JsonObject());
            Assert.Equal("Line_Export", status["offline_exports"]![0]!["export"]!.GetValue<string>());
            Assert.Contains("PLC_Line_A", status["offline_exports"]![0]!["plcs"]!.ToJsonString());
            Assert.Contains("tia_ tools read the project open in TIA Portal", status["offline_note"]!.GetValue<string>());
        }

        [Fact]
        public void The_review_walkthrough_in_DAILY_USE_works_end_to_end_over_JSON_RPC_in_read_only_mode()
        {
            // reviewer, 2026-12-18: the six steps of "Reviewing an export, step by step", as Claude Desktop sends them (initialize,
            // tools/list, tools/call) to the read-only server: every step offered, every answer under the size limit, in order
            var initialize = Assert.IsType<JsonObject>(server.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":900,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"capabilities\":{},\"clientInfo\":{\"name\":\"walkthrough\",\"version\":\"1\"}}}"));
            Assert.NotNull(initialize["result"]);
            Assert.Null(server.HandleLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}"));
            var listed = Assert.IsType<JsonObject>(server.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":901,\"method\":\"tools/list\"}"))["result"]!["tools"]!.AsArray()
                .Select(t => t!["name"]!.GetValue<string>()).ToList();

            var previous = CopyFixture();
            var export = Path.Combine(workDir, "Line_Export_new");
            foreach (var file in Directory.GetFiles(previous, "*", SearchOption.AllDirectories))
                foreach (var plc in new[] { "PLC_Line_A", "PLC_Line_B" })
                {
                    var to = Path.Combine(export, plc + file.Substring(Path.Combine(previous, "PLC_Line_A").Length));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(file, to);
                }
            foreach (var plc in new[] { "PLC_Line_A", "PLC_Line_B" })
                Replace(Path.Combine(export, plc, "Program blocks", "Diagnostics", "Line_Diag.scl"), "IF #running AND NOT #Reset THEN",
                        plc == "PLC_Line_A" ? "IF #running AND NOT #Reset AND NOT \"Lamp_Fault\" THEN" : "IF #running AND NOT #Reset AND \"Conveyor_Run\" THEN");

            var steps = new (string step, string tool, JsonObject args)[]
            {
                ("1 open", "offline_open", new JsonObject { ["folder"] = export }),
                ("2 every check", "offline_check", new JsonObject { ["plc"] = "PLC_Line_A", ["what"] = "all" }),
                ("3 written twice", "offline_check", new JsonObject { ["plc"] = "PLC_Line_A", ["what"] = "written_twice" }),
                ("3 why off", "offline_check", new JsonObject { ["plc"] = "PLC_Line_A", ["what"] = "why_off", ["operand"] = "\"Conveyor_Run\"" }),
                ("4 compare briefly", "offline_compare", new JsonObject { ["left"] = previous, ["right"] = export, ["left_plc"] = "PLC_Line_A", ["right_plc"] = "PLC_Line_A", ["brief"] = true }),
                ("4 one block", "offline_compare", new JsonObject { ["left"] = previous, ["right"] = export, ["left_plc"] = "PLC_Line_A", ["right_plc"] = "PLC_Line_A", ["name"] = "Line_Diag" }),
                ("5 safety", "offline_check", new JsonObject { ["export"] = export, ["plc"] = "PLC_Line_A", ["what"] = "safety" }),
                ("6 limits on both lines", "offline_check", new JsonObject { ["export"] = export, ["plc"] = "PLC_Line_A", ["what"] = "timers_and_limits", ["other_plc"] = "PLC_Line_B" }),
                ("6 where used on both lines", "offline_find_references", new JsonObject { ["export"] = export, ["plc"] = "PLC_Line_A", ["operand"] = "Conveyor_Run", ["other_plc"] = "PLC_Line_B" }),
            };
            var answers = new System.Collections.Generic.Dictionary<string, string>();
            foreach (var (step, tool, args) in steps)
            {
                Assert.True(listed.Contains(tool), step + ": " + tool + " is not offered in read-only mode");
                if (step.StartsWith("1") || step.StartsWith("4 compare")) { }
                else if (!args.ContainsKey("export")) args["export"] = export;
                var (isError, text) = CallRaw(tool, args);
                Assert.False(isError, step + " failed: " + text);
                Assert.True(text.Length <= PlcOps.MaxListChars, step + ": " + text.Length + " characters");
                answers[step] = text;
            }
            Assert.Contains("PLC_Line_B", answers["1 open"]);
            Assert.True(answers["2 every check"].Split('\n').Length <= 45, "what=all: " + answers["2 every check"].Split('\n').Length + " lines");
            Assert.Contains("Conveyor_Run", answers["3 why off"]);
            Assert.Contains("Line_Diag", answers["4 compare briefly"]);
            Assert.True(answers["4 compare briefly"].Split('\n').Length <= 30, "brief compare: " + answers["4 compare briefly"].Split('\n').Length + " lines");
            Assert.Contains("Lamp_Fault", answers["4 one block"]);
            Assert.Contains(OfflineSafety.ReviewOnly.Substring(0, 30), answers["5 safety"]);
            Assert.Contains("Line_Diag", answers["6 where used on both lines"]);
        }

        [Fact]
        public void PLC_constants_show_their_value_in_limits_and_array_sizes_and_a_changed_value_is_listed()
        {
            // reviewer, 2026-12-18: MAX_SPEED in a compare or a preset, and an array sized by a constant, show the value
            var export = CopyFixture();
            var table = Path.Combine(export, "PLC_Line_A", "PLC tags", "Outputs Line A.xml");
            void SetConstants(string path, int speed)
            {
                var doc = System.Xml.Linq.XDocument.Load(path);
                doc.Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcUserConstant").ToList().ForEach(e => e.Remove());
                var list = doc.Root!.Descendants().First(e => e.Name.LocalName == "ObjectList");
                var id = 900;
                foreach (var (name, type, value) in new[] { ("MAX_SPEED", "Int", speed.ToString()), ("MAX_LEN", "Int", "10"), ("T_START", "Time", "T#3S") })
                    list.Add(new System.Xml.Linq.XElement("SW.Tags.PlcUserConstant", new System.Xml.Linq.XAttribute("ID", (id++).ToString()), new System.Xml.Linq.XAttribute("CompositionName", "UserConstants"),
                        new System.Xml.Linq.XElement("AttributeList", new System.Xml.Linq.XElement("DataTypeName", type), new System.Xml.Linq.XElement("Name", name), new System.Xml.Linq.XElement("Value", value))));
                doc.Save(path);
            }
            SetConstants(table, 1500);
            var scl = Path.Combine(export, "PLC_Line_A", "Program blocks", "Diagnostics", "Line_Diag.scl");
            Replace(scl, "      running : Bool;", "      running : Bool;\r\n      speeds : Array[1..\"MAX_LEN\"] of Int;\r\n      startDelay : TON_TIME;");
            Replace(scl, "\"Lamp_Fault\" := NOT #running;", "\"Lamp_Fault\" := NOT #running OR #speeds[1] > \"MAX_SPEED\" OR \"Line_Data\".cycleCount = \"Conveyor_Run\";\r\n\t#startDelay(IN := #running, PT := \"T_START\");");
            Call("offline_open", new JsonObject { ["folder"] = export });

            var limits = Call("offline_check", new JsonObject { ["what"] = "timers_and_limits" }).ToJsonString().Replace("\\u003E", ">").Replace("\\u0022", "\"").Replace("\\\"", "\"");
            Assert.Contains("> \"MAX_SPEED\" (=1500)", limits);
            Assert.Contains("PT = \"T_START\" (=T#3S)", limits);
            Assert.DoesNotContain("\"Conveyor_Run\" (=", limits);                                   // a tag, not a constant
            var read = Call("offline_read_networks", new JsonObject { ["name"] = "Line_Diag" }).ToJsonString().Replace("\\u003E", ">").Replace("\\u0022", "\"").Replace("\\\"", "\"");
            Assert.Contains("Array[1..\"MAX_LEN\" (=10)] of Int", read);

            var newer = Path.Combine(workDir, "Line_Export_newer");
            foreach (var file in Directory.GetFiles(export, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(newer, file.Substring(export.Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }
            SetConstants(Path.Combine(newer, "PLC_Line_A", "PLC tags", "Outputs Line A.xml"), 1800);
            var compare = Call("offline_compare", new JsonObject { ["left"] = export, ["right"] = newer }).ToJsonString().Replace("\\u2192", "→");
            Assert.Contains("MAX_SPEED", compare);
            Assert.Contains("value 1500 → 1800", compare);
        }

        [Fact]
        public void Mirror_lines_whose_names_differ_by_a_prefix_pair_up_with_rename_and_show_only_real_changes()
        {
            // reviewer, 2026-12-18: two lines differ only by a prefix; rename='Line_D=LineB_D' pairs them, objects and operands
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Line_B_Export");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(right, file.Substring(left.Length + 1).Replace("Line_D", "LineB_D"));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.WriteAllBytes(to, System.Text.Encoding.UTF8.GetBytes(File.ReadAllText(file).Replace("Line_D", "LineB_D")));
            }
            Replace(Path.Combine(right, "PLC_Line_A", "Program blocks", "Diagnostics", "LineB_Diag.scl"), "cycleCount + 1;", "cycleCount + 2;");

            var plain = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            Assert.True(plain["only_left"]!.GetValue<int>() >= 2, plain.ToJsonString());               // Line_Diag, Line_Data unpaired
            Assert.True(plain["changed"]!.GetValue<int>() >= 2, plain.ToJsonString());                 // and their callers differ by the name

            var mapped = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["rename"] = "Line_D=LineB_D" });
            Assert.Equal(0, mapped["only_left"]!.GetValue<int>());
            Assert.Equal(0, mapped["only_right"]!.GetValue<int>());
            Assert.Equal(1, mapped["changed"]!.GetValue<int>());
            Assert.Equal("Line_Diag", mapped["changed_objects"]![0]!["name"]!.GetValue<string>());
            Assert.Contains("'Line_D' as 'LineB_D'", mapped["rename"]!.GetValue<string>());

            var one = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["rename"] = "Line_D=LineB_D", ["name"] = "LineB_Diag" }).ToJsonString().Replace("\\u002B", "+").Replace("\\u2192", "\u2192");
            Assert.Contains("+ 1", one);
            Assert.Contains("+ 2", one);

            // the same files read without the map afterwards: nothing kept from the renamed reads
            Assert.Equal(plain["changed"]!.GetValue<int>(), Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right })["changed"]!.GetValue<int>());
            Assert.True(CallRaw("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["rename"] = "Line_D" }).isError);
        }

        [Fact]
        public void Names_with_spaces_slashes_and_accents_are_shown_as_written_and_found_in_any_letter_case()
        {
            // reviewer, 2026-12-21: German, Portuguese and French plants: spaces, `/`, `ç`, `é` in names, quotes in comments,
            // folders with spaces; the user types the name however it comes
            var source = CopyFixture();
            var export = Path.Combine(workDir, "Exports Anlage 1", "Ligne Française");
            string Names(string s) => s.Replace("Line_Diag", "Diagnose Förderband").Replace("Conveyor_Run", "Vanne ouverte/Ç")
                                       .Replace("Lamp_Fault", "Lampe défaut").Replace("Belt 1 on", "Bandförderer läuft – côté &quot;A&quot;");
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(export, Names(file.Substring(source.Length + 1)));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                var text = File.ReadAllText(file);
                File.WriteAllText(to, file.EndsWith(".scl") ? Names(text).Replace("&quot;", "\"") : Names(text), new System.Text.UTF8Encoding(true));
            }
            string Raw(string tool, JsonObject args) { var (isError, text) = CallRaw(tool, args); Assert.False(isError, tool + ": " + text); return text; }
            JsonNode Json(string tool, JsonObject args) => JsonNode.Parse(Raw(tool, args))!;

            Assert.Empty(Call("offline_open", new JsonObject { ["folder"] = export })["unreadable"]?.AsArray() ?? new JsonArray());
            Assert.Equal("Diagnostics", Item(Call("offline_list_blocks", new JsonObject()), "Diagnose Förderband")["folder"]!.GetValue<string>());
            foreach (var typed in new[] { "Diagnose Förderband", "diagnose förderband", "DIAGNOSE FÖRDERBAND", "\"Diagnose Förderband\"" })
                { var r = Json("offline_read_networks", new JsonObject { ["name"] = typed, ["from"] = 1 }).ToJsonString(Plain); Assert.True(r.Contains("\\\"Vanne ouverte/Ç\\\""), typed + ": " + r.Substring(0, Math.Min(1500, r.Length))); }
            foreach (var typed in new[] { "Vanne ouverte/Ç", "vanne ouverte/ç", "\"VANNE OUVERTE/Ç\"" })
            {
                var found = Json("offline_find_references", new JsonObject { ["operand"] = typed });
                Assert.True(found["count"]!.GetValue<int>() > 0, typed + ": " + found);
                Assert.Contains("Diagnose Förderband", found.ToJsonString(Plain));
                Assert.True(found["tag_notes"]?["Vanne ouverte/Ç"]?.GetValue<string>()?.Contains("Bandförderer läuft – côté \"A\"") == true, typed + ": " + found.ToJsonString(Plain));
            }
            foreach (var typed in new[] { "Lampe défaut", "LAMPE DÉFAUT" })
                Assert.Contains("Lampe défaut", Json("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = typed })["result"]!.GetValue<string>());
            Assert.Contains("Lampe défaut", Json("offline_find_references", new JsonObject { ["operand"] = "%Q10.1" }).ToJsonString(Plain) + Json("offline_read_networks", new JsonObject { ["name"] = "Outputs Line A" }).ToJsonString(Plain));

            var compare = Call("offline_compare", new JsonObject { ["left"] = source, ["right"] = export, ["rename"] = "Line_Diag=Diagnose Förderband; Conveyor_Run=Vanne ouverte/Ç; Lamp_Fault=Lampe défaut", ["match"] = "name" });
            Assert.Equal(0, compare["only_left"]!.GetValue<int>());
            Assert.Contains("Diagnose Förderband", compare.ToJsonString(Plain));
        }

        static readonly System.Text.Json.JsonSerializerOptions Plain = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        [Fact]
        public void An_export_deep_in_a_long_path_with_names_in_other_alphabets_reads_through_every_tool()
        {
            // reviewer, 2026-12-18: plant exports sit deep in shared folders and use umlauts, accents and other alphabets
            var deep = workDir;
#if NETFRAMEWORK
            // the net48 test host cannot reach such paths in its own process; The_bridge_program_reads_an_export_whose_path_is_longer_than_260_characters
            // runs the program itself for that
            while (deep.Length < 120) deep = Path.Combine(deep, "Anlage_Förderung_Подача_" + deep.Length);
#else
            while (deep.Length < 280) deep = Path.Combine(deep, "Anlage_Förderung_Подача_" + deep.Length);
#endif
            var source = CopyFixture();
            var export = Path.Combine(deep, "Línea_Ü");
            string Names(string s) => s.Replace("Line_Diag", "Diagnose_Förderband").Replace("Conveyor_Run", "Válvula_Abierta").Replace("Lamp_Fault", "Подача_Ошибка");
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(export, Names(file.Substring(source.Length + 1)).Replace("Diagnostics", "Diagnóstico"));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                var bytes = File.ReadAllBytes(file);
                var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                var text = Names(System.Text.Encoding.UTF8.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)));
                File.WriteAllBytes(to, (bom ? new byte[] { 0xEF, 0xBB, 0xBF } : new byte[0]).Concat(System.Text.Encoding.UTF8.GetBytes(text)).ToArray());
            }
#if !NETFRAMEWORK
            Assert.True(Path.Combine(export, "PLC_Line_A", "Program blocks", "Diagnóstico", "Diagnose_Förderband.scl").Length > 260);
#endif

            string Raw(string tool, JsonObject args) { var (isError, text) = CallRaw(tool, args); Assert.False(isError, tool + ": " + text); Assert.DoesNotContain("\\u0", text); return text; }
            var open = Call("offline_open", new JsonObject { ["folder"] = export });
            Assert.Empty(open["unreadable"]?.AsArray() ?? new JsonArray());
            var list = Call("offline_list_blocks", new JsonObject());
            Assert.Equal("Diagnóstico", Item(list, "Diagnose_Förderband")["folder"]!.GetValue<string>());
            Assert.Contains("\\\"Válvula_Abierta\\\"", Raw("offline_read_networks", new JsonObject { ["name"] = "Diagnose_Förderband", ["from"] = 1 }));
            Assert.Contains("Diagnose_Förderband", Raw("offline_find_references", new JsonObject { ["operand"] = "Подача_Ошибка" }));
            Assert.Contains("\"Válvula_Abierta\":\"%Q10.0 // Belt 1 on\"", Raw("offline_find_references", new JsonObject { ["operand"] = "Válvula_Abierta" }));
            foreach (var what in new[] { "written_twice", "never_used", "timers_and_limits", "graph", "call_tree", "safety", "interlocks", "all" })
                Raw("offline_check", new JsonObject { ["what"] = what });
            Assert.Contains("Подача_Ошибка", Raw("offline_check", new JsonObject { ["what"] = "why_off", ["operand"] = "\"Подача_Ошибка\"" }));
            Assert.NotNull(Call("offline_instances", new JsonObject { ["name"] = "Conveyor_Ctrl" }));

            var compare = Call("offline_compare", new JsonObject { ["left"] = source, ["right"] = export, ["rename"] = "Line_Diag=Diagnose_Förderband; Conveyor_Run=Válvula_Abierta; Lamp_Fault=Подача_Ошибка", ["match"] = "name" });
            Assert.Equal(0, compare["only_left"]!.GetValue<int>());
            Assert.Equal(0, compare["changed"]!.GetValue<int>());

            // the app's compare uses the same code: rows name the objects as written
            var rows = new System.Collections.Generic.List<OfflineCompare.Row>();
            OfflineCompare.Compare(source, export, null, null, null, "name", objects: rows);
            Assert.Contains(rows, r => r.Name == "Diagnose_Förderband" && r.State == "only right");
        }

        [Fact]
        public void The_bridge_program_reads_an_export_whose_path_is_longer_than_260_characters()
        {
            // Windows only: it copies with robocopy and runs the Windows program (reviewer, 2026-12-18)
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return;
            // reviewer, 2026-12-18: the program Claude Desktop starts (net48 on the plant PC, Windows' long paths off by default)
            // reads an export deep in a shared folder. The folder is made by robocopy, which handles long paths itself.
            var deep = Path.Combine(workDir, "Anlage_Förderung");
            while (deep.Length < 300) deep += "\\Ebene_Подача_" + deep.Length;
            var export = deep + "\\Línea_Ü";
            var copy = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("robocopy", "\"" + Fixture + "\" \"" + export + "\" /E /NFL /NDL /NJH /NJS /NP")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
            copy.StandardOutput.ReadToEnd();
            Assert.True(copy.WaitForExit(60000) && copy.ExitCode < 8, "robocopy exit " + copy.ExitCode);

            var exe = Path.Combine(AppContext.BaseDirectory, "TiaMcpBridge.exe");
            var start = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                                                                       StandardOutputEncoding = new System.Text.UTF8Encoding(false) };
            start.EnvironmentVariables["TIA_MCP_READ_ONLY"] = "1";
            using (var bridge = System.Diagnostics.Process.Start(start)!)
            {
                bridge.ErrorDataReceived += (s, e) => { };
                bridge.BeginErrorReadLine();
                var input = new StreamWriter(bridge.StandardInput.BaseStream, new System.Text.UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
                var id = 0;
                JsonNode Send(string method, JsonObject parameters)
                {
                    var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method, ["params"] = parameters };
                    input.WriteLine(request.ToJsonString());
                    while (true)
                    {
                        var read = bridge.StandardOutput.ReadLineAsync();
                        Assert.True(read.Wait(60000), method + ": no answer in 60 s");
                        Assert.NotNull(read.Result);
                        var answer = JsonNode.Parse(read.Result)!;
                        if (answer["id"]?.GetValue<int>() == id) return answer;
                    }
                }
                string Tool(string name, JsonObject args)
                {
                    var result = Send("tools/call", new JsonObject { ["name"] = name, ["arguments"] = args })["result"]!;
                    var text = result["content"]![0]!["text"]!.GetValue<string>();
                    Assert.False(result["isError"]!.GetValue<bool>(), name + ": " + text);
                    return text;
                }
                try
                {
                    Send("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "long-path", ["version"] = "1" } });
                    input.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
                    Assert.Contains("Línea_Ü", Tool("offline_open", new JsonObject { ["folder"] = export }));
                    Assert.Contains("Line_Diag", Tool("offline_list_blocks", new JsonObject()));
                    Assert.Contains("Conveyor_Run", Tool("offline_read_networks", new JsonObject { ["name"] = "Line_Diag", ["from"] = 1 }));
                    Assert.Contains("Line_Diag", Tool("offline_find_references", new JsonObject { ["operand"] = "Conveyor_Run" }));
                    Tool("offline_check", new JsonObject { ["what"] = "all" });
                    Assert.Contains("\"changed\":0", Tool("offline_compare", new JsonObject { ["left"] = Fixture, ["right"] = export }));
                }
                finally
                {
                    bridge.StandardInput.Close();
                    if (!bridge.WaitForExit(10000)) bridge.Kill();
                }
            }
            // the deep folder: rd with the \\?\ prefix (Directory.Delete in Dispose cannot reach it on net48)
            using (var rd = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd", "/c rd /s /q \"\\\\?\\" + Path.Combine(workDir, "Anlage_Förderung") + "\"") { UseShellExecute = false, CreateNoWindow = true })!)
                rd.WaitForExit(30000);
        }

        [Fact]
        public void What_the_program_never_uses_is_listed_by_kind_and_counted()
        {
            // reviewer, 2026-12-17: tags no block uses, blocks nothing calls, DBs nothing reads, data types nothing uses
            var export = CopyFixture();
            var plc = Path.Combine(export, "PLC_Line_A");
            var tags = Path.Combine(plc, "PLC tags", "Outputs Line A.xml");
            var text = File.ReadAllText(tags);
            var first = text.IndexOf("<SW.Tags.PlcTag ", StringComparison.Ordinal);
            var tag = text.Substring(first, text.IndexOf("</SW.Tags.PlcTag>", first, StringComparison.Ordinal) + "</SW.Tags.PlcTag>".Length - first);
            File.WriteAllText(tags, text.Insert(first, tag.Replace(">Conveyor_Run<", ">Spare_Out<").Replace("%Q10.0", "%Q99.0").Replace("ID=\"", "ID=\"9")));
            File.WriteAllText(Path.Combine(plc, "Program blocks", "Spare_Calc.scl"),
                File.ReadAllText(Path.Combine(plc, "Program blocks", "Diagnostics", "Line_Diag.scl")).Replace("FUNCTION \"Line_Diag\"", "FUNCTION \"Spare_Calc\""));
            File.WriteAllText(Path.Combine(plc, "Program blocks", "Spare_Data.xml"),
                File.ReadAllText(Path.Combine(plc, "Program blocks", "Line_Data.xml")).Replace("<Name>Line_Data</Name>", "<Name>Spare_Data</Name>").Replace("<Number>", "<Number>9"));
            Call("offline_open", new JsonObject { ["folder"] = export });

            var answer = Call("offline_check", new JsonObject { ["what"] = "never_used" });
            string[] Names(string group) => answer["never_used"]![group] is JsonArray a ? a.Select(n => n!.GetValue<string>()).ToArray() : new string[0];
            Assert.Contains("Spare_Out (%Q99.0), Outputs Line A", Names("tags"));
            Assert.DoesNotContain(Names("tags"), t => t.StartsWith("Conveyor_Run", StringComparison.Ordinal) || t.StartsWith("Lamp_Fault", StringComparison.Ordinal));
            Assert.Contains("Spare_Calc", Names("blocks"));
            Assert.DoesNotContain(Names("blocks"), b => b.StartsWith("Belt_Calc", StringComparison.Ordinal));     // called by Conveyor_Ctrl
            Assert.Contains("Spare_Data", Names("dbs"));
            Assert.DoesNotContain(Names("dbs"), d => d.StartsWith("Line_Data", StringComparison.Ordinal));         // read and written by Line_Diag
            Assert.StartsWith("1 of 3", answer["counts"]!["tags"]!.GetValue<string>());
            Assert.Contains("HMI", answer["not_in_export"]!.GetValue<string>());
            Assert.Equal(new[] { "libDrive_Type (Library)", "Motor_Data" }, Names("data_types"));                  // declared nowhere in the fixture
        }

        [Fact]
        public void A_brief_compare_lists_what_changed_most_important_first()
        {
            // reviewer, 2026-12-17: a short summary for the shift, safety first and comments last, at most about 30 lines
            var left = CopyFixture();
            var blocks = "PLC_Line_A/Program blocks/";
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"), Path.Combine(left, blocks, "Door_Logic.xml"));
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "F_Stop.xml"), Path.Combine(left, blocks, "Safety", "F_Stop.xml"));
            var right = Path.Combine(workDir, "Line_Export_Brief");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length)));
                File.Copy(file, right + file.Substring(left.Length));
            }
            string R(string relative) => Path.Combine(right, blocks, relative);
            Replace(R("Diagnostics/Line_Diag.scl"), "// made-up diagnostics for the offline tests", "// made-up diagnostics, reworded");   // a comment
            Replace(R("Door_Logic.xml"), "<ConstantValue>T#2S</ConstantValue>", "<ConstantValue>T#3S</ConstantValue>");             // a timer
            Replace(R("Line A/Conveyors/Conveyor_Ctrl_DB.xml"), "<StartValue>100</StartValue>", "<StartValue>120</StartValue>");   // a start value
            Replace(R("Door_Logic.xml"), "<Component Name=\"Guard_Ok\" />", "<Component Name=\"Guard_Locked\" />");                 // an interlock
            Replace(R("Safety/F_Stop.xml"), "<Component Name=\"Ack_Button\" />", "<Component Name=\"Ack_Key\" />");                 // safety

            var brief = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["brief"] = true });
            var lines = brief["most_important_first"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
            Assert.Equal(new[]
            {
                "safety: F_Stop: safety block, network 1: ESTOP1 ACK: \"Ack_Button\" → \"Ack_Key\"",
                "logic: Door_Logic: network 1: AND in2: \"Guard_Ok\" → \"Guard_Locked\"",
                "values: Door_Logic: network 2: TON PT: T#2S → T#3S",
                "values: Conveyor_Ctrl_DB: Speed: 100 → 120",
                "comments: Line_Diag: comments or blank lines differ",
            }, lines);
            Assert.StartsWith("4 changed, 0 only comments or titles", brief["result"]!.GetValue<string>());
            Assert.NotNull(brief["safety"]);
            Assert.Null(brief["changed_objects"]);                                                    // short: no full lists

            // the same as a table to paste (reviewer, 2026-12-18), dated by each side's own files, also when both have one name
            var twin = Path.Combine(workDir, "Older", "Line_Export");
            Directory.CreateDirectory(Path.GetDirectoryName(twin)!);
            Directory.Move(right, twin);
            foreach (var f in Directory.GetFiles(left, "*", SearchOption.AllDirectories)) File.SetLastWriteTime(f, new DateTime(2026, 11, 2, 12, 0, 0));
            foreach (var f in Directory.GetFiles(twin, "*", SearchOption.AllDirectories)) File.SetLastWriteTime(f, new DateTime(2026, 12, 17, 12, 0, 0));
            var report = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = twin, ["left_plc"] = "PLC_Line_A", ["right_plc"] = "PLC_Line_A", ["brief"] = true, ["format"] = "markdown" });
            var text = report["markdown"]!.GetValue<string>();
            // the owner's form (2026-12-23); a changed safety program comes first and in full
            Assert.Equal("## PLC_Line_A: 2 Nov 2026 → 17 Dec 2026\n\n" +
                         "**Safety program: CHANGED. 1 changed: F_Stop. Check the F-signature in TIA Portal.** Only a person with the safety password changes safety blocks, in TIA Portal.\n\n" +
                         "**4 changes.**\n\n| What | Block | Change |\n|---|---|---|\n" +
                         "| Safety block changed | F_Stop, network 1 | ESTOP1 ACK: \"Ack_Button\" → \"Ack_Key\" |\n" +
                         "| Logic changed | Door_Logic, network 1 | AND in2: \"Guard_Ok\" → \"Guard_Locked\" |\n" +
                         "| Value changed | Door_Logic, network 2 | TON PT: T#2S → T#3S |\n" +
                         "| Value changed | Conveyor_Ctrl_DB | Speed: 100 → 120 |\n" +
                         "| Comment changed | Line_Diag | comments or blank lines differ |\n" +
                         "\n*Not compared: 1 DB that TIA Portal makes itself, such as the F-I/O DBs.*\n", text);
            Assert.DoesNotContain(workDir, text);                                                      // no folder path of this PC
            Assert.Null(report["most_important_first"]);                                              // not the same thing twice
        }

        [Fact]
        public void The_ticket_table_puts_the_change_first_with_a_short_safety_line_and_names_the_folders_when_the_dates_are_the_same()
        {
            // the owner, 2026-12-23: the change stood after a long safety paragraph, and the column said "values"
            var left = CopyFixture();
            var right = CopyOf(left, "Line_Export_New");
            var logic = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"));
            foreach (var folder in new[] { left, right }) File.WriteAllText(Path.Combine(folder, "PLC_Line_A", "Program blocks", "Door_Logic.xml"), logic);
            Replace(Path.Combine(right, "PLC_Line_A", "Program blocks", "Door_Logic.xml"), "T#2S", "T#3S");
            void Date(string folder, int day)
            {
                foreach (var f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) File.SetLastWriteTime(f, new DateTime(2026, 12, day, 12, 0, 0));
            }
            Date(left, 17);
            Date(right, 24);
            // without brief=true: asked for a table, it is the short one
            JsonNode Ask() => Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["format"] = "markdown" });
            var answer = Ask();
            var text = answer["markdown"]!.GetValue<string>();
            Assert.StartsWith("## PLC_Line_A: 17 Dec 2026 → 24 Dec 2026\n\n**1 change.** Safety program: no change found. Check the F-signature in TIA Portal.\n\n" +
                              "| What | Block | Change |\n|---|---|---|\n| Value changed | Door_Logic, network 2 | TON PT: T#2S → T#3S |\n", text);
            Assert.DoesNotContain("*Meaning", text);                                                    // the bridge does not guess; Claude adds it from a comment
            Assert.Contains("*Meaning:", answer["how"]!.GetValue<string>());
            Assert.Contains("Do not guess", answer["how"]!.GetValue<string>());
            Assert.Contains("not in a code block", answer["how"]!.GetValue<string>());
            // one date for both: the folders tell them apart
            Date(right, 17);
            Assert.StartsWith("## PLC_Line_A: 17 Dec 2026 (" + Path.GetFileName(left) + ") → 17 Dec 2026 (Line_Export_New)\n", Ask()["markdown"]!.GetValue<string>());
            // an incomplete export is said before the change
            var guard = Path.Combine(right, "PLC_Line_A", "Program blocks", "Safety", "F_Guard.xml");
            File.WriteAllText(guard, File.ReadAllText(guard).Substring(0, 250));
            Call("offline_open", new JsonObject { ["folder"] = right });
            text = Ask()["markdown"]!.GetValue<string>();
            var at = new[] { "\n\n**INCOMPLETE: Line_Export_New/PLC_Line_A: 1 file could not be read", "**Safety program: INCOMPLETE: F_Guard could not be compared", "**1 change.**", "| Value changed |" }
                .Select(p => text.IndexOf(p, StringComparison.Ordinal)).ToArray();
            Assert.True(at.All(i => i > 0) && at.SequenceEqual(at.OrderBy(i => i)), string.Join(", ", at) + "\n" + text);
            Assert.DoesNotContain("not_compared", text);
            Assert.DoesNotContain("..", text);
        }

        [Fact]
        public void The_apps_folder_compare_shows_the_change_itself_and_knows_which_export_is_older()
        {
            // the owner, 2026-12-23: the list said only "1 network changed", and "Left" and "Right" although the dates say which is older
            var left = CopyFixture();
            var right = CopyOf(left, "Newer");
            var logic = File.ReadAllText(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"));
            foreach (var folder in new[] { left, right }) File.WriteAllText(Path.Combine(folder, "PLC_Line_A", "Program blocks", "Door_Logic.xml"), logic);
            var door = Path.Combine(right, "PLC_Line_A", "Program blocks", "Door_Logic.xml");
            Replace(door, "T#2S", "T#3S");
            void Date(string folder, int day)
            {
                foreach (var f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories)) File.SetLastWriteTime(f, new DateTime(2026, 12, day, 12, 0, 0));
            }
            Date(left, 17);
            Date(right, 24);
            (OfflineCompare.Row row, int older) Compared()
            {
                var rows = new List<OfflineCompare.Row>();
                var answer = OfflineCompare.Compare(left, right, null, null, null, null, objects: rows);
                return (Assert.Single(rows), OfflineReport.Older((string)answer["left"], left, (string)answer["right"], right));
            }
            var (row, older) = Compared();
            Assert.Equal("network 2: TON PT: T#2S → T#3S", row.Shown);
            Assert.Equal(-1, older);
            Replace(door, "<Component Name=\"Guard_Ok\" />", "<Component Name=\"Guard_Locked\" />");
            Date(right, 11);
            (row, older) = Compared();
            Assert.Equal("network 1: AND in2: \"Guard_Ok\" → \"Guard_Locked\" and 1 more", row.Shown);
            Assert.Equal(1, older);
            // the newer one picked first: still older to newer, so the change reads the right way round (reviewer, 2026-12-24)
            Date(right, 24);
            var (first, second, ordered) = (right, left, new List<OfflineCompare.Row>());
            OfflineReport.OldestFirst(ref first, ref second, ordered);
            Assert.Equal((left, right), (first, second));
            Assert.Equal("network 1: AND in2: \"Guard_Ok\" → \"Guard_Locked\" and 1 more", Assert.Single(ordered).Shown);
            Date(right, 17);
            Assert.Equal(0, Compared().older);                                                          // one day: the dates do not tell
            Assert.Equal(0, OfflineReport.Older("x/A", left, "x/B", null));                             // two PLCs of one export
        }

        [Theory]
        [InlineData("values: Main: network 2: call \"FC_Alarm\" fct: 1 → 3", "| Value changed | Main, network 2 | `fct` at the call of `FC_Alarm`: 1 → 3 |")]
        [InlineData("safety: F_Old: only on the left (removed)", "| Safety block removed | F_Old | removed |")]
        [InlineData("safety: tag Inputs: Stop: %I8.0 → %I8.1", "| Fail-safe I/O tag changed | tag table Inputs | Stop: %I8.0 → %I8.1 |")]
        [InlineData("structure: data type Motor: member speed: Int → DInt", "| Data type changed | data type Motor | member speed: Int → DInt |")]
        [InlineData("structure: library versions: 2 library links differ: 1 in version, 1 on one side only. 'used_by' counts the objects of the PLC.", "| Library version changed |  | 2 library links differ: 1 in version, 1 on one side only |")]
        [InlineData("structure: Pump: interface: Input Start added", "| Interface changed | Pump | interface: Input Start added |")]
        [InlineData("logic: Pump: network 3 only on the left", "| Logic changed | Pump | network 3 removed |")]
        [InlineData("safety: tags: and 63 more changes", "| Fail-safe I/O tag changed |  | and 63 more changes |")]
        [InlineData("comments: 2 objects differ only in comments or titles: A, B", "| Only comments or titles |  | 2 objects: A, B |")]
        [InlineData("logic: Pump: changed (not read for this summary: offline_compare with name='Pump')", "| Logic changed | Pump | changed, not read for this summary |")]
        [InlineData("values: Data: … 7 more: offline_compare with name='Data'", "| Value changed | Data | … 7 more |")]
        public void Every_kind_of_change_is_in_plain_words_in_the_ticket_table(string line, string row)
        {
            var (what, block, change) = Offline.OfflineReport.Row(line);
            Assert.Equal(row, "| " + what + " | " + block + " | " + change + " |");
        }

        [Fact]
        public void The_report_for_a_shift_says_removed_and_added_and_puts_an_F_DB_value_under_safety()
        {
            // reviewer, 2026-12-21: a week of changes on a real PLC read as a shift report: "only on the left", an F-DB's new start value
            // under "values" twice (once as interface code), "1 objects", and a footer about the bridge
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Friday");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(right + file.Substring(left.Length))!);
                File.Copy(file, right + file.Substring(left.Length));
            }
            var blocks = Path.Combine(right, "PLC_Line_A", "Program blocks");
            Replace(Path.Combine(blocks, "Safety", "F_Guard_Data.xml"), "<StartValue>10</StartValue>", "<StartValue>12</StartValue>");
            File.Delete(Path.Combine(blocks, "Diagnostics", "Line_Diag.scl"));
            File.Copy(Path.Combine(Fixture, "..", "Fbd", "Door_Logic.xml"), Path.Combine(blocks, "Door_Logic.xml"));
            Replace(Path.Combine(right, "PLC_Line_A", "PLC tags", "Outputs Line A.xml"), "<LogicalAddress>%Q10.1</LogicalAddress>", "<LogicalAddress>%Q10.2</LogicalAddress>");

            var text = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["brief"] = true, ["format"] = "markdown" })["markdown"]!.GetValue<string>();
            Assert.Contains("\n| Safety block changed | F_Guard_Data | limit: 10 → 12 |\n| Removed | Line_Diag | removed |\n| Added | Door_Logic | added |\n| Tag changed | tag table Outputs Line A | ", text);
            Assert.Contains("%Q10.1 → %Q10.2", text);
            Assert.Contains("\n**4 changes: 2 changed, 1 removed, 1 added.**\n", text);
            Assert.Contains("Only a person with the safety password changes safety blocks, in TIA Portal.", text);
            foreach (var code in new[] { "only on the left", "only on the right", "The bridge", ":= ", "interface ", "has no start values of its own", "Compared by content" })
                Assert.DoesNotContain(code, text);
        }

        [Fact]
        public void An_export_named_with_forward_slashes_is_found_as_opened()
        {
            // 2026-12-18: offline_compare with right='C:/…/export' opened it, then answered "No open export 'C:/…/export'"
            var export = CopyFixture();
            var slashes = export.Replace('\\', '/') + "/";
            Call("offline_open", new JsonObject { ["folder"] = slashes });
            Assert.Equal(14, Call("offline_list_blocks", new JsonObject { ["export"] = slashes, ["limit"] = 1000 })["count"]!.GetValue<int>());
        }

        [Fact]
        public void What_an_export_does_not_hold_is_skipped_and_named_once()
        {
            // reviewer, 2026-12-17: HMI, watch tables and hardware are skipped cleanly and named under "not read", not as unreadable
            var export = CopyFixture();
            const string head = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Document>\r\n  <Engineering version=\"V20\" />\r\n";
            Directory.CreateDirectory(Path.Combine(export, "HMI_Panel", "Screens"));
            File.WriteAllText(Path.Combine(export, "HMI_Panel", "Screens", "Main.xml"), head + "  <Hmi.Screen.Screen ID=\"0\"><AttributeList><Name>Main</Name></AttributeList></Hmi.Screen.Screen>\r\n</Document>");
            Directory.CreateDirectory(Path.Combine(export, "PLC_Line_A", "Watch and force tables"));
            File.WriteAllText(Path.Combine(export, "PLC_Line_A", "Watch and force tables", "Watch_1.xml"), head + "  <SW.WatchAndForceTables.PlcWatchTable ID=\"0\"><AttributeList><Name>Watch_1</Name></AttributeList></SW.WatchAndForceTables.PlcWatchTable>\r\n</Document>");
            File.WriteAllText(Path.Combine(export, "PLC_Line_A", "Line_A.aml"), "<CAEXFile />");

            var opened = Call("offline_open", new JsonObject { ["folder"] = export });
            Assert.Single(opened["plcs"]!.AsArray());                                                   // the HMI folder is not a PLC
            Assert.Null(opened["unreadable"]);
            var notRead = opened["not_read"]!.AsObject();
            Assert.Equal(1, notRead["HMI objects (screens, HMI tags, text lists …)"]!.GetValue<int>());
            Assert.Equal(1, notRead["watch and force tables"]!.GetValue<int>());
            Assert.Equal(1, notRead["hardware configuration (AutomationML .aml files)"]!.GetValue<int>());
            Assert.Equal("HMI_Panel", notRead["folders that are not a PLC"]!.GetValue<string>());
            Assert.Contains("HMI screens", opened["not_in_export"]!.GetValue<string>());
            Assert.Contains("HMI", Call("offline_find_references", new JsonObject { ["operand"] = "Conveyor_Run" })["not_in_export"]!.GetValue<string>());

            var hmiOnly = Path.Combine(workDir, "Hmi_Only");
            Directory.CreateDirectory(Path.Combine(hmiOnly, "HMI_Panel"));
            File.Copy(Path.Combine(export, "HMI_Panel", "Screens", "Main.xml"), Path.Combine(hmiOnly, "HMI_Panel", "Main.xml"));
            Assert.Contains("holds no PLC program, only 1 HMI objects", Error("offline_open", new JsonObject { ["folder"] = hmiOnly }));
        }

        [Fact]
        public void Comments_in_two_languages_are_shown_in_the_exports_language_and_another_language_is_no_change()
        {
            // TIA Portal writes the languages in the order of their names, so German came first in an English project (2026-12-20)
            var left = CopyFixture();
            const string block = "PLC_Line_A/Program blocks/Line A/Conveyors/Conveyor_Ctrl.xml";
            void Write(string root, string file, string culture, string old, string text)
            {
                var path = Path.Combine(root, file);
                var xml = File.ReadAllText(path);
                var at = xml.IndexOf("<Culture>" + culture + "</Culture>", xml.IndexOf("<Text>" + old + "</Text>", StringComparison.Ordinal) - 120, StringComparison.Ordinal);
                at = xml.IndexOf("<Text>", at, StringComparison.Ordinal);
                File.WriteAllText(path, xml.Substring(0, at) + "<Text>" + text + xml.Substring(xml.IndexOf("</Text>", at, StringComparison.Ordinal)));
            }
            Write(left, block, "en-US", "Call Belt_Calc", "Belt calculation");
            Write(left, block, "de-DE", "Call Belt_Calc", "Bandberechnung");
            var right = Path.Combine(workDir, "Line_Export_New");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                var target = right + file.Substring(left.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
            Write(right, block, "de-DE", "Bandberechnung", "Berechnung des Bandes");

            var open = Call("offline_open", new JsonObject { ["folder"] = left });
            Assert.Contains("en-US is shown", open["comment_languages"]!.GetValue<string>());
            Assert.Contains("de-DE", open["comment_languages"]!.GetValue<string>());
            var read = Call("offline_read_networks", new JsonObject { ["name"] = "Conveyor_Ctrl" });
            Assert.Equal("shown in en-US; also in the export: de-DE", read["comment_languages"]!.GetValue<string>());
            var title = read["networks"]!.AsArray().Single(n => n!["title"]?.GetValue<string>() == "Belt calculation");
            var at = title!["network"]!.GetValue<int>();
            var xmlOf = Call("offline_read_networks", new JsonObject { ["name"] = "Conveyor_Ctrl", ["from"] = at, ["to"] = at })["networks"]![0]!["xml"]!.GetValue<string>();
            Assert.True(xmlOf.IndexOf("Bandberechnung", StringComparison.Ordinal) < xmlOf.IndexOf("Belt calculation", StringComparison.Ordinal));   // the XML stays as in the file
            Assert.Equal("en-US", OfflineExport.LanguageFor(Path.Combine(left, block)));
            Assert.Null(OfflineExport.LanguageFor(Path.Combine(workDir, "alone.xml")));

            // only the German title changed: the same for this project, but said
            var all = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            Assert.Equal(0, all["texts_only"]!.GetValue<int>());
            Assert.Equal(0, all["changed"]!.GetValue<int>());
            Assert.Contains("Conveyor_Ctrl", all["same_but_another_language"]!.GetValue<string>());
            var one = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["name"] = "Conveyor_Ctrl" });
            Assert.Equal("the same", one["result"]!.GetValue<string>());
            Assert.Contains("a language the project is not edited in", one["summary"]!.GetValue<string>());

            // the project's own language changed: a text change as before
            Write(right, block, "en-US", "Belt calculation", "Belt length calculation");
            all = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            Assert.Equal("Conveyor_Ctrl", all["texts_only_objects"]!.AsArray().Single()!.GetValue<string>());
            Assert.Null(all["same_but_another_language"]);
        }

        [Fact]
        public void A_badly_copied_export_says_what_is_wrong_and_never_reports_false_changes()
        {
            // exports leave plants on USB sticks (reviewer, 2026-12-20)
            var good = CopyFixture();
            string Copy(string name, bool upper = false)
            {
                var to = Path.Combine(workDir, name);
                foreach (var file in Directory.GetFiles(good, "*", SearchOption.AllDirectories))
                {
                    var relative = file.Substring(good.Length + 1);
                    var target = Path.Combine(to, upper && !relative.StartsWith(".vci") ? relative.ToUpperInvariant() : relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Copy(file, target);
                }
                return to;
            }
            JsonNode Compare(string right, string name = null, bool brief = false)
            {
                var args = new JsonObject { ["left"] = good, ["right"] = right, ["brief"] = brief };
                if (name != null) args["name"] = name;
                return Call("offline_compare", args);
            }
            string Blocks(string root, params string[] rest) => Path.Combine(new[] { root, "PLC_Line_A", "Program blocks" }.Concat(rest).ToArray());
            void Same(string right)
            {
                var all = Compare(right);
                foreach (var key in new[] { "changed", "texts_only", "only_left", "only_right" }) Assert.Equal(0, all[key]!.GetValue<int>());
                Assert.StartsWith("not changed: all 3", all["safety_program"]!.GetValue<string>());
                Assert.Null(all["not_compared"]);
            }

            // other line ends, and no .vci folder
            var lf = Copy("Other_Line_Ends");
            foreach (var file in Directory.GetFiles(lf, "*", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(file);
                File.WriteAllText(file, text.Contains("\r\n") ? text.Replace("\r\n", "\n") : text.Replace("\n", "\r\n"));
            }
            Same(lf);
            var bare = Copy("No_Vci");
            Directory.Delete(Path.Combine(bare, ".vci"), true);
            Same(bare);
            if (System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) Same(Copy("Upper_Case", upper: true));

            // a zip unpacked one or several folders too deep is named, not opened as a PLC
            Directory.CreateDirectory(Path.Combine(workDir, "Stick", "Monday", "Line"));
            Directory.Move(Copy("To_Move"), Path.Combine(workDir, "Stick", "Monday", "Line", "Line_Export"));
            var inner = Path.Combine("Stick", "Monday", "Line", "Line_Export");
            foreach (var given in new[] { "Stick", Path.Combine("Stick", "Monday"), Path.Combine("Stick", "Monday", "Line") })
                Assert.Contains("the export is the folder in it: give " + Path.Combine(workDir, inner) + ".", Error("offline_open", new JsonObject { ["folder"] = Path.Combine(workDir, given) }));

            // cut files, a safety block among them: not compared, not removed
            var cut = Copy("Cut");
            foreach (var file in new[] { Blocks(cut, "Safety", "F_Guard.xml"), Blocks(cut, "Diagnostics", "Line_Diag.scl") })
                File.WriteAllText(file, File.ReadAllText(file).Substring(0, 250));
            var opened = Call("offline_open", new JsonObject { ["folder"] = cut });
            Assert.Equal(2, opened["unreadable_count"]!.GetValue<int>());
            Assert.Contains("END_FUNCTION is missing at its end", opened["unreadable"]!.ToJsonString());
            var compared = Compare(cut);
            Assert.Equal(0, compared["only_left"]!.GetValue<int>());
            Assert.Equal(2, compared["not_compared_count"]!.GetValue<int>());
            Assert.StartsWith("INCOMPLETE: F_Guard could not be compared", compared["safety_program"]!.GetValue<string>());
            Assert.StartsWith("INCOMPLETE: F_Guard", Compare(cut, brief: true)["safety_program"]!.GetValue<string>());
            Assert.Equal(2, Compare(cut, brief: true)["not_compared_count"]!.GetValue<int>());
            Assert.StartsWith("not compared: its file on the right could not be read", Compare(cut, "F_Guard")["result"]!.GetValue<string>());
            // the same file cut on both sides: nobody knows what was in it
            var twice = Call("offline_compare", new JsonObject { ["left"] = cut, ["right"] = CopyOf(cut, "Cut_Too") });
            Assert.StartsWith("INCOMPLETE: 4 files could not be read, and safety blocks may be among them", twice["safety_program"]!.GetValue<string>());

            // files that did not come along
            var less = Copy("Less");
            File.Delete(Blocks(less, "Line A", "Conveyors", "Belt_Calc.xml"));
            Call("offline_open", new JsonObject { ["folder"] = less });
            foreach (var what in new[] { "never_used", "call_tree", "all" })
            {
                var missing = Call("offline_check", new JsonObject { ["what"] = what, ["export"] = "Less" })["incomplete"]!.GetValue<string>();
                Assert.Contains("Belt_Calc (in Conveyor_Ctrl, F_Guard)", missing);
                Assert.DoesNotContain("Belt_Calc_DB", missing);      // an instance DB: those of TIA Portal's own instructions are not always exported
            }
            var none = Copy("No_Blocks");
            Directory.Delete(Blocks(none), true);
            Assert.Contains("No program blocks in this folder", Call("offline_open", new JsonObject { ["folder"] = none })["plcs"]![0]!["note"]!.GetValue<string>());
            var half = Compare(none);
            Assert.StartsWith("INCOMPLETE: the right side holds no program blocks at all", half["safety_program"]!.GetValue<string>());
            Assert.Contains("there are no program blocks in it", half["incomplete"]!.GetValue<string>());
        }

        [Fact]
        public void An_incomplete_export_is_said_first_and_once_in_every_answer_that_relies_on_it()
        {
            // reviewer, 2026-12-20: "no uses", "not written" or "only on the left" must not rest on a file that is not there
            string Line(string name) => Path.Combine(workDir, name, "PLC_Line_A", "Program blocks");
            CopyOf(CopyFixture(), "Good");
            File.Copy(Path.Combine(Fixture, "..", "Versions", "V20", "PLC_1", "Program blocks", "ZZ_Versions", "ZZ_Scale.xml"), Path.Combine(Line("Good"), "ZZ_Scale.xml"));      // F_Guard calls it; the made-up export lacks it
            CopyOf(Path.Combine(workDir, "Good"), "Good_Too"); CopyOf(Path.Combine(workDir, "Good"), "Less"); CopyOf(Path.Combine(workDir, "Good"), "Cut");
            File.Delete(Path.Combine(Line("Less"), "Line A", "Conveyors", "Belt_Calc.xml"));
            var guard = Path.Combine(Line("Cut"), "Safety", "F_Guard.xml");
            File.WriteAllText(guard, File.ReadAllText(guard).Substring(0, 250));
            foreach (var name in new[] { "Good", "Good_Too", "Less", "Cut" }) Call("offline_open", new JsonObject { ["folder"] = Path.Combine(workDir, name) });

            JsonObject Args(string export, params (string key, string value)[] more)
            {
                var args = new JsonObject { ["export"] = export };
                foreach (var (key, value) in more) args[key] = value;
                return args;
            }
            List<(string what, JsonNode answer)> Answers(string export)
            {
                var good = export == "Good" ? "Good_Too" : "Good";
                var all = new List<(string, JsonNode)>
                {
                    ("references", Call("offline_find_references", Args(export, ("operand", "No_Such_Tag")))),
                    ("references on two", Call("offline_find_references", Args(export, ("operand", "No_Such_Tag"), ("other_export", good)))),
                    ("instances", Call("offline_instances", Args(export, ("name", "Conveyor_Ctrl")))),
                    ("why_off", Call("offline_check", Args(export, ("what", "why_off"), ("operand", "No_Such_Tag")))),
                    ("limits on two", Call("offline_check", Args(good, ("what", "timers_and_limits"), ("other_export", export)))),
                    ("report", Call("offline_check", Args(export, ("what", "all"), ("format", "markdown")))),
                    ("compare", Call("offline_compare", new JsonObject { ["left"] = good, ["right"] = export })),
                    ("compare brief", Call("offline_compare", new JsonObject { ["left"] = good, ["right"] = export, ["brief"] = true })),
                    ("compare report", Call("offline_compare", new JsonObject { ["left"] = export, ["right"] = good, ["brief"] = true, ["format"] = "markdown" })),
                    ("compare one", Call("offline_compare", new JsonObject { ["left"] = good, ["right"] = export, ["name"] = export == "Cut" ? "F_Guard" : "Belt_Calc" })),
                };
                foreach (var what in new[] { "written_twice", "never_used", "timers_and_limits", "graph", "call_tree", "safety", "interlocks", "all" })
                    all.Add((what, Call("offline_check", Args(export, ("what", what)))));
                return all;
            }
            foreach (var (what, answer) in Answers("Good")) Assert.True(answer["incomplete"] == null, what + ": " + answer["incomplete"]);
            foreach (var (export, expected) in new[] { ("Less", "INCOMPLETE: Less/PLC_Line_A: 1 block or data type is named in the code, but not in this export: Belt_Calc (in "),
                                                       ("Cut", "INCOMPLETE: Cut/PLC_Line_A: 1 file could not be read") })
                foreach (var (what, answer) in Answers(export))
                {
                    Assert.True(answer.AsObject().First().Key == "incomplete", export + ", " + what + ": first is " + answer.AsObject().First().Key);
                    Assert.True(answer["incomplete"]!.GetValue<string>().StartsWith(expected, StringComparison.Ordinal), export + ", " + what + ": " + answer["incomplete"]);
                    Assert.True(answer["incomplete"]!.GetValue<string>().Split(new[] { "INCOMPLETE" }, StringSplitOptions.None).Length == 2, what + " says it twice");
                    if (what.EndsWith("report")) { Assert.Contains("**INCOMPLETE: " + export, answer["markdown"]!.GetValue<string>().Replace("\\_", "_")); Assert.DoesNotContain("offline_open", answer["markdown"]!.GetValue<string>()); }
                }
            Assert.Equal("incomplete", Call("offline_list_blocks", Args("Cut")).AsObject().First().Key);
        }

        string CopyOf(string from, string name)
        {
            var to = Path.Combine(workDir, name);
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                var target = to + file.Substring(from.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
            return to;
        }

        [Fact]
        public void Two_exports_are_compared_object_by_object_and_one_block_in_detail()
        {
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Line_Export_New");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                var target = right + file.Substring(left.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
            var blocks = Path.Combine(right, "PLC_Line_A", "Program blocks");
            Replace(Path.Combine(blocks, "Line A", "Conveyors", "Conveyor_Ctrl.xml"), "<StartValue>100</StartValue>", "<StartValue>120</StartValue>");   // interface
            Replace(Path.Combine(blocks, "Diagnostics", "Line_Diag.scl"), ".cycleCount + 1;", ".cycleCount + 2;");                                       // SCL line 17
            Replace(Path.Combine(blocks, "Line A", "Valves", "libValve_Ctrl.liblink"), "b81e4d02", "4c07aaaa");                                           // library version
            Replace(Path.Combine(blocks, "Line A", "Lift_Sequence.xml"), "2026-12-14T15:37:42.7054434Z", "2026-12-17T09:00:00.0000000Z");               // only exported again
            Replace(Path.Combine(blocks, "Safety", "F_Guard.xml"), "<Culture>en-US</Culture>\r\n              <Text />", "<Culture>en-US</Culture>\r\n              <Text>Reworded</Text>");   // a comment only
            Replace(Path.Combine(right, "PLC_Line_A", "PLC tags", "Outputs Line A.xml"), "%Q10.1", "%Q10.2");                                             // a tag
            File.Delete(Path.Combine(blocks, "Line A", "Conveyors", "Belt_Calc.xml"));
            File.WriteAllText(Path.Combine(blocks, "Diagnostics", "New_Diag.scl"), "FUNCTION \"New_Diag\" : Void\nBEGIN\nEND_FUNCTION\n");

            System.Collections.Generic.Dictionary<string, string> Snapshot() => Directory.GetFiles(workDir, "*", SearchOption.AllDirectories)
                .ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f).Ticks + ":" + new FileInfo(f).Length);
            var before = Snapshot();
            var all = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right });
            Assert.Equal(8, all["same"]!.GetValue<int>());
            Assert.Equal(4, all["changed"]!.GetValue<int>());
            Assert.Equal(1, all["texts_only"]!.GetValue<int>());
            Assert.Equal("F_Guard", all["texts_only_objects"]![0]!.GetValue<string>());
            Assert.Equal("Belt_Calc", all["only_left_names"]![0]!.GetValue<string>());
            Assert.Equal("New_Diag", all["only_right_names"]![0]!.GetValue<string>());
            string Summary(string name) => all["changed_objects"]!.AsArray().Single(c => c!["name"]!.GetValue<string>() == name)!["summary"]!.GetValue<string>();
            Assert.Equal("interface: 1 change", Summary("Conveyor_Ctrl"));
            Assert.Equal("1 line differs", Summary("Line_Diag"));
            Assert.Equal("library version differs (b81e… / 4c07…)", Summary("libValve_Ctrl"));
            Assert.Equal("1 tag differs", Summary("Outputs Line A"));

            JsonNode One(string name) => Call("offline_compare", new JsonObject { ["left"] = "Line_Export", ["right"] = "Line_Export_New", ["name"] = name });
            Assert.Contains(One("Conveyor_Ctrl")["differences"]!.AsArray(), d => d!.GetValue<string>().StartsWith("interface Input Speed") && d.GetValue<string>().Contains("120"));
            Assert.Equal("line 17: \"Line_Data\".cycleCount := \"Line_Data\".cycleCount + 1; → \"Line_Data\".cycleCount := \"Line_Data\".cycleCount + 2;",
                One("Line_Diag")["differences"]![0]!.GetValue<string>());
            Assert.Equal("tag Lamp_Fault: %Q10.1 → %Q10.2", One("Outputs Line A")["differences"]![0]!.GetValue<string>());
            Assert.Equal("only comments or titles differ", One("F_Guard")["result"]!.GetValue<string>());
            Assert.Equal("the same", One("Lift_Sequence")["result"]!.GetValue<string>());
            Assert.Equal("only on the left", One("Belt_Calc")["result"]!.GetValue<string>());

            // nothing was written into either folder
            Assert.Equal(before, Snapshot());
        }

        [Fact]
        public void An_export_network_change_is_named_in_the_words_of_the_compare()
        {
            var left = CopyFixture();
            var right = Path.Combine(workDir, "Changed");
            foreach (var file in Directory.GetFiles(left, "*", SearchOption.AllDirectories))
            {
                var target = right + file.Substring(left.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
            // in network 1 an operand changes: #Speed is read where it was #Value
            var fb = Path.Combine(right, "PLC_Line_A", "Program blocks", "Line A", "Conveyors", "Conveyor_Ctrl.xml");
            Replace(fb, "<Component Name=\"Speed\" />", "<Component Name=\"lastSpeed\" />");
            var one = Call("offline_compare", new JsonObject { ["left"] = left, ["right"] = right, ["name"] = "Conveyor_Ctrl" });
            Assert.Equal("changed", one["result"]!.GetValue<string>());
            Assert.Contains(one["differences"]!.AsArray(), d => d!.GetValue<string>().StartsWith("network 1: ") && d.GetValue<string>().Contains("lastSpeed"));
        }

        [Fact]
        public void Odd_folders_links_open_files_half_written_files_and_folders_that_are_no_export()
        {
            // reviewer, 2026-12-17
            // Windows only: a junction needs cmd.exe mklink, and a FileShare.None lock is not enforced elsewhere
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return;
            var folder = CopyFixture();
            var blocks = Path.Combine(folder, "PLC_Line_A", "Program blocks");
            var link = Path.Combine(blocks, "Loop");
            var linked = false;
            try
            {
                // a junction back up to the export folder: following it would never end
                using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + folder + "\"")
                       { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
                    mklink!.WaitForExit(10000);
                linked = Directory.Exists(link);

                var lockedPath = Path.Combine(blocks, "Locked_Data.xml");
                File.WriteAllText(lockedPath, File.ReadAllText(Path.Combine(blocks, "Line_Data.xml")).Replace("<Name>Line_Data</Name>", "<Name>Locked_Data</Name>"));
                var conveyor = File.ReadAllText(Path.Combine(blocks, "Line A", "Conveyors", "Conveyor_Ctrl.xml"));
                File.WriteAllText(Path.Combine(blocks, "Half_Written.xml"), conveyor.Substring(0, conveyor.Length / 2));
                // another program writing a file (it lets others read), and one holding a file for itself alone
                using (new FileStream(Path.Combine(blocks, "Line_Data.xml"), FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                using (new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var open = Call("offline_open", new JsonObject { ["folder"] = folder });
                    Assert.Equal(10, open["plcs"]![0]!["blocks"]!.GetValue<int>());   // Line_Data is read although it is open for writing
                    var unreadable = open["unreadable"]!.AsArray().ToDictionary(u => u!["file"]!.GetValue<string>(), u => u!["reason"]!.GetValue<string>());
                    Assert.StartsWith("could not be opened", unreadable["PLC_Line_A/Program blocks/Locked_Data.xml"]);
                    Assert.StartsWith("the file is cut or damaged (line ", unreadable["PLC_Line_A/Program blocks/Half_Written.xml"]);
                    if (linked) Assert.Contains("not followed", unreadable["PLC_Line_A/Program blocks/Loop/"]);
                    Assert.Equal(linked ? 3 : 2, unreadable.Count);
                    Assert.Equal("Static cycleCount: DInt", Call("offline_read_networks", new JsonObject { ["name"] = "Line_Data" })["members"]![0]!.GetValue<string>());
                }
            }
            finally { if (linked) Directory.Delete(link); }

            // a folder of other XML files is said to be no export, instead of an empty list
            var other = Path.Combine(workDir, "Other", "Settings");
            Directory.CreateDirectory(other);
            File.WriteAllText(Path.Combine(other, "settings.xml"), "<settings><colour>blue</colour></settings>");
            var (isError, text) = CallRaw("offline_open", new JsonObject { ["folder"] = Path.Combine(workDir, "Other") });
            Assert.True(isError);
            Assert.Contains("is not a TIA Portal export folder", text);

            // an export with only one of the three areas
            var tagsOnly = Path.Combine(workDir, "Tags_Only", "PLC_1", "PLC tags");
            Directory.CreateDirectory(tagsOnly);
            File.Copy(Path.Combine(Fixture, "PLC_Line_A", "PLC tags", "Outputs Line A.xml"), Path.Combine(tagsOnly, "Outputs Line A.xml"));
            var tags = Call("offline_open", new JsonObject { ["folder"] = Path.Combine(workDir, "Tags_Only") })["plcs"]![0]!;
            Assert.Equal(0, tags["blocks"]!.GetValue<int>());
            Assert.Equal(1, tags["tag_tables"]!.GetValue<int>());

            // a network path, where this machine shares its drive (skipped where it does not)
            var unc = @"\\localhost\" + Fixture.Substring(0, 1) + "$" + Fixture.Substring(2);
            bool reachable;
            try { reachable = Directory.Exists(unc); } catch { reachable = false; }
            if (reachable) Assert.Equal(10, Call("offline_open", new JsonObject { ["folder"] = unc })["plcs"]![0]!["blocks"]!.GetValue<int>());
        }

        [Fact]
        public void Two_mirror_PLCs_with_the_same_blocks_are_never_mixed_up()
        {
            // reviewer, 2026-12-17: mirror lines, the same block names in two PLC folders, one block differs
            var folder = CopyFixture();
            var a = Path.Combine(folder, "PLC_Line_A");
            var b = Path.Combine(folder, "PLC_Line_B");
            foreach (var file in Directory.GetFiles(a, "*", SearchOption.AllDirectories))
            {
                var target = b + file.Substring(a.Length);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
            Replace(Path.Combine(b, "Program blocks", "Diagnostics", "Line_Diag.scl"), ".cycleCount + 1;", ".cycleCount + 2;");
            Call("offline_open", new JsonObject { ["folder"] = folder });

            // without plc the tools that read one PLC ask which
            foreach (var (tool, args) in new[] { ("offline_list_blocks", new JsonObject()), ("offline_read_networks", new JsonObject { ["name"] = "Line_Diag" }) })
            {
                var (isError, text) = CallRaw(tool, args);
                Assert.True(isError, tool);
                Assert.Contains("PLC_Line_A, PLC_Line_B", text);
            }
            string Line17(string plc) => Call("offline_read_networks", new JsonObject { ["name"] = "Line_Diag", ["plc"] = plc, ["from"] = 17, ["to"] = 17 })["lines"]![0]!.GetValue<string>();
            Assert.EndsWith("+ 1;", Line17("PLC_Line_A"));
            Assert.EndsWith("+ 2;", Line17("PLC_Line_B"));
            Assert.Equal("PLC_Line_B/Program blocks/Diagnostics/Line_Diag.scl",
                Call("offline_list_blocks", new JsonObject { ["plc"] = "PLC_Line_B", ["name_contains"] = "Line_Diag" })["items"]![0]!["source"]!.GetValue<string>());

            // where-used: every use names its PLC; one PLC asked, only its uses
            var both = Call("offline_find_references", new JsonObject { ["operand"] = "Conveyor_Run", ["contains"] = false });
            Assert.Equal(2, both["count"]!.GetValue<int>());
            Assert.Equal(new[] { "PLC_Line_A", "PLC_Line_B" }, both["usages"]!.AsArray().Select(u => u!["plc"]!.GetValue<string>()).OrderBy(p => p, StringComparer.Ordinal).ToArray());
            Assert.Equal(2, both["index"]!.AsArray().Count);
            var onlyB = Call("offline_find_references", new JsonObject { ["operand"] = "Conveyor_Run", ["plc"] = "PLC_Line_B", ["contains"] = false });
            Assert.Equal("PLC_Line_B", onlyB["plc"]!.GetValue<string>());                         // one PLC searched: named once, not on each use (2026-12-21)
            Assert.Null(onlyB["usages"]!.AsArray().Single()!["plc"]);

            // the two PLCs of one export compared: only the block that differs
            var compare = Call("offline_compare", new JsonObject());
            Assert.Equal("Line_Export/PLC_Line_A", compare["left"]!.GetValue<string>());
            Assert.Equal("Line_Export/PLC_Line_B", compare["right"]!.GetValue<string>());
            Assert.Equal(13, compare["same"]!.GetValue<int>());
            Assert.Equal("Line_Diag", compare["changed_objects"]!.AsArray().Single()!["name"]!.GetValue<string>());
            Assert.EndsWith("+ 2;", Call("offline_compare", new JsonObject { ["name"] = "Line_Diag" })["differences"]![0]!.GetValue<string>());
            var reversed = Call("offline_compare", new JsonObject { ["left_plc"] = "PLC_Line_B", ["right_plc"] = "PLC_Line_A", ["name"] = "Line_Diag" });
            Assert.EndsWith("+ 1;", reversed["differences"]![0]!.GetValue<string>());
        }

        [Fact]
        public void A_limit_asked_for_is_given_in_full_as_tia_list_blocks_does()
        {
            // a real export (2026-12-17): limit=5000 gave 155 of 1,556 items, while tia_list_blocks gives all it is asked for
            var folder = CopyFixture();
            var blocks = Path.Combine(folder, "PLC_Line_A", "Program blocks", "Many");
            Directory.CreateDirectory(blocks);
            var db = File.ReadAllText(Path.Combine(Fixture, "PLC_Line_A", "Program blocks", "Line_Data.xml"));
            for (var i = 0; i < 900; i++)
                File.WriteAllText(Path.Combine(blocks, "Data_" + i + ".xml"), db.Replace("<Name>Line_Data</Name>", "<Name>Data_With_A_Long_Name_" + i + "</Name>"));
            Call("offline_open", new JsonObject { ["folder"] = folder });
            var shortList = Call("offline_list_blocks", new JsonObject());
            Assert.True(shortList["truncated"]!.GetValue<bool>());
            Assert.Contains("limit=914", shortList["left_out"]!.GetValue<string>());
            Assert.Equal(914, Call("offline_list_blocks", new JsonObject { ["limit"] = 5000 })["items"]!.AsArray().Count);
        }

        [Fact]
        public void A_file_it_cannot_read_is_named_and_the_rest_still_works_and_nothing_is_written()
        {
            var folder = CopyFixture();
            var blocks = Path.Combine(folder, "PLC_Line_A", "Program blocks");
            File.WriteAllText(Path.Combine(blocks, "Broken.xml"), "<Document><SW.Blocks.FB ID=\"0\"><AttributeList>");
            File.WriteAllText(Path.Combine(blocks, "Empty_Link.liblink"), "nothing here\r\n");
            File.WriteAllText(Path.Combine(blocks, "notes.txt"), "not exported by TIA Portal");
            var before = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f).Ticks + ":" + new FileInfo(f).Length);

            var open = Call("offline_open", new JsonObject { ["folder"] = folder });
            Assert.Equal(2, open["unreadable_count"]!.GetValue<int>());
            var unreadable = open["unreadable"]!.AsArray();
            Assert.Contains(unreadable, u => u!["file"]!.GetValue<string>() == "PLC_Line_A/Program blocks/Broken.xml" && u["reason"]!.GetValue<string>().StartsWith("the file is cut or damaged (line "));
            Assert.Contains(unreadable, u => u!["file"]!.GetValue<string>() == "PLC_Line_A/Program blocks/Empty_Link.liblink" && u["reason"]!.GetValue<string>().Contains("TypeGuid"));
            Assert.Equal(1, open["other_files"]![".txt"]!.GetValue<int>());
            Assert.Equal(10, open["plcs"]![0]!["blocks"]!.GetValue<int>());
            Assert.Equal(14, Call("offline_list_blocks", new JsonObject())["count"]!.GetValue<int>());

            var after = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .ToDictionary(f => f, f => File.GetLastWriteTimeUtc(f).Ticks + ":" + new FileInfo(f).Length);
            Assert.Equal(before, after);
        }

        [Fact]
        public void Two_PLCs_and_two_exports_are_told_apart()
        {
            var folder = CopyFixture();
            var second = Path.Combine(folder, "PLC_Line_B");
            foreach (var file in Directory.GetFiles(Path.Combine(folder, "PLC_Line_A"), "*", SearchOption.AllDirectories))
            {
                var target = second + file.Substring(Path.Combine(folder, "PLC_Line_A").Length);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(file, target);
            }
            File.Delete(Path.Combine(second, "Program blocks", "Line_Data.xml"));

            var open = Call("offline_open", new JsonObject { ["folder"] = folder });
            Assert.Equal(new[] { "PLC_Line_A", "PLC_Line_B" }, open["plcs"]!.AsArray().Select(p => p!["name"]!.GetValue<string>()).ToArray());
            var (isError, text) = CallRaw("offline_list_blocks", new JsonObject());
            Assert.True(isError);
            Assert.Contains("PLC_Line_A, PLC_Line_B", text);
            Assert.Equal(13, Call("offline_list_blocks", new JsonObject { ["plc"] = "plc_line_b" })["count"]!.GetValue<int>());

            // a second export: then 'export' names which one
            Call("offline_open", new JsonObject { ["folder"] = Path.Combine(Fixture, "PLC_Line_A") });
            (isError, text) = CallRaw("offline_list_blocks", new JsonObject { ["plc"] = "PLC_Line_A" });
            Assert.True(isError);
            Assert.Contains("Several export folders are open", text);
            Assert.Equal(14, Call("offline_list_blocks", new JsonObject { ["export"] = "PLC_Line_A" })["count"]!.GetValue<int>());
            Assert.Equal(14, Call("offline_list_blocks", new JsonObject { ["export"] = folder, ["plc"] = "PLC_Line_A" })["count"]!.GetValue<int>());
        }

        [Fact]
        public void The_offline_code_never_uses_TIA_Portal_or_Openness()
        {
            // the owner, 2026-12-17: the offline tools work with no TIA Portal installed; nothing in them may load the Openness DLL
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "build.ps1"))) dir = dir.Parent;
            Assert.NotNull(dir);
            var files = Directory.GetFiles(Path.Combine(dir!.FullName, "src", "TiaMcpBridge", "Offline"), "*.cs");
            Assert.NotEmpty(files);
            foreach (var file in files)
                foreach (var word in new[] { "Late.", "OpennessRuntime", "TiaSession", "Siemens.Engineering" })
                    Assert.False(File.ReadAllText(file).Contains(word), Path.GetFileName(file) + " uses " + word);
        }

        /// <summary>
        /// Every refusal, unreadable reason and format error the offline tools can give, by its words (reviewer, 2026-12-17:
        /// "every message read by a technician"). Each says what was found and what to do. A new or changed one fails here:
        /// read it as a technician would, then add it to the list.
        /// </summary>
        [Fact]
        public void Every_offline_message_is_listed_so_a_new_one_is_read_before_it_ships()
        {
            var known = new[]
            {
                // the change history (item 16)
                " cannot be read (…). Nothing was filed.",
                " is not a history folder and not empty. Give an empty or a new folder:",
                "'date' is the day of the export, as 2026-12-29 or 2026-12-29 14:30, no",
                "'history' is missing: the folder that keeps the exports. Ask the user ",
                "'history' must be the full path of a folder, e.g. D:\\Exports\\History; ",
                "'…' cannot be a folder's name: give another name for this PLC with 'as",
                "Checking the export…The export changed while it was copied: wait until",
                "Name the PLC with 'plc': …, ….",
                "No PLC '…' in this history. It holds: …, ….",
                "No block, data type or tag table '…' in any of the … exports of …. Che",
                "No export '…'. There are: …, ….",
                "No finished export of … in this history…; not finished: …, ……. File th",
                "The copy is in …, but its record could not be written (…), so it does ",
                "The export could not be copied into the history: …x…. Nothing was file",
                "The export has no comments or titles in '…'…: it has none at all.…. It",
                "The export of … is the first of this PLC: there is none before it to c",
                "The files' date (…yyyy-MM-dd…) cannot be the day of the export. Ask th",
                "The history folder … cannot be written: …. Nothing was filed.",
                "The history must be a folder of its own, not in the export folder and ",
                "There is no history in … yet: offline_file_export files the first expo",
                "There is no word in '…' to look for.",
                "This Windows user may not write into …. Nothing was filed.…Somebody el",
                "This looks like another PLC of the same name: only … of its … objects ",
                "from=… is past the end: there are …. Start again without 'from'.",
                " holds more than … files: that is not one export folder. Give the fold",
                " is a block's own name, and … blocks write one of that name: say which",
                " is a file. Give the folder TIA Portal exported into (the one with the",
                "from=… is past the end: the call tree has … lines.",
                "what='why_off' needs 'operand': the output or memory bit to trace, e.g",
                "other_plc names the same PLC (…): name a second PLC of the export, or ",
                " holds no PLC program, only …, … …: offline mode reads the PLC program",
                " is not a TIA Portal export folder: none of its … .xml, .scl or .libli",
                "'folder' is missing: the folder TIA Portal exported the PLC into.",
                "'match' must be 'folder' (the default: same folder and name) or 'name'",
                "'format' must be 'json' (the default) or 'markdown' (a short report to",
                " has … steps… sequences with … steps…: too long for a table in the cha",
                "'name' is missing: the GRAPH block, or a folder with GRAPH blocks.",
                "The sequence could not be read (…; …). Export it again.",
                "This PLC has no GRAPH block in the export.…No GRAPH block and no folde",
                "'name' is missing: the block, data type, tag table or library link to ",
                "'name' must name a function block (or a library block) whose instance ",
                "'operand' is missing: the tag, DB member, #local, %address or block to",
                "'operand' is missing: the words to look for, for example: door station",
                "'rename' pairs a part of the left side's names with the right side's: ",
                "'to' must not be smaller than 'from'.",
                "'what' must be 'written_twice' (an output or memory written in more th",
                "'…' is not a folder path: give the full path of the export folder, e.g",
                "'…name…' has only … lines.",
                "'…name…' has only … tags.",
                "'…' has only … members.",
                "/",
                "/…a link to another folder (junction or symbolic link): not followed, ",
                "Name the first PLC with plc (…, …).",
                "Name the second PLC with other_plc (…, …), or a second export with oth",
                "No '…' in … of the export ….… Its file could not be read: ….…… Close: ",
                "No '…' on either side (…left…, …right…).",
                "No PLC '…' in the export …. Its PLCs: …, ….",
                "No export folder is open: call offline_open with the folder TIA Portal",
                "No exported PLC in …: expected a folder per PLC with 'Program blocks',",
                "No folder '…' in ….…folders",
                "No open export '…'. Open: …, …; offline_open opens another.",
                "Several export folders are open: name one with 'export' (…, …).",
                "The export … holds … PLCs: name one with 'plc' (…, …).",
                "The sequence \"…\" could not be read (…): export the block again.",
                "The sequence \"…\" has no step …. Give one of its steps by number or nam",
                "The file … could not be read (…): if another program is writing it, wa",
                "The folder … does not exist (or this user cannot see it): check the pa",
                "To compare two PLCs of the export … name them with left_plc and right_",
                "a library link without 'TypeGuid:' or 'VersionGuid:'",
                "could not be opened (…): if TIA Portal or another program is still wri",
                "from=… is past the end: … objects changed.",
                "left_plc and right_plc are the same PLC (…): there is nothing to compa",
                "no FUNCTION, FUNCTION_BLOCK, ORGANIZATION_BLOCK, DATA_BLOCK or TYPE in",
                "no TIA Portal object in it (not a file TIA Portal exported)",
                "the file is cut or damaged: END_… is missing at its end",
                "plc and other_plc are the same PLC (…): name two different PLCs, or a ",
            };
            var source = Directory.GetFiles(Path.Combine(RepositoryRoot(), "src", "TiaMcpBridge", "Offline"), "*.cs").OrderBy(f => f, StringComparer.Ordinal)
                                  .Select(File.ReadAllText).Aggregate("", (a, b) => a + b);
            // the text pieces of each call, read up to its own closing bracket (a ");" inside a message ended an earlier regex early)
            System.Collections.Generic.List<string> Pieces(int at)
            {
                var pieces = new System.Collections.Generic.List<string>();
                var depth = 0;
                for (var i = at; i < source.Length; i++)
                {
                    var c = source[i];
                    if (c == '"')
                    {
                        var text = new System.Text.StringBuilder();
                        for (i++; i < source.Length && source[i] != '"'; i++)
                        {
                            if (source[i] == '\\' && i + 1 < source.Length) { i++; text.Append(source[i] == 'n' ? '\n' : source[i]); }
                            else text.Append(source[i]);
                        }
                        pieces.Add(text.ToString());
                    }
                    else if (c == '\'') i += source[i + 1] == '\\' ? 3 : 2;              // a char literal: '"', '\\'
                    else if (c == '(') depth++;
                    else if (c == ')' && --depth == 0) break;
                }
                return pieces;
            }
            var found = System.Text.RegularExpressions.Regex.Matches(source, @"(?:new UserError|new FormatException|Unreadable\.Add)\(").Cast<System.Text.RegularExpressions.Match>()
                .Select(m => Pieces(m.Index + m.Length - 1)).Where(l => l.Count > 0)
                .Select(l => string.Join("…", l)).Select(s => s.Length > 70 ? s.Substring(0, 70) : s)
                .Distinct().OrderBy(s => s, StringComparer.Ordinal).ToList();
            var added = found.Except(known).ToList();
            Assert.True(added.Count == 0, "New offline messages; read each as a technician would (what was found, what to do), then list it:\n" + string.Join("\n", added));
            Assert.Empty(known.Except(found));
        }

        [Fact]
        public void A_project_or_a_project_archive_given_instead_of_an_export_says_what_it_is_and_what_to_do()
        {
            var project = Path.Combine(workDir, "Line_Project");
            Directory.CreateDirectory(Path.Combine(project, "System"));
            File.WriteAllText(Path.Combine(project, "Line_Project.ap20"), "");
            var text = Error("offline_open", new JsonObject { ["folder"] = project });
            Assert.Contains("Line_Project.ap20 is a TIA Portal project, not an export: open it in TIA Portal, then export the PLC with TIA Portal's Version Control Interface", text);
            Assert.Contains("never opens a project", text);

            var archive = Path.Combine(workDir, "Archives");
            Directory.CreateDirectory(archive);
            File.WriteAllText(Path.Combine(archive, "Line_2026.zap21"), "");
            Assert.Contains("is a TIA Portal project archive, not an export: retrieve it in TIA Portal (Project > Retrieve)", Error("offline_open", new JsonObject { ["folder"] = archive }));
            Assert.Contains("project archive", Error("offline_open", new JsonObject { ["folder"] = Path.Combine(archive, "Line_2026.zap21") }));
        }

        [Fact]
        public void Texts_for_a_technician_hold_no_developer_words()
        {
            // reviewer, 2026-12-18: read by someone at the machine; names of files (".xml") and TIA Portal's own names stay
            var words = new System.Text.RegularExpressions.Regex(@"(?<![\w.'])(XML|SimaticML|pars(e|ed|er|ing)|exceptions?|DTO|null|index(ed|es)?|serializ\w*|JSON|regex|enum|namespace|schema|stack trace)(?![\w'])",
                                                                 System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            Assert.Matches(words, "not valid XML");
            Assert.DoesNotMatch(words, "none of its 3 .xml files");
            var src = Path.Combine(RepositoryRoot(), "src", "TiaMcpBridge");
            var files = Directory.GetFiles(Path.Combine(src, "Offline"), "*.cs")
                                 .Concat(new[] { "ChangeTracking.cs", "ExportView.cs" }.Select(f => Path.Combine(src, "App", f)))
                                 .Concat(new[] { "BlockDiff.cs", "FbdChanges.cs" }.Select(f => Path.Combine(src, "Viewer", f))).ToList();
            var found = new System.Collections.Generic.List<string>();
            foreach (var file in files)
                foreach (var line in File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.Contains("Log.")))
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(line, "\"((?:[^\"\\\\]|\\\\.)*)\""))
                        if (m.Groups[1].Value.Contains(" ") && words.IsMatch(m.Groups[1].Value)) found.Add(Path.GetFileName(file) + ": " + m.Groups[1].Value);
            Assert.True(found.Count == 0, "Say it in a technician's words:\n" + string.Join("\n", found));
            // the program's own error text is not shown either: PlainWords.Why says it (NotProgramException carries our own words)
            var raw = files.Where(f => Path.GetFileName(f) != "PlainWords.cs").SelectMany(f => File.ReadAllLines(f).Where(l => l.Contains("e.Message") && !l.Contains("Log.") && !l.Contains("export.NotRead[e.Message]")).Select(l => Path.GetFileName(f) + ": " + l.Trim())).ToList();
            Assert.True(raw.Count == 0, "Use PlainWords.Why(e):\n" + string.Join("\n", raw));

            Assert.Equal("the file is cut or damaged (line 1)", PlainWords.Why(Assert.ThrowsAny<System.Xml.XmlException>(() => System.Xml.Linq.XDocument.Parse("<a><b></a>"))));
            Assert.DoesNotContain("Object reference", PlainWords.Why(new NullReferenceException("Object reference not set to an instance of an object.")));
            Assert.Equal("it is no longer there", PlainWords.Why(new AggregateException(new FileNotFoundException("x"))));
        }

        [Fact]
        public void Every_refusal_in_the_source_is_in_plain_words()
        {
            // reviewer, 2026-12-21: every UserError, wherever it is, also over several lines and in ToolCatalog.cs
            var words = new System.Text.RegularExpressions.Regex(@"(?<![\w.'])(XML|SimaticML|pars(e|ed|er|ing)|exceptions?|DTO|null|index(ed|es)?|serializ\w*|JSON|regex|enum|namespace|schema|stack trace)(?![\w'])",
                                                                 System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            // an array's index, and answers to whoever sent or asked for XML (Claude)
            var fine = new System.Text.RegularExpressions.Regex(@"name\[index\]|: an index that is|: the index |format='xml'|\(format xml\)|for replace / insert\) xml|^The xml |is not valid XML: |" +
                                                                @"^The XML is not valid: |Check the XML\.|<Number> in the XML|<Namespace />");
            var src = Path.Combine(RepositoryRoot(), "src", "TiaMcpBridge");
            var refusals = 0;
            var found = new System.Collections.Generic.List<string>();
            foreach (var file in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
                                          .Where(f => !f.Substring(src.Length).Split(Path.DirectorySeparatorChar).Any(d => d == "obj" || d == "bin")))
            {
                var code = File.ReadAllText(file);
                for (var at = code.IndexOf("new UserError(", StringComparison.Ordinal); at >= 0; at = code.IndexOf("new UserError(", at + 1, StringComparison.Ordinal))
                {
                    refusals++;
                    var depth = 0;
                    for (var i = code.IndexOf('(', at); i < code.Length; i++)
                    {
                        if (code[i] == '(') depth++;
                        else if (code[i] == ')' && --depth == 0) break;
                        else if (code[i] == '"')
                        {
                            var start = ++i;
                            while (i < code.Length && code[i] != '"') i += code[i] == '\\' ? 2 : 1;
                            var text = code.Substring(start, Math.Min(i, code.Length) - start);
                            if (text.Contains(" ") && words.IsMatch(text) && !fine.IsMatch(text)) found.Add(Path.GetFileName(file) + ": " + text);
                        }
                    }
                }
            }
            Assert.True(refusals > 250, "only " + refusals + " refusals found: the search no longer works");
            Assert.True(found.Count == 0, "Say it in a technician's words:\n" + string.Join("\n", found));
        }

        [Fact]
        public void Online_and_app_texts_hold_no_developer_words_a_technician_would_stumble_over()
        {
            // reviewer, 2026-12-18: the same check as offline, for the online tools' refusals and notes and the app
            var words = new System.Text.RegularExpressions.Regex(@"(?<![\w.'])(XML|SimaticML|pars(e|ed|er|ing)|exceptions?|DTO|null|index(ed|es)?|serializ\w*|JSON|regex|enum|namespace|schema|stack trace)(?![\w'])",
                                                                 System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            // what may stay: the documented "cross-reference index", an array's index, and answers to whoever sent or asked for XML (Claude)
            var fine = new System.Text.RegularExpressions.Regex(@"[Cc]ross-reference index|name\[index\]|: an index that is|: the index |whole=true|format='xml'|\(format xml\)|for replace / insert\) xml|^The xml |" +
                                                                @"is not valid XML: |^The XML is not valid: |Check the XML\.|<Number> in the XML|<Namespace />|characters \(xml\)|too big for one answer as XML|^Parse error: |^index of ");
            var src = Path.Combine(RepositoryRoot(), "src", "TiaMcpBridge");
            var files = new[] { "Tia", "App", "Mcp", "Tools", "Viewer", "Setup" }.SelectMany(d => Directory.GetFiles(Path.Combine(src, d), "*.cs", SearchOption.AllDirectories))
                        .Where(f => Path.GetFileName(f) != "ToolCatalog.cs").ToList();                     // the tools' descriptions are for Claude
            var found = new System.Collections.Generic.List<string>();
            foreach (var file in files)
                foreach (var line in File.ReadAllLines(file).Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal) && !l.Contains("Log.")))
                    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(line, "\"((?:[^\"\\\\]|\\\\.)*)\""))
                        if (m.Groups[1].Value.Contains(" ") && words.IsMatch(m.Groups[1].Value) && !fine.IsMatch(m.Groups[1].Value.Trim().Length == 0 ? "" : m.Groups[1].Value))
                            found.Add(Path.GetFileName(file) + ": " + m.Groups[1].Value);
            Assert.True(found.Count == 0, "Say it in a technician's words:\n" + string.Join("\n", found));
            // the app shows no raw program error: PlainWords.Said keeps TIA Portal's own text and the bridge's refusals
            var raw = files.Where(f => f.Contains(Path.DirectorySeparatorChar + "App" + Path.DirectorySeparatorChar) || Path.GetFileName(f) == "BlockView.cs" || Path.GetFileName(f) == "DashboardForm.cs")
                           .SelectMany(f => File.ReadAllLines(f).Where(l => l.Contains("e.Message") && !l.Contains("Log.") && !l.Contains("UserError")).Select(l => Path.GetFileName(f) + ": " + l.Trim())).ToList();
            // the online tools and the setup: a caught error of any kind goes through the same rule
            raw.AddRange(files.SelectMany(f => File.ReadAllLines(f).Where(l => l.Contains("catch (Exception") && l.Contains("e.Message") && !l.Contains("Log.") && !l.Contains("e.Message.IndexOf"))
                                                           .Select(l => Path.GetFileName(f) + ": " + l.Trim())));
            Assert.True(raw.Count == 0, "Use PlainWords.Said(e):\n" + string.Join("\n", raw));
        }

        [Fact]
        public void An_error_of_the_bridge_itself_is_said_plainly_and_TIA_Portals_own_text_stays()
        {
            Tool Failing(string name, bool writes, Func<Exception> e) =>
                new Tool { Name = name, Title = name, Description = name, InputSchema = new Schema().Build(), Writes = writes, Handler = a => throw e() };
            var server = new McpServer(new System.Collections.Generic.List<Tool>
            {
                Failing("tia_list_tags", false, () => new NullReferenceException("Object reference not set to an instance of an object.")),
                Failing("tia_write_tags", true, () => new InvalidCastException("Unable to cast object of type 'A' to type 'B'.")),
                Failing("tia_compile", false, () => new InvalidOperationException("The PLC is being edited by another user.")),
            }, "test");
            string Said(string tool) => Assert.IsType<JsonObject>(server.HandleLine(new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = new JsonObject() },
            }.ToJsonString()))["result"]!["content"]![0]!["text"]!.GetValue<string>();
            Assert.Contains("The bridge made an error of its own (the details are in the bridge", Said("tia_list_tags"));
            Assert.DoesNotContain("Object reference", Said("tia_list_tags"));
            Assert.Contains("Nothing was changed.", Said("tia_write_tags"));
            Assert.DoesNotContain("Unable to cast", Said("tia_write_tags"));
            Assert.Contains("The PLC is being edited by another user.", Said("tia_compile"));
        }

        [Fact]
        public void An_SCL_call_keeps_the_name_of_the_block_it_calls_and_is_found_as_a_use()
        {
            // found on real V20 and V21 exports, 2026-12-19: SCL keeps the called name in Instance, and it was lost
            string Code(string xml) => TiaMcpBridge.Viewer.SimaticMl.SourceText(System.Xml.Linq.XElement.Parse(xml));
            const string Arguments = "<Token Text=\"(\" /><Token Text=\")\" />";
            Assert.Equal("\"Scale\"()", Code("<Access Scope=\"Call\"><CallInfo BlockType=\"FC\"><Instance Scope=\"GlobalVariable\"><Component Name=\"Scale\" /></Instance>" + Arguments + "</CallInfo></Access>"));
            Assert.Equal("#Pump()", Code("<Access Scope=\"Call\"><CallInfo Name=\"Pump_FB\" BlockType=\"FB\"><Instance Scope=\"LocalVariable\"><Component Name=\"Pump\" /></Instance>" + Arguments + "</CallInfo></Access>"));
            Assert.Equal("\"Pump_DB\"()", Code("<Access Scope=\"Call\"><CallInfo Name=\"Pump_FB\" BlockType=\"FB\"><Instance Scope=\"GlobalVariable\"><Component Name=\"Pump_DB\" /></Instance>" + Arguments + "</CallInfo></Access>"));
            Assert.Equal("ABS()", Code("<Access Scope=\"Call\"><Instruction Name=\"ABS\">" + Arguments + "</Instruction></Access>"));

            foreach (var version in new[] { "V20", "V21" })
            {
                var folder = Path.Combine(Fixture, "..", "Versions", version);
                Call("offline_open", new JsonObject { ["folder"] = folder });
                Assert.Contains(Call("offline_read_networks", new JsonObject { ["export"] = version, ["name"] = "ZZ_Conveyor", ["from"] = 1, ["to"] = 1 })["networks"]![0]!["lines"]!.AsArray(), l => l!.GetValue<string>().Contains("\"ZZ_Scale\"(Raw := #Raw_Speed)"));
                var uses = Call("offline_find_references", new JsonObject { ["export"] = version, ["operand"] = "ZZ_Scale" })["usages"]!.AsArray();
                Assert.Contains(uses, u => u!["block"]!.GetValue<string>() == "ZZ_Conveyor" && u["access"]!.GetValue<string>() == "Call");
            }
        }

        [Fact]
        public void A_V20_and_a_V21_export_differ_only_where_the_block_does()
        {
            // the number differs and one time is changed: the layout (V20 breaks the long call, drops indentation) is no difference
            var versions = Path.Combine(Fixture, "..", "Versions");
            var copy = Path.Combine(workDir, "V21_number");
            foreach (var file in Directory.GetFiles(Path.Combine(versions, "V21"), "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(copy, file.Substring(Path.Combine(versions, "V21").Length + 1));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var text = System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(file), "<Number>\\d+</Number>", "<Number>77</Number>");
                File.WriteAllText(target, text);
            }
            JsonArray Differences(string name) => Call("offline_compare", new JsonObject { ["left"] = Path.Combine(versions, "V20"), ["right"] = copy, ["name"] = name })["differences"]!.AsArray();
            foreach (var name in new[] { "ZZ_Scale", "ZZ_Conveyor" })
                Assert.StartsWith("Number: ", Assert.Single(Differences(name))!.GetValue<string>());
            var all = Call("offline_compare", new JsonObject { ["left"] = Path.Combine(versions, "V20"), ["right"] = copy });
            Assert.DoesNotContain("network changed", all.ToJsonString());

            var conveyor = Directory.GetFiles(copy, "ZZ_Conveyor.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(conveyor, File.ReadAllText(conveyor).Replace("T#2S", "T#3S"));
            var lines = Differences("ZZ_Conveyor").Select(l => l!.GetValue<string>()).ToList();
            Assert.Equal(2, lines.Count);
            Assert.StartsWith("network 1, line 2", lines[0]);
            Assert.Contains("T#2S", lines[0]);
            Assert.Contains("T#3S", lines[0]);
        }

        [Theory]
        [InlineData("IF #a THEN\n   #b := 1;\nEND_IF;", "IF #a THEN #b:=1; END_IF;", true)]
        [InlineData("#b := 'a  b';", "#b := 'a b';", false)]
        [InlineData("\"My Tag\" := 1;", "\"MyTag\" := 1;", false)]
        [InlineData("// off\n#b := 1;", "// off #b := 1;", false)]
        public void Layout_is_no_difference_but_text_and_comments_are(string left, string right, bool same) =>
            Assert.Equal(same, TiaMcpBridge.Viewer.BlockDiff.Squeeze(left) == TiaMcpBridge.Viewer.BlockDiff.Squeeze(right));

        string Error(string tool, JsonObject args)
        {
            var (isError, text) = CallRaw(tool, args);
            Assert.True(isError, tool + " did not refuse: " + text);
            return text;
        }

        static string RepositoryRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "build.ps1"))) return dir.FullName;
            throw new DirectoryNotFoundException("the repository above " + AppContext.BaseDirectory);
        }

        [Fact]
        public void Without_an_export_the_offline_tools_say_what_to_do()
        {
            var (isError, text) = CallRaw("offline_list_blocks", new JsonObject());
            Assert.True(isError);
            Assert.Contains("call offline_open", text);
            (isError, text) = CallRaw("offline_open", new JsonObject { ["folder"] = Path.Combine(workDir, "missing") });
            Assert.True(isError);
            Assert.Contains("does not exist", text);
            Directory.CreateDirectory(Path.Combine(workDir, "empty", "sub"));
            (isError, text) = CallRaw("offline_open", new JsonObject { ["folder"] = Path.Combine(workDir, "empty") });
            Assert.True(isError);
            Assert.Contains("No exported PLC", text);
            (isError, text) = CallRaw("offline_open", new JsonObject { ["folder"] = Path.Combine(Fixture, ".vci", "workspace.vci.config") });
            Assert.True(isError);
            Assert.Contains("is a file", text);
            Assert.False(session.IsConnected);
        }
    }
}
