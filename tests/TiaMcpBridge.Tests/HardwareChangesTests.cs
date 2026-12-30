using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TiaMcpBridge.Tia;
using Xunit;
using static TiaMcpBridge.Tia.HardwareChanges;

namespace TiaMcpBridge.Tests
{
    /// <summary>tia_hardware_changes (backlog item 55): each kind of change is named, and no change gives no line. Reading from the project is in HardwareTests.</summary>
    public class HardwareChangesTests
    {
        static Dictionary<string, string> Net(string ip, string name, int number) => new Dictionary<string, string>
        {
            ["interface"] = "X1", ["ip"] = ip, ["mask"] = "255.255.255.0", ["profinet_name"] = name, ["subnet"] = "PN_1", ["io_system"] = "IO_1", ["device_number"] = number.ToString(),
        };

        static Station Remote(string name, int n)
        {
            var station = new Station { Name = name, Group = "Line" };
            station.Modules.Add(new Module { Slot = "0", Name = name, Type = "IM 155-6 PN HF", Order = "6ES7 155-6AU01-0CN0", Firmware = "V4.2", FailSafe = false, Interfaces = { Net("192.168.0." + n, "dev-" + n, n) } });
            station.Modules.Add(new Module { Slot = "1", Name = "DI_1", Type = "DI 8x24VDC HF", Order = "6ES7 131-6BF00-0CA0", Firmware = "V2.0", FailSafe = false, Addresses = { "%I" + n * 10 } });
            station.Modules.Add(new Module { Slot = "2", Name = "F-DI_1", Type = "F-DI 8x24VDC HF", Order = "6ES7 136-6BA01-0CA0", Firmware = "V1.0", FailSafe = true, Addresses = { "%I" + (4000 + n * 10) + "…" + (4005 + n * 10) } });
            foreach (var p in new[] { "X1 P1", "X1 P2" }) station.Ports.Add(new Port { Name = p, Settings = { ["on"] = "on", ["speed"] = "automatic" } });
            return station;
        }

        static void Cable(Picture p, string a, string portA, string b, string portB)
        {
            void Half(string x, string px, string y, string py) => p.Stations.Single(s => s.Name == x).Ports.Single(o => o.Name == px).Partners.Add(new End { Station = y, Port = py });
            Half(a, portA, b, portB);
            Half(b, portB, a, portA);
        }

        static Picture Plant()
        {
            var p = new Picture { Project = "Line", TiaVersion = "V20", Saved = "2026-12-28 08:00" };
            foreach (var (name, n) in new[] { ("Station_1", 11), ("Station_2", 12), ("Station_3", 13), ("Station_4", 14), ("Station_5", 15) }) p.Stations.Add(Remote(name, n));
            Cable(p, "Station_1", "X1 P2", "Station_2", "X1 P1");
            Cable(p, "Station_2", "X1 P2", "Station_3", "X1 P1");
            return p;
        }

        static List<string> Lines(Action<Picture> change)
        {
            var now = JsonSerializer.Deserialize<Picture>(JsonSerializer.Serialize(Plant()))!;       // as from the file
            change(now);
            return Compare(Plant(), now).Select(Line).ToList();
        }

        static Station S(Picture p, int n) => p.Stations.Single(s => s.Name == "Station_" + n);

        [Fact]
        public void No_change_gives_no_line()
        {
            Assert.Empty(Lines(p => { }));
            Assert.Empty(Lines(p => p.Stations.Reverse()));                                           // another order is no change
            Assert.Equal("Nothing changed in what is compared.", Said(new List<Change>(), Plant(), Plant(), "f", null, null)["result"]);
        }

        [Fact]
        public void A_station_gone_and_one_new_come_with_what_they_are()
        {
            Assert.Equal("FAIL-SAFE: Station_4: the station is gone: IM 155-6 PN HF, 6ES7 155-6AU01-0CN0, V4.2, 3 modules, IP address 192.168.0.14", Assert.Single(Lines(p => p.Stations.Remove(S(p, 4)))));
            var line = Assert.Single(Lines(p => { p.Stations.Add(Remote("Station_9", 19)); Cable(p, "Station_9", "X1 P1", "Station_4", "X1 P1"); }));
            Assert.Equal("FAIL-SAFE: Station_9: the station is new: IM 155-6 PN HF, 6ES7 155-6AU01-0CN0, V4.2, 3 modules, IP address 192.168.0.19; cables: X1 P1 to Station_4 X1 P1", line);
        }

