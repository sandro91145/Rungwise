using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>tia_list_hardware (backlog item 15), on stations built like the ones tools/HwProbe show found on V20: rack and modules side by side, addresses and interfaces built in below them.</summary>
    public class HardwareTests : IDisposable
    {
        readonly TiaSession session;
        readonly McpServer server;
        readonly string workDir;
        readonly Siemens.Engineering.Project project;
        readonly Subnet subnet = new Subnet { Name = "PN_1" };
        readonly IoSystem system = new IoSystem { Name = "IO_1" };
        int nextId = 1;

        public HardwareTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            session = new TiaSession();
            server = new McpServer(ToolCatalog.Build(session, readOnly: true), ToolCatalog.Instructions);
            workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            var writing = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            Ask(writing, "tia_connect", "{\"mode\":\"start\",\"with_ui\":false}");
            Ask(writing, "tia_create_project", "{\"directory\":" + JsonValue.Create(workDir)!.ToJsonString() + ",\"name\":\"Hw\"}");
            project = (Siemens.Engineering.Project)session.Project;
        }

        public void Dispose()
        {
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        (bool isError, string text) Ask(McpServer to, string tool, string args)
        {
            var line = "{\"jsonrpc\":\"2.0\",\"id\":" + nextId++ + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + args + "}}";
            var result = Assert.IsType<JsonObject>(to.HandleLine(line))["result"]!;
            return (result["isError"]!.GetValue<bool>(), result["content"]![0]!["text"]!.GetValue<string>());
        }

        JsonNode Hw(string args = "{}")
        {
            var (error, text) = Ask(server, "tia_list_hardware", args);
            Assert.False(error, text);
            return JsonNode.Parse(text)!;
        }

        static DeviceItem Item(string name, string type, int slot, bool builtIn = false) => new DeviceItem { Name = name, TypeIdentifier = type, PositionNumber = slot, IsBuiltIn = builtIn };

        NetworkInterface Net(string? ip, bool inSystem = true, int number = 0, Subnet? on = null)
        {
            var node = new NetworkNode { ConnectedSubnet = on ?? subnet };
            node.Attributes["NodeType"] = "Ethernet";
            if (ip != null) node.Attributes["Address"] = ip;
            node.Attributes["SubnetMask"] = "255.255.255.0";
            node.Attributes["IpProtocolSelection"] = "Project";
            node.Attributes["PnDeviceName"] = "device-" + number;
            var net = new NetworkInterface();
            net.Nodes.Add(node);
            // like TIA Portal: a place for a second controller that is not used
            net.IoConnectors.Add(new IoConnector { ConnectedToIoSystem = inSystem ? system : null, PnDeviceNumber = number });
            net.IoConnectors.Add(new IoConnector());
            return net;
        }

        Device IoStation(string name, string ip, int number)
        {
            var device = new Device { Name = name, TypeIdentifier = "System:Device.ET200SP" };
            device.Add(Item("Rack_0", "System:Rack.ET200SP", 0));
            var head = Item(name, "OrderNumber:6ES7 155-6AU01-0CN0/V4.2", 0).With("TypeName", "IM 155-6 PN/2 HF");
            head.Classification = "HM";
            var pn = head.Add(Item("PROFINET interface", null!, 1, builtIn: true).With("Label", "X1"));
            pn.Interface = Net(ip, number: number);
            // the project lists them in the order they were plugged in, not by slot
            var safe = Item("F-DI_1", "OrderNumber:6ES7 136-6BA01-0CA0/V1.0", 3).With("TypeName", "F-DI 8x24VDC HF");
            safe.Add(Item("F-DI_1", null!, 1, builtIn: true).With("Failsafe_FDestinationAddress", 100).At("Input", 4010, 48).At("Output", 4010, 32));
            var di = Item("DI_1", "OrderNumber:6ES7 131-6BF00-0CA0/V2.0", 2).With("TypeName", "DI 8x24VDC HF");
            di.Add(Item("DI_1", null!, 1, builtIn: true).At("Input", 500, 8).At("Diagnosis", -1, 0));
            var empty = Item("Free", "OrderNumber:6ES7 000/V1.0", 4);
            empty.IsPlugged = false;
            foreach (var m in new[] { head, safe, di, empty }) device.Add(m);
            return device;
        }

        Device Robot()
        {
            var device = new Device { Name = "Robot_1", TypeIdentifier = "GSD:GSDML-ROBOT.XML/D" };
            device.Add(Item("Rack", "GSD:GSDML-ROBOT.XML/R/DIM 1", 0));
            var head = Item("Robot_1", "GSD:GSDML-ROBOT.XML/DAP/DIM 1", 0).With("TypeName", "Robot controller").With("OrderNumber", "0x300").With("FirmwareVersion", "V6.0");
            head.Classification = "HM";
            head.Add(Item("Interface1", null!, 1, builtIn: true).With("Label", "X1")).Interface = Net("192.168.0.30", inSystem: false);
            var io = Item("1024 in/out", "GSD:GSDML-ROBOT.XML/M/17", 2).With("TypeName", "1024 in- and outputs");
            io.Add(Item("1024 in/out", null!, 0, builtIn: true).At("Input", 10012, 1024));
            device.Add(head);
            device.Add(io);
            return device;
        }

        [Fact]
        public void Without_arguments_one_short_line_per_station()
        {
            project.UngroupedDevicesGroup.Devices.Add(IoStation("Station_A", "192.168.0.10", 10));
            project.UngroupedDevicesGroup.Devices.Add(Robot());
            var answer = Hw();
            Assert.Equal(2, answer["stations_in_project"]!.GetValue<int>());
            Assert.Equal(new[] { "Station_A|IM 155-6 PN/2 HF|ungrouped devices|3", "Robot_1|Robot controller|ungrouped devices|2" },
                answer["stations"]!.AsArray().Select(s => s!["name"] + "|" + s["type"] + "|" + s["group"] + "|" + s["modules"]).ToArray());
            Assert.Null(answer["left_out"]);
            var page = Hw("{\"limit\":1}");
            Assert.Single(page["stations"]!.AsArray());
            Assert.Contains("1–1 of 2", page["left_out"]!.GetValue<string>());
            Assert.Equal("Robot_1", Hw("{\"from\":2}")["stations"]![0]!["name"]!.GetValue<string>());
        }

        [Fact]
        public void The_modules_of_a_station_come_by_slot_with_order_number_firmware_and_addresses()
        {
            project.UngroupedDevicesGroup.Devices.Add(IoStation("Station_A", "192.168.0.10", 10));
            var answer = Hw("{\"station\":\"station_a\"}");
            var rows = answer["modules"]![0]!["modules"]!.AsArray();
            Assert.Equal(new[]
            {
                "0|Station_A|6ES7 155-6AU01-0CN0|V4.2||",
                "2|DI_1|6ES7 131-6BF00-0CA0|V2.0|%I500|",
                "3|F-DI_1|6ES7 136-6BA01-0CA0|V1.0|%I4010…4015 %Q4010…4013|true",
            }, rows.Select(r => string.Join("|", r!["slot"], r["name"], r["order_number"], r["firmware"], string.Join(" ", (r["addresses"]?.AsArray() ?? new JsonArray()).Select(a => a!.GetValue<string>())),
                                            r["fail_safe"]?.ToJsonString())).ToArray());
            var net = Assert.Single(answer["interfaces"]!.AsArray())!;
            Assert.Equal("X1|192.168.0.10|device-10|PN_1|IO_1|10", string.Join("|", net["interface"], net["ip"], net["profinet_name"], net["subnet"], net["io_system"], net["device_number"]));
            Assert.Null(answer["in_no_io_system"]);
        }

        [Fact]
        public void What_a_gsd_device_does_not_have_is_said_and_the_rest_is_there()
        {
            project.UngroupedDevicesGroup.Devices.Add(Robot());
            var answer = Hw("{\"station\":\"Robot_1\"}");
            var rows = answer["modules"]![0]!["modules"]!.AsArray();
            Assert.Equal(new[] { "0x300|V6.0", "not available|not available" }, rows.Select(r => r!["order_number"] + "|" + r["firmware"]).ToArray());
            Assert.Equal("%I10012…10139", rows[1]!["addresses"]![0]!.GetValue<string>());
            Assert.Equal("Robot_1", Assert.Single(answer["in_no_io_system"]!.AsArray())!.GetValue<string>());
        }

        [Fact]
        public void Two_devices_with_one_ip_address_are_named()
        {
            project.UngroupedDevicesGroup.Devices.Add(IoStation("Station_A", "192.168.0.10", 10));
            project.UngroupedDevicesGroup.Devices.Add(IoStation("Station_B", "192.168.0.10", 11));
            project.UngroupedDevicesGroup.Devices.Add(IoStation("Station_C", "192.168.0.12", 12));
            project.Subnets.Add(subnet);
            subnet.IoSystems.Add(system);
            var answer = Hw("{\"what\":\"network\"}");
            Assert.Equal("192.168.0.10: Station_A X1, Station_B X1", Assert.Single(answer["same_ip_twice"]!.AsArray())!.GetValue<string>());
            Assert.Equal("IO_1", answer["subnets"]![0]!["io_systems"]![0]!.GetValue<string>());
            Assert.Equal(3, answer["interfaces"]!.AsArray().Count);
        }

        [Fact]
        public void Addresses_built_into_the_rack_are_not_lost_and_a_module_in_a_module_has_its_slot()
        {
            var reader = new Device { Name = "Reader_1", TypeIdentifier = "System:Device.Identsystems/MV4xx" };
            var rack = Item("Rack_0", "System:Rack.Identsystems/MV4xx", 0);
            rack.Add(Item("Ident profile", null!, 1, builtIn: true)).Add(Item("I/O addresses", null!, 0, builtIn: true).At("Input", 8320, 16));
            var head = Item("Reader_1", "OrderNumber:6GF3 5**-*****/V1.0", 1);
            head.Add(Item("Card", "OrderNumber:6GF3 000/V1.0", 7));
            reader.Add(rack);
            reader.Add(head);
            project.UngroupedDevicesGroup.Devices.Add(reader);
            var rows = Hw("{\"what\":\"modules\"}")["modules"]![0]!["modules"]!.AsArray();
            Assert.Equal(new[] { "0 Rack_0 %I8320…8321", "1 Reader_1 ", "1.7 Card " }, rows.Select(r => r!["slot"] + " " + r["name"] + " " + r["addresses"]?[0]).ToArray());
        }

        [Fact]
        public void A_station_that_does_not_answer_is_said_and_unknown_is_never_not_fail_safe()
        {
            var a = IoStation("Station_A", "192.168.0.10", 10);
            var busy = IoStation("Station_B", "192.168.0.11", 11);
            busy.DeviceItems.First(i => i.Name == "DI_1").DeviceItems.First().AddressesBusy = true;
            var unsure = a.DeviceItems.First(i => i.Name == "DI_1").DeviceItems.First();
            unsure.AttributesBusy = unsure.AttributeInfosBusy = true;
            project.UngroupedDevicesGroup.Devices.Add(a);
            project.UngroupedDevicesGroup.Devices.Add(busy);
            var stations = Hw("{\"what\":\"modules\"}")["modules"]!.AsArray();
            Assert.Equal("not available", stations[0]!["modules"]!.AsArray().Single(m => m!["name"]!.GetValue<string>() == "DI_1")!["fail_safe"]!.GetValue<string>());
            Assert.Contains("TIA Portal is busy", stations[1]!["not_read"]!.GetValue<string>());
            // the only station asked for does not answer: an error, not an empty list
            var (error, text) = Ask(server, "tia_list_hardware", "{\"station\":\"Station_B\",\"what\":\"modules\"}");
            Assert.True(error);
            Assert.Contains("could not be read", text);
        }

        [Fact]
        public void A_big_project_is_cut_at_whole_stations_and_a_wrong_name_is_an_error()
        {
            for (var i = 0; i < 60; i++) project.UngroupedDevicesGroup.Devices.Add(IoStation("Station_" + i.ToString("00"), "192.168.1." + i, i));
            var answer = Hw("{\"what\":\"modules\"}");
            Assert.Equal(40, answer["modules"]!.AsArray().Count);      // 3 modules each: 120
            Assert.Contains("go on with from=41", answer["left_out"]!.GetValue<string>());
            Assert.Equal(20, Hw("{\"what\":\"modules\",\"from\":41}")["modules"]!.AsArray().Count);
            Assert.Contains("No station or module is named 'Nowhere'", Ask(server, "tia_list_hardware", "{\"station\":\"Nowhere\"}").text);
            Assert.True(Ask(server, "tia_list_hardware", "{\"what\":\"rooms\"}").isError);
        }

        [Fact]
        public void A_cpu_in_safety_mode_is_marked_and_a_standard_one_is_not()
        {
            foreach (var (name, on) in new[] { ("PLC_F", (object?)true), ("PLC_Off", false), ("PLC_S", null) })
            {
                var device = new Device { Name = "Station " + name, TypeIdentifier = "System:Device.S71500" };
                var cpu = device.Add(Item(name, "OrderNumber:6ES7 517-3FP00-0AB0/V3.1", 1));
                cpu.Classification = "CPU";
                if (on != null) cpu.With("Failsafe_FCapabilityActivated", on);
                project.UngroupedDevicesGroup.Devices.Add(device);
            }
            string? Marked(string cpu) => Hw("{\"station\":\"" + cpu + "\"}")["modules"]![0]!["modules"]![0]!["fail_safe"]?.ToJsonString();
            Assert.Equal(new[] { "true", null, null }, new[] { Marked("PLC_F"), Marked("PLC_Off"), Marked("PLC_S") });
        }

        /// <summary>A valve terminal's safety part has the yellow mark in TIA Portal, its 24 coils do not (the owner's look, bug 170). The rule is the safety guard's.</summary>
        [Fact]
        public void A_module_with_a_fail_safe_part_says_which_addresses_are_fail_safe()
        {
            var device = new Device { Name = "Terminal", TypeIdentifier = "GSD:GSDML-VALVES.XML/D" };
            var valves = device.Add(Item("Valves_1", "GSD:GSDML-VALVES.XML/M/1", 1));
            valves.Add(Item("Coils", null!, 1, builtIn: true).At("Output", 100, 24));
            valves.Add(Item("Safety", null!, 2, builtIn: true).With("Failsafe_FDestinationAddress", 7)).Add(Item("Channels", null!, 1, builtIn: true).At("Input", 200, 48).At("Output", 200, 40));
            // marked at the top: everything in it is fail-safe, also a module plugged into it
            var all = device.Add(Item("F-DI_1", "OrderNumber:6ES7 136-6BA01-0CA0/V1.0", 2).With("Failsafe_FSourceAddress", 1));
            all.Add(Item("F-DI_1", null!, 1, builtIn: true).At("Input", 300, 48));
            all.Add(Item("Plugged", "OrderNumber:6ES7 000/V1.0", 1)).Add(Item("Plugged", null!, 1, builtIn: true).At("Input", 310, 8));
            // the CPU runs the safety program; its own inputs are standard
            var cpu = device.Add(Item("PLC_F", "OrderNumber:6ES7 214-1AF40-0XB0/V4.6", 3).With("Failsafe_FCapabilityActivated", true));
            cpu.Classification = "CPU";
            cpu.Add(Item("DI 14", null!, 1, builtIn: true).At("Input", 0, 14));
            // one part does not say whether it is fail-safe: nothing is said about the other's addresses either
            var unsure = device.Add(Item("Unsure", "GSD:GSDML-VALVES.XML/M/2", 4));
            unsure.Add(Item("Safety", null!, 1, builtIn: true).With("Failsafe_FDestinationAddress", 8).At("Input", 400, 48));
            var silent = unsure.Add(Item("Coils", null!, 2, builtIn: true).At("Output", 400, 8));
            silent.AttributesBusy = silent.AttributeInfosBusy = true;
            project.UngroupedDevicesGroup.Devices.Add(device);

            var rows = Hw("{\"station\":\"Terminal\",\"what\":\"modules\"}")["modules"]![0]!["modules"]!.AsArray();
            Assert.Equal(new[]
            {
                "Valves_1|true|[%I200…205 %Q200…204]", "F-DI_1|true|", "Plugged|true|", "PLC_F|true|none of these addresses", "Unsure|\"not available\"|",
            }, rows.Select(r => r!["name"] + "|" + r["fail_safe"]?.ToJsonString() + "|" +
                                (r["fail_safe_addresses"] is JsonArray some ? "[" + string.Join(" ", some.Select(x => x!.GetValue<string>())) + "]" : r["fail_safe_addresses"]?.GetValue<string>())).ToArray());
            Assert.Equal(new[] { "%Q100…102", "%I200…205", "%Q200…204" }, rows[0]!["addresses"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray());
            // the same in the app's drawing
            Assert.Equal(new[] { "F part", "F", "F", "F ?" }, TiaMcpBridge.Tia.Hardware.ModulesOf(device).Where(m => m.Item != (object)cpu).Select(PortPictures.FailSafe).ToArray());
        }

        // ---------------------------------------------------------------- tia_hardware_changes (item 55)

        [Fact]
        public void The_hardware_is_kept_in_a_file_and_the_project_compared_with_it()
        {
            var station = IoStation("Station_A", "192.168.0.10", 10);
            project.UngroupedDevicesGroup.Devices.Add(station);
            project.UngroupedDevicesGroup.Devices.Add(Robot());
            var ports = Ports("Switch_1", 2);
            var others = Ports("Switch_2", 2);
            Connect(ports[1], others[0]);
            var file = JsonValue.Create(Path.Combine(workDir, "hw.json"))!.ToJsonString();
            JsonNode Changes(string what) { var (error, text) = Ask(server, "tia_hardware_changes", "{\"what\":\"" + what + "\",\"file\":" + file + "}"); Assert.False(error, text); return JsonNode.Parse(text)!; }

            var saved = Changes("save");
            Assert.Equal("4 7 4", saved["stations"] + " " + saved["modules"] + " " + saved["ports"]);
            Assert.Contains("exists already", Ask(server, "tia_hardware_changes", "{\"what\":\"save\",\"file\":" + file + "}").text);
            Assert.Equal("Nothing changed in what is compared.", Changes("compare")["result"]!.GetValue<string>());

            station.Name = "Station_B";
            var head = station.DeviceItems.Single(i => i.Name == "Station_A");
            head.DeviceItems.First().Interface!.Nodes.First().Attributes["Address"] = "192.168.0.77";
            station.DeviceItems.Single(i => i.Name == "DI_1").TypeIdentifier = "OrderNumber:6ES7 131-6BF00-0CA0/V2.1";
            ports[0].Attributes["PortActivation"] = false;
            ports[1].ConnectedPorts.Clear();
            others[0].ConnectedPorts.Clear();
            var answer = Changes("compare");
            Assert.Equal(new[]
            {
                "FAIL-SAFE: Station_B: the station was called 'Station_A' before (recognized by the same PROFINET device name, device number, I/O addresses, modules)",
                "Station_B: slot 2 'DI_1': firmware V2.0 → V2.1",
                "Station_B: interface X1: IP address 192.168.0.10 → 192.168.0.77",
                "Switch_1: port X1 P2 (Port_2) is no longer connected to Switch_2 X1 P1 (Port_1)",
                "Switch_1: port X1 P1 (Port_1): on → off",
            }, answer["changes"]!.AsArray().Select(c => c!.GetValue<string>()).ToArray());
        }

        // ---------------------------------------------------------------- tia_list_ports (item 28)

        JsonNode PortList(string args = "{}")
        {
            var (error, text) = Ask(server, "tia_list_ports", args);
            Assert.False(error, text);
            return JsonNode.Parse(text)!;
        }

        /// <summary>A switch or device with ports P1, P2, ... below its interface.</summary>
        NetworkPort[] Ports(string station, int count, bool inSystem = true, params (string name, object value)[] settings)
        {
            var device = new Device { Name = station, TypeIdentifier = "System:Device.Scalance/X200" };
            var head = device.Add(Item(station, "OrderNumber:6GK5 204-0BA00-2AF2/V5.2", 1));
            var pn = head.Add(Item("Interface", null!, 1, builtIn: true).With("Label", "X1"));
            pn.Interface = Net("192.168.0.1", inSystem);
            var ports = Enumerable.Range(1, count).Select(i =>
            {
                var item = pn.Add(Item("Port_" + i, null!, i, builtIn: true).With("Label", "P" + i));
                item.Port = new NetworkPort(item);
                foreach (var (name, value) in settings.Length > 0 ? settings : new (string, object)[] { ("PortActivation", true), ("TransmissionRateAndDuplex", "Automatic"), ("PortMonitoring", false) })
                    item.Port.Attributes[name] = value;
                return item.Port;
            }).ToArray();
            project.UngroupedDevicesGroup.Devices.Add(device);
            return ports;
        }

        static void Connect(NetworkPort a, NetworkPort b) { a.ConnectedPorts.Add(b); b.ConnectedPorts.Add(a); }

        [Fact]
        public void Ports_come_with_their_partner_and_automatic_on_both_sides_is_fine()
        {
            var a = Ports("Switch_A", 2);
            var b = Ports("Switch_B", 1);
            Connect(a[1], b[0]);
            var answer = PortList();
            Assert.Equal(new[]
            {
                "Switch_A X1 P1 (Port_1) \"no partner in the topology\" true automatic", "Switch_A X1 P2 (Port_2) [\"Switch_B, P1 (Port_1)\"] true automatic",
                "Switch_B X1 P1 (Port_1) [\"Switch_A, P2 (Port_2)\"] true automatic",
            }, answer["ports"]!.AsArray().Select(p => string.Join(" ", p!["station"], p["interface"], p["port"], p["connected_to"]!.ToJsonString(), p["on"]!.ToJsonString(), p["speed"])).ToArray());
            Assert.Equal("nothing found", answer["to_check"]!.GetValue<string>());
            Assert.Contains("not the real cables", answer["note"]!.GetValue<string>());
        }

        [Fact]
        public void Each_check_names_its_port_once()
        {
            var a = Ports("Switch_A", 4);
            var b = Ports("Switch_B", 4);
            for (var i = 0; i < 4; i++) Connect(a[i], b[i]);
            a[0].Attributes["PortActivation"] = false;
            a[1].Attributes["TransmissionRateAndDuplex"] = "TP100MbpsFullDuplex";
            a[2].Attributes["TransmissionRateAndDuplex"] = "TP100MbpsFullDuplex";
            b[2].Attributes["TransmissionRateAndDuplex"] = "FO100MbpsFullDuplexLD";      // the same speed, another medium: nothing to say
            foreach (var p in new[] { a[0], a[1], a[2] }) p.Attributes["PortMonitoring"] = true;
            Ports("Alone", 1);
            Ports("Not_In_The_System", 1, inSystem: false);
            var answer = PortList("{\"only_to_check\":true}");
            Assert.Equal(new[]
            {
                "P1 (Port_1): this port is off, but has a partner in the topology: Switch_B, P1 (Port_1)",
                "P2 (Port_2): this port is set to 100 Mbit/s full duplex, its partner Switch_B, P2 (Port_2) to automatic",
                "P4 (Port_4): monitoring is off here, but on for 3 of the 4 connected ports of this station",
            }, answer["ports"]!.AsArray().Select(p => p!["port"] + ": " + Assert.Single(p["check"]!.AsArray())).ToArray());
            Assert.Equal("{\"io_system\":\"IO_1\",\"stations_with_partner\":\"2 of 3\",\"without\":[\"Alone\"]}", Assert.Single(answer["stations_without_partner"]!.AsArray())!.ToJsonString());
        }

        /// <summary>Bug 177: counted together, the stations of a system nobody drew a topology for were "left out" of the other one's.</summary>
        [Fact]
        public void Two_IO_systems_of_the_same_name_are_counted_apart()
        {
            var drawn = Enumerable.Range(0, 4).Select(i => Ports("Drawn_" + i, 1)[0]).ToList();
            Connect(drawn[0], drawn[1]);
            Connect(drawn[2], drawn[3]);
            var other = new IoSystem { Name = system.Name };
            for (var i = 0; i < 2; i++) ((DeviceItem)Ports("Never_drawn_" + i, 1)[0].Parent.Parent).Interface.IoConnectors[0].ConnectedToIoSystem = other;
            Assert.Null(PortList()["stations_without_partner"]);
        }

        [Fact]
        public void A_project_without_a_topology_is_not_full_of_warnings()
        {
            for (var i = 0; i < 5; i++) Ports("Station_" + i, 2);
            var answer = PortList();
            Assert.Null(answer["stations_without_partner"]);
            Assert.Equal("nothing found", answer["to_check"]!.GetValue<string>());
        }

        [Fact]
        public void What_a_port_lacks_is_not_available_and_never_off()
        {
            Ports("Panel", 1, true, ("TransmissionRateAndDuplex", "Something_New"), ("MediumAttachmentType", "FiberOptic"), ("CableLength", "Length100m"));
            Ports("Other", 1);
            Assert.Equal("not available", PortList()["ports"]![0]!["on"]!.GetValue<string>());
            var row = PortList("{\"station\":\"Panel\"}")["ports"]![0]!;
            Assert.Null(row["on"]);
            Assert.Contains("on", row["not_available"]!.AsArray().Select(x => x!.GetValue<string>()));
            Assert.Equal("Something_New (TIA Portal's own value)|fibre|100 m", row["speed"] + "|" + row["medium"] + "|" + row["cable_length"]);
        }

        [Fact]
        public void A_station_without_ports_and_one_that_does_not_answer_are_named()
        {
            Ports("Switch_A", 1);
            project.UngroupedDevicesGroup.Devices.Add(IoStation("Station_A", "192.168.0.10", 10));
            var answer = PortList();
            Assert.Equal("Station_A", Assert.Single(answer["stations_without_ports"]!.AsArray())!.GetValue<string>());
            Assert.Equal(0, PortList("{\"station\":\"Station_A\"}")["port_count"]!.GetValue<int>());
        }

        [Theory]
        [InlineData("Automatic", "automatic")]
        [InlineData("TP100MbpsFullDuplex", "100 Mbit/s full duplex")]
        [InlineData("X1000MbpsFullDuplex", "1000 Mbit/s full duplex")]
        [InlineData("AsyncFiber10MbpsHalfDuplex", "10 Mbit/s half duplex (fibre)")]
        [InlineData("POFPCF100MbpsFullDuplex", "100 Mbit/s full duplex (fibre)")]
        [InlineData("AUI10Mbps", "10 Mbit/s AUI")]
        [InlineData("None", "None (TIA Portal's own value)")]
        [InlineData(null, "not available")]
        public void Speeds_are_said_in_words(string? value, string words) => Assert.Equal(words, TiaMcpBridge.Tia.Ports.Speed(value!));

        /// <summary>A fibre port that nobody touched answers a cable, and TIA Portal shows none without a partner (V20, bug 171).</summary>
        [Fact]
        public void A_cable_is_named_only_where_the_port_has_a_partner()
        {
            var fibre = new (string, object)[] { ("MediumAttachmentType", "FiberOptic"), ("CableName", "FO_Standard_Cable_GP_50") };
            var a = Ports("Switch_A", 2, true, fibre);
            Connect(a[0], Ports("Switch_B", 1, true, fibre)[0]);
            var rows = PortList("{\"station\":\"Switch_A\"}")["ports"]!.AsArray();
            Assert.Contains("GP", rows[0]!["cable"]!.GetValue<string>());
            Assert.Null(rows[1]!["cable"]);
            Assert.Contains("cable", rows[1]!["not_available"]!.AsArray().Select(x => x!.GetValue<string>()));
            Assert.Equal("fibre", rows[1]!["medium"]!.GetValue<string>());
            var picture = PortPictures.Read(PortPictures.Stations(session).First(s => s.name == "Switch_A").device);
            Assert.Contains(("Cable", "not available"), picture.Ports[1].Settings);
            Assert.DoesNotContain(("Cable", "not available"), picture.Ports[0].Settings);
        }

        [Fact]
        public void The_app_gets_the_same_ports_as_plain_data()
        {
            var a = Ports("Switch_A", 2);
            var b = Ports("Switch_B", 1);
            Connect(a[1], b[0]);
            a[1].Attributes["PortActivation"] = false;
            var stations = PortPictures.Stations(session);
            var device = PortPictures.Read(stations.First(s => s.name == "Switch_A").device);
            Assert.Equal(new[] { "P1", "P2" }, device.Ports.Select(p => p.Label));
            var port = device.Ports[1];
            Assert.True(port.Off && port.Check);
            Assert.Equal("This port is off, but has a partner in the topology: Switch_B, P1 (Port_1).", Assert.Single(port.Checks));
            // the partner's key is the key of the port at the other end: that is how the app gets there
            var other = Assert.Single(PortPictures.Read(stations.First(s => s.name == "Switch_B").device).Ports);
            Assert.Equal(other.Key, port.PartnerKey);
            Assert.Equal(port.Key, other.PartnerKey);
            Assert.Contains(("Port", "Off"), port.Settings);
            Assert.Contains(("Speed and duplex", "Automatic"), port.Settings);
            Assert.Contains(("Cable length", "not available"), port.Settings);
        }

        /// <summary>As on a real 16-port switch (the owner, 2026-12-29): the ports in plug-in modules are not below the interface, and came last, as P4, P3, P1, P2.</summary>
        [Fact]
        public void Ports_of_plug_in_modules_belong_to_the_only_interface_and_all_are_in_order()
        {
            Ports("Switch_A", 12);
            var device = project.UngroupedDevicesGroup.Devices.Single(d => d.Name == "Switch_A");
            var items = device.DeviceItems.Single().DeviceItems.Single().DeviceItems.ToList();
            for (var i = 0; i < items.Count; i++) items[i].With("Label", "P" + (i + 5) + "R");
            foreach (var n in new[] { 4, 3, 1, 2 })
            {
                var item = device.Add(Item("Plug_" + n, "OrderNumber:6GK5 992-1AL00-8AA0", n + 1)).Add(Item("Port", null!, 1, builtIn: true).With("Label", "P" + n + "R"));
                item.Port = new NetworkPort(item);
            }
            var expected = Enumerable.Range(1, 16).Select(n => "P" + n + "R").ToArray();
            var rows = PortList("{\"station\":\"Switch_A\"}")["ports"]!.AsArray();
            Assert.Equal(expected.Select(p => "X1 " + p), rows.Select(p => p!["interface"] + " " + p["port"]!.GetValue<string>().Split(' ')[0]));
            // a module that is itself the port, and a communication module with an interface of its own
            var self = device.Add(Item("Plug_17", "OrderNumber:6GK5 992-1AL00-8AA0", 6).With("Label", "P17R"));
            self.Port = new NetworkPort(self);
            var cp = device.Add(Item("CP_1", "OrderNumber:6GK7 543-1AX00-0XE0/V3.0", 7));
            var pn = cp.Add(Item("Interface", null!, 1, builtIn: true).With("Label", "X1"));
            pn.Interface = Net("192.168.0.9", false);
            var at = pn.Add(Item("Port_1", null!, 1, builtIn: true).With("Label", "P18R"));
            at.Port = new NetworkPort(at);
            var picture = PortPictures.Read(device);
            Assert.Equal(expected.Append("P17R").Append("P18R"), picture.Ports.Select(p => p.Label));
            Assert.Equal("CP_1", Assert.Single(picture.Modules).Name);      // the ports are not drawn a second time as modules
        }

        /// <summary>As on a real ET 200SP (V20, 2026-12-30): the adapter in slot 127 holds the ports, the interface is in the head. The first drawing looked for it among the modules and was never used.</summary>
        [Theory]
        [InlineData("6ES7 193-6AR00-0AA0", true)]
        [InlineData("6ES7 193-6AF00-0AA0", false)]
        public void The_ET_200SP_head_is_drawn_by_the_adapter_that_holds_its_ports(string adapter, bool drawn)
        {
            var device = IoStation("Station_P", "192.168.0.40", 40);
            var plug = device.Add(Item("Adapter_1", "OrderNumber:" + adapter + "/V0.0", 127).With("TypeName", "BusAdapter"));
            foreach (var n in new[] { 1, 2 })
            {
                var item = plug.Add(Item("Port_" + n, null!, n, builtIn: true).With("Label", "P" + n + "R"));
                item.Port = new NetworkPort(item);
            }
            var picture = PortPictures.Read(device);
            Assert.Equal(new[] { "2", "3" }, picture.Modules.Select(m => m.Slot));
            Assert.Equal(new[] { adapter }, picture.PortParts);
            var layout = TiaMcpBridge.Viewer.DeviceLayout.Of(picture);
            Assert.Equal(drawn, layout.Shape.Spots != null);
            Assert.Equal(picture.Ports.Count, layout.Ports.Count);
        }

        [Theory]
        [InlineData("6ES7 131-6BF00-0CA0", "Input", 8, "DI", "%I20.")]
        [InlineData("6ES7 131-6BF00-0CA0", "Input", 8, "DI", "%I20.", "6ES7 193-6AF00-0AA0")]      // a head that only has its general shape
        [InlineData("6ES7 132-6BF00-0CA0", "Output", 8, "DQ", "%Q20.")]
        [InlineData("6ES7 131-6BF00-0CA0", "Input", 16, "DI", null)]              // with value status: not the one byte of the plain module
        public void The_digital_modules_of_the_ET_200SP_have_channel_n_on_terminal_n_plus_1(string article, string io, int bits, string printed, string? start, string adapter = "6ES7 193-6AR00-0AA0")
        {
            var device = IoStation("Station_P", "192.168.0.40", 40);
            var plug = device.Add(Item("Adapter_1", "OrderNumber:" + adapter + "/V0.0", 127).With("TypeName", "BusAdapter"));
            foreach (var n in new[] { 1, 2 })
            {
                var port = plug.Add(Item("Port_" + n, null!, n, builtIn: true).With("Label", "P" + n + "R"));
                port.Port = new NetworkPort(port);
            }
            for (var slot = 11; slot < 31; slot++)                                     // enough for a second row, where the modules are smaller
                device.Add(Item("Module_" + slot, "OrderNumber:" + article + "/V2.0", slot).With("TypeName", "8x24VDC HF")).Add(Item("Module_" + slot, null!, 1, builtIn: true).At(io, 20, bits));
            var picture = PortPictures.Read(device);
            var wires = picture.Ports.Where(p => p.On?.Slot == "11").ToList();
            Assert.Equal(Enumerable.Range(0, 8).Select(n => (printed + n, (n + 1).ToString(), start == null ? null : start + n)), wires.Select(p => (p.Label, p.Channels.Single().Pin, (string?)p.Channels.Single().Address)));
            var layout = TiaMcpBridge.Viewer.DeviceLayout.Of(picture);
            Assert.True(layout.Rails.Count > 1);
            Assert.All(layout.Ports.Where(p => p.port.Spot?.Terminal == true), p => Assert.True(p.box.W >= 29 && p.box.H >= 18, p.port.Label + " cannot be read"));
            Assert.All(layout.Modules.Where(m => int.Parse(m.module.Slot) > 10), m => Assert.True(layout.ShowsFront(m.module), m.module.Slot));
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            using (var chosen = DeviceShapesTests.Draw(layout, TiaMcpBridge.App.Theme.Light, 1.4f, wires[1]))
                if (!string.IsNullOrEmpty(folder) && start != null) chosen.Save(System.IO.Path.Combine(folder, printed + "8" + (layout.Shape.Spots == null ? "-general" : "") + ".png"));
#endif
        }

        [Fact]
        public void The_relay_module_has_an_address_for_each_channel_and_the_energy_meter_is_pressed_as_a_whole()
        {
            var device = IoStation("Station_P", "192.168.0.40", 40);
            var plug = device.Add(Item("Adapter_1", "OrderNumber:6ES7 193-6AR00-0AA0/V0.0", 127).With("TypeName", "BusAdapter"));
            foreach (var n in new[] { 1, 2 })
            {
                var port = plug.Add(Item("Port_" + n, null!, n, builtIn: true).With("Label", "P" + n + "R"));
                port.Port = new NetworkPort(port);
            }
            device.Add(Item("RQ_1", "OrderNumber:6ES7 132-6HD01-0BB1/V0.0", 11).With("TypeName", "RQ 4x120VDC/230VAC/5A NO ST")).Add(Item("RQ_1", null!, 1, builtIn: true).At("Output", 500, 8));
            device.Add(Item("Meter_1", "OrderNumber:6ES7 134-6PA20-0CU0/V6.0", 12).With("TypeName", "AI EnergyMeter 480VAC/RC HF")).Add(Item("Meter_1", null!, 1, builtIn: true).At("Input", 1000, 256).At("Output", 1000, 160));
            var picture = PortPictures.Read(device);
            var relays = picture.Ports.Where(p => p.On?.Slot == "11").ToList();
            Assert.Equal(new[] { ("RQ0+", "1", "%Q500.0"), ("RQ1+", "2", "%Q500.1"), ("RQ2+", "3", "%Q500.2"), ("RQ3+", "4", "%Q500.3") }, relays.Select(p => (p.Label, p.Channels.Single().Pin, p.Channels.Single().Address)));
            var meter = Assert.Single(picture.Ports, p => p.On?.Slot == "12");
            Assert.True(meter.IsModule);
            var layout = TiaMcpBridge.Viewer.DeviceLayout.Of(picture);
            Assert.True(layout.ShowsFront(relays[0].On) && layout.ShowsFront(meter.On));
            var (shown, box) = layout.Modules.Single(m => m.module == meter.On);
            var press = layout.Ports.Single(p => p.port == meter).box;
            Assert.All(shown.Front.Marks, m => Assert.False(press.Overlaps(TiaMcpBridge.Viewer.DeviceLayout.OnFront(shown.Front, box, m.Box)), m.Kind + " " + m.Text));
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            using (var chosen = DeviceShapesTests.Draw(layout, TiaMcpBridge.App.Theme.Light, 1.4f, relays[1]))
                if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "rqem.png"));
#endif
        }

        [Theory]
        [InlineData(56, 40, "%I200.0", "%I200.1", "%Q300.0")]
        [InlineData(48, 40, null, null, null)]                    // not the bytes of the manual: no address is shown
        [InlineData(56, 0, null, null, null)]
        public void The_terminals_of_the_fail_safe_power_module_have_the_addresses_of_its_manual(int inputs, int outputs, string? di0, string? di1, string? dq0)
        {
            var device = IoStation("Station_P", "192.168.0.40", 40);
            var plug = device.Add(Item("Adapter_1", "OrderNumber:6ES7 193-6AR00-0AA0/V0.0", 127).With("TypeName", "BusAdapter"));
            foreach (var n in new[] { 1, 2 })
            {
                var item = plug.Add(Item("Port_" + n, null!, n, builtIn: true).With("Label", "P" + n + "R"));
                item.Port = new NetworkPort(item);
            }
            var power = device.Add(Item("F-PM-E_1", "OrderNumber:6ES7 136-6PA00-0BC0/V2.0", 1).With("TypeName", "F-PM-E 24VDC/8A PPM ST"));
            var part = Item("F-PM-E_1", null!, 1, builtIn: true).With("Failsafe_FDestinationAddress", 101).At("Input", 200, inputs);
            power.Add(outputs == 0 ? part : part.At("Output", 300, outputs));
            var picture = PortPictures.Read(device);
            var wires = picture.Ports.Where(p => p.On?.Slot == "1").ToList();
            Assert.Equal(new[] { ("DI0", "1", di0), ("DI1", "2", di1), ("DQ0", "5", dq0) }, wires.Select(p => (p.Label, p.Channels.Single().Pin, (string?)p.Channels.Single().Address)));
            Assert.StartsWith("Terminal DI0 of slot 1, terminal 1 ", wires[0].InWords);
            Assert.Equal(dq0 == null ? new string[0] : new[] { dq0 }, PortPictures.SocketAt(device, wires[2].Key)!.Value.addresses);
            var layout = TiaMcpBridge.Viewer.DeviceLayout.Of(picture);
            Assert.True(layout.ShowsFront(wires[0].On));
            TiaMcpBridge.Viewer.Box At(int i) => layout.Ports.Single(p => p.port == wires[i]).box;
            Assert.True(At(0).Right <= At(1).X && At(0).Y == At(1).Y && At(2).X == At(0).X && At(2).Y > At(0).Bottom);
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = DeviceShapesTests.Draw(layout, palette, 1.4f, wires[1]))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "fpme" + (palette.Dark ? "-dark" : "") + ".png"));
#endif
        }

        [Fact]
        public void A_partner_whose_station_name_has_a_slash_is_named_in_full()
        {
            // TIA Portal's own name for a new S7-1500 station
            Connect(Ports("S71500/ET200MP station_1", 1)[0], Ports("Switch_B", 1)[0]);
            var row = PortList("{\"station\":\"Switch_B\"}")["ports"]![0]!;
            Assert.Equal("S71500/ET200MP station_1, P1 (Port_1)", Assert.Single(row["connected_to"]!.AsArray())!.GetValue<string>());
            var stations = PortPictures.Stations(session);
            var port = Assert.Single(PortPictures.Read(stations.First(s => s.name == "Switch_B").device).Ports);
            Assert.Contains(port.PartnerDevice, stations.Select(s => s.name));
        }

        /// <summary>A device as seen on V20 (tools/HwProbe find, 2026-12-29): the ports stand beside their masters, the numbers begin again in each.</summary>
        static Device Links()
        {
            const string gsd = "GSD:GSDML-LINKS.XML/";
            DeviceItem Sub(string type, int position, int subSlot, DeviceItem master) =>
                Item(type + "_" + position, gsd + "SM/" + type, position).With("TypeName", type).With("PnSubslotNumber", subSlot).With("Container", master);
            var device = new Device { Name = "Links_1", TypeIdentifier = gsd + "D" };
            device.Add(Item("Rack", gsd + "R/1", 0));
            var head = device.Add(Item("Links_1", gsd + "DAP/1", 0).With("TypeName", "DI6 IOL2"));
            var web = head.Add(Item("Options_1", gsd + "M/9", 9, true).With("TypeName", "Options"));
            var a = head.Add(Item("Device_1", gsd + "M/1", 1, true).With("TypeName", "Device"));
            var b = device.Add(Item("X6 IO-Link", gsd + "M/4", 4).With("TypeName", "X6 IO-Link"));
            device.Add(Sub("Deactivated", 2, 10, a));
            device.Add(Sub("Standard digital input", 1, 3, a));
            device.Add(Sub("IO-Link 2/2", 0, 2, a).At("Input", 6016, 16).At("Output", 6016, 16));
            device.Add(Sub("Web server", 0, 1, web));
            device.Add(Sub("IOL_I_SI", 0, 1, b).At("Input", 4414, 16));
            return device;
        }

        [Fact]
        public void IO_Link_ports_belong_to_their_master_and_come_by_sub_slot()
        {
            var found = TiaMcpBridge.Tia.IoLink.Of(Links());
            Assert.Equal(new[] { "Device_1 1: 2 3 10", "X6 IO-Link 4: 1" }, found.Masters.Select(m => m.Name + " " + m.Slot + ": " + string.Join(" ", m.Ports.Select(p => p.SubSlot))));
            Assert.Equal(new[] { "IO-Link 2/2", "Standard digital input", "Deactivated" }, found.Masters[0].Ports.Select(p => p.Set));
            Assert.Equal(new[] { false, false, true }, found.Masters[0].Ports.Select(p => p.Off));
            Assert.Equal(new[] { "%I6016…6017", "%Q6016…6017" }, found.Masters[0].Ports[0].Addresses);
            Assert.Empty(found.Unread);
        }

        [Fact]
        public void IO_Link_ports_that_cannot_be_read_are_said_and_a_power_supply_is_no_master()
        {
            var device = new Device { Name = "Rack_1" };
            var one = device.Add(Item("Master_1", "OrderNumber:6ES7 137-6BD00-0BA0/V2.2", 3).With("TypeName", "CM 4xIO-Link"));
            one.Add(Item("Master_1", null!, 1, true).With("PnSubslotNumber", 1).At("Input", 68, 256).At("Output", 68, 256)).Classification = "IoLinkModule";
            device.Add(Item("Supply_1", "GSD:GSDML-POWER.XML/M/1", 4).With("TypeName", "PS/3AC/24DC/40/IOL"));
            var lost = device.Add(Item("Lost_1", "GSD:GSDML-LINKS.XML/SM/1", 0).With("TypeName", "IOL_I_SI"));
            var found = TiaMcpBridge.Tia.IoLink.Of(device);
            Assert.Empty(found.Masters);
            Assert.Equal(2, found.Unread.Count);
            Assert.Contains("Master_1: TIA Portal gives the ports of this master only as one whole, not one by one (%I68…99, %Q68…99)", found.Unread);
            Assert.Contains(found.Unread, u => u.StartsWith("IOL_I_SI:"));
            Assert.StartsWith("IO-Link: ", TiaMcpBridge.Tia.PortPictures.Read(device).Note);
        }

        [Fact]
        public void A_Siemens_master_has_its_printed_port_numbers_and_a_GSD_device_without_ports_is_no_fault()
        {
            // as seen on V20 (tools/HwProbe iolink, 2026-12-29)
            var device = new Device { Name = "Eco_1" };
            var head = device.Add(Item("Eco_1", "OrderNumber:6ES7 148-6JG00-0BB0/V5.2", 0).With("TypeName", "ET 200eco PN 8IO-L 4xM12").With("ActivatePort1", true).With("ActivatePort2", false));
            head.Classification = "HM, CompactModule";
            var inside = head.Add(Item("8 IOL", null!, 1, true).With("TypeName", "8 IOL"));
            inside.Add(Item("IO-Link Master + DI 4 (Pin 2)", null!, 1, true).With("TypeName", "IO-Link Master").With("PnSubslotNumber", 1).At("Input", 10, 8));
            for (var n = 1; n <= 2; n++)
            {
                var port = inside.Add(Item("Port_" + n, null!, n + 1, true).With("TypeName", "IO-Link 2I + PQI").With("PnSubslotNumber", n + 1).With("ConfigurationWithoutS7PCT", n == 1));
                port.Classification = "IoLinkModule";
                port.At("Input", 10 + 3 * n, 24);
            }
            var master = Assert.Single(TiaMcpBridge.Tia.IoLink.Of(device).Masters);
            Assert.Equal(new[] { "1", "2" }, master.Ports.Select(p => p.Number));
            Assert.Equal(new[] { false, true }, master.Ports.Select(p => p.Off));
            Assert.Equal(new[] { false, true }, master.Ports.Select(p => p.Pct));
            Assert.Equal(new[] { "%I13…15" }, master.Ports[0].Addresses);
            // its own inputs (pin 2) are at no IO-Link port: they are behind the place for the whole housing (item 49)
            Assert.Equal(new[] { "IO-Link 0 P1", "IO-Link 0 P2", "I/O: 1 slot" }, TiaMcpBridge.Tia.PortPictures.Read(device).Ports.Select(p => p.Label));

            var empty = new Device { Name = "Links_2" };
            empty.Add(Item("Links_2", "GSD:GSDML-LINKS.XML/DAP/1", 0).With("TypeName", "DI6 IOL2"));
            Assert.Equal("Links_2: the name says IO-Link, but no IO-Link port is set up in the project", Assert.Single(TiaMcpBridge.Tia.IoLink.Of(empty).Unread));
        }

        [Theory]
        [InlineData("CPU", true)]
        [InlineData("CPU, CompactModule", true)]
        [InlineData("HM, CompactModule", false)]
        [InlineData("None", false)]
        public void A_kind_is_found_beside_another(string classification, bool cpu)
        {
            var item = Item("X", "OrderNumber:X", 0);
            item.Classification = classification;
            Assert.Equal(cpu, TiaMcpBridge.Tia.Hardware.IsA(item, "CPU"));
        }

        [Fact]
        public void The_drawing_has_IO_Link_ports_as_ports_and_not_as_modules()
        {
            var picture = TiaMcpBridge.Tia.PortPictures.Read(Links());
            Assert.Equal(new[] { "X6 IO-Link" }, picture.Modules.Select(m => m.Name));
            Assert.Equal(new[] { "IO-Link 1.2", "IO-Link 1.3", "IO-Link 1.10", "IO-Link X6" }, picture.Ports.Select(p => p.Label));
            Assert.Contains(("Set to", "IO-Link 2/2"), picture.Ports[0].Settings);
            Assert.Equal("Port IO-Link 1.2, set to IO-Link 2/2", picture.Ports[0].InWords);
            Assert.Null(picture.Note);
            var layout = TiaMcpBridge.Viewer.DeviceLayout.Of(picture);
            // the built-in master is the device itself, the other one a module beside it
            Assert.Equal(new[] { true, true, true, false }, picture.Ports.Select(p => p.On == null));
            Assert.Same(picture.Modules[0], picture.Ports[3].On);
            var boxes = layout.Ports.Select(p => p.box).ToList();
            Assert.All(boxes, x => Assert.True(x.Bottom < layout.Height && x.Right < layout.Width));
            Assert.All(boxes, x => Assert.Single(boxes, y => y.Overlaps(x)));
            Assert.Equal(new[] { true, true, true, false }, picture.Ports.Select(p => layout.Ports.Single(x => x.port == p).box.Inside(layout.Head)));
            Assert.True(layout.Ports.Single(p => p.port == picture.Ports[3]).box.Inside(layout.Modules.Single().box));
        }

        [Fact]
        public void Modules_and_sockets_come_by_slot_and_a_socket_has_its_printed_name_only_when_it_is_sure()
        {
            const string gsd = "GSD:GSDML-LINKS.XML/";
            Device Block(params (int slot, string type, string name, int ports)[] masters)
            {
                var device = new Device { Name = "Block_1", TypeIdentifier = gsd + "D" };
                device.Add(Item("Block_1", gsd + "DAP/1", 0).With("TypeName", "DIO4 IOL2"));
                foreach (var (slot, type, name, ports) in masters)
                {
                    var master = device.Add(Item(name, gsd + "M/" + slot, slot).With("TypeName", type));
                    for (var i = 1; i <= ports; i++) device.Add(Item("IOL_" + slot + i, gsd + "SM/1", i).With("TypeName", "IO-Link 2/2").With("PnSubslotNumber", i).With("Container", master));
                }
                return device;
            }
            var picture = TiaMcpBridge.Tia.PortPictures.Read(Block((5, "X7 IO-Link", "X7 IO-Link", 1), (4, "X6 IO-Link", "X1 my name", 1), (10, "IO-Link", "X9 IO-Link_1", 1), (9, "X8 IO-Link", "Two", 2)));
            Assert.Equal(new[] { "4", "5", "9", "10" }, picture.Modules.Select(m => m.Slot));
            Assert.Equal(new[] { "IO-Link X6", "IO-Link X7", "IO-Link 9.1", "IO-Link 9.2", "IO-Link X9" }, picture.Ports.Select(p => p.Label));
            Assert.Contains(("Master", "X1 my name, slot 4"), picture.Ports[0].Settings);
            Assert.StartsWith("IO-Link 4.1 ", picture.Ports[0].Key);                          // the key stays as it was
            Assert.Equal(new[] { "IO-Link 4.1", "IO-Link 5.1" }, TiaMcpBridge.Tia.PortPictures.Read(Block((4, "X6 IO-Link", "A", 1), (5, "X6 IO-Link", "B", 1))).Ports.Select(p => p.Label));
        }

        [Fact]
        public void A_plugged_submodule_has_the_slot_of_its_module()
        {
            var slots = TiaMcpBridge.Tia.Hardware.ModulesOf(Links()).Where(m => !m.IsRack).Select(m => m.Slot).ToList();
            Assert.Equal(new[] { "0", "1.10", "1.3", "1.2", "4", "4.1", "9.1" }, slots);
        }

        [Fact]
        public void The_rail_is_not_drawn_as_a_module()
        {
            Assert.True(PortPictures.IsRail(new Hardware.Module { Item = Item("Rail_0", "OrderNumber:6ES7 590-1AF30-0AA0", 0) }));
            Assert.False(PortPictures.IsRail(new Hardware.Module { Item = Item("DI_1", "OrderNumber:6ES7 521-1BL00-0AB0/V2.1", 2) }));
        }

        [Theory]
        [InlineData(true, "6ES7 516-3FN02-0AB0", 5, 3, "Controller")]
        [InlineData(false, "6GK5 208-0BA00-2AC2", 1, 8, "Switch")]
        [InlineData(false, "6SL3 210-1KE11", 2, 2, "Drive")]
        [InlineData(false, "6ES7 155-6AU01-0CN0", 0, 2, "IoStation")]
        [InlineData(false, null, 4, 2, "IoStation")]
        [InlineData(false, null, 0, 16, "Switch")]
        [InlineData(false, null, 0, 2, "Other")]
        public void Each_device_gets_one_of_the_five_shapes(bool cpu, string? article, int modules, int ports, string kind) =>
            Assert.Equal(kind, PortPictures.KindOf(cpu, article!, modules, ports).ToString());

        [Fact]
        public void A_project_without_devices_says_so() => Assert.Contains("no devices", Hw()["note"]!.GetValue<string>());
    }
}
