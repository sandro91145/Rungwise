using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Viewer
{
    /// <summary>The inputs or outputs of one module, in whole bytes. Plc: whose they are; null when TIA Portal does not name one.</summary>
    internal sealed class SignalRange
    {
        public string Module, Plc;
        /// <summary>The station, and the module's own name; only where several stations are read together.</summary>
        public string Device, Item;
        /// <summary>For the names of hardware identifiers ("station~module~part"): what the station can be called, and the module with what is built into it.</summary>
        public List<string> Stations = new List<string>(), Names = new List<string>();
        public char Area;              // 'I' or 'Q'
        public int Start, Bytes;
        /// <summary>As TIA Portal gives it: a module with four channels has 4 of its 8 bits. 0: not known.</summary>
        public int Bits;
        /// <summary>A fail-safe module: beside its signals it exchanges PROFIsafe bytes, which never have a tag.</summary>
        public bool FailSafe;
        /// <summary>For the I/O list: slot and order number, the socket all of it belongs to (an IO-Link port), and socket and pin of single bits. Null when not known.</summary>
        public string Slot, Order, Socket;
        public Dictionary<string, (string socket, string pin)> Sockets;
        public long From => Start * 8L;
        public long To => From + Bytes * 8L;
        public string Text => Signals.Bytes(Area, Start, Bytes);
    }

    internal sealed class SignalTag
    {
        public string Name, Type, Address, Comment, Table;
        /// <summary>The tag in TIA Portal, to read its comment only when it is shown.</summary>
        internal object Item;
    }

    /// <summary>One line of the window: a tag on the addresses of a module, or a stretch of them without a tag.</summary>
    internal sealed class SignalRow
    {
        public string Module, Plc, Address, Note;
        public SignalTag Tag;
        /// <summary>Where it is used; null until the cross-reference index was read.</summary>
        public List<Usage> Uses;
        internal char Area;
        internal long From, To;
        /// <summary>A tag that starts before this module and may or may not reach it.</summary>
        public bool Unsure;
        /// <summary>The addresses it was found on.</summary>
        internal SignalRange Range;
    }

    /// <summary>
    /// From the addresses of a device to its tags and their uses (backlog item 44). Tags are matched by the bits they take, not by the text of their address:
    /// a word over two inputs, a bit in a word and a PLC data type over a whole telegram all lie on the module.
    /// </summary>
    internal static class Signals
    {
        internal const string FailSafeFree = "fail-safe module: its PROFIsafe bytes are here too, and need no tag";
        internal const long MaxStructure = 1440 * 8;      // bits: what one PROFINET frame carries
        static readonly Regex Parts = new Regex(@"^%P?(?<area>[IQ])(?<size>[BWD]?)(?<byte>\d{1,7})(\.(?<bit>[0-7]))?$", RegexOptions.Compiled);

        internal static string Bytes(char area, long start, long bytes) => "%" + area + start + (bytes > 1 ? "…" + (start + bytes - 1) : "");

        /// <summary>Where an address starts, in bits, and how many it names itself (0: a bit address, its data type says more). Null: no input or output.</summary>
        internal static (char area, long from, int bits)? At(string address)
        {
            var text = (address ?? "").Replace(" ", "");
            if (text.EndsWith(":P", StringComparison.OrdinalIgnoreCase)) text = text.Substring(0, text.Length - 2);
            var m = Parts.Match(CrossReference.AbsoluteAddress(text) ?? "");
            if (!m.Success) return null;
            var size = m.Groups["size"].Value;
            return (m.Groups["area"].Value[0], long.Parse(m.Groups["byte"].Value) * 8 + (m.Groups["bit"].Success ? int.Parse(m.Groups["bit"].Value) : 0),
                    size == "B" ? 8 : size == "W" ? 16 : size == "D" ? 32 : 0);
        }

        /// <summary>The rows of all ranges, each with the tags of its own PLC only.</summary>
        /// <param name="sizeOf">Bytes of a data type at a PLC, -1 when not known. Asked only for a tag that starts before a module and could reach it, or inside it: a PLC data type costs an export.</param>
        internal static List<SignalRow> Rows(IEnumerable<SignalRange> ranges, Func<string, IEnumerable<SignalTag>> tagsOf, Func<string, string, int> sizeOf)
        {
            var rows = new List<SignalRow>();
            var known = new Dictionary<string, List<(SignalTag tag, char area, long from, int bits)>>(StringComparer.Ordinal);
            foreach (var range in ranges)
            {
                SignalRow Row(long from, long to, string address) => new SignalRow { Module = range.Module, Plc = range.Plc, Address = address, Area = range.Area, From = from, To = to, Range = range };
                if (range.Plc == null) { var open = Row(range.From, range.To, range.Text); open.Note = "TIA Portal names no PLC for this address"; rows.Add(open); continue; }
                if (!known.TryGetValue(range.Plc, out var tags))
                    known[range.Plc] = tags = tagsOf(range.Plc).Select(t => (t, at: At(t.Address))).Where(t => t.at != null).Select(t => (t.t, t.at.Value.area, t.at.Value.from, t.at.Value.bits)).ToList();
                var taken = new bool[range.To - range.From];
                var here = new List<SignalRow>();
                SignalRow before = null;
                foreach (var (tag, area, from, own) in tags)
                {
                    if (area != range.Area || from >= range.To || from + MaxStructure <= range.From) continue;
                    long bits = own;
                    if (own == 0)
                    {
                        var bytes = string.IsNullOrEmpty(tag.Type) || tag.Type.Equals("Bool", StringComparison.OrdinalIgnoreCase) ? 0 : sizeOf(range.Plc, tag.Type);
                        bits = bytes < 0 ? -1 : bytes == 0 ? 1 : bytes * 8L;
                    }
                    var row = Row(from, bits < 0 ? range.To : from + bits, tag.Address);
                    row.Tag = tag;
                    if (bits < 0 && from < range.From)      // only the nearest one can be meant
                    {
                        if (before != null && before.From >= from) continue;
                        row.Unsure = true;
                        row.Note = "starts before this module; the size of " + tag.Type + " is not known, so it may reach it";
                        before = row;
                        continue;
                    }
                    if (row.To <= range.From) continue;
                    if (bits < 0) row.Note = "the size of " + tag.Type + " is not known: it may end earlier or later";
                    else if (from < range.From || row.To > range.To) row.Note = "reaches beyond this module";
                    for (var i = Math.Max(from, range.From); i < Math.Min(row.To, range.To); i++) taken[i - range.From] = true;
                    here.Add(row);
                }
                if (before != null) here.Add(before);
                here.AddRange(Free(range, taken).Select(f => Row(f.from, f.to, f.text)).Select(r => { if (range.FailSafe) r.Note = FailSafeFree; return r; }));
                rows.AddRange(here.OrderBy(r => r.From).ThenByDescending(r => r.To));
            }
            return rows;
        }

        /// <summary>Only what lies on these single bits ("%I100.3"); a stretch without a tag is cut down to them.</summary>
        internal static List<SignalRow> OnBits(List<SignalRow> rows, List<string> addresses)
        {
            var bits = addresses.Select(a => (text: a, at: At(a))).Where(a => a.at != null).ToList();
            bool On(SignalRow r, (char area, long from, int bits)? at) => r.Area == at.Value.area && r.From <= at.Value.from && at.Value.from < r.To;
            var found = new List<SignalRow>();
            foreach (var row in rows)
            {
                var on = bits.Where(b => On(row, b.at)).ToList();
                if (row.Tag != null) { if (on.Count > 0) found.Add(row); }
                else found.AddRange(on.Select(b => new SignalRow { Module = row.Module, Plc = row.Plc, Note = row.Note, Area = row.Area, Address = b.text, From = b.at.Value.from, To = b.at.Value.from + 1 }));
            }
            return found.OrderBy(r => r.Plc, StringComparer.Ordinal).ThenBy(r => r.From).ToList();
        }

        /// <summary>What no tag lies on: whole bytes together, single bits by their byte.</summary>
        static IEnumerable<(long from, long to, string text)> Free(SignalRange range, bool[] taken)
        {
            bool Whole(int b) => b < range.Bytes && Enumerable.Range(b * 8, 8).All(i => !taken[i]);
            for (var b = 0; b < range.Bytes; b++)
            {
                if (Whole(b))
                {
                    var end = b;
                    while (Whole(end + 1)) end++;
                    yield return (range.From + b * 8, range.From + (end + 1) * 8, Bytes(range.Area, range.Start + b, end - b + 1));
                    b = end;
                    continue;
                }
                for (var bit = 0; bit < 8; bit++)
                {
                    if (taken[b * 8 + bit]) continue;
                    var end = bit;
                    while (end < 7 && !taken[b * 8 + end + 1]) end++;
                    yield return (range.From + b * 8 + bit, range.From + b * 8 + end + 1, "%" + range.Area + (range.Start + b) + "." + bit + (end > bit ? "…" + end : ""));
                    bit = end;
                }
            }
        }

        /// <summary>
        /// The uses of each row among those of one PLC: of the tag and its members or slices, and of an address written without a tag that shares bits with it.
        /// Declarations are left out: a tag table is no use.
        /// </summary>
        internal static Dictionary<SignalRow, List<Usage>> UsesOf(IEnumerable<SignalRow> rows, string plc, IEnumerable<Usage> usages)
        {
            var mine = rows.Where(r => r.Plc == plc).ToList();
            var found = mine.ToDictionary(r => r, r => new List<Usage>());
            var byName = mine.Where(r => r.Tag != null).ToLookup(r => r.Tag.Name, StringComparer.OrdinalIgnoreCase);
            foreach (var use in usages)
            {
                var operand = (use.Operand ?? "").Trim();
                if (operand.Length < 2 || use.BlockType == "PlcTagTable" || use.Access == "Declaration") continue;
                if (operand[0] == '"')
                {
                    var end = operand.IndexOf('"', 1);
                    if (end > 1) foreach (var row in byName[operand.Substring(1, end - 1)]) found[row].Add(use);
                }
                else if (operand[0] == '%' && At(operand) is var at && at != null)
                    foreach (var row in mine.Where(r => !r.Unsure && r.Area == at.Value.area && r.From < at.Value.from + Math.Max(1, at.Value.bits) && at.Value.from < r.To)) found[row].Add(use);
            }
            foreach (var list in found.Values)
            {
                var order = list.OrderBy(u => u.Block, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.Network).ThenBy(u => u.Line).ToList();
                list.Clear();
                list.AddRange(order);
            }
            return found;
        }

        internal enum Only { All, NoTag, NoUse }

        /// <summary>Whether a row belongs to what was typed and chosen. "No use found" only once the uses were read: before that nobody knows.</summary>
        internal static bool Fits(SignalRow row, string text, Only only)
        {
            if (only == Only.NoTag && row.Tag != null || only == Only.NoUse && (row.Tag == null || row.Uses == null || row.Uses.Count > 0)) return false;
            bool Has(string s) => s != null && s.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            text = (text ?? "").Trim();
            return text.Length == 0 || Has(row.Address) || Has(row.Module) || Has(row.Tag?.Name) || Has(row.Tag?.Type) || Has(row.Tag?.Comment) || (row.Uses != null && row.Uses.Any(u => Has(u.Block)));
        }

        /// <summary>"Main, network 3 (read) and 2 more".</summary>
        internal static string UsedIn(SignalRow row, bool failed) =>
            row.Plc == null ? "" : row.Uses == null ? (failed ? "not read" : "reading...") : row.Uses.Count == 0 ? "no use found"
            : row.Uses[0].Block + ", " + row.Uses[0].Where + (row.Uses.Count > 1 ? " and " + (row.Uses.Count - 1) + " more" : "");
    }
}
