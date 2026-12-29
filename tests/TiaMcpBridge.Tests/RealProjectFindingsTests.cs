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
    /// <summary>Findings of the full test run on the real project (Line1).</summary>
    public class RealProjectFindingsTests : IDisposable
    {
        readonly string workDir;
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly Action<string, string> originalLaunch = TiaSession.LaunchPortal;

        public RealProjectFindingsTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            Staging.Root = Path.Combine(workDir, "staging");
            Staging.Forced = false;
            TiaSession.PollInterval = TimeSpan.FromMilliseconds(20);
            TiaSession.LaunchPortal = (exe, file) => Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateUserStart", file);
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
        }

        public void Dispose()
        {
            TiaSession.LaunchPortal = originalLaunch;
            TiaSession.PollInterval = TimeSpan.FromSeconds(2);
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            ChangeLog.FilePath = null;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        (bool error, string text) CallRaw(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = server.HandleLine(request.ToJsonString())!["result"]!;
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        JsonNode Call(string tool, JsonObject args = null)
        {
            var (error, text) = CallRaw(tool, args ?? new JsonObject());
            Assert.False(error, tool + ": " + text);
            return text.TrimStart().StartsWith("{") ? JsonNode.Parse(text) : JsonValue.Create(text);
        }

        void ProjectWithPlc()
        {
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
        }

        [Fact]
        public void A_closed_TIA_Portal_is_released_and_a_new_one_started()
        {
            var file = Path.Combine(workDir, "Line1.ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"Line1\" />");   // a project file's first line: the bridge looks before starting TIA Portal
            session.OpenProject(file, upgrade: false);                          // TIA Portal started by the bridge
            Assert.True(session.IsConnected);
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");   // the user closes TIA Portal
            Assert.False(session.IsConnected);                                  // the dead connection is noticed
            var project = session.OpenProject(file, upgrade: false);           // and opening starts a new one
            Assert.Equal("Line1", Late.Str(project, "Name"));
        }

        [Theory]
        [InlineData("100", "100", false)]
        [InlineData("100", "200", true)]        // a later program with the same process id
        [InlineData("100", null, true)]
        [InlineData("100", "?", false)]         // it runs as administrator, and this program does not
        [InlineData("?", "100", false)]
        [InlineData("?", null, true)]
        public void A_TIA_Portal_run_as_administrator_is_not_taken_for_a_closed_one(string noted, string now, bool ended)
        {
            var start = TiaSession.PortalStart;
            try { TiaSession.PortalStart = id => now; Assert.Equal(ended, TiaSession.HasEnded("4711|" + noted)); }
            finally { TiaSession.PortalStart = start; }
        }

        [Fact]
        public void A_project_on_a_server_that_does_not_answer_does_not_hold_up_the_list_of_changes()
        {
            var file = Path.Combine(workDir, "Silent.ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"Silent\" />");
            var start = TiaSession.PortalStart; var read = Staging.ReadFileTime; var wait = Staging.FileWait;
            var asked = 0;
            using (var answer = new System.Threading.ManualResetEventSlim())
                try
                {
                    TiaSession.PortalStart = id => session.GetProcesses().Any(p => Convert.ToInt32(Late.Get(p, "Id")) == id) ? "today" : null;
                    session.OpenProject(file, upgrade: false);
                    if (session.Plcs.Count == 0) Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                    string id;
                    Staging.Forced = true;
                    try { id = Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Silent\" : Void\nVERSION : 0.1\nBEGIN\n   ;\nEND_FUNCTION\n" })!["pending_change"]!["id"]!.GetValue<string>(); }
                    finally { Staging.Forced = false; }
                    Call("tia_apply_pending_change", new JsonObject { ["id"] = id });
                    Staging.FileWait = TimeSpan.FromMilliseconds(100);
                    Staging.ReadFileTime = f => { if (f == file) System.Threading.Interlocked.Increment(ref asked); answer.Wait(20000); return null; };
                    TiaSession.PortalStart = _ => null;                                        // TIA Portal is gone as well
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (var i = 0; i < 3; i++)
                    {
                        var item = Staging.List().Single(x => x.Id == id);
                        Assert.Equal(Staging.States.Applied, item.Status);                     // not known, so not said to be lost
                        Assert.Equal(Staging.MayBeLost, item.SaveState);
                    }
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "took " + clock.Elapsed);
                    Assert.Equal(1, asked);                                                    // then left alone for a while
                }
                finally { answer.Set(); TiaSession.PortalStart = start; Staging.ReadFileTime = read; Staging.FileWait = wait; }
        }

        [Fact]
        public async System.Threading.Tasks.Task A_block_replaced_by_another_bridge_during_a_search_is_found_again_or_said()
        {
            // two bridges on V20, 2026-12-22: 2 of 9 searches ended in "The bridge made an error of its own" while the other one wrote
            ProjectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Swapped\" : Void\nVERSION : 0.1\nVAR_TEMP\n   x : Bool;\nEND_VAR\nBEGIN\n   #x := \"Lamp_9\";\nEND_FUNCTION\n" });
            var block = PlcOps.FindBlockOrType(session.ResolvePlc(null), "Swapped")!.Item;
            var name = block.GetType().GetProperty("Name")!;
            JsonNode Find() => Call("tia_find_references", new JsonObject { ["operand"] = "Lamp_9" })!;
            var pause = XrefIndex.ListAgainAfter;
            try
            {
                XrefIndex.ListAgainAfter = 400;
                name.SetValue(block, null);                                         // gone for a moment, as while it is imported
                var back = System.Threading.Tasks.Task.Run(async () => { await System.Threading.Tasks.Task.Delay(150); name.SetValue(block, "Swapped"); });
                Assert.Equal(1, Find()["count"]!.GetValue<int>());
                await back;

                XrefIndex.ListAgainAfter = 1;
                name.SetValue(block, null);                                         // and one that stays away: not silently missing
                Assert.Contains("1 block being replaced right now: search again in a moment", Find()["index"]!.ToJsonString());
                name.SetValue(block, "Swapped");
                Assert.Equal(1, Find()["count"]!.GetValue<int>());

                // in no folder at all for a moment: between its creation and the move to its folder. Really out of the list: a second look that
                // came from the memory of the call found nothing new either (V20, 7 searches of 46)
                XrefIndex.ListAgainAfter = 400;
                const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                var owner = block.GetType().GetMember("Owner", any).Select(m => m is System.Reflection.PropertyInfo p ? p.GetValue(block) : ((System.Reflection.FieldInfo)m).GetValue(block)).First()!;
                System.Collections.IList list = null;
                for (var type = owner.GetType(); list == null && type != null; type = type.BaseType)
                    list = type.GetMember("List", any).Select(m => (m is System.Reflection.PropertyInfo p ? p.GetValue(owner) : (m as System.Reflection.FieldInfo)?.GetValue(owner)) as System.Collections.IList).FirstOrDefault(l => l != null);
                list!.Remove(block);
                back = System.Threading.Tasks.Task.Run(async () => { await System.Threading.Tasks.Task.Delay(150); list.Add(block); });
                Assert.Contains("\"block\":\"Swapped\"", Find()["usages"]!.ToJsonString());
                await back;

                // away during both looks: found when asked for by name
                XrefIndex.ListAgainAfter = 400;
                list.Remove(block);
                back = System.Threading.Tasks.Task.Run(async () => { await System.Threading.Tasks.Task.Delay(600); list.Add(block); });
                Assert.Contains("\"block\":\"Swapped\"", Find()["usages"]!.ToJsonString());
                await back;

                // really deleted: no use, and no word about it
                XrefIndex.ListAgainAfter = 1;
                list.Remove(block);
                var without = Find();
                Assert.Equal(0, without["count"]!.GetValue<int>());
                Assert.DoesNotContain("Swapped", without.ToJsonString());
                list.Add(block);
                Assert.Equal(1, Find()["count"]!.GetValue<int>());
            }
            finally { XrefIndex.ListAgainAfter = pause; name.SetValue(block, "Swapped"); }
        }

        [Fact]
        public void An_answer_says_once_what_another_bridge_or_the_app_changed_in_this_project()
        {
            ProjectWithPlc();
            var enabled = ChangeLog.Enabled;
            var path = ChangeLog.FilePath;
            try
            {
                ChangeLog.Enabled = true;
                ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
                ChangeLog.ForgetSeen();
                void Other(string block, string project, string status = null, int process = 1)
                {
                    var o = new JsonObject { ["time"] = "2026-12-22T15:21:09.244", ["project_path"] = project, ["block"] = block, ["kind"] = "changed", ["process"] = process };
                    if (status != null) o["status"] = status;
                    File.AppendAllText(ChangeLog.FilePath, o.ToJsonString() + "\n");
                }
                string Told() => Call("tia_list_tags", new JsonObject())!["changed_meanwhile"]?.GetValue<string>();
                var mine = session.ProjectFile;
                Assert.False(string.IsNullOrEmpty(mine));
                Other("Before_My_Time", mine);
                Assert.Null(Told());                                                // the first look: nothing was read before
                Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"My_Own\" : Void\nVERSION : 0.1\nBEGIN\n   ;\nEND_FUNCTION\n" });
                Assert.Null(Told());                                                // its own changes it knows
                Other("Pump_1", mine);
                Other("Pump_2", mine, "started");                                   // not finished yet
                Other("Elsewhere", Path.Combine(workDir, "Another.ap20"));
                Other("Pump_3", mine);
                File.AppendAllText(ChangeLog.FilePath, "{\"time\":\"2026-12-22T15:2");    // being written
                Assert.Equal("Since your last call another bridge or the app changed 'Pump_3', 'Pump_1' (last at 15:21:09): what was read of them before may be out of date.", Told());
                Assert.Null(Told());                                                // once
                File.AppendAllText(ChangeLog.FilePath, "2:00.000\",\"project_path\":" + JsonValue.Create(mine)!.ToJsonString() + ",\"block\":\"Pump_4\"}\n");
                Assert.Contains("'Pump_4' (last at 15:22:00)", Told());             // the line that was half there
                Other("Pump_6", mine);
                Assert.Contains("Since your last call another bridge or the app changed 'Pump_6'", CallRaw("tia_read_block", new JsonObject { ["name"] = "Not_There" }).text);

                // watched from the first call on, before a project is open
                ChangeLog.ForgetSeen();
                Assert.Null(ChangeLog.ByOthers(null));
                Other("Pump_7", mine);
                Assert.Contains("'Pump_7'", Told());
                File.Delete(ChangeLog.FilePath);                                    // rolled over: a new, shorter file
                Other("Pump_5", mine);
                Assert.Contains("'Pump_5'", Told());
            }
            finally { ChangeLog.Enabled = enabled; ChangeLog.FilePath = path; ChangeLog.ForgetSeen(); }
        }

        [Fact]
        public void Applied_changes_that_were_never_saved_wait_again_when_TIA_Portal_or_the_project_closes()        {
            // reviewer, 2026-12-22: after Apply all and a crash at the sixth change, five were listed as applied that were in no project.
            // V20 and V21, measured the same day: only a save changes the project file's time
            var file = Path.Combine(workDir, "Line1.ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"Line1\" />");
            var start = TiaSession.PortalStart;
            TiaSession.PortalStart = id => session.GetProcesses().Any(p => Convert.ToInt32(Late.Get(p, "Id")) == id) ? "today" : null;
            void Modified(bool yes) => session.Project.GetType().GetProperty("IsModified")!.SetValue(session.Project, yes);
            void Open()
            {
                session.OpenProject(file, upgrade: false);
                if (session.Plcs.Count == 0) Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            }
            string Stage(string name)
            {
                Staging.Forced = true;
                try { return Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"" + name + "\" : Void\nVERSION : 0.1\nBEGIN\n   ;\nEND_FUNCTION\n" })!["pending_change"]!["id"]!.GetValue<string>(); }
                finally { Staging.Forced = false; }
            }
            Staging.Item Item(string id) => Staging.Listed(null, null, all: true).Single(i => i.Id == id);
            // what the app marks as changed by Claude
            string Marked() => string.Join(",", ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue).Select(e => e.Block).Distinct().OrderBy(n => n, StringComparer.Ordinal));
            string Apply(string name) { var id = Stage(name); Call("tia_apply_pending_change", new JsonObject { ["id"] = id }); Modified(true); return id; }
            try
            {
                Open();
                // saved: another time of the file, whoever saved it; it stays applied, also when TIA Portal closes
                var saved = Apply("ZZ_Saved");
                Assert.Equal(Staging.NotSaved, Item(saved).SaveState);
                var listed = Call("tia_pending_changes", new JsonObject())!;
                Assert.StartsWith("1 applied change is not saved in TIA Portal yet: lost if it closes without saving.", listed["not_saved"]!.GetValue<string>());
                Assert.Equal(Staging.NotSaved, listed["changes"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == saved)!["saved"]!.GetValue<string>());
                File.SetLastWriteTimeUtc(file, File.GetLastWriteTimeUtc(file).AddHours(-1));     // earlier too: a server's clock may be behind
                Assert.Null(Item(saved).SaveState);
                Assert.NotNull(Item(saved).Saved);

                // two applied, not saved; TIA Portal dies while the third is applied: the error names them, all three wait
                string a = Apply("ZZ_First"), b = Apply("ZZ_Second"), c = Stage("ZZ_Third"), d = Stage("ZZ_Fourth");
                Assert.Equal("ZZ_First,ZZ_Saved,ZZ_Second", Marked());
                Siemens.Engineering.FakeHooks.Compiling = _ =>
                {
                    Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
                    throw new InvalidOperationException("TIA Portal cannot be accessed because it has either been killed or is no longer running.");
                };
                var failed = Staging.ApplyAll(session, new[] { Item(c), Item(d) });
                var only = Assert.Single(failed);                                               // the fourth is not tried without a TIA Portal
                Assert.Contains("2 changes were applied there and never saved, so they are lost too: 'ZZ_First', 'ZZ_Second'. They wait again under Pending changes", only);
                Assert.All(new[] { a, b, c, d }, id => Assert.Equal(Staging.States.Pending, Item(id).Status));
                Assert.Matches("^applied \\d{4}-\\d\\d-\\d\\d \\d\\d:\\d\\d, but never saved: TIA Portal closed before the project was saved\\. It waits again", Item(a).Result);
                Assert.Equal(Staging.States.Applied, Item(saved).Status);
                Assert.Equal("ZZ_Saved", Marked());                                             // the lost ones are not marked as changed any more
#if NETFRAMEWORK
                Assert.StartsWith("waiting for review: applied ", App.AppForm.StatusText(Item(a)));
#endif
                // applied again, then the project is closed without saving, by the bridge
                Open();
                Call("tia_apply_pending_change", new JsonObject { ["id"] = a });
                Modified(true);
                Assert.Equal(Staging.States.Applied, Item(a).Status);
                Assert.Equal("ZZ_First,ZZ_Saved", Marked());                                    // applied again: marked again
                Assert.Equal(Staging.States.Pending, Item(b).Status);                          // never by itself
                var (_, closed) = CallRaw("tia_close_project", new JsonObject { ["save"] = false });
                Assert.StartsWith("Project closed. One change was applied there and never saved, so it is lost too: 'ZZ_First'.", closed);
                Assert.Contains("the project was closed without saving", Item(a).Result);
                Assert.Equal("ZZ_Saved", Marked());

                // by the user in TIA Portal, who opened it again: no unsaved changes, and the file was not saved
                Open();
                Call("tia_apply_pending_change", new JsonObject { ["id"] = a });
                Modified(false);
                Assert.Contains("'ZZ_First'", Call("tia_pending_changes", new JsonObject())!["waiting_again"]!.GetValue<string>());

                // the same block applied three times: only the newest waits again; a table's tags are written one by one, so both wait
                Open();
                string t1 = Apply("ZZ_Again"), t2 = Apply("ZZ_Again"), t3 = Apply("ZZ_Again");
                string Tag(string name)
                {
                    Staging.Forced = true;
                    string id;
                    try { id = Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Tab", ["tags"] = new JsonArray(new JsonObject { ["name"] = name, ["data_type"] = "Bool", ["address"] = "%M" + (name == "ZZ_x" ? 90 : 91) + ".0" }) })!["pending_change"]!["id"]!.GetValue<string>(); }
                    finally { Staging.Forced = false; }
                    Call("tia_apply_pending_change", new JsonObject { ["id"] = id });
                    Modified(true);
                    return id;
                }
                string x = Tag("ZZ_x"), y = Tag("ZZ_y");
                (_, closed) = CallRaw("tia_close_project", new JsonObject { ["save"] = false });
                Assert.StartsWith("Project closed. 3 changes were applied there and never saved, so they are lost too: ", closed);
                Assert.Equal(Staging.States.Pending, Item(t3).Status);
                Assert.All(new[] { t1, t2 }, id => { Assert.Equal(Staging.States.Discarded, Item(id).Status); Assert.StartsWith("applied, then replaced by the later change " + t3, Item(id).Result); });
                Assert.All(new[] { x, y }, id => Assert.Equal(Staging.States.Pending, Item(id).Status));
                Open();

                // the file cannot be read (a server that is off): not known, so it stays applied and says so
                Call("tia_apply_pending_change", new JsonObject { ["id"] = a });
                Modified(true);
                File.Move(file, file + ".away");
                Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
                Assert.Equal(Staging.States.Applied, Item(a).Status);
                Assert.StartsWith("may be lost", Item(a).SaveState);
                Assert.Equal("ZZ_First,ZZ_Saved", Marked());                                    // not known: the mark stays
                File.Move(file + ".away", file);
                Assert.Equal(Staging.States.Pending, Item(a).Status);                          // back, and the same: never saved
                Assert.Equal("ZZ_Saved", Marked());
            }
            finally { TiaSession.PortalStart = start; Siemens.Engineering.FakeHooks.Compiling = null; }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]       // a step after the failure asks for the connection first, as on V20
        public void TIA_Portal_killed_in_the_middle_of_a_write_is_said_and_a_change_being_applied_still_waits(bool noticed)
        {
            // killed on V20, 2026-12-22: "Access to a disposed object of type 'Siemens.Engineering...", or "Fix the source and call
            // tia_write_source again" for a source with nothing wrong; tia_status went on saying "attached to"
            var file = Path.Combine(workDir, "Line1.ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"Line1\" />");
            const string source = "FUNCTION \"ZZ_Killed\" : Void\nVERSION : 0.1\nBEGIN\n   ;\nEND_FUNCTION\n";
            void Open()
            {
                session.OpenProject(file, upgrade: false);
                if (session.Plcs.Count == 0) Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
            }
            void Kill() => Siemens.Engineering.FakeHooks.Compiling = _ =>
            {
                Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
                if (noticed) { CallMemo.Start(); Assert.False(session.IsConnected); }
                throw new InvalidOperationException("Access to a disposed object of type 'Siemens.Engineering.Compiler.CompileProvider' is not possible.\n\n" +
                                                    "System.Runtime.Remoting.RemotingException : TIA Portal cannot be accessed because it has either been killed or is no longer running.");
            };
            Open();
            Kill();
            var (failed, why) = CallRaw("tia_write_source", new JsonObject { ["source"] = source });
            Assert.True(failed);
            Assert.StartsWith("The TIA Portal this bridge was attached to (process ", why);
            Assert.Contains("Open the project again with tia_open_project path='" + file + "'. What this call was writing was not saved", why);

            // the user starts TIA Portal with another project meanwhile: not "open the old one again" (V20, 2026-12-29)
            var (windows, parentOf, prompts) = (TiaSession.PortalWindowsProcesses, OpennessLocator.ParentProcessId, OpennessPrompt.OpenWindows);
            var gone = int.Parse(System.Text.RegularExpressions.Regex.Match(why, @"\(process (\d+)").Groups[1].Value);
            try
            {
                OpennessPrompt.OpenWindows = () => new System.Collections.Generic.List<(int, string)>();
                TiaSession.PortalWindowsProcesses = () => new[] { 4712 };
                OpennessLocator.ParentProcessId = _ => gone;                                   // a helper of the one that ended
                var (_, said) = CallRaw("tia_list_plcs", new JsonObject());
                Assert.Contains("Open the project again with tia_open_project", said);
                OpennessLocator.ParentProcessId = _ => 1;
                (_, said) = CallRaw("tia_list_plcs", new JsonObject());
                Assert.Contains("has closed: it crashed or was closed.", said);
                Assert.Contains("Another one runs now: TIA Portal (process 4712) is running but does not answer programs yet", said);
                Assert.DoesNotContain("Open the project again", said);
            }
            finally { (TiaSession.PortalWindowsProcesses, OpennessLocator.ParentProcessId, OpennessPrompt.OpenWindows) = (windows, parentOf, prompts); }
            Assert.DoesNotContain("disposed", why);
            Assert.DoesNotContain("Fix the source", why);
            Assert.StartsWith("not connected. The TIA Portal", Call("tia_status", new JsonObject())!["connection"]!.GetValue<string>());

            // killed between two calls: the status says so by itself
            Open();
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            Assert.StartsWith("not connected. The TIA Portal", Call("tia_status", new JsonObject())!["connection"]!.GetValue<string>());

            // an error of that kind while TIA Portal still runs stays what it was
            Open();
            Siemens.Engineering.FakeHooks.Compiling = _ => throw new InvalidOperationException("Access to a disposed object of type 'X' is not possible.");
            var pause = TiaSession.LostPause;
            try
            {
                TiaSession.LostPause = 0;
                Assert.DoesNotContain("The TIA Portal this bridge was attached to", CallRaw("tia_write_source", new JsonObject { ["source"] = source }).text);
            }
            finally { TiaSession.LostPause = pause; Siemens.Engineering.FakeHooks.Compiling = null; }

            // a pending change that was being applied still waits, and applies when TIA Portal is back
            Staging.Forced = true;
            try { Call("tia_write_source", new JsonObject { ["source"] = source.Replace("ZZ_Killed", "ZZ_Waits") }); } finally { Staging.Forced = false; }
            var id = Staging.List().Single(i => i.Targets.Contains("ZZ_Waits")).Id;
            Kill();
            (failed, why) = CallRaw("tia_apply_pending_change", new JsonObject { ["id"] = id });
            Assert.True(failed);
            Assert.Contains("The pending change " + id + " was not kept there: it still waits.", why);
            var waiting = Staging.List().Single(i => i.Id == id);
            Assert.Equal(Staging.States.Pending, waiting.Status);
            Assert.StartsWith("not applied: TIA Portal closed while it was being applied", waiting.Result);
            Open();
            Call("tia_apply_pending_change", new JsonObject { ["id"] = id });
            Assert.Equal(Staging.States.Applied, Staging.List().Single(i => i.Id == id).Status);
        }

        [Fact]
        public void TIA_Portal_closed_and_opened_again_answers_from_the_new_one()
        {
            // reviewer, 2026-12-14: the bridge keeps more between calls (remembered type folders, the cross-reference cache);
            // after TIA Portal is closed and opened again with the same project, nothing may come from the old one
            var file = Path.Combine(workDir, "Line1.ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"Line1\" />");
            void Build(string typeFolder, string fc)
            {
                session.OpenProject(file, upgrade: false);
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                Call("tia_write_source", new JsonObject { ["folder"] = typeFolder, ["source"] = "TYPE \"ZZ_T\"\nVERSION : 0.1\n   STRUCT\n      a : Int;\n   END_STRUCT;\nEND_TYPE\n" });
                Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"" + fc + "\" : Void\nVERSION : 0.1\n   VAR_TEMP\n      t : \"ZZ_T\";\n   END_VAR\nBEGIN\n   #t.a := 1;\nEND_FUNCTION\n" });
                Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Io", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_In", ["data_type"] = "\"ZZ_T\"", ["address"] = "%I10.0" }) });
            }

            Build("ZZ_A", "ZZ_Old_Fc");
            Assert.Contains("ZZ_In", Call("tia_list_tags", new JsonObject { ["table"] = "ZZ_Io" })!.ToJsonString());
            Assert.Contains("ZZ_Old_Fc", Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_T" })!.ToJsonString());   // the index is built
            Assert.Equal("ZZ_A", PlcOps.FindType(session.ResolvePlc(null), "ZZ_T").Folder);                                      // and the folder remembered

            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");               // the user closes TIA Portal
            var (closed, why) = CallRaw("tia_list_tags", new JsonObject());
            Assert.True(closed);                                                                                             // said clearly, not a dead object's error
            Assert.Contains("The TIA Portal this bridge was attached to", why);
            Assert.DoesNotContain("\"exception\"", why);

            Build("ZZ_B", "ZZ_New_Fc");                                                                                      // opened again: the same file, changed meanwhile
            var tags = Call("tia_list_tags", new JsonObject { ["table"] = "ZZ_Io" })!.ToJsonString();
            Assert.Contains("ZZ_In", tags);
            Assert.Equal("ZZ_B", PlcOps.FindType(session.ResolvePlc(null), "ZZ_T").Folder);
            var export = Call("tia_export_xml", new JsonObject { ["name"] = "ZZ_New_Fc" })!.ToJsonString();
            Assert.Contains("ZZ_New_Fc", export);
            var (gone, goneWhy) = CallRaw("tia_export_xml", new JsonObject { ["name"] = "ZZ_Old_Fc" });
            Assert.True(gone, goneWhy);                                                                                      // not served from the old TIA Portal
            var uses = Call("tia_find_references", new JsonObject { ["operand"] = "ZZ_T" })!.ToJsonString();
            Assert.Contains("ZZ_New_Fc", uses);
            Assert.DoesNotContain("ZZ_Old_Fc", uses);                                                                        // the cached index is brought up to date
            Staging.Forced = true;
            try
            {
                var staged = Call("tia_delete_block", new JsonObject { ["name"] = "ZZ_T", ["allow_in_use"] = true })!.ToJsonString();                 // the delete check's known uses
                Assert.Contains("ZZ_New_Fc", staged);
                Assert.DoesNotContain("ZZ_Old_Fc", staged);
            }
            finally { Staging.Forced = false; }
        }

        [Fact]
        public void An_unanswered_Openness_access_window_is_named_while_waiting_and_after_the_timeout()
        {
            // a TIA Portal is running; the bridge attaches to it, and TIA Portal asks the user first
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateRunningInstance", 5644);
            var processType = OpennessRuntime.RequireType("Siemens.Engineering.TiaPortalProcess");
            processType.GetProperty("AccessNotAllowed")!.SetValue(null, true);
            try
            {
                var (error, text) = CallRaw("tia_connect", new JsonObject());
                Assert.True(error);
                Assert.Contains("'Openness access' window", text);
                Assert.Contains("click Yes to allow it, or No or the window's X to refuse. After Yes, call tia_connect again", text);
                Assert.Contains("After Yes, call tia_connect again", text);
                Assert.Contains("Security error. The operation has timed out.", text);       // Openness' own words are kept
            }
            finally { processType.GetProperty("AccessNotAllowed")!.SetValue(null, false); }

            // while it waits, tia_status names the window (seen on V20: "Openness access (0033:000666)", behind other windows)
            Assert.Null(OpennessPrompt.Hint());
            var before = OpennessPrompt.OpenWindows;
            OpennessPrompt.OpenWindows = () => new List<(int, string)> { (5644, "Openness access (0033:000666)") };
            try
            {
                var hint = OpennessPrompt.Hint();
                Assert.Contains("process 5644", hint);
                Assert.Contains("'Openness access (0033:000666)' window", hint);
                Assert.Contains("click Yes to allow it, or No or the window's X to refuse.", hint);
                // 2026-12-21: another program's window blocked an allowed bridge, and the hint had the user allow "TiaMcpBridge"
                OpennessPrompt.SelfAllowedForTests = true;
                hint = OpennessPrompt.Hint();
                Assert.Contains("window for ANOTHER program: this bridge is already allowed", hint);
                Assert.Contains("allow only a program they know", hint);
                Assert.DoesNotContain("click Yes", hint);
                // and which program asks: the window names it, but TIA Portal draws the text (V20, 2026-12-21); the programs using Openness
                // that are not on TIA Portal's list are the candidates
                Assert.Contains("No other program of this Windows user uses Openness now: the program that asked has probably ended", hint);      // none found: it ended
                OpennessPrompt.OpennessClients = () => new List<(int, string)> { (7100, @"C:\Tools\Other\Exporter.exe"), (7200, @"C:\Allowed\Bridge.exe") };
                OpennessPrompt.OnTheList = exe => exe.EndsWith("Bridge.exe");
                Assert.Contains("The program asking is probably C:\\Tools\\Other\\Exporter.exe (process 7100): it uses Openness now and TIA Portal's list does not name it.", OpennessPrompt.Hint());
                OpennessPrompt.OnTheList = exe => false;
                Assert.Contains("probably one of these, which use Openness now and are not on TIA Portal's list: C:\\Tools\\Other\\Exporter.exe (process 7100); C:\\Allowed\\Bridge.exe (process 7200).", OpennessPrompt.Hint());
            }
            finally
            {
                OpennessPrompt.OpenWindows = before; OpennessPrompt.SelfAllowedForTests = false;
                OpennessPrompt.OpennessClients = () => new List<(int, string)>(); OpennessPrompt.OnTheList = exe => false;
            }
        }

        [Fact]
        public void The_bridge_looks_at_other_programs_only_while_an_access_window_is_open_once_per_half_minute_and_leaves_out_what_it_may_not_see()
        {
            // reviewer, 2026-12-21: listing the processes and the files they have mapped must not run on every call, must not
            // slow a busy engineering PC, and a PC that refuses the look must not get a wrong name
            var before = OpennessPrompt.OpenWindows;
            var looks = 0;
            List<(int, string)> found = new List<(int, string)> { (7100, @"C:\Tools\Other\Exporter.exe") };
            OpennessPrompt.OpennessClients = () => { looks++; return found; };
            OpennessPrompt.SelfAllowedForTests = true;
            OpennessPrompt.ForgetLastLook();
            try
            {
                // no window: status, progress and attach never look
                Assert.Null(OpennessPrompt.Hint());
                Call("tia_status");
                Assert.Equal(0, looks);
                // another program's window: one look, used again by every status and progress message within the half minute
                OpennessPrompt.OpenWindows = () => new List<(int, string)> { (5644, "Openness access (0033:000666)") };
                for (var i = 0; i < 5; i++) Assert.Contains("probably C:\\Tools\\Other\\Exporter.exe (process 7100)", OpennessPrompt.Hint());
                Assert.Contains("Exporter.exe (process 7100)", Call("tia_status")!.ToJsonString());
                Assert.Equal(1, looks);
                // Windows refused the look, or it took too long: no name, and not "it has ended" either, which could be wrong
                found = null;
                OpennessPrompt.ForgetLastLook();
                var hint = OpennessPrompt.Hint();
                Assert.Contains("window for ANOTHER program: this bridge is already allowed", hint);
                Assert.DoesNotContain("probably", hint);
                Assert.Equal(2, looks);
                // a look that fails outright: the same
                OpennessPrompt.OpennessClients = () => { looks++; throw new UnauthorizedAccessException("Access is denied"); };
                hint = OpennessPrompt.Hint();
                Assert.Contains("window for ANOTHER program", hint);
                Assert.DoesNotContain("probably", hint);
                Assert.Equal(3, looks);
                Assert.True(OpennessPrompt.ScanBudget <= TimeSpan.FromSeconds(2));
            }
            finally
            {
                OpennessPrompt.OpenWindows = before; OpennessPrompt.SelfAllowedForTests = false;
                OpennessPrompt.OpennessClients = () => new List<(int, string)>(); OpennessPrompt.OnTheList = exe => false;
                OpennessPrompt.ForgetLastLook();
            }
        }

        [Fact]
        public void TIA_Portals_own_background_helper_is_not_listed_as_a_second_TIA_Portal()
        {
            // as seen on V20: 5644 is the TIA Portal with the project, 9872 its SearchReplaceBackgroundProcess, 7000 another TIA Portal
            var parents = new Dictionary<int, int?> { [5644] = 4188, [9872] = 5644, [7000] = 4188, [7100] = null };
            var before = OpennessLocator.ParentProcessId;
            OpennessLocator.ParentProcessId = id => parents[id];
            try
            {
                Assert.Equal(new[] { 5644, 7000, 7100 }, OpennessLocator.WithoutHelpers(new[] { 5644, 9872, 7000, 7100 }));
                // a helper whose TIA Portal is gone is no longer recognised as one, and is listed rather than hidden
                Assert.Equal(new[] { 9872 }, OpennessLocator.WithoutHelpers(new[] { 9872 }));
            }
            finally { OpennessLocator.ParentProcessId = before; }

            // the real lookup works: this test process has a parent (Windows only: it asks ntdll)
            if (Environment.OSVersion.Platform == PlatformID.Win32NT) Assert.NotNull(OpennessLocator.ParentProcessId(System.Diagnostics.Process.GetCurrentProcess().Id));
        }

        [Fact]
        public void A_TIA_Portal_whose_old_parent_id_was_reused_by_a_helper_is_still_listed()
        {
            // seen in the VM: V20 (2824, 00:54) had as parent the id 4260 of a process long gone; at 01:50 V21's helper
            // (child of V21, 5328) got that id, and V20 vanished from tia_status as if it were a helper
            var parents = new Dictionary<int, int?> { [2824] = 4260, [5328] = 4360, [4260] = 5328 };
            var started = new Dictionary<int, DateTime?> { [2824] = new DateTime(2026, 12, 6, 0, 54, 41), [5328] = new DateTime(2026, 12, 6, 1, 38, 31), [4260] = new DateTime(2026, 12, 6, 1, 50, 1) };
            var (beforeParent, beforeStart) = (OpennessLocator.ParentProcessId, OpennessLocator.StartTime);
            OpennessLocator.ParentProcessId = id => parents[id];
            OpennessLocator.StartTime = id => started[id];
            try
            {
                Assert.Equal(new[] { 2824, 5328 }, OpennessLocator.WithoutHelpers(new[] { 2824, 5328, 4260 }));
                OpennessLocator.StartTime = id => null;                                    // start times unreadable: as before
                Assert.Equal(new[] { 5328 }, OpennessLocator.WithoutHelpers(new[] { 2824, 5328, 4260 }));
            }
            finally { OpennessLocator.ParentProcessId = beforeParent; OpennessLocator.StartTime = beforeStart; }
        }

        [Fact]
        public void A_member_named_like_a_keyword_is_named_in_the_generation_error()
        {
            // TIA Portal V20's own text for DBs with the members counter, title and value (value is accepted)
            const string error = "An error occurred during code generation. External source files mcp_20261204_112850 Generating block \"ZZ_Kw_counter\"... " +
                "Generating block \"ZZ_Kw_title\"...  Generating block \"ZZ_Kw_value\"... Block was successfully compiled.   " +
                "10 Errors, 0 Warning: Import of 'mcp_20261204_112850' completed with errors.   The block generation has been stopped.    " +
                "Row 000013: Syntax error: The specified value \"counter\" is invalid.   Row 000040: Syntax error at letter '':'' after ''title ''.   " +
                "Row 000041: Block ZZ_Kw_title could not be created.";
            const string source = "DATA_BLOCK \"ZZ_Kw_counter\"\nVERSION : 0.1\n   VAR\n      counter : DInt := 5;\n   END_VAR\nBEGIN\nEND_DATA_BLOCK\n" +
                                  "DATA_BLOCK \"ZZ_Kw_title\"\nVERSION : 0.1\n   VAR\n      title { S7_SetPoint := 'True'} : String[20];\n   END_VAR\nBEGIN\nEND_DATA_BLOCK\n" +
                                  "DATA_BLOCK \"ZZ_Kw_value\"\nVERSION : 0.1\n   VAR\n      value : Int;\n   END_VAR\nBEGIN\nEND_DATA_BLOCK\n";

            var hint = PlcOps.KeywordMemberHint(source, error);
            Assert.NotNull(hint);
            Assert.Contains("'counter', 'title'", hint);
            Assert.DoesNotContain("'value'", hint);
            Assert.Contains("\"counter\" : DInt;", hint);       // its own type, as TIA Portal writes it

            // a rejected word that is not a member name (e.g. a misspelt keyword in the code) gets no such hint
            Assert.Null(PlcOps.KeywordMemberHint("FUNCTION \"F\" : Void\nBEGIN\n   IFF #a THEN\nEND_FUNCTION\n", "Row 000003: The specified value \"IFF\" is invalid."));
        }

        [Fact]
        public void A_TIA_Portal_that_dies_while_starting_is_reported_at_once()
        {
            // seen on V20: TIA Portal killed while it loaded the project; tia_open_project waited on ("Starting TIA Portal ...")
            var file = Path.Combine(workDir, "Line1.ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"Line1\" />");   // a project file's first line: the bridge looks before starting TIA Portal
            var calls = 0;
            TiaSession.LaunchPortal = (exe, f) => { };                          // started, but never reaches Openness ...
            TiaSession.PortalWindowsProcesses = () => ++calls switch { 1 => new int[0], 2 => new[] { 4711 }, _ => new int[0] };   // ... and dies
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var error = Assert.Throws<UserError>(() => session.OpenProject(file, upgrade: false));
                Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "waited " + watch.Elapsed);
                Assert.Contains("4711", error.Message);
                Assert.Contains("closed while it was starting", error.Message);
            }
            finally { TiaSession.PortalWindowsProcesses = () => Array.Empty<int>(); }
        }

        [Fact]
        public void After_TIA_Portal_went_away_the_next_answer_says_so()
        {
            var file = Path.Combine(workDir, "Line1.ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"Line1\" />");   // a project file's first line: the bridge looks before starting TIA Portal
            session.OpenProject(file, upgrade: false);
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");   // killed
            var (error, text) = CallRaw("tia_list_blocks", new JsonObject());
            Assert.True(error);
            Assert.Contains("has closed", text);
            Assert.Contains("not saved", text);
            Assert.Contains("tia_open_project", text);
            Assert.Contains("has closed", Call("tia_status")!["connection"]!.GetValue<string>());
        }

        [Fact]
        public void Block_list_counts_by_type_and_language()
        {
            ProjectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"A\"\nBEGIN\nEND_FUNCTION_BLOCK\nFUNCTION_BLOCK \"B\"\nBEGIN\nEND_FUNCTION_BLOCK\n", ["compile"] = false });
            var list = Call("tia_list_blocks", new JsonObject { ["limit"] = 1 })!;
            Assert.Equal(2, list["counts_by_type"]!["FB"]!["total"]!.GetValue<int>());   // counted even when the list is cut
        }

        [Fact]
        public void Write_source_puts_a_new_block_into_a_folder_with_a_number_and_compiles_only_it()
        {
            ProjectWithPlc();
            var result = Call("tia_write_source", new JsonObject
            {
                ["source"] = "FUNCTION \"ZZ_WS_Test\" : Void\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n",
                ["folder"] = "ZZ_Claude_Test",
                ["number"] = 9100,
            })!;
            var found = PlcOps.FindBlockOrType(session.ResolvePlc(null), "ZZ_WS_Test");
            Assert.Equal("ZZ_Claude_Test", found.Folder);
            Assert.Equal("ZZ_Claude_Test", result["moved_to"]!["folder"]!.GetValue<string>());     // the name, not an empty list
            Assert.Equal(9100, Late.TryGet(found.Item, "Number"));
            Assert.Equal("block ZZ_WS_Test", result["compile"]!["scope"]!.GetValue<string>());   // only the new block, not the whole PLC
            Assert.Single(PlcOps.AllBlocks(session.ResolvePlc(null)), b => Late.Str(b.item, "Name") == "ZZ_WS_Test");
        }

        [Fact]
        public void Write_source_can_still_compile_the_whole_plc()
        {
            ProjectWithPlc();
            var result = Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_X\" : Void\nBEGIN\nEND_FUNCTION\n", ["compile_all"] = true })!;
            Assert.Equal("software", result["compile"]!["scope"]!.GetValue<string>());
        }

        [Fact]
        public void Tag_table_and_empty_folder_can_be_deleted()
        {
            ProjectWithPlc();
            Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Test", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_Flag", ["data_type"] = "Bool", ["address"] = "%M999.0" }) });
            var xml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "AlarmsContainer.xml"));
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml, ["folder"] = "ZZ_Claude_Test" });

            var (error, text) = CallRaw("tia_delete_folder", new JsonObject { ["folder"] = "ZZ_Claude_Test" });
            Assert.True(error);                                                  // not empty yet
            Assert.Contains("AlarmsContainer", text);
            Call("tia_delete_block", new JsonObject { ["name"] = "AlarmsContainer" });
            Call("tia_delete_folder", new JsonObject { ["folder"] = "ZZ_Claude_Test" });

            var deleted = Call("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Test" })!;
            Assert.NotNull(deleted["backup"]);
            var tables = Call("tia_list_tags", new JsonObject())!.ToJsonString();
            Assert.DoesNotContain("ZZ_Test", tables);
            Assert.Contains(ChangeLog.Read(new[] { ChangeLog.FilePath }, DateTime.MinValue), c => c.Block == "ZZ_Test" && c.Kind == "deleted");
        }

        [Fact]
        public void Deletes_of_tag_tables_and_folders_wait_in_review_mode()
        {
            ProjectWithPlc();
            Call("tia_write_tags", new JsonObject { ["table"] = "ZZ_Test", ["tags"] = new JsonArray(new JsonObject { ["name"] = "ZZ_Flag", ["data_type"] = "Bool", ["address"] = "%M999.0" }) });
            Staging.Forced = true;
            Call("tia_delete_tag_table", new JsonObject { ["table"] = "ZZ_Test" });
            Assert.Contains("ZZ_Test", Call("tia_list_tags", new JsonObject())!.ToJsonString());
            Staging.Apply(session, Staging.List(pendingOnly: true).Single());
            Assert.DoesNotContain("ZZ_Test", Call("tia_list_tags", new JsonObject())!.ToJsonString());
        }

        [Fact]
        public void Claude_can_discard_its_own_proposal()
        {
            ProjectWithPlc();
            Staging.Forced = true;
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION_BLOCK \"ZZ_A\"\nBEGIN\nEND_FUNCTION_BLOCK\n" });
            var id = Staging.List(pendingOnly: true).Single().Id;
            Call("tia_discard_pending_change", new JsonObject { ["id"] = id });
            Assert.Equal(Staging.States.Discarded, Staging.Find(id).Status);
        }

        // ------------------------------------------------------------- v0.12.2 test run: broken blocks, folders, stale flags

        const string Broken = "FUNCTION_BLOCK \"ZZ_Big_Test\"\n// MAKE_INCONSISTENT\nVERSION : 0.1\nBEGIN\n   \"UNDEFINED_VAR\" := TRUE;\nEND_FUNCTION_BLOCK\n";
        const string Fixed = "FUNCTION_BLOCK \"ZZ_Big_Test\"\n// MAKE_INCONSISTENT\nVERSION : 0.1\nBEGIN\nEND_FUNCTION_BLOCK\n";

        [Fact]
        public void A_new_block_that_does_not_compile_is_generated_into_its_folder()
        {
            // before 2026-12-07 a new block was generated into the root and then moved, which TIA Portal does only for a block
            // that compiles: a broken one stayed in the root. Generated into the folder, it is there at once (V20: GenProbe)
            ProjectWithPlc();
            var plc = session.ResolvePlc(null);
            var first = Call("tia_write_source", new JsonObject { ["source"] = Broken, ["folder"] = "ZZ_Claude_Test" })!;
            Assert.Null(first["move_warning"]);
            Assert.True(first["compile"]!["errors"]!.GetValue<int>() > 0);
            Assert.Equal("ZZ_Claude_Test", PlcOps.FindBlockOrType(plc, "ZZ_Big_Test").Folder);
            var listed = Call("tia_list_blocks", new JsonObject { ["folder"] = "ZZ_Claude_Test" })!;
            Assert.Equal(1, listed["folders"]![0]!["blocks"]!.GetValue<int>());
            Assert.True(CallRaw("tia_list_blocks", new JsonObject { ["folder"] = "ZZ_Does_Not_Exist" }).error);

            // written again without errors: it stays there
            var second = Call("tia_write_source", new JsonObject { ["source"] = Fixed, ["folder"] = "ZZ_Claude_Test" })!;
            Assert.Null(second["move_warning"]);
            Assert.Equal("ZZ_Claude_Test", PlcOps.FindBlockOrType(plc, "ZZ_Big_Test").Folder);
            Assert.Single(PlcOps.AllBlocks(plc), b => Late.Str(b.item, "Name") == "ZZ_Big_Test");
        }

        [Fact]
        public void A_source_write_names_its_generate_and_move_steps_in_the_log()
        {
            // 2026-12-07, F-CPU copy: a source write of three new blocks took 26 s, 17.7 s of it logged as "import: safety"
            // although the safety checks took under 5 s: generating the blocks and exporting each new one to move it into
            // its folder (a compile first) had no step of their own (an earlier measurement read them as slow safety checks)
            ProjectWithPlc();
            var plc = session.ResolvePlc(null);
            PlcOps.WriteSource(session, plc, Fixed, null, null, keepSource: false, compile: false);   // in the root
            Phases.Start("tia_write_source");
            try
            {
                // an existing block asked into a folder is still moved (new ones are generated there, see the next test)
                PlcOps.WriteSource(session, plc, Fixed, null, null, keepSource: false, compile: false, folder: "ZZ_Claude_Test");
                var line = Phases.Line();
                Assert.Matches(@"generate from source \d+ ms, .*move: export \d+ ms, move: delete \d+ ms, import: safety \d+ ms", line);
            }
            finally { Phases.Finish(); }
            Assert.Equal("ZZ_Claude_Test", PlcOps.FindBlockOrType(plc, "ZZ_Big_Test").Folder);
        }

        [Fact]
        public void New_blocks_are_generated_straight_into_their_folder()
        {
            // tools/GenProbe on the F-CPU copy (V20, 2026-12-07): generating takes 0.5-1.5 s, but moving each new block into
            // the folder (export, which compiles it first; delete; import) made a write of three new blocks take 26 s. V20
            // and V21 generate new blocks straight into a block folder; existing ones stay where they are
            ProjectWithPlc();
            var plc = session.ResolvePlc(null);
            const string source = "FUNCTION \"ZZ_Gen_Fc\" : Void\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n\n" +
                                  "DATA_BLOCK \"ZZ_Gen_Db\"\nVERSION : 0.1\n   VAR\n      Count : Int;\n   END_VAR\nBEGIN\nEND_DATA_BLOCK\n";
            JsonNode r;
            Phases.Start("tia_write_source");
            try
            {
                r = System.Text.Json.JsonSerializer.SerializeToNode(PlcOps.WriteSource(session, plc, source, null, null, keepSource: false, compile: true, folder: "ZZ_Claude_Test/Gen"))!;
                // no move left, and the compile has its own step (17.7 s on the F-CPU copy, logged as "rest" before)
                Assert.Matches(@"folder \d+ ms, generate from source \d+ ms, compile \d+ ms", Phases.Line());
                Assert.DoesNotContain("move:", Phases.Line());
            }
            finally { Phases.Finish(); }
            Assert.Equal("blocks:Gen", Siemens.Engineering.SW.ExternalSources.PlcExternalSource.LastCall);
            Assert.Equal("ZZ_Claude_Test/Gen", r["moved_to"]!["folder"]!.GetValue<string>());   // the answer still says where they are
            Assert.Equal("ZZ_Claude_Test/Gen", r["folder_created_or_found"]!.GetValue<string>());
            Assert.Null(r["move_warning"]);
            Assert.Equal("ZZ_Claude_Test/Gen", PlcOps.FindBlockOrType(plc, "ZZ_Gen_Fc").Folder);
            Assert.Equal("ZZ_Claude_Test/Gen", PlcOps.FindBlockOrType(plc, "ZZ_Gen_Db").Folder);

            // no folder asked for: generated as before, into the root
            Call("tia_write_source", new JsonObject { ["source"] = Fixed });
            Assert.Equal("plain", Siemens.Engineering.SW.ExternalSources.PlcExternalSource.LastCall);
            Assert.Equal("", PlcOps.FindBlockOrType(plc, "ZZ_Big_Test").Folder ?? "");
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void One_source_with_a_replaced_block_a_new_block_and_a_type_lands_as_described(bool review)
        {
            // F-CPU copy in V20, 2026-12-08, written directly and through review mode and Apply: the replaced block was moved
            // from its folder into the one asked for and kept its number, the new block and the new type landed there too
            ProjectWithPlc();
            var plc = session.ResolvePlc(null);
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Gf_Existing\" : Void\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n", ["folder"] = "ZZ_GfA" });
            var number = Late.Get(PlcOps.FindBlockOrType(plc, "ZZ_Gf_Existing").Item, "Number");

            const string source = "TYPE \"ZZ_Gf_Udt\"\nVERSION : 0.1\n   STRUCT\n      A : Int;\n   END_STRUCT;\nEND_TYPE\n\n" +
                                  "FUNCTION \"ZZ_Gf_Existing\" : Void\nVERSION : 0.1\n   VAR_TEMP\n      t : \"ZZ_Gf_Udt\";\n   END_VAR\nBEGIN\n   #t.A := 1;\nEND_FUNCTION\n\n" +
                                  "FUNCTION \"ZZ_Gf_New\" : Void\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n";
            if (review) Staging.Forced = true;
            Call("tia_write_source", new JsonObject { ["source"] = source, ["folder"] = "ZZ_GfB" });
            if (review)
            {
                Assert.Equal("ZZ_GfA", PlcOps.FindBlockOrType(plc, "ZZ_Gf_Existing").Folder);           // nothing changed before Apply
                Staging.Apply(session, Staging.List(pendingOnly: true).Single());
            }

            var existing = PlcOps.FindBlockOrType(plc, "ZZ_Gf_Existing");
            Assert.Equal("ZZ_GfB", existing.Folder);
            Assert.Equal(number, Late.Get(existing.Item, "Number"));
            Assert.Equal("ZZ_GfB", PlcOps.FindBlockOrType(plc, "ZZ_Gf_New").Folder);
            var type = PlcOps.FindBlockOrType(plc, "ZZ_Gf_Udt");
            Assert.True(type.IsType);
            Assert.Equal("ZZ_GfB", type.Folder);
        }

        [Fact]
        public void A_failed_source_write_leaves_no_new_folder()
        {
            // the folder is created before generating (174f71f); when generating fails, a folder this call made is removed again
            // while it is empty, and the answer does not name it (reviewer, 2026-12-07)
            ProjectWithPlc();
            var plc = session.ResolvePlc(null);
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Keep_Fc\" : Void\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n", ["folder"] = "ZZ_Keep" });
            string TypeFolders() => string.Join(",", Late.Items(Late.Get(Late.Get(plc.Software, "TypeGroup"), "Groups")).Select(g => Late.Str(g, "Name")));

            // a new nested folder under a new one, and a new one under a folder that exists: only what this call made goes
            foreach (var folder in new[] { "ZZ_Fail/Sub", "ZZ_Keep/New" })
            {
                var (error, text) = CallRaw("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Fail_Fc\" : Void\nSYNTAX ERROR\nEND_FUNCTION\n", ["folder"] = folder });
                Assert.True(error, text);
                Assert.Contains("could not generate", text);
                Assert.DoesNotContain("folder_created_or_found", text);
            }
            Assert.Equal("ZZ_Keep", FolderNames(plc));
            var keep = Late.Items(Late.Get(Late.Get(plc.Software, "BlockGroup"), "Groups")).Single();
            Assert.Empty(Late.Items(Late.Get(keep, "Groups")));
            Assert.Equal("ZZ_Keep", PlcOps.FindBlockOrType(plc, "ZZ_Keep_Fc").Folder);

            // a source of only a new type goes to the data types' folder: that one is removed too
            var (typeError, _) = CallRaw("tia_write_source", new JsonObject { ["source"] = "TYPE \"ZZ_Fail_Udt\"\nSYNTAX ERROR\nEND_TYPE\n", ["folder"] = "ZZ_FailTypes" });
            Assert.True(typeError);
            Assert.Equal("", TypeFolders());

            // a write that works keeps its new folder, as before
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Ok_Fc\" : Void\nVERSION : 0.1\nBEGIN\nEND_FUNCTION\n", ["folder"] = "ZZ_Ok/Sub" });
            Assert.Equal("ZZ_Ok/Sub", PlcOps.FindBlockOrType(plc, "ZZ_Ok_Fc").Folder);
        }

        string FolderNames(PlcRef plc) =>
            string.Join(",", Late.Items(Late.Get(Late.Get(plc.Software, "BlockGroup"), "Groups")).Select(g => Late.Str(g, "Name")));

        [Fact]
        public void A_block_that_compiled_is_not_reported_as_inconsistent()
        {
            ProjectWithPlc();
            var result = Call("tia_write_source", new JsonObject { ["source"] = Fixed })!;       // generated inconsistent, then compiled fine
            Assert.Equal(0, result["compile"]!["errors"]!.GetValue<int>());
            Assert.Null(result["blocks"]![0]!["consistent"]);
        }

        [Fact]
        public void A_broken_block_is_deleted_with_its_source_as_the_backup_and_can_be_restored()
        {
            ProjectWithPlc();
            var plc = session.ResolvePlc(null);
            Call("tia_write_source", new JsonObject { ["source"] = Broken });
            Assert.False((bool)Late.TryGet(PlcOps.FindBlockOrType(plc, "ZZ_Big_Test").Item, "IsConsistent"));

            var deleted = Call("tia_delete_block", new JsonObject { ["name"] = "ZZ_Big_Test" })!;
            Assert.True(deleted["deleted"]!.GetValue<bool>());
            Assert.Equal("scl source", deleted["backup"]!["format"]!.GetValue<string>());
            Assert.Null(PlcOps.FindBlockOrType(plc, "ZZ_Big_Test"));
            Assert.Contains("UNDEFINED_VAR", File.ReadAllText(deleted["backup"]!["file"]!.GetValue<string>()));

            Call("tia_restore_backup", new JsonObject { ["id"] = deleted["backup"]!["id"]!.GetValue<string>() });
            Assert.NotNull(PlcOps.FindBlockOrType(plc, "ZZ_Big_Test"));
        }


        [Fact]
        public void A_written_data_type_is_compiled_with_the_blocks_and_on_its_own()
        {
            // seen on V20 (2026-12-09): UDT + FC in one source, only the FC was compiled and the UDT stayed "consistent: false"
            // (red in the app) until a compile of the whole PLC; a source with only a type compiled the whole PLC, 137 s on
            // the F-CPU copy. Compiled on its own, the type took 10 s there and was consistent.
            ProjectWithPlc();
            var compiled = new List<string>();
            Siemens.Engineering.FakeHooks.TypeCompiled = compiled.Add;
            try
            {
                var answer = Call("tia_write_source", new JsonObject { ["source"] =
                    "TYPE \"ZZ_UDT_M\"\nVERSION : 0.1\n   STRUCT\n      Running : Bool;\n   END_STRUCT;\nEND_TYPE\n\n" +
                    "FUNCTION_BLOCK \"ZZ_UseM\"\nVERSION : 0.1\n   VAR_IN_OUT\n      M : \"ZZ_UDT_M\";\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n" })!;
                Assert.Equal(new[] { "ZZ_UDT_M" }, compiled);
                Assert.Equal("blocks ZZ_UDT_M, ZZ_UseM", answer["compile"]!["scope"]!.GetValue<string>());   // the type first
                Assert.Null(answer["types_note"]);
                var udt = Call("tia_list_blocks", new JsonObject { ["name_contains"] = "ZZ_UDT_M" })!["items"]![0]!;
                Assert.Null(udt["consistent"]);                                                               // consistent

                var alone = Call("tia_write_source", new JsonObject { ["source"] =                           // a type alone: just the type
                    "TYPE \"ZZ_UDT_N\"\nVERSION : 0.1\n   STRUCT\n      Speed : Real;\n   END_STRUCT;\nEND_TYPE\n" })!;
                Assert.Equal("block ZZ_UDT_N", alone["compile"]!["scope"]!.GetValue<string>());
                Assert.Null(alone["types_note"]);
            }
            finally { Siemens.Engineering.FakeHooks.TypeCompiled = null; }
        }

        [Fact]
        public void Access_refused_with_No_or_the_windows_X_is_named_and_says_how_to_be_asked_again()
        {
            // V20, 2026-12-10: the window closed with its X refused at once with "This process is not permitted to connect to
            // TIA-Portal"; the answer said "nobody answered it in time"
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateRunningInstance", 5644);
            var processType = OpennessRuntime.RequireType("Siemens.Engineering.TiaPortalProcess");
            processType.GetProperty("AccessRefused")!.SetValue(null, true);
            try
            {
                var (error, text) = CallRaw("tia_connect", new JsonObject());
                Assert.True(error);
                Assert.Contains("TIA Portal (process 5644) refused access: someone answered its 'Openness access' window with No or closed it", text);
                Assert.Contains("not permitted to connect to TIA-Portal", text);                    // Openness' own words, on one line
                Assert.Contains("Nothing was changed in TIA Portal", text);
                Assert.Contains("restart the bridge", text);
                Assert.Contains("/mcp", text);
                Assert.DoesNotContain("nobody answered", text);

                var status = Call("tia_status")!;                                                   // still said, also without a window
                Assert.Contains("refused access", status["action_needed"]!.GetValue<string>());
                // also while an export is open offline (2026-12-20: then it was left out)
                var export = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "Offline", "Versions", "V20");
                Call("offline_open", new JsonObject { ["folder"] = export });
                status = Call("tia_status")!;
                Assert.NotNull(status["offline_exports"]);
                Assert.Contains("refused access", status["action_needed"]!.GetValue<string>());
            }
            finally { processType.GetProperty("AccessRefused")!.SetValue(null, false); }

            Call("tia_connect", new JsonObject());                                                   // allowed later: over
            Assert.Null(OpennessPrompt.LastRefusal);
            Assert.Null(Call("tia_status")!["action_needed"]);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(null)]    // Windows could not tell: Openness' own words decide
        [InlineData(true)]    // even when the group check says yes (added, but not logged off and on yet)
        public void A_user_outside_the_Openness_group_is_told_so_not_that_someone_clicked_No(bool? inGroup)
        {
            // V20 and V21's Opns.Mapper resources: a user outside the group gets its own text, not "not permitted to connect"
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateRunningInstance", 5644);
            var processType = OpennessRuntime.RequireType("Siemens.Engineering.TiaPortalProcess");
            processType.GetProperty("AttachSecurityError")!.SetValue(null,
                "Security error.\r\n\r\nOwner 'VM\\operator' of this process is not member of the windows group 'Siemens TIA Openness'. Please contact your administrator.");
            var before = OpennessPrompt.InOpennessGroup;
            OpennessPrompt.InOpennessGroup = () => inGroup;
            try
            {
                var (error, text) = CallRaw("tia_connect", new JsonObject());
                Assert.True(error);
                Assert.Contains("refused access (Openness:", text);
                Assert.Contains(OpennessPrompt.NotInGroup, text);
                Assert.DoesNotContain("No or closed it", text);
                Assert.DoesNotContain("nobody answered", text);
                Assert.Null(OpennessPrompt.LastRefusal);
            }
            finally
            {
                processType.GetProperty("AttachSecurityError")!.SetValue(null, null);
                OpennessPrompt.InOpennessGroup = before;
            }
        }

        [Fact]
        public void An_address_finds_the_uses_of_its_tag_also_after_the_address_moved()
        {
            // review day on a real project, 2026-12-20: "%I5862.2" had 0 uses, its tag 24
            ProjectWithPlc();
            void Tag(string address) => Call("tia_write_tags", new JsonObject { ["tags"] = new JsonArray(
                new JsonObject { ["name"] = "Part-B1:4", ["data_type"] = "Bool", ["address"] = address }) });
            Tag("%I10.2");
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Use_It\" : Void\nVERSION : 0.1\nVAR_TEMP\n  x : Bool;\nEND_VAR\nBEGIN\n  #x := \"Part-B1:4\";\nEND_FUNCTION\n" });
            JsonNode Find(string operand) => Call("tia_find_references", new JsonObject { ["operand"] = operand })!;
            var byName = Find("Part-B1:4")["count"]!.GetValue<int>();
            Assert.True(byName > 0);
            foreach (var address in new[] { "%I10.2", "E 10.2", "%I10", "%I", "%E" })
            {
                var found = Find(address);
                Assert.Equal(byName, found["count"]!.GetValue<int>());
                Assert.Contains("Part-B1:4", found["address"]!.GetValue<string>());
                Assert.Null(found["other_names"]);
            }
            var word = Find("%IW10");                                       // shares the bit, but is another operand: said, not counted
            Assert.Equal(0, word["count"]!.GetValue<int>());
            Assert.Contains("Not counted: uses of \"Part-B1:4\"", word["address"]!.GetValue<string>());
            Assert.Contains("No tag in the tag tables has the address %Q10.2", Find("%Q10.2")["address"]!.GetValue<string>());
            Assert.Null(Find("M10")["address"]);                            // more likely a name

            // an index an older build wrote has no addresses: only the tag tables are read again
            var file = System.IO.Directory.GetFiles(XrefIndex.Root, "PLC_1.json", System.IO.SearchOption.AllDirectories).OrderByDescending(System.IO.File.GetLastWriteTimeUtc).First();
            var saved = JsonNode.Parse(System.IO.File.ReadAllText(file))!;
            foreach (var entry in saved["Blocks"]!.AsObject()) entry.Value!.AsObject().Remove("Tags");
            System.IO.File.WriteAllText(file, saved.ToJsonString());
            var again = Find("%I10.2");
            Assert.Equal(byName, again["count"]!.GetValue<int>());
            Assert.Equal(1, again["index"]![0]!["read_now"]!.GetValue<int>());

            Tag("%I11.0");
            Assert.Equal(0, Find("%I10.2")["count"]!.GetValue<int>());
            Assert.Equal(byName, Find("%I11.0")["count"]!.GetValue<int>());
        }

        [Fact]
        public void A_damaged_cross_reference_cache_is_built_again_and_one_that_cannot_be_saved_is_said()
        {
            // reviewer, 2026-12-21: a cache cut in half, filled with zeros, read-only or deleted must never give a wrong answer
            // nor crash the bridge
            ProjectWithPlc();
            Call("tia_write_tags", new JsonObject { ["tags"] = new JsonArray(new JsonObject { ["name"] = "Part-B1:4", ["data_type"] = "Bool", ["address"] = "%I10.2" }) });
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Use_It\" : Void\nVERSION : 0.1\nVAR_TEMP\n  x : Bool;\nEND_VAR\nBEGIN\n  #x := \"Part-B1:4\";\nEND_FUNCTION\n" });
            JsonNode Find() => Call("tia_find_references", new JsonObject { ["operand"] = "Part-B1:4" })!;
            var uses = Find()["count"]!.GetValue<int>();
            Assert.True(uses > 0);
            var file = System.IO.Directory.GetFiles(XrefIndex.Root, "PLC_1.json", System.IO.SearchOption.AllDirectories).OrderByDescending(System.IO.File.GetLastWriteTimeUtc).First();
            var good = System.IO.File.ReadAllBytes(file);
            var saved = JsonNode.Parse(System.Text.Encoding.UTF8.GetString(good))!;
            var withoutUses = JsonNode.Parse(saved.ToJsonString())!;
            foreach (var entry in withoutUses["Blocks"]!.AsObject()) entry.Value!["Usages"] = null;
            var withoutBlocks = JsonNode.Parse(saved.ToJsonString())!;
            withoutBlocks["Blocks"] = null;
            var damages = new (string what, Action damage)[]
            {
                ("cut in half", () => System.IO.File.WriteAllBytes(file, good.Take(good.Length / 2).ToArray())),
                ("filled with zeros", () => System.IO.File.WriteAllBytes(file, new byte[good.Length])),
                ("no uses in its entries", () => System.IO.File.WriteAllText(file, withoutUses.ToJsonString())),
                ("no blocks", () => System.IO.File.WriteAllText(file, withoutBlocks.ToJsonString())),
                ("deleted", () => System.IO.File.Delete(file)),
            };
            // deleted while a search runs, after the search read it: written again (Line1, 2026-12-21: it stayed gone, and the next
            // search read all 937 blocks again)
            XrefIndex.AfterLoad = p => System.IO.File.Delete(p);
            try { Assert.Equal(uses, Find()["count"]!.GetValue<int>()); }
            finally { XrefIndex.AfterLoad = null; }
            Assert.True(System.IO.File.Exists(file), "deleted while searching: not written again");
            Assert.Equal(0, Find()["index"]![0]!["read_now"]!.GetValue<int>());

            var bump = 0;
            foreach (var (what, damage) in damages)
            {
                damage();
                // the bridge knows a cache file by its time and length; a damage of the same length written in the same clock tick
                // looked unchanged (GitHub, 7750b06: "filled with zeros: not read again"), so give each damage its own time
                if (System.IO.File.Exists(file)) System.IO.File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(++bump));
                var found = Find();
                Assert.True(uses == found["count"]!.GetValue<int>(), what + ": " + found.ToJsonString());
                Assert.True(found["index"]![0]!["read_now"]!.GetValue<int>() > 0, what + ": not read again");
                Assert.Equal(9, JsonNode.Parse(System.IO.File.ReadAllText(file))!["Format"]!.GetValue<int>());      // written again, whole
            }

            // read-only: the answer is right and says the index could not be kept. Windows only: Linux ignores the read-only
            // attribute (and root writes anyway), so the save there succeeds (reviewer, 2026-12-21)
            if (Environment.OSVersion.Platform != PlatformID.Win32NT) return;      // OperatingSystem.IsWindows() is not in .NET Framework 4.8
            System.IO.File.SetAttributes(file, System.IO.FileAttributes.ReadOnly);
            try
            {
                Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Use_It_Too\" : Void\nVERSION : 0.1\nVAR_TEMP\n  x : Bool;\nEND_VAR\nBEGIN\n  #x := \"Part-B1:4\";\nEND_FUNCTION\n" });
                for (var i = 0; i < 2; i++)
                {
                    var found = Find();
                    Assert.Equal(uses + 1, found["count"]!.GetValue<int>());
                    Assert.Contains("could not be saved", found["index"]![0]!["not_saved"]!.GetValue<string>());
                }
            }
            finally { System.IO.File.SetAttributes(file, System.IO.FileAttributes.Normal); }
            var after = Find();
            Assert.Equal(uses + 1, after["count"]!.GetValue<int>());
            Assert.Null(after["index"]![0]!["not_saved"]);
        }

        [Fact]
        public void A_project_TIA_Portal_marks_as_changed_on_opening_is_not_blamed_on_someone()
        {
            ProjectWithPlc();
            var file = System.IO.Directory.GetFiles(workDir, "Line1.ap*", System.IO.SearchOption.AllDirectories).First();
            Call("tia_close_project", new JsonObject { ["save"] = false });
            try
            {
                Siemens.Engineering.FakeHooks.ChangedWhenOpened = true;
                var opened = Call("tia_open_project", new JsonObject { ["path"] = file });
                // Project B, V20, 2026-12-21: the open answer itself said only "modified": true
                Assert.True(opened["modified"]!.GetValue<bool>());
                Assert.Contains("as soon as it was opened, before the bridge did anything with it", opened["modified_note"]!.GetValue<string>());
                Assert.Contains("asks whether to save: if nobody edited it, No keeps the file as it was", opened["modified_note"]!.GetValue<string>());   // what to choose (2026-12-21)
                Assert.Contains("as soon as it was opened", Call("tia_project_info", new JsonObject())["project"]!["modified_note"]!.GetValue<string>());
                var (refused, why) = CallRaw("tia_close_project", new JsonObject());
                Assert.True(refused);
                Assert.Contains("as soon as it was opened", why);
                Assert.Contains("save=false discards them", why);
                Switches.ReadOnly = true;                                   // it named two options the read-only bridge then refused
                (refused, why) = CallRaw("tia_close_project", new JsonObject());
                Assert.True(refused);
                Assert.Contains("the user closes the project in TIA Portal", why);
                Assert.DoesNotContain("save=", why);
                Switches.ReadOnly = false;

                // a bridge that attaches later (Claude Desktop restarted) finds it open: it cannot tell, and says why (2026-12-21)
                foreach (var field in new[] { "changedWhenOpened", "openedHere" })   // as a new session that attached to it would know it
                    typeof(TiaSession).GetField(field, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(session, null);
                (refused, why) = CallRaw("tia_close_project", new JsonObject());
                Assert.True(refused);
                Assert.Contains("found it already open, so it cannot tell whether someone edited it", why);
                Assert.Contains("an earlier bridge, for example", why);
                Assert.DoesNotContain("as soon as it was opened", why);
            }
            finally { Switches.ReadOnly = false; Siemens.Engineering.FakeHooks.ChangedWhenOpened = false; }
        }

        [Fact]
        public void Status_says_how_fast_TIA_Portal_answers_today()
        {
            // reviewer, 2026-12-20: the same calls took another time on another day; one fixed read tells a slow PC from a slow bridge
            Assert.Null(Call("tia_status")!["tia_portal_speed"]);                                    // nothing open: nothing to read
            ProjectWithPlc();
            var speed = Call("tia_status")!["tia_portal_speed"]!;
            Assert.True(speed["now_ms"]!.GetValue<double>() >= 0);
            Assert.True(speed["when_opened_ms"]!.GetValue<double>() >= 0);
            var reads = 0;
            Siemens.Engineering.FakeHooks.ProjectNameRead = () => { reads++; System.Threading.Thread.Sleep(5); };
            try
            {
                Assert.True(Call("tia_status")!["tia_portal_speed"]!["now_ms"]!.GetValue<double>() >= 4);
                Assert.InRange(reads, 2, 30);
                Siemens.Engineering.FakeHooks.ProjectNameRead = () => throw new InvalidOperationException("TIA Portal is busy");
                Assert.Null(Call("tia_status")!["tia_portal_speed"]);                                // only extra information: no error
            }
            finally { Siemens.Engineering.FakeHooks.ProjectNameRead = null; }
        }

        [Fact]
        public void A_data_type_that_fails_to_compile_is_named_and_the_blocks_are_still_compiled()
        {
            // reviewer, 2026-12-10: types are compiled first; one that fails must not hide the blocks after it or look clean
            ProjectWithPlc();
            Siemens.Engineering.FakeHooks.TypeCompileError = name => name == "ZZ_UDT_M" ? "Element \"Running\": data type not valid." : null;
            var compiledBlocks = new List<string>();
            try
            {
                var answer = Call("tia_write_source", new JsonObject { ["source"] =
                    "TYPE \"ZZ_UDT_M\"\nVERSION : 0.1\n   STRUCT\n      Running : Bool;\n   END_STRUCT;\nEND_TYPE\n\n" +
                    "FUNCTION_BLOCK \"ZZ_UseM\"\nVERSION : 0.1\n   VAR_IN_OUT\n      M : \"ZZ_UDT_M\";\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n" })!;
                var compile = answer["compile"]!;
                Assert.Equal("blocks ZZ_UDT_M, ZZ_UseM", compile["scope"]!.GetValue<string>());   // the FB after it was compiled too
                Assert.Equal("Error", compile["state"]!.GetValue<string>());
                Assert.Equal(1, compile["errors"]!.GetValue<int>());
                var text = compile["messages"]!.ToJsonString();
                Assert.Contains("ZZ_UDT_M", text);
                Assert.Contains("data type not valid", text);
                var fb = Call("tia_list_blocks", new JsonObject { ["name_contains"] = "ZZ_UseM" })!["items"]![0]!;
                Assert.Null(fb["consistent"]);                                                        // the FB compiled (consistent)
                var udt = Call("tia_list_blocks", new JsonObject { ["name_contains"] = "ZZ_UDT_M" })!["items"]![0]!;
                Assert.False(udt["consistent"]!.GetValue<bool>());                                    // still shown as not compiled
            }
            finally { Siemens.Engineering.FakeHooks.TypeCompileError = null; }
        }

        [Fact]
        public void A_data_type_without_a_compiler_of_its_own_is_explained()
        {
            // a TIA Portal that offers no compiler for a data type: it is marked consistent by the next compile of the whole PLC
            ProjectWithPlc();
            Siemens.Engineering.FakeHooks.TypesCompileAlone = false;
            try
            {
                var answer = Call("tia_write_source", new JsonObject { ["source"] =
                    "TYPE \"ZZ_UDT_M\"\nVERSION : 0.1\n   STRUCT\n      Running : Bool;\n   END_STRUCT;\nEND_TYPE\n\n" +
                    "FUNCTION_BLOCK \"ZZ_UseM\"\nVERSION : 0.1\n   VAR_IN_OUT\n      M : \"ZZ_UDT_M\";\n   END_VAR\nBEGIN\nEND_FUNCTION_BLOCK\n" })!;
                Assert.Contains("ZZ_UDT_M is marked consistent only by a compile of the whole PLC", answer["types_note"]!.GetValue<string>());

                Call("tia_compile", new JsonObject());
                var udt = Call("tia_list_blocks", new JsonObject { ["name_contains"] = "ZZ_UDT_M" })!["items"]![0]!;
                Assert.Null(udt["consistent"]);                                                               // consistent now
            }
            finally { Siemens.Engineering.FakeHooks.TypesCompileAlone = true; }
        }

        [Fact]
        public void A_general_warning_repeated_by_each_compiled_block_is_listed_once()
        {
            // seen on V20: two blocks from one source gave "warnings: 2", both "Inputs or outputs are used that do not exist"
            ProjectWithPlc();
            var answer = Call("tia_write_source", new JsonObject { ["source"] =
                "FUNCTION \"ZZ_W1\" : Void\nVERSION : 0.1\nBEGIN\n// GENERAL_WARNING\nEND_FUNCTION\n\n" +
                "FUNCTION \"ZZ_W2\" : Void\nVERSION : 0.1\nBEGIN\n// GENERAL_WARNING\nEND_FUNCTION\n" })!;
            var compile = answer["compile"]!;
            Assert.Equal(1, compile["warnings"]!.GetValue<int>());
            Assert.Single(compile["messages"]!.AsArray());
        }

        [Fact]
        public void Changing_a_data_type_says_what_happens_to_its_users()
        {
            // seen on V20: removing a UDT member silently dropped the start value a global DB had set for it
            ProjectWithPlc();
            const string udt = "TYPE \"ZZ_UDT_C\"\nVERSION : 0.1\n   STRUCT\n      Count : Int;\n   END_STRUCT;\nEND_TYPE\n";
            var first = Call("tia_write_source", new JsonObject { ["source"] = udt })!;
            Assert.Null(first["type_change_note"]);                                                        // new: nothing to say
            var again = Call("tia_write_source", new JsonObject { ["source"] = udt.Replace("Count : Int;", "Count : DInt;") })!;
            Assert.Contains("Start values that DBs set for members that no longer exist", again["type_change_note"]!.GetValue<string>());
        }

        /// <summary>Every form of address the 950 tags of the test projects have on V20 (2026-12-14): the stricter check refuses none of them.</summary>
        [Theory]
        [InlineData("Bool", "%Q700.4")]
        [InlineData("Bool", "%I701.1")]
        [InlineData("Bool", "%M100.7")]
        [InlineData("\"LIB_UDT_PO_ROBOT\"", "%Q10000.0")]
        [InlineData("\"UDT_Motor\"", "%I1000.0")]
        [InlineData("\"ZZ_Udt_Chg\"", "%MB600")]
        [InlineData("Byte", "%IB1000")]
        [InlineData("Byte", "%QB702")]
        [InlineData("Byte", "%MB2")]
        [InlineData("Char", "%MB528")]
        [InlineData("Word", "%IW4004")]
        [InlineData("Word", "%MW504")]
        [InlineData("Int", "%QW6571")]
        [InlineData("Int", "%MW502")]
        [InlineData("S5Time", "%MW530")]
        [InlineData("DWord", "%QD20")]
        [InlineData("DInt", "%MD506")]
        [InlineData("Real", "%MD510")]
        [InlineData("Time", "%MD514")]
        [InlineData("LReal", "%M520.0")]
        public void Addresses_found_in_real_projects_are_accepted(string type, string address) => Assert.Null(PlcOps.TagAddressProblem(type, address));

        [Fact]
        public void Tags_that_TIA_Portal_would_reject_at_the_first_use_are_not_written()
        {
            // seen on V20: Openness stores an Int at %M541.3, a Bool without address and an LReal at %MB520; a block that uses
            // them gets "The entered address does not match the data type". A name from another table failed with
            // "An attempt was made to create an object that already exists".
            ProjectWithPlc();
            JsonObject Tag(string name, string type, string address = null) =>
                new JsonObject { ["name"] = name, ["data_type"] = type, ["address"] = address };
            string Refused(string table, params JsonObject[] tags)
            {
                var (error, text) = CallRaw("tia_write_tags", new JsonObject { ["table"] = table, ["tags"] = new JsonArray(tags) });
                Assert.True(error, text);
                Assert.StartsWith("Nothing was written", text);
                return text;
            }
            Call("tia_write_tags", new JsonObject { ["table"] = "IO", ["tags"] = new JsonArray(Tag("Start", "Bool", "%I0.0")) });

            Assert.Contains("use %MW541", Refused("Mine", Tag("Bad", "Int", "%M541.3")));
            Assert.Contains("a bit address like %M10.0", Refused("Mine", Tag("Bad", "Bool", "%MW10")));
            Assert.Contains("needs an address", Refused("Mine", Tag("Bad", "Bool")));
            Assert.Contains("use %M520.0", Refused("Mine", Tag("Bad", "LReal", "%MB520")));
            Refused("Mine", Tag("Bad", "LReal", "%ML520"));
            Assert.Contains("use %ID4", Refused("Mine", Tag("Bad", "Real", "%IW4")));
            Assert.Contains("already exists in tag table 'IO'", Refused("Mine", Tag("Start", "Bool", "%M1.0")));
            Assert.Contains("use %MD8", Refused("IO", Tag("Start", "DInt", "%M8.0")));                         // a change, too
            // seen on V20 (table ZZ_Tag_Types): stored, then refused where used
            Assert.Contains("not a data type for PLC tags", Refused("Mine", Tag("Bad", "String", "%MB2000")));    // "Invalid data type"
            Refused("Mine", Tag("Bad", "WString", "%MB2300"));
            Refused("Mine", Tag("Bad", "DTL", "%MW2980"));
            Refused("Mine", Tag("Bad", "Date_And_Time", "%MB2920"));
            Assert.Contains("without :P (%IW64)", Refused("Mine", Tag("Bad", "Word", "%IW64:P")));
            Assert.Contains("like %M2940.0", Refused("Mine", Tag("Bad", "Bool", "%MX2940.0")));
            Assert.Contains("like %T5", Refused("Mine", Tag("Bad", "Timer", "%MW2990")));
            Assert.Contains("like %C5", Refused("Mine", Tag("Bad", "Counter", "%T5")));
            Assert.Contains("is a timer address", Refused("Mine", Tag("Bad", "Word", "%T6")));
            Assert.Contains("beyond any CPU's address range", Refused("Mine", Tag("Bad", "Word", "%MW70000")));
            Assert.Contains("%M20000.0 is beyond the memory of this CPU (6ES7 516-3AN02-0AB0): its bit memory ends at byte 16383", Refused("Mine", Tag("Bad", "Bool", "%M20000.0")));
            // seen on V20 (2026-12-14): stored as well, then "The entered address does not match the data type Bool." where used
            Assert.Contains("abc is not an address for a PLC tag", Refused("Mine", Tag("Bad", "Bool", "abc")));
            Refused("Mine", Tag("Bad", "Bool", "%Z1.0"));
            Refused("Mine", Tag("Bad", "\"UDT_Motor\"", "abc"));
            Assert.Contains("a DB's members are used by name", Refused("Mine", Tag("Bad", "Bool", "%DB1.DBX0.0")));
            Assert.Contains("from 0 to 7", Refused("Mine", Tag("Bad", "Bool", "%M501.8")));
            Refused("Mine", Tag("Bad", "Bool", "%M501.10"));
            var all = Refused("Mine", Tag("Fine", "Int", "%MW2"), Tag("Bad", "Int", "%MB3"));                 // all or nothing
            Assert.DoesNotContain("'Fine'", all);
            Assert.Null(Call("tia_list_tags", new JsonObject())!["tables"]!.AsArray().FirstOrDefault(t => t!["name"]!.GetValue<string>() == "Mine"));

            // what TIA Portal accepts: overlapping addresses, PLC data types, a comment only, the same name in its own table
            var ok = Call("tia_write_tags", new JsonObject { ["table"] = "Mine", ["tags"] = new JsonArray(
                Tag("W", "Word", "%MW10"), Tag("Overlap", "Word", "%MW11"), Tag("Motor", "\"UDT_Motor\"", "%M20.0"),
                Tag("Lreal", "LReal", "%M30.0"), Tag("T5", "Timer", "%T5"), Tag("C5", "Counter", "%C5"),
                Tag("German", "Bool", "%E2950.0"), Tag("Out", "Bool", "%A2950.1")) })!;   // all compiled on V20
            Assert.All(ok["tags"]!.AsArray(), t => Assert.Equal("created", t!["status"]!.GetValue<string>()));
            Call("tia_write_tags", new JsonObject { ["table"] = "IO", ["tags"] = new JsonArray(new JsonObject { ["name"] = "Start", ["comment"] = "Start button" }) });

            // a tag table imported as XML: the same checks (TIA Portal imported an Int at %M602.1 as is)
            var (error, text) = CallRaw("tia_import_xml", new JsonObject { ["kind"] = "tagtable", ["xml"] =
                "<Document><SW.Tags.PlcTagTable ID=\"0\"><AttributeList><Name>Imported</Name></AttributeList><ObjectList>" +
                "<SW.Tags.PlcTag ID=\"1\"><AttributeList><DataTypeName>Int</DataTypeName><LogicalAddress>%M602.1</LogicalAddress><Name>Bad</Name></AttributeList></SW.Tags.PlcTag>" +
                "</ObjectList></SW.Tags.PlcTagTable></Document>" });
            Assert.True(error, text);
            Assert.Contains("use %MW602", text);
        }
        [Fact]
        public void A_tag_already_beyond_the_CPUs_memory_can_be_changed_and_an_unknown_CPU_gets_a_note()
        {
            ProjectWithPlc();
            var plc = session.ResolvePlc(null);
            JsonObject Write(string name, string type, string address) => new JsonObject { ["table"] = "Mine", ["tags"] = new JsonArray(new JsonObject { ["name"] = name, ["data_type"] = type, ["address"] = address }) };
            Assert.Null(Call("tia_write_tags", Write("Old", "Byte", "%MB10"))!["not_checked"]);
            var old = ((Siemens.Engineering.SW.PlcSoftware)plc.Software).TagTableGroup.TagTables.Single(t => t.Name == "Mine").Tags.Single(t => t.Name == "Old");
            old.LogicalAddress = "%MB20000";                                                                  // made in TIA Portal, which stores it
            Assert.False(CallRaw("tia_write_tags", Write("Old", "USInt", "%MB20000")).error);
            Assert.True(CallRaw("tia_write_tags", Write("Old", "USInt", "%MB20001")).error);

            var cpu = (Siemens.Engineering.HW.DeviceItem)plc.DeviceItem;
            cpu.TypeIdentifier = "OrderNumber:6ES7 999-1XX00-0AB0/V1.0";
            Assert.Contains("not known here", Call("tia_write_tags", Write("Far", "Bool", "%M20001.0"))!["not_checked"]!.GetValue<string>());
            var staged = (System.Collections.Generic.Dictionary<string, object>)PlcOps.WriteTags(session, plc, "Mine", Write("Far2", "Bool", "%M20002.0")["tags"]!.AsArray(), review: true);
            Assert.Contains("not known here", (string)staged["not_checked"]);
        }

        [Fact]
        public void A_block_without_any_backup_is_only_deleted_when_allowed()
        {
            ProjectWithPlc();
            var plc = session.ResolvePlc(null);
            var xml = "<Document><SW.Blocks.FC><AttributeList><Name>NoExport_Lad</Name><Number>7</Number><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.FC></Document>";
            Call("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = xml });
            TestIsolation.ChangedByHand(PlcOps.FindBlockOrType(plc, "NoExport_Lad").Item);                         // so the bridge has no copy of it either

            var (error, text) = CallRaw("tia_delete_block", new JsonObject { ["name"] = "NoExport_Lad" });
            Assert.True(error);
            Assert.Contains("allow_without_backup", text);
            Assert.NotNull(PlcOps.FindBlockOrType(plc, "NoExport_Lad"));                         // nothing deleted

            var deleted = Call("tia_delete_block", new JsonObject { ["name"] = "NoExport_Lad", ["allow_without_backup"] = true })!;
            Assert.Contains("without a backup", deleted["backup"]!.GetValue<string>());
            Assert.Null(PlcOps.FindBlockOrType(plc, "NoExport_Lad"));
        }

        [Fact]
        public void Replacing_a_broken_block_backs_it_up_as_source()
        {
            ProjectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = Broken });
            var second = Call("tia_write_source", new JsonObject { ["source"] = Fixed })!;
            Assert.Null(second["backup_warnings"]);
            Assert.Equal("scl source", second["backups"]![0]!["format"]!.GetValue<string>());
        }

        [Fact]
        public void A_restored_broken_block_goes_back_into_its_folder()
        {
            ProjectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = Fixed, ["folder"] = "ZZ_Claude_Test" });
            Call("tia_write_source", new JsonObject { ["source"] = Broken });                                 // broken, stays in the folder
            var deleted = Call("tia_delete_block", new JsonObject { ["name"] = "ZZ_Big_Test" })!;
            var restored = Call("tia_restore_backup", new JsonObject { ["id"] = deleted["backup"]!["id"]!.GetValue<string>() })!;
            Assert.Equal("ZZ_Claude_Test", restored["restored_to"]!.GetValue<string>());                    // generated into it (V20/V21)
            Assert.Null(restored["folder_note"]);

            // an Openness that cannot generate into a folder: restored into the root, and the answer says why
            Siemens.Engineering.SW.ExternalSources.PlcExternalSource.FolderIgnored = true;
            try
            {
                deleted = Call("tia_delete_block", new JsonObject { ["name"] = "ZZ_Big_Test" })!;
                restored = Call("tia_restore_backup", new JsonObject { ["id"] = deleted["backup"]!["id"]!.GetValue<string>() })!;
                Assert.Contains("only moves blocks that compile", restored["folder_note"]!.GetValue<string>());
            }
            finally { Siemens.Engineering.SW.ExternalSources.PlcExternalSource.FolderIgnored = false; }
        }

        [Fact]
        public void Folder_lists_follow_the_filters()
        {
            ProjectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_In_Folder\" : Void\nBEGIN\nEND_FUNCTION\n", ["folder"] = "ZZ_Claude_Test" });
            Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"Other\" : Void\nBEGIN\nEND_FUNCTION\n", ["folder"] = "Machine" });
            var byName = Call("tia_list_blocks", new JsonObject { ["name_contains"] = "ZZ_" })!;
            Assert.Single(byName["folders"]!.AsArray());
            Assert.Equal("ZZ_Claude_Test", byName["folders"]![0]!["folder"]!.GetValue<string>());
            var byFolder = Call("tia_list_blocks", new JsonObject { ["folder"] = "ZZ_Claude_Test" })!;
            Assert.Null(byFolder["type_folders"]);
            Assert.Single(byFolder["folders"]!.AsArray());
            var all = Call("tia_list_blocks", new JsonObject())!;
            Assert.Equal(2, all["folders"]!.AsArray().Count);
        }

        [Fact]
        public void A_restore_says_where_the_block_went()
        {
            ProjectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = Broken });
            var deleted = Call("tia_delete_block", new JsonObject { ["name"] = "ZZ_Big_Test" })!;
            var restored = Call("tia_restore_backup", new JsonObject { ["id"] = deleted["backup"]!["id"]!.GetValue<string>() })!;
            Assert.Equal("root", restored["restored_to"]!.GetValue<string>());
        }

        [Fact]
        public void A_restored_broken_block_goes_back_to_its_folder_once_it_compiles()
        {
            // an Openness that cannot generate into a folder (V20 and V21 can: see the test above)
            ProjectWithPlc();
            var plc = session.ResolvePlc(null);
            Call("tia_write_source", new JsonObject { ["source"] = Fixed, ["folder"] = "ZZ_Claude_Test" });
            Call("tia_write_source", new JsonObject { ["source"] = Broken });
            var deleted = Call("tia_delete_block", new JsonObject { ["name"] = "ZZ_Big_Test" })!;
            Siemens.Engineering.SW.ExternalSources.PlcExternalSource.FolderIgnored = true;
            JsonNode restored;
            try { restored = Call("tia_restore_backup", new JsonObject { ["id"] = deleted["backup"]!["id"]!.GetValue<string>() })!; }
            finally { Siemens.Engineering.SW.ExternalSources.PlcExternalSource.FolderIgnored = false; }
            Assert.Equal("root", restored["restored_to"]!.GetValue<string>());
            Assert.Equal("ZZ_Claude_Test", restored["original_folder"]!.GetValue<string>());

            var fixedAgain = Call("tia_write_source", new JsonObject { ["source"] = Fixed })!;               // no 'folder'
            Assert.NotNull(fixedAgain["moved_back"]);
            Assert.Equal("ZZ_Claude_Test", fixedAgain["moved_to"]!["folder"]!.GetValue<string>());
            Assert.Equal("ZZ_Claude_Test", PlcOps.FindBlockOrType(plc, "ZZ_Big_Test").Folder);

            Call("tia_write_source", new JsonObject { ["source"] = Fixed.Replace("BEGIN", "BEGIN\n// v3") });   // remembered only once
            Assert.Equal("ZZ_Claude_Test", PlcOps.FindBlockOrType(plc, "ZZ_Big_Test").Folder);
        }

        [Fact]
        public void An_xml_restore_is_compiled_and_folders_can_be_left_out()
        {
            ProjectWithPlc();
            Call("tia_write_source", new JsonObject { ["source"] = Fixed, ["folder"] = "ZZ_Claude_Test" });
            var deleted = Call("tia_delete_block", new JsonObject { ["name"] = "ZZ_Big_Test" })!;
            Assert.Equal("xml", deleted["backup"]!["format"]!.GetValue<string>());
            var restored = Call("tia_restore_backup", new JsonObject { ["id"] = deleted["backup"]!["id"]!.GetValue<string>() })!;
            Assert.Equal(0, restored["compile"]!["errors"]!.GetValue<int>());
            Assert.Null(restored["block"]!["consistent"]);
            Assert.Equal("ZZ_Claude_Test", restored["restored_to"]!.GetValue<string>());

            var quick = Call("tia_list_blocks", new JsonObject { ["include_folders"] = false })!.AsObject();
            Assert.False(quick.ContainsKey("folders"));                                             // left out, not null
            Assert.False(quick.ContainsKey("type_folders"));
        }

        [Fact]
        public void A_block_that_compiles_after_generating_still_goes_into_its_folder()
        {
            // seen on V20: an FC using a DB from the same source could not be moved before the compile (no export of an
            // uncompiled block), stayed in the root with a move_warning, and then compiled without errors
            ProjectWithPlc();
            var r = Call("tia_write_source", new JsonObject
            {
                ["folder"] = "Multi",
                ["source"] = "DATA_BLOCK \"Multi_Data\"\nVERSION : 0.1\n   VAR\n      x : Int;\n   END_VAR\nBEGIN\nEND_DATA_BLOCK\n\n" +
                             "FUNCTION \"Multi_Fc\" : Void\nVERSION : 0.1\nBEGIN\n   // MAKE_INCONSISTENT FAILS_ALONE_ONCE\n   \"Multi_Data\".x := 1;\nEND_FUNCTION\n",
            })!;
            Assert.Null(r["move_warning"]);
            Assert.Contains("Multi_Fc", r["moved_to"]!["blocks"]!.AsArray().Select(b => b!.GetValue<string>()));
            Assert.Equal("Multi", r["blocks"]!.AsArray().Single(b => b!["name"]!.GetValue<string>() == "Multi_Fc")!["folder"]!.GetValue<string>());
        }
    }
}
