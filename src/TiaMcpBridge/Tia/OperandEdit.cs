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
    /// tia_edit_networks, actions operand and negate (backlog item 57): one operand or constant of a LAD/FBD network exchanged, or a
    /// contact or input turned into its opposite. Only the characters of that one element are cut out of the export and written
    /// anew, so nothing else in the block can change. In 19,479 of 19,479 uses in real exports each element belongs to one place.
    /// </summary>
    internal static partial class OperandEdit
    {
        const string Nothing = " Nothing was changed.";

        internal sealed class Edit
        {
            public string Action;           // operand, negate, add, remove
            public int Network;
            public string Old, New;
            public bool All;
            public string At;               // add: the coil, box input or signal
            public bool Closed;             // add: NOT in front of the new signal
        }

        /// <summary>What is known about a global name: its data type, or its members (a DB), or nothing.</summary>
        internal sealed class Global
        {
            public string Kind;             // tag, constant, db; null: there is none
            public string Type;             // tag, constant
            public List<XElement> Members;  // db; null when it could not be read
            public string Unread;           // why its members or type are not known
            public bool Safety;
        }

        /// <summary>The project, as far as the edit asks it (tests give their own).</summary>
        internal sealed class Lookup
        {
            public Func<string, Global> Global;
            public Func<string, List<XElement>> TypeMembers;     // of a PLC data type or FB; null: not readable
        }

        internal sealed class Result
        {
            public string Xml;
            public List<string> Done = new List<string>();
            public List<string> Notes = new List<string>();
            /// <summary>add and remove: each condition that changed, before and after.</summary>
            public List<Dictionary<string, object>> Conditions = new List<Dictionary<string, object>>();
            /// <summary>Operands written at a changed place, with their network.</summary>
            public List<(string operand, int network)> Written = new List<(string, int)>();
        }

        internal static bool Is(JsonNode edit) => edit is JsonObject o && Action(o) is string a && (a == "operand" || a == "negate" || IsCondition(a));

        static string Action(JsonObject o) => o["action"]?.ToString()?.Trim().ToLowerInvariant();

        internal static List<Edit> ParseEdits(JsonArray edits)
        {
            var list = new List<Edit>();
            foreach (var node in edits)
            {
                if (!Is(node)) throw new UserError("'operand', 'negate', 'add' and 'remove' cannot stand in one call with replace, insert or delete: network numbers could shift. Send them in a call of their own." + Nothing);
                var o = (JsonObject)node;
                var action = Action(o);
                if (o["part"] != null) throw new UserError("'" + action + "' is for LAD and FBD networks. In a GRAPH block replace the whole part." + Nothing);
                if (!int.TryParse(o["network"]?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var network)) throw new UserError("'" + action + "' needs 'network', a number." + Nothing);
                string old = o["old"]?.ToString()?.Trim(), now = o["new"]?.ToString()?.Trim();
                if (action == "add")
                {
                    var not = Regex.Match(now ?? "", @"^NOT\s+(.+)$", RegexOptions.IgnoreCase);
                    if (not.Success) now = not.Groups[1].Value.Trim();
                    if (string.IsNullOrEmpty(now)) throw new UserError("'add' needs 'new': the signal that comes on top, e.g. \"Tag\" or NOT \"Tag\"." + Nothing);
                    var at = Regex.Replace(o["at"]?.ToString() ?? "", @"\s+", " ").Trim();
                    list.Add(new Edit { Action = action, Network = network, New = now, Closed = not.Success, At = at.Length == 0 ? null : at });
                    continue;
                }
                if (string.IsNullOrEmpty(old)) throw new UserError("'" + action + "' needs 'old': the operand as the network shows it, e.g. \"Tag\", \"DB\".member, #local or T#2s." + Nothing);
                if (action == "operand" && string.IsNullOrEmpty(now)) throw new UserError("'operand' needs 'new': what takes the place of " + old + "." + Nothing);
                if (action == "negate" && !string.IsNullOrEmpty(now)) throw new UserError("'negate' takes no 'new'. To exchange the operand as well, send an 'operand' edit for the same place." + Nothing);
                list.Add(new Edit { Action = action, Network = network, Old = old, New = now, All = o["all"]?.ToString()?.ToLowerInvariant() == "true" });
            }
            if (list.Any(e => IsCondition(e.Action)) && !list.All(e => IsCondition(e.Action))) throw new UserError("'add' and 'remove' cannot stand in one call with operand or negate: the places could change. Send them in a call of their own." + Nothing);
            return list;
        }

        // ------------------------------------------------------------- operands as elements

        static IEnumerable<XElement> Kids(XElement e, string name) => e?.Elements().Where(x => x.Name.LocalName == name) ?? Enumerable.Empty<XElement>();
        static XElement Kid(XElement e, string name) => Kids(e, name).FirstOrDefault();
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static readonly Regex Slice = new Regex(@"\.%([XBWD]\d+)$", RegexOptions.IgnoreCase);

        /// <summary>The element of an operand written as in TIA Portal; a slice (.%X0) is an attribute of the last name.</summary>
        static XElement Element(string text, XNamespace ns, string type)
        {
            var slice = Slice.Match(text);
            var plain = slice.Success ? text.Substring(0, slice.Index) : text;
            if (Regex.IsMatch(Regex.Replace(plain, "\"[^\"]*\"", "x"), @"\[[^\]]*\["))
                throw new UserError("'" + text + "': an index that is itself an array element cannot be written here. Replace the network instead (action replace)." + Nothing);
            XElement e;
            try { e = CallNetwork.Access(ns, plain, type, 0); }
            catch (UserError x) { throw new UserError(x.Message + Nothing); }
            if (!slice.Success) return e;
            var last = Kid(e, "Symbol")?.Elements().LastOrDefault() ?? throw new UserError("'" + text + "' is not a valid operand: only a variable has bits, bytes and words." + Nothing);
            last.SetAttributeValue("SliceAccessModifier", slice.Groups[1].Value.ToLowerInvariant());
            return e;
        }

        /// <summary>The same text for the same operand, however it is written (quotes, spaces in an index, capitals).</summary>
        static string Canon(XElement access)
        {
            var scope = (string)access.Attribute("Scope") ?? "";
            var constant = Kid(access, "Constant");
            if (constant != null)
                return (string)constant.Attribute("Name") is string name && name.Length > 0 ? (scope == "LocalConstant" ? "#" : "\"") + name.ToLowerInvariant()
                    : "=" + (Kid(constant, "ConstantValue")?.Value ?? constant.Value).Trim().ToLowerInvariant();
            var symbol = Kid(access, "Symbol");
            if (symbol == null) return "%" + SimaticMl.OperandText(access).ToLowerInvariant();
            return (scope.StartsWith("Local", StringComparison.Ordinal) ? "#" : "\"") + string.Join("\u0001", Kids(symbol, "Component").Select(c =>
                ((string)c.Attribute("Name") ?? "").ToLowerInvariant() +
                (Kids(c, "Access").Any() ? "[" + string.Join(",", Kids(c, "Access").Select(Canon)) + "]" : "") +
                ((string)c.Attribute("SliceAccessModifier") is string s && s.Length > 0 ? ".%" + s.ToLowerInvariant() : "")));
        }

        /// <summary>Null for what this bridge cannot write itself, e.g. an index that is calculated: such an operand is found by the text that is shown.</summary>
        static string CanonOf(string text)
        {
            try { return Canon(Element(text, XNamespace.None, "Int")); }
            catch (UserError) { return null; }
        }

        /// <summary>Whether this is the operand asked for: the same one, or shown with the same text (a member name with a dot is shown without its quotes).</summary>
        static bool Is(XElement access, string text, string canon) => Canon(access) == canon || Same(SimaticMl.OperandText(access), text);

        // ------------------------------------------------------------- data types

        sealed class Typed
        {
            public string Type;             // null: not known
            public string Missing;          // why there is no such operand
            public string Unread;           // why it is not known
            public bool Constant, Safety;
        }

        static readonly Regex ArrayType = new Regex(@"^Array\s*\[(?<b>[^\]]*)\]\s*of\s+(?<t>.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        static Typed TypeOf(XElement access, List<XElement> sections, Lookup lookup)
        {
            var text = SimaticMl.OperandText(access);
            var constant = Kid(access, "Constant");
            if (constant != null && string.IsNullOrEmpty((string)constant.Attribute("Name")))
            {
                var type = Kid(constant, "ConstantType")?.Value;
                var value = Kid(constant, "ConstantValue")?.Value?.Trim() ?? "";
                return new Typed { Constant = true, Type = type ?? Prefix(value), Unread = "its data type is not in the export" };
            }
            var parts = constant != null ? new List<XElement> { new XElement("Component", new XAttribute("Name", (string)constant.Attribute("Name"))) } : Kids(Kid(access, "Symbol"), "Component").ToList();
            if (parts.Count == 0) return new Typed { Unread = "it is an absolute address" };
            var first = (string)parts[0].Attribute("Name");
            if (((string)access.Attribute("Scope") ?? "").StartsWith("Local", StringComparison.Ordinal))
            {
                foreach (var section in sections)
                    if (Kids(section, "Member").FirstOrDefault(m => Same((string)m.Attribute("Name"), first)) is XElement member)
                    {
                        var typed = Follow((string)member.Attribute("Datatype"), member, parts, 0, text, lookup);
                        typed.Constant = (string)section.Attribute("Name") == "Constant";
                        return typed;
                    }
                return new Typed { Missing = "the block's interface has no '" + first + "'" };
            }
            var global = lookup.Global(first);
            if (global?.Kind == null) return new Typed { Missing = "there is no tag, constant or DB '" + first + "' in this PLC" };
            Typed result;
            if (global.Kind != "db") result = global.Type == null ? new Typed { Unread = global.Unread } : Follow(global.Type, null, parts, 0, text, lookup);
            else if (global.Members == null) result = new Typed { Unread = global.Unread };
            else if (parts.Count == 1) result = new Typed { Type = "\"" + first + "\"" };
            else result = Among(global.Members, "\"" + first + "\"", parts, 1, text, lookup, complete: true);
            result.Constant = global.Kind == "constant";
            result.Safety = global.Safety;
            return result;
        }

        static Typed Among(List<XElement> members, string owner, List<XElement> parts, int at, string text, Lookup lookup, bool complete)
        {
            var name = (string)parts[at].Attribute("Name");
            var member = members.FirstOrDefault(m => Same((string)m.Attribute("Name"), name));
            if (member != null) return Follow((string)member.Attribute("Datatype"), member, parts, at, text, lookup);
            var dotted = members.Select(m => (string)m.Attribute("Name") ?? "").FirstOrDefault(n => n.StartsWith(name + ".", StringComparison.OrdinalIgnoreCase));
            return complete ? new Typed { Missing = owner + " has no '" + name + "'" + (dotted == null ? "" : " (a name with a dot needs quotes: \"" + dotted + "\")") } : new Typed { Unread = "the members of " + owner + " are not in the export" };
        }

        static Typed Follow(string type, XElement member, List<XElement> parts, int at, string text, Lookup lookup)
        {
            type = (type ?? "").Trim();
            var name = (string)parts[at].Attribute("Name");
            var indexes = Kids(parts[at], "Access").ToList();
            if (indexes.Count > 0)
            {
                var array = ArrayType.Match(type);
                if (!array.Success && indexes.Count == 1 && Regex.IsMatch(type, @"^W?String\b", RegexOptions.IgnoreCase)) return new Typed { Type = type.StartsWith("W", StringComparison.OrdinalIgnoreCase) ? "WChar" : "Char" };
                if (!array.Success) return new Typed { Missing = "'" + name + "' is " + type + ", not an array" };
                var bounds = array.Groups["b"].Value.Split(',');
                if (bounds.Length != indexes.Count) return new Typed { Missing = "'" + name + "' is " + type + " and needs " + bounds.Length + (bounds.Length == 1 ? " number" : " numbers") + " in its brackets" };
                for (var i = 0; i < bounds.Length; i++)
                {
                    var ends = bounds[i].Split(new[] { ".." }, StringSplitOptions.None);
                    if (ends.Length == 2 && long.TryParse(ends[0].Trim(), out var low) && long.TryParse(ends[1].Trim(), out var high) &&
                        long.TryParse(SimaticMl.OperandText(indexes[i]), out var n) && (n < low || n > high))
                        return new Typed { Missing = "'" + name + "' is " + type + " and has no element " + n };
                }
                type = array.Groups["t"].Value.Trim();
            }
            if (at == parts.Count - 1)
            {
                var slice = (string)parts[at].Attribute("SliceAccessModifier");
                if (string.IsNullOrEmpty(slice)) return new Typed { Type = type };
                switch (char.ToLowerInvariant(slice[0]))
                {
                    case 'x': return new Typed { Type = "Bool" };
                    case 'b': return new Typed { Type = "Byte" };
                    case 'w': return new Typed { Type = "Word" };
                    default: return new Typed { Type = "DWord" };
                }
            }
            var inside = member == null ? new List<XElement>()
                : Kids(member, "Member").Concat(Kids(member, "Sections").SelectMany(s => Kids(s, "Section")).SelectMany(s => Kids(s, "Member"))).ToList();
            var complete = Same(type, "Struct");
            // a DB's export lists of such a member only the parts with a start value: what it has says the data type itself
            if (type.StartsWith("\"", StringComparison.Ordinal))
            {
                var defined = lookup.TypeMembers(type.Trim('"'));
                if (defined != null) { inside = defined; complete = true; }
                else if (inside.Count == 0) return new Typed { Unread = "the data type " + type + " could not be read" };
            }
            if (inside.Count == 0 && Regex.IsMatch(type, "^(Bool|Byte|Word|DWord|LWord|U?SInt|U?D?Int|U?LInt|L?Real|S5Time|L?Time|Date|Char|WChar)$", RegexOptions.IgnoreCase))
                return new Typed { Missing = "'" + name + "' is " + type + " and has no members" };
            return Among(inside, type, parts, at + 1, text, lookup, complete);
        }

        /// <summary>The data type a typed constant names: T#2s is Time, INT#5 is Int; null for 16#FF.</summary>
        static string Prefix(string value)
        {
            var m = Regex.Match(value ?? "", @"^([A-Za-z]\w*)#");
            if (!m.Success) return null;
            switch (m.Groups[1].Value.ToUpperInvariant())
            {
                case "T": return "Time";
                case "LT": return "LTime";
                case "S5T": return "S5Time";
                case "D": return "Date";
                case "TOD": return "Time_Of_Day";
                case "LTOD": return "LTime_Of_Day";
                case "DT": return "Date_And_Time";
                default: return m.Groups[1].Value;
            }
        }

        /// <summary>Strings of another length fit each other; a Variant or Any takes everything.</summary>
        static bool SameType(string a, string b)
        {
            string Plain(string t) => Regex.Replace(Regex.Replace(t ?? "", @"\s+", ""), @"^(W?String)\[[^\]]*\]$", "$1", RegexOptions.IgnoreCase);
            return Same(Plain(a), Plain(b));
        }

        static bool AnyType(string type) => Regex.IsMatch(type ?? "", "^(Variant|Any)$", RegexOptions.IgnoreCase);

        static readonly Regex Time = new Regex("^L?Time$|^S5Time$", RegexOptions.IgnoreCase);

        /// <summary>A constant for a place of this data type, as TIA Portal exports it.</summary>
        static XElement Constant(string text, string type, string old, XNamespace ns)
        {
            var quoted = text.StartsWith("'", StringComparison.Ordinal);
            if (type == null) throw new UserError("The data type at the place of " + old + " is not known, so " + text + " cannot be checked. Replace the network instead (action replace)." + Nothing);
            var known = Time.IsMatch(type) || Regex.IsMatch(type, "^(Bool|Byte|Word|DWord|LWord|U?SInt|U?D?Int|U?LInt|L?Real)$", RegexOptions.IgnoreCase);
            if (quoted ? !(old.StartsWith("'", StringComparison.Ordinal) && text.Length > 1 && text.EndsWith("'", StringComparison.Ordinal) && (!Same(type, "Char") || text.Length == 3)) : !known)
                throw new UserError(text + " cannot be written here for " + old + ", which is " + type + ". Replace the network instead (action replace)." + Nothing);
            if (!quoted && TagConstants.ValueProblem(type, text) is string problem) throw new UserError(problem + ". " + old + " is " + type + "." + Nothing);
            if (Same(type, "Bool")) text = text.EndsWith("1", StringComparison.Ordinal) || text.EndsWith("TRUE", StringComparison.OrdinalIgnoreCase) ? "TRUE" : "FALSE";
            if (Regex.IsMatch(type, "^L?Real$", RegexOptions.IgnoreCase) && Regex.IsMatch(text, @"^[+-]?\d+$")) text += ".0";
            if (Time.IsMatch(type) || Regex.IsMatch(text, "^[A-Za-z]") && !Same(type, "Bool"))
                return new XElement(ns + "Access", new XAttribute("Scope", "TypedConstant"), new XAttribute("UId", 0), new XElement(ns + "Constant", new XElement(ns + "ConstantValue", text)));
            return new XElement(ns + "Access", new XAttribute("Scope", "LiteralConstant"), new XAttribute("UId", 0),
                new XElement(ns + "Constant", new XElement(ns + "ConstantType", type), new XElement(ns + "ConstantValue", text)));
        }

        static bool IsLiteral(string text) => !(text.StartsWith("#", StringComparison.Ordinal) || text.StartsWith("\"", StringComparison.Ordinal) || text.StartsWith("%", StringComparison.Ordinal)) &&
                                              Regex.IsMatch(text, @"^(TRUE|FALSE|'.*'|[+-]?\d[\w.+-]*|[A-Za-z0-9_]+#\S+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        // ------------------------------------------------------------- places

        sealed class Place
        {
            public string Operand;          // UId of the Access
            public Element Element;
            public string Pin;
            public bool Written;
            public string Text => Name(Element) + (Pin == "operand" ? "" : " " + Pin);
        }

        static string Name(Element e)
        {
            if (e.IsCall) return "\"" + e.Name + "\"";
            switch (e.Name)
            {
                case "Contact": return (e.Negated.Contains("operand") ? "normally closed" : "normally open") + " contact";
                case "Coil": return "coil";
                case "SCoil": return "set coil";
                case "RCoil": return "reset coil";
                case "A": return "AND";
                case "O": return "OR";
                case "X": return "XOR";
                default: return (e.Name ?? "?").ToUpperInvariant();
            }
        }

        static List<Place> Places(FlgNet net)
        {
            var places = new List<Place>();
            foreach (var w in net.Wires)
            {
                if (w.Source.Kind == EndpointKind.Operand)
                    foreach (var t in w.Targets.Where(t => t.Kind == EndpointKind.Pin && net.Elements.ContainsKey(t.UId)))
                    {
                        var e = net.Elements[t.UId];
                        places.Add(new Place { Operand = w.Source.UId, Element = e, Pin = t.Pin, Written = CrossReference.Writes(e, t.Pin) });
                    }
                else if (w.Source.Kind == EndpointKind.Pin && net.Elements.TryGetValue(w.Source.UId, out var from))
                    foreach (var t in w.Targets.Where(t => t.Kind == EndpointKind.Operand)) places.Add(new Place { Operand = t.UId, Element = from, Pin = w.Source.Pin, Written = true });
            }
            return places;
        }

        static readonly Regex LogicInput = new Regex(@"^in\d+$");

        /// <summary>The data type a place itself asks for, where that is certain.</summary>
        static string PinType(Place p)
        {
            if (p.Element.IsCall) return p.Element.Parameters.FirstOrDefault(x => x.Name == p.Pin)?.Type;
            switch (p.Element.Name)
            {
                case "Contact": case "Coil": case "SCoil": case "RCoil": return "Bool";
                case "A": case "O": case "X": return LogicInput.IsMatch(p.Pin) ? "Bool" : null;
                default: return null;
            }
        }

        /// <summary>LAD has no negated inputs: there only a contact turns (seen on V20, 2026-12-30: the import of a negated Bool input of a call was refused).</summary>
        static bool CanNegate(Place p, bool lad) =>
            lad ? p.Element.Name == "Contact" && !p.Element.IsCall && p.Pin == "operand"
            : p.Element.IsCall ? !p.Written && p.Element.Parameters.Any(x => x.Name == p.Pin && x.Section == "Input" && Same(x.Type, "Bool"))
            : p.Element.Name == "Contact" ? p.Pin == "operand"
            : (p.Element.Name == "A" || p.Element.Name == "O") ? LogicInput.IsMatch(p.Pin)
            : p.Element.Name == "Coil" && p.Pin == "in";

        // ------------------------------------------------------------- the edit

        /// <summary>Exchanges the elements in the block's XML (pure; tested without TIA Portal).</summary>
        internal static Result Merge(string xml, IList<Edit> edits, Lookup lookup)
        {
            var doc = XDocument.Parse(xml);
            var units = NetworkEdit.Units(doc);
            var parsed = SimaticMl.Parse(xml);
            var sections = Kids(Kid(Kid(Kid(NetworkEdit.BlockElement(doc), "AttributeList"), "Interface"), "Sections"), "Section").ToList();
            var result = new Result { Xml = xml };
            var cuts = new List<(int start, int length, string text)>();
            var taken = new HashSet<string>();
            foreach (var edit in edits)
            {
                var where = "Network " + edit.Network;
                if (edit.Network < 1 || edit.Network > units.Count) throw new UserError(where + " does not exist (the block has " + units.Count + ")." + Nothing);
                var net = parsed.Networks[edit.Network - 1].Graph;
                if (net == null) throw new UserError(where + " is not a LAD or FBD network with contacts or boxes. Replace it with action replace" + (parsed.Networks[edit.Network - 1].Text == null ? "" : ", or change its text") + "." + Nothing);
                var flg = units[edit.Network - 1].Descendants().First(e => e.Name.LocalName == "FlgNet");
                var accesses = Kids(Kid(flg, "Parts"), "Access").Where(a => a.Attribute("UId") != null).ToDictionary(a => (string)a.Attribute("UId"));
                var wanted = CanonOf(edit.Old);
                var found = Places(net).Where(p => accesses.TryGetValue(p.Operand, out var a) && Is(a, edit.Old, wanted)).ToList();
                if (found.Count == 0) throw new UserError(where + ": " + edit.Old + " is not in it." + Hint(net, accesses.Values, wanted) + Nothing);
                if (found.Count > 1 && !edit.All)
                    throw new UserError(where + ": " + edit.Old + " is at " + found.Count + " places: " + string.Join(", ", found.Select(p => p.Text)) +
                                        ". Ask the user; all=true changes every one of them, action replace only one." + Nothing);
                foreach (var place in found.Select(p => edit.Action + "|" + edit.Network + "|" + (edit.Action == "operand" ? p.Operand : p.Element.UId + "|" + p.Pin)).Distinct())
                    if (!taken.Add(place))
                        throw new UserError(where + ": " + edit.Old + " is changed twice. Give one edit for each place." + Nothing);
                var (unitStart, unitLength) = Unit(xml, edit.Network, units.Count);

                if (edit.Action == "negate")
                {
                    var lad = Same(parsed.Networks[edit.Network - 1].Language, "LAD");
                    var no = found.FirstOrDefault(p => !CanNegate(p, lad));
                    if (no != null)
                        throw new UserError(where + ": " + edit.Old + " at the " + no.Text + " cannot be turned into its opposite here. " + (lad ? "In LAD only contacts can."
                                            : "That works for inputs of AND and OR, and Bool inputs of an assignment or a called block.") + Nothing);
                    foreach (var group in found.GroupBy(p => p.Element.UId))
                    {
                        var name = group.First().Element.IsCall ? "Call" : "Part";
                        var (start, length) = Find(xml, unitStart, unitLength, name, group.Key);
                        // two edits may negate two inputs of one box: both go into the same cut
                        var at = cuts.FindIndex(c => c.start == start);
                        var text = at < 0 ? xml.Substring(start, length) : cuts[at].text;
                        foreach (var p in group)
                        {
                            var had = p.Element.Negated.Contains(p.Pin);
                            text = Negate(text, name, p, Indent(xml, start), had);
                            result.Done.Add("network " + edit.Network + ": " + edit.Old + " at the " + p.Text + (p.Element.Name == "Contact" && !p.Element.IsCall ? had ? " → normally open" : " → normally closed" : had ? " no longer negated" : " negated"));
                        }
                        if (at < 0) cuts.Add((start, length, text)); else cuts[at] = (start, length, text);
                    }
                    continue;
                }

                var old = accesses[found[0].Operand];
                var was = TypeOf(old, sections, lookup);
                var type = was.Type ?? found.Select(PinType).FirstOrDefault(t => t != null && !AnyType(t));
                XElement now;
                Typed typed;
                if (IsLiteral(edit.New))
                {
                    if (found.FirstOrDefault(p => p.Written) is Place target) throw new UserError(where + ": the " + target.Text + " writes " + edit.Old + ", and a constant cannot be written. Give a tag or variable." + Nothing);
                    now = Constant(edit.New, type, SimaticMl.OperandText(old), flg.Name.Namespace);
                    typed = new Typed { Type = type, Constant = true };
                }
                else
                {
                    now = Element(edit.New, flg.Name.Namespace, "Int");
                    typed = TypeOf(now, sections, lookup);
                    if (typed.Missing != null) throw new UserError(edit.New + " does not exist: " + typed.Missing + "." + Nothing);
                    if (typed.Constant)
                    {
                        if (found.FirstOrDefault(p => p.Written) is Place target) throw new UserError(where + ": the " + target.Text + " writes " + edit.Old + ", and " + edit.New + " is a constant. Give a tag or variable." + Nothing);
                        var name = (string)now.Descendants().First(e => e.Name.LocalName == "Component").Attribute("Name");
                        now = new XElement(flg.Name.Namespace + "Access", new XAttribute("Scope", edit.New.StartsWith("#", StringComparison.Ordinal) ? "LocalConstant" : "GlobalConstant"), new XAttribute("UId", 0),
                            new XElement(flg.Name.Namespace + "Constant", new XAttribute("Name", name)));
                    }
                    // what a pin asks for itself only counts where nothing is converted: an Int fits a DInt input
                    if (was.Type == null && type != null && !Same(type, "Bool")) type = null;
                    if (typed.Type != null && type != null && !SameType(typed.Type, type))
                        throw new UserError(edit.New + " is " + typed.Type + ", but " + edit.Old + " in network " + edit.Network + " is " + type + ". Another data type needs another box: replace the network (action replace)." + Nothing);
                    if (typed.Safety && found.Any(p => p.Written)) throw new UserError(edit.New + " belongs to the safety program, and the standard program must not write it." + Nothing);
                    if (typed.Type == null || type == null)
                        result.Notes.Add("The data type of " + (typed.Type == null ? edit.New + " was not checked: " + typed.Unread : edit.Old + " is not known, so it was not compared with " + edit.New) + ". The compile shows whether it fits.");
                }
                if (Canon(now) == Canon(old)) throw new UserError(where + ": " + edit.New + " is what stands there already." + Nothing);
                foreach (var group in found.GroupBy(p => p.Operand))
                {
                    var (start, length) = Find(xml, unitStart, unitLength, "Access", group.Key);
                    now.SetAttributeValue("UId", group.Key);
                    cuts.Add((start, length, Text(now, xml, start)));
                }
                if (found.Any(p => p.Written)) result.Written.Add((edit.New, edit.Network));
                result.Done.Add("network " + edit.Network + ": " + edit.Old + " → " + edit.New + " (" + string.Join(", ", found.Select(p => p.Text)) + ")");
            }
            foreach (var cut in cuts.OrderByDescending(c => c.start)) result.Xml = result.Xml.Substring(0, cut.start) + cut.text + result.Xml.Substring(cut.start + cut.length);
            return result;
        }

        static string Hint(FlgNet net, IEnumerable<XElement> accesses, string wanted)
        {
            var list = accesses.ToList();
            var inside = list.Where(a => a.Descendants().Any(d => d.Name.LocalName == "Access" && Canon(d) == wanted)).Select(SimaticMl.OperandText).Distinct().ToList();
            if (inside.Count > 0) return " It only stands in the brackets of an array there: give the whole operand, " + string.Join(" or ", inside.Take(3)) + ".";
            if (net.Elements.Values.FirstOrDefault(e => !string.IsNullOrEmpty(e.Instance) && wanted != null && CanonOf(e.Instance.StartsWith("#", StringComparison.Ordinal) ? e.Instance : "\"" + e.Instance.Replace("\"", "") + "\"") == wanted) is Element box)
                return " It is the instance of " + Name(box) + ", which is not changed here.";
            var names = list.Select(SimaticMl.OperandText).Distinct().ToList();
            return names.Count == 0 ? " The network has no operands." : " It has " + string.Join(", ", names.Take(20)) + (names.Count > 20 ? " and " + (names.Count - 20) + " more" : "") + ".";
        }

        // ------------------------------------------------------------- the characters

        static (int start, int length) Unit(string xml, int network, int count)
        {
            var units = Regex.Matches(xml, @"<SW\.Blocks\.CompileUnit\b.*?</SW\.Blocks\.CompileUnit>", RegexOptions.Singleline);
            if (units.Count != count) throw new UserError("The networks could not be found one by one in what TIA Portal exported. Replace the network instead (action replace)." + Nothing);
            return (units[network - 1].Index, units[network - 1].Length);
        }

        /// <summary>Where the element with this UId stands in the text; an Access may hold others (an index).</summary>
        static (int start, int length) Find(string xml, int from, int length, string name, string uid)
        {
            var open = new Regex("<" + name + @"\s(?:[^<>]*\s)?UId=""" + Regex.Escape(uid) + @"""[^<>]*>").Match(xml, from, length);
            if (!open.Success) throw new UserError("The place was not found in what TIA Portal exported. Replace the network instead (action replace)." + Nothing);
            if (open.Value.EndsWith("/>", StringComparison.Ordinal)) return (open.Index, open.Length);
            var depth = 0;
            foreach (Match tag in new Regex("<" + name + @"(?=[\s>])[^<>]*>|</" + name + ">").Matches(xml.Substring(open.Index, from + length - open.Index)))
            {
                if (tag.Value[1] == '/') depth--;
                else if (!tag.Value.EndsWith("/>", StringComparison.Ordinal)) depth++;
                if (depth == 0) return (open.Index, tag.Index + tag.Length);
            }
            throw new UserError("The place has no end in what TIA Portal exported." + Nothing);
        }

        static string Break(string xml) => xml.Contains("\r\n") ? "\r\n" : "\n";

        /// <summary>The line break and the spaces before this place; empty when it does not start its line.</summary>
        static string Indent(string xml, int start)
        {
            var i = start;
            while (i > 0 && (xml[i - 1] == ' ' || xml[i - 1] == '\t')) i--;
            return i > 0 && xml[i - 1] == '\n' ? Break(xml) + xml.Substring(i, start - i) : "";
        }

        static string Text(XElement e, string xml, int start)
        {
            var indent = Indent(xml, start);
            var text = Regex.Replace(e.ToString(indent.Length > 0 ? SaveOptions.None : SaveOptions.DisableFormatting), @"\sxmlns=""[^""]*""", "");
            return indent.Length > 0 ? Regex.Replace(text, "\r?\n", indent) : text;
        }

        /// <summary>A Part or Call with the negation of this pin added or taken away. It stands after everything but a comment (the schema's order).</summary>
        static string Negate(string text, string name, Place place, string indent, bool had)
        {
            var pin = place.Pin;
            var line = indent.Length > 0 ? indent + "  " : "";
            if (had)
            {
                text = new Regex(@"\s*<Negated Name=""" + Regex.Escape(pin) + @"""\s*(?:/>|>\s*</Negated>)").Replace(text, "", 1);
                return Regex.Replace(text, "^(<" + name + @"\b[^<>]*?)\s*>\s*</" + name + ">$", "$1 />");
            }
            var own = "<Negated Name=\"" + pin + "\" />";
            if (text.EndsWith("/>", StringComparison.Ordinal) && text.IndexOf('<', 1) < 0) return text.Substring(0, text.Length - 2).TrimEnd() + ">" + line + own + indent + "</" + name + ">";
            // in the order of the pins, as TIA Portal writes them
            int Order(string p) => place.Element.IsCall ? place.Element.Parameters.FindIndex(x => x.Name == p) : p.StartsWith("in", StringComparison.Ordinal) && int.TryParse(p.Substring(2), out var n) ? n : -1;
            var later = Regex.Matches(text, @"<Negated Name=""([^""]*)""").Cast<Match>().FirstOrDefault(m => Order(m.Groups[1].Value) > Order(pin));
            var comment = later?.Index ?? text.IndexOf("<Comment", StringComparison.Ordinal);
            var at = (comment >= 0 ? text.Substring(0, comment) : text.Substring(0, text.Length - name.Length - 3)).TrimEnd().Length;
            return text.Substring(0, at) + line + own + text.Substring(at);
        }

        // ------------------------------------------------------------- the project

        internal static Lookup InProject(PlcRef plc)
        {
            List<XElement> Members(object item)
            {
                var doc = XDocument.Parse(PlcOps.ExportXml(item, withDefaults: false));
                var attributes = Kid(doc.Root?.Elements().FirstOrDefault(e => e.Name.LocalName.StartsWith("SW.", StringComparison.Ordinal)), "AttributeList");
                return Kids(Kid(Kid(attributes, "Interface"), "Sections"), "Section").Where(s => (string)s.Attribute("Name") != "Temp" && (string)s.Attribute("Name") != "Constant").SelectMany(s => Kids(s, "Member")).ToList();
            }
            Global Look(string name)
            {
                foreach (var (table, _) in PlcOps.AllTagTables(plc))
                    foreach (var (list, kind) in new[] { ("Tags", "tag"), ("UserConstants", "constant"), ("SystemConstants", "constant") })
                        if (Late.TryGet(table, list) is object all && Late.TryFind(all, name) is object hit)
                            return new Global { Kind = kind, Type = Late.Str(hit, "DataTypeName"), Unread = "TIA Portal does not say it" };
                var found = PlcOps.FindBlockOrType(plc, name);
                if (found != null && !found.IsType && (Late.Str(found.Item, "ProgrammingLanguage") ?? "").IndexOf("DB", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var db = new Global { Kind = "db", Safety = Safety.ReadNote(plc, found.Item) != null };
                    try { db.Members = Members(found.Item); }
                    catch (Exception e) when (!(e is OutOfMemoryException)) { db.Unread = "the DB could not be read (" + Offline.PlainWords.Said(e).Trim().TrimEnd('.') + ")"; }
                    if (db.Members != null && db.Members.Count == 0) { db.Members = null; db.Unread = "the DB's export names no members"; }
                    return db;
                }
                if (PlcOps.UnderSystemBlocks(plc, name) != null) return new Global { Kind = "db", Unread = "it is a system block" };
                if (Staging.Pending(plc).Any(i => i.Targets.Contains(name, StringComparer.OrdinalIgnoreCase))) return new Global { Kind = "db", Unread = "it is still a pending change" };
                if (Staging.Pending(plc).Any(i => i.Kind == Staging.Kinds.Tags || i.XmlKind == "tagtable")) return new Global { Kind = "tag", Unread = "it is not in the project; a pending change of a tag table may bring it" };
                return null;
            }
            var seen = new Dictionary<string, Global>(StringComparer.OrdinalIgnoreCase);
            return new Lookup
            {
                Global = name => seen.TryGetValue(name, out var g) ? g : seen[name] = Look(name),
                TypeMembers = name =>
                {
                    try { return PlcOps.FindBlockOrType(plc, name) is PlcOps.Found f ? Members(f.Item) : null; }
                    catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Warn("Members of " + name + " not read: " + e.Message); return null; }
                },
            };
        }

        /// <summary>Who else writes an operand that is now written here (pure): blocks from the index, and other networks of the block itself.</summary>
        internal static List<string> OtherWriters(string operand, int network, string block, BlockDocument merged, IEnumerable<Usage> index)
        {
            var name = CrossReference.Normalize(operand);
            bool Writes(Usage u) => (u.Access ?? "").Contains("W") && CrossReference.Normalize(u.Operand) == name;
            var own = CrossReference.FromBlock(merged).Where(Writes).ToList();
            var here = own.FirstOrDefault(u => u.Network == network);
            if (here != null) own.Remove(here);
            var others = operand.StartsWith("#", StringComparison.Ordinal) ? Enumerable.Empty<Usage>() : index.Where(u => !Same(u.Block, block) && !(u.Operand ?? "").StartsWith("#", StringComparison.Ordinal) && Writes(u));
            return own.Select(u => "this block, " + u.Where).Concat(others.Select(u => u.Block + ", " + u.Where)).Distinct().ToList();
        }

        public static object Apply(TiaSession session, PlcRef plc, string name, JsonArray editsJson, bool review)
        {
            var edits = ParseEdits(editsJson);
            Safety.RefuseExisting(plc, name);
            string fromImport = null;
            var xml = NetworkEdit.BlockXml(plc, name, review, out var found, out var pending, session, n => fromImport = n);
            if (GraphEdit.IsGraph(NetworkEdit.Language(NetworkEdit.BlockElement(XDocument.Parse(xml)))))
                throw new UserError("'" + name + "' is a GRAPH block: replace 'part' (S7 or T3) instead." + Nothing);
            var merged = IsCondition(edits[0].Action) ? MergeConditions(xml, edits, InProject(plc)) : Merge(xml, edits, InProject(plc));

            var notes = new List<string>(merged.Notes);
            if (fromImport != null) notes.Add(fromImport);
            if (merged.Written.Count > 0)
            {
                IEnumerable<Usage> index = Enumerable.Empty<Usage>();
                if (merged.Written.Any(w => !w.operand.StartsWith("#", StringComparison.Ordinal)))
                    try
                    {
                        var now = XrefIndex.Update(session, plc);
                        index = now.Usages.ToList();
                        if (now.Failed.Count > 0) notes.Add(now.Failed.Count + " blocks or tables could not be read, so a write in them is not seen.");
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        Log.Warn("Other writers not looked up: " + e.Message);
                        notes.Add("Whether other blocks write the new operand was not checked: " + Offline.PlainWords.Said(e));
                    }
                var doc = SimaticMl.Parse(merged.Xml);
                foreach (var (operand, network) in merged.Written)
                {
                    var others = OtherWriters(operand, network, name, doc, index);
                    if (others.Count > 0) notes.Add("Tell the user: " + operand + " is also written in " + string.Join("; ", others.Take(5)) + (others.Count > 5 ? " and " + (others.Count - 5) + " more places" : "") + ". The last write in the cycle wins.");
                }
            }

            var what = string.Join("; ", merged.Done) + ", the rest unchanged";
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
                if (!review) info["hint"] = "Compile the block (tia_compile with its name) to check it.";
            }
            info["edits"] = merged.Done;
            if (merged.Conditions.Count > 0) info["conditions"] = merged.Conditions;
            NetworkEdit.AddChanges(info, xml, merged.Xml, session.ShownCulture());
            if (notes.Count > 0) info["notes"] = notes;
            return info;
        }
    }
}
