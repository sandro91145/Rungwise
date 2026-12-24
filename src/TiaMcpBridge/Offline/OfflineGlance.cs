using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// What the app shows of an opened export folder (reviewer, 2026-12-18): the checks of offline_check what='all' for each PLC as rows, all of them,
    /// each with the object it is about, so a double-click opens it. No window code here: the tests read it on any system.
    /// </summary>
    internal static class OfflineGlance
    {
        internal sealed class Row
        {
            public string Plc, Text;
            /// <summary>The head of a check ("written in more than one place: 2"); its findings follow.</summary>
            public bool IsHead;
            /// <summary>The block, DB or data type the finding names first; null for a tag or a count.</summary>
            public OfflineItem Item;
            /// <summary>Of a head: why these findings matter, in one line.</summary>
            public string Why;
            /// <summary>The network or code line the finding names for Item; 0 for none.</summary>
            public int Network, Line;
        }

        public static List<Row> Rows(OfflineExport export)
        {
            var rows = new List<Row>();
            foreach (var plc in export.Plcs)
            {
                List<OfflineChecks.Group> groups;
                try { groups = OfflineChecks.Groups(export, plc); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { groups = new List<OfflineChecks.Group> { new OfflineChecks.Group { Head = "could not be checked: " + PlainWords.Why(e) } }; }
                foreach (var group in groups)
                {
                    // the calls named in the answer are Claude's, not the reader's
                    var call = group.Head.IndexOf("offline_check", StringComparison.Ordinal);
                    var head = call > 0 ? group.Head.Substring(0, call).TrimEnd(' ', ':') : group.Head;
                    rows.Add(new Row { Plc = plc, Text = head, IsHead = true, Why = group.Rows.Count > 0 ? group.Why : null });
                    foreach (var text in group.Rows)
                    {
                        var item = ItemOf(export, plc, text);
                        var (network, line) = item == null ? (0, 0) : PlaceOf(text, item.Name);
                        rows.Add(new Row { Plc = plc, Text = text, Item = item, Network = network, Line = line });
                    }
                }
            }
            return rows;
        }

        /// <summary>"Door_Logic, network 9: …" → network 9; "Line_Diag, line 12: …" → line 12: the place right after the block's name.</summary>
        internal static (int network, int line) PlaceOf(string finding, string name)
        {
            var at = finding.IndexOf(name, StringComparison.Ordinal);
            if (at < 0) return (0, 0);
            var place = System.Text.RegularExpressions.Regex.Match(finding.Substring(at + name.Length), @"^(?: \(safety\))?[,:] (network|line) (\d{1,6})\b");
            if (!place.Success) return (0, 0);
            var number = int.Parse(place.Groups[2].Value);
            return place.Groups[1].Value == "network" ? (number, 0) : (0, number);
        }

        /// <summary>"\"Release\": Door_Logic, network 1 (Coil); …" → Door_Logic; "block Spare_1 (Line A)" → Spare_1; "Lift: step 3 …" → Lift.</summary>
        internal static OfflineItem ItemOf(OfflineExport export, string plc, string finding)
        {
            var text = finding;
            if (text.StartsWith("tag ", StringComparison.Ordinal)) return null;
            if (text.StartsWith("\"", StringComparison.Ordinal) || text.StartsWith("%", StringComparison.Ordinal))
            {
                var places = text.IndexOf(": ", StringComparison.Ordinal);
                if (places < 0) return null;
                text = text.Substring(places + 2);
            }
            else
                foreach (var kind in new[] { "block ", "DB ", "data type " })
                    if (text.StartsWith(kind, StringComparison.Ordinal)) { text = text.Substring(kind.Length); break; }
            // the longest name the text starts with: names can hold spaces, and one can start like another
            return export.Items.Where(i => i.Plc == plc && !i.IsTagTable && !string.IsNullOrEmpty(i.Name) && text.StartsWith(i.Name, StringComparison.Ordinal) &&
                                           (text.Length == i.Name.Length || !char.IsLetterOrDigit(text[i.Name.Length]) && text[i.Name.Length] != '_'))
                               .OrderByDescending(i => i.Name.Length).FirstOrDefault();
        }
    }
}
