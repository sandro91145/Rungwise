using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Offline;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The change history on the office PC (backlog item 16), on the made-up export of the offline tests.</summary>
    public class OfflineHistoryTests : IDisposable
    {
        static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Offline", "Line_Export");
        const string Blocks = "PLC_Line_A/Program blocks/";

        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", "history-" + Guid.NewGuid().ToString("N"));
        readonly string export, history;
        int nextId = 1;

        public OfflineHistoryTests()
        {
            OfflineExports.CloseAll();
            server = new McpServer(ToolCatalog.Build(session, readOnly: true), ToolCatalog.InstructionsFor(true));
            export = Path.Combine(workDir, "Line_Export");
            history = Path.Combine(workDir, "History");
            CopyAll(Fixture, export);
            Dated(new DateTime(2026, 12, 1, 6, 30, 0));
        }

        public void Dispose()
        {
            OfflineExports.CloseAll();
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        static void CopyAll(string from, string to)
        {
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to + file.Substring(from.Length))!);
                File.Copy(file, to + file.Substring(from.Length));
            }
        }

        void Dated(DateTime day) { foreach (var f in Directory.GetFiles(export, "*", SearchOption.AllDirectories)) File.SetLastWriteTime(f, day); }

        void Edit(string file, string from, string to)
        {
            var path = Path.Combine(export, file);
            var text = File.ReadAllText(path);
            Assert.Contains(from, text);
            File.WriteAllText(path, text.Replace(from, to));
        }

        (bool isError, string text) CallRaw(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = nextId++, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = Assert.IsType<JsonObject>(server.HandleLine(request.ToJsonString()))["result"]!;
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        JsonNode Call(string tool, params (string key, JsonNode value)[] args)
        {
            var (isError, text) = CallRaw(tool, Args(args));
            Assert.False(isError, text);
            return JsonNode.Parse(text)!;
        }

        string Refused(string tool, params (string key, JsonNode value)[] args)
        {
            var (isError, text) = CallRaw(tool, Args(args));
            Assert.True(isError, text);
            return text;
        }

        static JsonObject Args((string key, JsonNode value)[] args) { var o = new JsonObject(); foreach (var (k, v) in args) o[k] = v; return o; }

        JsonNode FileIt(params (string key, JsonNode value)[] more) => Call("offline_file_export", new (string, JsonNode)[] { ("export", export), ("history", history) }.Concat(more).ToArray());
        JsonNode History(params (string key, JsonNode value)[] more) => Call("offline_history", new (string, JsonNode)[] { ("history", history) }.Concat(more).ToArray());
        string[] When(string block) => History(("block", block))["objects"]![0]!["history"]!.AsArray().Select(h => h!["when"] + ": " + h["what"]).ToArray();

        /// <summary>Every file of a folder with its content and date.</summary>
        static string[] State(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => f + "|" + Convert.ToBase64String(File.ReadAllBytes(f)) + "|" + File.GetLastWriteTimeUtc(f).Ticks).ToArray();

        /// <summary>Five exports of one PLC: a change and a comment, one that lost files on the way, whole again with a change made meanwhile, one block deleted and one new.</summary>
        void FiveExports()
        {
            FileIt();
            Edit(Blocks + "Diagnostics/Line_Diag.scl", "cycleCount + 1", "cycleCount + 2");
            Edit("PLC_Line_A/PLC data types/Motor_Data.xml", "<StartValue>100</StartValue>", "<StartValue>120</StartValue>");
            Dated(new DateTime(2026, 12, 5, 6, 30, 0));
            FileIt();

            var guard = Path.Combine(export, Blocks, "Safety", "F_Guard.xml");
            var conveyor = Path.Combine(export, Blocks, "Line A", "Conveyors", "Conveyor_Ctrl.xml");
            var (guardText, conveyorText) = (File.ReadAllText(guard), File.ReadAllText(conveyor));
            File.Delete(guard);
            File.WriteAllText(conveyor, conveyorText.Substring(0, conveyorText.Length / 2));
            Dated(new DateTime(2026, 12, 9, 6, 30, 0));
            Assert.Contains("INCOMPLETE", FileIt()["incomplete"]!.GetValue<string>());

            File.WriteAllText(guard, guardText);
            File.WriteAllText(conveyor, conveyorText.Replace("<ConstantValue>1<", "<ConstantValue>2<"));
            Assert.NotEqual(conveyorText, File.ReadAllText(conveyor));
            Dated(new DateTime(2026, 12, 12, 6, 30, 0));
            FileIt();

            File.WriteAllText(Path.Combine(export, Blocks, "Diagnostics", "New_Diag.scl"), File.ReadAllText(Path.Combine(export, Blocks, "Diagnostics", "Line_Diag.scl")).Replace("Line_Diag", "New_Diag"));
            File.Delete(Path.Combine(export, Blocks, "Diagnostics", "Line_Diag.scl"));
            Dated(new DateTime(2026, 12, 20, 6, 30, 0));
            FileIt();
        }

        [Fact]
        public void Five_exports_give_the_right_history_per_block_and_missing_is_never_deleted()
        {
            FiveExports();
            Assert.Equal(new[] { "2026-12-20 06:30", "2026-12-12 06:30", "2026-12-09 06:30", "2026-12-05 06:30", "2026-12-01 06:30" }, History()["exports"]!.AsArray().Select(e => e!["exported"]!.GetValue<string>()));
            var rows = History()["exports"]!.AsArray();
            Assert.Equal("1 1 1", rows[0]!["added"] + " " + rows[0]!["deleted"] + " " + (rows[0]!["changed"]!.GetValue<int>() + 1));
            Assert.Null(rows[2]!["deleted"]);
            Assert.Equal(2, rows[2]!["missing_not_counted_as_deleted"]!.GetValue<int>());
            Assert.StartsWith("INCOMPLETE", rows[2]!["incomplete"]!.GetValue<string>());

            Assert.Equal(new[] { "between 2026-12-12 06:30 and 2026-12-20 06:30: deleted", "between 2026-12-01 06:30 and 2026-12-05 06:30: changed", "2026-12-01 06:30: in the first export" }, When("Line_Diag"));
            // changed while an incomplete export lay between: found against the one where it was seen last
            Assert.Equal(new[] { "between 2026-12-05 06:30 and 2026-12-12 06:30: changed", "between 2026-12-05 06:30 and 2026-12-09 06:30: not in this export, which is not complete: not counted as deleted",
                "2026-12-01 06:30: in the first export" }, When("Conveyor_Ctrl"));
            var guard = History(("block", "f_guard"))["objects"]![0]!;
            Assert.Equal("none since the first export of 2026-12-01 06:30", guard["last_change"]!.GetValue<string>());
            Assert.Contains("fail-safe", guard["safety"]!.GetValue<string>());
            Assert.Equal("between 2026-12-05 06:30 and 2026-12-12 06:30: there again, unchanged", When("F_Guard")[0]);

            var all = History(("block", "*"))["objects"]!.AsArray();
            Assert.Equal(new[] { "Line_Diag", "New_Diag", "Conveyor_Ctrl" }, all.Take(3).Select(o => o!["name"]!.GetValue<string>()));
            Assert.All(all.Skip(3).Where(o => o!["name"]!.GetValue<string>() != "Motor_Data"), o => Assert.Equal("none since 2026-12-01 06:30", o!["last_change"]!.GetValue<string>()));
            Assert.Contains("No block", Refused("offline_history", ("history", history), ("block", "Nothing")));
        }

        [Fact]
        public void The_report_of_an_export_is_the_ticket_table_against_the_one_before()
        {
            FiveExports();
            var report = History(("export", "2026-12-05"));
            Assert.StartsWith("## PLC_Line_A: 1 Dec 2026 → 5 Dec 2026", report["markdown"]!.GetValue<string>());
            Assert.Contains("Line_Diag", report["markdown"]!.GetValue<string>());
            Assert.Contains("20 Dec 2026", History(("export", "latest"))["markdown"]!.GetValue<string>());
            Assert.Contains("INCOMPLETE", History(("export", "2026-12-09"))["markdown"]!.GetValue<string>());
            Assert.Contains("first of this PLC", Refused("offline_history", ("history", history), ("export", "2026-12-01")));
            // the paths of a change open with the offline tools
            var change = History(("block", "Line_Diag"))["objects"]![0]!["history"]![1]!;
            var compare = Call("offline_compare", ("left", change["left"]!.GetValue<string>()), ("right", change["right"]!.GetValue<string>()), ("name", "Line_Diag"));
            Assert.Contains("cycleCount + 2", compare.ToJsonString().Replace("\\u002B", "+"));
        }

        [Fact]
        public void The_export_is_only_read_and_the_copy_is_the_same()
        {
            var before = State(export);
            var filed = FileIt();
            Assert.Equal(before, State(export));
            Assert.Equal("the first of this PLC", filed["since_the_one_before"]!.GetValue<string>());
            Assert.Equal(before.Select(s => s.Substring(export.Length)), State(filed["folder"]!.GetValue<string>()).Select(s => s.Substring(filed["folder"]!.GetValue<string>().Length)));
            // the user's open exports are theirs: the copies do not join them
            Edit(Blocks + "Diagnostics/Line_Diag.scl", "cycleCount + 1", "cycleCount + 2");
            Dated(new DateTime(2026, 12, 5));
            FileIt();
            History(("export", "latest"));
            Assert.Equal(new[] { export }, OfflineExports.Opened().Select(o => (string)o["folder"]));
        }

        [Fact]
        public void The_same_export_is_filed_once_and_one_filed_late_goes_to_its_place()
        {
            FileIt();
            Assert.StartsWith("Already in the history", FileIt()["result"]!.GetValue<string>());
            Edit(Blocks + "Diagnostics/Line_Diag.scl", "cycleCount + 1", "cycleCount + 3");
            Dated(new DateTime(2026, 12, 20));
            FileIt();
            Edit(Blocks + "Diagnostics/Line_Diag.scl", "cycleCount + 3", "cycleCount + 2");
            var late = FileIt(("date", "2026-12-10"));                             // the files say 20 December: lost on the way
            Assert.Contains("Older than 1", late["order"]!.GetValue<string>());
            Assert.Equal(new[] { "between 2026-12-10 00:00 and 2026-12-20 00:00: changed", "between 2026-12-01 06:30 and 2026-12-10 00:00: changed", "2026-12-01 06:30: in the first export" }, When("Line_Diag"));
            var changes = History(("block", "Line_Diag"))["objects"]![0]!["history"]!;
            Assert.Contains("3", changes[0]!["change"]!.GetValue<string>());
            Assert.Contains("10 Dec 2026 → 20 Dec 2026", History(("export", "latest"))["markdown"]!.GetValue<string>());
        }

        [Fact]
        public void Another_PLC_of_the_same_name_and_a_part_of_one_are_not_taken_for_a_change()
        {
            FileIt();
            foreach (var f in new[] { "Line A/Lift_Sequence.xml", "Line A/Conveyors/Belt_Calc.xml", "Line_Data.xml", "Diagnostics/Line_Diag.scl", "Line A/Conveyors/Conveyor_Ctrl.xml", "Line A/Conveyors/Conveyor_Ctrl_DB.xml" })
                File.Delete(Path.Combine(export, Blocks, f));
            Dated(new DateTime(2026, 12, 3));
            var part = FileIt();
            Assert.Contains("looks like a part of the PLC: 6 of the 14 objects", part["incomplete"]!.GetValue<string>());
            Assert.Equal(6, part["since_the_one_before"]!["missing_not_counted_as_deleted"]!.GetValue<int>());

            Directory.Delete(Path.Combine(export, "PLC_Line_A"), true);
            Directory.CreateDirectory(Path.Combine(export, Blocks));
            File.WriteAllText(Path.Combine(export, Blocks, "Pump.scl"), File.ReadAllText(Path.Combine(Fixture, Blocks, "Diagnostics", "Line_Diag.scl")).Replace("Line_Diag", "Pump"));
            Dated(new DateTime(2026, 12, 4));
            var refused = Refused("offline_file_export", ("export", export), ("history", history));
            Assert.Contains("another PLC of the same name", refused);
            Assert.Equal(2, History()["exports_count"]!.GetValue<int>());
            Assert.Equal("PLC_Line_B", FileIt(("as", "PLC_Line_B"))["plc"]!.GetValue<string>());
            Assert.Equal(new[] { "PLC_Line_A 2", "PLC_Line_B 1" }, History()["plcs"]!.AsArray().Select(p => p!["plc"] + " " + p["exports"]));
        }

        [Fact]
        public void A_history_is_a_folder_of_its_own_and_an_unfinished_copy_does_not_count()
        {
            Assert.Contains("of its own", Refused("offline_file_export", ("export", export), ("history", Path.Combine(export, "History"))));
            Assert.Contains("of its own", Refused("offline_file_export", ("export", export), ("history", workDir)));
            Assert.False(Directory.Exists(Path.Combine(export, "History")));
            var full = Path.Combine(workDir, "Documents");
            Directory.CreateDirectory(full);
            File.WriteAllText(Path.Combine(full, "letter.txt"), "x");
            Assert.Contains("not empty", Refused("offline_file_export", ("export", export), ("history", full)));
            Assert.Contains("full path", Refused("offline_file_export", ("export", export), ("history", "History")));
            Assert.Contains("no history", Refused("offline_history", ("history", history)));
            Assert.Contains("in the future", Refused("offline_file_export", ("export", export), ("history", history), ("date", "2099-01-01")));
            Assert.Contains("cannot be a folder's name", Refused("offline_file_export", ("export", export), ("history", history), ("as", "..\\Elsewhere")));
            Assert.Single(Directory.GetFileSystemEntries(full));

            var folder = FileIt()["folder"]!.GetValue<string>();
            CopyAll(Fixture, Path.Combine(history, "PLC_Line_A", "2026-12-02_0000"));             // no record: the copy was cut off
            Assert.Contains("2026-12-02_0000", History()["not_finished"]!.GetValue<string>());
            Assert.Equal(1, History()["exports_count"]!.GetValue<int>());
            Assert.True(File.Exists(folder + ".json"));
        }

        [Fact]
        public void A_comment_is_named_but_is_no_change_and_a_deleted_block_can_come_back()
        {
            FileIt();
            Edit(Blocks + "Diagnostics/Line_Diag.scl", "made-up diagnostics", "other words");
            var belt = Path.Combine(export, Blocks, "Diagnostics", "Extra.scl");
            File.WriteAllText(belt, File.ReadAllText(Path.Combine(export, Blocks, "Diagnostics", "Line_Diag.scl")).Replace("Line_Diag", "Extra"));
            Dated(new DateTime(2026, 12, 5));
            var since = FileIt()["since_the_one_before"]!;
            Assert.Equal("0 1 1", since["changed"] + " " + since["added"] + " " + since["only_comments_or_titles"]);
            var text = File.ReadAllText(belt);
            File.Delete(belt);
            Dated(new DateTime(2026, 12, 6));
            FileIt();
            File.WriteAllText(belt, text);
            Dated(new DateTime(2026, 12, 7));
            // exactly the files of 5 December again: put back, not filed twice
            Assert.Contains("Exactly the files of the export of 2026-12-05", FileIt()["same_as"]!.GetValue<string>());
            Assert.StartsWith("Already in the history", FileIt()["result"]!.GetValue<string>());
            Assert.Equal(4, History()["exports_count"]!.GetValue<int>());
            Assert.Equal("none since the first export of 2026-12-01 06:30", History(("block", "Line_Diag"))["objects"]![0]!["last_change"]!.GetValue<string>());
            Assert.Equal(new[] { "added again", "deleted", "added" }, When("Extra").Select(w => w.Substring(w.LastIndexOf(": ", StringComparison.Ordinal) + 2)));
        }

        [Fact]
        public void A_block_moved_to_another_folder_is_not_deleted_and_added_in_the_report()
        {
            FileIt();
            File.Move(Path.Combine(export, Blocks, "Diagnostics", "Line_Diag.scl"), Path.Combine(export, Blocks, "Line_Diag.scl"));
            Edit("PLC_Line_A/PLC data types/Motor_Data.xml", "<StartValue>100</StartValue>", "<StartValue>120</StartValue>");
            Dated(new DateTime(2026, 12, 5));
            var since = FileIt()["since_the_one_before"]!;
            Assert.Null(since["added"]);
            Assert.Null(since["deleted"]);
            Assert.DoesNotContain("Line_Diag", History(("export", "latest"))["markdown"]!.GetValue<string>());
        }

        [Fact]
        public void Two_people_filing_at_once_wait_for_each_other_and_file_it_once()
        {
            FileIt();
            Edit(Blocks + "Diagnostics/Line_Diag.scl", "cycleCount + 1", "cycleCount + 2");
            Dated(new DateTime(2026, 12, 5));
            var results = new string[3];
            Parallel.For(0, 3, i => results[i] = (string)OfflineHistory.File(export, null, history, null, null, false)["result"]);
            Assert.Equal(1, results.Count(r => r.StartsWith("Filed", StringComparison.Ordinal)));
            Assert.Equal(2, History()["exports_count"]!.GetValue<int>());
            Assert.DoesNotContain(Directory.GetFileSystemEntries(Path.Combine(history, "PLC_Line_A")), f => Path.GetFileName(f).StartsWith(".", StringComparison.Ordinal));

            var wait = OfflineHistory.LockWait;
            OfflineHistory.LockWait = TimeSpan.FromMilliseconds(300);
            try
            {
                using (new FileStream(Path.Combine(history, "PLC_Line_A", ".lock"), FileMode.Create, FileAccess.Write, FileShare.None))
                    Assert.Contains("Somebody else is filing", Refused("offline_file_export", ("export", export), ("history", history)));
            }
            finally { OfflineHistory.LockWait = wait; }
        }

        [Fact]
        public void Filing_writes_files_and_says_so_and_stays_offered_in_read_only_mode()
        {
            var tools = ToolCatalog.Build(session, readOnly: true).ToDictionary(t => t.Name);
            Assert.False(tools["offline_file_export"].ToJson()["annotations"]!["readOnlyHint"]!.GetValue<bool>());
            Assert.True(tools["offline_history"].ToJson()["annotations"]!["readOnlyHint"]!.GetValue<bool>());
        }
    }
}
