using System;
using System.Linq;
using System.Reflection;

namespace TiaMcpBridge
{
    /// <summary>The version as people see it: "0.15.0-rc.1", so that a release candidate is not taken for the final 0.15.0;
    /// "0.14.2+b1c678b" for a build of main, so that it is not taken for the release 0.14.2.</summary>
    internal static class BridgeVersion
    {
        public static string Text { get; } = Shown(
            typeof(BridgeVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            typeof(BridgeVersion).Assembly.GetName().Version.ToString(3),
            typeof(BridgeVersion).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Any(a => a.Key == "ReleaseBuild"));

        /// <summary>The build adds "+commit" to the version: left out for a release, shortened for any other build.</summary>
        internal static string Shown(string informational, string number, bool release)
        {
            var parts = (informational ?? "").Split(new[] { '+' }, 2);
            var text = parts[0].Trim();
            if (text.Length == 0) text = number;
            return release || parts.Length < 2 || parts[1].Length == 0 ? text : text + "+" + parts[1].Substring(0, Math.Min(7, parts[1].Length));
        }
    }
}
