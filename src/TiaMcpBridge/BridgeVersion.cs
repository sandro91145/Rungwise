using System.Reflection;

namespace TiaMcpBridge
{
    /// <summary>The version as people see it: "0.15.0-rc.1", so that a release candidate is not taken for the final 0.15.0.</summary>
    internal static class BridgeVersion
    {
        public static string Text { get; } = Shown(
            typeof(BridgeVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            typeof(BridgeVersion).Assembly.GetName().Version.ToString(3));

        /// <summary>The build adds "+commit" to the version; that part is left out.</summary>
        internal static string Shown(string informational, string number)
        {
            var text = (informational ?? "").Split('+')[0].Trim();
            return text.Length == 0 ? number : text;
        }
    }
}