        [Fact]
        public void A_renamed_station_is_not_one_gone_and_one_new()
        {
            var line = Assert.Single(Lines(p =>
            {
                foreach (var end in p.Stations.SelectMany(s => s.Ports).SelectMany(o => o.Partners).Where(e => e.Station == "Station_2")) end.Station = "Press_2";
                S(p, 2).Modules[0].Name = "Press_2";
                S(p, 2).Name = "Press_2";
            }));
            Assert.Equal("FAIL-SAFE: Press_2: the station was called 'Station_2' before (recognized by the same IP address, PROFINET device name, device number, I/O addresses, modules)", line);
        }

        [Fact]
        public void A_name_is_not_guessed_when_two_stations_fit_as_well()
        {
            // two copies of one station without network: nothing tells which was which
            Station Copy(string name) { var s = Remote(name, 30); s.Modules[0].Interfaces.Clear(); return s; }
            var old = Plant(); old.Stations.Add(Copy("Old_A"));
            var now = Plant(); now.Stations.Add(Copy("New_A")); now.Stations.Add(Copy("New_B"));
            var lines = Compare(old, now).Select(Line).ToList();
            Assert.Equal(3, lines.Count);
            Assert.Contains(lines, l => l.Contains("Old_A: the station is gone"));
            Assert.Equal(2, lines.Count(l => l.Contains("the station is new")));
        }

        [Fact]
        public void Modules_gone_new_replaced_moved_and_renamed_are_named()
        {
            Assert.Equal("Station_1: slot 1 'DI_1' is gone: DI 8x24VDC HF, 6ES7 131-6BF00-0CA0, V2.0, %I110", Assert.Single(Lines(p => S(p, 1).Modules.RemoveAt(1))));
            Assert.Equal("Station_1: slot 3 'DQ_1' is new: DQ 8, 6ES7 132-6BF00-0CA0, V2.0, %Q7",
                Assert.Single(Lines(p => S(p, 1).Modules.Add(new Module { Slot = "3", Name = "DQ_1", Type = "DQ 8", Order = "6ES7 132-6BF00-0CA0", Firmware = "V2.0", FailSafe = false, Addresses = { "%Q7" } }))));
            Assert.Equal("Station_1: slot 1 'DI_1' is another module: DI 8x24VDC HF, 6ES7 131-6BF00-0CA0, V2.0 → DI 16, 6ES7 131-6BH00-0BA0, V2.0",
                Assert.Single(Lines(p => { S(p, 1).Modules[1].Order = "6ES7 131-6BH00-0BA0"; S(p, 1).Modules[1].Type = "DI 16"; })));
            Assert.Equal("Station_1: 'DI_1' moved from slot 1 to slot 5", Assert.Single(Lines(p => S(p, 1).Modules[1].Slot = "5")));
            Assert.Equal("Station_1: slot 1: name 'DI_1' → 'Doors'", Assert.Single(Lines(p => S(p, 1).Modules[1].Name = "Doors")));
            Assert.Equal("Station_1: slot 1 'DI_1': firmware V2.0 → V2.1", Assert.Single(Lines(p => S(p, 1).Modules[1].Firmware = "V2.1")));
            Assert.Equal("Station_1: slot 1 'DI_1': I/O addresses %I110 → %I300", Assert.Single(Lines(p => S(p, 1).Modules[1].Addresses[0] = "%I300")));
            Assert.Equal("Station_1: group: 'Line' → none", Assert.Single(Lines(p => S(p, 1).Group = null)));
        }

        [Fact]
        public void Fail_safe_parts_are_marked_and_come_first_and_unknown_is_not_standard()
        {
            var lines = Lines(p => { p.Stations.Add(new Station { Name = "Panel" }); S(p, 3).Modules[2].Addresses[0] = "%I9000…9005"; });
            Assert.Equal("FAIL-SAFE: Station_3: slot 2 'F-DI_1': I/O addresses %I4130…4135 → %I9000…9005", lines[0]);
            Assert.Equal("Panel: the station is new: without modules", lines[1]);
            var unknown = Lines(p => { S(p, 3).Modules[1].FailSafe = null; });
            Assert.Equal("FAIL-SAFE: Station_3: slot 1 'DI_1': not fail-safe → fail-safe or not could not be read", Assert.Single(unknown));
            Assert.StartsWith("(fail-safe or not could not be read) Station_3: slot 1", Lines(p => { S(p, 3).Modules[1].FailSafe = null; S(p, 3).Modules[1].Firmware = "V3.0"; }).Single(l => l.Contains("firmware")));
        }

