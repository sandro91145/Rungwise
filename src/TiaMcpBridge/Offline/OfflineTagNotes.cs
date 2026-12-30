using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Offline
{
    /// <summary>
    /// Technicians read tag comments (reviewer, 2026-12-18): where an offline answer names a PLC tag, its address and comment
    /// from the tag table are added once per tag, in a short "tag_notes" section, instead of next to every line.
    /// </summary>
    internal static class OfflineTagNotes
    {
        const int MaxTags = 40, MaxComment = 80;

        sealed class Tag { public string Name, Address, Comment, Type, Table; }

        /// <summary>The PLC's tags with their addresses, for a search by address.</summary>
        internal static IEnumerable<KeyValuePair<string, Viewer.TagAt>> AddressesOf(OfflineExport export, string plc) =>
            TagsOf(export, plc).Select(t => new KeyValuePair<string, Viewer.TagAt>(t.Key, new Viewer.TagAt { Address = t.Value.Address, Type = t.Value.Type }));

        /// <summary>Comment and data type of every tag of the PLC, by name.</summary>
        internal static Dictionary<string, (string comment, string type)> CommentsOf(OfflineExport export, string plc) =>
            TagsOf(export, plc).ToDictionary(t => t.Key, t => (string.IsNullOrWhiteSpace(t.Value.Comment) ? null : t.Value.Comment, t.Value.Type), StringComparer.OrdinalIgnoreCase);

        /// <summary>As many different names in one table or data type with the same comment, and the comment says nothing about any of them ("!* Additional sensor 1").</summary>
        internal const int SaysNothing = 5;

        /// <summary>The comments of this PLC's tags that say nothing, because many tags of one table share them.</summary>
        internal static HashSet<string> EmptyWords(OfflineExport export, string plc) =>
            new HashSet<string>(TagsOf(export, plc).Values.Where(t => t.Comment != null).GroupBy(t => t.Table + "\u0001" + t.Comment, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() >= SaysNothing).Select(g => g.First().Comment), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The short name of the device behind each tag with a data type: "Robot_1_PI_APPL" → "Robot_1", when other such tags end in
        /// the same words. Two tags of one data type that would get the same short name both keep their whole one.
        /// </summary>
        internal static Dictionary<string, string> ShortNames(OfflineExport export, string plc) =>
            Shortened(TagsOf(export, plc).Values.Where(t => (t.Type ?? "").IndexOf('"') >= 0).Select(t => (t.Name, t.Type)).ToList());

        internal static Dictionary<string, string> Shortened(IList<(string name, string type)> tags)
        {
            // the last words of a name, one more each time: "_APPL", "_PI_APPL"
            IEnumerable<string> Endings(string name)
            {
                for (var at = name.LastIndexOf('_'); at > 0; at = name.LastIndexOf('_', at - 1))
                {
                    var word = name.Substring(at + 1).Split('_')[0];
                    if (word.Length == 0 || word.Any(char.IsDigit)) yield break;            // a number tells the devices apart
                    yield return name.Substring(at);
                }
            }
            var shared = new HashSet<string>(tags.SelectMany(t => Endings(t.name)).GroupBy(e => e, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in tags) result[t.name] = Endings(t.name).TakeWhile(shared.Contains).LastOrDefault() is string end ? t.name.Substring(0, t.name.Length - end.Length) : t.name;
            foreach (var same in tags.GroupBy(t => t.type + "\u0001" + result[t.name], StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
                foreach (var t in same) result[t.name] = t.name;
            return result;
        }

        static readonly ConditionalWeakTable<OfflineExport, Dictionary<string, Dictionary<string, Tag>>> Cache =
            new ConditionalWeakTable<OfflineExport, Dictionary<string, Dictionary<string, Tag>>>();

        /// <summary>The tags of one PLC with address and comment (the export's language first), read once per opened export.</summary>
        static Dictionary<string, Tag> TagsOf(OfflineExport export, string plc)
        {
            var perPlc = Cache.GetValue(export, _ => new Dictionary<string, Dictionary<string, Tag>>(StringComparer.OrdinalIgnoreCase));
            lock (perPlc)
            {
                if (perPlc.TryGetValue(plc, out var known)) return known;
                var result = new Dictionary<string, Tag>(StringComparer.OrdinalIgnoreCase);
                foreach (var table in export.Items.Where(i => i.Plc == plc && i.IsTagTable && !i.IsLibraryLink))
                {
                    try
                    {
                        foreach (var t in OfflineExport.LoadXml(table.FullPath).Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcTag"))
                        {
                            var list = t.Elements().FirstOrDefault(x => x.Name.LocalName == "AttributeList");
                            var name = list?.Elements().FirstOrDefault(x => x.Name.LocalName == "Name")?.Value;
                            if (string.IsNullOrEmpty(name)) continue;
                            var items = t.Descendants().Where(e => e.Name.LocalName == "MultilingualTextItem")
                                .Select(i => new
                                {
                                    Culture = i.Descendants().FirstOrDefault(x => x.Name.LocalName == "Culture")?.Value,
                                    Text = i.Descendants().FirstOrDefault(x => x.Name.LocalName == "Text")?.Value,
                                })
                                .Where(i => !string.IsNullOrWhiteSpace(i.Text)).ToList();
                            var shown = items.FirstOrDefault(i => string.Equals(i.Culture, export.Language, StringComparison.OrdinalIgnoreCase)) ?? items.FirstOrDefault();
                            result[name] = new Tag
                            {
                                Name = name, Table = table.Name,
                                Address = list.Elements().FirstOrDefault(x => x.Name.LocalName == "LogicalAddress")?.Value?.Replace(" ", ""),
                                Type = list.Elements().FirstOrDefault(x => x.Name.LocalName == "DataTypeName")?.Value,
                                Comment = shown == null ? null : OfflineLanguage.Marked(Regex.Replace(shown.Text.Trim(), @"\s+", " "), shown.Culture, export.Language),
                            };
                        }
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException)) { }
                }
                perPlc[plc] = result;
                return result;
            }
        }

        static readonly ConditionalWeakTable<OfflineExport, Dictionary<string, Dictionary<string, string>>> ConstantCache =
            new ConditionalWeakTable<OfflineExport, Dictionary<string, Dictionary<string, string>>>();

        /// <summary>The PLC's user constants (MAX_SPEED = 1500) from its tag tables, read once per opened export (reviewer, 2026-12-18).</summary>
        internal static Dictionary<string, string> ConstantsOf(OfflineExport export, string plc)
        {
            var perPlc = ConstantCache.GetValue(export, _ => new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase));
            lock (perPlc)
            {
                if (perPlc.TryGetValue(plc ?? "", out var known)) return known;
                var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var table in export.Items.Where(i => i.Plc == plc && i.IsTagTable && !i.IsLibraryLink && (i.Constants ?? 0) > 0))
                {
                    try
                    {
                        foreach (var c in OfflineExport.LoadXml(table.FullPath).Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcUserConstant"))
                        {
                            var list = c.Elements().FirstOrDefault(x => x.Name.LocalName == "AttributeList");
                            var name = list?.Elements().FirstOrDefault(x => x.Name.LocalName == "Name")?.Value;
                            var value = list?.Elements().FirstOrDefault(x => x.Name.LocalName == "Value")?.Value?.Trim();
                            if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(value)) result[name] = value;
                        }
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException)) { }
                }
                perPlc[plc ?? ""] = result;
                return result;
            }
        }

        static readonly Regex ConstantToken = new Regex(@"""(?<q>[^""\r\n]{1,128})""|(?<![\w#%."".])(?<n>[A-Za-z_]\w*)(?![\w""#(])", RegexOptions.Compiled);

        /// <summary>"x &gt; "MAX_SPEED"" → "x &gt; "MAX_SPEED" (=1500)": each user constant named in a text gets its value once.</summary>
        internal static string WithValues(string text, Dictionary<string, string> constants)
        {
            if (string.IsNullOrEmpty(text) || constants == null || constants.Count == 0) return text;
            var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return ConstantToken.Replace(text, m =>
            {
                var name = m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["n"].Value;
                return constants.TryGetValue(name, out var value) && done.Add(name) && !text.Contains(m.Value + " (=") ? m.Value + " (=" + value + ")" : m.Value;
            });
        }

        static readonly Regex Lead = new Regex(@"^([^,(""\r\n]{1,128}?) ?(?:\(|,)", RegexOptions.Compiled);
        static readonly Regex Quoted = new Regex(@"""([^""\r\n]{1,128})""", RegexOptions.Compiled);

        /// <summary>
        /// Adds "tag_notes" to an answer: every PLC tag it names ("Tag", "Tag".x, or a value that is exactly a tag's name), in the
        /// order first named, with "%Q10.0 // comment". Nothing is added when the answer names no tag.
        /// </summary>
        public static Dictionary<string, object> Add(Dictionary<string, object> answer, OfflineExport export, string plc)
        {
            if (answer == null || export == null || string.IsNullOrEmpty(plc)) return answer;
            var tags = TagsOf(export, plc);
            if (tags.Count == 0) return answer;
            var named = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Note(string name)
            {
                // the tag as the project writes it, not as the user typed it (2026-12-21: "vanne ouverte/ç" for "Vanne ouverte/Ç")
                if (name != null && tags.TryGetValue(name, out var tag) && seen.Add(tag.Name)) named.Add(tag.Name);
            }
            void Walk(object value, int depth)
            {
                if (depth > 12 || value == null) return;
                if (value is string s)
                {
                    Note(s.Trim());
                    var lead = Lead.Match(s);                         // never_used: "Name (%I1.0), Table"
                    if (lead.Success) Note(lead.Groups[1].Value);
                    foreach (Match m in Quoted.Matches(s)) Note(m.Groups[1].Value);
                }
                else if (value is IDictionary dict) foreach (DictionaryEntry e in dict) { if (!"tag_notes".Equals(e.Key)) Walk(e.Value, depth + 1); }
                else if (value is IEnumerable list) foreach (var item in list) Walk(item, depth + 1);
            }
            Walk(answer, 0);
            if (named.Count == 0) return answer;
            answer["tag_notes"] = named.Take(MaxTags).ToDictionary(n => n, n => (object)Describe(tags[n]), StringComparer.Ordinal);
            if (named.Count > MaxTags) answer["tag_notes_more"] = "Address and comment of the first " + MaxTags + " of " + named.Count + " tags named.";
            return answer;
        }

        static readonly Regex Operand = new Regex(@"(?<own>#)?(?<path>(?:""[^""\r\n]+""|(?<=#)\w+)(?:\.(?:""[^""\r\n]+""|\w+)|\[[^\]\r\n]*\])*)", RegexOptions.Compiled);
        static readonly ConditionalWeakTable<OfflineExport, Dictionary<string, Dictionary<string, string>>> MemberCache =
            new ConditionalWeakTable<OfflineExport, Dictionary<string, Dictionary<string, string>>>();

        /// <summary>The comments of a block's or DB's members by path ("Drive.speed"), without array indexes.</summary>
        internal static void MemberComments(Viewer.BlockDocument doc, Dictionary<string, string> into)
        {
            var path = new List<string>();
            foreach (var m in doc.Interface.Where(m => !m.IsSection && m.Depth >= 1 && m.Name != null))
            {
                if (path.Count >= m.Depth) path.RemoveRange(m.Depth - 1, path.Count - m.Depth + 1);
                path.Add(m.Name);
                if (!string.IsNullOrWhiteSpace(m.Comment)) into[string.Join(".", path)] = m.Comment;
            }
        }

        /// <summary>
        /// The comment of the first tag, DB member or own member (#x) a comparison names, for its unit (a planted fault, 2026-12-28:
        /// a tag in bar compared with 6000). Null when it has none.
        /// </summary>
        internal static string CommentIn(string text, OfflineExport export, string plc, Dictionary<string, string> own)
        {
            foreach (Match m in Operand.Matches(text ?? ""))
            {
                var path = Regex.Replace(m.Groups["path"].Value, @"\[[^\]]*\]", "").Replace("\"", "");
                string comment = null;
                if (m.Groups["own"].Success) own.TryGetValue(path, out comment);
                else if (TagsOf(export, plc).TryGetValue(path, out var tag)) comment = tag.Comment;
                else if (path.IndexOf('.') is var dot && dot > 0) MembersOf(export, plc, path.Substring(0, dot)).TryGetValue(path.Substring(dot + 1), out comment);
                if (string.IsNullOrWhiteSpace(comment)) continue;
                comment = Regex.Replace(comment.Trim(), @"\s+", " ");
                return comment.Length > MaxComment ? comment.Substring(0, MaxComment - 1) + "…" : comment;
            }
            return null;
        }

        static Dictionary<string, string> MembersOf(OfflineExport export, string plc, string db)
        {
            var perDb = MemberCache.GetValue(export, _ => new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase));
            lock (perDb)
            {
                if (perDb.TryGetValue(plc + "|" + db, out var known)) return known;
                var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var item = export.Items.FirstOrDefault(i => i.Plc == plc && (i.Type == "GlobalDB" || i.Type == "InstanceDB") && !i.IsLibraryLink && !i.Lines.HasValue && string.Equals(i.Name, db, StringComparison.OrdinalIgnoreCase));
                try { if (item != null) MemberComments(Viewer.SimaticMl.Parse(OfflineExport.ReadText(item.FullPath), item.TextLanguage), result); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { /* no comment then; offline_open lists the file */ }
                return perDb[plc + "|" + db] = result;
            }
        }

        static string Describe(Tag t)
        {
            var comment = t.Comment == null ? null : t.Comment.Length > MaxComment ? t.Comment.Substring(0, MaxComment - 1) + "…" : t.Comment;
            return ((t.Address ?? "no address") + (comment == null ? "" : " // " + comment)).Trim();
        }
    }
}
