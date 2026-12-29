using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.Setup
{
    /// <summary>Choices made in the setup window; remembered in %LOCALAPPDATA%\TiaMcpBridge\settings.json.</summary>
    internal sealed class SetupSettings
    {
        public int? TiaVersion { get; set; }
        public bool ReadOnly { get; set; }
        public bool WriteLog { get; set; } = true;
        public bool ClaudeDesktop { get; set; } = true;
        public bool ClaudeCode { get; set; } = true;
        public string Theme { get; set; } = "system";   // system, light or dark (app windows)
        public List<string> RecentProjects { get; set; } = new List<string>();
        /// <summary>The app shows Claude's changes since this time ("Mark all as seen" moves it).</summary>
        public DateTime? ChangesSince { get; set; }
        /// <summary>Changes of single blocks that were marked as seen: change key → time of the last seen change.</summary>
        public Dictionary<string, DateTime> SeenChanges { get; set; } = new Dictionary<string, DateTime>();

        /// <summary>Where the app's windows for an export folder and for an exported block start next time.</summary>
        public string LastExportFolder { get; set; }
        public string LastBlockFolder { get; set; }

        /// <summary>
        /// The folder, if it is still there; null starts the window at its usual place (an unplugged stick, a deleted folder). Asked on the
        /// window's thread, and Windows takes many seconds to give up on a server that is off: after a second it counts as gone.
        /// </summary>
        public static string Existing(string folder)
        {
            if (string.IsNullOrWhiteSpace(folder)) return null;
            try
            {
                var there = System.Threading.Tasks.Task.Run(() => Directory.Exists(folder));
                return there.Wait(TimeSpan.FromSeconds(1)) && there.Result ? folder : null;
            }
            catch (Exception) { return null; }
        }

        public static void RememberFolder(string folder, bool export)
        {
            if (string.IsNullOrWhiteSpace(folder)) return;
            try
            {
                var settings = Load();
                if (export) settings.LastExportFolder = folder; else settings.LastBlockFolder = folder;
                settings.Save();
            }
            catch (Exception e) { Log.Warn("Could not remember the folder: " + e.Message); }
        }

        /// <summary>Puts a project on top of the app's "Recently used" list (at most 10).</summary>
        public static void AddRecentProject(string projectPath)
        {
            if (string.IsNullOrEmpty(projectPath)) return;
            try
            {
                var settings = Load();
                var list = settings.RecentProjects ?? new List<string>();
                list.RemoveAll(p => Tia.ProjectFiles.Same(p, projectPath));
                list.Insert(0, projectPath);
                if (list.Count > 10) list.RemoveRange(10, list.Count - 10);
                settings.RecentProjects = list;
                settings.Save();
            }
            catch (Exception e) { Log.Warn("Could not remember the project: " + e.Message); }
        }

        public static SetupSettings Load(string path = null)
        {
            path = path ?? SetupPaths.SettingsFile;
            try
            {
                if (File.Exists(path)) return JsonSerializer.Deserialize<SetupSettings>(File.ReadAllText(path)) ?? new SetupSettings();
            }
            catch (Exception e) { Log.Warn("Could not read " + path + ": " + e.Message); }
            return new SetupSettings();
        }

        public void Save(string path = null)
        {
            path = path ?? SetupPaths.SettingsFile;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            SharedFile.WriteWhole(path, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));   // the app and setup read it
        }
    }

    internal static class SetupPaths
    {
        public const string ServerName = "tia-portal";
        public const string ExeName = "TiaMcpBridge.exe";
        public const string StartMenuFolderName = "TIA MCP Bridge";

        /// <summary>Tab the dashboard opens on (--tab).</summary>
        public static string DashboardTab { get; set; }

        /// <summary>
        /// The user's folders (data, install, Start Menu, Claude's configs). Tests replace it with a temp folder: a test
        /// once wrote a cross-reference index into the real %LOCALAPPDATA%\TiaMcpBridge\xref.
        /// </summary>
        internal static Func<Environment.SpecialFolder, string> Folder { get; set; } = Environment.GetFolderPath;

        static string LocalAppData => Folder(Environment.SpecialFolder.LocalApplicationData);

        public static string InstallDir => Path.Combine(LocalAppData, "Programs", "TiaMcpBridge");
        public static string InstalledExe => Path.Combine(InstallDir, ExeName);
        public static string DataDir => Path.Combine(LocalAppData, "TiaMcpBridge");
        public static string SettingsFile => Path.Combine(DataDir, "settings.json");
        public static string LogFile => Path.Combine(DataDir, "bridge.log");
        public static string StartMenuDir => Path.Combine(SetupPaths.Folder(Environment.SpecialFolder.Programs), StartMenuFolderName);

        /// <summary>
        /// Where the bridge may have written its data. Started by the Microsoft Store version of Claude Desktop, the
        /// bridge runs inside that app's container, and Windows can redirect its files to
        /// %LOCALAPPDATA%\Packages\Claude_*\LocalCache\Local\TiaMcpBridge.
        /// </summary>
        public static List<string> DataDirCandidates()
        {
            var dirs = new List<string> { DataDir };
            var packages = Path.Combine(LocalAppData, "Packages");
            try
            {
                if (Directory.Exists(packages))
                    dirs.AddRange(Directory.GetDirectories(packages, "Claude_*").Select(p => Path.Combine(p, "LocalCache", "Local", "TiaMcpBridge")));
            }
            catch { /* ignore */ }
            return dirs;
        }

        public static string CurrentDir => AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');
        public static string CurrentExe => Path.Combine(CurrentDir, ExeName);

        public static bool RunningFromInstallDir =>
            string.Equals(Path.GetFullPath(CurrentDir), Path.GetFullPath(InstallDir), StringComparison.OrdinalIgnoreCase);
    }

    internal enum CheckState { Ok, Warning, Problem }

    internal sealed class CheckItem
    {
        public string Title { get; set; }
        public CheckState State { get; set; }
        public string Message { get; set; }
    }

    internal enum GroupState { Active, PendingLogoff, NotMember, GroupMissing, Unknown }

    /// <summary>Everything the setup window does, without UI so it can be tested and used from the command line.</summary>
    internal static class SetupActions
    {
        public const string OpennessGroup = "Siemens TIA Openness";

        // ------------------------------------------------------------- checks

        public static List<CheckItem> RunChecks()
        {
            var checks = new List<CheckItem>();

            checks.Add(Environment.Is64BitOperatingSystem && OpennessLocator.IsWindows
                ? Ok("Windows (64-bit)", RuntimeInformation.OSDescription)
                : Bad("Windows (64-bit)", "TIA Portal Openness needs 64-bit Windows."));

            var installs = OpennessLocator.Discover();
            checks.Add(installs.Count > 0
                ? Ok("TIA Portal Openness", "Found " + string.Join(", ", installs.Select(i => "V" + i.Major)) + ".")
                : Bad("TIA Portal Openness", "No TIA Portal V17 or later with Openness found. Run the TIA Portal setup again and select the option 'TIA Openness'."));
            if (installs.Count > 0) checks.Add(OpennessNamesCheck());

            switch (OpennessGroupState())
            {
                case GroupState.Active: checks.Add(Ok("Openness permission", "You are a member of '" + OpennessGroup + "'.")); break;
                case GroupState.PendingLogoff: checks.Add(Warn("Openness permission", "You were added to '" + OpennessGroup + "'. Log off from Windows and on again to activate it.")); break;
                case GroupState.GroupMissing: checks.Add(Bad("Openness permission", "The group '" + OpennessGroup + "' does not exist. It is created by the TIA Openness option of the TIA Portal setup.")); break;
                case GroupState.NotMember: checks.Add(Bad("Openness permission", "You are not a member of '" + OpennessGroup + "'. Click 'Fix' to add yourself: Windows asks for an administrator's password. Without one, ask your administrator to add you.")); break;
                default: checks.Add(Warn("Openness permission", "Could not check the membership of '" + OpennessGroup + "'.")); break;
            }

            if (IsStoreClaudeDesktop())
                checks.Add(Warn("Claude Desktop", "Microsoft Store version found. It can ignore its config file, so use 'Add as Claude Desktop extension' below."));
            else
                checks.Add(ClaudeDesktopInstalled()
                    ? Ok("Claude Desktop", "Found.")
                    : Warn("Claude Desktop", "Not found. Install it from claude.ai/download, or use Claude Code."));

            var cli = FindClaudeCli();
            checks.Add(cli != null ? Ok("Claude Code", "Found: " + cli) : Warn("Claude Code", "Not found (optional)."));

            checks.Add(File.Exists(SetupPaths.InstalledExe)
                ? Ok("Bridge installed", SetupPaths.InstallDir)
                : ExtensionDirs().Count > 0
                ? Ok("Bridge installed", "As the Claude Desktop extension. The installed program is only needed for Claude Code and the Start Menu.")
                : Warn("Bridge installed", "Not installed yet. Click 'Install / Update'."));

            return checks;
        }

        /// <summary>What to do next, under the checks. With the extension there, "Install / Update" is not the advice: it once brought a second bridge back (owner, 2026-12-29).</summary>
        internal static string Advice(bool problems, bool extension) =>
            problems ? "Fix the items marked ✖ above, then click 'Check again'."
            : extension ? "Your PC looks ready. Claude Desktop uses the bridge through its extension 'TIA Portal (Openness)'; to update that, click 'Add as Claude Desktop extension'. " +
                          "'Install / Update' is only for Claude Code and the Start Menu."
            : "Your PC looks ready. Choose your settings and click 'Install / Update'.";

        /// <summary>
        /// Whether the Openness version the bridge would load has every type it looks up by name (V21 split the API into
        /// several assemblies; a missing one would make a tool or guard fail).
        /// </summary>
        static CheckItem OpennessNamesCheck()
        {
            const string title = "Openness API names";
            try
            {
                var install = OpennessRuntime.Preview(out var reason);
                if (install == null) return Warn(title, "Not checked: " + reason);
                var missing = OpennessNames.Missing();
                var label = OpennessRuntime.Loaded?.Label ?? install.Label;
                return missing.Count == 0
                    ? Ok(title, label + ": all " + OpennessNames.All.Length + " types the bridge looks up by name were found.")
                    : Bad(title, label + " lacks " + string.Join(", ", missing) + ": the tools that need them do not work with this version. Please report it.");
            }
            catch (Exception e) { return Warn(title, "Not checked: " + Offline.PlainWords.Said(e)); }
        }

        static CheckItem Ok(string t, string m) => new CheckItem { Title = t, State = CheckState.Ok, Message = m };
        static CheckItem Warn(string t, string m) => new CheckItem { Title = t, State = CheckState.Warning, Message = m };
        static CheckItem Bad(string t, string m) => new CheckItem { Title = t, State = CheckState.Problem, Message = m };

        // ------------------------------------------------------------- server arguments

        public static List<string> ServerArgs(SetupSettings s, string logFile = null)
        {
            var args = new List<string>();
            if (s.TiaVersion.HasValue) { args.Add("--tia-version"); args.Add(s.TiaVersion.Value.ToString()); }
            if (s.ReadOnly) args.Add("--read-only");
            if (s.WriteLog) { args.Add("--log"); args.Add(logFile ?? SetupPaths.LogFile); }
            return args;
        }

        // ------------------------------------------------------------- install / uninstall

        public static void Install(SetupSettings s, Action<string> log)
        {
            s.Save();

            var exe = SetupPaths.InstalledExe;
            if (!SetupPaths.RunningFromInstallDir)
            {
                log("Copying files to " + SetupPaths.InstallDir + " ...");
                exe = InstallFiles(SetupPaths.CurrentDir, SetupPaths.InstallDir);
            }
            else log("Running from the install folder; files are up to date.");

            Directory.CreateDirectory(SetupPaths.DataDir);
            var args = ServerArgs(s);

            var extension = ExtensionDirs().Count > 0;
            var restart = true;
            if (s.ClaudeDesktop && extension) restart = LeaveClaudeDesktopToTheExtension(exe, log);
            else if (s.ClaudeDesktop)
            {
                foreach (var config in ClaudeDesktopConfigPaths())
                {
                    UpsertClaudeDesktop(config, exe, args);
                    log("Claude Desktop configured: " + config + " (the file before the change: " + Path.GetFileName(config) + ".bak, next to it)");
                }
            }

            if (s.ClaudeCode)
            {
                var cli = FindClaudeCli();
                if (cli == null) log("Claude Code not found; skipped.");
                else
                {
                    RunClaudeCli(cli, "mcp", "remove", SetupPaths.ServerName, "--scope", "user");
                    var add = new List<string> { "mcp", "add", "--scope", "user", SetupPaths.ServerName, "--", exe };
                    add.AddRange(args);
                    var (code, output) = RunClaudeCli(cli, add.ToArray());
                    log(code == 0 ? "Claude Code configured (user scope)." : "Claude Code configuration failed: " + output.Trim());
                }
            }

            try
            {
                CreateStartMenu(exe);
                log("Start Menu entry created: Start > " + SetupPaths.StartMenuFolderName);
            }
            catch (Exception e) { log("Could not create the Start Menu entry: " + Offline.PlainWords.Said(e)); }

            log("");
            log(!restart ? "Done." : "Done. Restart Claude Desktop (right-click its tray icon > Quit, then start it again) " + (extension ? "so that only the extension's bridge runs." : "to load the TIA Portal tools."));
            if (OldVersionStillRunning(Path.GetDirectoryName(exe))) log(OldBridgeStillRunning);
            if (s.ClaudeDesktop && !extension && IsStoreClaudeDesktop())
                log("Note: you have the Microsoft Store version of Claude Desktop, which can ignore its config file. " +
                    "If the TIA tools do not show up, click 'Add as Claude Desktop extension'.");
        }

        /// <summary>
        /// With the extension installed Claude Desktop has its bridge: an entry in its settings file would start a second one, perhaps of another
        /// version (the VM, 2026-12-28). An old entry that starts our installed program is taken out; any other is the user's and is named.
        /// </summary>
        /// <returns>Whether an entry was taken out: its bridge runs until Claude Desktop is started again.</returns>
        internal static bool LeaveClaudeDesktopToTheExtension(string exe, Action<string> log)
        {
            var removed = false;
            foreach (var config in ClaudeDesktopConfigPathsToClean().Where(File.Exists))
                try
                {
                    var command = (ReadConfig(config)["mcpServers"] as JsonObject)?[SetupPaths.ServerName] is JsonObject entry ? entry["command"]?.ToString() : null;
                    if (command == null) continue;
                    if (!string.Equals(command.Replace('/', '\\'), exe.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase))
                        log("Claude Desktop also starts '" + command + "' from " + config + ", which is not the installed program: left as it is. With the extension that makes two bridges.");
                    else if (RemoveClaudeDesktop(config) && (removed = true))
                        log("Removed the entry in " + config + ", which would start a second bridge next to the extension (the file before the change: " + Path.GetFileName(config) + ".bak, next to it).");
                }
                catch (Exception e) { log("Could not update " + config + ": " + Offline.PlainWords.Said(e)); }
            log("Claude Desktop uses the extension 'TIA Portal (Openness)', which is NOT updated by this. To update it, click 'Add as Claude Desktop extension'. " +
                "Its own settings (read-only mode, TIA Portal version) are in Claude Desktop under Settings > Extensions.");
            return removed;
        }

        /// <summary>The installed program only when it is the newer one, else the one that is running: from a newer build the extension was made of the old version (reviewer, 2026-12-29).</summary>
        internal static string ExtensionSource(string installedDir, string runningDir)
        {
            Version Of(string dir)
            {
                try { return Version.TryParse(FileVersionInfo.GetVersionInfo(Path.Combine(dir, SetupPaths.ExeName)).FileVersion, out var v) ? v : new Version(0, 0); }
                catch (IOException) { return null; }   // no program there
            }
            var (installed, running) = (Of(installedDir), Of(runningDir));
            return installed != null && (running == null || installed > running) ? installedDir : runningDir;
        }

        /// <summary>
        /// Builds TiaMcpBridge.mcpb and opens it, which shows Claude Desktop's extension install dialog.
        /// Removes our claude_desktop_config.json entries so the tools are not registered twice.
        /// </summary>
        public static string InstallExtension(Action<string> log)
        {
            var programDir = ExtensionSource(SetupPaths.InstallDir, SetupPaths.CurrentDir);
            log("Building the extension, version " + FileVersionInfo.GetVersionInfo(Path.Combine(programDir, SetupPaths.ExeName)).ProductVersion + ", from " + programDir + " ...");
            var mcpb = McpbBuilder.Build(programDir, McpbBuilder.DefaultOutputPath);
            log("Created " + mcpb);

            foreach (var config in ClaudeDesktopConfigPathsToClean().Where(File.Exists))
            {
                try
                {
                    if (RemoveClaudeDesktop(config)) log("Removed the config-file entry (the extension replaces it): " + config);
                }
                catch (Exception e) { log("Could not update " + config + ": " + Offline.PlainWords.Said(e)); }
            }

            if (HasFileAssociation(".mcpb"))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(mcpb) { UseShellExecute = true });
                    log("Claude Desktop should now show an install dialog: click 'Install'.");
                    log("Then open Settings > Extensions in Claude Desktop and check that 'TIA Portal (Openness)' is enabled.");
                    return FinishExtension(mcpb, log);
                }
                catch (Exception e) { log("Could not open the .mcpb file directly (" + Offline.PlainWords.Said(e) + ")."); }
            }

            // The Microsoft Store version of Claude Desktop does not register .mcpb files, and opening the file would
            // only show Windows' "choose an app" dialog. Show the file instead and explain where to install it.
            log("Install it from inside Claude Desktop:");
            log("   1. Open Claude Desktop > Settings > Extensions.");
            log("   2. Click 'Advanced settings' > 'Install Extension...' (or drag the file onto the Extensions page).");
            log("   3. Choose this file (it is now selected in Explorer):");
            log("      " + mcpb);
            try { Process.Start("explorer.exe", "/select," + Quote(mcpb)); } catch { /* ignore */ }
            return FinishExtension(mcpb, log);
        }

        static string FinishExtension(string mcpb, Action<string> log)
        {
            log("The first time Claude connects, TIA Portal asks for permission again (the extension runs from its own folder): click 'Yes'.");
            return mcpb;
        }

        public static bool IsStoreClaudeDesktop() => StorePackageConfigDirs().Any();

        /// <summary>
        /// Starts "TiaMcpBridge.exe --dashboard". ShellExecute is used on purpose: the new process must not inherit
        /// this process's stdin/stdout, which belong to the MCP connection with Claude.
        /// </summary>
        public static string OpenDashboard() => StartWindow(WindowArguments("--dashboard"), "The dashboard window was opened on the user's PC.");

        public static string OpenApp() => StartWindow(WindowArguments("--app"), "The TIA MCP Bridge app (project tree and LAD/FBD/SCL viewer) was opened on the user's PC.");

        /// <summary>
        /// The window follows the bridge that opens it: TIA_MCP_READ_ONLY it inherits, the option --read-only it did not: such a bridge
        /// opened an app that applied changes (seen 2026-12-22).
        /// </summary>
        internal static string WindowArguments(string window) =>
            window + (Switches.ReadOnly && !Switches.On(Environment.GetEnvironmentVariable("TIA_MCP_READ_ONLY"), "TIA_MCP_READ_ONLY") ? " --read-only" : "");

        static string StartWindow(string args, string message)        {
            if (!OpennessLocator.IsWindows) throw new UserError("This window is only available on Windows.");
            var exe = File.Exists(SetupPaths.CurrentExe) ? SetupPaths.CurrentExe : SetupPaths.InstalledExe;
            Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });
            return message;
        }

        /// <summary>True when Windows has an application registered for the extension (so opening the file will not show "choose an app").</summary>
        static bool HasFileAssociation(string extension)
        {
            if (!OpennessLocator.IsWindows) return false;
            try
            {
                uint size = 0;
                // ASSOCF_INIT_IGNOREUNKNOWN (0x400): fail instead of returning the "Open with" handler for unknown types.
                var hr = AssocQueryString(0x400, 2 /* ASSOCSTR_EXECUTABLE */, extension, "open", null, ref size);
                return hr == 1 /* S_FALSE: size returned */ || hr == 0;
            }
            catch { return false; }
        }

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int AssocQueryString(uint flags, int str, string assoc, string extra, StringBuilder outBuffer, ref uint outSize);

        /// <summary>
        /// Copies the program files (not sub-folders) into the install folder. Returns the installed exe path.
        /// A file of a bridge that is running (in Claude Desktop, a Claude Code session or the app) cannot be overwritten, but
        /// Windows lets it be renamed: it is moved aside as name.old-time and the new one copied in; the running bridge keeps
        /// the old version until it restarts, and the next install deletes what is no longer in use. Seen on the VM: the
        /// update stopped at the first DLL in use, and a DLL the running bridge had not loaded would already have been new.
        /// </summary>
        public const string OldBridgeStillRunning =
            "The previous version is still running (in Claude Desktop, a Claude Code session or the TIA MCP Bridge app): it keeps " +
            "the old program until it restarts and no longer connects to TIA Portal (a version before this one makes TIA Portal ask for Openness access instead). Quit " +
            "Claude Desktop (right-click its tray icon > Quit) and start it again, type /mcp in open Claude Code sessions to " +
            "reconnect, and close the app. Then allow the new version once in TIA Portal.";

        /// <summary>
        /// After InstallFiles: a bridge of the previous version still runs, because its exe was moved aside and could not be
        /// deleted. Seen on the VM (2026-12-07): such a bridge made TIA Portal show "Openness access" once the allow-list
        /// entry held the new file's hash.
        /// </summary>
        public static bool OldVersionStillRunning(string targetDir) =>
            Directory.Exists(targetDir) && Directory.GetFiles(targetDir, SetupPaths.ExeName + ".old-*").Length > 0;

        public static string InstallFiles(string sourceDir, string targetDir)
        {
            Directory.CreateDirectory(targetDir);
            foreach (var left in Directory.GetFiles(targetDir, "*.old-*"))
            {
                try { File.Delete(left); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { /* still running */ }
            }
            var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            foreach (var file in Directory.GetFiles(sourceDir))
            {
                var name = Path.GetFileName(file);
                if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                if (name.IndexOf(".old-", StringComparison.OrdinalIgnoreCase) >= 0) continue;   // a running exe build.ps1 renamed aside
                var target = Path.Combine(targetDir, name);
                try { File.Copy(file, target, overwrite: true); }
                catch (IOException e) when (DiskRoom.IsFull(e)) { throw new UserError("Could not install " + name + ": " + DiskRoom.Full(target).Message + "."); }
                catch (Exception e) when ((e is IOException || e is UnauthorizedAccessException) && File.Exists(target))
                {
                    var aside = target + ".old-" + stamp;
                    for (var n = 2; File.Exists(aside); n++) aside = target + ".old-" + stamp + "-" + n;
                    try
                    {
                        File.Move(target, aside);
                        File.Copy(file, target);
                    }
                    catch (Exception again) when (again is IOException || again is UnauthorizedAccessException)
                    {
                        throw new UserError("Could not replace " + name + " because it is in use (" + again.Message + "). Quit Claude Desktop " +
                                            "(right-click its tray icon > Quit) and close other Claude sessions that use the TIA tools, then try again.");
                    }
                }
                RemoveDownloadMark(target);
            }
            return Path.Combine(targetDir, SetupPaths.ExeName);
        }

        /// <summary>The block backups are the user's (they restore blocks also after the project was saved): uninstall keeps them and says where.</summary>
        /// <summary>Claude Desktop's folders of this bridge as an extension (it is Claude Desktop's to remove, not the setup's).</summary>
        public static List<string> ExtensionDirs()
        {
            var found = new List<string>();
            var local = SetupPaths.Folder(Environment.SpecialFolder.LocalApplicationData);
            var roaming = SetupPaths.Folder(Environment.SpecialFolder.ApplicationData);
            var roots = new List<string> { Path.Combine(roaming, "Claude", "Claude Extensions") };
            try
            {
                var data = Path.Combine(local, "Claude-Data");
                if (Directory.Exists(data)) roots.AddRange(Directory.GetDirectories(data, "claude_*").Select(d => Path.Combine(d, "Claude Extensions")));
                foreach (var root in roots.Where(Directory.Exists))
                    found.AddRange(Directory.GetDirectories(root, "*tia-portal*"));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { /* not found then */ }
            return found;
        }

        /// <summary>
        /// What the uninstall leaves behind and why (reviewer, 2026-12-07): the data folders (a new install uses them again), the
        /// saved logons in them, the Claude Desktop extension and TIA Portal's own Openness access entries.
        /// </summary>
        public static string UninstalledMessage(IList<string> dataDirs, bool savedLogons, bool extension)
        {
            var main = dataDirs.Count > 0 ? dataDirs[0] : SetupPaths.DataDir;
            var text = (extension ? "Uninstalled the installed program and its entries. The Claude Desktop extension 'TIA Portal (Openness)' stays and is the bridge Claude Desktop uses now; " +
                                    "to remove it too: Claude Desktop, Settings > Extensions.\n"
                                  : "Uninstalled. Restart Claude Desktop to drop the TIA Portal tools.\n") +
                       "Kept, so that a new install finds them again: your block backups (" + Path.Combine(main, "backups") + "), the changes made in " +
                       "review mode, the history of Claude's changes, the folders remembered for restored blocks, your settings, the cross-reference " +
                       "cache, the activity list and the log, in " + string.Join(" and ", dataDirs.DefaultIfEmpty(main)) +
                       ". Delete " + (dataDirs.Count > 1 ? "those folders" : "that folder") + " yourself if you no longer need them.";
            if (savedLogons)
                text += "\nThey also hold your saved project logons (logons.json: passwords, encrypted for your Windows user). To remove only those, " +
                        "delete logons.json there; 'Forget saved logons' in the setup window of a new install does the same.";
            text += "\nTIA Portal keeps its own 'Openness access' answers for the bridge (registry, HKLM\\SOFTWARE\\Siemens\\Automation\\Openness): " +
                    "they are harmless: they only cover this exact program file, so the same version installed again is not asked about, a new version is.";
            return text;
        }

        /// <summary>Removes everything. Returns true when the program folder must be deleted after this process exits.</summary>
        public static bool Uninstall(Action<string> log)
        {
            foreach (var config in ClaudeDesktopConfigPathsToClean().Where(File.Exists))
                if (RemoveClaudeDesktop(config)) log("Removed from Claude Desktop: " + config + " (the file before the change: " + Path.GetFileName(config) + ".bak, next to it)");

            var cli = FindClaudeCli();
            if (cli != null)
            {
                var (code, _) = RunClaudeCli(cli, "mcp", "remove", SetupPaths.ServerName, "--scope", "user");
                if (code == 0) log("Removed from Claude Code.");
            }

            try
            {
                if (Directory.Exists(SetupPaths.StartMenuDir))
                {
                    Directory.Delete(SetupPaths.StartMenuDir, recursive: true);
                    log("Start Menu entry removed.");
                }
            }
            catch (Exception e) { log("Could not remove the Start Menu entry: " + Offline.PlainWords.Said(e)); }

            var selfDelete = false;
            if (Directory.Exists(SetupPaths.InstallDir))
            {
                if (SetupPaths.RunningFromInstallDir) selfDelete = true; // our own exe is in use until we exit
                else
                {
                    try { Directory.Delete(SetupPaths.InstallDir, true); log("Program files removed."); }
                    catch (Exception e) { log("Some program files stay in " + SetupPaths.InstallDir + " because a bridge that is still running uses them (Claude Desktop, a Claude Code session or the app). Delete that folder after closing them. (" + Offline.PlainWords.Said(e) + ")"); }
                }
            }
            var dataDirs = SetupPaths.DataDirCandidates().Where(Directory.Exists).ToList();
            log(UninstalledMessage(dataDirs, dataDirs.Any(d => File.Exists(Path.Combine(d, "logons.json"))), ExtensionDirs().Count > 0));
            return selfDelete;
        }

        /// <summary>Deletes the install folder a few seconds after this process has exited (retrying while files are still locked).</summary>
        public static void ScheduleInstallDirDeletion()
        {
            var dir = Quote(SetupPaths.InstallDir);
            var script = "for /l %i in (1,1,15) do (ping 127.0.0.1 -n 2 > nul & rmdir /s /q " + dir + " 2> nul & if not exist " + dir + " exit)";
            Process.Start(new ProcessStartInfo("cmd.exe", "/d /c " + script)
            {
                CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
                WorkingDirectory = Path.GetTempPath(),
            });
        }

        // ------------------------------------------------------------- Claude Desktop

        public static bool ClaudeDesktopInstalled()
        {
            var local = SetupPaths.Folder(Environment.SpecialFolder.LocalApplicationData);
            var roaming = SetupPaths.Folder(Environment.SpecialFolder.ApplicationData);
            return Directory.Exists(Path.Combine(local, "AnthropicClaude"))
                   || Directory.Exists(Path.Combine(roaming, "Claude"))
                   || StorePackageConfigDirs().Any();
        }

        /// <summary>
        /// %APPDATA%\Claude\claude_desktop_config.json, plus the redirected location used by the Microsoft Store
        /// version (%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude).
        /// </summary>
        public static List<string> ClaudeDesktopConfigPaths()
        {
            var roaming = SetupPaths.Folder(Environment.SpecialFolder.ApplicationData);
            var paths = new List<string> { Path.Combine(roaming, "Claude", "claude_desktop_config.json") };
            paths.AddRange(StorePackageConfigDirs().Select(d => Path.Combine(d, "claude_desktop_config.json")));
            return paths;
        }

        /// <summary>
        /// Every config file where an entry of ours may be, for removing it and for "is it configured": the paths above,
        /// plus where newer Microsoft Store versions keep their data (seen with 18.35363, 2026-12-05:
        /// %LOCALAPPDATA%\Claude-Data\claude_&lt;id&gt;\claude_desktop_config.json; the old Roaming folder then holds only a
        /// ".user-data-left" marker). Setup does not add entries there.
        /// </summary>
        public static List<string> ClaudeDesktopConfigPathsToClean(string localAppData = null)
        {
            var paths = localAppData == null ? ClaudeDesktopConfigPaths() : new List<string>();
            var data = Path.Combine(localAppData ?? SetupPaths.Folder(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
            try
            {
                if (Directory.Exists(data))
                    paths.AddRange(Directory.GetDirectories(data, "claude_*").Select(d => Path.Combine(d, "claude_desktop_config.json")));
            }
            catch { /* ignore */ }
            return paths;
        }

        static IEnumerable<string> StorePackageConfigDirs()
        {
            var packages = Path.Combine(SetupPaths.Folder(Environment.SpecialFolder.LocalApplicationData), "Packages");
            if (!Directory.Exists(packages)) return Enumerable.Empty<string>();
            try
            {
                return Directory.GetDirectories(packages, "Claude_*")
                    .Select(p => Path.Combine(p, "LocalCache", "Roaming", "Claude"))
                    .ToList();
            }
            catch { return Enumerable.Empty<string>(); }
        }

        static readonly JsonDocumentOptions LenientJson = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        /// <summary>Adds or replaces our entry under "mcpServers", keeping everything else. Writes a .bak first.</summary>
        public static void UpsertClaudeDesktop(string configPath, string exe, IEnumerable<string> args)
        {
            var root = ReadConfig(configPath);
            if (!(root["mcpServers"] is JsonObject servers))
            {
                servers = new JsonObject();
                root["mcpServers"] = servers;
            }
            var argArray = new JsonArray();
            foreach (var a in args) argArray.Add(a);
            servers[SetupPaths.ServerName] = new JsonObject { ["command"] = exe, ["args"] = argArray };
            WriteConfig(configPath, root);
        }

        public static bool RemoveClaudeDesktop(string configPath)
        {
            if (!File.Exists(configPath)) return false;
            var root = ReadConfig(configPath);
            if (!(root["mcpServers"] is JsonObject servers) || !servers.Remove(SetupPaths.ServerName)) return false;
            WriteConfig(configPath, root);
            return true;
        }

        static JsonObject ReadConfig(string path)
        {
            if (!File.Exists(path)) return new JsonObject();
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
            try
            {
                return JsonNode.Parse(text, documentOptions: LenientJson) as JsonObject
                       ?? throw new UserError("Claude Desktop's settings file does not hold settings as Claude Desktop writes them, so it was not changed: " + path);
            }
            catch (JsonException e)
            {
                throw new UserError("Claude Desktop's settings file is damaged" + (e.LineNumber is long line ? " (line " + (line + 1) + ")" : "") + ", so it was not changed: " + path + ". Repair or delete it and try again.");
            }
        }

        static void WriteConfig(string path, JsonObject root)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
            using (var stream = new MemoryStream())
            {
                using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                    root.WriteTo(writer);
                SharedFile.WriteWhole(path, Encoding.UTF8.GetString(stream.ToArray()));   // never half of the user's settings (a full disk)
            }
        }

        // ------------------------------------------------------------- Claude Code

        public static string FindClaudeCli()
        {
            var names = OpennessLocator.IsWindows ? new[] { "claude.exe", "claude.cmd" } : new[] { "claude" };
            var dirs = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).ToList();
            var home = SetupPaths.Folder(Environment.SpecialFolder.UserProfile);
            dirs.Add(Path.Combine(home, ".local", "bin"));
            dirs.Add(Path.Combine(SetupPaths.Folder(Environment.SpecialFolder.ApplicationData), "npm"));

            foreach (var dir in dirs.Where(d => !string.IsNullOrWhiteSpace(d)))
                foreach (var name in names)
                {
                    try
                    {
                        var candidate = Path.Combine(dir.Trim().Trim('"'), name);
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch (ArgumentException) { /* invalid PATH entry */ }
                }
            return null;
        }

        public static (int code, string output) RunClaudeCli(string cli, params string[] args)
        {
            var joined = string.Join(" ", args.Select(Quote));
            var psi = cli.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                ? new ProcessStartInfo("cmd.exe", "/d /s /c \"" + Quote(cli) + " " + joined + "\"")
                : new ProcessStartInfo(cli, joined);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            try
            {
                using (var p = Process.Start(psi))
                {
                    var stdout = p.StandardOutput.ReadToEndAsync();
                    var stderr = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(60000)) { try { p.Kill(); } catch { } return (-1, "Timed out."); }
                    return (p.ExitCode, stdout.Result + stderr.Result);
                }
            }
            catch (Exception e) { return (-1, Offline.PlainWords.Said(e)); }
        }

        /// <summary>Quotes one command-line argument using the Windows (CommandLineToArgvW) rules.</summary>
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            var backslashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') sb.Append('\\', backslashes * 2 + 1);
                else sb.Append('\\', backslashes);
                backslashes = 0;
                sb.Append(c);
            }
            sb.Append('\\', backslashes * 2);
            return sb.Append('"').ToString();
        }

        // ------------------------------------------------------------- Start Menu

        public static void CreateStartMenu(string exe)
        {
            var dir = SetupPaths.StartMenuDir;
            Directory.CreateDirectory(dir);
            CreateShortcut(Path.Combine(dir, "TIA MCP Bridge.lnk"), exe, "--app", "Project tree, LAD/FBD/SCL viewer and compile results for TIA Portal");
            CreateShortcut(Path.Combine(dir, "TIA MCP Bridge Setup.lnk"), exe, "--setup", "Set up and test the TIA Portal connection for Claude");
            CreateShortcut(Path.Combine(dir, "TIA MCP Bridge Dashboard.lnk"), exe, "--dashboard", "See what Claude does in TIA Portal; restore block backups");
            var readme = Path.Combine(Path.GetDirectoryName(exe), "README.md");
            if (File.Exists(readme))
                CreateShortcut(Path.Combine(dir, "TIA MCP Bridge Help.lnk"), Path.Combine(Environment.SystemDirectory, "notepad.exe"), Quote(readme), "Documentation", exe);
        }

        /// <summary>Creates a .lnk through the WScript.Shell COM object (late bound; no extra references).</summary>
        static void CreateShortcut(string lnk, string target, string arguments, string description, string icon = null)
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell") ?? throw new PlatformNotSupportedException("WScript.Shell is not available.");
            var shell = Activator.CreateInstance(shellType);
            try
            {
                var shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
                var t = shortcut.GetType();
                void SetProp(string name, object value) => t.InvokeMember(name, BindingFlags.SetProperty, null, shortcut, new[] { value });
                SetProp("TargetPath", target);
                SetProp("Arguments", arguments ?? "");
                SetProp("WorkingDirectory", Path.GetDirectoryName(icon ?? target) ?? "");
                SetProp("Description", description);
                SetProp("IconLocation", (icon ?? target) + ",0");
                t.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
                Marshal.FinalReleaseComObject(shortcut);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }

        // ------------------------------------------------------------- Openness group

        /// <summary>Whether this Windows user is in the Openness group. Tests replace it (the VM's user is, GitHub's is not).</summary>
        internal static Func<GroupState> GroupStateOf { get; set; } = ReadOpennessGroupState;

        public static GroupState OpennessGroupState() => GroupStateOf();

        static GroupState ReadOpennessGroupState()
        {
            if (!OpennessLocator.IsWindows) return GroupState.Unknown;
            try
            {
                if (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(OpennessGroup)) return GroupState.Active;
            }
            catch { /* group may not exist */ }

            // "net localgroup <group>" lists members without admin rights; exit code 2 means the group does not exist.
            try
            {
                var psi = new ProcessStartInfo("net.exe", "localgroup " + Quote(OpennessGroup))
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                {
                    var output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(15000);
                    if (p.ExitCode != 0) return GroupState.GroupMissing;
                    var lines = output.Split('\n').Select(l => l.Trim());
                    var user = Environment.UserName;
                    var qualified = Environment.UserDomainName + "\\" + user;
                    return lines.Any(l => l.Equals(user, StringComparison.OrdinalIgnoreCase) || l.Equals(qualified, StringComparison.OrdinalIgnoreCase))
                        ? GroupState.PendingLogoff
                        : GroupState.NotMember;
                }
            }
            catch { return GroupState.Unknown; }
        }

        /// <summary>Runs a process elevated (UAC) and returns its exit code. Tests replace it to fake a refused elevation.</summary>
        internal static Func<ProcessStartInfo, int> RunElevated = psi =>
        {
            using (var p = Process.Start(psi))
            {
                if (p == null) return -1;
                p.WaitForExit();
                return p.ExitCode;
            }
        };

        /// <summary>What a user without administrator rights does instead: the same for every way the elevation fails.</summary>
        internal static string AskAdministrator(string user) =>
            "Ask your administrator to add " + user + " to the local group '" + OpennessGroup + "' (Computer Management > Local Users and Groups > " +
            "Groups, or: net localgroup \"" + OpennessGroup + "\" \"" + user + "\" /add), then log off from Windows and on again.";

        /// <summary>Adds the current user to the Openness group through an elevated "net localgroup" (UAC prompt).</summary>
        public static bool AddUserToOpennessGroup(out string message)
        {
            var user = Environment.UserDomainName + "\\" + Environment.UserName;
            var psi = new ProcessStartInfo("net.exe", "localgroup " + Quote(OpennessGroup) + " " + Quote(user) + " /add")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            };
            try
            {
                var code = RunElevated(psi);
                if (code == 0 || OpennessGroupState() == GroupState.PendingLogoff)
                {
                    message = user + " was added to '" + OpennessGroup + "'. Log off from Windows and on again to activate it.";
                    return true;
                }
                message = "Adding " + user + " failed (exit code " + code + "). " + AskAdministrator(user);
                return false;
            }
            catch (Win32Exception e) when (e.NativeErrorCode == 1223)
            {
                message = "Cancelled: adding yourself needs an administrator's password in the Windows prompt. " + AskAdministrator(user);
                return false;
            }
            catch (Exception e)
            {
                // e.g. a policy that refuses elevation to standard users: never a crash of the setup window
                Log.Warn("Openness group: elevation failed: " + e);
                message = "Windows did not run the change as administrator (" + e.Message.Trim() + "). " + AskAdministrator(user);
                return false;
            }
        }

        // ------------------------------------------------------------- misc

        /// <summary>Removes the "downloaded from the internet" mark (Zone.Identifier stream) so Windows does not block the files.</summary>
        static void RemoveDownloadMark(string path)
        {
            if (!OpennessLocator.IsWindows) return;
            try { DeleteFile(path + ":Zone.Identifier"); } catch { /* best effort */ }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool DeleteFile(string path);
    }
}
