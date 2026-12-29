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
    /// <summary>Folders whose name holds a slash, next to folders in folders (backlog item 20): TIA Portal takes both.</summary>
    public class FolderPathTests : IDisposable
    {
        const string One = "ZZ%2FPumps";       // one folder, named "ZZ/Pumps"
        const string Two = "ZZ/Pumps";         // "Pumps" inside "ZZ"

        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        public FolderPathTests()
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

        string Refused(string tool, JsonObject args)
        {
            var (error, text) = Raw(tool, args);
            Assert.True(error, text);
            return text;
        }

        static string Fc(string name) => "FUNCTION \"" + name + "\" : Void\nBEGIN\nEND_FUNCTION\n";

        void Write(string name, string folder) => Call("tia_write_source", new JsonObject { ["source"] = Fc(name), ["folder"] = folder });

        string FolderOf(string name) => Call("tia_list_blocks", new JsonObject { ["name_contains"] = name })!["items"]!.AsArray()
            .Single(i => i!["name"]!.GetValue<string>() == name)!["folder"]?.GetValue<string>() ?? "";

        string[] Listed(string folder) => Call("tia_list_blocks", new JsonObject { ["folder"] = folder })!["items"]!.AsArray()
            .Select(i => i!["name"]!.GetValue<string>()).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        /// <summary>The names TIA Portal itself holds at the top.</summary>
        string[] Top() => Late.Items(Late.Get(Late.Get(session.ResolvePlc(null).Software, "BlockGroup"), "Groups")).Select(g => Late.Str(g, "Name"))
            .Where(n => n.StartsWith("ZZ", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        [Theory]
        [InlineData("Pumps", "Pumps")]
        [InlineData("Pumps/Valves", "Pumps%2FValves")]
        [InlineData("Pumps\\Valves", "Pumps%5CValves")]
        [InlineData("/", "%2F")]
        [InlineData("100% ready", "100% ready")]                    // an ordinary percent sign stays as it is
        [InlineData("50%/2", "50%%2F2")]
        [InlineData("%2F", "%252F")]
        [InlineData("%25", "%2525")]
        [InlineData("%%2f\\%5c/", "%%252f%5C%255c%2F")]
        public void A_name_comes_back_from_its_path_as_it_was(string name, string written)
        {
            Assert.Equal(written, FolderPath.Escape(name));
            Assert.Equal(new[] { "Line", name, "End" }, FolderPath.Names("Line/" + written + "/End"));
            Assert.Equal("Line/" + written, FolderPath.Normal(FolderPath.Below("Line", name)));
        }

        [Theory]
        [InlineData("A/B", "A/B")]
        [InlineData("A\\B", "A/B")]
        [InlineData("/A//B/", "A/B")]
        [InlineData(" A / B ", "A/B")]
        [InlineData("A%2fB/C", "A%2FB/C")]
        [InlineData("/", "")]
        [InlineData(null, "")]
        public void A_path_as_people_write_it_is_read_as_before(string path, string normal) => Assert.Equal(normal, FolderPath.Normal(path));

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Both_kinds_of_folder_work_side_by_side_in_every_tool(bool staged)
        {
            void Do(string tool, JsonObject args)
            {
                Staging.Forced = staged;
                var answer = Call(tool, args);
                Staging.Forced = false;
                if (staged) Call("tia_apply_pending_change", new JsonObject { ["id"] = answer["pending_change"]!["id"]!.GetValue<string>() });
            }

            Do("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_InOne"), ["folder"] = One });
            Do("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_InTwo"), ["folder"] = Two });
            Assert.Equal(new[] { "ZZ", "ZZ/Pumps" }, Top());
            Assert.Equal(One, FolderOf("ZZ_InOne"));
            Assert.Equal(Two, FolderOf("ZZ_InTwo"));

            // the list tells them apart, and each path from it leads back to its own blocks
            var folders = Call("tia_list_blocks", new JsonObject())!["folders"]!.AsArray().Select(f => f!["folder"]!.GetValue<string>()).ToList();
            Assert.Contains(One, folders);
            Assert.Contains(Two, folders);
            Assert.Equal(new[] { "ZZ_InOne" }, Listed(One));
            Assert.Equal(new[] { "ZZ_InTwo" }, Listed(Two));
            Assert.Equal(new[] { "ZZ_InTwo" }, Listed("ZZ"));                                                // not the one that only begins so
            Assert.Equal(new[] { "ZZ_InTwo" }, Listed("ZZ\\Pumps"));                                         // an old way of writing it

            // read, write again (it stays), copy: next to the original and into the other one
            Assert.Contains("ZZ_InOne", Call("tia_read_block", new JsonObject { ["name"] = "ZZ_InOne" })!.ToJsonString());
            Do("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_InOne") });
            Assert.Equal(One, FolderOf("ZZ_InOne"));
            Do("tia_copy_block", new JsonObject { ["source"] = "ZZ_InOne", ["new_name"] = "ZZ_Copy" });
            Do("tia_copy_block", new JsonObject { ["source"] = "ZZ_InOne", ["new_name"] = "ZZ_Over", ["folder"] = Two });
            Assert.Equal(One, FolderOf("ZZ_Copy"));
            Assert.Equal(Two, FolderOf("ZZ_Over"));

            // delete and restore: back into the folder it was in, also when that is gone
            Assert.Contains("is not empty", Refused("tia_delete_folder", new JsonObject { ["folder"] = One }));
            Do("tia_delete_block", new JsonObject { ["name"] = "ZZ_Copy" });
            Do("tia_delete_block", new JsonObject { ["name"] = "ZZ_InOne" });
            Do("tia_delete_folder", new JsonObject { ["folder"] = One });
            Assert.Equal(new[] { "ZZ" }, Top());
            Assert.Equal(new[] { "ZZ_InTwo", "ZZ_Over" }, Listed(Two));
            var backup = Call("tia_list_backups", new JsonObject { ["block"] = "ZZ_InOne" })!["backups"]![0]!;
            Assert.Equal(One, backup["folder"]!.GetValue<string>());
            Do("tia_restore_backup", new JsonObject { ["id"] = backup["id"]!.GetValue<string>() });
            Assert.Equal(One, FolderOf("ZZ_InOne"));
            Assert.Equal(new[] { "ZZ", "ZZ/Pumps" }, Top());
        }

        [Fact]
        public void A_change_staged_before_this_way_of_writing_goes_where_it_went()
        {
            Staging.Forced = true;
            var id = Call("tia_write_source", new JsonObject { ["source"] = Fc("ZZ_Old"), ["folder"] = "/ZZ/Pumps/" })!["pending_change"]!["id"]!.GetValue<string>();
            Staging.Forced = false;
            var file = Directory.GetFiles(Staging.Root, id + ".json").Single();
            Assert.Contains("\"ZZ/Pumps\"", File.ReadAllText(file));                                          // as older versions wrote it
            Call("tia_apply_pending_change", new JsonObject { ["id"] = id });
            Assert.Equal(Two, FolderOf("ZZ_Old"));
            Assert.Equal(new[] { "ZZ" }, Top());
        }

        [Fact]
        public void A_folder_that_is_not_there_is_answered_with_how_to_write_a_slash()
        {
            Write("ZZ_InOne", One);
            Assert.Contains("%2F", Refused("tia_list_blocks", new JsonObject { ["folder"] = Two }));
            Assert.Contains(One, Refused("tia_list_blocks", new JsonObject { ["folder"] = Two }));
            Assert.Contains("%2F", Refused("tia_delete_folder", new JsonObject { ["folder"] = Two }));
            Assert.Contains("'folder' is required", Refused("tia_delete_folder", new JsonObject { ["folder"] = "/" }));
            Assert.Equal(new[] { "ZZ/Pumps" }, Top());
        }
    }
}
