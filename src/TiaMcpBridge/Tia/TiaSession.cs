using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace TiaMcpBridge.Tia
{
    internal sealed class PlcRef
    {
        public string DeviceName { get; set; }
        public string ItemName { get; set; }
        public string Name { get; set; }
        public object Software { get; set; }
        public object DeviceItem { get; set; }
        /// <summary>The project this PLC is in: pending changes and saved indexes of another project, also one with the same name, are not its own.</summary>
        public string Project { get; set; }
        public string ProjectPath { get; set; }

        public string Label => Name == DeviceName || string.IsNullOrEmpty(DeviceName) ? Name : DeviceName + "/" + Name;

        public bool Matches(string name) =>
            string.Equals(name, Name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, ItemName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, DeviceName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, Label, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The connection to one TIA Portal instance and its open project.
    /// All Openness calls happen on the thread that processes MCP requests, one at a time.
    /// </summary>
    internal sealed class TiaSession : IDisposable
    {
        object portal;
        bool startedByUs;        // started inside the bridge (Openness, no UI): closes with the bridge
        bool startedSeparately;  // started by the bridge as its own process: keeps running
        int? processId;
        object project;
        string projectFile;      // its path, for when TIA Portal is gone
        List<PlcRef> plcs;

        public bool IsConnected { get { DropIfGone(); return portal != null; } }

        /// <summary>The open project's file as last seen, without asking TIA Portal.</summary>
        public string ProjectFile => project == null ? null : projectFile;

        /// <summary>The process it is attached to, without looking whether that still runs.</summary>
        public int? AttachedTo => portal == null ? null : processId;

        /// <summary>
        /// If the attached TIA Portal was closed (by the user, or it crashed), release the dead connection, so the next call
        /// can attach to or start a new one instead of failing on the old one.
        /// </summary>
        void DropIfGone()
        {
            if (portal == null || !processId.HasValue) return;
            try
            {
                // asked once per tool call (CallMemo): on V20 each GetProcesses took about 1 s, and every use of the project asked again
                var running = processId.Value;
                if (CallMemo.Get("tia portal running|" + running, () => GetProcesses().Any(p => Convert.ToInt32(Late.Get(p, "Id")) == running))) return;
            }
            catch { return; }   // cannot tell: keep it
            Release();
        }

        /// <summary>When the TIA Portal with this process id started, null when it does not run. Tests replace it.</summary>
        public static Func<int, string> PortalStart { get; set; } = id =>
        {
            try { using (var p = System.Diagnostics.Process.GetProcessById(id)) return p.HasExited ? null : p.StartTime.ToUniversalTime().Ticks.ToString(); }
            catch (ArgumentException) { return null; }                                       // no such process
            catch (InvalidOperationException) { return null; }                               // it ended just now
            catch (System.ComponentModel.Win32Exception) { return "?"; }                    // it runs as administrator
        };

        /// <summary>This TIA Portal, also told from a later one with the same process id; null when not attached to one.</summary>
        public string PortalKey => portal != null && processId is int id && PortalStart(id) is string start ? id + "|" + start : null;

        internal static bool HasEnded(string portalKey)
        {
            var parts = portalKey.Split('|');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var id)) return false;
            var start = PortalStart(id);
            if (start == null) return true;
            // "?": it runs as administrator and one of the two programs may not ask when it started. Taken for another TIA Portal,
            // changes in the running one waited again (reviewer, 2026-12-22)
            return start != "?" && parts[1] != "?" && start != parts[1];
        }

        string portalKey;        // kept for when it is gone

        /// <summary>
        /// Applied changes whose project is no longer open in this TIA Portal, or is open without unsaved changes, and whose file was not saved:
        /// they were lost with it (closed without saving, by the bridge or by the user). Answers a sentence that names them, or "".
        /// </summary>
        public string NoticeUnsaved()
        {
            if (!IsConnected || PortalKey is not string key) return "";
            var open = new List<(string path, bool unsaved)>();
            foreach (var p in OpenProjects())
            {
                var path = ProjectPath(p);
                if (string.IsNullOrEmpty(path)) return "";                                 // cannot tell
                open.Add((path, !(Late.TryGet(p, "IsModified") is bool m) || m));
            }
            return Staging.WaitAgainAfter(key, "the project was closed without saving", i => !open.Any(o => ProjectFiles.Same(o.path, i.ProjectPath) && o.unsaved));
        }

        /// <summary>The attached TIA Portal is gone: lets go of it and keeps what to say about it.</summary>
        void Release()
        {
            Log.Warn("TIA Portal process " + processId + " is no longer running; releasing the connection.");
            var file = project != null ? projectFile : null;           // asked while TIA Portal was there: now the project went with it
            var id = processId;
            var key = portalKey;
            Disconnect();
            lostId = id ?? 0;
            lost = "The TIA Portal this bridge was attached to (process " + id + (file != null ? ", " + Path.GetFileName(file) : "") +
                   ") has closed: it crashed or was closed. Changes that were not saved there are lost." +
                   (openAgain = file != null ? " Open the project again with tia_open_project path='" + file + "'." : "") +
                   Staging.WaitAgainAfter(key, "TIA Portal closed before the project was saved", _ => true);
        }

        /// <summary>
        /// Did this error come from TIA Portal going away in the middle of the call? Then the connection is released and the answer says so.
        /// Killed on V20 (2026-12-22): "Access to a disposed object of type 'Siemens.Engineering.Compiler.CompileProvider'", and a source write
        /// said "Fix the source and call tia_write_source again". Null when TIA Portal still runs or the error is another one.
        /// </summary>
        public string LostDuring(Exception e)
        {
            if (!Broken(e)) return null;
            if (portal == null) return lost;                             // a clean-up step of this call noticed it first (V20, 2026-12-22)
            if (!processId.HasValue) return null;
            for (var i = 0; ; i++)                                       // Openness lists a process a moment longer than it lives
            {
                try { if (!GetProcesses().Any(p => Convert.ToInt32(Late.Get(p, "Id")) == processId.Value)) break; }
                catch (Exception x) when (!(x is OutOfMemoryException)) { return null; }          // cannot tell
                if (i == 10) return null;
                System.Threading.Thread.Sleep(LostPause);
            }
            Log.Warn("The call was cut off by TIA Portal ending: " + e);
            Release();
            return lost;
        }

        internal static int LostPause = 300;

        static readonly System.Text.RegularExpressions.Regex BrokenText = new System.Text.RegularExpressions.Regex(
            "disposed object|no longer running|been killed|RemotingException|RPC server", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        static bool Broken(Exception e)
        {
            for (var x = e; x != null; x = x.InnerException)
            {
                if (BrokenText.IsMatch(x.GetType().Name + ": " + x.Message)) return true;
                if (x is UserError u && u.Details is IDictionary<string, object> d && d.TryGetValue("error", out var tia) && tia != null && BrokenText.IsMatch(tia.ToString())) return true;
            }
            return false;
        }

        /// <summary>Why the last connection ended, if it ended by TIA Portal going away (shown until the next connection).</summary>
        string lost, openAgain = "";
        int lostId;

        public string ConnectionDescription =>
            portal == null ? (lost != null ? "not connected. " + lost : "not connected")
            : startedByUs ? "TIA Portal started by the bridge (without user interface; it closes with the bridge)"
            : startedSeparately ? "TIA Portal process " + processId + " (started by the bridge as its own program; it keeps running if the bridge stops)"
            : "attached to TIA Portal process " + processId;

        /// <summary>
        /// Starts TIA Portal as its own program: (exe, project file or null). Default: through Windows Explorer, exactly like a
        /// double-click, so TIA Portal is not a child of the bridge (it survives a restart of the bridge or of Claude Desktop,
        /// and runs outside the Microsoft Store container of Claude Desktop). Tests replace it.
        /// </summary>
        public static Action<string, string> LaunchPortal { get; set; } = LaunchThroughExplorer;

        /// <summary>Ids of the running Siemens.Automation.Portal programs, whether Openness lists them yet or not. Tests replace it.</summary>
        public static Func<IEnumerable<int>> PortalWindowsProcesses { get; set; } = () =>
        {
            try { return OpennessLocator.WithoutHelpers(System.Diagnostics.Process.GetProcessesByName("Siemens.Automation.Portal").Select(p => p.Id)); }
            catch { return new List<int>(); }
        };

        /// <summary>How long to wait for TIA Portal to start, and to load a project (big projects take minutes).</summary>
        public static TimeSpan StartTimeout { get; set; } = TimeSpan.FromMinutes(5);
        public static TimeSpan LoadTimeout { get; set; } = TimeSpan.FromMinutes(20);
        public static TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);
        /// <summary>How long a TIA Portal started with a project may sit idle with no project open before the bridge stops waiting.</summary>
        public static TimeSpan IdleGrace { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>TIA Portal was started with the project but did not open it (its message window, or idle with no project).</summary>
        static UserError NotOpened(FileInfo projectFile, IEnumerable<int> processes, string message, bool attached) =>
            new UserError("TIA Portal" + VersionLabel() + " (process " + string.Join(", ", processes) + ") did not open " + projectFile.Name +
                (message != null
                    ? ": it shows its window '" + message + "'. For a protected project that is its message after its Log on was cancelled " +
                      "or the user may not open the project (\"not authorized to open the project in write mode\"). Ask the user to read and " +
                      "close that window in TIA Portal, then "
                    : ": it is running with no project open (its Log on was cancelled, or it showed a message that was closed). ") +
                (attached
                    ? (message != null ? "c" : "C") + "all tia_open_project again: the bridge is connected to that TIA Portal and opens the project " +
                      "through it (a protected project asks for the log on in the bridge's Log on window)."
                    : "call tia_connect and tia_open_project again: the bridge then opens the project through that TIA Portal (a protected " +
                      "project asks for the log on in the bridge's Log on window)."));

        static void LaunchThroughExplorer(string exe, string projectFile)
        {
            var target = projectFile ?? exe ?? throw new UserError("TIA Portal" + VersionLabel() + " (Siemens.Automation.Portal.exe) was not found. Start TIA Portal yourself, then call tia_connect.");
            if (!OpennessLocator.IsWindows) throw new UserError("Starting TIA Portal needs Windows.");
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Log.Info("Starting TIA Portal: " + target);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(explorer, "\"" + target + "\"") { UseShellExecute = true });
        }

        /// <summary>
        /// Starts TIA Portal as its own process (optionally opening a project, as a double-click on the file does),
        /// waits until it runs and attaches. With a project file it also waits until the project is loaded;
        /// TIA Portal itself asks for the log on of a protected project.
        /// </summary>
        object StartSeparately(FileInfo projectFile)
        {
            RefuseIfUpdated();
            OpennessRuntime.EnsureLoaded();
            Disconnect();
            lost = null;
            var before = new HashSet<int>(GetProcesses().Select(p => Convert.ToInt32(Late.Get(p, "Id"))));
            var windowsBefore = new HashSet<int>(PortalWindowsProcesses());
            var launched = new HashSet<int>();
            JobProgress.Set("Starting TIA Portal" + VersionLabel() + (projectFile != null ? " with " + projectFile.Name : "") + "...");
            LaunchPortal(OpennessLocator.PortalExe(OpennessRuntime.Loaded), projectFile?.FullName);

            var started = DateTime.UtcNow;
            var deadline = started + StartTimeout;
            object process = null;
            while (process == null)
            {
                process = GetProcesses().FirstOrDefault(p => !before.Contains(Convert.ToInt32(Late.Get(p, "Id"))));
                if (process != null) break;
                // Openness lists TIA Portal only once it is up; if the program we started is gone before that, say so now
                // instead of waiting the full start timeout (seen on V20: killed while loading, the call waited on).
                var running = PortalWindowsProcesses().Where(id => !windowsBefore.Contains(id)).ToList();
                if (running.Count > 0) launched.UnionWith(running);
                else if (launched.Count > 0)
                    throw new UserError("TIA Portal" + VersionLabel() + " (process " + string.Join(", ", launched) + ") closed while it was starting" +
                        (projectFile != null ? " with " + projectFile.Name : "") + ": it crashed or was closed. Look for a message from TIA Portal " +
                        "(licence, project in use, crash report), then call tia_open_project again, or start TIA Portal yourself and call tia_connect.");
                // Started with a project, Openness lists TIA Portal only once the project is open (V20, 2026-12-07: its own 'Log on'
                // window for a protected project, and the bridge said after 5 minutes that it did not start). While the program
                // we started runs, wait as long as for loading a project, and say what it waits for.
                var waiting = projectFile != null && launched.Count > 0;
                // ... but not when TIA Portal has given up on the project (V20: its Log on cancelled, it showed 'Open project
                // (4600:000103)' and Openness did not list it while that window was open)
                var message = waiting ? OpennessPrompt.OpenProjectMessage(launched) : null;
                if (message != null) throw NotOpened(projectFile, launched, message, attached: false);
                if (DateTime.UtcNow > (waiting ? started + LoadTimeout : deadline))
                {
                    if (!waiting)
                        throw new UserError("TIA Portal" + VersionLabel() + " did not start within " + (int)StartTimeout.TotalMinutes + " minutes. " +
                            "Start TIA Portal yourself" + (projectFile != null ? " and open " + projectFile.Name : "") + ", then call tia_connect.");
                    var hint = OpennessPrompt.Hint();
                    throw new UserError("TIA Portal" + VersionLabel() + " (process " + string.Join(", ", launched) + ") is running but has not opened " +
                        projectFile.Name + " within " + (int)LoadTimeout.TotalMinutes + " minutes. " +
                        (hint ?? "Look at TIA Portal: it may be waiting for an answer (log on of a protected project, licence, a question).") +
                        " Once the project is open there, call tia_connect.");
                }
                Thread.Sleep(PollInterval);
            }
            var id = Convert.ToInt32(Late.Get(process, "Id"));

            // attaching fails while TIA Portal is still starting; it may also show the Openness access prompt
            JobProgress.Set("TIA Portal is starting (process " + id + "). If it asks whether to allow access for TiaMcpBridge: " + OpennessPrompt.HowToAnswer + ".");
            deadline = DateTime.UtcNow + StartTimeout;
            using (AccessWindow.Watch())
            while (portal == null)
            {
                try { portal = Late.Call(process, "Attach"); }
                catch (Exception e)
                {
                    if (OpennessPrompt.IsTimeout(e)) throw OpennessPrompt.TimeoutError(id, e);
                    if (!GetProcesses().Any(p => Convert.ToInt32(Late.Get(p, "Id")) == id))
                        throw new UserError("TIA Portal (process " + id + ") closed while the bridge was attaching to it: it crashed or was closed. " +
                            "Call tia_open_project again, or start TIA Portal yourself and call tia_connect.");
                    if (DateTime.UtcNow > deadline) throw new UserError("Could not attach to the TIA Portal that was started (process " + id + "): " + e.Message + " Wait until TIA Portal is ready, then call tia_connect.");
                    Thread.Sleep(PollInterval);
                }
            }
            processId = id;
            startedSeparately = true;
            OpennessPrompt.LastRefusal = null;
            Log.Info("Attached to TIA Portal process " + id + " (started as its own program)");
            if (projectFile == null) return null;

            JobProgress.Set("TIA Portal is opening " + projectFile.Name + ". If TIA Portal asks you to log on, enter user name and password there. Big projects take a few minutes.");
            deadline = DateTime.UtcNow + LoadTimeout;
            DateTime? idleSince = null;
            var self = new[] { id };
            while (true)
            {
                var open = OpenProjects();
                var loaded = open.FirstOrDefault(p => ProjectFiles.Same(ProjectPath(p), projectFile.FullName));
                if (loaded != null)
                {
                    SetProject(loaded);
                    Log.Info("Project " + projectFile.Name + " is open");
                    return loaded;
                }
                if (!GetProcesses().Any(p => Convert.ToInt32(Late.Get(p, "Id")) == id))
                {
                    Disconnect();
                    throw new UserError("TIA Portal closed before " + projectFile.Name + " was open: it crashed or was closed. Call tia_open_project again.");
                }
                var message = OpennessPrompt.OpenProjectMessage(self);
                if (message != null) throw NotOpened(projectFile, self, message, attached: true);
                // Started with a project, Openness lists TIA Portal once it is idle: with the project open, or with none after
                // it gave up (V20, 2026-12-07: its Log on cancelled and its error window closed, the bridge then waited 20
                // minutes for nothing). No project, no window waiting for an answer and its main window enabled (it is disabled
                // while a project loads) for a while: it will not come.
                if (open.Count == 0 && OpennessPrompt.Hint() == null && !OpennessPrompt.MainWindowDisabled(id))
                {
                    idleSince = idleSince ?? DateTime.UtcNow;
                    if (DateTime.UtcNow - idleSince.Value >= IdleGrace) throw NotOpened(projectFile, self, null, attached: true);
                }
                else idleSince = null;
                if (DateTime.UtcNow > deadline)
                    throw new UserError("TIA Portal is running but " + projectFile.Name + " was not open after " + (int)LoadTimeout.TotalMinutes + " minutes. " +
                        "Check TIA Portal (log on, messages), open the project there if needed, then call tia_connect.");
                Thread.Sleep(PollInterval);
            }
        }

        // ------------------------------------------------------------- connection

        public List<object> GetProcesses()
        {
            OpennessRuntime.EnsureLoaded();
            var tiaPortal = OpennessRuntime.RequireType(OpennessNames.TiaPortal);
            return Late.Items(Late.CallStatic(tiaPortal, "GetProcesses"));
        }

        /// <summary>Before every attach or start: a bridge updated while it ran must not make TIA Portal ask for access (see SelfUpdate).</summary>
        static void RefuseIfUpdated()
        {
            var why = SelfUpdate.Replaced();
            if (why != null) throw new UserError(why);
        }

        public void Connect(string mode, int? pid, bool withUserInterface)
        {
            RefuseIfUpdated();
            OpennessRuntime.EnsureLoaded();
            Disconnect();
            lost = null;

            if (mode == "start" && withUserInterface)
            {
                StartSeparately(null);
                return;
            }

            if (mode == "start")
            {
                var tiaPortal = OpennessRuntime.RequireType(OpennessNames.TiaPortal);
                var modeType = OpennessRuntime.RequireType(OpennessNames.TiaPortalMode);
                var portalMode = Enum.Parse(modeType, withUserInterface ? "WithUserInterface" : "WithoutUserInterface");
                Log.Info("Starting TIA Portal (" + portalMode + ")...");
                portal = Late.Create(tiaPortal, portalMode);
                startedByUs = true;
                processId = null;
                return;
            }

            var processes = GetProcesses();
            object process;
            if (pid.HasValue)
            {
                process = processes.FirstOrDefault(p => Convert.ToInt32(Late.Get(p, "Id")) == pid.Value)
                          ?? throw new UserError("No TIA Portal" + VersionLabel() + " process with id " + pid + " is running. Call tia_list_processes.");
            }
            else if (processes.Count == 0)
            {
                throw new UserError("No running TIA Portal" + (OtherVersionRuns(OpennessRuntime.Loaded?.Major) != null ? VersionLabel() : "") + " was found. " + (OtherVersionRuns(OpennessRuntime.Loaded?.Major) ?? "Start TIA Portal (and open your project), " +
                                    "or call tia_connect with mode='start'."));
            }
            else if (processes.Count > 1)
            {
                throw new UserError("Several TIA Portal instances are running. Call tia_list_processes and pass process_id to tia_connect.",
                    DescribeProcesses(processes));
            }
            else process = processes[0];

            var attachId = Convert.ToInt32(Late.Get(process, "Id"));
            JobProgress.Set("Attaching to TIA Portal process " + attachId + (OpennessPrompt.SelfAllowed() ? " (this bridge is allowed to use it)." : ". If TIA Portal shows an 'Openness access' window: " + OpennessPrompt.HowToAnswer + "."));
            try { using (AccessWindow.Watch()) portal = Late.Call(process, "Attach"); }
            catch (Exception e) when (OpennessPrompt.IsTimeout(e)) { throw OpennessPrompt.TimeoutError(attachId, e); }
            startedByUs = false;
            OpennessPrompt.LastRefusal = null;   // allowed now: the refusal is over
            processId = Convert.ToInt32(Late.Get(process, "Id"));
        }

        public static List<Dictionary<string, object>> DescribeProcesses(IEnumerable<object> processes) =>
            processes.Select(p => new Dictionary<string, object>
            {
                ["process_id"] = Late.TryGet(p, "Id"),
                ["mode"] = Late.Str(p, "Mode"),
                ["project"] = (Late.TryGet(p, "ProjectPath") as FileInfo)?.FullName ?? Late.Str(p, "ProjectPath"),
            }).ToList();

        public void Disconnect()
        {
            if (portal == null) return;
            try { (portal as IDisposable)?.Dispose(); }
            catch (Exception e) { Log.Warn("Error while disconnecting from TIA Portal: " + e.Message); }
            portal = null;
            project = null;
            changedWhenOpened = openedHere = null;   // attached again, the open project is one found open
            ForgetPlcs();
            processId = null;
            startedByUs = false;
            startedSeparately = false;
        }

        public void Dispose() => Disconnect();

        /// <summary>The connected portal. Attaches automatically when exactly one TIA Portal is running.</summary>
        public object Portal
        {
            get
            {
                DropIfGone();
                if (portal != null) return portal;
                RefuseIfUpdated();
                OpennessRuntime.EnsureLoaded();
                var processes = GetProcesses();
                if (processes.Count == 1)
                {
                    Connect("attach", null, true);
                    return portal;
                }
                if (processes.Count == 0 && OtherVersionRuns(OpennessRuntime.Loaded?.Major) == null && NotOfferedYet(lost == null ? 0 : lostId) is string busy)
                    // the one it was attached to is gone and the user is starting another: "open the project again" named the old one (V20, 2026-12-29)
                    throw new UserError(lost == null ? "Not connected. " + busy : (openAgain.Length > 0 ? lost.Replace(openAgain, "") : lost) + " Another one runs now: " + busy);
                if (processes.Count == 0)
                    throw new UserError(lost ?? ("Not connected and no TIA Portal" + (OtherVersionRuns(OpennessRuntime.Loaded?.Major) != null ? VersionLabel() : "") + " is running. " + (OtherVersionRuns(OpennessRuntime.Loaded?.Major) ?? "Start TIA Portal, or call tia_connect with mode='start'.")));
                throw new UserError("Not connected. Several TIA Portal instances are running; call tia_list_processes and then tia_connect with process_id.",
                    DescribeProcesses(processes));
            }
        }

        /// <summary>
        /// A TIA Portal runs, but Openness does not list it: it waits for its own log on, or is still starting (V21, 2026-12-29: every
        /// tool then said "no TIA Portal is running. Start TIA Portal", which starts a second one). Null when none runs.
        /// </summary>
        /// <param name="gone">One that just ended: its helper program stays a few seconds and is no TIA Portal (0: none).</param>
        static string NotOfferedYet(int gone)
        {
            int[] running;
            try { running = PortalWindowsProcesses().Where(id => gone == 0 || (id != gone && OpennessLocator.ParentProcessId(id) != gone)).ToArray(); }
            catch { return null; }
            if (running.Length == 0) return null;
            return (OpennessPrompt.Hint() ?? "TIA Portal (process " + string.Join(", ", running) + ") is running but does not answer programs yet: it is still " +
                   "starting, or a window in it waits for an answer. Ask the user to look at it.") + " Do not start another TIA Portal; once the project is open there, call tia_connect.";
        }

        /// <summary>What to do when a TIA Portal of another version is running than the one the bridge uses, or null (one process loads one version).</summary>
        internal static string OtherVersionRuns(int? loadedMajor)
        {
            if (!(loadedMajor is int loaded) || loaded <= 0) return null;
            var other = OpennessLocator.RunningPortals().Select(p => p.Major).FirstOrDefault(m => m.HasValue && m != loaded);
            return other == null ? null : "TIA Portal V" + other + " is running, but the bridge uses V" + loaded + ". To use V" + other + ": " + OpennessRuntime.HowToSwitch(other) + ".";
        }

        static string VersionLabel() => OpennessRuntime.Loaded?.Major > 0 ? " V" + OpennessRuntime.Loaded.Major : "";   // with its leading space: "TIA Portal V20", or "TIA Portal"

        // ------------------------------------------------------------- projects

        public List<object> OpenProjects() => Late.Items(Late.Get(Portal, "Projects"));

        public object CurrentProjectOrNull()
        {
            if (portal == null) return null;
            var projects = OpenProjects();
            if (project != null && projects.Any(p => p.Equals(project))) return project;
            SetProject(projects.FirstOrDefault());
            return project;
        }

        public object Project =>
            CurrentProjectOrNull() ?? (Portal != null ? CurrentProjectOrNull() : null)
            ?? throw new UserError("No project is open in TIA Portal. Call tia_open_project or tia_create_project.");

        /// <summary>How fast TIA Portal answered when this project was opened or first seen, in ms per read.</summary>
        internal double? SpeedAtOpen { get; private set; }

        void SetProject(object p)
        {
            var another = p == null || !p.Equals(project);
            if (another) ForgetPlcs();
            project = p;
            if (!another) return;
            try { projectFile = p == null ? null : ProjectPath(p); } catch { projectFile = null; }
            if (p != null) portalKey = PortalKey;
            SpeedAtOpen = OpennessSpeed.Measure(p);
            if (SpeedAtOpen is double ms) Log.Info("Speed of TIA Portal: " + OpennessSpeed.Text(ms));
        }

        /// <summary>
        /// Shows the Log on window for a protected project (user management). Called on the Openness thread;
        /// returns null when the user cancels. Without a provider protected projects cannot be opened.
        /// </summary>
        public Func<ProjectLogonRequest, ProjectLogon> LogonProvider { get; set; }

        /// <summary>Why a project file of one version cannot be opened with the Openness loaded (null: it can), answered
        /// before TIA Portal is touched. A newer project never opens; an older one only as an upgrade asked for.</summary>
        internal static string ProjectVersionMismatch(string fileName, int? fileMajor, int loadedMajor, bool upgrade)
        {
            if (!(fileMajor is int fm) || loadedMajor <= 0 || fm == loadedMajor) return null;
            if (fm > loadedMajor)
                return "'" + fileName + "' is a TIA Portal V" + fm + " project, but the bridge uses V" + loadedMajor + " Openness, " +
                       "which cannot open it. Nothing was opened. To use V" + fm + ": " + OpennessRuntime.HowToSwitch(fm) + ".";
            if (upgrade) return null;
            return "'" + fileName + "' is a TIA Portal V" + fm + " project, but the bridge uses V" + loadedMajor + " Openness. Nothing was opened. " +
                   "To keep working in V" + fm + ": " + OpennessRuntime.HowToSwitch(fm) + ". " +
                   (Switches.ReadOnly
                       ? "The bridge is read-only, so it does not upgrade the project to V" + loadedMajor + "; to work on it in V" + loadedMajor + ", the user " +
                         "upgrades a copy in TIA Portal V" + loadedMajor + " (the upgraded copy cannot be opened in V" + fm + " any more)."
                       : "To upgrade the project to V" + loadedMajor + ", " +
                   (OpennessRuntime.InWindow ? "open it in TIA Portal V" + loadedMajor + " yourself, " : "call again with upgrade=true ") +
                   "(better on a copy: the upgraded project cannot be opened in V" + fm + " any more).");
        }

        public object OpenProject(string path, bool upgrade, string user = null, string userType = null, string retrieveTo = null)
        {
            var file = new FileInfo(path);
            // TIA Portal's archive "without compression" is a folder named like the archive (V20, 2026-12-29)
            if (Directory.Exists(path) && ProjectArchive.Is(file.Name))
                throw new UserError("'" + file.Name + "' is a folder: an archive made without compression, that is a plain copy of the project. Nothing was opened. Copy that folder, so that the archive stays as it is, " +
                                    "and open the project file (.ap" + ProjectArchive.MajorOf(file.Name) + ") in the copy.");
            if (!file.Exists) throw new UserError("Project file not found: " + file.FullName + ". Give the full path of the project file (.ap17 ... .ap21), e.g. C:\\Projects\\Line1\\Line1.ap20.");
            // seen on V20 (2026-12-07): Openness answered "The specified path ... is invalid." for an archive given to Open
            var archive = ProjectArchive.Is(file.Name) ? new ProjectArchive(file, retrieveTo) : null;
            if (archive == null && !string.IsNullOrWhiteSpace(retrieveTo))
                throw new UserError("retrieve_to is only for a project archive (.zap17 ... .zap21); '" + file.Name + "' is not one. Nothing was opened. Call again without it.");

            var fileMajor = archive?.Major ?? OpennessRuntime.MajorOfProjectFile(file.FullName);
            if (OpennessRuntime.Loaded == null) OpennessRuntime.ProjectMajor = fileMajor;   // decides the version if nothing else does
            // no TIA Portal running: start it as its own program with the project, like a double-click on the file
            DropIfGone();
            OpennessRuntime.EnsureLoaded();
            var mismatch = ProjectVersionMismatch(file.Name, fileMajor, OpennessRuntime.Loaded?.Major ?? 0, upgrade);
            if (mismatch != null) throw new UserError(mismatch);
            if (portal == null && GetProcesses().Count == 0)
            {
                var major = OpennessRuntime.Loaded?.Major ?? 0;
                var own = major > 0
                    ? string.Equals(file.Extension, ".ap" + major, StringComparison.OrdinalIgnoreCase)
                    : file.Extension.StartsWith(".ap", StringComparison.OrdinalIgnoreCase);
                // seen on V20 (2026-12-07): started with a text file named .ap20, TIA Portal waited in a modal 'Open project
                // (4600:000103)' window until someone clicked it. Through Openness the same file only fails (OpenFailure).
                if (archive == null && ProjectOpener.LooksLikeProjectFile(file.FullName) == false)
                    throw new UserError(ProjectOpener.OpenFailure(file.FullName, "TIA Portal was not started for it."));
                // started with the file, TIA Portal asks for the log on of a protected project itself and never uses the logon
                // saved in the bridge (V20, 2026-12-07); with one saved, start it empty and open the project below through Openness
                if (own && !upgrade && !ProjectOpener.HasSavedLogon(file.FullName, user)) return NoteOpened(StartSeparately(file));
                StartSeparately(null); // an archive, an older project (opened and upgraded below), or a saved logon
            }

            var open = OpenProjects();
            var same = open.FirstOrDefault(p => ProjectFiles.Same(ProjectPath(p), file.FullName));
            if (same != null) { SetProject(same); return same; }
            if (open.Count > 0)
                throw new UserError(AlreadyOpen(open[0]));

            var projects = Late.Get(Portal, "Projects");
            Log.Info("Opening project " + file.FullName);
            var opener = new ProjectOpener(Portal, file, LogonProvider, user, userType, archive);
            if (archive != null)
            {
                archive.Verify();
                JobProgress.Set("TIA Portal is unpacking " + file.Name + " into " + archive.Target.FullName + " (big projects take a few minutes)");
                archive.Target.Create();
                SetProject(opener.Open(projects, upgrade ? "RetrieveWithUpgrade" : "Retrieve"));
                return upgrade ? project : NoteOpened(project);
            }
            SetProject(opener.Open(projects, upgrade ? "OpenWithUpgrade" : "Open"));
            return upgrade ? project : NoteOpened(project);
        }

        object changedWhenOpened;   // the project TIA Portal marked as changed on opening, before anyone edited it
        object openedHere;          // the project this bridge opened (not one it found open, perhaps opened by an earlier bridge)

        object NoteOpened(object opened)
        {
            changedWhenOpened = opened != null && Late.TryGet(opened, "IsModified") is bool modified && modified ? opened : null;
            openedHere = opened;
            return opened;
        }

        public object CreateProject(string directory, string name)
        {
            var open = OpenProjects();
            if (open.Count > 0)
                throw new UserError(AlreadyOpen(open[0]));
            Directory.CreateDirectory(directory);
            var projects = Late.Get(Portal, "Projects");
            SetProject(Late.Call(projects, "Create", new DirectoryInfo(directory), name));
            openedHere = project;   // made here: its unsaved changes are this session's
            return project;
        }

        public void SaveProject() => Late.Call(Project, "Save");

        /// <summary>Why another project cannot be opened or created: this TIA Portal has one open, maybe with unsaved changes.</summary>
        static string AlreadyOpen(object open) =>
            "Project '" + Late.Str(open, "Name") + "' is already open in this TIA Portal. " +
            (Late.TryGet(open, "IsModified") is bool modified && modified
                ? "It has unsaved changes: ask the user whether to keep them (tia_close_project save=true) or discard them (save=false), then try again."
                : "Close it first with tia_close_project, then try again.");

        /// <param name="save">true: save first; false: discard unsaved changes; null: close only a project without unsaved changes.</param>
        /// <returns>"", or which applied changes were lost with it and wait again.</returns>
        public string CloseProject(bool? save)
        {
            var p = Project;
            if (save == null && Late.TryGet(p, "IsModified") is bool modified && modified)
                throw new UserError("Project '" + Late.Str(p, "Name") + "' has unsaved changes, so it was not closed. " +
                                    // a real V20 project, only read (2026-12-20): the mark was there right after opening
                                    (p.Equals(changedWhenOpened) ? "TIA Portal marked it as changed as soon as it was opened, so this mark alone does not mean that someone edited it. "
                                     // found open (an earlier bridge, Claude Desktop restarted; 2026-12-21): the mark may come from that opening alone
                                     : !p.Equals(openedHere) ? "This bridge found it already open, so it cannot tell whether someone edited it: TIA Portal also sets this mark " +
                                                               "when a program opens a project through Openness (an earlier bridge, for example), without any edit. "
                                     : "") +
                                    (Switches.ReadOnly
                                        ? "The bridge is read-only, so it neither saves nor discards them: the user closes the project in TIA Portal."
                                        : "Ask the user: tia_close_project with save=true saves them first, save=false discards them."));
            if (save == true) Late.Call(p, "Save");
            Late.Call(p, "Close");
            SetProject(null);
            return NoticeUnsaved();
        }

        public static string ProjectPath(object p) => (Late.TryGet(p, "Path") as FileInfo)?.FullName ?? Late.Str(p, "Path");

        public Dictionary<string, object> DescribeProject(object p)
        {
            if (p == null) return null;
            var path = ProjectPath(p);
            var d = new Dictionary<string, object>
            {
                ["name"] = Late.Str(p, "Name"),
                ["path"] = path,
                ["modified"] = Late.TryGet(p, "IsModified"),   // unsaved changes in TIA Portal
            };
            // Project B, V20, 2026-12-21: "modified": true right after opening, read only; Openness' own Open set it
            if (p.Equals(changedWhenOpened) && Late.TryGet(p, "IsModified") is bool marked && marked)
                d["modified_note"] = "TIA Portal marked the project as changed as soon as it was opened, before the bridge did anything with it; " +
                                     "this mark alone does not mean that someone edited it (changes made since then show in it too). When the user " +
                                     "closes it in TIA Portal, TIA Portal asks whether to save: if nobody edited it, No keeps the file as it was.";
            // tells a copy from the original: where the file is and when it was last saved
            try
            {
                var file = string.IsNullOrEmpty(path) ? null : new FileInfo(path);
                if (file != null && file.Exists)
                {
                    d["folder"] = file.DirectoryName;
                    d["file_saved"] = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
                    d["file_created"] = file.CreationTime.ToString("yyyy-MM-dd HH:mm:ss");
                }
            }
            catch { /* no file information */ }
            return d;
        }

        /// <summary>The project's editing language (e.g. "en-US"); used to write comments in the right language.</summary>
        public string EditingCulture()
        {
            var settings = Late.TryGet(Project, "LanguageSettings");
            var language = Late.TryGet(settings, "EditingLanguage");
            return Late.TryGet(language, "Culture")?.ToString();
        }

        /// <summary>
        /// The language in which titles and comments of a block are shown: the one TIA Portal itself shows, or null (then the first text there is).
        /// Asked each time: the user can set another one at any moment, and it is quick.
        /// </summary>
        public string ShownCulture()
        {
            try { return EditingCulture(); }
            catch (Exception e) { Log.Warn("The project's editing language could not be read: " + e.Message); return null; }
        }

        /// <summary>The project's active languages (e.g. de-DE, en-US): network titles and comments are written in all of them.</summary>
        public List<string> ProjectCultures()
        {
            var settings = Late.TryGet(Project, "LanguageSettings");
            return Late.Items(Late.TryGet(settings, "ActiveLanguages")).Select(l => Late.TryGet(l, "Culture")?.ToString()).Where(c => !string.IsNullOrEmpty(c)).ToList();
        }

        // ------------------------------------------------------------- devices and PLCs

        /// <summary>Every PLC of the project: all its devices are looked at. Before anything is written, and whenever the PLCs are listed.</summary>
        public List<PlcRef> Plcs
        {
            get
            {
                var p = Project;
                if (plcs != null) return plcs;
                plcs = Phases.Timed("find the PLCs (once per project)", () => DiscoverPlcs(p, all: true));
                lookedAt.Clear();
                notAsked.Clear();
                devicesLeft = 0;
                return plcs;
            }
        }

        // what was looked at so far, by device; Openness' objects for the same device are equal
        readonly Dictionary<object, List<PlcRef>> lookedAt = new Dictionary<object, List<PlcRef>>();
        int devicesLeft;

        // items TIA Portal itself calls something else than a CPU: asked for PLC software only when no CPU has any
        readonly List<(object device, object item)> notAsked = new List<(object, object)>();

        void ForgetPlcs() { plcs = null; lookedAt.Clear(); notAsked.Clear(); devicesLeft = 0; }

        /// <summary>
        /// Asking an item for its PLC software costs four times as much as its Classification (Line1, 1,005 items: 4.3 and 1.0 s, 2026-12-29).
        /// On 16 kinds of station (S7-300 to S7-1500, ET 200SP, redundant pairs, software and open controllers, panels; tools/HwProbe kinds) every item with
        /// PLC software is classified CPU. An answer not known here, or none, counts as "can".
        /// </summary>
        static bool IsNoCpu(object item) => Late.Str(item, "Classification") is string c && (c == "None" || c == "HM");

        /// <summary>
        /// Set for the time of a tool call that only reads: it may work with the PLCs in the devices that can hold one. The other devices
        /// (GSD stations, switches, ident systems: 65 of 69 devices with 927 of 1,005 items on Line1) are looked at when it matters.
        /// Finding the PLC took 28 s of a first block list of 43 s (V20 just started, 2026-12-28, bug 128).
        /// </summary>
        [ThreadStatic] internal static bool OnlyReads;
        /// <summary>What the answer must say when this call worked without looking at every device; null when all were looked at.</summary>
        [ThreadStatic] internal static string NotAllLookedAt;

        List<PlcRef> PlcsForThisCall
        {
            get
            {
                if (!OnlyReads) return Plcs;
                var p = Project;
                if (plcs != null) return plcs;
                var found = lookedAt.Count > 0 ? lookedAt.Values.SelectMany(x => x).ToList()
                                               : Phases.Timed("find the PLC (devices that can hold one)", () => DiscoverPlcs(p, all: false));
                if (found.Count != 1 || devicesLeft == 0) return Plcs;     // none, or several to choose from: then all of them
                NotAllLookedAt = "This is the PLC of the devices that normally hold one; " + devicesLeft + " others (GSD stations, network devices) were not " +
                                 "looked at yet. tia_list_plcs looks at all of them; so does the bridge before it writes.";
                return found;
            }
        }

        public bool HasPlc => PlcsForThisCall.Count > 0;

        /// <summary>
        /// Kinds of devices that hold no PLC, by their TypeIdentifier. Anything else, also a kind not known here or one that cannot be
        /// read, counts as a device that can.
        /// </summary>
        static readonly string[] HoldNoPlc = { "GSD:", "System:Device.Scalance", "System:Device.Identsystems", "System:Device.KP8" };

        static bool CanHoldPlc(object device)
        {
            var type = Late.TryGet(device, "TypeIdentifier") as string;
            return type == null || !HoldNoPlc.Any(k => type.StartsWith(k, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>An empty project is said plainly, not as a failure (reviewer, 2026-12-14).</summary>
        public string NoPlcText()
        {
            string name = null;
            try { name = Late.Str(Project, "Name"); } catch { }
            return "The project" + (name != null ? " '" + name + "'" : "") + " has no PLC (no device with PLC software), so it has no blocks, tags or PLC data types yet.";
        }

        public PlcRef ResolvePlc(string name)
        {
            var all = PlcsForThisCall;
            if (!string.IsNullOrWhiteSpace(name) && NotAllLookedAt != null)
            {
                if (all[0].Matches(name.Trim())) return all[0];
                NotAllLookedAt = null;
                all = Plcs;                                                   // the PLC asked for may be in one of the others
            }
            if (all.Count == 0) throw new UserError(NoPlcText() + " Add one with tia_add_device, or open another project with tia_open_project.");
            if (string.IsNullOrWhiteSpace(name))
            {
                if (all.Count == 1) return all[0];
                throw new UserError("The project has several PLCs; pass 'plc' with one of: " + string.Join(", ", all.Select(x => x.Label)) + ".");
            }
            return all.FirstOrDefault(x => x.Matches(name.Trim()))
                   ?? throw new UserError("PLC '" + name + "' not found. Available: " + string.Join(", ", all.Select(x => x.Label)) + ".");
        }

        public object AddDevice(string typeIdentifier, string name, string deviceName)
        {
            var devices = Late.Get(Project, "Devices");
            object device;
            try { device = Late.Call(devices, "CreateWithItem", typeIdentifier, name, string.IsNullOrEmpty(deviceName) ? name : deviceName); }
            catch (Exception e) when (!(e is UserError) && !(e is LateBindingException) && !(e is OperationCanceledException))
            {
                throw new UserError("TIA Portal could not add '" + typeIdentifier + "' (" + e.Message.Trim().TrimEnd('.') + "). The type identifier is " +
                                    "'OrderNumber:' + the order number + '/' + the firmware version as in TIA Portal's hardware catalog, " +
                                    "e.g. OrderNumber:6ES7 516-3AN02-0AB0/V2.9; check both, and that the name is not used by another device. Nothing was added.") { ProjectChecked = true };
            }
            ForgetPlcs();
            Safety.ForgetIo(Project);
            return device;
        }

        /// <summary>How often the progress text changes while the PLCs are found (each change is also a log line).</summary>
        internal static TimeSpan PlcProgressEvery = TimeSpan.FromSeconds(1);

        /// <param name="all">false: only the devices that can hold a PLC; how many are left is in devicesLeft.</param>
        List<PlcRef> DiscoverPlcs(object project, bool all)
        {
            var result = new List<PlcRef>();
            var projectName = Late.Str(project, "Name");
            var projectPath = ProjectPath(project);
            // the first call on a big project spends its first seconds here (F-CPU copy, 1005 hardware items: 7 s, the first list
            // 28.5 s) with nothing to show for it (reviewer, 2026-12-10): say so, as the cross-reference index does
            var progressBefore = JobProgress.Current;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            JobProgress.Set("Finding the PLCs in project '" + projectName + "' (once per project; on a project with much hardware this takes a while)");
            var devices = Phases.Timed("PLCs: devices", () => AllDevicesOf(project).ToList());
            if (!all)
            {
                var can = Phases.Timed("PLCs: kinds of devices", () => devices.Where(CanHoldPlc).ToList());
                devicesLeft = devices.Count - can.Count;
                devices = can;
            }
            var said = clock.Elapsed;
            for (var i = 0; i < devices.Count; i++)
            {
                var device = devices[i];
                if (clock.Elapsed - said >= PlcProgressEvery)
                {
                    said = clock.Elapsed;
                    JobProgress.Set("Finding the PLCs in project '" + projectName + "': device " + (i + 1) + " of " + devices.Count + ", " +
                                    result.Count + (result.Count == 1 ? " PLC" : " PLCs") + " so far");
                }
                if (lookedAt.TryGetValue(device, out var known)) { result.AddRange(known); continue; }
                var here = new List<PlcRef>();
                foreach (var item in Phases.Timed("PLCs: device items", () => AllItems(Late.TryGet(device, "DeviceItems")).ToList()))
                {
                    if (Phases.Timed("PLCs: classification", () => IsNoCpu(item))) { notAsked.Add((device, item)); continue; }
                    if (PlcIn(device, item) is PlcRef plc) here.Add(plc);
                }
                result.AddRange(here);
                if (!all) lookedAt[device] = here;
            }
            // no PLC at all is an answer that must be right: then every item is asked, as before
            if (all && result.Count == 0) result.AddRange(notAsked.Select(n => PlcIn(n.device, n.item)).Where(p => p != null));
            JobProgress.Restore(progressBefore);   // the call goes on with something else
            return result;

            PlcRef PlcIn(object device, object item)
            {
                var container = Phases.Timed("PLCs: software container", () => Late.GetService(item, OpennessNames.SoftwareContainer));
                var software = Phases.Timed("PLCs: software", () => Late.TryGet(container, "Software"));
                if (software == null || !Late.Has(software, "BlockGroup")) return null; // only PLC software (not HMI)
                return new PlcRef
                {
                    DeviceName = Late.Str(device, "Name"),
                    ItemName = Late.Str(item, "Name"),
                    Name = Late.Str(software, "Name"),
                    Software = software,
                    DeviceItem = item,
                    Project = projectName,
                    ProjectPath = projectPath,
                };
            }
        }

        internal static IEnumerable<object> AllDevicesOf(object project)
        {
            foreach (var d in Late.Items(Late.TryGet(project, "Devices"))) yield return d;
            foreach (var g in Late.Items(Late.TryGet(project, "DeviceGroups")))
                foreach (var d in DevicesInGroup(g)) yield return d;
            var ungrouped = Late.TryGet(project, "UngroupedDevicesGroup");
            if (ungrouped != null)
                foreach (var d in DevicesInGroup(ungrouped)) yield return d;
        }

        static IEnumerable<object> DevicesInGroup(object group)
        {
            foreach (var d in Late.Items(Late.TryGet(group, "Devices"))) yield return d;
            foreach (var g in Late.Items(Late.TryGet(group, "Groups")))
                foreach (var d in DevicesInGroup(g)) yield return d;
        }

        static IEnumerable<object> AllItems(object items)
        {
            foreach (var item in Late.Items(items))
            {
                yield return item;
                foreach (var child in AllItems(Late.TryGet(item, "DeviceItems"))) yield return child;
            }
        }
    }
}
