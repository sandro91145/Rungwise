#nullable disable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Siemens.Engineering.HW;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>From the addresses behind a port to tags and uses (backlog item 44): the matching by bits.</summary>
    public class SignalsTests
    {
        static SignalRange In(int start, int bytes, string plc = "PLC_1", char area = 'I') => new SignalRange { Module = "DI", Plc = plc, Area = area, Start = start, Bytes = bytes };
        static SignalTag Tag(string name, string type, string address) => new SignalTag { Name = name, Type = type, Address = address };
        static int Size(string type) => type == "Int" || type == "Word" ? 2 : type == "Real" ? 4 : type == "\"Telegram\"" ? 24 : type == "Byte" ? 1 : -1;
        static List<SignalRow> Rows(SignalRange range, params SignalTag[] tags) => Signals.Rows(new[] { range }, _ => tags, (_, type) => Size(type));
        static string[] Said(List<SignalRow> rows) => rows.Select(r => r.Address + " " + (r.Tag?.Name ?? "-") + (r.Note == null ? "" : " !")).ToArray();

        [Fact]
        public void Free_bits_and_bytes_are_rows_of_their_own() =>
            Assert.Equal(new[] { "%I0.0 Start", "%I0.1…4 -", "%I0.5 Stop", "%I0.6…7 -", "%I1…3 -" }, Said(Rows(In(0, 4), Tag("Start", "Bool", "%I0.0"), Tag("Stop", "Bool", "%I0.5"), Tag("Out", "Bool", "%Q0.1"), Tag("Memory", "Bool", "%M0.1"), Tag("Next", "Bool", "%I4.0"))));

        [Fact]
        public void Free_bytes_of_a_fail_safe_module_are_no_forgotten_tags()
        {
            var range = In(200, 7);
            range.FailSafe = true;
            var rows = Rows(range, Tag("Released", "Bool", "%I200.0"));
            Assert.Null(rows[0].Note);
            Assert.All(rows.Skip(1), r => Assert.Contains("PROFIsafe", r.Note));
        }

        [Fact]
        public void A_bit_in_a_word_is_listed_beside_the_word() =>
            Assert.Equal(new[] { "%IW10 Status", "%I10.3 Fault" }, Said(Rows(In(10, 2), Tag("Fault", "Bool", "%I10.3"), Tag("Status", "Word", "%IW10"))));

        [Fact]
        public void A_tag_that_starts_before_the_module_or_ends_behind_it_lies_on_it_too()
        {
            Assert.Equal(new[] { "%IW9 Before !", "%IW11 Behind !" }, Said(Rows(In(10, 2), Tag("Before", "Int", "%IW9"), Tag("Behind", "Int", "%IW11"), Tag("Far", "Int", "%IW8"))));
            Assert.Equal(new[] { "%I8.0 Telegram !" }, Said(Rows(In(10, 2), Tag("Telegram", "\"Telegram\"", "%I8.0"))));
        }

        [Fact]
        public void A_type_of_unknown_size_is_marked_and_only_the_nearest_one_before_can_be_meant()
        {
            var rows = Rows(In(10, 2), Tag("Far", "\"Unknown\"", "%I2.0"), Tag("Near", "\"Unknown\"", "%I8.0"));
            Assert.Equal(new[] { "%I8.0 Near !", "%I10…11 -" }, Said(rows));
            Assert.True(rows[0].Unsure);
            var inside = Assert.Single(Rows(In(10, 2), Tag("Here", "\"Unknown\"", "%I10.0")));
            Assert.False(inside.Unsure);
            Assert.Contains("is not known", inside.Note);
        }

        [Theory]
        [InlineData("E 0.1", 'I', 1, 0)]
        [InlineData("%IW64:P", 'I', 512, 16)]
        [InlineData("PAW 4", 'Q', 32, 16)]
        [InlineData("%QB2", 'Q', 16, 8)]
        public void Addresses_are_read_in_both_languages(string text, char area, int from, int bits) => Assert.Equal((area, (long)from, bits), Signals.At(text));

        [Theory]
        [InlineData("%M0.0")]
        [InlineData("%DB1.DBX0.0")]
        [InlineData("Start")]
        [InlineData("")]
        [InlineData(null)]
        public void What_is_no_input_or_output_is_no_address(string text) => Assert.Null(Signals.At(text));

        [Fact]
        public void Uses_are_found_by_tag_member_slice_and_plain_address_but_not_in_another_PLC_or_a_tag_table()
        {
            var rows = Signals.Rows(new[] { In(10, 4), In(10, 4, "PLC_2") }, plc => plc == "PLC_1" ? new[] { Tag("Status", "Word", "%IW10") } : new[] { Tag("Other", "Word", "%IW10") }, (_, t) => Size(t));
            Usage U(string operand, string block, string access = "R", string type = "FC") => new Usage { Operand = operand, Block = block, Access = access, BlockType = type, Network = 1 };
            var uses = Signals.UsesOf(rows, "PLC_1", new[]
            {
                U("\"status\"", "C"), U("\"Status\".%X3", "B"), U("\"Status\":P", "A"), U("%I10.3", "D"), U("%IW12", "E"), U("%QW10", "No"), U("\"Status2\"", "No"), U("#Status", "No"), U("\"Other\"", "No"),
                U("\"Status\"", "Tags", "Declaration", "PlcTagTable"), U("%", "No"), U("", "No"), U(null, "No"),
            });
            Assert.Equal(2, uses.Count);
            Assert.All(uses.Keys, r => Assert.Equal("PLC_1", r.Plc));
            Assert.Equal(new[] { "A", "B", "C", "D" }, uses.Single(r => r.Key.Tag?.Name == "Status").Value.Select(u => u.Block));
            Assert.Equal(new[] { "E" }, uses.Single(r => r.Key.Tag == null).Value.Select(u => u.Block));      // I/O reached by its address only
        }

        [Fact]
        public void An_address_without_a_PLC_asks_for_no_tags()
        {
            var row = Assert.Single(Signals.Rows(new[] { In(0, 2, null) }, _ => throw new InvalidOperationException(), (_, t) => 0));
            Assert.Contains("names no PLC", row.Note);
            Assert.Equal("", Signals.UsedIn(row, false));
        }

        [Fact]
        public void Not_used_is_said_only_once_the_uses_were_read()
        {
            var rows = Rows(In(0, 1), Tag("Start", "Bool", "%I0.0"), Tag("Rest", "Byte", "%IB0"));
            var start = rows.Single(r => r.Tag?.Name == "Start");
            Assert.False(Signals.Fits(start, "", Signals.Only.NoUse));
            Assert.Equal("reading...", Signals.UsedIn(start, false));
            Assert.Equal("not read", Signals.UsedIn(start, true));
            start.Uses = new List<Usage>();
            Assert.True(Signals.Fits(start, "sta", Signals.Only.NoUse));
            Assert.False(Signals.Fits(start, "", Signals.Only.NoTag));
            Assert.Equal("no use found", Signals.UsedIn(start, false));
            start.Uses = new List<Usage> { new Usage { Block = "Main", Network = 3 }, new Usage { Block = "Pump", Network = 1 } };
            Assert.Equal("Main, network 3 and 1 more", Signals.UsedIn(start, false));
            Assert.True(Signals.Fits(start, "pump", Signals.Only.All));
            Assert.False(Signals.Fits(start, "valve", Signals.Only.All));
        }
    }

    /// <summary>Tags, program and hardware that do not fit together (backlog item 46): each of the four kinds, and what must not be called wrong.</summary>
    public class AddressCheckTests
    {
        static SignalRange Module(string name, char area, int start, int bytes, string plc = "PLC_1", bool safe = false) =>
            new SignalRange { Device = "ET_1", Module = "slot 1, " + name, Item = name, Stations = { "ET_1" }, Names = { name, name + " part/1" }, Plc = plc, Area = area, Start = start, Bytes = bytes, FailSafe = safe };
        static SignalTag Tag(string name, string type, string address) => new SignalTag { Name = name, Type = type, Address = address };
        static Usage Use(string operand, string block = "Conveyor", string access = "R") => new Usage { Operand = operand, Block = block, BlockType = "FC", Network = 2, Access = access };
        static AddressCheck Of(SignalRange[] ranges, SignalTag[] tags, params Usage[] uses) =>
            AddressCheck.Of("PLC_1", ranges.ToList(), tags.ToList(), uses.ToList(), t => t == "Word" ? 2 : t == "\"Telegram\"" ? 24 : t == "Byte" ? 1 : -1);
        static string[] Said(AddressCheck check, AddressCheck.Kind kind) => check.Of(kind).Select(AddressCheck.Line).ToArray();

        [Fact]
        public void Tags_outside_every_module_are_listed_with_their_use()
        {
            var check = Of(new[] { Module("DI", 'I', 0, 2), Module("DQ", 'Q', 4, 1) }, new[] { Tag("Start", "Bool", "%I1.7"), Tag("Gone", "Bool", "%I2.0"), Tag("Lamp", "Bool", "%Q1.0"), Tag("Mark", "Bool", "%M9.0"), Tag("Out", "Bool", "%Q4.0") }, Use("\"Gone\""), Use("\"Gone\"", "Main"));
            Assert.Equal(new[] { "%I2.0 Gone (Bool): Conveyor, network 2 and 1 more", "%Q1.0 Lamp (Bool): no use found" }, Said(check, AddressCheck.Kind.TagOutside));
            Assert.Equal(4, check.Tags);                                                                    // a memory bit has no module
        }

        [Fact]
        public void A_word_that_reaches_a_module_and_a_type_of_unknown_size_are_not_simply_wrong()
        {
            var check = Of(new[] { Module("DI", 'I', 1, 1) }, new[] { Tag("Both", "Word", "%IW0"), Tag("Odd", "\"Unknown\"", "%I0.0") });
            Assert.Equal(new[] { "%I0.0 Odd (\"Unknown\"): no use found; the size of \"Unknown\" is not known: it may reach a module" }, Said(check, AddressCheck.Kind.TagOutside));
            Assert.Equal(1, check.SizeNotKnown);
        }

        [Fact]
        public void A_word_that_reaches_past_its_module_is_listed_with_the_missing_byte()
        {
            var ranges = new[] { Module("DI", 'I', 100, 2), Module("AI", 'I', 102, 8), Module("DI_2", 'I', 200, 2), Module("Open", 'I', 300, 1), Module("Shared", 'I', 301, 1, plc: null), Module("Long", 'I', 400, 2) };
            var check = Of(ranges, new[] { Tag("Two", "Word", "%IW101"), Tag("Past", "Word", "%IW201"), Tag("Real", "DWord", "%ID200"), Tag("Named", "Word", "%IW300"), Tag("Message", "\"Telegram\"", "%I400.0"), Tag("Bit", "Bool", "%I201.7") }, Use("%IW201"));
            Assert.Equal(new[] { "%ID200 Real (DWord): Conveyor, network 2; no module at %IB202, %IB203", "%IW201 Past (Word): Conveyor, network 2; no module at %IB202" }, Said(check, AddressCheck.Kind.TagPast).OrderBy(x => x, StringComparer.Ordinal).ToArray());
            Assert.Empty(check.Of(AddressCheck.Kind.TagOutside));
        }

        [Fact]
        public void Addresses_in_the_program_without_a_module_are_listed_once()
        {
            var check = Of(new[] { Module("DI", 'I', 0, 2) }, new SignalTag[0], Use("%I0.1"), Use("%I8.1"), Use("%I8.1", "Main"), Use("%QW6", "Main", "W"), Use("%MW6"), Use("%I9.0", access: "Declaration"));
            Assert.Equal(new[] { "%I8.1: Conveyor, network 2 and 1 more", "%QW6: Main, network 2" }, Said(check, AddressCheck.Kind.UseOutside));
        }

        [Fact]
        public void Two_names_for_the_same_bits_are_listed_but_not_a_word_over_single_bits()
        {
            var check = Of(new[] { Module("DI", 'I', 0, 4) }, new[] { Tag("Start", "Bool", "%I0.0"), Tag("Go", "Bool", "%I0.0"), Tag("All", "Word", "%IW0"), Tag("Raw", "Word", "%IW2") });
            Assert.Equal(new[] { "%I0.0: Start (Bool), Go (Bool)" }, Said(check, AddressCheck.Kind.SameBits));
            Assert.Empty(check.Of(AddressCheck.Kind.TagOutside));
        }

        [Fact]
        public void A_module_without_tag_and_use_is_listed_but_no_fail_safe_one_and_none_used_by_its_identifier()
        {
            var ranges = new[] { Module("DI", 'I', 0, 2), Module("Spare", 'I', 10, 2), Module("Spare", 'Q', 10, 1), Module("Plain", 'I', 20, 1), Module("F_DI", 'I', 30, 6, safe: true), Module("Drive", 'I', 40, 12), Module("Reader", 'I', 60, 30) };
            var check = Of(ranges, new[] { Tag("Start", "Bool", "%I0.0"), Tag("Message", "\"Telegram\"", "%I56.0") }, Use("%I20.3"), Use("\"ET_1~Drive\""));
            Assert.Equal(new[] { "ET_1, slot 1, Spare: %I10…11, %Q10" }, Said(check, AddressCheck.Kind.ModuleUnused));
            Assert.Equal((1, 1, 6), (check.FailSafeLeftOut, check.ByIdentifier, check.Modules));
        }

        [Theory]
        [InlineData("ET_1~Drive_part_1", 1, 1)]             // a part inside the module, written as TIA Portal writes it
        [InlineData("ET_1~Drive~Ident", 1, 1)]
        [InlineData("ET_2~Drive", 2, 0)]                    // the same name in another station says nothing about this one
        [InlineData("ET_1~Ident_profile", 0, 2)]            // something without addresses of its own: which module it means is not known
        [InlineData("Local~Common", 2, 0)]
        public void An_identifier_counts_for_its_own_station_and_for_what_is_inside_a_module(string operand, int unused, int byIdentifier)
        {
            var check = Of(new[] { Module("Drive", 'I', 40, 12), Module("Reader", 'I', 60, 30) }, new SignalTag[0], Use("\"" + operand + "\""));
            Assert.Equal((unused, byIdentifier), (check.Of(AddressCheck.Kind.ModuleUnused).Count(), check.ByIdentifier));
        }

        [Fact]
        public void A_module_whose_PLC_is_not_named_makes_nothing_wrong()
        {
            var check = Of(new[] { Module("Open", 'I', 0, 2, plc: null) }, new[] { Tag("Start", "Bool", "%I0.0") }, Use("%I1.0"));
            Assert.Empty(check.Findings);
            Assert.Equal(2, check.OwnerNotKnown);
        }
    }

    /// <summary>The same through the project: whose tags they are, a shared device, an IO-Link port, and partners without I/O.</summary>
    public class PortSignalsTests : IDisposable
    {
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly string dir = Path.Combine(Path.GetTempPath(), "tia-mcp-signals-tests", Guid.NewGuid().ToString("N"));

        public PortSignalsTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            Directory.CreateDirectory(dir);
            Backups.Root = Path.Combine(dir, "backups");
            XrefIndex.Root = Path.Combine(dir, "xref");
            ActivityJournal.FilePath = Path.Combine(dir, "activity.jsonl");
            ChangeLog.FilePath = Path.Combine(dir, "changes.jsonl");
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = dir, ["name"] = "Line1" });
            foreach (var plc in new[] { "PLC_1", "PLC_2" })
            {
                Call("tia_add_device", new JsonObject { ["type_identifier"] = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", ["name"] = plc });
                Call("tia_write_tags", new JsonObject { ["plc"] = plc, ["table"] = "Io", ["tags"] = new JsonArray(new JsonObject { ["name"] = "Start_" + plc, ["data_type"] = "Bool", ["address"] = "%I10.0", ["comment"] = "Start button" }) });
            }
            Call("tia_write_source", new JsonObject { ["plc"] = "PLC_1", ["source"] = "FUNCTION \"Conveyor\" : Void\nVAR_TEMP\n  run : Bool;\nEND_VAR\nBEGIN\n  #run := \"Start_PLC_1\";\nEND_FUNCTION\n" });
        }

        public void Dispose()
        {
            session.Dispose();
            try { Directory.Delete(dir, true); } catch { }
        }

        JsonNode Call(string tool, JsonObject args)
        {
            var response = server.HandleLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } }.ToJsonString());
            Assert.False(response["result"]["isError"]?.GetValue<bool>() ?? false, response.ToJsonString());
            return JsonNode.Parse(response["result"]["content"][0]["text"].GetValue<string>());
        }

        DeviceItem Cpu(string plc) => (DeviceItem)session.ResolvePlc(plc).DeviceItem;

        object Plc(string name) => Hardware.Devices(session.Project).First(d => Late.Str(d.device, "Name") == name).device;

        static Device Station(params DeviceItem[] controllers)
        {
            var device = new Device { Name = "ET_1" };
            device.Add(new DeviceItem { Name = "ET_1", TypeIdentifier = "OrderNumber:HM/V1.0", PositionNumber = 0, Classification = "HM" });
            device.Add(new DeviceItem { Name = "DI_1", TypeIdentifier = "OrderNumber:DI/V1.0", PositionNumber = 1 }.At("Input", 10, 8, controllers).At("Diagnosis", 5, 8, controllers));
            return device;
        }

        [Theory]
        [InlineData("PLC_1")]
        [InlineData("PLC_2")]
        public void Two_PLCs_with_the_same_address_only_the_tags_of_the_one_it_belongs_to(string plc)
        {
            var found = PortSignals.Read(session, Station(Cpu(plc)), null);
            Assert.Null(found.Why);
            Assert.Equal(new[] { plc }, found.Plcs);
            Assert.Equal(new[] { "%I10.0 Start_" + plc, "%I10.1…7 " }, found.Rows.Select(r => r.Address + " " + r.Tag?.Name));
            Assert.Equal("1  DI_1", found.Rows[0].Module);
            Assert.Equal("Start button", found.Rows[0].Tag.Comment);
            var uses = PortSignals.Where(session, found, null);
            Assert.Equal(plc == "PLC_1" ? new[] { "Conveyor" } : new string[0], uses.ByRow[found.Rows[0]].Select(u => u.Block));
            Assert.All(uses.ByRow[found.Rows[0]], u => Assert.Equal(plc, u.Plc));
            Assert.Empty(uses.NotRead);
        }

        [Fact]
        public void The_whole_PLC_is_checked_through_the_hardware_list()
        {
            var answer = Call("tia_list_hardware", new JsonObject { ["what"] = "addresses", ["station"] = "PLC_1" });      // no module has %I10.0
            Assert.Equal(new[] { "%I10.0 Start_PLC_1 (Bool): Conveyor, line 6" }, answer["tags_outside_every_module"].AsArray().Select(l => l.GetValue<string>()));
            Assert.StartsWith("1 input and output tags and 0 modules with addresses compared: 1 tags outside every module, 0 ", answer["result"].GetValue<string>());
            Assert.Contains("not a verdict", answer["note"].GetValue<string>());
        }

        [Fact]
        public void The_IO_list_is_written_for_the_PLC_and_for_one_station()
        {
            ((Siemens.Engineering.Project)session.Project).UngroupedDevicesGroup.Devices.Add(Station(Cpu("PLC_1")));
            var file = Path.Combine(dir, "list.csv");
            var answer = Call("tia_write_io_list", new JsonObject { ["plc"] = "PLC_1", ["file"] = file });
            Assert.Equal((8, 1, 7, 0), (answer["lines"].GetValue<int>(), answer["tags"].GetValue<int>(), answer["without_tag"].GetValue<int>(), answer["tags_without_module"].GetValue<int>()));
            var sep = IoList.Separator;
            Assert.Equal(string.Join(sep.ToString(), "ET_1", "1", "DI_1", "DI", "", "", "%I10.0", "", "Start_PLC_1", "Bool", "Start button", "Io", "yes", sep == ',' ? "\"Conveyor, line 6\"" : "\"Conveyor, line 6\"", ""), File.ReadAllLines(file)[1]);
            Assert.Equal(1, Call("tia_write_io_list", new JsonObject { ["plc"] = "PLC_2", ["file"] = Path.Combine(dir, "2.csv") })["tags_without_module"].GetValue<int>());
            Assert.Equal(8, Call("tia_write_io_list", new JsonObject { ["plc"] = "PLC_1", ["station"] = "ET_1", ["file"] = file, ["overwrite"] = true })["lines"].GetValue<int>());
        }

        [Fact]
        public void A_fail_safe_module_is_marked_and_the_one_beside_it_is_not()
        {
            var device = Station(Cpu("PLC_1"));
            device.Add(new DeviceItem { Name = "F_DI", TypeIdentifier = "OrderNumber:FDI/V1.0", PositionNumber = 2 }.With("Failsafe_FDestinationAddress", 5).At("Input", 20, 48, Cpu("PLC_1")));
            var rows = PortSignals.Read(session, device, null).Rows.Where(r => r.Tag == null).ToList();
            Assert.Equal(new[] { null, Signals.FailSafeFree }, rows.Select(r => r.Note));
        }

        [Fact]
        public void A_shared_device_has_the_tags_of_both_PLCs_each_under_its_own()
        {
            var found = PortSignals.Read(session, Station(Cpu("PLC_1"), Cpu("PLC_2")), null);
            Assert.Equal(new[] { "PLC_1", "PLC_2" }, found.Plcs);
            Assert.All(found.Rows.Where(r => r.Tag != null), r => Assert.Equal("Start_" + r.Plc, r.Tag.Name));
            Assert.Equal(2, found.Rows.Count(r => r.Tag != null));
        }

        [Fact]
        public void A_block_that_cannot_be_read_is_named_because_a_use_in_it_is_not_seen()
        {
            Call("tia_write_source", new JsonObject { ["plc"] = "PLC_1", ["source"] = "FUNCTION \"Hidden\" : Void\nBEGIN\nEND_FUNCTION\n" });
            ((Siemens.Engineering.SW.Blocks.PlcBlock)PlcOps.FindBlockOrType(session.ResolvePlc("PLC_1"), "Hidden").Item).IsKnowHowProtected = true;
            var uses = PortSignals.Where(session, PortSignals.Read(session, Station(Cpu("PLC_1")), null), null);
            Assert.Contains(uses.NotRead, n => n.StartsWith("Hidden: "));
        }

        [Fact]
        public void Partners_without_I_O_say_why_there_is_nothing()
        {
            Assert.Contains("is a PLC", PortSignals.Read(session, Plc("PLC_1"), null).Why);
            var plain = new Device { Name = "Switch_1" };
            plain.Add(new DeviceItem { Name = "Switch_1", TypeIdentifier = "OrderNumber:6GK5 208/V4", PositionNumber = 0, Classification = "HM" });
            Assert.Equal("Switch_1 has no input or output addresses of its own.", PortSignals.Read(session, plain, null).Why);
            var loose = PortSignals.Read(session, Station(), null);      // in no IO system: addresses, but nobody's
            Assert.Null(loose.Why);
            Assert.Empty(loose.Plcs);
            Assert.Contains("names no PLC", Assert.Single(loose.Rows).Note);
        }

        [Fact]
        public void An_IO_Link_port_gives_only_its_own_addresses()
        {
            var device = new Device { Name = "Eco_1" };
            var head = device.Add(new DeviceItem { Name = "Eco_1", TypeIdentifier = "OrderNumber:6ES7 148-6JG00-0BB0/V5.2", PositionNumber = 0, Classification = "HM, CompactModule" }.With("TypeName", "ET 200eco PN 8IO-L 4xM12"));
            for (var n = 1; n <= 2; n++)
                head.Add(new DeviceItem { Name = "Port_" + n, PositionNumber = n, IsBuiltIn = true, Classification = "IoLinkModule" }.With("TypeName", "IO-Link 2I").With("PnSubslotNumber", n + 1).At("Input", 9 + n - 1, 8, Cpu("PLC_1")));
            var picture = PortPictures.Read(device);
            Assert.Equal(2, picture.Addresses);
            Assert.All(picture.Ports, p => Assert.Equal(1, p.Addresses));
            var found = PortSignals.Read(session, device, picture.Ports[1].Key);
            Assert.Equal(new[] { "%I10.0 Start_PLC_1", "%I10.1…7 " }, found.Rows.Select(r => r.Address + " " + r.Tag?.Name));
            Assert.Contains("not in the project any more", PortSignals.Read(session, device, "IO-Link 9 P9 gone").Why);
        }

        const string Cpx16 = "GSD:GSDML-V2.34-FESTO-CPX-20220412.XML/M/CPX_016_000";

        DeviceItem Inputs(string name, int slot, int start, int bits, string type, params DeviceItem[] of) =>
            new DeviceItem { Name = name, TypeIdentifier = type, PositionNumber = slot }.At("Input", start, bits, of);

        [Fact]
        public void Every_socket_of_an_input_module_has_the_address_of_its_pins_and_the_tag_there()
        {
            var device = new Device { Name = "Terminal_1" };
            device.Add(new DeviceItem { Name = "Terminal_1", TypeIdentifier = "GSD:GSDML-V2.34-FESTO-CPX-20220412.XML/DAP/1", PositionNumber = 0, Classification = "HM" });
            device.Add(Inputs("Doors", 3, 10, 16, Cpx16, Cpu("PLC_1")));
            device.Add(Inputs("16DI-D", 4, 20, 16, Cpx16.Replace("CPX_016", "CPX_011"), Cpu("PLC_1")));     // only its name says 16DI-D: no sockets
            device.Add(Inputs("Loose", 5, 30, 16, Cpx16));
            device.Add(Inputs("Odd", 6, 40, 32, Cpx16, Cpu("PLC_1")));

            var picture = PortPictures.Read(device);
            Assert.All(picture.Ports, p => Assert.True(p.IsSocket));
            var whole = Assert.Single(picture.Ports, p => p.IsModule);                                           // sockets not known: the module as a whole
            Assert.Equal(("Module 4", "I", "Inputs %I20…21"), (whole.Key, whole.Label, whole.Channels.Single().Pin + " " + whole.Channels.Single().Address));
            Assert.Equal(new[] { "%I20…21 " }, PortSignals.Read(session, device, whole.Key).Rows.Select(r => r.Address + " " + r.Tag?.Name));
            Assert.Contains("not in the project any more", PortSignals.Read(session, device, "Module 9").Why);
            string Print(string slot) => string.Join("; ", picture.Ports.Where(p => p.On.Slot == slot && !p.IsModule).Select(p => p.Label + " " + string.Join(" ", p.Channels.Select(c => c.Pin + "=" + c.Address))));
            // Festo, P.BE-CPX-EA-EN 1105h, page 2-29: pin 4 has the even input, pin 2 the odd one
            Assert.Equal("X1 4=%I10.0 2=%I10.1; X2 4=%I10.2 2=%I10.3; X3 4=%I10.4 2=%I10.5; X4 4=%I10.6 2=%I10.7; X5 4=%I11.0 2=%I11.1; X6 4=%I11.2 2=%I11.3; X7 4=%I11.4 2=%I11.5; X8 4=%I11.6 2=%I11.7", Print("3"));
            Assert.Equal("", Print("4"));
            Assert.Equal("X1 4= 2=", Print("6").Split(';')[0]);                                                 // four bytes are not this module: no address is claimed

            var tags = PortSignals.OfSockets(session, device);
            var start = Assert.Single(tags["%I10.0"]);
            Assert.Equal(("Start_PLC_1", "%I10.0", "Start button"), (start.Name, start.Address, start.Comment));
            Assert.Empty(tags["%I10.1"]);                                                                       // free: no tag
            Assert.False(tags.ContainsKey("%I30.0"));                                                           // nobody's address is not the same as no tag
            Assert.DoesNotContain(tags.Keys, k => k.StartsWith("%I20.") || k.StartsWith("%I40."));

            var found = PortSignals.Read(session, device, picture.Ports[0].Key);
            Assert.Equal(new[] { "%I10.0 Start_PLC_1", "%I10.1 " }, found.Rows.Select(r => r.Address + " " + r.Tag?.Name));
            Assert.Equal(new[] { "Conveyor" }, PortSignals.Where(session, found, null).ByRow[found.Rows[0]].Select(u => u.Block));
            Assert.Contains("not as its manual says", PortSignals.Read(session, device, picture.Ports.First(p => p.On.Slot == "6").Key).Why);
            Assert.Contains("not in the project any more", PortSignals.Read(session, device, "Socket 9 X1").Why);
        }

        [Fact]
        public void One_housing_opens_the_addresses_of_all_its_slots_at_one_place()
        {
            // item 49: what could be pressed module by module before is all behind the one place
            Device Door(string order)
            {
                var door = new Device { Name = "Door_1" };
                door.Add(new DeviceItem { Name = "Door_1", TypeIdentifier = "OrderNumber:" + order, PositionNumber = 0, Classification = "HM" });
                door.Add(Inputs("Keys", 1, 10, 16, "GSD:GSDML-DOOR.XML/M/1", Cpu("PLC_1")));
                door.Add(Inputs("PROFIsafe", 2, 20, 16, "GSD:GSDML-DOOR.XML/M/2", Cpu("PLC_1")));
                door.Add(new DeviceItem { Name = "Empty", TypeIdentifier = "GSD:GSDML-DOOR.XML/M/3", PositionNumber = 3 });
                return door;
            }
            var beside = PortPictures.Read(Door("999999"));                                     // not known as one housing: as before
            Assert.Equal(new[] { "Module 1", "Module 2" }, beside.Ports.Select(p => p.Key));
            var door1 = Door("55516");
            var picture = PortPictures.Read(door1);
            var io = Assert.Single(picture.Ports);
            Assert.True(io.IsHousing);
            Assert.Equal(("I/O: 2 slots", 2), (io.Label, io.Addresses));
            Assert.Equal(beside.Ports.SelectMany(p => p.Channels).Select(c => c.Address), io.Channels.Select(c => c.Address));
            Assert.Equal(new[] { "Slot 1, inputs", "Slot 2, inputs" }, io.Channels.Select(c => c.Pin));
            var found = PortSignals.Read(session, door1, io.Key);
            Assert.Null(found.Why);
            Assert.Equal(2, found.Ranges);
            Assert.Equal(beside.Ports.SelectMany(p => PortSignals.Read(session, Door("999999"), p.Key).Rows).Select(r => r.Address + " " + r.Tag?.Name).OrderBy(r => r),
                         found.Rows.Select(r => r.Address + " " + r.Tag?.Name).OrderBy(r => r));
            Assert.Contains(found.Rows, r => r.Tag?.Name == "Start_PLC_1");
            var none = new Device { Name = "Door_2" };
            none.Add(new DeviceItem { Name = "Door_2", TypeIdentifier = "OrderNumber:55516", PositionNumber = 0, Classification = "HM" });
            Assert.Empty(PortPictures.Read(none).Ports);                                        // nothing to open: no place
        }

        [Fact]
        public void The_bits_of_a_field_block_have_their_socket_and_pin_where_the_device_file_says_so()
        {
            const string file = "GSD:GSDML-V2.3-MURRELEKTRONIK-MVK_MPNIO-20160928-093000.XML/M/";
            var device = new Device { Name = "Block_1" };
            device.Add(new DeviceItem { Name = "Block_1", TypeIdentifier = "OrderNumber:555280", PositionNumber = 0, Classification = "HM" });
            device.Add(Inputs("Ports 0-3", 2, 10, 8, file + "12", Cpu("PLC_1")));
            device.Add(Inputs("Ports 4-7", 3, 11, 8, file + "13", Cpu("PLC_1")));
            device.Add(Inputs("Status", 4, 12, 8, file + "16", Cpu("PLC_1")));                      // a status byte has no pins
            var io = Assert.Single(PortPictures.Read(device).Ports);
            Assert.Equal(("I/O: 3 slots", 3, 17), (io.Label, io.Addresses, io.Channels.Count));
            string At(int i) => io.Channels[i].Pin + " " + io.Channels[i].Address;
            // "Bit x = pin 4, Bit x+1 = pin 2"
            Assert.Equal(new[] { "Socket 0, pin 4 %I10.0", "Socket 0, pin 2 %I10.1", "Socket 1, pin 4 %I10.2", "Socket 3, pin 2 %I10.7", "Socket 4, pin 4 %I11.0", "Socket 7, pin 2 %I11.7", "Slot 4, inputs %I12" }, new[] { 0, 1, 2, 7, 8, 15, 16 }.Select(At));
            Assert.Equal(16, io.Channels.Count(c => c.HasTag));
            var tags = PortSignals.OfSockets(session, device);
            Assert.Equal("Start_PLC_1", Assert.Single(tags["%I10.0"]).Name);
            Assert.Empty(tags["%I10.1"]);
            Assert.Equal(16, tags.Count);

            // one byte for all pins 4, one for all pins 2: bit number = socket number
            Assert.Equal("Socket 5, pin 4", TiaMcpBridge.Viewer.BlockBits.Of(file + "4")[5]);
            Assert.Equal("Socket 5, pin 2", TiaMcpBridge.Viewer.BlockBits.Of(file + "17")[5]);
            // not said for a status byte, another edition of the file or another device; and not for another size than the file's
            foreach (var type in new[] { file + "19", file + "3", file.Replace("2016", "2019") + "12", "OrderNumber:555280", null }) Assert.Null(TiaMcpBridge.Viewer.BlockBits.Of(type!));
            var odd = new Device { Name = "Block_2" };
            odd.Add(new DeviceItem { Name = "Block_2", TypeIdentifier = "OrderNumber:555280", PositionNumber = 0, Classification = "HM" });
            odd.Add(Inputs("Ports 0-3", 2, 20, 16, file + "12", Cpu("PLC_1")));
            Assert.Equal("Slot 2, inputs %I20…21", Assert.Single(Assert.Single(PortPictures.Read(odd).Ports).Channels) is var c ? c.Pin + " " + c.Address : "");
        }

        [Fact]
        public void A_word_over_a_channel_is_its_tag_too_after_the_one_that_means_the_channel()
        {
            Call("tia_write_tags", new JsonObject { ["plc"] = "PLC_1", ["table"] = "Io", ["tags"] = new JsonArray(new JsonObject { ["name"] = "All", ["data_type"] = "Word", ["address"] = "%IW10" }) });
            var device = new Device { Name = "Terminal_1" };
            device.Add(Inputs("Doors", 3, 10, 16, Cpx16, Cpu("PLC_1")));
            var tags = PortSignals.OfSockets(session, device);
            Assert.Equal(new[] { "Start_PLC_1", "All" }, tags["%I10.0"].Select(t => t.Name));
            Assert.Equal(new[] { "All" }, tags["%I11.7"].Select(t => t.Name));
        }
    }
}
