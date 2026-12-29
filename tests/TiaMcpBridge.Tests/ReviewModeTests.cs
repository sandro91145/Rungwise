using System.Collections.Generic;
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
    /// <summary>Review mode: Claude's changes wait as pending changes until the user applies them.</summary>
    public class ReviewModeTests : IDisposable
    {
        readonly string workDir;
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        const string Pump = "FUNCTION_BLOCK \"Pump\"\nVERSION : 0.1\nVAR_INPUT Start : Bool; END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n";

        public ReviewModeTests()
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
            Staging.Forced = true;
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
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = server.HandleLine(request.ToJsonString())!["result"]!;
            var text = result["content"]![0]!["text"]!.GetValue<string>();
            Assert.False(result["isError"]!.GetValue<bool>(), tool + " failed: " + text);
            return text.TrimStart().StartsWith("{") ? JsonNode.Parse(text) : JsonValue.Create(text);
        }

        bool BlockExists(string name) => PlcOps.FindBlockOrType(session.ResolvePlc(null), name) != null;

        [Fact]
        public void Twenty_changes_whose_files_are_gone_are_listed_fast_named_broken_and_refused()
        {
            // reviewer, 2026-12-14: reading a missing payload retried for 0.5 s; 20 of them must not cost 10 s
            for (var i = 0; i < 20; i++)
                Call("tia_write_source", new JsonObject { ["source"] = Pump.Replace("\"Pump\"", "\"Pump" + i + "\"") });
            var items = Staging.List(pendingOnly: true);
            Assert.Equal(20, items.Count);
            foreach (var item in items) File.Delete(item.PayloadPath);                           // deleted by hand

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var listed = Call("tia_pending_changes", new JsonObject())!;
            var again = Staging.List(pendingOnly: true);
            Assert.Equal("", Staging.Payload(again[0]));
            watch.Stop();
            Assert.True(watch.ElapsedMilliseconds < 2000, "listing 20 broken changes took " + watch.ElapsedMilliseconds + " ms");
            Assert.Equal(20, listed["pending"]!.GetValue<int>());
            foreach (var change in listed["changes"]!.AsArray())
                Assert.StartsWith("broken: the file of this change (", change!["result"]!.GetValue<string>());

            var why = ErrorOf("tia_apply_pending_change", new JsonObject { ["id"] = items[0].Id });
            Assert.Contains("is broken: the file of this change", why);
            Assert.Contains("Nothing was changed in TIA Portal; discard it.", why);
            Assert.False(BlockExists("Pump0"));
            Assert.Contains("discarded", Call("tia_discard_pending_change", new JsonObject { ["id"] = items[0].Id })!.ToJsonString());
        }

        string ErrorOf(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = server.HandleLine(request.ToJsonString())!["result"]!;
            Assert.True(result["isError"]!.GetValue<bool>(), tool + " did not fail");
            return result["content"]![0]!["text"]!.GetValue<string>();
        }

        static string Fc(string name, int number) =>
            "<Document><SW.Blocks.FC><AttributeList><AutoNumber>true</AutoNumber><Name>" + name + "</Name><Number>" + number +
            "</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.FC></Document>";

        [Theory]   // the whole run, 2026-12-10: a tag with an empty name and address was staged
        [InlineData("{\"name\":\"\",\"address\":\"\"}", "tag 2 has no name")]
        [InlineData("{\"name\":\"ZZ_NoType\",\"address\":\"%M10.0\"}", "'data_type' is required")]
        [InlineData("{\"name\":\"ZZ_NoAddress\",\"data_type\":\"Bool\",\"address\":\"\"}", "needs an address")]
        [InlineData("{\"name\":\"ZZ_NoAddressUdt\",\"data_type\":\"\\\"ZZ_Udt\\\"\"}", "needs an address")]
        public void A_tag_without_a_name_type_or_address_is_refused_not_staged(string tag, string hint)
        {
            var tags = new JsonArray(new JsonObject { ["name"] = "ZZ_Fine", ["data_type"] = "Bool", ["address"] = "%M999.0" }, JsonNode.Parse(tag));
            var text = ErrorOf("tia_write_tags", new JsonObject { ["table"] = "ZZ_Test", ["tags"] = tags });
            Assert.Contains("Nothing was written", text);
            Assert.Contains(hint, text);
            Assert.Empty(Staging.List(pendingOnly: true));
        }

