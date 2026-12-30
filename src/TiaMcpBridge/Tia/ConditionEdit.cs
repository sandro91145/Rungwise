using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_edit_networks, actions add and remove (backlog item 58): one signal more, or one less, that a coil, a box input or one branch of a LAD/FBD
    /// network needs. The bridge builds the wires. The new network is then evaluated beside the old one: every output must be exactly what was asked
    /// and all others as before, else nothing is changed.
    /// </summary>
    internal static partial class OperandEdit
    {
        static bool IsCondition(string action) => action == "add" || action == "remove";

        static readonly HashSet<string> Gates = new HashSet<string> { "A", "O", "X" }, Contacts = new HashSet<string> { "Contact", "PContact", "NContact" },
            Compares = new HashSet<string> { "Gt", "Lt", "Ge", "Le", "Eq", "Ne" }, Coils = new HashSet<string> { "Coil", "SCoil", "RCoil", "PCoil", "NCoil" }, Edges = new HashSet<string> { "PBox", "NBox", "PCoil", "NCoil", "R_TRIG", "F_TRIG" };

        /// <summary>Where a condition arrives (a coil, an input of a box), or one signal of it (a contact, an input of AND or OR).</summary>
        sealed class Spot
        {
            public Element Element;
            public string Pin;
            public bool Part;                                   // one signal of a condition, not the whole
            public List<string> Names = new List<string>();     // how 'at' can name it, the clearest last
            public string Text => Names[Names.Count - 1];
        }

        static Endpoint Source(FlgNet net, string uid, string pin) => net.Wires.FirstOrDefault(w => w.Targets.Any(t => t.Kind == EndpointKind.Pin && t.UId == uid && t.Pin == pin))?.Source;

        static List<Spot> Spots(FlgNet net)
        {
            var spots = new List<Spot>();
            string OperandAt(string uid, string pin) => Source(net, uid, pin) is Endpoint s && s.Kind == EndpointKind.Operand && net.Operands.TryGetValue(s.UId, out var o) ? o.Text : null;
            foreach (var t in net.Wires.SelectMany(w => w.Targets).Where(t => t.Kind == EndpointKind.Pin && net.Elements.ContainsKey(t.UId)))
            {
                var e = net.Elements[t.UId];
                var spot = new Spot { Element = e, Pin = t.Pin };
                if (!e.IsCall && Contacts.Contains(e.Name))
                {
                    if (t.Pin != "operand" || OperandAt(e.UId, "operand") is not string read) continue;
                    spot.Part = true;
                    spot.Names.AddRange(new[] { read, read + " contact", read + " " + Name(e) });
                }
                else if (!e.IsCall && Gates.Contains(e.Name))
                {
                    if (!LogicInput.IsMatch(t.Pin) || OperandAt(e.UId, t.Pin) is not string read) continue;
                    spot.Part = true;
                    spot.Names.AddRange(new[] { read, read + " " + Name(e), read + " " + Name(e) + " " + t.Pin });
                }
                else if (!e.IsCall && Coils.Contains(e.Name))
                {
                    if (t.Pin != "in") continue;
                    var written = OperandAt(e.UId, "operand") ?? "?";
                    spot.Names.AddRange(new[] { written, written + " coil", written + " " + Name(e) });
                }
                else
                {
                    if (!TakesCondition(e, t.Pin)) continue;
                    if (OperandAt(e.UId, "operand") is string memory) spot.Names.AddRange(new[] { memory, memory + " " + t.Pin });
                    if (!string.IsNullOrEmpty(e.Instance))
                        foreach (var instance in new[] { e.Instance, "\"" + e.Instance.Trim('"') + "\"" }) spot.Names.AddRange(new[] { instance, instance + " " + t.Pin });
                    spot.Names.AddRange(new[] { Name(e), Name(e) + " " + t.Pin });
                    // two timers in one network: the instance tells them apart
                    if (!string.IsNullOrEmpty(e.Instance) && net.Elements.Values.Count(x => Name(x) == Name(e)) > 1) spot.Names.Add(e.Instance + " " + t.Pin);
                }
                spots.Add(spot);
            }
            return spots;
        }

        /// <summary>What 'at' can be in this network.</summary>
        internal static List<string> SpotNames(FlgNet net) => Spots(net).Select(s => s.Text).ToList();

        static bool TakesCondition(Element e, string pin)
        {
            if (pin == "en") return true;
            if (e.IsCall) return e.Parameters.Any(p => p.Name == pin && p.Section == "Input" && Same(p.Type, "Bool"));
            if (Regex.IsMatch(e.Name ?? "", "^(TON|TOF|TP|TONR)$")) return pin == "IN" || pin == "R";
            if (Regex.IsMatch(e.Name ?? "", "^(CTU|CTD|CTUD)$")) return pin == "CU" || pin == "CD" || pin == "R" || pin == "LD";
            if (Regex.IsMatch(e.Name ?? "", "^(Sr|Rs)$")) return Regex.IsMatch(pin, "^[SR]1?$", RegexOptions.IgnoreCase);
            return Edges.Contains(e.Name) && (pin == "in" || pin == "CLK");
        }

        static string Listed(IEnumerable<Spot> spots)
        {
            var names = spots.Select(s => s.Text).Distinct().ToList();
            return string.Join(", ", names.Take(12)) + (names.Count > 12 ? " and " + (names.Count - 12) + " more" : "");
        }

        internal static Result MergeConditions(string xml, IList<Edit> edits, Lookup lookup)
        {
            var result = new Result { Xml = xml };
            foreach (var edit in edits) One(result, edit, lookup);
            return result;
        }

        static void One(Result result, Edit edit, Lookup lookup)
        {
            var where = "Network " + edit.Network;
            UserError No(string why) => new UserError(where + ": " + why + Nothing);
            var xml = result.Xml;
            var doc = XDocument.Parse(xml);
            var units = NetworkEdit.Units(doc);
            if (edit.Network < 1 || edit.Network > units.Count) throw new UserError(where + " does not exist (the block has " + units.Count + ")." + Nothing);
            var network = SimaticMl.Parse(xml).Networks[edit.Network - 1];
            var net = network.Graph ?? throw No("it is not a LAD or FBD network with contacts or boxes.");
            var lad = Same(network.Language, "LAD");
            var (start, length) = Unit(xml, edit.Network, units.Count);
            var text = new Wiring(xml.Substring(start, length), units[edit.Network - 1].Descendants().First(e => e.Name.LocalName == "FlgNet").Name.Namespace);
            var spots = Spots(net);
            var asked = new Asked { Signal = edit.New, Not = edit.Closed };
            string what;
            Spot spot;

            if (edit.Action == "add")
            {
                var candidates = edit.At == null ? spots.Where(s => !s.Part && Source(net, s.Element.UId, s.Pin).Kind != EndpointKind.Open).ToList() : spots.Where(s => s.Names.Any(n => Same(n, edit.At))).ToList();
                if (candidates.Count == 0) throw No((edit.At == null ? "there is no coil or box input with a condition in it." : "no coil, box input or signal " + edit.At + " is in it.") + (spots.Count == 0 ? "" : " 'at' can be: " + Listed(spots.OrderBy(s => s.Part)) + "."));
                if (candidates.Count > 1) throw No("it is not clear where " + edit.New + " belongs. Ask the user, then give 'at': " + Listed(candidates) + ". A coil or box input means its whole condition, a contact or an input of AND or OR only that branch.");
                spot = candidates[0];

                var sections = Kids(Kid(Kid(Kid(NetworkEdit.BlockElement(doc), "AttributeList"), "Interface"), "Sections"), "Section").ToList();
                if (IsLiteral(edit.New)) throw No(edit.New + " is a constant, not a signal. Give a Bool tag or variable.");
                var access = Element(edit.New, text.Ns, "Int");
                var typed = TypeOf(access, sections, lookup);
                if (typed.Missing != null) throw new UserError(edit.New + " does not exist: " + typed.Missing + "." + Nothing);
                if (typed.Constant) throw No(edit.New + " is a constant, not a signal. Give a Bool tag or variable.");
                if (typed.Type != null && !Same(typed.Type, "Bool")) throw No(edit.New + " is " + typed.Type + ", and a condition needs a Bool. A comparison needs action replace.");
                if (typed.Type == null) result.Notes.Add("The data type of " + edit.New + " was not checked: " + typed.Unread + ". The compile shows whether it is a Bool.");

                Add(net, lad, spot, edit, text, access, lookup, sections, No);
                if (lad && spot.Part) asked.Contact = spot.Element.UId; else asked.Pin = (spot.Element.UId, spot.Pin);
                what = (edit.Closed ? "NOT " : "") + edit.New + " added at " + spot.Text;
                if (!spot.Part && Edges.Contains(spot.Element.Name) || Regex.IsMatch(spot.Pin, "^(CU|CD)$"))
                    result.Notes.Add("Tell the user: " + spot.Text + " reacts to a change to TRUE or FALSE, so it now also reacts when " + edit.New + " changes while the rest is fulfilled.");
                if (!spot.Part && (spot.Element.Name == "RCoil" || Regex.IsMatch(spot.Pin, "^R1?$", RegexOptions.IgnoreCase)))
                    result.Notes.Add("Tell the user: this is the reset. It now needs one signal more, so " + spot.Text + " resets less often.");
            }
            else
            {
                var wanted = CanonOf(edit.Old);
                var accesses = Kids(Kid(units[edit.Network - 1].Descendants().First(e => e.Name.LocalName == "FlgNet"), "Parts"), "Access").Where(a => a.Attribute("UId") != null).ToDictionary(a => (string)a.Attribute("UId"));
                var there = Places(net).Where(p => accesses.TryGetValue(p.Operand, out var a) && Is(a, edit.Old, wanted)).ToList();
                if (there.Count == 0) throw No(edit.Old + " is not in it." + Hint(net, accesses.Values, wanted));
                var found = spots.Where(s => s.Part && there.Any(p => p.Element == s.Element && p.Pin == s.Pin)).ToList();
                if (found.Count == 0) throw No(edit.Old + " is no contact and no input of an AND there, but at the " + string.Join(", ", there.Select(p => p.Text)) + ". Only a signal of a condition can be taken out.");
                if (found.Count > 1) throw No(edit.Old + " is a condition at " + found.Count + " places: " + string.Join(", ", found.Select(s => s.Text)) + ". Ask the user which one, and replace the network (action replace).");
                spot = found[0];
                Remove(net, spot, edit, text, No);
                if (Gates.Contains(spot.Element.Name)) asked.Pin = (spot.Element.UId, spot.Pin); else asked.Contact = spot.Element.UId;
                asked.Signal = null;
                what = spot.Text + " taken out";
            }

            if (InOrder(xml.Substring(start, length)) && !InOrder(text.Xml)) throw No("TIA Portal would not take the wires of this network in the order they would then have. Replace the network instead (action replace).");
            var changed = xml.Substring(0, start) + text.Xml + xml.Substring(start + length);
            var after = SimaticMl.Parse(changed).Networks[edit.Network - 1].Graph;
            var ends = spots.Where(s => !s.Part).ToList();
            var checkedBy = Check(net, after, ends, asked);
            if (checkedBy.wrong != null) throw No("the new network would not do what was asked at " + checkedBy.wrong.Text + ". Replace the network instead (action replace).");
            if (edit.Action == "add" && checkedBy.all && checkedBy.differ.Count == 0) throw No(spot.Text + " needs " + (edit.Closed ? "NOT " : "") + edit.New + " already, it would change nothing.");
            if (edit.Action == "add" && checkedBy.never.Count > 0) throw No(checkedBy.never[0].Text + " could never be fulfilled any more: its condition already needs the opposite of " + (edit.Closed ? "NOT " : "") + edit.New + ".");
            var others = checkedBy.differ.Where(s => s != spot).ToList();
            if (edit.Action == "add" && !spot.Part && others.Count > 0)
                throw No("behind " + spot.Text + " the line goes on, so " + edit.New + " would also change " + Listed(others) + ". Ask the user, and replace the network (action replace).");
            result.Xml = changed;
            result.Done.Add("network " + edit.Network + ": " + what);
            foreach (var s in checkedBy.differ)
                result.Conditions.Add(new Dictionary<string, object> { ["at"] = "network " + edit.Network + ", " + s.Text, ["before"] = Offline.OfflineWhyOff.ConditionAt(net, s.Element.UId, s.Pin), ["after"] = Offline.OfflineWhyOff.ConditionAt(after, s.Element.UId, s.Pin) });
            if (checkedBy.differ.Count > 1) result.Notes.Add("Tell the user: this changes " + checkedBy.differ.Count + " conditions, see 'conditions'.");
        }

        /// <summary>Whether the targets of every branching wire have the order of the parts list. TIA Portal refuses an import where they do not.</summary>
        internal static bool InOrder(string network)
        {
            var net = XElement.Parse(network.Substring(network.IndexOf("<FlgNet", StringComparison.Ordinal), network.IndexOf("</FlgNet>", StringComparison.Ordinal) + 9 - network.IndexOf("<FlgNet", StringComparison.Ordinal)));
            var place = new Dictionary<string, int>();
            foreach (var p in net.Elements().First(e => e.Name.LocalName == "Parts").Elements()) place[(string)p.Attribute("UId")] = place.Count;
            return net.Elements().First(e => e.Name.LocalName == "Wires").Elements().All(w =>
            {
                var at = w.Elements().Skip(1).Where(t => t.Name.LocalName == "NameCon").Select(t => place[(string)t.Attribute("UId")]).ToList();
                return at.SequenceEqual(at.OrderBy(i => i));
            });
        }

        // ------------------------------------------------------------- the wires

        static void Add(FlgNet net, bool lad, Spot spot, Edit edit, Wiring text, XElement access, Lookup lookup, List<XElement> sections, Func<string, UserError> no)
        {
            var uid = spot.Element.UId;
            var operand = text.NewUId();
            access.SetAttributeValue("UId", operand);
            XElement Part(string part, string id, params object[] inside) => new XElement(text.Ns + "Part", new XAttribute("Name", part), new XAttribute("UId", id), inside);
            XElement Not(string pin) => new XElement(text.Ns + "Negated", new XAttribute("Name", pin));
            if (lad)
            {
                var contact = text.NewUId();
                if (spot.Part)
                {
                    if (!net.Wires.Any(w => w.Source.Kind == EndpointKind.Pin && w.Source.UId == uid && w.Source.Pin == "out")) throw no("nothing is wired behind " + spot.Text + ".");
                    text.Move(uid, "out", contact, "out");
                    text.Wire(text.Name(uid, "out"), text.Name(contact, "in"));
                }
                else
                {
                    var from = Source(net, uid, spot.Pin);
                    if (from.Kind == EndpointKind.Open) throw no("nothing is wired to " + spot.Text + ".");
                    if (from.Kind == EndpointKind.Operand) throw no("an operand stands directly at " + spot.Text + ", without contacts. Action operand exchanges it; for more conditions replace the network (action replace).");
                    if (spot.Element.Negated.Contains(spot.Pin)) throw no(spot.Text + " is inverted. Replace the network (action replace).");
                    text.Move(uid, spot.Pin, contact, "in");
                    text.Wire(text.Name(contact, "out"), text.Name(uid, spot.Pin));
                }
                text.Access(access);
                text.Part(Part("Contact", contact, edit.Closed ? Not("operand") : null), spot.Element.IsCall ? "Call" : "Part", uid, spot.Part);
                text.Wire(new XElement(text.Ns + "IdentCon", new XAttribute("UId", operand)), text.Name(contact, "operand"));
                return;
            }
            var source = Source(net, uid, spot.Pin);
            if (source.Kind == EndpointKind.Open) throw no("nothing is wired to " + spot.Text + ".");
            if (source.Kind == EndpointKind.Operand && !spot.Part && spot.Element.Name is string && net.Operands.TryGetValue(source.UId, out var direct) && IsLiteral(direct.Text)) throw no("the constant " + direct.Text + " stands at " + spot.Text + ". Action operand exchanges it.");
            var negated = spot.Element.Negated.Contains(spot.Pin);
            var kind = spot.Element.IsCall ? "Call" : "Part";
            text.Access(access);
            // the AND in front, or the AND the signal stands at, gets one input more; it must feed only this place and arrive as it is
            Element and = null;
            if (spot.Part && spot.Element.Name == "A") and = spot.Element;
            else if (source.Kind == EndpointKind.Pin && !negated && net.Elements.TryGetValue(source.UId, out var front) && !front.IsCall && front.Name == "A" && !front.Negated.Contains(source.Pin) &&
                     net.Wires.Where(w => w.Source.Kind == EndpointKind.Pin && w.Source.UId == front.UId).Sum(w => w.Targets.Count) == 1) and = front;
            if (and != null)
            {
                var count = Math.Max(and.Cardinality, 1);
                text.Card(and.UId, count + 1);
                if (edit.Closed) text.Negate(new Place { Element = and, Pin = "in" + (count + 1) }, "Part", false);
                text.Wire(new XElement(text.Ns + "IdentCon", new XAttribute("UId", operand)), text.Name(and.UId, "in" + (count + 1)));
                return;
            }
            var box = text.NewUId();
            text.Move(uid, spot.Pin, box, "in1");
            if (negated) text.Negate(new Place { Element = spot.Element, Pin = spot.Pin }, kind, true);        // the inversion belongs to the old condition, not to the new signal
            text.Part(Part("A", box, new XElement(text.Ns + "TemplateValue", new XAttribute("Name", "Card"), new XAttribute("Type", "Cardinality"), "2"), negated ? Not("in1") : null, edit.Closed ? Not("in2") : null), kind, uid, false);
            text.Wire(new XElement(text.Ns + "IdentCon", new XAttribute("UId", operand)), text.Name(box, "in2"));
            text.Wire(text.Name(box, "out"), text.Name(uid, spot.Pin));
        }

        static void Remove(FlgNet net, Spot spot, Edit edit, Wiring text, Func<string, UserError> no)
        {
            var e = spot.Element;
            const string Choices = " Ask the user what should be left, and replace the network (action replace).";
            if (e.Name == "PContact" || e.Name == "NContact") throw no(spot.Text + " reads an edge and has a memory bit of its own." + Choices);
            var operand = Source(net, e.UId, spot.Pin).UId;
            if (e.Name == "Contact")
            {
                var from = Source(net, e.UId, "in");
                var out_ = net.Wires.FirstOrDefault(w => w.Source.Kind == EndpointKind.Pin && w.Source.UId == e.UId && w.Source.Pin == "out");
                if (from == null || out_ == null) throw no(spot.Text + " is not wired on both sides." + Choices);
                if (from.Kind == EndpointKind.Powerrail)
                    foreach (var t in out_.Targets.Where(t => t.Kind == EndpointKind.Pin && net.Elements.ContainsKey(t.UId)))
                    {
                        var next = net.Elements[t.UId];
                        if (!next.IsCall && next.Name == "O") throw no(spot.Text + " is the only signal of a parallel branch. Without it the branch would always be TRUE, so either the whole branch goes or another signal takes its place." + Choices);
                        if (next.IsCall || !Contacts.Contains(next.Name) && !Compares.Contains(next.Name)) throw no(spot.Text + " is the only condition of " + Name(next) + " " + t.Pin + ": without it that is always TRUE." + Choices);
                    }
                text.Join(e.UId);
                text.Drop("Part", e.UId);
                text.DropOperand(operand);
                return;
            }
            if (e.Name != "A") throw no(spot.Text + " is one of several ways, not a condition all need. Without it the others decide alone." + Choices);
            var count = Math.Max(e.Cardinality, 1);
            if (count < 2) throw no(spot.Text + " is the only condition of its AND." + Choices);
            var at = int.Parse(spot.Pin.Substring(2));
            text.DropOperand(operand);
            if (e.Negated.Contains(spot.Pin)) text.Negate(new Place { Element = e, Pin = spot.Pin }, "Part", true);
            for (var i = at + 1; i <= count; i++) text.RenamePin(e.UId, "in" + i, "in" + (i - 1));
            text.Card(e.UId, count - 1);
        }

        /// <summary>The text of one network, changed only where something is added or taken away.</summary>
        sealed class Wiring
        {
            public string Xml;
            public readonly XNamespace Ns;
            int last;

            public Wiring(string xml, XNamespace ns)
            {
                Xml = xml;
                Ns = ns;
                last = Regex.Matches(xml, @"\bUId=""(\d+)""").Cast<Match>().Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(20).Max();
            }

            public string NewUId() => (++last).ToString(System.Globalization.CultureInfo.InvariantCulture);
            public XElement Name(string uid, string pin) => new XElement(Ns + "NameCon", new XAttribute("UId", uid), new XAttribute("Name", pin));

            Match End(string uid, string pin)
            {
                var m = Regex.Match(Xml, @"<NameCon\b(?=[^<>]*\sUId=""" + Regex.Escape(uid) + @""")(?=[^<>]*\sName=""" + Regex.Escape(pin) + @""")[^<>]*/>");
                return m.Success ? m : throw new UserError("The wire was not found in what TIA Portal exported. Replace the network instead (action replace)." + Nothing);
            }

            void Put(int at, int length, string text) => Xml = Xml.Substring(0, at) + text + Xml.Substring(at + length);

            public void Move(string uid, string pin, string toUid, string toPin)
            {
                var m = End(uid, pin);
                Put(m.Index, m.Length, "<NameCon UId=\"" + toUid + "\" Name=\"" + toPin + "\" />");
            }

            public void RenamePin(string uid, string pin, string to)
            {
                Move(uid, pin, uid, to);
                var (start, length) = Find(Xml, 0, Xml.Length, "Part", uid);
                Put(start, length, Xml.Substring(start, length).Replace("<Negated Name=\"" + pin + "\"", "<Negated Name=\"" + to + "\""));
            }

            void Append(string container, XElement e)
            {
                var close = Xml.LastIndexOf("</" + container + ">", StringComparison.Ordinal);
                var line = Indent(Xml, close);
                var text = Text(e, line);
                Put(close - Math.Max(0, line.Length - Break(Xml).Length), Math.Max(0, line.Length - Break(Xml).Length), (line.Length > 0 ? line.Substring(Break(Xml).Length) + "  " : "") + text + line);
            }

            string Text(XElement e, string line)
            {
                var text = Regex.Replace(e.ToString(line.Length > 0 ? SaveOptions.None : SaveOptions.DisableFormatting), @"\sxmlns=""[^""]*""", "");
                return line.Length > 0 ? Regex.Replace(text, "\r?\n", line + "  ") : text;
            }

            /// <summary>Directly before the part it feeds, or behind the contact it follows: TIA Portal imports a network only when the parts have the order of the targets of each branching wire.</summary>
            public void Part(XElement e, string name, string uid, bool behind)
            {
                var (start, length) = Find(Xml, 0, Xml.Length, name, uid);
                var line = Indent(Xml, start);
                var text = Regex.Replace(e.ToString(line.Length > 0 ? SaveOptions.None : SaveOptions.DisableFormatting), @"\sxmlns=""[^""]*""", "");
                if (line.Length > 0) text = Regex.Replace(text, "\r?\n", line);
                Put(behind ? start + length : start, 0, behind ? line + text : text + line);
            }

            public void Wire(XElement from, XElement to) => Append("Wires", new XElement(Ns + "Wire", new XAttribute("UId", NewUId()), from, to));

            /// <summary>Behind the other operands, which stand before the boxes.</summary>
            public void Access(XElement e)
            {
                var open = Regex.Match(Xml, @"<Parts\s*>");
                var line = Indent(Xml, Xml.LastIndexOf("</Parts>", StringComparison.Ordinal));
                var at = Xml.IndexOf("<Part ", StringComparison.Ordinal);
                var call = Xml.IndexOf("<Call ", StringComparison.Ordinal);
                if (at < 0 || call >= 0 && call < at) at = call;
                var before = at < 0 ? open.Index + open.Length : Xml.Substring(0, at).TrimEnd().Length;
                Put(before, 0, (line.Length > 0 ? line + "  " : "") + Text(e, line));
            }

            public void Drop(string name, string uid)
            {
                var (start, length) = Find(Xml, 0, Xml.Length, name, uid);
                var before = Xml.Substring(0, start).TrimEnd().Length;
                if (Indent(Xml, start).Length == 0) before = start;
                Put(before, start + length - before, "");
            }

            string WireOf(int at) => Regex.Match(Xml.Substring(Xml.LastIndexOf("<Wire ", at, StringComparison.Ordinal)), @"UId=""(\d+)""").Groups[1].Value;

            public void DropOperand(string uid)
            {
                Drop("Wire", WireOf(Regex.Match(Xml, @"<IdentCon\b[^<>]*\sUId=""" + Regex.Escape(uid) + @"""[^<>]*/>").Index));
                Drop("Access", uid);
            }

            /// <summary>What stands behind a contact is wired to what feeds it.</summary>
            public void Join(string contact)
            {
                var wire = WireOf(End(contact, "out").Index);
                var (start, length) = Find(Xml, 0, Xml.Length, "Wire", wire);
                var targets = Regex.Matches(Xml.Substring(start, length), @"<(NameCon|IdentCon|OpenCon)\b[^<>]*/>").Cast<Match>().Select(m => m.Value).Skip(1).ToList();
                Drop("Wire", wire);
                var end = End(contact, "in");
                Put(end.Index, end.Length, string.Join(Indent(Xml, end.Index), targets));
            }

            public void Card(string uid, int count)
            {
                var (start, length) = Find(Xml, 0, Xml.Length, "Part", uid);
                var text = Xml.Substring(start, length);
                var now = new Regex(@"(<TemplateValue\b[^<>]*\bName=""Card""[^<>]*>)\s*\d+\s*(</TemplateValue>)").Replace(text, "${1}" + count + "${2}", 1);
                if (now == text) throw new UserError("The number of inputs of the AND was not found in what TIA Portal exported. Replace the network instead (action replace)." + Nothing);
                Put(start, length, now);
            }

            public void Negate(Place place, string name, bool had)
            {
                var (start, length) = Find(Xml, 0, Xml.Length, name, place.Element.UId);
                Put(start, length, OperandEdit.Negate(Xml.Substring(start, length), name, place, Indent(Xml, start), had));
            }
        }

        // ------------------------------------------------------------- is it what was asked?

        /// <summary>The change as it is meant, said on the old network: at this pin or behind this contact the signal comes on top; without a signal, what stands there counts as TRUE.</summary>
        sealed class Asked
        {
            public string Signal, Contact;
            public bool Not;
            public (string uid, string pin) Pin;
        }

        /// <summary>What a network gives for one state of its signals. What a box or a comparison answers counts as a signal of its own.</summary>
        sealed class Logic
        {
            readonly FlgNet net;
            readonly Asked asked;
            readonly Dictionary<string, Endpoint> feeds = new Dictionary<string, Endpoint>();
            readonly Dictionary<string, bool> known = new Dictionary<string, bool>();
            Func<string, bool> signal;

            public Logic(FlgNet net, Asked asked)
            {
                this.net = net;
                this.asked = asked;
                foreach (var w in net.Wires) foreach (var t in w.Targets.Where(t => t.Kind == EndpointKind.Pin)) feeds[t.UId + "." + t.Pin] = w.Source;
            }

            public void Set(Func<string, bool> now) { signal = now; known.Clear(); }

            bool Extra() => asked.Signal == null || signal(asked.Signal.ToLowerInvariant()) != asked.Not;

            public bool Pin(Element e, string pin)
            {
                var v = feeds.TryGetValue(e.UId + "." + pin, out var from) && Value(from);
                if (e.Negated.Contains(pin)) v = !v;
                if (asked == null || asked.Pin.uid != e.UId || asked.Pin.pin != pin) return v;
                return asked.Signal == null || v && Extra();
            }

            bool Value(Endpoint end)
            {
                if (end.Kind == EndpointKind.Powerrail) return true;
                if (end.Kind == EndpointKind.Open) return false;
                if (end.Kind == EndpointKind.Operand)
                {
                    var text = net.Operands.TryGetValue(end.UId, out var o) ? o.Text ?? "" : "?" + end.UId;
                    return Same(text, "TRUE") || !Same(text, "FALSE") && signal(text.ToLowerInvariant());
                }
                var key = end.UId + "." + end.Pin;
                if (known.TryGetValue(key, out var v)) return v;
                var e = net.Elements[end.UId];
                v = Out(e, end.Pin);
                return known[key] = e.Negated.Contains(end.Pin) ? !v : v;
            }

            bool Out(Element e, string pin)
            {
                if (!e.IsCall)
                {
                    if (Contacts.Contains(e.Name))
                    {
                        var before = Pin(e, "in");
                        if (asked?.Contact == e.UId && asked.Signal == null) return before;
                        return before && (e.Name == "Contact" ? Pin(e, "operand") : signal("edge " + e.UId)) && (asked?.Contact != e.UId || Extra());
                    }
                    if (Gates.Contains(e.Name))
                    {
                        var ins = Enumerable.Range(1, Math.Max(e.Cardinality, 1)).Select(i => "in" + i).Where(p => feeds.ContainsKey(e.UId + "." + p)).Select(p => Pin(e, p)).ToList();
                        return e.Name == "A" ? ins.All(x => x) : e.Name == "O" ? ins.Any(x => x) : ins.Count(x => x) % 2 == 1;
                    }
                    if (e.Name == "Not") return !Pin(e, "in");
                    if (Compares.Contains(e.Name)) return (!feeds.ContainsKey(e.UId + ".pre") || Pin(e, "pre")) && signal("comparison " + e.UId);
                    if (Coils.Contains(e.Name) && pin == "out") return Pin(e, "in");
                }
                return signal("output " + e.UId + "." + pin);
            }
        }

        /// <summary>Every pin the changed place reaches through contacts, AND, OR and coils.</summary>
        static HashSet<string> Behind(FlgNet net, Asked asked)
        {
            var pins = new HashSet<string>();
            void Leaves(string uid)
            {
                foreach (var t in net.Wires.Where(w => w.Source.Kind == EndpointKind.Pin && w.Source.UId == uid).SelectMany(w => w.Targets).Where(t => t.Kind == EndpointKind.Pin)) Arrives(t.UId, t.Pin);
            }
            void Arrives(string uid, string pin)
            {
                if (!pins.Add(uid + "." + pin) || !net.Elements.TryGetValue(uid, out var e) || e.IsCall) return;
                if (Contacts.Contains(e.Name) || Gates.Contains(e.Name) || Compares.Contains(e.Name) || Coils.Contains(e.Name) || e.Name == "Not") Leaves(uid);
            }
            if (asked.Contact != null) Leaves(asked.Contact); else Arrives(asked.Pin.uid, asked.Pin.pin);
            return pins;
        }

        /// <summary>Compares both networks for all states of their signals (above ten signals for 1,500 chosen ones).</summary>
        static (Spot wrong, List<Spot> differ, List<Spot> never, bool all) Check(FlgNet before, FlgNet after, List<Spot> ends, Asked asked)
        {
            var names = new List<string>();
            bool Collect(string n) { if (!names.Contains(n)) names.Add(n); return false; }
            bool CollectTrue(string n) { Collect(n); return true; }
            Logic old = new Logic(before, null), meant = new Logic(before, asked), now = new Logic(after, null);
            foreach (var logic in new[] { old, meant, now })
                foreach (var seen in new Func<string, bool>[] { Collect, CollectTrue }) { logic.Set(seen); foreach (var s in ends) logic.Pin(s.Element, s.Pin); }
            // a short circuit may hide a signal from the two passes: one that turns up later is added and the round starts again
            var behind = Behind(before, asked);              // with chosen states only, a condition that rarely differs could be missed: the wires tell all
            var random = new Random(58);
            while (true)
            {
                var count = names.Count;
                var all = count <= 10;
                var differ = new HashSet<Spot>();
                bool[] was = new bool[ends.Count], can = new bool[ends.Count];
                for (var round = 0; round < (all ? 1 << count : 1500) && names.Count == count; round++)
                {
                    var share = new[] { 0.05, 0.3, 0.5, 0.7, 0.95 }[round % 5];
                    var state = new Dictionary<string, bool>();
                    for (var i = 0; i < count; i++) state[names[i]] = all ? (round >> i & 1) == 1 : random.NextDouble() < share;
                    bool Get(string n) => state.TryGetValue(n, out var v) ? v : Collect(n);
                    foreach (var logic in new[] { old, meant, now }) logic.Set(Get);
                    for (var i = 0; i < ends.Count; i++)
                    {
                        var element = ends[i].Element;
                        var moved = after.Elements.TryGetValue(element.UId, out var same) ? same : element;
                        bool a = old.Pin(element, ends[i].Pin), m = meant.Pin(element, ends[i].Pin), n = now.Pin(moved, ends[i].Pin);
                        if (names.Count != count) break;
                        if (m != n) return (ends[i], null, null, all);
                        if (a != n) differ.Add(ends[i]);
                        was[i] |= a;
                        can[i] |= n;
                    }
                }
                if (names.Count != count) continue;
                return (null, ends.Where(s => all ? differ.Contains(s) : behind.Contains(s.Element.UId + "." + s.Pin)).ToList(), all ? ends.Where((s, i) => was[i] && !can[i]).ToList() : new List<Spot>(), all);
            }
        }
    }
}
