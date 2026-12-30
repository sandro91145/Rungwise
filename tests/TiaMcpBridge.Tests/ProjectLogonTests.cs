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
    /// <summary>Protected projects (TIA Portal user management): the Log on window is asked through TiaSession.LogonProvider.</summary>
    public class ProjectLogonTests : IDisposable
    {
        readonly TiaSession session;
        readonly McpServer server;
        readonly string workDir;
        readonly List<ProjectLogonRequest> requests = new List<ProjectLogonRequest>();
        readonly Queue<ProjectLogon> answers = new Queue<ProjectLogon>();

        public ProjectLogonTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(workDir, "changes.jsonl");
            LogonStore.FilePath = Path.Combine(workDir, "logons.json");
            session = new TiaSession
            {
                LogonProvider = request =>
                {
                    requests.Add(request);
                    return answers.Count > 0 ? answers.Dequeue() : null;
                },
            };
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            session.Connect("start", null, withUserInterface: false);
        }

        public void Dispose()
        {
            session.Dispose();
            LogonStore.FilePath = null;
            Staging.Root = TestIsolation.StagingRoot;
            Staging.Forced = null;
            try { Directory.Delete(workDir, true); } catch { }
        }

        string ProjectFile(string name, string content)
        {
            var file = Path.Combine(workDir, name + ".ap20");
            File.WriteAllText(file, content);
            return file;
        }

        static ProjectLogon Logon(string user, string password, string type = "local") =>
            new ProjectLogon { UserName = user, Password = ProjectLogon.Secure(password), UserType = type };

        [Fact]
        public void Another_bridge_holding_the_logons_is_waited_for_and_nothing_is_lost()
        {
            // another bridge (another process) is in the middle of a load-change-save: it holds the shared lock
            var held = new System.Threading.ManualResetEventSlim();
            var release = new System.Threading.ManualResetEventSlim();
            var other = new System.Threading.Thread(() =>
            {
                using (var mutex = new System.Threading.Mutex(false, Log.MutexName(LogonStore.FilePath, "Logons")))
                {
                    mutex.WaitOne();
                    held.Set();
                    release.Wait();
                    mutex.ReleaseMutex();
                }
            });
            other.Start();
            held.Wait();

            var put = System.Threading.Tasks.Task.Run(() => LogonStore.Put(@"C:\Projects\A.ap20", new ProjectLogon { UserName = "a" }));
            Assert.False(put.Wait(500));                                   // waits for the other bridge
            release.Set();
            Assert.True(put.Wait(5000));
            other.Join();

            // and many at once: every one is kept
            var all = new System.Threading.Tasks.Task[20];
            for (var i = 0; i < all.Length; i++)
            {
                var n = i;
                all[i] = System.Threading.Tasks.Task.Run(() => LogonStore.Put(@"C:\Projects\P" + n + ".ap20", new ProjectLogon { UserName = "u" + n }));
            }
            System.Threading.Tasks.Task.WaitAll(all);
            Assert.Equal("a", LogonStore.Get(@"C:\Projects\A.ap20")?.UserName);
            for (var i = 0; i < all.Length; i++) Assert.Equal("u" + i, LogonStore.Get(@"C:\Projects\P" + i + ".ap20")?.UserName);
            Assert.Empty(Directory.GetFiles(workDir, "logons.json.tmp-*"));
        }

        [Fact]
        public void A_logons_file_that_cannot_be_read_is_never_saved_over()
        {
            // half written by an older bridge, or damaged: the logons in it must survive until someone looks at it
            var truncated = "{\r\n  \"C:\\\\PROJECTS\\\\A.AP20\": {\r\n    \"UserType\": \"local\",\r\n    \"UserN";
            File.WriteAllText(LogonStore.FilePath, truncated);

            Assert.Null(LogonStore.Get(@"C:\Projects\A.ap20"));
            LogonStore.Put(@"C:\Projects\B.ap20", new ProjectLogon { UserName = "b" });
            LogonStore.ForgetPassword(@"C:\Projects\A.ap20");
            Assert.Equal(0, LogonStore.Count);
            Assert.Equal(truncated, File.ReadAllText(LogonStore.FilePath));

            Assert.Equal(0, LogonStore.ForgetAll());                       // the user's "Forget saved logons" still removes it
            Assert.False(File.Exists(LogonStore.FilePath));
        }

        [Fact]
        public void A_logon_saved_under_the_old_spelling_is_still_found()
        {
            // reviewer, 2026-12-07, after 484c37d: the key became the canonical path, so a logon saved for Z:\Line1 (stored
            // under Z:\...) was no longer found once Z: resolves to \\server\share, and the user was asked again
            if (!System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) return;
            var before = ProjectFiles.DriveTarget;
            try
            {
                const string onZ = @"Z:\Line1\Line1.ap20";
                ProjectFiles.DriveTarget = d => null;                                       // saved by the old bridge: Z:\ kept
                LogonStore.Put(onZ, new ProjectLogon { UserName = "engineer", Password = ProjectLogon.Secure("pw-1"), Remember = true });
                Assert.Contains(@"Z:\\LINE1", File.ReadAllText(LogonStore.FilePath));

                ProjectFiles.DriveTarget = d => d == "Z:" ? @"\\server\share" : null;       // the new bridge
                var found = LogonStore.Get(onZ);
                Assert.NotNull(found);
                Assert.Equal("engineer", found!.UserName);
                if (LogonStore.CanProtect) Assert.Equal("pw-1", ProjectLogon.Plain(found.Password));   // passwords are kept on net48 only
                var text = File.ReadAllText(LogonStore.FilePath);                         // moved to the new key, once
                Assert.Contains(@"\\\\SERVER\\SHARE\\LINE1", text);
                Assert.DoesNotContain(@"Z:\\LINE1", text);
                Assert.Equal("engineer", LogonStore.Get(@"\\server\share\Line1\Line1.ap20")!.UserName);
                if (LogonStore.CanProtect) Assert.Equal("pw-1", ProjectLogon.Plain(LogonStore.Get(@"\\server\share\Line1\Line1.ap20")!.Password));

                // a rejected password is forgotten under the old key too
                ProjectFiles.DriveTarget = d => null;
                LogonStore.Put(@"Z:\Line2\Line2.ap20", new ProjectLogon { UserName = "engineer", Password = ProjectLogon.Secure("pw-2"), Remember = true });
                ProjectFiles.DriveTarget = d => d == "Z:" ? @"\\server\share" : null;
                LogonStore.ForgetPassword(@"Z:\Line2\Line2.ap20");
                ProjectFiles.DriveTarget = d => null;
                Assert.Null(LogonStore.Get(@"Z:\Line2\Line2.ap20")!.Password);

                // a new Put drops the old entry, so one project has one logon
                ProjectFiles.DriveTarget = d => d == "Z:" ? @"\\server\share" : null;
                LogonStore.Put(@"Z:\Line2\Line2.ap20", new ProjectLogon { UserName = "other", Password = ProjectLogon.Secure("pw-3"), Remember = true });
                Assert.DoesNotContain(@"Z:\\LINE2", File.ReadAllText(LogonStore.FilePath));
            }
            finally { ProjectFiles.DriveTarget = before; }
        }

        [Fact]
        public void No_password_shows_up_in_any_log_file_or_answer()
        {
            // reviewer, 2026-12-10: a logon typed into the window (remembered), then the saved one, and a few calls in between;
            // the password must not appear in the log, the activity journal, the change log, the pending changes, tia_status
            // or any answer, nor as plain text in the logons file
            const string user = "zz_engineer_42", password = "Pw-7f3K!q9-zz";
            var log = Path.Combine(workDir, "bridge.log");
            Log.Init(log);
            var answers = new List<string>();
            string Call(string tool, JsonObject args = null)
            {
                var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = answers.Count + 1, ["method"] = "tools/call",
                                               ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args ?? new JsonObject() } };
                var text = server.HandleLine(request.ToJsonString())!.ToJsonString();
                answers.Add(text);
                return text;
            }
            try
            {
                var file = ProjectFile("Secret", "protected:Project:" + user + ":" + password);
                var typed = Logon(user, password);
                typed.Remember = true;
                this.answers.Enqueue(Logon(user, "not-it"));                       // mistyped once
                this.answers.Enqueue(typed);                                       // typed into the Log on window, "Remember" ticked
                Call("tia_open_project", new JsonObject { ["path"] = file, ["user"] = user });
                Assert.Equal(2, requests.Count);
                Call("tia_status");
                Call("tia_project_info");
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = "PLC_1" });
                Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Fc\" : Void\nBEGIN\nEND_FUNCTION\n" });
                Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Fc\" : Void\nBEGIN\n;\nEND_FUNCTION\n" });
                Staging.Root = Path.Combine(workDir, "staging");                  // its own: the other tests share theirs
                Staging.Forced = true;                                             // a change staged in review mode
                try { Call("tia_write_source", new JsonObject { ["source"] = "FUNCTION \"ZZ_Fc2\" : Void\nBEGIN\nEND_FUNCTION\n" }); }
                finally { Staging.Forced = null; }
                Call("tia_list_blocks");
                Call("tia_list_backups");
                Call("tia_pending_changes");
                Call("tia_close_project", new JsonObject { ["save"] = true });
                if (!LogonStore.CanProtect) this.answers.Enqueue(Logon(user, password));   // net8: no password is kept, so it is typed again
                Call("tia_open_project", new JsonObject { ["path"] = file });   // the saved logon (net48), or typed again
                Call("tia_status");
            }
            finally { Log.Close(); }

            var everything = new List<(string where, string text)>();
            for (var i = 0; i < answers.Count; i++) everything.Add(("answer " + (i + 1), answers[i]));
            foreach (var path in new[] { log, ActivityJournal.FilePath, ChangeLog.FilePath, LogonStore.FilePath })
                if (File.Exists(path)) everything.Add((Path.GetFileName(path), File.ReadAllText(path)));
            foreach (var path in Directory.Exists(Staging.Root) ? Directory.GetFiles(Staging.Root) : new string[0])
                everything.Add(("staging " + Path.GetFileName(path), File.ReadAllText(path)));
            Staging.Root = TestIsolation.StagingRoot;
            Assert.True(everything.Count >= 15, "expected the answers and the files: " + everything.Count);
            Assert.Contains(everything, e => e.where == "bridge.log" && e.text.Contains("tia_open_project"));   // the log was written
            Assert.Contains(everything, e => e.where.StartsWith("staging ") && e.text.Contains("ZZ_Fc2"));     // and the pending change
            foreach (var (where, text) in everything)
            {
                Assert.False(text.Contains(password), "the password is in " + where);
                Assert.False(text.Contains(user + ":"), "user name and password together in " + where);
                // who logs on is in the saved logons only: the other files go along with a problem report (reviewer, 2026-12-19)
                if (where != Path.GetFileName(LogonStore.FilePath) && !where.StartsWith("answer "))
                    Assert.False(text.Contains(user), "the user name is in " + where);
            }
        }

        [Fact]
        public void UnprotectedProjectOpensWithoutLogOn()
        {
            var project = session.OpenProject(ProjectFile("Open", "fake"), upgrade: false);
            Assert.NotNull(project);
            Assert.Empty(requests);
        }

        [Fact]
        public void ProtectedProjectAsksAndOpens()
        {
            answers.Enqueue(Logon("engineer", "s3cret!"));
            var project = session.OpenProject(ProjectFile("Line1", "protected:Project:engineer:s3cret!"), upgrade: false);
            Assert.Equal("Line1", Late.Str(project, "Name"));
            var request = Assert.Single(requests);
            Assert.Equal("Line1", request.ProjectName);
            Assert.Null(request.Error);
            Assert.Equal("local", request.UserType);
            // the user name is remembered for the next time, the password is not (not ticked)
            var saved = LogonStore.Get(Path.Combine(workDir, "Line1.ap20"));
            Assert.Equal("engineer", saved.UserName);
            Assert.Null(saved.Password);
        }

        [Fact]
        public void WrongPasswordAsksAgainWithTheError()
        {
            answers.Enqueue(Logon("engineer", "wrong"));
            answers.Enqueue(Logon("engineer", "right"));
            session.OpenProject(ProjectFile("Line2", "protected:Project:engineer:right"), upgrade: false);
            Assert.Equal(2, requests.Count);
            Assert.Equal(2, requests[1].Attempt);
            Assert.Equal("The user name or password is wrong, or this user is switched off. Try again.", requests[1].Error);
            Assert.StartsWith("Error when calling method", requests[1].Details);
            Assert.EndsWith("activate your user account..", requests[1].Details);               // all of it, as it came
            Assert.Null(requests[0].Details);
            Assert.Equal("engineer", requests[1].UserName); // pre-filled with what was typed
        }

        [Fact]
        public void GivesUpAfterThreeWrongAttempts()
        {
            for (var i = 0; i < 3; i++) answers.Enqueue(Logon("engineer", "wrong" + i));
            var e = Assert.Throws<UserError>(() => session.OpenProject(ProjectFile("Line3", "protected:Project:engineer:right"), upgrade: false));
            Assert.Contains("Could not log on", e.Message);
            Assert.Contains("(The user name or password is wrong, or this user is switched off). Check", e.Message);
            Assert.DoesNotContain("Siemens.Engineering", e.Message);
            Assert.Equal(3, requests.Count);
        }

        // V20's text as in the log of 2026-12-29 (path made up); V21 has the same sentences in its resources, read 2026-12-30
        const string Lines = "Error when calling method 'Retrieve' of type 'Siemens.Engineering.ProjectComposition'.\r\n\r\nUnable to retrieve the project.\r\n\r\nUnable to open the project under path 'C:\\Projects\\Line1\\Line1.ap20'.\r\n\r\n" +
                             "The project is protected. Either login or authentication is failed with provided credentials. ";

        [Theory]
        [InlineData("Either your credentials are incorrect or the user account you are trying to log in with is deactivated. Log in with correct credentials or contact a user who can activate your user account..", true)]
        [InlineData("Unknown user and/or incorrect password.", true)]
        [InlineData("The UMC server cannot be reached..", false)]
        [InlineData("The password has expired..", false)]
        [InlineData("Benutzername oder Passwort ist falsch..", false)]                       // a language not seen yet: TIA Portal's own words, no guess
        public void Only_a_reason_about_the_user_or_password_is_said_in_short(string reason, bool wrong)
        {
            Assert.Equal(wrong, LogonFailure.IsWrong(Lines + reason));
            Assert.Equal("Unable to retrieve the project. The project is protected. Either login or authentication is failed with provided credentials. " + reason.Replace("..", "."), LogonFailure.Shorter(Lines + reason));
        }

        [Theory]
        [InlineData("Not enough memory.", "Not enough memory.")]
        [InlineData("Wait...", "Wait...")]
        [InlineData("Unable to open 'C:\\Projects\\Line1\\Line1.ap21'.", "Unable to open 'C:\\Projects\\Line1\\Line1.ap21'.")]   // all there is: kept
        [InlineData("", "")]
        public void Another_error_keeps_its_text(string text, string shorter)
        {
            Assert.False(LogonFailure.IsWrong(text));
            Assert.Equal(shorter, LogonFailure.Shorter(text));
        }

