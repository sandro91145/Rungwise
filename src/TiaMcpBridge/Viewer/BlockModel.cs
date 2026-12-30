using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcpBridge.Viewer
{
    // ------------------------------------------------------------------ model

    /// <summary>A block (or PLC data type) parsed from a SimaticML export: interface plus networks.</summary>
    internal sealed class BlockDocument
    {
        public string Name { get; set; }
        public string BlockType { get; set; }     // OB, FB, FC, GlobalDB, InstanceDB, PlcStruct, ...
        public string Number { get; set; }
        public string Language { get; set; }       // LAD, FBD, SCL, STL, GRAPH, DB, ...
        public string Title { get; set; }
        public string Comment { get; set; }
        public string Author { get; set; }
        public string Family { get; set; }
        public string Version { get; set; }        // null: 0.1, which TIA Portal does not write
        /// <summary>The titles and comments of the block and its networks in every language: a change in one that is not shown is still a change.</summary>
        public string AllTexts { get; set; }
        public List<InterfaceMember> Interface { get; } = new List<InterfaceMember>();
        public List<Network> Networks { get; } = new List<Network>();

        /// <summary>GRAPH blocks: the step sequence(s) and permanent instructions; null for other languages.</summary>
        public GraphBlock Graph { get; set; }
    }

    // ------------------------------------------------------------------ GRAPH model

    internal sealed class GraphBlock
    {
        public List<Network> PreOperations { get; } = new List<Network>();
        public List<GraphSequence> Sequences { get; } = new List<GraphSequence>();
        public List<Network> PostOperations { get; } = new List<Network>();
    }

    internal sealed class GraphSequence
    {
        public int Index { get; set; }
        public string Title { get; set; }
        public List<GraphStep> Steps { get; } = new List<GraphStep>();
        public List<GraphTransition> Transitions { get; } = new List<GraphTransition>();
        public List<GraphBranch> Branches { get; } = new List<GraphBranch>();
        public List<GraphConnection> Connections { get; } = new List<GraphConnection>();
    }

    internal sealed class GraphStep
    {
        public int Number { get; set; }
        public string Name { get; set; }
        public bool Init { get; set; }
        public string MaximumStepTime { get; set; }
        public string WarningTime { get; set; }
        public string Comment { get; set; }
        public List<GraphAction> Actions { get; } = new List<GraphAction>();
        public List<Network> Supervisions { get; } = new List<Network>();
        public List<Network> Interlocks { get; } = new List<Network>();
    }

    internal sealed class GraphAction
    {
        public string Qualifier { get; set; }   // N, S, R, D, L, CALL, TD, CU ...
        public string Event { get; set; }       // S1, V1, A1, L0 ... (optional)
        public bool Interlock { get; set; }     // executed only while the interlock condition is true ("C")
        public string Text { get; set; }        // operand / instruction text
        public List<Operand> Operands { get; } = new List<Operand>();
    }

    internal sealed class GraphTransition
    {
        public int Number { get; set; }
        public string Name { get; set; }
        public string Comment { get; set; }
        public Network Condition { get; set; }
    }

    internal sealed class GraphBranch
    {
        public int Number { get; set; }
        public string Type { get; set; }        // AltBegin, AltEnd, SimBegin, SimEnd
        public int Cardinality { get; set; }
    }

    internal enum GraphNodeKind { Step, Transition, Branch, End }

    internal sealed class GraphNodeRef
    {
        public GraphNodeKind Kind { get; set; }
        public int Number { get; set; }
        public int Port { get; set; }           // branch In/Out index
        public string Key => Kind == GraphNodeKind.End ? "END" : Kind.ToString()[0] + Number.ToString();
    }

    internal sealed class GraphConnection
    {
        public GraphNodeRef From { get; set; }
        public GraphNodeRef To { get; set; }
        public bool Jump { get; set; }
    }

    /// <summary>One row of the block interface; Depth &gt; 0 for struct members. Section rows have IsSection set.</summary>
    internal sealed class InterfaceMember
    {
        public string Section { get; set; }
        public string Name { get; set; }
        public string Datatype { get; set; }
        public string StartValue { get; set; }
        public string Comment { get; set; }
        /// <summary>The language the comment shown is in, when it is kept by language.</summary>
        public string CommentLanguage { get; set; }
        public int Depth { get; set; }
        public bool IsSection { get; set; }
    }

    internal sealed class Network
    {
        public int Index { get; set; }
        public string Title { get; set; }
        public string Comment { get; set; }
        public string Language { get; set; }
        public FlgNet Graph { get; set; }          // LAD / FBD
        public string Text { get; set; }           // SCL / STL network, as source text
    }

    /// <summary>The netlist of a LAD/FBD network: parts and operands (by UId) and the wires between them.</summary>
    internal sealed class FlgNet
    {
        public Dictionary<string, Operand> Operands { get; } = new Dictionary<string, Operand>();
        public Dictionary<string, Element> Elements { get; } = new Dictionary<string, Element>();
        public List<Wire> Wires { get; } = new List<Wire>();
        public List<string> Labels { get; } = new List<string>();      // jump labels this network starts with
    }

    internal sealed class Operand
    {
        public string UId { get; set; }
        public string Scope { get; set; }
        public string Text { get; set; }
    }

    /// <summary>A Part (contact, coil, box, junction ...) or a Call of a block.</summary>
    internal sealed class Element
    {
        public string UId { get; set; }
        public string Name { get; set; }            // Part name ("Contact", "TON", "O") or called block name
        public bool IsCall { get; set; }
        public string CallBlockType { get; set; }   // FB, FC
        public string Instance { get; set; }        // instance DB / multi-instance, when any
        public string TypeInfo { get; set; }        // template values, e.g. "Time", "Int"
        public int Cardinality { get; set; }
        public HashSet<string> Negated { get; } = new HashSet<string>(StringComparer.Ordinal);
        public List<CallParameter> Parameters { get; } = new List<CallParameter>();
        public bool DisabledEno { get; set; }
    }

    internal sealed class CallParameter
    {
        public string Name { get; set; }
        public string Section { get; set; }         // Input, Output, InOut
        public string Type { get; set; }
    }

    internal enum EndpointKind { Powerrail, Operand, Pin, Open }

    internal sealed class Endpoint
    {
        public EndpointKind Kind { get; set; }
        public string UId { get; set; }
        public string Pin { get; set; }

        public override string ToString() => Kind == EndpointKind.Pin ? UId + "." + Pin : Kind == EndpointKind.Operand ? UId : Kind.ToString();
    }

    /// <summary>A wire: the first endpoint is the source, the others are targets.</summary>
    internal sealed class Wire
    {
        public string UId { get; set; }
        public Endpoint Source { get; set; }
        public List<Endpoint> Targets { get; } = new List<Endpoint>();
    }

    // ------------------------------------------------------------------ parser

    /// <summary>Parses SimaticML (TIA Portal Openness export) without depending on schema versions.</summary>
    internal static class SimaticMl
    {
        static string L(XElement e) => e.Name.LocalName;
        static IEnumerable<XElement> Kids(XElement e, string name) => e?.Elements().Where(x => L(x) == name) ?? Enumerable.Empty<XElement>();   // a GRAPH step may have no Supervisions or Interlocks
        static XElement Kid(XElement e, string name) => e?.Elements().FirstOrDefault(x => L(x) == name);
        static string KidText(XElement e, string name) => Kid(e, name)?.Value;

        /// <summary>
        /// Puts the texts of one language first wherever a comment or title is kept in several, so that "the first text" is in
        /// that language (reviewer, 2026-12-20). Where it has no text in that language the others stay first.
        /// </summary>
        internal static XDocument PutFirst(XDocument doc, string culture)
        {
            if (culture == null) return doc;
            foreach (var item in doc.Descendants().Where(e => string.Equals(CultureOf(e), culture, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                var parent = item.Parent;
                if (parent == null || string.IsNullOrWhiteSpace(CultureText(item)) || CultureOf(parent.Elements().First()) == null || parent.Elements().First() == item) continue;
                item.Remove();
                parent.AddFirst(item);
            }
            return doc;
        }

        /// <summary>The language of a text kept per language ("de-DE"), or null when the element is no such text.</summary>
        internal static string CultureOf(XElement e) =>
            L(e) == "MultilingualTextItem" ? KidText(Kid(e, "AttributeList"), "Culture") : L(e) == "MultiLanguageText" ? (string)e.Attribute("Lang") : null;

        internal static string CultureText(XElement e) => L(e) == "MultilingualTextItem" ? KidText(Kid(e, "AttributeList"), "Text") : e.Value;

        /// <param name="culture">The language whose comments and titles to read (null: the first one that has a text).</param>
        public static BlockDocument Parse(string xml, string culture = null)
        {
            var doc = PutFirst(XDocument.Parse(xml), culture);
            var block = doc.Root?.Elements().FirstOrDefault(e => L(e).StartsWith("SW.", StringComparison.Ordinal))
                        ?? throw new UserError("There is no block in this file. Open the file of a block that TIA Portal exported.");
            var attributes = Kid(block, "AttributeList");
            var result = new BlockDocument
            {
                BlockType = L(block).Split('.').Last(),
                Name = KidText(attributes, "Name"),
                Number = KidText(attributes, "Number"),
                Language = KidText(attributes, "ProgrammingLanguage"),
                Author = KidText(attributes, "HeaderAuthor"),
                Family = KidText(attributes, "HeaderFamily"),
                Version = KidText(attributes, "HeaderVersion"),
            };

            var objects = Kid(block, "ObjectList");
            result.Title = MultilingualText(objects, "Title");
            result.Comment = MultilingualText(objects, "Comment");
            result.AllTexts = string.Join("\n", (objects?.Elements() ?? Enumerable.Empty<XElement>()).SelectMany((o, at) => o.Descendants().Where(e => L(e) == "MultilingualTextItem" && !string.IsNullOrWhiteSpace(CultureText(e)))
                .Select(e => at + " " + e.Parent?.Parent?.Attribute("CompositionName")?.Value + " " + CultureOf(e) + " " + CultureText(e).Replace("\r\n", "\n"))).OrderBy(t => t, StringComparer.Ordinal));

            var sections = Kid(Kid(attributes, "Interface"), "Sections");
            if (sections != null)
                foreach (var section in Kids(sections, "Section"))
                {
                    var name = section.Attribute("Name")?.Value;
                    result.Interface.Add(new InterfaceMember { Section = name, Name = name, IsSection = true });
                    foreach (var m in Kids(section, "Member")) AddMember(result.Interface, name, m, 1);
                }

            var index = 0;
            foreach (var unit in (objects?.Elements() ?? Enumerable.Empty<XElement>()).Where(e => L(e) == "SW.Blocks.CompileUnit"))
            {
                index++;
                var unitAttributes = Kid(unit, "AttributeList");
                var network = new Network
                {
                    Index = index,
                    Language = KidText(unitAttributes, "ProgrammingLanguage"),
                    Title = MultilingualText(Kid(unit, "ObjectList"), "Title"),
                    Comment = MultilingualText(Kid(unit, "ObjectList"), "Comment"),
                };
                var source = Kid(unitAttributes, "NetworkSource");
                var content = source?.Elements().FirstOrDefault();
                if (content != null && L(content) == "Graph")
                {
                    result.Graph = ParseGraph(content);
                    index--;
                    continue;
                }
                if (content != null && L(content) == "FlgNet") network.Graph = ParseFlgNet(content);
                else if (content != null) network.Text = SourceText(content).Trim('\n', '\r');
                result.Networks.Add(network);
            }
            return result;
        }

        // ------------------------------------------------------------------ GRAPH

        static GraphBlock ParseGraph(XElement graph)
        {
            var g = new GraphBlock();
            var pre = 0;
            foreach (var op in Kids(Kid(graph, "PreOperations"), "PermanentOperation"))
                g.PreOperations.Add(OperationNetwork(op, ++pre, "Permanent pre-instruction"));
            var post = 0;
            foreach (var op in Kids(Kid(graph, "PostOperations"), "PermanentOperation"))
                g.PostOperations.Add(OperationNetwork(op, ++post, "Permanent post-instruction"));

            var seqIndex = 0;
            foreach (var seq in Kids(graph, "Sequence"))
            {
                var sequence = new GraphSequence { Index = ++seqIndex, Title = TextOf(Kid(seq, "Title")) };
                foreach (var st in Kids(Kid(seq, "Steps"), "Step"))
                {
                    var step = new GraphStep
                    {
                        Number = Int(st, "Number"),
                        Name = (string)st.Attribute("Name"),
                        Init = (string)st.Attribute("Init") == "true",
                        MaximumStepTime = (string)st.Attribute("MaximumStepTime"),
                        WarningTime = (string)st.Attribute("WarningTime"),
                        Comment = TextOf(Kid(st, "Comment")),
                    };
                    foreach (var a in Kids(Kid(st, "Actions"), "Action"))
                    {
                        if (!a.HasElements) continue;
                        var action = new GraphAction
                        {
                            Qualifier = (string)a.Attribute("Qualifier") ?? "",
                            Event = (string)a.Attribute("Event") ?? "",
                            Interlock = (string)a.Attribute("Interlock") == "true",
                            Text = System.Text.RegularExpressions.Regex.Replace(SourceText(a).Trim(), @",(?=\S)", ", "),
                        };
                        foreach (var acc in a.Elements().Where(x => L(x) == "Access"))
                            action.Operands.Add(new Operand { Scope = (string)acc.Attribute("Scope"), Text = OperandText(acc) });
                        step.Actions.Add(action);
                    }
                    var sv = 0;
                    foreach (var x in Kids(Kid(st, "Supervisions"), "Supervision"))
                        step.Supervisions.Add(FlgNetwork(x, ++sv, "Supervision"));
                    var il = 0;
                    foreach (var x in Kids(Kid(st, "Interlocks"), "Interlock"))
                        step.Interlocks.Add(FlgNetwork(x, ++il, "Interlock"));
                    sequence.Steps.Add(step);
                }
                foreach (var tr in Kids(Kid(seq, "Transitions"), "Transition"))
                    sequence.Transitions.Add(new GraphTransition
                    {
                        Number = Int(tr, "Number"),
                        Name = (string)tr.Attribute("Name"),
                        Comment = TextOf(Kid(tr, "Comment")),
                        Condition = FlgNetwork(tr, Int(tr, "Number"), "Transition"),
                    });
                foreach (var br in Kids(Kid(seq, "Branches"), "Branch"))
                    sequence.Branches.Add(new GraphBranch { Number = Int(br, "Number"), Type = (string)br.Attribute("Type"), Cardinality = Int(br, "Cardinality") });
                foreach (var c in Kids(Kid(seq, "Connections"), "Connection"))
                    sequence.Connections.Add(new GraphConnection
                    {
                        From = NodeRef(Kid(c, "NodeFrom"), "Out"),
                        To = NodeRef(Kid(c, "NodeTo"), "In"),
                        Jump = KidText(c, "LinkType") == "Jump",
                    });
                g.Sequences.Add(sequence);
            }
            return g;
        }

        static GraphNodeRef NodeRef(XElement node, string portAttribute)
        {
            var r = node?.Elements().FirstOrDefault();
            if (r == null) return new GraphNodeRef { Kind = GraphNodeKind.End };
            var kind = L(r) == "StepRef" ? GraphNodeKind.Step : L(r) == "TransitionRef" ? GraphNodeKind.Transition : L(r) == "BranchRef" ? GraphNodeKind.Branch : GraphNodeKind.End;
            return new GraphNodeRef { Kind = kind, Number = Int(r, "Number"), Port = Int(r, portAttribute) };
        }

        static Network OperationNetwork(XElement op, int index, string what) => FlgNetwork(op, index, what);

        static Network FlgNetwork(XElement owner, int index, string what)
        {
            var flg = Kid(owner, "FlgNet");
            return new Network
            {
                Index = index,
                Title = TextOf(Kid(owner, "Title")) ?? what,
                Language = (string)owner.Attribute("ProgrammingLanguage") ?? "LAD",
                Graph = flg == null ? null : ParseFlgNet(flg),
            };
        }

        static int Int(XElement e, string attribute) => int.TryParse((string)e?.Attribute(attribute), out var v) ? v : 0;

        /// <summary>Text of a Title/Comment element (MultiLanguageText children or plain text).</summary>
        static string TextOf(XElement e)
        {
            if (e == null) return null;
            var text = e.Elements().Select(x => x.Value).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? e.Value;
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        static void AddMember(List<InterfaceMember> list, string section, XElement member, int depth)
        {
            var comment = Kid(member, "Comment")?.Elements().FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.Value));
            list.Add(new InterfaceMember
            {
                Section = section,
                Name = member.Attribute("Name")?.Value,
                Datatype = member.Attribute("Datatype")?.Value,
                StartValue = KidText(member, "StartValue"),
                Comment = comment?.Value,
                CommentLanguage = comment == null ? null : CultureOf(comment),
                Depth = depth,
            });
            foreach (var child in Kids(member, "Member")) AddMember(list, section, child, depth + 1);
            // multi-instance / struct members can also sit inside a nested Sections element
            foreach (var nested in Kids(member, "Sections").SelectMany(s => Kids(s, "Section")).SelectMany(s => Kids(s, "Member")))
                AddMember(list, section, nested, depth + 1);
        }

        /// <summary>First non-empty text of the MultilingualText with the given CompositionName.</summary>
        static string MultilingualText(XElement objectList, string composition)
        {
            if (objectList == null) return null;
            var text = objectList.Elements()
                .Where(e => L(e) == "MultilingualText" && (string)e.Attribute("CompositionName") == composition)
                .SelectMany(e => e.Descendants().Where(d => L(d) == "Text"))
                .Select(t => t.Value)
                .FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
            return text?.Trim();
        }

        // ------------------------------------------------------------------ FlgNet

        static FlgNet ParseFlgNet(XElement flg)
        {
            var net = new FlgNet();
            foreach (var l in Kid(flg, "Labels")?.Elements() ?? Enumerable.Empty<XElement>())
                if (Kid(l, "Label")?.Attribute("Name")?.Value is string declared) net.Labels.Add(declared);
            foreach (var p in Kid(flg, "Parts")?.Elements() ?? Enumerable.Empty<XElement>())
            {
                var uid = p.Attribute("UId")?.Value;
                switch (L(p))
                {
                    case "Access":
                        net.Operands[uid] = new Operand { UId = uid, Scope = (string)p.Attribute("Scope"), Text = OperandText(p) };
                        break;
                    case "Part":
                        var part = new Element
                        {
                            UId = uid,
                            Name = (string)p.Attribute("Name"),
                            DisabledEno = (string)p.Attribute("DisabledENO") == "true",
                            Instance = Kid(p, "Instance") is XElement inst ? SymbolText(inst, inst.Attribute("Scope")?.Value) : null,
                        };
                        foreach (var n in Kids(p, "Negated")) part.Negated.Add((string)n.Attribute("Name"));
                        var templates = Kids(p, "TemplateValue").ToList();
                        var card = templates.FirstOrDefault(t => (string)t.Attribute("Name") == "Card");
                        if (card != null && int.TryParse(card.Value, out var c)) part.Cardinality = c;
                        var types = templates.Where(t => (string)t.Attribute("Name") != "Card").Select(t => t.Value).Distinct().ToList();
                        if (types.Count > 0) part.TypeInfo = string.Join(" / ", types);
                        net.Elements[uid] = part;
                        break;
                    case "Call":
                        var info = Kid(p, "CallInfo");
                        var call = new Element
                        {
                            UId = uid,
                            IsCall = true,
                            Name = (string)info?.Attribute("Name"),
                            CallBlockType = (string)info?.Attribute("BlockType"),
                            Instance = Kid(info, "Instance") is XElement ci ? SymbolText(ci, ci.Attribute("Scope")?.Value) : null,
                        };
                        foreach (var prm in Kids(info, "Parameter"))
                            call.Parameters.Add(new CallParameter { Name = (string)prm.Attribute("Name"), Section = (string)prm.Attribute("Section"), Type = (string)prm.Attribute("Type") });
                        foreach (var n in Kids(p, "Negated")) call.Negated.Add((string)n.Attribute("Name"));
                        net.Elements[uid] = call;
                        break;
                }
            }

            foreach (var w in Kid(flg, "Wires")?.Elements().Where(e => L(e) == "Wire") ?? Enumerable.Empty<XElement>())
            {
                var ends = w.Elements().Select(e =>
                {
                    switch (L(e))
                    {
                        case "Powerrail": return new Endpoint { Kind = EndpointKind.Powerrail };
                        case "IdentCon": return new Endpoint { Kind = EndpointKind.Operand, UId = (string)e.Attribute("UId") };
                        case "NameCon": return new Endpoint { Kind = EndpointKind.Pin, UId = (string)e.Attribute("UId"), Pin = (string)e.Attribute("Name") };
                        case "OpenCon": return new Endpoint { Kind = EndpointKind.Open, UId = (string)e.Attribute("UId") };
                        default: return null;
                    }
                }).Where(e => e != null).ToList();
                if (ends.Count == 0) continue;
                var wire = new Wire { UId = (string)w.Attribute("UId"), Source = ends[0] };
                wire.Targets.AddRange(ends.Skip(1));
                net.Wires.Add(wire);
            }
            return net;
        }

        // ------------------------------------------------------------------ operands

        /// <summary>Operand as TIA Portal shows it: "DB".Member, #Local, 16#FF, T#2S, %I0.0.</summary>
        internal static string OperandText(XElement access)
        {
            var scope = (string)access.Attribute("Scope");
            var constant = Kid(access, "Constant");
            if (constant != null)
            {
                // a constant by its name: <Constant Name="MAX" />. Seen on V21 (2026-12-29) and 310 times in real exports: it was read as
                // an empty operand, so no search and no guard saw a user constant used in LAD, FBD or STL
                if ((string)constant.Attribute("Name") is string named && named.Length > 0) return scope == "LocalConstant" ? "#" + named : "\"" + named + "\"";
                var value = KidText(constant, "ConstantValue") ?? constant.Value;
                return value?.Trim();
            }
            var address = Kid(access, "Address");
            if (address != null) return AddressText(address);
            var symbol = Kid(access, "Symbol");
            if (symbol != null) return SymbolText(symbol, scope);
            var label = Kid(access, "Label");
            if (label != null) return (string)label.Attribute("Name");
            if (scope == "Call") return SourceText(access).Trim();
            return "?";
        }

        static string AddressText(XElement address)
        {
            var area = (string)address.Attribute("Area") ?? "";
            var prefix = area == "Input" ? "I" : area == "Output" ? "Q" : area == "Memory" ? "M" : area == "DB" ? "DB" : area;
            var type = (string)address.Attribute("Type") ?? "";
            int.TryParse((string)address.Attribute("BitOffset") ?? "0", out var bits);
            var size = type == "Byte" ? "B" : type == "Word" || type == "Int" ? "W" : type == "DWord" || type == "DInt" || type == "Real" ? "D" : "";
            return "%" + prefix + size + (size.Length == 0 ? bits / 8 + "." + bits % 8 : (bits / 8).ToString());
        }

        /// <summary>Symbol (or Instance) components: global ones get quotes on the first part, locals a leading #.</summary>
        static string SymbolText(XElement symbol, string scope)
        {
            var sb = new StringBuilder();
            var first = true;
            foreach (var part in symbol.Elements())
            {
                switch (L(part))
                {
                    case "Component":
                        if (!first && sb.Length > 0 && sb[sb.Length - 1] != '.') sb.Append('.');
                        var name = (string)part.Attribute("Name");
                        var quoted = part.Elements().Any(a => L(a) == "BooleanAttribute" && (string)a.Attribute("Name") == "HasQuotes" && a.Value == "true")
                                     || (first && (scope == "GlobalVariable" || scope == "GlobalConstant"));
                        sb.Append(first && scope == "LocalVariable" ? "#" : "").Append(quoted ? "\"" + name + "\"" : name);
                        var indexes = part.Elements().Where(a => L(a) == "Access").Select(OperandText).ToList();
                        if (indexes.Count > 0) sb.Append('[').Append(string.Join(",", indexes)).Append(']');
                        // a bit, byte or word of it: #mask.%X0 read as #mask, 1,091 times in two real exports (2026-12-22)
                        var slice = (string)part.Attribute("SliceAccessModifier");
                        if (!string.IsNullOrEmpty(slice)) sb.Append(".%").Append(slice.ToUpperInvariant());
                        first = false;
                        break;
                    case "Token":
                        sb.Append((string)part.Attribute("Text"));
                        break;
                }
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ SCL / STL networks

        /// <summary>Rebuilds source text from StructuredText / StatementList tokens.</summary>
        internal static string SourceText(XElement element)
        {
            var sb = new StringBuilder();
            Append(sb, element);
            return sb.ToString();
        }

        /// <summary>
        /// One STL statement as TIA Portal shows it: "Label: = #x // comment". The export names the mnemonics (Assign,
        /// A_BRACK, EQ_I, EMPTY_LINE); seen on V20: written as such, "= #fault" in the STL networks of FBD blocks was
        /// listed as a read and CALL parameters ran together ("CALL MOVEIN#StMOUT#...").
        /// </summary>
        static string StlStatementText(XElement statement)
        {
            string label = null, comment = null;
            var parts = new List<string>();
            var callLines = new List<string>();
            foreach (var c in statement.Elements())
            {
                switch (L(c))
                {
                    case "LabelDeclaration":
                        label = (string)Kid(c, "Label")?.Attribute("Name");
                        break;
                    case "LineComment":
                        comment = CommentText(c);
                        break;
                    case "Comment":
                        comment = CommentText(c);
                        break;
                    case "StlToken":
                        var mnemonic = StlMnemonic((string)c.Attribute("Text"));
                        if (mnemonic.Length > 0) parts.Add(mnemonic);
                        break;
                    case "Access":
                        var call = (string)c.Attribute("Scope") == "Call"
                            ? c.Elements().FirstOrDefault(x => L(x) == "Instruction" || L(x) == "CallInfo") : null;
                        // a comment behind the instruction lies inside its operand: 2,259 of them were missing in two real exports (2026-12-22)
                        if (call == null) { parts.Add(OperandText(c)); comment = comment ?? CommentIn(c); break; }
                        // CALL "Block", "Instance" / CALL Instruction, then ( p := x , ... )
                        var name = (string)call.Attribute("Name");
                        var target = L(call) == "CallInfo" ? "\"" + name + "\"" : name;
                        var instance = Kid(call, "Instance");
                        if (instance != null) target += ", " + SymbolText(instance, (string)instance.Attribute("Scope"));
                        parts.Add(target);
                        comment = comment ?? CommentIn(call);
                        // what the instruction works with, as TIA Portal lists it first: T_COMP with relation GT and LT read the same without
                        // it (2026-12-22). 'card' is only how many inputs there are.
                        var assigned = call.Elements().Where(x => L(x) == "TemplateValue" && (string)x.Attribute("Type") != "Cardinality")
                            .Select(t => (name: (string)t.Attribute("Name"), value: t.Value.Trim(), comment: (string)null))
                            .Concat(call.Elements().Where(x => L(x) == "Parameter" && Kid(x, "Access") != null)
                                .Select(p => (name: (string)p.Attribute("Name"), value: OperandText(Kid(p, "Access")), comment: CommentIn(p) ?? CommentIn(Kid(p, "Access"))))).ToList();
                        for (var i = 0; i < assigned.Count; i++)
                            callLines.Add((i == 0 ? "(  " : "   ") + assigned[i].name + " := " + assigned[i].value + (i < assigned.Count - 1 ? " ," : "") +
                                          (assigned[i].comment == null ? "" : " " + assigned[i].comment));
                        if (callLines.Count > 0) callLines.Add(")");
                        break;
                }
            }
            var line = (label != null ? label + ": " : "") + string.Join(" ", parts);
            if (comment != null) line += (line.Length > 0 ? " " : "") + comment;
            return callLines.Count == 0 ? line : line + "\n" + string.Join("\n", callLines);
        }

        static string CommentText(XElement comment)
        {
            var text = string.Concat(comment.Descendants().Where(d => L(d) == "Text").Select(d => d.Value));
            return L(comment) == "LineComment" ? "//" + text : "(*" + text + "*)";
        }

        /// <summary>The comment directly inside an operand, a call or a parameter of an STL statement; null without one.</summary>
        static string CommentIn(XElement owner)
        {
            var found = owner.Elements().FirstOrDefault(e => L(e) == "LineComment" || L(e) == "Comment");
            return found == null || string.IsNullOrWhiteSpace(found.Value) ? null : CommentText(found);
        }

        static readonly Regex StlCompare = new Regex(@"^(EQ|NE|GT|LT|GE|LE)_([IDR])$", RegexOptions.Compiled);
        static readonly Regex StlArithmetic = new Regex(@"^(ADD|SUB|MUL|DIV)_([IDR])$", RegexOptions.Compiled);
        static readonly Regex StlBracket = new Regex(@"^(A|AN|O|ON|X|XN)_BRACK$", RegexOptions.Compiled);
        static readonly Regex StlSpaced = new Regex(@"^(NOP|L|T)_(\w+)$", RegexOptions.Compiled);

        /// <summary>The STL mnemonic for an exported StlToken name: Assign "=", A_BRACK "A(", EQ_I "==I", ADD_R "+R", L_DINO "L DINO".</summary>
        internal static string StlMnemonic(string token)
        {
            switch (token ?? "")
            {
                case "Assign": return "=";
                case "EMPTY_LINE":
                case "COMMENT": return "";
                case "BRACKET": return ")";
                case "ADD": return "+";
                case "MOD_D": return "MOD";
                case "XW": return "XOW";
                case "XD": return "XOD";
                // an edge read as "Rise #x" was listed as a read of its edge memory, and NEG is the RLO's NOT (real exports, 2026-12-18)
                case "Rise": return "FP";
                case "Fall": return "FN";
                case "NEG": return "NOT";
                case "INV_I": case "INV_D": case "NEG_I": case "NEG_D": case "NEG_R": return token.Remove(3, 1);
                case "ABS_R": return "ABS";
                case "RND_M": return "RND-";
                case "RND_P": return "RND+";
                case "Pulse": return "SP";
                case "Extend": return "SE";
                case "OnDelay": return "SD";
                case "Retentive": return "SS";
                case "OffDelay": return "SF";
                case "Free": return "FR";
                case "SRSD": return "SSD";
                case "SRSW": return "SSI";
                case "CAC": return "TAK";
                case "OPEN_DB": return "OPN";
                case "OPEN_DI": return "OPN DI";
                case "JUN": return "JUO";
                case "LAR1_ACCU1": case "LAR2_ACCU1": case "TAR1_ACCU1": case "TAR2_ACCU1": return token.Substring(0, 4);
                case "LAR1_AR2": return "LAR1 AR2";
                case "TAR1_AR2": return "TAR1 AR2";
                case "ADDAR1": return "+AR1";
                case "ADDAR2": return "+AR2";
                case "MCR_BRACK": return "MCR(";
                case "BRACK_MCR": return ")MCR";
            }
            var m = StlCompare.Match(token);
            if (m.Success)
                return (m.Groups[1].Value == "EQ" ? "==" : m.Groups[1].Value == "NE" ? "<>" : m.Groups[1].Value == "GT" ? ">" :
                        m.Groups[1].Value == "LT" ? "<" : m.Groups[1].Value == "GE" ? ">=" : "<=") + m.Groups[2].Value;
            m = StlArithmetic.Match(token);
            if (m.Success)
                return (m.Groups[1].Value == "ADD" ? "+" : m.Groups[1].Value == "SUB" ? "-" : m.Groups[1].Value == "MUL" ? "*" : "/") + m.Groups[2].Value;
            m = StlBracket.Match(token);
            if (m.Success) return m.Groups[1].Value + "(";
            m = StlSpaced.Match(token);
            return m.Success ? m.Groups[1].Value + " " + m.Groups[2].Value : token;
        }

        static void Append(StringBuilder sb, XElement e)
        {
            int Num() => int.TryParse((string)e.Attribute("Num"), out var n) ? n : 1;
            switch (L(e))
            {
                case "Token": sb.Append((string)e.Attribute("Text")); return;
                case "Blank": sb.Append(' ', Num()); return;
                case "NewLine": sb.Append('\n', Num()); return;
                case "LineComment":
                    sb.Append("//").Append(string.Concat(e.Descendants().Where(d => L(d) == "Text").Select(d => d.Value)));
                    return;
                case "Comment":
                    sb.Append("(*").Append(string.Concat(e.Descendants().Where(d => L(d) == "Text").Select(d => d.Value))).Append("*)");
                    return;
                case "Access":
                    var scope = (string)e.Attribute("Scope");
                    if (scope == "Call") { foreach (var c in e.Elements()) Append(sb, c); return; }
                    sb.Append(OperandText(e));
                    return;
                case "CallInfo":
                    // SCL names what stands before the bracket in Instance: "Scale"(…) for an FC (no Name attribute at all),
                    // #Pump(…) or "Pump_DB"(…) for an FB (Name is the FB). Seen on V20 and V21 exports, 2026-12-19: the FC's name
                    // was lost, and an FB was written as a bare name that the search for uses does not take for a call.
                    var called = Kid(e, "Instance");
                    sb.Append(called != null ? SymbolText(called, (string)called.Attribute("Scope")) : "\"" + (string)e.Attribute("Name") + "\"");
                    foreach (var c in e.Elements().Where(x => x != called)) Append(sb, c);
                    return;
                case "Instruction":
                    sb.Append((string)e.Attribute("Name"));
                    foreach (var c in e.Elements()) Append(sb, c);
                    return;
                case "Parameter":
                    sb.Append((string)e.Attribute("Name"));
                    foreach (var c in e.Elements()) Append(sb, c);
                    return;
                case "StlStatement":
                    sb.Append(StlStatementText(e)).Append('\n');
                    return;
                case "StlToken":
                    sb.Append(StlMnemonic((string)e.Attribute("Text"))).Append(' ');
                    return;
                case "Text":
                    sb.Append(e.Value);
                    return;
                default:
                    if (e.Attribute("Text") != null && !e.HasElements) { sb.Append((string)e.Attribute("Text")); return; }
                    foreach (var c in e.Elements()) Append(sb, c);
                    return;
            }
        }
    }
}
