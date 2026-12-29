using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// How many bytes a tag of a PLC data type or an array takes in the process image, for the fail-safe I/O check (reviewer,
    /// 2026-12-07: a tag of a PLC data type at %I4008.0 counted as one byte, so an F range at %I4010 was not seen). Laid out as
    /// in standard (not optimized) memory, where I/O tags live: Bool members packed into bits, byte types on a byte, everything
    /// else (and every struct, array and PLC data type) on a word, a struct or array rounded up to a whole word. -1 when the
    /// size cannot be worked out (a data type that does not export, array bounds from a constant that is not found, an unknown type).
    /// </summary>
    internal sealed class TypeSizes
    {
        readonly Func<string, string> exportType;
        readonly Lazy<Dictionary<string, string>> constants;
        readonly Dictionary<string, int> dataTypeBits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        /// <param name="exportType">The SimaticML of the PLC data type of this name, or null when there is none.</param>
        /// <param name="constants">The PLC's user constants (name to value as TIA Portal shows it, e.g. 7 or 16#3), read once when a bound needs one.</param>
        public TypeSizes(Func<string, string> exportType, Func<IEnumerable<KeyValuePair<string, string>>> constants = null)
        {
            this.exportType = exportType;
            this.constants = new Lazy<Dictionary<string, string>>(() =>
            {
                var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var c in constants?.Invoke() ?? Enumerable.Empty<KeyValuePair<string, string>>())
                    if (!string.IsNullOrEmpty(c.Key) && !d.ContainsKey(c.Key)) d[c.Key] = c.Value;
                return d;
            });
        }

        /// <summary>
        /// For one call on this PLC: each PLC data type is exported once in the call, and again in every new call. Its size is never
        /// kept between calls (reviewer, 2026-12-10): a kept export stays right only if TIA Portal changes the type's ModifiedDate on
        /// every kind of edit, and a wrong size could miss fail-safe I/O. The export took 0.14-0.26 s per tag list on the F-CPU copy;
        /// finding the types was the slow part (see <see cref="PlcOps.FindType"/>).
        /// </summary>
        /// <param name="newValues">Constants about to be written: their new values count, not the ones TIA Portal has now.</param>
        public static TypeSizes For(PlcRef plc, List<KeyValuePair<string, string>> newValues = null) => new TypeSizes(name =>
        {
            var found = Phases.Timed("tags: type lookup", () => PlcOps.FindType(plc, name));   // not through the blocks: a tag list on a big PLC took 6 s for this
            if (found == null) return null;
            System.Threading.Interlocked.Increment(ref exports);
            return Phases.Timed("tags: type export", () => PlcOps.ExportXml(found.Item, false));
        }, () => Phases.Timed("tags: user constants", () => (newValues ?? new List<KeyValuePair<string, string>>()).Concat(UserConstants(plc)).ToList()));

        /// <summary>The user constants of all tag tables (reviewer, 2026-12-14: an Array[0.."MAX_X"] in front of fail-safe I/O was refused as unknown).</summary>
        static List<KeyValuePair<string, string>> UserConstants(PlcRef plc) =>
            PlcOps.AllTagTables(plc).SelectMany(t => Late.Items(Late.TryGet(t.item, "UserConstants")))
                  .Select(c => new KeyValuePair<string, string>(Late.Str(c, "Name"), Late.Str(c, "Value"))).ToList();

        static int exports;
        /// <summary>Tests: how many PLC data types were exported for their size.</summary>
        internal static int Exports => System.Threading.Volatile.Read(ref exports);

        /// <summary>Bytes a tag of this type takes, -1 when not known.</summary>
        public int Bytes(string dataType)
        {
            try
            {
                var bits = Bits(dataType, 0);
                return bits < 0 ? -1 : (bits + 7) / 8;
            }
            catch (Exception e)
            {
                Log.Warn("Size of " + dataType + " not known: " + e.Message);
                return -1;
            }
        }

        static readonly Regex ArrayType = new Regex(@"^Array\s*\[(?<dims>[^\]]+)\]\s*of\s+(?<element>.+)$", RegexOptions.IgnoreCase);
        static readonly Regex Bound = new Regex(@"^\s*(?<lo>[^.]+?)\s*\.\.\s*(?<hi>[^.]+?)\s*$");
        /// <summary>A whole number as TIA Portal writes a constant's value: 7, -2, 16#3, 2#101, INT#7, Int#16#FF.</summary>
        static readonly Regex Whole = new Regex(@"^(?:[A-Za-z]\w*#)?(?:(?<radix>2|8|16)#(?<digits>[0-9A-Fa-f_]+)|(?<dec>[+-]?\d[\d_]*))$");
        static readonly Regex SizedString = new Regex(@"^(?<kind>W?String)\s*\[\s*(?<n>\d+)\s*\]$", RegexOptions.IgnoreCase);

        static int Word(int bits) => (bits + 15) / 16 * 16;
        static int Byte(int bits) => (bits + 7) / 8 * 8;

        int Bits(string dataType, int depth)
        {
            if (depth > 16 || string.IsNullOrWhiteSpace(dataType)) return -1;
            var type = dataType.Trim();

            var array = ArrayType.Match(type);
            if (array.Success)
            {
                var elementBits = Bits(array.Groups["element"].Value.Trim(), depth + 1);
                return ArrayBits(array.Groups["dims"].Value, elementBits);
            }

            if (type.StartsWith("\"") && type.EndsWith("\"") && type.Length > 2)
            {
                var name = type.Trim('"');
                if (dataTypeBits.TryGetValue(name, out var known)) return known;
                dataTypeBits[name] = -1;                             // a type that contains itself is not worked out
                var xml = exportType(name);
                var bits = xml == null ? -1 : StructBits(Members(XDocument.Parse(xml).Root), depth + 1);
                dataTypeBits[name] = bits;
                return bits;
            }

            var sized = SizedString.Match(type);
            if (sized.Success)
            {
                var n = int.Parse(sized.Groups["n"].Value, CultureInfo.InvariantCulture);
                return sized.Groups["kind"].Value.Length == 7 ? (n + 2) * 16 : (n + 2) * 8;   // WString: 2 bytes a character
            }

            switch (type.ToLowerInvariant())
            {
                case "bool": return 1;
                case "byte": case "char": case "sint": case "usint": return 8;
                case "word": case "int": case "uint": case "wchar": case "s5time": case "date": return 16;
                case "dword": case "dint": case "udint": case "real": case "time": case "tod": case "time_of_day": return 32;
                case "lword": case "lint": case "ulint": case "lreal": case "ltime": case "ltod": case "ltime_of_day": case "ldt": case "date_and_time": case "dt": return 64;
                case "dtl": return 96;
                case "string": return 256 * 8;
                case "wstring": return 256 * 16;
                default: return -1;
            }
        }

        /// <summary>
        /// Measured on V20 (2026-12-14): the last dimension of a Bool array starts each row on a new byte (Array[0..2, 0..1] of Bool
        /// takes 4 bytes, not 2; packed as one run it came out too small, and such a tag could reach fail-safe I/O unseen). Byte
        /// elements follow each other through all dimensions, all others (also Structs) each start on a word.
        /// </summary>
        int ArrayBits(string dims, int elementBits)
        {
            if (elementBits < 0) return -1;
            long count = 1, last = 1;
            foreach (var dim in dims.Split(','))
            {
                var b = Bound.Match(dim);
                if (!b.Success) return -1;
                var lo = BoundValue(b.Groups["lo"].Value);
                var hi = BoundValue(b.Groups["hi"].Value);
                if (lo == null || hi == null) return -1;         // a constant that is not found (or a local one): not known
                last = hi.Value - lo.Value + 1;
                count *= last;
                if (last <= 0 || count > 1 << 20) return -1;
            }
            if (elementBits == 1) return Word((int)(count / last) * Byte((int)last));
            long bits = count * (elementBits == 8 ? 8 : Word(elementBits));
            return bits > int.MaxValue - 16 ? -1 : Word((int)bits);
        }

        /// <summary>A bound: a number, or a global user constant ("MAX_X", as TIA Portal writes it); null when not known.</summary>
        long? BoundValue(string text)
        {
            text = text.Trim();
            if (text.Length > 2 && text[0] == '"' && text[text.Length - 1] == '"')
            {
                if (!constants.Value.TryGetValue(text.Substring(1, text.Length - 2), out var value) || value == null) return null;
                text = value.Trim();
            }
            var m = Whole.Match(text);
            if (!m.Success) return null;
            try
            {
                if (m.Groups["dec"].Success) return long.Parse(m.Groups["dec"].Value.Replace("_", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                return Convert.ToInt64(m.Groups["digits"].Value.Replace("_", ""), int.Parse(m.Groups["radix"].Value, CultureInfo.InvariantCulture));
            }
            catch (Exception e) when (e is FormatException || e is OverflowException || e is ArgumentException) { return null; }
        }

        /// <summary>The members of a PLC data type's interface (the first section), or of a Struct member.</summary>
        static IEnumerable<XElement> Members(XElement root)
        {
            var section = root?.Descendants().FirstOrDefault(e => e.Name.LocalName == "Section");
            return section == null ? Enumerable.Empty<XElement>() : section.Elements().Where(e => e.Name.LocalName == "Member");
        }

        int StructBits(IEnumerable<XElement> members, int depth)
        {
            var list = members.ToList();
            if (list.Count == 0 || depth > 16) return -1;            // an interface that could not be read is no empty type
            var bit = 0;
            foreach (var member in list)
            {
                var type = member.Attribute("Datatype")?.Value;
                int size;
                if (string.Equals(type, "Struct", StringComparison.OrdinalIgnoreCase))
                    size = StructBits(member.Elements().Where(e => e.Name.LocalName == "Member"), depth + 1);
                else if (ArrayType.Match((type ?? "").Trim()) is Match array && array.Success &&
                         string.Equals(array.Groups["element"].Value.Trim(), "Struct", StringComparison.OrdinalIgnoreCase))
                    size = ArrayBits(array.Groups["dims"].Value, StructBits(member.Elements().Where(e => e.Name.LocalName == "Member"), depth + 1));
                else size = Bits(type, depth + 1);
                if (size < 0) return -1;
                bit = size == 1 ? bit : size == 8 ? Byte(bit) : Word(bit);
                bit += size;
            }
            return Word(bit);
        }
    }
}