#if NETFRAMEWORK
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void The_window_says_it_in_short_and_shows_all_on_request(bool dark)
        {
            Exception? failed = null;
            var ui = new System.Threading.Thread(() =>
            {
                var before = TiaMcpBridge.App.Theme.PaletteForTest;
                try
                {
                    TiaMcpBridge.App.Theme.PaletteForTest = dark ? TiaMcpBridge.App.Theme.Dark : TiaMcpBridge.App.Theme.Light;
                    using (var window = new TiaMcpBridge.App.LogonDialog(new ProjectLogonRequest { ProjectName = "Line1", ProjectPath = @"C:\Projects\Line1\Line1.ap20", UserName = "engineer", Attempt = 2, Error = LogonFailure.Wrong + " Try again.", Details = Lines }))
                    {
                        IEnumerable<System.Windows.Forms.Control> All(System.Windows.Forms.Control c) => c.Controls.Cast<System.Windows.Forms.Control>().SelectMany(x => new[] { x }.Concat(All(x)));
                        void Picture(string name)
                        {
                            System.Windows.Forms.Application.DoEvents();
                            using (var picture = new System.Drawing.Bitmap(window.Width, window.Height))
                            {
                                window.DrawToBitmap(picture, new System.Drawing.Rectangle(System.Drawing.Point.Empty, window.Size));
                                var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                                if (!string.IsNullOrEmpty(folder)) picture.Save(Path.Combine(folder, "logon-" + name + (dark ? "-dark" : "") + ".png"));
                            }
                        }
                        window.Show();
                        Picture("short");
                        var details = All(window).OfType<System.Windows.Forms.Button>().Single(b => b.Text == "Details");
                        var text = All(window).OfType<System.Windows.Forms.TextBox>().Single(t => t.Multiline);
                        Assert.False(text.Visible);
                        var height = window.Height;
                        details.PerformClick();
                        Picture("details");
                        Assert.True(text.Visible && text.ReadOnly && window.Height > height);
                        Assert.Contains("Unable to retrieve the project.", text.Text);
                        details.PerformClick();
                        Assert.False(text.Visible);
                    }
                    using (var first = new TiaMcpBridge.App.LogonDialog(new ProjectLogonRequest { ProjectName = "Line1", ProjectPath = "x" })) Assert.DoesNotContain(first.Controls.Cast<System.Windows.Forms.Control>().SelectMany(c => c.Controls.Cast<System.Windows.Forms.Control>()), c => c.Text == "Details");
                }
                catch (Exception e) { failed = e; }
                finally { TiaMcpBridge.App.Theme.PaletteForTest = before; }
            });
            ui.SetApartmentState(System.Threading.ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
        }
#endif

        [Fact]
        public void CancelStopsWithAClearMessage()
        {
            var e = Assert.Throws<UserError>(() => session.OpenProject(ProjectFile("Line4", "protected:Project:engineer:x"), upgrade: false));
            Assert.Contains("cancelled", e.Message);
            Assert.Single(requests);
        }

        [Fact]
        public void GlobalUmcUser()
        {
            answers.Enqueue(Logon("DOMAIN\\engineer", "pw", "global"));
            session.OpenProject(ProjectFile("Line5", "protected:Global:DOMAIN\\engineer:pw"), upgrade: false);
            Assert.Single(requests);
        }

        [Fact]
        public void WithoutLogOnWindowExplainsWhatToDo()
        {
            session.LogonProvider = null;
            var e = Assert.Throws<UserError>(() => session.OpenProject(ProjectFile("Line6", "protected:Project:engineer:x"), upgrade: false));
            Assert.Contains("protected", e.Message);
            Assert.Contains("TIA Portal", e.Message);
        }

        [Fact]
        public void ToolPrefillsTheUserAndNeverShowsThePassword()
        {
            answers.Enqueue(Logon("operator", "TopSecret123"));
            var args = new JsonObject { ["path"] = ProjectFile("Line7", "protected:Project:operator:TopSecret123"), ["user"] = "operator" };
            var request = new JsonObject
            {
                ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
                ["params"] = new JsonObject { ["name"] = "tia_open_project", ["arguments"] = args },
            };
            var response = server.HandleLine(request.ToJsonString())!.ToJsonString();
            Assert.Contains("Line7", response);
            Assert.DoesNotContain("TopSecret123", response);
            Assert.Equal("operator", Assert.Single(requests).UserName);
            Assert.DoesNotContain("TopSecret123", File.ReadAllText(ActivityJournal.FilePath));
            Assert.DoesNotContain("TopSecret123", File.ReadAllText(LogonStore.FilePath));
        }

        [Fact]
        public void ForgetAllRemovesSavedLogOns()
        {
            answers.Enqueue(Logon("engineer", "pw"));
            session.OpenProject(ProjectFile("Line8", "protected:Project:engineer:pw"), upgrade: false);
            Assert.Equal(1, LogonStore.ForgetAll());
            Assert.Null(LogonStore.Get(Path.Combine(workDir, "Line8.ap20")));
        }
    }

    /// <summary>
    /// tia_open_project with no TIA Portal running (V20, 2026-12-07): started with the project file, TIA Portal asks for the log
    /// on itself and never uses the one saved in the bridge, and Openness lists it only once the project is open.
    /// </summary>
    public class ProtectedStartTests : IDisposable
    {
        readonly TiaSession session;
        readonly string workDir;
        readonly List<ProjectLogonRequest> requests = new List<ProjectLogonRequest>();
        readonly List<string> launchedWith = new List<string>();
        readonly Action<string, string> launch = TiaSession.LaunchPortal;
        readonly TimeSpan startTimeout = TiaSession.StartTimeout, loadTimeout = TiaSession.LoadTimeout, poll = TiaSession.PollInterval, idleGrace = TiaSession.IdleGrace;

        public ProtectedStartTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            LogonStore.FilePath = Path.Combine(workDir, "logons.json");
            TiaSession.PollInterval = TimeSpan.FromMilliseconds(20);
            // like a double-click: TIA Portal opens a file it was started with by itself (and asks for the log on itself)
            TiaSession.LaunchPortal = (exe, file) =>
            {
                launchedWith.Add(file);
                Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateUserStart", file);
            };
            session = new TiaSession { LogonProvider = r => { requests.Add(r); return null; } };
        }

        public void Dispose()
        {
            session.Dispose();
            TiaSession.LaunchPortal = launch;
            TiaSession.StartTimeout = startTimeout;
            TiaSession.LoadTimeout = loadTimeout;
            TiaSession.PollInterval = poll;
            TiaSession.IdleGrace = idleGrace;
            OpennessPrompt.MainWindowDisabled = pid => false;
            TiaSession.PortalWindowsProcesses = () => Array.Empty<int>();
            OpennessPrompt.OpenWindows = () => new List<(int, string)>();
            LogonStore.FilePath = null;
            try { Directory.Delete(workDir, true); } catch { }
        }

        string ProtectedProject(string name, string password)
        {
            var file = Path.Combine(workDir, name + ".ap20");
            File.WriteAllText(file, "<Data Type=\"Project\" Name=\"" + name + "\" />\nprotected:Project:engineer:" + password);
            return file;
        }

        void Save(string file, string password) =>
            LogonStore.Put(file, new ProjectLogon { UserName = "engineer", Password = ProjectLogon.Secure(password), Remember = true });

