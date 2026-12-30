using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>A failed write never says "Nothing was changed" after a real change, in the tools, the app and the dashboard (reviewer, 2026-12-14).</summary>
    public class WhatChangedTests : IDisposable
    {
        const string May = "TIA Portal may have changed part of it before this stopped: check ";
        readonly TiaSession session;
        readonly McpServer server;
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));

        public WhatChangedTests()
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
        }

        public void Dispose()
        {
            Siemens.Engineering.FakeHooks.Changing = null;
            Siemens.Engineering.FakeHooks.Exporting = null;
            Siemens.Engineering.FakeHooks.Compiling = null;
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
            var text = result["content"]![0]!["text"]!.GetValue<string>();
            var error = result["isError"]!.GetValue<bool>();
            if (error && text.StartsWith("{")) text = JsonNode.Parse(text)!["error"]!.GetValue<string>();
            return (error, text);
        }

        void Ok(string tool, JsonObject args)
        {
            var (error, text) = Call(tool, args);
            Assert.False(error, tool + ": " + text);
        }

        string Fails(string tool, JsonObject args)
        {
            var (error, text) = Call(tool, args);
            Assert.True(error, tool + " did not fail: " + text);
            return text;
        }

        static string Fc(string name, string body = "") => "FUNCTION \"" + name + "\" : Void\nVERSION : 0.1\nBEGIN\n" + body + "\nEND_FUNCTION\n";

        bool Exists(string name) => PlcOps.FindBlockOrType(session.ResolvePlc(null), name) != null;

        static void NeverClaimsNothing(string text) => Assert.DoesNotContain("nothing was", text.ToLowerInvariant());

        // ------------------------------------------------------------- the tools

        [Fact]
        public void A_source_of_two_blocks_that_stops_at_the_second_names_the_one_to_check()
        {
            var text = Fails("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B", "STOPS HERE") });
            Assert.True(Exists("ZZ_A"));                                                     // a real change
            Assert.Contains(May + "'ZZ_A' in TIA Portal", text);
            Assert.Contains("Not changed: 'ZZ_B'.", text);
            NeverClaimsNothing(text);
        }

        [Fact]
        public void A_source_refused_as_a_whole_says_the_block_was_checked_and_is_not_changed()
        {
            var text = Fails("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A", "SYNTAX ERROR") });
            Assert.False(Exists("ZZ_A"));
            Assert.Contains("'ZZ_A' was not changed (checked after the failure).", text);
            Assert.DoesNotContain("may have changed", text);
        }

        [Fact]
        public void A_later_steps_Nothing_was_changed_is_not_repeated_after_an_earlier_step_changed_something()
        {
            Ok("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"ZZ_Callee\"\nVERSION : 0.1\nBEGIN\nEND_FUNCTION_BLOCK\n" });
            Ok("tia_create_block", new JsonObject { ["name"] = "ZZ_Caller", ["type"] = "FC", ["language"] = "LAD" });
            // tia_add_call makes the instance DB first; then a check before the import of the caller refuses
            Siemens.Engineering.FakeHooks.Changing = what =>
            {
                if (what == "import") throw new UserError("Nothing was changed: the caller could not be checked.");
            };
            var text = Fails("tia_add_call", new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_Callee" });
            Assert.True(Exists("ZZ_Callee_DB"));
            Assert.StartsWith("The caller could not be checked. ", text);
            Assert.Contains("check 'ZZ_Callee_DB' in TIA Portal", text);
            NeverClaimsNothing(text);
        }

        [Fact]
        public void A_change_within_the_same_second_is_seen()
        {
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") });
            var at = new DateTime(2026, 12, 14, 4, 30, 0);
            var block = PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_A")!.Item;
            var modified = block.GetType().GetProperty("ModifiedDate")!;
            modified.SetValue(block, at);
            Siemens.Engineering.FakeHooks.Changing = what => { modified.SetValue(block, at.AddMilliseconds(300)); throw new InvalidOperationException("The disk is full."); };
            var text = Fails("tia_delete_block", new JsonObject { ["name"] = "ZZ_A" });
            Assert.StartsWith("The disk is full. " + May + "'ZZ_A'", text);
        }

        [Fact]
        public void A_wrong_argument_does_not_speak_of_the_call_before()
        {
            Fails("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B", "STOPS HERE") });
            var text = Fails("tia_create_block", new JsonObject { ["name"] = "ZZ_C", ["number"] = "next" });
            Assert.EndsWith("Nothing was changed.", text);
            Assert.DoesNotContain("ZZ_A", text);
        }

        // ------------------------------------------------------------- applying, in the tool and in the app

        Staging.Item Staged(string tool, JsonObject args)
        {
            var before = Staging.List().Select(i => i.Id).ToList();
            Staging.Forced = true;
            try { Ok(tool, args); }
            finally { Staging.Forced = false; }
            return Staging.List().Single(i => !before.Contains(i.Id));
        }

        [Fact]
        public void A_failed_apply_says_it_in_the_answer_and_in_the_list()
        {
            var item = Staged("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B", "STOPS HERE") });
            var text = Fails("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });
            Assert.Contains(May + "'ZZ_A' in TIA Portal", text);
            NeverClaimsNothing(text);
            var listed = Staging.Find(item.Id);
            Assert.Equal(Staging.States.Failed, listed.Status);
            Assert.Contains(May + "'ZZ_A' in TIA Portal", listed.Result);
        }

        [Fact]
        public void The_apps_Apply_message_says_it_on_its_own_thread()
        {
            var item = Staged("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B", "STOPS HERE") });
            var failed = Assert.ThrowsAny<Exception>(() => Staging.Apply(session, item));    // as the app calls it: no tool call around it
            var shown = Task.Run(() => WhatChanged.Say(failed)).Result;                      // the window's thread
            Assert.Contains(May + "'ZZ_A' in TIA Portal", shown);

            var refused = Assert.ThrowsAny<Exception>(() => Staging.Apply(session, Broken()));
            Assert.Contains("Nothing was changed", WhatChanged.Say(refused));
        }

        Staging.Item Broken()
        {
            var item = Staged("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_Gone") });
            File.Delete(item.PayloadPath);
            return item;
        }

        [Fact]
        public void Apply_all_says_for_each_failure_whether_it_changed_anything()
        {
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B") });
            var items = new[] { Staged("tia_delete_block", new JsonObject { ["name"] = "ZZ_A" }), Staged("tia_delete_block", new JsonObject { ["name"] = "ZZ_B" }) };
            Siemens.Engineering.FakeHooks.Changing = what => { if (what == "delete ZZ_B") throw new InvalidOperationException("ZZ_B is in use"); };
            var failed = Staging.ApplyAll(session, items);
            Assert.False(Exists("ZZ_A"));
            Assert.True(Exists("ZZ_B"));
            Assert.Equal("ZZ_B: ZZ_B is in use. 'ZZ_B' was not changed (checked after the failure).", Assert.Single(failed));
        }

        [Fact]
        public void The_dashboards_Restore_says_it()
        {
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") });
            Ok("tia_delete_block", new JsonObject { ["name"] = "ZZ_A" });
            var backup = Backups.List("Line1", "PLC_1", "ZZ_A").First();

            Siemens.Engineering.FakeHooks.Changing = what => throw new InvalidOperationException("The disk is full.");
            var failed = Assert.ThrowsAny<Exception>(() => PlcOps.RestoreAndCompile(session, backup));
            Assert.Equal("The disk is full. 'ZZ_A' was not changed (checked after the failure).", Task.Run(() => WhatChanged.Say(failed)).Result);

            Siemens.Engineering.FakeHooks.Changing = null;
            backup.Plc = "PLC_9";                                                            // refused before TIA Portal is asked for anything
            var refused = Assert.ThrowsAny<Exception>(() => PlcOps.RestoreAndCompile(session, backup));
            Assert.EndsWith("Nothing was changed.", Task.Run(() => WhatChanged.Say(refused)).Result);

            backup.Plc = "PLC_1";
            Assert.True(PlcOps.RestoreAndCompile(session, backup).ContainsKey("compile"));
            Assert.True(Exists("ZZ_A"));
        }

        // ------------------------------------------------------------- tags TIA Portal refuses after the bridge's checks

        static JsonObject Tag(string name, string address, string type = "Bool") => new JsonObject { ["name"] = name, ["data_type"] = type, ["address"] = address };
        static JsonObject Tags(params JsonObject[] tags) => new JsonObject { ["table"] = "ZZ_Tags", ["tags"] = new JsonArray(tags.Select(t => (JsonNode)t).ToArray()) };
        static List<ChangeLog.Entry> Marks() => ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue).Where(e => e.Block == "ZZ_Tags").ToList();

        [Fact]
        public void Three_tags_with_the_second_refused_say_which_were_written()
        {
            Siemens.Engineering.SW.Tags.PlcTagComposition.Refuses = n => n == "ZZ_2";
            var (error, text) = Call("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0"), Tag("ZZ_2", "%M1.1"), Tag("ZZ_3", "%M1.2")));
            Assert.False(error, text);
            var answer = JsonNode.Parse(text)!;
            Assert.Equal("TIA Portal refused 1 of 3 tags: 'ZZ_2' (The address is already used). Written: 'ZZ_1', 'ZZ_3'.", answer["message"]!.GetValue<string>());
            Assert.Equal(new[] { "created", "error", "created" }, answer["tags"]!.AsArray().Select(t => t!["status"]!.GetValue<string>()));
            Assert.Equal((string?)null, Assert.Single(Marks()).Status);                       // the table changed: marked
            var (_, list) = Call("tia_list_tags", new JsonObject { ["table"] = "ZZ_Tags" });
            Assert.Contains("ZZ_1", list);
            Assert.DoesNotContain("ZZ_2", list);
            Assert.Contains("ZZ_3", list);
        }

        [Fact]
        public void Tags_that_are_all_refused_are_a_failure_and_leave_no_change_mark()
        {
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            var marks = Marks().Count;
            Siemens.Engineering.SW.Tags.PlcTagComposition.Refuses = n => true;
            Assert.Equal("Nothing was written: TIA Portal refused 'ZZ_2' (The address is already used).", Fails("tia_write_tags", Tags(Tag("ZZ_2", "%M1.1"))));
            Assert.Equal(marks, Marks().Count);

            // staged: failed and can be applied again, not "applied"
            var item = Staged("tia_write_tags", Tags(Tag("ZZ_2", "%M1.1")));
            Fails("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });
            Assert.Equal(Staging.States.Failed, Staging.Find(item.Id).Status);
            Assert.Contains("Nothing was written", Staging.Find(item.Id).Result);

            // a table made for them is there, and the answer says so
            var text = Fails("tia_write_tags", new JsonObject { ["table"] = "ZZ_New", ["tags"] = new JsonArray(Tag("ZZ_4", "%M1.3")) });
            Assert.Equal("No tag was written: TIA Portal refused 'ZZ_4' (The address is already used). The new tag table 'ZZ_New' was created and is empty.", text);
        }

        [Fact]
        public void A_tag_that_changed_although_TIA_Portal_gave_an_error_is_not_called_unchanged()
        {
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            var changing = false;
            Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = (tag, value) =>
            {
                if (changing) return;
                changing = true;
                tag.LogicalAddress = value;                                                   // changed, then an error
                throw new InvalidOperationException("The connection was lost.");
            };
            try
            {
                var (error, text) = Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Tags", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_1", ["address"] = "%M2.0" }) });
                Assert.False(error, text);
                Assert.Equal("TIA Portal refused 1 of 1 tags: 'ZZ_1' (The connection was lost), but its address was changed.", JsonNode.Parse(text)!["message"]!.GetValue<string>());
                Assert.Null(Marks().Last().Status);
            }
            finally { Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = null; }
        }

        [Fact]
        public void A_tag_changed_in_part_says_what_was_done_before_the_error()
        {
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = (tag, value) => throw new InvalidOperationException("The address is already used.");
            try
            {
                var (error, text) = Call("tia_write_tags", Tags(Tag("ZZ_1", "%MB2", "Byte")));
                Assert.False(error, text);                                                    // something was changed: an answer, not "nothing"
                Assert.Equal("TIA Portal refused 1 of 1 tags: 'ZZ_1' (The address is already used), but its data type was set.", JsonNode.Parse(text)!["message"]!.GetValue<string>());
            }
            finally { Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = null; }
        }

        [Fact]
        public void A_comment_set_before_the_error_is_not_called_unchanged()
        {
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            Siemens.Engineering.MultilingualTextItem.TextSet = value => throw new InvalidOperationException("The connection was lost.");
            var onlyComment = new JsonObject { ["name"] = "ZZ_1", ["comment"] = "Pump on" };
            var (error, text) = Call("tia_write_tags", Tags(onlyComment));
            Assert.False(error, text);
            Assert.Equal("TIA Portal refused 1 of 1 tags: 'ZZ_1' (The connection was lost), but its comment was changed.", JsonNode.Parse(text)!["message"]!.GetValue<string>());
            Assert.Null(Marks().Last().Status);

            // next to something else that was set, and for a new tag
            var both = new JsonObject { ["name"] = "ZZ_1", ["address"] = "%M3.0", ["comment"] = "Pump off" };
            var made = new JsonObject { ["name"] = "ZZ_2", ["data_type"] = "Bool", ["address"] = "%M3.1", ["comment"] = "Valve" };
            (error, text) = Call("tia_write_tags", Tags(both, made));
            Assert.False(error, text);
            Assert.Equal("TIA Portal refused 2 of 2 tags: 'ZZ_1' (The connection was lost), but its address was set, its comment was changed; " +
                         "'ZZ_2' (The connection was lost), but the tag was created, its comment was changed.", JsonNode.Parse(text)!["message"]!.GetValue<string>());

            // the same comment again: nothing differs, so nothing was written
            Assert.StartsWith("Nothing was written: ", Fails("tia_write_tags", Tags(new JsonObject { ["name"] = "ZZ_1", ["comment"] = "Pump off" })));
        }

        // ------------------------------------------------------------- no error, and nothing done

        [Fact]
        public void A_source_TIA_Portal_generates_nothing_from_is_a_failure()
        {
            var args = new JsonObject { ["source"] = Fc("ZZ_A", "GENERATES NOTHING") + Fc("ZZ_B", "GENERATES NOTHING"), ["folder"] = "ZZ_Folder" };
            var text = Fails("tia_write_source", (JsonObject)args.DeepClone());
            Assert.StartsWith("TIA Portal reported no error, but generated nothing from the source: 'ZZ_A', 'ZZ_B' do not exist.", text);
            Assert.EndsWith("'ZZ_A', 'ZZ_B' were not changed (checked after the failure).", text);
            Assert.DoesNotContain("ZZ_Folder", Call("tia_list_blocks", new JsonObject()).text);

            var item = Staged("tia_write_source", args);
            Fails("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });
            Assert.Equal(Staging.States.Failed, Staging.Find(item.Id).Status);
        }

        [Fact]
        public void A_source_generated_in_part_without_an_error_names_the_missing_block()
        {
            var item = Staged("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B", "GENERATES NOTHING") });
            var (error, text) = Call("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });
            Assert.False(error, text);
            Assert.StartsWith("TIA Portal reported no error, but did not generate 'ZZ_B'.", JsonNode.Parse(text)!["message"]!.GetValue<string>());
            Assert.Contains("ZZ_A generated · NOT generated: ZZ_B", Staging.Find(item.Id).Result);
        }

        [Fact]
        public void An_import_that_imports_nothing_is_a_failure()
        {
            Ok("tia_create_block", new JsonObject { ["name"] = "ZZ_Lad", ["type"] = "FC", ["language"] = "LAD" });
            var xml = JsonNode.Parse(Call("tia_export_xml", new JsonObject { ["name"] = "ZZ_Lad" }).text)!["content"]!.GetValue<string>();
            var text = Fails("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml.Replace("</Document>", "<!-- IMPORTS NOTHING --></Document>") });
            Assert.Equal("TIA Portal reported no error, but imported nothing for 'ZZ_Lad'. Check the XML. 'ZZ_Lad' was not changed (checked after the failure).", text);
        }

        [Fact]
        public void Network_edits_with_one_refused_change_no_network()
        {
            Ok("tia_create_block", new JsonObject { ["name"] = "ZZ_Lad", ["type"] = "FC", ["language"] = "LAD" });
            var imports = 0;
            Siemens.Engineering.FakeHooks.Changing = what => { if (what == "import") imports++; };
            var text = Fails("tia_edit_networks", new JsonObject
            {
                ["name"] = "ZZ_Lad",
                ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 1 }, new JsonObject { ["action"] = "delete", ["network"] = 9 }),
            });
            Assert.Equal(0, imports);
            Assert.Contains("Nothing was changed", text);
        }

        [Fact]
        public void Apply_all_with_every_change_refused_reports_every_one_as_failed()
        {
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B") });
            var items = new[] { Staged("tia_delete_block", new JsonObject { ["name"] = "ZZ_A" }), Staged("tia_delete_block", new JsonObject { ["name"] = "ZZ_B" }) };
            Siemens.Engineering.FakeHooks.Changing = what => throw new InvalidOperationException("It is in use");
            Assert.Equal(new[] { "ZZ_A: It is in use. 'ZZ_A' was not changed (checked after the failure).", "ZZ_B: It is in use. 'ZZ_B' was not changed (checked after the failure)." },
                         Staging.ApplyAll(session, items));
            Assert.All(items, i => Assert.Equal(Staging.States.Failed, Staging.Find(i.Id).Status));
        }

        // ------------------------------------------------------------- read later

        [Fact]
        public void The_activity_list_the_log_and_the_pending_change_keep_what_to_check()
        {
            var log = Path.Combine(workDir, "bridge.log");
            Log.Init(log);
            try
            {
                var source = new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B", "STOPS HERE") };
                var check = May + "'ZZ_A' in TIA Portal";
                void Kept(string answer, string kept)
                {
                    Assert.Contains("Error in 'ZZ_B': generation stopped.", kept);              // TIA Portal's own words
                    Assert.Contains(check, answer);
                    Assert.EndsWith(answer.Substring(answer.IndexOf(check, StringComparison.Ordinal)), kept);
                }
                string Newest() => ActivityJournal.Read(new[] { ActivityJournal.FilePath }).First(e => !e.Ok).Summary;

                var direct = Fails("tia_write_source", (JsonObject)source.DeepClone());
                Kept(direct, Newest());
                Ok("tia_delete_block", new JsonObject { ["name"] = "ZZ_A" });

                var item = Staged("tia_write_source", (JsonObject)source.DeepClone());
                var applied = Fails("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });
                Kept(applied, Newest());
                Assert.Equal(Staging.Find(item.Id).Result, Newest());
                Ok("tia_delete_block", new JsonObject { ["name"] = "ZZ_A" });

                // the app's Apply: no tool call, so the log is the only place besides the list of pending changes
                item = Staged("tia_write_source", source);
                var shown = Staging.ApplyAll(session, new[] { item }).Single();
                Kept(shown, shown);
                Assert.Equal("ZZ_A, ZZ_B: " + Staging.Find(item.Id).Result, shown);

                // an error that is no refusal, and one before TIA Portal was asked for anything
                Siemens.Engineering.FakeHooks.Changing = what => throw new InvalidOperationException("The disk is full.");
                Assert.EndsWith(Fails("tia_delete_block", new JsonObject { ["name"] = "ZZ_A" }), Newest());
                Siemens.Engineering.FakeHooks.Changing = null;
                Assert.EndsWith(Fails("tia_delete_block", new JsonObject { ["name"] = "ZZ_None" }), Newest());
                Assert.Contains("Nothing was changed", Newest());

                string text;
                using (var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(stream)) text = reader.ReadToEnd();
                foreach (var start in new[] { "tool tia_write_source: ", "tool tia_apply_pending_change: ", "Pending change " + item.Id + " (ZZ_A, ZZ_B) not applied: " })
                    Assert.Contains(text.Split('\n'), l => l.Contains(start) && l.Contains(check));
                Assert.Contains("The disk is full. 'ZZ_A' was not changed (checked after the failure).", text);
            }
            finally { Log.Close(); }
        }

        // ------------------------------------------------------------- the README, review mode, a restart

        static string ReadmeSays(int row)
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var file = Path.Combine(dir.FullName, "README.md");
                if (!File.Exists(file) || !File.Exists(Path.Combine(dir.FullName, "build.ps1"))) continue;
                var part = Regex.Match(File.ReadAllText(file), @"### When a change fails\r?\n(.*?)(?=\n#)", RegexOptions.Singleline).Groups[1].Value;
                var rows = Regex.Matches(part, @"^\| \*(.+?)\* \|", RegexOptions.Multiline).Cast<Match>().Select(m => m.Groups[1].Value).ToList();
                Assert.Equal(6, rows.Count);                                                  // a new row needs its failure below
                return rows[row];
            }
            throw new FileNotFoundException("README.md not found above " + AppContext.BaseDirectory);
        }

        /// <summary>The README's sentence, with X for the block and "…" for the rest.</summary>
        static void SaysLikeTheReadme(int row, string block, string text)
        {
            var sentence = ReadmeSays(row);
            var start = sentence.TrimEnd('…', ' ').Replace("'X'", "'" + block + "'");
            if (sentence.EndsWith("…")) Assert.Contains(start, text);
            else Assert.EndsWith(start, text);
        }

        void CalleeAndCaller()
        {
            Ok("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"ZZ_Callee\"\nVERSION : 0.1\nVAR_INPUT\n  Go : Bool;\nEND_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n" });
            Ok("tia_create_block", new JsonObject { ["name"] = "ZZ_Caller", ["type"] = "FC", ["language"] = "LAD" });
        }

        [Fact]
        public void The_READMEs_table_quotes_what_the_bridge_really_says()
        {
            SaysLikeTheReadme(0, "", Fails("tia_delete_block", new JsonObject { ["name"] = "ZZ_None" }));
            SaysLikeTheReadme(1, "ZZ_A", Fails("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A", "SYNTAX ERROR") }));
            SaysLikeTheReadme(3, "ZZ_A", Fails("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B", "STOPS HERE") }));
            CalleeAndCaller();
            Staging.Forced = true;
            // tia_add_call stages the instance DB, then reads the caller again for its new network: that read fails
            Siemens.Engineering.FakeHooks.Exporting = () => { if (Staging.List().Count > 0) throw new InvalidOperationException("The disk is full."); };
            SaysLikeTheReadme(2, "", Fails("tia_add_call", new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_Callee" }));
            Assert.Equal("ZZ_Callee_DB", Assert.Single(Staging.List()).Targets.Single());

            // refused after the caller had to be compiled to be read: its change time stays, then it moves
            Siemens.Engineering.FakeHooks.Exporting = null;
            Staging.Forced = false;
            var caller = PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_Caller")!.Item;
            foreach (var moves in new[] { false, true })
            {
                caller.GetType().GetProperty("IsConsistent")!.SetValue(caller, false);
                if (moves) Siemens.Engineering.FakeHooks.Compiling = b => b.GetType().GetProperty("ModifiedDate")!.SetValue(b, b.ModifiedDate.AddSeconds(1));
                SaysLikeTheReadme(moves ? 5 : 4, "ZZ_Caller", Fails("tia_add_call", new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_Callee", ["parameters"] = new JsonObject { ["Nope"] = "TRUE" } }));
            }
        }

        [Fact]
        public void The_same_failing_write_speaks_of_staging_only_in_review_mode_and_of_a_change_only_without_it()
        {
            CalleeAndCaller();
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") });
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            var cases = new (string tool, JsonObject args)[]
            {
                ("tia_add_call", new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_Callee", ["after_network"] = 99 }),
                ("tia_add_call", new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_Callee", ["instance"] = "ZZ_Other_DB", ["parameters"] = new JsonObject { ["Nope"] = "TRUE" } }),
                ("tia_add_call", new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_None" }),
                ("tia_delete_block", new JsonObject { ["name"] = "ZZ_None" }),
                ("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_None" }),
                ("tia_delete_folder", new JsonObject { ["folder"] = "ZZ_None" }),
                ("tia_edit_networks", new JsonObject { ["name"] = "ZZ_Caller", ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 9 }) }),
                ("tia_write_tags", Tags(Tag("ZZ_2", "%DB1.DBX0.0"))),
                ("tia_write_source", new JsonObject { ["source"] = "nothing to declare" }),
                ("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = "<Document>" }),
                ("tia_restore_backup", new JsonObject { ["id"] = "none" }),
                ("tia_create_block", new JsonObject { ["name"] = "ZZ_A", ["type"] = "FC", ["language"] = "LAD" }),
                ("tia_copy_block", new JsonObject { ["name"] = "ZZ_None", ["new_name"] = "ZZ_Copy" }),
            };
            var wrong = new List<string>();
            foreach (var review in new[] { true, false })
            {
                foreach (var (tool, args) in cases)
                {
                    var asked = new List<string>();
                    var waiting = Staging.List().Count;
                    Staging.Forced = review;
                    Siemens.Engineering.FakeHooks.Changing = what => asked.Add(what);
                    string text;
                    try { text = Fails(tool, (JsonObject)args.DeepClone()); }
                    finally { Siemens.Engineering.FakeHooks.Changing = null; Staging.Forced = false; }
                    var staged = Staging.List().Count - waiting;
                    var saysStaged = text.Contains("may be staged");
                    var saysChanged = text.Contains("may have changed") || text.Contains("checked after the failure");
                    var ok = review ? asked.Count == 0 && !saysChanged && saysStaged == (staged > 0)
                                    : staged == 0 && !text.ToLowerInvariant().Contains("staged") && saysChanged == (asked.Count > 0);
                    if (saysStaged || saysChanged) ok &= !text.ToLowerInvariant().Contains("nothing was");
                    if (!ok) wrong.Add((review ? "review " : "direct ") + tool + " [" + staged + " staged, asked: " + string.Join(",", asked) + "]: " + text);
                }
                foreach (var i in Staging.List(pendingOnly: true)) Staging.Discard(i);        // the direct round starts without them
            }
            Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        }

        [Fact]
        public void A_later_steps_Nothing_was_changed_does_not_hide_what_an_earlier_step_staged()
        {
            using (WhatChanged.Watch()) WhatChanged.ChangeStaged();
            Assert.Equal("The caller could not be read. Part of it may be staged: tia_pending_changes lists what waits for review.",
                         WhatChanged.Say(new UserError("Nothing was changed: the caller could not be read.")));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_call_that_cannot_be_added_leaves_no_instance_DB(bool review)
        {
            CalleeAndCaller();
            Staging.Forced = review;
            foreach (var mistake in new[] { new JsonObject { ["parameters"] = new JsonObject { ["Nope"] = "TRUE" } }, new JsonObject { ["after_network"] = 99 } })
            {
                mistake["block"] = "ZZ_Caller";
                mistake["call"] = "ZZ_Callee";
                Assert.EndsWith("Nothing was changed.", Fails("tia_add_call", mistake));
                Assert.False(Exists("ZZ_Callee_DB"));
                Assert.Empty(Staging.List());
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_block_compiled_only_to_read_it_is_not_called_a_change(bool review)
        {
            // seen on V21 (2026-12-14): the caller had just been imported, so it was not compiled yet
            CalleeAndCaller();
            var caller = PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_Caller")!.Item;
            caller.GetType().GetProperty("IsConsistent")!.SetValue(caller, false);
            Staging.Forced = review;
            var text = Fails("tia_add_call", new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_Callee", ["parameters"] = new JsonObject { ["Nope"] = "TRUE" } });
            Assert.EndsWith("Go (Input, Bool). TIA Portal compiled 'ZZ_Caller' so that it could be read; nothing else was changed.", text);
            Assert.DoesNotContain("may have changed", text);
        }

        [Fact]
        public void A_failed_change_says_the_same_after_a_restart()
        {
            var item = Staged("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A") + Fc("ZZ_B", "STOPS HERE") });
            Fails("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });
            var words = Staging.Find(item.Id).Result;
            Assert.Contains(May + "'ZZ_A' in TIA Portal", words);

            // a new bridge: nothing in memory, no TIA Portal connected, only the files; the app lists the same items
            using (var later = new TiaSession())
            {
                var bridge = new McpServer(ToolCatalog.Build(later, readOnly: false), ToolCatalog.Instructions);
                var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "tia_pending_changes", ["arguments"] = new JsonObject { ["all"] = true } } };
                var result = Assert.IsType<JsonObject>(bridge.HandleLine(request.ToJsonString()))["result"]!;
                var text = result["content"]![0]!["text"]!.GetValue<string>();
                Assert.False(result["isError"]!.GetValue<bool>(), text);
                var changes = JsonNode.Parse(text)!.AsObject().Select(p => p.Value).OfType<JsonArray>().First();
                var change = changes.Single(c => c!["id"]!.GetValue<string>() == item.Id)!;
                Assert.Equal(("failed", words), (change["status"]!.GetValue<string>(), change["result"]!.GetValue<string>()));
            }
            var inTheApp = Assert.Single(Staging.List(), i => i.Id == item.Id);
            Assert.Equal((Staging.States.Failed, words), (inTheApp.Status, inTheApp.Result));
        }

        // ------------------------------------------------------------- everything checked before the first change

        /// <summary>The project's blocks, tables with tags, and block folders: the same before and after a refused call.</summary>
        string Project()
        {
            var plc = session.ResolvePlc(null);
            return string.Join(", ", PlcOps.AllBlocks(plc).Select(b => b.folder + "/" + Late.Str(b.item, "Name") + "#" + Late.TryGet(b.item, "Number")))
                   + " | " + string.Join(", ", PlcOps.AllTypes(plc).Select(t => Late.Str(t.item, "Name")))
                   + " | " + Call("tia_list_tags", new JsonObject()).text
                   + " | new folder: " + !Call("tia_delete_folder", new JsonObject { ["folder"] = "ZZ_Left" }).text.Contains("does not exist");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_call_whose_last_input_is_wrong_leaves_nothing_behind(bool review)
        {
            CalleeAndCaller();
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A"), ["number"] = 77 });
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            var wrongTag = new JsonObject { ["name"] = "ZZ_3", ["data_type"] = "Bool", ["address"] = "%M1.2", ["comment"] = 5 };
            var xml = JsonNode.Parse(Call("tia_export_xml", new JsonObject { ["name"] = "ZZ_Caller" }).text)!["content"]!.GetValue<string>();
            var cases = new (string tool, JsonObject args, string says)[]
            {
                ("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_B") + Fc("ZZ_C"), ["folder"] = "ZZ_Left", ["number"] = 80 }, "exactly one new block (it creates 2)"),
                ("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A"), ["number"] = 80 }, "exactly one new block (it creates 0)"),
                ("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_B"), ["folder"] = "ZZ_Left", ["number"] = 77 }, "FC 77 is already 'ZZ_A'"),
                ("tia_write_source", new JsonObject { ["source"] = "TYPE \"ZZ_T\"\nVERSION : 0.1\nSTRUCT\n  a : Int;\nEND_STRUCT;\nEND_TYPE\n", ["number"] = 80 }, "which has no number"),
                ("tia_write_tags", new JsonObject { ["table"] = "ZZ_NewTable", ["tags"] = new JsonArray(Tag("ZZ_2", "%M1.1"), wrongTag) }, "'comment' of tag 2 must be text, not 5"),
                ("tia_write_tags", new JsonObject { ["table"] = "ZZ_NewTable", ["tags"] = new JsonArray(Tag("ZZ_2", "%M1.1"), new JsonObject { ["name"] = 7 }) }, "'name' of tag 2 must be text, not 7"),
                ("tia_create_block", new JsonObject { ["name"] = "ZZ_D", ["type"] = "FC", ["language"] = "LAD", ["folder"] = "ZZ_Left", ["number"] = 77 }, "FC 77 is already used"),
                ("tia_copy_block", new JsonObject { ["source"] = "ZZ_A", ["new_name"] = "ZZ_D", ["folder"] = "ZZ_Left", ["number"] = 77 }, "FC 77 is already used"),
                ("tia_import_xml", new JsonObject { ["kind"] = "nonsense", ["folder"] = "ZZ_Left", ["xml"] = xml }, "kind must be"),
                ("tia_add_call", new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_Callee", ["instance_folder"] = "ZZ_Left", ["after_network"] = 99 }, "Network 99 does not exist"),
                ("tia_edit_networks", new JsonObject { ["name"] = "ZZ_Caller", ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 1 }, new JsonObject { ["action"] = "delete", ["network"] = 9 }) }, "9"),
            };
            var before = Project();
            Assert.EndsWith("new folder: False", before);
            foreach (var (tool, args, says) in cases)
            {
                Staging.Forced = review;
                string text;
                try { text = Fails(tool, args); }
                finally { Staging.Forced = false; }
                Assert.Contains(says, text);
                Assert.DoesNotContain("may have changed", text);
                Assert.Equal(before, Project());
                Assert.Empty(Staging.List());
            }
            // written again with the number it has: not a new block, and nothing to renumber
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_A"), ["number"] = 77 });
        }

        [Fact]
        public void An_import_TIA_Portal_refuses_leaves_no_new_folder()
        {
            Ok("tia_create_block", new JsonObject { ["name"] = "ZZ_Lad", ["type"] = "FC", ["language"] = "LAD" });
            var before = Project();
            Siemens.Engineering.FakeHooks.Changing = what => { if (what == "import") throw new InvalidOperationException("The disk is full."); };
            Fails("tia_copy_block", new JsonObject { ["source"] = "ZZ_Lad", ["new_name"] = "ZZ_Copy", ["folder"] = "ZZ_Left/Sub" });
            Siemens.Engineering.FakeHooks.Changing = null;
            Assert.Equal(before, Project());
        }

        [Fact]
        public void A_tag_table_as_XML_gets_the_same_address_checks_but_a_backup_goes_back_as_it_was()
        {
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            Ok("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Tags" });
            var backup = Backups.List("Line1", "PLC_1", "ZZ_Tags").First();
            var xml = File.ReadAllText(backup.XmlPath);
            foreach (var (address, says) in new[] { ("abc", "is not an address for a PLC tag"), ("%M501.8", "from 0 to 7"), ("%DB1.DBX0.0", "used by name") })
                foreach (var review in new[] { true, false })
                {
                    Staging.Forced = review;
                    var text = Fails("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = xml.Replace("%M1.0", address) });
                    Assert.StartsWith("Nothing was written: 'ZZ_1': " + address, text);
                    Assert.Contains(says, text);
                }
            Assert.Empty(Staging.List());

            // TIA Portal had stored "%M501.8" (seen on V20): the restore brings the table back as it was
            File.WriteAllText(backup.XmlPath, xml.Replace("%M1.0", "%M501.8"));
            Ok("tia_restore_backup", new JsonObject { ["id"] = backup.Id });
            Assert.Contains("\"%M501.8\"", Call("tia_list_tags", new JsonObject { ["table"] = "ZZ_Tags" }).text);
        }

        [Fact]
        public void A_tag_table_replaced_by_an_import_or_a_restore_is_backed_up_first()
        {
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            var xml = JsonNode.Parse(Call("tia_export_xml", new JsonObject { ["kind"] = "tagtable", ["name"] = "ZZ_Tags" }).text)!["content"]!.GetValue<string>();
            string Address() => Regex.Match(Call("tia_list_tags", new JsonObject { ["table"] = "ZZ_Tags" }).text, "%M[0-9.]+").Value;
            List<Backups.Entry> Saved() => Backups.List("Line1", "PLC_1", "ZZ_Tags").ToList();

            // waiting for review: named as what it is
            var item = Staged("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = xml.Replace("%M1.0", "%M2.0") });
            Assert.Equal("ZZ_Tags (replaces the existing one)", item.Summary);
            Assert.Empty(Saved());
            Ok("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });
            Assert.Equal("%M2.0", Address());
            var first = Assert.Single(Saved());
            Assert.Contains("%M1.0", File.ReadAllText(first.XmlPath));
            Assert.Equal(first.Id, Marks().Last().Backup);

            // the restore backs up what it replaces, so it can be undone
            Ok("tia_restore_backup", new JsonObject { ["id"] = first.Id });
            Assert.Equal("%M1.0", Address());
            var second = Assert.Single(Saved(), b => b.Id != first.Id);
            Assert.Contains("%M2.0", File.ReadAllText(second.XmlPath));
            Ok("tia_restore_backup", new JsonObject { ["id"] = second.Id });
            Assert.Equal("%M2.0", Address());
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void A_failed_import_or_restore_of_a_tag_table_looks_whether_the_table_changed(bool changes)
        {
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            var xml = JsonNode.Parse(Call("tia_export_xml", new JsonObject { ["kind"] = "tagtable", ["name"] = "ZZ_Tags" }).text)!["content"]!.GetValue<string>();
            Ok("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = xml.Replace("%M1.0", "%M2.0") });
            var backup = Backups.List("Line1", "PLC_1", "ZZ_Tags").First();
            var tag = ((System.Collections.IEnumerable)Late.Get(PlcOps.AllTagTables(session.ResolvePlc(null)).Single(t => Late.Str(t.item, "Name") == "ZZ_Tags").item, "Tags")).Cast<object>().Single();
            var times = 0;
            Siemens.Engineering.FakeHooks.Changing = what =>
            {
                if (what != "import") return;
                if (changes) Late.Set(tag, "LogicalAddress", "%M" + (100 + ++times) + ".7");      // another one each time (from the clock, it was now and then the same)
                throw new InvalidOperationException("The disk is full.");
            };
            foreach (var (tool, args) in new[] { ("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = xml }), ("tia_restore_backup", new JsonObject { ["id"] = backup.Id }) })
            {
                var marks = Marks().Count;
                var text = Fails(tool, args);
                if (changes) Assert.Contains(May + "'ZZ_Tags' in TIA Portal", text);
                else Assert.EndsWith("'ZZ_Tags' was not changed (checked after the failure).", text);
                Assert.Equal(marks + (changes ? 1 : 0), Marks().Count);
            }
        }

        [Theory]
        [InlineData("compiles", false)]
        [InlineData("compiles", true)]
        [InlineData("has errors", false)]
        [InlineData("has errors", true)]
        [InlineData("throws", false)]
        [InlineData("throws", true)]
        public void A_compile_to_read_that_may_have_updated_the_block_says_so(string compile, bool different)
        {
            CalleeAndCaller();
            var caller = PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_Caller")!.Item;
            void Set(string property, object value) => caller.GetType().GetProperty(property)!.SetValue(caller, value);
            Set("IsConsistent", false);
            Siemens.Engineering.FakeHooks.Compiling = block =>
            {
                if (different) Set("ModifiedDate", ((DateTime)Late.Get(caller, "ModifiedDate")).AddSeconds(1));
                if (compile == "has errors") caller.GetType().GetField("RawXml", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(caller, "MAKE_INCONSISTENT");
                if (compile == "throws") throw new InvalidOperationException("The compiler is busy.");
            };
            var text = Fails("tia_add_call", new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_Callee", ["parameters"] = new JsonObject { ["Nope"] = "TRUE" } });
            Assert.Contains(compile == "throws" ? "The compiler is busy." : compile == "has errors" && different ? "it does not compile" : "has no", text);
            if (different)
            {
                Assert.EndsWith("TIA Portal compiled 'ZZ_Caller' so that it could be read. That can have updated its calls to the blocks it uses; the bridge itself changed nothing. The app does not mark this: to see it, open 'ZZ_Caller' in TIA Portal and look at the calls.", text);
                Assert.DoesNotContain("nothing else", text);
                NeverClaimsNothing(text);
            }
            else Assert.EndsWith("TIA Portal compiled 'ZZ_Caller' so that it could be read; nothing else was changed.", text);
        }

        [Fact]
        public void The_bookkeeping_of_failures_is_let_go_with_the_exception()
        {
            // what a failure changed is kept per exception: 500 of them must not stay (reviewer, 2026-12-14)
            var kept = KeepFailures(500);
            for (var i = 0; i < 5 && kept.Any(k => k.IsAlive); i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            Assert.InRange(kept.Count(k => k.IsAlive), 0, 2);   // the thread's last one may still be referenced
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static List<WeakReference> KeepFailures(int count)
        {
            var kept = new List<WeakReference>();
            for (var i = 0; i < count; i++)
                using (WhatChanged.Watch())
                {
                    WhatChanged.Asked("Import");
                    WhatChanged.Object("ZZ_" + i, null);
                    try { try { throw new InvalidOperationException("no " + i); } catch (Exception e) when (WhatChanged.Keep(e)) { } }
                    catch (Exception e)
                    {
                        Assert.Contains("check 'ZZ_" + i + "'", WhatChanged.Say(e));
                        kept.Add(new WeakReference(WhatChanged.KeptFor(e)));
                        kept.Add(new WeakReference(e));
                    }
                }
            return kept;
        }

        // ------------------------------------------------------------- a backup before every replace and delete

        /// <summary>The tools that change the project but never replace or delete code or tags. A new tool goes here or gets a case below.</summary>
        static readonly string[] ReplacesNothing =
        {
            "tia_create_project", "tia_open_project", "tia_save_project", "tia_close_project", "tia_add_device", "tia_add_module", "tia_compile",
            "tia_delete_folder",            // only an empty one
            "tia_copy_block", "tia_create_block",   // refuse a name that exists (below)
            "tia_set_network",              // keeps the old values in a file first (NetworkSettingsTests)
            "tia_set_io_system",            // the same (IoSystemsTests)
            "tia_set_port",                 // the same (PortSettingsTests)
            "tia_discard_pending_change",   // drops a proposal, not the block
        };

        [Fact]
        public void Every_replace_and_every_delete_is_backed_up_first()
        {
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_Fc") });
            Ok("tia_write_source", new JsonObject { ["source"] = Udt("Int") });
            Ok("tia_write_source", new JsonObject { ["source"] = Db("Int") });
            CalleeAndCaller();
            Ok("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"ZZ_Inst\"\nVERSION : 0.1\n\"ZZ_Callee\"\nBEGIN\nEND_DATA_BLOCK\n" });
            Ok("tia_write_tags", Tags(Tag("ZZ_1", "%M1.0")));
            string Export(string kind, string name) => JsonNode.Parse(Call("tia_export_xml", new JsonObject { ["kind"] = kind, ["name"] = name }).text)!["content"]!.GetValue<string>();
            string fc = Export("block", "ZZ_Fc"), udt = Export("type", "ZZ_Udt"), caller = Export("block", "ZZ_Caller"), table = Export("tagtable", "ZZ_Tags");
            JsonObject Import(string kind, string xml) => new JsonObject { ["kind"] = kind, ["xml"] = xml };
            JsonObject Restore(string name) => new JsonObject { ["id"] = Backups.List("Line1", "PLC_1", name).First().Id };
            JsonObject Name(string name) => new JsonObject { ["name"] = name };

            // in this order: each case finds its object there, and a restore finds the backup an earlier case made
            var cases = new (string target, string tool, Func<JsonObject> args)[]
            {
                ("ZZ_Fc", "tia_write_source", () => new JsonObject { ["source"] = Fc("ZZ_Fc", ";") }),
                ("ZZ_Fc", "tia_edit_source", () => new JsonObject { ["name"] = "ZZ_Fc", ["edits"] = new JsonArray(new JsonObject { ["old_text"] = "BEGIN", ["new_text"] = "BEGIN\n// edited" }) }),
                ("ZZ_Udt", "tia_write_source", () => new JsonObject { ["source"] = Udt("Real") }),
                ("ZZ_Db", "tia_write_source", () => new JsonObject { ["source"] = Db("Real") }),
                ("ZZ_Fc", "tia_import_xml", () => Import("block", fc)),
                ("ZZ_Udt", "tia_import_xml", () => Import("type", udt)),
                ("ZZ_Tags", "tia_import_xml", () => Import("tagtable", table.Replace("%M1.0", "%M2.0"))),
                ("ZZ_Caller", "tia_import_xml", () => Import("block", caller)),
                ("ZZ_Fc", "tia_restore_backup", () => Restore("ZZ_Fc")),
                ("ZZ_Udt", "tia_restore_backup", () => Restore("ZZ_Udt")),
                ("ZZ_Tags", "tia_restore_backup", () => Restore("ZZ_Tags")),
                ("ZZ_Tags", "tia_write_tags", () => Tags(Tag("ZZ_1", "%M3.0"))),
                ("ZZ_Caller", "tia_add_call", () => new JsonObject { ["block"] = "ZZ_Caller", ["call"] = "ZZ_Callee", ["instance"] = "ZZ_Inst" }),
                ("ZZ_Caller", "tia_edit_networks", () => new JsonObject { ["name"] = "ZZ_Caller", ["edits"] = new JsonArray(new JsonObject { ["action"] = "insert_after", ["network"] = 1, ["xml"] = Regex.Match(caller, "<SW.Blocks.CompileUnit.*?</SW.Blocks.CompileUnit>", RegexOptions.Singleline).Value }) }),
                ("ZZ_Tags", "tia_delete_tag_table", () => new JsonObject { ["table"] = "ZZ_Tags" }),
                ("ZZ_Caller", "tia_delete_block", () => Name("ZZ_Caller")),
                ("ZZ_Db", "tia_delete_block", () => Name("ZZ_Db")),
                ("ZZ_Udt", "tia_delete_block", () => Name("ZZ_Udt")),
                ("ZZ_Fc", "tia_delete_block", () => Name("ZZ_Fc")),
            };
            var changing = ToolCatalog.Build(session, readOnly: false).Where(t => t.Writes).Select(t => t.Name).ToList();
            Assert.Equal(new string[0], changing.Except(cases.Select(c => c.tool)).Except(ReplacesNothing).Except(new[] { "tia_apply_pending_change" }));
            Assert.Contains("already exists", Fails("tia_copy_block", new JsonObject { ["source"] = "ZZ_Fc", ["new_name"] = "ZZ_Caller" }));
            Assert.Contains("already exists", Fails("tia_create_block", new JsonObject { ["name"] = "ZZ_Caller", ["type"] = "FC", ["language"] = "LAD" }));

            foreach (var (target, tool, args) in cases)
            {
                var what = tool + " of " + target;
                string State()
                {
                    var found = PlcOps.FindBlockOrType(session.ResolvePlc(null), target);
                    return found != null ? Late.TryGet(found.Item, "ModifiedDate") + PlcOps.StampOf(found) : Call("tia_list_tags", new JsonObject { ["table"] = target }).text;
                }
                int Saved() => Backups.List("Line1", "PLC_1", target).Count;
                var root = Backups.Root;
                var arguments = args();
                var waiting = Staged(tool, (JsonObject)arguments.DeepClone());
                try
                {
                    // no backup can be written: nothing may reach TIA Portal, directly or when the waiting change is applied
                    var state = State();
                    var asked = new List<string>();
                    Siemens.Engineering.FakeHooks.Changing = w => { if (w == "import" || w == "generate" || w == "delete " + target) asked.Add(w); };
                    Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = (t, a) => asked.Add("address");
                    if (tool != "tia_restore_backup")   // a restore reads its backup from there: the next part covers it
                    {
                        Backups.Root = Path.Combine(workDir, "a-file");
                        File.WriteAllText(Backups.Root, "");
                        Fails(tool, (JsonObject)arguments.DeepClone());
                        Fails("tia_apply_pending_change", new JsonObject { ["id"] = waiting.Id });
                        Assert.True(asked.Count == 0, what + " without a backup asked TIA Portal to: " + string.Join(", ", asked));
                        Assert.Equal(state, State());
                        Backups.Root = root;
                        waiting = Staged(tool, (JsonObject)arguments.DeepClone());
                    }

                    // and with one: it is on disk before the first change
                    var before = Saved();
                    int? atFirstChange = null;
                    Siemens.Engineering.FakeHooks.Changing = w => { if (w == "import" || w == "generate" || w == "delete " + target) atFirstChange = atFirstChange ?? Saved(); };
                    Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = (t, a) => atFirstChange = atFirstChange ?? Saved();
                    Ok("tia_apply_pending_change", new JsonObject { ["id"] = waiting.Id });
                    Assert.True(atFirstChange != null, what + ": no change was seen");
                    Assert.True(atFirstChange == before + 1, what + " changed TIA Portal before it was backed up");
                }
                finally
                {
                    Backups.Root = root;
                    Siemens.Engineering.FakeHooks.Changing = null;
                    Siemens.Engineering.SW.Tags.PlcTag.SettingAddress = null;
                }
            }
        }

        static string Udt(string type) => "TYPE \"ZZ_Udt\"\nVERSION : 0.1\nSTRUCT\n  a : " + type + ";\nEND_STRUCT;\nEND_TYPE\n";
        static string Db(string type) => "DATA_BLOCK \"ZZ_Db\"\nVERSION : 0.1\nVAR\n  a : " + type + ";\nEND_VAR\nBEGIN\nEND_DATA_BLOCK\n";

        // ------------------------------------------------------------- two at once

        [Fact]
        public void A_tool_call_and_the_apps_Apply_failing_at_once_each_name_their_own_block()
        {
            Ok("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_Tool") + Fc("ZZ_App") });
            var changed = PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_Tool")!.Item;
            for (var round = 1; round <= 10; round++)
            {
                var item = Staged("tia_delete_block", new JsonObject { ["name"] = "ZZ_App" });
                var at = DateTime.Now.AddMinutes(round);
                using (var both = new System.Threading.Barrier(2))
                {
                    // both are inside TIA Portal's Delete at the same time; only the tool's block changes before its error
                    Siemens.Engineering.FakeHooks.Changing = what =>
                    {
                        if (!both.SignalAndWait(TimeSpan.FromSeconds(20))) throw new TimeoutException("the other one did not come");
                        if (what == "delete ZZ_Tool") changed.GetType().GetProperty("ModifiedDate")!.SetValue(changed, at);
                        throw new InvalidOperationException(what + " failed");
                    };
                    var app = Task.Run(() => Assert.ThrowsAny<Exception>(() => Staging.Apply(session, item)));
                    var tool = Fails("tia_delete_block", new JsonObject { ["name"] = "ZZ_Tool" });
                    var shown = WhatChanged.Say(app.Result);                                   // said on the thread whose own last call was the tool's
                    Siemens.Engineering.FakeHooks.Changing = null;
                    Assert.StartsWith("delete ZZ_Tool failed. " + May + "'ZZ_Tool' in TIA Portal", tool);
                    Assert.DoesNotContain("ZZ_App", tool);
                    Assert.Equal("delete ZZ_App failed. 'ZZ_App' was not changed (checked after the failure).", shown);
                    Assert.Equal(shown, Staging.Find(item.Id).Result);
                }
            }
        }

        // ------------------------------------------------------------- the list of methods

        [Fact]
        public void An_unlisted_method_counts_as_a_change()
        {
            using (WhatChanged.Watch()) { WhatChanged.Asked("Export"); WhatChanged.Asked("Find"); }
            Assert.Equal("Stopped. Nothing was changed.", WhatChanged.Say(new InvalidOperationException("Stopped")));
            using (WhatChanged.Watch()) WhatChanged.Asked("SomethingNew");
            Assert.StartsWith("Stopped. " + May + "the project in TIA Portal", WhatChanged.Say(new InvalidOperationException("Stopped")));
        }

        [Fact]
        public void Every_Openness_method_the_bridge_calls_is_listed_as_a_read_or_a_change()
        {
            var names = new SortedSet<string>(StringComparer.Ordinal);
            var computed = new List<string>();
            foreach (var file in Directory.GetFiles(Path.Combine(Repository(), "src", "TiaMcpBridge"), "*.cs", SearchOption.AllDirectories))
            {
                if (Regex.IsMatch(file, @"[\\/](bin|obj)[\\/]") || Path.GetFileName(file) == "Late.cs") continue;
                var text = File.ReadAllText(file);
                foreach (Match m in Regex.Matches(text, @"\bLate\.(Call|CallGeneric|CallStatic)\("))
                {
                    var method = Arguments(text, m.Index + m.Length)[1];
                    var literal = Regex.Match(method, "^\"(\\w+)\"$");
                    if (literal.Success) names.Add(literal.Groups[1].Value);
                    else computed.Add(Path.GetFileName(file) + ": " + method);
                }
            }
            Assert.True(names.Count >= 10, "only found: " + string.Join(", ", names));        // the search itself works
            Assert.Contains("Import", names);
            Assert.Contains("Delete", names);
            var unknown = names.Where(n => !WhatChanged.IsListed(n)).ToList();
            Assert.True(unknown.Count == 0, "Add to WhatChanged's list of reads or of changes: " + string.Join(", ", unknown));
            // a name worked out at run time cannot be checked here; the known ones are Open / OpenWithUpgrade
            Assert.All(computed, c => Assert.Equal("ProjectLogon.cs: method", c));
            Assert.True(WhatChanged.IsListed("Open") && WhatChanged.IsListed("OpenWithUpgrade"));
        }

        /// <summary>The arguments of a call, split at its own commas (not those in nested calls or strings).</summary>
        static List<string> Arguments(string text, int start)
        {
            var parts = new List<string>();
            int depth = 0, from = start;
            var quoted = false;
            for (var i = start; i < text.Length; i++)
            {
                var c = text[i];
                if (quoted) { if (c == '\\') i++; else if (c == '"') quoted = false; continue; }
                if (c == '"') quoted = true;
                else if (c == '(' || c == '[' || c == '{') depth++;
                else if (depth > 0 && (c == ')' || c == ']' || c == '}')) depth--;
                else if (depth == 0 && (c == ',' || c == ')'))
                {
                    parts.Add(text.Substring(from, i - from).Trim());
                    from = i + 1;
                    if (c == ')') break;
                }
            }
            return parts;
        }

        static string Repository()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "build.ps1"))) return dir.FullName;
            throw new DirectoryNotFoundException("The repository was not found above " + AppContext.BaseDirectory);
        }
    }
}
