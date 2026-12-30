using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_set_io_system (backlog item 26, step 3): puts a device into the IO system of a controller, moves it to another one or takes it out. As seen on V20 and V21
    /// (tools/HwProbe iosystem, 2026-12-30): the device must be in the controller's subnet first; going out loses its device number (an own update time and watchdog are only hidden and come back); its IP
    /// address follows into the controller's network; TIA Portal takes a device number that another device has. Two IO systems of one subnet can have the same name, so
    /// they are compared as objects. Everything else is read before and after; when it changed, or the device is not where it should be, all is put back.
    /// A device with a safety side is refused. A standard device at a controller with a safety side (allowed by the owner, 2026-12-30) always waits for review, and the fail-safe values of
    /// all stations are read before and after.
    /// </summary>
    internal static class IoSystems
    {
        internal sealed class Plan
        {
            /// <summary>Controller null: out of the IO system.</summary>
            public string Station, Interface, Controller, ControllerInterface;
            public int? Number;
            public bool LeaveSubnet;

            public string Json() => new JsonObject { ["station"] = Station, ["interface"] = Interface, ["controller"] = Controller, ["controller_interface"] = ControllerInterface, ["device_number"] = Number, ["leave_subnet"] = LeaveSubnet }.ToJsonString();

            public static Plan Read(string json)
            {
                var o = JsonNode.Parse(json).AsObject();
                return new Plan
                {
                    Station = o["station"].GetValue<string>(), Interface = o["interface"].GetValue<string>(), Controller = o["controller"]?.GetValue<string>(), ControllerInterface = o["controller_interface"]?.GetValue<string>(),
                    Number = o["device_number"]?.GetValue<int>(), LeaveSubnet = o["leave_subnet"]?.GetValue<bool>() ?? false,
                };
            }
        }

        const string Number = "PnDeviceNumber", System = "ConnectedToIoSystem";
        const string Out = "(none)";

        /// <summary>One place of an interface for a controller: its IO system and, only while it is in one, its settings.</summary>
        sealed class Connector
        {
            public object Itself, System;
            public Dictionary<string, object> Settings = new Dictionary<string, object>(StringComparer.Ordinal);
            public HashSet<string> Writable = new HashSet<string>(StringComparer.Ordinal);
            public int? DeviceNumber => Settings.TryGetValue(Number, out var n) && int.TryParse(Text(n), out var i) ? i : (int?)null;
        }

        sealed class IoAddress { public object Itself; public string Where; public int? Start; }

        /// <summary>Everything that putting a device into an IO system could touch.</summary>
        sealed class State
        {
            public List<NetworkSettings.Port> Ports = new List<NetworkSettings.Port>();
            public Dictionary<NetworkSettings.Port, List<Connector>> Connectors = new Dictionary<NetworkSettings.Port, List<Connector>>();
            public Dictionary<string, List<IoAddress>> Addresses = new Dictionary<string, List<IoAddress>>(StringComparer.OrdinalIgnoreCase);
            public List<string> Unread = new List<string>();
        }

        /// <summary>A plan that was checked, with the project as it is.</summary>
        sealed class Checked
        {
            public Plan Plan;
            public object Device;
            public State Now;
            public NetworkSettings.Port Target, Controller, OldController;
            public Connector Connector;
            /// <summary>What is fail-safe at the old or the new controller, null for standard ones.</summary>
            public string Safety;
            public object OldSystem => Connector.System;
            public object NewSystem => Controller?.Controls[0];
        }

        public static object Set(TiaSession session, string station, string interfaceName, string controller, string controllerInterface, int? number, bool leaveSubnet, bool review)
        {
            if (string.IsNullOrWhiteSpace(controller)) throw new UserError("'controller' is required: the station or CPU whose IO system it is, or '" + Out + "' to take the device out.");
            controller = controller.Trim();
            var plan = new Plan
            {
                Station = station, Interface = Given(interfaceName), Controller = Same(controller, Out) ? null : controller, ControllerInterface = Given(controllerInterface), Number = number, LeaveSubnet = leaveSubnet,
            };
            if (plan.Controller == null && (number != null || plan.ControllerInterface != null)) throw new UserError("'device_number' and 'controller_interface' go with a controller, not with '" + Out + "'.");
            if (plan.Controller != null && leaveSubnet) throw new UserError("'leave_subnet' goes with controller='" + Out + "' only.");
            var c = Check(session, plan, exactly: false);
            if (!review && c.Safety == null) return Write(session.Project, c);            // beside a safety program never without a review
            var staged = Staging.Staged(Staging.Stage(session, null, "tia_set_io_system", Staging.Kinds.IoSystem, plan.Json(), i =>
            {
                i.Targets = new List<string> { plan.Station };
                i.Summary = c.Target.Where + ": IO system " + Named(c.OldSystem, c.OldController) + " -> " + Named(c.NewSystem, c.Controller) + (number == null ? "" : ", device number " + number) + (leaveSubnet ? ", out of the subnet" : "") + (c.Safety == null ? "" : ". Safety side: " + c.Safety);
            }));
            staged["change"] = new Dictionary<string, object> { ["IO system"] = Named(c.OldSystem, c.OldController) + " -> " + Named(c.NewSystem, c.Controller) };
            staged["notes"] = Notes(c);
            if (c.Safety != null) staged["safety"] = WillCompare(c);
            return staged;
        }

        internal static Dictionary<string, object> Apply(TiaSession session, Plan plan) => Write(session.Project, Check(session, plan, exactly: true));

        internal static (string before, string after) Preview(TiaSession session, Plan plan)
        {
            var c = Check(session, plan, exactly: true);
            string Page(string system, string subnet, string ip, string device) =>
                "station  :  " + c.Target.Station + "\ninterface  :  " + c.Target.Interface + "\nIO system  :  " + system + "\nsubnet  :  " + subnet + "\nIP address  :  " + ip + "\ndevice number  :  " + device +
                "\nI/O addresses  :  " + Bytes(c.Now.Addresses[c.Target.Station]);
            var moves = c.Controller != null && !SameNetwork(c.Target["Address"], c.Controller);
            return (Page(Named(c.OldSystem, c.OldController), c.Target.Subnet ?? "not connected", c.Target["Address"], c.Connector.DeviceNumber?.ToString(CultureInfo.InvariantCulture) ?? "none"),
                    Page(Named(c.NewSystem, c.Controller), plan.LeaveSubnet ? "not connected" : c.Controller?.Subnet ?? c.Target.Subnet ?? "not connected", moves ? "TIA Portal gives one in the controller's network" : c.Target["Address"],
                         plan.Controller == null ? "none" : plan.Number?.ToString(CultureInfo.InvariantCulture) ?? "TIA Portal gives a free one") + "\n\n" + string.Join("\n", c.Safety == null ? Notes(c) : Notes(c).Concat(new[] { WillCompare(c) })));
        }

        // ---------------------------------------------------------------- the checks

        static Checked Check(TiaSession session, Plan plan, bool exactly)
        {
            var project = session.Project;
            var c = new Checked { Plan = plan, Device = ModulePlug.Station(project, plan.Station, exactly, "changed") };
            plan.Station = Late.Str(c.Device, "Name");
            if (ModulePlug.SafetySide(c.Device, plan.Station, "changed") is string own) throw Refused("'" + plan.Station + "' has a safety side: " + own + ". Ask the user to change it in TIA Portal.");
            if (Hardware.ModulesOf(c.Device).SelectMany(m => m.Parts).Any(p => Hardware.IsA(p, "CPU")))
                throw Refused("'" + plan.Station + "' is a PLC. As an IO device of another PLC it has a transfer area too: ask the user to do that in TIA Portal.");
            object controller = null;
            if (plan.Controller != null)
            {
                controller = ModulePlug.Station(project, plan.Controller, exactly, "changed");
                plan.Controller = Late.Str(controller, "Name");
                Beside(c, controller, plan.Controller);
            }

            c.Now = Read(project);
            foreach (var needed in new[] { plan.Station, plan.Controller })
                if (needed != null && c.Now.Unread.Any(u => Same(u, needed))) throw Refused("the network settings of '" + needed + "' could not be read.");
            c.Target = One(c.Now.Ports.Where(p => Same(p.Station, plan.Station) && c.Now.Connectors[p].Count > 0).ToList(), plan.Station, plan.Interface, "interface", "Ethernet interface that can go into an IO system");
            plan.Interface = c.Target.Interface;
            var used = c.Now.Connectors[c.Target].Where(k => k.System != null).ToList();
            if (used.Count > 1) throw Refused(c.Target.Where + " is shared by " + used.Count + " IO systems. Ask the user to change it in TIA Portal.");
            c.Connector = used.FirstOrDefault() ?? c.Now.Connectors[c.Target][0];

            if (c.OldSystem != null)
            {
                c.OldController = c.Now.Ports.FirstOrDefault(p => p.Controls.Any(s => s.Equals(c.OldSystem)))
                    ?? throw Refused("the controller of the IO system '" + Late.Str(c.OldSystem, "Name") + "', which " + c.Target.Where + " is in, was not found, so the bridge cannot tell whether it has a safety program.");
                Beside(c, ModulePlug.Station(project, c.OldController.Station, true, "changed"), c.OldController.Station);
            }
            if (plan.Controller == null)
            {
                if (c.OldSystem == null) throw Refused(c.Target.Where + " is in no IO system.");
                return c;
            }

            var controls = c.Now.Ports.Where(p => Same(p.Station, plan.Controller) && p.Controls.Count > 0).ToList();
            if (controls.Count == 0) throw Refused("'" + plan.Controller + "' has no IO system. Ask the user to add one in TIA Portal (network view, right click on the PROFINET interface: Add IO system).");
            c.Controller = One(controls, plan.Controller, plan.ControllerInterface, "controller_interface", "IO system at an interface");
            plan.ControllerInterface = c.Controller.Interface;
            if (c.OldSystem != null && c.OldSystem.Equals(c.NewSystem)) throw Refused(c.Target.Where + " is in this IO system already.");
            if (c.Controller.Subnet == null) throw Refused("the controller " + c.Controller.Where + " is in no subnet.");

            var inSubnet = c.Now.Ports.Where(p => p != c.Target && Same(p.Subnet, c.Controller.Subnet)).ToList();
            var twin = inSubnet.FirstOrDefault(p => p["PnDeviceNameConverted"] != null && Same(p["PnDeviceNameConverted"], c.Target["PnDeviceNameConverted"]));
            if (twin != null) throw Refused("the PROFINET device name '" + c.Target["PnDeviceName"] + "' is taken by " + twin.Where + " in the subnet '" + c.Controller.Subnet + "'. Give the device another one first (tia_set_network).");
            if (plan.Number is int number)
            {
                if (number < 1) throw Refused(number + " is not a device number.");
                var taken = Members(c.Now, c.NewSystem).FirstOrDefault(m => m.connector.DeviceNumber == number);
                if (taken.port != null) throw Refused("the device number " + number + " is taken by " + taken.port.Where + " in this IO system. TIA Portal would take it all the same. Taken: " +
                    string.Join(", ", Members(c.Now, c.NewSystem).Select(m => m.connector.DeviceNumber).Where(n => n != null).OrderBy(n => n)) + ".");
            }
            return c;
        }

        static void Beside(Checked c, object controller, string station)
        {
            if (!(ModulePlug.SafetySide(controller, station, "changed") is string safety)) return;
            safety = "'" + station + "': " + safety;
            if (c.Safety == null) c.Safety = safety;
            else if (c.Safety != safety) c.Safety += "; " + safety;
        }

        static string WillCompare(Checked c) => "A controller has a safety side (" + c.Safety + "). When this is applied, the bridge reads the fail-safe values (F-addresses and F-parameters) of all stations before and after, " +
            "and puts the device back if one differs or cannot be read. " + ModulePlug.Check;

        /// <summary>The fail-safe values of every station in the project; one that cannot be read is an error (<see cref="ModulePlug.SafeValues"/>).</summary>
        static Dictionary<string, string> SafeValues(object project)
        {
            var all = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (device, _) in Hardware.Each(Hardware.Devices(project).ToList(), "Reading the fail-safe values"))
                foreach (var v in ModulePlug.SafeValues(device, null))
                {
                    var key = "'" + Late.Str(device, "Name") + "' " + v.Key;
                    while (all.ContainsKey(key)) key += " (another)";
                    all[key] = v.Value;
                }
            return all;
        }

        static string SafeChange(object project, Dictionary<string, string> before)
        {
            try { return ModulePlug.Differences(before, SafeValues(project)) is var differ && differ.Count > 0 ? "fail-safe values changed: " + PlcOps.FirstTen(differ) : null; }
            catch (Exception e) { return "the fail-safe values could not be read again (" + Offline.PlainWords.Said(e) + ")"; }
        }

        static NetworkSettings.Port One(List<NetworkSettings.Port> all, string station, string name, string argument, string what)
        {
            var fits = name == null ? all : all.Where(p => Same(p.Interface, name)).ToList();
            if (fits.Count == 1) return fits[0];
            if (all.Count == 0) throw Refused("'" + station + "' has no " + what + ".");
            throw Refused("'" + station + "' has " + (fits.Count == 0 ? "no" : "more than one") + " " + what + (name == null ? "" : " '" + name + "'") + ". Give '" + argument + "' as one of: " + string.Join(", ", all.Select(p => p.Interface)) + ".");
        }

        static IEnumerable<(NetworkSettings.Port port, Connector connector)> Members(State state, object system) =>
            state.Ports.SelectMany(p => state.Connectors[p].Where(k => k.System != null && k.System.Equals(system)).Select(k => (p, k)));

        static List<string> Notes(Checked c)
        {
            var notes = new List<string>();
            var bytes = Bytes(c.Now.Addresses[c.Target.Station]);
            if (c.OldSystem != null)
            {
                notes.Add("Its device number " + c.Connector.DeviceNumber + " is not kept" + (c.Controller == null ? "." : c.Plan.Number == null ? "; TIA Portal gives a free one." : "."));
                if (bytes != "none") notes.Add("Tags of '" + c.OldController.Station + "' on " + bytes + " no longer reach a module.");
            }
            if (c.Controller != null)
            {
                if (c.Target.Subnet != c.Controller.Subnet) notes.Add("It goes into the subnet '" + c.Controller.Subnet + "'" + (c.Target.Subnet == null ? "" : " instead of '" + c.Target.Subnet + "'") + ".");
                if (!SameNetwork(c.Target["Address"], c.Controller)) notes.Add("Its IP address " + c.Target["Address"] + " is not in the controller's network: TIA Portal gives it another one.");
            }
            if (c.Now.Unread.Count > 0) notes.Add("Could not look everywhere for a taken address, name or number; not read: " + PlcOps.FirstTen(c.Now.Unread) + ".");
            return notes;
        }

        // ---------------------------------------------------------------- writing

        static Dictionary<string, object> Write(object project, Checked c)
        {
            var notes = Notes(c);
            Dictionary<string, string> safe = null;
            if (c.Safety != null)
            {
                const string ask = " Ask the user to do it in TIA Portal.";
                if (c.Now.Unread.Count > 0) throw Refused("a controller has a safety side (" + c.Safety + "), and not every station could be read to compare it afterwards: " + PlcOps.FirstTen(c.Now.Unread) + "." + ask);
                try { safe = SafeValues(project); }
                catch (Exception e) when (!(e is LateBindingException) && !(e is OperationCanceledException))
                { throw Refused("a controller has a safety side (" + c.Safety + "), and the fail-safe values could not be read to compare them afterwards (" + Offline.PlainWords.Said(e) + ")." + ask); }
            }
            var kept = NetworkSettings.Keep(project, c.Target, new JsonObject
            {
                ["subnet"] = c.Target.Subnet, ["io_system"] = c.OldSystem == null ? null : Late.Str(c.OldSystem, "Name"), ["controller"] = c.OldController?.Station, ["controller_interface"] = c.OldController?.Interface,
                ["connector"] = new JsonObject(c.Connector.Settings.Select(s => new KeyValuePair<string, JsonNode>(s.Key, Text(s.Value)))),
                ["io_addresses"] = new JsonObject(c.Now.Addresses[c.Target.Station].Select(a => new KeyValuePair<string, JsonNode>(a.Where, a.Start))),
            });
            var oldSubnet = Late.TryGet(c.Target.Node, "ConnectedSubnet");
            string wrong = null;
            State now = null;
            try
            {
                if (c.OldSystem != null) Late.Call(c.Connector.Itself, "DisconnectFromIoSystem");
                if (c.Plan.LeaveSubnet) Late.Call(c.Target.Node, "DisconnectFromSubnet");
                if (c.Controller != null)
                {
                    IntoSubnet(c.Target.Node, Late.TryGet(c.Controller.Node, "ConnectedSubnet"));
                    Late.Call(c.Connector.Itself, "ConnectToIoSystem", c.NewSystem);
                    if (c.Plan.Number is int number && Again(c.Connector).DeviceNumber != number) Late.Call(c.Connector.Itself, "SetAttribute", Number, number);
                }
                now = Again(c.Now, c.Device, c.Target.Station);
                wrong = Wrong(c, now) ?? (safe == null ? null : SafeChange(project, safe));
            }
            catch (Exception e) { wrong = "TIA Portal did not take it: " + Offline.PlainWords.Said(e); }
            if (wrong != null)
            {
                string left;
                try
                {
                    Back(c, oldSubnet);
                    var differ = Differences(c.Now, Again(c.Now, c.Device, c.Target.Station), null);
                    left = differ.Count == 0 ? null : PlcOps.FirstTen(differ);
                    if (safe != null && SafeChange(project, safe) is string still) left = left == null ? still : left + "; " + still;
                }
                catch (Exception e) { left = Offline.PlainWords.Said(e); }
                if (left == null) throw NetworkSettings.PutBack("the device was put back as it was, because " + wrong + ".");
                WhatChanged.Object(c.Plan.Station, true);
                throw new UserError(c.Target.Where + " is not as it was: " + wrong + ", and not everything could be put back (" + left + "). Tell the user to close the project without saving, or to check it in TIA Portal.") { ProjectChecked = true };
            }
            WhatChanged.Object(c.Plan.Station, true);

            var target = now.Ports[c.Now.Ports.IndexOf(c.Target)];
            var connector = now.Connectors[target].FirstOrDefault(k => k.System != null);
            var change = new Dictionary<string, object> { ["IO system"] = Named(c.OldSystem, c.OldController) + " -> " + Named(c.NewSystem, c.Controller) };
            void Changed(string what, string old, string value) { if (old != value) change[what] = (old ?? "none") + " -> " + (value ?? "none"); }
            Changed("device number", c.Connector.DeviceNumber?.ToString(CultureInfo.InvariantCulture), connector?.DeviceNumber?.ToString(CultureInfo.InvariantCulture));
            Changed("subnet", c.Target.Subnet, target.Subnet);
            Changed("IP address", c.Target["Address"], target["Address"]);
            Changed("subnet mask", c.Target["SubnetMask"], target["SubnetMask"]);
            Changed("PROFINET device name", c.Target["PnDeviceName"], target["PnDeviceName"]);
            Changed("I/O addresses", Bytes(c.Now.Addresses[c.Target.Station]), Bytes(now.Addresses[c.Target.Station]));
            if (c.OldSystem != null && connector != null)
                foreach (var s in c.Connector.Settings.Where(s => s.Key != Number)) Changed(s.Key, Text(s.Value), connector.Settings.TryGetValue(s.Key, out var v) ? Text(v) : null);
            var moved = c.Now.Addresses[c.Target.Station].Where(a => a.Start >= 0 && now.Addresses[c.Target.Station].All(b => b.Where != a.Where || b.Start != a.Start)).ToList();
            if (moved.Count > 0) notes.Add("I/O addresses of the device itself changed: tags on the old ones no longer fit.");
            Safety.ForgetIo(project);
            var answer = new Dictionary<string, object>
            {
                ["changed"] = true, ["station"] = target.Station, ["interface"] = target.Interface, ["change"] = change, ["notes"] = notes,
                ["other_stations"] = "unchanged (network settings, device numbers and I/O addresses read before and after)",
                ["undo"] = Undo(c), ["old_values"] = kept,
                ["next"] = "Compile the hardware in TIA Portal. It reaches the PLC only when the user downloads it.",
            };
            if (safe != null) answer["safety"] = "A controller has a safety side (" + c.Safety + "). The " + safe.Count + " fail-safe values of all stations were read before and after: nothing changed. " + ModulePlug.Check;
            return answer;
        }

        static string Undo(Checked c)
        {
            if (c.OldSystem == null)
                return "controller='" + Out + "'" + (c.Target.Subnet == null ? ", leave_subnet=true" : "") + "; then the old IP address with tia_set_network, if it changed. The I/O addresses stay.";
            return "controller='" + c.OldController.Station + "', controller_interface='" + c.OldController.Interface + "', device_number=" + c.Connector.DeviceNumber +
                "; then the old IP address with tia_set_network, if it changed.";
        }

        static void IntoSubnet(object node, object subnet)
        {
            var now = Late.TryGet(node, "ConnectedSubnet");
            if (now == null ? subnet == null : now.Equals(subnet)) return;
            if (now != null) Late.Call(node, "DisconnectFromSubnet");
            if (subnet != null) Late.Call(node, "ConnectToSubnet", subnet);
        }

        static void Back(Checked c, object oldSubnet)
        {
            var system = Late.TryGet(c.Connector.Itself, System);
            if (system != null) Late.Call(c.Connector.Itself, "DisconnectFromIoSystem");
            IntoSubnet(c.Target.Node, oldSubnet);
            if (c.OldSystem != null) Late.Call(c.Connector.Itself, "ConnectToIoSystem", c.OldSystem);
            NetworkSettings.Back(c.Target);
            // one setting can stand in the way of another (the update time while it is automatic): the rest again
            for (var round = 0; round < 3; round++)
            {
                var now = Again(c.Connector);
                var left = c.Connector.Settings.Where(s => c.Connector.Writable.Contains(s.Key) && (!now.Settings.TryGetValue(s.Key, out var v) || Text(v) != Text(s.Value))).ToList();
                if (left.Count == 0) break;
                foreach (var s in left) Try(() => Late.Call(c.Connector.Itself, "SetAttribute", s.Key, s.Value));
            }
            for (var round = 0; round < 2; round++)
            {
                var now = AddressesOf(c.Device);
                foreach (var old in c.Now.Addresses[c.Target.Station])
                    if (old.Start >= 0 && now.FirstOrDefault(a => a.Where == old.Where) is IoAddress a && a.Start != old.Start) Try(() => Late.Set(a.Itself, "StartAddress", old.Start.Value));
            }
        }

        /// <summary>What it could not write is seen when everything is read again.</summary>
        static void Try(Action write)
        {
            try { write(); }
            catch (Exception e) when (!(e is LateBindingException) && !(e is OperationCanceledException)) { Log.Warn("Put back: " + e.Message); }
        }

        static string Wrong(Checked c, State now)
        {
            var target = now.Ports[c.Now.Ports.IndexOf(c.Target)];
            var connectors = now.Connectors[target].Where(k => k.System != null).ToList();
            if (c.Controller == null)
            {
                if (connectors.Count > 0) return "it is still in the IO system '" + Late.Str(connectors[0].System, "Name") + "'";
                if (c.Plan.LeaveSubnet && target.Subnet != null) return "it is still in the subnet '" + target.Subnet + "'";
            }
            else
            {
                if (connectors.Count != 1 || !connectors[0].System.Equals(c.NewSystem)) return "it is not in the IO system " + Named(c.NewSystem, c.Controller);
                var number = connectors[0].DeviceNumber;
                if (number == null) return "it has no device number";
                if (c.Plan.Number is int wanted && number != wanted) return "its device number reads back as " + number + ", not " + wanted;
                var same = Members(now, c.NewSystem).FirstOrDefault(m => m.port != target && m.connector.DeviceNumber == number);
                if (same.port != null) return "its device number " + number + " is the one of " + same.port.Where;
                if (target["IpProtocolSelection"] == null || target["IpProtocolSelection"] == "Project")
                {
                    if (!SameNetwork(target["Address"], c.Controller)) return "its IP address " + target["Address"] + " is not in the network of the controller (" + c.Controller["Address"] + ", mask " + c.Controller["SubnetMask"] + ")";
                    var taken = now.Ports.FirstOrDefault(p => p != target && Same(p.Subnet, target.Subnet) && p["Address"] == target["Address"]);
                    if (taken != null) return "its IP address " + target["Address"] + " is the one of " + taken.Where;
                }
                var twin = now.Ports.FirstOrDefault(p => p != target && Same(p.Subnet, target.Subnet) && p["PnDeviceNameConverted"] != null && Same(p["PnDeviceNameConverted"], target["PnDeviceNameConverted"]));
                if (twin != null) return "its PROFINET device name is the one of " + twin.Where;
            }
            var others = Differences(c.Now, now, c.Target);
            return others.Count == 0 ? null : "it changed something else: " + PlcOps.FirstTen(others);
        }

        /// <summary>What differs between two readings; <paramref name="without"/> is the interface that was meant to change, and with it the addresses of its station.</summary>
        static List<string> Differences(State before, State now, NetworkSettings.Port without)
        {
            var found = NetworkSettings.Differences(before.Ports.Where(p => p != without).ToList(), now.Ports.Where((_, i) => before.Ports[i] != without).ToList(), null);
            for (var i = 0; i < before.Ports.Count; i++)
            {
                var was = before.Ports[i];
                if (was == without) continue;
                if (was.Subnet != now.Ports[i].Subnet) found.Add(was.Where + " subnet from " + (was.Subnet ?? "none") + " to " + (now.Ports[i].Subnet ?? "none"));
                List<Connector> a = before.Connectors[was], b = now.Connectors[now.Ports[i]];
                for (var k = 0; k < Math.Max(a.Count, b.Count); k++)
                {
                    if (k >= a.Count || k >= b.Count) { found.Add(was.Where + " has another number of places for a controller"); break; }
                    if (a[k].System == null ? b[k].System != null : !a[k].System.Equals(b[k].System)) found.Add(was.Where + " IO system from " + (Late.Str(a[k].System, "Name") ?? "none") + " to " + (Late.Str(b[k].System, "Name") ?? "none"));
                    foreach (var key in a[k].Settings.Keys.Union(b[k].Settings.Keys))
                    {
                        string x = a[k].Settings.TryGetValue(key, out var v) ? Text(v) : "nothing", y = b[k].Settings.TryGetValue(key, out var w) ? Text(w) : "nothing";
                        if (x != y) found.Add(was.Where + " " + key + " from " + x + " to " + y);
                    }
                }
            }
            foreach (var station in before.Addresses.Keys)
            {
                if (without != null && Same(station, without.Station)) continue;
                List<IoAddress> a = before.Addresses[station], b = now.Addresses[station];
                foreach (var where in a.Select(x => x.Where).Union(b.Select(x => x.Where)))
                {
                    int? x = a.FirstOrDefault(p => p.Where == where)?.Start, y = b.FirstOrDefault(p => p.Where == where)?.Start;
                    if (x != y) found.Add("'" + station + "' " + where + " from " + x + " to " + y);
                }
            }
            return found;
        }

        // ---------------------------------------------------------------- reading

        static State Read(object project)
        {
            var state = new State();
            foreach (var (device, _) in Hardware.Each(Hardware.Devices(project).ToList(), "Reading the network interfaces and I/O addresses"))
            {
                var station = Late.Str(device, "Name");
                try
                {
                    var modules = Hardware.ModulesOf(device);
                    var ports = NetworkSettings.PortsOf(station, modules);
                    var connectors = ports.Select(p => Late.Items(Late.TryGet(p.Net, "IoConnectors")).Select(Of).ToList()).ToList();
                    state.Addresses[station] = AddressesOf(modules);
                    for (var i = 0; i < ports.Count; i++) { state.Ports.Add(ports[i]); state.Connectors[ports[i]] = connectors[i]; }
                }
                catch (Exception e) when (!(e is LateBindingException) && !(e is OperationCanceledException)) { Log.Warn("IO systems: " + station + " not read: " + e.Message); state.Unread.Add(station); }
            }
            return state;
        }

        /// <summary>The same interfaces and addresses once more; the device that was changed is walked again, its addresses can be new objects.</summary>
        static State Again(State before, object device, string station)
        {
            var now = new State { Unread = before.Unread };
            foreach (var p in before.Ports)
            {
                var port = NetworkSettings.Values(p);
                port.Subnet = Late.Str(Late.TryGet(p.Node, "ConnectedSubnet"), "Name");
                now.Ports.Add(port);
                now.Connectors[port] = before.Connectors[p].Select(Again).ToList();
            }
            foreach (var a in before.Addresses)
                now.Addresses[a.Key] = Same(a.Key, station) ? AddressesOf(device) : a.Value.Select(x => new IoAddress { Itself = x.Itself, Where = x.Where, Start = Start(x.Itself) }).ToList();
            return now;
        }

        static Connector Again(Connector of) => Of(of.Itself);

        static Connector Of(object itself)
        {
            var connector = new Connector { Itself = itself, System = Late.Get(itself, System) };
            if (connector.System == null) return connector;
            foreach (var info in Late.Items(Late.Call(itself, "GetAttributeInfos")))
            {
                var name = Late.Str(info, "Name");
                if (name == System) continue;
                connector.Settings[name] = Late.Call(itself, "GetAttribute", name);
                if ((Late.Str(info, "AccessMode") ?? "").Contains("Write")) connector.Writable.Add(name);
            }
            return connector;
        }

        static List<IoAddress> AddressesOf(object device) => AddressesOf(Hardware.ModulesOf(device));

        static List<IoAddress> AddressesOf(List<Hardware.Module> modules)
        {
            var found = new List<IoAddress>();
            foreach (var module in modules)
                foreach (var part in module.Parts)
                    foreach (var address in Late.Has(part, "Addresses") ? Late.Items(Late.Get(part, "Addresses")) : new List<object>())
                    {
                        var io = Late.Str(address, "IoType");
                        if (io != "Input" && io != "Output") continue;
                        var where = "slot " + module.Slot + " '" + Late.Str(part, "Name") + "' " + io.ToLowerInvariant();
                        var name = where;
                        for (var n = 2; found.Any(f => f.Where == name); n++) name = where + " " + n;
                        found.Add(new IoAddress { Itself = address, Where = name, Start = Start(address) });
                    }
            return found;
        }

        static int? Start(object address) => Late.Get(address, "StartAddress") is int start ? start : (int?)null;

        // ---------------------------------------------------------------- small things

        static string Bytes(List<IoAddress> addresses)
        {
            var texts = addresses.Where(a => a.Start >= 0).Select(a =>
            {
                var bytes = Late.TryGet(a.Itself, "Length") is int bits ? Math.Max(1, (bits + 7) / 8) : 1;
                return (Late.Str(a.Itself, "IoType") == "Input" ? "%I" : "%Q") + a.Start + (bytes > 1 ? "…" + (a.Start + bytes - 1) : "");
            }).ToList();
            return texts.Count == 0 ? "none" : string.Join(" ", texts);
        }

        static bool SameNetwork(string ip, NetworkSettings.Port controller) =>
            NetworkSettings.Number(ip) is uint a && NetworkSettings.Number(controller["Address"]) is uint b && NetworkSettings.Number(controller["SubnetMask"]) is uint mask && (a & mask) == (b & mask);

        static string Named(object system, NetworkSettings.Port controller) => system == null ? "none" : "'" + Late.Str(system, "Name") + "' of " + controller.Where;
        static UserError Refused(string why) => NetworkSettings.Refused(why);
        static string Given(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        static bool Same(string a, string b) => a != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static string Text(object value) => Convert.ToString(value, CultureInfo.InvariantCulture);
    }
}
