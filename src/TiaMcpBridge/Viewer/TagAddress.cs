using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Viewer
{
    /// <summary>Address and data type of a PLC tag, as its tag table says.</summary>
    internal sealed class TagAt
    {
        public string Address { get; set; }
        public string Type { get; set; }
    }

    /// <summary>
    /// The tags an address means. Blocks name the tag, not its address, so a search for %I5862.2 answered "0 uses" for an input read
    /// 21 times (a review day on a real project, 2026-12-20): a technician would take it for unused.
    /// </summary>
    internal sealed class TagAddress
    {
        const int MaxNamed = 10;
        const long MaxStructure = 1440 * 8;      // bits: what one PROFINET frame carries; a structure further away is not the one meant
        static readonly Regex Parts = new Regex(@"^%(?<area>PI|PQ|I|Q|M)(?<size>[BWD]?)(?<byte>\d{1,7})(\.(?<bit>[0-7]))?$", RegexOptions.Compiled);
        static readonly Regex AreaOnly = new Regex(@"^%\s*(?<area>[IEQAM])$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly HashSet<string> Bits64 = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "LReal", "LInt", "ULInt", "LWord", "LTime", "LTime_Of_Day", "LTOD", "LDT", "Date_And_Time", "DT" };

        readonly HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly List<string> named = new List<string>();
        readonly List<string> overlapping = new List<string>();
        string query, before;

        /// <summary>Null when the query is no address (%I0.0, E 0.0, %QW4, also a whole byte %Q4 or a whole area %Q).</summary>
        internal static TagAddress Of(string query, IEnumerable<KeyValuePair<string, TagAt>> tags)
        {
            var q = (query ?? "").Trim();
            var whole = AreaOnly.Match(q);
            var asked = whole.Success ? whole : Parts.Match(Viewer.CrossReference.AbsoluteAddress(q) ?? "");
            if (!asked.Success || tags == null) return null;
            // "M10" without % is more likely a name than a whole byte
            if (!whole.Success && !q.StartsWith("%", StringComparison.Ordinal) && asked.Groups["size"].Length == 0 && !asked.Groups["bit"].Success) return null;
            var area = asked.Groups["area"].Value.ToUpperInvariant();
            area = area == "E" ? "I" : area == "A" ? "Q" : area;
            var exact = !whole.Success && (asked.Groups["size"].Length > 0 || asked.Groups["bit"].Success);
            long from = 0, to = long.MaxValue;
            if (!whole.Success) { from = Start(asked); to = from + (exact ? Length(asked, "Bool") ?? 1 : 8); }

            var result = new TagAddress { query = q };
            long nearest = -1;
            foreach (var tag in tags)
            {
                var at = Parts.Match(Viewer.CrossReference.AbsoluteAddress((tag.Value?.Address ?? "").Replace(" ", "")) ?? "");
                if (!at.Success || at.Groups["area"].Value != area) continue;
                var start = Start(at);
                var length = Length(at, tag.Value.Type);      // null: a structure, its size is not in the tag table
                var shown = "\"" + tag.Key + "\" (" + tag.Value.Address + (string.IsNullOrEmpty(tag.Value.Type) ? "" : ", " + tag.Value.Type) + ")";
                if (exact ? at.Value == asked.Value : start < to && start + (length ?? 1) > from)
                {
                    result.names.Add(tag.Key);
                    result.named.Add(shown);
                }
                else if (start < to && start + (length ?? 1) > from) result.overlapping.Add(shown);
                else if (length == null && start < from && from - start < MaxStructure && start > nearest) { nearest = start; result.before = shown; }
            }
            if (result.names.Count > 0) result.before = null;
            return result;
        }

        static long Start(Match at) => long.Parse(at.Groups["byte"].Value) * 8 + (at.Groups["bit"].Success ? int.Parse(at.Groups["bit"].Value) : 0);

        static long? Length(Match at, string type)
        {
            var size = at.Groups["size"].Value;
            if (size == "B") return 8;
            if (size == "W") return 16;
            if (size == "D") return 32;
            if (string.IsNullOrEmpty(type) || type.Equals("Bool", StringComparison.OrdinalIgnoreCase)) return 1;
            return Bits64.Contains(type) ? 64 : (long?)null;
        }

        /// <summary>Whether this use is one of a tag with the address, or of a member of it.</summary>
        internal bool IsUse(Usage usage)
        {
            var operand = (usage.Operand ?? "").TrimStart();
            if (names.Count == 0 || !operand.StartsWith("\"", StringComparison.Ordinal)) return false;
            var end = operand.IndexOf('"', 1);
            return end > 1 && names.Contains(operand.Substring(1, end - 1));
        }

        /// <summary>The uses of an operand; for an address also those of the tags that have it.</summary>
        internal static List<Usage> Search(IEnumerable<Usage> usages, string query, bool contains, IEnumerable<KeyValuePair<string, TagAt>> tags, out TagAddress address)
        {
            var direct = CrossReference.Search(usages, query, contains);
            var found = address = Of(query, tags);
            if (found == null || found.names.Count == 0) return direct;
            var known = new HashSet<Usage>(direct);
            direct.AddRange(usages.Where(u => found.IsUse(u) && !known.Contains(u))
                .OrderBy(u => u.Operand, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.Block, StringComparer.OrdinalIgnoreCase)
                .ThenBy(u => u.Network).ThenBy(u => u.Line));
            return direct;
        }

        /// <summary>What the address means, in words.</summary>
        internal string Text()
        {
            string List(List<string> l) => string.Join(", ", l.Take(MaxNamed)) + (l.Count > MaxNamed ? " and " + (l.Count - MaxNamed) + " more" : "");
            return (named.Count == 0 ? "No tag in the tag tables has the address " + query + "; only uses of the address itself are counted."
                    : named.Count == 1 ? query + " is the tag " + List(named) + ": its uses are counted."
                    : named.Count + " tags at " + query + ": " + List(named) + ". Their uses are counted.") +
                   (overlapping.Count > 0 ? " Not counted: uses of " + List(overlapping) + (overlapping.Count == 1 ? ", which shares bits with it. Search for that too." : ", which share bits with it. Search for those too.") : "") +
                   (before != null ? " Not counted: uses of " + before + ", a structure that starts before it and may reach it. Check that too." : "");
        }
    }
}
