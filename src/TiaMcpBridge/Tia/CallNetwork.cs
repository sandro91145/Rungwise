using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_add_call: adds one LAD/FBD network that calls an FB or FC, built by the bridge from the called block's interface
    /// (no hand-written SimaticML). Shaped like the networks TIA Portal exports: in LAD 'en' is fed from the power rail,
    /// in FBD it stays open; unassigned outputs (and FB inputs) stay open. A missing instance DB is created first.
    /// </summary>
    internal static class CallNetwork
    {
        internal sealed class Pin
        {
            public string Name, Section, Type;
        }

        // ------------------------------------------------------------- interface of the called block

        /// <summary>The parameters of a block from its SimaticML export (Input, Output, InOut, Return).</summary>
        internal static List<Pin> InterfaceFromXml(string xml)
        {
            var pins = new List<Pin>();
            var doc = XDocument.Parse(xml);
            foreach (var section in doc.Descendants().Where(e => e.Name.LocalName == "Section"))
            {
                var name = (string)section.Attribute("Name");
                if (name != "Input" && name != "Output" && name != "InOut" && name != "Return") continue;
                foreach (var m in section.Elements().Where(e => e.Name.LocalName == "Member"))
                {
                    var type = (string)m.Attribute("Datatype");
                    if (name == "Return" && string.Equals(type, "Void", StringComparison.OrdinalIgnoreCase)) continue;
                    pins.Add(new Pin { Name = (string)m.Attribute("Name"), Section = name, Type = type });
                }
            }
            return pins;
        }

        static readonly Regex UnitStart = new Regex(@"^\s*(FUNCTION_BLOCK|FUNCTION)\s+(?:""([^""]+)""|([A-Za-z_]\w*))\s*(?::\s*(""[^""]+""|[A-Za-z_][\w]*))?",
                                                    RegexOptions.Multiline | RegexOptions.IgnoreCase);

        /// <summary>The parameters of a block from its SCL source (for a block that is still a pending change, or has no interface in its export).</summary>
        internal static List<Pin> InterfaceFromSource(string source, string block)
        {
            var match = UnitStart.Matches(source ?? "").Cast<Match>()
                .FirstOrDefault(m => string.Equals(m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value, block, StringComparison.OrdinalIgnoreCase));
            if (match == null) return null;
            var isFc = match.Groups[1].Value.Equals("FUNCTION", StringComparison.OrdinalIgnoreCase);
            var endWord = isFc ? "END_FUNCTION" : "END_FUNCTION_BLOCK";
            var end = Regex.Match(source.Substring(match.Index), @"^\s*" + endWord + @"\b", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            var text = end.Success ? source.Substring(match.Index, end.Index) : source.Substring(match.Index);
            text = Regex.Replace(text, @"\(\*.*?\*\)", " ", RegexOptions.Singleline);
            text = Regex.Replace(text, @"//[^\n]*", " ");
            var begin = Regex.Match(text, @"^\s*BEGIN\b", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            if (begin.Success) text = text.Substring(0, begin.Index);

            var pins = new List<Pin>();
            foreach (Match sec in Regex.Matches(text, @"\b(VAR_INPUT|VAR_OUTPUT|VAR_IN_OUT)\b(.*?)\bEND_VAR\b", RegexOptions.Singleline | RegexOptions.IgnoreCase))
            {
                var section = sec.Groups[1].Value.ToUpperInvariant() == "VAR_INPUT" ? "Input" : sec.Groups[1].Value.ToUpperInvariant() == "VAR_OUTPUT" ? "Output" : "InOut";
                var body = Regex.Replace(sec.Groups[2].Value, @"\{[^}]*\}", " ");        // attributes like { S7_SetPoint := 'True' }
                body = Regex.Replace(body, @"^\s*(RETAIN|NON_RETAIN|CONSTANT)\b", " ", RegexOptions.IgnoreCase);
                var depth = 0;
                foreach (var raw in body.Split(';'))
                {
                    var decl = raw.Trim();
                    if (decl.Length == 0) continue;
                    if (depth > 0)
                    {
                        depth += Regex.Matches(decl, @"\bSTRUCT\b", RegexOptions.IgnoreCase).Count - Regex.Matches(decl, @"\bEND_STRUCT\b", RegexOptions.IgnoreCase).Count;
                        continue;
                    }
                    var m = Regex.Match(decl, @"^""?([A-Za-z_][\w]*)""?\s*:\s*(.+?)\s*(?::=.*)?$", RegexOptions.Singleline);
                    if (!m.Success) continue;
                    var type = Regex.Replace(m.Groups[2].Value.Trim(), @"\s+", " ");
                    if (Regex.IsMatch(type, @"^STRUCT\b", RegexOptions.IgnoreCase))
                    {
                        depth = 1 + Regex.Matches(type, @"\bSTRUCT\b", RegexOptions.IgnoreCase).Count - 1 - Regex.Matches(type, @"\bEND_STRUCT\b", RegexOptions.IgnoreCase).Count;
                        type = "Struct";
                    }
                    pins.Add(new Pin { Name = m.Groups[1].Value, Section = section, Type = type });
                }
            }
            if (isFc && match.Groups[4].Success && !match.Groups[4].Value.Equals("Void", StringComparison.OrdinalIgnoreCase))
                pins.Add(new Pin { Name = "Ret_Val", Section = "Return", Type = match.Groups[4].Value });
            return pins;
        }

        // ------------------------------------------------------------- operands

        static readonly Regex Literal = new Regex(@"^(TRUE|FALSE|[+-]?\d+(\.\d+)?([eE][+-]?\d+)?)$", RegexOptions.IgnoreCase);

        /// <summary>The SimaticML &lt;Access&gt; for an operand written like in TIA Portal: "Tag", "DB".member, #local, TRUE, 10, T#5s.</summary>
        internal static XElement Access(XNamespace ns, string operand, string type, int uid)
        {
            var o = (operand ?? "").Trim();
            if (o.Length == 0) throw new UserError("An empty operand was given. Give every parameter a tag, a constant or #local, or leave the parameter out.");
            if (o.StartsWith("%", StringComparison.Ordinal))
                throw new UserError("'" + o + "': use the tag's symbolic name (\"Name\") instead of an absolute address.");
            if (o.StartsWith("#", StringComparison.Ordinal))
                return new XElement(ns + "Access", new XAttribute("Scope", "LocalVariable"), new XAttribute("UId", uid), Symbol(ns, o.Substring(1), o));
            if (o.StartsWith("\"", StringComparison.Ordinal))
                return new XElement(ns + "Access", new XAttribute("Scope", "GlobalVariable"), new XAttribute("UId", uid), Symbol(ns, o, o));
            if (Literal.IsMatch(o))
                return new XElement(ns + "Access", new XAttribute("Scope", "LiteralConstant"), new XAttribute("UId", uid),
                    new XElement(ns + "Constant", new XElement(ns + "ConstantType", type.Trim('"')), new XElement(ns + "ConstantValue", o.ToUpperInvariant() == "TRUE" || o.ToUpperInvariant() == "FALSE" ? o.ToUpperInvariant() : o)));
            if (Regex.IsMatch(o, @"^[A-Za-z_0-9]+#\S+$"))
                return new XElement(ns + "Access", new XAttribute("Scope", "TypedConstant"), new XAttribute("UId", uid),
                    new XElement(ns + "Constant", new XElement(ns + "ConstantValue", o)));
            throw new UserError("'" + o + "': write global tags and DB members in quotes (\"Tag\", \"DB\".member), local ones with # (#tag), or a constant (TRUE, 10, T#5s).");
        }

        /// <summary>
        /// "DB".member.arr[3].x or #local[#i, 2] → Components; array indices become an &lt;Access&gt; inside the component,
        /// like TIA Portal exports them (constant index: LiteralConstant DInt; variable index: its symbol).
        /// </summary>
        static XElement Symbol(XNamespace ns, string path, string original)
        {
            var parts = new List<string>();
            var current = new System.Text.StringBuilder();
            var quoted = false;
            var depth = 0;
            foreach (var c in path)
            {
                if (c == '"' && depth == 0) { quoted = !quoted; continue; }
                if (!quoted && c == '[') depth++;
                if (!quoted && c == ']') depth--;
                if (depth < 0) throw new UserError("'" + original + "' is not a valid operand (unbalanced brackets).");
                if (c == '.' && !quoted && depth == 0) { parts.Add(current.ToString()); current.Clear(); continue; }
                current.Append(c);
            }
            parts.Add(current.ToString());
            if (quoted || depth != 0 || parts.Any(p => p.Trim().Length == 0)) throw new UserError("'" + original + "' is not a valid operand. Write it as \"Tag\", \"DB\".member, #local or a constant (TRUE, 10, T#5s).");
            return new XElement(ns + "Symbol", parts.Select(p => Component(ns, p.Trim(), original)));
        }

        static XElement Component(XNamespace ns, string part, string original)
        {
            var bracket = part.IndexOf('[');
            if (bracket < 0) return new XElement(ns + "Component", new XAttribute("Name", part));
            if (!part.EndsWith("]", StringComparison.Ordinal) || bracket == 0)
                throw new UserError("'" + original + "': write array elements as name[index], e.g. \"DB\".values[3] or #list[#i].");
            var name = part.Substring(0, bracket).Trim().Trim('"');
            var inner = part.Substring(bracket + 1, part.Length - bracket - 2);
            if (inner.Contains("[")) throw new UserError("'" + original + "': an index that is itself an array element is not supported by tia_add_call; use tia_edit_networks.");
            var component = new XElement(ns + "Component", new XAttribute("Name", name), new XAttribute("AccessModifier", "Array"));
            foreach (var raw in inner.Split(','))
            {
                var index = raw.Trim();
                if (System.Text.RegularExpressions.Regex.IsMatch(index, @"^[+-]?\d+$"))
                    component.Add(new XElement(ns + "Access", new XAttribute("Scope", "LiteralConstant"),
                        new XElement(ns + "Constant", new XElement(ns + "ConstantType", "DInt"), new XElement(ns + "ConstantValue", index))));
                else if (index.StartsWith("#", StringComparison.Ordinal))
                    component.Add(new XElement(ns + "Access", new XAttribute("Scope", "LocalVariable"), Symbol(ns, index.Substring(1), original)));
                else if (index.StartsWith("\"", StringComparison.Ordinal))
                    component.Add(new XElement(ns + "Access", new XAttribute("Scope", "GlobalVariable"), Symbol(ns, index, original)));
                else throw new UserError("'" + original + "': the index '" + index + "' must be a number, #local or \"Tag\".");
            }
            return component;
        }

        // ------------------------------------------------------------- the network

        /// <summary>Builds the &lt;SW.Blocks.CompileUnit&gt; of the call network (pure; tested without TIA Portal).</summary>
        internal static string Build(string flgNetNamespace, string language, string callee, string blockType, string instance, bool multiInstance,
                                     List<Pin> pins, IDictionary<string, string> assignments, string culture, string title, string comment, out List<string> open) =>
            Build(flgNetNamespace, language, callee, blockType, instance, multiInstance, pins, assignments, new[] { culture }, title, comment, out open);

        /// <summary>Title and comment are written in every given language (the project's languages), so they show whatever language TIA Portal displays.</summary>
        internal static string Build(string flgNetNamespace, string language, string callee, string blockType, string instance, bool multiInstance,
                                     List<Pin> pins, IDictionary<string, string> assignments, IList<string> cultures, string title, string comment, out List<string> open)
        {
            XNamespace ns = flgNetNamespace;
            var lad = string.Equals(language, "LAD", StringComparison.OrdinalIgnoreCase);
            var isFb = string.Equals(blockType, "FB", StringComparison.OrdinalIgnoreCase);
            var unknown = assignments.Keys.Where(k => !pins.Any(p => string.Equals(p.Name, k, StringComparison.OrdinalIgnoreCase))).ToList();
            if (unknown.Count > 0)
                throw new UserError(callee + " has no parameter " + string.Join(", ", unknown.Select(u => "'" + u + "'")) + ". Its parameters: " +
                                    string.Join(", ", pins.Select(p => p.Name + " (" + p.Section + ", " + p.Type + ")")) + ".");

            string Assigned(Pin p) => assignments.FirstOrDefault(a => string.Equals(a.Key, p.Name, StringComparison.OrdinalIgnoreCase)).Value;
            var missing = pins.Where(p => string.IsNullOrWhiteSpace(Assigned(p)) && (p.Section == "InOut" || (!isFb && p.Section == "Input"))).ToList();
            if (missing.Count > 0)
                throw new UserError("These parameters must be assigned: " + string.Join(", ", missing.Select(p => p.Name + " (" + p.Section + ", " + p.Type + ")")) +
                                    (isFb ? " (in/out parameters always need an operand)." : " (an FC needs all its inputs and in/outs)."));

            var uid = 21;
            var parts = new List<XElement>();
            var wires = new List<XElement>();
            var accessOf = new Dictionary<Pin, int>();
            foreach (var p in pins)
            {
                var operand = Assigned(p);
                if (string.IsNullOrWhiteSpace(operand)) continue;
                parts.Add(Access(ns, operand, p.Type, uid));
                accessOf[p] = uid++;
            }
            var callUid = uid++;
            var callInfo = new XElement(ns + "CallInfo", new XAttribute("Name", callee), new XAttribute("BlockType", isFb ? "FB" : "FC"));
            if (isFb)
                callInfo.Add(new XElement(ns + "Instance", new XAttribute("Scope", multiInstance ? "LocalVariable" : "GlobalVariable"), new XAttribute("UId", uid++),
                    new XElement(ns + "Component", new XAttribute("Name", instance))));
            foreach (var p in pins)
                callInfo.Add(new XElement(ns + "Parameter", new XAttribute("Name", p.Name), new XAttribute("Section", p.Section), new XAttribute("Type", p.Type)));
            parts.Add(new XElement(ns + "Call", new XAttribute("UId", callUid), callInfo));

            var wireUid = uid + 100;   // wires and open connections get their own range
            var openUid = uid + 300;
            wires.Add(new XElement(ns + "Wire", new XAttribute("UId", wireUid++),
                lad ? new XElement(ns + "Powerrail") : new XElement(ns + "OpenCon", new XAttribute("UId", openUid++)),
                new XElement(ns + "NameCon", new XAttribute("UId", callUid), new XAttribute("Name", "en"))));
            open = new List<string>();
            foreach (var p in pins)
            {
                var pinCon = new XElement(ns + "NameCon", new XAttribute("UId", callUid), new XAttribute("Name", p.Name));
                var isOut = p.Section == "Output" || p.Section == "Return";
                XElement other;
                if (accessOf.TryGetValue(p, out var a)) other = new XElement(ns + "IdentCon", new XAttribute("UId", a));
                else { other = new XElement(ns + "OpenCon", new XAttribute("UId", openUid++)); open.Add(p.Name); }
                wires.Add(isOut ? new XElement(ns + "Wire", new XAttribute("UId", wireUid++), pinCon, other)
                                : new XElement(ns + "Wire", new XAttribute("UId", wireUid++), other, pinCon));
            }

            // the text in the editing language (the first culture) only, the others empty: as TIA Portal writes what is typed in
            // the editor and what tia_write_source / tia_write_tags write (decided 2026-12-06; was: the same text in every language)
            XElement Text(string composition, string text, int id) =>
                new XElement("MultilingualText", new XAttribute("ID", (id).ToString("X", CultureInfo.InvariantCulture)), new XAttribute("CompositionName", composition),
                    new XElement("ObjectList", cultures.Select((culture, i) =>
                        new XElement("MultilingualTextItem", new XAttribute("ID", (id + 1 + i).ToString("X", CultureInfo.InvariantCulture)), new XAttribute("CompositionName", "Items"),
                            new XElement("AttributeList", new XElement("Culture", culture), new XElement("Text", i == 0 ? text ?? "" : ""))))));

            var unit = new XElement("SW.Blocks.CompileUnit", new XAttribute("ID", "F00"), new XAttribute("CompositionName", "CompileUnits"),
                new XElement("AttributeList",
                    new XElement("NetworkSource", new XElement(ns + "FlgNet", new XElement(ns + "Parts", parts), new XElement(ns + "Wires", wires))),
                    new XElement("ProgrammingLanguage", lad ? "LAD" : "FBD")),
                new XElement("ObjectList", Text("Comment", comment, 0xF01), Text("Title", title, 0xF01 + cultures.Count + 1)));
            return unit.ToString(SaveOptions.None);
        }

        // ------------------------------------------------------------- the tool

        public static object AddCall(TiaSession session, PlcRef plc, string block, string callee, string instance, bool multiInstance,
                                     JsonObject parameters, int? afterNetwork, string title, string comment, string instanceFolder, bool review)
        {
            if (string.IsNullOrWhiteSpace(block)) throw new UserError("'block' (the block that gets the new network) is required.");
            if (string.IsNullOrWhiteSpace(callee)) throw new UserError("'call' (the FB or FC to call) is required.");
            PlcOps.CheckFolderName(instanceFolder);
            // "ZZ_Callee" as written in a network: block names cannot contain a quote (PlcOps.BlockNameProblem), so drop them
            block = block.Trim().Trim('"');
            callee = callee.Trim().Trim('"');
            Safety.RefuseExisting(plc, block);                                      // before anything, also the instance DB, is written
            var targetXml = NetworkEdit.BlockXml(plc, block, review, out var target, out _, session);
            var targetDoc = XDocument.Parse(targetXml);
            var language = NetworkEdit.Language(NetworkEdit.BlockElement(targetDoc)) ?? "";
            if (!language.Equals("LAD", StringComparison.OrdinalIgnoreCase) && !language.Equals("FBD", StringComparison.OrdinalIgnoreCase))
                throw new UserError("'" + block + "' is a " + language + " block; tia_add_call adds LAD/FBD networks. " +
                                    (language.Equals("GRAPH", StringComparison.OrdinalIgnoreCase)
                                        ? "In GRAPH a call belongs in a step action, which tia_add_call does not write: change the step with tia_read_networks and tia_edit_networks (part S7), or add it in TIA Portal's GRAPH editor."
                                        : language.IndexOf("STL", StringComparison.OrdinalIgnoreCase) >= 0
                                            ? "In STL add a network with a CALL statement (tia_read_networks, then tia_edit_networks)."
                                            : "In SCL write the call in the source (tia_write_source)."));
            var units = NetworkEdit.Units(targetDoc);
            var ns = targetDoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "FlgNet")?.Name.Namespace.NamespaceName
                     ?? "http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v5";

            // the called block: in TIA Portal, or still a pending change (review mode)
            List<Pin> pins = null;
            string blockType, calleeFolder = null;
            var called = PlcOps.FindBlockOrType(plc, callee);
            Staging.Item pendingCallee = null;
            if (called != null)
            {
                blockType = called.Item.GetType().Name;
                calleeFolder = called.Folder;
                try { pins = InterfaceFromXml(PlcOps.ExportXml(called.Item, withDefaults: false)); } catch (UserError) { throw; } catch { pins = null; }
                if (pins == null || pins.Count == 0)
                {
                    // no interface in the export: read it from the generated source (SCL, or STL for an STL block)
                    var calleeLanguage = Late.Str(called.Item, "ProgrammingLanguage") ?? "";
                    try { pins = InterfaceFromSource(PlcOps.GenerateSource(plc, called.Item, calleeLanguage.Equals("STL", StringComparison.OrdinalIgnoreCase) ? "awl" : "scl"), callee) ?? pins; }
                    catch (Exception e) when (!(e is LateBindingException)) { Log.Warn("Interface of " + callee + " not readable from its source: " + e.Message); }
                }
            }
            else
            {
                pendingCallee = Staging.Pending(plc).LastOrDefault(i => i.Kind == Staging.Kinds.Source
                                                                                  && i.Targets.Contains(callee, StringComparer.OrdinalIgnoreCase));
                if (pendingCallee == null) throw new UserError("No FB or FC named '" + callee + "' in " + plc.Label + " (and none waiting as a pending change). Use tia_list_blocks to find its exact name; SCL blocks are written with tia_write_source, LAD/FBD blocks created with tia_create_block.");
                var source = Staging.Payload(pendingCallee);
                pins = InterfaceFromSource(source, callee);
                blockType = Regex.IsMatch(source, @"FUNCTION_BLOCK\s+""?" + Regex.Escape(callee) + @"\b", RegexOptions.IgnoreCase) ? "FB" : "FC";
                calleeFolder = pendingCallee.Folder;
            }
            if (blockType != "FB" && blockType != "FC") throw new UserError("'" + callee + "' is a " + blockType + "; only FBs and FCs can be called. tia_list_blocks shows the kind of each block.");
            if (pins == null) throw new UserError("The interface of '" + callee + "' could not be read. Compile that block (tia_compile) and try again.");

            var assignments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (parameters != null)
                foreach (var kv in parameters)
                    assignments[kv.Key] = kv.Value == null ? null : kv.Value is JsonValue v && v.TryGetValue<string>(out var str) ? str : kv.Value.ToJsonString();

            var result = new Dictionary<string, object> { ["plc"] = plc.Label, ["block"] = block, ["call"] = callee, ["block_type"] = blockType };
            var declareStatic = false;
            Action makeInstanceDb = null;

            // instance: a single-instance DB (created when missing) or a multi-instance in the calling FB
            if (blockType == "FB")
            {
                if (multiInstance)
                {
                    if (string.IsNullOrWhiteSpace(instance)) throw new UserError("A multi-instance needs 'instance': the name of the static variable in " + block + ".");
                    var targetKind = NetworkEdit.BlockElement(targetDoc).Name.LocalName.Replace("SW.Blocks.", "");
                    if (targetKind != "FB") throw new UserError("Multi-instances only exist in FBs; '" + block + "' is a " + targetKind + ".");
                    // seen on V20 (2026-12-06): the static "self : ZZ_Lang_Lad" in ZZ_Lang_Lad was written, and the block no
                    // longer compiled ("Data type ... leads to a direct or indirect recursion")
                    if (string.Equals(block, callee, StringComparison.OrdinalIgnoreCase))
                        throw new UserError("'" + block + "' cannot hold a multi-instance of itself: its static variable would contain the whole FB again, " +
                                            "which TIA Portal refuses (recursion). Nothing was changed. Call it with an instance DB instead (leave out multi_instance).");
                    instance = instance.Trim().TrimStart('#').Trim('"');
                    var declared = MultiInstanceType(targetDoc, instance);
                    if (declared == null)
                    {
                        // without the static the block does not compile ("Missing instance DB"), and there is no tool to
                        // change a LAD/FBD block's interface: declare it with the call
                        declareStatic = true;
                        result["static_added"] = instance + " : \"" + callee + "\"";
                    }
                    else if (!declared.Trim('"').Equals(callee, StringComparison.OrdinalIgnoreCase))
                        throw new UserError("'" + instance + "' is a static variable of type " + declared + " in " + block + ", not \"" + callee + "\". Pass another 'instance'.");
                }
                else
                {
                    instance = string.IsNullOrWhiteSpace(instance) ? callee + "_DB" : instance.Trim().Trim('"');
                    var db = PlcOps.FindBlockOrType(plc, instance);
                    var dbPending = db == null && Staging.Pending(plc).Any(i => i.Targets.Contains(instance, StringComparer.OrdinalIgnoreCase));
                    if (db == null && !dbPending)
                    {
                        var dbSource = "DATA_BLOCK \"" + instance + "\"\n\"" + callee + "\"\nBEGIN\nEND_DATA_BLOCK\n";
                        makeInstanceDb = () => result["instance_db"] = PlcOps.WriteSource(session, plc, dbSource, null, "db", keepSource: false, compile: true, review: review,
                                                                   folder: string.IsNullOrWhiteSpace(instanceFolder) ? calleeFolder : instanceFolder);
                    }
                    else if (db != null && Late.Str(db.Item, "InstanceOfName") is string of && !string.IsNullOrEmpty(of) && !of.Equals(callee, StringComparison.OrdinalIgnoreCase))
                        throw new UserError("'" + instance + "' is the instance DB of '" + of + "', not of '" + callee + "'. Pass another 'instance'.");
                    else result["instance_db"] = instance + (dbPending ? " (waiting as a pending change)" : " (exists)");
                }
            }
            else instance = null;

            var cultures = Cultures(session, targetDoc);
            var position = afterNetwork ?? units.Count;
            var unit = Build(ns, language, callee, blockType, instance, multiInstance, pins, assignments, cultures,
                             string.IsNullOrWhiteSpace(title) ? "Call " + callee : title, comment, out var open);
            // a new block's only network is empty (tia_create_block): the call takes its place instead of being added after it
            var fillEmpty = afterNetwork == null && units.Count == 1 && IsEmpty(units[0]);
            var change = fillEmpty ? new NetworkEdit.Edit { Action = "replace", Network = 1, Xml = unit }
                                   : new NetworkEdit.Edit { Action = "insert_after", Network = position, Xml = unit };
            if (makeInstanceDb != null)
            {
                // a wrong parameter or network number was found only after the instance DB was made, which then stayed (2026-12-14)
                NetworkEdit.Merge(targetXml, new List<NetworkEdit.Edit> { change }, out _, out _);
                makeInstanceDb();
            }
            var staticName = instance;
            var edit = NetworkEdit.EditNetworks(session, plc, block, new List<NetworkEdit.Edit> { change }, review,
                                                declareStatic ? xml => DeclareMultiInstance(xml, staticName, callee) : (Func<string, string>)null, tool: "tia_add_call");
            foreach (var kv in edit) result[kv.Key] = kv.Value;
            result["new_network"] = fillEmpty ? 1 : position + 1;
            if (fillEmpty) result["filled_empty_network"] = true;
            result["instance"] = instance == null ? null : (multiInstance ? "#" : "") + instance;
            result["assigned"] = pins.Where(p => assignments.ContainsKey(p.Name)).ToDictionary(p => p.Name, p => (object)assignments[p.Name]);
            if (open.Count > 0) result["left_open"] = open;
            if (!review) result["hint"] = "Compile '" + block + "' (tia_compile) to check the call.";
            return result;
        }

        /// <summary>The data type of the calling FB's static variable <paramref name="name"/>, or null when there is none.</summary>
        internal static string MultiInstanceType(XDocument blockDoc, string name) =>
            StaticSection(blockDoc)?.Elements().FirstOrDefault(m => m.Name.LocalName == "Member"
                && string.Equals((string)m.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase))?.Attribute("Datatype")?.Value;

        static XElement StaticSection(XDocument blockDoc) =>
            blockDoc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Section" && (string)e.Attribute("Name") == "Static");

        /// <summary>
        /// Adds the static variable of a multi-instance call to the calling FB (pure; tested without TIA Portal), in the form
        /// TIA Portal V20 imports: &lt;Member Name="x" Datatype="&amp;quot;FB&amp;quot;" /&gt; at the end of the static section.
        /// </summary>
        internal static string DeclareMultiInstance(string blockXml, string name, string callee)
        {
            var doc = XDocument.Parse(blockXml, LoadOptions.PreserveWhitespace);
            if (MultiInstanceType(doc, name) != null) return blockXml;
            var section = StaticSection(doc);
            if (section == null)
            {
                // an FB without a static section in the export: add one after InOut (the order TIA Portal exports)
                var sections = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Sections")
                               ?? throw new UserError("The interface of the calling FB could not be read; declare '" + name + "' as a static variable first.");
                section = new XElement(sections.Name.Namespace + "Section", new XAttribute("Name", "Static"));
                var inOut = sections.Elements().FirstOrDefault(e => (string)e.Attribute("Name") == "InOut");
                if (inOut != null) inOut.AddAfterSelf(section); else sections.Add(section);
            }
            section.Add(new XElement(section.Name.Namespace + "Member", new XAttribute("Name", name), new XAttribute("Datatype", "\"" + callee + "\"")));
            return doc.Declaration != null ? doc.Declaration + Environment.NewLine + doc.Root : doc.ToString(SaveOptions.None);
        }

        /// <summary>A network without any instruction (e.g. the one a new block starts with).</summary>
        internal static bool IsEmpty(XElement unit)
        {
            var source = unit.Descendants().FirstOrDefault(e => e.Name.LocalName == "NetworkSource");
            return source == null || !source.Descendants().Any(e => e.Name.LocalName == "Access" || e.Name.LocalName == "Part" || e.Name.LocalName == "Call" || e.Name.LocalName == "StatementList");
        }

        /// <summary>The editing language first, then the project's other languages and those the block's texts already use.</summary>
        internal static List<string> Cultures(TiaSession session, XDocument block)
        {
            var list = new List<string>();
            void Add(string c) { if (!string.IsNullOrWhiteSpace(c) && !list.Contains(c, StringComparer.OrdinalIgnoreCase)) list.Add(c); }
            try { Add(session.EditingCulture()); } catch { }
            try { foreach (var c in session.ProjectCultures()) Add(c); } catch { }
            if (block != null)
                foreach (var c in block.Descendants().Where(e => e.Name.LocalName == "Culture").Select(e => e.Value)) Add(c);
            if (list.Count == 0) list.Add("en-US");
            return list;
        }
    }
}
