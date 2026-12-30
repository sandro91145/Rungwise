using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace TiaMcpBridge.Tests
{
    public class BridgeTests : IDisposable
    {
        readonly TiaSession session;
        readonly McpServer server;
        readonly string workDir;
        int nextId = 1;

        public BridgeTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            session = new TiaSession();
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
        }

        public void Dispose()
        {
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        // ------------------------------------------------------------- helpers

        JsonObject Rpc(string method, JsonObject p = null)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = nextId++, ["method"] = method };
            if (p != null) request["params"] = p;
            var response = server.HandleLine(request.ToJsonString());
            return Assert.IsType<JsonObject>(response);
        }

        (bool isError, string text) CallRaw(string tool, JsonObject args = null)
        {
            var response = Rpc("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args ?? new JsonObject() });
            Assert.Null(response["error"]);
            var result = response["result"]!.AsObject();
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        JsonNode Call(string tool, JsonObject args = null)
        {
            var (isError, text) = CallRaw(tool, args);
            Assert.False(isError, tool + " failed: " + text);
            return text.TrimStart().StartsWith("{") || text.TrimStart().StartsWith("[") ? JsonNode.Parse(text) : JsonValue.Create(text);
        }

        void ConnectWithPlc()
        {
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Demo" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
        }

        [Theory]
        [InlineData("0.15.0-rc.1+763d7e6f87ea", true, "0.15.0-rc.1")]     // the release candidate called itself 0.15.0, like the final version
        [InlineData("0.15.0+763d7e6f87ea", true, "0.15.0")]
        [InlineData("0.15.0", true, "0.15.0")]
        [InlineData("0.14.2+b1c678b15c63", false, "0.14.2+b1c678b")]      // a build of main is not the release of that number
        [InlineData("0.14.2", false, "0.14.2")]
        [InlineData(null, false, "0.14.2")]
        public void The_version_shown_tells_a_release_candidate_and_a_build_of_main_from_the_final_version(string informational, bool release, string shown) =>
            Assert.Equal(shown, BridgeVersion.Shown(informational, "0.14.2", release));

        [Fact]
        public void A_remembered_type_folder_never_finds_a_type_of_the_project_before()
        {
            // reviewer, 2026-12-14: TypeFolders is keyed by PLC and type name; another project with a PLC of the same name
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            void Project(string name, string typeFolder)
            {
                Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = name });
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                if (typeFolder != null)
                    Call("tia_write_source", new JsonObject { ["source"] = "TYPE \"ZZ_Moved\"\nVERSION : 0.1\n   STRUCT\n      a" + name + " : Int;\n   END_STRUCT;\nEND_TYPE\n", ["folder"] = typeFolder });
            }
            object Found(bool inCall)
            {
                var plc = session.ResolvePlc(null);
                if (!inCall) return PlcOps.FindType(plc, "ZZ_Moved");
                CallMemo.Start();
                try { return PlcOps.FindType(plc, "ZZ_Moved"); }
                finally { CallMemo.Finish(); }
            }
            object ItemOf(object found) => ((PlcOps.Found)found).Item;

            Project("First", "ZZ_A");
            var first = (PlcOps.Found)Found(false);
            Assert.Equal("ZZ_A", first.Folder);                                               // remembered: PLC_1|ZZ_Moved → ZZ_A
            Call("tia_close_project", new JsonObject { ["save"] = true });

            Project("Second", "ZZ_B");                                                        // same PLC name, the type elsewhere
            foreach (var inCall in new[] { false, true })
            {
                var second = (PlcOps.Found)Found(inCall);
                Assert.Equal("ZZ_B", second.Folder);
                Assert.NotSame(first.Item, second.Item);                                    // never the first project's type
            }
            Call("tia_close_project", new JsonObject { ["save"] = true });

            Project("Third", "ZZ_A");                                                         // the remembered folder exists, with this project's type
            foreach (var inCall in new[] { false, true })
            {
                var third = Found(inCall);
                Assert.NotNull(third);
                Assert.NotSame(first.Item, ItemOf(third));
                Assert.Equal("ZZ_A", ((PlcOps.Found)third).Folder);
            }
            Call("tia_close_project", new JsonObject { ["save"] = true });

            Project("Fourth", null);                                                          // no such type at all
            Assert.Null(Found(false));
            Assert.Null(Found(true));
        }

        [Fact]
        public void A_data_type_is_found_by_name_in_any_folder_during_a_call_and_outside_one()
        {
            ConnectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = "TYPE \"ZZ_Deep\"\nVERSION : 0.1\n   STRUCT\n      a : Int;\n   END_STRUCT;\nEND_TYPE\n", ["folder"] = "ZZ_A/ZZ_B" });
            var plc = session.ResolvePlc(null);
            var outside = PlcOps.FindType(plc, "ZZ_Deep");                              // the app: one lookup, folder by folder
            Assert.NotNull(outside);
            CallMemo.Start();
            try
            {
                var inCall = PlcOps.FindType(plc, "ZZ_Deep");                           // a tool call: all types read once
                Assert.NotNull(inCall);
                Assert.True(inCall.IsType);
                Assert.Equal("ZZ_A/ZZ_B", inCall.Folder);
                Assert.Equal(outside.Folder, inCall.Folder);
                Assert.Null(PlcOps.FindType(plc, "ZZ_Missing"));
                Assert.Null(PlcOps.FindType(plc, "Main"));                              // a block is not a type
            }
            finally { CallMemo.Finish(); }

            // the remembered folder is only a first guess: deleted and created again elsewhere, the type is found in its new folder
            Late.Call(outside.Item, "Delete");
            Call("tia_write_source", new JsonObject { ["source"] = "TYPE \"ZZ_Deep\"\nVERSION : 0.1\n   STRUCT\n      b : Int;\n   END_STRUCT;\nEND_TYPE\n", ["folder"] = "ZZ_C" });
            Assert.Equal("ZZ_C", PlcOps.FindType(plc, "ZZ_Deep").Folder);
            CallMemo.Start();
            try { Assert.Equal("ZZ_C", PlcOps.FindType(plc, "ZZ_Deep").Folder); }
            finally { CallMemo.Finish(); }
        }

        [Fact]
        public void A_data_types_size_is_read_again_in_every_call_even_when_its_date_did_not_change()
        {
            // reviewer, 2026-12-10: a size kept between calls stays right only if TIA Portal changes the type's ModifiedDate on every
            // kind of edit. Here the members change and the date does not (an edit that keeps it): the next call sees the new size
            ConnectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = "TYPE \"ZZ_Size\"\nVERSION : 0.1\n   STRUCT\n      a : Int;\n   END_STRUCT;\nEND_TYPE\n" });
            var plc = session.ResolvePlc(null);
            var type = PlcOps.FindType(plc, "ZZ_Size").Item;
            var date = Late.Get(type, "ModifiedDate");
            Late.Set(type, "MembersXml", "<Member Name=\"a\" Datatype=\"Int\" />");
            var before = TypeSizes.Exports;
            var call = TypeSizes.For(plc);
            Assert.Equal(2, call.Bytes("\"ZZ_Size\""));
            Assert.Equal(2, call.Bytes("\"ZZ_Size\""));                              // within one call: exported once
            Assert.Equal(1, TypeSizes.Exports - before);

            Late.Set(type, "MembersXml", "<Member Name=\"a\" Datatype=\"Int\" /><Member Name=\"b\" Datatype=\"DInt\" />");
            Assert.Equal(date, Late.Get(type, "ModifiedDate"));
            Assert.Equal(6, TypeSizes.For(plc).Bytes("\"ZZ_Size\""));                  // the next call: exported again, the new size
            Assert.Equal(2, TypeSizes.Exports - before);
        }
        [Fact]
        public void A_bridge_updated_while_it_runs_no_longer_attaches()
        {
            // its program file as started, then what an install does to it: moved aside, the new one copied in
            var program = Path.Combine(workDir, "TiaMcpBridge.exe");
            File.WriteAllText(program, "version 1");
            SelfUpdate.Remember(program);
            try
            {
                Assert.Null(SelfUpdate.Replaced());
                File.Copy(program, program + ".tmp");                               // the same program copied in again (newer date)
                File.SetLastWriteTimeUtc(program + ".tmp", DateTime.UtcNow.AddMinutes(5));
                File.Delete(program);
                File.Move(program + ".tmp", program);
                Assert.Null(SelfUpdate.Replaced());

                File.Move(program, program + ".old-20261208010000");                 // the running file, renamed
                using (var copying = new FileStream(program, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    // the install is copying the new program in: it cannot be read, and that is no reason to attach
                    copying.Write(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 }, 0, 12);
                    copying.Flush();
                    Assert.Equal(SelfUpdate.BeingReplaced, SelfUpdate.Replaced());
                    var (copyError, copyText) = CallRaw("tia_list_blocks");
                    Assert.True(copyError);
                    Assert.Contains("being updated", copyText);
                }
                File.Delete(program);
                File.WriteAllText(program, "version 2");                             // the update
                var (isError, text) = CallRaw("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
                Assert.True(isError);
                Assert.Contains("updated while it was running", text);
                Assert.Contains("/mcp", text);
                (isError, text) = CallRaw("tia_list_blocks");                         // the automatic attach of every other tool
                Assert.True(isError);
                Assert.Contains("updated while it was running", text);

                var status = Call("tia_status")!;                                      // still answers, and says why
                Assert.True(status["updated_while_running"]!.GetValue<bool>());
                Assert.Contains(status["problems"]!.AsArray(), p => p!.GetValue<string>().Contains("updated while it was running"));

                File.Delete(program);                                                // removed (uninstalled) counts too
                Assert.Contains("was removed", SelfUpdate.Replaced());
            }
            finally { SelfUpdate.Forget(); }
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
        }

        const string MotorSource = @"TYPE ""MotorData""
VERSION : 0.1
   STRUCT
      Speed : Real;
   END_STRUCT;
END_TYPE

FUNCTION_BLOCK ""Motor_Control""
{ S7_Optimized_Access := 'TRUE' }
VERSION : 0.1
   VAR_INPUT
      Start : Bool;
      Stop : Bool;
   END_VAR
   VAR_OUTPUT
      Running : Bool;
   END_VAR
BEGIN
   IF #Stop THEN
      #Running := FALSE;
   ELSIF #Start THEN
      #Running := TRUE;
   END_IF;
END_FUNCTION_BLOCK
";

        // ------------------------------------------------------------- protocol

        [Fact]
        public void Initialize_negotiates_protocol_and_reports_tools_capability()
        {
            var r = Rpc("initialize", new JsonObject
            {
                ["protocolVersion"] = "2025-06-18",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "test", ["version"] = "1" },
            });
            var result = r["result"]!;
            Assert.Equal("2025-06-18", result["protocolVersion"]!.GetValue<string>());
            Assert.NotNull(result["capabilities"]!["tools"]);
            Assert.Equal("tia-portal", result["serverInfo"]!["name"]!.GetValue<string>());
            Assert.Equal(BridgeVersion.Text, result["serverInfo"]!["version"]!.GetValue<string>());
            Assert.Contains("tia_write_source", result["instructions"]!.GetValue<string>());
            // a PC without TIA Portal: Claude starts with the export, not tia_connect (offline guide walk-through, 2026-12-21)
            Assert.Contains("offline_open with the export folder", result["instructions"]!.GetValue<string>());

            var old = Rpc("initialize", new JsonObject { ["protocolVersion"] = "1999-01-01" });
            Assert.Equal("2025-06-18", old["result"]!["protocolVersion"]!.GetValue<string>());
        }

        [Fact]
        public void Protocol_edge_cases()
        {
            Assert.Null(server.HandleLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}"));
            Assert.Equal(-32700, server.HandleLine("{not json")!["error"]!["code"]!.GetValue<int>());
            Assert.Equal(-32601, Rpc("does/not/exist")["error"]!["code"]!.GetValue<int>());
            Assert.Equal(-32602, Rpc("tools/call", new JsonObject { ["name"] = "nope" })["error"]!["code"]!.GetValue<int>());
            Assert.NotNull(Rpc("ping")["result"]);

            var batch = server.HandleLine("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"},{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}]");
            Assert.Single(Assert.IsType<JsonArray>(batch));
        }

        [Fact]
        public void Run_loop_writes_one_json_line_per_request()
        {
            var input = new StringReader(
                "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2024-11-05\"}}\n" +
                "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}\n" +
                "\n" +
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}\n");
            var output = new StringWriter();
            server.Run(input, output);
            var lines = output.ToString().Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, lines.Length);
            Assert.Equal(2, JsonNode.Parse(lines[1])!["id"]!.GetValue<int>());
        }

        [Fact]
        public void Tools_have_schemas_and_read_only_mode_hides_writers()
        {
            var tools = Rpc("tools/list")["result"]!["tools"]!.AsArray();
            Assert.Equal(51, tools.Count);
            foreach (var t in tools)
            {
                Assert.Equal("object", t!["inputSchema"]!["type"]!.GetValue<string>());
                Assert.False(string.IsNullOrWhiteSpace(t["description"]!.GetValue<string>()));
            }

            var readOnly = ToolCatalog.Build(session, readOnly: true).Select(t => t.Name).ToList();
            Assert.Contains("tia_read_block", readOnly);
            Assert.DoesNotContain("tia_compile", readOnly);   // it marks the project as changed (reviewer, 2026-12-29)
            Assert.False(tools.Single(t => t!["name"]!.GetValue<string>() == "tia_compile")!["annotations"]!["readOnlyHint"]!.GetValue<bool>());
            Assert.DoesNotContain("tia_write_source", readOnly);
            Assert.DoesNotContain("tia_save_project", readOnly);
            Assert.DoesNotContain("tia_delete_block", readOnly);
            Assert.DoesNotContain("tia_restore_backup", readOnly);
            Assert.Contains("tia_list_backups", readOnly);
            Assert.Contains("offline_open", readOnly);
            Assert.Contains("offline_list_blocks", readOnly);
        }

        // ------------------------------------------------------------- TIA workflow (against the fake Openness API)

        [Fact]
        public void Attach_to_the_single_running_instance()
        {
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateRunningInstance", 4242);
            var processes = Call("tia_list_processes")!["processes"]!.AsArray();
            Assert.Equal(4242, processes[0]!["process_id"]!.GetValue<int>());

            var connected = Call("tia_connect");
            Assert.Contains("4242", connected!["connected"]!.GetValue<string>());
        }

        [Fact]
        public void Tools_auto_attach_and_explain_when_nothing_is_running()
        {
            var (isError, text) = CallRaw("tia_list_plcs");
            Assert.True(isError);
            Assert.Contains("tia_connect", text);
        }

        [Fact]
        public void Full_engineering_workflow()
        {
            ConnectWithPlc();

            var plcs = Call("tia_list_plcs")!.AsArray();
            Assert.Single(plcs);
            Assert.Equal("PLC_1", plcs[0]!["name"]!.GetValue<string>());

            // write SCL: creates the UDT and the FB, compiles clean
            var written = Call("tia_write_source", new JsonObject { ["source"] = MotorSource });
            Assert.True(written!["generated"]!.GetValue<bool>());
            Assert.Equal(2, written["declared"]!.AsArray().Count);
            Assert.Equal(2, written["blocks"]!.AsArray().Count);
            Assert.Equal("Success", written["compile"]!["state"]!.GetValue<string>());

            // the temporary external source is removed again
            var plc = session.ResolvePlc(null);
            Assert.Empty(Late.Items(Late.Get(Late.Get(plc.Software, "ExternalSourceGroup"), "ExternalSources")));

            var blocks = Call("tia_list_blocks")!;
            Assert.Equal(2, blocks["count"]!.GetValue<int>());
            var fb = blocks["items"]!.AsArray().First(b => b!["name"]!.GetValue<string>() == "Motor_Control")!;
            Assert.Equal("FB", fb["kind"]!.GetValue<string>());
            Assert.Equal("SCL", fb["language"]!.GetValue<string>());
            Assert.Contains(blocks["items"]!.AsArray(), b => b!["kind"]!.GetValue<string>() == "UDT");

            // read back as source
            var read = Call("tia_read_block", new JsonObject { ["name"] = "Motor_Control" })!;
            Assert.Equal("source", read["format"]!.GetValue<string>());
            Assert.Equal("scl", read["source_type"]!.GetValue<string>());
            Assert.Contains("FUNCTION_BLOCK \"Motor_Control\"", read["content"]!.GetValue<string>());

            var udt = Call("tia_read_block", new JsonObject { ["name"] = "MotorData" })!;
            Assert.Equal("udt", udt["source_type"]!.GetValue<string>());

            var (missing, missingText) = CallRaw("tia_read_block", new JsonObject { ["name"] = "Nope" });
            Assert.True(missing);
            Assert.Contains("tia_list_blocks", missingText);

            // compile errors come back with their location
            var broken = Call("tia_write_source", new JsonObject
            {
                ["source"] = "FUNCTION \"Calc\" : Void\nBEGIN\n  \"UNDEFINED_VAR\" := 1;\nEND_FUNCTION\n",
                ["source_name"] = "calc",
            })!;
            var compile = broken["compile"]!;
            Assert.Equal("Error", compile["state"]!.GetValue<string>());
            Assert.Equal(1, compile["errors"]!.GetValue<int>());
            var message = compile["messages"]!.AsArray().Single()!;
            Assert.Contains("UNDEFINED_VAR", message["description"]!.GetValue<string>());
            Assert.Contains("Program blocks > Calc", message["location"]!.GetValue<string>());

            // a syntax error is reported as a tool error with the TIA message
            var (failed, failure) = CallRaw("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"Bad\"\nSYNTAX ERROR\nEND_FUNCTION_BLOCK" });
            Assert.True(failed);
            Assert.Contains("syntax error", failure);

            // compile one block
            var single = Call("tia_compile", new JsonObject { ["block"] = "Motor_Control" })!;
            Assert.Equal("block Motor_Control", single["scope"]!.GetValue<string>());
            Assert.Equal("Success", single["state"]!.GetValue<string>());

            // delete
            Call("tia_delete_block", new JsonObject { ["name"] = "Calc" });
            Assert.Equal("Success", Call("tia_compile")!["state"]!.GetValue<string>());
        }

        [Fact]
        public void Tag_names_that_differ_only_in_case_are_one_tag()
        {
            // seen on V20: "ZZ_case" and "ZZ_CASE" in one call left one tag (the second updated the first)
            ConnectWithPlc();
            var (isError, text) = CallRaw("tia_write_tags", new JsonObject
            {
                ["table"] = "ZZ Tabelle ä",
                ["tags"] = new JsonArray(
                    new JsonObject { ["name"] = "ZZ Tag ä", ["data_type"] = "Bool", ["address"] = "%M900.0" },
                    new JsonObject { ["name"] = "ZZ_case", ["data_type"] = "Bool", ["address"] = "%M900.1" },
                    new JsonObject { ["name"] = "ZZ_CASE", ["data_type"] = "Bool", ["address"] = "%M900.2" }),
            });
            Assert.True(isError);
            Assert.Contains("'ZZ_case' and 'ZZ_CASE' are one tag", text);
            Assert.Contains("not case-sensitive", text);
            Assert.DoesNotContain(Call("tia_list_tags", new JsonObject { ["include_tags"] = false })!["tables"]!.AsArray(),
                t => t!["name"]!.GetValue<string>() == "ZZ Tabelle ä");                                // nothing written, no table

            Call("tia_write_tags", new JsonObject { ["table"] = "Hard", ["tags"] = new JsonArray(
                new JsonObject { ["name"] = "ZZ_case", ["data_type"] = "Bool", ["address"] = "%M900.1" }) });
            var updated = Call("tia_write_tags", new JsonObject { ["table"] = "Hard", ["tags"] = new JsonArray(
                new JsonObject { ["name"] = "ZZ_CASE", ["address"] = "%M900.2" }) })!["tags"]![0]!;
            Assert.Equal("updated", updated["status"]!.GetValue<string>());
            Assert.Contains("existing tag 'ZZ_case'", updated["note"]!.GetValue<string>());
        }

        [Fact]
        public void Tags_are_created_updated_and_listed()
        {
            ConnectWithPlc();

            var result = Call("tia_write_tags", new JsonObject
            {
                ["table"] = "Motors",
                ["tags"] = new JsonArray(
                    new JsonObject { ["name"] = "M1_Start", ["data_type"] = "Bool", ["address"] = "%I0.0", ["comment"] = "Start button" },
                    new JsonObject { ["name"] = "M1_Run", ["data_type"] = "Bool", ["address"] = "%Q0.0" },
                    new JsonObject { ["name"] = "Broken", ["data_type"] = "Bool", ["address"] = "I0.1" }),
            })!;
            Assert.True(result["table_created"]!.GetValue<bool>());
            var rows = result["tags"]!.AsArray();
            Assert.Equal("created", rows[0]!["status"]!.GetValue<string>());
            Assert.Equal("error", rows[2]!["status"]!.GetValue<string>());

            // update existing tag (address) and default table usage
            var update = Call("tia_write_tags", new JsonObject
            {
                ["table"] = "Motors",
                ["tags"] = new JsonArray(new JsonObject { ["name"] = "M1_Run", ["address"] = "%Q0.1" }),
            })!;
            Assert.Equal("updated", update["tags"]![0]!["status"]!.GetValue<string>());
            Call("tia_write_tags", new JsonObject { ["tags"] = new JsonArray(new JsonObject { ["name"] = "Spare", ["data_type"] = "Int", ["address"] = "%MW10" }) });

            var listed = Call("tia_list_tags")!["tables"]!.AsArray();
            Assert.Equal(2, listed.Count);
            Assert.True(listed[0]!["default"]!.GetValue<bool>());
            var motors = listed.First(t => t!["name"]!.GetValue<string>() == "Motors")!;
            Assert.Equal(2, motors["tag_count"]!.GetValue<int>());
            var start = motors["tags"]!.AsArray().First(t => t!["name"]!.GetValue<string>() == "M1_Start")!;
            Assert.Equal("Start button", start["comment"]!.GetValue<string>());
            Assert.Equal("%I0.0", start["address"]!.GetValue<string>());
            Assert.Equal("%Q0.1", motors["tags"]!.AsArray().First(t => t!["name"]!.GetValue<string>() == "M1_Run")!["address"]!.GetValue<string>());

            // tags can be sent as a JSON string by some clients
            var asString = Call("tia_write_tags", new JsonObject { ["table"] = "Motors", ["tags"] = "[{\"name\":\"M2_Start\",\"data_type\":\"Bool\",\"address\":\"%I0.2\"}]" })!;
            Assert.Equal("created", asString["tags"]![0]!["status"]!.GetValue<string>());
        }

        [Fact]
        public void Xml_import_into_folder_and_export()
        {
            ConnectWithPlc();
            var imported = Call("tia_import_xml", new JsonObject
            {
                ["kind"] = "block",
                ["folder"] = "Conveyors/Motors",
                ["xml"] = "<Document><SW.Blocks.FB Name=\"Conveyor_LAD\" /></Document>",
            })!;
            Assert.Equal("Conveyor_LAD", imported["imported"]![0]!.GetValue<string>());

            var listed = Call("tia_list_blocks", new JsonObject { ["folder"] = "Conveyors" })!["items"]!.AsArray();
            Assert.Equal("Conveyors/Motors", listed.Single()!["folder"]!.GetValue<string>());

            // LAD blocks are returned as XML
            var read = Call("tia_read_block", new JsonObject { ["name"] = "Conveyor_LAD" })!;
            Assert.Equal("xml", read["format"]!.GetValue<string>());
            Assert.Contains("Conveyor_LAD", read["content"]!.GetValue<string>());

            var (isError, _) = CallRaw("tia_read_block", new JsonObject { ["name"] = "Conveyor_LAD", ["format"] = "source" });
            Assert.True(isError);

            var table = Call("tia_export_xml", new JsonObject { ["kind"] = "tagtable", ["name"] = "Default tag table" })!;
            Assert.Contains("PlcTagTable", table["content"]!.GetValue<string>());
        }

        [Fact]
        public void Write_source_never_silently_converts_lad_blocks_or_changes_block_type()
        {
            ConnectWithPlc();
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = "<Document><SW.Blocks.FB Name=\"Main_LAD\" /></Document>" });

            // 1. SCL source for an existing LAD block is refused and nothing changes
            var (refused, text) = CallRaw("tia_write_source", new JsonObject
            {
                ["source"] = "FUNCTION_BLOCK \"Main_LAD\"\nBEGIN\nEND_FUNCTION_BLOCK\n",
            });
            Assert.True(refused);
            Assert.Contains("Nothing was changed", text);
            Assert.Contains("LAD", text);
            Assert.Contains("allow_language_change", text);
            Assert.Equal("LAD", Call("tia_read_block", new JsonObject { ["name"] = "Main_LAD", ["format"] = "xml" })!["language"]!.GetValue<string>());
            var plc = session.ResolvePlc(null);
            Assert.Empty(Late.Items(Late.Get(Late.Get(plc.Software, "ExternalSourceGroup"), "ExternalSources")));

            // a source mixing a new block and the protected one is refused as a whole
            var (mixed, _) = CallRaw("tia_write_source", new JsonObject
            {
                ["source"] = "FUNCTION_BLOCK \"Brand_New\"\nBEGIN\nEND_FUNCTION_BLOCK\nFUNCTION_BLOCK \"Main_LAD\"\nBEGIN\nEND_FUNCTION_BLOCK\n",
            });
            Assert.True(mixed);
            Assert.Equal(0, Call("tia_list_blocks", new JsonObject { ["name_contains"] = "Brand_New" })!["count"]!.GetValue<int>());

            // 2. with explicit confirmation it is replaced, and the result says so
            var replaced = Call("tia_write_source", new JsonObject
            {
                ["source"] = "FUNCTION_BLOCK \"Main_LAD\"\nBEGIN\nEND_FUNCTION_BLOCK\n",
                ["allow_language_change"] = true,
            })!;
            Assert.Equal("Main_LAD", replaced["replaced_with_language_change"]![0]!["name"]!.GetValue<string>());
            Assert.Equal("SCL", Call("tia_read_block", new JsonObject { ["name"] = "Main_LAD" })!["language"]!.GetValue<string>());

            // 3. changing the block type (FC -> FB) is refused too
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Scale\" : Void\nBEGIN\nEND_FUNCTION\n" });
            var (typeChange, typeText) = CallRaw("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"Scale\"\nBEGIN\nEND_FUNCTION_BLOCK\n" });
            Assert.True(typeChange);
            Assert.Contains("is a FC", typeText);

            // 4. normal SCL -> SCL updates and new blocks still work without any flag
            Assert.True(Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Scale\" : Void\nBEGIN\n// v2\nEND_FUNCTION\n" })!["generated"]!.GetValue<bool>());
            Assert.Null(Call("tia_write_source", new JsonObject { ["source"] = MotorSource })!["replaced_with_language_change"]);
        }

        [Fact]
        public void Replaced_and_deleted_blocks_are_backed_up_and_can_be_restored()
        {
            ConnectWithPlc();
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = "Plant", ["xml"] = "<Document><SW.Blocks.FB Name=\"Main_FBD\" Language=\"FBD\" /></Document>" });

            // confirmed language change: the FBD original is backed up first
            var written = Call("tia_write_source", new JsonObject
            {
                ["source"] = "FUNCTION_BLOCK \"Main_FBD\"\nBEGIN\nEND_FUNCTION_BLOCK\n",
                ["allow_language_change"] = true,
            })!;
            var backup = written["backups"]![0]!;
            Assert.Equal("Main_FBD", backup["block"]!.GetValue<string>());
            Assert.Equal("FBD", backup["language"]!.GetValue<string>());
            Assert.Equal("Plant", backup["folder"]!.GetValue<string>());
            Assert.True(File.Exists(backup["file"]!.GetValue<string>()));
            Assert.Equal("SCL", Call("tia_read_block", new JsonObject { ["name"] = "Main_FBD" })!["language"]!.GetValue<string>());

            // listed for this project, newest first
            var listed = Call("tia_list_backups")!;
            Assert.Equal(1, listed["count"]!.GetValue<int>());
            var id = listed["backups"]![0]!["id"]!.GetValue<string>();

            // restore brings the FBD version back and backs up the SCL version first
            var restored = Call("tia_restore_backup", new JsonObject { ["id"] = id })!;
            Assert.Equal("FBD", restored["block"]!["language"]!.GetValue<string>());
            Assert.Equal("SCL", restored["backup_of_replaced_version"]!["language"]!.GetValue<string>());
            Assert.Equal(2, Call("tia_list_backups", new JsonObject { ["block"] = "Main_FBD" })!["count"]!.GetValue<int>());

            // normal SCL -> SCL updates are backed up too
            Call("tia_write_source", new JsonObject { ["source"] = MotorSource });
            Assert.Contains("backups", Call("tia_write_source", new JsonObject { ["source"] = MotorSource })!.AsObject().Select(p => p.Key));

            // delete takes a backup and it can be restored
            var deleted = Call("tia_delete_block", new JsonObject { ["name"] = "Motor_Control" })!;
            Assert.True(deleted["deleted"]!.GetValue<bool>());
            Call("tia_restore_backup", new JsonObject { ["id"] = deleted["backup"]!["id"]!.GetValue<string>() });
            Assert.NotNull(Call("tia_read_block", new JsonObject { ["name"] = "Motor_Control", ["format"] = "xml" }));

            // restoring into another project is refused unless allowed
            var otherProject = Path.Combine(Backups.Root, "Other", "PLC_1");
            Directory.CreateDirectory(otherProject);
            File.WriteAllText(Path.Combine(otherProject, "x1.xml"), "<Document><SW.Blocks.FB Name=\"Foreign\" /></Document>");
            File.WriteAllText(Path.Combine(otherProject, "x1.json"), "{\"id\":\"x1\",\"block\":\"Foreign\",\"kind\":\"block\",\"project\":\"Other\",\"plc\":\"PLC_1\",\"created\":\"2026-01-01T00:00:00\"}");
            var (refused, why) = CallRaw("tia_restore_backup", new JsonObject { ["id"] = "x1" });
            Assert.True(refused);
            Assert.Contains("allow_other_project", why);
            var thisProject = Call("tia_list_backups")!["count"]!.GetValue<int>();
            var everywhere = Call("tia_list_backups", new JsonObject { ["all_projects"] = true })!["count"]!.GetValue<int>();
            Assert.Equal(thisProject + 1, everywhere); // the foreign backup only shows with all_projects
        }

        [Fact]
        public void A_block_that_cannot_be_backed_up_is_not_deleted_or_converted()
        {
            ConnectWithPlc();
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = "<Document><SW.Blocks.FB Name=\"NoExport_LAD\" Language=\"LAD\" /></Document>" });
            TestIsolation.ChangedByHand(PlcOps.FindBlockOrType(session.ResolvePlc(null), "NoExport_LAD").Item);      // so the bridge has no copy of it either

            var (deleteRefused, deleteWhy) = CallRaw("tia_delete_block", new JsonObject { ["name"] = "NoExport_LAD" });
            Assert.True(deleteRefused);
            Assert.Contains("Nothing was deleted", deleteWhy);

            var (convertRefused, convertWhy) = CallRaw("tia_write_source", new JsonObject
            {
                ["source"] = "FUNCTION_BLOCK \"NoExport_LAD\"\nBEGIN\nEND_FUNCTION_BLOCK\n",
                ["allow_language_change"] = true,
            });
            Assert.True(convertRefused);
            Assert.Contains("could not be backed up", convertWhy);
            var lad = Call("tia_list_blocks", new JsonObject { ["name_contains"] = "NoExport_LAD" })!["items"]![0]!;
            Assert.Equal("LAD", lad["language"]!.GetValue<string>());

            // an SCL block that cannot be exported can still be updated: it is backed up as its SCL source
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"NoExport_SCL\"\nBEGIN\nEND_FUNCTION_BLOCK\n" });
            var updated = Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"NoExport_SCL\"\nBEGIN\n// v2\nEND_FUNCTION_BLOCK\n" })!;
            Assert.True(updated["generated"]!.GetValue<bool>());
            Assert.Null(updated["backup_warnings"]);
            Assert.Equal("scl source", updated["backups"]![0]!["format"]!.GetValue<string>());
        }

        [Fact]
        public void Inconsistent_blocks_are_compiled_so_they_can_be_backed_up()
        {
            ConnectWithPlc();
            // e.g. an instance DB after its FB's interface changed: TIA cannot export it as it is
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"IDB_Motor\"\n// MAKE_INCONSISTENT\nBEGIN\nEND_DATA_BLOCK\n", ["compile"] = false });
            Assert.False(Call("tia_list_blocks", new JsonObject { ["name_contains"] = "IDB_Motor" })!["items"]![0]!["consistent"]!.GetValue<bool>());

            var updated = Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"IDB_Motor\"\nBEGIN\nEND_DATA_BLOCK\n" })!;
            var backup = updated["backups"]![0]!;
            Assert.Equal("IDB_Motor", backup["block"]!.GetValue<string>());
            Assert.Contains("inconsistent", backup["note"]!.GetValue<string>());
            Assert.Null(updated["backup_warnings"]);

            // the same applies to deleting (where the backup is required)
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"IDB_Motor\"\n// MAKE_INCONSISTENT\nBEGIN\nEND_DATA_BLOCK\n", ["compile"] = false });
            var deleted = Call("tia_delete_block", new JsonObject { ["name"] = "IDB_Motor" })!;
            Assert.True(deleted["deleted"]!.GetValue<bool>());
            Assert.Contains("inconsistent", deleted["backup"]!["note"]!.GetValue<string>());
        }

        [Fact]
        public void Reading_an_uncompiled_block_says_so()
        {
            // Found on a real TIA Portal: a staged source is applied without compiling, and tia_read_block then left out 'retain'
            // as if no member were retentive; tia_read_networks on a block that does not compile passed Openness' raw error on.
            ConnectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"ZZ_D\"\n// MAKE_INCONSISTENT\nBEGIN\nEND_DATA_BLOCK\n", ["compile"] = false });
            var read = Call("tia_read_block", new JsonObject { ["name"] = "ZZ_D" })!;
            Assert.Contains("not compiled", read["retain"]!.GetValue<string>());
            Assert.Contains("(tia_compile)", read["retain"]!.GetValue<string>());
            Switches.ReadOnly = true;   // a tool that is not offered is not named
            try
            {
                var retain = Call("tia_read_block", new JsonObject { ["name"] = "ZZ_D" })!["retain"]!.GetValue<string>();
                Assert.Contains("compile it (in TIA Portal", retain);
                Assert.DoesNotContain("tia_compile", retain);
            }
            finally { Switches.ReadOnly = false; }

            Call("tia_write_source", new JsonObject { ["source"] = "DATA_BLOCK \"ZZ_E\"\n// MAKE_INCONSISTENT UNDEFINED_VAR\nBEGIN\nEND_DATA_BLOCK\n", ["compile"] = false });
            var (isError, text) = CallRaw("tia_read_block", new JsonObject { ["name"] = "ZZ_E", ["format"] = "xml" });
            Assert.True(isError);
            Assert.Contains("does not compile", text);
            Assert.Contains("tia_compile", text);
        }

        [Fact]
        public void Every_tool_call_is_written_to_the_activity_journal()
        {
            ConnectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = MotorSource });
            Call("tia_write_source", new JsonObject { ["source"] = MotorSource }); // replaces: 2 backups
            CallRaw("tia_read_block", new JsonObject { ["name"] = "Missing" });

            var entries = ActivityJournal.Read(new[] { ActivityJournal.FilePath });
            Assert.Equal(6, entries.Count); // connect, create project, add device, 2x write, read
            var failed = entries[0];
            Assert.Equal("tia_read_block", failed.Tool);
            Assert.False(failed.Ok);
            Assert.Contains("Missing", failed.Summary);

            var replaced = entries[1];
            Assert.Equal("tia_write_source", replaced.Tool);
            Assert.True(replaced.Ok);
            Assert.Contains("MotorData, Motor_Control generated", replaced.Summary);
            Assert.Contains("compile: Success, 0 errors", replaced.Summary);
            Assert.Contains("2 backups", replaced.Summary);
            Assert.Contains("characters>", replaced.Args); // the source text itself is not stored
            Assert.DoesNotContain("VAR_INPUT", replaced.Args);
        }

        [Fact]
        public void Block_names_are_found_in_simaticml()
        {
            var xml = "<Document><Engineering version=\"V20\" /><SW.Blocks.OB ID=\"0\"><AttributeList><Interface><Sections /></Interface>" +
                      "<MemoryLayout>Standard</MemoryLayout><Name>Main</Name><Number>1</Number></AttributeList></SW.Blocks.OB></Document>";
            Assert.Equal("Main", PlcOps.NameInXml(xml));
            Assert.Equal("A&B", PlcOps.NameInXml("<Document><SW.Blocks.FB Name=\"A&amp;B\" /></Document>"));
            Assert.Null(PlcOps.NameInXml("<Document />"));
        }

        [Fact]
        public void Project_lifecycle_and_status()
        {
            ConnectWithPlc();
            var info = Call("tia_project_info")!;
            Assert.Equal("Demo", info["project"]!["name"]!.GetValue<string>());

            var (blocked, text) = CallRaw("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Second" });
            Assert.True(blocked);
            Assert.Contains("already open", text);

            Call("tia_save_project");
            Assert.Equal(1, (int)Late.Get(session.Project, "SaveCount"));

            // unsaved changes (seen on V20 when switching projects): never discarded unless asked for
            void Modified() => session.Project.GetType().GetProperty("IsModified")!.SetValue(session.Project, true);
            Modified();
            var (other, otherWhy) = CallRaw("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Third" });
            Assert.True(other);
            Assert.Contains("unsaved changes", otherWhy);
            var (kept, keptWhy) = CallRaw("tia_close_project");                                    // was: closed, changes lost
            Assert.True(kept);
            Assert.Contains("save=true saves them first, save=false discards them", keptWhy);
            Assert.NotNull(session.Project);
            var closing = session.Project;
            Call("tia_close_project", new JsonObject { ["save"] = true });
            Assert.Equal(2, (int)Late.Get(closing, "SaveCount"));                                     // saved, then closed
            Call("tia_open_project", new JsonObject { ["path"] = Directory.GetFiles(workDir, "*.ap19", SearchOption.AllDirectories).Single() });
            Modified();
            Call("tia_close_project", new JsonObject { ["save"] = false });                         // discarded, as asked

            Call("tia_open_project", new JsonObject { ["path"] = Directory.GetFiles(workDir, "*.ap19", SearchOption.AllDirectories).Single() });
            Call("tia_close_project");
            var (noProject, why) = CallRaw("tia_list_plcs");
            Assert.True(noProject);
            Assert.Contains("tia_open_project", why);

            var projectFile = Directory.GetFiles(workDir, "*.ap19", SearchOption.AllDirectories).Single();
            var opened = Call("tia_open_project", new JsonObject { ["path"] = projectFile })!;
            Assert.Equal("Demo", opened["name"]!.GetValue<string>());

            var status = Call("tia_status")!;
            Assert.True(status["openness_in_use"]!["loaded"]!.GetValue<bool>());
            Assert.Equal("Demo", status["project"]!["name"]!.GetValue<string>());
        }

        [Fact]
        public void Read_only_mode_neither_upgrades_nor_saves_nor_discards()
        {
            ConnectWithPlc();
            var project = session.Project;
            var projectFile = Directory.GetFiles(workDir, "*.ap19", SearchOption.AllDirectories).Single();
            var readOnly = new McpServer(ToolCatalog.Build(session, readOnly: true), ToolCatalog.Instructions);
            (bool isError, string text) ReadOnlyCall(string tool, JsonObject args)
            {
                var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = nextId++, ["method"] = "tools/call",
                                               ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                var result = Assert.IsType<JsonObject>(readOnly.HandleLine(request.ToJsonString()))["result"]!.AsObject();
                return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
            }
            void Modified(bool value) => project.GetType().GetProperty("IsModified")!.SetValue(project, value);

            // an upgrade writes a project the older version cannot open (the reviewer's case): refused before anything is opened
            var (upgrade, upgradeWhy) = ReadOnlyCall("tia_open_project", new JsonObject { ["path"] = projectFile, ["upgrade"] = true });
            Assert.True(upgrade);
            Assert.Contains("read-only mode", upgradeWhy);
            Assert.Contains("Nothing was changed", upgradeWhy);
            Assert.Same(project, session.Project);

            // closing: save=true would write the project, save=false would throw away the user's own edits
            Modified(true);
            foreach (var save in new[] { true, false })
            {
                var (closed, why) = ReadOnlyCall("tia_close_project", new JsonObject { ["save"] = save });
                Assert.True(closed);
                Assert.Contains("read-only mode", why);
                Assert.Same(project, session.Project);
                Assert.True((bool)Late.Get(project, "IsModified"));
                Assert.Equal(0, (int)Late.Get(project, "SaveCount"));
            }
            var (unsaved, unsavedWhy) = ReadOnlyCall("tia_close_project", new JsonObject());   // the usual refusal, no save offered as a way out
            Assert.True(unsaved);
            Assert.Same(project, session.Project);

            // what stays: opening the project that is open, and closing one without unsaved changes
            Assert.False(ReadOnlyCall("tia_open_project", new JsonObject { ["path"] = projectFile }).isError);
            Modified(false);
            Assert.False(ReadOnlyCall("tia_close_project", new JsonObject()).isError);
            Assert.Null(session.CurrentProjectOrNull());
            Assert.Equal(0, (int)Late.Get(project, "SaveCount"));
        }

        [Fact]
        public void Data_left_by_v0_14_2_is_read_by_todays_bridge()
        {
            // reviewer, 2026-12-10: users update from v0.14.2. Files in the shapes its code (tag v0.14.2) wrote, made-up content.
            ConnectWithPlc();
            var plc = session.ResolvePlc(null);
            var project = Backups.ProjectName(session);
            var projectFile = Directory.GetFiles(workDir, "*.ap19", SearchOption.AllDirectories).Single();
            var o = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };

            // a pending change: no project_path, no allow_other_project
            Directory.CreateDirectory(Staging.Root);
            const string pendingId = "20261201-101500-000_a1b2c3";
            File.WriteAllText(Path.Combine(Staging.Root, pendingId + ".json"), new JsonObject
            {
                ["id"] = pendingId, ["time"] = "2026-12-01T10:15:00", ["project"] = project, ["plc"] = plc.Label,
                ["tool"] = "tia_write_source", ["kind"] = "source", ["targets"] = new JsonArray("ZZ_Old"), ["source_type"] = "scl",
                ["xml_kind"] = null, ["folder"] = null, ["table"] = null, ["backup"] = null, ["allow_language_change"] = false,
                ["allow_without_backup"] = false, ["number"] = null, ["compile"] = null, ["compile_all"] = false,
                ["summary"] = "create FC ZZ_Old", ["status"] = "pending", ["result"] = null, ["done"] = null,
            }.ToJsonString(o));
            File.WriteAllText(Path.Combine(Staging.Root, pendingId + ".payload"), "FUNCTION \"ZZ_Old\" : Void\nBEGIN\nEND_FUNCTION\n");

            // a backup: no project_path
            var backupDir = Path.Combine(Backups.Root, project, plc.Label);
            Directory.CreateDirectory(backupDir);
            const string backupId = "20261201-101400-000_Pump";
            File.WriteAllText(Path.Combine(backupDir, backupId + ".json"), new JsonObject
            {
                ["id"] = backupId, ["block"] = "Pump", ["kind"] = "block", ["block_type"] = "FB", ["language"] = "SCL", ["folder"] = null,
                ["project"] = project, ["plc"] = plc.Label, ["reason"] = "replaced by tia_write_source",
                ["created"] = "2026-12-01T10:14:00", ["note"] = null, ["format"] = "xml",
            }.ToJsonString(o));
            File.WriteAllText(Path.Combine(backupDir, backupId + ".xml"), "<?xml version=\"1.0\" encoding=\"utf-8\"?><Document />");

            // a remembered folder, a change log line and a journal line without project_path or status, a saved logon under v0.14.2's key
            File.WriteAllText(Path.Combine(Backups.Root, "wanted-folders.json"),
                              new JsonObject { [project + "|" + plc.Label + "|Pump"] = "Motors" }.ToJsonString(o));
            File.WriteAllText(ChangeLog.FilePath, "{\"time\":\"2026-12-01T10:14:00.000\",\"project\":\"" + project + "\",\"plc\":\"" + plc.Label +
                              "\",\"block\":\"Pump\",\"kind\":\"replaced\",\"block_type\":\"FB\",\"backup\":\"" + backupId + "\",\"tool\":\"tia_write_source\"}\n");
            File.WriteAllText(ActivityJournal.FilePath, "{\"time\":\"2026-12-01T10:14:00.000\",\"tool\":\"tia_write_source\",\"ok\":true,\"ms\":812," +
                              "\"summary\":\"wrote Pump\",\"args\":\"Pump\",\"pid\":4242}\n");
            var logons = Path.Combine(workDir, "logons.json");
            File.WriteAllText(logons, new JsonObject
            {
                [Path.GetFullPath(projectFile).ToUpperInvariant()] = new JsonObject { ["UserType"] = "local", ["UserName"] = "ZZ_Reviewer", ["Password"] = null },
            }.ToJsonString(o));
            LogonStore.FilePath = logons;
            try
            {
                var pending = Assert.Single(Staging.List(project, pendingOnly: true, projectPath: projectFile));   // the name decides
                Assert.Equal(pendingId, pending.Id);
                Assert.Null(pending.ProjectPath);
                Staging.Apply(session, pending);
                Assert.Equal(Staging.States.Applied, Staging.Find(pendingId).Status);
                Assert.NotNull(PlcOps.FindBlockOrType(plc, "ZZ_Old"));

                var backup = Assert.Single(Backups.List(project, plc.Label, "Pump", projectFile));
                Assert.Equal(backupId, backup.Id);
                Assert.Equal(backupId, Backups.Find(backupId)!.Id);

                Assert.Equal("Motors", Backups.RememberedFolder(session, plc, "Pump"));

                var change = Assert.Single(ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue), c => c.Block == "Pump");   // the apply above adds its own
                Assert.Equal(("Pump", backupId, null), (change.Block, change.Backup, change.Status));

                var activity = Assert.Single(ActivityJournal.Read(new[] { ActivityJournal.FilePath }));
                Assert.Equal(("tia_write_source", true, 4242), (activity.Tool, activity.Ok, activity.Pid));

                var logon = LogonStore.Get(projectFile);
                Assert.NotNull(logon);
                Assert.Equal(("local", "ZZ_Reviewer", false), (logon.UserType, logon.UserName, logon.Remember));
            }
            finally { LogonStore.FilePath = null; }
        }

        [Fact]
        public void Finding_the_PLCs_says_so_while_it_takes()
        {
            // reviewer, 2026-12-10: the first list call on the F-CPU copy took 28.5 s, 7 s of it finding the PLCs, with no progress
            ConnectWithPlc();
            foreach (var name in new[] { "PLC_2", "PLC_3" })
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = name });
            session.AddDevice("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "PLC_4", null);   // forgets the PLCs found so far, finds none itself
            var seen = new List<string>();
            var every = TiaSession.PlcProgressEvery;
            JobProgress.Restore("Listing blocks");
            JobProgress.Seen = t => { if (t != null) lock (seen) seen.Add(t); };
            Siemens.Engineering.FakeHooks.SoftwareAsked = () => System.Threading.Thread.Sleep(15);   // a project with much hardware
            TiaSession.PlcProgressEvery = TimeSpan.FromMilliseconds(5);
            try { Assert.Equal(4, session.Plcs.Count); }
            finally
            {
                JobProgress.Seen = null;
                Siemens.Engineering.FakeHooks.SoftwareAsked = null;
                TiaSession.PlcProgressEvery = every;
            }
            Assert.StartsWith("Finding the PLCs in project 'Demo' (once per project", seen[0]);
            Assert.Contains(seen, t => System.Text.RegularExpressions.Regex.IsMatch(t, @"^Finding the PLCs in project 'Demo': device \d of 4, \d PLCs? so far$"));
            Assert.Equal("Listing blocks", JobProgress.Current);   // the call's own text again afterwards
            JobProgress.Restore(null);
        }

        [Fact]
        public void A_read_looks_first_where_a_PLC_can_be_and_a_write_looks_everywhere()
        {
            // V20 just started, 2026-12-28 (bug 128): finding the PLC among 1,005 items took 28 s of the first block list
            ConnectWithPlc();
            var devices = ((Siemens.Engineering.Project)session.Project).Devices;
            foreach (var name in new[] { "PLC_2", "Valves", "Unknown" })
                session.AddDevice("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", name, null);
            foreach (var d in devices.Where(d => d.Name != "Unknown"))
                foreach (var i in d.DeviceItems.SelectMany(x => x.DeviceItems).Where(x => x.Name == "Valves")) i.GetType().GetField("Software", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(i, null);
            // PLC_2 hides in a kind of device that should hold none; the last one is of a kind nobody knows, without a PLC
            devices.Single(d => d.Name == "PLC_2").TypeIdentifier = "GSD:GSDML-V2.3-MAKER.XML/DAP";
            devices.Single(d => d.Name == "Valves").TypeIdentifier = "System:Device.Scalance/X200";
            var unknown = devices.Single(d => d.Name == "Unknown");
            unknown.TypeIdentifier = "System:Device.New";
            foreach (var i in unknown.DeviceItems.SelectMany(x => x.DeviceItems)) i.GetType().GetField("Software", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(i, null);

            var asked = 0;
            Siemens.Engineering.FakeHooks.SoftwareAsked = () => asked++;
            try
            {
                var first = Call("tia_list_blocks", new JsonObject())!;
                Assert.Contains("PLC_1", first["plc"]!.GetValue<string>());
                Assert.Contains("2 others", first["plcs_not_looked_for"]!.GetValue<string>());         // said, not hidden
                var few = asked;
                Assert.Equal(1, few);                                                                 // two devices of three items, one of them a CPU
                Call("tia_list_blocks", new JsonObject());
                Assert.Equal(few, asked);                                                             // remembered

                var other = Call("tia_list_blocks", new JsonObject { ["plc"] = "PLC_2" })!;            // a name not found there: everywhere
                Assert.Contains("PLC_2", other["plc"]!.GetValue<string>());
                Assert.Null(other["plcs_not_looked_for"]);
                Assert.Equal(2, asked);                                                               // the CPU among the rest, once
            }
            finally { Siemens.Engineering.FakeHooks.SoftwareAsked = null; }

            // a write without 'plc' never takes the one found first: it knows of both and asks which
            session.AddDevice("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "PLC_3", null);                   // forgets what was found
            devices.Single(d => d.Name == "PLC_3").TypeIdentifier = "GSD:X";
            Call("tia_list_blocks", new JsonObject());
            var (error, text) = CallRaw("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"X\" : Void\nBEGIN\nEND_FUNCTION\n" });
            Assert.True(error);
            Assert.Contains("several PLCs", text);
            Assert.Contains("PLC_2", text);
            Assert.Contains("PLC_3", text);

            session.AddDevice("OrderNumber:6ES7 516-3AN02-0AB0/V2.9", "PLC_4", null);
            devices.Single(d => d.Name == "PLC_4").TypeIdentifier = "GSD:X";
            Call("tia_list_blocks", new JsonObject());
            (error, text) = CallRaw("tia_compile", new JsonObject());                                   // not a write tool, but it changes the project
            Assert.True(error);
            Assert.Contains("PLC_4", text);
        }

        [Theory]
        [InlineData("CPU", 1, 1)]
        [InlineData("None", 1, 3)]             // said to be no CPU, but no other PLC is there: every item is asked
        [InlineData("HM", 1, 3)]
        [InlineData("SomethingNew", 1, 1)]     // not known here: asked
        [InlineData("", 1, 1)]
        public void Only_the_CPUs_are_asked_for_a_PLC_and_all_items_when_none_has_one(string classification, int plcs, int questions)
        {
            ConnectWithPlc();
            var item = ((Siemens.Engineering.Project)session.Project).Devices.Single().DeviceItems.SelectMany(x => x.DeviceItems).Single(x => x.Classification == "CPU");
            item.Classification = classification;
            foreach (var reads in new[] { false, true })                 // a read looks at some devices first, then at all
            {
                session.GetType().GetMethod("ForgetPlcs", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(session, null);
                var asked = 0;
                Siemens.Engineering.FakeHooks.SoftwareAsked = () => asked++;
                TiaSession.OnlyReads = reads;
                try
                {
                    Assert.Equal("PLC_1", session.ResolvePlc(null).Name);
                    Assert.Equal(plcs, session.Plcs.Count);
                    Assert.Equal(questions, asked);
                }
                finally { Siemens.Engineering.FakeHooks.SoftwareAsked = null; TiaSession.OnlyReads = false; }
            }
        }

        [Fact]
        public void Building_the_cross_reference_index_counts_the_objects_it_has_read()
        {
            // V20, 2026-12-14: "reading 934 of 934 objects" from the start, then nothing for 48 s
            ConnectWithPlc();
            for (var i = 1; i <= 3; i++)
                Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Progress_" + i + "\" : Void\nBEGIN\n   ;\nEND_FUNCTION\n" });
            var seen = new List<string>();
            var every = XrefIndex.ProgressEvery;
            JobProgress.Seen = t => { if (t != null) lock (seen) seen.Add(t); };
            XrefIndex.ProgressEvery = TimeSpan.Zero;
            try { Call("tia_find_references", new JsonObject { ["operand"] = "Progress_1" }); }
            finally { JobProgress.Seen = null; XrefIndex.ProgressEvery = every; }
            var counts = seen.Select(t => System.Text.RegularExpressions.Regex.Match(t, @"cross-reference index.*: reading (\d+) of (\d+) ")).Where(m => m.Success).ToList();
            Assert.True(counts.Count > 2, string.Join(" | ", seen));
            Assert.Equal("1", counts[0].Groups[1].Value);
            Assert.Equal(counts[0].Groups[2].Value, counts[counts.Count - 1].Groups[1].Value);
        }

        [Fact]
        public void Checking_the_fail_safe_IO_says_so_while_it_takes()
        {
            // V20, 2026-12-14: 12-19 s of the first tag list, after finding the PLCs, without a word
            ConnectWithPlc();
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_2" });
            var plc = session.Plcs[0];
            Safety.ForgetIo(session.Project);
            var seen = new List<string>();
            var every = TiaSession.PlcProgressEvery;
            JobProgress.Restore("Listing tags");
            JobProgress.Seen = t => { if (t != null) lock (seen) seen.Add(t); };
            TiaSession.PlcProgressEvery = TimeSpan.Zero;
            try { Assert.NotNull(Safety.FIoRanges(session, plc)); }
            finally
            {
                JobProgress.Seen = null;
                TiaSession.PlcProgressEvery = every;
            }
            Assert.StartsWith("Checking which I/O addresses are fail-safe (looks through the hardware", seen[0]);
            Assert.Contains("Checking which I/O addresses are fail-safe: device 2 of 2", seen);
            Assert.Equal("Listing tags", JobProgress.Current);   // the call's own text again afterwards
            JobProgress.Restore(null);
        }

        [Fact]
        public void Two_versions_running_read_only_names_the_one_used_and_refuses_the_other_versions_project()
        {
            // reviewer, 2026-12-10: V20 and V21 both running, read-only on. The fake stands in for V21 Openness, which offers
            // only its own TIA Portal (process 6021); the V20 one (6020) is seen by the locator only.
            OpennessRuntime.EnsureLoaded();
            var loadedProperty = typeof(OpennessRuntime).GetProperty("Loaded")!;
            var loadedBefore = OpennessRuntime.Loaded;
            var reasonBefore = OpennessRuntime.LoadedReason;
            var installsBefore = OpennessLocator.Installs;
            var runningBefore = OpennessLocator.Running;
            var readOnly = new McpServer(ToolCatalog.Build(session, readOnly: true), ToolCatalog.Instructions);
            string ReadOnlyCall(string tool, JsonObject args = null)
            {
                var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = nextId++, ["method"] = "tools/call",
                                               ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args ?? new JsonObject() } };
                var response = Assert.IsType<JsonObject>(readOnly.HandleLine(request.ToJsonString()));
                return response["error"]?["message"]?.GetValue<string>() ?? response["result"]!["content"]![0]!["text"]!.GetValue<string>();
            }
            var v20Project = Path.Combine(workDir, "Line20", "Line20.ap20");
            var v21Project = Path.Combine(workDir, "Line21", "Line21.ap21");
            Directory.CreateDirectory(Path.GetDirectoryName(v20Project)!);
            Directory.CreateDirectory(Path.GetDirectoryName(v21Project)!);
            File.WriteAllText(v20Project, "fake");
            File.WriteAllText(v21Project, "fake");
            Switches.ReadOnly = true;
            Switches.ReadOnlyBecause = "the extension's setting (TIA_MCP_READ_ONLY=true)";
            try
            {
                OpennessLocator.Installs = () => new[] { 20, 21 }.Select(m => new OpennessInstall { Major = m, Source = "test", DllPath = OpennessRuntime.ConfiguredDll }).ToList();
                OpennessLocator.Running = () => new List<RunningPortal> { new RunningPortal { ProcessId = 6020, Major = 20 }, new RunningPortal { ProcessId = 6021, Major = 21 } };
                var dll = OpennessRuntime.ConfiguredDll;                         // the reason the bridge gives, as installed (no --openness-dll)
                OpennessRuntime.ConfiguredDll = null;
                try { Assert.Equal(21, OpennessRuntime.Choose(out var why).Major); OpennessRuntime.LoadedReason = why; }
                finally { OpennessRuntime.ConfiguredDll = dll; }
                loadedProperty.SetValue(null, new OpennessInstall { Major = 21, Source = "test", DllPath = OpennessRuntime.ConfiguredDll });
                Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateRunningInstance", 6021);

                JsonNode Status() => JsonNode.Parse(ReadOnlyCall("tia_status"))!;
                void Check(JsonNode status)
                {
                    var rows = status["running_tia_portals"]!.AsArray();
                    Assert.Equal(new[] { 6020, 6021 }, rows.Select(r => r!["process_id"]!.GetValue<int>()).OrderBy(i => i));   // both listed
                    Assert.StartsWith("no: the bridge uses V21 Openness", rows.Single(r => r!["process_id"]!.GetValue<int>() == 6020)!["attachable"]!.GetValue<string>());
                    Assert.Null(rows.Single(r => r!["process_id"]!.GetValue<int>() == 6021)!["attachable"]);
                    Assert.Equal("TIA Portal V21 Openness", status["openness_in_use"]!["version"]!.GetValue<string>());
                    Assert.Contains("several versions are running; use --tia-version to choose", status["openness_in_use"]!["reason"]!.GetValue<string>());
                    Assert.Contains(status["problems"]!.AsArray(), p => p!.GetValue<string>().Contains("restart the bridge with --tia-version 20"));
                    Assert.True(status["read_only"]!.GetValue<bool>());
                }
                Check(Status());
                var connected = ReadOnlyCall("tia_connect");
                Assert.Contains("attached to TIA Portal process 6021", connected);
                Assert.Contains("TIA Portal V21 Openness", connected);
                Check(Status());

                var refused = ReadOnlyCall("tia_open_project", new JsonObject { ["path"] = v20Project });
                Assert.Contains("'Line20.ap20' is a TIA Portal V20 project, but the bridge uses V21 Openness. Nothing was opened.", refused);
                Assert.Contains("restart the bridge with --tia-version 20 (in Claude Desktop: the extension's TIA Portal version setting", refused);
                Assert.Contains("The bridge is read-only, so it does not upgrade the project to V21", refused);
                Assert.DoesNotContain("upgrade=true", refused);
                Assert.Contains("Nothing was changed: the bridge runs in read-only mode",
                                ReadOnlyCall("tia_open_project", new JsonObject { ["path"] = v20Project, ["upgrade"] = true }));
                Assert.False(Directory.Exists(Path.Combine(workDir, "Line20_V21")));       // no upgraded copy
                Assert.Equal("Line21", JsonNode.Parse(ReadOnlyCall("tia_open_project", new JsonObject { ["path"] = v21Project }))!["name"]!.GetValue<string>());
            }
            finally
            {
                loadedProperty.SetValue(null, loadedBefore);
                OpennessRuntime.LoadedReason = reasonBefore;
                OpennessLocator.Installs = installsBefore;
                OpennessLocator.Running = runningBefore;
                Switches.ReadOnly = false;
                Switches.ReadOnlyBecause = null;
            }
        }

        [Fact]
        public void Every_refusal_says_whether_anything_changed_and_what_to_do_next()
        {
            // reviewer, 2026-12-10: read-only, review mode, fail-safe, no backup, another project, an update copying, the access window
            ConnectWithPlc();
            var plc = session.ResolvePlc(null);
            var projectFile = Directory.GetFiles(workDir, "*.ap19", SearchOption.AllDirectories).Single();
            var texts = new Dictionary<string, string>();

            var readOnlyServer = new McpServer(ToolCatalog.Build(session, readOnly: true), ToolCatalog.Instructions);
            string ReadOnlyCall(string tool, JsonObject args)
            {
                var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = nextId++, ["method"] = "tools/call",
                                               ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
                var response = Assert.IsType<JsonObject>(readOnlyServer.HandleLine(request.ToJsonString()));
                return response["error"]?["message"]?.GetValue<string>() ?? response["result"]!["content"]![0]!["text"]!.GetValue<string>();
            }
            Staging.Forced = true;
            try
            {
                texts["review mode: adding a device"] = CallRaw("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_9" }).text;
                Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Refused\" : Void\nBEGIN\nEND_FUNCTION\n" });
            }
            finally { Staging.Forced = null; }
            var pending = Assert.Single(Staging.List(pendingOnly: true), i => i.Targets.Contains("ZZ_Refused"));

            Switches.ReadOnly = true;
            Switches.ReadOnlyBecause = "the extension's setting (TIA_MCP_READ_ONLY=true)";
            try
            {
                texts["read-only: a tool it leaves out"] = ReadOnlyCall("tia_write_source", new JsonObject());
                texts["read-only: upgrade"] = ReadOnlyCall("tia_open_project", new JsonObject { ["path"] = projectFile, ["upgrade"] = true });
                texts["read-only: close with save"] = ReadOnlyCall("tia_close_project", new JsonObject { ["save"] = true });
                texts["read-only: the app applies"] = Assert.Throws<UserError>(() => Staging.Apply(session, pending)).Message;
            }
            finally { Switches.ReadOnly = false; Switches.ReadOnlyBecause = null; }

            pending.Project = "Other";
            pending.ProjectPath = @"C:\Elsewhere\Other.ap19";
            texts["another project: applying"] = Assert.Throws<UserError>(() => Staging.Apply(session, pending)).Message;
            var otherDir = Path.Combine(Backups.Root, "Other", plc.Label);
            Directory.CreateDirectory(otherDir);
            File.WriteAllText(Path.Combine(otherDir, "20261201-101400-000_Pump.json"), new JsonObject
            {
                ["id"] = "20261201-101400-000_Pump", ["block"] = "Pump", ["kind"] = "block", ["block_type"] = "FB", ["project"] = "Other",
                ["project_path"] = @"C:\Elsewhere\Other.ap19", ["plc"] = plc.Label, ["created"] = "2026-12-01T10:14:00", ["format"] = "xml",
            }.ToJsonString());
            File.WriteAllText(Path.Combine(otherDir, "20261201-101400-000_Pump.xml"), "<Document />");
            texts["another project: restoring"] = CallRaw("tia_restore_backup", new JsonObject { ["id"] = "20261201-101400-000_Pump" }).text;

            texts["fail-safe block"] = Safety.Refusal("F_Main", "a block", "changes");
            texts["no backup: replace"] = PlcOps.NoBackup("Pump", "the export failed", "tia_write_source").Message;
            texts["no backup: edit"] = PlcOps.NoBackup("Pump", "the export failed", "tia_edit_networks").Message;
            texts["update: copying now"] = SelfUpdate.BeingReplaced;
            texts["update: updated while running"] = SelfUpdate.Message("was removed (C:\\x\\TiaMcpBridge.exe)");
            texts["access window: No or the X"] = OpennessPrompt.RefusedText(5644, new Exception("Security error.\r\n\r\nThis process is not permitted to connect to TIA-Portal."));
            var timedOut = new Exception("Security error. The operation has timed out.");
            texts["access window: unanswered"] = OpennessPrompt.TimeoutError(5644, timedOut, true).Message;
            texts["access window: not in the group"] = OpennessPrompt.TimeoutError(5644, timedOut, false).Message;

            var changed = new System.Text.RegularExpressions.Regex(@"(?i)\bnothing (was|is) (changed|added|deleted|restored|written|applied)\b");
            var next = new System.Text.RegularExpressions.Regex(@"(?i)\b(ask (the user|your administrator)|call |pass |restart|open that|click|switch|try again|/mcp|discard|upgrade a copy|turn read-only|check the connection)");
            var bad = texts.Where(t => !changed.IsMatch(t.Value) || !next.IsMatch(t.Value))
                           .Select(t => t.Key + (changed.IsMatch(t.Value) ? "" : " [does not say whether anything changed]") +
                                        (next.IsMatch(t.Value) ? "" : " [no next step]") + ": " + t.Value).ToList();
            Assert.True(bad.Count == 0, string.Join("\n", bad));
            Assert.Equal(15, texts.Count);
        }

        [Fact]
        public void A_tool_read_only_leaves_out_says_why_when_called()
        {
            // V20, 2026-12-10: a direct call to tia_write_source on a read-only bridge was answered "Unknown tool: tia_write_source"
            var readOnly = new McpServer(ToolCatalog.Build(session, readOnly: true), ToolCatalog.Instructions);
            string RpcError(string tool)
            {
                var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = nextId++, ["method"] = "tools/call",
                                               ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = new JsonObject() } };
                return Assert.IsType<JsonObject>(readOnly.HandleLine(request.ToJsonString()))["error"]!["message"]!.GetValue<string>();
            }
            Switches.ReadOnly = true;
            Switches.ReadOnlyBecause = "the extension's setting (TIA_MCP_READ_ONLY=true)";
            try
            {
                var why = RpcError("tia_write_source");
                Assert.Contains("tia_write_source is not offered: the bridge is read-only (the extension's setting", why);
                Assert.Contains("Nothing was changed in TIA Portal", why);
                Assert.Equal("Unknown tool: tia_no_such_tool", RpcError("tia_no_such_tool"));   // a name that never existed: as before
            }
            finally { Switches.ReadOnly = false; Switches.ReadOnlyBecause = null; }
        }

        [Fact]
        public void Several_plcs_require_a_name()
        {
            ConnectWithPlc();
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 214-1AG40-0XB0/V4.6", ["name"] = "PLC_2" });
            var (isError, text) = CallRaw("tia_list_blocks");
            Assert.True(isError);
            Assert.Contains("PLC_1", text);
            Assert.Contains("PLC_2", text);
            Assert.NotNull(Call("tia_list_blocks", new JsonObject { ["plc"] = "plc_2" }));
        }

        [Fact]
        public void A_backup_is_restored_into_the_plc_it_was_taken_in()
        {
            // seen on V20 with two PLCs: restore without 'plc' was refused although the backup knows its PLC, and a backup of
            // PLC_2 was staged for PLC_1 without a word (it would have replaced PLC_1's block of the same name)
            ConnectWithPlc();
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 214-1AG40-0XB0/V4.6", ["name"] = "PLC_2" });
            const string fc = "FUNCTION \"Fc_A\" : Void\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n";
            try
            {
                Staging.Forced = false;
                Call("tia_write_source", new JsonObject { ["plc"] = "PLC_1", ["source"] = fc });
                Call("tia_write_source", new JsonObject { ["plc"] = "PLC_2", ["source"] = fc });
                Call("tia_write_source", new JsonObject { ["plc"] = "PLC_2", ["source"] = fc });          // replaces: backup in PLC_2
                var id = Call("tia_list_backups", new JsonObject { ["plc"] = "PLC_2" })!["backups"]![0]!["id"]!.GetValue<string>();

                var (refused, why) = CallRaw("tia_restore_backup", new JsonObject { ["id"] = id, ["plc"] = "PLC_1" });
                Assert.True(refused);
                Assert.Contains("was taken in PLC 'PLC_2'", why);

                var restored = Call("tia_restore_backup", new JsonObject { ["id"] = id })!;          // no plc: its own PLC
                Assert.Equal("PLC_2", restored["imported"]!["plc"]!.GetValue<string>());

                // allowed on purpose, staged in review mode: applying it keeps the permission
                Staging.Forced = true;
                Call("tia_restore_backup", new JsonObject { ["id"] = id, ["plc"] = "PLC_1", ["allow_other_project"] = true });
                var pending = Assert.Single(Staging.List(pendingOnly: true));
                Staging.Apply(session, pending);
                Assert.Equal(Staging.States.Applied, Staging.List().Single(c => c.Id == pending.Id).Status);
            }
            finally { Staging.Forced = null; }
        }

        [Fact]
        public void Review_mode_adds_no_device_behind_the_users_back()
        {
            // seen on V20: tia_add_device went into the project at once although review mode was on
            ConnectWithPlc();
            try
            {
                Staging.Forced = true;
                var (refused, why) = CallRaw("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 214-1AG40-0XB0/V4.6", ["name"] = "PLC_2" });
                Assert.True(refused);
                Assert.Contains("Review mode is on", why);
                Assert.Single(session.Plcs);
            }
            finally { Staging.Forced = null; }
        }
        // ------------------------------------------------------------- units

        [Fact]
        public void Declared_units_are_parsed_from_source()
        {
            var units = PlcOps.DeclaredUnits(MotorSource + "\nFUNCTION Scale : Real\nEND_FUNCTION\nDATA_BLOCK \"Line Data\"\nEND_DATA_BLOCK");
            Assert.Equal(new[] { "MotorData", "Motor_Control", "Scale", "Line Data" }, units.Select(u => (string)u["name"]));
            Assert.Equal("FUNCTION_BLOCK", units[1]["kind"]);
        }

        [Fact]
        public void Late_binding_converts_arguments()
        {
            Assert.True(Late.TryConvert("WithDefaults, WithReadOnly", OpennessRuntime.RequireType("Siemens.Engineering.ExportOptions"), out var flags, out _));
            Assert.Equal(3, (int)flags);

            var igs = OpennessRuntime.RequireType("Siemens.Engineering.SW.ExternalSources.IGenerateSource");
            var enumerableOfIgs = typeof(IEnumerable<>).MakeGenericType(igs);
            Assert.False(Late.TryConvert(new object[] { "not a block" }, enumerableOfIgs, out _, out _));
            Assert.True(Late.TryConvert(new object[0], enumerableOfIgs, out var empty, out _));
            Assert.True(enumerableOfIgs.IsInstanceOfType(empty));

            var ex = Assert.Throws<LateBindingException>(() => Late.Call(new object(), "Frobnicate", 1));
            Assert.Contains("does not offer something the bridge needs for this. Do this step in TIA Portal", ex.Message);   // plain first,
            Assert.EndsWith("(missing: method with 1 argument(s) 'Frobnicate' of System.Object).", ex.Message);                                  // the names for the report last
        }

        [Fact]
        public void After_an_upgrade_the_answer_names_the_new_project_and_everything_uses_it()
        {
            // reviewer, 2026-12-07: V21 wrote the upgrade to a new "<folder>_V21" folder, not in place
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            Call("tia_close_project", new JsonObject { ["save"] = true });
            var original = Path.Combine(workDir, "Line1", "Line1.ap19");
            var originalText = File.ReadAllText(original);

            var opened = Call("tia_open_project", new JsonObject { ["path"] = original, ["upgrade"] = true })!;
            var upgraded = Path.Combine(workDir, "Line1_V21", "Line1_V21.ap19");
            Assert.Equal(upgraded, opened["path"]!.GetValue<string>());
            Assert.Equal(original, opened["upgraded_from"]!.GetValue<string>());
            var note = opened["note"]!.GetValue<string>();
            Assert.Contains("wrote the upgraded project to " + upgraded, note);
            Assert.Contains("use that path from now on", note);
            Assert.Contains("The original " + original + " stays as it was", note);
            Assert.Equal(originalText, File.ReadAllText(original));

            Assert.Equal(upgraded, Call("tia_project_info")!["project"]!["path"]!.GetValue<string>());
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            var stagingRoot = Staging.Root;
            Staging.Root = Path.Combine(workDir, "staging");
            Staging.Forced = true;
            try
            {
                Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Up\" : Void\nBEGIN\nEND_FUNCTION\n" });
                var staged = Assert.Single(Staging.List(pendingOnly: true));
                Assert.Equal(upgraded, staged.ProjectPath);                                            // a later apply goes to the upgraded one
                Assert.Equal("Line1_V21", staged.Project);
            }
            finally { Staging.Forced = null; Staging.Root = stagingRoot; }

            // opening the upgraded project again is no upgrade: nothing is said about one
            Call("tia_close_project", new JsonObject { ["save"] = false });
            Assert.Null(Call("tia_open_project", new JsonObject { ["path"] = upgraded })!["upgraded_from"]);
        }

        [Fact]
        public void An_argument_a_tool_does_not_have_is_named_and_a_write_with_one_is_refused()
        {
            // found 2026-12-22: tia_list_tags with name_contains answered with every table as if it had filtered
            ConnectWithPlc();
            Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Tags", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_a", ["data_type"] = "Bool", ["address"] = "%M1.0" }) });
            var right = Call("tia_list_tags", new JsonObject { ["table"] = "ZZ_Tags" })!.AsObject();
            Assert.False(right.ContainsKey("argument_not_used"));
            var wrong = Call("tia_list_tags", new JsonObject { ["table"] = "ZZ_Tags", ["name_contains"] = "xyz" })!.AsObject();
            Assert.Equal("argument_not_used", wrong.First().Key);
            Assert.StartsWith("tia_list_tags has no argument 'name_contains'; it has: ", wrong["argument_not_used"]!.GetValue<string>());
            wrong.Remove("argument_not_used");
            Assert.Equal(right.ToJsonString(), wrong.ToJsonString());                             // the answer itself is as before
            Assert.DoesNotContain("argument_not_used", CallRaw("tia_list_tags", new JsonObject { ["name_contains"] = null }).text);     // sent as null: not given

            foreach (var tool in server.Tools.Where(t => t.Writes))
            {
                var args = new JsonObject { ["zz_no_such"] = 1 };
                var (isError, text) = CallRaw(tool.Name, args);
                Assert.True(isError, tool.Name);
                Assert.Contains(tool.Name + " has no argument 'zz_no_such'", text);
            }
            Assert.Equal("Demo", Call("tia_project_info")!["project"]!["name"]!.GetValue<string>());           // tia_close_project was among them
        }
    }
}
