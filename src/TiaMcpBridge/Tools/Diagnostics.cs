using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.Tools
{
    internal static class Diagnostics
    {
        /// <summary>
        /// When Openness is loaded, the TIA Portals of its version it does not offer are left out (helpers); those of another version
        /// stay, marked not attachable (V20 and V21 running, 2026-12-10: the V20 one vanished from the list once V21 was loaded).
        /// </summary>
        /// <summary>The connection; a TIA Portal that is not among Windows' running ones any more is let go first (it said "attached to" a killed one).</summary>
        static string Connection(TiaSession session, List<RunningPortal> running)
        {
            if (session?.AttachedTo is int id && !running.Any(r => r.ProcessId == id)) _ = session.IsConnected;
            return session?.ConnectionDescription;
        }

        static List<RunningPortal> Attachable(TiaSession session, List<RunningPortal> running)
        {
            if (session == null || OpennessRuntime.Loaded == null) return running;
            try
            {
                var ids = new HashSet<int>(session.GetProcesses().Select(p => Convert.ToInt32(Late.Get(p, "Id"))));
                var loaded = OpennessRuntime.Loaded.Major;
                return running.Where(r => ids.Contains(r.ProcessId) || (loaded > 0 && r.Major.HasValue && r.Major != loaded)).ToList();
            }
            catch { return running; }
        }

        public static Dictionary<string, object> Report(TiaSession session)
        {
            var problems = new List<string>();
            var installs = OpennessLocator.Discover();
            var running = OpennessLocator.RunningPortals();
            var chosen = OpennessRuntime.Preview(out var reason);
            var inGroup = OpennessPrompt.InOpennessGroup();

            if (!OpennessLocator.IsWindows) problems.Add("Not running on Windows: TIA Portal Openness only works on Windows.");
            if (!Environment.Is64BitProcess) problems.Add("The bridge runs as a 32-bit process; Openness needs 64-bit.");
            if (installs.Count == 0 && string.IsNullOrEmpty(OpennessRuntime.ConfiguredDll))
                problems.Add("No TIA Portal Openness V17+ found. Install TIA Portal with the 'TIA Openness' option.");
            var updated = SelfUpdate.Replaced();
            if (updated != null) problems.Add(updated);
            if (inGroup == false)
                problems.Add(OpennessPrompt.NotInGroup);
            if (chosen != null && chosen.Major > 0 && running.Any(r => r.Major.HasValue && r.Major != chosen.Major))
                problems.Add("A TIA Portal of another version is running; the bridge can only attach to V" + chosen.Major + ". To switch: " +
                             OpennessRuntime.HowToSwitch(running.Where(r => r.Major.HasValue && r.Major != chosen.Major).Select(r => r.Major).FirstOrDefault()) + ".");

            var projects = new Dictionary<int, string>();
            try
            {
                if (session != null && OpennessRuntime.Loaded != null)
                    foreach (var p in session.GetProcesses())
                        if (Late.TryGet(p, "Id") is int id)
                            projects[id] = (Late.TryGet(p, "ProjectPath") as System.IO.FileInfo)?.FullName ?? Late.Str(p, "ProjectPath");
            }
            catch { /* only extra information */ }

            var report = new Dictionary<string, object>
            {
                ["bridge_version"] = BridgeVersion.Text,
                ["runtime"] = RuntimeInformation.FrameworkDescription + (Environment.Is64BitProcess ? " (64-bit)" : " (32-bit)"),
                ["in_openness_group"] = inGroup,
                ["updated_while_running"] = updated != null,
                ["installed_versions"] = installs.Select(i => new Dictionary<string, object>
                {
                    ["version"] = "V" + i.Major,
                    ["dll"] = i.DllPath,
                    ["found_by"] = i.Source,
                }).ToList(),
                ["running_tia_portals"] = Attachable(session, running).Select(r =>
                {
                    var row = new Dictionary<string, object> { ["process_id"] = r.ProcessId, ["version"] = r.Major.HasValue ? "V" + r.Major : null };
                    if (chosen != null && chosen.Major > 0 && r.Major.HasValue && r.Major != chosen.Major)
                        row["attachable"] = "no: the bridge uses V" + chosen.Major + " Openness (see problems for how to switch)";
                    // the project open there (so a copy can be told from the original without attaching)
                    if (projects.TryGetValue(r.ProcessId, out var path) && !string.IsNullOrEmpty(path))
                    {
                        row["project"] = path;
                        try
                        {
                            var file = new System.IO.FileInfo(path);
                            if (file.Exists) { row["file_saved"] = file.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"); row["file_created"] = file.CreationTime.ToString("yyyy-MM-dd HH:mm:ss"); }
                        }
                        catch { /* no file information */ }
                    }
                    return row;
                }).ToList(),
                ["openness_in_use"] = chosen == null ? null : new Dictionary<string, object>
                {
                    ["version"] = chosen.Label,
                    ["dll"] = chosen.DllPath,
                    ["loaded"] = OpennessRuntime.Loaded != null,
                    ["reason"] = reason,
                },
                ["connection"] = Connection(session, running),
            };
            // a TIA Portal window waiting for an answer (access, log on, licence, ...): named here too, not only while a call is
            // busy (V20, 2026-12-07: TIA Portal's own 'Log on' was open and tia_status did not say so)
            var waiting = OpennessPrompt.Hint();
            if (waiting != null) report["action_needed"] = waiting;
            var exports = Offline.OfflineExports.Opened();
            if (exports.Count > 0)
            {
                report["offline_exports"] = exports;
                report["offline_note"] = "Also open offline: export folders, read by the offline_ tools from the exported files. The tia_ tools " +
                                         "read the project open in TIA Portal. Each answer says which one it comes from (answer_from).";
            }
            if (waiting == null && OpennessPrompt.LastRefusal != null && !(session?.IsConnected ?? false))
                report["action_needed"] = OpennessPrompt.LastRefusal;   // No or the X in TIA Portal's access window: until an attach succeeds

            if (session != null && session.IsConnected)
            {
                try
                {
                    var project = session.CurrentProjectOrNull();
                    report["project"] = session.DescribeProject(project);
                    if (OpennessSpeed.Measure(project) is double now)
                        report["tia_portal_speed"] = new Dictionary<string, object>
                        {
                            ["now_ms"] = now,
                            ["when_opened_ms"] = session.SpeedAtOpen,
                            ["what"] = "Time per read of the project's name, always the same small read: about 0.3 to 0.5 ms with V20 and V21 on an idle test PC, 2 to 4 times that with the PC busy. Much more than on another day (bridge.log has a line per opened project): TIA Portal or the PC is slow, not the bridge.",
                        };
                }
                catch (Exception e) { report["project_error"] = Offline.PlainWords.Said(e); }
            }
            if (chosen == null && reason != null) problems.Add(reason);
            // the types looked up by name (V21 split the API): checked by --check, and by tia_status once the API is loaded anyway
            if (chosen != null && (session == null || OpennessRuntime.Loaded != null))
            {
                try
                {
                    var missing = OpennessNames.Missing();
                    if (report["openness_in_use"] is Dictionary<string, object> used)
                        used["api_names"] = missing.Count == 0 ? "all " + OpennessNames.All.Length + " found" : "missing: " + string.Join(", ", missing);
                    if (missing.Count > 0)
                        problems.Add((OpennessRuntime.Loaded?.Label ?? chosen.Label) + " lacks " + string.Join(", ", missing) + ": the tools that need them do not work with this version.");
                }
                catch (Exception e) { problems.Add("The Openness API could not be checked: " + Offline.PlainWords.Said(e)); }
            }
            // what keeps Claude from changing TIA Portal, and why (reviewer, 2026-12-07: a host that leaves the extension's
            // placeholders unfilled starts the bridge read-only with review on; the user must see why)
            report["read_only"] = Switches.ReadOnly;
            if (Switches.ReadOnly) report["read_only_because"] = Switches.ReadOnlyBecause;
            var review = Tia.Staging.ReviewMode;
            report["review_mode"] = review;
            if (review)
            {
                var variable = Environment.GetEnvironmentVariable("TIA_MCP_REVIEW");
                report["review_mode_because"] = Tia.Staging.ReviewModeFromSetting
                    ? Switches.UnclearVariable("TIA_MCP_REVIEW") ?? "TIA_MCP_REVIEW='" + variable?.Trim() + "' (in Claude Desktop: the TIA Portal extension's review setting)"
                    : "the 'Review first' switch in the TIA MCP Bridge app";
                // both on: read-only wins, said once here (reviewer, 2026-12-10)
                if (Switches.ReadOnly)
                    report["review_mode_effect"] = "none while the bridge is read-only: no tool that changes the project is offered, so nothing is " +
                                                   "staged, and pending changes are not applied (by Claude, the app or the dashboard)";
            }
            foreach (var name in new[] { "TIA_MCP_READ_ONLY", "TIA_MCP_REVIEW" })
            {
                var unclear = Switches.UnclearVariable(name);
                if (unclear != null) problems.Add(unclear);
            }
            report["problems"] = problems;
            return report;
        }

    }
}