#if NETFRAMEWORK   // passwords are saved only where Windows encrypts them (LogonStore.CanProtect): the bridge runs on net48
        [Fact]
        public void With_a_saved_logon_TIA_Portal_starts_empty_and_the_bridge_opens_the_project_with_it()
        {
            var file = ProtectedProject("Line1", "s3cret!");
            Save(file, "s3cret!");
            var project = session.OpenProject(file, upgrade: false);
            Assert.Equal("Line1", Late.Str(project, "Name"));
            Assert.Equal(new string[] { null }, launchedWith);                                     // started without the file
            Assert.Empty(requests);                                                                // the saved logon, no window
        }
#endif

        [Fact]
        public void Without_a_saved_logon_TIA_Portal_starts_with_the_file_as_before()
        {
            var file = ProtectedProject("Line2", "s3cret!");
            LogonStore.Put(file, new ProjectLogon { UserName = "engineer" });                      // only the user name remembered
            session.OpenProject(file, upgrade: false);
            Assert.Equal(new[] { file }, launchedWith);                                            // TIA Portal asks for the log on
            Assert.Empty(requests);
        }

#if NETFRAMEWORK
        [Fact]
        public void A_wrong_saved_password_is_forgotten_and_the_user_is_asked()
        {
            var file = ProtectedProject("Line3", "right");
            Save(file, "old");
            Assert.Throws<UserError>(() => session.OpenProject(file, upgrade: false));             // the user cancels the window
            Assert.Equal(new string[] { null }, launchedWith);
            var request = Assert.Single(requests);
            Assert.StartsWith("The user name or password is wrong", request.Error);
            Assert.Null(LogonStore.Get(file).Password);
        }
