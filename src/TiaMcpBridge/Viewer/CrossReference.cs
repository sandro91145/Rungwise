using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Viewer
{
    /// <summary>One place where an operand is used.</summary>
    internal sealed class Usage
    {
        public string Operand { get; set; }
        public string Plc { get; set; }
        public string Block { get; set; }
        public string BlockType { get; set; }
        public int Network { get; set; }          // 1-based; 0 for SCL blocks (see Line)
        public string NetworkTitle { get; set; }
        public int Line { get; set; }             // SCL source line, 0 for LAD/FBD
        public string Access { get; set; }        // R, W, RW, Call
        public string Context { get; set; }       // Contact, Coil, TON.PT, MOVE.OUT1, SCL ...

        public string Place { get; set; }        // GRAPH: "step S2 (Fill)", "transition T3 (Full)" ...
        public string Value { get; set; }        // a constant written: STL "CLR" or "SET" then "=", SCL ":= FALSE/TRUE"; else null

        public string Where => Place ?? (Line > 0 ? (Network > 0 ? "network " + Network + ", line " + Line : "line " + Line) : "network " + Network);
    }

    /// <summary>Finds operand usages in parsed blocks (LAD/FBD netlists, SCL networks) and SCL/STL source.</summary>
    internal static class CrossReference
    {
        static readonly HashSet<string> WrittenOperandParts = new HashSet<string>(StringComparer.Ordinal)
            { "Coil", "SCoil", "RCoil", "TrCoil", "SvCoil", "IlCoil", "SetCoil", "ResetCoil", "PCoil", "NCoil", "Rs", "Sr" };

        /// <summary>All usages in a LAD/FBD (or mixed) block.</summary>
        public static List<Usage> FromBlock(BlockDocument block)
        {
            var result = new List<Usage>();
            if (block.Graph != null) FromGraphBlock(block, result);
            foreach (var network in block.Networks)
            {
                if (network.Graph != null) FromGraph(block, network, result);
                if (!string.IsNullOrEmpty(network.Text))
                    foreach (var u in (IsStl(network.Language) ? FromStl(network.Text, block.Name, block.BlockType, hasHeader: false)
                                                               : FromSource(network.Text, block.Name, block.BlockType, hasHeader: false)))
                    {
                        u.Network = network.Index;
                        u.NetworkTitle = network.Title;
                        result.Add(u);
                    }
            }
            return result;
        }

        /// <summary>
        /// GRAPH: step actions (N/S/R/D/L... write their operand, counters read and write, CALL calls) and the LAD/FBD
        /// conditions of transitions, interlocks, supervisions and permanent instructions. Network = viewer section.
        /// </summary>
        static void FromGraphBlock(BlockDocument block, List<Usage> result)
        {
            var sections = GraphLayout.Sections(block);
            for (var i = 0; i < sections.Count; i++)
            {
                var section = sections[i];
                var index = i + 1;
                foreach (var n in section.Networks)
                {
                    var copy = new Network { Index = index, Title = section.Place, Language = n.Language, Graph = n.Graph };
                    var start = result.Count;
                    FromGraph(block, copy, result);
                    for (var k = start; k < result.Count; k++) result[k].Place = section.Place;
                }
                if (section.Step == null) continue;
                foreach (var a in section.Step.Actions)
                {
                    var q = (a.Qualifier ?? "").ToUpperInvariant();
                    var access = q == "CALL" ? "Call" : q == "CU" || q == "CD" || q == "CS" || q == "CR" ? "RW"
                        : q == "N" || q == "S" || q == "R" || q == "D" || q == "L" || q == "" ? "W" : "R";
                    var context = "GRAPH action " + ((a.Event ?? "") + " " + a.Qualifier).Trim();
                    if (a.Operands.Count == 0 && !string.IsNullOrWhiteSpace(a.Text))
                    {
                        // seen on V20 (all 20 sequences of the real project, 448 actions): the export writes an action as text tokens,
                        // "DB".x or "DB".x := "Other".y, with no Access element, so none of these operands was found
                        var text = a.Text;
                        var assign = text.IndexOf(":=", StringComparison.Ordinal);
                        var first = true;
                        foreach (Match m in OperandToken.Matches(text))
                        {
                            var op = Regex.Replace(m.Groups["op"].Value, @"\s*\.\s*", ".");
                            var written = assign >= 0 ? m.Index < assign : first;
                            first = false;
                            if (IsConstant(op)) continue;
                            result.Add(new Usage
                            {
                                Operand = op, Block = block.Name, BlockType = block.BlockType, Network = index, NetworkTitle = section.Place,
                                // "A".x := "B".y copies a value (a real PLC hands data from station to station this way): marked, so a check can tell it from a bit
                                Place = section.Place, Access = written ? (assign >= 0 ? "W" : access) : "R", Context = context + (written && assign >= 0 ? " :=" : ""),
                            });
                        }
                        continue;
                    }
                    for (var k = 0; k < a.Operands.Count; k++)
                    {
                        var op = a.Operands[k].Text;
                        if (string.IsNullOrEmpty(op) || IsConstant(op)) continue;
                        result.Add(new Usage
                        {
                            Operand = op, Block = block.Name, BlockType = block.BlockType, Network = index, NetworkTitle = section.Place,
                            Place = section.Place, Access = k == 0 ? access : "R", Context = "GRAPH action " + ((a.Event ?? "") + " " + a.Qualifier).Trim(),
                        });
                    }
                }
            }
        }

        static string AccessAt(Element e, string pin) =>
            pin == "operand" && WrittenOperandParts.Contains(e.Name) ? "W"
            : pin == "bit" || (pin == "operand" && (e.Name == "Inc" || e.Name == "Dec")) ? "RW"
            : e.IsCall && e.Parameters.Any(p => p.Name == pin && p.Section == "InOut") ? "RW" : "R";

        /// <summary>Whether this pin writes the operand that is wired to it as a source (a coil, an in-out parameter).</summary>
        internal static bool Writes(Element e, string pin) => AccessAt(e, pin) != "R";

        static void FromGraph(BlockDocument block, Network network, List<Usage> result)
        {
            var net = network.Graph;
            void Add(string operand, string access, string context)
            {
                if (string.IsNullOrEmpty(operand) || IsConstant(operand)) return;
                result.Add(new Usage
                {
                    Operand = operand, Block = block.Name, BlockType = block.BlockType, Network = network.Index, NetworkTitle = network.Title,
                    Access = access, Context = context,
                });
            }

            foreach (var wire in net.Wires)
            {
                if (wire.Source.Kind == EndpointKind.Operand && net.Operands.TryGetValue(wire.Source.UId, out var source))
                {
                    // operand feeds pins: read, except coil / flip-flop operands (written) and edge memories / IN-OUT (read and written)
                    foreach (var t in wire.Targets.Where(t => t.Kind == EndpointKind.Pin && net.Elements.ContainsKey(t.UId)))
                    {
                        var e = net.Elements[t.UId];
                        Add(source.Text, AccessAt(e, t.Pin), Context(e, t.Pin));
                    }
                }
                else if (wire.Source.Kind == EndpointKind.Pin && net.Elements.TryGetValue(wire.Source.UId, out var producer))
                {
                    // element output written to operands
                    foreach (var t in wire.Targets.Where(t => t.Kind == EndpointKind.Operand && net.Operands.ContainsKey(t.UId)))
                        Add(net.Operands[t.UId].Text, "W", Context(producer, wire.Source.Pin));
                }
            }

            foreach (var e in net.Elements.Values.Where(e => !string.IsNullOrEmpty(e.Instance)))
                Add(e.Instance, "Call", e.IsCall ? e.Name + " (instance)" : DisplayName(e) + " (instance)");
            foreach (var e in net.Elements.Values.Where(e => e.IsCall && !string.IsNullOrEmpty(e.Name)))
                Add("\"" + e.Name + "\"", "Call", "call of " + (e.CallBlockType ?? "block"));
        }

        /// <summary>
        /// Adds the operands used as array indexes ("ZZ_Data".lastResult in "ZZ_Nested".items["ZZ_Data".lastResult].en, #i in
        /// #values[#i]) as reads of their own, like TIA Portal's cross-reference list (seen on V20: searching "ZZ_Data" missed it).
        /// </summary>
        public static List<Usage> WithIndexOperands(List<Usage> usages)
        {
            var seen = new HashSet<string>(usages.Select(Key), StringComparer.Ordinal);
            var added = new List<Usage>();
            void Scan(Usage owner, string operand, int depth)
            {
                if (depth > 4 || operand.IndexOf('[') < 0) return;
                foreach (var inner in IndexContents(operand))
                    foreach (Match m in OperandToken.Matches(inner))
                    {
                        var op = m.Groups["op"].Value.Trim();
                        if (op.Length == 0 || IsConstant(op)) continue;
                        var u = new Usage
                        {
                            Operand = op, Plc = owner.Plc, Block = owner.Block, BlockType = owner.BlockType, Network = owner.Network,
                            NetworkTitle = owner.NetworkTitle, Line = owner.Line, Place = owner.Place, Access = "R",
                            Context = "index of " + owner.Operand,
                        };
                        if (seen.Add(Key(u))) added.Add(u);
                        Scan(owner, op, depth + 1);
                    }
            }
            foreach (var u in usages.Where(x => x.Operand != null)) Scan(u, u.Operand, 0);
            usages.AddRange(added);
            return usages;
        }

        static string Key(Usage u) => u.Block + "|" + u.Network + "|" + u.Line + "|" + u.Place + "|" + u.Operand + "|" + u.Access;

        /// <summary>The text inside each top-level [...] of an operand (nested brackets kept inside).</summary>
        static IEnumerable<string> IndexContents(string operand)
        {
            int depth = 0, start = -1;
            var quoted = false;
            for (var i = 0; i < operand.Length; i++)
            {
                var c = operand[i];
                if (c == '"') quoted = !quoted;
                if (quoted) continue;
                if (c == '[' && depth++ == 0) start = i + 1;
                else if (c == ']' && depth > 0 && --depth == 0) yield return operand.Substring(start, i - start);
            }
        }

        static string Context(Element e, string pin)
        {
            var name = DisplayName(e);
            if (pin == "operand" || pin == "in" && (e.Name == "Contact" || e.Name.EndsWith("Coil", StringComparison.Ordinal))) return name;
            return name + "." + (e.IsCall ? pin : pin.ToUpperInvariant());
        }

        static string DisplayName(Element e)
        {
            if (e.IsCall) return e.Name;
            switch (e.Name)
            {
                case "Contact": return e.Negated.Contains("operand") ? "Contact (NC)" : "Contact";
                case "PContact": return "P contact";
                case "NContact": return "N contact";
                case "Coil": return e.Negated.Contains("operand") ? "Coil (negated)" : "Coil";
                case "SCoil": return "Set coil";
                case "RCoil": return "Reset coil";
                case "Rs": return "RS";
                case "Sr": return "SR";
                case "PBox": return "P_TRIG";
                case "NBox": return "N_TRIG";
                default: return e.Name.ToUpperInvariant();
            }
        }

        static bool IsConstant(string operand)
        {
            var c = operand[0];
            if (c == '"' || c == '#' || c == '%') return false;
            return char.IsDigit(c) || c == '-' || c == '\'' || operand.Contains("#") || operand.Equals("true", StringComparison.OrdinalIgnoreCase)
                   || operand.Equals("false", StringComparison.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------------ SCL / STL source

        // "Global".member[...].x  or  #local.member  or  #"local with space"  or  %I0.0 / %MW10
        // A bit of a word belongs to the operand ("DB".flags.6, #w.%X3): seen on a real export (2026-12-18), 16 STL writes
        // of single bits of one DWord were taken as 16 writes of the same operand by written_twice.
        // Names may start with any letter (#Ölstand, .Ärger) and a local may be quoted: seen on V20, #"mit Leerzeichen" was
        // read as the global tag "mit Leerzeichen" (the # dropped), so a search for the local missed it.
        static readonly Regex OperandToken = new Regex(
            // an index may hold one more level of brackets: "Grid".cells["Map".rows[#k]].v
            @"(?<op>""[^""\r\n]+""(?:\s*\.\s*(?:""[^""\r\n]+""|[\p{L}_]\w*)|\[(?:[^\[\]\r\n]|\[[^\]\r\n]*\])*\]|\.(?:%[XBWD])?\d+(?![\w.]))*|#(?:""[^""\r\n]+""|[\p{L}_]\w*)(?:\s*\.\s*(?:""[^""\r\n]+""|[\p{L}_]\w*)|\[(?:[^\[\]\r\n]|\[[^\]\r\n]*\])*\]|\.(?:%[XBWD])?\d+(?![\w.]))*|%[IQMD][XBWD]?\d+(?:\.\d+)?)",
            RegexOptions.Compiled);

        static readonly Regex UnitStart = new Regex(@"^\s*(FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK|DATA_BLOCK|TYPE)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex BeginLine = new Regex(@"^\s*BEGIN\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Usages in SCL source. With hasHeader, only code after BEGIN is scanned (the declaration part names the block
        /// and declares locals). Writes: "x :=" and "=> x"; calls: "x(".
        /// </summary>
        public static List<Usage> FromSource(string source, string block, string blockType, bool hasHeader = true)
        {
            var result = new List<Usage>();
            var lines = StripCommentsAndStrings(source ?? "").Replace("\r", "").Split('\n');
            var inCode = !hasHeader;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (hasHeader && UnitStart.IsMatch(line)) { inCode = false; continue; }
                if (hasHeader && BeginLine.IsMatch(line)) { inCode = true; continue; }
                if (!inCode) continue;

                foreach (Match m in OperandToken.Matches(line))
                {
                    var operand = Regex.Replace(m.Value, @"\s*\.\s*", ".");
                    var after = line.Substring(m.Index + m.Length).TrimStart();
                    var before = line.Substring(0, m.Index).TrimEnd();
                    string access;
                    // parameter names in calls ("Start := #x") are not operands, so ":=" after an operand always means it is assigned
                    if (after.StartsWith(":=", StringComparison.Ordinal)) access = "W";
                    else if (before.EndsWith("=>", StringComparison.Ordinal)) access = "W";
                    else if (after.StartsWith("(", StringComparison.Ordinal)) access = "Call";
                    else access = "R";
                    var constant = access == "W" ? SclConstant.Match(after) : Match.Empty;
                    result.Add(new Usage { Operand = operand, Block = block, BlockType = blockType, Line = i + 1, Access = access, Context = "SCL",
                                           Value = constant.Success ? constant.Groups[1].Value.ToUpperInvariant() : null });
                }
            }
            return result;
        }

        static readonly Regex SclConstant = new Regex(@"^:=\s*(FALSE|TRUE)\s*;", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Replaces comments and string literals with spaces, keeping line breaks (and so line numbers).</summary>
        static string StripCommentsAndStrings(string s)
        {
            var sb = new StringBuilder(s.Length);
            var i = 0;
            while (i < s.Length)
            {
                if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/')
                {
                    while (i < s.Length && s[i] != '\n') { sb.Append(' '); i++; }
                }
                else if (s[i] == '(' && i + 1 < s.Length && s[i + 1] == '*')
                {
                    var end = s.IndexOf("*)", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? s.Length : end + 2;
                    for (; i < end; i++) sb.Append(s[i] == '\n' ? '\n' : ' ');
                }
                else if (s[i] == '\'')
                {
                    var end = s.IndexOf('\'', i + 1);
                    end = end < 0 ? s.Length : end + 1;
                    for (; i < end; i++) sb.Append(s[i] == '\n' ? '\n' : ' ');
                }
                else sb.Append(s[i++]);
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ declarations

        // a PLC data type, FB or DB in a data type is always quoted ("Motor", Array[0..3] of "Motor"); system types are not
        static readonly Regex QuotedType = new Regex("\"([^\"]+)\"", RegexOptions.Compiled);

        /// <summary>
        /// The members of an interface (an exported block's, DB's or PLC data type's) whose data type names a PLC data type
        /// or FB, as usages with access "Declaration" (XrefIndex turns those naming an FB into "Multiinstance"). Members
        /// inside such a member (the multi-instance's own parameters, a data type's members) are not declarations of
        /// this block, as in TIA Portal's own cross-reference list.
        /// </summary>
        public static List<Usage> FromInterface(IEnumerable<InterfaceMember> members, string owner, string ownerType)
        {
            var result = new List<Usage>();
            var path = new List<(int depth, string name, bool typed)>();
            foreach (var m in members)
            {
                if (m.IsSection) { path.Clear(); continue; }
                while (path.Count > 0 && path[path.Count - 1].depth >= m.Depth) path.RemoveAt(path.Count - 1);
                if (path.Any(p => p.typed)) continue;   // inside a multi-instance or a data type
                var typed = QuotedType.IsMatch(m.Datatype ?? "");
                path.Add((m.Depth, m.Name, typed));
                if (typed) AddDeclarations(result, "declaration of " + string.Join(".", path.Select(p => p.name)), m.Datatype, owner, ownerType);
            }
            return result;
        }

        static readonly Regex DeclarationLine = new Regex(
            @"^\s*(?<name>""[^""]+""|[A-Za-z_]\w*)\s*(?:\{[^}]*\}\s*)?:\s*(?<type>[^;]+?)\s*(?::=[^;]*)?;?\s*$", RegexOptions.Compiled);
        static readonly Regex ArrayDbLine = new Regex(@"^Array\s*\[[^\]]*\]\s*of\s+\S.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex StructStart = new Regex(@"^(?:Array\s*\[[^\]]*\]\s*of\s+)?Struct$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex FunctionReturn = new Regex(@"^\s*FUNCTION\s+""[^""]+""\s*:\s*(?<type>.+?)\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// The same from the declaration part of a generated SCL/STL/DB/UDT source (everything before BEGIN): VAR sections,
        /// STRUCT members (path "group.nested") and an FC's return type.
        /// </summary>
        public static List<Usage> FromDeclarationSource(string source, string owner, string ownerType)
        {
            var result = new List<Usage>();
            var structs = new List<string>();
            var inBlockComment = false;
            foreach (var raw in (source ?? "").Replace("\r", "").Split('\n'))
            {
                var line = raw;
                if (inBlockComment)
                {
                    var end = line.IndexOf("*)", StringComparison.Ordinal);
                    if (end < 0) continue;
                    line = line.Substring(end + 2);
                    inBlockComment = false;
                }
                line = Regex.Replace(line, @"\(\*.*?\*\)", "");
                var open = line.IndexOf("(*", StringComparison.Ordinal);
                if (open >= 0) { line = line.Substring(0, open); inBlockComment = true; }
                var slash = line.IndexOf("//", StringComparison.Ordinal);
                if (slash >= 0) line = line.Substring(0, slash);
                var t = line.Trim();
                if (t.Length == 0) continue;
                if (string.Equals(t, "BEGIN", StringComparison.OrdinalIgnoreCase)) break;
                if (t.StartsWith("END_STRUCT", StringComparison.OrdinalIgnoreCase)) { if (structs.Count > 0) structs.RemoveAt(structs.Count - 1); continue; }
                if (t.StartsWith("VAR", StringComparison.OrdinalIgnoreCase) || t.StartsWith("END_VAR", StringComparison.OrdinalIgnoreCase)) { structs.Clear(); continue; }

                // an Array DB has one line instead of VAR: Array[0..3] of "ZZ_Udt_Chg"; (V20, generated source)
                if (ArrayDbLine.IsMatch(t)) { AddDeclarations(result, "Array DB of the data type", t.TrimEnd(';').Trim(), owner, ownerType); continue; }
                var ret = FunctionReturn.Match(line);
                if (ret.Success) { AddDeclarations(result, "declaration of Ret_Val", ret.Groups["type"].Value, owner, ownerType); continue; }
                var m = DeclarationLine.Match(line);
                if (!m.Success) continue;
                var name = m.Groups["name"].Value.Trim('"');
                var type = m.Groups["type"].Value.Trim();
                if (StructStart.IsMatch(type)) { structs.Add(name); continue; }
                if (QuotedType.IsMatch(type)) AddDeclarations(result, "declaration of " + string.Join(".", structs.Concat(new[] { name })), type, owner, ownerType);
            }
            return result;
        }

        /// <summary>A PLC tag whose data type is a PLC data type.</summary>
        public static List<Usage> FromTag(string tag, string datatype, string table)
        {
            var result = new List<Usage>();
            AddDeclarations(result, "tag " + tag, datatype ?? "", table, "PlcTagTable");
            return result;
        }

        static void AddDeclarations(List<Usage> result, string place, string datatype, string owner, string ownerType)
        {
            foreach (Match q in QuotedType.Matches(datatype))
                result.Add(new Usage
                {
                    Operand = "\"" + q.Groups[1].Value + "\"",
                    Access = "Declaration",
                    Block = owner,
                    BlockType = ownerType,
                    Place = place,
                    Context = datatype.Trim(),
                });
        }

        // ------------------------------------------------------------------ matching

        /// <summary>Operand without quotes or leading #, lower case: used to compare queries with operands.</summary>
        public static string Normalize(string operand)
        {
            var o = (operand ?? "").Trim();
            if (!o.StartsWith("\"", StringComparison.Ordinal))
            {
                var address = AbsoluteAddress(o);
                if (address != null) return address.ToLowerInvariant();
            }
            return o.Replace("\"", "").TrimStart('#').Trim().ToLowerInvariant();
        }

        // ------------------------------------------------------------------ absolute addresses

        // %I0.0, I 0.0, E 0.0 (German), %QW4, AW 4, MB10, PIW256, PEW 256, DBX 2.1, DIW 4
        static readonly Regex AddressPattern = new Regex(@"^%?\s*(?<area>PI|PQ|PE|PA|DB|DI|I|Q|E|A|M)\s*(?<size>[XBWD])?\s*(?<num>\d+(?:\.\d+)?)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Canonical form of an absolute address, e.g. "E 0.0" -> "%I0.0", "AW 4" -> "%QW4"; null if it is none.</summary>
        internal static string AbsoluteAddress(string text)
        {
            var m = AddressPattern.Match((text ?? "").Trim());
            if (!m.Success) return null;
            var area = m.Groups["area"].Value.ToUpperInvariant();
            area = area == "E" ? "I" : area == "A" ? "Q" : area == "PE" ? "PI" : area == "PA" ? "PQ" : area;
            var size = m.Groups["size"].Value.ToUpperInvariant();
            if (size == "X" && area != "DB" && area != "DI") size = "";
            return "%" + area + size + m.Groups["num"].Value;
        }

        // ------------------------------------------------------------------ STL

        static bool IsStl(string language) => language != null && (language == "STL" || language.Contains("STL"));

        static readonly HashSet<string> StlWrites = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "=", "S", "R", "T", "TAR1", "TAR2" };
        static readonly HashSet<string> StlReadWrites = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "FP", "FN" };
        static readonly HashSet<string> StlCalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "CALL", "UC", "CC" };
        static readonly HashSet<string> StlJumps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "JU", "JC", "JCN", "JCB", "JNB", "JBI", "JNBI", "JO", "JOS", "JZ", "JN", "JP", "JM", "JPZ", "JMZ", "JUO", "JL", "LOOP",
            "SPA", "SPB", "SPBN", "SPBB", "SPBNB", "SPBI", "SPBIN", "SPO", "SPS", "SPZ", "SPN", "SPP", "SPM", "SPPZ", "SPMZ", "SPU", "SPL",
        };

        static readonly Regex StlLabel = new Regex(@"^\s*[A-Za-z_]\w*\s*:(?!=)", RegexOptions.Compiled);
        static readonly Regex StlAbsolute = new Regex(@"(?<![\w""#])%?(?:PI|PQ|PE|PA|DB|DI|I|Q|E|A|M)\s*[XBWD]?\s*\d+(?:\.\d+)?(?![\w.])",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        // an area followed by brackets (MW [#ptr], DBX [AR1, P#0.0], DB [#no]); not a symbolic array index ("DB".a[#i], #a[#i])
        static readonly Regex StlIndirect = new Regex(@"(?<![\w""\]#.])[A-Za-z]{1,3}\s*\[(?<in>[^\[\]]*)\]", RegexOptions.Compiled);
        static readonly Regex NetworkLine =new Regex(@"^\s*NETWORK\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex TitleLine = new Regex(@"^\s*TITLE\s*=\s*(?<t>.*)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>
        /// Usages in STL (English or German mnemonics): writes for =, S, R, T; read/write for FP/FN edge memories;
        /// calls for CALL/UC/CC (block and instance DB); "Param" for CALL parameter lines; reads otherwise.
        /// Absolute addresses are reported in canonical form (%I0.0, %QW4). Networks are counted from NETWORK lines.
        /// </summary>
        public static List<Usage> FromStl(string source, string block, string blockType, bool hasHeader = true)
        {
            var result = new List<Usage>();
            var lines = StripCommentsAndStrings(source ?? "").Replace("\r", "").Split('\n');
            var inCode = !hasHeader;
            var network = 0;
            string title = null;
            var inCallParameters = false;
            string rlo = null;   // "FALSE" after CLR, "TRUE" after SET, until the next logic instruction: "=" then writes a constant
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (hasHeader && UnitStart.IsMatch(line)) { inCode = false; continue; }
                if (hasHeader && BeginLine.IsMatch(line)) { inCode = true; continue; }
                if (!inCode) continue;
                if (NetworkLine.IsMatch(line)) { network++; title = null; inCallParameters = false; rlo = null; continue; }
                var t = TitleLine.Match(line);
                if (t.Success) { title = t.Groups["t"].Value.Trim(); continue; }

                var code = StlLabel.Replace(line, "", 1).Trim().TrimEnd(';').Trim();
                if (code.Length == 0) continue;

                string mnemonic, operands, access, context;
                if (code.Contains(":="))
                {
                    // parameter list of a CALL: direction is not visible in STL
                    mnemonic = "CALL";
                    var eq = code.IndexOf(":=", StringComparison.Ordinal);
                    operands = code.Substring(eq + 2);
                    access = "Param";
                    context = "STL CALL " + code.Substring(0, eq).Trim(' ', '(', ',');
                    inCallParameters = !code.Contains(")");
                }
                else
                {
                    var split = Regex.Match(code, @"^(?<m>==[IDR]|<>[IDR]|[<>]=?[IDR]|=|[LT]AR[12]|[A-Za-z]+)\s*(?<rest>.*)$");
                    if (!split.Success) continue;
                    mnemonic = split.Groups["m"].Value;
                    operands = split.Groups["rest"].Value;
                    if (inCallParameters && mnemonic.Length == 0) continue;
                    if (StlJumps.Contains(mnemonic)) continue; // jump labels are not operands
                    access = StlWrites.Contains(mnemonic) ? "W" : StlReadWrites.Contains(mnemonic) ? "RW" : StlCalls.Contains(mnemonic) ? "Call" : "R";
                    context = "STL " + mnemonic.ToUpperInvariant();
                }
                var upper = (mnemonic ?? "").ToUpperInvariant();
                var value = upper == "=" ? rlo : null;
                rlo = upper == "CLR" ? "FALSE" : upper == "SET" ? "TRUE" : upper == "=" ? rlo : null;

                var found = new List<(int index, string operand)>();
                foreach (Match m in OperandToken.Matches(operands))
                {
                    var op = m.Value.StartsWith("%", StringComparison.Ordinal) ? AbsoluteAddress(m.Value) ?? m.Value : Regex.Replace(m.Value, @"\s*\.\s*", ".");
                    found.Add((m.Index, op));
                }
                // addresses without % (I 0.0, EW 64): scan with symbols and locals blanked out, so "Motor M1" is no %M1
                var masked = OperandToken.Replace(operands, m => new string(' ', m.Length));
                foreach (Match m in StlAbsolute.Matches(masked))
                {
                    var op = AbsoluteAddress(m.Value);
                    if (op != null && !found.Any(f => f.operand == op)) found.Add((m.Index, op));
                }
                // indirect addresses (T MW [#ptr], = M [AR1, P#0.1], OPN DB [#no]): the pointer is only read, whatever the
                // instruction does with the memory it points to
                var pointers = StlIndirect.Matches(operands).Cast<Match>().Select(m => m.Groups["in"]).ToList();
                foreach (var (index, operand) in found.OrderBy(f => f.index))
                {
                    var pointer = pointers.FirstOrDefault(g => index >= g.Index && index < g.Index + g.Length);
                    result.Add(new Usage
                    {
                        Operand = operand, Block = block, BlockType = blockType, Network = network, NetworkTitle = title,
                        Line = i + 1, Access = pointer != null ? "R" : access,
                        Context = pointer != null ? context + ", pointer" : context,
                        Value = pointer != null ? null : value,
                    });
                }
            }
            return result;
        }

        /// <summary>
        /// True when the usage's operand is the query, starts with it as a whole part ("DB" matches "DB".x.y)
        /// or, with contains, includes it anywhere.
        /// </summary>
        public static bool Matches(Usage usage, string query, bool contains = false)
        {
            var q = Normalize(query);
            if (q.Length == 0) return false;
            // "#ptr" asks for the local: no global that merely contains "ptr" ("DB".pTrigReset)
            if ((query ?? "").TrimStart().StartsWith("#", StringComparison.Ordinal) &&
                !(usage.Operand ?? "").TrimStart().StartsWith("#", StringComparison.Ordinal)) return false;
            var o = Normalize(usage.Operand);
            if (o == q) return true;
            if (o.StartsWith(q, StringComparison.Ordinal) && o.Length > q.Length && (o[q.Length] == '.' || o[q.Length] == '[')) return true;
            return contains && o.Contains(q);
        }

        /// <summary>Exact matches first, then sub-members, then the rest; within each group by block and position.</summary>
        public static List<Usage> Search(IEnumerable<Usage> usages, string query, bool contains = true)
        {
            var q = Normalize(query);
            return usages.Where(u => Matches(u, query, contains))
                .OrderBy(u => Normalize(u.Operand) == q ? 0 : Matches(u, query, false) ? 1 : 2)
                .ThenBy(u => u.Operand, StringComparer.OrdinalIgnoreCase)
                .ThenBy(u => u.Block, StringComparer.OrdinalIgnoreCase)
                .ThenBy(u => u.Network).ThenBy(u => u.Line)
                .ToList();
        }
    }
}
