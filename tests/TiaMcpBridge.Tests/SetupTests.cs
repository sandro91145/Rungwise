using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Setup;
using Xunit;

namespace TiaMcpBridge.Tests
{
    public class SetupTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-setup-tests", Guid.NewGuid().ToString("N"));

        public SetupTests() => Directory.CreateDirectory(dir);

        public void Dispose()
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        [Theory]
        [InlineData("cancel")]
        [InlineData("denied")]
        [InlineData("other")]
        [InlineData("exit")]
        public void A_refused_elevation_for_the_openness_group_says_to_ask_the_administrator(string how)
        {
            // a standard user (reviewer, 2026-12-07): no admin password, or a policy that refuses elevation. Before, only
            // "Cancelled" was handled; any other failure crashed the setup window's Fix button.
            var before = SetupActions.RunElevated;
            SetupActions.RunElevated = psi =>
            {
                Assert.Equal("runas", psi.Verb);
                switch (how)
                {
                    case "cancel": throw new System.ComponentModel.Win32Exception(1223);
                    case "denied": throw new System.ComponentModel.Win32Exception(5);
                    case "other": throw new InvalidOperationException("No process is associated with this object.");
                    default: return 2;
                }
            };
            try
            {
                Assert.False(SetupActions.AddUserToOpennessGroup(out var message));
                Assert.Contains("Ask your administrator to add " + Environment.UserDomainName + "\\" + Environment.UserName, message);
                Assert.Contains("net localgroup \"Siemens TIA Openness\"", message);
                Assert.Contains("log off from Windows and on again", message);
                if (how == "cancel") Assert.StartsWith("Cancelled: adding yourself needs an administrator's password", message);
                if (how == "exit") Assert.Contains("exit code 2", message);
                if (how == "denied" || how == "other") Assert.StartsWith("Windows did not run the change as administrator", message);
            }
            finally { SetupActions.RunElevated = before; }
        }

        [Fact]
        public void Newer_store_claude_desktop_config_is_cleaned_too()
        {
            // Microsoft Store Claude Desktop 18.35363 (VM, 2026-12-05) keeps its data in %LOCALAPPDATA%\Claude-Data\claude_<id>
            var config = Path.Combine(dir, "Claude-Data", "claude_pzs8sxrjxfjjc", "claude_desktop_config.json");
            SetupActions.UpsertClaudeDesktop(config, @"C:\x\TiaMcpBridge.exe", new string[0]);
            Directory.CreateDirectory(Path.Combine(dir, "Claude-Data", "other"));      // not Claude's

            var paths = SetupActions.ClaudeDesktopConfigPathsToClean(dir);
            Assert.Equal(new[] { config }, paths);
            Assert.True(SetupActions.RemoveClaudeDesktop(paths[0]));
            Assert.Empty(SetupActions.ClaudeDesktopConfigPathsToClean(Path.Combine(dir, "nothing")));
        }

        [Fact]
        public void Claude_desktop_config_is_created_when_missing()
        {
            var config = Path.Combine(dir, "Claude", "claude_desktop_config.json");
            SetupActions.UpsertClaudeDesktop(config, @"C:\Users\me\AppData\Local\Programs\TiaMcpBridge\TiaMcpBridge.exe", new[] { "--read-only" });

            var root = JsonNode.Parse(File.ReadAllText(config))!;
            var entry = root["mcpServers"]!["tia-portal"]!;
            Assert.Equal(@"C:\Users\me\AppData\Local\Programs\TiaMcpBridge\TiaMcpBridge.exe", entry["command"]!.GetValue<string>());
            Assert.Equal("--read-only", entry["args"]![0]!.GetValue<string>());
            Assert.False(File.Exists(config + ".bak"));
        }

        [Fact]
        public void Claude_desktop_config_keeps_other_servers_and_settings()
        {
            var config = Path.Combine(dir, "claude_desktop_config.json");
            File.WriteAllText(config, @"{
  // user comment
  ""globalShortcut"": ""Ctrl+Space"",
  ""mcpServers"": {
    ""filesystem"": { ""command"": ""npx"", ""args"": [""-y"", ""@modelcontextprotocol/server-filesystem""] },
    ""tia-portal"": { ""command"": ""old.exe"" },
  },
}");
            SetupActions.UpsertClaudeDesktop(config, "new.exe", new string[0]);

            var root = JsonNode.Parse(File.ReadAllText(config))!;
            Assert.Equal("Ctrl+Space", root["globalShortcut"]!.GetValue<string>());
            Assert.Equal("npx", root["mcpServers"]!["filesystem"]!["command"]!.GetValue<string>());
            Assert.Equal("new.exe", root["mcpServers"]!["tia-portal"]!["command"]!.GetValue<string>());
            Assert.Contains("old.exe", File.ReadAllText(config + ".bak"));

            Assert.True(SetupActions.RemoveClaudeDesktop(config));
            root = JsonNode.Parse(File.ReadAllText(config))!;
            Assert.Null(root["mcpServers"]!["tia-portal"]);
            Assert.NotNull(root["mcpServers"]!["filesystem"]);
            Assert.False(SetupActions.RemoveClaudeDesktop(config));
        }

