using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Backlog item 24: a source has one language, the editing language, and TIA Portal drops a replaced block's comments and titles in
    /// the others. Their texts go back only where it is certain: the same member (its whole path and data type) or the same network,
    /// with the same text in the editing language as before. Everything else is left out and named.
    /// </summary>
    internal static class OtherLanguages
    {
        internal sealed class Result
        {
            /// <summary>The block's XML with the texts back, or null when there is none to put back.</summary>
            public string Xml;
            public int Back;
            public readonly SortedSet<string> Languages = new SortedSet<string>(StringComparer.Ordinal);
            /// <summary>"speed (its en-US text is another one now)".</summary>
            public readonly List<string> Left = new List<string>();
        }

        /// <summary>One comment or title: whose it is, and its texts.</summary>
        sealed class Carrier
        {
            public string Key, Label, Type = "";
            public XElement Owner, Element;      // Element: null when the owner has no such text at all
            public bool Title;                   // a MultilingualText of the block or a network, not a member's comment
            public Dictionary<string, string> Texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public string Text(string culture) => Texts.TryGetValue(culture, out var t) ? Regex.Replace(t ?? "", @"\s+", " ").Trim() : "";
        }

        static string L(XElement e) => e.Name.LocalName;
        static XElement Kid(XElement e, string name) => e?.Elements().FirstOrDefault(x => L(x) == name);

        public static Result PutBack(string before, string after, string editing)
        {
            var result = new Result();
            var old = XDocument.Parse(before, LoadOptions.PreserveWhitespace);
            var now = XDocument.Parse(after, LoadOptions.PreserveWhitespace);
            var there = Carriers(now, old).GroupBy(c => c.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            foreach (var same in Carriers(old, now).GroupBy(c => c.Key, StringComparer.Ordinal))
            {
                there.TryGetValue(same.Key, out var targets);
                foreach (var c in same)
                {
                    var others = c.Texts.Where(t => !string.Equals(t.Key, editing, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(t.Value)).ToList();
                    if (targets?.Count == 1) others.RemoveAll(t => targets[0].Text(t.Key).Length > 0);      // the new block has one already (from a data type)
                    if (others.Count == 0) continue;
                    var why = targets == null ? "not in the new block, or not certain which one it is"
                        : same.Count() > 1 || targets.Count > 1 ? "more than one with this name"
                        : c.Type != targets[0].Type ? "its data type is another one now"
                        : c.Text(editing) != targets[0].Text(editing) ? "its " + editing + " text is another one now" : null;
                    if (why != null) { result.Left.Add(c.Label + " (" + why + ")"); continue; }
                    foreach (var t in others)
                    {
                        Put(targets[0], c, t.Key, t.Value);
                        result.Back++;
                        result.Languages.Add(t.Key);
                    }
                }
            }
            if (result.Back == 0) return result;
            NetworkEdit.Renumber(now);
            result.Xml = now.Declaration != null ? now.Declaration + Environment.NewLine + now.Root.ToString(SaveOptions.DisableFormatting) : now.ToString(SaveOptions.DisableFormatting);
            return result;
        }

        static XElement Root(XDocument doc) => doc.Root?.Elements().FirstOrDefault(e => L(e).StartsWith("SW.", StringComparison.Ordinal));

        static List<Carrier> Carriers(XDocument doc, XDocument other)
        {
            var list = new List<Carrier>();
            var block = Root(doc);
            if (block == null) return list;
            void Titles(XElement owner, string key, string label)
            {
                var texts = Kid(owner, "ObjectList")?.Elements().Where(e => L(e) == "MultilingualText").ToList() ?? new List<XElement>();
                foreach (var name in new[] { "Title", "Comment" })
                {
                    var element = texts.FirstOrDefault(t => (string)t.Attribute("CompositionName") == name);
                    list.Add(new Carrier { Key = key + "|" + name, Label = name.ToLowerInvariant() + " of " + label, Owner = owner, Element = element, Title = true, Texts = TextsOf(element, "MultilingualTextItem") });
                }
            }
            Titles(block, "block", "the block");
            var units = Units(block);
            var contents = units.Select(Content).ToList();
            var otherContents = Units(Root(other)).Select(Content).ToList();
            for (var i = 0; i < units.Count; i++)
            {
                // an SCL block is one unit whose code may change; of several networks each is known by its content, never by its place
                var one = units.Count == 1 && otherContents.Count == 1;
                var certain = one || (contents.Count(c => c == contents[i]) == 1 && otherContents.Count(c => c == contents[i]) == 1);
                Titles(units[i], one ? "network" : certain ? "network|" + contents[i] : "network?|" + i + "|" + doc.GetHashCode(), "network " + (i + 1));
            }
            var sections = Kid(Kid(Kid(block, "AttributeList"), "Interface"), "Sections");
            foreach (var section in sections?.Elements().Where(e => L(e) == "Section") ?? Enumerable.Empty<XElement>())
                foreach (var member in section.Elements().Where(e => L(e) == "Member")) Members(list, member, "member|" + (string)section.Attribute("Name"), "");
            return list;
        }

        /// <summary>A member's comment, its array elements' and those of the members inside it (not of a data type's: they are the type's).</summary>
        static void Members(List<Carrier> list, XElement member, string key, string path)
        {
            var name = (string)member.Attribute("Name") ?? "";
            key += "\n" + name;
            path = path.Length == 0 ? name : path + "." + name;
            var type = (string)member.Attribute("Datatype") ?? "";
            void Add(XElement owner, string k, string label)
            {
                var comment = Kid(owner, "Comment");
                if ((string)comment?.Attribute("Informative") == "true") return;
                list.Add(new Carrier { Key = k, Label = label, Type = type, Owner = owner, Element = comment, Texts = TextsOf(comment, "MultiLanguageText") });
            }
            Add(member, key, path);
            foreach (var sub in member.Elements().Where(e => L(e) == "Subelement")) Add(sub, key + "[" + (string)sub.Attribute("Path") + "]", path + "[" + (string)sub.Attribute("Path") + "]");
            foreach (var inner in member.Elements().Where(e => L(e) == "Member")) Members(list, inner, key, path);
        }

        static List<XElement> Units(XElement block) => Kid(block, "ObjectList")?.Elements().Where(e => L(e) == "SW.Blocks.CompileUnit").ToList() ?? new List<XElement>();

        static string Content(XElement unit) =>
            Regex.Replace(Kid(Kid(unit, "AttributeList"), "NetworkSource")?.ToString(SaveOptions.DisableFormatting) ?? "", "\\s+UId=\"\\d+\"|>\\s+(?=<)", m => m.Value[0] == '>' ? ">" : "");

        static Dictionary<string, string> TextsOf(XElement element, string item)
        {
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in element?.Descendants().Where(d => L(d) == item) ?? Enumerable.Empty<XElement>())
                if (SimaticMl.CultureOf(e) is string culture) texts[culture] = SimaticMl.CultureText(e);
            return texts;
        }

        static void Put(Carrier to, Carrier from, string culture, string text)
        {
            var owner = to.Owner;
            if (!to.Title)
            {
                var ns = owner.Name.Namespace;
                if (to.Element == null)
                {
                    to.Element = new XElement(ns + "Comment");
                    if (Kid(owner, "AttributeList") is XElement attributes) attributes.AddAfterSelf(to.Element);
                    else owner.AddFirst(to.Element);
                }
                var item = to.Element.Elements().FirstOrDefault(e => string.Equals(SimaticMl.CultureOf(e), culture, StringComparison.OrdinalIgnoreCase));
                if (item != null) item.Value = text;
                else to.Element.Add(new XElement(ns + "MultiLanguageText", new XAttribute("Lang", culture), text));
                return;
            }
            var none = owner.Name.Namespace;
            if (to.Element == null)
            {
                var list = Kid(owner, "ObjectList");
                if (list == null) owner.Add(list = new XElement(none + "ObjectList"));
                to.Element = new XElement(none + "MultilingualText", new XAttribute("ID", "0"), new XAttribute("CompositionName", (string)from.Element.Attribute("CompositionName")), new XElement(none + "ObjectList"));
                // seen in every export: the block's comment first and its title last, a network's comment before its title
                if ((string)from.Element.Attribute("CompositionName") == "Comment") list.AddFirst(to.Element); else list.Add(to.Element);
            }
            var items = Kid(to.Element, "ObjectList");
            if (items == null) to.Element.Add(items = new XElement(none + "ObjectList"));
            var there = items.Elements().FirstOrDefault(e => string.Equals(SimaticMl.CultureOf(e), culture, StringComparison.OrdinalIgnoreCase));
            if (there == null)
                items.Add(there = new XElement(none + "MultilingualTextItem", new XAttribute("ID", "0"), new XAttribute("CompositionName", "Items"),
                    new XElement(none + "AttributeList", new XElement(none + "Culture", culture), new XElement(none + "Text"))));
            var values = Kid(there, "AttributeList");
            if (Kid(values, "Text") is XElement value) value.Value = text; else values.Add(new XElement(none + "Text", text));
        }
    }
}
