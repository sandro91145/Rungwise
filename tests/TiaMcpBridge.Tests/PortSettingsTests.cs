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
    /// <summary>tia_set_port (backlog item 26, step 4), on ports that behave as V20 and V21 do (tools/HwProbe portset).</summary>
    public class PortSettingsTests : IDisposable
    {
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly Dictionary<string, Device> devices = new Dictionary<string, Device>();
        readonly List<NetworkPort> all = new List<NetworkPort>();
        readonly NetworkPort[] plc, et1, et2;

        public PortSettingsTests()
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
            plc = Station("PLC_1", "CPU");
            et1 = Station("ET_1", "HM");
            et2 = Station("ET_2", "HM");
            plc[0].ConnectToPort(et1[0]);
            Staging.Forced = false;
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        NetworkPort[] Station(string name, string kind)
        {
            var device = devices[name] = new Device { Name = name, TypeIdentifier = "System:Device" };
            ((Siemens.Engineering.Project)session.Project).UngroupedDevicesGroup.Devices.Add(device);
            var head = device.Add(new DeviceItem { Name = name, TypeIdentifier = "OrderNumber:X/V1.0", PositionNumber = 0, Classification = kind });
            var net = head.Add(new DeviceItem { Name = "PROFINET interface", IsBuiltIn = true }.With("Label", "X1"));
            net.Interface = new NetworkInterface();
            var ports = new[] { 1, 2 }.Select(i =>
            {
                var item = net.Add(new DeviceItem { Name = "Port_" + i, PositionNumber = i, IsBuiltIn = true }.With("Label", "P" + i + "R"));
                return item.Port = new NetworkPort(item).Real();
            }).ToArray();
            all.AddRange(ports);
            return ports;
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

        static JsonObject Args(string station, string port, string setting, string value) => new JsonObject { ["station"] = station, ["port"] = port, ["setting"] = setting, ["value"] = value };
        JsonNode Set(string station, string port, string setting, string value) => Call("tia_set_port", Args(station, port, setting, value));

        string All() => string.Join("\n", all.Select((p, i) => i + " " + string.Join(" ", p.Attributes.Select(a => a.Key + "=" + a.Value)) + " partners=" + string.Join(",", p.ConnectedPorts.Select(o => all.IndexOf(o)))));

        void Refused(string expected, JsonObject args, string tool = "tia_set_port")
        {
            var before = All();
            var (error, text) = Raw(tool, args);
            Assert.True(error, text);
            Assert.Contains(expected, text);
            Assert.DoesNotContain("may have changed part of it", text);        // bug 178: it was read again and is as before
            Assert.Equal(before, All());
        }

        [Fact]
        public void A_speed_is_set_at_both_ports_and_the_answer_says_how_to_undo_all_of_it()
        {
            var before = All();
            var done = Set("PLC_1", "P1", "speed", "100 Mbit/s full duplex");
            Assert.All(new[] { plc[0], et1[0] }, p => Assert.Equal((TransmissionRateAndDuplex.TP100MbpsFullDuplex, true), (p.Attributes["TransmissionRateAndDuplex"], p.Attributes["PortMonitoring"])));
            Assert.Equal("automatic -> 100 Mbit/s full duplex", done["change"]!["speed"]!.GetValue<string>());
            Assert.Equal(new[] { "'PLC_1' X1 P1R (Port_1): monitoring false -> true", "'ET_1' X1 P1R (Port_1): speed automatic -> 100 Mbit/s full duplex", "'ET_1' X1 P1R (Port_1): monitoring false -> true" },
                done["changed_too"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.Equal("setting='speed', value='Automatic'; then setting='monitoring', value='false'.", done["undo"]!.GetValue<string>());
            var kept = JsonNode.Parse(File.ReadAllLines(done["old_values"]!.GetValue<string>()).Single())!;
            Assert.Equal(2, kept["ports"]!.AsArray().Count);
            Assert.Equal("Automatic", kept["ports"]![1]!["settings"]!["TransmissionRateAndDuplex"]!.GetValue<string>());
            Set("PLC_1", "P1", "speed", "Automatic");
            Set("PLC_1", "P1", "monitoring", "false");
            Assert.Equal(before, All());
        }

        [Fact]
        public void Off_hides_the_other_settings_and_on_brings_them_back()
        {
            var before = All();
            var done = Set("ET_1", "X1 P2R", "on", "false");
            Assert.Null(done["changed_too"]);
            Refused("has no setting 'speed' while it is off", Args("ET_1", "P2", "speed", "automatic"));
            Refused("has this setting already", Args("ET_1", "P2", "on", "false"));
            Set("ET_1", "Port_2", "on", "true");
            Assert.Equal(before, All());
            Refused("has no setting 'end_of_topology_discovery' while it has a partner", Args("ET_1", "P1", "end_of_topology_discovery", "true"));
            Set("ET_1", "P2", "end_of_topology_discovery", "true");
            Assert.True(et1[1].Attributes["EndOfTopologyDiscovery"] is true);
        }

        [Fact]
        public void The_partner_goes_in_as_the_list_prints_it_and_off_again()
        {
            var before = All();
            var done = Set("ET_1", "P2", "partner", "ET_2, P1R (Port_1)");
            Assert.Same(et2[0], et1[1].ConnectedPorts.Single());
            Assert.Equal("none -> ET_2, X1 P1R (Port_1)", done["change"]!["partner"]!.GetValue<string>());
            Assert.Null(done["changed_too"]);
            Refused("has this partner already", Args("ET_1", "P2", "partner", "ET_2, X1 P1R"));
            Refused("'ET_2' X1 P1R (Port_1) has a partner already: ET_1, P2R (Port_2)", Args("PLC_1", "P2", "partner", "ET_2, P1"));
            Assert.Equal("setting='partner', value='ET_2, X1 P1R (Port_1)'.", Set("ET_1", "P2", "partner", "(none)")["undo"]!.GetValue<string>());
            Assert.Equal(before, All());
            Refused("has this setting already", Args("ET_1", "P2", "partner", "(none)"));
            et2[0].SetAttribute("PortActivation", false);
            Assert.Contains("is off: compiling will warn", Set("ET_1", "P2", "partner", "ET_2, P1")["notes"]!.ToJsonString());
        }

        [Fact]
        public void What_does_not_fit_is_refused_with_what_would()
        {
            Refused("It changes: on, speed, monitoring,", Args("ET_1", "P1", "cable_length", "20 m"));
            Refused("has no port 'P7'. Give 'port' with one of: X1 P1R (Port_1), X1 P2R (Port_2).", Args("ET_1", "P7", "on", "false"));
            Refused("is true or false", Args("ET_1", "P1", "on", "off"));
            Refused("'fast' is not a speed. Known: ", Args("ET_1", "P1", "speed", "fast"));
            Refused("TIA Portal did not take it", Args("ET_1", "P1", "speed", "1000 Mbit/s full duplex"));
            Refused("give the partner as '<station>, <port>'", Args("ET_1", "P2", "partner", "ET_2"));
            Refused("cannot be its own partner", Args("ET_1", "P2", "partner", "ET_1, P2"));
            et2[0].Attributes["AlternativePartnerPorts"] = true;
            Refused("may have alternative partners", Args("ET_1", "P2", "partner", "ET_2, P1"));
        }

        [Fact]
        public void Of_two_speeds_with_the_same_words_the_one_the_port_can_do_is_taken()
        {
            et2[0].Speeds = new[] { "Automatic", "TP1000MbpsFullDuplex" };
            Set("ET_2", "P1", "speed", "1000 Mbit/s full duplex");
            Assert.Equal(TransmissionRateAndDuplex.TP1000MbpsFullDuplex, et2[0].Attributes["TransmissionRateAndDuplex"]);
        }

        [Fact]
        public void When_something_else_changes_everything_is_put_back()
        {
            plc[0].Written = name => { if (name == "TransmissionRateAndDuplex" && plc[0].Attributes[name].ToString() != "Automatic") plc[1].Attributes["EndOfSyncDomain"] = true; };
            Refused("it changed something else: 'PLC_1' X1 P2R (Port_2) end_of_sync_domain from false to true", Args("PLC_1", "P1", "speed", "TP100MbpsFullDuplex"));
            et1[1].Written = name => { if (name == "partner" && et1[1].ConnectedPorts.Count > 0) et2[1].Attributes["PortActivation"] = false; };
            Refused("'ET_2' X1 P2R (Port_2) on from true to false", Args("ET_1", "P2", "partner", "ET_2, P1"));
            plc[0].Written = name => { if (name == "partner" && plc[0].ConnectedPorts.Count == 0) throw new InvalidOperationException("busy"); };
            Refused("TIA Portal did not take it", Args("PLC_1", "P1", "partner", "(none)"));
            plc[0].Written = name => plc[1].Attributes["CableLength"] = plc[1].Attributes["PortActivation"] = false;
            plc[1].Written = name => plc[1].Attributes["PortActivation"] = false;
            var (error, text) = Raw("tia_set_port", Args("PLC_1", "P1", "monitoring", "true"));
            Assert.True(error, text);
            Assert.Contains("not everything could be put back", text);
            Assert.Contains("close the project without saving", text);
        }

        [Fact]
        public void Nothing_with_a_safety_side_is_touched_not_as_partner_either()
        {
            devices["ET_2"].Add(new DeviceItem { Name = "F_1", TypeIdentifier = "OrderNumber:F", PositionNumber = 2 }.With("Failsafe_FDestinationAddress", 7));
            Refused("'ET_2' has a safety side: 'F_1' in it is fail-safe", Args("ET_2", "P1", "on", "false"));
            Refused("'ET_2' has a safety side", Args("ET_1", "P2", "partner", "ET_2, P1"));
            ((DeviceItem)devices["PLC_1"].DeviceItems.First()).With("Failsafe_FCapabilityActivated", true);
            Refused("'PLC_1' has a safety side", Args("ET_1", "P1", "speed", "TP100MbpsFullDuplex"));
        }

        [Fact]
        public void The_Ports_tab_offers_what_can_be_set_and_its_change_always_waits_for_review()
        {
            et1[1].SetAttribute("EndOfSyncDomain", true);
            var picture = PortPictures.Read(devices["ET_1"]);
            var port = picture.Ports[1];
            Assert.Equal("X1 P2R (Port_2)", port.Address);
            Assert.Equal(new[] { "on", "speed", "monitoring", "end_of_topology_discovery", "end_of_accessible_devices", "end_of_sync_domain" }, port.Choices.Values.Select(c => c.Setting));
            Assert.Equal(("Continues", "false"), port.Choices["Sync domain"].To.Single());
            Assert.DoesNotContain(port.Choices["Speed and duplex"].To, t => t.text == "Automatic" || t.value == "None");
            Assert.DoesNotContain("Topology discovery", picture.Ports[0].Choices.Keys);               // hidden by its partner
            Assert.Contains(port.Choices["Speed and duplex"].To, t => t.text.Contains("(fibre)"));      // the medium is not known
            et1[1].Attributes["MediumAttachmentType"] = "Copper";
            Assert.DoesNotContain(PortSettings.Speeds(et1[1]), t => t.Contains("(fibre)") || t.Contains("AUI"));
            var before = All();
            var item = PortSettings.Propose(session, "ET_1", port.Address, "partner", "ET_2, X1 P1R (Port_1)");      // Review first is off here
            Assert.Equal(before, All());
            Assert.Equal((Staging.States.Pending, true), (item.Status, item.ByPerson));
            Assert.Equal(new[] { "ET_1", "ET_2" }, PortSettings.StationsOf(PortSettings.Plan.Read(Staging.Payload(item))));
            foreach (var to in port.Choices["Speed and duplex"].To.Where(t => t.value == "100 Mbit/s full duplex"))
                Staging.Apply(session, PortSettings.Propose(session, "ET_1", port.Address, "speed", to.value));
            Assert.Equal(TransmissionRateAndDuplex.TP100MbpsFullDuplex, et1[1].Attributes["TransmissionRateAndDuplex"]);
        }

        [Fact]
        public void In_review_it_waits_and_is_checked_again_when_it_is_applied()
        {
            Staging.Forced = true;
            var before = All();
            var waits = Set("ET_1", "P2", "partner", "ET_2, P1");
            Assert.Equal(before, All());
            Assert.EndsWith("'ET_1' X1 P2R (Port_2): partner none -> ET_2, X1 P1R (Port_1)", waits["pending_change"]!["summary"]!.GetValue<string>());
            var item = Staging.List(pendingOnly: true).Single();
            Assert.False(item.ByPerson);
            var page = PortSettings.Preview(session, PortSettings.Plan.Read(Staging.Payload(item)));
            Assert.Contains("partner  :  none", page.before);
            Assert.Contains("partner  :  ET_2, X1 P1R (Port_1)", page.after);
#if NETFRAMEWORK
            var shown = TiaMcpBridge.App.PendingPreview.Build(session, item);
            Assert.Equal((null, page.before, page.after), (shown.Error, shown.BeforeText, shown.AfterText));
#endif
            et2[0].ConnectToPort(plc[1]);                                                           // connected by hand meanwhile
            Refused("has a partner already: PLC_1", new JsonObject { ["id"] = item.Id }, "tia_apply_pending_change");
            et2[0].DisconnectFromPort(plc[1]);
            var again = Set("ET_1", "P1", "speed", "TP100MbpsFullDuplex");
            Assert.Contains("TIA Portal changes it at the partner 'PLC_1' X1 P1R (Port_1) too.", again["notes"]!.ToJsonString().Replace("\\u0027", "'"));
            Call("tia_apply_pending_change", new JsonObject { ["id"] = again["pending_change"]!["id"]!.GetValue<string>() });
            Assert.Equal(TransmissionRateAndDuplex.TP100MbpsFullDuplex, plc[0].Attributes["TransmissionRateAndDuplex"]);
        }
    }
}
