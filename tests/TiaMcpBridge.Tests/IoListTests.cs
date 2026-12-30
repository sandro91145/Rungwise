#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The I/O list for Excel (backlog item 53): which lines there are, and that Excel keeps every text a text.</summary>
    public class IoListTests : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        public IoListTests() => Directory.CreateDirectory(dir);
        public void Dispose() { try { Directory.Delete(dir, true); } catch { } }

        static SignalTag Tag(string name, string type, string address, string comment = null) => new SignalTag { Name = name, Type = type, Address = address, Comment = comment, Table = "Io" };
        static SignalRange Range(string device, char area, int start, int bytes) => new SignalRange { Device = device, Slot = "2", Item = "Module", Module = "slot 2, Module", Plc = "PLC_1", Area = area, Start = start, Bytes = bytes };
        static IoList List(SignalRange[] ranges, SignalTag[] tags, List<Usage> uses = null, bool whole = true, int notRead = 0) =>
            IoList.Of("PLC_1", Signals.Rows(ranges, _ => tags, (_, type) => type == "Int" ? 2 : 0), whole ? tags.ToList() : null, uses ?? new List<Usage>(), notRead);

        [Fact]
        public void Channels_without_a_tag_and_tags_without_a_module_have_their_own_line()
        {
            var list = List(new[] { Range("ST_1", 'I', 0, 1), Range("ST_2", 'I', 100, 64) }, new[] { Tag("Start", "Bool", "%I0.0"), Tag("Lost", "Bool", "%Q9.1") });
            Assert.Equal(new[] { "ST_1 %I0.0 Start" }.Concat(Enumerable.Range(1, 7).Select(i => "ST_1 %I0." + i + " ")).Concat(new[] { "ST_2 %I100…163 ", " %Q9.1 Lost" }), list.Rows.Select(r => r.Station + " " + r.Address + " " + r.Tag));
            Assert.Equal(new[] { "", "no tag", "no tag", "no module at this address" }, new[] { 0, 1, 8, 9 }.Select(i => list.Rows[i].Remark));
            Assert.Equal((2, 8, 1, 2), (list.Tags, list.FreeLines, list.TagsWithoutModule, list.Stations));
        }

        [Fact]
        public void A_list_of_one_station_says_nothing_about_tags_elsewhere()
        {
            var list = List(new[] { Range("ST_1", 'I', 0, 1) }, new[] { Tag("Elsewhere", "Bool", "%I50.0") }, whole: false);
            Assert.Equal(0, list.TagsWithoutModule);
            Assert.DoesNotContain(list.Rows, r => r.Tag != null);
        }

        [Fact]
        public void Socket_and_pin_stand_at_the_channel_and_stay_empty_where_they_are_not_known()
        {
            var known = Range("ST_1", 'I', 0, 1);
            known.Sockets = Enumerable.Range(0, 8).ToDictionary(i => "%I0." + i, i => ("X" + (i / 2 + 1), i % 2 == 0 ? "4" : "2"));
            var list = List(new[] { known, Range("ST_2", 'I', 4, 2) }, new[] { Tag("Door", "Bool", "%I0.3"), Tag("Level", "Int", "%IW4") });
            var door = list.Rows.Single(r => r.Tag == "Door");
            Assert.Equal(("X2", "2"), (door.Socket, door.Pin));
            Assert.Equal(8, list.Rows.Count(r => r.Station == "ST_1"));       // every channel, also of a byte without any tag
            var level = list.Rows.Single(r => r.Tag == "Level");
            Assert.True(string.IsNullOrEmpty(level.Socket) && string.IsNullOrEmpty(level.Pin));
            Assert.Equal(8, List(new[] { known }, new SignalTag[0]).Rows.Count);
        }

        [Fact]
        public void Only_channels_the_module_has_and_no_single_bits_of_a_safety_telegram()
        {
            var four = Range("ST_1", 'Q', 0, 1);
            four.Bits = 4;
            Assert.Equal(new[] { "%Q0.0", "%Q0.1", "%Q0.2", "%Q0.3" }, List(new[] { four }, new[] { Tag("Lamp", "Bool", "%Q0.1") }).Rows.Select(r => r.Address));
            var safe = Range("ST_2", 'I', 10, 3);
            safe.FailSafe = true;
            Assert.Equal(new[] { "%I10.0", "%I10.1…7", "%I11…12" }, List(new[] { safe }, new[] { Tag("Released", "Bool", "%I10.0") }).Rows.Select(r => r.Address));
            // with known sockets: those one by one, the bytes around them together
            safe.Sockets = new Dictionary<string, (string, string)> { ["%I11.0"] = ("X1", "4"), ["%I11.1"] = ("X1", "2") };
            Assert.Equal(new[] { "%I10", "%I11.0", "%I11.1", "%I11.2…7", "%I12" }, List(new[] { safe }, new SignalTag[0]).Rows.Select(r => r.Address));
        }

        [Fact]
        public void Areas_of_one_module_that_follow_each_other_are_one_and_a_tag_over_them_is_listed_once()
        {
            var parts = new[] { Range("Panel", 'Q', 20, 4), Range("Panel", 'Q', 24, 4), Range("Panel", 'Q', 40, 1), Range("Other", 'Q', 28, 4) };
            foreach (var p in parts) p.Bits = p.Bytes * 8;
            var joined = IoList.Join(parts.ToList());
            Assert.Equal(new[] { "Panel %Q20…27", "Panel %Q40", "Other %Q28…31" }, joined.Select(r => r.Device + " " + r.Text));
            var list = List(joined.ToArray(), new[] { Tag("Level", "Int", "%QW23") });
            var level = Assert.Single(list.Rows, r => r.Tag == "Level");
            Assert.Equal(("%Q23…24", ""), (level.Covers, level.Remark));
        }

        [Fact]
        public void The_use_is_named_and_blocks_that_were_not_read_are_said_in_the_file()
        {
            var uses = new List<Usage> { new Usage { Operand = "\"Start\"", Block = "Main", BlockType = "OB", Access = "Read", Network = 3 } };
            var list = List(new[] { Range("ST_1", 'I', 0, 1) }, new[] { Tag("Start", "Bool", "%I0.0"), Tag("Spare", "Bool", "%I0.1") }, uses, notRead: 2);
            Assert.Equal("yes", list.Rows[0].Used);
            Assert.StartsWith("Main, ", list.Rows[0].Where);
            Assert.Equal("no use found (2 blocks not read)", list.Rows[1].Used);
        }

        [Theory]
        [InlineData("=1+1", "'=1+1")]
        [InlineData("-KF1", "'-KF1")]
        [InlineData("+24V", "'+24V")]
        [InlineData("@SUM(A1)", "'@SUM(A1)")]
        [InlineData("\t=1+1", "'=1+1")]
        [InlineData("=HYPERLINK(\"x\";\"y\")", "\"'=HYPERLINK(\"\"x\"\";\"\"y\"\")\"")]
        [InlineData("2.1", "'2.1")]                 // 2 January
        [InlineData("010", "'010")]
        [InlineData("1E5", "'1E5")]
        [InlineData("4", "4")]
        [InlineData("%I4.0", "%I4.0")]
        [InlineData("Tür; zu\r\nund auf", "\"Tür; zu und auf\"")]
        [InlineData("Say \"no\"", "\"Say \"\"no\"\"\"")]
        [InlineData(null, "")]
        public void Excel_keeps_a_text_a_text(string value, string cell) => Assert.Equal(cell, IoList.Cell(value, ';'));

        [Fact]
        public void The_file_has_the_mark_for_umlauts_and_one_separator_in_every_line()
        {
            var file = Path.Combine(dir, "a.csv");
            List(new[] { Range("ST_1", 'I', 0, 1) }, new[] { Tag("Tür_zu", "Bool", "%I0.0", "Schutztür geschlossen, größer") }).Save(IoList.CheckPath(file, false), false);
            var bytes = File.ReadAllBytes(file);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3));
            Assert.NotEqual(0xEF, bytes[3]);
            var lines = File.ReadAllLines(file, Encoding.UTF8);
            Assert.Equal(9, lines.Length);
            Assert.Contains("\"Schutztür geschlossen, größer\"", lines[1]);
            Assert.All(lines.Skip(2), l => Assert.Equal(IoList.Heads.Length, l.Split(IoList.Separator).Length));
        }

        [Fact]
        public void A_file_that_is_there_is_replaced_only_when_told()
        {
            var file = Path.Combine(dir, "a.csv");
            File.WriteAllText(file, "mine");
            Assert.Contains("exists already", Assert.Throws<UserError>(() => IoList.CheckPath(file, false)).Message);
            var list = List(new[] { Range("ST_1", 'I', 0, 1) }, new SignalTag[0]);
            Assert.Throws<UserError>(() => list.Save(file, false));      // it came in between
            Assert.Equal("mine", File.ReadAllText(file));
            list.Save(IoList.CheckPath(file, true), true);
            Assert.Contains("ST_1", File.ReadAllText(file));
        }

        [Fact]
        public void Only_a_csv_in_a_folder_that_is_there()
        {
            Assert.Contains("full path", Assert.Throws<UserError>(() => IoList.CheckPath("list.csv", false)).Message);
            Assert.Contains("full path", Assert.Throws<UserError>(() => IoList.CheckPath("\\\\?\\C:\\list.csv", false)).Message);
            Assert.Contains("end with .csv", Assert.Throws<UserError>(() => IoList.CheckPath(Path.Combine(dir, "a.exe"), true)).Message);
            Assert.Contains("no folder", Assert.Throws<UserError>(() => IoList.CheckPath(Path.Combine(dir, "none", "a.csv"), false)).Message);
            Assert.Equal("IO list PLC_1 A_B.csv", IoList.FileName("PLC_1", "A/B"));
        }
    }
}
