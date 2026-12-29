using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Setup;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>
    /// The disk is full in the middle of a write (batch 3, item 10): nothing goes into the project without its backup, no half file passes for a
    /// whole one, and the message says what to do.
    /// </summary>
    public class DiskRoomTests : IDisposable
    {
        const string NoRoom = "no room left on the disk";
        readonly TiaSession session;
        readonly McpServer server;
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly List<string> asked = new List<string>();

        public DiskRoomTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            session = new TiaSession();
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            Staging.Root = Path.Combine(workDir, "staging");
            Staging.Forced = false;
            Ok("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Ok("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            Ok("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A", "// first") });
            Siemens.Engineering.FakeHooks.Changing = what => asked.Add(what);
        }

        public void Dispose()
        {
            SharedFile.RoomForTest = null;
            DiskRoom.FreeForTest = null;
            Siemens.Engineering.FakeHooks.Changing = null;
            Siemens.Engineering.FakeHooks.Exporting = null;
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            ChangeLog.FilePath = null;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        (bool error, string text) Call(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = Assert.IsType<JsonObject>(server.HandleLine(request.ToJsonString()))["result"]!;
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        string Ok(string tool, JsonObject args)
        {
            var (error, text) = Call(tool, args);
            Assert.False(error, tool + ": " + text);
            return text;
        }

        string Fails(string tool, JsonObject args)
        {
            var (error, text) = Call(tool, args);
            Assert.True(error, tool + " did not fail: " + text);
            return text;
        }

        static string Fc(string name, string body) => "FUNCTION \"" + name + "\" : Void\nVERSION : 0.1\nBEGIN\n" + body + "\nEND_FUNCTION\n";
        string[] Files(string folder) => Directory.Exists(Path.Combine(workDir, folder)) ? Directory.GetFiles(Path.Combine(workDir, folder), "*", SearchOption.AllDirectories).OrderBy(f => f).ToArray() : new string[0];
        static Func<string, int?> Full(string part, int fits) => path => path.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0 ? fits : (int?)null;

        [Theory]
        [InlineData(".xml", false)]      // the backup itself is cut
        [InlineData(".json", false)]     // only what lists it
        [InlineData(".xml", true)]       // "without a backup" was allowed for a block that cannot be exported, not for this
        public void A_block_is_not_replaced_when_its_backup_does_not_fit(string part, bool allowed)
        {
            var before = Files("backups");
            SharedFile.RoomForTest = path => path.Contains("backups") && path.EndsWith(part) ? 40 : (int?)null;
            var text = Fails("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A", "// second"), ["allow_without_backup"] = allowed });
            Assert.Contains("Nothing was changed: 'ZZ_A' could not be backed up first", text);
            Assert.Contains(NoRoom, text);
            Assert.Contains("Free some space there, then try again", text);
            Assert.DoesNotContain("allow_without_backup", text);
            Assert.Empty(asked);                                                  // TIA Portal was asked for no change
            Assert.Equal(before, Files("backups"));                               // and nothing half is left

            SharedFile.RoomForTest = null;
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A", "// second") });
            Assert.Equal(before.Length + 2, Files("backups").Length);
        }

        [Fact]
        public void A_tag_table_is_not_changed_when_its_backup_does_not_fit()
        {
            JsonObject Tags(string address) => new JsonObject { ["table"] = "ZZ_Tags", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_T", ["data_type"] = "Bool", ["address"] = address }) };
            Ok("tia_write_tags", Tags("%M10.0"));
            SharedFile.RoomForTest = Full("backups", 10);
            Assert.Contains(NoRoom, Fails("tia_write_tags", Tags("%M10.1")));
            Assert.Contains("%M10.0", Ok("tia_list_tags", new JsonObject { ["table"] = "ZZ_Tags" }));
            Assert.Contains(NoRoom, Fails("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Tags" }));
            Assert.Contains("%M10.0", Ok("tia_list_tags", new JsonObject { ["table"] = "ZZ_Tags" }));
        }

        [Fact]
        public void What_TIA_Portal_wrote_to_a_full_disk_is_not_taken_for_a_whole_export()
        {
            DiskRoom.FreeForTest = path => 1000;                                  // TIA Portal said nothing, but the disk is full
            foreach (var text in new[] { Fails("tia_export_xml", new JsonObject { ["name"] = "ZZ_A" }), Fails("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A", "// second") }),
                                         Fails("tia_delete_block", new JsonObject { ["name"] = "ZZ_A" }) })
                Assert.Contains(NoRoom, text);
            Siemens.Engineering.FakeHooks.Exporting = () => throw new InvalidOperationException("Error when calling method 'Export'.");
            Assert.Contains(NoRoom, Fails("tia_export_xml", new JsonObject { ["name"] = "ZZ_A" }));   // it failed in its own words
            Assert.Empty(asked);
        }

        [Theory]
        [InlineData(".payload")]
        [InlineData(".json")]
        public void A_change_that_does_not_fit_is_not_staged_at_all(string part)
        {
            Staging.Forced = true;
            SharedFile.RoomForTest = Full(part + ".", 20);                        // its temporary file: ~<id>.payload.<n>.tmp
            Assert.Contains(NoRoom, Fails("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_New", "// x") }));
            Assert.Empty(Staging.List());
            Assert.Empty(Files("staging"));
        }

        [Fact]
        public void A_waiting_change_that_cannot_be_extended_stays_as_it_was()
        {
            Staging.Forced = true;
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_New", "// x") });
            var item = Assert.Single(Staging.List());
            var (payload, summary) = (Staging.Payload(item), item.Summary);
            SharedFile.RoomForTest = Full(".json.", 20);
            Assert.True(DiskRoom.IsFull(Assert.ThrowsAny<IOException>(() => Staging.UpdatePayload(item, "longer", "a network"))));
            Assert.Equal(payload, Staging.Payload(item));
            Assert.Equal(summary, item.Summary);
            Assert.Equal(summary, Assert.Single(Staging.List()).Summary);
        }

        [Fact]
        public void A_change_is_applied_only_with_room_to_note_it()
        {
            Staging.Forced = true;
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_New", "// x") });
            var id = Assert.Single(Staging.List()).Id;
            SharedFile.RoomForTest = Full(".applying", 100);
            var text = Fails("tia_apply_pending_change", new JsonObject { ["id"] = id });
            Assert.Contains(NoRoom, text);
            Assert.Contains("It still waits", text);
            Assert.Empty(asked);
            Assert.Equal(Staging.States.Pending, Assert.Single(Staging.List()).Status);

            // the disk fills up while TIA Portal imports: applied is applied, and it is not offered as waiting again
            SharedFile.RoomForTest = Full(".json.", 20);
            Assert.Contains("status_not_saved", Ok("tia_apply_pending_change", new JsonObject { ["id"] = id }));
            var after = Assert.Single(Staging.List());
            Assert.StartsWith("interrupted", after.Result);
            SharedFile.RoomForTest = null;
            Ok("tia_discard_pending_change", new JsonObject { ["id"] = id });
            Assert.Empty(Files("staging").Where(f => f.EndsWith(".applying")));
        }

        [Fact]
        public void An_applied_change_gives_the_kept_room_back()
        {
            Staging.Forced = true;
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_New", "// x") });
            long marker = 0, atSave = -1;
            Siemens.Engineering.FakeHooks.Changing = what => marker = Math.Max(marker, new FileInfo(Files("staging").Single(f => f.EndsWith(".applying"))).Length);
            SharedFile.RoomForTest = path => { if (path.Contains(".json.") && marker > 0) atSave = new FileInfo(Files("staging").Single(f => f.EndsWith(".applying"))).Length; return null; };
            Ok("tia_apply_pending_change", new JsonObject { ["id"] = Assert.Single(Staging.List()).Id });
            Assert.True(marker >= 64 * 1024, marker.ToString());
            Assert.InRange(atSave, 10, 200);
            Assert.Equal(Staging.States.Applied, Assert.Single(Staging.List()).Status);
        }

        [Fact]
        public void A_log_line_cut_by_a_full_disk_does_not_swallow_the_next_one()
        {
            var log = Path.Combine(workDir, "lines.jsonl");
            SharedFile.Append(log, "Test", "{\"n\":1}", 1000000);
            SharedFile.RoomForTest = Full("lines", 4);
            Assert.True(DiskRoom.IsFull(Assert.ThrowsAny<IOException>(() => SharedFile.Append(log, "Test", "{\"n\":2}", 1000000))));
            SharedFile.RoomForTest = null;
            SharedFile.Append(log, "Test", "{\"n\":3}", 1000000);
            Assert.Equal(new[] { "{\"n\":1}", "{\"n\":3}" }, File.ReadAllLines(log));
        }

        [Fact]
        public void Claude_Desktops_settings_stay_whole_and_a_search_answers_without_its_index()
        {
            var config = Path.Combine(workDir, "claude_desktop_config.json");
            File.WriteAllText(config, "{ \"globalShortcut\": \"Ctrl+Space\" }");
            SharedFile.RoomForTest = Full("claude_desktop_config", 5);
            Assert.True(DiskRoom.IsFull(Assert.ThrowsAny<IOException>(() => SetupActions.UpsertClaudeDesktop(config, "new.exe", new string[0]))));
            Assert.Equal("{ \"globalShortcut\": \"Ctrl+Space\" }", File.ReadAllText(config));

            SharedFile.RoomForTest = path => 5;                                   // no file of the bridge fits any more
            var answer = Ok("tia_find_references", new JsonObject { ["operand"] = "ZZ_A" });
            Assert.Contains(NoRoom, answer);
            Assert.Contains("This answer is complete", answer);
        }

        [Fact]
        public void A_waiting_change_still_waits_when_its_backup_does_not_fit_and_goes_in_once_there_is_room()
        {
            // V20, a really full disk, 2026-12-29: "free some space, then try again", but the change was marked failed
            Staging.Forced = true;
            var id = JsonNode.Parse(Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A", "// second") }))!["pending_change"]!["id"]!.GetValue<string>();
            var apply = new JsonObject { ["id"] = id };
            DiskRoom.FreeForTest = path => 1000;
            var text = Fails("tia_apply_pending_change", (JsonObject)apply.DeepClone());
            Assert.Contains("Nothing was changed", text);
            Assert.Contains(NoRoom, text);
            Assert.Contains("The change " + id + " still waits", text);
            Assert.Empty(asked);
            var waiting = Assert.Single(Staging.List(pendingOnly: true));
            Assert.Contains("no room on the disk for the backup", waiting.Result);
            DiskRoom.FreeForTest = null;
            Ok("tia_apply_pending_change", apply);
            Assert.Empty(Staging.List(pendingOnly: true));
            Assert.Contains("// second", Ok("tia_read_block", new JsonObject { ["name"] = "ZZ_A" }));
        }

        [Fact]
        public void A_waiting_tag_change_still_waits_too_when_its_backup_does_not_fit()
        {
            JsonObject Tags(string address) => new JsonObject { ["table"] = "ZZ_Tags", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_T", ["data_type"] = "Bool", ["address"] = address }) };
            Ok("tia_write_tags", Tags("%M10.0"));
            Staging.Forced = true;
            foreach (var (tool, args) in new[] { ("tia_write_tags", Tags("%M10.1")), ("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Tags" }) })
            {
                var id = JsonNode.Parse(Ok(tool, args))!["pending_change"]!["id"]!.GetValue<string>();
                DiskRoom.FreeForTest = path => 1000;
                Assert.Contains("The change " + id + " still waits", Fails("tia_apply_pending_change", new JsonObject { ["id"] = id }));
                Assert.Equal(id, Assert.Single(Staging.List(pendingOnly: true)).Id);
                DiskRoom.FreeForTest = null;
                Ok("tia_apply_pending_change", new JsonObject { ["id"] = id });
            }
        }

        [Fact]
        public void A_search_with_blocks_unread_for_a_full_disk_says_so_and_the_next_one_reads_them()
        {
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_B", "\"ZZ_A\"();") });
            var search = new JsonObject { ["operand"] = "ZZ_A" };
            DiskRoom.FreeForTest = path => 1000;
            var full = JsonNode.Parse(Ok("tia_find_references", (JsonObject)search.DeepClone()))!;
            Assert.Equal(0, full["count"]!.GetValue<int>());
            Assert.Contains("could not be read because the disk is full", full["incomplete"]!.GetValue<string>());
            Assert.DoesNotContain("answer is complete", full.ToJsonString());
            DiskRoom.FreeForTest = null;
            var room = JsonNode.Parse(Ok("tia_find_references", search))!;                 // at once, not only after 10 minutes
            Assert.Equal(1, room["count"]!.GetValue<int>());
            Assert.Null(room["incomplete"]);
        }

        [Fact]
        public void Only_a_full_disk_counts_as_one()
        {
            foreach (var code in new[] { 0x80070070, 0x80070027, 0x8007050F }) Assert.True(DiskRoom.IsFull(new Exception("outer", new IOException("x", unchecked((int)code)))));
            Assert.False(DiskRoom.IsFull(new IOException("used by another process", unchecked((int)0x80070020))));
            Assert.False(DiskRoom.IsFull(new UnauthorizedAccessException()));
            Assert.Equal("There is no room left", Offline.PlainWords.Said(DiskRoom.Full(Path.Combine(workDir, "x"))).Substring(0, 21));
        }
    }
}
