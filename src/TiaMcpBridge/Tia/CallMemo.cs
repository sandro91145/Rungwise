using System;
using System.Collections.Generic;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Lookups remembered for the rest of one tool call (name lookups, all blocks with their numbers, the F-runtime groups),
    /// so the checks before a write walk the PLC once instead of once per check (seen on V20: staging one copy walked the
    /// 947 blocks five times, 6.4 s). Everything is forgotten as soon as the bridge calls an Openness method that may
    /// change the project (any but the known reads) or sets a property, and when the call ends; other threads (the app)
    /// never see it.
    /// </summary>
    internal static class CallMemo
    {
        [ThreadStatic] static bool active;
        [ThreadStatic] static Dictionary<string, object> store;

        /// <summary>Openness methods that only read; any other method call makes the memo forget.</summary>
        static readonly HashSet<string> Reads = new HashSet<string>(StringComparer.Ordinal)
        {
            "Find", "Export", "GetAttribute", "GetAttributes", "GetAttributeInfos", "GenerateSource", "GetService", "GetProcesses", "ToString",
        };

        public static void Start() { active = true; store = null; }

        public static void Finish() { active = false; store = null; }

        public static bool Active => active;

        /// <summary>The project may have changed: nothing remembered so far is used again.</summary>
        public static void Forget() => store = null;

        public static void Calling(string method)
        {
            if (store != null && !Reads.Contains(method ?? "")) store = null;
        }

        public static T Get<T>(string key, Func<T> read)
        {
            if (!active) return read();
            if (store != null && store.TryGetValue(key, out var kept)) return (T)kept;
            var value = read();
            (store ?? (store = new Dictionary<string, object>(StringComparer.Ordinal)))[key] = value;
            return value;
        }
    }
}
