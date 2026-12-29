using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Siemens.Engineering.HW;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>tia_add_module (backlog item 26, step 1), on racks that answer as V20 did (tools/HwProbe plug).</summary>
    public class ModulePlugTests : IDisposable
    {
        readonly string workDir = Path.Combine(Path.GetTempPath(), "tia-mcp-tests", Guid.NewGuid().ToString("N"));
        readonly TiaSession session = new TiaSession();
        readonly McpServer server;
        readonly DeviceItem rail, cpu;
        const string Di = "6ES7 521-1BH00-0AB0";

        public ModulePlugTests()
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
            var station = Station("Station_1");
            rail = station.Add(new DeviceItem { Name = "Rail_0", TypeIdentifier = "System:Rack.Rail", Slots = Enumerable.Range(0, 7).ToArray() });
            cpu = rail.Add(new DeviceItem { Name = "PLC_1", TypeIdentifier = "OrderNumber:6ES7 516-3AN02-0AB0/V2.9", PositionNumber = 1, Classification = "CPU" }.With("TypeName", "CPU 1516-3 PN/DP"));
            rail.Add(new DeviceItem { Name = "Old", TypeIdentifier = "OrderNumber:6ES7 522-1BH00-0AB0/V2.0", PositionNumber = 3 }.At("Output", 0, 16));
            Staging.Forced = false;
        }

        public void Dispose()
        {
            Staging.Forced = null;
            Staging.Root = TestIsolation.StagingRoot;
            session.Dispose();
            try { Directory.Delete(workDir, true); } catch { }
        }

        Device Station(string name)
        {
            var device = new Device { Name = name, TypeIdentifier = "System:Device.S71500" };
            ((Siemens.Engineering.Project)session.Project).UngroupedDevicesGroup.Devices.Add(device);
            return device;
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

        static JsonObject Args(string order = Di, int? slot = null, string firmware = null, string name = null, string station = "Station_1")
        {
            var o = new JsonObject { ["station"] = station, ["order_number"] = order };
            if (slot != null) o["slot"] = slot;
            if (firmware != null) o["firmware"] = firmware;
            if (name != null) o["name"] = name;
            return o;
        }

        JsonNode Add(JsonObject args) => Call("tia_add_module", args);
        string Modules(DeviceItem rack = null) => string.Join(", ", (rack ?? rail).DeviceItems.OrderBy(i => i.PositionNumber).Select(i => i.PositionNumber + " " + i.Name));

        void Refused(string expected, JsonObject args, string tool = "tia_add_module")
        {
            var before = Modules();
            var (error, text) = Raw(tool, args);
            Assert.True(error, text);
            Assert.Contains(expected, text);
            Assert.Equal(before, Modules());
        }

        [Fact]
        public void It_goes_into_the_first_free_slot_with_the_newest_firmware()
        {
            var first = Add(Args());
            Assert.Equal((2, "DI 16x24VDC HF_1", "V2.10"), (first["module"]!["slot"]!.GetValue<int>(), first["module"]!["name"]!.GetValue<string>(), first["module"]!["firmware"]!.GetValue<string>()));
            Assert.Equal("%I4\u20265", first["addresses"]![0]!.GetValue<string>());
            Assert.Contains("only when the user downloads", first["next"]!.GetValue<string>());
            Assert.Equal(4, Add(Args("OrderNumber:6es7521-1bh00-0ab0/V2.0"))["module"]!["slot"]!.GetValue<int>());
            Assert.Equal("Inputs", Add(Args(slot: 6, firmware: "1.0", name: " Inputs "))["module"]!["name"]!.GetValue<string>());
            Assert.Equal(0, Add(Args("6ES7 505-0KA00-0AB0", station: "PLC_1"))["module"]!["slot"]!.GetValue<int>());             // a power supply only fits in front of the CPU
            Assert.Equal("0 PS 25W 24VDC_1, 1 PLC_1, 2 DI 16x24VDC HF_1, 3 Old, 4 DI 16x24VDC HF_2, 6 Inputs", Modules());
        }

        [Fact]
        public void What_does_not_fit_or_is_not_there_is_said()
        {
            Refused("lot 3 of 'Station_1' is taken by 'Old'. Free: 0, 2, 4, 5, 6.", Args(slot: 3));
            Refused("lot 99 of 'Station_1' is not free or does not exist", Args(slot: 99));
            Refused("only with firmware V1.0, V2.0, V2.10, V2.2, not V9.9", Args(firmware: "V9.9"));
            Refused("The nearest: " + Di + " (DI 16x24VDC HF)", Args("6ES7 521-1BH99-0AB0"));
            Refused("has no 'ABC'", Args("ABC"));
            Refused("does not fit into any free slot of 'Station_1' (CPU 1516-3 PN/DP)", Args("6ES7 131-6BH01-0BA0"));
            Refused("has a module 'old' already", Args(name: "old"));
            Refused("No station or module is named 'Nowhere'", Args(station: "Nowhere"));
            Station("Station_2");
            Refused("'Station_' fits 2 stations", Args(station: "Station_"));
            Refused("'Station_2' has no rack", Args(station: "Station_2"));
        }

        [Fact]
        public void Nothing_fail_safe_is_added_or_changed()
        {
            Refused("(F-DI 16x24V DC) is a fail-safe module", Args("6ES7 526-1BH00-0AB0"));
            Refused("it is a fail-safe module", Args("6ES7 999-0AA00-0AA0"));                       // the catalogue does not say so: seen once it is plugged, and taken out again
            FailSafeStation();                                                                      // nor into a station that has some already
            Refused("(F-DI 16x24V DC) is a fail-safe module", Args("6ES7 526-1BH00-0AB0"));
            Refused("it is a fail-safe module", Args("6ES7 999-0AA00-0AA0"));
            cpu.AttributesBusy = true;
            Refused("could not read whether it is part of a safety program", Args());
        }

        DeviceItem FailSafeStation()
        {
            cpu.With("Failsafe_FCapabilityActivated", true);
            return rail.Add(new DeviceItem { Name = "F_1", TypeIdentifier = "OrderNumber:6ES7 526-1BH00-0AB0/V1.0", PositionNumber = 5 }.With("Failsafe_FDestinationAddress", 7).With("Failsafe_FMonitoringTime", 150));
        }

        [Fact]
        public void A_standard_module_goes_beside_fail_safe_ones_and_the_answer_says_what_was_compared()
        {
            Assert.Null(Add(Args())["safety"]);                                                     // a standard station
            FailSafeStation();
            var said = Add(Args())["safety"]!.GetValue<string>();
            Assert.Contains("its CPU has a safety program", said);
            Assert.Contains("Its 3 fail-safe values", said);                                        // two of F_1, one of the CPU
            Assert.Contains("nothing changed", said);
            Assert.Contains("collective F-signature", said);
            Assert.Equal("1 PLC_1, 2 DI 16x24VDC HF_1, 3 Old, 4 DI 16x24VDC HF_2, 5 F_1", Modules());
            cpu.With("Failsafe_FCapabilityActivated", false);
            Assert.Contains("'F_1' in it is fail-safe", Add(Args(slot: 6))["safety"]!.GetValue<string>());
        }

        [Fact]
        public void When_a_fail_safe_value_differs_or_cannot_be_read_the_module_is_taken_out_again()
        {
            var f = FailSafeStation();
            rail.Plugged = _ => f.With("Failsafe_FDestinationAddress", 8);
            Refused("changed fail-safe values of the station: 'F_1' Failsafe_FDestinationAddress from 7 to 8. But the fail-safe values of 'Station_1' still differ", Args());      // it stays 8 without the module: said
            f.With("Failsafe_FDestinationAddress", 7);
            rail.Plugged = m => { f.With("Failsafe_FDestinationAddress", 8); m.Removed = () => f.With("Failsafe_FDestinationAddress", 7); };
            var (_, back) = Raw("tia_add_module", Args());
            Assert.StartsWith("The module was taken out again, because it changed fail-safe values", back);
            Assert.DoesNotContain("still differ", back);
            rail.Plugged = _ => cpu.With("Failsafe_New", 1);
            Refused("'PLC_1' Failsafe_New from nothing to 1", Args());
            rail.Plugged = _ => f.AttributeInfosBusy = true;
            Refused("because the station could not be read back", Args());
            rail.Plugged = _ => Assert.Fail("nothing may be plugged when the values cannot be read before");
            Refused("its fail-safe values could not be read to compare them afterwards", Args());
            f.AttributeInfosBusy = false;
            rail.Plugged = m => { f.With("Failsafe_FDestinationAddress", 9); m.Stays = true; };
            var (error, text) = Raw("tia_add_module", Args());
            Assert.True(error, text);
            Assert.Contains("in slot 2 of 'Station_1'", text);
            Assert.Contains("could not be taken out again", text);
        }

        [Fact]
        public void The_review_page_says_that_the_station_has_a_safety_side()
        {
            FailSafeStation();
            Staging.Forced = true;
            var waits = Add(Args());
            Assert.Contains("takes the module out again if one differs or cannot be read", waits["safety"]!.GetValue<string>());
            Assert.EndsWith("The station has a safety side: its CPU has a safety program", waits["pending_change"]!["summary"]!.GetValue<string>());
            var item = Staging.List(pendingOnly: true).Single();
            var page = ModulePlug.Preview(session, ModulePlug.Plan.Read(Staging.Payload(item)));
            Assert.Contains("check the collective F-signature there before downloading", page.after);
            Assert.DoesNotContain("safety side", page.before);
            Assert.Contains("nothing changed", Call("tia_apply_pending_change", new JsonObject { ["id"] = item.Id }).ToJsonString());
        }

        [Fact]
        public void When_something_else_moves_the_module_is_taken_out_again()
        {
            var old = rail.DeviceItems.First(i => i.Name == "Old");
            rail.Plugged = _ => old.Move(8);
            Refused("it moved the addresses of 'Old' from %Q0\u20261 to %Q8\u20269", Args());
            rail.Plugged = m => { old.Move(20); m.Stays = true; };
            var (error, text) = Raw("tia_add_module", Args());
            Assert.True(error, text);
            Assert.Contains("could not be taken out again", text);
            Assert.DoesNotContain("Nothing was", text);
        }

        [Fact]
        public void In_review_it_waits_with_its_slot_kept_and_the_station_shown_before_and_after()
        {
            Staging.Forced = true;
            var before = Modules();
            var first = Add(Args());
            var second = Add(Args());
            Assert.Equal(before, Modules());
            Assert.Equal((2, 4), (first["module"]!["slot"]!.GetValue<int>(), second["module"]!["slot"]!.GetValue<int>()));
            Assert.Equal("DI 16x24VDC HF_2", second["module"]!["name"]!.GetValue<string>());
            Refused("lot 2 of 'Station_1' is taken by 'DI 16x24VDC HF_1', which waits for review", Args(slot: 2));
            Assert.Contains("into slot 2 as 'DI 16x24VDC HF_1'", first["pending_change"]!["summary"]!.GetValue<string>());

            var item = Staging.List(pendingOnly: true).First(i => i.Id == second["pending_change"]!["id"]!.GetValue<string>());
            var page = ModulePlug.Preview(session, ModulePlug.Plan.Read(Staging.Payload(item)));
            var added = page.after.Split('\n').Except(page.before.Split('\n')).ToList();
            Assert.Equal("slot 4  :  DI 16x24VDC HF_2  :  DI 16x24VDC HF  " + Di + " V2.10", Assert.Single(added));
            Assert.Equal(3, Array.IndexOf(page.after.Split('\n'), added[0]) + 1);                       // slots 1, 3, then this one
            Assert.Equal(page.before.Split('\n').Length + 1, page.after.Split('\n').Length);
#if NETFRAMEWORK
            var shown = TiaMcpBridge.App.PendingPreview.Build(session, item);
            Assert.Equal((null, page.before, page.after), (shown.Error, shown.BeforeText, shown.AfterText));
#endif

            Call("tia_apply_pending_change", new JsonObject { ["id"] = item.Id });
            Assert.Equal(before + ", 4 DI 16x24VDC HF_2", Modules());
            // the slot of the other one is taken meanwhile
            rail.Add(new DeviceItem { Name = "By_hand", TypeIdentifier = "OrderNumber:X", PositionNumber = 2 });
            Refused("does not take DI 16x24VDC HF", new JsonObject { ["id"] = first["pending_change"]!["id"]!.GetValue<string>() }, "tia_apply_pending_change");
        }

        [Fact]
        public void A_gap_in_front_of_it_is_said()
        {
            Assert.Contains("these slots are empty: 2, 4, 5.", Add(Args(slot: 6))["gap"]!.GetValue<string>());
            Staging.Forced = true;
            var waits = Add(Args(slot: 4));
            Assert.Contains("these slots are empty: 2.", waits["gap"]!.GetValue<string>());
            Assert.EndsWith(", leaves a gap: 2", waits["pending_change"]!["summary"]!.GetValue<string>());
            Assert.Null(Add(Args())["gap"]);                    // the first free one
            Assert.Null(Add(Args())["gap"]);                    // slot 5: the ones waiting in 2 and 4 count
            Staging.Forced = false;
            Assert.Contains("these slots are empty: 2.", Call("tia_apply_pending_change", new JsonObject { ["id"] = waits["pending_change"]!["id"]!.GetValue<string>() }).ToJsonString());
        }

        [Fact]
        public void Nothing_goes_behind_the_server_module()
        {
            // bug 166: V20 takes a module there, but the server module closes the real station
            var station = Station("ET_2");
            var rack = station.Add(new DeviceItem { Name = "Rack_0", TypeIdentifier = "System:Rack.ET200SP", Slots = new[] { 300, 1, 2, 3, 4, 5 } });
            station.Add(new DeviceItem { Name = "IM_2", TypeIdentifier = "OrderNumber:6ES7 155-6AU01-0BN0/V4.2", Classification = "HM" });
            const string Module = "6ES7 131-6BH01-0BA0", Server = "6ES7 193-6PA00-0AA0";
            Assert.Equal(3, Add(Args(Server, slot: 3, station: "ET_2"))["module"]!["slot"]!.GetValue<int>());
            Refused("the server module in slot 3 of 'ET_2' closes the station", Args(Module, slot: 4, station: "ET_2"));
            Add(Args(Module, station: "ET_2"));
            Add(Args(Module, station: "ET_2"));
            var before = Modules(rack);
            Refused("Slot 3 itself is possible", Args(Module, slot: 5, station: "ET_2"));
            Refused("does not fit into any free slot", Args(station: "ET_2"));                      // another system: that is the reason to give
            Assert.Equal(before, Modules(rack));

            Staging.Forced = true;
            var other = Station("ET_3").Add(new DeviceItem { Name = "Rack_0", TypeIdentifier = "System:Rack.ET200SP", Slots = new[] { 1, 2, 3 } });
            var behind = Add(Args(Module, slot: 2, station: "ET_3"));
            Add(Args(Server, slot: 1, station: "ET_3"));
            Refused("the server module in slot 1 of 'ET_3'", Args(Module, slot: 3, station: "ET_3"));   // the one waiting counts
            other.Add(new DeviceItem { Name = "Server", TypeIdentifier = "OrderNumber:6ES7 193-6PA00-0AA0/V1.1", PositionNumber = 1 });
            Refused("closes the station", new JsonObject { ["id"] = behind["pending_change"]!["id"]!.GetValue<string>() }, "tia_apply_pending_change");
        }

        (Device station, DeviceItem rack, DeviceItem server) Closed(int slots = 6)
        {
            var station = Station("ET_9");
            var rack = station.Add(new DeviceItem { Name = "Rack_0", TypeIdentifier = "System:Rack.ET200SP", Slots = Enumerable.Range(1, slots).Concat(new[] { 300 }).ToArray() });
            station.Add(new DeviceItem { Name = "IM_9", TypeIdentifier = "OrderNumber:6ES7 155-6AU01-0BN0/V4.2", Classification = "HM" });
            rack.Add(new DeviceItem { Name = "First", TypeIdentifier = "OrderNumber:6ES7 131-6BH01-0BA0/V0.0", PositionNumber = 1 }.At("Input", 4, 16));
            var f = rack.Add(new DeviceItem { Name = "F_2", TypeIdentifier = "OrderNumber:F", PositionNumber = 2 }.With("Failsafe_FDestinationAddress", 7));
            return (station, rack, rack.Add(new DeviceItem { Name = "Server", TypeIdentifier = "OrderNumber:6ES7 193-6PA00-0AA0/V1.1", PositionNumber = 3 }));
        }

        const string Sp = "6ES7 131-6BH01-0BA0";

        [Fact]
        public void The_server_module_makes_room_and_no_other_module_moves()
        {
            var (_, rack, _) = Closed();
            var done = Add(Args(Sp, station: "ET_9"));
            Assert.Equal("1 First, 2 F_2, 3 DI 16x24VDC ST_1, 4 Server", Modules(rack));
            Assert.StartsWith("moved from slot 3 to 4", done["server_module"]!.GetValue<string>());
            Assert.Contains("move the server module from slot 4 back to 3", done["undo"]!.GetValue<string>());
            Assert.Contains("nothing changed", done["safety"]!.GetValue<string>());
            Add(Args(Sp, slot: 4, station: "ET_9"));                                                // its own slot, asked for
            Assert.Equal("1 First, 2 F_2, 3 DI 16x24VDC ST_1, 4 DI 16x24VDC ST_2, 5 Server", Modules(rack));
        }

        [Fact]
        public void A_slot_asked_for_is_never_swapped_for_the_server_modules()
        {
            var (_, rack, _) = Closed();
            rack.DeviceItems.First(i => i.Name == "F_2").Delete();                                  // slot 2 is free
            rack.Slots = new[] { 1, 2, 3, 4, 5, 6 };
            rack.Refuses = 2;
            var before = Modules(rack);
            Refused("does not fit into slot 2", Args(Sp, slot: 2, station: "ET_9"));
            Assert.Equal(before, Modules(rack));
        }

        [Fact]
        public void Without_a_slot_behind_it_or_with_two_server_modules_nothing_moves()
        {
            var (_, rack, server) = Closed(slots: 3);
            rack.Moved = (_, _) => Assert.Fail("nothing may move");
            var before = Modules(rack);
            Assert.True(Raw("tia_add_module", Args(Sp, station: "ET_9")).error);
            rack.Slots = new[] { 1, 2, 3, 4, 5, 6 };
            var second = rack.Add(new DeviceItem { Name = "Server_2", TypeIdentifier = "OrderNumber:6ES7 193-6PA00-0AA0/V1.1", PositionNumber = 6 });
            Refused("closes the station", Args(Sp, station: "ET_9"));                                // not certainly the last module
            second.Delete();
            Assert.Equal(before, Modules(rack));
        }

        [Fact]
        public void When_something_is_wrong_after_the_move_both_are_put_back()
        {
            var (_, rack, server) = Closed();
            var before = Modules(rack);
            var first = rack.DeviceItems.First(i => i.Name == "First");
            var f = rack.DeviceItems.First(i => i.Name == "F_2");
            void Back(string expected)
            {
                var (error, text) = Raw("tia_add_module", Args(Sp, station: "ET_9"));
                Assert.True(error, text);
                Assert.Contains(expected, text);
                Assert.DoesNotContain("without saving", text);
                Assert.Equal(before, Modules(rack));
            }
            rack.Plugged = m => { f.With("Failsafe_FDestinationAddress", 8); m.Removed = () => f.With("Failsafe_FDestinationAddress", 7); };
            Back("the module was taken out again and the server module put back, because it changed fail-safe values".Substring(1));
            rack.Plugged = m => { first.Move(20); m.Removed = () => first.Move(4); };
            Back("it moved the addresses of 'First'");
            server.At("Input", 8, 8);                                                               // the server module's own address counts too
            rack.Plugged = m => { server.Move(30); m.Removed = () => server.Move(8); };
            Back("it moved the addresses of 'Server'");
            rack.Plugged = m => throw new InvalidOperationException("busy");
            var (_, text2) = Raw("tia_add_module", Args(Sp, station: "ET_9"));                      // plugged, then an error: the slot is not free for the server module
            Assert.Contains("from slot 4 to 3", text2);
            Assert.Contains("close the project without saving", text2);
            rack.DeviceItems.First(i => i.PositionNumber == 3).Delete();
            server.PositionNumber = 3;
            rack.Plugged = null;
            rack.Moved = (_, old) => { if (old == 3) throw new InvalidOperationException("busy"); };
            Back("the server module could not be moved");
        }

        [Fact]
        public void In_review_the_move_is_shown_and_the_next_one_counts_with_it()
        {
            var (_, rack, server) = Closed();
            Staging.Forced = true;
            var before = Modules(rack);
            var one = Add(Args(Sp, station: "ET_9"));
            var two = Add(Args(Sp, station: "ET_9"));
            Assert.Equal(before, Modules(rack));
            Assert.Contains("; the server module moves from slot 3 to 4", one["pending_change"]!["summary"]!.GetValue<string>());
            Assert.Contains("; the server module moves from slot 4 to 5", two["pending_change"]!["summary"]!.GetValue<string>());
            JsonObject Id(JsonNode waits) => new JsonObject { ["id"] = waits["pending_change"]!["id"]!.GetValue<string>() };
            var page = ModulePlug.Preview(session, ModulePlug.Plan.Read(Staging.Payload(Staging.List(pendingOnly: true).Single(i => i.Id == Id(one)["id"]!.GetValue<string>()))));
            var lines = page.after.Split('\n');
            Assert.StartsWith("slot 3  :  DI 16x24VDC ST_1", lines.Single(l => l.Contains("ST_1")));
            Assert.StartsWith("slot 4  :  Server", lines.Single(l => l.Contains("Server  :")));
            Assert.Contains("The server module moves from slot 3 to 4 to make room", page.after);
            Assert.True(Raw("tia_apply_pending_change", Id(two)).error, "the first one is not applied yet");
            Assert.Equal(before, Modules(rack));
            Call("tia_apply_pending_change", Id(one));
            Assert.Equal("1 First, 2 F_2, 3 DI 16x24VDC ST_1, 4 Server", Modules(rack));
        }

        [Fact]
        public void A_distributed_station_without_addresses_says_why()
        {
            var station = Station("ET_1");
            var rack = station.Add(new DeviceItem { Name = "Rack_0", TypeIdentifier = "System:Rack.ET200SP", Slots = new[] { 300, 1, 2, 3 } });
            station.Add(new DeviceItem { Name = "IM_1", TypeIdentifier = "OrderNumber:6ES7 155-6AU01-0BN0/V4.2", Classification = "HM", Slots = new[] { 9 } });
            var done = Add(Args("6ES7 131-6BH01-0BA0", station: "ET_1"));
            Assert.Equal("1 DI 16x24VDC ST_1", Modules(rack));
            Assert.Contains("assigned to an IO system", done["addresses_note"]!.GetValue<string>());
        }
    }
}
