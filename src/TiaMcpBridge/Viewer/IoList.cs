using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Viewer
{
    /// <summary>
    /// The inputs and outputs of a PLC or of one station as a table for Excel (backlog item 53): address, tag, station, module, socket and use. By bits, as in <see cref="Signals"/>.
    /// A channel without a tag and a tag without a channel have their own line; a socket that is not known stays empty.
    /// </summary>
    internal sealed class IoList
    {
        internal const string NoTag = "no tag", NoModule = "no module at this address", NoUse = "no use found";

        internal sealed class Row
        {
            public string Station, Slot, Module, Order, Socket, Pin, Address, Covers, Tag, Type, Comment, Table, Used, Where, Remark;
        }

        public readonly List<Row> Rows = new List<Row>();
        public int Tags, FreeLines, TagsWithoutModule, Stations;

        /// <param name="rows">From <see cref="Signals.Rows"/>, in the order of the stations; each knows its range.</param>
        /// <param name="tags">All input and output tags of the PLC, when the list is for the whole PLC; else null: a tag on another station is not "without a module".</param>
        /// <param name="notRead">How many blocks could not be read: then "no use found" says so, because the file is read without the bridge beside it.</param>
        internal static IoList Of(string plc, List<SignalRow> rows, List<SignalTag> tags, List<Usage> usages, int notRead)
        {
            var list = new IoList();
            var lines = rows.SelectMany(r => r.Tag != null || r.Plc == null ? new[] { r } : Single(r)).ToList();
            var on = new HashSet<SignalTag>(rows.Where(r => r.Tag != null).Select(r => r.Tag));
            var without = (tags ?? new List<SignalTag>()).Where(t => !on.Contains(t)).Select(t => (tag: t, at: Signals.At(t.Address))).Where(t => t.at != null).OrderBy(t => t.at.Value.area).ThenBy(t => t.at.Value.from)
                .Select(t => new SignalRow { Plc = plc, Tag = t.tag, Address = t.tag.Address, Area = t.at.Value.area, From = t.at.Value.from, To = t.at.Value.from + Math.Max(1, t.at.Value.bits), Note = NoModule }).ToList();
            lines.AddRange(without);
            var uses = Signals.UsesOf(lines, plc, usages);
            foreach (var r in lines)
            {
                var use = uses.TryGetValue(r, out var u) ? u : new List<Usage>();
                var sockets = r.Range?.Sockets == null ? new List<(string socket, string pin)>()
                    : Enumerable.Range(0, (int)Math.Min(r.To - r.From, 64)).Select(i => Bit(r.Area, r.From + i)).Where(a => r.Range.Sockets.ContainsKey(a)).Select(a => r.Range.Sockets[a]).ToList();
                var remarks = new List<string>();
                if (r.Tag == null && r.Plc != null) remarks.Add(r.Note == null ? NoTag : NoTag + "; " + r.Note);
                else if (r.Note != null) remarks.Add(r.Note);
                list.Rows.Add(new Row
                {
                    Station = r.Range?.Device, Slot = r.Range?.Slot, Module = r.Range?.Item, Order = r.Range?.Order,
                    Socket = r.Range?.Socket ?? string.Join(", ", sockets.Select(s => s.socket).Where(s => !string.IsNullOrEmpty(s)).Distinct()), Pin = sockets.Count == 1 && r.To - r.From == 1 ? sockets[0].pin : null,
                    Address = r.Address, Covers = r.Tag != null && r.To - r.From >= 8 && r.From % 8 == 0 && r.To % 8 == 0 && r.Range != null && r.Note?.Contains("not known") != true ? Signals.Bytes(r.Area, r.From / 8, (r.To - r.From) / 8) : null, Tag = r.Tag?.Name, Type = r.Tag?.Type, Comment = r.Tag?.Comment, Table = r.Tag?.Table,
                    Used = r.Plc == null ? null : use.Count > 0 ? "yes" : NoUse + (notRead > 0 ? " (" + notRead + (notRead == 1 ? " block" : " blocks") + " not read)" : ""),
                    Where = string.Join("; ", use.Select(x => x.Block + ", " + x.Where).Distinct().Take(3)) + (use.Select(x => x.Block + ", " + x.Where).Distinct().Count() is int n && n > 3 ? " and " + (n - 3) + " more" : ""),
                    Remark = string.Join("; ", remarks),
                });
            }
            list.Tags = lines.Where(r => r.Tag != null).Select(r => r.Tag).Distinct().Count();
            list.FreeLines = lines.Count(r => r.Tag == null && r.Plc != null);
            list.TagsWithoutModule = without.Count;
            list.Stations = list.Rows.Select(r => r.Station).Where(s => s != null).Distinct().Count();
            return list;
        }

        internal static string Bit(char area, long bit) => "%" + area + bit / 8 + "." + bit % 8;

        /// <summary>Address areas of one module that follow each other are one: a key panel has several, and a tag over them all would be listed once for each.</summary>
        internal static List<SignalRange> Join(List<SignalRange> ranges)
        {
            var joined = new List<SignalRange>();
            foreach (var module in ranges.GroupBy(r => (r.Device, r.Slot, r.Module, r.Plc, r.Area, r.FailSafe, r.Socket)))
                foreach (var r in module.OrderBy(r => r.Start))
                {
                    var last = joined.LastOrDefault();
                    if (last != null && module.Contains(last) && last.Start + last.Bytes == r.Start && last.Bits == last.Bytes * 8) { last.Bytes += r.Bytes; last.Bits += r.Bits > 0 ? r.Bits : r.Bytes * 8; }
                    else joined.Add(r);
                }
            return joined.OrderBy(j => ranges.FindIndex(r => r.Device == j.Device && r.Module == j.Module)).ToList();
        }

        /// <summary>
        /// A stretch without a tag: one line for each channel where the bits are channels (the socket is known, or a standard module of which a part has tags or that has less than a whole byte);
        /// else as long as it goes. A telegram, the PROFIsafe bytes and the process data of an IO-Link device are no channels.
        /// </summary>
        static IEnumerable<SignalRow> Single(SignalRow free)
        {
            SignalRow Part(long from, long to, string address) => new SignalRow { Module = free.Module, Plc = free.Plc, Note = free.Note, Range = free.Range, Area = free.Area, From = from, To = to, Address = address };
            var range = free.Range;
            var partly = range != null && range.Bits > 0 && range.Bits % 8 != 0;
            var end = partly ? Math.Min(free.To, range.From + range.Bits) : free.To;
            var channels = range != null && range.Sockets == null && range.Socket == null && !range.FailSafe && (partly || free.From % 8 != 0 || free.To % 8 != 0);
            var start = free.From;
            for (var bit = free.From; bit <= end; bit++)
            {
                var one = bit < end && (channels || range?.Sockets != null && range.Sockets.ContainsKey(Bit(free.Area, bit)));
                if (!one && bit < end) continue;
                foreach (var (from, to) in Pieces(start, bit)) yield return Part(from, to, Stretch(free.Area, from, to));
                if (one) yield return Part(bit, bit + 1, Bit(free.Area, bit));
                start = bit + 1;
            }
        }

        /// <summary>Whole bytes together, the rest by its byte.</summary>
        static IEnumerable<(long from, long to)> Pieces(long from, long to)
        {
            while (from < to)
            {
                var next = from % 8 == 0 && to - from >= 8 ? to - to % 8 : Math.Min(to, (from / 8 + 1) * 8);
                yield return (from, next);
                from = next;
            }
        }

        static string Stretch(char area, long from, long to) =>
            from % 8 == 0 && to % 8 == 0 ? Signals.Bytes(area, from / 8, (to - from) / 8) : Bit(area, from) + (to - from > 1 ? "…" + (to - 1) % 8 : "");

        // ---------------------------------------------------------------- the file

        internal static readonly string[] Heads = { "Station", "Slot", "Module", "Order number", "Socket", "Pin", "Address", "Covers", "Tag", "Data type", "Comment", "Tag table", "Used in the program", "Where", "Remark" };

        /// <summary>What Excel on this PC splits a CSV file at: its list separator, a semicolon in most of Europe.</summary>
        internal static char Separator => CultureInfo.CurrentCulture.TextInfo.ListSeparator is string s && s.Length == 1 && (s[0] == ',' || s[0] == ';') ? s[0] : ';';

        internal string Csv(char separator)
        {
            var text = new StringBuilder();
            void Line(IEnumerable<string> cells) => text.Append(string.Join(separator.ToString(), cells.Select(c => Cell(c, separator)))).Append("\r\n");
            Line(Heads);
            foreach (var r in Rows) Line(new[] { r.Station, r.Slot, r.Module, r.Order, r.Socket, r.Pin, r.Address, r.Covers, r.Tag, r.Type, r.Comment, r.Table, r.Used, r.Where, r.Remark });
            return text.ToString();
        }

        // 2.1, 010, 3-4, 1E5: Excel makes a date or another number of them
        static readonly Regex LooksLikeNumber = new Regex(@"^(?=.*\d)[\d.,:/\-+\sEe]*$", RegexOptions.Compiled);
        static readonly Regex PlainNumber = new Regex(@"^(0|[1-9]\d{0,8})$", RegexOptions.Compiled);

        /// <summary>
        /// One cell. Excel runs a text that starts with = + - @ as a formula (names such as -KF1 or =A1+B2 are common in plants) and makes dates of others: an apostrophe before it keeps it a text.
        /// </summary>
        /// <param name="blanks">Keep several blanks in a row: in a program they can belong to a text constant.</param>
        internal static string Cell(string value, char separator, bool blanks = false)
        {
            var text = Regex.Replace(value ?? "", blanks ? @"[\r\n\t\x00-\x1f]+" : @"[\s\x00-\x1f]+", " ").Trim();
            if (text.Length == 0) return "";
            if ("=+-@".IndexOf(text[0]) >= 0 || "＝＋－＠".IndexOf(text[0]) >= 0 || LooksLikeNumber.IsMatch(text) && !PlainNumber.IsMatch(text)) text = "'" + text;
            return text.IndexOf(separator) >= 0 || text.IndexOfAny(new[] { '"', ',', ';' }) >= 0 ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }

        internal static string FileName(string plc, string station) => Regex.Replace("IO list " + plc + (station == null ? "" : " " + station), "[\\x00-\\x1f<>:\"/\\\\|?*]+", "_").TrimEnd(' ', '.') + ".csv";

        /// <summary>Said before anything is read: that takes a minute in a big project.</summary>
        internal static string CheckPath(string file, bool overwrite, params string[] kinds)
        {
            if (kinds.Length == 0) kinds = new[] { ".csv" };
            file = (file ?? "").Trim().Trim('"');
            string full;
            try
            {
                // where the tests also run a full path starts with /; on Windows that would be the root of whatever drive is current
                if (!Regex.IsMatch(file, @"^([A-Za-z]:[\\/]|\\\\[^\\/?.])") && !(Path.DirectorySeparatorChar == '/' && file.StartsWith("/", StringComparison.Ordinal))) throw new ArgumentException();
                full = Path.GetFullPath(file);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException || e is PathTooLongException) { throw new UserError("'file' must be the full path of the file to write, for example C:\\Lists\\Line1" + kinds[0] + "."); }
            if (!kinds.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase)) throw new UserError("'file' must end with " + string.Join(" or ", kinds) + ".");
            if (!Directory.Exists(Path.GetDirectoryName(full))) throw new UserError("There is no folder " + Path.GetDirectoryName(full) + ". Make it first, or name another one.");
            if (!overwrite && File.Exists(full)) throw new UserError(full + " exists already and was not changed. Name another file, or replace it (overwrite=true) when the user wants that.");
            return full;
        }

        /// <summary>UTF-8 with its mark at the start, or Excel shows umlauts as two signs. A file that is there is replaced only when that was asked for.</summary>
        internal void Save(string file, bool overwrite) => SaveText(file, Csv(Separator), overwrite);

        internal static void SaveText(string file, string text, bool overwrite)
        {
            var bytes = new UTF8Encoding(true).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(text)).ToArray();
            try { using (var stream = new FileStream(file, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.Write(bytes, 0, bytes.Length); }
            catch (UnauthorizedAccessException) { throw new UserError(file + " could not be written: Windows does not allow it there, or the file is write-protected."); }
            catch (IOException e) { throw new UserError(file + " could not be written. If it is open in Excel, close it there first (" + Offline.PlainWords.Why(e) + ")."); }
        }

        /// <summary>The numbers in words, for the answer and the app.</summary>
        internal string Said => Rows.Count + " lines: " + Tags + " tags, " + FreeLines + " channels or stretches without a tag, " + TagsWithoutModule + " tags without a module; " + Stations + (Stations == 1 ? " station" : " stations");
    }
}
