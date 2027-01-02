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
    /// Reading and replacing single steps and transitions of a GRAPH block. The block is exported, the one element is exchanged in the
    /// text (everything else stays character for character) and the whole block is imported again, as for networks.
    /// One step with its transition is put in or taken out where no branch and no jump begins (item 59): the connection is split or joined,
    /// and their structures in the interface come and go with them. TIA Portal does not remove these by itself and says nothing.
    /// Tried on V20 and V21 (2026-12-30): step numbers with gaps, comments, texts in three languages and times come back unchanged. A step
    /// renamed only in the sequence leaves its old structure in the interface, and the block still compiles: the member is renamed too.
    /// </summary>
    internal static class GraphEdit
    {
        internal sealed class Edit
        {
            public string Part;     // S7 or T3
            public string Xml;      // the whole <Step> or <Transition>; insert_after: a <Step> and its <Transition>
            public string Action = "replace";
        }

        internal sealed class Result
        {
            public string Xml;
            public List<string> Parts = new List<string>();      // "S2 (Fill)"
            public List<string> Renamed = new List<string>();    // "Fill → Fill_Tank"
            public string Structure;    // "S31 (Rinse) and T7 (Rinsed) added after T3"
        }

        const string Nothing = " Nothing was changed.";

        internal static bool IsGraph(string language) => string.Equals(language, "GRAPH", StringComparison.OrdinalIgnoreCase);

        /// <summary>"s7" and " T3 " as S7 and T3.</summary>
        internal static string Key(string part)
        {
            var m = Regex.Match((part ?? "").Trim(), @"^([ST])0*(\d{1,9})$", RegexOptions.IgnoreCase);
            if (!m.Success) throw new UserError("'" + part + "' is not a part of a sequence. Use S and the step's number or T and the transition's number, for example S7 or T3.");
            return m.Groups[1].Value.ToUpperInvariant() + m.Groups[2].Value;
        }

        // ------------------------------------------------------------- read

        /// <summary>Without parts an overview of the sequence, otherwise the elements as they stand in the export.</summary>
        internal static Dictionary<string, object> Read(Dictionary<string, object> result, string xml, string name, string parts, string onlyRead, string culture = null)
        {
            if (string.IsNullOrWhiteSpace(parts))
            {
                var graph = SimaticMl.Parse(xml, culture).Graph ?? throw new UserError("The sequence of '" + name + "' could not be read. Use tia_read_block.");
                List<string> Uses(Network n) => n?.Graph?.Operands.Values.Select(o => o.Text).Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList() ?? new List<string>();
                result["steps"] = graph.Sequences.SelectMany(q => q.Steps.OrderBy(s => s.Number).Select(s =>
                {
                    var row = new Dictionary<string, object> { ["step"] = "S" + s.Number, ["name"] = s.Name };
                    if (s.Init) row["initial"] = true;
                    if (s.Actions.Count > 0) row["actions"] = s.Actions.Count;
                    var interlock = s.Interlocks.SelectMany(Uses).ToList();
                    if (interlock.Count > 0) row["interlock"] = interlock;
                    var supervision = s.Supervisions.SelectMany(Uses).ToList();
                    if (supervision.Count > 0) row["supervision"] = supervision;
                    row["transitions_after"] = GraphLayout.TransitionsAfter(q, s.Number).Select(t => "T" + t.Number).ToList();
                    return row;
                })).ToList();
                result["transitions"] = graph.Sequences.SelectMany(q => q.Transitions.OrderBy(t => t.Number))
                    .Select(t => new Dictionary<string, object> { ["transition"] = "T" + t.Number, ["name"] = t.Name, ["operands"] = Uses(t.Condition) }).ToList();
                result["hint"] = onlyRead ?? "Read a step or transition with part, e.g. 'S7,T3', then change it with tia_edit_networks.";
                return result;
            }
            var keys = parts.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Key).Distinct().ToList();
            if (keys.Count > NetworkEdit.MaxNetworksPerRead) throw new UserError("At most " + NetworkEdit.MaxNetworksPerRead + " steps and transitions at once.");
            var found = keys.Select(k => { var (start, length) = Find(xml, k); return new Dictionary<string, object> { ["part"] = k, ["xml"] = xml.Substring(start, length) }; }).ToList();
            if (found.Sum(f => ((string)f["xml"]).Length) > NetworkEdit.MaxNetworkBytes) throw new UserError("That is too long for one answer. Read fewer steps and transitions at once.");
            result["parts"] = found;
            result["hint"] = onlyRead ?? "To change it, send the whole element, changed, to tia_edit_networks with action replace and the same part.";
            return result;
        }

        static string Namespace(string xml) =>
            XDocument.Parse(xml).Descendants().FirstOrDefault(e => e.Name.LocalName == "Graph")?.Name.NamespaceName
            ?? throw new UserError("What TIA Portal exported holds no sequence." + Nothing);

        /// <summary>Where the element stands in the text. Steps and transitions never lie inside one another, and "&lt;" in a text is written &amp;lt;.</summary>
        static (int start, int length) Find(string xml, string key)
        {
            var element = key[0] == 'S' ? "Step" : "Transition";
            var found = Regex.Matches(xml, "<" + element + @"(?=\s)[^<>]*?\sNumber=""" + key.Substring(1) + @"""[^<>]*>").Cast<Match>().ToList();
            var what = (key[0] == 'S' ? "step " : "transition ") + key;
            if (found.Count == 0) throw new UserError("There is no " + what + " in this block. tia_read_networks without part lists the steps and transitions." + Nothing);
            if (found.Count > 1) throw new UserError("The block has more than one " + what + ". Change it in TIA Portal's GRAPH editor." + Nothing);
            var close = "</" + element + ">";
            var end = found[0].Value.EndsWith("/>", StringComparison.Ordinal) ? found[0].Index + found[0].Length : xml.IndexOf(close, found[0].Index, StringComparison.Ordinal) + close.Length;
            return (found[0].Index, end - found[0].Index);
        }

        // ------------------------------------------------------------- edit

        internal static bool HasPart(JsonArray edits) => edits != null && edits.Any(e => e is JsonObject o && o["part"] != null);

        internal static List<Edit> ParseEdits(JsonArray edits)
        {
            var list = new List<Edit>();
            foreach (var node in edits)
            {
                var o = node as JsonObject;
                var part = o?["part"]?.ToString();
                if (string.IsNullOrWhiteSpace(part) || o["network"] != null) throw new UserError("In a GRAPH block every edit needs 'part' (S7 or T3) and no 'network'." + Nothing);
                var action = o["action"]?.ToString()?.Trim().ToLowerInvariant();
                if (action != "replace" && action != "insert_after" && action != "delete")
                    throw new UserError("In a GRAPH block the actions 'replace', 'insert_after' and 'delete' work. Branches and jumps are changed in TIA Portal's GRAPH editor." + Nothing);
                var xml = o["xml"]?.ToString();
                if (string.IsNullOrWhiteSpace(xml) && action != "delete")
                    throw new UserError("The edit of " + part + " needs 'xml': " + (action == "replace" ? "the whole element from tia_read_networks, changed." : NewParts) + Nothing);
                list.Add(new Edit { Part = Key(part), Xml = xml, Action = action });
            }
            if (list.Count > 1 && list.Any(e => e.Action != "replace"))
                throw new UserError("A step is added or taken out alone: give that edit in a call of its own." + Nothing);
            var twice = list.GroupBy(e => e.Part).FirstOrDefault(g => g.Count() > 1);
            if (twice != null) throw new UserError(twice.Key + " is changed twice. Give one edit for each step or transition." + Nothing);
            return list;
        }

        /// <summary>Exchanges the elements in the block's XML (pure; tested without TIA Portal).</summary>
        internal static Result Merge(string xml, IList<Edit> edits)
        {
            var ns = Namespace(xml);
            var result = new Result { Xml = xml };
            foreach (var edit in edits)
            {
                var part = Key(edit.Part);
                if (edit.Action == "insert_after") { Insert(result, part, edit.Xml, ns); continue; }
                if (edit.Action == "delete") { Delete(result, part); continue; }
                var (start, length) = Find(result.Xml, part);
                var old = Element(result.Xml.Substring(start, length), ns);
                XElement now;
                try { now = XElement.Parse(edit.Xml.Trim(), LoadOptions.PreserveWhitespace); }
                catch (System.Xml.XmlException e) { throw new UserError("The xml for " + part + " is not valid XML: " + e.Message + Nothing); }
                Fit(now, ns);
                Check(part, old, now);
                KeepOtherLanguages(old, now);
                string before = (string)old.Attribute("Name"), after = (string)now.Attribute("Name");
                result.Xml = result.Xml.Substring(0, start) + Text(now, ns) + result.Xml.Substring(start + length);
                result.Parts.Add(part + " (" + after + ")");
                if (before != after)
                {
                    result.Xml = Rename(result.Xml, part, before, after);
                    result.Renamed.Add(before + " → " + after);
                }
            }
            if (XNode.DeepEquals(XDocument.Parse(xml), XDocument.Parse(result.Xml))) throw new UserError("The xml is the same as in the block." + Nothing);
            return result;
        }

        static XElement Element(string text, string ns) =>
            (XElement)XElement.Parse("<x xmlns=\"" + ns + "\">" + text + "</x>", LoadOptions.PreserveWhitespace).FirstNode;

        static void Fit(XElement e, string ns)
        {
            foreach (var d in e.DescendantsAndSelf().ToList())
            {
                d.Name = XName.Get(d.Name.LocalName, ns);
                d.Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
            }
        }

        /// <summary>The element without its namespace: it is the one of the Graph element around it.</summary>
        static string Text(XElement e, string ns) => e.ToString(SaveOptions.DisableFormatting).Replace(" xmlns=\"" + ns + "\"", "");

        static IEnumerable<XElement> Kids(XElement e, string name) => e?.Elements().Where(x => x.Name.LocalName == name) ?? Enumerable.Empty<XElement>();

        static void Check(string part, XElement old, XElement now)
        {
            if (now.Name.LocalName != old.Name.LocalName)
                throw new UserError("The xml for " + part + " must be one <" + old.Name.LocalName + "> element (as returned by tia_read_networks), not <" + now.Name.LocalName + ">." + Nothing);
            // the number is what the connections and the instance DB go by; the initial step is the structure of the sequence
            foreach (var fixedOne in new[] { "Number", "Init", "IsMissing" })
                if (((string)now.Attribute(fixedOne) ?? "false") != ((string)old.Attribute(fixedOne) ?? "false"))
                    throw new UserError(part + ": " + fixedOne + " cannot change here. Numbers, the initial step and the structure of a sequence are changed in TIA Portal's GRAPH editor." + Nothing);
            if (string.IsNullOrWhiteSpace((string)now.Attribute("Name"))) throw new UserError(part + " needs a Name." + Nothing);
            Whole(part, old, now);
        }

        /// <summary>The element has all its parts; which supervisions and interlocks belong to a step is taken from another step of the block.</summary>
        static void Whole(string part, XElement old, XElement now)
        {
            if (now.Name.LocalName == "Transition") { Coil(part, "condition", now, "TrCoil"); return; }
            if (Kids(now, "Actions").Count() != 1) throw new UserError(part + " needs one <Actions> element, also when it has no action." + Nothing);
            foreach (var (list, one, coil) in new[] { ("Supervisions", "Supervision", "SvCoil"), ("Interlocks", "Interlock", "IlCoil") })
            {
                var had = Kids(Kids(old, list).FirstOrDefault(), one).Count();
                var has = Kids(now, list).SelectMany(l => Kids(l, one)).ToList();
                if (has.Count != had || Kids(now, list).Count() != Kids(old, list).Count())
                    throw new UserError(part + " must keep its <" + list + "> element. For no " + one.ToLowerInvariant() + " connect " + coil + " to the power rail." + Nothing);
                foreach (var logic in has) Coil(part, one.ToLowerInvariant(), logic, coil);
            }
        }

        static void Coil(string part, string what, XElement holder, string coil)
        {
            var nets = Kids(holder, "FlgNet").ToList();
            if (nets.Count != 1 || nets[0].Descendants().Count(e => e.Name.LocalName == "Part" && (string)e.Attribute("Name") == coil) != 1)
                throw new UserError(part + ": the " + what + " needs one <FlgNet> that ends in exactly one " + coil + "." + Nothing);
        }

        /// <summary>A comment, name or alarm text keeps the languages the new XML does not name, as for networks (bug 113). Sent empty with its language it is emptied.</summary>
        static void KeepOtherLanguages(XElement old, XElement now)
        {
            void Keep(XElement from, XElement to, string text, string after)
            {
                var filled = Kids(Kids(from, text).FirstOrDefault(), "MultiLanguageText").Where(t => !string.IsNullOrEmpty(t.Value)).ToList();
                if (filled.Count == 0 || to == null) return;
                var own = Kids(to, text).FirstOrDefault();
                if (own == null)
                {
                    own = new XElement(to.Name.Namespace + text);
                    var before = Kids(to, after).FirstOrDefault();
                    if (before != null) before.AddAfterSelf(own); else to.AddFirst(own);
                }
                var named = new HashSet<string>(Kids(own, "MultiLanguageText").Select(t => (string)t.Attribute("Lang")), StringComparer.OrdinalIgnoreCase);
                foreach (var t in filled.Where(t => !named.Contains((string)t.Attribute("Lang")))) own.Add(new XElement(t));
            }
            Keep(old, now, old.Name.LocalName + "Name", "");
            Keep(old, now, "Comment", old.Name.LocalName + "Name");
            Keep(Kids(old, "Actions").FirstOrDefault(), Kids(now, "Actions").FirstOrDefault(), "Title", "");
            foreach (var (list, one) in new[] { ("Supervisions", "Supervision"), ("Interlocks", "Interlock") })
            {
                XElement from = Kids(Kids(old, list).FirstOrDefault(), one).FirstOrDefault(), to = Kids(Kids(now, list).FirstOrDefault(), one).FirstOrDefault();
                Keep(from, to, "Title", "");
                Keep(from, to, "AlarmText", "Title");
            }
        }

        /// <summary>Each step and transition is a structure of its name in the block's static data; TIA Portal keeps the old one beside the new when only the sequence is renamed.</summary>
        static string Rename(string xml, string part, string before, string after)
        {
            var doc = XDocument.Parse(xml);
            var graph = doc.Descendants().First(e => e.Name.LocalName == "Graph");
            var members = doc.Descendants().Where(e => e.Name.LocalName == "Section" && e.Parent?.Parent?.Name.LocalName == "Interface").SelectMany(s => Kids(s, "Member")).ToList();
            bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            var parts = graph.Descendants().Where(e => e.Name.LocalName == "Step" || e.Name.LocalName == "Transition");
            if (members.Any(m => Same((string)m.Attribute("Name"), after) && !Same(after, before)) || parts.Count(p => Same((string)p.Attribute("Name"), after)) > 1)
                throw new UserError(part + " cannot be called '" + after + "': the block already uses that name." + Nothing);
            var own = Regex.Matches(xml, "(<Member Name=\")" + Regex.Escape(new XAttribute("Name", before).ToString().Substring(6).TrimEnd('"')) + "(\" Datatype=\"&?(?:quot;)?G7_(?:Step|Transition))");
            if (own.Count != 1) throw new UserError(part + " cannot be renamed here: its structure '" + before + "' was not found in the block's interface. Rename it in TIA Portal's GRAPH editor." + Nothing);
            if (ReadsOwn(graph, before)) throw new UserError(part + " cannot be renamed here: the block's own logic reads #" + before + ". Rename it in TIA Portal's GRAPH editor, which changes those places too." + Nothing);
            var name = own[0].Groups[1].Index + own[0].Groups[1].Length;
            return xml.Substring(0, name) + new XAttribute("Name", after).ToString().Substring(6).TrimEnd('"') + xml.Substring(own[0].Groups[2].Index);
        }

        /// <summary>The block's own logic reads the step's or transition's structure (#Fill.X, #"Fill".T).</summary>
        static bool ReadsOwn(XElement graph, string name) =>
            graph.Descendants().Any(e => e.Name.LocalName == "Access" && (string)e.Attribute("Scope") == "LocalVariable" &&
                                         string.Equals((string)e.Descendants().FirstOrDefault(c => c.Name.LocalName == "Component")?.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase))
            || graph.Descendants().Any(e => e.Name.LocalName == "Token" && Regex.IsMatch((string)e.Attribute("Text") ?? "", "^#\"?" + Regex.Escape(name) + "(?!\\w)", RegexOptions.IgnoreCase));

        // ------------------------------------------------------------- one step more, one step less

        const string NewParts = "one <Step> and, behind it, its <Transition>, each whole as tia_read_networks returns them, with new names and without Number (or with a free one).";

        /// <summary>One connection of the sequence with its place in the text.</summary>
        sealed class Link
        {
            public int Start, Length;
            public string Text, From, To, FromRef, ToRef, Type;
        }

        static List<Link> Links(string xml) => Regex.Matches(xml, @"<Connection>.*?</Connection>", RegexOptions.Singleline).Cast<Match>().Select(m =>
        {
            var from = Regex.Match(m.Value, @"<NodeFrom>\s*(<(\w+?)(?:Ref)?(?=[\s/>])[^<>]*>)", RegexOptions.Singleline);
            var to = Regex.Match(m.Value, @"<NodeTo>\s*(<(\w+?)(?:Ref)?(?=[\s/>])[^<>]*>)", RegexOptions.Singleline);
            string End(Match e) => e.Groups[2].Value.Substring(0, Math.Min(1, e.Groups[2].Length)) + Regex.Match(e.Groups[1].Value, @"\sNumber=""(\d+)""").Groups[1].Value;
            return new Link { Start = m.Index, Length = m.Length, Text = m.Value, From = End(from), To = End(to), FromRef = from.Groups[1].Value, ToRef = to.Groups[1].Value,
                              Type = Regex.Match(m.Value, @"<LinkType>\s*(\w+)").Groups[1].Value };
        }).ToList();

        static string Ref(string part) => "<" + (part[0] == 'S' ? "Step" : "Transition") + "Ref Number=\"" + part.Substring(1) + "\" />";

        static string With(Link link, string from, string to)
        {
            var text = link.Text;
            if (to != null) { var at = text.IndexOf(link.ToRef, text.IndexOf("<NodeTo>", StringComparison.Ordinal), StringComparison.Ordinal); text = text.Substring(0, at) + to + text.Substring(at + link.ToRef.Length); }
            if (from != null) { var at = text.IndexOf(link.FromRef, StringComparison.Ordinal); text = text.Substring(0, at) + from + text.Substring(at + link.FromRef.Length); }
            return text;
        }

        /// <summary>The one direct way out of a step or transition. Jumps and branches there are not touched.</summary>
        static Link Out(List<Link> links, string part, string why)
        {
            var ways = links.Where(l => l.From == part).ToList();
            if (ways.Count != 1 || ways[0].Type != "Direct")
                throw new UserError(why + ": behind " + part + " is " + (ways.Count == 0 ? "the end of the sequence" : ways.Any(w => w.Type == "Jump") ? "a jump" : "no single connection") + ". Change that in TIA Portal's GRAPH editor." + Nothing);
            return ways[0];
        }

        static string SpaceBefore(string xml, int at) { var i = at; while (i > 0 && char.IsWhiteSpace(xml[i - 1])) i--; return xml.Substring(i, at - i); }

        /// <summary>Takes the text away together with the space before it, so that putting in and taking out gives the first text again.</summary>
        static string Cut(string xml, int start, int length)
        {
            var space = SpaceBefore(xml, start).Length;
            return xml.Substring(0, start - space) + xml.Substring(start + length);
        }

        static string Behind(string xml, int start, int length, string text) => xml.Insert(start + length, SpaceBefore(xml, start) + text);

        static List<Match> Structures(string xml, string kind) =>
            Regex.Matches(xml, "<Member Name=\"(?<name>[^\"]*)\" Datatype=\"(?<type>(?:&quot;)?G7_" + kind + "[^\"]*)\"[^<>]*>").Cast<Match>().ToList();

        /// <summary>The whole member: its own members stand inside it.</summary>
        static int MemberLength(string xml, int start)
        {
            var depth = 0;
            foreach (Match m in Regex.Matches(xml.Substring(start), "<Member(?=[\\s>])[^<>]*>|</Member>"))
            {
                if (m.Value[1] == '/') depth--; else if (!m.Value.EndsWith("/>", StringComparison.Ordinal)) depth++;
                if (depth == 0) return m.Index + m.Length;
            }
            throw new UserError("The block's interface could not be read." + Nothing);
        }

        static IEnumerable<string> TakenNames(XDocument doc) =>
            doc.Descendants().Where(e => e.Name.LocalName == "Section" && e.Parent?.Parent?.Name.LocalName == "Interface").SelectMany(s => Kids(s, "Member"))
               .Concat(doc.Descendants().Where(e => e.Name.LocalName == "Step" || e.Name.LocalName == "Transition")).Select(e => (string)e.Attribute("Name"));

        static void Insert(Result result, string part, string text, string ns)
        {
            var xml = result.Xml;
            Find(xml, part);
            var links = Links(xml);
            var why = "No step can be added after " + part + " here";
            // after a step means after its transition: the new step begins when that one switches
            var after = part;
            if (part[0] == 'S')
            {
                after = Out(links, part, why).To;
                if (after[0] != 'T') throw new UserError(why + ": a branch begins or ends there. Name the transition the new step follows (T3)." + Nothing);
            }
            var way = Out(links, after, why);

            List<XElement> parts;
            try { parts = XElement.Parse("<x>" + text.Trim() + "</x>", LoadOptions.PreserveWhitespace).Elements().ToList(); }
            catch (System.Xml.XmlException e) { throw new UserError("The xml for the new step is not valid XML: " + e.Message + Nothing); }
            if (parts.Count != 2 || parts[0].Name.LocalName != "Step" || parts[1].Name.LocalName != "Transition") throw new UserError("'xml' must be " + NewParts + Nothing);

            var doc = XDocument.Parse(xml);
            var taken = new HashSet<string>(TakenNames(doc), StringComparer.OrdinalIgnoreCase);
            var keys = new string[2];
            for (var i = 0; i < 2; i++)
            {
                var now = parts[i];
                var kind = now.Name.LocalName;
                Fit(now, ns);
                var others = doc.Descendants().Where(e => e.Name.LocalName == kind).ToList();
                var numbers = new HashSet<int>(others.Select(e => (int)e.Attribute("Number")));
                var given = (string)now.Attribute("Number");
                var number = numbers.Max() + 1;
                if (number > 999) number = Enumerable.Range(1, 999).FirstOrDefault(n => !numbers.Contains(n));
                if (!string.IsNullOrWhiteSpace(given) && (!int.TryParse(given, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 1 || number > 999))
                    throw new UserError("'" + given + "' is not a number for a " + kind.ToLowerInvariant() + " (1 to 999)." + Nothing);
                if (number == 0 || numbers.Contains(number))
                    throw new UserError(kind[0].ToString() + number + " is already in this block. Leave Number out for a free one." + Nothing);
                now.SetAttributeValue("Number", number);
                keys[i] = kind[0].ToString() + number.ToString(CultureInfo.InvariantCulture);
                var flag = kind == "Step" ? "Init" : "IsMissing";
                if (((string)now.Attribute(flag) ?? "false") != "false") throw new UserError("The new " + kind.ToLowerInvariant() + " cannot have " + flag + "=\"true\"." + Nothing);
                now.SetAttributeValue(flag, "false");
                var name = (string)now.Attribute("Name");
                if (string.IsNullOrWhiteSpace(name)) throw new UserError("The new " + kind.ToLowerInvariant() + " needs a Name." + Nothing);
                if (!taken.Add(name)) throw new UserError("The new " + kind.ToLowerInvariant() + " cannot be called '" + name + "': the block already uses that name." + Nothing);
                Whole(keys[i], others[0], now);
            }

            xml = xml.Substring(0, way.Start) + With(way, null, Ref(keys[0])) + SpaceBefore(xml, way.Start) + With(way, Ref(keys[0]), Ref(keys[1])) +
                  SpaceBefore(xml, way.Start) + With(way, Ref(keys[1]), null) + xml.Substring(way.Start + way.Length);
            for (var i = 0; i < 2; i++)
            {
                var kind = parts[i].Name.LocalName;
                var last = Regex.Matches(xml, "<" + kind + @"(?=\s)[^<>]*?\sNumber=""(\d+)""[^<>]*>").Cast<Match>().Last();
                var (start, length) = Find(xml, kind[0] + last.Groups[1].Value);
                xml = Behind(xml, start, length, Text(parts[i], ns));
                var own = Structures(xml, kind);
                if (own.Count == 0) throw new UserError("The structures of the steps and transitions were not found in the block's interface. Add the step in TIA Portal's GRAPH editor." + Nothing);
                var member = own[own.Count - 1];
                var version = Regex.Match(member.Value, " Version=\"[^\"]*\"").Value;
                // like the others: TIA Portal refuses a block whose steps and transitions are retentive only in part (bug 196)
                var retain = Regex.Match(member.Value, " Remanence=\"[^\"]*\"").Value;
                xml = Behind(xml, member.Index, MemberLength(xml, member.Index),
                    "<Member " + new XAttribute("Name", (string)parts[i].Attribute("Name")) + " Datatype=\"" + member.Groups["type"].Value + "\"" + version + retain + " />");
            }
            result.Xml = xml;
            result.Structure = keys[0] + " (" + (string)parts[0].Attribute("Name") + ") and " + keys[1] + " (" + (string)parts[1].Attribute("Name") + ") added after " + after;
            result.Parts.AddRange(keys.Select((k, i) => k + " (" + (string)parts[i].Attribute("Name") + ")"));
        }

        static void Delete(Result result, string part)
        {
            var xml = result.Xml;
            if (part[0] != 'S') throw new UserError("A transition is taken out together with the step before it: name that step." + Nothing);
            Find(xml, part);
            var why = part + " cannot be taken out here";
            var graph = XDocument.Parse(xml).Descendants().First(e => e.Name.LocalName == "Graph");
            XElement The(string key) => graph.Descendants().First(e => e.Name.LocalName == (key[0] == 'S' ? "Step" : "Transition") && (string)e.Attribute("Number") == key.Substring(1));
            var step = The(part);
            if ((string)step.Attribute("Init") == "true") throw new UserError(why + ": it is the initial step." + Nothing);
            var links = Links(xml);
            var into = links.Where(l => l.To == part).ToList();
            if (into.Any(l => l.Type == "Jump")) throw new UserError(why + ": a jump goes to it (from " + string.Join(", ", into.Where(l => l.Type == "Jump").Select(l => l.From)) + ")." + Nothing);
            if (into.Count != 1 || into[0].From[0] != 'T') throw new UserError(why + ": a branch begins or ends before it. Do that in TIA Portal's GRAPH editor." + Nothing);
            var middle = Out(links, part, why);
            if (middle.To[0] != 'T') throw new UserError(why + ": a branch begins or ends behind it. Do that in TIA Portal's GRAPH editor." + Nothing);
            var transition = The(middle.To);
            var last = Out(links, middle.To, why);
            var names = new[] { (string)step.Attribute("Name"), (string)transition.Attribute("Name") };
            step.Remove();
            transition.Remove();
            foreach (var name in names)
                if (ReadsOwn(graph, name)) throw new UserError(why + ": the block's own logic reads #" + name + ". Change that first." + Nothing);
            // an action can switch another step on or off by its name or number
            var named = graph.Descendants().Where(e => e.Name.LocalName == "Token").Select(e => ((string)e.Attribute("Text") ?? "").Trim())
                .FirstOrDefault(t => string.Equals(t, names[0], StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(t, "^S_?" + part.Substring(1) + "$", RegexOptions.IgnoreCase));
            if (named != null) throw new UserError(why + ": an action of another step names it (" + named + "). Change that first." + Nothing);

            foreach (var gone in new[] { last, middle }.OrderByDescending(l => l.Start)) xml = Cut(xml, gone.Start, gone.Length);
            var first = Links(xml).Single(l => l.To == part);
            xml = xml.Substring(0, first.Start) + With(first, null, last.ToRef) + xml.Substring(first.Start + first.Length);
            foreach (var key in new[] { part, middle.To })
            {
                var (start, length) = Find(xml, key);
                xml = Cut(xml, start, length);
            }
            for (var i = 0; i < 2; i++)
            {
                var own = Structures(xml, i == 0 ? "Step" : "Transition").Where(m => string.Equals(System.Net.WebUtility.HtmlDecode(m.Groups["name"].Value), names[i], StringComparison.OrdinalIgnoreCase)).ToList();
                if (own.Count != 1) throw new UserError(why + ": its structure '" + names[i] + "' was not found in the block's interface. Do that in TIA Portal's GRAPH editor." + Nothing);
                xml = Cut(xml, own[0].Index, MemberLength(xml, own[0].Index));
            }
            result.Xml = xml;
            result.Structure = part + " (" + names[0] + ") and its transition " + middle.To + " (" + names[1] + ") taken out";
            result.Parts.Add(part + " (" + names[0] + ")");
            result.Parts.Add(middle.To + " (" + names[1] + ")");
        }

        public static object EditParts(TiaSession session, PlcRef plc, string name, JsonArray editsJson, bool review)
        {
            var edits = ParseEdits(editsJson);
            Safety.RefuseExisting(plc, name);
            string fromImport = null;
            var xml = NetworkEdit.BlockXml(plc, name, review, out var found, out var pending, session, n => fromImport = n);
            if (!IsGraph(NetworkEdit.Language(NetworkEdit.BlockElement(XDocument.Parse(xml)))))
                throw new UserError("'" + name + "' is not a GRAPH block: give 'network', not 'part'." + Nothing);
            var merged = Merge(xml, edits);
            var what = merged.Structure != null ? merged.Structure + " (the instance DB changes), the rest unchanged" : string.Join(", ", merged.Parts) + " replaced" + (merged.Renamed.Count > 0 ? "; renamed " + string.Join(", ", merged.Renamed) + " (the instance DB changes)" : "") + ", the rest unchanged";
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
                if (fromImport != null) info["note"] = fromImport;
                if (!review) info["hint"] = "Compile the block (tia_compile with its name) to check it.";
            }
            info["edits"] = merged.Parts;
            NetworkEdit.AddChanges(info, xml, merged.Xml, session.ShownCulture());
            if (merged.Structure != null)
                info["interface_changed"] = "Each step and transition is a structure in the instance DB. Tell the user: the next download initialises that DB, so the sequence starts anew; blocks that read a structure which is gone " +
                                            "no longer compile (tia_find_references on the DB shows them); and how the sequence looks in TIA Portal's GRAPH editor was not checked: look at it there.";
            if (merged.Renamed.Count > 0)
                info["interface_changed"] = "The step or transition is a structure in the instance DB, and it has a new name there. Tell the user: the next download initialises that DB, so the sequence starts anew; " +
                                            "and blocks that read the old name through the instance DB no longer compile (tia_find_references on the DB shows them).";
            if (Safety.MayHaveSafetyBlocks(plc))
                info["safety_note"] = "This PLC has a safety program. Whether it reads this sequence's instance DB was not checked: tia_find_references on the DB shows it.";
            return info;
        }
    }
}
