using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Title and comment of a block or a network, author, family and version of a block (item 60). Only what is named changes, in the
    /// block's XML; everything else is imported as it was exported. Seen on V20 (2026-12-30) with SCL, LAD, FBD, STL, GRAPH, a global and an instance DB.
    /// TIA Portal takes an author of 126 characters or version 255.255 without a word, and then the block neither compiles nor exports:
    /// such values are refused here.
    /// </summary>
    internal static class TextEdit
    {
        const string Nothing = " Nothing was changed.";
        const int LongestName = 125;        // author: 125 compiled, 126 did not
        const int HighestVersion = 99;

        internal sealed class Edit
        {
            public int? Network;            // null: the block itself
            public string What;             // title, comment, author, family, version
            public string Culture;          // title and comment; null: the language TIA Portal shows
            public string Text;
        }

        internal sealed class Result
        {
            public string Xml;
            public readonly List<string> Done = new List<string>();     // author: "" → "Test"
        }

        static IEnumerable<XElement> Kids(XElement e, string name) => e?.Elements().Where(x => x.Name.LocalName == name) ?? Enumerable.Empty<XElement>();
        static XElement Kid(XElement e, string name) => Kids(e, name).FirstOrDefault();

        internal static bool Is(JsonNode edit) => edit is JsonObject o && string.Equals(o["action"]?.ToString()?.Trim(), "text", StringComparison.OrdinalIgnoreCase);

        internal static List<Edit> ParseEdits(JsonArray edits)
        {
            var list = new List<Edit>();
            foreach (var node in edits)
            {
                if (!Is(node)) throw new UserError("'text' cannot stand in one call with other actions. Send it in a call of its own." + Nothing);
                var o = (JsonObject)node;
                if (o["part"] != null) throw new UserError("'text' is for a block or a network. The name and comment of a step belong to the step: replace that part." + Nothing);
                var at = Regex.Match(o["at"]?.ToString()?.Trim() ?? "", @"^(title|comment|author|family|version)(?:\s+([A-Za-z]{2,3}(?:-[A-Za-z0-9]+)+))?$", RegexOptions.IgnoreCase);
                if (!at.Success) throw new UserError("'text' needs 'at': title, comment (with a language if it is not the one TIA Portal shows: 'title de-DE'), author, family or version." + Nothing);
                var e = new Edit { What = at.Groups[1].Value.ToLowerInvariant(), Culture = at.Groups[2].Success ? at.Groups[2].Value : null };
                if (!(o["new"] is JsonNode text)) throw new UserError("'text' needs 'new': the " + e.What + ". An empty text takes it away." + Nothing);
                e.Text = text.ToString().Replace("\r\n", "\n").Trim();
                if (o["network"] != null)
                {
                    if (!int.TryParse(o["network"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var network)) throw new UserError("'network' must be a number; without it the block itself is meant." + Nothing);
                    e.Network = network;
                }
                var ofBlock = e.What != "title" && e.What != "comment";
                if (ofBlock && e.Network != null) throw new UserError("Only the block has " + (e.What == "author" ? "an " : "a ") + e.What + ", not a network: leave 'network' out." + Nothing);
                if (ofBlock && e.Culture != null) throw new UserError("The " + e.What + " has no language: leave '" + e.Culture + "' out." + Nothing);
                if (e.What != "comment" && e.Text.Contains("\n")) throw new UserError("The " + e.What + " is one line." + Nothing);
                if ((e.What == "author" || e.What == "family") && e.Text.Length > LongestName)
                    throw new UserError("The " + e.What + " has " + e.Text.Length + " characters, at most " + LongestName + " are possible: with more the block no longer compiles." + Nothing);
                if (e.What == "version") e.Text = Version(e.Text);
                var bad = e.Text.FirstOrDefault(c => c < ' ' && c != '\n' && c != '\t');
                if (bad != default(char)) throw new UserError("The " + e.What + " holds a character that cannot be written (code " + (int)bad + ")." + Nothing);
                list.Add(e);
            }
            return list;
        }

        static string Version(string text)
        {
            var parts = Regex.Match(text, @"^(\d{1,4})\.(\d{1,4})$");
            if (!parts.Success) throw new UserError("'" + text + "' is not a version: two numbers with a dot, for example 1.2." + Nothing);
            int major = int.Parse(parts.Groups[1].Value, CultureInfo.InvariantCulture), minor = int.Parse(parts.Groups[2].Value, CultureInfo.InvariantCulture);
            if (major > HighestVersion || minor > HighestVersion) throw new UserError("Version " + text + " is too high: at most " + HighestVersion + "." + HighestVersion + ". TIA Portal takes a higher one, but then the block may no longer compile." + Nothing);
            return major.ToString(CultureInfo.InvariantCulture) + "." + minor.ToString(CultureInfo.InvariantCulture);     // 01.02 comes back as 1.2
        }

        static string Header(string what) => "Header" + char.ToUpperInvariant(what[0]) + what.Substring(1);

        /// <summary>The attribute as TIA Portal means it: a version that is not written is 0.1.</summary>
        static string HeaderText(XElement block, string what) => Kid(Kid(block, "AttributeList"), Header(what))?.Value is string v && v.Length > 0 ? v : what == "version" ? "0.1" : "";

        static List<XElement> Items(XElement holder, string what) =>
            Kids(Kid(Kids(Kid(holder, "ObjectList"), "MultilingualText").FirstOrDefault(t => string.Equals((string)t.Attribute("CompositionName"), what, StringComparison.OrdinalIgnoreCase)), "ObjectList"), "MultilingualTextItem").ToList();

        /// <summary>What is filled in at the block itself, for the overview of tia_read_networks: title and comment by language.</summary>
        internal static Dictionary<string, object> Read(XElement block)
        {
            var info = new Dictionary<string, object>();
            foreach (var what in new[] { "title", "comment" })
            {
                var texts = Items(block, what).Where(i => SimaticMl.CultureOf(i) != null && !string.IsNullOrWhiteSpace(SimaticMl.CultureText(i)))
                                              .GroupBy(SimaticMl.CultureOf).ToDictionary(g => g.Key, g => (object)SimaticMl.CultureText(g.First()));
                if (texts.Count > 0) info[what] = texts;
            }
            foreach (var what in new[] { "author", "family", "version" })
                if (HeaderText(block, what) is string text && text.Length > 0) info[what] = text;
            return info;
        }

        /// <param name="shown">The language TIA Portal shows; null: not known.</param>
        /// <param name="project">The project's languages; empty: not known.</param>
        internal static Result Merge(string xml, IList<Edit> edits, string shown, IList<string> project)
        {
            var doc = XDocument.Parse(xml, LoadOptions.PreserveWhitespace);
            var block = NetworkEdit.BlockElement(doc);
            var units = NetworkEdit.Units(doc);
            var result = new Result();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in edits)
            {
                var holder = block;
                if (e.Network is int n)
                {
                    if (n < 1 || n > units.Count) throw new UserError("Network " + n + " does not exist (the block has " + units.Count + ")." + Nothing);
                    holder = units[n - 1];
                }
                var culture = e.What == "title" || e.What == "comment" ? Culture(e.Culture ?? shown, project) : null;
                var where = (e.Network == null ? "" : "network " + e.Network + " ") + e.What + (culture == null ? "" : " " + culture);
                if (!seen.Add(where)) throw new UserError("The " + where + " is given twice." + Nothing);
                var before = culture == null ? SetHeader(block, e.What, e.Text) : SetText(holder, e.What == "title" ? "Title" : "Comment", culture, e.Text);
                if (before.Replace("\r\n", "\n") == e.Text) continue;
                result.Done.Add(where + ": " + Said(before) + " → " + Said(e.Text));
            }
            if (result.Done.Count == 0) throw new UserError("The block says that already." + Nothing);
            NetworkEdit.Renumber(doc);
            result.Xml = doc.Declaration != null ? doc.Declaration + Environment.NewLine + doc.Root : doc.ToString(SaveOptions.None);
            return result;
        }

        static string Culture(string wanted, IList<string> project)
        {
            if (wanted == null) throw new UserError("The project's language could not be read: name it, for example 'title de-DE'." + Nothing);
            if (project == null || project.Count == 0) return wanted;       // TIA Portal refuses one that is not there
            return project.FirstOrDefault(p => string.Equals(p, wanted, StringComparison.OrdinalIgnoreCase))
                ?? throw new UserError("The project has no language '" + wanted + "'. It has: " + string.Join(", ", project) + "." + Nothing);
        }

        static string Said(string text)
        {
            text = Regex.Replace(text, @"\s+", " ").Trim();
            return text.Length == 0 ? "(empty)" : "\"" + (text.Length > 80 ? text.Substring(0, 79) + "…" : text) + "\"";
        }

        /// <summary>The attributes stand in the order of their names, as TIA Portal writes them.</summary>
        static string SetHeader(XElement block, string what, string text)
        {
            var before = HeaderText(block, what);
            if (before == text) return before;
            var list = Kid(block, "AttributeList") ?? throw new UserError("The block's properties could not be read." + Nothing);
            var name = Header(what);
            var own = Kid(list, name);
            if (own != null) { own.Value = text; return before; }
            var next = list.Elements().FirstOrDefault(e => string.CompareOrdinal(e.Name.LocalName, name) > 0);
            var now = new XElement(list.Name.Namespace + name, text);
            if (next != null) next.AddBeforeSelf(now); else list.Add(now);
            return before;
        }

        static string SetText(XElement holder, string what, string culture, string text)
        {
            var item = Items(holder, what).FirstOrDefault(i => string.Equals(SimaticMl.CultureOf(i), culture, StringComparison.OrdinalIgnoreCase));
            var before = item == null ? "" : SimaticMl.CultureText(item) ?? "";
            if (before.Replace("\r\n", "\n") == text) return before;
            var ns = holder.Name.Namespace;
            if (item != null)
            {
                var attributes = Kid(item, "AttributeList");
                var own = Kid(attributes, "Text");
                if (own != null) own.Value = text; else attributes.Add(new XElement(ns + "Text", text));
                return before;
            }
            var objects = Kid(holder, "ObjectList");
            if (objects == null) holder.Add(objects = new XElement(ns + "ObjectList"));
            var texts = Kids(objects, "MultilingualText").FirstOrDefault(t => (string)t.Attribute("CompositionName") == what);
            if (texts == null)
            {
                texts = new XElement(ns + "MultilingualText", new XAttribute("ID", "0"), new XAttribute("CompositionName", what));
                if (what == "Comment") objects.AddFirst(texts); else objects.Add(texts);        // the comment stands first, the title last
            }
            var items = Kid(texts, "ObjectList");
            if (items == null) texts.Add(items = new XElement(ns + "ObjectList"));
            items.Add(new XElement(ns + "MultilingualTextItem", new XAttribute("ID", "0"), new XAttribute("CompositionName", "Items"),
                new XElement(ns + "AttributeList", new XElement(ns + "Culture", culture), new XElement(ns + "Text", text))));
            return before;
        }

        public static object Apply(TiaSession session, PlcRef plc, string name, JsonArray editsJson, bool review)
        {
            var edits = ParseEdits(editsJson);
            Safety.RefuseExisting(plc, name);
            // a source that waits would be applied before or after this and take the texts away again
            if (review && Staging.Pending(plc).Any(i => i.Kind != Staging.Kinds.Xml && i.Targets.Contains(name, StringComparer.OrdinalIgnoreCase)))
                throw new UserError("Another change of '" + name + "' waits under Pending changes. Apply or discard it first." + Nothing);
            string fromImport = null;
            var xml = NetworkEdit.BlockXml(plc, name, review, out var found, out var pending, session, n => fromImport = n);
            List<string> project;
            try { project = session.ProjectCultures(); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Warn("The project's languages could not be read: " + e.Message); project = new List<string>(); }
            var merged = Merge(xml, edits, session.ShownCulture(), project);
            var what = string.Join("; ", merged.Done) + "; the logic unchanged";
            Dictionary<string, object> info;
            if (pending != null)
            {
                Staging.UpdatePayload(pending, merged.Xml, what);
                info = Staging.Staged(pending);
                info["updated_pending_change"] = true;
            }
            else
            {
                var result = PlcOps.ImportXml(session, plc, "block", merged.Xml, found.Folder, review: review, reviewSummary: name + ": " + what, tool: "tia_edit_networks");
                info = result as Dictionary<string, object> ?? new Dictionary<string, object> { ["result"] = result };
                if (!review) info["hint"] = "Compile the block (tia_compile with its name): TIA Portal marks it as changed.";
            }
            info["changes"] = merged.Done;
            if (fromImport != null) info["note"] = fromImport;
            return info;
        }
    }
}