#if NETFRAMEWORK
        [Fact]
        public void Read_only_the_apps_compare_of_every_kind_of_pending_change_changes_nothing()
        {
            // reviewer, 2026-12-10: read-only says "double-click compares one with TIA Portal"; the compare must only read
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            Staging.Apply(session, Assert.Single(Staging.List(pendingOnly: true)));                    // Pump exists
            Call("tia_write_source", new JsonObject { ["source"] = Pump.Replace("Start : Bool;", "Start : Bool; Stop : Bool;") });
            Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Test", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_Flag", ["data_type"] = "Bool", ["address"] = "%M999.0" }) });
            Call("tia_delete_block", new JsonObject { ["name"] = "Pump" });
            var pending = Staging.List(pendingOnly: true);
            Assert.Equal(new[] { Staging.Kinds.Delete, Staging.Kinds.Source, Staging.Kinds.Tags }, pending.Select(i => i.Kind).OrderBy(k => k));
            var plc = session.ResolvePlc(null);
            string State() => PlcOps.ExportXml(PlcOps.RequireBlockOrType(plc, "Pump").Item, withDefaults: false) + "|" +
                              string.Join(",", PlcOps.AllTagTables(plc).Select(t => Late.Get(t.item, "Name"))) + "|" +
                              (Directory.Exists(Backups.Root) ? Directory.GetFiles(Backups.Root, "*", SearchOption.AllDirectories).Length : 0);
            var before = State();

            Switches.ReadOnly = true;
            Switches.ReadOnlyBecause = "--read-only";
            try
            {
                foreach (var item in pending)
                {
                    var preview = App.PendingPreview.Build(session, item);
                    Assert.Null(preview.Error);
                    Assert.StartsWith("The bridge is read-only (--read-only): pending changes are not applied.", Assert.Throws<UserError>(() => Staging.Apply(session, item)).Message);
                }
            }
            finally { Switches.ReadOnly = false; Switches.ReadOnlyBecause = null; }

            Assert.Equal(before, State());
            Assert.Equal(3, Staging.List(pendingOnly: true).Count);                                    // all still waiting
            Assert.DoesNotContain(PlcOps.AllTagTables(plc), t => (string)Late.Get(t.item, "Name") == "ZZ_Test");
        }
