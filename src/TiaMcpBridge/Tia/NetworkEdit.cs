using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// Reading and changing single networks of big LAD/FBD/STL blocks. Openness can only replace whole blocks, so the bridge
    /// exports the block, merges the changed networks (SimaticML compile units) into it, renumbers the IDs and imports it again
    /// (with backup, change log and review mode like every import). Claude only reads and writes the networks it works on.
    /// </summary>
    internal static class NetworkEdit
    {
        public const int MaxNetworksPerRead = 10;
        /// <summary>One network's SimaticML above this is not sent: a client takes about 60 KB in one answer.</summary>
        public const int MaxNetworkBytes = 60000;
        const int MaxOperandsInOverview = 40;
        public const int MaxOverviewRows = 150;

        internal sealed class Edit
        {
            public string Action;   // replace, insert_after, insert_before, delete
            public int Network;     // number in the block BEFORE the edits (insert_after 0 = at the start)
            public string Xml;      // <SW.Blocks.CompileUnit ...> for replace / insert
        }

        static bool IsUnit(XElement e) => e.Name.LocalName == "SW.Blocks.CompileUnit";

        internal static List<XElement> Units(XDocument doc) =>
            doc.Descendants().Where(e => IsUnit(e) && !e.Ancestors().Any(IsUnit)).ToList();

        internal static XElement BlockElement(XDocument doc) =>
            doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.Blocks.", StringComparison.Ordinal))
            ?? throw new UserError("What TIA Portal exported does not contain a block. Compile the block in TIA Portal and try again.");

        internal static string Language(XElement block) =>
            block.Element(block.Name.Namespace + "AttributeList")?.Elements().FirstOrDefault(e => e.Name.LocalName == "ProgrammingLanguage")?.Value;

        static string UnitTitle(XElement unit, string culture = null)
        {
            var title = unit.Descendants().FirstOrDefault(e => e.Name.LocalName == "MultilingualText" && (string)e.Attribute("CompositionName") == "Title");
            var own = culture == null ? null : title?.Descendants().Where(e => string.Equals(SimaticMl.CultureOf(e), culture, StringComparison.OrdinalIgnoreCase))
                                                     .Select(SimaticMl.CultureText).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            return own ?? title?.Descendants().Where(e => e.Name.LocalName == "Text").Select(e => e.Value).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
        }

        static string UnitLanguage(XElement unit) =>
            unit.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList")?.Elements().FirstOrDefault(e => e.Name.LocalName == "ProgrammingLanguage")?.Value;

        // ------------------------------------------------------------- read

        /// <summary>
        /// The block's XML: its export, or, when TIA Portal does not export it because it does not compile (e.g. a network the
        /// bridge inserted broke it), the XML the bridge imported last, while the block is unchanged since. Without that, the
        /// block could only be restored, not repaired. Otherwise the error names the newest backup to restore.
        /// </summary>
        internal static string ExportOrLastImported(TiaSession session, PlcRef plc, PlcOps.Found found, out string note)
        {
            note = null;
            try { return PlcOps.ExportXml(found.Item, withDefaults: false); }
            catch (UserError e) when (session != null && e.Uncompiled == null)
            {
                var name = Late.Str(found.Item, "Name");
                var imported = Backups.LastImported(session, plc, found.Item);
                if (imported != null)
                {
                    note = "TIA Portal does not export '" + name + "' because it does not compile; this is the version the bridge imported last " +
                           "(the block is unchanged since). Fix the network that breaks it with tia_edit_networks, then compile.";
                    return imported;
                }
                Backups.Entry newest = null;
                try { newest = Backups.List(Backups.ProjectName(session), plc.Label, name, Backups.PathOf(session, plc)).FirstOrDefault(); }
                catch { /* only a hint */ }
                throw new UserError(e.Message + (newest != null
                    ? " The bridge has no copy of its current version (it was changed outside the bridge). To go back to the version of " +
                      newest.Created.ToString("yyyy-MM-dd HH:mm:ss") + ", call tia_restore_backup with id='" + newest.Id + "'."
                    : ""), e.Details);
            }
        }

        public static object Read(PlcRef plc, string name, int? from, int? to, bool overview = false, TiaSession session = null, string part = null)
        {
            var found = PlcOps.RequireBlockOrType(plc, name);
            if (found.IsType) throw new UserError("'" + name + "' is a PLC data type; it has no networks. Use tia_read_block.");
            PlcOps.RefuseGenerated(plc, found);
            var xml = ExportOrLastImported(session, plc, found, out var exportNote);
            var doc = XDocument.Parse(xml);
            var block = BlockElement(doc);
            var language = Language(block);
            var graph = GraphEdit.IsGraph(language);
            if (graph && (from != null || to != null)) throw new UserError("'" + name + "' is a GRAPH block: use part (S7 or T3) instead of from and to.");
            if (!graph && !string.IsNullOrWhiteSpace(part)) throw new UserError("'" + name + "' is not a GRAPH block: use from and to instead of part.");
            var units = Units(doc);

            var result = new Dictionary<string, object>
            {
                ["plc"] = plc.Label,
                ["name"] = name,
                ["language"] = language,
                ["network_count"] = units.Count,
            };
            if (graph) result.Remove("network_count");
            if (exportNote != null) result["note"] = exportNote;
            // only in an overview: with the networks asked for it would come again and again
            if (from == null && to == null && string.IsNullOrWhiteSpace(part)) result["properties"] = TextEdit.Read(block);
            // a hint that offers tia_edit_networks for these only leads to a refusal (seen on V20, 2026-12-14)
            var safety = Safety.ReadNote(plc, found.Item);
            if (safety != null) result["safety"] = safety;
            var libraryType = Safety.LibraryTypeOf(found.Item);
            if (libraryType != null) result["library_type"] = libraryType + PlcOps.OnlyThroughType;
            var onlyRead = safety != null || libraryType != null ? "This block is only read: see '" + (safety != null ? "safety" : "library_type") + "'." : null;
            return graph ? GraphEdit.Read(result, xml, name, part, onlyRead, session?.ShownCulture()) : ReadUnits(result, xml, doc, name, from, to, overview, onlyRead, culture: session?.ShownCulture());
        }

        /// <summary>
        /// The networks of a block's XML, as tia_read_networks and offline_read_networks give them: an overview (in pages), or
        /// from/to with each network's SimaticML. onlyRead says why the block is not changed here (null: tia_edit_networks can).
        /// codeLines: SCL and STL networks as numbered code lines instead (offline: nothing there edits the SimaticML, which
        /// takes about 300 characters for a line of STL).
        /// </summary>
        internal static Dictionary<string, object> ReadUnits(Dictionary<string, object> result, string xml, XDocument doc, string name, int? from, int? to,
                                                            bool overview, string onlyRead, bool codeLines = false, string culture = null, int? fromLine = null)
        {
            var units = Units(doc);
            var readOnly = onlyRead != null;
            if (overview || (from == null && to == null))
            {
                // overview: what each network does, so the right ones can be read. A block with hundreds of networks
                // gets it in pages, so one answer does not flood the conversation.
                var start = Math.Max(1, from ?? 1);
                if (start > units.Count) throw new UserError("'" + name + "' has only " + units.Count + " networks.");
                var end = Math.Min(units.Count, Math.Min(to ?? int.MaxValue, start + MaxOverviewRows - 1));
                if (end < start) throw new UserError("'to' must not be smaller than 'from'.");
                BlockDocument parsed = null;
                try { parsed = SimaticMl.Parse(xml, culture); } catch { /* titles only */ }
                if (start > 1 || end < units.Count) { result["from"] = start; result["to"] = end; }
                var rows = units.Select((u, i) => (u, i)).Skip(start - 1).Take(end - start + 1).Select(p =>
                {
                    var (u, i) = p;
                    var row = new Dictionary<string, object> { ["network"] = i + 1, ["title"] = UnitTitle(u, culture), ["language"] = UnitLanguage(u) };
                    var n = parsed != null && parsed.Networks.Count == units.Count ? parsed.Networks[i] : null;
                    if (n?.Graph != null)
                    {
                        // the blocks it calls: a network that only calls an FC showed nothing at all (reviewer, 2026-12-14)
                        var calls = Calls(n.Graph);
                        if (calls.Count > 0) row["calls"] = calls;
                        var operands = n.Graph.Operands.Values.Select(o => o.Text).Where(t => !string.IsNullOrEmpty(t)).Distinct().ToList();
                        row["operands"] = operands.Take(MaxOperandsInOverview).ToList();
                        if (operands.Count > MaxOperandsInOverview) row["operands_not_shown"] = operands.Count - MaxOperandsInOverview;
                    }
                    else if (!string.IsNullOrEmpty(n?.Text))
                        row["code_lines"] = n.Text.Split('\n').Length;
                    return row;
                }).ToList();
                result["networks"] = rows;
                // V20, a second real project (2026-12-14): the overview of a robot's call block was 94 KB; the rest comes with from=
                if (PlcOps.FitAnswer(result, rows))
                {
                    end = start + rows.Count - 1;
                    result["from"] = start;
                    result["to"] = end;
                }
                result["hint"] = (end < units.Count
                                     ? "Networks " + (end + 1) + "–" + units.Count + " are not in this overview: overview=true with from=" + (end + 1) + " shows the next ones. "
                                     : "") +
                                 "Read the networks you need with 'from'/'to' (at most " + MaxNetworksPerRead + " at a time)" + (readOnly ? "." : ", then change them with tia_edit_networks.");
                return result;
            }

            var first = Math.Max(1, from ?? 1);
            var last = Math.Min(units.Count, to ?? first);
            if (first > units.Count) throw new UserError("'" + name + "' has only " + units.Count + " networks.");
            if (last < first) throw new UserError("'to' must not be smaller than 'from'.");
            if (fromLine != null) last = first;      // the rest of one long network
            var wanted = last;
            if (last - first + 1 > MaxNetworksPerRead) last = first + MaxNetworksPerRead - 1;
            result["from"] = first;
            result["to"] = last;
            BlockDocument code = null;
            if (codeLines) try { code = SimaticMl.Parse(xml, culture); } catch { /* the SimaticML then */ }
            if (code?.Networks.Count != units.Count) code = null;
            var read = Enumerable.Range(first, last - first + 1).Select(i =>
            {
                var row = new Dictionary<string, object> { ["network"] = i, ["title"] = UnitTitle(units[i - 1], culture), ["language"] = UnitLanguage(units[i - 1]) };
                var text = code?.Networks[i - 1].Text;
                // numbered as offline_compare and offline_find_references count them
                if (!string.IsNullOrEmpty(text)) row["lines"] = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').Select((l, at) => (at + 1) + ": " + l).ToList();
                else row["xml"] = units[i - 1].ToString(SaveOptions.None);
                return row;
            }).ToList();
            result["networks"] = read;
            // STL in SimaticML takes about 300 characters a line: three networks of a real STL block were 104 KB (V20, 2026-12-17)
            var tooLong = PlcOps.FitAnswer(result, read);
            if (tooLong) result["to"] = last = first + read.Count - 1;
            // one network alone over the limit: 80 KB of STL lines on two real projects (2026-12-22), which no from/to made shorter
            var rest = "";
            var more = wanted > last ? "Networks " + (last + 1) + "–" + wanted + " are not in this answer (" + (tooLong ? "too long for one answer" : "at most " + MaxNetworksPerRead + " at a time") + "): go on with from=" + (last + 1) + ". " : "";
            if (read.Count == 1 && read[0].TryGetValue("lines", out var l) && l is List<string> lines && (fromLine != null || PlcOps.MaxListChars < Mcp.McpServer.AnswerChars(result)))
            {
                var count = lines.Count;
                var skip = Math.Max(1, fromLine ?? 1) - 1;
                if (skip >= count) throw new UserError("Network " + first + " of '" + name + "' has only " + count + " lines.");
                lines.RemoveRange(0, skip);
                PlcOps.FitAnswer(result, lines);
                var end = skip + lines.Count;
                read[0]["lines_shown"] = (skip + 1) + "–" + end + " of " + count;
                if (end < count) rest = "Lines " + (end + 1) + "–" + count + " of network " + first + " are not in this answer: go on with from=" + first + " and from_line=" + (end + 1) + ". ";
            }
            else if (read.Count == 1 && PlcOps.MaxListChars < Mcp.McpServer.AnswerChars(result))
            {
                // SimaticML goes back whole, so it is never cut: sent whole while a client takes it, else not at all. An SCL block is
                // one network and is written as source: 907 KB of SimaticML in one answer on a real project (V20, 2026-12-22)
                var size = Mcp.McpServer.AnswerBytes(result);
                bool Is(string text, string language) => text != null && text.EndsWith(language, StringComparison.OrdinalIgnoreCase);
                var scl = !codeLines && result.TryGetValue("language", out var blockLanguage) && Is(blockLanguage as string, "SCL");
                var instead = scl ? "tia_read_block returns the block's source, in parts. "
                    : !codeLines && Is(read[0]["language"] as string, "STL") ? "tia_read_block with from_line=1 returns the block's source as text, in parts. "
                    : "overview=true with from=" + first + " and to=" + first + " lists its operands and calls. ";
                if (scl || size > MaxNetworkBytes)
                {
                    read[0].Remove("xml");
                    result["content_left_out"] = "Network " + first + " is too big for one answer (" + size / 1000 + " KB), so it is not here: " + instead.TrimEnd() +
                                                 (scl || readOnly ? "" : " A change in this network is made in TIA Portal.") +
                                                 (more.Length > 0 ? " " + more.TrimEnd() : "");
                    return result;
                }
                rest = "This network is long. To only look at it: " + instead;
            }
            result["hint"] = rest + more +
                             (readOnly ? onlyRead :
                             "To change a network, send its whole <SW.Blocks.CompileUnit> element (changed) to tia_edit_networks. Keep the xmlns of the network source; " +
                             "UIds only need to be unique inside one network. IDs are renumbered by the bridge.");
            return result;
        }

        /// <summary>The blocks a network calls, as a technician names them: FB "Robot" with its instance, FC "Init".</summary>
        static List<string> Calls(FlgNet net) =>
            net.Elements.Values.Where(e => e.IsCall && !string.IsNullOrEmpty(e.Name))
               .Select(e => (string.IsNullOrEmpty(e.CallBlockType) ? "" : e.CallBlockType + " ") + "\"" + e.Name + "\"" +
                            (string.IsNullOrEmpty(e.Instance) ? "" : " with " + e.Instance))
               .Distinct().ToList();

        // ------------------------------------------------------------- edit

        internal static List<Edit> ParseEdits(JsonArray edits)
        {
            if (edits == null || edits.Count == 0) throw new UserError("'edits' must contain at least one edit.");
            var list = new List<Edit>();
            foreach (var node in edits)
            {
                if (!(node is JsonObject o)) throw new UserError("Nothing was changed: every edit must be an object with action, network and (for replace / insert) xml.");
                var action = (o["action"]?.GetValue<string>() ?? "").Trim().ToLowerInvariant();
                if (action != "replace" && action != "insert_after" && action != "insert_before" && action != "delete")
                    throw new UserError("Unknown edit action '" + action + "'. Use replace, insert_after, insert_before, delete, operand, negate, add, remove or text.");
                int network;
                try { network = o["network"]?.GetValue<int>() ?? -1; }
                catch { throw new UserError("'network' must be a number."); }
                var xml = o["xml"]?.GetValue<string>();
                if (action != "delete" && string.IsNullOrWhiteSpace(xml)) throw new UserError("Edit '" + action + "' of network " + network + " needs 'xml'.");
                list.Add(new Edit { Action = action, Network = network, Xml = xml });
            }
            return list;
        }

        /// <summary>Applies the edits to a block export and returns the new export (pure; tested without TIA Portal).</summary>
        internal static string Merge(string blockXml, IList<Edit> edits, out int before, out int after)
        {
            var doc = XDocument.Parse(blockXml, LoadOptions.PreserveWhitespace);
            var units = Units(doc);
            before = units.Count;
            if (units.Count == 0) throw new UserError("The block has no networks to edit. Nothing was changed. tia_read_block shows what is in it.");
            var count = units.Count;

            var replace = new Dictionary<int, XElement>();
            var deleted = new HashSet<int>();
            var insertBefore = new Dictionary<int, List<XElement>>();
            var insertAfter = new Dictionary<int, List<XElement>>();
            foreach (var e in edits)
            {
                var min = e.Action == "insert_after" ? 0 : 1;
                if (e.Network < min || e.Network > count)
                    throw new UserError("Network " + e.Network + " does not exist (the block has " + count + "). Network numbers refer to the block before the edits.");
                XElement unit = null;
                if (e.Action != "delete")
                {
                    try { unit = XElement.Parse(e.Xml.Trim(), LoadOptions.PreserveWhitespace); }
                    catch (Exception x) { throw new UserError("The xml of the " + e.Action + " for network " + e.Network + " is not valid XML: " + x.Message); }
                    if (!IsUnit(unit)) throw new UserError("The xml for network " + e.Network + " must be one <SW.Blocks.CompileUnit> element (as returned by tia_read_networks), not <" + unit.Name.LocalName + ">.");
                    if (!unit.Descendants().Any(d => d.Name.LocalName == "NetworkSource"))
                        throw new UserError("The compile unit for network " + e.Network + " has no <NetworkSource>.");
                    // fit the element into the block's namespace (SimaticML has none at this level, but be tolerant)
                    if (unit.Name.Namespace != units[0].Name.Namespace) unit.Name = units[0].Name.Namespace + unit.Name.LocalName;
                }
                switch (e.Action)
                {
                    case "replace":
                        if (replace.ContainsKey(e.Network) || deleted.Contains(e.Network)) throw new UserError("Network " + e.Network + " is changed twice. Nothing was changed. Give one edit for each network.");
                        replace[e.Network] = unit;
                        break;
                    case "delete":
                        if (replace.ContainsKey(e.Network) || !deleted.Add(e.Network)) throw new UserError("Network " + e.Network + " is changed twice. Nothing was changed. Give one edit for each network.");
                        break;
                    case "insert_before":
                        (insertBefore.TryGetValue(e.Network, out var b) ? b : insertBefore[e.Network] = new List<XElement>()).Add(unit);
                        break;
                    default:
                        (insertAfter.TryGetValue(e.Network, out var a) ? a : insertAfter[e.Network] = new List<XElement>()).Add(unit);
                        break;
                }
            }

            var result = new List<XElement>();
            if (insertAfter.TryGetValue(0, out var atStart)) result.AddRange(atStart);
            for (var i = 1; i <= count; i++)
            {
                if (insertBefore.TryGetValue(i, out var ib)) result.AddRange(ib);
                if (replace.TryGetValue(i, out var r))
                {
                    KeepOtherLanguages(units[i - 1], r);
                    result.Add(r);
                }
                else if (!deleted.Contains(i)) result.Add(new XElement(units[i - 1]));
                if (insertAfter.TryGetValue(i, out var ia)) result.AddRange(ia);
            }
            if (result.Count == 0) throw new UserError("The edits would delete every network; a block needs at least one. Nothing was changed. Keep one, or delete the block with tia_delete_block.");

            // put the new list where the networks were
            var anchor = units[0].PreviousNode;
            var parent = units[0].Parent;
            foreach (var u in units) u.Remove();
            if (anchor != null) anchor.AddAfterSelf(result.Cast<object>().ToArray());
            else parent.AddFirst(result.Cast<object>().ToArray());

            Renumber(doc);
            after = result.Count;
            return doc.Declaration != null ? doc.Declaration + Environment.NewLine + doc.Root : doc.ToString(SaveOptions.None);
        }

        /// <summary>
        /// The title and comment of a replaced network stay in every language the new XML does not name. Seen on V20 with three
        /// project languages (2026-12-24): XML with only the English texts emptied the German and Portuguese ones. A text sent
        /// empty (with its Culture) is still emptied.
        /// </summary>
        static void KeepOtherLanguages(XElement old, XElement now)
        {
            IEnumerable<XElement> Kids(XElement e, string name) => e?.Elements().Where(x => x.Name.LocalName == name) ?? Enumerable.Empty<XElement>();
            var oldList = Kids(old, "ObjectList").FirstOrDefault();
            foreach (var text in Kids(oldList, "MultilingualText"))
            {
                var filled = Kids(Kids(text, "ObjectList").FirstOrDefault(), "MultilingualTextItem").Where(i => !string.IsNullOrEmpty(SimaticMl.CultureText(i))).ToList();
                if (filled.Count == 0) continue;
                var list = Kids(now, "ObjectList").FirstOrDefault();
                if (list == null) now.Add(list = new XElement(now.Name.Namespace + "ObjectList"));
                var same = Kids(list, "MultilingualText").FirstOrDefault(t => (string)t.Attribute("CompositionName") == (string)text.Attribute("CompositionName"));
                if (same == null) { list.Add(new XElement(text)); continue; }
                var items = Kids(same, "ObjectList").FirstOrDefault();
                if (items == null) same.Add(items = new XElement(same.Name.Namespace + "ObjectList"));
                var named = new HashSet<string>(Kids(items, "MultilingualTextItem").Select(SimaticMl.CultureOf).Where(c => c != null), StringComparer.OrdinalIgnoreCase);
                foreach (var item in filled.Where(i => SimaticMl.CultureOf(i) is string c && !named.Contains(c))) items.Add(new XElement(item));
            }
        }

        /// <summary>SimaticML IDs (hexadecimal) must be unique in the document: number them again in document order.</summary>
        internal static void Renumber(XDocument doc)
        {
            var id = 0;
            foreach (var e in doc.Descendants())
            {
                var attr = e.Attribute("ID");
                if (attr == null) continue;
                attr.Value = (id++).ToString("X", CultureInfo.InvariantCulture);
            }
        }

        /// <summary>What a network edit does, for the pending-change list: e.g. "FC8: +1 network (35), network 3 replaced".</summary>
        internal static string Summary(string block, List<Edit> edits, int before)
        {
            var parts = new List<string>();
            var added = 0;
            var position = new List<int>();
            foreach (var e in edits)
            {
                switch (e.Action)
                {
                    case "replace": parts.Add("network " + e.Network + " replaced"); break;
                    case "delete": parts.Add("network " + e.Network + " deleted"); break;
                    default:
                        added++;
                        position.Add(e.Action == "insert_after" ? e.Network + 1 : e.Network);
                        break;
                }
            }
            if (added > 0)
                parts.Insert(0, "+" + added + (added == 1 ? " network" : " networks") + " (" + string.Join(", ", position.Select(n => n.ToString(CultureInfo.InvariantCulture))) + ")");
            return block + ": " + string.Join(", ", parts) + " – " + before + " networks before, the rest unchanged";
        }

        public static object EditNetworks(TiaSession session, PlcRef plc, string name, JsonArray editsJson, bool review) =>
            editsJson != null && editsJson.Any(TextEdit.Is) ? TextEdit.Apply(session, plc, name, editsJson, review) :
            editsJson != null && editsJson.Any(OperandEdit.Is) ? OperandEdit.Apply(session, plc, name, editsJson, review) :
            GraphEdit.HasPart(editsJson) ? GraphEdit.EditParts(session, plc, name, editsJson, review) : EditNetworks(session, plc, name, ParseEdits(editsJson), review);

        /// <summary>
        /// The block's SimaticML: exported from TIA Portal, or (review mode) taken from a pending import that creates or replaces it,
        /// so networks can be added to a block that is itself still waiting for review.
        /// </summary>
        internal static string BlockXml(PlcRef plc, string name, bool review, out PlcOps.Found found, out Staging.Item pending,
                                       TiaSession session = null, Action<string> note = null)
        {
            pending = review
                ? Staging.Pending(plc).LastOrDefault(i => i.Kind == Staging.Kinds.Xml && i.XmlKind == "block"
                                                                && i.Targets.Contains(name, StringComparer.OrdinalIgnoreCase))
                : null;
            found = PlcOps.FindBlockOrType(plc, name);
            if (pending != null) return Staging.Payload(pending);   // the newest version of the block is the one waiting for review
            if (found == null) throw new UserError(PlcOps.UnderSystemBlocks(plc, name) ?? "No block named '" + name + "' in " + plc.Label + " (and none waiting as a pending import). Use tia_list_blocks.");
            if (found.IsType) throw new UserError("'" + name + "' is a PLC data type; it has no networks. Change it with tia_write_source.");
            if (PlcOps.IsKnowHowProtected(found)) throw new UserError(PlcOps.KnowHowProtected(name));
            var xml = ExportOrLastImported(session, plc, found, out var exportNote);
            if (exportNote != null) note?.Invoke(exportNote);
            return xml;
        }

        /// <param name="alsoChange">Optional further change of the merged block (e.g. tia_add_call declaring a multi-instance).</param>
        internal static Dictionary<string, object> EditNetworks(TiaSession session, PlcRef plc, string name, List<Edit> edits, bool review,
                                                                Func<string, string> alsoChange = null, string tool = "tia_edit_networks")
        {
            Safety.RefuseExisting(plc, name);
            string fromImport = null;
            var xml = BlockXml(plc, name, review, out var found, out var pending, session, n => fromImport = n);
            var language = Language(BlockElement(XDocument.Parse(xml)));
            if (string.Equals(language, "GRAPH", StringComparison.OrdinalIgnoreCase))
                throw new UserError("'" + name + "' is a GRAPH block: give 'part' (S7 or T3) instead of 'network'. Nothing was changed.");

            var merged = Merge(xml, edits, out var before, out var after);
            if (alsoChange != null) merged = alsoChange(merged);
            if (pending != null)
            {
                // the block is still a pending change: the edit goes into that change, the user applies both at once
                Staging.UpdatePayload(pending, merged, Summary(name, edits, before).Substring(name.Length + 2));
                var staged = Staging.Staged(pending);
                staged["updated_pending_change"] = true;
                staged["networks_before"] = before;
                staged["networks_after"] = after;
                AddChanges(staged, xml, merged, session.ShownCulture());
                return staged;
            }
            var result = PlcOps.ImportXml(session, plc, "block", merged, found.Folder, review: review, reviewSummary: Summary(name, edits, before), tool: tool);
            var info = result as Dictionary<string, object> ?? new Dictionary<string, object> { ["result"] = result };
            info["networks_before"] = before;
            info["networks_after"] = after;
            info["edits"] = edits.Select(e => e.Action + " " + e.Network).ToList();
            AddChanges(info, xml, merged, session.ShownCulture());
            if (fromImport != null) info["note"] = fromImport;
            if (!review) info["hint"] = "Compile the block (tia_compile with its name) to check the changed networks.";
            return info;
        }

        /// <summary>At most this many lines of what changed in an edit's answer; the app's compare has all of it.</summary>
        public const int MaxChangeLines = 10;

        /// <summary>
        /// What changed, in the words the app's compare shows (reviewer, 2026-12-17: the answer said only "network 8 replaced",
        /// while the compare showed network 8 and 020 → 021). When it cannot be compared, the network is named as before.
        /// </summary>
        internal static void AddChanges(Dictionary<string, object> answer, string before, string after, string culture)
        {
            var lines = Changes(before, after, culture);
            if (lines == null) { answer["changes_note"] = "Open the compare in the app for the details."; return; }
            answer["changes"] = lines;
        }

        /// <summary>
        /// A compare's differences as lines ("network 8: 020 → 021", "interface Static x: Int → DInt"); removed / added name a
        /// network only in the older / newer one, details where a drawing change is shown in full.
        /// </summary>
        /// <param name="before">With <paramref name="after"/>: the blocks compared, so a changed LAD/FBD network is named in words
        /// (which box, which pin, the operand before and after) instead of "the drawing changed".</param>
        internal static List<string> ChangeLines(Viewer.BlockDiff diff, string removed, string added, string details,
                                                 Viewer.BlockDocument before = null, Viewer.BlockDocument after = null)
        {
            var lines = new List<string>();
            Viewer.Network NetworkOf(Viewer.BlockDocument block, string key) =>
                block != null && key != null && key.Length > 1 && key[0] == 'N' && int.TryParse(key.Substring(1), out var n) && n >= 1 && n <= block.Networks.Count
                    ? block.Networks[n - 1] : null;
            foreach (var p in diff.Parts.Where(p => p.Kind != Viewer.DiffKind.Same))
            {
                var where = Part(p.NewKey ?? p.OldKey);
                var words = p.Kind == Viewer.DiffKind.Changed ? Viewer.FbdChanges.Lines(NetworkOf(before, p.OldKey), NetworkOf(after, p.NewKey)) : null;
                if (p.Kind == Viewer.DiffKind.Added) lines.Add(where + added);
                else if (p.Kind == Viewer.DiffKind.Removed) lines.Add(where + removed);
                else if (words != null && words.Count > 0) lines.AddRange(words.Select(w => where + ": " + w));
                else if (p.RemovedTexts.Count + p.AddedTexts.Count > 0)
                    lines.Add(where + ": " + (p.RemovedTexts.Count > 0 ? string.Join(", ", p.RemovedTexts) : "(nothing)") + " → " +
                              (p.AddedTexts.Count > 0 ? string.Join(", ", p.AddedTexts) : "(nothing)"));
                else lines.Add(where + ": the drawing changed (a contact, a negation or a connection); " + details);
            }
            foreach (var i in diff.Interface)
                lines.Add("interface " + i.Section + " " + i.Path + ": " + (i.Before ?? "(new)") + " → " + (i.After ?? "(removed)"));
            return lines;
        }

        internal static List<string> Changes(string before, string after, string culture = null)
        {
            try
            {
                var old = Viewer.SimaticMl.Parse(before, culture);
                var now = Viewer.SimaticMl.Parse(after, culture);
                var diff = Viewer.BlockDiff.Compare(old, now);
                var lines = ChangeLines(diff, " (before the edit) removed", " added", "open the compare in the app for the details", old, now);
                if (lines.Count > MaxChangeLines)
                {
                    var more = lines.Count - MaxChangeLines;
                    lines = lines.Take(MaxChangeLines).Concat(new[] { "and " + more + " more: open the compare in the app" }).ToList();
                }
                return lines;
            }
            catch (Exception e)
            {
                Log.Warn("Compare for the answer failed: " + e.Message);
                return null;
            }
        }

        static string Part(string key) =>
            key != null && key.Length > 1 && key[0] == 'N' && char.IsDigit(key[1]) ? "network " + key.Substring(1)
            : key != null && key.StartsWith("CHART", StringComparison.Ordinal) ? "sequence" + (key == "CHART1" ? "" : " " + key.Substring(5)) : key ?? "?";
    }
}

