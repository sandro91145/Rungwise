using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Looks for TIA Portal's 'Openness access' window while the bridge attaches (Attach itself blocks until someone answers) and
    /// makes TIA Portal's button in the taskbar flash, once per window: the window opened behind Claude Desktop and nobody saw it
    /// (the owner's test, 2026-12-28, bug 125). It only flashes. It never brings the window to the front or gives it the focus, so
    /// that nobody answers a security question with an Enter meant for another program, and it never answers it.
    /// </summary>
    internal static class AccessWindow
    {
        /// <summary>The open access windows, each with the window that has the taskbar button. Tests replace it.</summary>
        internal static Func<List<(IntPtr window, IntPtr taskbar)>> Find = FindWindows;

        /// <summary>Starts (true) or ends (false) the flashing of a window's taskbar button. Tests replace it.</summary>
        internal static Action<IntPtr, bool> Flash = FlashTaskbar;

        /// <summary>The processes whose windows are looked at. A test puts its own process here.</summary>
        internal static Func<ICollection<int>> Portals = PortalProcesses;

        internal static TimeSpan Every = TimeSpan.FromMilliseconds(500);

        static volatile bool holding;
        /// <summary>An attach of this bridge is waiting and an access window is open.</summary>
        public static bool Holding => holding;

        static readonly object sync = new object();
        static readonly Dictionary<IntPtr, IntPtr> flashed = new Dictionary<IntPtr, IntPtr>();   // access window, window that flashes

        /// <summary>Looks until it is disposed. Put it around every Attach.</summary>
        public static IDisposable Watch() => new Watcher();

        static void Look()
        {
            try
            {
                var open = Find() ?? new List<(IntPtr, IntPtr)>();
                lock (sync)
                {
                    foreach (var gone in flashed.Keys.Where(w => !open.Any(o => o.window == w)).ToList())
                    {
                        var taskbar = flashed[gone];
                        flashed.Remove(gone);
                        Flash(taskbar, false);
                    }
                    foreach (var (window, taskbar) in open)
                    {
                        if (flashed.ContainsKey(window)) continue;
                        flashed[window] = taskbar;
                        Log.Info("TIA Portal shows its 'Openness access' window: its button in the taskbar flashes.");
                        Flash(taskbar, true);
                    }
                }
                holding = open.Count > 0;
            }
            catch (Exception e) { Log.Warn("Looking for TIA Portal's 'Openness access' window: " + e.Message); }
        }

        sealed class Watcher : IDisposable
        {
            readonly ManualResetEvent stop = new ManualResetEvent(false);
            readonly Thread thread;

            public Watcher()
            {
                holding = false;
                thread = new Thread(() => { do Look(); while (!stop.WaitOne(Every)); }) { IsBackground = true, Name = "Openness access window" };
                thread.Start();
            }

            public void Dispose()
            {
                stop.Set();
                if (thread.Join(TimeSpan.FromSeconds(2))) { Look(); stop.Dispose(); }   // the last look ends the flashing once the window is answered
                holding = false;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags; public uint Count; public uint Timeout; }
        [DllImport("user32.dll")] static extern bool FlashWindowEx(ref FlashInfo info);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback, IntPtr param);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int max);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint which);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        delegate bool EnumProc(IntPtr window, IntPtr param);
        const uint GW_OWNER = 4, FLASHW_STOP = 0, FLASHW_TRAY = 2;

        static ICollection<int> PortalProcesses()
        {
            var ids = new HashSet<int>();
            foreach (var p in Process.GetProcessesByName("Siemens.Automation.Portal")) using (p) ids.Add(p.Id);
            return ids;
        }

        /// <summary>The access window belongs to TIA Portal's main window (V20, 2026-12-06), and only that one has a taskbar button.</summary>
        internal static List<(IntPtr window, IntPtr taskbar)> FindWindows()
        {
            var found = new List<(IntPtr, IntPtr)>();
            if (!OpennessLocator.IsWindows) return found;
            var portals = Portals();
            if (portals.Count == 0) return found;
            EnumWindows((window, _) =>
            {
                GetWindowThreadProcessId(window, out var pid);
                if (!portals.Contains((int)pid) || !IsWindowVisible(window)) return true;
                var text = new StringBuilder(256);
                GetWindowText(window, text, text.Capacity);
                if (!OpennessPrompt.IsAccessWindow(text.ToString())) return true;
                // owner by owner: GetAncestor(GA_ROOTOWNER) stops at a dialog without the popup style, as .NET's are
                var taskbar = window;
                for (var owner = GetWindow(window, GW_OWNER); owner != IntPtr.Zero; owner = GetWindow(owner, GW_OWNER))
                    if (IsWindowVisible(owner)) taskbar = owner;
                found.Add((window, taskbar));
                return true;
            }, IntPtr.Zero);
            return found;
        }

        /// <summary>
        /// Ten flashes, then the button stays marked until the user goes there. Not "until it gets the focus" as in LogonDialog: the
        /// main window is disabled while its access window is open, so it would never get it.
        /// </summary>
        internal static void FlashTaskbar(IntPtr window, bool on)
        {
            if (!OpennessLocator.IsWindows) return;
            var info = new FlashInfo { Hwnd = window, Flags = on ? FLASHW_TRAY : FLASHW_STOP, Count = on ? 10u : 0u };
            info.Size = (uint)Marshal.SizeOf(typeof(FlashInfo));
            FlashWindowEx(ref info);
        }
    }
}
