using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace TiaMcpBridge.Tia
{
    internal sealed class OpennessInstall
    {
        public int Major { get; set; }
        public string DllPath { get; set; }
        public string Source { get; set; }
        public string Label => Major > 0 ? "TIA Portal V" + Major + " Openness" : "Openness (" + DllPath + ")";
    }

    internal sealed class RunningPortal
    {
        public int ProcessId { get; set; }
        public int? Major { get; set; }
        public string ExePath { get; set; }
    }

    /// <summary>
    /// Finds the Openness API of every installed TIA Portal version: Siemens.Engineering.dll up to V20, from V21 on
    /// Siemens.Engineering.Base.dll with the rest of the API in assemblies next to it (OpennessRuntime loads those).
    /// </summary>
    internal static class OpennessLocator
    {
        public const int MinimumMajor = 17;
        public const string BaseDll = "Siemens.Engineering.Base.dll";

        public static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        /// <summary>Tests only: the installs to report instead of looking in the registry and Program Files.</summary>
        internal static Func<List<OpennessInstall>> Installs { get; set; }

        /// <summary>Tests only: says why the installed TIA Portals must not be looked up (null: look them up).</summary>
        internal static Func<string> RefuseLookup { get; set; }

        /// <summary>All installed Openness versions from V17 on, one per version, newest first.</summary>
        public static List<OpennessInstall> Discover()
        {
            var found = new List<OpennessInstall>();
            if (Installs != null) found.AddRange(Installs());   // tests: filtered and sorted like the real ones below
            else if (RefuseLookup?.Invoke() is string refusal) throw new InvalidOperationException(refusal);
            else if (IsWindows)
            {
                FromRegistry(found);
                FromProgramFiles(found);
            }
            return found
                .Where(i => i.Major >= MinimumMajor)
                .GroupBy(i => i.Major)
                .Select(g => g.First()) // registry entries were added first and win
                .OrderByDescending(i => i.Major)
                .ToList();
        }

        /// <summary>
        /// Siemens documents HKLM\SOFTWARE\Siemens\Automation\Openness\&lt;version&gt;\PublicAPI\&lt;assembly version&gt;
        /// with a value "Siemens.Engineering" holding the full path of the DLL.
        /// </summary>
        static void FromRegistry(List<OpennessInstall> found)
        {
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var root = hklm.OpenSubKey(@"SOFTWARE\Siemens\Automation\Openness"))
                {
                    if (root == null) return;
                    foreach (var versionKey in root.GetSubKeyNames())
                    {
                        var major = ParseMajor(versionKey);
                        if (major == null) continue;
                        using (var api = root.OpenSubKey(versionKey + @"\PublicAPI"))
                        {
                            if (api == null) continue;
                            foreach (var asmVersion in api.GetSubKeyNames().OrderByDescending(ParseVersion))
                            {
                                using (var k = api.OpenSubKey(asmVersion))
                                using (var net48 = k?.OpenSubKey("net48"))
                                {
                                    // V21 splits Openness into Siemens.Engineering.Base/.Step7/.Safety/...: its key 21.0.0.0 has
                                    // no "Siemens.Engineering" value, only net48\Siemens.Engineering.Base (seen in the VM)
                                    var path = k?.GetValue("Siemens.Engineering") as string;
                                    if (string.IsNullOrEmpty(path)) path = net48?.GetValue("Siemens.Engineering.Base") as string;
                                    if (!string.IsNullOrEmpty(path) && File.Exists(path))
                                    {
                                        found.Add(new OpennessInstall { Major = major.Value, DllPath = path, Source = "registry" });
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Log.Warn("Could not read the Openness registry keys: " + e.Message);
            }
        }

        /// <summary>
        /// Fallback: C:\Program Files\Siemens\Automation\Portal V*\PublicAPI\**\Siemens.Engineering.dll (V21 and later:
        /// Siemens.Engineering.Base.dll). Tests pass their own roots.
        /// </summary>
        internal static void FromProgramFiles(List<OpennessInstall> found, IEnumerable<string> programFiles = null)
        {
            var roots = (programFiles ?? new[]
                {
                    Environment.GetEnvironmentVariable("ProgramW6432"),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                })
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var root in roots)
            {
                var automation = Path.Combine(root, "Siemens", "Automation");
                if (!Directory.Exists(automation)) continue;
                foreach (var portalDir in SafeDirs(automation, "Portal V*"))
                {
                    var m = Regex.Match(Path.GetFileName(portalDir), @"^Portal V(\d+)", RegexOptions.IgnoreCase);
                    if (!m.Success) continue;
                    var major = int.Parse(m.Groups[1].Value);
                    var publicApi = Path.Combine(portalDir, "PublicAPI");
                    if (!Directory.Exists(publicApi)) continue;

                    string[] candidates;
                    try
                    {
                        candidates = Directory.GetFiles(publicApi, "Siemens.Engineering.dll", SearchOption.AllDirectories);
                        if (candidates.Length == 0)   // V21 and later: Siemens.Engineering.Base.dll (+ .Step7, .Safety, ...)
                            candidates = Directory.GetFiles(publicApi, BaseDll, SearchOption.AllDirectories);
                    }
                    catch { continue; }

                    var best = candidates.OrderByDescending(p => ScoreCandidate(p, major)).FirstOrDefault();
                    if (best != null && ScoreCandidate(best, major) > -5)
                        found.Add(new OpennessInstall { Major = major, DllPath = best, Source = "file scan" });
                }
            }
        }

        static int ScoreCandidate(string path, int major)
        {
            var p = path.Replace('/', '\\').ToLowerInvariant();
            var score = 0;
            if (p.Contains("\\v" + major + "\\")) score += 2;
            if (p.Contains("net48") || p.Contains("net4")) score += 1;
            // Openness is used from .NET Framework here; skip .NET Standard / .NET (Core) flavours if a version ships them.
            if (p.Contains("netstandard") || p.Contains("netcore") || Regex.IsMatch(p, @"\\net[5-9]")) score -= 10;
            return score;
        }

        /// <summary>TIA Portal processes currently running and the version of each.</summary>
        /// <summary>
        /// Siemens.Automation.Portal.exe of a TIA Portal version: next to the Openness DLL's install
        /// (...\Portal V20\PublicAPI\V20\Siemens.Engineering.dll -> ...\Portal V20\Bin\Siemens.Automation.Portal.exe),
        /// a running instance of that version, or the default install folder. Null when not found.
        /// </summary>
        public static string PortalExe(OpennessInstall install)
        {
            const string exe = "Siemens.Automation.Portal.exe";
            try
            {
                for (var dir = Path.GetDirectoryName(install?.DllPath ?? ""); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
                {
                    var candidate = Path.Combine(dir, "Bin", exe);
                    if (File.Exists(candidate)) return candidate;
                }
                var major = install?.Major ?? 0;
                var running = RunningPortals().FirstOrDefault(r => r.Major == major && File.Exists(r.ExePath ?? ""));
                if (running != null) return running.ExePath;
                if (major > 0)
                    foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"C:\Program Files" })
                    {
                        var candidate = Path.Combine(root, "Siemens", "Automation", "Portal V" + major, "Bin", exe);
                        if (File.Exists(candidate)) return candidate;
                    }
            }
            catch (Exception e) { Log.Warn("Looking for " + exe + ": " + e.Message); }
            return null;
        }

        /// <summary>
        /// The parent process id, or null when it cannot be read. Tests replace it.
        /// </summary>
        public static Func<int, int?> ParentProcessId { get; set; } = ReadParentProcessId;

        /// <summary>
        /// TIA Portal (V20 seen) starts a second Siemens.Automation.Portal.exe of its own about 40 s after it starts:
        /// "-Name=SearchReplaceBackgroundProcess ... -processId=&lt;parent&gt;", without a window, which Openness does not list.
        /// Such a helper is a child of another TIA Portal process; it is left out wherever running TIA Portals are shown.
        /// </summary>
        internal static List<int> WithoutHelpers(IEnumerable<int> portalIds)
        {
            var ids = portalIds.ToList();
            var all = new HashSet<int>(ids);
            return ids.Where(id => !(ParentProcessId(id) is int parent && parent != id && all.Contains(parent) && !StartedAfter(parent, id))).ToList();
        }

        /// <summary>
        /// Windows reuses process ids: seen in the VM (2026-12-06), V20's TIA Portal (started 00:54) had as "parent" the id of
        /// a process long gone, which V21's helper got at 01:50, so V20 was taken for a helper and hidden. A real parent
        /// starts before its child.
        /// </summary>
        static bool StartedAfter(int parent, int child) =>
            StartTime(parent) is DateTime p && StartTime(child) is DateTime c && p > c;

        /// <summary>When a process started, or null when it cannot be read. Tests replace it.</summary>
        public static Func<int, DateTime?> StartTime { get; set; } = ReadStartTime;

        static DateTime? ReadStartTime(int pid)
        {
            try { using (var p = Process.GetProcessById(pid)) return p.StartTime; }
            catch { return null; }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessBasicInformation
        {
            public IntPtr ExitStatus, PebBaseAddress, AffinityMask, BasePriority, UniqueProcessId, InheritedFromUniqueProcessId;
        }

        [DllImport("ntdll.dll")]
        static extern int NtQueryInformationProcess(IntPtr process, int infoClass, ref ProcessBasicInformation info, int size, out int returned);

        static int? ReadParentProcessId(int pid)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    var info = new ProcessBasicInformation();
                    if (NtQueryInformationProcess(p.Handle, 0, ref info, Marshal.SizeOf(info), out _) != 0) return null;
                    return info.InheritedFromUniqueProcessId.ToInt32();
                }
            }
            catch { return null; }
        }

        /// <summary>Tests only: the TIA Portals to report as running instead of looking at this PC's processes.</summary>
        internal static Func<List<RunningPortal>> Running { get; set; }

        public static List<RunningPortal> RunningPortals()
        {
            if (Running != null) return Running();
            var result = new List<RunningPortal>();
            Process[] processes;
            try { processes = Process.GetProcessesByName("Siemens.Automation.Portal"); }
            catch { return result; }

            var keep = new HashSet<int>(WithoutHelpers(processes.Select(p => p.Id)));
            foreach (var p in processes)
            {
                if (!keep.Contains(p.Id)) { p.Dispose(); continue; }
                var entry = new RunningPortal { ProcessId = p.Id };
                try
                {
                    entry.ExePath = p.MainModule?.FileName;
                    var m = Regex.Match(entry.ExePath ?? "", @"Portal V(\d+)", RegexOptions.IgnoreCase);
                    if (m.Success) entry.Major = int.Parse(m.Groups[1].Value);
                    else if (p.MainModule?.FileVersionInfo.FileMajorPart > 0) entry.Major = p.MainModule.FileVersionInfo.FileMajorPart;
                }
                catch { /* access denied: version unknown */ }
                result.Add(entry);
                p.Dispose();
            }
            return result;
        }

        public static int? ParseMajor(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var m = Regex.Match(text, @"(\d+)");
            return m.Success ? int.Parse(m.Groups[1].Value) : (int?)null;
        }

        static Version ParseVersion(string s) => Version.TryParse(s, out var v) ? v : new Version(0, 0);

        static IEnumerable<string> SafeDirs(string path, string pattern)
        {
            try { return Directory.GetDirectories(path, pattern); }
            catch { return Enumerable.Empty<string>(); }
        }
    }
}
