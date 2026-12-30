using System;
using System.Collections.Generic;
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
    /// <summary>tia_set_io_system (backlog item 26, step 3), on connectors that behave as V20 and V21 do (tools/HwProbe iosystem).</summary>
    public class IoSystemsTests : IDisposable
    {
        sealed class Place { public Device Device; public NetworkNode Node; public IoConnector Connector; public NetworkInterface Net; public DeviceItem Di; }

        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly Subnet one = new Subnet { Name = "Net_1" }, two = new Subnet { Name = "Net_2" };
        readonly IoSystem io1 = new IoSystem { Name = "PROFINET IO-System" }, io2 = new IoSystem { Name = "PROFINET IO-System" };      // TIA Portal gives both the same name
        readonly Place plc1, plc2, et1, et2, loose;
        readonly List<Place> all = new List<Place>();

        public IoSystemsTests()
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
            plc1 = Station("PLC_1", "CPU", "192.168.0.1", one, io1);
            plc2 = Station("PLC_2", "CPU", "10.1.1.1", two, io2);
            et1 = Station("ET_1", "HM", "192.168.0.2", one, start: 0);
            et2 = Station("ET_2", "HM", "192.168.0.3", one, start: 10);
            loose = Station("ET_3", "HM", "192.168.0.1", null, start: -1);
            loose.Connector.Joined = () => { if (loose.Di.Addresses.First().StartAddress < 0) loose.Di.Addresses.First().StartAddress = 20; };
            foreach (var (p, n) in new[] { (et1, 77), (et2, 1) }) { p.Connector.ConnectedToIoSystem = io1; p.Connector.PnDeviceNumber = n; }
            Staging.Forced = false;
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        Place Station(string name, string kind, string ip, Subnet subnet, IoSystem controls = null, int start = 0)
        {
            var place = new Place { Device = new Device { Name = name, TypeIdentifier = "System:Device" }, Node = new NetworkNode(), Net = new NetworkInterface() };
            ((Siemens.Engineering.Project)session.Project).UngroupedDevicesGroup.Devices.Add(place.Device);
            var head = place.Device.Add(new DeviceItem { Name = name, TypeIdentifier = "OrderNumber:X/V1.0", PositionNumber = 0, Classification = kind });
            foreach (var (key, value) in new (string, object)[] { ("NodeType", "Ethernet"), ("Address", ip), ("SubnetMask", "255.255.255.0"), ("IpProtocolSelection", "Project"), ("UseRouter", false),
                                                                  ("PnDeviceName", name.ToLowerInvariant()), ("PnDeviceNameConverted", name.ToLowerInvariant().Replace("_", "xb")), ("PnDeviceNameAutoGeneration", true) })
                place.Node.Attributes[key] = value;
            place.Node.ConnectedSubnet = subnet;
            place.Net.Nodes.Add(place.Node);
            place.Net.IoConnectors.Add(place.Connector = new IoConnector { Node = place.Node });
            if (controls != null) { controls.Controller = place.Node; place.Net.IoControllers.Add(new IoController { IoSystem = controls }); }
            head.Add(new DeviceItem { Name = "PROFINET interface", IsBuiltIn = true }.With("Label", "X1")).Interface = place.Net;
            if (kind == "HM") place.Di = place.Device.Add(new DeviceItem { Name = "DI_1", TypeIdentifier = "OrderNumber:DI/V1.0", PositionNumber = 1 }.At("Input", start, 16));
            all.Add(place);
            return place;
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

        static JsonObject Args(string station, string controller, int? number = null, bool leave = false, string at = null, string where = null)
        {
            var o = new JsonObject { ["station"] = station, ["controller"] = controller };
            if (number != null) o["device_number"] = number;
            if (leave) o["leave_subnet"] = true;
            if (at != null) o["interface"] = at;
            if (where != null) o["controller_interface"] = where;
            return o;
        }

        JsonNode Set(JsonObject args) => Call("tia_set_io_system", args);

        /// <summary>Everything of every station; the IO system by its controller, because the names are alike.</summary>
        string All() => string.Join("\n", all.Select(p => p.Device.Name + " " + string.Join(" ", p.Node.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + a.Value)) +
            " subnet=" + p.Node.ConnectedSubnet?.Name + " io=" + (p.Connector.ConnectedToIoSystem == io1 ? "1" : p.Connector.ConnectedToIoSystem == io2 ? "2" : "none") +
            (p.Connector.ConnectedToIoSystem == null ? "" : " " + string.Join(" ", p.Connector.GetAttributeInfos().Skip(1).Select(i => i.Name + "=" + p.Connector.GetAttribute(i.Name)))) + " start=" + p.Di?.Addresses.First().StartAddress));

        void Refused(string expected, JsonObject args, string tool = "tia_set_io_system")
        {
            var before = All();
            var (error, text) = Raw(tool, args);
            Assert.True(error, text);
            Assert.Contains(expected, text);
            Assert.DoesNotContain("may have changed part of it", text);        // bug 178: it was read again and is as before
            Assert.Equal(before, All());
        }

        [Fact]
        public void A_loose_device_joins_and_leaves_again()
        {
            var before = All();
            var done = Set(Args("ET_3", "PLC_1"));
            Assert.Same(io1, loose.Connector.ConnectedToIoSystem);
            Assert.Same(one, loose.Node.ConnectedSubnet);
            var change = done["change"]!;
            Assert.Equal("none -> 'PROFINET IO-System' of 'PLC_1' X1", change["IO system"]!.GetValue<string>());
            Assert.Equal(("none -> 2", "none -> Net_1", "192.168.0.1 -> 192.168.0.4", "none -> %I20…21"),
                (change["device number"]!.GetValue<string>(), change["subnet"]!.GetValue<string>(), change["IP address"]!.GetValue<string>(), change["I/O addresses"]!.GetValue<string>()));
            Assert.Contains("leave_subnet=true", done["undo"]!.GetValue<string>());
            var kept = JsonNode.Parse(File.ReadAllLines(done["old_values"]!.GetValue<string>()).Single())!;
            Assert.Equal(("ET_3", "192.168.0.1", null), (kept["station"]!.GetValue<string>(), kept["Address"]!.GetValue<string>(), kept["io"]!["io_system"]?.GetValue<string>()));
            Refused("is in this IO system already", Args("ET_3", "PLC_1"));

            Set(Args("ET_3", "(none)", leave: true));
            Call("tia_set_network", new JsonObject { ["station"] = "ET_3", ["ip"] = "192.168.0.1" });
            Assert.Equal(before.Replace("start=-1", "start=20"), All());                           // only the I/O addresses stay
            Refused("is in no IO system", Args("ET_3", "(none)"));
        }

        [Fact]
        public void To_the_other_controller_and_back_as_the_answer_says()
        {
            et1.Connector.SetAttribute("PnUpdateTimeAutoCalculation", false);
            et1.Connector.SetAttribute("PnUpdateTime", 8000000L);
            var before = All();
            var done = Set(Args("ET_1", "PLC_2"));
            Assert.Same(io2, et1.Connector.ConnectedToIoSystem);
            Assert.Equal(("10.1.1.2", 1), (et1.Node.Attributes["Address"], et1.Connector.PnDeviceNumber));
            Assert.Equal("77 -> 1", done["change"]!["device number"]!.GetValue<string>());
            var notes = done["notes"]!.ToJsonString().Replace("\\u0027", "'");
            Assert.Contains("Tags of 'PLC_1' on %I0", notes);
            Assert.Contains("Its device number 77 is not kept; TIA Portal gives a free one.", notes);
            Assert.Null(done["change"]!["PnUpdateTime"]);                                            // V21: hidden while it is out, there again after it
            Assert.Contains("controller='PLC_1', controller_interface='X1', device_number=77", done["undo"]!.GetValue<string>());
            Set(Args("ET_1", "PLC_1", number: 77, where: "X1"));
            Assert.Equal(before, All());
        }

        [Fact]
        public void What_TIA_Portal_would_take_although_it_is_wrong_is_refused()
        {
            Refused("the device number 77 is taken by 'ET_1' X1 in this IO system", Args("ET_3", "PLC_1", number: 77));
            Refused("Taken: 1, 77.", Args("ET_3", "PLC_1", number: 1));
            Refused("0 is not a device number", Args("ET_3", "PLC_1", number: 0));
            Refused("is a PLC", Args("PLC_2", "PLC_1"));
            Refused("'ET_2' has no IO system", Args("ET_1", "ET_2"));
            Refused("no Ethernet interface that can go into an IO system 'X7'", Args("ET_3", "PLC_1", at: "X7"));
            Refused("no IO system at an interface 'X2'", Args("ET_3", "PLC_1", where: "X2"));
            Refused("go with a controller", Args("ET_1", "(none)", number: 5));
            Refused("goes with controller='(none)' only", Args("ET_3", "PLC_1", leave: true));
            loose.Node.Attributes["PnDeviceNameConverted"] = "etxb2";
            Refused("is taken by 'ET_2' X1 in the subnet 'Net_1'", Args("ET_3", "PLC_1"));
            et1.Net.IoConnectors.Add(new IoConnector { Node = et1.Node, ConnectedToIoSystem = io2 });
            Refused("is shared by 2 IO systems", Args("ET_1", "(none)"));
        }

        [Fact]
        public void When_something_else_changes_the_device_goes_back_with_its_own_settings()
        {
            et1.Connector.SetAttribute("PnUpdateTimeAutoCalculation", false);
            et1.Connector.SetAttribute("PnUpdateTime", 8000000L);
            et1.Connector.SetAttribute("PnWatchdogFactor", 5);
            et1.Connector.Joined = () => plc2.Node.Attributes["Address"] = et1.Connector.ConnectedToIoSystem == io2 ? "10.1.1.9" : "10.1.1.1";
            Refused("it changed something else: 'PLC_2' X1 Address from 10.1.1.1 to 10.1.1.9", Args("ET_1", "PLC_2"));
            et1.Connector.Joined = () => et2.Di.Addresses.First().StartAddress = et1.Connector.ConnectedToIoSystem == io2 ? 50 : 10;
            Refused("'ET_2' slot 1 'DI_1' input from 10 to 50", Args("ET_1", "PLC_2"));
            et1.Connector.Joined = () => et2.Connector.PnDeviceNumber = et1.Connector.ConnectedToIoSystem == io2 ? 9 : 1;
            Refused("'ET_2' X1 PnDeviceNumber from 1 to 9", Args("ET_1", "PLC_2"));
            et1.Connector.Joined = () => { if (et1.Connector.ConnectedToIoSystem == io2) { et1.Di.Addresses.First().StartAddress = 90; throw new InvalidOperationException("busy"); } };
            Refused("TIA Portal did not take it", Args("ET_1", "PLC_2"));                           // its own I/O address is put back too
            et1.Connector.Joined = () => et2.Di.Addresses.First().StartAddress = 50;
            var (error, text) = Raw("tia_set_io_system", Args("ET_1", "PLC_2"));
            Assert.True(error, text);
            Assert.Contains("not everything could be put back ('ET_2' slot 1 'DI_1' input from 10 to 50)", text);
            Assert.Contains("close the project without saving", text);
        }

        [Fact]
        public void A_device_with_a_safety_side_is_refused_beside_every_controller()
        {
            loose.Device.Add(new DeviceItem { Name = "F_1", TypeIdentifier = "OrderNumber:F", PositionNumber = 2 }.With("Failsafe_FDestinationAddress", 7));
            Refused("'ET_3' has a safety side: 'F_1' in it is fail-safe", Args("ET_3", "PLC_1"));
            FailSafe(plc1);
            Refused("'ET_3' has a safety side: 'F_1' in it is fail-safe", Args("ET_3", "PLC_1"));
        }

        static DeviceItem FailSafe(Place plc) => ((DeviceItem)plc.Device.DeviceItems.First()).With("Failsafe_FCapabilityActivated", true);

        /// <summary>A fail-safe module in a station of its own, so in the project but not in the device or the PLC.</summary>
        DeviceItem FModule() => Station("ET_F", "HM", "192.168.0.9", one, start: 40).Device.Add(new DeviceItem { Name = "F_1", TypeIdentifier = "OrderNumber:F", PositionNumber = 2 }.With("Failsafe_FDestinationAddress", 7));

        JsonObject Waiting(JsonObject args)
        {
            var before = All();
            var waits = Set(args);
            Assert.Equal(before, All());
            Assert.Contains("collective F-signature", waits["safety"]!.GetValue<string>());
            return new JsonObject { ["id"] = waits["pending_change"]!["id"]!.GetValue<string>() };
        }

        [Theory]
        [InlineData("ET_3", "PLC_1", 1)]          // in
        [InlineData("ET_1", "(none)", 1)]         // out
        [InlineData("ET_1", "PLC_2", 1)]          // away from the fail-safe one
        [InlineData("ET_1", "PLC_2", 2)]          // to the fail-safe one
        public void At_a_fail_safe_PLC_a_standard_device_always_waits_for_review(string station, string controller, int failSafe)
        {
            FailSafe(failSafe == 1 ? plc1 : plc2);
            FModule();
            var id = Waiting(Args(station, controller));                   // Review first is off here
            var item = Staging.List(pendingOnly: true).Single();
            Assert.Contains("Safety side: 'PLC_" + failSafe + "': its CPU has a safety program", item.Summary);
            Assert.Contains("fail-safe values", IoSystems.Preview(session, IoSystems.Plan.Read(Staging.Payload(item))).after);
            var (error, text) = Raw("tia_apply_pending_change", id);
            Assert.False(error, text);
            Assert.Contains("The 2 fail-safe values of all stations were read before and after: nothing changed. Tell the user: compile in TIA Portal and check the collective F-signature", text.Replace("\\u0027", "'"));
            var place = all.Single(p => p.Device.Name == station);
            Assert.Same(controller == "PLC_1" ? io1 : controller == "PLC_2" ? io2 : null, place.Connector.ConnectedToIoSystem);
        }

        [Fact]
        public void Moved_between_two_fail_safe_PLCs_both_are_named()
        {
            FailSafe(plc1); FailSafe(plc2);
            Waiting(Args("ET_1", "PLC_2"));
            var said = Staging.List(pendingOnly: true).Single().Summary;
            Assert.Contains("'PLC_1': its CPU", said);
            Assert.Contains("'PLC_2': its CPU", said);
        }

        [Fact]
        public void When_a_fail_safe_value_changes_or_cannot_be_read_the_device_goes_back()
        {
            var cpu = FailSafe(plc1);
            var f = FModule();
            loose.Connector.Joined = () => f.With("Failsafe_FDestinationAddress", loose.Connector.ConnectedToIoSystem == null ? 7 : 8);
            loose.Connector.Left = loose.Connector.Joined;
            Refused("'ET_F' 'F_1' Failsafe_FDestinationAddress from 7 to 8", Waiting(Args("ET_3", "PLC_1")), "tia_apply_pending_change");
            loose.Connector.Joined = () => cpu.With("Failsafe_FCapabilityActivated", false);
            loose.Connector.Left = () => cpu.With("Failsafe_FCapabilityActivated", true);
            Refused("fail-safe values changed", Waiting(Args("ET_3", "PLC_1")), "tia_apply_pending_change");

            loose.Connector.Left = null;
            f.AttributeInfosBusy = true;
            Refused("the fail-safe values could not be read to compare them afterwards", Waiting(Args("ET_3", "PLC_1")), "tia_apply_pending_change");
            f.AttributeInfosBusy = false;
            loose.Connector.Joined = () => f.AttributeInfosBusy = true;
            loose.Connector.Left = () => f.AttributeInfosBusy = false;
            Refused("the fail-safe values could not be read again", Waiting(Args("ET_3", "PLC_1")), "tia_apply_pending_change");

            loose.Connector.Left = null;                                    // it stays changed: said, not hidden
            loose.Connector.Joined = () => f.With("Failsafe_FDestinationAddress", 9);
            var (error, text) = Raw("tia_apply_pending_change", Waiting(Args("ET_3", "PLC_1")));
            Assert.True(error, text);
            Assert.Contains("not everything could be put back (fail-safe values changed: 'ET_F' 'F_1' Failsafe_FDestinationAddress from 7 to 9)", text);
            Assert.Contains("close the project without saving", text);
        }

        [Fact]
        public void In_review_it_waits_and_is_checked_again_when_it_is_applied()
        {
            Staging.Forced = true;
            var before = All();
            var waits = Set(Args("ET_3", "PLC_1", number: 5));
            Assert.Equal(before, All());
            Assert.EndsWith("'ET_3' X1: IO system none -> 'PROFINET IO-System' of 'PLC_1' X1, device number 5", waits["pending_change"]!["summary"]!.GetValue<string>());
            var item = Staging.List(pendingOnly: true).Single();
            var page = IoSystems.Preview(session, IoSystems.Plan.Read(Staging.Payload(item)));
            Assert.Contains("IO system  :  none", page.before);
            Assert.Contains("device number  :  5", page.after);
            Assert.Contains("It goes into the subnet 'Net_1'.", page.after);
#if NETFRAMEWORK
            var shown = TiaMcpBridge.App.PendingPreview.Build(session, item);
            Assert.Equal((null, page.before, page.after), (shown.Error, shown.BeforeText, shown.AfterText));
#endif
            et2.Connector.PnDeviceNumber = 5;                                                       // taken by hand meanwhile
            Refused("the device number 5 is taken by 'ET_2' X1", new JsonObject { ["id"] = item.Id }, "tia_apply_pending_change");
            var again = Set(Args("ET_3", "PLC_1", number: 6));
            Call("tia_apply_pending_change", new JsonObject { ["id"] = again["pending_change"]!["id"]!.GetValue<string>() });
            Assert.Equal((io1, 6), (loose.Connector.ConnectedToIoSystem, loose.Connector.PnDeviceNumber));
        }
    }
}
