using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// TIA Portal asks the user before a new program (or a rebuilt one) may use Openness: a window "Openness access
    /// (0033:000666)" of the TIA Portal process. Until someone answers it, Attach waits. What was seen: on V20 the wait ended
    /// with "Security error. The operation has timed out." (EngineeringSecurityException) after 1222 s on 2026-12-04, and the
    /// same way in a test run on 2026-12-07; on 2026-12-09 and 2026-12-10 it had not ended after 15 minutes on V20, and on
    /// 2026-12-10 not after 60 minutes on V21; on 2026-12-28 V20 gave up after 220 s; no entry was written, and the window stayed open
    /// after the program stopped. Answered No or closed with its X, Attach fails at once with "This process is not permitted
    /// to connect to TIA-Portal." (V20, 2026-12-10). The window is often behind other windows.
    /// </summary>
    internal static class OpennessPrompt
    {
        /// <summary>Visible windows of TIA Portal processes whose title starts with "Openness access". Tests replace it.</summary>
        public static Func<List<(int pid, string title)>> OpenWindows { get; set; } = FindWindows;

        /// <summary>
        /// How to answer TIA Portal's Openness access window (reviewer, 2026-12-10). What TIA Portal does with a window nobody
        /// answers is not seen yet: the one V20 entry thought to come from that was the owner's click.
        /// </summary>
        internal const string HowToAnswer =
            "click Yes to allow it, or No or the window's X to refuse";

        /// <summary>What to tell the user while such a window is open, or null.</summary>
        public static string Hint()
        {
            List<(int pid, string title)> open;
            try { open = OpenWindows(); }
            catch { return null; }
            if (open == null || open.Count == 0) return null;
            var access = open.Where(w => IsAccessWindow(w.title)).ToList();
            // 2026-12-21: another program's window blocked an allowed bridge, and this answer had the user allow "TiaMcpBridge"
            if (access.Count > 0 && SelfAllowed())
                return "TIA Portal (process " + string.Join(", ", access.Select(w => w.pid).Distinct()) + ") shows its '" + access[0].title +
                       "' window for ANOTHER program: this bridge is already allowed. Until someone answers that window, TIA Portal does not " +
                       "answer any program, this one included. Ask the user to look at the TIA Portal window (it may be behind others): " +
                       "allow only a program they know and want to use with TIA Portal; otherwise No (or the window's X) closes it. " +
                       "Then this bridge goes on by itself." + (WhoAsks() is string who ? " " + who : "");
            if (access.Count > 0)
                return "TIA Portal (process " + string.Join(", ", access.Select(w => w.pid).Distinct()) + ") shows its '" + access[0].title +
                       "' window: it asks whether a program may use TIA Portal (TiaMcpBridge, or another copy of it such as the Claude " +
                       "Desktop extension), and until someone answers, TIA Portal does not answer any program. Ask the user to bring the " +
                       "TIA Portal window to the front (the window may be behind others) and " + HowToAnswer + ".";
            // V20, 2026-12-07: started with a protected project, TIA Portal asks for the log on itself (a modal 'Log on' window)
            var logon = open.Where(w => string.Equals(w.title, "Log on", StringComparison.OrdinalIgnoreCase)).ToList();
            if (logon.Count > 0)
                return "TIA Portal (process " + string.Join(", ", logon.Select(w => w.pid).Distinct()) + ") shows its 'Log on' window: the project is " +
                       "protected. Ask the user to enter user name and password in that window (never in the chat; the window may be behind " +
                       "others). Until then TIA Portal does not open the project.";
            return "TIA Portal (process " + string.Join(", ", open.Select(w => w.pid).Distinct()) + ") shows the window '" +
                   string.Join("', '", open.Select(w => w.title).Distinct()) + "' and waits for an answer: while it is open, TIA Portal " +
                   "may not answer the bridge. Ask the user to answer it in TIA Portal (the window may be behind others).";
        }

        /// <summary>Tests: the answer of SelfAllowed instead of the registry.</summary>
        internal static bool? SelfAllowedForTests;
        static bool? selfAllowed;

        /// <summary>
        /// Whether TIA Portal's own list names this exe with its present hash. Then an 'Openness access' window asks about
        /// another program. Read once per bridge; false when the list cannot be read.
        /// </summary>
        internal static bool SelfAllowed()
        {
            if (SelfAllowedForTests.HasValue) return SelfAllowedForTests.Value;
            if (selfAllowed.HasValue) return selfAllowed.Value;
            string exe = null;
            try { exe = Process.GetCurrentProcess().MainModule?.FileName; } catch { /* unknown: not allowed */ }
            selfAllowed = exe != null && OnTheList(exe);
            return selfAllowed.Value;
        }

        /// <summary>
        /// Whether TIA Portal's list names this exe with the hash of the file there now (V20 and older: Openness\&lt;version&gt;\Whitelist,
        /// V21: Openness\AllowList; the values Path and FileHash, SHA-256 in Base64). False when the list or the file cannot be read.
        /// </summary>
        internal static Func<string, bool> OnTheList = exe =>
        {
            try
            {
                if (!System.IO.File.Exists(exe)) return false;
                string hash;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var file = System.IO.File.OpenRead(exe)) hash = Convert.ToBase64String(sha.ComputeHash(file));
                using (var root = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                                                              .OpenSubKey(@"SOFTWARE\Siemens\Automation\Openness"))
                {
                    if (root == null) return false;
                    var lists = new List<string> { @"AllowList\" + System.IO.Path.GetFileName(exe) };
                    lists.AddRange(root.GetSubKeyNames().Select(v => v + @"\Whitelist\" + System.IO.Path.GetFileName(exe)));
                    foreach (var list in lists)
                        using (var key = root.OpenSubKey(list))
                            foreach (var entry in key?.GetSubKeyNames() ?? new string[0])
                                using (var e = key.OpenSubKey(entry))
                                    if (string.Equals(e?.GetValue("Path") as string, exe, StringComparison.OrdinalIgnoreCase) &&
                                        string.Equals(e?.GetValue("FileHash") as string, hash, StringComparison.Ordinal)) return true;
                }
            }
            catch (Exception e) { Log.Warn("Could not read TIA Portal's Openness list: " + e.Message); }
            return false;
        };

        /// <summary>
        /// The programs that use Openness now (they have TIA Portal's Siemens.Engineering files mapped), except this bridge and TIA
        /// Portal itself: (process id, exe path); null when the look could not be finished: no process could be looked at (a
        /// locked-down PC, an antivirus refusing it), or it took longer than <see cref="ScanBudget"/>. The 'Openness access' window
        /// names the program asking, but TIA Portal draws that text, so it cannot be read (V20, 2026-12-21); the program asking is
        /// among these. Run only while such a window is open (from <see cref="WhoAsks"/>); it asks Windows for each process's name
        /// and the names of the files it has mapped, never for its memory. 0.55 s for 192 processes on the VM (2026-12-21).
        /// </summary>
        internal static Func<List<(int pid, string path)>> OpennessClients = FindOpennessClients;

        /// <summary>The longest one look at the other programs may take; past it the program's name is left out.</summary>
        internal static TimeSpan ScanBudget = TimeSpan.FromSeconds(2);

        /// <summary>How long one answer of WhoAsks is used again: Hint runs on every progress message and status call while the window is open.</summary>
        internal static readonly TimeSpan ScanReuse = TimeSpan.FromSeconds(30);
        static (object by, DateTime at, string answer)? lastAnswer;

        /// <summary>Tests: the next WhoAsks looks again.</summary>
        internal static void ForgetLastLook() => lastAnswer = null;

        static List<(int pid, string path)> FindOpennessClients()
        {
            var found = new List<(int, string)>();
            var self = Process.GetCurrentProcess().Id;
            var clock = Stopwatch.StartNew();
            var opened = 0;
            foreach (var p in Process.GetProcesses())
                using (p)
                    try
                    {
                        if (clock.Elapsed > ScanBudget)
                        {
                            Log.Warn("Looking for the program behind TIA Portal's Openness window took over " + ScanBudget.TotalSeconds + " s: its name is left out.");
                            return null;
                        }
                        if (p.Id == self || p.Id <= 4 || p.ProcessName.StartsWith("Siemens.", StringComparison.OrdinalIgnoreCase)) continue;
                        var maps = MapsFile(p.Id, "Siemens.Engineering", clock);
                        if (maps == null) continue;          // not ours to look at (csrss, dwm, winlogon refuse even in the user's own session)
                        opened++;
                        if (maps == false) continue;
                        string path = null;
                        try { path = p.MainModule?.FileName; } catch { /* another user's process */ }
                        found.Add((p.Id, path ?? p.ProcessName));
                    }
                    catch { /* gone, or not ours to look at */ }
            if (opened == 0)
            {
                Log.Warn("Windows let the bridge look at no other program: the name of the program behind TIA Portal's Openness window is left out.");
                return null;
            }
            return found;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryInfo { public IntPtr Base, AllocationBase; public uint AllocationProtect; public IntPtr Size; public uint State, Protect, Type; }
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
        [DllImport("kernel32.dll")] static extern IntPtr VirtualQueryEx(IntPtr process, IntPtr address, out MemoryInfo info, IntPtr length);
        [DllImport("psapi.dll", CharSet = CharSet.Unicode)] static extern uint GetMappedFileNameW(IntPtr process, IntPtr address, StringBuilder name, uint size);

        /// <summary>
        /// Whether a process has a file mapped as an image whose name contains part (.NET Framework maps assemblies so: they are not
        /// in its module list); null when Windows does not let the bridge look. Opened with the right to query information only,
        /// never to read memory: VirtualQueryEx and GetMappedFileName need no more (VM, 2026-12-21).
        /// </summary>
        static bool? MapsFile(int pid, string part, Stopwatch clock)
        {
            var h = OpenProcess(0x0400, false, pid);      // PROCESS_QUERY_INFORMATION
            if (h == IntPtr.Zero) return null;
            try
            {
                long at = 0;
                var name = new StringBuilder(1024);
                while (VirtualQueryEx(h, new IntPtr(at), out var m, new IntPtr(Marshal.SizeOf(typeof(MemoryInfo)))) != IntPtr.Zero)
                {
                    if (m.Type == 0x1000000 && m.Base == m.AllocationBase)          // MEM_IMAGE, its first region
                    {
                        name.Length = 0;
                        if (GetMappedFileNameW(h, m.Base, name, (uint)name.Capacity) > 0 && name.ToString().IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                    }
                    var next = m.Base.ToInt64() + m.Size.ToInt64();
                    if (next <= at || clock.Elapsed > ScanBudget) break;
                    at = next;
                }
                return false;
            }
            finally { CloseHandle(h); }
        }

        /// <summary>"probably C:\...\x.exe (process 1234): ..." for the programs using Openness that TIA Portal's list does not name; null if none is found.</summary>
        internal static string WhoAsks()
        {
            // the same look for a while: Hint runs on every progress message and status call while the window is open
            var by = (OpennessClients, OnTheList);
            if (lastAnswer is var last && last.HasValue && Equals(last.Value.by, by) && DateTime.UtcNow - last.Value.at < ScanReuse)
                return last.Value.answer;
            var answer = Asking();
            lastAnswer = (by, DateTime.UtcNow, answer);
            return answer;
        }

        static string Asking()
        {
            List<(int pid, string path)> clients;
            try { clients = OpennessClients(); } catch { return null; }
            if (clients == null) return null;       // the look was refused or too slow: no name rather than a wrong one
            var asking = clients.Where(c => !OnTheList(c.path)).ToList();
            // V20, 2026-12-21: the program that asked had stopped, and TIA Portal kept its window open
            if (clients.Count == 0)
                return "No other program of this Windows user uses Openness now: the program that asked has probably ended (or runs as another " +
                       "user or as administrator), and TIA Portal keeps its window " +
                       "open until someone answers it. No (or the window's X) closes it.";
            if (asking.Count == 0) return null;
            string One((int pid, string path) c) => c.path + " (process " + c.pid + ")";
            return asking.Count == 1
                ? "The program asking is probably " + One(asking[0]) + ": it uses Openness now and TIA Portal's list does not name it."
                : "The program asking is probably one of these, which use Openness now and are not on TIA Portal's list: " + string.Join("; ", asking.Select(One)) + ".";
        }

        /// <summary>
        /// TIA Portal's message window instead of an opened project, e.g. 'Open project (4600:000103)' ("The project is protected.
        /// You are not authorized to open the project in write mode."), seen on V20 (2026-12-07) after its own Log on was
        /// cancelled; it opens nothing then. Null if none of these processes shows one.
        /// </summary>
        public static string OpenProjectMessage(ICollection<int> pids)
        {
            try
            {
                return OpenWindows()?.Where(w => (pids == null || pids.Count == 0 || pids.Contains(w.pid)) &&
                                                 (w.title ?? "").StartsWith("Open project (", StringComparison.OrdinalIgnoreCase))
                                     .Select(w => w.title).FirstOrDefault();
            }
            catch { return null; }
        }

        /// <summary>
        /// Whether TIA Portal's main window is disabled: it is busy (V20: disabled while 'Opening project...' runs and while a
        /// dialog is open, enabled again when it is idle). Tests replace it.
        /// </summary>
        public static Func<int, bool> MainWindowDisabled { get; set; } = pid =>
        {
            try
            {
                var window = Process.GetProcessById(pid).MainWindowHandle;
                return window != IntPtr.Zero && !IsWindowEnabled(window);
            }
            catch { return false; }
        };

        internal static bool IsAccessWindow(string title) => title.StartsWith("Openness access", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A visible TIA Portal window that waits for an answer: the 'Openness access' window, or a titled window whose owner is
        /// disabled (a modal dialog). Progress windows are not: on V20 (2026-12-06; a whole-PLC compile, switching projects,
        /// starting TIA Portal with a project) 'InvisibleProgressHelperForm' and 'Opening project...' are owned by a hidden
        /// helper window that stays enabled, while TIA Portal's main window is disabled.
        /// </summary>
        /// <param name="ownerEnabled">null: the window has no owner.</param>
        internal static bool WaitsForAnswer(string title, bool? ownerEnabled, bool enabled) =>
            IsAccessWindow(title ?? "") || ownerEnabled == false && enabled && (title ?? "").Trim().Length > 0;

        /// <summary>When a call takes long and no such window is seen: what may still be holding it.</summary>
        public const string MaybeDialog = "If it stays busy for minutes, a window in TIA Portal waiting for an answer may be holding it; " +
                                          "tia_status names such a window when it sees one.";

        /// <summary>Openness' error when nobody allowed access in time.</summary>
        public static bool IsTimeout(Exception e) =>
            e != null && (e.GetType().Name == "EngineeringSecurityException" || IsRefused(e) || IsNotInGroup(e) ||
                          e.Message.IndexOf("Security error", StringComparison.OrdinalIgnoreCase) >= 0 &&
                          e.Message.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>For a user who is not in the Openness group: adding needs an administrator (reviewer, 2026-12-07).</summary>
        public const string NotInGroup = "The Windows user is not in the 'Siemens TIA Openness' group, which TIA Portal requires. Adding it needs " +
            "administrator rights: the bridge setup's 'Fix' button asks Windows for an administrator's password; without one, ask your " +
            "administrator to add the user (Computer Management > Local Users and Groups > Groups). Then log off from Windows and on again.";

        /// <summary>Whether the Windows user is in the Openness group; null when it cannot be told. Tests replace it: the answer
        /// depends on the machine (GitHub's Windows runner is in no such group, the VM's user is).</summary>
        internal static Func<bool?> InOpennessGroup = InOpennessGroupOfWindowsUser;

        static bool? InOpennessGroupOfWindowsUser()
        {
            if (!OpennessLocator.IsWindows) return null;
            try { return new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole("Siemens TIA Openness"); }
            catch { return null; }
        }

        public static UserError TimeoutError(int? processId, Exception e)
        {
            if (IsNotInGroup(e)) return TimeoutError(processId, e, false);   // Openness says so itself: no need to ask Windows
            if (!IsRefused(e)) return TimeoutError(processId, e, InOpennessGroup());
            LastRefusal = RefusedText(processId, e);
            return new UserError(LastRefusal);
        }

        /// <summary>
        /// Someone answered TIA Portal's Openness access window with No or closed it with its X: Openness then refuses at once with
        /// "This process is not permitted to connect to TIA-Portal" (V20, 2026-12-10). Not "nobody answered in time".
        /// </summary>
        public static bool IsRefused(Exception e) =>
            e != null && e.Message.IndexOf("not permitted to connect", StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>
        /// Openness' own words for a Windows user outside the group, V20 and V21 (their Opns.Mapper resources, 2026-12-10): "Owner
        /// '{0}' of this process is not member of the windows group '{1}'", or the group missing: "Can't resolve windows group".
        /// A different text from a refusal in the access window, so the two are not mixed up.
        /// </summary>
        public static bool IsNotInGroup(Exception e) =>
            e != null && (e.Message.IndexOf("not member of the windows group", StringComparison.OrdinalIgnoreCase) >= 0 ||
                          e.Message.IndexOf("resolve windows group", StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>The last refusal, for tia_status and the app until an attach succeeds; null when there was none.</summary>
        public static string LastRefusal { get; set; }

        internal static string RefusedText(int? processId, Exception e) =>
            "TIA Portal" + (processId.HasValue ? " (process " + processId + ")" : "") + " refused access: someone answered its 'Openness access' " +
            "window with No or closed it (Openness: " + Regex.Replace(e.Message, @"\s+", " ").Trim() + "). Nothing was changed in TIA Portal. To be asked " +
            "again, restart the bridge (restart Claude Desktop: right-click its tray icon > Quit, then start it again; type /mcp in Claude Code; " +
            "or close and reopen the TIA MCP Bridge app), connect again, and click Yes in TIA Portal's window.";

        /// <summary>
        /// Openness refuses a user outside the group with the same security exception as an unanswered prompt: then the group is
        /// named, not a window nobody will find.
        /// </summary>
        internal static UserError TimeoutError(int? processId, Exception e, bool? inOpennessGroup) =>
            inOpennessGroup == false
            ? new UserError("TIA Portal" + (processId.HasValue ? " (process " + processId + ")" : "") + " refused access (Openness: " + e.Message.Trim() + "). " + "Nothing was changed in TIA Portal. " + NotInGroup)
            : new UserError("TIA Portal" + (processId.HasValue ? " (process " + processId + ")" : "") + " did not allow access: its 'Openness access' window " +
                          "asks whether TiaMcpBridge may work with TIA Portal, and nobody answered it in time (Openness: " + e.Message.Trim() + "). " + "Nothing was changed in TIA Portal. " +
                          "Ask the user to look for that window in TIA Portal (it may be behind other windows): " + HowToAnswer + ". After Yes, call tia_connect again. " +
                          "After the bridge is rebuilt or updated, TIA Portal asks again.");

        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        delegate bool EnumProc(IntPtr window, IntPtr param);
        const uint GW_OWNER = 4;

        /// <summary>
        /// The 'Openness access' window, and any other dialog TIA Portal waits on: seen on V20 (2026-12-06), the access window
        /// is a visible window owned by TIA Portal's main window, and the main window is disabled while it is open, as with
        /// every modal dialog (licence, safety password, "project was changed", upgrade questions).
        /// </summary>
        static List<(int pid, string title)> FindWindows()
        {
            var result = new List<(int, string)>();
            HashSet<int> portals;
            try { portals = new HashSet<int>(Process.GetProcessesByName("Siemens.Automation.Portal").Select(p => p.Id)); }
            catch { return result; }
            if (portals.Count == 0) return result;
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out var pid);
                if (portals.Contains((int)pid) && IsWindowVisible(window))
                {
                    var text = new StringBuilder(256);
                    GetWindowText(window, text, text.Capacity);
                    var title = text.ToString();
                    var owner = GetWindow(window, GW_OWNER);
                    bool? ownerEnabled = owner == IntPtr.Zero ? (bool?)null : IsWindowEnabled(owner);
                    if (WaitsForAnswer(title, ownerEnabled, IsWindowEnabled(window))) result.Add(((int)pid, title.Trim()));
                }
                return true;
            }, IntPtr.Zero);
            return result;
        }
    }
}
