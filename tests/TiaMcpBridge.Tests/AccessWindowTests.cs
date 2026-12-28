using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>TIA Portal's 'Openness access' window opened behind Claude Desktop and nobody saw it (bug 125).</summary>
    public class AccessWindowTests : IDisposable
    {
        const string Title = "Openness access (0033:000666)";
        readonly Type process;

        public AccessWindowTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            var portal = OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal");
            Late.CallStatic(portal, "ResetSimulation");
            Late.CallStatic(portal, "SimulateRunningInstance", 5644);
            process = OpennessRuntime.RequireType("Siemens.Engineering.TiaPortalProcess");
            ActivityJournal.FilePath = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N") + ".jsonl");
            AccessWindow.Every = TimeSpan.FromMilliseconds(20);
        }

        public void Dispose()
        {
            process.GetProperty("Attaching")!.SetValue(null, null);
            AccessWindow.Find = () => new List<(IntPtr, IntPtr)>();
            AccessWindow.Flash = (window, on) => { };
            AccessWindow.Every = TimeSpan.FromMilliseconds(500);
            OpennessPrompt.OpenWindows = () => new List<(int, string)>();
        }

        sealed class Lines : TextReader
        {
            readonly BlockingCollection<string> lines = new BlockingCollection<string>();
            public void Call(int id, string tool, string args = "{}") => lines.Add(
                "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + args + "}}");
            public void End() => lines.CompleteAdding();
            public override string ReadLine() => lines.TryTake(out var l, Timeout.Infinite) ? l : null;
        }

        sealed class Answers : TextWriter
        {
            readonly BlockingCollection<string> lines = new BlockingCollection<string>();
            public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
            public override void WriteLine(string value) => lines.Add(value);
            public string Next()
            {
                Assert.True(lines.TryTake(out var l, 10000), "no answer");
                return string.Join("\n", JsonNode.Parse(l)!["result"]!["content"]!.AsArray().Select(c => c!["text"]!.GetValue<string>()));
            }
        }

        [Fact]
        public void Tia_connect_answers_as_soon_as_the_window_is_seen_and_the_attach_goes_on()
        {
            var answered = new ManualResetEventSlim();
            var flashes = new ConcurrentQueue<string>();
            bool open = false;
            AccessWindow.Find = () => Volatile.Read(ref open) ? new List<(IntPtr, IntPtr)> { (new IntPtr(7), new IntPtr(9)) } : new List<(IntPtr, IntPtr)>();
            AccessWindow.Flash = (window, on) => flashes.Enqueue(window + (on ? " on" : " off"));
            OpennessPrompt.OpenWindows = () => Volatile.Read(ref open) ? new List<(int, string)> { (5644, Title) } : new List<(int, string)>();
            process.GetProperty("Attaching")!.SetValue(null, (Action)(() => { Volatile.Write(ref open, true); answered.Wait(20000); Volatile.Write(ref open, false); }));

            using (var session = new TiaSession())
            {
                var server = new McpServer(ToolCatalog.Build(session, false), "test");          // the real 40 s: the answer must not wait for them
                var input = new Lines();
                var output = new Answers();
                var run = new Thread(() => server.Run(input, output)) { IsBackground = true };
                run.Start();
                try
                {
                    var clock = Stopwatch.StartNew();
                    input.Call(1, "tia_connect");
                    var text = output.Next();
                    Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), "answered after " + clock.Elapsed);
                    Assert.Contains("waits for the user", text);
                    Assert.Contains("shows its '" + Title + "' window", text);
                    Assert.Contains("may be behind others", text);
                    Assert.Contains(OpennessPrompt.HowToAnswer, text);
                    Assert.Contains("NOT cancelled", text);
                    Assert.DoesNotContain("takes longer than", text);

                    Thread.Sleep(200);                                                    // many looks later: still one flash
                    Assert.Equal(new[] { "9 on" }, flashes.ToArray());

                    answered.Set();
                    input.Call(2, "tia_status", "{\"wait_seconds\":40}");
                    Assert.Contains("connected", output.Next());
                    Assert.True(session.IsConnected);
                    Assert.Equal(new[] { "9 on", "9 off" }, flashes.ToArray());           // answered: the flashing ends
                    Assert.False(AccessWindow.Holding);
                }
                finally { answered.Set(); input.End(); run.Join(5000); }
            }
        }

        [Fact]
        public void An_attach_without_the_window_flashes_nothing()
        {
            var flashes = 0;
            AccessWindow.Flash = (window, on) => flashes++;
            using (var session = new TiaSession())
            {
                session.Connect("attach", null, true);
                Assert.True(session.IsConnected);
            }
            Assert.Equal(0, flashes);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr CreateWindowExW(uint ex, string type, string title, uint style, int x, int y, int w, int h, IntPtr owner, IntPtr menu, IntPtr module, IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();

        [Fact]
        public void The_window_with_the_taskbar_button_is_found_and_flashing_does_not_take_the_focus()
        {
            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return;
            var before = AccessWindow.Portals;
            // as on V20: the access window is owned by the main window. Visible, a caption, never activated.
            const uint style = 0x10C00000, noActivate = 0x08000000;
            var main = CreateWindowExW(noActivate, "STATIC", "ZZ main", style, 0, 0, 200, 80, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            var access = CreateWindowExW(noActivate, "STATIC", Title, style, 0, 0, 200, 80, main, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            try
            {
                Assert.NotEqual(IntPtr.Zero, access);
                AccessWindow.Portals = () => new[] { Process.GetCurrentProcess().Id };
                Assert.Equal((access, main), Assert.Single(AccessWindow.FindWindows()));

                AccessWindow.FlashTaskbar(main, true);
                var front = GetForegroundWindow();
                Assert.True(front != main && front != access, "the flashing brought the window to the front");
                AccessWindow.FlashTaskbar(main, false);

                AccessWindow.Portals = () => new int[0];                                  // another program's window with that title
                Assert.Empty(AccessWindow.FindWindows());
            }
            finally { AccessWindow.Portals = before; DestroyWindow(access); DestroyWindow(main); }
        }
    }
}