#endif

        [Fact]
        public void A_window_opened_by_a_read_only_bridge_is_read_only_whichever_way_that_was_switched_on()
        {
            // Line1, 2026-12-22: a bridge started with --read-only opened an app that applied pending changes; only TIA_MCP_READ_ONLY went along
            var variable = Environment.GetEnvironmentVariable("TIA_MCP_READ_ONLY");
            try
            {
                Environment.SetEnvironmentVariable("TIA_MCP_READ_ONLY", null);
                Assert.Equal("--app", Setup.SetupActions.WindowArguments("--app"));
                Switches.ReadOnly = true;
                Assert.Equal("--app --read-only", Setup.SetupActions.WindowArguments("--app"));
                Assert.Equal("--dashboard --read-only", Setup.SetupActions.WindowArguments("--dashboard"));
                Environment.SetEnvironmentVariable("TIA_MCP_READ_ONLY", "true");          // inherited, with its own reason
                Assert.Equal("--app", Setup.SetupActions.WindowArguments("--app"));
            }
            finally { Switches.ReadOnly = false; Environment.SetEnvironmentVariable("TIA_MCP_READ_ONLY", variable); }
        }

        [Fact]
        public void Read_only_and_review_mode_both_on_say_read_only_once()
        {
            // reviewer, 2026-12-10: both on, read-only wins and says so once (not review mode's "staged" and a read-only refusal)
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Both\" : Void\nBEGIN\nEND_FUNCTION\n" });   // staged before
            var pending = Assert.Single(Staging.List(pendingOnly: true));
            var readOnly = new McpServer(ToolCatalog.Build(session, readOnly: true), ToolCatalog.InstructionsFor(true));
            Switches.ReadOnly = true;
            Switches.ReadOnlyBecause = "the extension's setting (TIA_MCP_READ_ONLY=true)";
            try
            {
                var id = 100;
                JsonNode Raw(string method, JsonObject p) =>
                    JsonNode.Parse(readOnly.HandleLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id++, ["method"] = method, ["params"] = p }.ToJsonString())!.ToJsonString())!;
                // the instructions say read-only first
                var init = Raw("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(),
                                                              ["clientInfo"] = new JsonObject { ["name"] = "t", ["version"] = "1" } });
                Assert.StartsWith("READ-ONLY: this bridge offers only tools that read.", init["result"]!["instructions"]!.GetValue<string>());
                Assert.Equal(ToolCatalog.Instructions, ToolCatalog.InstructionsFor(false));
                // tia_status: both reported, and once that review mode has no effect
                var status = JsonNode.Parse(Raw("tools/call", new JsonObject { ["name"] = "tia_status", ["arguments"] = new JsonObject() })["result"]!["content"]![0]!["text"]!.GetValue<string>())!;
                Assert.True(status["read_only"]!.GetValue<bool>());
                Assert.True(status["review_mode"]!.GetValue<bool>());
                Assert.StartsWith("none while the bridge is read-only", status["review_mode_effect"]!.GetValue<string>());
                // a write, an apply and the app's apply: the one read-only refusal, never review mode's "staged"
                foreach (var tool in new[] { "tia_write_source", "tia_apply_pending_change" })
                {
                    var message = Raw("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = new JsonObject { ["id"] = pending.Id } })["error"]!["message"]!.GetValue<string>();
                    Assert.Contains("is not offered: the bridge is read-only (the extension's setting (TIA_MCP_READ_ONLY=true))", message);
                    Assert.DoesNotContain("eview", message);
                    Assert.Contains(Switches.HowToSwitchReadOnlyOff, message);
                }
                var compile = Raw("tools/call", new JsonObject { ["name"] = "tia_compile", ["arguments"] = new JsonObject() })["error"]!["message"]!.GetValue<string>();
                Assert.Contains("tia_compile is not offered: the bridge is read-only (the extension's setting (TIA_MCP_READ_ONLY=true))", compile);
                Assert.Contains("compile in TIA Portal", compile);
                Assert.Contains(Switches.HowToSwitchReadOnlyOff, compile);
                var app = Assert.Throws<UserError>(() => Staging.Apply(session, pending)).Message;
                Assert.StartsWith("The bridge is read-only (the extension's setting (TIA_MCP_READ_ONLY=true)): pending changes are not applied.", app);
                Assert.DoesNotContain("eview", app);
                Assert.Contains(Switches.HowToSwitchReadOnlyOff, app);
                Assert.Equal(Staging.States.Pending, Assert.Single(Staging.List(pendingOnly: true)).Status);   // still waiting, nothing applied
            }
            finally { Switches.ReadOnly = false; Switches.ReadOnlyBecause = null; }
            // review mode alone: no such note
            Assert.Null(JsonNode.Parse(Call("tia_status", new JsonObject()).ToJsonString())!["review_mode_effect"]);
        }

        [Fact]
        public void An_imported_block_may_not_take_a_number_that_is_in_use()
        {
            // seen on V20: XML with FB 48 (AutoNumber true) became a second FB 48 next to ZZ_MI_LadCaller, also after saving
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fc("First", 30) });
            Staging.Apply(session, Staging.List(pendingOnly: true).Single());

            var taken = ErrorOf("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fc("Second", 30) });
            Assert.Contains("FC 30 is already 'First'", taken);
            Assert.Contains("to 31 (the next free one)", taken);
            Assert.Empty(Staging.List(pendingOnly: true));

            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fc("Third", 31) });             // free: staged
            var waiting = ErrorOf("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fc("Fourth", 31) });
            Assert.Contains("FC 31 is already taken by a new block that waits as a pending change", waiting);
            Assert.Contains("to 32", waiting);

            Staging.Apply(session, Staging.List(pendingOnly: true).Single());                                   // does not find itself
            Assert.True(BlockExists("Third"));
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Fc("First", 30) });             // replacing keeps its number
        }

        [Fact]
        public void Write_source_waits_until_it_is_applied()
        {
            var answer = Call("tia_write_source", new JsonObject { ["source"] = Pump });
            Assert.True(answer!["staged"]!.GetValue<bool>());
            Assert.False(BlockExists("Pump"));                                  // TIA Portal is not touched
            Assert.Empty(ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue));

            var pending = Assert.Single(Staging.List(pendingOnly: true));
            Assert.Equal(new[] { "Pump" }, pending.Targets);
            Assert.Contains("(new)", pending.Summary);
            Assert.Equal(Pump, Staging.Payload(pending));

            var listed = Call("tia_pending_changes", new JsonObject());
            Assert.Equal(1, listed!["pending"]!.GetValue<int>());
            Assert.True(listed["review_mode"]!.GetValue<bool>());

            Staging.Apply(session, pending);                                    // the user applies it in the app
            Assert.True(BlockExists("Pump"));
            Assert.Equal(Staging.States.Applied, Staging.Find(pending.Id).Status);
            Assert.Equal("created", ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue).Single().Kind);
        }

        [Fact]
        public void An_applied_source_is_compiled_and_gets_the_number_asked_for_as_without_review()
        {
            Call("tia_write_source", new JsonObject { ["source"] = Pump, ["number"] = 77 });
            var pending = Assert.Single(Staging.List(pendingOnly: true));
            Assert.Equal(77, pending.Number);

            var applied = Assert.IsType<Dictionary<string, object>>(Staging.Apply(session, pending));
            Assert.True(applied.ContainsKey("compile"));                      // before: never compiled, so a call into it failed
            Assert.Equal(77, Late.TryGet(PlcOps.FindBlockOrType(session.ResolvePlc(null), "Pump").Item, "Number"));

            // compile=false is kept as well
            Call("tia_write_source", new JsonObject { ["source"] = Pump.Replace("\"Pump\"", "\"Pump2\""), ["compile"] = false });
            var second = Assert.IsType<Dictionary<string, object>>(Staging.Apply(session, Staging.List(pendingOnly: true).Single()));
            Assert.False(second.ContainsKey("compile"));
        }

        [Fact]
        public void A_read_only_bridge_app_or_dashboard_applies_no_pending_change()
        {
            // reviewer, 2026-12-10: the owner reviews with the extension's read-only setting on; the app opened by that bridge
            // inherits it and could still apply what was staged before
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            var pending = Assert.Single(Staging.List(pendingOnly: true));
            Switches.ReadOnly = true;
            Switches.ReadOnlyBecause = "the extension's setting (TIA_MCP_READ_ONLY=true)";
            try
            {
                var refused = Assert.Throws<UserError>(() => Staging.Apply(session, pending));
                Assert.Contains("read-only (the extension's setting", refused.Message);
                Assert.Contains("Nothing was changed in TIA Portal", refused.Message);
                Assert.Equal(Staging.States.Pending, Staging.Find(pending.Id).Status);          // still waiting, not failed
                Assert.Null(PlcOps.FindBlockOrType(session.ResolvePlc(null), "Pump"));
                // reviewer, 2026-12-10 (two bridges, one read-only): the read-only one shows the other's change and says its own mode
                var listed = Call("tia_pending_changes", new JsonObject())!;
                Assert.Equal(1, listed["pending"]!.GetValue<int>());
                Assert.Equal(pending.Id, listed["changes"]![0]!["id"]!.GetValue<string>());
                var status = Call("tia_status", new JsonObject())!;
                Assert.True(status["read_only"]!.GetValue<bool>());
                Assert.Contains("the extension's setting", status["read_only_because"]!.GetValue<string>());
            }
            finally { Switches.ReadOnly = false; Switches.ReadOnlyBecause = null; }
            Assert.False(Call("tia_status", new JsonObject())!["read_only"]!.GetValue<bool>());   // the writing bridge
            Staging.Apply(session, pending);                                                   // read-only off: applied
            Assert.NotNull(PlcOps.FindBlockOrType(session.ResolvePlc(null), "Pump"));
        }

        [Fact]
        public void An_applied_data_type_that_fails_to_compile_is_named_and_not_reported_clean()
        {
            // reviewer, 2026-12-10: the same as without review, when the change is applied
            Siemens.Engineering.FakeHooks.TypeCompileError = name => name == "ZZ_UDT_M" ? "Element \"Running\": data type not valid." : null;
            try
            {
                Call("tia_write_source", new JsonObject { ["source"] =
                    "TYPE \"ZZ_UDT_M\"\nVERSION : 0.1\n   STRUCT\n      Running : Bool;\n   END_STRUCT;\nEND_TYPE\n\n" +
                    "FUNCTION_BLOCK \"ZZ_UseM\"\nVERSION : 0.1\n   VAR_IN_OUT\n      M : \"ZZ_UDT_M\";\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n" });
                var pending = Assert.Single(Staging.List(pendingOnly: true));

                var applied = Assert.IsType<Dictionary<string, object>>(Staging.Apply(session, pending));
                var compile = Assert.IsType<Dictionary<string, object>>(applied["compile"]);
                Assert.Equal("blocks ZZ_UDT_M, ZZ_UseM", compile["scope"]);                       // the FB after it was compiled too
                Assert.Equal("Error", compile["state"]);
                Assert.Contains("data type not valid", System.Text.Json.JsonSerializer.Serialize(compile["messages"]));

                var listed = Staging.Find(pending.Id);
                Assert.Contains("compile: Error, 1 errors", listed.Result);                        // what the app and tia_pending_changes show
            }
            finally { Siemens.Engineering.FakeHooks.TypeCompileError = null; }
        }

        [Fact]
        public void A_folder_whose_blocks_wait_to_be_deleted_can_be_deleted_after_them()
        {
            Staging.Forced = false;
            Call("tia_write_source", new JsonObject { ["source"] = Pump, ["folder"] = "ZZ_FolderProbe" });
            Staging.Forced = true;
            Call("tia_delete_block", new JsonObject { ["name"] = "Pump" });

            // was refused as "not empty" although the only block in it already waited to be deleted
            var folder = Call("tia_delete_folder", new JsonObject { ["folder"] = "ZZ_FolderProbe" })!;
            Assert.True(folder["staged"]!.GetValue<bool>());
            Assert.Contains("after the pending deletes of Pump", folder["pending_change"]!["summary"]!.GetValue<string>());

            // applied out of order, the folder says what to apply first; Apply all goes in time order
            var folderChange = Staging.List(pendingOnly: true).Single(i => i.XmlKind == "folder");
            var refused = Assert.Throws<UserError>(() => Staging.Apply(session, folderChange));
            Assert.Contains("Pump, which waits to be deleted", refused.Message);
            Staging.Apply(session, Staging.List(pendingOnly: true).Single());                         // the block delete
            folderChange.Status = Staging.States.Pending;                                              // tried again, as the app does
            Staging.Apply(session, folderChange);
            Assert.False(BlockExists("Pump"));
            Staging.Forced = false;
            var list = Call("tia_list_blocks", new JsonObject())!.ToJsonString();
            Assert.DoesNotContain("ZZ_FolderProbe", list);
        }

        [Fact]
        public void Tags_and_delete_are_staged_too()
        {
            Staging.Forced = false;
            Call("tia_write_source", new JsonObject { ["source"] = Pump, ["compile"] = false });
            Staging.Forced = true;

            Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Test", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_Flag", ["data_type"] = "Bool", ["address"] = "%M999.0" }) });
            Call("tia_delete_block", new JsonObject { ["name"] = "Pump" });
            Assert.True(BlockExists("Pump"));                                   // not deleted yet

            var pending = Staging.List(pendingOnly: true);
            Assert.Equal(new[] { Staging.Kinds.Tags, Staging.Kinds.Delete }, pending.Select(p => p.Kind));
            foreach (var p in pending) Staging.Apply(session, p);
            Assert.False(BlockExists("Pump"));
            Assert.Empty(Staging.List(pendingOnly: true));
        }

        [Fact]
        public void An_imported_block_replaces_the_existing_one_in_its_folder()
        {
            Staging.Forced = false;
            var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "AlarmsContainer.xml"));
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml, ["folder"] = "Machine" });
            Staging.Forced = true;
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml });   // no folder given
            Staging.Apply(session, Staging.List(pendingOnly: true).Single());
            var plc = session.ResolvePlc(null);
            Assert.Single(PlcOps.AllBlocks(plc), b => Late.Str(b.item, "Name") == "AlarmsContainer");
            Assert.Equal("Machine", PlcOps.FindBlockOrType(plc, "AlarmsContainer").Folder);
        }

        [Fact]
        public void Discarded_changes_are_never_applied()
        {
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            var pending = Staging.List(pendingOnly: true).Single();
            Staging.Discard(pending);
            Assert.Empty(Staging.List(pendingOnly: true));
            Assert.Throws<UserError>(() => Staging.Apply(session, Staging.Find(pending.Id)));
            Assert.False(BlockExists("Pump"));
        }

        [Fact]
        public void A_failing_change_reports_its_error()
        {
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            var pending = Staging.List(pendingOnly: true).Single();
            File.WriteAllText(pending.PayloadPath, "FUNCTION_BLOCK \"Pump\"\nSYNTAX ERROR\nEND_FUNCTION_BLOCK");
            Assert.ThrowsAny<Exception>(() => Staging.Apply(session, pending));
            var failed = Staging.Find(pending.Id);
            Assert.Equal(Staging.States.Failed, failed.Status);
            Assert.Contains("syntax error", failed.Result);                                     // TIA Portal's own message, not only ours
        }

        [Fact]
        public void A_change_that_uses_a_new_block_waits_for_it()
        {
            Call("tia_write_source", new JsonObject { ["source"] = Pump });                       // creates Pump
            var caller = "<Document><SW.Blocks.FC><AttributeList><Name>Caller</Name><Number>8</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList>" +
                         "<CallInfo Name=\"Pump\" BlockType=\"FB\"><Instance><Component Name=\"Pump_DB\" /></Instance></CallInfo></SW.Blocks.FC></Document>";
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = caller });
            var pending = Staging.List(pendingOnly: true);
            var pump = pending.Single(i => i.Targets.Contains("Pump"));
            var call = pending.Single(i => i.Targets.Contains("Caller"));
            Assert.Contains("needs " + pump.Id, call.Summary);

            var refused = Assert.Throws<UserError>(() => Staging.Apply(session, call));         // Pump does not exist yet
            Assert.Contains(pump.Id, refused.Message);
            Assert.False(BlockExists("Caller"));
            Assert.Equal(Staging.States.Pending, Staging.Find(call.Id).Status);                  // still waiting, not failed

            Staging.Apply(session, pump);
            Staging.Apply(session, Staging.Find(call.Id));
            Assert.True(BlockExists("Caller"));
        }

        static string CallerXml(string name, int number, string callee) =>
            "<Document><SW.Blocks.FC><AttributeList><Name>" + name + "</Name><Number>" + number + "</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList>" +
            "<CallInfo Name=\"" + callee + "\" BlockType=\"FB\"><Instance><Component Name=\"" + callee + "_DB\" /></Instance></CallInfo></SW.Blocks.FC></Document>";

        static string FbSource(string name) => "FUNCTION_BLOCK \"" + name + "\"\nVERSION : 0.1\nVAR_INPUT Start : Bool; END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n";

        [Fact]
        public void Apply_all_with_forty_changes_of_every_kind()
        {
            // the backlog's "review mode at scale": what the app's Apply all does (InApplyOrder, then Apply each, going on after a failure)
            Staging.Forced = false;
            for (var i = 1; i <= 5; i++) Call("tia_write_source", new JsonObject { ["source"] = FbSource("Old" + i), ["folder"] = "ZZ_Old", ["compile"] = false });
            Staging.Forced = true;

            // callers first, then the FBs they call: Apply all must turn the order round
            for (var i = 1; i <= 10; i++) Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = CallerXml("Caller" + i, 100 + i, "Fb" + i) });
            for (var i = 1; i <= 10; i++) Call("tia_write_source", new JsonObject { ["source"] = FbSource("Fb" + i), ["compile"] = false });
            for (var i = 1; i <= 10; i++)
                Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_T" + i, ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_tag" + i, ["data_type"] = "Bool", ["address"] = "%M" + (900 + i) + ".0" }) });
            for (var i = 1; i <= 5; i++) Call("tia_delete_block", new JsonObject { ["name"] = "Old" + i });
            Call("tia_delete_folder", new JsonObject { ["folder"] = "ZZ_Old" });
            Call("tia_write_source", new JsonObject { ["source"] = FbSource("Bad"), ["compile"] = false });        // fails below
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = CallerXml("BadCaller", 200, "Bad") });
            Call("tia_write_source", new JsonObject { ["source"] = FbSource("Late"), ["compile"] = false });       // discarded below

            var pending = Staging.List(pendingOnly: true);
            Assert.Equal(39, pending.Count);
            var bad = pending.Single(i => i.Targets.Contains("Bad"));
            File.WriteAllText(bad.PayloadPath, "FUNCTION_BLOCK \"Bad\"\nSYNTAX ERROR\nEND_FUNCTION_BLOCK");
            Staging.Discard(pending.Single(i => i.Targets.Contains("Late")));

            // the app's question before Apply all stays a readable size (it listed all 38 with their whole summaries)
            var question = Staging.ApplyAllQuestion(Staging.InApplyOrder(Staging.List(pendingOnly: true)));
            var lines = question.Split('\n');
            Assert.StartsWith("Apply all 38 pending changes", lines[0]);
            Assert.Equal(17, lines.Length);                                                             // question, blank, 14 changes, "and 24 more"
            Assert.Equal("… and 24 more (all in the Pending changes list)", lines.Last());
            Assert.All(lines, l => Assert.True(l.Length <= 112, l));

            // ordering reads each staged file a fixed number of times, not again in every round. Counted, not timed: the clock showed how busy
            // the disk was (0.2 s alone, 1.5 s beside the other suite, 2026-12-24)
            var before = Staging.FilesRead;
            var order = Staging.InApplyOrder(Staging.List(pendingOnly: true));
            var read = Staging.FilesRead - before;
            Assert.Equal(38, order.Count);
            for (var i = 1; i <= 10; i++)
                Assert.True(order.FindIndex(o => o.Targets.Contains("Fb" + i)) < order.FindIndex(o => o.Targets.Contains("Caller" + i)), "Fb" + i + " before Caller" + i);
            Assert.True(order.FindIndex(o => o.XmlKind == "folder") > order.FindLastIndex(o => o.Kind == Staging.Kinds.Delete && o.XmlKind != "folder"));

            var failed = new List<string>();
            foreach (var item in order)
                try { Staging.Apply(session, item); }
                catch (Exception e) { failed.Add(string.Join(",", item.Targets) + ": " + e.Message); }

            Assert.Equal(2, failed.Count);                                                              // Bad, and the caller that needs it
            Assert.Equal(Staging.States.Failed, Staging.Find(bad.Id).Status);
            Assert.Equal(Staging.States.Pending, Staging.List().Single(i => i.Targets.Contains("BadCaller")).Status);
            Assert.Equal(Staging.States.Discarded, Staging.Listed(null, null, all: true).Single(i => i.Targets.Contains("Late")).Status);
            Assert.Equal(36, Staging.Listed(null, null, all: true).Count(i => i.Status == Staging.States.Applied));
            for (var i = 1; i <= 10; i++) { Assert.True(BlockExists("Fb" + i)); Assert.True(BlockExists("Caller" + i)); }
            for (var i = 1; i <= 5; i++) Assert.False(BlockExists("Old" + i));
            Assert.False(BlockExists("Late"));

            // nothing is applied twice: a second Apply all finds only the waiting caller, and it is still refused
            foreach (var item in order.Where(o => Staging.Find(o.Id).Status == Staging.States.Applied))
                Assert.Throws<UserError>(() => Staging.Apply(session, item));
            Assert.Single(Staging.InApplyOrder(Staging.List(pendingOnly: true)));
            Assert.True(read > 0 && read <= 4 * 39, "InApplyOrder read " + read + " files for 39 changes");
        }

        [Fact]
        public void A_change_whose_new_block_failed_is_not_applied()
        {
            // Found on a real TIA Portal: Apply all goes on after a failure, and the network calling the block that the failed
            // source should have created was imported anyway.
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            var caller = "<Document><SW.Blocks.FC><AttributeList><Name>Caller</Name><Number>8</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList>" +
                         "<CallInfo Name=\"Pump\" BlockType=\"FB\"><Instance><Component Name=\"Pump_DB\" /></Instance></CallInfo></SW.Blocks.FC></Document>";
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = caller });
            var pending = Staging.List(pendingOnly: true);
            var pump = pending.Single(i => i.Targets.Contains("Pump"));
            File.WriteAllText(pump.PayloadPath, "FUNCTION_BLOCK \"Pump\"\nSYNTAX ERROR\nEND_FUNCTION_BLOCK");

            foreach (var item in Staging.InApplyOrder(pending))                                  // what Apply all does
                try { Staging.Apply(session, item); } catch (Exception) { /* the app goes on */ }

            Assert.Equal(Staging.States.Failed, Staging.Find(pump.Id).Status);
            var call = Staging.Find(pending.Single(i => i.Targets.Contains("Caller")).Id);
            Assert.Equal(Staging.States.Pending, call.Status);                                    // refused before importing, still waiting
            Assert.False(BlockExists("Caller"));
            var refused = Assert.Throws<UserError>(() => Staging.Apply(session, call));
            Assert.Contains(pump.Id, refused.Message);
            Assert.Contains("failed", refused.Message);
        }

        [Fact]
        public void A_network_edit_says_what_it_changes()
        {
            var summary = NetworkEdit.Summary("010LMT008_Call", new List<NetworkEdit.Edit> { new NetworkEdit.Edit { Action = "insert_after", Network = 34 } }, 34);
            Assert.StartsWith("010LMT008_Call: +1 network (35)", summary);
            Assert.DoesNotContain("replaces", summary);
        }

        const string Pump2 = "FUNCTION_BLOCK \"Pump\"\nVERSION : 0.2\nVAR_INPUT Start : Bool; Stop : Bool; END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n";

        /// <summary>
        /// What a bridge or app killed in the middle of an apply leaves (reviewer, 2026-12-07): its marker, no lock (the lock
        /// file goes with the process), the block already changed in TIA Portal, and the status still pending.
        /// </summary>
        Staging.Item KilledAfterTheImport()
        {
            Staging.Forced = false;
            Call("tia_write_source", new JsonObject { ["source"] = Pump });                // Pump exists before
            Staging.Forced = true;
            Call("tia_write_source", new JsonObject { ["source"] = Pump2 });               // the change waiting for review
            var item = Assert.Single(Staging.List(pendingOnly: true));
            File.WriteAllText(Path.Combine(item.Dir, item.Id + ".applying"), "started, then killed");
            Staging.Forced = false;
            Call("tia_write_source", new JsonObject { ["source"] = Pump2 });               // the import that happened
            Staging.Forced = true;
            return item;
        }

        [Fact]
        public void An_apply_killed_after_the_import_is_shown_as_interrupted_and_can_be_applied_again()
        {
            var item = KilledAfterTheImport();
            var listed = Staging.Find(item.Id);
            Assert.Equal(Staging.States.Failed, listed.Status);                        // not "pending" as if nothing had happened
            Assert.StartsWith("interrupted: an apply started", listed.Result);
            Assert.Contains("look at Pump there", listed.Result);
            var shown = Call("tia_pending_changes", new JsonObject())!["changes"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == item.Id)!;
            Assert.StartsWith("interrupted", shown["result"]!.GetValue<string>());     // listed, not hidden as old
            Assert.NotEmpty(Call("tia_list_backups", new JsonObject { ["block"] = "Pump" })!["backups"]!.AsArray());   // the backup is there

            var applied = Call("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });     // Claude, asked to: again
            Assert.NotNull(applied);
            var after = Staging.Find(item.Id);
            Assert.Equal(Staging.States.Applied, after.Status);
            Assert.StartsWith("applied again after an interrupted apply", after.Result);
            Assert.False(File.Exists(Path.Combine(item.Dir, item.Id + ".applying")));
            Assert.False(File.Exists(Path.Combine(item.Dir, item.Id + ".lock")));
            Assert.Contains("applied", ErrorOf("tia_apply_pending_change", new JsonObject { ["id"] = item.Id }));   // not a third time
        }

        [Fact]
        public void An_interrupted_change_can_be_discarded()
        {
            var item = KilledAfterTheImport();
            Call("tia_discard_pending_change", new JsonObject { ["id"] = item.Id });
            Assert.Equal(Staging.States.Discarded, Staging.Find(item.Id).Status);
            Assert.False(File.Exists(Path.Combine(item.Dir, item.Id + ".applying")));
        }

        [Fact]
        public void A_change_being_applied_in_another_process_is_not_interrupted()
        {
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            var item = Assert.Single(Staging.List(pendingOnly: true));
            File.WriteAllText(Path.Combine(item.Dir, item.Id + ".applying"), "running");
            using (new FileStream(Path.Combine(item.Dir, item.Id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None,
                                  1, FileOptions.DeleteOnClose))                    // the app applying it right now
            {
                Assert.Equal(Staging.States.Pending, Staging.Find(item.Id).Status);
                Assert.Contains("being applied", ErrorOf("tia_apply_pending_change", new JsonObject { ["id"] = item.Id }));
            }
            Assert.Equal(Staging.States.Failed, Staging.Find(item.Id).Status);       // that process went away without a status
        }

        [Fact]
        public void A_backup_cut_off_while_it_was_written_is_left_out_and_breaks_nothing()
        {
            // the XML is written first, then the .json that lists it: killed in between, or in the middle of the .json
            Staging.Forced = false;
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            Call("tia_write_source", new JsonObject { ["source"] = Pump2 });              // one backup of Pump
            Call("tia_write_source", new JsonObject { ["source"] = Pump });               // and a second
            var jsons = Directory.GetFiles(Backups.Root, "*.json", SearchOption.AllDirectories).Where(p => !p.EndsWith("wanted.json")).OrderBy(p => p).ToList();
            Assert.Equal(2, jsons.Count);
            var text = File.ReadAllText(jsons[1]);
            File.WriteAllText(jsons[1], text.Substring(0, text.Length / 2));                // the .json cut off
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(jsons[0])!, "20991231-000000-000_cut.xml"), "<Document><SW.Bl");   // an XML without its .json

            var backups = Call("tia_list_backups", new JsonObject { ["block"] = "Pump" })!["backups"]!.AsArray();
            Assert.Single(backups);
            Call("tia_restore_backup", new JsonObject { ["id"] = backups[0]!["id"]!.GetValue<string>() });   // the whole one still works
        }

        [Fact]
        public void A_change_staged_on_another_copy_of_the_project_is_neither_listed_nor_applied_here()
        {
            // reviewer, 2026-12-07: changes were found by id among all staged changes and applied to whatever project was open
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            var item = Assert.Single(Staging.List(pendingOnly: true));
            Assert.EndsWith("Line1.ap19", item.ProjectPath);

            Staging.Forced = false;
            Call("tia_close_project", new JsonObject { ["save"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = Path.Combine(workDir, "copy"), ["name"] = "Line1" });   // same name, other file
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Staging.Forced = true;
            Assert.Equal(0, Call("tia_pending_changes", new JsonObject())!["pending"]!.GetValue<int>());
            Assert.Empty(Staging.Pending(session.ResolvePlc(null)));                               // the write tools do not see it either
            var why = ErrorOf("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });
            Assert.Contains("was made for project 'Line1' (" + item.ProjectPath + ")", why);
            Assert.Contains("Open that project to apply it, or discard it", why);
            Assert.Contains("They have the same name but are different files", why);   // not only "another project is open"
            Assert.False(BlockExists("Pump"));
            Assert.Equal(Staging.States.Pending, Staging.Find(item.Id).Status);
            Assert.False(File.Exists(Path.Combine(item.Dir, item.Id + ".applying")));            // refused before anything started

            // a new FC in this copy gets its own number, not one after the other copy's pending blocks
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Other\" : Void\nBEGIN\nEND_FUNCTION\n" });
            Assert.Equal(1, Call("tia_pending_changes", new JsonObject())!["pending"]!.GetValue<int>());
        }

        [Fact]
        public void A_change_staged_before_changes_knew_their_project_file_goes_by_the_name()
        {
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            var item = Assert.Single(Staging.List(pendingOnly: true));
            var json = File.ReadAllText(item.JsonPath);
            File.WriteAllText(item.JsonPath, System.Text.RegularExpressions.Regex.Replace(json, "\"project_path\":\\s*\"[^\"]*\",?", ""));
            Assert.Null(Staging.Find(item.Id).ProjectPath);
            Call("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });                  // same name: as before
            Assert.True(BlockExists("Pump"));
        }

        void ProjectLanguages(string cultures) => Late.Call(Late.Get(session.CurrentProjectOrNull(), "LanguageSettings"), "Use", cultures);

        [Fact]
        public void Replacing_a_block_with_a_source_says_which_languages_texts_are_lost()
        {
            // seen on V20, 2026-12-24: a source has one language; the German and Portuguese comments were gone without a word
            ProjectLanguages("en-US,de-DE,pt-PT");
            const string db = "<Document><SW.Blocks.GlobalDB ID=\"0\"><AttributeList><Interface><Sections xmlns=\"http://www.siemens.com/automation/Openness/SW/Interface/v5\">" +
                "<Section Name=\"Static\"><Member Name=\"speed\" Datatype=\"Int\"><Comment><MultiLanguageText Lang=\"en-US\">Speed</MultiLanguageText>GERMAN</Comment></Member></Section></Sections></Interface>" +
                "<Name>ZZ_Texts</Name><Number>20</Number><ProgrammingLanguage>DB</ProgrammingLanguage></AttributeList><ObjectList><MultilingualText ID=\"1\" CompositionName=\"Title\"><ObjectList>" +
                "<MultilingualTextItem ID=\"2\" CompositionName=\"Items\"><AttributeList><Culture>pt-PT</Culture><Text /></AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList>" +
                "</SW.Blocks.GlobalDB></Document>";
            var source = new JsonObject { ["source"] = "DATA_BLOCK \"ZZ_Texts\"\nVERSION : 0.1\nSTRUCT\n   speed : Int := 5;\nEND_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n" };
            JsonNode Copy(JsonNode n) => JsonNode.Parse(n.ToJsonString())!;
            string Import(string german)
            {
                var staged = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = db.Replace("GERMAN", german) })!;
                Call("tia_apply_pending_change", new JsonObject { ["id"] = staged["pending_change"]!["id"]!.GetValue<string>() });
                return null;
            }

            Import("");                                                                    // only the editing language has texts: nothing to say
            var quiet = Call("tia_write_source", (JsonObject)Copy(source))!;
            Assert.Null(quiet["other_languages_lost"]);
            Call("tia_discard_pending_change", new JsonObject { ["id"] = quiet["pending_change"]!["id"]!.GetValue<string>() });

            Import("<MultiLanguageText Lang=\"de-DE\">Drehzahl</MultiLanguageText>");
            var said = Call("tia_write_source", (JsonObject)Copy(source))!;
            Assert.Equal("A source has comments and titles in one language only, en-US. The texts in other languages are put back where the member or network and its en-US text stay the same, the others are lost: 'ZZ_Texts' (de-DE).", said["other_languages_lost"]!.GetValue<string>());
            Assert.Contains("the others are lost: 'ZZ_Texts' (de-DE)", said["pending_change"]!["summary"]!.GetValue<string>());            // the user sees it before applying
            var applied = Call("tia_apply_pending_change", new JsonObject { ["id"] = said["pending_change"]!["id"]!.GetValue<string>() })!;
            Assert.Contains("speed (not in the new block, or not certain which one it is)", applied["other_languages_lost"]!.GetValue<string>());

            // the same for XML over a block (reviewer, 2026-12-24): only the languages the new XML has no text in
            Import("<MultiLanguageText Lang=\"de-DE\">Drehzahl</MultiLanguageText><MultiLanguageText Lang=\"pt-PT\">Velocidade</MultiLanguageText>");
            JsonNode Xml(string german) => Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = db.Replace("GERMAN", german) })!;
            var all = Xml("<MultiLanguageText Lang=\"de-DE\">Neu</MultiLanguageText><MultiLanguageText Lang=\"pt-PT\">Nova</MultiLanguageText>");
            Assert.Null(all["other_languages_lost"]);
            Call("tia_discard_pending_change", new JsonObject { ["id"] = all["pending_change"]!["id"]!.GetValue<string>() });
            var one = Xml("<MultiLanguageText Lang=\"de-DE\">Neu</MultiLanguageText>");
            Assert.Equal("What is imported has no comments or titles in pt-PT: the texts 'ZZ_Texts' has in that language are lost.", one["other_languages_lost"]!.GetValue<string>());
            Assert.Contains("ZZ_Texts (replaces the existing one) · What is imported has no comments or titles in pt-PT", one["pending_change"]!["summary"]!.GetValue<string>());
            applied = Call("tia_apply_pending_change", new JsonObject { ["id"] = one["pending_change"]!["id"]!.GetValue<string>() })!;
            Assert.EndsWith("are lost. The backup still has them.", applied["other_languages_lost"]!.GetValue<string>());
        }

        [Fact]
        public void A_tags_comment_is_shown_in_the_editing_language()
        {
            ProjectLanguages("en-US,de-DE");
            var staged = Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_T", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_a", ["data_type"] = "Bool", ["address"] = "%M30.0", ["comment"] = "Motor on" }) })!;
            Call("tia_apply_pending_change", new JsonObject { ["id"] = staged["pending_change"]!["id"]!.GetValue<string>() });
            var tag = PlcOps.AllTags(session.ResolvePlc(null)).Single(t => t.name == "ZZ_a").tag;
            var items = Late.Items(Late.Get(Late.Get(tag, "Comment"), "Items")).ToList();
            Late.Set(items[0], "Text", "Motor ein");                                       // German stands first in the list
            string Shown() => Call("tia_list_tags", new JsonObject { ["table"] = "ZZ_T" })!["tables"]![0]!["tags"]![0]!["comment"]!.GetValue<string>();
            Assert.Equal("Motor on", Shown());
            Late.Set(items[1], "Text", "");
            Assert.Equal("Motor ein", Shown());                                            // none in the editing language: the one there is
        }
    }
}
