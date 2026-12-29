using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_edit_source: a few lines of an SCL block replaced, instead of the whole source written again (backlog item 25). It works on
    /// the source TIA Portal gives now. Each old text must be there exactly once, all the rest stays the same to the letter, and the new
    /// source goes the way of tia_write_source, with its guards, backup, review and compile messages.
    /// </summary>
    internal static class SourceEdit
    {
        internal sealed class Edit
        {
            public string Old, New, Region;
        }

        public static object Run(TiaSession session, PlcRef plc, string name, JsonArray editsJson, bool review)
        {
            var edits = Parse(editsJson);
            Safety.RefuseExisting(plc, name);
            var found = PlcOps.FindBlockOrType(plc, name);
            var waiting = !review ? new List<Staging.Item>()
                : Staging.Pending(plc).Where(i => i.Kind != Staging.Kinds.Tags && i.XmlKind != "tagtable" && i.XmlKind != "folder" && i.Targets.Contains(name, StringComparer.OrdinalIgnoreCase)).ToList();
            // still waiting for review: the edit goes into that change, so the user reviews and applies both at once
            var pending = waiting.LastOrDefault();
            if (pending != null && (waiting.Count > 1 || pending.Kind != Staging.Kinds.Source || pending.Targets.Count != 1 || (pending.SourceType ?? "scl") != "scl"))
                throw new UserError("Nothing was changed: '" + name + "' is part of " + (waiting.Count > 1 ? waiting.Count + " changes that wait" : "a change that waits") + " for review (" +
                                    string.Join(", ", waiting.Select(i => i.Id)) + "). Ask the user to apply or discard that first, then make this change.");
            if (pending == null)
            {
                if (found == null) throw new UserError(PlcOps.UnderSystemBlocks(plc, name) ?? "No block named '" + name + "' in " + plc.Label + ". Use tia_list_blocks.");
                if (PlcOps.IsKnowHowProtected(found)) throw new UserError(PlcOps.KnowHowProtected(name));
                var language = found.IsType ? "data type" : Late.Str(found.Item, "ProgrammingLanguage") ?? "";
                if (language != "SCL")
                    throw new UserError("Nothing was changed: '" + name + "' is not an SCL block (" + (language.Length == 0 ? "language unknown" : language) + "). " +
                                        (new[] { "LAD", "FBD", "STL" }.Contains(language) ? "Change its networks with tia_edit_networks."
                                         : language == "GRAPH" ? "The bridge does not change GRAPH blocks." : "Write it with tia_write_source."));
                name = Late.Str(found.Item, "Name") ?? name;
            }
            var before = pending != null ? Staging.Payload(pending) : PlcOps.GenerateSource(plc, found.Item, "scl");
            string after;
            List<string> changes;
            try { after = Apply(before, edits, out changes); }
            catch (UserError e) when (pending != null)
            { throw new UserError(e.Message + " This was looked up in the version of '" + name + "' that waits for review (" + pending.Id + "), not in the one in TIA Portal."); }

            string Units(string source) => string.Join(", ", PlcOps.DeclaredUnits(source).Select(u => u["kind"] + " " + u["name"]));
            if (Units(before) != Units(after))
                throw new UserError("Nothing was changed: with this change the source declares " + (Units(after).Length == 0 ? "no block" : Units(after)) + " instead of " + Units(before) +
                                    ". For a new name use tia_copy_block, for another kind of block tia_write_source.");
            var summary = name + ": " + string.Join("; ", changes);
            Dictionary<string, object> answer;
            if (pending != null)
            {
                Staging.UpdatePayload(pending, after, string.Join("; ", changes));
                answer = Staging.Staged(pending);
                answer["updated_pending_change"] = true;
            }
            else
            {
                var result = PlcOps.WriteSource(session, plc, after, null, "scl", keepSource: false, compile: true, review: review,
                                                tool: "tia_edit_source", reviewSummary: summary, basedOn: Fingerprint(before));
                answer = result as Dictionary<string, object> ?? new Dictionary<string, object> { ["result"] = result };
            }
            answer["changes"] = changes;
            if (Declaration(before) != Declaration(after))
                answer["interface_note"] = "The declaration part changed: the blocks that call '" + name + "' and its instance DBs have to be compiled too (tia_compile without 'block').";
            return answer;
        }

        static List<Edit> Parse(JsonArray json)
        {
            if (json == null || json.Count == 0) throw new UserError("Nothing was changed: 'edits' needs at least one entry with 'old_text' and 'new_text'.");
            var edits = new List<Edit>();
            for (var i = 0; i < json.Count; i++)
            {
                var o = json[i] as JsonObject;
                string Text(string key)
                {
                    if (o == null || !o.TryGetPropertyValue(key, out var v) || v == null) return null;
                    if (v is JsonValue value && value.TryGetValue<string>(out var text)) return text;
                    throw new UserError("Nothing was changed: '" + key + "' of edit " + (i + 1) + " must be text.");
                }
                var edit = new Edit { Old = Text("old_text"), New = Text("new_text"), Region = Text("region") };
                if (string.IsNullOrWhiteSpace(edit.Old)) throw new UserError("Nothing was changed: edit " + (i + 1) + " needs the 'old_text' to replace. To add lines, give a line that is there and repeat it in 'new_text'.");
                if (edit.New == null) throw new UserError("Nothing was changed: edit " + (i + 1) + " needs a 'new_text' (empty to remove the old text).");
                if (Plain(edit.Old) == Plain(edit.New)) throw new UserError("Nothing was changed: 'old_text' and 'new_text' of edit " + (i + 1) + " are the same.");
                edits.Add(edit);
            }
            return edits;
        }

        static string Plain(string text) => text.Replace("\r\n", "\n");

        /// <summary>The source with the edits in it. All of them are looked up in the source as it was; what is outside of them stays to the letter, its line ends too.</summary>
        internal static string Apply(string source, List<Edit> edits, out List<string> changes)
        {
            // line ends do not count when looking: where[i] is the place of the plain text's character i in the source
            var plain = new StringBuilder(source.Length);
            var where = new List<int>(source.Length + 1);
            for (var i = 0; i < source.Length; i++)
            {
                where.Add(i);
                if (source[i] == '\r' && i + 1 < source.Length && source[i + 1] == '\n') i++;
                plain.Append(source[i]);
            }
            where.Add(source.Length);
            var text = plain.ToString();
            var lineEnd = source.Contains("\r\n") ? "\r\n" : "\n";

            var places = new List<(int start, int end, string now, string said)>();
            for (var n = 0; n < edits.Count; n++)
            {
                var edit = edits[n];
                var which = edits.Count == 1 ? "the old text" : "the old text of edit " + (n + 1);
                var old = Plain(edit.Old);
                var (from, to) = edit.Region == null ? (0, text.Length) : RegionOf(text, edit.Region);
                var inside = edit.Region == null ? "" : " in the region '" + edit.Region.Trim() + "'";
                var hits = Hits(text, old, from, to);
                if (hits.Count == 0) throw new UserError("Nothing was changed: " + which + " is not there" + inside + "." + Nearly(text, old, from, to));
                if (hits.Count > 1)
                    throw new UserError("Nothing was changed: " + which + " is there " + hits.Count + " times" + inside + " (lines " + string.Join(", ", hits.Take(5).Select(h => LineOf(text, h))) +
                                        (hits.Count > 5 ? ", ..." : "") + "). Give more of the lines around it" + (edit.Region == null ? ", or the 'region' it is in." : "."));
                var start = hits[0];
                var end = start + old.Length;
                if ((start > 0 && Word(text[start - 1]) && Word(text[start])) || (end < text.Length && Word(text[end - 1]) && Word(text[end])))
                    throw new UserError("Nothing was changed: " + which + " begins or ends in the middle of a word in line " + LineOf(text, start) + ": " +
                                        text.Substring(LineStart(text, start), LineStop(text, end) - LineStart(text, start)).Trim() + ". Give whole words, best whole lines.");
                var first = LineOf(text, start);
                var last = LineOf(text, end - 1);
                places.Add((start, end, Plain(edit.New).Replace("\n", lineEnd), (first == last ? "line " + first : "lines " + first + " to " + last) + (edit.New.Length == 0 ? " removed" : " changed")));
            }
            places = places.OrderBy(p => p.start).ToList();
            for (var i = 1; i < places.Count; i++)
                if (places[i].start < places[i - 1].end) throw new UserError("Nothing was changed: two of the edits are about the same text (line " + LineOf(text, places[i].start) + "). Make one of them.");

            var result = new StringBuilder();
            var at = 0;
            foreach (var p in places)
            {
                result.Append(source, at, where[p.start] - at).Append(p.now);
                at = where[p.end];
            }
            result.Append(source, at, source.Length - at);
            changes = places.Select(p => p.said).ToList();
            return result.ToString();
        }

        static List<int> Hits(string text, string old, int from, int to)
        {
            var hits = new List<int>();
            for (var i = text.IndexOf(old, from, to - from, StringComparison.Ordinal); i >= 0; i = i + 1 < to ? text.IndexOf(old, i + 1, to - i - 1, StringComparison.Ordinal) : -1) hits.Add(i);
            return hits;
        }

        /// <summary>Why it was not found, when it is there with other blanks, tabs or capitals; else that the block may be another one by now.</summary>
        static string Nearly(string text, string old, int from, int to)
        {
            var words = Regex.Split(old.Trim(), @"\s+").Select(Regex.Escape);
            var match = new Regex(string.Join(@"\s+", words), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Match(text, from, to - from);
            return match.Success ? " It is there with other blanks, tabs or capital letters in line " + LineOf(text, match.Index) + ": copy it exactly as tia_read_block shows it."
                                 : " Someone may have changed the block since it was read: read it again with tia_read_block.";
        }

        static bool Word(char c) => char.IsLetterOrDigit(c) || c == '_';
        static int LineOf(string text, int at) { var line = 1; for (var i = 0; i < at; i++) if (text[i] == '\n') line++; return line; }
        static int LineStart(string text, int at) => at == 0 ? 0 : text.LastIndexOf('\n', at - 1) + 1;
        static int LineStop(string text, int at) => text.IndexOf('\n', at) is var i && i < 0 ? text.Length : i;

        static readonly Regex RegionLine = new Regex(@"^[ \t]*REGION\b[ \t]*(?<name>.*)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex EndRegionLine = new Regex(@"^[ \t]*END_REGION\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>From the REGION line to the end of its END_REGION line, with the regions inside it.</summary>
        static (int from, int to) RegionOf(string text, string name)
        {
            var wanted = name.Trim();
            var open = new Stack<(string name, int start)>();
            var found = new List<(int from, int to)>();
            foreach (var (start, line) in CodeLines(text))
            {
                if (EndRegionLine.IsMatch(line)) { if (open.Count > 0) { var r = open.Pop(); if (Is(r.name)) found.Add((r.start, start + line.Length)); } }
                else if (RegionLine.Match(line) is var m && m.Success) open.Push((m.Groups["name"].Value, start));
            }
            bool Is(string there) => string.Equals(there.Trim(), wanted, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(Regex.Replace(there, @"//.*$", "").Trim(), wanted, StringComparison.OrdinalIgnoreCase);
            if (found.Count == 1) return found[0];
            throw new UserError(found.Count == 0 ? "Nothing was changed: the block has no region '" + wanted + "'."
                : "Nothing was changed: the block has " + found.Count + " regions '" + wanted + "' (lines " + string.Join(", ", found.OrderBy(f => f.from).Select(f => LineOf(text, f.from))) + "). Leave 'region' out and give more of the lines around the text.");
        }

        /// <summary>The lines that begin outside of a comment of several lines. The name behind REGION is free text: an apostrophe or (* in it opens nothing.</summary>
        static IEnumerable<(int start, string line)> CodeLines(string text)
        {
            string closes = null;      // the end of the comment the line begins in
            for (var start = 0; start <= text.Length;)
            {
                var stop = LineStop(text, start);
                var line = text.Substring(start, stop - start);
                if (closes == null) yield return (start, line);
                if (closes != null || !RegionLine.IsMatch(line))
                    for (var i = 0; i < line.Length; i++)
                    {
                        if (closes != null)
                        {
                            var end = line.IndexOf(closes, i, StringComparison.Ordinal);
                            if (end < 0) break;
                            i = end + 1;
                            closes = null;
                        }
                        else if (line[i] == '\'' || line[i] == '"')
                        {
                            var quote = line[i];
                            for (i++; i < line.Length && line[i] != quote; i++) if (line[i] == '$') i++;
                        }
                        else if (i + 1 < line.Length && line[i] == '/' && line[i + 1] == '/') break;
                        else if (i + 1 < line.Length && line[i + 1] == '*' && (line[i] == '(' || line[i] == '/')) { closes = line[i] == '(' ? "*)" : "*/"; i++; }
                    }
                start = stop + 1;
            }
        }

        /// <summary>What is in front of BEGIN.</summary>
        static string Declaration(string source)
        {
            var text = Plain(source);
            foreach (var (start, line) in CodeLines(text)) if (Regex.IsMatch(line, @"^\s*BEGIN\b", RegexOptions.IgnoreCase)) return text.Substring(0, start);
            return "";
        }

        /// <summary>To see whether a block is still the one a waiting change was made from; blanks at the end of a line do not count.</summary>
        internal static string Fingerprint(string source)
        {
            var text = string.Join("\n", Plain(source).Split('\n').Select(l => l.TrimEnd())).TrimEnd('\n');
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }

        /// <summary>When it is applied: the waiting change holds the whole source, so what someone changed in the block since would be lost.</summary>
        internal static void RefuseChangedSince(PlcRef plc, Staging.Item item)
        {
            if (item.BasedOn == null) return;
            var name = item.Targets.FirstOrDefault();
            var found = PlcOps.FindBlockOrType(plc, name);
            if (found != null && !found.IsType && Late.Str(found.Item, "ProgrammingLanguage") == "SCL" && Fingerprint(PlcOps.GenerateSource(plc, found.Item, "scl")) == item.BasedOn) return;
            throw new UserError("Nothing was changed: '" + name + "' " + (found == null ? "is not there any more" : "was changed in TIA Portal since this change was made, and applying it would undo that") +
                                ". Discard this change and ask Claude to make it again on the block as it is now.");
        }
    }
}
