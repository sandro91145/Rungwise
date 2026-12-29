using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// The bridge never changes the safety program: F blocks and the blocks an F-runtime group names are refused by every
    /// write tool, in the code (not only as an instruction to Claude). Reading them stays allowed.
    /// </summary>
    public class SafetyTests : IDisposable
    {
        readonly string workDir;
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        static string Block(string kind, string name, int number, string language = "LAD") =>
            "<Document><SW.Blocks." + kind + " ID=\"0\"><AttributeList><Name>" + name + "</Name><Number>" + number + "</Number>" +
            "<ProgrammingLanguage>" + language + "</ProgrammingLanguage></AttributeList></SW.Blocks." + kind + "></Document>";

        public SafetyTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            Staging.Root = Path.Combine(workDir, "staging");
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
            ChangeLog.FilePath = null;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        JsonNode Call(string tool, JsonObject args)
        {
            var (error, text) = CallRaw(tool, args);
            Assert.False(error, tool + " failed: " + text);
            return text.TrimStart().StartsWith("{") ? JsonNode.Parse(text) : JsonValue.Create(text);
        }

        (bool error, string text) CallRaw(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = server.HandleLine(request.ToJsonString())!["result"]!;
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        string Refused(string tool, JsonObject args, string why = "safety program")
        {
            var (error, text) = CallRaw(tool, args);
            Assert.True(error, tool + " was not refused: " + text);
            Assert.Contains(why, text);
            return text;
        }

        string RefusedType(string tool, JsonObject args) => Refused(tool, args, "library type");

        PlcRef Plc => session.ResolvePlc(null);

        object Item(string name) => PlcOps.FindBlockOrType(Plc, name)!.Item;

        /// <summary>
        /// Like the real test copy: a fail-safe FB in a folder 'Safety', and the F-runtime group's F-OB FOB_RTG1 (a standard
        /// OB that TIA Portal generates and protects). The fake is put into that state behind the bridge's back.
        /// </summary>
        string SafetyProgram()
        {
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = "Safety", ["xml"] = Block("FB", "F_Logic", 100) });
            var replaced = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FB", "F_Logic", 100) })!;   // a backup to restore
            var language = Item("F_Logic").GetType().GetProperty("ProgrammingLanguage")!;
            language.SetValue(Item("F_Logic"), Enum.Parse(language.PropertyType, "F_LAD"));
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = "Safety", ["xml"] = Block("OB", "FOB_RTG1", 123, "SCL") });
            Late.Call(Plc.Software, "AddSafetyRuntimeGroup", "FOB_RTG1", "Main_Safety_RTG1", "Main_Safety_RTG1_DB", "RTG1SysInfo");
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Standard_Fc", 5) });
            return replaced["backup"]!["id"]!.GetValue<string>();
        }

        [Fact]
        public void Every_write_tool_refuses_safety_blocks_and_reading_stays_allowed()
        {
            var backup = SafetyProgram();

            var replace = Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FB", "F_Logic", 100) });
            Assert.Contains("'F_Logic' is a fail-safe block (F_LAD)", replace);
            Assert.Contains("F-OB of 'F-runtime group 1'",
                Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("OB", "FOB_RTG1", 123, "LAD") }));
            Assert.DoesNotContain("Reading it stays possible", Refused("tia_delete_block", new JsonObject { ["name"] = "FOB_RTG1" }));   // TIA Portal protects it
            Assert.Contains("Reading it stays possible", replace);
            Assert.Contains("written in F_FBD",
                Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "F_New", 300, "F_FBD") }));   // a new F block
            Assert.Null(PlcOps.FindBlockOrType(Plc, "F_New"));
            // on V20 the info DB is a system block, not among the program blocks: its name is refused all the same
            Assert.Contains("information DB",
                Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("GlobalDB", "RTG1SysInfo", 301, "DB") }));

            Refused("tia_write_source", new JsonObject { ["source"] = "ORGANIZATION_BLOCK \"FOB_RTG1\"\nBEGIN\nEND_ORGANIZATION_BLOCK\n" });
            Refused("tia_edit_networks", new JsonObject { ["name"] = "F_Logic", ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 1 }) });
            Refused("tia_add_call", new JsonObject { ["block"] = "F_Logic", ["call"] = "Standard_Fc" });
            Refused("tia_copy_block", new JsonObject { ["source"] = "F_Logic", ["new_name"] = "F_Logic_Copy" });
            Assert.Contains("never deletes", Refused("tia_delete_block", new JsonObject { ["name"] = "FOB_RTG1" }));
            Assert.Contains("folder 'Safety' holds 'F_Logic'", Refused("tia_delete_folder", new JsonObject { ["folder"] = "Safety" }));
            Refused("tia_restore_backup", new JsonObject { ["id"] = backup });

            Assert.Equal("F_LAD", Late.Str(Item("F_Logic"), "ProgrammingLanguage"));                       // untouched
            Assert.NotNull(PlcOps.FindBlockOrType(Plc, "FOB_RTG1"));
            Assert.Null(PlcOps.FindBlockOrType(Plc, "F_Logic_Copy"));
            Call("tia_read_block", new JsonObject { ["name"] = "F_Logic" });                                   // reading is fine
            Call("tia_delete_block", new JsonObject { ["name"] = "Standard_Fc" });                            // standard blocks as before
        }

        void SetLanguage(string block, string language)
        {
            var p = Item(block).GetType().GetProperty("ProgrammingLanguage")!;
            p.SetValue(Item(block), Enum.Parse(p.PropertyType, language));
        }

        static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", name));

        [Fact]
        public void Reading_a_safety_block_says_so_plainly_and_never_offers_to_change_it()
        {
            // reviewer, 2026-12-14; seen on V20: only the language "F_FBD" told it, and the hint offered tia_edit_networks
            SafetyProgram();
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture("AlarmsContainer.xml") });        // blocks with networks
            SetLanguage("AlarmsContainer", "F_FBD");
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture("V20_ZZ_FbdFb_Test.xml") });
            foreach (var tool in new[] { "tia_read_block", "tia_export_xml", "tia_read_networks" })
            {
                var args = new JsonObject { ["name"] = "AlarmsContainer" };
                if (tool == "tia_export_xml") args["kind"] = "block";
                var answer = Call(tool, args)!;
                Assert.StartsWith("a fail-safe block of the safety program. The bridge only reads it and never changes it", answer["safety"]!.GetValue<string>());
                Assert.DoesNotContain("tia_edit_networks", answer.ToJsonString());
                args["name"] = "ZZ_FbdFb_Test";
                Assert.Null(Call(tool, (JsonObject)JsonNode.Parse(args.ToJsonString())!)!["safety"]);
            }
            // a block only its F-runtime group names; and the main safety block names its caller, which nobody can read
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Other_Fc", 6) });
            Late.Call(Plc.Software, "AddSafetyRuntimeGroup", "FOB_RTG1", "Other_Fc", "Other_DB", "RTG1SysInfo");
            Assert.Contains("the main safety block of 'F-runtime group 1', called by its F-OB 'FOB_RTG1'", Call("tia_read_block", new JsonObject { ["name"] = "Other_Fc" })!["safety"]!.GetValue<string>());
        }

        [Fact]
        public void A_big_safety_block_is_left_out_like_any_other_big_block()
        {
            // seen on V20: an F_FBD block of 110 networks came back as 699 KB in one answer; the limit knew only LAD, FBD, STL and GRAPH
            foreach (var language in new[] { "F_FBD", "F_LAD", "F_STL", "F_FBD_LIB", "FBD" })
            {
                var big = new Dictionary<string, object> { ["name"] = "Big", ["language"] = language, ["format"] = "xml", ["content"] = new string('x', PlcOps.MaxReadXmlChars + 1) };
                if (language != "FBD") big["safety"] = "a fail-safe block";
                var answer = PlcOps.Capped(big, whole: false);
                Assert.False(answer.ContainsKey("content"), language);
                var text = (string)answer["content_left_out"];
                Assert.Contains("tia_read_networks with name='Big'", text);
                Assert.Equal(language == "FBD", text.Contains("tia_edit_networks"));
            }
        }

        [Fact]
        public void The_blocks_TIA_Portal_makes_for_the_safety_program_are_named_as_such()
        {
            // seen on V20: "someone with the password has to remove the protection" for the F-OB, and "No block named" for the
            // information DB that Main uses
            SafetyProgram();
            Late.Set(Item("FOB_RTG1"), "IsKnowHowProtected", true);
            foreach (var tool in new[] { "tia_read_block", "tia_read_networks" })
                Assert.Contains("is the F-OB of 'F-runtime group 1'. TIA Portal makes or protects this block itself",
                                Refused(tool, new JsonObject { ["name"] = "FOB_RTG1" }));
            Assert.Contains("is the F-runtime group information DB of 'F-runtime group 1'", Refused("tia_read_block", new JsonObject { ["name"] = "RTG1SysInfo" }));
            Late.Set(Item("Standard_Fc"), "IsKnowHowProtected", true);                                           // a person protected this one
            Assert.Contains("someone with the password", Refused("tia_read_block", new JsonObject { ["name"] = "Standard_Fc" }, "know-how protected"));
        }

        [Fact]
        public void A_block_under_System_blocks_is_named_with_its_folder_and_never_written()
        {
            // a real F-CPU, 2026-12-21: "No block or PLC data type named 'ACK_GL_DB' … Use tia_list_blocks", for a DB TIA Portal keeps
            // under System blocks and tia_list_blocks never lists
            SafetyProgram();
            var software = (Siemens.Engineering.SW.PlcSoftware)Plc.Software;
            software.AddSystemBlock("System blocks/STEP 7 Safety", "ACK_GL_DB");
            software.AddSystemBlock("System blocks/STEP 7 Safety/F-I/O data blocks", "F00010_F-DI_1");
            foreach (var tool in new[] { "tia_read_block", "tia_read_networks", "tia_export_xml" })
                Assert.Contains("'F00010_F-DI_1' is in " + Plc.Label + " under System blocks/STEP 7 Safety/F-I/O data blocks. " + Safety.SystemBlocks + ", and the bridge does not read",
                                Refused(tool, new JsonObject { ["name"] = "F00010_F-DI_1" }, "tia_find_references shows where"));
            Assert.Contains("under System blocks/STEP 7 Safety.", Refused("tia_read_block", new JsonObject { ["name"] = "ACK_GL_DB" }, "does not read or list"));
            Assert.Contains("No block or PLC data type named 'Nothing_Here'", Refused("tia_read_block", new JsonObject { ["name"] = "Nothing_Here" }, "tia_list_blocks"));
            Refused("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"ACK_GL_DB\"\nVERSION : 0.1\nSTRUCT\n x : Bool;\nEND_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n" },
                                  "Nothing was changed: 'ACK_GL_DB' is a block under System blocks/STEP 7 Safety. " + Safety.SystemBlocks + ", and the bridge never creates");
            Assert.Null(PlcOps.FindBlockOrType(Plc, "ACK_GL_DB"));
        }

        [Fact]
        public void Uses_inside_a_safety_block_are_marked()
        {
            // a real project read both ways, 2026-12-19: only the offline answer said that a use is in a safety block
            SafetyProgram();
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture("V20_ZZ_FbdFb_Test.xml") });
            JsonNode Find() => Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_" });
            System.Collections.Generic.List<JsonNode> Rows(JsonNode a) => a["usages"]!.AsArray().Where(u => u!["block"]!.GetValue<string>() == "ZZ_FbdFb_Test").ToList();
            var before = Find();
            Assert.NotEmpty(Rows(before));
            Assert.Null(before["safety"]);
            var language = Item("ZZ_FbdFb_Test").GetType().GetProperty("ProgrammingLanguage")!;
            language.SetValue(Item("ZZ_FbdFb_Test"), Enum.Parse(language.PropertyType, "F_FBD"));
            var after = Find();
            Assert.All(Rows(after), r => Assert.True(r["safety"]!.GetValue<bool>()));
            Assert.Contains("in safety blocks (marked safety)", after["safety"]!.GetValue<string>());
        }

        [Fact]
        public void The_overview_names_the_blocks_a_network_calls()
        {
            // reviewer, 2026-12-14 (the biggest FBD block, read as a technician would): a network that only calls a block showed no operands and nothing else
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture("V20_ZZ_FbdFb_Test.xml") });
            var rows = Call("tia_read_networks", new JsonObject { ["name"] = "ZZ_FbdFb_Test" })!["networks"]!.AsArray();
            var calls = rows.Where(r => r!["calls"] != null).SelectMany(r => r!["calls"]!.AsArray()).Select(c => c!.GetValue<string>()).ToList();
            Assert.NotEmpty(calls);
            Assert.All(calls, c => Assert.Matches("^F[BC] \"[^\"]+\"( with .+)?$", c));
        }

        [Fact]
        public void A_long_overview_comes_in_pages_that_leave_nothing_out()
        {
            // V20, a second real project (2026-12-14): the overview of a robot's call block was 94 KB in one answer
            var xml = Fixture("AlarmsContainer.xml");   // 3 networks
            var unit = NetworkEdit.Units(System.Xml.Linq.XDocument.Parse(xml))[0];
            foreach (var text in unit.Descendants().Where(e => e.Name.LocalName == "Text")) text.Value = new string('T', 500);   // long titles
            var edits = Enumerable.Range(0, 140).Select(_ => new NetworkEdit.Edit { Action = "insert_after", Network = 3, Xml = unit.ToString() }).ToArray();
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = NetworkEdit.Merge(xml, edits, out _, out _) });
            var seen = new List<int>();
            for (var from = 1; from <= 143; from = seen.Last() + 1)
            {
                var page = Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer", ["overview"] = true, ["from"] = from })!;
                Assert.True(page.ToJsonString().Length < PlcOps.MaxListChars, "page of " + page.ToJsonString().Length);
                var numbers = page["networks"]!.AsArray().Select(n => n!["network"]!.GetValue<int>()).ToList();
                Assert.Equal(numbers.Last() < 143, page["hint"]!.GetValue<string>().Contains("from=" + (numbers.Last() + 1) + " shows the next ones"));
                seen.AddRange(numbers);
            }
            Assert.Equal(Enumerable.Range(1, 143), seen);
            Assert.True(Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer" })!["to"]!.GetValue<int>() < 143);
        }

        [Fact]
        public void Networks_too_long_for_one_answer_come_one_part_at_a_time()
        {
            // V20, a real STL block (2026-12-17): networks 1–3 came back as 104 KB, STL in SimaticML takes about 300 characters a line
            var xml = Fixture("AlarmsContainer.xml");   // 3 networks
            var unit = NetworkEdit.Units(System.Xml.Linq.XDocument.Parse(xml))[0];
            foreach (var text in unit.Descendants().Where(e => e.Name.LocalName == "Text")) text.Value = new string('T', 4000);
            var edits = Enumerable.Range(0, 4).Select(_ => new NetworkEdit.Edit { Action = "insert_after", Network = 3, Xml = unit.ToString() }).ToArray();
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = NetworkEdit.Merge(xml, edits, out _, out _) });
            var seen = new List<int>();
            for (var from = 1; from <= 7; from = seen.Last() + 1)
            {
                var part = Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer", ["from"] = from, ["to"] = 7 })!;
                Assert.True(part.ToJsonString().Length < PlcOps.MaxListChars + 1000, "part of " + part.ToJsonString().Length);
                var numbers = part["networks"]!.AsArray().Select(n => n!["network"]!.GetValue<int>()).ToList();
                Assert.Equal(numbers.Last(), part["to"]!.GetValue<int>());
                if (numbers.Last() < 7) Assert.StartsWith("Networks " + (numbers.Last() + 1) + "–7 are not in this answer (too long for one answer): go on with from=" + (numbers.Last() + 1) + ". ", part["hint"]!.GetValue<string>());
                seen.AddRange(numbers);
            }
            Assert.Equal(Enumerable.Range(1, 7), seen);
            Assert.True(seen.Count > 2);
        }

        [Fact]
        public void An_edit_says_what_changed_in_the_words_of_the_compare()
        {
            // reviewer, 2026-12-17: the answer said "network 8 replaced"; the app's compare showed network 8 and 020 → 021
            var xml = Fixture("AlarmsContainer.xml");
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml });
            var network2 = NetworkEdit.Units(System.Xml.Linq.XDocument.Parse(xml))[1].ToString();
            var changed = network2.Replace("<Component Name=\"Reset\" />", "<Component Name=\"Acknowledge\" />")    // the operand of a contact
                                  .Replace("<ConstantValue>0</ConstantValue>", "<ConstantValue>3</ConstantValue>"); // a constant
            Assert.NotEqual(network2, changed);
            JsonNode Edit() => Call("tia_edit_networks", new JsonObject { ["name"] = "AlarmsContainer", ["edits"] = new JsonArray(
                new JsonObject { ["action"] = "replace", ["network"] = 2, ["xml"] = changed }) })!;
            // each change in words: the box, the pin, the operand before and after (reviewer, 2026-12-17: "FBD changes in plain words")
            var lines = Edit()["changes"]!.AsArray().Select(l => l!.GetValue<string>()).ToList();
            Assert.All(lines, l => Assert.StartsWith("network 2: ", l));
            Assert.Contains(lines, l => l.Contains("contact ") && l.Contains("Reset → ") && l.Contains("Acknowledge"));   // LAD in its own words (2026-12-18)
            Assert.Contains(lines, l => l.EndsWith("#Edge[0] → #Edge[3]", StringComparison.Ordinal));   // the constant was an array index
            Assert.Equal(2, lines.Count);
            Assert.DoesNotContain(lines, l => l.Contains("EmergencyStop →") || l.Contains("→ \"InputValues_DB\".InputsDigital.EmergencyStop"));   // what stayed is not listed (the edge contact is named by it)

            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml });
            Staging.Forced = true;                                            // review mode: the answer says what was staged
            try
            {
                var staged = Edit();
                Assert.True(staged["staged"]!.GetValue<bool>());
                Assert.Equal(lines, staged["changes"]!.AsArray().Select(l => l!.GetValue<string>()).ToList());
            }
            finally { Staging.Forced = null; }
        }

        [Fact]
        public void Many_changed_networks_are_named_up_to_ten()
        {
            var xml = Fixture("AlarmsContainer.xml");
            var unit = NetworkEdit.Units(System.Xml.Linq.XDocument.Parse(xml))[1].ToString();
            var before = NetworkEdit.Merge(xml, Enumerable.Range(0, 14).Select(_ => new NetworkEdit.Edit { Action = "insert_after", Network = 3, Xml = unit }).ToArray(), out _, out _);
            var other = unit.Replace("<ConstantValue>0</ConstantValue>", "<ConstantValue>5</ConstantValue>");
            var after = NetworkEdit.Merge(before, Enumerable.Range(4, 14).Select(n => new NetworkEdit.Edit { Action = "replace", Network = n, Xml = other }).ToArray(), out _, out _);
            var lines = NetworkEdit.Changes(before, after)!;
            Assert.Equal(NetworkEdit.MaxChangeLines + 1, lines.Count);
            Assert.Equal("and 4 more: open the compare in the app", lines.Last());
            Assert.Null(NetworkEdit.Changes(before, "<not xml"));            // not comparable: the answer names the network as before
        }

        [Fact]
        public void A_range_cut_to_ten_networks_says_how_to_go_on()
        {
            var xml = Fixture("AlarmsContainer.xml");   // 3 networks
            var copy = NetworkEdit.Units(System.Xml.Linq.XDocument.Parse(xml)).Select(u => u.ToString()).OrderBy(u => u.Length).First();   // ten of them fit one answer
            var edits = Enumerable.Range(0, 20).Select(_ => new NetworkEdit.Edit { Action = "insert_after", Network = 3, Xml = copy }).ToArray();
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = NetworkEdit.Merge(xml, edits, out _, out _) });
            var cut = Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer", ["from"] = 4, ["to"] = 120 })!;
            Assert.Equal(10, cut["networks"]!.AsArray().Count);
            Assert.StartsWith("Networks 14–23 are not in this answer (at most 10 at a time): go on with from=14. ", cut["hint"]!.GetValue<string>());
            var rest = Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer", ["from"] = 21, ["to"] = 23 })!;
            Assert.DoesNotContain("not in this answer", rest["hint"]!.GetValue<string>());
        }

        [Fact]
        public void Reads_and_references_say_that_a_block_comes_from_a_library()
        {
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fixture("AlarmsContainer.xml") });
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Own_Fc", 7) });
            Late.Call(Plc.Software, "MakeTypeInstance", "AlarmsContainer", "Alarms", "1.2.0");
            var overview = Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer" })!;
            Assert.StartsWith("type 'Alarms' V1.2.0", overview["library_type"]!.GetValue<string>());
            Assert.DoesNotContain("tia_edit_networks", overview["hint"]!.GetValue<string>());                    // it would be refused
            Assert.Contains("only read: see 'library_type'", Call("tia_read_networks", new JsonObject { ["name"] = "AlarmsContainer", ["from"] = 1 })!["hint"]!.GetValue<string>());
            var about = Call("tia_find_references", new JsonObject { ["operand"] = "\"AlarmsContainer\"" })!["searched_block"]![0]!;
            Assert.Equal("AlarmsContainer", about["name"]!.GetValue<string>());
            Assert.StartsWith("type 'Alarms' V1.2.0", about["library_type"]!.GetValue<string>());
            Assert.Null(Call("tia_find_references", new JsonObject { ["operand"] = "Own_Fc" })!["searched_block"]);
        }

        [Fact]
        public void An_instance_DB_says_which_FB_it_belongs_to_whether_that_is_a_library_type_and_where_its_start_values_are()
        {
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FB", "Valve", 40) });
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"Valve_1\"\nVERSION : 0.1\n\"Valve\"\nBEGIN\nEND_DATA_BLOCK\n" });
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"Valve_2\"\nVERSION : 0.1\n\"Valve\"\nBEGIN\n   Delay := T#5s;\nEND_DATA_BLOCK\n" });
            JsonNode Read(string name) => Call("tia_read_block", new JsonObject { ["name"] = name })!;
            Assert.Equal("FB \"Valve\"", Read("Valve_1")["instance_of"]!.GetValue<string>());
            Assert.StartsWith("none is set in this DB", Read("Valve_1")["start_values"]!.GetValue<string>());
            Assert.StartsWith("1 set in this DB", Read("Valve_2")["start_values"]!.GetValue<string>());
            Assert.Null(Read("Valve")["instance_of"]);
            Late.Call(Plc.Software, "MakeTypeInstance", "Valve", "LIB_VALVE", "1.0.2");
            Assert.StartsWith("FB \"Valve\" (type 'LIB_VALVE' V1.0.2", Read("Valve_1")["instance_of"]!.GetValue<string>());
            var about = Call("tia_find_references", new JsonObject { ["operand"] = "\"Valve_1\"" })!["searched_block"]![0]!;
            Assert.StartsWith("FB \"Valve\" (type 'LIB_VALVE' V1.0.2", about["instance_of"]!.GetValue<string>());
            foreach (var member in new[] { "\"Valve_1\".Delay", "Valve_1.Delay" })                               // a member: the same, named once
            {
                var of = Call("tia_find_references", new JsonObject { ["operand"] = member })!["searched_block"]!.AsArray();
                Assert.Equal("Valve_1", Assert.Single(of)!["name"]!.GetValue<string>());
                Assert.Equal(about["instance_of"]!.GetValue<string>(), of[0]!["instance_of"]!.GetValue<string>());
            }
        }

        [Fact]
        public void Every_write_tool_refuses_library_type_instances()
        {
            // TIA Portal keeps a type instance write-protected (it changes through its type), so Openness would fail half-way
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = "Typed", ["xml"] = Block("FB", "Valve", 40) });
            var replaced = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FB", "Valve", 40) })!;  // a backup to restore
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Helper", 41) });
            Call("tia_write_source", new JsonObject { ["source"] = "TYPE \"UDT_Valve\"\nVERSION : 0.1\nSTRUCT\n   Open : Bool;\nEND_STRUCT;\nEND_TYPE\n" });
            Late.Call(Plc.Software, "MakeTypeInstance", "Valve", "Valve", "1.0.2");
            Late.Call(Plc.Software, "MakeTypeInstance", "UDT_Valve", "UDT_Valve", "2.1.0");

            Assert.Contains("instance of the library type 'Valve' V1.0.2",
                RefusedType("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FB", "Valve", 40) }));
            RefusedType("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"Valve\"\nBEGIN\nEND_FUNCTION_BLOCK\n" });
            Assert.Contains("type 'UDT_Valve' V2.1.0",
                RefusedType("tia_write_source", new JsonObject { ["source"] = "TYPE \"UDT_Valve\"\nVERSION : 0.1\nSTRUCT\n   Close : Bool;\nEND_STRUCT;\nEND_TYPE\n" }));
            // the import of a data type was not checked: only <SW.Blocks...> names were read from the XML (2026-12-24)
            Assert.Contains("type 'UDT_Valve' V2.1.0", RefusedType("tia_import_xml", new JsonObject
            {
                ["kind"] = "type", ["xml"] = Fixture("V20_ZZ_Udt_Motor.xml").Replace("ZZ_Udt_Motor", "UDT_Valve"),
            }));
            RefusedType("tia_edit_networks", new JsonObject { ["name"] = "Valve", ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 1 }) });
            RefusedType("tia_add_call", new JsonObject { ["block"] = "Valve", ["call"] = "Helper" });
            Assert.Contains("never deletes", RefusedType("tia_delete_block", new JsonObject { ["name"] = "Valve" }));
            Assert.Contains("never deletes", RefusedType("tia_delete_block", new JsonObject { ["name"] = "UDT_Valve" }));
            Assert.Contains("folder 'Typed' holds 'Valve'", RefusedType("tia_delete_folder", new JsonObject { ["folder"] = "Typed" }));
            RefusedType("tia_restore_backup", new JsonObject { ["id"] = replaced["backup"]!["id"]!.GetValue<string>() });
            Assert.NotNull(PlcOps.FindBlockOrType(Plc, "Valve"));
            Assert.NotNull(PlcOps.FindBlockOrType(Plc, "UDT_Valve"));

            var list = Call("tia_list_blocks", new JsonObject { ["name_contains"] = "Valve" })!;
            var listed = list["items"]!.AsArray();
            // said once for the list, not on each row (Line1, one long chat, 2026-12-21)
            Assert.Equal("Items with library_type change only through the type, in TIA Portal.", list["library_type_note"]!.GetValue<string>());
            Assert.All(listed, i => Assert.DoesNotContain("changes only through the type", i!["library_type"]!.GetValue<string>()));
            Assert.Null(Call("tia_list_blocks", new JsonObject { ["name_contains"] = "Helper" })!["library_type_note"]);
            Assert.All(listed, i => Assert.Contains("library", i!["library_type"]!.GetValue<string>() + " library"));
            Assert.Contains("V1.0.2", listed.Single(i => i!["name"]!.GetValue<string>() == "Valve")!["library_type"]!.GetValue<string>());
            Assert.Null(Call("tia_list_blocks", new JsonObject { ["name_contains"] = "Helper" })!["items"]![0]!["library_type"]);
            Call("tia_read_block", new JsonObject { ["name"] = "Valve" });                                     // reading is fine
            Call("tia_copy_block", new JsonObject { ["source"] = "Valve", ["new_name"] = "Valve_Copy" });      // so is a copy
            Call("tia_delete_block", new JsonObject { ["name"] = "Helper" });                                 // other blocks as before
        }

        static JsonObject Tag(string name, string type, string address, string comment = null)
        {
            var o = new JsonObject { ["name"] = name, ["data_type"] = type, ["address"] = address };
            if (comment != null) o["comment"] = comment;
            return o;
        }

        /// <summary>
        /// Like the test copy's door guard boxes: standard inputs at %I4000, the fail-safe part of the box at %I4010/%Q4010
        /// (6 bytes each, F tags typed with a PLC data type), an error word at %IW4004.
        /// </summary>
        void FailsafeIo()
        {
            Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("010DEV001_PI", "\"LIB_UDT_PI_STU\"", "%I4000.0"),
                Tag("010DEV001-Errorword", "Word", "%IW4004"),
                Tag("010DEV001_PI_F", "\"LIB_UDT_PI_F_STU\"", "%I4010.0"),
                Tag("010DEV001_PO_F", "\"LIB_UDT_PO_F_STU\"", "%Q4010.0")) });
            Call("tia_write_tags", new JsonObject { ["table"] = "Other", ["tags"] = new JsonArray(Tag("Lamp", "Bool", "%Q10.0")) });
            Late.Call(Late.Get(session.Project, "Devices"), "CreateFailsafeStation", "ET200SP_F", Plc.DeviceItem, 4010, 48, 4010, 48);
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);                                               // as tia_add_device does
        }

        [Fact]
        public void A_tag_list_keeps_the_fail_safe_io_for_longer_and_a_change_reads_it_anew()
        {
            FailsafeIo();
            JsonNode Listed() => Call("tia_list_tags", new JsonObject { ["table"] = "Other" })!;
            Assert.DoesNotContain("safety_io", Listed().ToJsonString());

            // an F module the user adds in TIA Portal; the ranges found before are too old for a change
            Late.Call(Late.Get(session.Project, "Devices"), "CreateFailsafeStation", "ET200SP_F2", Plc.DeviceItem, 10, 48, 10, 48);
            var time = TiaMcpBridge.Tia.Safety.CacheTime;
            TiaMcpBridge.Tia.Safety.CacheTime = TimeSpan.Zero;
            try
            {
                var old = Listed();                                                                          // no new walk, and it says so
                Assert.Null(old["tables"]![0]!["tags"]![0]!["safety_io"]);
                Assert.Contains("one added since then is not marked yet", old["safety_io_read"]!.GetValue<string>());
                Assert.Contains("fail-safe I/O %Q10…15", Refused("tia_write_tags", new JsonObject { ["table"] = "Other", ["tags"] = new JsonArray(Tag("Lamp", "Bool", "%Q10.1")) }));
                Assert.NotNull(Listed()["tables"]![0]!["tags"]![0]!["safety_io"]);                           // what the change read serves the list
            }
            finally { TiaMcpBridge.Tia.Safety.CacheTime = time; }
            Assert.Null(Listed()["safety_io_read"]);

            // a list that waited long for the hardware says so (39 s on a big project, bug 98); the next one did not wait
            var longWalk = TiaMcpBridge.Tia.Safety.LongWalk;
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);
            Assert.Null(Listed()["took_long"]);
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);
            TiaMcpBridge.Tia.Safety.LongWalk = TimeSpan.Zero;
            try { Assert.Contains("looking through the hardware for fail-safe I/O", Listed()["took_long"]!.GetValue<string>()); }
            finally { TiaMcpBridge.Tia.Safety.LongWalk = longWalk; }
            Assert.Null(Listed()["took_long"]);
        }

        /// <summary>A first list that waits for no more than one device (the PLC), so the fail-safe station behind it is not read yet.</summary>
        JsonNode ListedBeforeTheHardware(string table = "Door_Box")
        {
            var wait = TiaMcpBridge.Tia.Safety.ListWait;
            TiaMcpBridge.Tia.Safety.ListWait = TimeSpan.Zero;
            try { return Call("tia_list_tags", new JsonObject { ["table"] = table })!; }
            finally { TiaMcpBridge.Tia.Safety.ListWait = wait; }
        }

        static JsonNode Named(JsonNode list, string tag) => list["tables"]![0]!["tags"]!.AsArray().Single(t => t!["name"]!.GetValue<string>() == tag)!;

        [Fact]
        public void A_change_waits_for_the_fail_safe_io_that_a_list_did_not_wait_for()
        {
            FailsafeIo();
            var early = ListedBeforeTheHardware();
            Assert.Null(Named(early, "010DEV001_PI_F")["safety_io"]);
            Assert.Equal("not checked yet", Named(early, "010DEV001_PI_F")["safety_io_possible"]!.GetValue<string>());
            Assert.Contains("may be fail-safe", early["safety_io_pending"]!.GetValue<string>());
            Assert.Contains("1 of 2", early["safety_io_pending"]!.GetValue<string>());
            Assert.Null(early["safety_io_note"]);

            // nothing is written on what the list has found so far, neither directly nor staged
            foreach (var staged in new[] { false, true })
            {
                TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);
                ListedBeforeTheHardware();
                Staging.Forced = staged;
                Assert.Contains("fail-safe I/O %I4010", Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("New_F_Bit", "Bool", "%I4012.3")) }));
                Assert.Empty(Staging.List(pendingOnly: true));
                TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);
                ListedBeforeTheHardware();
                Refused("tia_delete_tag_table", new JsonObject { ["table"] = "Door_Box" });
            }
            // the change read all of it, so the next list has the mark and the begun walk is not gone on with
            Assert.NotNull(Named(ListedBeforeTheHardware(), "010DEV001_PI_F")["safety_io"]);
            IdleWork.Step();
            Assert.Null(IdleWork.Next);
        }

        [Fact]
        public void The_mark_is_there_after_the_steps_between_the_calls()
        {
            FailsafeIo();
            ListedBeforeTheHardware();
            for (var i = 0; IdleWork.Next != null; i++) { Assert.True(i < 10); IdleWork.Step(); }
            var list = ListedBeforeTheHardware();
            Assert.Null(list["safety_io_pending"]);
            Assert.Contains("ET200SP_F/F-DI_1", Named(list, "010DEV001_PI_F")["safety_io"]!.GetValue<string>());
            Assert.Null(Named(list, "010DEV001-Errorword")["safety_io_possible"]);
        }

        [Fact]
        public void A_walk_between_the_calls_ends_when_the_hardware_or_the_project_changes()
        {
            FailsafeIo();
            ListedBeforeTheHardware();
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_2" });
            IdleWork.Step();
            Assert.Null(IdleWork.Next);                                                                      // it knew the hardware from before
            Assert.NotNull(Call("tia_list_tags", new JsonObject { ["plc"] = "PLC_1", ["table"] = "Door_Box" })!["tables"]);

            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);
            var wait = TiaMcpBridge.Tia.Safety.ListWait;
            TiaMcpBridge.Tia.Safety.ListWait = TimeSpan.Zero;
            try { Assert.NotNull(Call("tia_list_tags", new JsonObject { ["plc"] = "PLC_1", ["table"] = "Door_Box" })!["safety_io_pending"]); }
            finally { TiaMcpBridge.Tia.Safety.ListWait = wait; }
            Call("tia_close_project", new JsonObject { ["save"] = false });
            IdleWork.Step();
            Assert.Null(IdleWork.Next);
        }

        [Fact]
        public void The_thread_for_TIA_Portal_does_the_idle_work_only_between_the_calls()
        {
            var order = new List<string>();
            using (var done = new System.Threading.ManualResetEventSlim())
            using (var thread = new TiaThread())
            {
                thread.Post(() =>
                {
                    var step = 0;
                    IdleWork.Next = () =>
                    {
                        lock (order) order.Add("step " + ++step);
                        if (step == 1) thread.Post(() => { lock (order) order.Add("call"); });
                        if (step == 3) done.Set();
                        return step < 3;
                    };
                    thread.Post(() => { lock (order) order.Add("waiting call"); });
                });
                Assert.True(done.Wait(TimeSpan.FromSeconds(20)));
                using (var after = new System.Threading.ManualResetEventSlim())
                {
                    thread.Post(() => { IdleWork.Next = () => throw new InvalidOperationException("the project is gone"); });
                    thread.Post(after.Set);
                    Assert.True(after.Wait(TimeSpan.FromSeconds(20)));
                    for (var i = 0; i < 200 && IdleWork.Next != null; i++) System.Threading.Thread.Sleep(10);
                    Assert.Null(IdleWork.Next);                                                              // an error ends the work, not the thread
                    after.Reset();
                    thread.Post(after.Set);
                    Assert.True(after.Wait(TimeSpan.FromSeconds(20)));
                }
            }
            Assert.Equal(new[] { "waiting call", "step 1", "call", "step 2", "step 3" }, order);
        }

        [Fact]
        public void An_f_module_whose_attributes_cannot_be_read_directly_is_still_found()
        {
            // the F-parameters are read directly now (3x faster on V20); any other error than "not supported" is not an answer,
            // so the attribute list decides: a fail-safe module is never taken for a standard one because TIA Portal was busy
            FailsafeIo();
            var station = Late.Items(Late.Get(session.Project, "Devices")).Single(d => Late.Str(d, "Name") == "ET200SP_F");
            foreach (var item in Late.Items(Late.Get(station, "DeviceItems"))) Late.Set(item, "AttributesBusy", true);
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);

            var doorBox = Call("tia_list_tags", new JsonObject { ["table"] = "Door_Box" })!["tables"]![0]!["tags"]!.AsArray();
            Assert.Equal(new[] { "010DEV001_PI_F", "010DEV001_PO_F" },
                         doorBox.Where(t => t!["safety_io"] != null).Select(t => t!["name"]!.GetValue<string>()).ToList());
            Assert.Contains("fail-safe I/O %I4010…4015", Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("New_F_Bit", "Bool", "%I4012.3")) }));
        }

        [Fact]
        public void An_f_module_whose_f_parameter_has_no_value_is_still_found()
        {
            // the attribute exists, so the module is fail-safe whatever its value: the check fails closed
            FailsafeIo();
            var station = Late.Items(Late.Get(session.Project, "Devices")).Single(d => Late.Str(d, "Name") == "ET200SP_F");
            var module = Late.Items(Late.Get(station, "DeviceItems")).Single(i => Late.Str(i, "Name") == "F-DI_1");
            var attributes = (System.Collections.Generic.Dictionary<string, object>)module.GetType()
                .GetField("Attributes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!
                .GetValue(module)!;
            attributes["Failsafe_FDestinationAddress"] = null!;
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);

            Assert.Contains("fail-safe I/O %I4010…4015", Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("New_F_Bit", "Bool", "%I4012.3")) }));
        }

        [Theory]
        [InlineData("GSD:GSDML-V2.35-SIEMENS-PNPNIOC-20200924.XML/M/1, GETV4_6 Bytes Input / 12 Bytes Output", "PROFIsafe IN/OUT 6 Byte / 12 Byte", true)]
        [InlineData("GSD:GSDML-V2.35-SIEMENS-PNPNIOC-20200924.XML/M/2, GETV4_12 Bytes Input / 6 Bytes Output", "PROFIsafe IN/OUT 12 Byte / 6 Byte", true)]
        [InlineData("GSD:GSDML-V2.35-MAKER.XML/M/PROFIsafe 8 DI", null, true)]
        [InlineData("GSD:GSDML-V2.35-MAKER.XML/M/17", "profisafe in/out", true)]                    // only the name says it
        [InlineData("GSD:GSDML-V2.35-SIEMENS-PNPNIOC-20200924.XML/M/16, GETV4_64 Bytes Input", "IN  64 Byte+DS", false)]
        [InlineData("GSD:GSDML-V2.35-SIEMENS-PNPNIOC-20200924.XML/M/26, GETV4_64 Bytes Output", "OUT  64 Byte", false)]
        [InlineData("GSD:GSDML-V2.35-MAKER-PROFISAFE-20200924.XML/M/3", "DI 8", false)]             // the file's name is the same for every module
        [InlineData("GSD:GSDML-V2.35-MAKER.XML/M/3", null, false)]
        public void A_coupler_that_hands_on_PROFIsafe_data_counts_as_fail_safe_io(string identifier, string? typeName, bool safety)
        {
            // bug 167, V20: these modules have no F-parameters, and tags on their bytes could be written
            FailsafeIo();
            var station = Late.Items(Late.Get(session.Project, "Devices")).Single(d => Late.Str(d, "Name") == "ET200SP_F");
            var module = (Siemens.Engineering.HW.DeviceItem)Late.Items(Late.Get(station, "DeviceItems")).Single(i => Late.Str(i, "Name") == "F-DI_1");
            var attributes = (System.Collections.Generic.Dictionary<string, object>)module.GetType()
                .GetField("Attributes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(module)!;
            attributes.Clear();
            module.TypeIdentifier = identifier;
            if (typeName != null) attributes["TypeName"] = typeName;
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);
            Assert.Equal(safety, TiaMcpBridge.Tia.Safety.IsFModule(module));
            if (!safety) return;                                                                          // no F module at all: the guard refuses for that reason

            foreach (var address in new[] { "%I4012.3", "%Q4015.7" })
                Assert.Contains("fail-safe I/O", Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("New", "Bool", address)) }));
            Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("010DEV001_PI_F", "\"LIB_UDT_PI_F_STU\"", "%I5000.0")) });
            Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("Beside", "Bool", "%I4016.0")) });

            module.AttributesBusy = module.AttributeInfosBusy = true;                                     // no answer is not "standard"
            if (identifier.Contains("PROFIsafe 8 DI")) Assert.True(TiaMcpBridge.Tia.Safety.IsFModule(module));
            else Assert.Throws<InvalidOperationException>(() => TiaMcpBridge.Tia.Safety.IsFModule(module));
        }

        [Theory]
        [InlineData("Failsafe_FSIL", true)]
        [InlineData("Failsafe_FSourceAddress", true)]
        [InlineData("Failsafe_DefaultFmonitoringTimeDecentral", false)]       // the interfaces of an F-CPU have it
        public void One_sign_of_a_fail_safe_part_is_enough(string attribute, bool safety)
        {
            var item = new Siemens.Engineering.HW.DeviceItem { Name = "F-DI" };
            var attributes = (System.Collections.Generic.Dictionary<string, object>)item.GetType()
                .GetField("Attributes", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.GetValue(item)!;
            attributes[attribute] = 2;
            Assert.Equal(safety, TiaMcpBridge.Tia.Safety.IsFModule(item));
        }

        [Fact]
        public void Tags_on_fail_safe_io_are_marked_and_never_changed()
        {
            FailsafeIo();
            DataType("LIB_UDT_PI_STU", "<Member Name=\"bits\" Datatype=\"Array[0..31] of Bool\" />");   // 4 bytes, as in the real copy

            var doorBox = Call("tia_list_tags", new JsonObject { ["table"] = "Door_Box" })!["tables"]![0]!["tags"]!.AsArray();
            var marked = doorBox.Where(t => t!["safety_io"] != null).Select(t => t!["name"]!.GetValue<string>()).ToList();
            Assert.Equal(new[] { "010DEV001_PI_F", "010DEV001_PO_F" }, marked);
            Assert.Contains("ET200SP_F/F-DI_1", doorBox.Single(t => t!["name"]!.GetValue<string>() == "010DEV001_PI_F")!["safety_io"]!.GetValue<string>());

            string RefusedTags(params JsonObject[] tags) => Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(tags) });
            Assert.Contains("fail-safe I/O %I4010…4015", RefusedTags(Tag("New_F_Bit", "Bool", "%I4012.3")));
            RefusedTags(Tag("New_F_Out", "Bool", "%Q4015.7"));
            RefusedTags(Tag("New_F_German", "Bool", "%E4011.0"));                                              // German mnemonic
            RefusedTags(Tag("New_DWord", "DWord", "%ID4008"));                                               // 4008..4011 overlaps
            RefusedTags(Tag("010DEV001_PI_F", "", "", "new comment"));                                       // an F tag, even its comment
            RefusedTags(Tag("010DEV001-Errorword", "Word", "%IW4010"));                                       // moved onto F-I/O
            Refused("tia_delete_tag_table", new JsonObject { ["table"] = "Door_Box" });
            Refused("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] =
                "<Document><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Mine</Name></AttributeList><ObjectList><SW.Tags.PlcTag ID=\"1\">" +
                "<AttributeList><DataTypeName>Bool</DataTypeName><LogicalAddress>%I4013.0</LogicalAddress><Name>Sneaky</Name></AttributeList>" +
                "</SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable></Document>" });

            // standard I/O next to it as before
            Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("New_Word", "Word", "%IW4008"), Tag("010DEV001_PI", "", "", "changed comment"), Tag("After", "Bool", "%I4016.0")) });
            Call("tia_delete_tag_table", new JsonObject { ["table"] = "Other" });

            Staging.Forced = true;                                                                           // review mode: refused before it waits
            RefusedTags(Tag("New_F_Bit", "Bool", "%I4012.3"));
            Refused("tia_delete_tag_table", new JsonObject { ["table"] = "Door_Box" });
            Assert.Empty(Staging.List(pendingOnly: true));
        }


        [Fact]
        public void Without_known_fail_safe_io_a_safety_plc_refuses_io_tags()
        {
            // seen on V20: the tag guard found no F-I/O and so allowed everything (failed open). Here the safety program
            // exists but no F module is found: %I/%Q tags are refused, other tags and reading stay possible
            SafetyProgram();
            var text = Refused("tia_write_tags", new JsonObject { ["table"] = "IO", ["tags"] = new JsonArray(Tag("Start", "Bool", "%I0.0")) });
            Assert.Contains("fail-safe I/O could not be checked", text);
            Refused("tia_write_tags", new JsonObject { ["table"] = "IO", ["tags"] = new JsonArray(Tag("Lamp", "Bool", "%QW20")) });
            Call("tia_write_tags", new JsonObject { ["table"] = "IO", ["tags"] = new JsonArray(Tag("Marker", "Bool", "%M10.0")) });
            var list = Call("tia_list_tags", new JsonObject { ["table"] = "IO" })!;
            Assert.Null(list["safety_io_note"]);                                                             // no I/O tag listed

            // a PLC without a safety program: I/O tags as before
            Call("tia_close_project", new JsonObject { ["save"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line2" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_tags", new JsonObject { ["table"] = "IO", ["tags"] = new JsonArray(Tag("Start", "Bool", "%I0.0")) });
            Assert.Null(Call("tia_list_tags", new JsonObject { ["table"] = "IO" })!["safety_io_note"]);
        }

        [Fact]
        public void Reading_a_tag_table_with_io_says_when_the_fail_safe_io_is_unknown()
        {
            Call("tia_write_tags", new JsonObject { ["table"] = "IO", ["tags"] = new JsonArray(Tag("Start", "Bool", "%I0.0")) });
            SafetyProgram();                                                                                 // made a safety PLC afterwards
            var list = Call("tia_list_tags", new JsonObject { ["table"] = "IO" })!;
            Assert.Contains("Changes to %I/%Q tags are refused", list["safety_io_note"]!.GetValue<string>());
        }

        [Fact]
        public void When_the_f_runtime_groups_cannot_be_read_a_safety_plc_refuses_block_changes()
        {
            // fails closed: with F blocks present the bridge cannot tell the F-OB or the pre-/post-processing apart
            SafetyProgram();
            Late.Set(Plc.Software, "SafetyUnreadable", true);
            var text = Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("OB", "FOB_RTG1", 123, "SCL") });
            Assert.Contains("could not be read", text);
            Refused("tia_delete_block", new JsonObject { ["name"] = "Standard_Fc" });
            Assert.NotNull(Call("tia_read_block", new JsonObject { ["name"] = "FOB_RTG1" }));                  // reading stays possible
        }

        [Fact]
        public void Without_the_safety_part_of_the_api_a_safety_plc_refuses_block_changes()
        {
            // V21 split Openness: if Siemens.Engineering.Safety.dll were not loaded, GetService would give null, which must not
            // read as "no safety program"
            SafetyProgram();
            OpennessRuntime.Hidden = n => n == OpennessNames.SafetyAdministration;
            try
            {
                var text = Refused("tia_delete_block", new JsonObject { ["name"] = "Standard_Fc" });
                Assert.Contains("that shows the safety program is missing", text);
                Assert.NotNull(Call("tia_read_block", new JsonObject { ["name"] = "Standard_Fc" }));            // reading stays possible
            }
            finally { OpennessRuntime.Hidden = null; }
        }

        [Fact]
        public void An_unreadable_safety_administration_without_f_blocks_changes_nothing()
        {
            Late.Set(Plc.Software, "SafetyUnreadable", true);
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Standard_Fc", 5) });
            Call("tia_write_tags", new JsonObject { ["table"] = "IO", ["tags"] = new JsonArray(Tag("Start", "Bool", "%I0.0")) });
        }
        // ------------------------------------------------------------- every guard fails closed (reviewer, 2026-12-07)
        // A read that fails must never count as "not a safety block" or "no fail-safe I/O": each case below was allowed before.

        void Busy(object item, string flag) => Late.Set(item, flag, true);

        [Fact]
        public void A_block_whose_language_cannot_be_read_is_not_changed()
        {
            SafetyProgram();
            Busy(Item("Standard_Fc"), "LanguageBusy");
            var text = Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Standard_Fc", 5) }, "could not check whether 'Standard_Fc'");
            Assert.Contains("TIA Portal is busy", text);
            Refused("tia_delete_block", new JsonObject { ["name"] = "Standard_Fc" }, "could not check");
            Assert.NotNull(PlcOps.FindBlockOrType(Plc, "Standard_Fc"));
        }

        [Fact]
        public void When_the_block_names_of_the_f_runtime_groups_cannot_be_read_the_f_ob_is_not_changed()
        {
            SafetyProgram();
            Late.Call(Plc.Software, "RuntimeGroupNamesBusy");
            var text = Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("OB", "FOB_RTG1", 123, "SCL") }, "could not be read");
            Assert.Contains("TIA Portal did not name the F-OB of 'F-runtime group 1'", text);
            Assert.DoesNotContain("FOBName", text);
            Refused("tia_delete_block", new JsonObject { ["name"] = "FOB_RTG1" }, "could not be read");
            Assert.NotNull(Call("tia_read_block", new JsonObject { ["name"] = "FOB_RTG1" }));                 // reading stays possible
        }

        [Fact]
        public void A_folder_whose_blocks_cannot_be_listed_is_not_deleted()
        {
            SafetyProgram();
            var safety = Late.Items(Late.Get(Late.Get(Plc.Software, "BlockGroup"), "Groups")).Single(g => Late.Str(g, "Name") == "Safety");
            Busy(safety, "BlocksBusy");
            Refused("tia_delete_folder", new JsonObject { ["folder"] = "Safety" }, "Nothing was deleted");
            Late.Set(safety, "BlocksBusy", false);
            Assert.NotNull(PlcOps.FindBlockOrType(Plc, "F_Logic"));
        }

        [Fact]
        public void A_block_whose_library_type_cannot_be_read_is_not_changed()
        {
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Standard_Fc", 5) });
            Busy(Item("Standard_Fc"), "LibraryInfoBusy");
            var text = Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Standard_Fc", 5) }, "could not check whether 'Standard_Fc' is an instance of a library type");
            Assert.Contains("TIA Portal is busy", text);
            Refused("tia_delete_block", new JsonObject { ["name"] = "Standard_Fc" }, "library type");
            Assert.Contains("Standard_Fc", Call("tia_list_blocks", new JsonObject())!.ToJsonString());            // listing stays possible
        }

        /// <summary>Two fail-safe stations: the first at %I/%Q4010, the second at %I/%Q5010.</summary>
        object TwoFailsafeStations()
        {
            FailsafeIo();
            SafetyProgram();
            Late.Call(Late.Get(session.Project, "Devices"), "CreateFailsafeStation", "ET200SP_F2", Plc.DeviceItem, 5010, 48, 5010, 48);
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);
            return Late.Items(Late.Get(session.Project, "Devices")).Single(d => Late.Str(d, "Name") == "ET200SP_F");
        }

        [Fact]
        public void An_f_module_that_answers_neither_way_makes_io_tags_refused()
        {
            var station = TwoFailsafeStations();
            foreach (var item in Late.Items(Late.Get(station, "DeviceItems"))) { Busy(item, "AttributesBusy"); Busy(item, "AttributeInfosBusy"); }
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);
            var text = Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("New_F_Bit", "Bool", "%I4012.3")) },
                               "fail-safe I/O could not be checked (reading the hardware failed)");
            Assert.DoesNotContain("New_F_Bit", Call("tia_list_tags", new JsonObject { ["table"] = "Door_Box" })!.ToJsonString());
        }

        [Fact]
        public void An_f_module_whose_addresses_cannot_be_read_makes_io_tags_refused()
        {
            var station = TwoFailsafeStations();
            foreach (var item in Late.Items(Late.Get(station, "DeviceItems"))) Busy(item, "AddressesBusy");
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);
            Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("New_F_Bit", "Bool", "%I4012.3")) },
                    "fail-safe I/O could not be checked (reading the hardware failed)");
        }

        [Fact]
        public void A_know_how_protected_block_is_never_replaced_and_deleted_only_when_the_user_agrees()
        {
            // probed 2026-12-07: tia_import_xml replaced a protected block ("not backed up"), its code lost for good
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Kh_Fc", 7, "SCL") });
            var backup = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Kh_Fc", 7, "SCL") })!["backup"]!["id"]!.GetValue<string>();
            Late.Set(Item("Kh_Fc"), "IsKnowHowProtected", true);
            var number = Late.Get(Item("Kh_Fc"), "Number");

            Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Kh_Fc", 7, "SCL") }, "is know-how protected");
            Refused("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Kh_Fc\" : Void\nBEGIN\nEND_FUNCTION\n" }, "know-how protected");
            Refused("tia_restore_backup", new JsonObject { ["id"] = backup }, "is know-how protected");
            Refused("tia_copy_block", new JsonObject { ["source"] = "Kh_Fc", ["new_name"] = "Kh_Copy" }, "know-how protected");
            Refused("tia_edit_networks", new JsonObject { ["name"] = "Kh_Fc", ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 1 }) }, "know-how protected");
            Refused("tia_delete_block", new JsonObject { ["name"] = "Kh_Fc" }, "could not be backed up first");            // asks first
            Staging.Forced = true;
            Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Kh_Fc", 7, "SCL") }, "is know-how protected");   // not staged
            Assert.Empty(Staging.List(pendingOnly: true));
            Staging.Forced = false;
            Assert.True((bool)Late.Get(Item("Kh_Fc"), "IsKnowHowProtected"));                                 // still the protected one
            Assert.Equal(number, Late.Get(Item("Kh_Fc"), "Number"));

            // an unanswered "is it protected?" refuses as well
            Late.Set(Item("Kh_Fc"), "IsKnowHowProtected", false);
            Busy(Item("Kh_Fc"), "KnowHowBusy");
            Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Kh_Fc", 7, "SCL") }, "is know-how protected could not be read");
            Late.Set(Item("Kh_Fc"), "KnowHowBusy", false);

            Late.Set(Item("Kh_Fc"), "IsKnowHowProtected", true);
            Call("tia_delete_block", new JsonObject { ["name"] = "Kh_Fc", ["allow_without_backup"] = true });  // only when the user agreed
            Assert.Null(PlcOps.FindBlockOrType(Plc, "Kh_Fc"));
        }

        [Fact]
        public void A_block_no_backup_can_be_made_of_is_replaced_only_when_the_user_agreed()
        {
            // reviewer, 2026-12-07 (answer A): import, write_source and restore replaced such a block with a warning; delete asked
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "NoExport_Fc", 9, "SCL") });
            var backup = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "NoExport_Fc", 9, "SCL") })!["backup"]!["id"]!.GetValue<string>();
            void NoBackupPossible() => TestIsolation.ChangedByHand(Item("NoExport_Fc"));   // no export, no source, the bridge's copy outdated
            var scl = "FUNCTION \"NoExport_Fc\" : Void\nBEGIN\nEND_FUNCTION\n";
            var calls = new (string tool, JsonObject args)[]
            {
                ("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "NoExport_Fc", 9, "SCL") }),
                ("tia_restore_backup", new JsonObject { ["id"] = backup }),
                ("tia_write_source", new JsonObject { ["source"] = scl }),
            };

            Staging.Forced = true;                                                               // review mode: refused before it waits
            foreach (var (tool, args) in calls)
            {
                NoBackupPossible();
                var text = Refused(tool, (JsonObject)args.DeepClone(), "could not be backed up first");
                Assert.Contains("call " + tool + " again with allow_without_backup=true", text);
            }
            Assert.Empty(Staging.List(pendingOnly: true));
            Staging.Forced = false;

            foreach (var (tool, args) in calls)
            {
                NoBackupPossible();
                var number = Late.Get(Item("NoExport_Fc"), "ModifiedDate");
                Refused(tool, (JsonObject)args.DeepClone(), "Nothing was changed: 'NoExport_Fc' could not be backed up first");
                Assert.Equal(number, Late.Get(Item("NoExport_Fc"), "ModifiedDate"));               // untouched
                var allowed = (JsonObject)args.DeepClone();
                allowed["allow_without_backup"] = true;
                Assert.Contains("as the user allowed", Call(tool, allowed)!.ToJsonString());
            }
        }

        void DataType(string name, string membersXml)
        {
            Call("tia_write_source", new JsonObject { ["source"] = "TYPE \"" + name + "\"\nVERSION : 0.1\n   STRUCT\n      x : Int;\n   END_STRUCT;\nEND_TYPE\n" });
            Late.Set(Item(name), "MembersXml", membersXml);
        }

        [Fact]
        public void Io_tags_of_a_data_type_or_an_array_are_measured_against_the_fail_safe_io()
        {
            // reviewer, 2026-12-07: a tag of a PLC data type or an array counted as one byte. The door guard layout of the real copy:
            // the standard part LIB_UDT_PI_STU at %I4000.0 (4 bytes), the error word at %IW4004, the F part from %I4010
            FailsafeIo();
            SafetyProgram();
            DataType("LIB_UDT_PI_STU", "<Member Name=\"bits\" Datatype=\"Array[0..31] of Bool\" />");
            DataType("ZZ_Long_STU", "<Member Name=\"words\" Datatype=\"Array[0..5] of Int\" />");      // 12 bytes

            Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(           // stops short: as before
                Tag("010DEV001_PI", "\"LIB_UDT_PI_STU\"", "%I4000.0", "standard part of the box")) });
            Assert.Contains("fail-safe I/O %I4010…4015", Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("ZZ_Long", "\"ZZ_Long_STU\"", "%I4000.0")) }));                                           // %I4000..4011: reaches it
            Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("ZZ_Bytes", "Array[0..9] of Byte", "%I4005.0")) }, "fail-safe I/O %I4010");                // %I4005..4014
            Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("ZZ_Bytes_Short", "Array[0..1] of Byte", "%I4006.0")) });                                 // %I4006..4007

            // a size that cannot be worked out: refused in front of fail-safe I/O, allowed behind all of it
            var text = Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("ZZ_Unknown", "\"ZZ_Missing\"", "%I4000.0")) }, "could not be worked out");
            Assert.Contains("may reach the fail-safe I/O %I4010…4015", text);
            Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("ZZ_Unknown_After", "\"ZZ_Missing\"", "%I4100.0")) });

            var listed = Call("tia_list_tags", new JsonObject { ["table"] = "Door_Box" })!["tables"]![0]!["tags"]!.AsArray();
            Assert.Equal(new[] { "010DEV001_PI_F", "010DEV001_PO_F" },
                         listed.Where(t => t!["safety_io"] != null).Select(t => t!["name"]!.GetValue<string>()).ToList());
            Assert.DoesNotContain(listed, t => t!["safety_io_possible"] != null);
        }

        [Fact]
        public void A_constant_that_the_safety_program_uses_is_never_changed_or_removed()
        {
            SafetyProgram();
            JsonObject Write(string name, string value) => new JsonObject { ["table"] = "ZZ_Limits", ["constants"] = new JsonArray(new JsonObject { ["name"] = name, ["data_type"] = "Int", ["value"] = value }) };
            Call("tia_write_tags", Write("ZZ_USED", "5"));
            Call("tia_write_tags", Write("ZZ_FREE", "5"));
            var backup = Call("tia_export_xml", new JsonObject { ["kind"] = "tagtable", ["name"] = "ZZ_Limits" })!["content"]!.GetValue<string>();
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"F_Reader\" : Void\nBEGIN\n#n := \"ZZ_USED\";\nEND_FUNCTION\n" });
            Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_USED" });                        // read while the simulation still gives its text
            var language = Item("F_Reader").GetType().GetProperty("ProgrammingLanguage")!;
            language.SetValue(Item("F_Reader"), Enum.Parse(language.PropertyType, "F_LAD"));

            Refused("tia_write_tags", Write("ZZ_USED", "6"), "the safety block 'F_Reader' uses the constant 'ZZ_USED'");
            Refused("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = backup.Replace("<Value>5</Value>", "<Value>7</Value>") }, "the safety block 'F_Reader' uses");
            Refused("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Limits", ["allow_in_use"] = true }, "the safety block 'F_Reader' uses");
            Call("tia_write_tags", Write("ZZ_USED", "5"));                                                   // the same value: nothing changes
            Call("tia_write_tags", Write("ZZ_FREE", "6"));

            // a safety block that cannot be read may use any of them; the F-OB, which TIA Portal protects itself, does not count
            Late.Set(Item("FOB_RTG1"), "IsKnowHowProtected", true);
            Call("tia_write_tags", Write("ZZ_FREE", "7"));
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"F_Closed\" : Void\nBEGIN\nEND_FUNCTION\n" });
            language.SetValue(Item("F_Closed"), Enum.Parse(language.PropertyType, "F_LAD"));
            Late.Set(Item("F_Closed"), "IsKnowHowProtected", true);
            Refused("tia_write_tags", Write("ZZ_FREE", "8"), "the safety block 'F_Closed' cannot be read");
        }

        /// <summary>Every way a tag table is written or deleted: staged and applied, and direct; the reader becomes a safety block in between.</summary>
        [Fact]
        public void A_constant_of_the_safety_program_is_safe_on_every_way_in_and_again_when_applied()
        {
            SafetyProgram();
            JsonObject Write(string value) => new JsonObject { ["table"] = "ZZ_Limits", ["constants"] = new JsonArray(new JsonObject { ["name"] = "ZZ_USED", ["data_type"] = "Int", ["value"] = value }) };
            Call("tia_write_tags", Write("5"));
            var id = Call("tia_write_tags", Write("6"))!["backup"]!["id"]!.GetValue<string>();              // the backup has 5
            var now = Call("tia_export_xml", new JsonObject { ["kind"] = "tagtable", ["name"] = "ZZ_Limits" })!["content"]!.GetValue<string>();
            // only through a DB: the safety block never names the constant
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"ZZ_Store\"\nVAR\n  a : Array[0..\"ZZ_USED\"] of Int;\nEND_VAR\nBEGIN\nEND_DATA_BLOCK\n" });
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"F_Reader\" : Void\nBEGIN\n#n := \"ZZ_Store\".a[1];\nEND_FUNCTION\n" });
            Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_USED" });
            var ways = new (string tool, JsonObject args)[]
            {
                ("tia_write_tags", Write("7")),
                ("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = now.Replace("<Value>6</Value>", "<Value>7</Value>") }),
                ("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = now.Replace("<Name>ZZ_USED</Name>", "<Name>ZZ_RENAMED</Name>") }),
                ("tia_restore_backup", new JsonObject { ["id"] = id }),
                ("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Limits", ["allow_in_use"] = true }),
            };
            Staging.Forced = true;
            var staged = ways.Select(w => Call(w.tool, (JsonObject)w.args.DeepClone())!["pending_change"]!["id"]!.GetValue<string>()).ToList();
            var language = Item("F_Reader").GetType().GetProperty("ProgrammingLanguage")!;
            language.SetValue(Item("F_Reader"), Enum.Parse(language.PropertyType, "F_LAD"));
            foreach (var w in ways) Refused(w.tool, (JsonObject)w.args.DeepClone(), "the safety block 'F_Reader' uses");
            Staging.Forced = false;
            foreach (var change in staged) Refused("tia_apply_pending_change", new JsonObject { ["id"] = change }, "the safety block 'F_Reader' uses");
            foreach (var w in ways) Refused(w.tool, (JsonObject)w.args.DeepClone(), "the safety block 'F_Reader' uses");
            Call("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = now });                 // unchanged: nothing to refuse
        }

        void MakeFailSafe(string block)
        {
            var language = Item(block).GetType().GetProperty("ProgrammingLanguage")!;
            language.SetValue(Item(block), Enum.Parse(language.PropertyType, "F_LAD"));
        }

        void Reader(string name, string body)
        {
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"" + name + "\" : Void\nBEGIN\n" + body + "\nEND_FUNCTION\n" });
            Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_Any" });                          // read while the simulation still gives its text
        }

        JsonObject Tags(params JsonObject[] tags) => new JsonObject { ["table"] = "ZZ_Tags", ["tags"] = new JsonArray(tags) };

        /// <summary>Bug 163: the guard only looked at tags on fail-safe I/O. A tag that a safety block uses is not moved, retyped, renamed or removed, on any way in.</summary>
        [Fact]
        public void A_tag_of_the_safety_program_is_safe_on_every_way_in_and_again_when_applied()
        {
            SafetyProgram();
            Call("tia_write_tags", Tags(Tag("ZZ_Bit", "Bool", "%M900.0"), Tag("ZZ_Free", "Bool", "%M901.0")));
            var id = Call("tia_write_tags", Tags(Tag("ZZ_Bit", "Bool", "%M900.1")))!["backup"]!["id"]!.GetValue<string>();
            var now = Call("tia_export_xml", new JsonObject { ["kind"] = "tagtable", ["name"] = "ZZ_Tags" })!["content"]!.GetValue<string>();
            Reader("F_Reader", "#n := \"ZZ_Bit\";");
            JsonObject Xml(string from, string to) { Assert.Contains(from, now); return new JsonObject { ["kind"] = "tagtable", ["xml"] = now.Replace(from, to) }; }
            var ways = new (string tool, JsonObject args)[]
            {
                ("tia_write_tags", Tags(new JsonObject { ["name"] = "zz_bit", ["address"] = "%M900.2" })),
                ("tia_write_tags", Tags(new JsonObject { ["name"] = "ZZ_Bit", ["data_type"] = "Byte", ["address"] = "%MB900" })),
                ("tia_import_xml", Xml("%M900.1", "%M900.3")),
                ("tia_import_xml", Xml("<Name>ZZ_Bit</Name>", "<Name>ZZ_Renamed</Name>")),
                ("tia_restore_backup", new JsonObject { ["id"] = id }),
                ("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Tags", ["allow_in_use"] = true }),
            };
            Staging.Forced = true;
            var staged = ways.Select(w => Call(w.tool, (JsonObject)w.args.DeepClone())!["pending_change"]!["id"]!.GetValue<string>()).ToList();
            MakeFailSafe("F_Reader");
            foreach (var w in ways) Refused(w.tool, (JsonObject)w.args.DeepClone(), "the safety block 'F_Reader' uses");
            Staging.Forced = false;
            foreach (var change in staged) Refused("tia_apply_pending_change", new JsonObject { ["id"] = change }, "the safety block 'F_Reader' uses");
            foreach (var w in ways) Refused(w.tool, (JsonObject)w.args.DeepClone(), "the safety block 'F_Reader' uses");

            // what changes nothing for it stays free
            Call("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = now });
            Call("tia_write_tags", Tags(Tag("ZZ_Bit", "bool", " M 900.1", "a comment")));
            Call("tia_write_tags", Tags(Tag("ZZ_Free", "Bool", "%M901.5"), Tag("ZZ_New", "Bool", "%M902.0")));

            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"F_Closed\" : Void\nBEGIN\nEND_FUNCTION\n" });
            MakeFailSafe("F_Closed");
            Late.Set(Item("F_Closed"), "IsKnowHowProtected", true);
            Refused("tia_write_tags", Tags(Tag("ZZ_Free", "Bool", "%M901.6")), "the safety block 'F_Closed' cannot be read");
            Call("tia_write_tags", Tags(Tag("ZZ_Newer", "Bool", "%M903.0")));                                // a new tag nobody can use yet
        }

        [Theory]
        [InlineData("M10", "\"M10\"")]
        [InlineData("Line.Start", "\"Line.Start\"")]
        [InlineData("DB5", "\"DB5\"")]
        public void A_name_that_looks_like_an_address_is_found_as_a_name(string tag, string operand)
        {
            SafetyProgram();
            Call("tia_write_tags", Tags(Tag(tag, "Bool", "%M900.0")));
            Reader("F_Reader", "#n := " + operand + ";");
            Refused("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Tags" }, "is still used by F_Reader");
            MakeFailSafe("F_Reader");
            Refused("tia_write_tags", Tags(Tag(tag, "Bool", "%M900.1")), "the safety block 'F_Reader' uses the tag '" + tag + "'");
        }

        [Fact]
        public void A_constant_in_the_type_of_a_tag_that_a_safety_block_uses_is_not_changed()
        {
            SafetyProgram();
            JsonObject Last(string value) => new JsonObject { ["table"] = "ZZ_Tags", ["constants"] = new JsonArray(new JsonObject { ["name"] = "ZZ_LAST", ["data_type"] = "Int", ["value"] = value }) };
            Call("tia_write_tags", Last("3"));
            Call("tia_write_tags", Tags(Tag("ZZ_List", "Array[0..\"ZZ_LAST\"] of Byte", "%M900.0")));
            Reader("F_Reader", "#n := \"ZZ_List\"[1];");
            MakeFailSafe("F_Reader");
            Refused("tia_write_tags", Last("4"), "the safety block 'F_Reader' uses the constant 'ZZ_LAST'");
        }

        [Fact]
        public void Without_a_safety_program_a_tag_is_changed_without_reading_all_blocks()
        {
            Call("tia_write_tags", Tags(Tag("ZZ_Bit", "Bool", "%M900.0")));
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Reader\" : Void\nBEGIN\n#n := \"ZZ_Bit\";\nEND_FUNCTION\n" });
            var read = 0;
            Siemens.Engineering.FakeHooks.Exporting = () => read++;
            try { Call("tia_write_tags", Tags(Tag("ZZ_Bit", "Bool", "%M900.1"))); }
            finally { Siemens.Engineering.FakeHooks.Exporting = null; }
            Assert.Equal(0, read);
        }

        /// <summary>Written past the guard before (reviewer, 2026-12-29): the name was looked up as given, but written without the space; the table's name was read as "A &amp;amp; B".</summary>
        [Fact]
        public void A_space_or_an_ampersand_does_not_lead_past_the_guard_of_the_constants()
        {
            SafetyProgram();
            JsonObject Write(string name, string value) => new JsonObject { ["table"] = "Pumps & Valves", ["constants"] = new JsonArray(new JsonObject { ["name"] = name, ["data_type"] = "Int", ["value"] = value }) };
            Call("tia_write_tags", Write("ZZ_USED", "5"));
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"F_Reader\" : Void\nBEGIN\n#n := \"ZZ_USED\";\nEND_FUNCTION\n" });
            Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_USED" });
            var language = Item("F_Reader").GetType().GetProperty("ProgrammingLanguage")!;
            language.SetValue(Item("F_Reader"), Enum.Parse(language.PropertyType, "F_LAD"));
            var xml = Call("tia_export_xml", new JsonObject { ["kind"] = "tagtable", ["name"] = "Pumps & Valves" })!["content"]!.GetValue<string>();

            Refused("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = xml.Replace("<Value>5</Value>", "<Value>7</Value>") }, "the safety block 'F_Reader' uses");
            Refused("tia_write_tags", Write(" ZZ_USED ", "6"), "the safety block 'F_Reader' uses");
        }

        [Fact]
        public void A_constant_is_not_changed_when_the_runtime_groups_cannot_be_read()
        {
            SafetyProgram();
            JsonObject Write(string value) => new JsonObject { ["table"] = "ZZ_Limits", ["constants"] = new JsonArray(new JsonObject { ["name"] = "ZZ_FREE", ["data_type"] = "Int", ["value"] = value }) };
            Call("tia_write_tags", Write("5"));
            Late.Set(Plc.Software, "SafetyUnreadable", true);
            Refused("tia_write_tags", Write("6"), "could not be read");
        }

        [Fact]
        public void A_longer_array_through_a_constant_does_not_reach_the_fail_safe_io()
        {
            FailsafeIo();
            SafetyProgram();
            JsonObject Last(string value) => new JsonObject { ["table"] = "Door_Box", ["constants"] = new JsonArray(new JsonObject { ["name"] = "ZZ_LAST", ["data_type"] = "Int", ["value"] = value }) };
            Call("tia_write_tags", Last("8"));
            Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("ZZ_Ten", "Array[0..\"ZZ_LAST\"] of Byte", "%I4000.0")) });
            Call("tia_write_tags", Last("9"));                                                               // %I4000..4009
            Refused("tia_write_tags", Last("10"), "fail-safe I/O %I4010");
        }

        [Fact]
        public void Array_bounds_from_a_user_constant_are_measured_against_the_fail_safe_io()
        {
            // reviewer, 2026-12-14: Array[0.."MAX_X"] counted as unknown, so it was refused in front of fail-safe I/O however short
            FailsafeIo();
            SafetyProgram();
            var table = PlcOps.AllTagTables(Plc).First(t => Late.Str(t.item, "Name") == "Door_Box").item;
            Late.Call(Late.Get(table, "UserConstants"), "Create", "ZZ_LAST", "Int", "9");
            Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("ZZ_Ten", "Array[0..\"ZZ_LAST\"] of Byte", "%I4000.0")) });                                 // %I4000..4009: short of it
            Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("ZZ_Ten_Later", "Array[0..\"ZZ_LAST\"] of Byte", "%I4001.0")) }, "fail-safe I/O %I4010");    // %I4001..4010
            Refused("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(
                Tag("ZZ_No_Constant", "Array[0..\"ZZ_NONE\"] of Byte", "%I4000.0")) }, "could not be worked out");
            var listed = Call("tia_list_tags", new JsonObject { ["table"] = "Door_Box" })!["tables"]![0]!["tags"]!.AsArray();
            Assert.Null(listed.Single(t => t!["name"]!.GetValue<string>() == "ZZ_Ten")!["safety_io_possible"]);
        }

        [Fact]
        public void In_review_mode_a_safety_change_is_refused_before_it_waits()
        {
            SafetyProgram();
            Staging.Forced = true;
            Refused("tia_delete_block", new JsonObject { ["name"] = "F_Logic" });
            Refused("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("OB", "FOB_RTG1", 123, "LAD") });
            Assert.Empty(Staging.List(pendingOnly: true));                                                    // nothing for the user to apply by mistake
        }
    }
}
