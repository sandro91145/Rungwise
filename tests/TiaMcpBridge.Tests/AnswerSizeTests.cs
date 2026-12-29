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
    /// <summary>
    /// Read tools on a big project stay readable: measured on V20, the whole PLC's block list was 110 KB and all tag tables
    /// 192 KB in one answer. Above the budget they leave the rest out and say how to ask for it.
    /// </summary>
    public class AnswerSizeTests : IDisposable
    {
        readonly string workDir;
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        public AnswerSizeTests()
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
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Big" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            ChangeLog.FilePath = null;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        (JsonNode answer, int chars) Call(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = server.HandleLine(request.ToJsonString())!["result"]!;
            var text = result["content"]![0]!["text"]!.GetValue<string>();
            Assert.False(result["isError"]!.GetValue<bool>(), tool + " failed: " + text);
            return (text.TrimStart().StartsWith("{") ? JsonNode.Parse(text) : null, text.Length);
        }

        void ManyBlocks(int count)
        {
            for (var i = 0; i < count; i++)
            {
                var folder = "Line " + (i % 7) + "/Station_Conveyor_Section_" + (i % 13);
                var xml = "<Document><SW.Blocks.FC ID=\"0\"><AttributeList><Name>FC_Conveyor_Motor_Control_" + i + "</Name><Number>" + (1000 + i) +
                          "</Number><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.FC></Document>";
                Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = folder, ["xml"] = xml });
            }
        }

        static JsonArray Tags(string prefix, int count, int firstByte)
        {
            var tags = new JsonArray();
            for (var i = 0; i < count; i++)
                tags.Add(new JsonObject { ["name"] = prefix + "_Valve_Terminal_Output_" + i, ["data_type"] = "Bool",
                                          ["address"] = "%M" + (firstByte + i / 8) + "." + (i % 8), ["comment"] = "Valve terminal output " + i + " of the festo island" });
            return tags;
        }

        [Fact]
        public void The_block_list_of_a_big_plc_leaves_rows_out_and_says_how_to_narrow_it()
        {
            ManyBlocks(700);
            var (all, chars) = Call("tia_list_blocks", new JsonObject());
            Assert.True(chars < 60000, "the whole-PLC list is " + chars + " characters");
            Assert.Equal(700, all!["count"]!.GetValue<int>());
            var shown = all["items"]!.AsArray().Count;
            Assert.True(chars > PlcOps.MaxListChars * 0.85, "the short answer is not filled: " + chars + " characters");
            Assert.InRange(shown, 50, 699);
            Assert.True(all["truncated"]!.GetValue<bool>());
            var note = all["left_out"]!.GetValue<string>();
            Assert.Contains((700 - shown) + " of 700 items are left out to keep the answer short", note);
            Assert.Contains("folder", note);
            Assert.Contains("limit=700", note);

            var (oneFolder, _) = Call("tia_list_blocks", new JsonObject { ["folder"] = "Line 3/Station_Conveyor_Section_5" });
            Assert.Null(oneFolder!["left_out"]);                                                   // a filtered list comes whole
            Assert.Equal(oneFolder["count"]!.GetValue<int>(), oneFolder["items"]!.AsArray().Count);

            var (asked, _) = Call("tia_list_blocks", new JsonObject { ["limit"] = 700 });
            Assert.Equal(700, asked!["items"]!.AsArray().Count);                                    // asked for all: all of them
            Assert.Null(asked["left_out"]);
        }

        [Fact]
        public void Whether_blocks_are_compiled_is_read_for_a_short_list_or_when_asked()
        {
            // reading IsConsistent costs a call into TIA Portal a block: half of the time of the first list on Line1 (2026-12-28)
            ManyBlocks(150);
            var plc = session.ResolvePlc(null);
            foreach (var row in Call("tia_list_blocks", new JsonObject { ["limit"] = 150 }).answer!["items"]!.AsArray())
            {
                var item = PlcOps.FindBlockOrType(plc, row!["name"]!.GetValue<string>()).Item;
                item.GetType().GetProperty("IsConsistent")!.GetSetMethod(true)!.Invoke(item, new object[] { false });
            }

            var (all, _) = Call("tia_list_blocks", new JsonObject { ["limit"] = 150 });
            Assert.Equal(150, all!["items"]!.AsArray().Count);
            Assert.All(all["items"]!.AsArray(), r => Assert.Null(r!["consistent"]));
            Assert.StartsWith("Not read whether these items are compiled", all["consistency"]!.GetValue<string>());
            Assert.Contains("check_compiled=true", all["consistency"]!.GetValue<string>());

            var (asked, _) = Call("tia_list_blocks", new JsonObject { ["limit"] = 150, ["check_compiled"] = true });
            Assert.All(asked!["items"]!.AsArray(), r => Assert.False(r!["consistent"]!.GetValue<bool>()));
            Assert.Null(asked["consistency"]);

            var (folder, _) = Call("tia_list_blocks", new JsonObject { ["folder"] = "Line 3/Station_Conveyor_Section_5" });
            Assert.Null(folder!["consistency"]);                                                    // a short list is always checked
            Assert.All(folder["items"]!.AsArray(), r => Assert.False(r!["consistent"]!.GetValue<bool>()));
        }

        [Fact]
        public void A_folder_is_not_the_start_of_another_name_and_says_its_total_with_the_folders_below()
        {
            ManyBlocks(182);                                                                        // 7 lines x 13 sections x 2
            var (one, _) = Call("tia_list_blocks", new JsonObject { ["folder"] = "Line 3/Station_Conveyor_Section_1" });
            Assert.Equal(2, one!["count"]!.GetValue<int>());                                        // not Section_10, _11 and _12 as well
            Assert.All(one["items"]!.AsArray(), r => Assert.Equal("Line 3/Station_Conveyor_Section_1", r!["folder"]!.GetValue<string>()));
            Assert.Single(one["folders"]!.AsArray());
            Assert.Null(one["folders"]![0]!["with_subfolders"]);                                    // nothing below it

            var (line, _) = Call("tia_list_blocks", new JsonObject { ["folder"] = "Line 3" });
            Assert.Equal(26, line!["count"]!.GetValue<int>());
            var top = line["folders"]!.AsArray().Single(f => f!["folder"]!.GetValue<string>() == "Line 3")!;
            Assert.Equal(0, top["blocks"]!.GetValue<int>());
            Assert.Equal(26, top["with_subfolders"]!.GetValue<int>());
        }

        [Fact]
        public void Many_tags_come_as_tables_with_counts_and_a_big_table_is_cut_with_a_note()
        {
            Call("tia_write_tags", new JsonObject { ["table"] = "Festo", ["tags"] = Tags("Festo", 500, 100) });
            Call("tia_write_tags", new JsonObject { ["table"] = "Murr", ["tags"] = Tags("Murr", 50, 300) });

            var (all, chars) = Call("tia_list_tags", new JsonObject());
            Assert.True(chars < 5000, "all tables: " + chars + " characters");
            Assert.All(all!["tables"]!.AsArray(), t => Assert.Null(t!["tags"]));
            Assert.Equal(500, all["tables"]!.AsArray().Single(t => t!["name"]!.GetValue<string>() == "Festo")!["tag_count"]!.GetValue<int>());
            Assert.Contains("550 tags in", all["tags_left_out"]!.GetValue<string>());
            Assert.Contains("table='<name>'", all["tags_left_out"]!.GetValue<string>());

            var (festo, festoChars) = Call("tia_list_tags", new JsonObject { ["table"] = "Festo" });
            Assert.True(festoChars < PlcOps.MaxListChars + 1000, "one big table: " + festoChars + " characters");
            var table = festo!["tables"]![0]!;
            var listed = table["tags"]!.AsArray().Count;
            Assert.InRange(listed, 50, 499);
            Assert.Equal("Tags 1–" + listed + " of 500 are listed to keep the answer short: go on with table='Festo' and from=" + (listed + 1) + ".", table["tags_left_out"]!.GetValue<string>());
            // the next pages join to the whole table (only whole=true gave the rest until 2026-12-22)
            var names = table["tags"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()).ToList();
            for (var pages = 1; names.Count < 500; pages++)
            {
                Assert.True(pages < 20);
                names.AddRange(Call("tia_list_tags", new JsonObject { ["table"] = "Festo", ["from"] = names.Count + 1 }).answer!["tables"]![0]!["tags"]!.AsArray().Select(t => t!["name"]!.GetValue<string>()));
            }
            Assert.Equal(500, names.Distinct().Count());

            Assert.Equal(500, Call("tia_list_tags", new JsonObject { ["table"] = "Festo", ["whole"] = true }).answer!["tables"]![0]!["tags"]!.AsArray().Count);
            Assert.Equal(550, Call("tia_list_tags", new JsonObject { ["whole"] = true }).answer!["tables"]!.AsArray().Sum(t => t!["tags"]!.AsArray().Count));
            var (murr, _) = Call("tia_list_tags", new JsonObject { ["table"] = "Murr" });
            Assert.Equal(50, murr!["tables"]![0]!["tags"]!.AsArray().Count);                       // a small table as before
            Assert.Null(murr["tables"]![0]!["tags_left_out"]);
        }

        [Fact]
        public void A_db_used_everywhere_lists_as_many_uses_as_fit_and_counts_them_all()
        {
            var body = string.Concat(Enumerable.Range(0, 600).Select(i => "\"Signals\".Output_Value_" + i + " := \"Signals\".Input_Value_" + i + ";\n"));
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"Copy_All_Signals\"\nBEGIN\n" + body + "END_FUNCTION_BLOCK\n" });

            var (found, chars) = Call("tia_find_references", new JsonObject { ["operand"] = "Signals" });
            Assert.True(chars < 60000, "the uses of one DB: " + chars + " characters");
            Assert.Equal(1200, found!["count"]!.GetValue<int>());
            Assert.Equal("600x read, 600x written", found["summary"]!.GetValue<string>());          // all uses, not only the listed ones
            var listed = found["usages"]!.AsArray().Count;
            Assert.InRange(listed, 20, 200);
            Assert.StartsWith((1200 - listed) + " of 1200 uses are left out", found["left_out"]!.GetValue<string>());
            Assert.Contains("limit=1200", found["left_out"]!.GetValue<string>());
            Assert.Equal("600x read, 600x written", found["used_in"]!["Copy_All_Signals"]!.GetValue<string>());   // where the others are
            Assert.Equal(1, found["used_in_blocks"]!.GetValue<int>());
            Assert.Null(found["other_names"]);                                                      // members of the DB are the DB

            Assert.Equal(1200, Call("tia_find_references", new JsonObject { ["operand"] = "Signals", ["limit"] = 1200 }).answer!["usages"]!.AsArray().Count);
            var (one, _) = Call("tia_find_references", new JsonObject { ["operand"] = "\"Signals\".Input_Value_7", ["contains"] = false });
            Assert.Null(one!["left_out"]);                                                          // a narrow question comes whole
            Assert.Null(one["used_in"]);
        }

        [Fact]
        public void Uses_of_names_that_only_contain_the_text_are_said_to_be_that()
        {
            // seen on V20: "Main" came back with 240 uses, every one of them of a member like maint_switch
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"Uses_Switch\"\nBEGIN\n\"Panel\".maint_switch := TRUE;\nEND_FUNCTION_BLOCK\n" });
            var (found, _) = Call("tia_find_references", new JsonObject { ["operand"] = "maint" });
            Assert.StartsWith("None of these uses is of 'maint' itself", found!["other_names"]!.GetValue<string>());
            Assert.Contains("contains=false", found["other_names"]!.GetValue<string>());
            Assert.Null(Call("tia_find_references", new JsonObject { ["operand"] = "\"Panel\".maint_switch" }).answer!["other_names"]);
        }

        [Fact]
        public void Many_backups_list_the_newest_and_say_how_to_ask_for_one_block()
        {
            for (var i = 0; i < 200; i++)
                Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = "Conveyors/Section_" + (i % 20), ["xml"] =
                    "<Document><SW.Blocks.FC ID=\"0\"><AttributeList><Name>FC_Conveyor_Section_Motor_" + (i % 20) + "</Name><Number>" + (500 + i % 20) +
                    "</Number><ProgrammingLanguage>FBD</ProgrammingLanguage></AttributeList></SW.Blocks.FC></Document>" });   // 180 replacements: 180 backups

            var (all, chars) = Call("tia_list_backups", new JsonObject());
            Assert.True(chars < 60000, "backups: " + chars + " characters");
            var count = all!["count"]!.GetValue<int>();
            Assert.Equal(180, count);
            var listed = all["backups"]!.AsArray().Count;
            Assert.True(listed < count, "all " + count + " backups fit; the test does not reach the cap");
                Assert.Equal("The " + (count - listed) + " oldest of " + count + " backups are left out to keep the answer short: ask for one block's backups with block='<name>'.",
                             all["left_out"]!.GetValue<string>());
            var (one, _) = Call("tia_list_backups", new JsonObject { ["block"] = "FC_Conveyor_Section_Motor_3" });
            Assert.Equal(9, one!["backups"]!.AsArray().Count);
            Assert.Null(one["left_out"]);
        }

        [Fact]
        public void Many_finished_changes_leave_the_pending_ones_in_the_answer()
        {
            Staging.Forced = true;
            string Stage(int i) => Call("tia_write_tags", new JsonObject { ["table"] = "Review_Table_" + i,
                ["tags"] = new JsonArray(new JsonObject { ["name"] = "Reviewed_Valve_" + i, ["data_type"] = "Bool", ["address"] = "%M" + (10 + i) + ".0",
                                                          ["comment"] = "A long comment so that each change takes some room in the answer " + i }) })
                .answer!["pending_change"]!["id"]!.GetValue<string>();
            // 249 more finished ones as copies of the first one's files: staged one by one, each call reads all before it (4 minutes, 2026-12-29)
            var first = Stage(100);
            Call("tia_discard_pending_change", new JsonObject { ["id"] = first });
            var finished = Staging.Find(first);
            for (var i = 101; i < 350; i++)
            {
                var copy = first + "_" + i;
                File.WriteAllText(Path.Combine(finished.Dir, copy + ".json"), File.ReadAllText(finished.JsonPath).Replace(first, copy).Replace("Review_Table_100", "Review_Table_" + i));
                File.Copy(finished.PayloadPath, Path.Combine(finished.Dir, copy + ".payload"));
            }
            for (var i = 0; i < 10; i++) Stage(i);
            Assert.Equal(260, Staging.Listed(null, null, all: true).Count);
            var (few, _) = Call("tia_pending_changes", new JsonObject());                              // the waiting ones, then the last few
            Assert.Equal(new[] { "pending", "discarded" }, few!["changes"]!.AsArray().Select(c => c!["status"]!.GetValue<string>()).Distinct());
            Assert.Equal(10 + Staging.Few, few["changes"]!.AsArray().Count);
            Assert.Contains("since=", few["older"]!.GetValue<string>());

            var (answer, chars) = Call("tia_pending_changes", new JsonObject { ["all"] = true });
            Assert.True(chars < 60000, "pending changes: " + chars + " characters");
            Assert.Equal(10, answer!["pending"]!.GetValue<int>());
            var listed = answer["changes"]!.AsArray();
            Assert.Equal(10, listed.Count(c => c!["status"]!.GetValue<string>() == "pending"));         // every pending one is there
            Assert.True(listed.Count < 260, "all 260 changes fit; the test does not reach the cap");
            Assert.Contains("finished ones first", answer["left_out"]!.GetValue<string>());
        }
    }
}
