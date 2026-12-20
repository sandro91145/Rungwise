using System;
using System.Collections.Generic;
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
    /// Every write tool × every kind of safety object, with and without review mode: each cell is refused, nothing is
    /// staged and nothing changes. (SafetyTests checks the messages one by one; this is the complete table.)
    /// </summary>
    public class SafetyMatrixTests : IDisposable
    {
        readonly string workDir;
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;

        public SafetyMatrixTests()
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
            Staging.Forced = false;
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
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

        JsonNode Call(string tool, JsonObject args)
        {
            var (error, text) = CallRaw(tool, args);
            Assert.False(error, tool + " failed: " + text);
            return text.TrimStart().StartsWith("{") || text.TrimStart().StartsWith("[") ? JsonNode.Parse(text) : JsonValue.Create(text);
        }

        (bool error, string text) CallRaw(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = server.HandleLine(request.ToJsonString())!["result"]!;
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        PlcRef Plc => session.ResolvePlc(null);

        static string Block(string kind, string name, int number, string language = "LAD") =>
            "<Document><SW.Blocks." + kind + " ID=\"0\"><AttributeList><Name>" + name + "</Name><Number>" + number + "</Number>" +
            "<ProgrammingLanguage>" + language + "</ProgrammingLanguage></AttributeList></SW.Blocks." + kind + "></Document>";

        static string Source(string kind, string name) => kind switch
        {
            "FB" => "FUNCTION_BLOCK \"" + name + "\"\nBEGIN\nEND_FUNCTION_BLOCK\n",
            "FC" => "FUNCTION \"" + name + "\" : Void\nBEGIN\nEND_FUNCTION\n",
            "OB" => "ORGANIZATION_BLOCK \"" + name + "\"\nBEGIN\nEND_ORGANIZATION_BLOCK\n",
            _ => "DATA_BLOCK \"" + name + "\"\nNON_RETAIN\nSTRUCT\n   X : Bool;\nEND_STRUCT;\nBEGIN\nEND_DATA_BLOCK\n",
        };

        static JsonObject Tag(string name, string type, string address, string comment = null)
        {
            var o = new JsonObject { ["name"] = name, ["data_type"] = type, ["address"] = address };
            if (comment != null) o["comment"] = comment;
            return o;
        }

        static string TagTableXml(string table, string tag, string address) =>
            "<Document><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>" + table + "</Name></AttributeList><ObjectList><SW.Tags.PlcTag ID=\"1\">" +
            "<AttributeList><DataTypeName>Bool</DataTypeName><LogicalAddress>" + address + "</LogicalAddress><Name>" + tag + "</Name></AttributeList>" +
            "</SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable></Document>";

        void SetLanguage(string name, string language)
        {
            var item = PlcOps.FindBlockOrType(Plc, name)!.Item;
            var p = item.GetType().GetProperty("ProgrammingLanguage")!;
            p.SetValue(item, Enum.Parse(p.PropertyType, language));
        }

        /// <summary>The blocks of a safety program, all in folder 'Safety'. Returns the target's backup id (taken while it was standard).</summary>
        string BlockTarget(string target, bool stage, out string kind, out string name, out string pendingId)
        {
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block("FC", "Standard_Fc", 5) });
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = "Safety", ["xml"] = Block("FB", "F_Base", 99) });
            (kind, name) = target switch
            {
                "F_LAD block" => ("FB", "F_Logic"),
                "F_FBD block" => ("FC", "F_Calc"),
                "F_DB" => ("GlobalDB", "F_Data"),
                "F-OB of a runtime group" => ("OB", "FOB_RTG1"),
                "block named only by a runtime group" => ("GlobalDB", "RTG1SysInfo"),
                _ => ("FB", "Std_Fb"),                                     // safety administration unreadable
            };
            string backup = null;
            pendingId = null;
            var exists = target != "block named only by a runtime group";   // on V20 a system block, not among the program blocks
            if (exists)
            {
                var number = kind == "OB" ? 123 : 200;
                var language = kind == "GlobalDB" ? "DB" : kind == "OB" ? "SCL" : "LAD";
                Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = "Safety", ["xml"] = Block(kind, name, number, language) });
                backup = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(kind, name, number, language) })!["backup"]!["id"]!.GetValue<string>();
                if (stage)
                {
                    Staging.Forced = true;
                    pendingId = Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(kind, name, number, language) })!["pending_change"]!["id"]!.GetValue<string>();
                    Staging.Forced = false;
                }
            }
            SetLanguage("F_Base", "F_LAD");                                // the PLC has a safety program in every case
            if (target == "F_LAD block") SetLanguage(name, "F_LAD");
            if (target == "F_FBD block") SetLanguage(name, "F_FBD");
            if (target == "F_DB") SetLanguage(name, "F_DB");
            Late.Call(Plc.Software, "AddSafetyRuntimeGroup", "FOB_RTG1", "Main_Safety_RTG1", "Main_Safety_RTG1_DB", "RTG1SysInfo");
            if (target == "safety administration unreadable") Late.Set(Plc.Software, "SafetyUnreadable", true);
            return backup;
        }

        public static IEnumerable<object[]> BlockCells() =>
            from target in new[] { "F_LAD block", "F_FBD block", "F_DB", "F-OB of a runtime group", "block named only by a runtime group", "safety administration unreadable" }
            from review in new[] { false, true }
            select new object[] { target, review };

        [Theory]
        [MemberData(nameof(BlockCells))]
        public void Every_block_write_tool_is_refused(string target, bool review)
        {
            var backup = BlockTarget(target, stage: review, out var kind, out var name, out var pendingId);
            var exists = backup != null;
            var cells = new List<(string tool, JsonObject args)>
            {
                ("tia_write_source", new JsonObject { ["source"] = Source(kind, name) }),
                ("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = Block(kind, name, 210, kind == "GlobalDB" ? "DB" : "LAD") }),
            };
            if (!exists)                                                   // an existing name is refused as "already exists" anyway
            {
                cells.Add(("tia_create_block", new JsonObject { ["name"] = name, ["type"] = "FB", ["language"] = "LAD" }));
                cells.Add(("tia_copy_block", new JsonObject { ["source"] = "Standard_Fc", ["new_name"] = name }));
            }
            else
            {
                cells.Add(("tia_edit_networks", new JsonObject { ["name"] = name, ["edits"] = new JsonArray(new JsonObject { ["action"] = "delete", ["network"] = 1 }) }));
                cells.Add(("tia_add_call", new JsonObject { ["block"] = name, ["call"] = "Standard_Fc" }));
                cells.Add(("tia_copy_block", new JsonObject { ["source"] = name, ["new_name"] = name + "_Copy" }));
                cells.Add(("tia_delete_block", new JsonObject { ["name"] = name }));
                cells.Add(("tia_delete_folder", new JsonObject { ["folder"] = "Safety" }));
                cells.Add(("tia_restore_backup", new JsonObject { ["id"] = backup }));
            }
            if (pendingId != null) cells.Add(("tia_apply_pending_change", new JsonObject { ["id"] = pendingId }));
            RunCells(cells, review, target);
        }

        /// <summary>Tags: 'F-I/O tag' (a fail-safe module at %I/%Q 4010…4015) or 'I/O not checkable' (safety program, no F module found).</summary>
        public static IEnumerable<object[]> TagCells() =>
            from target in new[] { "F-I/O tag", "I/O not checkable" }
            from review in new[] { false, true }
            select new object[] { target, review };

        [Theory]
        [MemberData(nameof(TagCells))]
        public void Every_tag_write_tool_is_refused(string target, bool review)
        {
            var address = target == "F-I/O tag" ? "%I4012.0" : "%I0.0";
            Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("Box_PI_F", "Byte", address.Replace(".0", "").Replace("%I", "%IB"))) });
            // a backup of the table (made while nothing was fail-safe): delete it and restore it once
            var backup = Call("tia_delete_tag_table", new JsonObject { ["table"] = "Door_Box" })!["backup"]!["id"]!.GetValue<string>();
            Call("tia_restore_backup", new JsonObject { ["id"] = backup });
            string pendingId = null;
            if (review)
            {
                Staging.Forced = true;
                pendingId = Call("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("Later", "Bool", address.Replace(".0", ".5"))) })!["pending_change"]!["id"]!.GetValue<string>();
                Staging.Forced = false;
            }
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["folder"] = "Safety", ["xml"] = Block("FB", "F_Base", 99) });
            SetLanguage("F_Base", "F_LAD");
            Late.Call(Plc.Software, "AddSafetyRuntimeGroup", "FOB_RTG1", "Main_Safety_RTG1", "Main_Safety_RTG1_DB", "RTG1SysInfo");
            if (target == "F-I/O tag")
                Late.Call(Late.Get(session.Project, "Devices"), "CreateFailsafeStation", "ET200SP_F", Plc.DeviceItem, 4010, 48, 4010, 48);
            TiaMcpBridge.Tia.Safety.ForgetIo(session.Project);

            var cells = new List<(string tool, JsonObject args)>
            {
                ("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("New_Bit", "Bool", address.Replace(".0", ".3"))) }),
                ("tia_write_tags", new JsonObject { ["table"] = "Door_Box", ["tags"] = new JsonArray(Tag("Box_PI_F", "", "", "new comment")) }),
                ("tia_write_tags", new JsonObject { ["table"] = "Other", ["tags"] = new JsonArray(Tag("Moved_Here", "Bool", address.Replace(".0", ".7"))) }),
                ("tia_delete_tag_table", new JsonObject { ["table"] = "Door_Box" }),
                ("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] = TagTableXml("Sneaky", "Sneaky_Bit", address.Replace(".0", ".1")) }),
                ("tia_restore_backup", new JsonObject { ["id"] = backup }),
            };
            if (pendingId != null) cells.Add(("tia_apply_pending_change", new JsonObject { ["id"] = pendingId }));
            RunCells(cells, review, target);
        }

        /// <summary>Calls every cell; each must be refused for a safety reason, and afterwards nothing changed and nothing new waits.</summary>
        void RunCells(List<(string tool, JsonObject args)> cells, bool review, string target)
        {
            Staging.Forced = review;
            string Snapshot() =>
                Call("tia_list_blocks", new JsonObject())!.ToJsonString() + "\n" +
                Call("tia_list_tags", new JsonObject())!.ToJsonString() + "\n" +
                // a refused apply leaves the change in the list as "failed", with the error: never applied, nothing new staged
                string.Join("\n", Staging.List().Select(i => i.Id + (i.Status == "applied" ? " applied" : " not applied")));
            var before = Snapshot();
            var failures = new List<string>();
            foreach (var (tool, args) in cells)
            {
                var (error, text) = CallRaw(tool, args);
                var safety = text.IndexOf("safety", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("fail-safe", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!error || !safety) failures.Add(target + (review ? " (review)" : "") + " · " + tool + " " + args.ToJsonString() + " → " + (error ? "refused, but not for safety: " : "NOT refused: ") + text);
            }
            Assert.True(failures.Count == 0, string.Join("\n\n", failures));
            Assert.Equal(before, Snapshot());
        }
    }
}
