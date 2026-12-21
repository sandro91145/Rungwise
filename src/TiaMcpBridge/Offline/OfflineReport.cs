using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// offline_check what='all' and offline_compare brief=true as a short Markdown table to paste into a ticket or an email
    /// (reviewer, 2026-12-18). Only what the export holds: its name and its files' date, no folder path, user or PC name.
    /// </summary>
    internal static class OfflineReport
    {
        /// <summary>True for format='markdown'; a format nobody knows is refused.</summary>
        public static bool Wanted(string format)
        {
            var f = (format ?? "").Trim().ToLowerInvariant();
            if (f.Length == 0 || f == "json") return false;
            if (f == "markdown") return true;
            throw new UserError("'format' must be 'json' (the default) or 'markdown' (a short report to paste); got '" + format + "'.");
        }

        public static Dictionary<string, object> OfCheck(Dictionary<string, object> all, string export)
        {
            var text = new StringBuilder("## Check of " + Cell((string)all["export"]) + "\n\nExported files dated " + Dated(export, (string)all["export"]) + ".\n\n" + Incomplete(all) + "| Check | Finding |\n|---|---|\n");
            var check = "";
            foreach (var line in (List<string>)all["most_important_first"])
            {
                if (line.StartsWith("  ", StringComparison.Ordinal))
                {
                    // "… and 5 more: offline_check what='…'": the count is for the reader, the call is not
                    var row = line.Trim();
                    if (row.StartsWith("… and ", StringComparison.Ordinal) && row.IndexOf(": offline_check", StringComparison.Ordinal) is var cut && cut > 0) row = row.Substring(0, cut);
                    text.Append("| | " + Cell(row) + " |\n");
                    continue;
                }
                var colon = line.IndexOf(": ", StringComparison.Ordinal);
                check = colon < 0 ? line : line.Substring(0, colon);
                var found = colon < 0 ? "" : line.Substring(colon + 2);
                var call = found.IndexOf(" offline_check ", StringComparison.Ordinal);
                if (call > 0) found = found.Substring(0, call);
                text.Append("| **" + Cell(char.ToUpperInvariant(check[0]) + check.Substring(1)) + "** | " + Cell(found) + " |\n");
            }
            text.Append("\nA list to check, not a verdict. " + all["not_in_export"] + "\n");
            return Answer(all, text, "incomplete", "export", "check", "see_all");
        }

        public static Dictionary<string, object> OfCompare(Dictionary<string, object> brief, string leftExport, string rightExport)
        {
            var left = (string)brief["left"];
            var right = (string)brief["right"];
            var text = new StringBuilder("## " + Cell(left) + " → " + Cell(right) + "\n\nExported files dated " + Dated(leftExport, left) + " → " + Dated(string.IsNullOrWhiteSpace(rightExport) ? leftExport : rightExport, right) + ".\n" +
                                         Incomplete(brief) + "Safety program: " + Cell(ShortSafety((string)brief["safety_program"])) + ".\n" +
                                         Cell(ForShift((string)brief["result"])) + ".\n\n| Kind | Object | Change |\n|---|---|---|\n");
            foreach (var row in (List<string>)brief["most_important_first"])
            {
                // a shift report (reviewer, 2026-12-21): "removed" and "added", not left and right; a DB "with no start values of its
                // own" explains the row above it and is left out
                if (row.Contains(" DB has no start values of its own")) continue;
                var line = row.Replace(": only on the left (removed)", ": removed").Replace(": only on the right (added)", ": added");
                var parts = line.Split(new[] { ": " }, 3, StringSplitOptions.None);          // "logic: Door_Logic: network 1: …"
                if (parts.Length == 3 && parts[1].StartsWith("tag ", StringComparison.Ordinal)) parts[1] = "tag table " + parts[1].Substring(4);
                text.Append(parts.Length == 3 ? "| " + Cell(parts[0]) + " | " + Cell(parts[1]) + " | " + Cell(parts[2]) + " |\n"
                          : parts.Length == 2 ? "| " + Cell(parts[0]) + " | | " + Cell(parts[1]) + " |\n" : "| | | " + Cell(line) + " |\n");
            }
            if (brief.TryGetValue("and_more", out var more))
            {
                var m = (string)more;
                var cut = m.IndexOf("): offline_compare", StringComparison.Ordinal);
                text.Append("\n" + Cell(char.ToUpperInvariant(m[0]) + (cut < 0 ? m.Substring(1) : m.Substring(1, cut))) + ".\n");
            }
            if (brief.TryGetValue("different_plcs", out var two)) { var t = (string)two; text.Append("\n" + Cell(t.Substring(0, t.IndexOf(". ", StringComparison.Ordinal) + 1)) + "\n"); }
            if (brief.TryGetValue("rename", out var rename)) text.Append("\n" + Cell((string)rename) + "\n");
            if (brief.TryGetValue("safety", out var safety))
                text.Append("\n" + Cell(((string)safety).Replace(OfflineExports.SafetyBlock, "fail-safe, so only a person with the safety password changes it, in TIA Portal.")) + "\n");
            return Answer(brief, text, "incomplete", "left", "right", "and_more");
        }

        /// <summary>The counts in a technician's words: "1 removed, 1 added, 1551 unchanged" for "only on the left / right, the same".</summary>
        static string ForShift(string result) =>
            result.Replace(" only comments or titles", " only in comments or titles").Replace(" only on the left", " removed")
                  .Replace(" only on the right", " added").Replace(" the same", " unchanged");

        /// <summary>"not changed" or "CHANGED …", without the paragraph on signatures: one short clause says where the signature is.</summary>
        static string ShortSafety(string program)
        {
            var cut = program.IndexOf(". Compared by content", StringComparison.Ordinal);
            if (cut < 0) return program;
            var head = program.Substring(0, cut);
            var notSeen = head.IndexOf(". Not seen by this compare", StringComparison.Ordinal);      // kept, after the clause on the signature
            return notSeen < 0 ? head + " (compared block by block; the F-signature itself is only in TIA Portal)"
                               : head.Substring(0, notSeen) + " (compared block by block; the F-signature itself is only in TIA Portal)" + head.Substring(notSeen) + ".";
        }

        static string Incomplete(Dictionary<string, object> answer) =>
            answer.TryGetValue("incomplete", out var line) ? "**" + Cell(OfflineIncomplete.ForPeople((string)line)) + "**\n\n" : "";

        static Dictionary<string, object> Answer(Dictionary<string, object> from, StringBuilder text, params string[] keep)
        {
            var answer = new Dictionary<string, object>();
            foreach (var key in keep) if (from.TryGetValue(key, out var v)) answer[key] = v;
            answer["markdown"] = text.ToString();
            answer["how"] = "Give the user the markdown as it is, in a code block, so it can be copied into a ticket or an email.";
            if (from.TryGetValue("seconds", out var seconds)) answer["seconds"] = seconds;
            return answer;
        }

        /// <summary>The day of the newest file of that PLC: when it was exported, or copied without its times. The export as the
        /// caller named it (two open exports can have the same name); the label ("Line_Export/PLC_1") names the PLC.</summary>
        static string Dated(string exportOrFolder, string label)
        {
            var export = OfflineExports.FindOrOpen(exportOrFolder);
            var plc = label.Substring(export.Name.Length + 1);
            var newest = DateTime.MinValue;
            foreach (var path in export.Items.Where(i => i.Plc == plc).Select(i => i.FullPath).Where(p => p != null).Distinct())
                try { var t = File.GetLastWriteTime(OfflineExport.Io(path)); if (t > newest) newest = t; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            return newest.Year < 1990 ? "unknown" : newest.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        /// <summary>Text that stays inside its table cell.</summary>
        static string Cell(string text) =>
            (text ?? "").Replace("\r", "").Replace("\n", " ").Replace("\\", "\\\\").Replace("|", "\\|").Replace("<", "&lt;").Replace("*", "\\*").Trim();
    }
}
