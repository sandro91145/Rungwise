using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// Exports that lost something on the way (reviewer, 2026-12-20: they leave plants on USB sticks): a file that cannot be read,
    /// or is not there, must never pass for a block somebody removed, least of all a safety block.
    /// </summary>
    internal static class OfflineIncomplete
    {
        internal sealed class Apart
        {
            /// <summary>"right: PLC_1/…/Motor.xml: the file is cut …", for the answer.</summary>
            public readonly List<string> Files = new List<string>();
            /// <summary>Objects only one side could read, taken out of the compare: the object and why.</summary>
            public readonly List<(OfflineItem item, string why)> Items = new List<(OfflineItem, string)>();
            /// <summary>Unreadable files with no object of that place on the other side: nobody knows what was in them.</summary>
            public int Unknown;
            public string EmptySide;

            public string WhyNot(string name) =>
                Items.Where(i => string.Equals(i.item.Name, name, StringComparison.OrdinalIgnoreCase)).Select(i => i.why).FirstOrDefault();

            /// <summary>The compare's line about the safety program, with what it could not see said first.</summary>
            public string Safety(string compared)
            {
                var names = Items.Where(i => i.item.IsSafety).Select(i => i.item.Name).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
                var parts = new List<string>();
                if (names.Count > 0)
                    parts.Add(string.Join(", ", names.Take(10)) + (names.Count > 10 ? " and " + (names.Count - 10) + " more" : "") + " could not be compared, the file on one side cannot be read");
                if (Unknown > 0) parts.Add(Unknown + (Unknown == 1 ? " file" : " files") + " could not be read, and safety blocks may be among them (not_compared)");
                if (EmptySide != null) parts.Add("the " + EmptySide + " side holds no program blocks at all");
                if (parts.Count == 0) return compared;
                return "INCOMPLETE: " + string.Join("; ", parts) + ". " + (compared == null ? "No safety block was compared." : "What could be compared: " + compared);
            }

            public void AddTo(Dictionary<string, object> answer)
            {
                if (Files.Count == 0) return;
                answer["not_compared_count"] = Files.Count;
                answer["not_compared"] = Files.Take(20).ToList();
                answer["not_compared_note"] = "These files could not be read, so their objects are not counted as changed or removed" +
                                              (Files.Count > 20 ? " (the first 20 of " + Files.Count + ")" : "") + ". Copy or export them again, then compare again.";
            }
        }

        const string Where = " (offline_open names them)";

        /// <summary>One export's lines stay the same until it is opened again, which makes a new object.</summary>
        static readonly ConditionalWeakTable<OfflineExport, Dictionary<string, string>> Lines = new ConditionalWeakTable<OfflineExport, Dictionary<string, string>>();

        /// <summary>
        /// The one line every offline answer begins with when files of that PLC are missing (reviewer, 2026-12-20): "no uses" or "not
        /// written" may then only mean that the file is not there. Null when nothing is known to be missing. <paramref name="names"/>:
        /// also look for blocks the code names (needs the index of all uses); <paramref name="blocks"/>: an export without blocks counts.
        /// </summary>
        internal static string Line(OfflineExport export, string plc, bool names = true, bool blocks = true)
        {
            var known = Lines.GetOrCreateValue(export);
            var key = plc + "|" + names + "|" + blocks;
            lock (known) if (known.TryGetValue(key, out var before)) return before;
            var parts = new List<string>();
            var unread = UnreadableIn(export, plc).Count();
            if (unread > 0) parts.Add(unread + (unread == 1 ? " file" : " files") + " could not be read" + Where);
            if (blocks && !export.Items.Any(i => i.Plc == plc && i.IsBlock)) parts.Add("there are no program blocks in it");
            var onlySafety = false;
            if (names && Missing(export, plc, out onlySafety) is string missing) parts.Add(missing);
            var line = parts.Count == 0 ? null : "INCOMPLETE: " + export.Name + "/" + plc + ": " + string.Join("; ", parts) +
                       ". So something can look unused, not written or removed that is only missing here. " +
                       (onlySafety && parts.Count == 1 ? "Look at those blocks in TIA Portal; when a new export lacks them too, it leaves them out."
                                                       : "Copy or export the folder again to be sure.");
            lock (known) known[key] = line;
            return line;
        }

        /// <summary>The line for a person (the app, a ticket), without the tool's name.</summary>
        internal static string ForPeople(string line) => line?.Replace(Where, "");

        /// <summary>The answer with that line first, and only once.</summary>
        internal static Dictionary<string, object> Put(Dictionary<string, object> answer, params string[] lines)
        {
            var said = lines.Where(l => l != null).Distinct().ToList();
            if (said.Count == 0) return answer;
            var first = new Dictionary<string, object> { ["incomplete"] = string.Join(" ", said) };
            foreach (var part in answer.Where(p => p.Key != "incomplete")) first[part.Key] = part.Value;
            return first;
        }

        /// <summary>The lines of a compare's two sides. Blocks the code names are only looked for on a side that lacks an object the other has.</summary>
        internal static string[] OfCompare(OfflineExport a, string pa, Dictionary<string, OfflineItem> left, OfflineExport b, string pb, Dictionary<string, OfflineItem> right)
        {
            bool Blocks(Dictionary<string, OfflineItem> side) => side.Values.Any(i => i.IsBlock);
            bool Lacks(Dictionary<string, OfflineItem> side, Dictionary<string, OfflineItem> other) => other.Any(o => !o.Value.IsTagTable && !side.ContainsKey(o.Key));
            return new[] { Line(a, pa, Lacks(left, right), Blocks(right)), Line(b, pb, Lacks(right, left), Blocks(left)) };
        }

        static IEnumerable<KeyValuePair<string, string>> UnreadableIn(OfflineExport export, string plc)
        {
            var whole = string.Equals(Path.GetFileName(export.Folder), plc, StringComparison.OrdinalIgnoreCase);       // the folder is the PLC itself
            return export.Unreadable.Where(u => whole || u.Key.StartsWith(plc + "/", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>Takes out of both sides what one of them could not read, and says what it was.</summary>
        internal static Apart TakeApart(OfflineExport a, string pa, Dictionary<string, OfflineItem> left, OfflineExport b, string pb, Dictionary<string, OfflineItem> right,
                                        bool byName, Func<string, string> renamed)
        {
            var apart = new Apart();
            string Place(string plc, string file, bool map)
            {
                var inPlc = file.StartsWith(plc + "/", StringComparison.OrdinalIgnoreCase) ? file.Substring(plc.Length + 1) : file;
                if (map) inPlc = renamed(inPlc);
                if (inPlc.EndsWith("/", StringComparison.Ordinal)) return inPlc;                     // a folder
                var slash = inPlc.LastIndexOf('/');
                var dot = inPlc.LastIndexOf('.');
                if (dot > slash) inPlc = inPlc.Substring(0, dot);                                   // a library link on one side, the block on the other
                return byName ? inPlc.Substring(slash + 1) : inPlc;
            }
            void Side(string side, OfflineExport e, string plc, bool mapped, Dictionary<string, OfflineItem> own, string otherPlc, Dictionary<string, OfflineItem> other)
            {
                foreach (var u in UnreadableIn(e, plc))
                {
                    apart.Files.Add(side + ": " + u.Key + ": " + u.Value);
                    var place = Place(plc, u.Key, mapped);
                    var hit = other.Where(o => !own.ContainsKey(o.Key)).Where(o =>
                    {
                        var there = Place(otherPlc, o.Value.Source, !mapped);
                        return place.EndsWith("/", StringComparison.Ordinal) ? Place(otherPlc, o.Value.Source, !mapped).StartsWith(place, StringComparison.OrdinalIgnoreCase)
                                                                            : string.Equals(there, place, StringComparison.OrdinalIgnoreCase);
                    }).ToList();
                    if (hit.Count == 0) apart.Unknown++;
                    foreach (var h in hit)
                    {
                        apart.Items.Add((h.Value, "its file on the " + side + " could not be read: " + u.Value));
                        other.Remove(h.Key);
                    }
                }
            }
            bool Blocks(Dictionary<string, OfflineItem> side) => side.Values.Any(i => i.IsBlock);
            var (l, r) = (Blocks(left), Blocks(right));
            if (l != r) apart.EmptySide = l ? "right" : "left";
            Side("left", a, pa, true, left, pb, right);
            Side("right", b, pb, false, right, pa, left);
            return apart;
        }

        /// <summary>TIA Portal's own timer, counter and edge types, which some exports name in quotes like a block (2026-12-23: a complete
        /// export was called incomplete for IEC_TIMER). Exact names only: a block of the project may be called TON_Motor.</summary>
        static readonly System.Text.RegularExpressions.Regex SystemType = new System.Text.RegularExpressions.Regex(
            @"^(?:IEC_L?TIMER|IEC_U?[SDL]?COUNTER|(?:TON|TOF|TP|TONR)_L?TIME|(?:CTU|CTD|CTUD)_U?[SDL]?INT|R_TRIG|F_TRIG|Error_?Struct)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        /// <summary>Blocks and data types the code names that are not in the export, or null. A deleted block leaves the same trace.</summary>
        internal static string Missing(OfflineExport export, string plc) => Missing(export, plc, out _);

        internal static bool HasUnreadable(OfflineExport export, string plc) => UnreadableIn(export, plc).Any();

        /// <summary>The names of the blocks and data types <see cref="Missing(OfflineExport, string)"/> speaks of.</summary>
        internal static IEnumerable<string> NamedButNotThere(OfflineExport export, string plc) => Gone(export, plc).Keys;

        /// <summary>Each block or data type the code names that is not in the export, with the blocks that name it.</summary>
        static Dictionary<string, List<string>> Gone(OfflineExport export, string plc)
        {
            var there = new HashSet<string>(export.Items.Where(i => i.Plc == plc && !i.IsTagTable).Select(i => i.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var u in UnreadableIn(export, plc)) there.Add(Path.GetFileNameWithoutExtension(u.Key.TrimEnd('/')));       // counted as unreadable already
            var gone = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in OfflineExports.AllUsages(export, plc))
            {
                if (u.Access != "Call" && u.Access != "Multiinstance" && u.Access != "InstanceDB" && u.Access != "Declaration") continue;
                // TIA Portal's own instructions (TON, ACK_GL, RCVDP) are named by their instance DB, which a complete export may lack:
                // 15 and 170 false alarms on two real exports
                if ((u.Context ?? "").EndsWith("(instance)", StringComparison.Ordinal)) continue;
                var op = (u.Operand ?? "").Trim();
                var end = op.StartsWith("\"", StringComparison.Ordinal) ? op.IndexOf('"', 1) : -1;
                if (end <= 1) continue;
                var name = op.Substring(1, end - 1);
                if (there.Contains(name) || SystemType.IsMatch(name)) continue;
                if (!gone.TryGetValue(name, out var by)) gone[name] = by = new List<string>();
                if (u.Block != null && !by.Contains(u.Block, StringComparer.OrdinalIgnoreCase)) by.Add(u.Block);
            }
            return gone;
        }

        /// <param name="onlySafety">Every one of them has an F-DB as its instance: a complete export straight from TIA Portal lacked
        /// 11 such library blocks (2026-12-24), so "export again" alone would send people round in circles.</param>
        static string Missing(OfflineExport export, string plc, out bool onlySafety)
        {
            onlySafety = false;
            var gone = Gone(export, plc);
            if (gone.Count == 0) return null;
            var safety = new HashSet<string>(export.Items.Where(i => i.Plc == plc && i.IsSafety && i.InstanceOf != null).Select(i => i.InstanceOf), StringComparer.OrdinalIgnoreCase);
            onlySafety = gone.Keys.All(safety.Contains);
            return gone.Count + (gone.Count == 1 ? " block or data type is" : " blocks or data types are") + " named in the code, but not in this export: " +
                   string.Join("; ", gone.OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Take(10)
                                         .Select(g => g.Key + " (in " + string.Join(", ", g.Value.Take(3)) + (g.Value.Count > 3 ? ", …" : "") + ")")) +
                   (gone.Count > 10 ? "; and " + (gone.Count - 10) + " more" : "") + " (" + (onlySafety ? (gone.Count == 1 ? "a safety block, as its instance DB shows" : "all safety blocks, as their instance DBs show") + "; " : "") + "not copied along, or deleted in the project but still named)";
        }
    }
}
