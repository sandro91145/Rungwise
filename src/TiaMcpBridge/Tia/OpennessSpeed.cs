using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// How fast TIA Portal answers today (reviewer, 2026-12-20: the same calls took another time on another day): always the same small
    /// read, the open project's name, so a slow answer of a tool can be told apart from a slow TIA Portal or PC.
    /// </summary>
    internal static class OpennessSpeed
    {
        const int Reads = 20;
        const int EnoughMs = 1000;      // a very slow TIA Portal is not asked 20 times

        /// <summary>Milliseconds per read (the median), or null when it cannot be read. The first read is not counted: it looks up the property.</summary>
        internal static double? Measure(object project)
        {
            if (project == null) return null;
            try
            {
                Late.Get(project, "Name");
                var watch = Stopwatch.StartNew();
                var times = new List<double>();
                while (times.Count < Reads && watch.ElapsedMilliseconds < EnoughMs)
                {
                    var before = watch.Elapsed.TotalMilliseconds;
                    Late.Get(project, "Name");
                    times.Add(watch.Elapsed.TotalMilliseconds - before);
                }
                times.Sort();
                return Math.Round(times[times.Count / 2], 3);       // the middle one: V21 once averaged 5.6 ms while opening, against 0.35 ms idle
            }
            catch { return null; }      // only extra information
        }

        internal static string Text(double ms) => ms.ToString("0.###", CultureInfo.InvariantCulture) + " ms per read of the project's name";
    }
}
