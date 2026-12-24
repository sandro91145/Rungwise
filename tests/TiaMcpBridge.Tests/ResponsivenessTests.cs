using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The bridge keeps answering while TIA Portal is busy, and a TIA Portal it starts runs as its own program.</summary>
    public class ResponsivenessTests : IDisposable
    {
        readonly string workDir;
        readonly Action<string, string> originalLaunch = TiaSession.LaunchPortal;

        public ResponsivenessTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            LogonStore.FilePath = Path.Combine(workDir, "logons.json");
            TiaSession.PollInterval = TimeSpan.FromMilliseconds(20);
            TiaSession.LaunchPortal = (exe, file) =>
                Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateUserStart", file);
        }

        public void Dispose()
        {
            TiaSession.LaunchPortal = originalLaunch;
            TiaSession.PollInterval = TimeSpan.FromSeconds(2);
            LogonStore.FilePath = null;
            try { Directory.Delete(workDir, true); } catch { }
        }

        // ------------------------------------------------------------- TIA Portal started as its own program

        [Fact]
        public void OpenProjectStartsTiaPortalAsItsOwnProgram()
        {
            var file = Path.Combine(workDir, "Line1.ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"Line1\" />");   // a project file's first line: the bridge looks before starting TIA Portal
            using (var session = new TiaSession())
            {
                var project = session.OpenProject(file, upgrade: false);
                Assert.Equal("Line1", Late.Str(project, "Name"));
                Assert.Contains("own program", session.ConnectionDescription);
                Assert.Single(session.GetProcesses()); // a normal TIA Portal process that others can attach to
            }
        }

        [Fact]
        public void ProtectedProjectIsLoggedOnByTiaPortalItself()
        {
            var file = Path.Combine(workDir, "Secret.ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"Secret\" />\nprotected:Project:engineer:pw");
            var asked = 0;
            using (var session = new TiaSession { LogonProvider = r => { asked++; return null; } })
            {
                var project = session.OpenProject(file, upgrade: false);
                Assert.Equal("Secret", Late.Str(project, "Name"));
                Assert.Equal(0, asked); // TIA Portal showed its own Log on box, not the bridge
            }
        }

        [Fact]
        public void ConnectStartWithUserInterfaceStartsItsOwnProgram()
        {
            using (var session = new TiaSession())
            {
                session.Connect("start", null, withUserInterface: true);
                Assert.Contains("own program", session.ConnectionDescription);
                Assert.Single(session.GetProcesses());
            }
        }

        // ------------------------------------------------------------- server stays responsive

        /// <summary>Feeds lines to the server like stdin, collects its answers like stdout.</summary>
        sealed class Pipe : TextReader
        {
            readonly BlockingCollection<string> lines = new BlockingCollection<string>();
            public void Send(string line) => lines.Add(line);
            public override void Close() => lines.CompleteAdding();
            public override string ReadLine() => lines.TryTake(out var l, Timeout.Infinite) ? l : null;
        }

        sealed class Collector : TextWriter
        {
            readonly List<string> lines = new List<string>();
            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
            public override void WriteLine(string value) { lock (lines) lines.Add(value); }

            public JsonObject WaitFor(int id, int timeoutMs = 10000)
            {
                var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (DateTime.UtcNow < end)
                {
                    lock (lines)
                        foreach (var l in lines)
                            if (JsonNode.Parse(l) is JsonObject o && o["id"]?.GetValue<int>() == id) return o;
                    Thread.Sleep(10);
                }
                throw new TimeoutException("no answer for id " + id);
            }
        }

        static string CallLine(int id, string tool, JsonObject args = null) => new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args ?? new JsonObject() },
        }.ToJsonString();

        static string Text(JsonObject answer) =>
            string.Join("\n", answer["result"]!["content"]!.AsArray().Select(c => c!["text"]!.GetValue<string>()));

        // windows seen on V20 (2026-12-06) while TIA Portal worked or waited: title, owner enabled (null: no owner), enabled
        [Theory]
        [InlineData("Openness access (0033:000666)", false, true, true)]      // the access question
        [InlineData("Log on", false, true, true)]                              // log on of a protected project
        [InlineData("InvisibleProgressHelperForm", true, true, false)]         // compile, project open: its owner stays enabled
        [InlineData("Opening project...", true, true, false)]                  // project open: the same
        [InlineData("", true, true, false)]                                    // TIA Portal's helper process
        [InlineData("Totally Integrated Automation Portal", null, false, false)] // the main window itself, disabled while busy
        public void Progress_windows_are_not_dialogs_that_wait_for_an_answer(string title, bool? ownerEnabled, bool enabled, bool waits) =>
            Assert.Equal(waits, OpennessPrompt.WaitsForAnswer(title, ownerEnabled, enabled));

        [Theory]
        [InlineData(null)]
        [InlineData("Automation License Manager")]
        public void A_slow_call_names_any_dialog_tia_portal_waits_on_or_says_one_may_hold_it(string dialog)
        {
            // a modal dialog of TIA Portal (seen on V20: the main window is disabled, the dialog owned by it) holds Openness calls
            var release = new ManualResetEventSlim();
            var tools = new List<Tool>
            {
                new Tool { Name = "tia_list_blocks", Title = "slow", Description = "slow", InputSchema = new Schema().Build(),
                           Handler = a => { JobProgress.Set("Attaching to TIA Portal process 4711. If it asks, click Yes there."); release.Wait(10000); return "17 blocks"; } },
            };
            var server = new McpServer(tools, "test") { CallTimeout = TimeSpan.FromMilliseconds(300) };
            var input = new Pipe();
            var output = new Collector();
            var run = new Thread(() => server.Run(input, output)) { IsBackground = true };
            var before = OpennessPrompt.OpenWindows;
            OpennessPrompt.OpenWindows = () => dialog == null ? new List<(int, string)>() : new List<(int, string)> { (4711, dialog) };
            try
            {
                run.Start();
                input.Send(CallLine(1, "tia_list_blocks"));
                var late = Text(output.WaitFor(1));
                Assert.Contains("continues in the background", late);
                Assert.Contains("click Yes there. ", late);                                   // its own period, not "there.."
                Assert.False(late.Contains(".."), late);
                if (dialog == null) Assert.Contains("a window in TIA Portal waiting for an answer may be holding it", late);
                else
                {
                    Assert.Contains("Action needed: TIA Portal (process 4711) shows the window 'Automation License Manager' and waits for an answer", late);
                    Assert.DoesNotContain("another copy of it such as the Claude Desktop extension", late);
                }
            }
            finally
            {
                OpennessPrompt.OpenWindows = before;
                release.Set();
                input.Close();
                run.Join(5000);
            }
        }

        [Fact]
        public void A_call_held_up_by_an_openness_prompt_says_so()
        {
            // seen on V20 (2026-12-06): the Claude Desktop extension's first attach opened 'Openness access', and tia-dev's
            // tia_list_blocks answered only "takes longer than 40 s" for 91 s, until the window was closed
            var release = new ManualResetEventSlim();
            var tools = new List<Tool>
            {
                new Tool { Name = "tia_list_blocks", Title = "slow", Description = "slow", InputSchema = new Schema().Build(),
                           Handler = a => { release.Wait(10000); return "17 blocks"; } },
                new Tool { Name = "tia_list_plcs", Title = "plcs", Description = "plcs", InputSchema = new Schema().Build(), Handler = a => "PLC_1" },
            };
            var server = new McpServer(tools, "test") { CallTimeout = TimeSpan.FromMilliseconds(300) };
            var input = new Pipe();
            var output = new Collector();
            var run = new Thread(() => server.Run(input, output)) { IsBackground = true };
            var before = OpennessPrompt.OpenWindows;
            OpennessPrompt.OpenWindows = () => new List<(int, string)> { (8784, "Openness access (0033:000666)") };
            try
            {
                run.Start();
                input.Send(CallLine(1, "tia_list_blocks"));
                var late = Text(output.WaitFor(1));
                Assert.Contains("continues in the background", late);
                Assert.Contains("Action needed: TIA Portal (process 8784) shows its 'Openness access (0033:000666)' window", late);
                Assert.Contains("another copy of it such as the Claude Desktop extension", late);

                input.Send(CallLine(2, "tia_list_plcs"));
                var busy = Text(output.WaitFor(2, 2000));
                Assert.Contains("still busy", busy);
                Assert.Contains("Action needed", busy);
            }
            finally
            {
                OpennessPrompt.OpenWindows = before;
                release.Set();
                input.Close();
                run.Join(5000);
            }
        }

        [Fact]
        public void A_write_that_never_answers_says_what_it_waits_on_and_that_the_project_may_be_partly_changed()
        {
            // reviewer, 2026-12-18: no write may wait without end. A fake TIA Portal that never returns from the write.
            var never = new ManualResetEventSlim();
            var tools = new List<Tool>
            {
                new Tool { Name = "tia_apply_pending_change", Title = "apply", Description = "apply", InputSchema = new Schema().Str("id", "the change").Build(), Writes = true,
                           Handler = a => { JobProgress.Set("compiling ZZ_Motor"); never.Wait(20000); return "applied"; } },
                new Tool { Name = "tia_list_blocks", Title = "list", Description = "list", InputSchema = new Schema().Build(),
                           Handler = a => { never.Wait(20000); return "blocks"; } },
                new Tool { Name = "tia_status", Title = "status", Description = "status", InputSchema = new Schema().Build(), Handler = a => "idle" },
            };
            var server = new McpServer(tools, "test") { CallTimeout = TimeSpan.FromMilliseconds(300), LongWait = TimeSpan.FromSeconds(3) };      // room for a busy PC between the first two answers
            var input = new Pipe();
            var output = new Collector();
            var run = new Thread(() => server.Run(input, output)) { IsBackground = true };
            run.Start();

            input.Send(CallLine(1, "tia_apply_pending_change", new JsonObject { ["id"] = "20261218-1" }));
            var first = Text(output.WaitFor(1));
            Assert.Contains("continues in the background", first);
            Assert.Contains("compiling ZZ_Motor", first);
            Assert.Contains("partly changed", first);
            Assert.Contains("tia_list_backups", first);

            input.Send(CallLine(2, "tia_status"));
            var early = Text(output.WaitFor(2, 2000));
            Assert.Contains("partly changed", early);
            Assert.DoesNotContain("waiting_long", early);

            Thread.Sleep(3000);
            input.Send(CallLine(3, "tia_status"));
            var late = Text(output.WaitFor(3, 2000));
            Assert.Contains("waiting_long", late);
            Assert.Contains("last step: compiling ZZ_Motor", late);
            Assert.Contains("window waiting for an answer", late);

            never.Set();
            input.Send(CallLine(4, "tia_status", new JsonObject { ["wait_seconds"] = 5 }));
            Assert.Contains("applied", Text(output.WaitFor(4)));

            // a read that is slow says nothing about changes
            never.Reset();
            input.Send(CallLine(5, "tia_list_blocks"));
            var read = Text(output.WaitFor(5));
            Assert.Contains("continues in the background", read);
            Assert.DoesNotContain("partly changed", read);
            never.Set();
            input.Send(CallLine(6, "tia_status", new JsonObject { ["wait_seconds"] = 5 }));
            Assert.Contains("blocks", Text(output.WaitFor(6)));
            input.Close();
            Assert.True(run.Join(5000));
        }

        [Fact]
        public void SlowCallContinuesInTheBackgroundAndPingStillAnswers()
        {
            var release = new ManualResetEventSlim();
            var tools = new List<Tool>
            {
                new Tool { Name = "tia_open_project", Title = "slow", Description = "slow", InputSchema = new Schema().Build(),
                           Handler = a => { JobProgress.Set("loading the project"); release.Wait(10000); return "opened"; } },
                new Tool { Name = "tia_status", Title = "status", Description = "status", InputSchema = new Schema().Build(), Handler = a => "idle" },
                new Tool { Name = "tia_list_plcs", Title = "plcs", Description = "plcs", InputSchema = new Schema().Build(), Handler = a => "PLC_1" },
            };
            var server = new McpServer(tools, "test") { CallTimeout = TimeSpan.FromMilliseconds(300) };
            var input = new Pipe();
            var output = new Collector();
            var run = new Thread(() => server.Run(input, output)) { IsBackground = true };
            run.Start();

            input.Send(CallLine(1, "tia_open_project", new JsonObject { ["path"] = @"C:\Projects\Line1\Line1.ap20" }));
            var first = output.WaitFor(1);
            Assert.Contains("continues in the background", Text(first));
            Assert.Contains("Line1.ap20", Text(first));
            Assert.False(first["result"]!["isError"]!.GetValue<bool>());

            // protocol messages are answered at once, although the TIA thread is busy
            input.Send("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}");
            Assert.NotNull(output.WaitFor(2, 2000)["result"]);

            // another TIA call is refused with a clear message instead of piling up
            input.Send(CallLine(3, "tia_list_plcs"));
            var busy = output.WaitFor(3, 2000);
            Assert.True(busy["result"]!["isError"]!.GetValue<bool>());
            Assert.Contains("still busy", Text(busy));

            // tia_status reports progress without waiting for TIA Portal
            input.Send(CallLine(4, "tia_status"));
            var status = Text(output.WaitFor(4, 2000));
            Assert.Contains("loading the project", status);

            // when it finishes, tia_status (wait_seconds) returns its result
            input.Send(CallLine(5, "tia_status", new JsonObject { ["wait_seconds"] = 5 }));
            Thread.Sleep(100);
            release.Set();
            var done = Text(output.WaitFor(5));
            Assert.Contains("finished", done);
            Assert.Contains("opened", done);

            // and the TIA thread is free again
            input.Send(CallLine(6, "tia_list_plcs"));
            Assert.Contains("PLC_1", Text(output.WaitFor(6)));
            input.Close();
            Assert.True(run.Join(5000));
        }

        [Fact]
        public void Call_titles_never_use_source_code()
        {
            // the crash from the real project: an SCL source with a // comment was taken for a path
            var source = "FUNCTION_BLOCK \"ZZ_Big_Test\"\nVERSION : 0.1\n   VAR_INPUT Start : Bool; // start request\n   END_VAR\nBEGIN\n   #x := 1; // c:\\temp|<>\nEND_FUNCTION_BLOCK\n";
            Assert.Equal("tia_write_source ZZ_Claude_Test", McpServer.Describe("tia_write_source", new JsonObject { ["source"] = source, ["folder"] = "ZZ_Claude_Test" }));
            Assert.Equal("tia_write_source", McpServer.Describe("tia_write_source", new JsonObject { ["source"] = source }));
            Assert.Equal("tia_import_xml block", McpServer.Describe("tia_import_xml", new JsonObject { ["kind"] = "block", ["xml"] = "<Document>\n<a/>\n</Document>" }));
            Assert.Equal("tia_open_project Line1.ap20", McpServer.Describe("tia_open_project", new JsonObject { ["path"] = @"F:\Visual Studio\Line1.S7TIA\Line1.ap20" }));
            Assert.Equal("tia_edit_networks FB14", McpServer.Describe("tia_edit_networks", new JsonObject { ["name"] = "FB14", ["edits"] = new JsonArray() }));
            Assert.Equal("tia_copy_block ZZ_Copy", McpServer.Describe("tia_copy_block", new JsonObject { ["source"] = "Main", ["new_name"] = "ZZ_Copy" }));
        }

        [Fact]
        public void A_write_with_comments_in_the_source_is_answered()
        {
            var tools = new List<Tool>
            {
                new Tool { Name = "tia_write_source", Title = "w", Description = "w", InputSchema = new Schema().Build(), Handler = a => "generated" },
            };
            var server = new McpServer(tools, "test") { CallTimeout = TimeSpan.FromSeconds(5) };
            var input = new Pipe();
            var output = new Collector();
            var run = new Thread(() => server.Run(input, output)) { IsBackground = true };
            run.Start();
            input.Send(CallLine(1, "tia_write_source", new JsonObject { ["source"] = "FUNCTION \"A\" : Void\n// comment \"quoted\" <x>|\nBEGIN\nEND_FUNCTION\n" }));
            Assert.Contains("generated", Text(output.WaitFor(1)));
            input.Close();
            Assert.True(run.Join(5000));
        }

        [Fact]
        public void Parallel_short_calls_wait_for_each_other_instead_of_answering_busy()
        {
            // seen on TIA Portal V20: tia_compile, tia_compile, tia_list_blocks sent at once; the third answered
            // "still busy with 'tia_compile ...' (running 0 s)" because the second and third both waited for the first
            ThreadPool.GetMinThreads(out var minWorkers, out var minIo);
            ThreadPool.SetMinThreads(Math.Max(minWorkers, 32), minIo);   // waiters in parallel, as in the bridge under load
            var running = 0;
            var overlapped = false;
            string Work(string result)
            {
                if (Interlocked.Increment(ref running) > 1) overlapped = true;
                Thread.Sleep(150);
                Interlocked.Decrement(ref running);
                return result;
            }
            var tools = new List<Tool>
            {
                new Tool { Name = "tia_compile", Title = "c", Description = "c", InputSchema = new Schema().Build(), Handler = a => Work("compiled " + a.Str("block")) },
                new Tool { Name = "tia_list_blocks", Title = "l", Description = "l", InputSchema = new Schema().Build(), Handler = a => Work("blocks") },
            };
            var server = new McpServer(tools, "test") { CallTimeout = TimeSpan.FromSeconds(5) };
            var input = new Pipe();
            var output = new Collector();
            var run = new Thread(() => server.Run(input, output)) { IsBackground = true };
            run.Start();
            input.Send(CallLine(1, "tia_compile", new JsonObject { ["block"] = "A" }));
            input.Send(CallLine(2, "tia_compile", new JsonObject { ["block"] = "B" }));
            input.Send(CallLine(3, "tia_list_blocks"));
            input.Send(CallLine(4, "tia_list_blocks"));
            Assert.Contains("compiled A", Text(output.WaitFor(1)));
            Assert.Contains("compiled B", Text(output.WaitFor(2)));
            foreach (var id in new[] { 3, 4 })
            {
                var answer = output.WaitFor(id);
                Assert.False(answer["result"]!["isError"]!.GetValue<bool>(), Text(answer));
                Assert.Equal("blocks", Text(answer));
            }
            Assert.False(overlapped);                                        // still one call at a time in TIA Portal
            input.Close();
            Assert.True(run.Join(5000));
        }

        [Fact]
        public void BackgroundResultIsAddedToTheNextAnswer()
        {
            var tools = new List<Tool>
            {
                new Tool { Name = "slow", Title = "slow", Description = "slow", InputSchema = new Schema().Build(), Handler = a => { Thread.Sleep(600); return "slow result"; } },
                new Tool { Name = "fast", Title = "fast", Description = "fast", InputSchema = new Schema().Build(), Handler = a => "fast result" },
            };
            var finished = new ManualResetEventSlim();
            var server = new McpServer(tools, "test") { CallTimeout = TimeSpan.FromMilliseconds(200), BackgroundFinished = title => finished.Set() };
            var input = new Pipe();
            var output = new Collector();
            var run = new Thread(() => server.Run(input, output)) { IsBackground = true };
            run.Start();
            input.Send(CallLine(1, "slow"));
            Assert.Contains("background", Text(output.WaitFor(1)));
            // until the slow call has finished, not a fixed 800 ms: on a busy VM it once took longer ("still busy with 'slow'")
            Assert.True(finished.Wait(10000), "the slow call did not finish");
            input.Send(CallLine(2, "fast"));
            var next = Text(output.WaitFor(2));
            Assert.Contains("slow result", next);
            Assert.Contains("fast result", next);
            input.Close();
            Assert.True(run.Join(5000));
        }
    }
}
