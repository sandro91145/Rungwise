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
    /// tia_create_block: a new LAD/FBD FC or FB with its interface and one empty network, built by the bridge in the format
    /// this project's own blocks are exported in (version header, interface namespace, attributes). No SimaticML by hand;
    /// the logic is added afterwards with tia_add_call or tia_edit_networks.
    /// </summary>
    internal static class NewBlock
    {
        internal sealed class Member
        {
            public string Name, Type, Comment, StartValue;
            public bool Retain;
        }

        /// <summary>The sections a block's interface has, in export order (the API names Claude uses → SimaticML).</summary>
        static readonly (string key, string section)[] FbSections =
            { ("input", "Input"), ("output", "Output"), ("in_out", "InOut"), ("static", "Static"), ("temp", "Temp"), ("constant", "Constant") };
        static readonly (string key, string section)[] FcSections =
            { ("input", "Input"), ("output", "Output"), ("in_out", "InOut"), ("temp", "Temp"), ("constant", "Constant") };

        const string DefaultInterfaceNamespace = "http://www.siemens.com/automation/Openness/SW/Interface/v5";
        static readonly Regex Identifier = new Regex(@"^[A-Za-z_][A-Za-z0-9_]*$");
        // TIA Portal takes member names with umlauts, spaces and other special characters (seen on V20: "mit Leerzeichen",
        // Länge, Maß), but no quotes. In the "Name : Type" form a name with a space or colon is quoted, as in SCL.
        static readonly Regex MemberName = new Regex(@"^[^""\p{C}]+$");
        static readonly Regex Declaration = new Regex(@"^\s*(?:""(?<name>[^""]+)""|(?<name>[^"":\s]+))\s*:\s*(?<type>.+?)\s*(?::=\s*(?<start>.+?))?\s*(?://\s*(?<comment>.*))?$");

        // ------------------------------------------------------------- interface from the tool arguments

        /// <summary>
        /// One section: an array of "Name : Type := start // comment" strings or {name, type, start_value, comment, retain} objects.
        /// </summary>
        internal static List<Member> ParseMembers(JsonNode node, string section)
        {
            var list = new List<Member>();
            if (node == null) return list;
            if (!(node is JsonArray array)) throw new UserError("interface." + section + " must be a list, e.g. [\"Start : Bool // start request\"].");
            foreach (var item in array)
            {
                Member m;
                if (item is JsonValue v && v.TryGetValue<string>(out var text))
                {
                    var d = Declaration.Match(text);
                    if (!d.Success) throw new UserError("interface." + section + ": '" + text + "' is not 'Name : Type' (optionally ':= start' and '// comment').");
                    m = new Member
                    {
                        Name = d.Groups["name"].Value, Type = d.Groups["type"].Value.Trim().TrimEnd(';').Trim(),
                        StartValue = d.Groups["start"].Success ? d.Groups["start"].Value.Trim().TrimEnd(';') : null,
                        Comment = d.Groups["comment"].Success ? d.Groups["comment"].Value.Trim() : null,
                    };
                }
                else if (item is JsonObject o)
                {
                    string S(string k) => o[k] is JsonValue jv && jv.TryGetValue<string>(out var x) ? x : o[k]?.ToJsonString();
                    m = new Member { Name = S("name"), Type = S("type"), StartValue = S("start_value"), Comment = S("comment"),
                                     Retain = o["retain"] is JsonValue r && r.TryGetValue<bool>(out var b) && b };
                }
                else throw new UserError("interface." + section + ": every entry must be a string like \"Start : Bool\" or an object {\"name\", \"type\"}.");
                if (string.IsNullOrWhiteSpace(m.Name) || !MemberName.IsMatch(m.Name.Trim()))
                    throw new UserError("interface." + section + ": '" + m.Name + "' is not a valid name (no quotes or control characters; " +
                                        "in the \"Name : Type\" form, put a name with spaces in quotes: \"\\\"Mit Lücke\\\" : Bool\").");
                if (PlcOps.LongNameProblem(m.Name, "member") is string tooLong)
                    throw new UserError("interface." + section + ": '" + PlcOps.Shown(m.Name.Trim()) + "' " + tooLong + ".");
                if (string.IsNullOrWhiteSpace(m.Type)) throw new UserError("interface." + section + ": '" + m.Name + "' has no data type. Write it as 'Name : Type', e.g. \"Start : Bool\".");
                m.Name = m.Name.Trim();
                m.Type = m.Type.Trim();
                list.Add(m);
            }
            return list;
        }

        /// <summary>
        /// TIA Portal (V20) refuses start values on an FC's parameters and temps and on any block's temps: the import fails with
        /// "The value cannot be changed" only when the change is applied. Refuse them up front, naming the members.
        /// </summary>
        internal static void CheckStartValues(string kind, IDictionary<string, List<Member>> sections)
        {
            var allowed = kind == "FB" ? new[] { "input", "output", "in_out", "static", "constant" } : new[] { "constant" };
            var wrong = sections.Where(kv => !allowed.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
                                .SelectMany(kv => kv.Value.Where(m => !string.IsNullOrEmpty(m.StartValue)).Select(m => kv.Key + "." + m.Name)).ToList();
            if (wrong.Count == 0) return;
            throw new UserError("Start values are not possible for " + string.Join(", ", wrong) + ": " +
                (kind == "FC" ? "an FC keeps no values between calls, so only its constants have a value (set inputs with the call's operands)."
                              : "temporary variables have no start value (set them in the first network).") +
                " Remove ':= ...' there.");
        }

        /// <summary>
        /// Retentive values live in the instance DB: TIA Portal V20 keeps them for an FB's input, output, in_out and static
        /// members (seen in its own export, Remanence="Retain"), but an FC, temps and constants have nothing to keep.
        /// Refuse retain there instead of dropping it without a word.
        /// </summary>
        internal static void CheckRetain(string kind, IDictionary<string, List<Member>> sections)
        {
            var allowed = kind == "FB" ? new[] { "input", "output", "in_out", "static" } : new string[0];
            var wrong = sections.Where(kv => !allowed.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
                                .SelectMany(kv => kv.Value.Where(m => m.Retain).Select(m => kv.Key + "." + m.Name)).ToList();
            if (wrong.Count == 0) return;
            throw new UserError("retain is not possible for " + string.Join(", ", wrong) + ": " +
                (kind == "FC" ? "an FC has no instance DB to keep values in (use an FB, or keep the value in a retentive DB)."
                              : "temporary variables and constants keep no value (only an FB's input, output, in_out and static can be retentive).") +
                " Remove \"retain\" there.");
        }

        /// <summary>One interface entry as it was written into the block: "Name : Type := start // comment (retain)".</summary>
        internal static string Describe(Member m, string section) =>
            (m.Name.IndexOfAny(new[] { ' ', ':' }) >= 0 ? "\"" + m.Name + "\"" : m.Name) + " : " + m.Type
            + (string.IsNullOrEmpty(m.StartValue) ? "" : " := " + m.StartValue)
            + (string.IsNullOrEmpty(m.Comment) ? "" : " // " + m.Comment)
            + (m.Retain ? " (retain)" : "");

        // ------------------------------------------------------------- the block

        /// <summary>The SimaticML document of the new block (pure; tested without TIA Portal).</summary>
        internal static string Build(string kind, string language, string name, int number, bool autoNumber,
                                     IDictionary<string, List<Member>> sections, string returnType, IList<string> cultures, string title, string comment,
                                     PlcOps.ExportStyle style)
        {
            var isFb = kind == "FB";
            XNamespace ins = style?.InterfaceNamespace ?? DefaultInterfaceNamespace;
            var order = style?.AttributeOrder;

            // texts in the editing language (the first culture) only, the others empty, like TIA Portal (see CallNetwork.Build)
            XElement Texts(string composition, string text) =>
                new XElement("MultilingualText", new XAttribute("ID", "0"), new XAttribute("CompositionName", composition),
                    new XElement("ObjectList", cultures.Select((c, i) =>
                        new XElement("MultilingualTextItem", new XAttribute("ID", "0"), new XAttribute("CompositionName", "Items"),
                            new XElement("AttributeList", new XElement("Culture", c), new XElement("Text", i == 0 ? text ?? "" : ""))))));

            XElement MemberElement(Member m, string section)
            {
                var e = new XElement(ins + "Member", new XAttribute("Name", m.Name), new XAttribute("Datatype", m.Type));
                if (m.Retain) e.Add(new XAttribute("Remanence", "Retain"));
                if (!string.IsNullOrEmpty(m.Comment))
                    e.Add(new XElement(ins + "Comment", new XElement(ins + "MultiLanguageText", new XAttribute("Lang", cultures[0]), m.Comment)));   // as TIA Portal's SCL import writes it
                if (!string.IsNullOrEmpty(m.StartValue)) e.Add(new XElement(ins + "StartValue", m.StartValue));
                return e;
            }

            var sectionList = (isFb ? FbSections : FcSections).Select(s => new XElement(ins + "Section", new XAttribute("Name", s.section),
                (sections.TryGetValue(s.key, out var members) ? members : new List<Member>()).Select(m => MemberElement(m, s.section)))).ToList();
            if (!isFb)
                sectionList.Add(new XElement(ins + "Section", new XAttribute("Name", "Return"),
                    new XElement(ins + "Member", new XAttribute("Name", "Ret_Val"), new XAttribute("Datatype", string.IsNullOrWhiteSpace(returnType) ? "Void" : returnType.Trim()))));

            var attributes = new List<XElement>
            {
                new XElement("AutoNumber", autoNumber ? "true" : "false"),
                new XElement("Interface", new XElement(ins + "Sections", sectionList)),
                new XElement("MemoryLayout", "Optimized"),
                new XElement("Name", name),
                new XElement("Number", number.ToString(CultureInfo.InvariantCulture)),
                new XElement("ProgrammingLanguage", language),
            };
            // only what this TIA Portal version exports itself
            if (order != null && order.Contains("Namespace")) attributes.Add(new XElement("Namespace"));
            if (order != null && order.Contains("SetENOAutomatically")) attributes.Add(new XElement("SetENOAutomatically", "false"));
            attributes = attributes.OrderBy(a => order != null && order.Contains(a.Name.LocalName) ? order.IndexOf(a.Name.LocalName) : 1000)
                                   .ThenBy(a => a.Name.LocalName, StringComparer.Ordinal).ToList();

            var network = new XElement("SW.Blocks.CompileUnit", new XAttribute("ID", "0"), new XAttribute("CompositionName", "CompileUnits"),
                new XElement("AttributeList", new XElement("NetworkSource"), new XElement("ProgrammingLanguage", language)),
                new XElement("ObjectList", Texts("Comment", ""), Texts("Title", "")));

            var root = new XElement("Document");
            if (!string.IsNullOrEmpty(style?.EngineeringVersion)) root.Add(new XElement("Engineering", new XAttribute("version", style.EngineeringVersion)));
            root.Add(new XElement("SW.Blocks." + kind, new XAttribute("ID", "0"),
                new XElement("AttributeList", attributes),
                new XElement("ObjectList", Texts("Comment", comment), network, Texts("Title", title))));
            var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
            NetworkEdit.Renumber(doc);
            return doc.Declaration + Environment.NewLine + doc.Root;
        }

        // ------------------------------------------------------------- data type typos

        static readonly string[] ElementaryTypes =
        {
            "Bool", "Byte", "Word", "DWord", "LWord", "SInt", "Int", "DInt", "LInt", "USInt", "UInt", "UDInt", "ULInt", "Real", "LReal",
            "Time", "LTime", "S5Time", "Date", "Time_Of_Day", "TOD", "LTime_Of_Day", "LTOD", "Date_And_Time", "DT", "LDT", "DTL",
            "Char", "WChar", "String", "WString", "Variant", "Pointer", "Any", "Void", "Struct",
            // valid too, and close enough to the ones above to be taken for a typo
            "Timer", "Counter", "Block_FB", "Block_FC", "Block_DB", "DB_ANY",
            // IEC timers, counters and edges as multi-instances (TON is one edit away from TOD)
            "TON", "TOF", "TP", "TONR", "CTU", "CTD", "CTUD", "R_TRIG", "F_TRIG",
        };

        /// <summary>
        /// TIA Portal imports an interface with an unknown data type without complaint and only the compile says "Data type
        /// Intt is unknown". Warn at once about the two common slips: a PLC data type or FB written without quotes, and a
        /// near miss of an elementary type; and any other unquoted name that is neither (seen on V20: "ZZ_NoSuchUdt" passed
        /// without a word). IEC system types (TON_TIME, IEC_TIMER, ...) are valid without quotes and never in this PLC's blocks.
        /// </summary>
        static readonly Regex SystemType = new Regex(@"^(?:(?:TON|TOF|TP|TONR|CTU|CTD|CTUD)_\w+|IEC_\w+|R_TRIG|F_TRIG|ErrorStruct|Error_Struct|\w+_TYPE" +
            // hardware, event and connection system types (HW_IO := 257 is common), TCON/TADDR parameter types
            @"|(?:HW|OB|EVENT|CONN|DB|TCON|TADDR|IP|AOM)_\w+|PORT|RTM|PIP|CREF|NREF)$", RegexOptions.IgnoreCase);

        internal static List<string> TypeWarnings(PlcRef plc, IEnumerable<(string section, Member member)> members) =>
            TypeWarnings(plc, members, out _);

        /// <param name="withStartValue">Members with such a type and a start value: TIA Portal V20 refuses the whole import
        /// ("Unable to set values at member 'Delay' because the member does not have a valid type"), so they are refused up front.</param>
        internal static List<string> TypeWarnings(PlcRef plc, IEnumerable<(string section, Member member)> members, out List<string> withStartValue)
        {
            var warnings = new List<string>();
            withStartValue = new List<string>();
            foreach (var (section, m) in members)
            {
                var type = (m.Type ?? "").Trim();
                var of = Regex.Match(type, @"^Array\s*\[.*\]\s+of\s+(?<t>.+)$", RegexOptions.IgnoreCase);
                if (of.Success) type = of.Groups["t"].Value.Trim();
                type = Regex.Replace(type, @"\s*\[.*\]$", "");            // String[20]
                if (type.Length == 0 || type.StartsWith("\"") || !Identifier.IsMatch(type)) continue;
                if (ElementaryTypes.Contains(type, StringComparer.OrdinalIgnoreCase)) continue;
                // before the typo check: OB_ANY is one edit from DB_ANY, PORT two from Word
                if (SystemType.IsMatch(type) && PlcOps.FindBlockOrType(plc, type) == null) continue;
                var where = section + " '" + m.Name + " : " + m.Type + "'";
                string warning;
                if (PlcOps.FindBlockOrType(plc, type) != null)
                    warning = where + ": PLC data types and FBs are written in quotes, e.g. \"" + type + "\". Without them TIA Portal " +
                              "reports an unknown data type when compiling.";
                else
                {
                    var near = ElementaryTypes.Where(t => Distance(t.ToLowerInvariant(), type.ToLowerInvariant()) <= (t.Length <= 3 ? 1 : 2))
                                              .OrderBy(t => Distance(t.ToLowerInvariant(), type.ToLowerInvariant())).FirstOrDefault();
                    if (near != null)
                        warning = where + ": '" + type + "' is not an S7 data type. Did you mean " + near + "? TIA Portal accepts the block " +
                                  "but its compile fails with \"Data type " + type + " is unknown\".";
                    else
                        warning = where + ": '" + type + "' is neither an S7 data type nor a PLC data type or FB of this PLC. If it is one " +
                                  "you still create, write it in quotes (\"" + type + "\") and create it before compiling.";
                }
                if (!string.IsNullOrEmpty(m.StartValue)) withStartValue.Add(where + " := " + m.StartValue);
                warnings.Add(warning);
            }
            return warnings;
        }

        static int Distance(string a, string b)
        {
            var d = new int[a.Length + 1, b.Length + 1];
            for (int i = 0; i <= a.Length; i++) d[i, 0] = i;
            for (int j = 0; j <= b.Length; j++) d[0, j] = j;
            for (int i = 1; i <= a.Length; i++)
                for (int j = 1; j <= b.Length; j++)
                    d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            return d[a.Length, b.Length];
        }

        static readonly Regex StagedBlockNumber = new Regex(@"<SW\.Blocks\.(?<kind>FC|FB|OB|GlobalDB|InstanceDB)\b[^>]*>[\s\S]*?<Number>(?<n>\d+)</Number>");

        /// <summary>
        /// The numbers of blocks of this type that wait as pending changes of this PLC (in review mode, three new FCs staged one
        /// after the other all got FC 12 when only TIA Portal was asked).
        /// </summary>
        internal static HashSet<int> PendingNumbers(PlcRef plc, string kind)
        {
            var result = new HashSet<int>();
            foreach (var item in Staging.Pending(plc))
            {
                string payload;
                try { payload = Staging.Payload(item); }
                catch { continue; }
                if (payload.IndexOf("<Number>", StringComparison.Ordinal) < 0) continue;
                foreach (Match m in StagedBlockNumber.Matches(payload))
                    if (m.Groups["kind"].Value == kind && int.TryParse(m.Groups["n"].Value, out var n)) result.Add(n);
            }
            return result;
        }

        // ------------------------------------------------------------- the tool

        public static object Create(TiaSession session, PlcRef plc, string name, string type, string language, JsonObject iface, string returnType,
                                    int? number, string folder, string title, string comment, bool review)
        {
            name = (name ?? "").Trim().Trim('"');
            if (name.Length == 0) throw new UserError("'name' is required.");
            var nameProblem = PlcOps.BlockNameProblem(name);
            if (nameProblem != null) throw new UserError("'" + name + "' " + nameProblem);
            PlcOps.CheckFolderName(folder);
            var kind = (type ?? "FC").Trim().ToUpperInvariant();
            if (kind != "FC" && kind != "FB") throw new UserError("'type' must be FC or FB (for SCL blocks, DBs and UDTs use tia_write_source).");
            language = (language ?? "LAD").Trim().ToUpperInvariant();
            if (language != "LAD" && language != "FBD") throw new UserError("'language' must be LAD or FBD (for SCL use tia_write_source).");
            if (PlcOps.FindBlockOrType(plc, name) != null) throw new UserError("A block named '" + name + "' already exists. Choose another name, or change it with tia_edit_networks.");
            if (Staging.Pending(plc).Any(i => i.Targets.Contains(name, StringComparer.OrdinalIgnoreCase)))
                throw new UserError("'" + name + "' is already waiting as a pending change. Apply or discard that one first (tia_pending_changes), or choose another name.");

            var keys = (kind == "FB" ? FbSections : FcSections).Select(s => s.key).ToList();
            var sections = new Dictionary<string, List<Member>>(StringComparer.OrdinalIgnoreCase);
            if (iface != null)
                foreach (var kv in iface)
                {
                    var key = kv.Key.Trim().ToLowerInvariant().Replace("inout", "in_out").Replace("in-out", "in_out");
                    if (!keys.Contains(key))
                        throw new UserError("interface." + kv.Key + " is not a section of an " + kind + ". Use: " + string.Join(", ", keys) + (kind == "FC" ? " (an FC has no static variables)." : "."));
                    sections[key] = ParseMembers(kv.Value, key);
                }
            var duplicates = sections.Values.SelectMany(m => m).GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            if (duplicates.Count > 0) throw new UserError("The interface declares " + string.Join(", ", duplicates) + " more than once. Every name may be there only once, in all sections together.");
            if (kind == "FB" && !string.IsNullOrWhiteSpace(returnType)) throw new UserError("Only an FC has a return value. Leave it out and give the FB an output instead.");
            CheckStartValues(kind, sections);
            CheckRetain(kind, sections);

            // a free number of this block type (pending new blocks count as taken)
            var taken = new HashSet<int>(PlcOps.AllBlocks(plc).Where(b => b.item.GetType().Name == kind).Select(b => Late.TryGet(b.item, "Number")).OfType<int>());
            var pendingNumbers = PendingNumbers(plc, kind);
            if (number.HasValue && taken.Contains(number.Value)) throw new UserError(kind + " " + number + " is already used. Leave 'number' out to take a free one.");
            if (number.HasValue && pendingNumbers.Contains(number.Value))
                throw new UserError(kind + " " + number + " is taken by a new block that waits as a pending change. Leave 'number' out to take a free one.");
            taken.UnionWith(pendingNumbers);
            var used = number ?? Enumerable.Range(1, 59999).First(n => !taken.Contains(n));

            var sampled = PlcOps.StyleOf(plc);
            var style = sampled ?? PlcOps.DefaultStyle(OpennessRuntime.Loaded?.Major ?? 0);
            var cultures = CallNetwork.Cultures(session, null);
            var typeMembers = sections.SelectMany(kv => kv.Value.Select(m => (kv.Key, m))).ToList();
            if (kind == "FC" && !string.IsNullOrWhiteSpace(returnType)) typeMembers.Add(("return", new Member { Name = "Ret_Val", Type = returnType.Trim() }));
            var typeWarnings = TypeWarnings(plc, typeMembers, out var withStartValue);
            if (withStartValue.Count > 0)
                throw new UserError("Nothing was created: TIA Portal refuses a start value on a member whose data type it does not know " +
                                    "(\"Unable to set values at member ... because the member does not have a valid type\"): " +
                                    string.Join("; ", withStartValue) + ". " + string.Join(" ", typeWarnings));
            var xml = Build(kind, language, name, used, autoNumber: !number.HasValue, sections, returnType, cultures, title, comment, style);
            var summary = name + " (new " + language + " " + kind + " " + used + ", " + sections.Values.Sum(m => m.Count) + " interface entries, one empty network)";
            var result = PlcOps.ImportXml(session, plc, "block", xml, string.IsNullOrWhiteSpace(folder) ? null : FolderPath.Normal(folder),
                                          review: review, reviewSummary: summary, tool: "tia_create_block") as Dictionary<string, object>
                         ?? new Dictionary<string, object>();
            result["block"] = name;
            result["type"] = kind;
            result["language"] = language;
            result["number"] = used;
            // everything that went into the block, so the answer does not look as if start values or comments were lost
            result["interface"] = sections.ToDictionary(kv => kv.Key, kv => (object)kv.Value.Select(m => Describe(m, kv.Key)).ToList());
            if (kind == "FC") result["return_type"] = string.IsNullOrWhiteSpace(returnType) ? "Void" : returnType.Trim();
            if (typeWarnings.Count > 0) result["warnings"] = typeWarnings;
            if (sampled == null) result["note"] = "This PLC has no block to copy the export format from; the bridge's own format for " +
                                                  (style != null ? style.EngineeringVersion : "TIA Portal V17–V19") + " was used.";
            result["next"] = "Add the logic with tia_add_call (its first call fills the empty network) or tia_edit_networks, then compile.";
            return result;
        }
    }
}
