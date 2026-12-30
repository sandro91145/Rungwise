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
    /// <summary>tia_set_network (backlog item 26, step 2), on interfaces that take nearly everything, as V20 and V21 do (tools/HwProbe names).</summary>
    public class NetworkSettingsTests : IDisposable
    {
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly Subnet subnet = new Subnet { Name = "Net_1" };
        readonly IoSystem system = new IoSystem { Name = "Io_1" };
        readonly NetworkNode cpu, x2, et1, et2;

        public NetworkSettingsTests()
        {
            OpennessRuntime.ConfiguredDll = Path.Combine(AppContext.BaseDirectory, "Siemens.Engineering.dll");
            Late.CallStatic(OpennessRuntime.RequireType("Siemens.Engineering.TiaPortal"), "ResetSimulation");
            Directory.CreateDirectory(workDir);
            Backups.Root = Path.Combine(workDir, "backups");
            ActivityJournal.FilePath = Path.Combine(workDir, "activity.jsonl");
            Staging.Root = Path.Combine(workDir, "staging");
            server = new McpServer(ToolCatalog.Build(session, readOnly: false), ToolCatalog.Instructions);
            Call("tia_connect", new JsonObject { ["mode"] = "start", ["with_ui"] = false });
            Call("tia_create_project", new JsonObject { ["directory"] = workDir, ["name"] = "Line1" });
            cpu = Interface(Station("PLC_1", "CPU"), "X1", "192.168.0.1", "plc-1", subnet, controls: true);
            x2 = Interface(((Siemens.Engineering.Project)session.Project).UngroupedDevicesGroup.Devices[0].DeviceItems.First(), "X2", "10.0.0.1", "plc-1-x2", null);
            et1 = Interface(Station("ET_1", "HM"), "X1", "192.168.0.2", "et_1", subnet, controlled: true);
            et2 = Interface(Station("ET_2", "HM"), "X1", "192.168.0.3", "et_2", subnet, controlled: true);
            Staging.Forced = false;
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        DeviceItem Station(string name, string kind)
        {
            var device = new Device { Name = name, TypeIdentifier = "System:Device" };
            ((Siemens.Engineering.Project)session.Project).UngroupedDevicesGroup.Devices.Add(device);
            return device.Add(new DeviceItem { Name = name, TypeIdentifier = "OrderNumber:X/V1.0", PositionNumber = 1, Classification = kind });
        }

        NetworkNode Interface(DeviceItem head, string label, string ip, string name, Subnet on, bool controls = false, bool controlled = false)
        {
            var node = new NetworkNode { ConnectedSubnet = on };
            foreach (var (key, value) in new (string, object)[] { ("NodeType", "Ethernet"), ("Address", ip), ("SubnetMask", "255.255.255.0"), ("IpProtocolSelection", "Project"), ("UseRouter", false),
                                                                  ("PnDeviceName", name), ("PnDeviceNameConverted", name.Replace("_", "xb")), ("PnDeviceNameAutoGeneration", true), ("Automatic name (tests)", name) })
                node.Attributes[key] = value;
            var net = new NetworkInterface();
            net.Nodes.Add(node);
            if (controls) net.IoControllers.Add(new IoController { IoSystem = system });
            net.IoConnectors.Add(new IoConnector { ConnectedToIoSystem = controlled ? system : null });
            head.Add(new DeviceItem { Name = "PROFINET interface " + label, IsBuiltIn = true }.With("Label", label)).Interface = net;
            return node;
        }

        (bool error, string text) Raw(string tool, JsonObject args)
        {
            var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = args } };
            var result = JsonNode.Parse(server.HandleLine(request.ToJsonString())!.ToJsonString())!["result"]!;
            return (result["isError"]?.GetValue<bool>() ?? false, result["content"]![0]!["text"]!.GetValue<string>());
        }

        JsonNode Call(string tool, JsonObject args)
        {
            var (error, text) = Raw(tool, args);
            Assert.False(error, tool + " failed: " + text);
            return JsonNode.Parse(text);
        }

        static JsonObject Args(string station, string ip = null, string mask = null, string name = null, string at = null)
        {
            var o = new JsonObject { ["station"] = station };
            foreach (var (key, value) in new[] { ("ip", ip), ("mask", mask), ("profinet_name", name), ("interface", at) }) if (value != null) o[key] = value;
            return o;
        }

        JsonNode Set(JsonObject args) => Call("tia_set_network", args);
        string All() => string.Join("\n", new[] { cpu, x2, et1, et2 }.Select(n => string.Join(" ", n.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + a.Value))));

        void Refused(string expected, JsonObject args, string tool = "tia_set_network")
        {
            var before = All();
            var (error, text) = Raw(tool, args);
            Assert.True(error, text);
            Assert.Contains(expected, text);
            Assert.DoesNotContain("may have changed part of it", text);        // bug 178: it was read again and is as before
            Assert.Equal(before, All());
        }

        [Fact]
        public void Address_and_name_are_written_and_the_answer_shows_old_and_new()
        {
            var done = Set(Args("ET_1", ip: " 192.168.0.20 ", name: "Conveyor_1"));
            Assert.Equal(("192.168.0.20", "Conveyor_1", false), (et1.Attributes["Address"], et1.Attributes["PnDeviceName"], et1.Attributes["PnDeviceNameAutoGeneration"]));
            Assert.Equal("192.168.0.2 -> 192.168.0.20", done["change"]!["IP address"]!.GetValue<string>());
            Assert.Equal("et_1 -> Conveyor_1", done["change"]!["PROFINET device name"]!.GetValue<string>());
            Assert.Equal("conveyorxb1", done["name_on_the_device"]!.GetValue<string>());
            Assert.Contains("automatic before: profinet_name='(automatic)'", done["undo"]!.GetValue<string>());
            Assert.Contains("3 read before and after", done["other_interfaces"]!.GetValue<string>());
            Assert.Contains("only when the user downloads", done["next"]!.GetValue<string>());
            var kept = JsonNode.Parse(File.ReadAllLines(done["old_values"]!.GetValue<string>()).Single())!;
            Assert.Equal(("ET_1", "192.168.0.2", "et_1", "True"), (kept["station"]!.GetValue<string>(), kept["Address"]!.GetValue<string>(), kept["PnDeviceName"]!.GetValue<string>(), kept["PnDeviceNameAutoGeneration"]!.GetValue<string>()));
            Refused("has these settings already", Args("ET_1", ip: "192.168.0.20"));
            var plain = Set(Args("ET_1", name: "conveyor-1"));
            Assert.Null(plain["name_on_the_device"]);
            Assert.Null(plain["notes"]);
        }

        [Fact]
        public void What_TIA_Portal_would_take_although_it_is_wrong_is_refused()
        {
            Refused("Give at least one", Args("ET_1"));
            foreach (var bad in new[] { "300.1.1.1", "192.168.0", "192.168.0.010", "192.168.0.x" }) Refused("is not an IP address", Args("ET_1", ip: bad));
            Refused("taken by 'ET_2' X1", Args("ET_1", ip: "192.168.0.3"));
            Refused("the address of the network itself", Args("ET_1", ip: "192.168.0.0"));
            Refused("the broadcast address", Args("ET_1", ip: "192.168.0.255"));
            Refused("is not an address for a device", Args("ET_1", ip: "224.0.0.5"));
            Refused("not in the network of its controller 'PLC_1' X1", Args("ET_1", ip: "10.20.30.40"));
            Refused("its subnet mask is the one of the controller", Args("ET_1", mask: "255.255.0.0"));
            foreach (var bad in new[] { "255.0.255.0", "0.0.0.0", "255.255.255.255" }) Refused("is not a subnet mask", Args("PLC_1", mask: bad, at: "X2"));
            Refused("name 'ET_2' is taken by 'ET_2' X1", Args("ET_1", name: "ET_2"));
            foreach (var bad in new[] { "a..b", new string('a', 64), string.Join(".", Enumerable.Repeat("abcdefghij", 25)) }) Refused("is not a PROFINET device name", Args("ET_1", name: bad));
            Refused("Give 'interface' as one of: X1, X2", Args("PLC_1", ip: "192.168.0.9"));
            Refused("has no Ethernet interface 'X7'", Args("PLC_1", ip: "192.168.0.9", at: "X7"));
            et1.Attributes["IpProtocolSelection"] = "ViaOtherPath";
            Refused("is not set in the project (ViaOtherPath)", Args("ET_1", ip: "192.168.0.9"));
        }

        [Fact]
        public void A_controller_is_not_moved_to_another_network_because_its_devices_would_follow()
        {
            Refused("would change the addresses of its 2 device(s) too", Args("PLC_1", ip: "10.20.30.40", at: "X1"));
            Refused("would change the addresses of its 2 device(s) too", Args("PLC_1", mask: "255.255.0.0", at: "X1"));
            Set(Args("PLC_1", ip: "192.168.0.9", at: "x1"));                                        // the same network: nothing follows
            Assert.Equal("192.168.0.9", cpu.Attributes["Address"]);
            Set(Args("PLC_1", ip: "172.16.5.1", mask: "255.255.0.0", at: "X2"));                    // no devices there
            Assert.Equal(("172.16.5.1", "255.255.0.0"), (x2.Attributes["Address"], x2.Attributes["SubnetMask"]));
        }

        [Fact]
        public void Two_controllers_with_an_IO_system_of_the_same_name_are_not_mixed_up()
        {
            // TIA Portal calls each one "PROFINET IO-System"; here the second controller is in another network of the same subnet
            var other = new IoSystem { Name = system.Name };
            var plc2 = Interface(Station("PLC_2", "CPU"), "X1", "10.1.1.1", "plc-2", subnet);
            var et3 = Interface(Station("ET_3", "HM"), "X1", "10.1.1.2", "et_3", subnet);
            var parts = ((Siemens.Engineering.Project)session.Project).UngroupedDevicesGroup.Devices.SelectMany(d => d.DeviceItems).SelectMany(i => i.DeviceItems).Where(i => i.Interface != null).ToList();
            parts.Single(i => i.Interface.Nodes.Contains(plc2)).Interface.IoControllers.Add(new IoController { IoSystem = other });
            parts.Single(i => i.Interface.Nodes.Contains(et3)).Interface.IoConnectors[0].ConnectedToIoSystem = other;

            Set(Args("ET_3", ip: "10.1.1.20"));
            Assert.Equal("10.1.1.20", et3.Attributes["Address"]);
            Refused("not in the network of its controller 'PLC_2' X1", Args("ET_3", ip: "192.168.0.30"));
            Refused("not in the network of its controller 'PLC_1' X1", Args("ET_1", ip: "10.1.1.30"));
            Refused("its 1 device(s) too, e.g. 'ET_3' X1", Args("PLC_2", ip: "10.9.9.1"));
        }

        [Fact]
        public void When_something_else_changes_the_old_values_are_put_back()
        {
            et1.Written = (name, value) => { if (name == "Address") et2.Attributes["Address"] = (string)value == "192.168.0.2" ? "192.168.0.3" : "192.168.0.99"; };
            Refused("it changed something else: 'ET_2' X1 Address from 192.168.0.3 to 192.168.0.99", Args("ET_1", ip: "192.168.0.20", name: "new-name"));
            et1.Written = (name, value) => { if (name == "PnDeviceName" && (string)value == "new-name") et1.Attributes["PnDeviceNameConverted"] = "etxb2"; };
            Refused("converted for the device it is the name of 'ET_2' X1", Args("ET_1", name: "new-name"));
            et1.Written = (name, value) => { if (name == "PnDeviceName" && (string)value == "new-name") throw new InvalidOperationException("busy"); };
            Refused("TIA Portal did not take it", Args("ET_1", ip: "192.168.0.20", name: "new-name"));
            et1.Written = (name, value) => et2.Attributes["Address"] = "192.168.0.99";
            var (error, text) = Raw("tia_set_network", Args("ET_1", ip: "192.168.0.20"));
            Assert.True(error, text);
            Assert.Contains("the old values could not all be put back ('ET_2' X1 Address", text);
            Assert.Contains("close the project without saving", text);
        }

        [Fact]
        public void A_station_with_a_safety_side_is_left_alone()
        {
            var station = ((Siemens.Engineering.Project)session.Project).UngroupedDevicesGroup.Devices.First(d => d.Name == "ET_1");
            station.Add(new DeviceItem { Name = "F_1", TypeIdentifier = "OrderNumber:F", PositionNumber = 2 }.With("Failsafe_FDestinationAddress", 7));
            Refused("'ET_1' has a safety side: 'F_1' in it is fail-safe", Args("ET_1", ip: "192.168.0.20"));
            Refused("'ET_1' has a safety side", Args("ET_1", name: "new-name"));
            Set(Args("ET_2", ip: "192.168.0.20"));                                                  // another station of the same IO system
        }

        [Fact]
        public void In_review_it_waits_and_is_checked_again_when_it_is_applied()
        {
            Staging.Forced = true;
            var before = All();
            var waits = Set(Args("ET_1", ip: "192.168.0.20", name: "Conveyor_1"));
            Assert.Equal(before, All());
            Assert.EndsWith("'ET_1' X1: IP address 192.168.0.2 -> 192.168.0.20, PROFINET device name et_1 -> Conveyor_1", waits["pending_change"]!["summary"]!.GetValue<string>());
            Refused("192.168.0.20 waits for review for 'ET_1' X1", Args("ET_2", ip: "192.168.0.20"));
            Refused("waits for review for 'ET_1' X1", Args("ET_2", name: "conveyor_1"));
            var item = Staging.List(pendingOnly: true).Single();
            var page = NetworkSettings.Preview(session, NetworkSettings.Plan.Read(Staging.Payload(item)));
            Assert.Contains("PROFINET device name  :  et_1  (automatic)", page.before);
            Assert.Contains("IP address  :  192.168.0.20", page.after);
            Assert.Contains("as TIA Portal converts it", page.after);
#if NETFRAMEWORK
            var shown = TiaMcpBridge.App.PendingPreview.Build(session, item);
            Assert.Equal((null, page.before, page.after), (shown.Error, shown.BeforeText, shown.AfterText));
#endif
            et2.Attributes["Address"] = "192.168.0.20";                                             // taken by hand meanwhile
            Refused("taken by 'ET_2' X1", new JsonObject { ["id"] = item.Id }, "tia_apply_pending_change");
            et2.Attributes["Address"] = "192.168.0.3";
            var again = Set(Args("ET_1", ip: "192.168.0.21"));
            Call("tia_apply_pending_change", new JsonObject { ["id"] = again["pending_change"]!["id"]!.GetValue<string>() });
            Assert.Equal("192.168.0.21", et1.Attributes["Address"]);
        }

        [Fact]
        public void An_automatic_name_comes_back_completely()
        {
            var before = All();
            Refused("has these settings already", Args("ET_1", name: "(automatic)"));
            Set(Args("ET_1", ip: "192.168.0.20", name: "Conveyor_1"));
            var back = Set(Args("ET_1", ip: "192.168.0.2", name: "(automatic)"));
            Assert.Equal(before, All());
            Assert.Equal("et_1", back["profinet_name"]!.GetValue<string>());
            Assert.Equal("Conveyor_1 -> (automatic)", back["change"]!["PROFINET device name"]!.GetValue<string>());
            Assert.Null(back["notes"]);
            Set(Args("ET_1", name: "conveyor-1"));
            et1.Attributes["Automatic name (tests)"] = "et_2";                                      // what TIA Portal would make is taken: seen after writing
            Refused("it is the name of 'ET_2' X1", Args("ET_1", name: "(automatic)"));
        }

        [Fact]
        public void Nothing_is_written_when_the_old_values_cannot_be_saved()
        {
            var file = Path.Combine(workDir, "network-settings-before.jsonl");
            Directory.CreateDirectory(file);                                                        // a folder where the file would be
            Refused("Nothing was changed: the old values could not be saved first", Args("ET_1", ip: "192.168.0.20"));
        }

        [Fact]
        public void What_the_user_has_to_know_is_a_note()
        {
            x2.Attributes["UseRouter"] = true;
            x2.Attributes["RouterAddress"] = "10.0.0.254";
            var notes = Set(Args("PLC_1", ip: "192.168.0.2", at: "X2"))["notes"]!.ToJsonString();
            Assert.Contains("The router 10.0.0.254 is not in the new network", notes);
            Assert.Contains("not in the same subnet of the project: 'ET_1' X1", notes.Replace("\\u0027", "'"));
        }
    }
}
