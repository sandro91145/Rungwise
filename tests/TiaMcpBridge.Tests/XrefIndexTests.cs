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
    public class XrefIndexTests : IDisposable
    {
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-xref-tests", Guid.NewGuid().ToString("N"));

        public XrefIndexTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Directory.CreateDirectory(dir);
            Backups.Root = Path.Combine(dir, "backups");
            XrefIndex.Root = Path.Combine(dir, "xref");
            ActivityJournal.FilePath = Path.Combine(dir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(dir, "changes.jsonl");
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
        }

        public void Dispose()
        {
            session.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }

        JsonNode Call(string tool, JsonObject args)
        {
            var response = server.HandleLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } }.ToJsonString());
            Assert.False(response!["result"]!["isError"]!.GetValue<bool>(), response.ToJsonString());
            return JsonNode.Parse(response["result"]!["content"]![0]!["text"]!.GetValue<string>());
        }

        [Fact]
        public void A_project_cache_unused_for_60_days_is_deleted_the_one_in_use_and_recent_ones_stay()
        {
            // reviewer, 2026-12-21: two weeks of tests left 147 MB of caches, one per project copy, never cleaned
            string Cache(string project, int daysAgo)
            {
                var file = Path.Combine(XrefIndex.Root, project, "PLC_1.json");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, "{}");
                File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-daysAgo));
                File.SetLastAccessTimeUtc(file, DateTime.UtcNow.AddDays(-daysAgo));
                return file;
            }
            var old = Cache("Old_Copy", 61);
            var recent = Cache("Recent", 59);
            var inUse = Cache("In_Use", 400);
            var readLately = Cache("Read_Lately", 90);
            File.SetLastAccessTimeUtc(readLately, DateTime.UtcNow.AddDays(-2));    // only read, as Load marks it
            XrefIndex.Tidy(inUse, always: true);
            Assert.False(Directory.Exists(Path.GetDirectoryName(old)));
            Assert.True(File.Exists(recent) && File.Exists(inUse) && File.Exists(readLately));
        }

        const string Motor = "FUNCTION_BLOCK \"Motor\"\nVAR_INPUT\nStart : Bool;\nEND_VAR\nBEGIN\nIF #Start AND NOT \"Alarms\".Active THEN\n#Running := TRUE;\nEND_IF;\nEND_FUNCTION_BLOCK\n";
        const string Pump = "FUNCTION_BLOCK \"Pump\"\nBEGIN\n\"Alarms\".Active := \"DI_PumpFault\";\nEND_FUNCTION_BLOCK\n";

        [Fact]
        public void Finds_operands_in_real_lad_blocks()
        {
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            foreach (var name in new[] { "Inputs_FB", "MotorSoftstart", "AlarmsContainer" })
                Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", name + ".xml")) });

            var found = Call("tia_find_references", new JsonObject { ["operand"] = "\"InputValues_DB\".InputsDigital.Reset", ["contains"] = false })!;
            var usages = found["usages"]!.AsArray();
            Assert.Contains(usages, u => u!["block"]!.GetValue<string>() == "Inputs_FB" && u["access"]!.GetValue<string>() == "W"); // written by a coil
            Assert.Contains(usages, u => u!["block"]!.GetValue<string>() == "AlarmsContainer" && u["access"]!.GetValue<string>() == "R");
            Assert.Contains(usages, u => u!["where"]!.GetValue<string>().StartsWith("network 3, line")); // SCL network inside the LAD block

            var db = Call("tia_find_references", new JsonObject { ["operand"] = "Simulation_DB", ["contains"] = false })!;
            Assert.True(db["count"]!.GetValue<int>() > 20);
        }

        [Fact]
        public void Deleting_names_the_known_uses_before_anything_is_gone()
        {
            // reviewer, 2026-12-07: look before deleting, only in an index that is already built, and say when it was built
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_source", new JsonObject { ["source"] = Motor });
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"Alarms\"\nBEGIN\nEND_DATA_BLOCK\n" });
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Spare\" : Void\nBEGIN\nEND_FUNCTION\n" });
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Spare2\" : Void\nBEGIN\nEND_FUNCTION\n" });
            Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Io", ["tags"] = new JsonArray(new JsonObject { ["name"] = "DI_PumpFault", ["data_type"] = "Bool", ["address"] = "%I0.0" }) });
            Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Spare", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_Unused", ["data_type"] = "Bool", ["address"] = "%M0.0" }) });

            // the index is not built: it is not built now either (a minute on a big project)
            var spare = Call("tia_delete_block", new JsonObject { ["name"] = "Spare" })!;
            Assert.StartsWith("uses not checked", spare["uses"]!.GetValue<string>());
            Assert.Contains("tia_find_references", spare["uses"]!.GetValue<string>());
            Assert.Empty(Directory.Exists(XrefIndex.Root) ? Directory.GetFiles(XrefIndex.Root, "*.json", SearchOption.AllDirectories) : new string[0]);

            Call("tia_find_references", new JsonObject { ["operand"] = "Alarms" });                    // builds the index

            var alarms = Call("tia_delete_block", new JsonObject { ["name"] = "Alarms" })!["uses"]!.GetValue<string>();
            Assert.StartsWith("known uses: Motor, Pump (cross-reference index, brought up to date ", alarms); // members ("Alarms".Active) count
            Assert.Contains("tia_restore_backup", alarms);
            Assert.StartsWith("known uses: Pump ", Call("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Io" })!["uses"]!.GetValue<string>());
            Assert.StartsWith("no known uses (cross-reference index, brought up to date ", Call("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Spare" })!["uses"]!.GetValue<string>());

            // review mode: the note is in the staged change, so the user sees it before Apply
            var stagingRoot = Staging.Root;
            Staging.Root = Path.Combine(dir, "staging");
            Staging.Forced = true;
            try
            {
                Call("tia_delete_block", new JsonObject { ["name"] = "Motor" });
                Call("tia_delete_block", new JsonObject { ["name"] = "Spare2" });
                var summaries = Staging.List(pendingOnly: true).Select(p => p.Summary).ToList();
                Assert.Contains(summaries, s => s.StartsWith("delete FB Motor · no known uses (cross-reference index, brought up to date "));
                Assert.Contains(summaries, s => s.StartsWith("delete FC Spare2 · no known uses"));
            }
            finally { Staging.Forced = null; Staging.Root = stagingRoot; }
        }

        [Fact]
        public void A_use_added_after_the_index_was_built_is_named_too()
        {
            // F-CPU copy, 2026-12-08: a call written a minute after the index was built was missing ("no known uses")
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Kn_Target\" : Void\nBEGIN\nEND_FUNCTION\n\nFUNCTION \"ZZ_Kn_User\" : Void\nBEGIN\nEND_FUNCTION\n" });
            Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_Kn_Target" });             // the index, without the call

            System.Threading.Thread.Sleep(20);                                                          // a later ModifiedDate
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Kn_User\" : Void\nBEGIN\n   \"ZZ_Kn_Target\"();\nEND_FUNCTION\n" });

            // the wait says what it is (reviewer, 2026-12-08: 37 s in a new bridge), and the text is gone once the delete goes on
            var seen = new System.Collections.Generic.List<string>();
            string atDelete = "not reached";
            JobProgress.Seen = t => { if (t != null) seen.Add(t); };
            Siemens.Engineering.FakeHooks.Changing = what => { if (what.StartsWith("delete ")) atDelete = JobProgress.Current ?? ""; };
            string uses;
            try { uses = Call("tia_delete_block", new JsonObject { ["name"] = "ZZ_Kn_Target" })!["uses"]!.GetValue<string>(); }
            finally { JobProgress.Seen = null; Siemens.Engineering.FakeHooks.Changing = null; }
            Assert.StartsWith("known uses: ZZ_Kn_User (cross-reference index, brought up to date ", uses);
            Assert.Contains(seen, t => t.StartsWith("Bringing the cross-reference index up to date: listing "));
            Assert.Contains(seen, t => System.Text.RegularExpressions.Regex.IsMatch(t, @"^Bringing the cross-reference index up to date: \d+ objects, comparing"));
            Assert.Contains(seen, t => System.Text.RegularExpressions.Regex.IsMatch(t, @"^Bringing the cross-reference index up to date: reading 1 of 1 new or changed objects"));
            Assert.DoesNotContain("cross-reference", atDelete);
        }

        [Fact]
        public void A_block_compiled_to_be_read_is_not_compiled_again_by_the_next_search()
        {
            // V21, a project just upgraded, 2026-12-29: the compile moved the block's date, and each search compiled and read the same 26 blocks again
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_create_block", new JsonObject { ["name"] = "ZZ_Old", ["type"] = "FC", ["language"] = "FBD" });
            var block = PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_Old")!.Item;
            void Uncompiled() => block.GetType().GetProperty("IsConsistent")!.GetSetMethod(true)!.Invoke(block, new object[] { false });
            var compiles = 0;
            Siemens.Engineering.FakeHooks.Compiling = b => { compiles++; b.GetType().GetProperty("ModifiedDate")!.SetValue(b, b.ModifiedDate.AddSeconds(1)); };
            try
            {
                Uncompiled();
                int Read() => Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_Old" })!["index"]![0]!["read_now"]!.GetValue<int>();
                Assert.True(Read() > 0);
                Assert.Equal(1, compiles);
                Uncompiled();                                                                         // as TIA Portal leaves it when a block it uses is compiled
                Assert.Equal(0, Read());
                Assert.Equal(1, compiles);
                block.GetType().GetProperty("ModifiedDate")!.SetValue(block, DateTime.Now.AddMinutes(1));   // a real change is read
                Assert.Equal(1, Read());
                Assert.Equal(2, compiles);
            }
            finally { Siemens.Engineering.FakeHooks.Compiling = null; }
        }

        [Fact]
        public void Reading_never_compiles_a_safety_block_and_a_read_only_bridge_compiles_nothing()
        {
            // reviewer, 2026-12-29: one search on a project just upgraded to V21 compiled 250 blocks, safety blocks among them, with --read-only
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            foreach (var name in new[] { "ZZ_Standard", "ZZ_Safe_1", "ZZ_Safe_2" }) Call("tia_create_block", new JsonObject { ["name"] = name, ["type"] = "FC", ["language"] = "FBD" });
            object Item(string name) => PlcOps.FindBlockOrType(session.ResolvePlc(null), name)!.Item;
            void Consistent(string name, bool value) => Item(name).GetType().GetProperty("IsConsistent")!.GetSetMethod(true)!.Invoke(Item(name), new object[] { value });
            foreach (var name in new[] { "ZZ_Safe_1", "ZZ_Safe_2" })
            {
                var language = Item(name).GetType().GetProperty("ProgrammingLanguage")!;
                language.SetValue(Item(name), Enum.Parse(language.PropertyType, "F_FBD"));
            }
            void NothingCompiled() { foreach (var name in new[] { "ZZ_Standard", "ZZ_Safe_1", "ZZ_Safe_2" }) Consistent(name, false); }
            var compiled = new System.Collections.Generic.List<string>();
            Siemens.Engineering.FakeHooks.Compiling = b => compiled.Add(b.Name);
            string Says(string tool, JsonObject arguments) => server.HandleLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments } }.ToJsonString())!.ToJsonString();
            string NotIndexed() => Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_Standard" })!["index"]![0]!["not_indexed"]?.ToJsonString() ?? "";
            const string safety = "the bridge never compiles a safety block to read it; compile the safety program in TIA Portal first", readOnly = "a read-only bridge compiles nothing to read it; compile the PLC in TIA Portal first";
            try
            {
                // read-only: nothing, whichever tool asks
                NothingCompiled();
                Switches.ReadOnly = true;
                var said = NotIndexed();
                Assert.Contains("2 items (e.g. ZZ_Safe_1, ZZ_Safe_2): a safety block that is not compiled, and " + safety, said);
                Assert.Contains("ZZ_Standard: not compiled, and " + readOnly, said);
                foreach (var tool in new[] { "tia_read_block", "tia_read_networks", "tia_export_xml" })
                {
                    Assert.Contains("'ZZ_Standard' was not read: not compiled, and " + readOnly, Says(tool, new JsonObject { ["name"] = "ZZ_Standard" }).Replace("\\u0027", "'"));
                    Assert.Contains(safety, Says(tool, new JsonObject { ["name"] = "ZZ_Safe_1" }));
                }
                Assert.Empty(compiled);

                // without it: the standard block as before (the index of the read-only bridge does not hide it), a safety block still not
                Switches.ReadOnly = false;
                said = NotIndexed();
                Assert.Contains("2 items (e.g. ZZ_Safe_1, ZZ_Safe_2)", said);
                Assert.DoesNotContain("ZZ_Standard", said);
                foreach (var tool in new[] { "tia_read_block", "tia_read_networks", "tia_export_xml" }) Assert.Contains(safety, Says(tool, new JsonObject { ["name"] = "ZZ_Safe_1" }));
                Assert.Equal(new[] { "ZZ_Standard" }, compiled);

                // compiled in TIA Portal: read by the next search, without a wait, even when its date did not move
                Consistent("ZZ_Safe_1", true);
                Consistent("ZZ_Safe_2", true);
                Assert.Equal("", NotIndexed());
                Assert.Equal(new[] { "ZZ_Standard" }, compiled);
            }
            finally { Siemens.Engineering.FakeHooks.Compiling = null; Switches.ReadOnly = false; }
        }

        [Fact]
        public void Another_copy_of_the_project_does_not_answer_for_this_one()
        {
            // reviewer, 2026-12-07: copies of a project (or its upgrade) can share the name, and the saved index is filed by name
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_source", new JsonObject { ["source"] = Motor });
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"Alarms\"\nBEGIN\nEND_DATA_BLOCK\n" });
            Call("tia_find_references", new JsonObject { ["operand"] = "Alarms" });                    // the index of this copy

            server.HandleLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = "tia_close_project", ["arguments"] = new JsonObject { ["save"] = false } } }.ToJsonString());
            Call("tia_create_project", new JsonObject { ["directory"] = Path.Combine(dir, "copy"), ["name"] = "Line1" });   // another "Line1"
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"Alarms\"\nBEGIN\nEND_DATA_BLOCK\n" });
            var uses = Call("tia_delete_block", new JsonObject { ["name"] = "Alarms" })!["uses"]!.GetValue<string>();
            Assert.StartsWith("uses not checked (the cross-reference index of this project", uses);   // not "known uses: Motor"

            Call("tia_find_references", new JsonObject { ["operand"] = "Alarms" });                    // rebuilt for this copy
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"Alarms2\"\nBEGIN\nEND_DATA_BLOCK\n" });
            Assert.StartsWith("no known uses (", Call("tia_delete_block", new JsonObject { ["name"] = "Alarms2" })!["uses"]!.GetValue<string>());
        }

        [Fact]
        public void Finds_reads_and_writes_across_blocks_and_uses_the_cache()
        {
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_source", new JsonObject { ["source"] = Motor });
            Call("tia_write_source", new JsonObject { ["source"] = Pump });
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"Alarms\"\nBEGIN\nEND_DATA_BLOCK\n" });

            var found = Call("tia_find_references", new JsonObject { ["operand"] = "Alarms" })!;
            Assert.Equal(2, found["count"]!.GetValue<int>());
            var usages = found["usages"]!.AsArray();
            Assert.Contains(usages, u => u!["block"]!.GetValue<string>() == "Motor" && u["access"]!.GetValue<string>() == "R" && u["where"]!.GetValue<string>() == "line 6");
            Assert.Contains(usages, u => u!["block"]!.GetValue<string>() == "Pump" && u["access"]!.GetValue<string>() == "W");
            Assert.Equal("1x read, 1x written", found["summary"]!.GetValue<string>());
            Assert.Equal(4, found["index"]![0]!["read_now"]!.GetValue<int>()); // the two FBs, the DB and the default tag table (declarations)

            // second search: everything from the cache
            var plc = session.ResolvePlc(null);
            var again = XrefIndex.Update(session, plc);
            Assert.Equal(0, again.Read);
            Assert.Equal(4, again.FromCache);

            // a changed block is read again, a deleted one disappears
            Call("tia_write_source", new JsonObject { ["source"] = Pump.Replace("\"DI_PumpFault\"", "#Fault") });
            Assert.Equal(1, XrefIndex.Update(session, plc).Read);                 // only Pump
            Call("tia_delete_block", new JsonObject { ["name"] = "Motor" });
            var after = XrefIndex.Update(session, plc);
            Assert.Equal(0, after.Read);
            Assert.Equal(new[] { "Alarms", "Pump" }, after.Index.Blocks.Values.Where(b => b.BlockType != "PlcTagTable").Select(b => b.Name).OrderBy(n => n, StringComparer.Ordinal));
            Assert.Equal(0, Call("tia_find_references", new JsonObject { ["operand"] = "DI_PumpFault" })!["count"]!.GetValue<int>());
            Assert.Equal(1, Call("tia_find_references", new JsonObject { ["operand"] = "#Fault", ["contains"] = false })!["count"]!.GetValue<int>());
        }

        [Fact]
        public void Not_indexed_is_grouped_by_reason_and_capped()
        {
            // seen on V21 without a STEP 7 licence: 561 entries of the same error made a 118 KB answer
            var failed = Enumerable.Range(1, 561).Select(i => "Udt" + i + ": Error when calling method 'GenerateSource'.\r\n\r\nNecessary license 'STEP 7 Professional' is missing.")
                .Concat(new[] { "FOB_RTG1: know-how protected" })
                .Concat(Enumerable.Range(1, 12).Select(i => "Odd" + i + ": reason " + i)).ToList();
            var lines = XrefIndex.NotIndexed(failed)!;
            Assert.Equal(11, lines.Count);
            Assert.Equal("561 items (e.g. Udt1, Udt2, Udt3): Error when calling method 'GenerateSource'. Necessary license 'STEP 7 Professional' is missing.", lines[0]);
            Assert.Contains("FOB_RTG1: know-how protected", lines);
            Assert.Equal("... and 4 more, for other reasons", lines[10]);
            Assert.Null(XrefIndex.NotIndexed(new System.Collections.Generic.List<string>()));
        }

        [Fact]
        public void A_search_with_nothing_changed_does_not_write_the_cache_again()
        {
            // the cache of the real test copy is 17 MB: loading and writing it on every search took ~20 s
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_source", new JsonObject { ["source"] = Motor });
            var first = Call("tia_find_references", new JsonObject { ["operand"] = "Alarms" })!;
            var file = Directory.GetFiles(Path.Combine(XrefIndex.Root, "Line1"), "*.json").Single();
            var written = File.GetLastWriteTimeUtc(file);
            File.SetLastWriteTimeUtc(file, written.AddMinutes(-1));                       // so that a new write would show

            var again = Call("tia_find_references", new JsonObject { ["operand"] = "Alarms" })!;
            Assert.Equal(written.AddMinutes(-1), File.GetLastWriteTimeUtc(file));
            Assert.Equal(0, again["index"]![0]!["read_now"]!.GetValue<int>());
            Assert.Equal(first["count"]!.GetValue<int>(), again["count"]!.GetValue<int>());
            Assert.True(again["count"]!.GetValue<int>() > 0);
        }

        [Fact]
        public void A_block_that_cannot_be_read_is_not_read_again_on_every_search()
        {
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_source", new JsonObject { ["source"] = Motor });
            var plc = session.ResolvePlc(null);
            var item = PlcOps.FindBlockOrType(plc, "Motor").Item;
            item.GetType().GetProperty("IsKnowHowProtected")!.SetValue(item, true);

            var first = Call("tia_find_references", new JsonObject { ["operand"] = "Alarms" })!;
            Assert.Equal("Motor: know-how protected", first["index"]![0]!["not_indexed"]![0]!.GetValue<string>());
            var again = XrefIndex.Update(session, plc);
            Assert.Equal(0, again.Read);                                                                    // Motor came from the cache ...
            Assert.Equal(new[] { "Motor: know-how protected" }, again.Failed);                             // ... and is still named

            var retry = XrefIndex.RetryFailedAfter;
            try
            {
                XrefIndex.RetryFailedAfter = TimeSpan.Zero;                                                    // after a while it is tried again
                Assert.Contains(XrefIndex.Update(session, plc).Index.Blocks.Values, b => b.Name == "Motor" && b.Error != null);
                Assert.True(XrefIndex.Update(session, plc).Read > again.Read);
            }
            finally { XrefIndex.RetryFailedAfter = retry; }
        }

        static string[] Rows(JsonNode found) =>
            found["usages"]!.AsArray().Select(u => u!["block"]!.GetValue<string>() + " | " + u["access"]!.GetValue<string>() + " | " + u["where"]!.GetValue<string>())
                .OrderBy(s => s, StringComparer.Ordinal).ToArray();

        [Fact]
        public void Finds_declarations_of_data_types_and_fbs_as_tia_portal_lists_them()
        {
            // what TIA Portal V20's own list shows for the same shapes in the test copy (tools/XrefProbe, 2026-12-06)
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_source", new JsonObject { ["source"] =
                "TYPE \"Udt_In\"\nVERSION : 0.1\n   STRUCT\n      v : Int;\n   END_STRUCT;\nEND_TYPE\n\n" +
                "TYPE \"Udt_Out\"\nVERSION : 0.1\n   STRUCT\n      inner : \"Udt_In\";\n      list : Array[0..2] of \"Udt_In\";\n   END_STRUCT;\nEND_TYPE\n\n" +
                "FUNCTION_BLOCK \"Callee\"\nVERSION : 0.1\n   VAR_INPUT\n      x : Int;\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n\n" +
                "FUNCTION_BLOCK \"User\"\nVERSION : 0.1\n   VAR_INPUT\n      setting : \"Udt_In\";\n   END_VAR\n   VAR\n      callee : \"Callee\";\n" +
                "      group : Struct\n         nested : \"Udt_Out\";\n      END_STRUCT;\n   END_VAR\nBEGIN\n   #callee(x := 1);\nEND_FUNCTION_BLOCK\n\n" +
                "DATA_BLOCK \"Callee_DB\"\nVERSION : 0.1\n\"Callee\"\nBEGIN\nEND_DATA_BLOCK\n\n" +
                "DATA_BLOCK \"Derived\"\nVERSION : 0.1\n\"Udt_In\"\nBEGIN\nEND_DATA_BLOCK\n\n" +
                "DATA_BLOCK \"ArrDb\"\nVERSION : 0.1\nArray[0..3] of \"Udt_In\";\nBEGIN\nEND_DATA_BLOCK\n\n" +
                "DATA_BLOCK \"Members\"\nVERSION : 0.1\n   VAR\n      outer : \"Udt_Out\";\n   END_VAR\nBEGIN\nEND_DATA_BLOCK\n" });
            Call("tia_write_tags", new JsonObject { ["table"] = "Typed", ["tags"] = new JsonArray(
                new JsonObject { ["name"] = "T_In", ["data_type"] = "\"Udt_In\"", ["address"] = "%MB600" },
                new JsonObject { ["name"] = "T_Bool", ["data_type"] = "Bool", ["address"] = "%M610.0" }) });

            var udtIn = Call("tia_find_references", new JsonObject { ["operand"] = "Udt_In", ["contains"] = false })!;
            Assert.Equal(new[]
            {
                "ArrDb | InstanceDB | Array DB of the data type",            // TIA Portal V20 lists an Array DB so
                "Derived | Declaration | DB derived from the data type",
                "Typed | Declaration | tag T_In",
                "Udt_Out | Declaration | declaration of inner",
                "Udt_Out | Declaration | declaration of list",
                "User | Declaration | declaration of setting",
            }, Rows(udtIn));
            Assert.Equal("1x instance DB, 5x declared", udtIn["summary"]!.GetValue<string>());

            Assert.Equal(new[] { "Members | Declaration | declaration of outer", "User | Declaration | declaration of group.nested" },
                         Rows(Call("tia_find_references", new JsonObject { ["operand"] = "\"Udt_Out\"", ["contains"] = false })!));

            var callee = Call("tia_find_references", new JsonObject { ["operand"] = "Callee", ["contains"] = false })!;
            Assert.Contains("Callee_DB | InstanceDB | instance DB", Rows(callee));
            Assert.Contains("User | Multiinstance | declaration of callee", Rows(callee));
            Assert.Contains(Rows(callee), r => r.StartsWith("User | Call |", StringComparison.Ordinal));

            // all from the cache now
            var again = XrefIndex.Update(session, session.ResolvePlc(null));
            Assert.All(again.Index.Blocks.Values.Where(b => b.BlockType != "PlcTagTable"), b => Assert.Null(b.Error));
            Assert.Equal(0, again.Read);
        }
    }
}
