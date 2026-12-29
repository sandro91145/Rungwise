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
    /// Each tool's most likely wrong input (missing argument, unknown PLC / block / table, wrong type, no project open):
    /// the call fails, nothing is changed, and the message says what to do next.
    /// </summary>
    public class ErrorPathTests : IDisposable
    {
        readonly TiaSession session;
        readonly McpServer server;
        readonly string workDir;
        int nextId = 1;

        public ErrorPathTests()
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

        (bool isError, string text) Call(string tool, string args)
        {
            var request = new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = nextId++, ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = JsonNode.Parse(args) },
            };
            var response = Assert.IsType<JsonObject>(server.HandleLine(request.ToJsonString()));
            Assert.Null(response["error"]);
            var result = response["result"]!.AsObject();
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        [Fact]
        public void An_archive_or_a_file_that_is_no_project_gets_a_clear_answer()
        {
            // seen on V20 (2026-12-07): both got only "The specified path ... is invalid." from TIA Portal
            var dir = Path.Combine(Path.GetTempPath(), "tia-mcp-odd", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var archive = Path.Combine(dir, "Line 1.zap20");
                File.WriteAllText(archive, "PK");
                var (isError, text) = Call("tia_open_project", "{\"path\":" + System.Text.Json.JsonSerializer.Serialize(archive) + "}");
                Assert.True(isError);
                Assert.Contains("is a TIA Portal project archive", text);
                Assert.Contains("retrieve_to", text);
                Assert.Contains("Project > Retrieve", text);

                var fake = Path.Combine(dir, "Kein Projekt.ap20");
                File.WriteAllText(fake, "Das ist kein TIA-Projekt.");
                Assert.Contains("does not look like a TIA Portal project file", ProjectOpener.OpenFailure(fake, "The specified path is invalid."));
                // with no TIA Portal running, it is not started for such a file (V20 then waited in a modal error window)
                (isError, text) = Call("tia_open_project", "{\"path\":" + System.Text.Json.JsonSerializer.Serialize(fake) + "}");
                Assert.True(isError);
                Assert.Contains("TIA Portal was not started for it", text);
                Assert.Contains("does not look like a TIA Portal project file", text);
                var real = Path.Combine(dir, "Line1.ap20");
                File.WriteAllText(real, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n<Data Type=\"Project\" Name=\"Line1\" ProjectCompatibilityVersion=\"20.0.0.0\">");
                Assert.DoesNotContain("does not look like", ProjectOpener.OpenFailure(real, "Unable to open the project."));
                Assert.DoesNotContain("does not look like", ProjectOpener.OpenFailure(Path.Combine(dir, "missing.ap20"), "x"));   // unreadable: no guess
            }
            finally { try { Directory.Delete(dir, true); } catch { } }
        }

        [Fact]
        public void Names_over_TIA_Portals_limit_of_128_characters_are_refused_before_anything_is_staged()
        {
            // seen on V20 (2026-12-07): 128 went in; 129 failed only when applied, with "values that are not allowed" (tag,
            // folder) or "is not unique or is a reserved keyword" (member)
            WithPlc();
            string Name(int length) => "ZZ_" + new string('L', length - 3);
            var (isError, text) = Call("tia_write_tags", "{\"table\":\"ZZ_Long\",\"tags\":[{\"name\":\"" + Name(129) + "\",\"data_type\":\"Bool\",\"address\":\"%M1.0\"}]}");
            Assert.True(isError);
            Assert.Contains("at most 128 characters for a tag name (this one has 129)", text);
            Assert.False(Call("tia_write_tags", "{\"table\":\"ZZ_Long\",\"tags\":[{\"name\":\"" + Name(128) + "\",\"data_type\":\"Bool\",\"address\":\"%M1.0\"}]}").isError);

            (isError, text) = Call("tia_create_block", "{\"name\":\"ZZ_LongMember\",\"interface\":{\"input\":[\"" + Name(129) + " : Bool\"]}}");
            Assert.True(isError);
            Assert.Contains("at most 128 characters for a member name (this one has 129)", text);
            (isError, text) = Call("tia_create_block", "{\"name\":\"ZZ_LongFolder\",\"folder\":\"Tests/" + Name(129) + "\"}");
            Assert.True(isError);
            Assert.Contains("at most 128 characters for a folder name (this one has 129)", text);
            Assert.False(Call("tia_create_block", "{\"name\":\"ZZ_LongOk\",\"folder\":\"" + Name(128) + "\",\"interface\":{\"input\":[\"" + Name(128) + " : Bool\"]}}").isError);

            // a tag that TIA Portal refused is not counted as written in the change's result
            var summary = ActivityJournal.Summarize(new System.Collections.Generic.Dictionary<string, object>
            {
                ["table"] = "ZZ_Long",
                ["tags"] = new[]
                {
                    new System.Collections.Generic.Dictionary<string, object> { ["name"] = "ZZ_A", ["status"] = "created" },
                    new System.Collections.Generic.Dictionary<string, object> { ["name"] = "ZZ_B", ["status"] = "error",
                        ["error"] = "Error when calling method 'Create' of type 'Siemens.Engineering.SW.Tags.PlcTagComposition'.\r\n\r\nAn attempt was made to create an object and initialize it with values that are not allowed." },
                },
            });
            Assert.Equal("1 tag written to ZZ_Long, 1 failed (ZZ_B: An attempt was made to create an object and initialize it with values that are not allowed.)", summary);

            // seen on V20 (2026-12-14): a change to an existing table said only "1 backup", also when a tag was refused
            Assert.Equal("1 tag written to IO, 1 failed (Main: It already exists.) · 1 backup", ActivityJournal.Summarize(new System.Collections.Generic.Dictionary<string, object>
            {
                ["table"] = "IO",
                ["tags"] = new[]
                {
                    new System.Collections.Generic.Dictionary<string, object> { ["name"] = "ZZ_A", ["status"] = "updated" },
                    new System.Collections.Generic.Dictionary<string, object> { ["name"] = "Main", ["status"] = "error", ["error"] = "Error.\r\n\r\nIt already exists." },
                },
                ["backup"] = new System.Collections.Generic.Dictionary<string, object> { ["id"] = "b1" },
            }));
        }

        [Fact]
        public void A_missing_right_in_a_protected_project_says_which_right_and_what_to_do()
        {
            WithPlc();
            var refused = OpennessRuntime.RequireType("Siemens.Engineering.SW.Tags.PlcTagTableComposition").GetField("RefusedRight");
            refused.SetValue(null, "Edit project via Openness API");
            try
            {
                var (isError, text) = Call("tia_write_tags", "{\"table\":\"ZZ_Rights\",\"tags\":[{\"name\":\"ZZ_Bit\",\"data_type\":\"Bool\",\"address\":\"%M20.0\"}]}");
                Assert.True(isError);
                Assert.Contains("does not have the right 'Edit project via Openness API'", text);
                Assert.Contains("tia_open_project with user=", text);
                Assert.Contains("tia_portal", text);   // TIA Portal's own words are kept

                // a staged change that fails the same way keeps that explanation as its result
                var e = (Exception)Activator.CreateInstance(OpennessRuntime.RequireType("Siemens.Engineering.FunctionRightNotFoundException"),
                    "The current user needs the function right 'Open the project with read and write rights' to execute this operation.");
                var result = Staging.FailureText(new System.Reflection.TargetInvocationException(e));
                Assert.StartsWith("TIA Portal refused this: the user logged on to this protected project does not have the right 'Open the project with read and write rights'.", result);
                Assert.Null(FunctionRights.Explain(new InvalidOperationException("Block 'X' not found.")));
            }
            finally { refused.SetValue(null, null); }
        }

        [Fact]
        public void Every_object_or_list_parameter_refuses_the_wrong_shape_and_stages_nothing()
        {
            // reviewer, 2026-12-14: after interface=[...] made an FB with no interface, every object or list parameter of every
            // tool is sent a list, an object or a plain value where the other is expected, in review mode
            WithPlc();
            Staging.Root = Path.Combine(workDir, "staging");
            Staging.Forced = true;
            try
            {
                var tools = server.HandleLine("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}")!["result"]!["tools"]!.AsArray();
                var checkedParameters = 0;
                foreach (var tool in tools)
                {
                    var name = tool!["name"]!.GetValue<string>();
                    var schema = tool["inputSchema"]!;
                    var properties = schema["properties"]?.AsObject();
                    if (properties == null) continue;
                    var required = schema["required"]?.AsArray().Select(r => r!.GetValue<string>()).ToList() ?? new System.Collections.Generic.List<string>();
                    foreach (var property in properties)
                    {
                        var parameter = property.Key;
                        var spec = property.Value;
                        var type = spec!["type"]?.ToString();
                        if (type != "object" && type != "array") continue;
                        checkedParameters++;
                        var wrong = type == "object"
                            ? new JsonNode[] { new JsonArray(new JsonObject { ["a"] = 1 }), JsonValue.Create("text"), JsonValue.Create(5), JsonValue.Create(true) }
                            : new JsonNode[] { new JsonObject { ["a"] = 1 }, JsonValue.Create("text"), JsonValue.Create(5),
                                               new JsonArray(JsonValue.Create(5)), new JsonArray(JsonValue.Create("text")) };
                        foreach (var value in wrong)
                        {
                            var args = new JsonObject();
                            foreach (var r in required.Where(r => r != parameter))
                                args[r] = properties[r]!["type"]?.ToString() == "integer" ? JsonValue.Create(1) : JsonValue.Create("ZZ_Shape");
                            args[parameter] = value;
                            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = name, ["arguments"] = args } };
                            var response = server.HandleLine(request.ToJsonString())!;
                            var text = response["error"]?["message"]?.GetValue<string>() ?? response["result"]!["content"]![0]!["text"]!.GetValue<string>();
                            var refused = response["error"] != null || response["result"]!["isError"]!.GetValue<bool>();
                            var what = name + " " + parameter + "=" + value.ToJsonString() + ": " + text;
                            Assert.True(refused, what);
                            Assert.Matches("Nothing was (changed|written)", text);
                            Assert.DoesNotContain("\"exception\"", text);
                            Assert.Empty(Staging.List(pendingOnly: true));
                        }
                    }
                }
                Assert.True(checkedParameters >= 4, "only " + checkedParameters + " object or list parameters found");   // tags, edits, interface, parameters
                Assert.Equal(0, JsonNode.Parse(Call("tia_list_blocks", "{}").text)!["count"]!.GetValue<int>());
            }
            finally { Staging.Forced = null; Staging.Root = TestIsolation.StagingRoot; }
        }

        [Theory]
        [InlineData("{\"name\":\"tia_write_source\",\"arguments\":[{\"source\":\"x\"}]}", "the arguments of tia_write_source must be an object", "a list")]
        [InlineData("{\"name\":\"tia_write_source\",\"arguments\":5}", "the arguments of tia_write_source must be an object", "the value 5")]
        [InlineData("{\"name\":\"tia_write_source\",\"arguments\":\"[1]\"}", "the arguments of tia_write_source must be an object", "a list")]
        [InlineData("{\"name\":\"tia_write_source\",\"arguments\":true}", "the arguments of tia_write_source must be an object", "the value true")]
        [InlineData("[{\"name\":\"tia_write_source\"}]", "'params' must be an object", "a list")]
        [InlineData("\"tia_status\"", "'params' must be an object", "the value \"tia_status\"")]
        public void Arguments_or_params_in_the_wrong_shape_get_one_clear_error_and_change_nothing(string parameters, string expected, string what)
        {
            // reviewer, 2026-12-14
            WithPlc();
            var line = "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":" + parameters + "}";
            var response = Assert.IsType<JsonObject>(server.HandleLine(line));
            Assert.Equal(7, response["id"]!.GetValue<int>());
            Assert.Equal(-32602, response["error"]!["code"]!.GetValue<int>());
            var message = response["error"]!["message"]!.GetValue<string>();
            Assert.Contains(expected, message);
            Assert.Contains(what, message);
            Assert.EndsWith("Nothing was changed.", message);
            Assert.Equal(0, JsonNode.Parse(Call("tia_list_blocks", "{}").text)!["count"]!.GetValue<int>());
        }

        [Fact]
        public void Missing_arguments_are_no_arguments_a_tool_that_needs_one_names_it()
        {
            WithPlc();
            var line = "{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"tools/call\",\"params\":{\"name\":\"tia_write_source\"}}";
            var result = Assert.IsType<JsonObject>(server.HandleLine(line))["result"]!;
            Assert.True(result["isError"]!.GetValue<bool>());
            Assert.Contains("'source'", result["content"]![0]!["text"]!.GetValue<string>());
            line = "{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/call\",\"params\":{\"name\":\"tia_list_blocks\"}}";
            Assert.False(Assert.IsType<JsonObject>(server.HandleLine(line))["result"]!["isError"]!.GetValue<bool>());
            Assert.Equal(0, JsonNode.Parse(Call("tia_list_blocks", "{}").text)!["count"]!.GetValue<int>());
        }

        [Fact]
        public void A_write_that_fails_after_TIA_Portal_changed_something_does_not_say_nothing_changed()
        {
            // reviewer, 2026-12-14: every refusal on a write path says whether the project was changed, partly or not
            WithPlc();
            Assert.False(Call("tia_write_source", "{\"source\":\"FUNCTION \\\"ZZ_A\\\" : Void\\nVERSION : 0.1\\nBEGIN\\nEND_FUNCTION\\n\"}").isError);
            var block = PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_A")!.Item;
            Siemens.Engineering.FakeHooks.Changing = what =>
            {
                block.GetType().GetProperty("ModifiedDate")!.SetValue(block, DateTime.Now.AddMinutes(1));   // TIA Portal changed it, then failed
                throw new InvalidOperationException("The disk is full.");
            };
            try
            {
                var (isError, text) = Call("tia_delete_block", "{\"name\":\"ZZ_A\"}");
                Assert.True(isError);
                Assert.Contains("The disk is full. TIA Portal may have changed part of it before this stopped", text);
                Assert.DoesNotContain("Nothing was changed", text);
            }
            finally { Siemens.Engineering.FakeHooks.Changing = null; }
            var (refused, why) = Call("tia_delete_block", "{\"name\":\"ZZ_Nope\"}");   // the next call starts afresh
            Assert.True(refused);
            Assert.EndsWith("Nothing was changed.", why);
        }

        [Fact]
        public void A_read_tool_refusal_is_left_as_it_is()
        {
            WithPlc();
            var (isError, text) = Call("tia_read_block", "{\"name\":\"ZZ_Nope\"}");
            Assert.True(isError);
            Assert.DoesNotContain("Nothing was changed", text);
        }

        void WithPlc()
        {
            Assert.False(Call("tia_connect", "{\"mode\":\"start\",\"with_ui\":false}").isError);
            Assert.False(Call("tia_create_project", "{\"directory\":" + JsonValue.Create(workDir).ToJsonString() + ",\"name\":\"Demo\"}").isError);
            Assert.False(Call("tia_add_device", "{\"type_identifier\":\"OrderNumber:6ES7 516-3AN02-0AB0/V2.9\",\"name\":\"PLC_1\"}").isError);
        }

        // tool, arguments, a part of the answer that says what to do next. Without a TIA Portal or project:
        [Theory]
        [InlineData("tia_project_info", "{}", "tia_connect")]
        [InlineData("tia_list_plcs", "{}", "tia_connect")]
        [InlineData("tia_list_blocks", "{}", "tia_connect")]
        [InlineData("tia_save_project", "{}", "tia_connect")]
        [InlineData("tia_close_project", "{}", "tia_connect")]
        [InlineData("tia_open_project", "{}", "Missing required argument 'path'")]
        [InlineData("tia_open_project", "{\"path\":\"C:/nowhere/x.ap20\"}", "Give the full path of the project file")]
        [InlineData("tia_connect", "{\"mode\":\"bogus\"}", "'mode' must be 'attach'")]
        [InlineData("tia_connect", "{\"process_id\":99999}", "tia_list_processes")]
        [InlineData("tia_connect", "{\"process_id\":\"first\"}", "must be a whole number")]
        [InlineData("tia_status", "{\"wait_seconds\":\"abc\"}", "must be a whole number")]
        [InlineData("tia_discard_pending_change", "{\"id\":\"nope\"}", "tia_pending_changes lists them")]
        [InlineData("tia_apply_pending_change", "{\"id\":\"nope\"}", "tia_pending_changes lists them")]
        [InlineData("tia_restore_backup", "{\"id\":\"nope\"}", "tia_list_backups")]
        public void Without_a_project_a_wrong_call_says_what_to_do(string tool, string args, string hint) => Refused(tool, args, hint);

        // with a project and one PLC (PLC_1, no blocks)
        [Theory]
        [InlineData("tia_create_project", "{\"directory\":\"C:/x\"}", "Missing required argument 'name'")]
        [InlineData("tia_add_device", "{\"type_identifier\":\"bogus\",\"name\":\"PLC_2\"}", "OrderNumber:6ES7 516-3AN02-0AB0/V2.9")]
        [InlineData("tia_list_blocks", "{\"plc\":\"NoSuchPlc\"}", "Available: PLC_1")]
        [InlineData("tia_read_block", "{\"name\":\"Nope\"}", "Use tia_list_blocks")]
        [InlineData("tia_read_block", "{}", "Missing required argument 'name'")]
        [InlineData("tia_read_block", "{\"name\":\"Nope\",\"whole\":\"yes please\"}", "must be true or false")]
        [InlineData("tia_write_source", "{}", "Missing required argument 'source'")]
        [InlineData("tia_write_source", "{\"source\":\"this is not SCL\"}", "FUNCTION_BLOCK")]
        [InlineData("tia_compile", "{\"block\":\"Nope\"}", "Use tia_list_blocks")]
        [InlineData("tia_delete_block", "{\"name\":\"Nope\"}", "Use tia_list_blocks")]
        [InlineData("tia_restore_backup", "{\"id\":\"nope\"}", "Use tia_list_backups")]
        [InlineData("tia_find_references", "{}", "Missing required argument 'operand'")]
        [InlineData("tia_find_references", "{\"operand\":\"X\",\"limit\":\"all\"}", "must be a whole number")]
        [InlineData("tia_list_tags", "{\"table\":\"Nope\"}", "tia_list_tags without 'table' lists the tag tables")]
        [InlineData("tia_write_tags", "{\"tags\":[{\"name\":\"X\",\"data_type\":\"Int\",\"address\":\"%M1.3\"}]}", "use %MW1")]
        [InlineData("tia_write_tags", "{\"tags\":\"X\"}", "must be a list ([...]), not the value")]
        [InlineData("tia_write_tags", "{\"tags\":[{\"name\":\"ZZ_Ok\",\"data_type\":\"Bool\",\"address\":\"%M1.0\"},{\"name\":\"\",\"address\":\"\"}]}", "tag 2 has no name")]
        [InlineData("tia_export_xml", "{\"name\":\"Nope\"}", "Use tia_list_blocks")]
        [InlineData("tia_import_xml", "{\"xml\":\"<bad\"}", "Missing required argument 'kind'")]
        [InlineData("tia_delete_tag_table", "{\"table\":\"Nope\"}", "tia_list_tags lists the tag tables")]
        [InlineData("tia_delete_folder", "{\"folder\":\"Nope\"}", "tia_list_blocks lists the folders")]
        [InlineData("tia_copy_block", "{\"source\":\"Nope\",\"new_name\":\"X\"}", "Use tia_list_blocks")]
        [InlineData("tia_read_networks", "{\"name\":\"Nope\"}", "Use tia_list_blocks")]
        [InlineData("tia_edit_networks", "{\"name\":\"Nope\",\"edits\":[]}", "at least one edit")]
        [InlineData("tia_create_block", "{\"name\":\"X\",\"language\":\"SCL\"}", "for SCL use tia_write_source")]
        [InlineData("tia_create_block", "{\"name\":\"Y\",\"type\":\"OB\"}", "use tia_write_source")]
        [InlineData("tia_create_block", "{\"name\":\"Z\",\"number\":\"next\"}", "must be a whole number")]
        [InlineData("tia_create_block", "{\"name\":\"ZZ_I1\",\"type\":\"FB\",\"interface\":[{\"name\":\"a\",\"type\":\"Bool\"}]}", "must be an object (sections, e.g.")]   // the whole run, 2026-12-10
        [InlineData("tia_create_block", "{\"name\":\"ZZ_I2\",\"interface\":\"Enable : Bool\"}", "not the value")]
        [InlineData("tia_create_block", "{\"name\":\"ZZ_I3\",\"interface\":5}", "not the value 5")]
        [InlineData("tia_add_call", "{\"block\":\"Main\",\"call\":\"Other\",\"parameters\":[\"x\"]}", "'parameters' must be an object")]
        [InlineData("tia_add_call", "{\"block\":\"Nope\",\"call\":\"Other\"}", "Use tia_list_blocks")]
        [InlineData("tia_discard_pending_change", "{\"id\":\"nope\"}", "tia_pending_changes lists them")]
        [InlineData("tia_apply_pending_change", "{\"id\":\"nope\"}", "tia_pending_changes lists them")]
        public void With_a_project_a_wrong_call_says_what_to_do_and_changes_nothing(string tool, string args, string hint)
        {
            WithPlc();
            Refused(tool, args, hint);
            var blocks = JsonNode.Parse(Call("tia_list_blocks", "{}").text)!;
            Assert.Equal(0, blocks["count"]!.GetValue<int>());
            Assert.Equal(0, JsonNode.Parse(Call("tia_pending_changes", "{}").text)!["pending"]!.GetValue<int>());
            Assert.Single(JsonNode.Parse(Call("tia_list_plcs", "{}").text)!.AsArray());
        }

        void Refused(string tool, string args, string hint)
        {
            var (isError, text) = Call(tool, args);
            Assert.True(isError, tool + " " + args + " did not fail: " + text);
            Assert.Contains(hint, text);
            Assert.DoesNotContain("  ", text);                 // no gap where a version or name is missing
            Assert.DoesNotContain("\"exception\"", text);      // a message, not Openness' exception
            if (ToolCatalog.Build(session, readOnly: false).Any(t => t.Name == tool && t.Writes))                // a write path says whether the project changed (reviewer, 2026-12-14)
                Assert.True(WhatChanged.IsSaid(text), tool + " " + args + " does not say whether anything changed: " + text);
        }
    }
}
