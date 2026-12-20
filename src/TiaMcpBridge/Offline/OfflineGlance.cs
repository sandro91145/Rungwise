using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// What the app shows of an opened export folder (reviewer, 2026-12-18): offline_check what='all' for each PLC as rows,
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
        }

        public static List<Row> Rows(OfflineExport export)
        {
            var rows = new List<Row>();
            foreach (var plc in export.Plcs)
            {
                List<string> lines;
                try { lines = (List<string>)OfflineChecks.Check(export.Folder, plc, "all", null, false, null, null, null, null)["most_important_first"]; }
                catch (Exception e) when (!(e is OutOfMemoryException)) { lines = new List<string> { "could not be checked: " + PlainWords.Why(e) }; }
                foreach (var line in lines)
                {
                    var head = !line.StartsWith("  ", StringComparison.Ordinal);
                    var text = line.Trim();
                    // the calls named in the answer are Claude's, not the reader's
                    var call = text.IndexOf("offline_check", StringComparison.Ordinal);
                    if (call > 0) text = text.Substring(0, call).TrimEnd(' ', ':');
                    rows.Add(new Row { Plc = plc, Text = text, IsHead = head, Item = head ? null : ItemOf(export, plc, text) });
                }
            }
            return rows;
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
