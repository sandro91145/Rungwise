using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// A failed change as the app shows it: the reason first and in plain words, then what became of the project, TIA Portal's own text last.
    /// TIA Portal puts the reason last ("Error when calling method 'Import' of type ..."), and the list cut it off (the owner,
    /// 2026-12-28, bug 127). Only for showing: what is stored and what Claude gets stays TIA Portal's text. The texts are those of the failed
    /// changes on the test VM (V20 and V21, 2026-12-04 to 2026-12-28).
    /// </summary>
    internal static class FailureWords
    {
        const string Call = "Error when calling method '";

        static readonly Regex Outcome = new Regex(
            @"\s*((?:'[^']+'(?:, )?)+ (?:was|were) not changed \(checked after the failure\)\.|TIA Portal may have changed part of it before this stopped:.*|Nothing was changed\.)\s*$",
            RegexOptions.Singleline);

        public static string ForPeople(string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.IndexOf(Call, StringComparison.Ordinal) < 0) return text;   // the bridge's own words: plain already
            var outcome = Outcome.Match(text);
            var said = outcome.Success ? text.Substring(0, outcome.Index).Trim() : text.Trim();
            var reason = Reason(said);
            if (string.IsNullOrWhiteSpace(reason)) return text;
            return Sentence(reason) + (outcome.Success ? " " + outcome.Groups[1].Value : "") + " (TIA Portal's own text: " + Regex.Replace(said, @"\s+", " ") + ")";
        }

        static string Sentence(string s)
        {
            s = Regex.Replace(s, @"\s+", " ").Trim();
            if (s.Length > 0) s = char.ToUpperInvariant(s[0]) + s.Substring(1);
            return Regex.IsMatch(s, @"[.!?]\)?$") ? s : s + ".";
        }

        static string Reason(string said)
        {
            Match m;
            // the bridge said why already, before TIA Portal's text
            if ((m = Regex.Match(said, @"^TIA Portal refused this: (.*?) TIA Portal: " + Call, RegexOptions.Singleline)).Success) return m.Groups[1].Value;
            if ((m = Regex.Match(said, @"^TIA Portal could not generate blocks from the source\. (?!Fix the source)(.*?) Fix the source and call", RegexOptions.Singleline)).Success) return m.Groups[1].Value;
            if (said.IndexOf(Call + "GenerateBlocksFromSource'", StringComparison.Ordinal) >= 0) return SourceReason(said);

            if ((m = Regex.Match(said, @"needs the function right '([^']+)'")).Success)
                return "The user logged on to this project in TIA Portal may not do this: the right '" + m.Groups[1].Value + "' is missing";
            if ((m = Regex.Match(said, @"The engineering version '([^']+)' in line \d+, position \d+ is not supported")).Success)
                return "The change was made for TIA Portal " + m.Groups[1].Value + ", and the TIA Portal that is open does not take that version";
            if ((m = Regex.Match(said, @"The '([^']+)' attribute at the '(?:[\w.]+\.)?(\w+)' object .*? is not supported")).Success)
                return "The change gives a " + m.Groups[2].Value + " the property '" + m.Groups[1].Value + "', which this TIA Portal does not know";
            if ((m = Regex.Match(said, @"multilingual text with culture '([^']+)'")).Success)
                return "The change has texts in the language " + m.Groups[1].Value + ", which this project does not have";
            if ((m = Regex.Match(said, @"Missing '+(\w+)'+ identifier attribute")).Success)
                return "The change lacks the entry '" + m.Groups[1].Value + "', which this TIA Portal needs for a block";
            if (said.IndexOf("initialize it with values that are not allowed", StringComparison.Ordinal) >= 0)
                return "TIA Portal does not allow one of the values, for example the name, a number or an address (it does not say which)";
            if ((m = Regex.Match(said, @"([^\r\n]+?): The Openness import failed: ([^\r\n]+)$")).Success) return m.Groups[1].Value + ": " + m.Groups[2].Value;

            // anything else: TIA Portal's last line, where it puts the reason
            var last = said.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()).LastOrDefault(l => l.Length > 0);
            return last == null || last.StartsWith(Call, StringComparison.Ordinal) ? null : last;
        }

        /// <summary>The first error of TIA Portal's report on a source, with its line, and how many more there are. Its notes are not errors.</summary>
        static string SourceReason(string said)
        {
            var errors = new List<string>();
            foreach (Match m in Regex.Matches(said, "Generating block \"([^\"]+)\"\\.\\.\\.\\s+Interface: (.+?)(?=\\.?\\s{2,}|$)"))
                errors.Add("'" + m.Groups[1].Value + "': " + m.Groups[2].Value.TrimEnd('.'));
            foreach (Match m in Regex.Matches(said, @"Row 0*(\d+): (.+?)(?=\s+Row \d+:|$)", RegexOptions.Singleline))
            {
                var what = m.Groups[2].Value.Trim().TrimEnd('.');
                if (what.Contains("will be created with the") || Regex.IsMatch(what, @"^Block .+ could not be created$")) continue;
                errors.Add("line " + m.Groups[1].Value + ": " + what);
            }
            if (errors.Count == 0 && said.IndexOf("Unexpected file end", StringComparison.Ordinal) >= 0) errors.Add("it ends too early (an END_... is missing)");
            if (errors.Count == 0) return "TIA Portal could not make blocks from the source";
            return "The source has " + (errors.Count == 1 ? "an error" : errors.Count + " errors") + ". " + (errors.Count == 1 ? "" : "The first: ") + char.ToUpperInvariant(errors[0][0]) + errors[0].Substring(1);
        }
    }
}
