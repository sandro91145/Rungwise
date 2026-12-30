using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpBridge.Mcp;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_set_network (backlog item 26, step 2): the IP address, subnet mask and PROFINET device name of one interface. TIA Portal takes nearly everything
    /// (V20 and V21, tools/HwProbe names, 2026-12-29: an address or name another station has, .0, .255, an empty name), so it is checked here. The devices of an
    /// IO system follow their controller into another network: that is refused. Every interface of the project is read before and after; what else changed, or
    /// a value that is not the one written, puts the old values back. Stations with a safety side are refused.
    /// </summary>
    internal static class NetworkSettings
    {
        internal sealed class Plan
        {
            public string Station, Interface, Ip, Mask, Name;

            public string Json() => new JsonObject { ["station"] = Station, ["interface"] = Interface, ["ip"] = Ip, ["mask"] = Mask, ["profinet_name"] = Name }.ToJsonString();

            public static Plan Read(string json)
            {
                var o = JsonNode.Parse(json).AsObject();
                return new Plan { Station = o["station"].GetValue<string>(), Interface = o["interface"].GetValue<string>(), Ip = o["ip"]?.GetValue<string>(), Mask = o["mask"]?.GetValue<string>(), Name = o["profinet_name"]?.GetValue<string>() };
            }
        }

        /// <summary>One Ethernet interface as the project has it.</summary>
        internal sealed class Port
        {
            public object Node, Net;
            public string Station, Interface, Subnet;
            /// <summary>The IO systems themselves: two controllers of a project can both have one called "PROFINET IO-System".</summary>
            public List<object> Controls, Controlled;
            public readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal);
            public string this[string name] => Values.TryGetValue(name, out var v) ? v : null;
            public string Where => "'" + Station + "' " + Interface;
        }

        const string Address = "Address", SubnetMask = "SubnetMask", Router = "RouterAddress", Name = "PnDeviceName", Automatic = "PnDeviceNameAutoGeneration", Converted = "PnDeviceNameConverted";
        /// <summary>As the name: TIA Portal makes it out of the station's again. Brackets are in no device name.</summary>
        const string MadeByTia = "(automatic)";
        static readonly string[] Watched = { Address, SubnetMask, Router, Name, Automatic, Converted, "UseRouter", "IpProtocolSelection", "PnDeviceNameSetDirectly" };

        public static object Set(TiaSession session, string station, string interfaceName, string ip, string mask, string name, bool review)
        {
            ip = Given(ip); mask = Given(mask); name = Given(name);
            if (ip == null && mask == null && name == null) throw new UserError("Give at least one of 'ip', 'mask' and 'profinet_name'.");
            var plan = new Plan { Station = station, Interface = Given(interfaceName), Ip = ip, Mask = mask, Name = name };
            var (target, all, unread) = Check(session, plan, exactly: false);
            if (!review) return Write(session.Project, plan, target, all, unread);
            var staged = Staging.Staged(Staging.Stage(session, null, "tia_set_network", Staging.Kinds.Network, plan.Json(), i =>
            {
                i.Targets = new List<string> { plan.Station };
                i.Summary = target.Where + ": " + string.Join(", ", Changes(plan, target).Select(c => c.what + " " + (c.old ?? "none") + " -> " + c.now));
            }));
            staged["change"] = Changes(plan, target).ToDictionary(c => c.what, c => (object)((c.old ?? "none") + " -> " + c.now));
            if (Notes(plan, target, all, unread) is var notes && notes.Count > 0) staged["notes"] = notes;
            return staged;
        }

        internal static Dictionary<string, object> Apply(TiaSession session, Plan plan)
        {
            var (target, all, unread) = Check(session, plan, exactly: true);
            return Write(session.Project, plan, target, all, unread);
        }

        /// <summary>For the review page: the interface as it is and as it will be.</summary>
        internal static (string before, string after) Preview(TiaSession session, Plan plan)
        {
            var (target, all, unread) = Check(session, plan, exactly: true);
            string Text(string ip, string mask, string name, bool automatic) =>
                "station  :  " + target.Station + "\ninterface  :  " + target.Interface + "\nsubnet  :  " + (target.Subnet ?? "not connected") + "\nIP address  :  " + ip + "\nsubnet mask  :  " + mask +
                "\nPROFINET device name  :  " + name + (automatic ? "  (automatic)" : "");
            var after = Text(plan.Ip ?? target[Address], plan.Mask ?? target[SubnetMask], plan.Name ?? target[Name], plan.Name == null && target[Automatic] == "True");
            var notes = Notes(plan, target, all, unread);
            return (Text(target[Address], target[SubnetMask], target[Name], target[Automatic] == "True"), after + (notes.Count == 0 ? "" : "\n\n" + string.Join("\n", notes)));
        }

        // ---------------------------------------------------------------- the checks TIA Portal does not make

        static (Port target, List<Port> all, List<string> unread) Check(TiaSession session, Plan plan, bool exactly)
        {
            var project = session.Project;
            var device = ModulePlug.Station(project, plan.Station, exactly, "changed");
            plan.Station = Late.Str(device, "Name");
            if (ModulePlug.SafetySide(device, plan.Station, "changed") is string safety) throw Refused("'" + plan.Station + "' has a safety side: " + safety + ". Ask the user to change it in TIA Portal.");

            var unread = new List<string>();
            var all = Ports(project, unread);
            var here = all.Where(p => Same(p.Station, plan.Station)).ToList();
            if (unread.Any(u => Same(u, plan.Station))) throw Refused("the network settings of '" + plan.Station + "' could not be read.");
            if (here.Count == 0) throw Refused("'" + plan.Station + "' has no Ethernet interface.");
            var fits = plan.Interface == null ? here : here.Where(p => Same(p.Interface, plan.Interface)).ToList();
            if (fits.Count != 1) throw Refused((plan.Interface == null ? "'" + plan.Station + "' has " + here.Count + " Ethernet interfaces" : "'" + plan.Station + "' has " + (fits.Count == 0 ? "no" : "more than one") + " Ethernet interface '" + plan.Interface + "'") +
                                               ". Give 'interface' as one of: " + string.Join(", ", here.Select(p => p.Interface)) + ".");
            var target = fits[0];
            plan.Interface = target.Interface;
            var others = all.Where(p => p != target).ToList();
            var neighbours = target.Subnet == null ? new List<Port>() : others.Where(p => p.Subnet == target.Subnet).ToList();

            if (plan.Ip != null || plan.Mask != null)
            {
                if (target["IpProtocolSelection"] is string source && source != "Project") throw Refused("the IP address of " + target.Where + " is not set in the project (" + source + ").");
                if (plan.Mask != null && target.Controlled.Count > 0) throw Refused(target.Where + " belongs to the IO system '" + Late.Str(target.Controlled[0], "Name") + "', and its subnet mask is the one of the controller.");
                var ip = Number(plan.Ip ?? target[Address]) ?? throw Refused("'" + (plan.Ip ?? target[Address]) + "' is not an IP address like 192.168.0.10.");
                var mask = Number(plan.Mask ?? target[SubnetMask]) ?? 0;
                if (mask == 0 || (~mask & (~mask + 1)) != 0 || ~mask < 3) throw Refused("'" + (plan.Mask ?? target[SubnetMask]) + "' is not a subnet mask like 255.255.255.0.");
                var first = ip >> 24;
                if (first == 0 || first == 127 || first >= 224) throw Refused(Dotted(ip) + " is not an address for a device.");
                if ((ip & ~mask) == 0) throw Refused(Dotted(ip) + " with the mask " + Dotted(mask) + " is the address of the network itself.");
                if ((ip & ~mask) == ~mask) throw Refused(Dotted(ip) + " with the mask " + Dotted(mask) + " is the broadcast address of the network.");
                var taken = neighbours.FirstOrDefault(p => Number(p[Address]) == ip);
                if (plan.Ip != null && taken != null) throw Refused(Dotted(ip) + " is taken by " + taken.Where + " in the same subnet '" + target.Subnet + "'.");

                var moves = Number(target[Address]) is uint was && Number(target[SubnetMask]) is uint wasMask && (wasMask != mask || (was & wasMask) != (ip & mask));
                var devices = Partners(others, p => p.Controlled, target.Controls, target.Subnet);
                if (moves && devices.Count > 0)
                    throw Refused("another network or mask for the controller " + target.Where + " would change the addresses of its " + devices.Count + " device(s) too, e.g. " + devices[0].Where + ". Ask the user to do that in TIA Portal.");
                var controller = Partners(others, p => p.Controls, target.Controlled, target.Subnet).FirstOrDefault();
                if (controller != null && Number(controller[Address]) is uint its && Number(controller[SubnetMask]) is uint itsMask && (its & itsMask) != (ip & itsMask))
                    throw Refused(Dotted(ip) + " is not in the network of its controller " + controller.Where + " (" + controller[Address] + ", mask " + controller[SubnetMask] + ").");
            }
            if (plan.Name != null)
            {
                if (target[Name] == null) throw Refused(target.Where + " has no PROFINET device name.");
                if (target["PnDeviceNameSetDirectly"] == "True") throw Refused("the PROFINET device name of " + target.Where + " is set at the device, not in the project.");
                if (plan.Name == MadeByTia && target[Automatic] == null) throw Refused("the PROFINET device name of " + target.Where + " cannot be automatic.");
                if (plan.Name.Length > 240 || plan.Name.Split('.').Any(l => l.Trim().Length == 0 || l.Length > 63)) throw Refused("'" + plan.Name + "' is not a PROFINET device name: at most 240 characters, and 1 to 63 between two dots.");
                var taken = neighbours.FirstOrDefault(p => Same(p[Name], plan.Name) || Same(p[Converted], plan.Name));
                if (taken != null) throw Refused("the PROFINET device name '" + plan.Name + "' is taken by " + taken.Where + " in the same subnet '" + target.Subnet + "'.");
            }
            foreach (var other in Waiting(project).Where(w => !(Same(w.Station, plan.Station) && Same(w.Interface, plan.Interface))))
            {
                // another change that waits counts too: only one of the two could be applied
                if (!neighbours.Any(p => Same(p.Station, other.Station) && Same(p.Interface, other.Interface))) continue;
                if (!exactly && plan.Ip != null && Number(other.Ip) == Number(plan.Ip)) throw Refused(plan.Ip + " waits for review for '" + other.Station + "' " + other.Interface + ".");
                if (!exactly && plan.Name != null && Same(other.Name, plan.Name)) throw Refused("the PROFINET device name '" + plan.Name + "' waits for review for '" + other.Station + "' " + other.Interface + ".");
            }
            if (Changes(plan, target).Count == 0) throw Refused(target.Where + " has these settings already.");
            return (target, all, unread);
        }

        /// <summary>The interfaces of the same IO system. Only when none is the same object, those with a system of the same name in the same subnet: rather one too many than none.</summary>
        static List<Port> Partners(List<Port> others, Func<Port, List<object>> systems, List<object> mine, string subnet)
        {
            var exact = others.Where(p => systems(p).Any(s => mine.Any(m => m.Equals(s)))).ToList();
            return exact.Count > 0 ? exact : others.Where(p => p.Subnet == subnet && systems(p).Any(s => mine.Any(m => Same(Late.Str(m, "Name"), Late.Str(s, "Name"))))).ToList();
        }

        static List<string> Notes(Plan plan, Port target, List<Port> all, List<string> unread)
        {
            var notes = new List<string>();
            if (plan.Ip != null && Number(plan.Ip) is uint ip && Number(plan.Mask ?? target[SubnetMask]) is uint mask)
            {
                if (target["UseRouter"] == "True" && Number(target[Router]) is uint router && (router & mask) != (ip & mask)) notes.Add("The router " + target[Router] + " is not in the new network: the user has to change it in TIA Portal.");
                var near = all.Where(p => p != target && target.Subnet != null && p.Subnet == target.Subnet && Number(p[Address]) != null).ToList();
                if (near.Count > 0 && near.All(p => (Number(p[Address]) & mask) != (ip & mask))) notes.Add("No other interface in the subnet '" + target.Subnet + "' is in this network.");
                var same = all.Where(p => p != target && (target.Subnet == null || p.Subnet != target.Subnet) && Number(p[Address]) == ip).ToList();
                if (same.Count > 0) notes.Add("The same address, but not in the same subnet of the project: " + PlcOps.FirstTen(same.Select(p => p.Where).ToList()) + ".");
            }
            if (plan.Name != null && plan.Name != MadeByTia && !System.Text.RegularExpressions.Regex.IsMatch(plan.Name, @"^[a-z0-9]([a-z0-9.-]*[a-z0-9])?$")) notes.Add("The device gets the name as TIA Portal converts it: only small letters, digits, '-' and '.' stay as they are.");
            if (unread.Count > 0) notes.Add("Could not look everywhere for a taken address or name; not read: " + PlcOps.FirstTen(unread) + ".");
            return notes;
        }

        // ---------------------------------------------------------------- writing

        static Dictionary<string, object> Write(object project, Plan plan, Port target, List<Port> all, List<string> unread)
        {
            var changes = Changes(plan, target);
            var kept = Keep(project, target);
            string wrong = null;
            List<Port> now = null;
            try
            {
                // the mask first: an address is judged with the mask it will have
                if (plan.Mask != null && plan.Mask != target[SubnetMask]) Put(target, SubnetMask, plan.Mask);
                if (plan.Ip != null && plan.Ip != target[Address]) Put(target, Address, plan.Ip);
                if (plan.Name == MadeByTia) { if (target[Automatic] != "True") Put(target, Automatic, true); }
                else if (plan.Name != null && plan.Name != target[Name])
                {
                    if (target[Automatic] == "True") Put(target, Automatic, false);
                    Put(target, Name, plan.Name);
                }
                now = Again(all);
                wrong = Wrong(plan, target, all, now);
            }
            catch (Exception e) { wrong = "TIA Portal did not take it: " + Offline.PlainWords.Said(e); }
            if (wrong != null)
            {
                string left;
                try
                {
                    Back(target);
                    var differ = Differences(all, Again(all), null);
                    left = differ.Count == 0 ? null : PlcOps.FirstTen(differ);
                }
                catch (Exception e) { left = Offline.PlainWords.Said(e); }
                if (left == null) throw PutBack("the old values were put back, because " + wrong + ".");
                WhatChanged.Object(plan.Station, true);
                throw new UserError("The settings of " + target.Where + " are not as they were: " + wrong + ", and the old values could not all be put back (" + left + "). Tell the user to close the project without saving, or to check them in TIA Portal.") { ProjectChecked = true };
            }
            WhatChanged.Object(plan.Station, true);
            var written = now[all.IndexOf(target)];
            var answer = new Dictionary<string, object>
            {
                ["changed"] = true, ["station"] = target.Station, ["interface"] = target.Interface,
                ["change"] = changes.ToDictionary(c => c.what, c => (object)((c.old ?? "none") + " -> " + c.now)),
            };
            if (plan.Name != null && written[Converted] is string converted && converted != written[Name]) answer["name_on_the_device"] = converted;
            var notes = Notes(plan, target, all, unread);
            if (notes.Count > 0) answer["notes"] = notes;
            answer["other_interfaces"] = "unchanged (" + (all.Count - 1) + " read before and after)";
            answer["undo"] = "Write the old values back" + (plan.Name != null && target[Automatic] == "True" ? "; the name was automatic before: profinet_name='" + MadeByTia + "'." : ".");
            answer["old_values"] = kept;
            answer["next"] = "Compile the hardware in TIA Portal. It reaches the PLC only when the user downloads it; a new device name must also be assigned to the real device.";
            if (plan.Name == MadeByTia) answer["profinet_name"] = written[Name];
            return answer;
        }

        /// <summary>The old values, on disk before anything is written: a direct change has no pending change that keeps them.</summary>
        internal static string Keep(object project, Port target, JsonObject more = null)
        {
            var line = new JsonObject { ["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), ["project"] = TiaSession.ProjectPath(project), ["station"] = target.Station, ["interface"] = target.Interface };
            foreach (var name in Watched) line[name] = target[name];
            if (more != null) line["io"] = more;
            return KeepLine(line);
        }

        internal static string KeepLine(JsonObject line)
        {
            var file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ActivityJournal.FilePath), "network-settings-before.jsonl");
            try { System.IO.File.AppendAllText(file, line.ToJsonString() + Environment.NewLine); }
            catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException) { throw Refused("the old values could not be saved first (" + Offline.PlainWords.Said(e) + ")."); }
            return file;
        }

        static string Wrong(Plan plan, Port target, List<Port> before, List<Port> now)
        {
            var written = now[before.IndexOf(target)];
            foreach (var (name, value) in new[] { (Address, plan.Ip), (SubnetMask, plan.Mask), (Name, plan.Name) })
                if (value != null && value != MadeByTia && written[name] != value) return "it reads back as '" + written[name] + "', not '" + value + "'";
            if (plan.Name == MadeByTia && written[Automatic] != "True") return "the name is still not automatic";
            // the converted name is the one the device gets: two different names can become the same
            if (plan.Name != null && written[Converted] is string converted)
            {
                if (converted.Length == 0) return "TIA Portal can make no name for the device out of it";
                var same = now.FirstOrDefault(p => p != written && p.Subnet != null && p.Subnet == written.Subnet && Same(p[Converted], converted));
                if (same != null) return "converted for the device it is the name of " + same.Where + " ('" + converted + "')";
            }
            var others = Differences(before, now, plan);
            return others.Count == 0 ? null : "it changed something else: " + PlcOps.FirstTen(others);
        }

        /// <summary>What differs between two readings; with a plan, without what it was meant to change.</summary>
        internal static List<string> Differences(List<Port> before, List<Port> now, Plan plan)
        {
            var found = new List<string>();
            for (var i = 0; i < before.Count; i++)
                foreach (var name in Watched)
                {
                    if (before[i][name] == now[i][name]) continue;
                    if (plan != null && Same(before[i].Station, plan.Station) && Same(before[i].Interface, plan.Interface) &&
                        (name == Address ? plan.Ip != null : name == SubnetMask ? plan.Mask != null : plan.Name != null && (name == Name || name == Automatic || name == Converted))) continue;
                    found.Add(before[i].Where + " " + name + " from " + (before[i][name] ?? "nothing") + " to " + (now[i][name] ?? "nothing"));
                }
            return found;
        }

        internal static void Back(Port target)
        {
            var now = Values(target);
            if (now[SubnetMask] != target[SubnetMask]) Put(target, SubnetMask, target[SubnetMask]);
            if (now[Address] != target[Address]) Put(target, Address, target[Address]);
            // a name can only be written while it is not automatic: off before it, on after it
            if (now[Automatic] == "True" && target[Automatic] != "True") Put(target, Automatic, false);
            if (now[Name] != target[Name] && !(now[Automatic] == "True" && target[Automatic] == "True")) Put(target, Name, target[Name]);
            if (now[Automatic] != "True" && target[Automatic] == "True") Put(target, Automatic, true);
        }

        static void Put(Port port, string attribute, object value) => Late.Call(port.Node, "SetAttribute", attribute, value);

        // ---------------------------------------------------------------- reading

        internal static List<Port> PortsOf(string station, List<Hardware.Module> modules)
        {
            var found = new List<Port>();
            foreach (var part in modules.SelectMany(m => m.Parts))
            {
                var net = Late.GetService(part, OpennessNames.NetworkInterface);
                if (net == null) continue;
                var node = Late.Items(Late.Get(net, "Nodes")).FirstOrDefault();
                if (node == null || Hardware.Text(node, "NodeType") != "Ethernet") continue;
                found.Add(Values(new Port
                {
                    Node = node, Net = net, Station = station, Interface = Hardware.Text(part, "Label") ?? Late.Str(part, "Name"), Subnet = Late.Str(Late.TryGet(node, "ConnectedSubnet"), "Name"),
                    Controls = Late.Items(Late.TryGet(net, "IoControllers")).Select(c => Late.TryGet(c, "IoSystem")).Where(i => i != null).ToList(),
                    Controlled = Late.Items(Late.TryGet(net, "IoConnectors")).Select(c => Late.TryGet(c, "ConnectedToIoSystem")).Where(i => i != null).ToList(),
                }));
            }
            return found;
        }

        static List<Port> Ports(object project, List<string> unread)
        {
            var found = new List<Port>();
            foreach (var (device, _) in Hardware.Each(Hardware.Devices(project).ToList(), "Reading the network interfaces"))
            {
                var station = Late.Str(device, "Name");
                try { found.AddRange(PortsOf(station, Hardware.ModulesOf(device))); }
                catch (Exception e) when (!(e is LateBindingException) && !(e is OperationCanceledException)) { Log.Warn("Network settings of " + station + " not read: " + e.Message); unread.Add(station); }
            }
            return found;
        }

        static List<Port> Again(List<Port> ports) => ports.Select(Values).ToList();

        internal static Port Values(Port of)
        {
            var port = new Port { Node = of.Node, Net = of.Net, Station = of.Station, Interface = of.Interface, Subnet = of.Subnet, Controls = of.Controls, Controlled = of.Controlled };
            foreach (var name in Watched) port.Values[name] = Value(of.Node, name);
            return port;
        }

        /// <summary>Null when this kind of interface does not have it; any other error is one: "not read" must not look like "no value".</summary>
        static string Value(object node, string name)
        {
            try { return Convert.ToString(Late.Call(node, "GetAttribute", name), CultureInfo.InvariantCulture); }
            catch (Exception e)
            {
                for (var i = e; i != null; i = i.InnerException) if (i.GetType().Name == "EngineeringNotSupportedException") return null;
                throw;
            }
        }

        static IEnumerable<Plan> Waiting(object project)
        {
            var name = Late.Str(project, "Name");
            var path = TiaSession.ProjectPath(project);
            foreach (var i in Staging.List(pendingOnly: true).Where(i => i.Kind == Staging.Kinds.Network && Staging.SameProject(i.Project, i.ProjectPath, name, path)))
            {
                Plan plan;
                try { plan = Plan.Read(Staging.Payload(i)); }
                catch (Exception e) { Log.Warn("Pending network setting " + i.Id + " not read: " + e.Message); continue; }
                yield return plan;
            }
        }

        // ---------------------------------------------------------------- small things

        static List<(string what, string old, string now)> Changes(Plan plan, Port target) =>
            new[] { ("IP address", target[Address], plan.Ip), ("subnet mask", target[SubnetMask], plan.Mask), ("PROFINET device name", plan.Name == MadeByTia && target[Automatic] == "True" ? MadeByTia : target[Name], plan.Name) }.Where(c => c.Item3 != null && c.Item2 != c.Item3).ToList();

        internal static UserError Refused(string why) => new UserError("Nothing was changed: " + why);
        /// <summary>After writing, when everything was read again and is as before: no general warning behind it (bug 178).</summary>
        internal static UserError PutBack(string why) => new UserError("Nothing was changed: " + why) { ProjectChecked = true };
        static string Given(string text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        static bool Same(string a, string b) => a != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        static string Dotted(uint n) => (n >> 24) + "." + (n >> 16 & 255) + "." + (n >> 8 & 255) + "." + (n & 255);

        /// <summary>Four numbers from 0 to 255 without leading zeros ("010" is 8 to some programs), else null.</summary>
        internal static uint? Number(string text)
        {
            var parts = (text ?? "").Split('.');
            if (parts.Length != 4) return null;
            uint all = 0;
            foreach (var part in parts)
            {
                if (!byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var b) || b.ToString(CultureInfo.InvariantCulture) != part) return null;
                all = all << 8 | b;
            }
            return all;
        }
    }
}
