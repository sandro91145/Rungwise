using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace TiaMcpBridge
{
    /// <summary>
    /// Time per phase of one tool call, for the log: code marks the end of a phase with <see cref="Mark"/>; when the call
    /// ends one line lists the phases ("phases of tia_copy_block: find 410 ms, safety 380 ms, ..."). Calls that mark
    /// nothing write nothing. Added to time the checks that run before every write (backlog, 2026-12-06).
    /// <see cref="Timed{T}"/> adds up the time of a step that runs many times or inside another phase (one block of a list, one
    /// Openness call of the safety check) without ending a phase: those sums follow on the same line ("in it: ...").
    /// </summary>
    internal static class Phases
    {
        sealed class Run
        {
            public string Tool;
            public readonly Stopwatch Watch = Stopwatch.StartNew();
            public long Last;
            public readonly List<string> Parts = new List<string>();
            public readonly Dictionary<string, (long ticks, int count)> Sums = new Dictionary<string, (long, int)>();
            public readonly List<string> SumOrder = new List<string>();
        }

        [ThreadStatic] static Run current;

        public static void Start(string tool) => current = new Run { Tool = tool };

        public static void Mark(string phase)
        {
            var run = current;
            if (run == null) return;
            var now = run.Watch.ElapsedMilliseconds;
            run.Parts.Add(phase + " " + (now - run.Last) + " ms");
            run.Last = now;
        }

        /// <summary>Runs <paramref name="step"/> and adds its time to the sum named <paramref name="name"/> of this call.</summary>
        public static T Timed<T>(string name, Func<T> step)
        {
            var run = current;
            if (run == null) return step();
            var start = Stopwatch.GetTimestamp();
            try { return step(); }
            finally
            {
                var ticks = Stopwatch.GetTimestamp() - start;
                if (!run.Sums.TryGetValue(name, out var sum)) run.SumOrder.Add(name);
                run.Sums[name] = (sum.ticks + ticks, sum.count + 1);
            }
        }

        public static void Timed(string name, Action step) => Timed(name, () => { step(); return 0; });

        /// <summary>The line Finish writes, or null (tests).</summary>
        internal static string Line()
        {
            var run = current;
            if (run == null || (run.Parts.Count == 0 && run.Sums.Count == 0)) return null;
            var line = "phases of " + run.Tool + ": " + string.Join(", ", run.Parts) + (run.Parts.Count > 0 ? ", " : "") +
                       "rest " + (run.Watch.ElapsedMilliseconds - run.Last) + " ms";
            if (run.Sums.Count > 0)
                line += "; in it: " + string.Join(", ", run.SumOrder.Select(n =>
                {
                    var (ticks, count) = run.Sums[n];
                    return n + " " + (ticks * 1000 / Stopwatch.Frequency) + " ms" + (count > 1 ? " (" + count + "×)" : "");
                }));
            return line;
        }

        public static void Finish()
        {
            var line = Line();
            current = null;
            if (line != null) Log.Info(line);
        }
    }
}