        [Fact]
        public void Broken_claude_desktop_config_is_never_overwritten()
        {
            var config = Path.Combine(dir, "claude_desktop_config.json");
            File.WriteAllText(config, "{ \"mcpServers\": { oops");
            var e = Assert.Throws<UserError>(() => SetupActions.UpsertClaudeDesktop(config, "x.exe", new string[0]));
            Assert.StartsWith("Claude Desktop's settings file is damaged (line 1), so it was not changed: " + config, e.Message);
            Assert.Equal("{ \"mcpServers\": { oops", File.ReadAllText(config));
        }

        [Fact]
        public void Server_arguments_follow_the_settings()
        {
            Assert.Equal(new[] { "--log", "L" }, SetupActions.ServerArgs(new SetupSettings(), "L"));
            Assert.Equal(new[] { "--tia-version", "19", "--read-only" },
                SetupActions.ServerArgs(new SetupSettings { TiaVersion = 19, ReadOnly = true, WriteLog = false }, "L"));
        }

        [Fact]
        public void Settings_round_trip()
        {
            var path = Path.Combine(dir, "settings.json");
            new SetupSettings { TiaVersion = 20, ReadOnly = true, ClaudeCode = false }.Save(path);
            var loaded = SetupSettings.Load(path);
            // the app's folder windows start at the last folder used, if it still exists (the owner, 2026-12-23)
            Assert.Null(SetupSettings.Existing(null));
            Assert.Null(SetupSettings.Existing(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
            Assert.Equal(Path.GetTempPath(), SetupSettings.Existing(Path.GetTempPath()));
            SetupSettings.RememberFolder("export-folder", export: true);
            SetupSettings.RememberFolder("block-folder", export: false);
            Assert.Equal(("export-folder", "block-folder"), (SetupSettings.Load().LastExportFolder, SetupSettings.Load().LastBlockFolder));
            Assert.Equal(20, loaded.TiaVersion);
            Assert.True(loaded.ReadOnly);
            Assert.False(loaded.ClaudeCode);
            Assert.True(loaded.ClaudeDesktop);

            File.WriteAllText(path, "garbage");
            Assert.Null(SetupSettings.Load(path).TiaVersion); // falls back to defaults
        }

        [Fact]
        public void Install_copies_program_files_but_not_zips_folders_or_old_builds()
        {
            var source = Path.Combine(dir, "download");
            var target = Path.Combine(dir, "install");
            Directory.CreateDirectory(Path.Combine(source, "sub"));
            File.WriteAllText(Path.Combine(source, "TiaMcpBridge.exe"), "exe");
            File.WriteAllText(Path.Combine(source, "System.Text.Json.dll"), "dll");
            File.WriteAllText(Path.Combine(source, "TiaMcpBridge-win-x64.zip"), "zip");
            File.WriteAllText(Path.Combine(source, "TiaMcpBridge.exe.old-20261206021448"), "old exe");   // left by build.ps1 when the exe was in use (seen in the VM)

            var exe = SetupActions.InstallFiles(source, target);
            Assert.Equal(Path.Combine(target, "TiaMcpBridge.exe"), exe);
            Assert.Equal(new[] { "System.Text.Json.dll", "TiaMcpBridge.exe" }, Directory.GetFiles(target).Select(Path.GetFileName).OrderBy(x => x));

            File.WriteAllText(Path.Combine(source, "TiaMcpBridge.exe"), "exe v2");
            SetupActions.InstallFiles(source, target); // update overwrites
            Assert.Equal("exe v2", File.ReadAllText(exe));
        }

        [Fact]
        public void Uninstall_says_what_stays_and_where()
        {
            var data = @"C:\Users\x\AppData\Local\TiaMcpBridge";
            var store = @"C:\Users\x\AppData\Local\Packages\Claude_p\LocalCache\Local\TiaMcpBridge";
            var text = SetupActions.UninstalledMessage(new[] { data }, savedLogons: false, extension: false);
            Assert.Contains("block backups (" + Path.Combine(data, "backups") + ")", text);   // "\backups" on Windows, "/backups" on Linux
            Assert.Contains("review mode", text);
            Assert.Contains("the folders remembered for restored blocks", text);   // wanted-folders.json (reviewer, 2026-12-10)
            Assert.Contains("the activity list", text);
            Assert.Contains("Delete that folder yourself", text);
            Assert.DoesNotContain("logons", text);
            Assert.DoesNotContain("extension", text);
            Assert.Contains("Openness access", text);                                          // TIA Portal's entries, always
            Assert.Contains("Openness): they are harmless", text);

            // reviewer, 2026-12-07: the saved logons, the Store container's copy and the extension are named when they are there
            text = SetupActions.UninstalledMessage(new[] { data, store }, savedLogons: true, extension: true);
            Assert.Contains(data + " and " + store, text);
            Assert.Contains("Delete those folders yourself", text);
            Assert.Contains("saved project logons (logons.json", text);
            Assert.Contains("Settings > Extensions", text);
            Assert.DoesNotContain("drop the TIA Portal tools", text);                          // they stay: the extension has them (owner, 2026-12-29)
            Assert.Contains("stays and is the bridge Claude Desktop uses now", text);
        }

        /// <summary>A made-up user with the extension installed (or not) and this text as Claude Desktop's settings.</summary>
        void WithProfile(bool extension, string settings, Action<string> body)
        {
            var before = SetupPaths.Folder;
            SetupPaths.Folder = folder => Path.Combine(dir, folder.ToString());
            try
            {
                var claude = Path.Combine(SetupPaths.Folder(Environment.SpecialFolder.ApplicationData), "Claude");
                Directory.CreateDirectory(Path.Combine(claude, extension ? "Claude Extensions/local.dxt.someone.tia-portal" : "Claude Extensions"));
                var config = Path.Combine(claude, "claude_desktop_config.json");
                File.WriteAllText(config, settings);
                body(config);
            }
            finally { SetupPaths.Folder = before; }
        }

        static string Settings(string command) => new JsonObject
        {
            ["globalShortcut"] = "Ctrl+Space",
            ["mcpServers"] = new JsonObject { ["other"] = new JsonObject { ["command"] = "npx" }, ["tia-portal"] = new JsonObject { ["command"] = command } },
        }.ToJsonString();

        [Fact]
        public void With_the_extension_installed_setup_leaves_one_bridge_in_Claude_Desktop()
        {
            // the VM, 2026-12-28: the extension was one version, the entry in the settings file another, and Claude Desktop started both
            var installed = "";
            WithProfile(true, "{}", _ => installed = SetupPaths.InstalledExe);
            WithProfile(true, Settings(installed.ToUpperInvariant()), config =>
            {
                var log = new System.Collections.Generic.List<string>();
                Assert.True(SetupActions.LeaveClaudeDesktopToTheExtension(installed, log.Add));
                var root = JsonNode.Parse(File.ReadAllText(config))!;
                Assert.Null(root["mcpServers"]!["tia-portal"]);
                Assert.Equal("npx", root["mcpServers"]!["other"]!["command"]!.GetValue<string>());
                Assert.Contains("tia-portal", File.ReadAllText(config + ".bak"));
                Assert.Contains(log, l => l.Contains("NOT updated by this") && l.Contains("Add as Claude Desktop extension"));
                Assert.False(SetupActions.LeaveClaudeDesktopToTheExtension(installed, log.Add));          // nothing left to take out
            });
            // an entry the user made for another program file stays, and is named
            var own = Settings("D:/tools/TiaMcpBridge.exe");
            WithProfile(true, own, config =>
            {
                var log = new System.Collections.Generic.List<string>();
                Assert.False(SetupActions.LeaveClaudeDesktopToTheExtension(installed, log.Add));
                Assert.Equal(own, File.ReadAllText(config));
                Assert.Contains(log, l => l.Contains("D:/tools/TiaMcpBridge.exe") && l.Contains("two bridges"));
            });
        }

        [Theory]
        [InlineData("{ \"mcpServers\": { \"tia-portal\": ", true)]                 // cut off: cannot be read
        [InlineData("{ \"mcpServers\": { \"other\": { \"command\": \"npx\" } } }", false)]  // no entry of ours
        [InlineData("{}", false)]
        public void With_the_extension_installed_a_settings_file_with_nothing_to_take_out_stays_as_it_is(string settings, bool named) =>
            WithProfile(true, settings, config =>
            {
                var log = new System.Collections.Generic.List<string>();
                Assert.False(SetupActions.LeaveClaudeDesktopToTheExtension(SetupPaths.InstalledExe, log.Add));
                Assert.Equal(settings, File.ReadAllText(config));
                Assert.False(File.Exists(config + ".bak"));
                Assert.Equal(named, log.Any(l => l.Contains("Could not update") && l.Contains(config)));
            });

        [Fact]
        public void The_advice_under_the_checks_does_not_bring_a_second_bridge_back()
        {
            Assert.Contains("click 'Install / Update'", SetupActions.Advice(false, extension: false));
            Assert.Contains("Add as Claude Desktop extension", SetupActions.Advice(false, extension: true));
            Assert.Contains("only for Claude Code", SetupActions.Advice(false, extension: true));
            Assert.StartsWith("Fix the items", SetupActions.Advice(true, extension: true));
            WithProfile(true, "{}", _ => Assert.DoesNotContain(SetupActions.RunChecks(), c => c.Message.Contains("Not installed yet")));
            WithProfile(false, "{}", _ => { Directory.Delete(Path.Combine(dir, "ApplicationData"), true); Assert.Contains(SetupActions.RunChecks(), c => c.Message.Contains("Not installed yet")); });
        }

        [Fact]
        public void The_extension_is_built_from_the_newer_program_and_from_the_running_one_when_equal()
        {
            // any file with a version stands in for the program: this test's own (1.0.0.0) and xunit's (2.x)
            string Program(string name, string from)
            {
                var folder = Path.Combine(dir, name);
                Directory.CreateDirectory(folder);
                if (from != null) File.Copy(from, Path.Combine(folder, SetupPaths.ExeName), true);
                return folder;
            }
            var (older, newer) = (typeof(SetupTests).Assembly.Location, typeof(Assert).Assembly.Location);
            Assert.True(new Version(System.Diagnostics.FileVersionInfo.GetVersionInfo(older).FileVersion!) < new Version(System.Diagnostics.FileVersionInfo.GetVersionInfo(newer).FileVersion!));
            string Source(string installed, string running) => Path.GetFileName(SetupActions.ExtensionSource(Program("installed" + Guid.NewGuid().ToString("N"), installed), Program("running", running))).Substring(0, 7);
            Assert.Equal("running", Source(older, newer));       // it was built from the old, installed one
            Assert.Equal("install", Source(newer, older));
            Assert.Equal("running", Source(newer, newer));
            Assert.Equal("running", Source(null, older));
        }

        [Fact]
        public void An_update_while_the_old_bridge_runs_replaces_every_file_and_keeps_the_running_ones_aside()
        {
            // seen on the VM: Claude's bridge ran from the install folder, the update stopped at the first DLL in use
            // ("Could not replace ... because it is in use"); a DLL it had not loaded would already have been the new one
            var source = Path.Combine(dir, "src2");
            var target = Path.Combine(dir, "install2");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(target);
            foreach (var name in new[] { "A.dll", "B.dll", "TiaMcpBridge.exe" })
            {
                File.WriteAllText(Path.Combine(target, name), "old " + name);
                File.WriteAllText(Path.Combine(source, name), "new " + name);
            }
            File.WriteAllText(Path.Combine(target, "B.dll.old-20261201000000"), "from an update before");

            // like a running program's image: readable and renamable, not writable
            using (var running = new FileStream(Path.Combine(target, "TiaMcpBridge.exe"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var loaded = new FileStream(Path.Combine(target, "B.dll"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            {
                SetupActions.InstallFiles(source, target);
                Assert.Equal("old TiaMcpBridge.exe", new StreamReader(running).ReadToEnd());          // the running bridge keeps its files
                Assert.True(SetupActions.OldVersionStillRunning(target));                             // so the install says what to restart
            }
            Assert.Contains("Openness access", SetupActions.OldBridgeStillRunning);
            Assert.Contains("/mcp", SetupActions.OldBridgeStillRunning);

            foreach (var name in new[] { "A.dll", "B.dll", "TiaMcpBridge.exe" })
                Assert.Equal("new " + name, File.ReadAllText(Path.Combine(target, name)));
            var aside = Directory.GetFiles(target, "*.old-*").Select(Path.GetFileName).ToList();
            Assert.Equal(2, aside.Count);                                                          // B.dll and the exe; the earlier leftover is gone
            Assert.Contains(aside, n => n.StartsWith("TiaMcpBridge.exe.old-"));
            Assert.DoesNotContain("B.dll.old-20261201000000", aside);

            SetupActions.InstallFiles(source, target);                                            // nothing runs any more: the next update cleans up
            Assert.Empty(Directory.GetFiles(target, "*.old-*"));
            Assert.False(SetupActions.OldVersionStillRunning(target));
        }

        [Theory]
        [InlineData("simple", "simple")]
        [InlineData(@"C:\Program Files\x.exe", "\"C:\\Program Files\\x.exe\"")]
        [InlineData(@"C:\dir with space\", "\"C:\\dir with space\\\\\"")]
        [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
        [InlineData("", "\"\"")]
        public void Command_line_quoting_follows_windows_rules(string input, string expected) =>
            Assert.Equal(expected, SetupActions.Quote(input));
    }
}
