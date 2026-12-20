using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.App;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class ProjectTreeTests : IDisposable
    {
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-tree-tests", Guid.NewGuid().ToString("N"));

        public ProjectTreeTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Directory.CreateDirectory(dir);
            Backups.Root = Path.Combine(dir, "backups");
            ActivityJournal.FilePath = Path.Combine(dir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(dir, "changes.jsonl");
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
        }

        public void Dispose()
        {
            session.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }

        void Call(string tool, JsonObject args)
        {
            var response = server.HandleLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } }.ToJsonString());
            Assert.False(response!["result"]!["isError"]!.GetValue<bool>(), response.ToJsonString());
        }

        [Fact]
        public void A_tab_and_a_search_row_name_the_PLC_only_when_there_is_more_than_one()
        {
            // two mirror PLCs, 2026-12-20: the rows and tabs of the same block in both looked alike
            var root = new TreeItem { Kind = TreeKind.Project, Name = "P" };
            Assert.Equal(0, ProjectTree.PlcCount(null));
            root.Children.Add(new TreeItem { Kind = TreeKind.Plc, Name = "PLC_1", Plc = "PLC_1" });
            Assert.Equal("Main", ProjectTree.NameWithPlc("Main", "PLC_1", ProjectTree.PlcCount(root)));
            root.Children.Add(new TreeItem { Kind = TreeKind.Plc, Name = "PLC_2", Plc = "PLC_2" });
            Assert.Equal("Main (PLC_1)", ProjectTree.NameWithPlc("Main", "PLC_1", ProjectTree.PlcCount(root)));
            Assert.Equal("Main (PLC_2)", ProjectTree.NameWithPlc("Main", "PLC_2", ProjectTree.PlcCount(root)));
            Assert.Equal("Main", ProjectTree.NameWithPlc("Main", null, 2));
        }

        [Fact]
        public void Tree_shows_plcs_folders_blocks_types_and_tag_tables_and_opens_them()
        {
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_write_source", new JsonObject { ["source"] = "TYPE \"MotorData\"\nSTRUCT\nSpeed : Real;\nEND_STRUCT;\nEND_TYPE\nFUNCTION_BLOCK \"Motor\"\nBEGIN\nEND_FUNCTION_BLOCK\n" });
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = "Conveyors", ["xml"] = "<Document><SW.Blocks.FB Name=\"Belt_LAD\" Language=\"LAD\" /></Document>" });
            Call("tia_write_tags", new JsonObject { ["table"] = "Motors", ["tags"] = new JsonArray(new JsonObject { ["name"] = "M1", ["data_type"] = "Bool", ["address"] = "%Q0.0" }) });

            var root = ProjectTree.Build(session);
            Assert.Equal(TreeKind.Project, root.Kind);
            Assert.Equal("Line1", root.Name);
            var plc = Assert.Single(root.Children);
            Assert.Equal(TreeKind.Plc, plc.Kind);
            Assert.Equal(new[] { "Program blocks", "PLC data types", "PLC tags" }, plc.Children.Select(c => c.Name));

            var blocks = plc.Children[0];
            var folder = blocks.Children.Single(c => c.Kind == TreeKind.Folder);
            Assert.Equal("Conveyors", folder.Name);
            Assert.Equal("Belt_LAD", folder.Children.Single().Name);
            var motor = blocks.Children.Single(c => c.Name == "Motor");
            Assert.Equal("FB1 · SCL", motor.Detail);
            Assert.Equal("MotorData", plc.Children[1].Children.Single().Name);
            Assert.Contains(plc.Children[2].Children, t => t.Name == "Motors" && t.Detail == "1 tags");
            Assert.Contains(plc.Children[2].Children, t => t.Name == "Default tag table" && t.Detail.Contains("default"));

            // opening: SCL -> source, LAD -> XML export, UDT -> source, tag table -> rows
            Assert.Contains("FUNCTION_BLOCK \"Motor\"", ProjectTree.Open(session, motor).Source);
            Assert.Contains("Belt_LAD", ProjectTree.Open(session, folder.Children.Single()).Xml);
            Assert.NotNull(ProjectTree.Open(session, plc.Children[1].Children.Single()).Source);
            var tags = ProjectTree.Open(session, plc.Children[2].Children.Single(t => t.Name == "Motors")).Tags;
            Assert.Equal("%Q0.0", tags.Single()["address"]);
        }

        [Fact]
        public void A_big_STL_or_SCL_block_opens_whole_in_the_app()
        {
            // found 2026-12-20: for Claude a big block is left out or comes in parts; the app asked the same way and could not show it
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = "<Document><SW.Blocks.FC Name=\"Big_STL\" Language=\"STL\" /></Document>" });
            var stl = PlcOps.RequireBlockOrType(session.ResolvePlc(null), "Big_STL").Item;
            stl.GetType().GetField("Source", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(stl, "FUNCTION \"Big_STL\" : Void\n" + string.Concat(Enumerable.Repeat("A #a;\n= #b;\n", 2000)) + "END_FUNCTION\n");
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"Big_SCL\"\nBEGIN\n" + string.Concat(Enumerable.Repeat("   #a := #b;  // a line\n", 4000)) + "   #last := TRUE;\nEND_FUNCTION_BLOCK\n" });

            var blocks = ProjectTree.Build(session).Children.Single().Children[0];
            Assert.Contains("END_FUNCTION", ProjectTree.Open(session, blocks.Children.Single(b => b.Name == "Big_STL")).Source);
            Assert.Contains("#last := TRUE;", ProjectTree.Open(session, blocks.Children.Single(b => b.Name == "Big_SCL")).Source);
        }
    }
}
