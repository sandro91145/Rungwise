using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>tia_edit_source: a few lines of an SCL block are replaced and all the rest stays the same to the letter (backlog item 25).</summary>
    public class SourceEditTests : IDisposable
    {
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        public SourceEditTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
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

        static JsonObject Change(string old, string now, string region = null)
        {
            var o = new JsonObject { ["old_text"] = old, ["new_text"] = now };
            if (region != null) o["region"] = region;
            return o;
        }

        static JsonObject Args(string name, params JsonObject[] edits) => new JsonObject { ["name"] = name, ["edits"] = new JsonArray(edits) };
        void Refused(string expected, string name, params JsonObject[] edits)
        {
            var before = Exists(name) ? Text(name) : null;
            var (error, text) = Raw("tia_edit_source", Args(name, edits));
            Assert.True(error, text);
            Assert.Contains(expected, text);
            if (before != null) Assert.Equal(before, Text(name));
        }

        object Item(string name) => PlcOps.FindBlockOrType(session.ResolvePlc(null), name).Item;
        bool Exists(string name) => PlcOps.FindBlockOrType(session.ResolvePlc(null), name) != null;
        string Text(string name) => PlcOps.GenerateSource(session.ResolvePlc(null), Item(name), "scl");
        void Write(string source) => Call("tia_write_source", new JsonObject { ["source"] = source });

        const string Motor = "FUNCTION_BLOCK \"Motor\"\nVAR_INPUT\n  Start : Bool;\nEND_VAR\nVAR\n  Speed : Int;\n  SpeedMax : Int;\nEND_VAR\nBEGIN\n" +
                             "REGION Drive\n  #Speed := 1;\n  REGION Inner\n    #Speed := 2;\n  END_REGION\nEND_REGION\nREGION Stop\n  #Speed := 1;\nEND_REGION\nEND_FUNCTION_BLOCK\n";

        static string Edited(string source, params (string old, string now, string region)[] edits) =>
            SourceEdit.Apply(source, edits.Select(e => new SourceEdit.Edit { Old = e.old, New = e.now, Region = e.region }).ToList(), out _);

        static string Why(string source, params (string old, string now, string region)[] edits) => Assert.Throws<UserError>(() => Edited(source, edits)).Message;

        [Theory]
        [InlineData("\r\n")]
        [InlineData("\n")]
        public void In_a_long_block_everything_outside_the_change_stays_to_the_letter(string lineEnd)
        {
            var lines = new List<string> { "FUNCTION \"Long\" : Void", "VAR_TEMP ", "\tx : Int;   ", "END_VAR", "BEGIN" };
            for (var i = 0; i < 5000; i++) lines.Add((i % 3 == 0 ? "\t" : "  ") + "#x := " + i + "; // \u00e4\u00f6 'it''s' " + (i % 7 == 0 ? "  " : ""));
            lines.Add("END_FUNCTION");
            var source = string.Join(lineEnd, lines) + lineEnd + lineEnd;
            var now = Edited(source, ("#x := 2500;", "#x := 1;\n  #x := 2;", null), ("#x := 42; ", "", null));
            Assert.Equal(source.Replace("#x := 2500;", "#x := 1;" + lineEnd + "  #x := 2;").Replace("#x := 42; ", ""), now);
            // over several lines, asked with the other line end
            var two = lines[100] + "\n" + lines[101];
            Assert.Equal(source.Replace(two.Replace("\n", lineEnd), "  // gone"), Edited(source, (two, "  // gone", null)));
            Assert.Equal(source.Replace(two.Replace("\n", lineEnd), "  // gone"), Edited(source, (two.Replace("\n", "\r\n"), "  // gone", null)));
        }

        [Fact]
        public void Mixed_line_ends_outside_of_the_change_are_kept()
        {
            Assert.Equal("a\nb\r\nX\r\nd\n\re", Edited("a\nb\r\nc\r\nd\n\re", ("c", "X", null)));
        }

        [Fact]
        public void What_is_not_there_exactly_once_is_refused_with_the_place()
        {
            Assert.Contains("is there 2 times (lines 11, 17)", Why(Motor, ("#Speed := 1;", "#Speed := 3;", null)));
            Assert.Contains("read it again with tia_read_block", Why(Motor, ("#Speed := 9;", "#Speed := 3;", null)));
            Assert.Contains("other blanks, tabs or capital letters in line 13", Why(Motor, ("#speed  := 2;", "#Speed := 3;", null)));
            Assert.Contains("in the middle of a word in line 7: SpeedMax : Int;", Why(Motor, ("  SpeedM", "  TopM", null)));
            Assert.Contains("about the same text", Why(Motor, ("REGION Inner\n    #Speed := 2;", "", null), ("#Speed := 2;", "#Speed := 3;", null)));
            Assert.Contains("the old text of edit 2 is not there", Why(Motor, ("#Speed := 2;", "#Speed := 3;", null), ("#Speed := 3;", "#Speed := 4;", null)));    // as it was before the call
            Assert.Contains("is there 2 times", Why("aXaXa", ("aXa", "b", null)));                                                                                  // also when they overlap
        }

        [Fact]
        public void A_region_narrows_the_search_down()
        {
            Assert.Equal(Motor.Replace("REGION Stop\n  #Speed := 1;", "REGION Stop\n  #Speed := 0;"), Edited(Motor, ("#Speed := 1;", "#Speed := 0;", " stop ")));
            Assert.Equal(Motor.Replace("REGION Drive\n  #Speed := 1;", "REGION Drive\n  #Speed := 5;"), Edited(Motor, ("#Speed := 1;", "#Speed := 5;", "Drive")));
            Assert.Equal(Motor.Replace("#Speed := 2;", "#Speed := 5;"), Edited(Motor, ("#Speed := 2;", "#Speed := 5;", "Drive")));                       // a region inside it belongs to it
            Assert.Contains("is not there in the region 'Inner'", Why(Motor, ("#Speed := 1;", "#Speed := 5;", "Inner")));
            Assert.Contains("no region 'Start'", Why(Motor, ("#Speed := 1;", "#Speed := 5;", "Start")));
            Assert.Contains("2 regions 'Stop' (lines 12, 16)", Why(Motor.Replace("REGION Inner", "REGION Stop"), ("#Speed := 1;", "#Speed := 5;", "Stop")));
        }

        [Fact]
        public void Comments_and_apostrophes_do_not_confuse_the_regions()
        {
            var source = "BEGIN\nREGION Motor's part (* one\n  #a := 1;\nEND_REGION\n(* REGION B\n END_REGION *)\n// REGION B\n#s := 'REGION B (*';\nREGION B // the second\n  #a := 1;\n  /* END_REGION\n END_REGION */ #b := 2;\n  #c := 1;\nEND_REGION\n";
            Assert.Equal(source.Replace("(* one\n  #a := 1;", "(* one\n  #a := 9;"), Edited(source, ("#a := 1;", "#a := 9;", "Motor's part (* one")));
            Assert.Equal(source.Replace("second\n  #a := 1;", "second\n  #a := 9;"), Edited(source, ("#a := 1;", "#a := 9;", "B")));
            Assert.Equal(source.Replace("#c := 1;", "#c := 9;"), Edited(source, ("#c := 1;", "#c := 9;", "B")));
        }

        [Fact]
        public void Without_review_it_is_written_compiled_and_backed_up()
        {
            Write(Motor);
            var before = Text("Motor");
            var done = Call("tia_edit_source", Args("Motor", Change("#Speed := 2;", "#Speed := 7;")));
            Assert.Equal(before.Replace("#Speed := 2;", "#Speed := 7;"), Text("Motor"));
            Assert.Equal("line 13 changed", done["changes"]![0]!.GetValue<string>());
            Assert.Equal("before replacement by tia_edit_source", done["backups"]![0]!["reason"]!.GetValue<string>());
            Assert.NotNull(done["compile"]);
            Assert.Null(done["interface_note"]);
            Assert.Contains("tia_edit_source", File.ReadAllText(ChangeLog.FilePath));
            var more = Call("tia_edit_source", Args("Motor", Change("  Speed : Int;", "  Speed : Int;\n  Ready : Bool;")));
            Assert.Contains("instance DBs", more["interface_note"]!.GetValue<string>());
        }

        [Fact]
        public void In_review_the_changes_of_one_block_wait_together_and_the_compare_shows_only_them()
        {
            Write(Motor);
            var before = Text("Motor");
            Staging.Forced = true;
            var first = Call("tia_edit_source", Args("Motor", Change("#Speed := 2;", "#Speed := 7;")));
            var id = first["pending_change"]!["id"]!.GetValue<string>();
            Assert.Contains("Motor: line 13 changed", first["pending_change"]!["summary"]!.GetValue<string>());
            var second = Call("tia_edit_source", Args("Motor", Change("#Speed := 7;", "#Speed := 8;")));
            Assert.Equal(id, second["pending_change"]!["id"]!.GetValue<string>());
            Assert.Equal(before, Text("Motor"));
            var lost = Raw("tia_edit_source", Args("Motor", Change("#Speed := 2;", "#Speed := 9;")));
            Assert.Contains("the version of 'Motor' that waits for review", lost.text);
            var now = Staging.Payload(Staging.Pending(session.ResolvePlc(null)).Single());
            Assert.Equal(before.Replace("#Speed := 2;", "#Speed := 8;"), now);
            Call("tia_apply_pending_change", new JsonObject { ["id"] = id });
            Assert.Equal(now, Text("Motor"));
        }

        /// <summary>The waiting change holds the whole source: applied later it would take back what someone changed in the block meanwhile.</summary>
        [Fact]
        public void A_block_changed_since_is_not_overwritten_when_the_change_is_applied()
        {
            Write(Motor);
            Staging.Forced = true;
            var id = Call("tia_edit_source", Args("Motor", Change("#Speed := 2;", "#Speed := 7;")))["pending_change"]!["id"]!.GetValue<string>();
            Staging.Forced = false;
            Write(Motor.Replace("SpeedMax : Int;", "SpeedMax : DInt;"));
            var (error, text) = Raw("tia_apply_pending_change", new JsonObject { ["id"] = id });
            Assert.True(error, text);
            Assert.Contains("'Motor' was changed in TIA Portal since this change was made", text);
            Assert.Contains("SpeedMax : DInt;", Text("Motor"));
            Assert.DoesNotContain("#Speed := 7;", Text("Motor"));
        }

        [Fact]
        public void What_it_must_not_change_is_refused()
        {
            Write(Motor);
            Write("DATA_BLOCK \"Store\"\nVAR\n  a : Int;\nEND_VAR\nBEGIN\nEND_DATA_BLOCK\n");
            Refused("instead of FUNCTION_BLOCK Motor", "Motor", Change("\"Motor\"", "\"Other\""));
            Refused("instead of FUNCTION_BLOCK Motor", "Motor", Change("END_FUNCTION_BLOCK", "END_FUNCTION_BLOCK\nFUNCTION \"More\" : Void\nBEGIN\nEND_FUNCTION"));
            Refused("are the same", "Motor", Change("#Speed := 2;", "#Speed := 2;"));
            Refused("needs the 'old_text'", "Motor", Change(" \n", "x"));
            Refused("needs a 'new_text'", "Motor", new JsonObject { ["old_text"] = "#Speed := 2;" });
            Refused("must be text", "Motor", new JsonObject { ["old_text"] = 5, ["new_text"] = "x" });
            Refused("at least one entry", "Motor");
            Refused("is not an SCL block (DB)", "Store", Change("a : Int;", "a : DInt;"));
            Refused("No block named 'Nobody'", "Nobody", Change("a", "b"));
            Late.Set(Item("Motor"), "IsKnowHowProtected", true);
            var (error, text) = Raw("tia_edit_source", Args("Motor", Change("#Speed := 2;", "#Speed := 7;")));
            Assert.True(error && text.Contains("know-how"), text);
            Late.Set(Item("Motor"), "IsKnowHowProtected", false);
            var language = Item("Motor").GetType().GetProperty("ProgrammingLanguage")!;
            language.SetValue(Item("Motor"), Enum.Parse(language.PropertyType, "F_LAD"));
            (error, text) = Raw("tia_edit_source", Args("Motor", Change("#Speed := 2;", "#Speed := 7;")));
            Assert.True(error && text.Contains("afety"), text);
        }

        [Fact]
        public void A_block_in_a_waiting_change_with_others_waits_for_that_first()
        {
            Write(Motor);
            Staging.Forced = true;
            Write(Motor + "FUNCTION \"More\" : Void\nBEGIN\nEND_FUNCTION\n");
            Refused("is part of a change that waits for review", "Motor", Change("#Speed := 2;", "#Speed := 7;"));
        }
    }
}