#endif

        [Fact]
        public void A_TIA_Portal_waiting_for_its_own_log_on_is_waited_for_and_named()
        {
            var file = ProtectedProject("Line4", "x");
            TiaSession.LaunchPortal = (exe, f) => launchedWith.Add(f);                             // runs, but Openness does not list it
            var calls = 0;
            TiaSession.PortalWindowsProcesses = () => ++calls == 1 ? new int[0] : new[] { 4711 };
            OpennessPrompt.OpenWindows = () => new List<(int, string)> { (4711, "Log on") };
            TiaSession.StartTimeout = TimeSpan.FromMilliseconds(100);
            TiaSession.LoadTimeout = TimeSpan.FromMilliseconds(600);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var error = Assert.Throws<UserError>(() => session.OpenProject(file, upgrade: false));
            Assert.True(watch.Elapsed >= TimeSpan.FromMilliseconds(600), "gave up after " + watch.Elapsed);   // not after the start timeout
            Assert.Contains("(process 4711) is running but has not opened Line4.ap20", error.Message);
            Assert.Contains("'Log on' window", error.Message);
            Assert.Contains("never in the chat", error.Message);
            Assert.DoesNotContain("did not start", error.Message);

            var status = Diagnostics.Report(session);                                              // tia_status names it, no call busy
            Assert.Contains("'Log on' window", (string)status["action_needed"]);

            // and so does every other tool: "no TIA Portal is running. Start TIA Portal" had Claude start a second one (V21, 2026-12-29)
            foreach (var window in new[] { "Log on", null })
            {
                OpennessPrompt.OpenWindows = () => window == null ? new List<(int, string)>() : new List<(int, string)> { (4711, window) };
                error = Assert.Throws<UserError>(() => session.Portal);
                Assert.Contains("(process 4711) " + (window == null ? "is running but does not answer programs yet" : "shows its 'Log on' window"), error.Message);
                Assert.Contains("Do not start another TIA Portal", error.Message);
                Assert.DoesNotContain("no TIA Portal", error.Message);
            }
            TiaSession.PortalWindowsProcesses = () => new int[0];
            Assert.Contains("no TIA Portal", Assert.Throws<UserError>(() => session.Portal).Message);
        }

        [Fact]
        public void TIA_Portals_open_project_error_ends_the_wait_at_once()
        {
            // V20, 2026-12-07: its Log on cancelled, TIA Portal showed 'Open project (4600:000103)' and opened nothing; Openness
            // did not list it while that window was open
            var file = ProtectedProject("Line5", "x");
            TiaSession.LaunchPortal = (exe, f) => launchedWith.Add(f);
            var calls = 0;
            TiaSession.PortalWindowsProcesses = () => ++calls == 1 ? new int[0] : new[] { 4711 };
            OpennessPrompt.OpenWindows = () => new List<(int, string)> { (4711, "Open project (4600:000103)") };
            TiaSession.StartTimeout = TimeSpan.FromMilliseconds(100);
            TiaSession.LoadTimeout = TimeSpan.FromSeconds(30);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var error = Assert.Throws<UserError>(() => session.OpenProject(file, upgrade: false));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "waited " + watch.Elapsed);
            Assert.Contains("(process 4711) did not open Line5.ap20: it shows its window 'Open project (4600:000103)'", error.Message);
            Assert.Contains("not authorized", error.Message);
            Assert.Contains("call tia_connect and tia_open_project again", error.Message);
        }

        [Fact]
        public void A_TIA_Portal_idle_with_no_project_ends_the_wait()
        {
            // the same after its error window was closed: Openness lists TIA Portal, with no project; the bridge waited 20 minutes
            var file = ProtectedProject("Line6", "x");
            TiaSession.LaunchPortal = (exe, f) =>
            {
                launchedWith.Add(f);
                Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateUserStart", (string)null);
            };
            TiaSession.IdleGrace = TimeSpan.FromMilliseconds(200);
            TiaSession.LoadTimeout = TimeSpan.FromSeconds(30);

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var error = Assert.Throws<UserError>(() => session.OpenProject(file, upgrade: false));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "waited " + watch.Elapsed);
            Assert.Contains("did not open Line6.ap20: it is running with no project open", error.Message);
            Assert.Contains("Call tia_open_project again: the bridge is connected to that TIA Portal", error.Message);
            Assert.True(session.IsConnected);
        }

        [Fact]
        public void A_TIA_Portal_still_loading_is_waited_for()
        {
            // its main window is disabled while 'Opening project...' runs: that is not idle
            var file = ProtectedProject("Line7", "x");
            TiaSession.LaunchPortal = (exe, f) => Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "SimulateUserStart", (string)null);
            OpennessPrompt.MainWindowDisabled = pid => true;
            TiaSession.IdleGrace = TimeSpan.FromMilliseconds(100);
            TiaSession.LoadTimeout = TimeSpan.FromMilliseconds(700);

            var error = Assert.Throws<UserError>(() => session.OpenProject(file, upgrade: false));
            Assert.Contains("was not open after", error.Message);                                  // the load timeout, not "idle"
            Assert.DoesNotContain("no project open", error.Message);
        }
    }
}
