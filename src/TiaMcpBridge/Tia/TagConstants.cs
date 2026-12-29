using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// A tag table's user constants (backlog item 23): what is checked before one is written, and the guard for the safety program.
    /// TIA Portal stores any text as a value without a word ("abc" and 70000 for an Int; V21, 2026-12-29), so the value is checked here.
    /// </summary>
    internal static class TagConstants
    {
        internal sealed class Constant
        {
            public string Table, Name, Type, Value;
            public object Item;
        }

        public static List<Constant> All(PlcRef plc) =>
            PlcOps.AllTagTables(plc).SelectMany(t => Late.Items(Late.TryGet(t.item, "UserConstants")).Select(c => new Constant
            { Table = Late.Str(t.item, "Name"), Name = Late.Str(c, "Name"), Type = Late.Str(c, "DataTypeName"), Value = Late.Str(c, "Value"), Item = c })).ToList();

        /// <summary>The constants a tag table's SimaticML declares.</summary>
        public static List<Constant> InXml(string xml)
        {
            System.Xml.Linq.XDocument doc;
            try { doc = System.Xml.Linq.XDocument.Parse(xml); } catch (System.Xml.XmlException) { return new List<Constant>(); }
            return doc.Descendants().Where(e => e.Name.LocalName == "SW.Tags.PlcUserConstant").Select(c =>
            {
                string Value(string n) => c.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList")?.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value;
                return new Constant { Name = Value("Name"), Type = Value("DataTypeName"), Value = Value("Value") };
            }).ToList();
        }

        static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

        /// <summary>Refuses, before anything is written, a name that is taken, a missing type or value, and a value that does not fit.</summary>
        public static void Check(PlcRef plc, string table, JsonArray constants, IEnumerable<string> tagNames)
        {
            var problems = new List<string>();
            var have = new Dictionary<string, Constant>(Names);
            foreach (var c in All(plc)) if (c.Name != null) have[c.Name] = c;
            var tags = new Dictionary<string, string>(Names);
            foreach (var (tableName, _, _, name) in PlcOps.AllTags(plc)) if (name != null) tags[name] = tableName;
            foreach (var name in tagNames) if (!string.IsNullOrWhiteSpace(name)) tags[name] = "this call";
            var seen = new HashSet<string>(Names);
            var number = 0;
            foreach (var o in constants.OfType<JsonObject>())
            {
                number++;
                var name = o["name"]?.ToString().Trim();      // as it is written: with a space the constant that is there was not found, nor its uses
                var type = o["data_type"]?.ToString();
                var value = o["value"]?.ToString();
                if (string.IsNullOrWhiteSpace(name)) { problems.Add("constant " + number + " has no name (every constant needs a 'name')"); continue; }
                if (PlcOps.LongNameProblem(name, "constant") is string tooLong) { problems.Add("'" + PlcOps.Shown(name.Trim()) + "' " + tooLong); continue; }
                if (!seen.Add(name.Trim())) { problems.Add("constant '" + name + "' is given twice"); continue; }
                if (tags.TryGetValue(name, out var tagTable)) { problems.Add("'" + name + "' is already a tag (" + (tagTable == "this call" ? "in this call" : "in tag table '" + tagTable + "'") + "): choose another name"); continue; }
                have.TryGetValue(name, out var old);
                if (old != null && !IsTable(plc, old.Table, table))
                {
                    problems.Add("constant '" + name + "' already exists in tag table '" + old.Table + "': pass table='" + old.Table + "' to change it there, or choose another name");
                    continue;
                }
                if (old == null && (string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(value))) { problems.Add("'" + name + "' is a new constant: 'data_type' and 'value' are required"); continue; }
                type = string.IsNullOrWhiteSpace(type) ? old.Type : type;
                value = string.IsNullOrWhiteSpace(value) ? old.Value : value;
                if (ValueProblem(type, value) is string problem) problems.Add("'" + name + "': " + problem);
            }
            if (problems.Count > 0) throw new UserError("Nothing was written: " + string.Join("; ", problems) + ".");
        }

        static bool IsTable(PlcRef plc, string name, string wanted) => !string.IsNullOrWhiteSpace(wanted) ? Names.Equals(name, wanted.Trim())
            : PlcOps.AllTagTables(plc).Any(t => Names.Equals(Late.Str(t.item, "Name"), name) && Late.TryGet(t.item, "IsDefault") is bool d && d);

        static readonly Dictionary<string, (decimal low, decimal high, int bits)> Whole = new Dictionary<string, (decimal, decimal, int)>(Names)
        {
            ["SInt"] = (sbyte.MinValue, sbyte.MaxValue, 8), ["USInt"] = (0, byte.MaxValue, 8), ["Int"] = (short.MinValue, short.MaxValue, 16), ["UInt"] = (0, ushort.MaxValue, 16),
            ["DInt"] = (int.MinValue, int.MaxValue, 32), ["UDInt"] = (0, uint.MaxValue, 32), ["LInt"] = (long.MinValue, long.MaxValue, 64), ["ULInt"] = (0, ulong.MaxValue, 64),
            ["Byte"] = (0, byte.MaxValue, 8), ["Word"] = (0, ushort.MaxValue, 16), ["DWord"] = (0, uint.MaxValue, 32), ["LWord"] = (0, ulong.MaxValue, 64),
        };

        static readonly Regex Number = new Regex(@"^(?:(?<type>[A-Za-z]+)#)?(?:(?<radix>2|8|16)#(?<digits>[0-9A-Fa-f_]+)|(?<dec>[+-]?\d[\d_]*))$");
        static readonly Regex Duration = new Regex(@"^(?:(?:L?T|L?TIME|S5T|S5TIME)#)-?(?:\d+(?:\.\d+)?_?(?:d|h|ms|m|s|us|ns)_?)+$", RegexOptions.IgnoreCase);

        /// <summary>Why this value does not fit this data type, or null (of a type not known here only that there is a value).</summary>
        internal static string ValueProblem(string dataType, string value)
        {
            var type = (dataType ?? "").Trim();
            var text = (value ?? "").Trim();
            if (text.Length == 0) return "a constant needs a value";
            string No(string example) => text + " is not a value for " + type + " (" + example + ")";
            if (Names.Equals(type, "Bool"))
                return Regex.IsMatch(text, "^(?:BOOL#)?(?:TRUE|FALSE|0|1)$", RegexOptions.IgnoreCase) ? null : No("TRUE or FALSE");
            if (Whole.TryGetValue(type, out var range))
            {
                var m = Number.Match(text);
                var example = "a whole number from " + range.low.ToString(CultureInfo.InvariantCulture) + " to " + range.high.ToString(CultureInfo.InvariantCulture);
                if (!m.Success || (m.Groups["type"].Success && !Names.Equals(m.Groups["type"].Value, type))) return No(example);
                if (m.Groups["dec"].Success)
                    return decimal.TryParse(m.Groups["dec"].Value.Replace("_", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && n >= range.low && n <= range.high ? null : No(example);
                var digits = m.Groups["digits"].Value.Replace("_", "");
                var radix = int.Parse(m.Groups["radix"].Value, CultureInfo.InvariantCulture);
                try { return digits.Length > 0 && (range.bits == 64 || Convert.ToUInt64(digits, radix) < 1UL << range.bits) && Convert.ToUInt64(digits, radix) <= ulong.MaxValue ? null : No(example); }
                catch (Exception e) when (e is FormatException || e is OverflowException || e is ArgumentException) { return No(example); }
            }
            if (Names.Equals(type, "Real") || Names.Equals(type, "LReal"))
            {
                var plain = Regex.Replace(text, "^L?REAL#", "", RegexOptions.IgnoreCase).Replace("_", "");
                var ok = Regex.IsMatch(plain, @"^[+-]?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?$") && double.TryParse(plain, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) &&
                         Math.Abs(d) <= (Names.Equals(type, "Real") ? float.MaxValue : double.MaxValue);
                return ok ? null : No("a number with a point, e.g. 1.5");
            }
            if (Names.Equals(type, "Time") || Names.Equals(type, "LTime") || Names.Equals(type, "S5Time"))
                return Duration.IsMatch(text) ? null : No("e.g. " + (Names.Equals(type, "S5Time") ? "S5T#5s" : Names.Equals(type, "LTime") ? "LT#5s" : "T#5s"));
            return null;
        }

        /// <summary>Of a table's constants, those whose type or value is another one in what is written (or, replacing the table, that are gone).</summary>
        public static List<(Constant old, Constant now)> Changes(PlcRef plc, string table, List<Constant> written, bool replaces)
        {
            var changes = new List<(Constant, Constant)>();
            foreach (var old in All(plc).Where(c => IsTable(plc, c.Table, table)))
            {
                var now = written.FirstOrDefault(c => Names.Equals(c.Name, old.Name));
                if (now == null) { if (replaces) changes.Add((old, null)); }
                else if ((!string.IsNullOrWhiteSpace(now.Value) && now.Value.Trim() != old.Value) || (!string.IsNullOrWhiteSpace(now.Type) && !Names.Equals(now.Type.Trim(), old.Type))) changes.Add((old, now));
            }
            return changes;
        }

        public static List<Constant> Written(JsonArray constants) => (constants ?? new JsonArray()).OfType<JsonObject>()
            .Select(o => new Constant { Name = o["name"]?.ToString().Trim(), Type = o["data_type"]?.ToString(), Value = o["value"]?.ToString() }).ToList();

        public static List<KeyValuePair<string, string>> Values(IEnumerable<Constant> written) =>
            written.Where(c => !string.IsNullOrWhiteSpace(c.Name) && !string.IsNullOrWhiteSpace(c.Value)).Select(c => new KeyValuePair<string, string>(c.Name.Trim(), c.Value.Trim())).ToList();

        /// <summary>
        /// What changes and who uses it, e.g. "MAX_PUMPS 5 -> 6; used by Counts (...)"; null when nothing changes. Refuses when the safety
        /// program uses one of them, also through a data type: its value is compiled into the safety program, so changing it changes that.
        /// A safety block that cannot be read counts as a user, except the F-OB, known by its role: TIA Portal makes and protects it, and it only calls the main safety block.
        /// </summary>
        public static string Guard(TiaSession session, PlcRef plc, string table, List<(Constant old, Constant now)> changes, string what)
        {
            if (changes.Count == 0) return null;
            Safety.RuntimeGroupBlocks(plc);      // refuses when the groups of a safety program cannot be read
            var names = changes.Select(c => c.old.Name).ToList();
            var said = PlcOps.FirstTen(changes.Select(c => c.old.Name + (c.now == null ? " (" + c.old.Value + ") is removed"
                : " " + c.old.Value + " -> " + (string.IsNullOrWhiteSpace(c.now.Value) ? c.old.Value : c.now.Value.Trim()) +
                  (string.IsNullOrWhiteSpace(c.now.Type) || Names.Equals(c.now.Type.Trim(), c.old.Type) ? "" : " as " + c.now.Type.Trim()))).ToList());
            var list = PlcOps.FirstTen(names.Select(n => "'" + n + "'").ToList());
            XrefIndex.KnownUses known;
            try { known = XrefIndex.Known(session, plc, names, "tag table " + changes[0].old.Table); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { Log.Warn("Uses of the constants not read: " + e.Message); known = null; }
            if (known == null || !known.Refreshed)
            {
                if (Safety.HasSafetyProgram(plc))
                    throw new UserError("Nothing was changed: the bridge could not check whether the safety program uses " + list + ", and it never " + what + " a constant of the safety program. " +
                                        "Look at tia_status and try again, or ask the user to make this change in TIA Portal.");
                return said + "; uses not checked";
            }
            var all = new HashSet<string>(known.UsedBy, Names);
            for (var next = known.UsedBy; next.Count > 0;)
            {
                // a data type or DB with the constant in it (Array[0.."MAX"]) changes for whoever uses that
                var types = next.Where(u => PlcOps.FindBlockOrType(plc, u) is PlcOps.Found f && (f.IsType || f.Item.GetType().Name.EndsWith("DB", StringComparison.Ordinal))).ToList();
                next = types.Count == 0 ? new List<string>() : known.UsersOf(types).Where(all.Add).ToList();
            }
            foreach (var user in all)
                if (SafetyBlock(plc, user))
                    throw new UserError("Nothing was changed: the safety block '" + user + "' uses " + (names.Count == 1 ? "the constant " + list : "one of the constants " + list) +
                                        ". A constant's value is compiled into the safety program, and the bridge never " + what + " one of those: that needs the safety password and a new " +
                                        "acceptance. Ask the user to make this change in TIA Portal.");
            foreach (var unread in known.NotRead.Select(f => f.Split(new[] { ": " }, 2, StringSplitOptions.None)[0]))
                if (SafetyBlock(plc, unread) && Safety.RoleOf(plc, unread)?.StartsWith("F-OB of ", StringComparison.Ordinal) != true)
                    throw new UserError("Nothing was changed: the safety block '" + unread + "' cannot be read, so it may use " + list + ", and the bridge never " + what +
                                        " a constant of the safety program. Ask the user to make this change in TIA Portal.");
            return said + (known.UsedBy.Count == 0 ? "; no known uses" : "; used by " + PlcOps.FirstTen(known.UsedBy)) +
                   (known.NotRead.Count == 0 ? "" : ", could not look everywhere: " + string.Join("; ", XrefIndex.NotIndexed(known.NotRead)));
        }

        static bool SafetyBlock(PlcRef plc, string name) => PlcOps.FindBlockOrType(plc, name) is PlcOps.Found found && Safety.Why(plc, found.Item) != null;
    }
}
