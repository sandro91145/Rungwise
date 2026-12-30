using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Viewer
{
    /// <summary>
    /// Which bit of a field block's data belongs to which socket and pin, where the maker's device file says it in words (backlog item 41).
    /// Where the sockets are on the housing is another question: this only names them.
    /// </summary>
    internal static class BlockBits
    {
        // Murrelektronik, GSDML-V2.3-Murrelektronik-MVK_MPNIO-20160928-093000 (555280, 555290 and others), texts of the modules:
        // 12 to 15 "ports 0-3" and "ports 4-7": "Bit x = pin 4, Bit x+1 = pin 2"; 2, 4, 5, 17 "all pin 4" or "all pin 2": "Bit number = Port number".
        // Only this edition was read, so another one is not taken for the same. The status bytes have no pin and stay whole.
        static readonly Regex Mvk = new Regex(@"^GSD:GSDML-[^/]*MURRELEKTRONIK-MVK_MPNIO-20160928-093000\.XML/M/(\d+)$", RegexOptions.IgnoreCase);

        /// <summary>The eight bits of a module in their order, in words; null when it is not known for it.</summary>
        public static List<string> Of(string type)
        {
            var match = Mvk.Match(type ?? "");
            if (!match.Success) return null;
            string PerSocket(int first, int bit) => "Socket " + (first + bit / 2) + ", pin " + (bit % 2 == 0 ? 4 : 2);
            var bits = Enumerable.Range(0, 8);
            switch (match.Groups[1].Value)
            {
                case "12": case "14": return bits.Select(b => PerSocket(0, b)).ToList();
                case "13": case "15": return bits.Select(b => PerSocket(4, b)).ToList();
                case "2": case "4": return bits.Select(b => "Socket " + b + ", pin 4").ToList();
                case "5": case "17": return bits.Select(b => "Socket " + b + ", pin 2").ToList();
                default: return null;
            }
        }
    }
}