        [Fact]
        public void Network_ports_and_cables_are_named_once()
        {
            Assert.Equal("Station_5: interface X1: IP address 192.168.0.15 → 192.168.0.95", Assert.Single(Lines(p => S(p, 5).Modules[0].Interfaces[0]["ip"] = "192.168.0.95")));
            Assert.Equal("Station_5: interface X1: router none → 192.168.0.1", Assert.Single(Lines(p => S(p, 5).Modules[0].Interfaces[0]["router"] = "192.168.0.1")));
            Assert.Equal("Station_5: port X1 P1: on → off", Assert.Single(Lines(p => { S(p, 5).Ports[0].Settings["on"] = "off"; S(p, 5).Ports[0].Settings.Remove("speed"); })));       // a port that is off offers no speed
            Assert.Equal("Station_5: port X1 P1: speed automatic → 100 Mbit/s full duplex", Assert.Single(Lines(p => S(p, 5).Ports[0].Settings["speed"] = "100 Mbit/s full duplex")));
            Assert.Equal("Station_4: port X1 P2 is now connected to Station_5 X1 P1", Assert.Single(Lines(p => Cable(p, "Station_4", "X1 P2", "Station_5", "X1 P1"))));
            void Pull(Picture p) { S(p, 2).Ports[1].Partners.Clear(); S(p, 3).Ports[0].Partners.Clear(); }
            Assert.Equal("Station_2: port X1 P2 is no longer connected to Station_3 X1 P1", Assert.Single(Lines(Pull)));
            Assert.Equal("Station_2: port X1 P2 was connected to Station_3 X1 P1, now to Station_4 X1 P1", Assert.Single(Lines(p => { Pull(p); Cable(p, "Station_2", "X1 P2", "Station_4", "X1 P1"); })));
        }

        [Fact]
        public void The_same_change_in_many_stations_is_one_line()
        {
            var line = Assert.Single(Lines(p => { foreach (var s in p.Stations) s.Modules[0].Interfaces[0]["io_system"] = "IO_Line"; }));
            Assert.Equal("5 stations (Station_1, Station_2, Station_3, Station_4, Station_5): interface X1: IO system IO_1 → IO_Line", line);
        }

        [Fact]
        public void IO_Link_ports_are_compared()
        {
            LinkPort Of(string set, string address) => new LinkPort { Name = "slot 4, IO-Link port 1", SetTo = set, FailSafe = false, Addresses = { address } };
            var old = Plant(); S(old, 1).IoLink.Add(Of("IO-Link 4 bytes", "%I50…53"));
            var now = Plant(); S(now, 1).IoLink.Add(Of("Digital input", "%I50"));
            Assert.Equal(new[] { "Station_1: slot 4, IO-Link port 1: %I50…53 → %I50", "Station_1: slot 4, IO-Link port 1: set to IO-Link 4 bytes → Digital input" }, Compare(old, now).Select(Line));
        }

        [Fact]
        public void A_station_that_was_not_read_is_not_compared_and_said()
        {
            var now = Plant();
            var at = now.Stations.IndexOf(S(now, 2));
            now.Stations[at] = new Station { Name = "Station_2", Group = "Line", NotRead = "TIA Portal did not answer for this station: busy" };
            var changes = Compare(Plant(), now);
            Assert.Empty(changes);
            Assert.Equal("Station_2: TIA Portal did not answer for this station: busy", Assert.Single((List<string>)Said(changes, Plant(), now, "f", null, null)["not_compared"]));
        }

        [Fact]
        public void A_file_of_another_project_is_refused_and_a_copy_is_only_mentioned()
        {
            var copy = Plant(); copy.Project = "Line_Test";
            Assert.Contains("right for a copy", (string)Said(Compare(Plant(), copy), Plant(), copy, "f", null, null)["other_project"]);
            var other = new Picture { Project = "Other", Stations = { Remote("Robot_7", 70), Remote("Station_1", 71) } };
            Assert.Contains("This file is from another project", Assert.Throws<UserError>(() => Said(Compare(Plant(), other), Plant(), other, "f", null, null)).Message);
        }

        [Fact]
        public void A_long_list_is_counted_and_goes_on_with_from()
        {
            var now = Plant();
            foreach (var s in now.Stations) s.Modules[1].Firmware = "V9." + s.Name;
            var answer = Said(Compare(Plant(), now), Plant(), now, "f", null, 2);
            Assert.StartsWith("5 changes since 2026-12-28 08:00: firmware 5.", (string)answer["result"]);
            Assert.Equal(2, ((List<string>)answer["changes"]).Count);
            Assert.Equal("Only changes 1–2 of 5 are listed: go on with from=3.", answer["left_out"]);
        }

        [Fact]
        public void A_wrong_file_is_refused_with_what_to_do()
        {
            var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
            Assert.Contains("there is no such file", Assert.Throws<UserError>(() => Load(file)).Message);
            try
            {
                foreach (var text in new[] { "{\"a\":1}", "not this", "[]", "{\"What\":\"Rungwise hardware\",\"Stations\":null}" })
                {
                    File.WriteAllText(file, text);
                    Assert.Contains("is not a file that what='save' wrote", Assert.Throws<UserError>(() => Load(file)).Message);
                }
            }
            finally { File.Delete(file); }
        }
    }
}
