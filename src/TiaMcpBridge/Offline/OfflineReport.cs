using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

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

        /// <summary>
        /// The compare as the owner wants it in a ticket (2026-12-23): PLC and dates, how many changes, one short line on the safety
        /// program, then the table in plain words. A changed safety program or an incomplete export comes first and in full.
        /// </summary>
        public static Dictionary<string, object> OfCompare(Dictionary<string, object> brief, string leftExport, string rightExport)
        {
            var text = new StringBuilder("## " + Heading((string)brief["left"], leftExport, (string)brief["right"], string.IsNullOrWhiteSpace(rightExport) ? leftExport : rightExport) + "\n\n" + Incomplete(brief));
            var (safety, full, notSeen) = SafetyLine((string)brief["safety_program"]);
            if (full)
            {
                text.Append("**Safety program: " + Cell(safety) + ".**");
                if (brief.ContainsKey("safety")) text.Append(" Only a person with the safety password changes safety blocks, in TIA Portal.");
                text.Append("\n\n" + Count(brief) + "\n");
            }
            else text.Append(Count(brief) + " Safety program: " + safety + ".\n");

            var rows = ((List<string>)brief["most_important_first"]).Where(r => r != "nothing changed" && !r.Contains(OfflineCompare.NoStartValues)).Select(Row).ToList();
            if (rows.Count > 0) text.Append("\n| What | Block | Change |\n|---|---|---|\n");
            foreach (var (what, block, change) in rows) text.Append("| " + what + " | " + block + " | " + change + " |\n");
            if (brief.TryGetValue("and_more", out var more))
            {
                var m = (string)more;
                var cut = m.IndexOf("): offline_compare", StringComparison.Ordinal);
                text.Append("\n" + Cell(char.ToUpperInvariant(m[0]) + (cut < 0 ? m.Substring(1) : m.Substring(1, cut))) + ".\n");
            }
            if (brief.TryGetValue("different_plcs", out var two)) { var t = (string)two; text.Append("\n" + Cell(t.Substring(0, t.IndexOf(". ", StringComparison.Ordinal) + 1)) + "\n"); }
            if (brief.TryGetValue("rename", out var rename)) text.Append("\n" + Cell((string)rename) + "\n");
            if (notSeen > 0) text.Append("\n*Not compared: " + notSeen + (notSeen == 1 ? " DB" : " DBs") + " that TIA Portal makes itself, such as the F-I/O DBs.*\n");
            var answer = Answer(brief, text, "incomplete", "left", "right", "and_more");
            answer["how"] = Paste + " Only where a comment in the export says what a changed value stands for (offline_read_block shows the comments), add one line " +
                            "under the table: *Meaning: 1 = fault, 3 = message. …* Do not guess; without such a comment there is no such line.";
            return answer;
        }

        /// <summary>"ProjectA: 17 Dec 2026 → 24 Dec 2026"; with one date for both the folders tell them apart.</summary>
        internal static string Heading(string left, string leftExport, string right, string rightExport)
        {
            var (a, b) = (OfflineExports.FindOrOpen(leftExport), OfflineExports.FindOrOpen(rightExport));
            var (plcA, plcB) = (left.Substring(a.Name.Length + 1), right.Substring(b.Name.Length + 1));
            var (dayA, dayB) = (Dated(leftExport, left, "d MMM yyyy"), Dated(rightExport, right, "d MMM yyyy"));
            var folders = dayA == dayB && !ReferenceEquals(a, b);
            if (plcA == plcB)
                return Cell(plcA) + ": " + dayA + (folders ? " (" + Cell(a.Name) + ")" : "") + " → " + dayB + (folders ? " (" + Cell(b.Name) + ")" : "");
            return Cell(plcA) + " (" + (folders ? Cell(a.Name) + ", " : "") + dayA + ") → " + Cell(plcB) + " (" + (folders ? Cell(b.Name) + ", " : "") + dayB + ")";
        }

        /// <summary>"**1 change.**", "**5 changes in 3 objects: 1 changed, 1 removed, 1 added.**"</summary>
        static string Count(Dictionary<string, object> brief)
        {
            var n = Regex.Matches((string)brief["result"], @"\d+").Cast<Match>().Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
            var (changed, texts, removed, added) = (n[0], n[1], n[2], n[3]);
            var objects = changed + removed + added;
            var changes = Math.Max(objects, (int)brief["changes"]);
            var comments = texts == 0 ? "" : " Only comments or titles changed in " + texts + (texts == 1 ? " object." : " objects.");
            if (objects == 0) return (texts == 0 ? "**No change found.**" : "**No change to the program found.**") + comments;
            var kinds = new[] { (changed, "changed"), (removed, "removed"), (added, "added") }.Where(k => k.Item1 > 0).Select(k => k.Item1 + " " + k.Item2).ToList();
            return "**" + changes + (changes == 1 ? " change" : " changes") + (changes == objects ? "" : " in " + objects + (objects == 1 ? " object" : " objects")) +
                   (removed + added > 0 ? ": " + string.Join(", ", kinds) : "") + ".**" + comments;
        }

        /// <summary>
        /// The line on the safety program: short when nothing is found and nothing else is to say; otherwise all of it (full), but
        /// without the paragraph on signatures. notSeen: how many DBs under System blocks no export holds.
        /// </summary>
        internal static (string line, bool full, int notSeen) SafetyLine(string program)
        {
            var hidden = Regex.Match(program, @"\. Not seen by this compare: (\d+) DBs? .*?; check them in TIA Portal");
            var notSeen = hidden.Success ? int.Parse(hidden.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
            if (hidden.Success) program = program.Remove(hidden.Index, hidden.Length);
            var cut = program.IndexOf(". Compared by content", StringComparison.Ordinal);
            var head = (cut < 0 ? program : program.Substring(0, cut)).Replace(" (not_compared)", "").TrimEnd('.');
            if (head.StartsWith("no safety (F) block", StringComparison.Ordinal)) return ("no safety block in the exports", false, notSeen);
            if (Regex.IsMatch(head, @"^not changed: all \d+ safety blocks and F-DBs in the exports hold the same code and values on both sides$"))
                return ("no change found. Check the F-signature in TIA Portal", false, notSeen);
            return (head.Replace("only on the right (added)", "added").Replace("only on the left (removed)", "removed") + ". Check the F-signature in TIA Portal", true, notSeen);
        }

        /// <summary>One line of the brief ("values: Main: network 2: call "FC_Alarm" fct: 1 → 3") as what, block and change.</summary>
        internal static (string what, string block, string change) Row(string line)
        {
            var colon = line.IndexOf(": ", StringComparison.Ordinal);
            var (kind, rest) = (line.Substring(0, colon), line.Substring(colon + 2));
            // what to call for more is for Claude, not for the reader
            rest = Regex.Replace(rest, @"changed \(not read for this summary: offline_compare with name='.*'\)$", "changed, not read for this summary");
            rest = Regex.Replace(rest, @"( more): offline_compare with name='.*'$", "$1");
            var safety = kind == "safety";
            if (rest.StartsWith("library versions: ", StringComparison.Ordinal))
                return ("Library version changed", "", Cell(Regex.Replace(rest.Substring(18), @"\. 'used_by'.*$", "")));
            var texts = Regex.Match(rest, @"^(\d+ objects?) differs? only in comments or titles: (.*)$");
            if (texts.Success) return ("Only comments or titles", "", Cell(texts.Groups[1].Value + ": " + texts.Groups[2].Value));
            var tag = rest.StartsWith("tag ", StringComparison.Ordinal);
            var type = rest.StartsWith("data type ", StringComparison.Ordinal);
            if (tag) rest = rest.Substring(4);
            if (type) rest = rest.Substring(10);
            var at = rest.IndexOf(": ", StringComparison.Ordinal);
            var (name, change) = at < 0 ? (rest, "") : (rest.Substring(0, at), rest.Substring(at + 2));
            if (change.StartsWith("safety block, ", StringComparison.Ordinal)) change = change.Substring(14);
            if (change == "only on the left (removed)") return (safety ? "Safety block removed" : "Removed", Cell(name), "removed");
            if (change == "only on the right (added)") return (safety ? "Safety block added" : "Added", Cell(name), "added");
            if (name == "tags") return (safety ? "Fail-safe I/O tag changed" : "Tag changed", "", Cell(change));             // "tags: and 63 more changes"
            change = Regex.Replace(Regex.Replace(change, @"\bonly on the left\b", "removed"), @"\bonly on the right\b", "added");
            if (tag) return (safety ? "Fail-safe I/O tag changed" : "Tag changed", "tag table " + Cell(name), Cell(change));
            if (type) return ("Data type changed", "data type " + Cell(name), Cell(change));
            var network = Regex.Match(change, @"^(network \d+): (.+)$", RegexOptions.Singleline);
            if (network.Success) (name, change) = (name + ", " + network.Groups[1].Value, network.Groups[2].Value);
            var what = change.StartsWith("could not be", StringComparison.Ordinal) ? "Could not be read"
                     : safety ? "Safety block changed"
                     : kind == "values" ? "Value changed"
                     : kind == "comments" ? "Comment changed"
                     : kind == "logic" ? "Logic changed"
                     : change.Contains("interface") ? "Interface changed" : "Block property changed";
            var call = Regex.Match(change, @"^call ""([^""]+)"" ([\w.\[\]]+): (.+)$", RegexOptions.Singleline);
            return (what, Cell(name), call.Success ? Code(call.Groups[2].Value) + " at the call of " + Code(call.Groups[1].Value) + ": " + Cell(call.Groups[3].Value) : Cell(change));
        }

        /// <summary>A name as code, unless a character in it would need an escape there.</summary>
        static string Code(string name) => name.IndexOfAny(new[] { '`', '|', '\\', '*', '<', '\n' }) < 0 ? "`" + name + "`" : Cell(name);

        const string Paste = "Give the user this markdown as it is, not in a code block and not as a table of your own: shown as a heading and a table it pastes as such into a ticket or an email.";

        static string Incomplete(Dictionary<string, object> answer) =>
            answer.TryGetValue("incomplete", out var line) ? "**" + Cell(OfflineIncomplete.ForPeople((string)line)) + "**\n\n" : "";

        static Dictionary<string, object> Answer(Dictionary<string, object> from, StringBuilder text, params string[] keep)
        {
            var answer = new Dictionary<string, object>();
            foreach (var key in keep) if (from.TryGetValue(key, out var v)) answer[key] = v;
            answer["markdown"] = text.ToString();
            answer["how"] = Paste;
            if (from.TryGetValue("seconds", out var seconds)) answer["seconds"] = seconds;
            return answer;
        }

        /// <summary>The day of the newest file of that PLC: when it was exported, or copied without its times. The export as the
        /// caller named it (two open exports can have the same name); the label ("Line_Export/PLC_1") names the PLC.</summary>
        static string Dated(string exportOrFolder, string label, string format = "yyyy-MM-dd")
        {
            var newest = Newest(exportOrFolder, label);
            return newest.Year < 1990 ? "date unknown" : newest.ToString(format, CultureInfo.InvariantCulture);
        }

        /// <summary>-1 when the left export is the older one, 1 when it is the newer one, 0 when their dates do not tell (one day, one export).</summary>
        internal static int Older(string left, string leftExport, string right, string rightExport)
        {
            if (string.IsNullOrWhiteSpace(rightExport)) return 0;
            var (a, b) = (Newest(leftExport, left), Newest(rightExport, right));
            return a.Year < 1990 || b.Year < 1990 ? 0 : a.Date.CompareTo(b.Date);
        }

        /// <summary>
        /// The app's compare, the older export on the left whichever was picked first: else "Before" and "After" are right and the
        /// changes read backwards, "3 → 1" for a value that went from 1 to 3 (reviewer, 2026-12-24).
        /// </summary>
        internal static Dictionary<string, object> OldestFirst(ref string left, ref string right, List<OfflineCompare.Row> rows)
        {
            var answer = OfflineCompare.Compare(left, right, null, null, null, null, objects: rows);
            if (Older((string)answer["left"], left, (string)answer["right"], right) <= 0) return answer;
            (left, right) = (right, left);
            rows.Clear();
            return OfflineCompare.Compare(left, right, null, null, null, null, objects: rows);
        }

        static DateTime Newest(string exportOrFolder, string label)
        {
            var export = OfflineExports.FindOrOpen(exportOrFolder);
            var plc = label.Substring(export.Name.Length + 1);
            if (OfflineHistory.ExportedOn(export.Folder) is DateTime filed) return filed;      // from the history: the files may have lost their dates
            var newest = DateTime.MinValue;
            foreach (var path in export.Items.Where(i => i.Plc == plc).Select(i => i.FullPath).Where(p => p != null).Distinct())
                try { var t = File.GetLastWriteTime(OfflineExport.Io(path)); if (t > newest) newest = t; }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            return newest;
        }

        /// <summary>Text that stays inside its table cell.</summary>
        static string Cell(string text) =>
            (text ?? "").Replace("\r", "").Replace("\n", " ").Replace("\\", "\\\\").Replace("|", "\\|").Replace("<", "&lt;").Replace("*", "\\*").Trim();
    }
}
