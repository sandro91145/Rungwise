using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// What a failed write did to the project, said in the same words by the tools, the app and the dashboard (reviewer,
    /// 2026-12-14): "Nothing was changed." only when TIA Portal was asked to change nothing, else what to check. One watch per
    /// tool call, or per Apply / Restore in the app; it stays readable on its thread after it ended, until the next one starts.
    /// </summary>
    internal static class WhatChanged
    {
        sealed class State
        {
            public bool Changing, Staged;
            /// <summary>Blocks compiled only because TIA Portal exports no uncompiled block: their code is as it was.</summary>
            public readonly List<string> CompiledToRead = new List<string>();
            /// <summary>Such a compile moved the block's change time, or that could not be read: it may have updated the block.</summary>
            public bool CompileMayHaveUpdated;
            /// <summary>The objects the change log names in this call, and whether each changed: null until it is known.</summary>
            public readonly List<KeyValuePair<string, bool?>> Objects = new List<KeyValuePair<string, bool?>>();
        }

        [ThreadStatic] static bool active;
        [ThreadStatic] static State state;

        /// <summary>The state an exception left its watch with: the app shows it on another thread.</summary>
        static readonly ConditionalWeakTable<Exception, State> Kept = new ConditionalWeakTable<Exception, State>();

        /// <summary>
        /// Openness methods known to leave the project as it is. Every other method counts as a change, also one nobody listed:
        /// a forgotten method then makes a refusal too careful, never wrong.
        /// </summary>
        static readonly HashSet<string> LeavesProject = new HashSet<string>(StringComparer.Ordinal)
        {
            "CanPlugNew", "CanPlugMove", "GetPlugLocations", "Find", "Export", "GetAttribute", "GetAttributes", "GetAttributeInfos", "GenerateSource", "GetService", "GetProcesses", "ToString",
            "Attach", "Open", "SetPassword",
        };

        /// <summary>Openness methods that change a project or its file. Only for the test that every method the bridge calls is on one of the lists.</summary>
        static readonly HashSet<string> ChangesProject = new HashSet<string>(StringComparer.Ordinal)
        {
            "PlugNew", "PlugMove", "SetAttribute", "ConnectToIoSystem", "DisconnectFromIoSystem", "ConnectToSubnet", "DisconnectFromSubnet", "ConnectToPort", "DisconnectFromPort", "Create", "CreateWithItem", "CreateFromFile", "GenerateBlocksFromSource", "Import", "Delete", "OpenWithUpgrade", "Compile", "Save", "Close",
        };

        internal static bool IsListed(string method) => LeavesProject.Contains(method) || ChangesProject.Contains(method);

        // ------------------------------------------------------------- watching

        public static void Start() { active = true; state = new State(); }
        public static void Finish() => active = false;

        /// <summary>Watches until disposed; inside a tool call it is part of that call's watch.</summary>
        public static IDisposable Watch()
        {
            if (active) return new End(false);
            Start();
            return new End(true);
        }

        sealed class End : IDisposable
        {
            readonly bool own;
            public End(bool own) { this.own = own; }
            public void Dispose() { if (own) Finish(); }
        }

        /// <summary>TIA Portal is asked for this method now.</summary>
        public static void Asked(string method) { if (active && !LeavesProject.Contains(method ?? "")) state.Changing = true; }

        /// <summary>
        /// Compiles a block so that it can be read. Seen on V21 (2026-12-14): a call refused for a wrong parameter said "TIA Portal may
        /// have changed part of it", because the calling block had to be compiled before the bridge could read it. When the
        /// block's change time moved, the answer says the compile may have updated it. Seen on V20 (tools/CompileProbe, 2026-12-14): a compile
        /// that fails moves it and leaves the source alone, one that brings a call up to date with a changed interface looks the same.
        /// </summary>
        /// <param name="stamp">Reads when the block was last changed; null when that cannot be read.</param>
        public static void CompileToRead(string name, Action compile, Func<string> stamp)
        {
            var before = state?.Changing ?? false;
            var stampBefore = stamp();
            try { compile(); }
            finally
            {
                if (active)
                {
                    state.Changing = before;
                    if (stampBefore == null || stamp() != stampBefore) state.CompileMayHaveUpdated = true;
                    if (!state.CompiledToRead.Contains(name, StringComparer.OrdinalIgnoreCase)) state.CompiledToRead.Add(name);
                }
            }
        }

        public static void PropertySet() { if (active) state.Changing = true; }

        public static void ChangeStaged() { if (active) state.Staged = true; }

        /// <summary>From the change log: a write of this object started (null), changed it (true) or was seen not to have (false).</summary>
        public static void Object(string name, bool? changed)
        {
            if (!active || string.IsNullOrEmpty(name)) return;
            var i = state.Objects.FindIndex(o => string.Equals(o.Key, name, StringComparison.OrdinalIgnoreCase));
            // changed once stays changed, whatever a later step of the same call did to it
            if (i >= 0 && state.Objects[i].Value == true) return;
            var entry = new KeyValuePair<string, bool?>(name, changed);
            if (i >= 0) state.Objects[i] = entry; else state.Objects.Add(entry);
        }

        /// <summary>For an exception filter: the exception takes this watch's state along. Always false.</summary>
        public static bool Keep(Exception e)
        {
            if (state != null && !Kept.TryGetValue(e, out _)) Kept.Add(e, state);
            return false;
        }

        /// <summary>Tests: what is kept for this exception, to see that it goes away with it.</summary>
        internal static object KeptFor(Exception e) => Kept.TryGetValue(e, out var s) ? s : null;

        // ------------------------------------------------------------- saying it

        const string Claim = @"nothing (?:was|is|has been|were) (?:changed|written|staged|deleted|applied|restored|saved|touched|made|added|created|done)";

        static readonly Regex SaysIt = new Regex(
            Claim + @"|(was|were|is|are) (not|still) (changed|written|staged|applied|pending)|unchanged|not (been )?(changed|written|touched)|partly|" +
            @"may have (changed|been)|staged|left as (it|they) (was|were)", RegexOptions.IgnoreCase);

        /// <summary>The claim with what belongs to it: "Nothing was changed: " before a reason, " Nothing was changed in TIA Portal." after one.</summary>
        static readonly Regex ClaimPart = new Regex(Claim + @"(?: in TIA Portal)?(?:\s*[:.;]\s*|\s*$)", RegexOptions.IgnoreCase);

        internal static bool IsSaid(string message) => SaysIt.IsMatch(message ?? "");

        /// <summary>The exception's message (or the one given for it), saying whether the project changed.</summary>
        public static string Say(Exception e, string message = null)
        {
            message = (message ?? e?.Message ?? "").Trim();
            var s = e != null && Kept.TryGetValue(e, out var kept) ? kept : state ?? new State();
            if (e is UserError u && u.ProjectChecked) return message;
            if (s.Changing) return Join(WithoutClaim(message), AfterAChange(s));
            if (s.CompiledToRead.Count > 0)
            {
                var only = "TIA Portal compiled " + string.Join(", ", s.CompiledToRead.Select(n => "'" + n + "'")) + " so that " +
                           (s.CompiledToRead.Count == 1 ? "it" : "they") + " could be read";
                var one = s.CompiledToRead.Count == 1;
                message = Join(WithoutClaim(message),
                               s.CompileMayHaveUpdated ? only + ". That can have updated " + (one ? "its" : "their") + " calls to the blocks " + (one ? "it uses" : "they use") +
                                                         (s.Staged ? "" : "; the bridge itself changed nothing") + ". The app does not mark this: to see it, open " +
                                                         string.Join(", ", s.CompiledToRead.Select(n => "'" + n + "'")) + " in TIA Portal and look at the calls."
                               : s.Staged ? only + "." : only + "; nothing else was changed.");
                if (!s.Staged) return message;
            }
            // also when the failing step says "Nothing was changed": an earlier step of this call may wait for review
            if (s.Staged && message.IndexOf("staged", StringComparison.OrdinalIgnoreCase) < 0) return Join(WithoutClaim(message), "Part of it may be staged: tia_pending_changes lists what waits for review.");
            return IsSaid(message) ? message : Join(message, "Nothing was changed.");
        }

        static string AfterAChange(State s)
        {
            var maybe = s.Objects.Where(o => o.Value != false).Select(o => "'" + o.Key + "'").ToList();
            var not = s.Objects.Where(o => o.Value == false).Select(o => "'" + o.Key + "'").ToList();
            // every object this call wrote was looked at after the failure, and none of them changed
            if (maybe.Count == 0 && not.Count > 0)
                return string.Join(", ", not) + (not.Count == 1 ? " was" : " were") + " not changed (checked after the failure).";
            return "TIA Portal may have changed part of it before this stopped: check " + (maybe.Count > 0 ? string.Join(", ", maybe) : "the project") +
                   " in TIA Portal (the app marks changed blocks), and restore a backup if needed." +
                   (not.Count > 0 ? " Not changed: " + string.Join(", ", not) + "." : "");
        }

        /// <summary>A check in a later step may say "Nothing was changed: ..." although an earlier step of the same call changed something.</summary>
        static string WithoutClaim(string message)
        {
            var rest = ClaimPart.Replace(message, "").Trim();
            if (rest.Length == 0) return "";
            return rest == message ? message : char.ToUpperInvariant(rest[0]) + rest.Substring(1);
        }

        static string Join(string message, string end) =>
            message.Length == 0 ? end : message + (message.EndsWith(".") || message.EndsWith(".)") || message.EndsWith("!") || message.EndsWith("?") ? " " : ". ") + end;
    }
}
