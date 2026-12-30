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
    /// Tried on V20 and V21 (2026-12-30): step numbers with gaps, comments, texts in three languages and times come back unchanged. A step
    /// renamed only in the sequence leaves its old structure in the interface, and the block still compiles: the member is renamed too.
    /// </summary>
    internal static class GraphEdit
    {
        internal sealed class Edit
        {
            public string Part;     // S7 or T3
            public string Xml;      // the whole <Step> or <Transition>
        }

        internal sealed class Result
        {
            public string Xml;
            public List<string> Parts = new List<string>();      // "S2 (Fill)"
            public List<string> Renamed = new List<string>();    // "Fill → Fill_Tank"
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
                if (!string.Equals(o["action"]?.ToString()?.Trim(), "replace", StringComparison.OrdinalIgnoreCase))
                    throw new UserError("In a GRAPH block only action 'replace' works: steps, transitions and branches are added or removed in TIA Portal's GRAPH editor." + Nothing);
                var xml = o["xml"]?.ToString();
                if (string.IsNullOrWhiteSpace(xml)) throw new UserError("The edit of " + part + " needs 'xml': the whole element from tia_read_networks, changed." + Nothing);
                list.Add(new Edit { Part = Key(part), Xml = xml });
            }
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
            var used = graph.Descendants().Any(e => e.Name.LocalName == "Access" && (string)e.Attribute("Scope") == "LocalVariable" &&
                                                    Same((string)e.Descendants().FirstOrDefault(c => c.Name.LocalName == "Component")?.Attribute("Name"), before))
                       || graph.Descendants().Any(e => e.Name.LocalName == "Token" && Regex.IsMatch((string)e.Attribute("Text") ?? "", "^#\"?" + Regex.Escape(before) + "(?!\\w)", RegexOptions.IgnoreCase));
            if (used) throw new UserError(part + " cannot be renamed here: the block's own logic reads #" + before + ". Rename it in TIA Portal's GRAPH editor, which changes those places too." + Nothing);
            var name = own[0].Groups[1].Index + own[0].Groups[1].Length;
            return xml.Substring(0, name) + new XAttribute("Name", after).ToString().Substring(6).TrimEnd('"') + xml.Substring(own[0].Groups[2].Index);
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
            var what = string.Join(", ", merged.Parts) + " replaced" + (merged.Renamed.Count > 0 ? "; renamed " + string.Join(", ", merged.Renamed) + " (the instance DB changes)" : "") + ", the rest unchanged";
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
            if (merged.Renamed.Count > 0)
                info["interface_changed"] = "The step or transition is a structure in the instance DB, and it has a new name there. Tell the user: the next download initialises that DB, so the sequence starts anew; " +
                                            "and blocks that read the old name through the instance DB no longer compile (tia_find_references on the DB shows them).";
            if (Safety.MayHaveSafetyBlocks(plc))
                info["safety_note"] = "This PLC has a safety program. Whether it reads this sequence's instance DB was not checked: tia_find_references on the DB shows it.";
            return info;
        }
    }
}
