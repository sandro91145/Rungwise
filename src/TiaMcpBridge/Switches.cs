using System;
using System.Linq;

namespace TiaMcpBridge
{
    /// <summary>
    /// The safety switches set from outside (TIA_MCP_READ_ONLY, TIA_MCP_REVIEW): what Claude Desktop puts there is a
    /// setting the user chose. A value that is neither on nor off (another spelling, a placeholder left unfilled) turns
    /// the switch on: these guards fail closed (reviewer, 2026-12-07), they never fall open by a typo.
    /// </summary>
    internal static class Switches
    {
        static readonly string[] OnValues = { "1", "true", "yes", "on" };
        static readonly string[] OffValues = { "0", "false", "no", "off" };
        static readonly System.Collections.Generic.HashSet<string> Warned = new System.Collections.Generic.HashSet<string>();

        public static bool On(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            var v = value.Trim();
            if (OnValues.Contains(v, StringComparer.OrdinalIgnoreCase)) return true;
            if (OffValues.Contains(v, StringComparer.OrdinalIgnoreCase)) return false;
            lock (Warned) if (!Warned.Add(name + "=" + value)) return true;   // review mode is read on every write: one line is enough
            Log.Warn(Unclear(value, name));
            return true;
        }

        /// <summary>
        /// Why a value counts as on although nobody chose on (null when it is clear): Claude Desktop passes "true"/"false",
        /// but a host that does not fill the extension's placeholders passes "${user_config.read_only}" itself
        /// (reviewer, 2026-12-07): the user must see why the bridge is read-only.
        /// </summary>
        public static string Unclear(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var v = value.Trim();
            if (OnValues.Contains(v, StringComparer.OrdinalIgnoreCase) || OffValues.Contains(v, StringComparer.OrdinalIgnoreCase)) return null;
            return name + "='" + value + "' is neither on (1, true, yes, on) nor off (0, false, no, off), so it counts as on" +
                   (v.StartsWith("${", StringComparison.Ordinal) ? " (the program that started the bridge did not fill in this setting)" : "") +
                   ". Set it to true or false: in Claude Desktop, the setting of the TIA Portal extension; elsewhere, the variable in the MCP configuration.";
        }

        /// <summary>The environment variable's value, explained when unclear (null when it is clear or not set).</summary>
        public static string UnclearVariable(string name) => Unclear(Environment.GetEnvironmentVariable(name), name);

        /// <summary>Set at start: whether this bridge runs read-only, and what turned it on (null when off).</summary>
        public static bool ReadOnly { get; set; }
        public static string ReadOnlyBecause { get; set; }

        /// <summary>Where the user switches read-only off. Every place: the refusal once named only the extension, also after --read-only.</summary>
        public const string HowToSwitchReadOnlyOff =
            "switch read-only mode off where it was switched on: in Claude Desktop under Settings > Extensions > TIA Portal, in the TIA MCP " +
            "Bridge app under Setup (gear icon) followed by Install / Update, or by removing --read-only from the MCP configuration. Then " +
            "restart Claude Desktop (tray icon > Quit, then start it again) or type /mcp in Claude Code";

        /// <summary>What turned read-only on, from --read-only and TIA_MCP_READ_ONLY (null when off).</summary>
        public static string ReadOnlyReason(bool flag, string variable)
        {
            if (flag) return "started with the option --read-only";
            if (!On(variable, "TIA_MCP_READ_ONLY")) return null;
            return Unclear(variable, "TIA_MCP_READ_ONLY") ?? "switched on in the TIA Portal extension's settings in Claude Desktop, or by TIA_MCP_READ_ONLY='" + variable.Trim() + "'";
        }
    }
}
