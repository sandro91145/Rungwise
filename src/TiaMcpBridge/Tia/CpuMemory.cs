using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// How many bytes of %M, %I and %Q a CPU has (backlog item 31). The project does not say it, so this is a table by order number: every line was asked of the compiler of
    /// TIA Portal V20 on 2026-12-29 (tools/HwProbe limits, at commit 200401d: bit, byte, word and double word on both sides of the border). A CPU that is not in it gets a note, never a refusal.
    /// </summary>
    internal static class CpuMemory
    {
        internal struct Size { public int M, IQ; }

        // order number without blanks begins with this; the longest that fits counts
        static readonly Dictionary<string, Size> Sizes = new Dictionary<string, Size>
        {
            // asked: 1511, 1513, 1515, 1516 (two versions), 1517, 1518, 1510SP, 1512SP, 1516pro, 1513R, all standard CPUs; the fail-safe ones have order numbers of the same series
            ["6ES751"] = new Size { M = 16384, IQ = 32768 },
            ["6ES7672"] = new Size { M = 16384, IQ = 32768 },        // CPU 1507S
            ["6ES7211-1AE40"] = new Size { M = 4096, IQ = 1024 },
            ["6ES7212-1AE40"] = new Size { M = 4096, IQ = 1024 },
            ["6ES7214-1AG40"] = new Size { M = 8192, IQ = 1024 },
            ["6ES7215-1AG40"] = new Size { M = 8192, IQ = 1024 },
            ["6ES7217-1AG40"] = new Size { M = 8192, IQ = 1024 },
            ["6ES7212-1AG50"] = new Size { M = 8192, IQ = 1024 },    // the same name as 212-1AE40, twice the memory
            ["6ES7214-1AH50"] = new Size { M = 8192, IQ = 1024 },
            ["6ES7315-2EH14"] = new Size { M = 2048, IQ = 2048 },
            ["6ES7317-2EK14"] = new Size { M = 4096, IQ = 8192 },
            ["6ES7414-3EM07"] = new Size { M = 8192, IQ = 8192 },
        };

        // the smallest of all: below this no CPU is in doubt
        static readonly Size Smallest = new Size { M = Sizes.Values.Min(s => s.M), IQ = Sizes.Values.Min(s => s.IQ) };

        internal static Size? Of(string order)
        {
            var bare = (order ?? "").Replace(" ", "");
            var key = Sizes.Keys.Where(k => bare.StartsWith(k, StringComparison.OrdinalIgnoreCase)).OrderByDescending(k => k.Length).FirstOrDefault();
            return key == null ? (Size?)null : Sizes[key];
        }

        /// <summary>What is wrong with an address that ends at this byte: a refusal, a note (the CPU is not in the table), or neither.</summary>
        /// <param name="area">I, E, Q, A or M.</param>
        internal static (string problem, string note) Check(string order, char area, long first, int bytes, string address)
        {
            var memory = char.ToUpperInvariant(area) == 'M';
            var size = Of(order);
            int Has(Size s) => memory ? s.M : s.IQ;
            var last = first + bytes - 1;
            if (size is Size known)
                return last < Has(known) ? (null, null)
                    : (address + " is beyond the memory of this CPU (" + order + "): its " + (memory ? "bit memory ends" : "inputs and outputs end") + " at byte " + (Has(known) - 1) +
                       (first < Has(known) ? ", and this address needs " + bytes + " bytes" : ""), null);
            return last < Has(Smallest) ? (null, null)
                : (null, address + ": how much memory this CPU (" + (string.IsNullOrEmpty(order) ? "no order number" : order) + ") has is not known here, so it was not checked; compile a block that uses the tag");
        }
    }
}
