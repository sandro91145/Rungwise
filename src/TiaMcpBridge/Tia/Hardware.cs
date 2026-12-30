using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_list_hardware (backlog item 15): stations, their modules and their network interfaces, as the project has them. Reads only.
    /// Seen with tools/HwProbe show on V20 (2026-12-29): a device's items are its rack and, beside it, everything plugged into it; what is built
    /// into a module (its submodules, interfaces, ports) hangs below with IsBuiltIn = true and holds the I/O addresses. The order number and
    /// firmware are in the TypeIdentifier ("OrderNumber:6ES7 .../V2.0"), except for GSD devices, which have them as attributes, or not at all.
    /// </summary>
    internal static class Hardware
    {
        public const string NotAvailable = "not available", NoneFailSafe = "none of these addresses";
        public const int MostModules = 120, MostInterfaces = 200, MostStations = 300;

        internal sealed class Module
        {
            public object Item;
            public string Slot;
            public bool IsRack;
            /// <summary>The item itself and what is built into it.</summary>
            public readonly List<object> Parts = new List<object>();
            /// <summary>For each part the module and the number of the part it is in (null: directly in the device).</summary>
            public readonly List<(Module module, int part)?> Above = new List<(Module module, int part)?>();
            readonly Dictionary<int, bool> failSafe = new Dictionary<int, bool>();

            /// <summary>Whether this part is fail-safe, by the rule of the safety guard (Safety.WalkIo): marked itself, or below a part that is. Throws when it cannot be read.</summary>
            public bool IsFailSafe(int part)
            {
                if (failSafe.TryGetValue(part, out var known)) return known;
                return failSafe[part] = (Above[part] is (Module module, int above) && module.IsFailSafe(above)) || Safety.IsFModule(Parts[part]);
            }

            public bool AnyFailSafe() => Parts.Select((_, i) => i).Any(IsFailSafe);
        }

        public static Dictionary<string, object> List(TiaSession session, string station, string what, int? from, int? limit)
        {
            what = string.IsNullOrWhiteSpace(what) ? (string.IsNullOrWhiteSpace(station) ? "stations" : "all") : what.Trim().ToLowerInvariant();
            if (what == "addresses") return PortSignals.CheckAnswer(session, station, from, limit);
            if (what != "stations" && what != "modules" && what != "network" && what != "all")
                throw new UserError("what must be stations, modules, network, addresses or all, not '" + what + "'.");
            var all = Devices(session.Project).ToList();
            var chosen = Choose(all, station);
            var answer = new Dictionary<string, object>
            {
                ["stations_in_project"] = all.Count,
                ["note"] = "The hardware as the project has it, not what is really plugged in or running.",
            };
            if (all.Count == 0) { answer["note"] = "This project has no devices."; return answer; }

            var before = JobProgress.Current;
            try
            {
                if (what == "stations") Stations(answer, chosen, from, limit);
                if (what == "modules" || what == "all") Modules(answer, chosen, from, limit);
                if (what == "network" || what == "all") Network(answer, session.Project, chosen, from, limit);
            }
            finally { JobProgress.Restore(before); }
            return answer;
        }

        // ---------------------------------------------------------------- the three lists

        static void Stations(Dictionary<string, object> answer, List<(object device, string group)> devices, int? from, int? limit)
        {
            var rows = new List<object>();
            var first = First(from);
            foreach (var (device, group) in Each(devices.Skip(first).Take(limit ?? MostStations).ToList(), "Listing the stations"))
            {
                var row = new Dictionary<string, object> { ["name"] = Late.Str(device, "Name") };
                Guarded(row, () =>
                {
                    var modules = ModulesOf(device, countOnly: true).Where(m => !m.IsRack).ToList();
                    var head = Head(modules);
                    row["type"] = (head == null ? null : Text(head.Item, "TypeName")) ?? Text(device, "TypeName") ?? NotAvailable;
                    if (group != null) row["group"] = group;
                    row["modules"] = modules.Count;
                });
                rows.Add(row);
            }
            NotAllFailed(rows, rows.Count);
            answer["stations"] = rows;
            LeftOut(answer, "stations", first, rows.Count, devices.Count);
            answer["more"] = "station='<name>' gives one station with modules, addresses and network; what='modules' or 'network' gives them for all.";
        }

        static void Modules(Dictionary<string, object> answer, List<(object device, string group)> devices, int? from, int? limit)
        {
            var rows = new List<object>();
            var first = First(from);
            int count = 0, read = 0;
            foreach (var (device, _) in Each(devices.Skip(first).ToList(), "Reading the modules"))
            {
                // whole stations only: a station cut in the middle would look complete
                if (read > 0 && count >= (limit ?? MostModules)) break;
                read++;
                var row = new Dictionary<string, object> { ["station"] = Late.Str(device, "Name") };
                Guarded(row, () =>
                {
                    var modules = ModulesOf(device).Select(m => (m, addresses: Addresses(m))).Where(x => !x.m.IsRack || x.addresses.Count > 0).ToList();
                    count += modules.Count;
                    row["modules"] = modules.Select(x => Describe(x.m, x.addresses)).ToList();
                });
                rows.Add(row);
            }
            NotAllFailed(rows, read);
            answer["module_count"] = count;
            answer["modules"] = rows;
            LeftOut(answer, "stations", first, read, devices.Count);
        }

        static Dictionary<string, object> Describe(Module module, List<string> addresses)
        {
            var (order, firmware) = OrderNumber(module.Item);
            var row = new Dictionary<string, object>
            {
                ["slot"] = module.Slot,
                ["name"] = Late.Str(module.Item, "Name"),
                ["type"] = Text(module.Item, "TypeName") ?? NotAvailable,
                ["order_number"] = order ?? NotAvailable,
                ["firmware"] = firmware ?? NotAvailable,
            };
            if (addresses.Count > 0) row["addresses"] = addresses;
            try
            {
                if (IsFCpu(module.Item) || module.AnyFailSafe())
                {
                    // a valve terminal's coils are standard, only its safety part is not (bug 170): then say which addresses are which
                    var safe = addresses.Count == 0 ? addresses : Addresses(module, failSafeOnly: true);
                    row["fail_safe"] = true;
                    if (safe.Count < addresses.Count) row["fail_safe_addresses"] = safe.Count > 0 ? (object)safe : NoneFailSafe;
                }
            }
            catch (Exception) { row["fail_safe"] = NotAvailable; }    // unknown is not "standard"
            return row;
        }

        static void Network(Dictionary<string, object> answer, object project, List<(object device, string group)> devices, int? from, int? limit)
        {
            if (OpennessRuntime.FindType(OpennessNames.NetworkInterface) == null)
            {
                answer["interfaces"] = NotAvailable + ": this TIA Portal version does not offer network interfaces to programs";
                return;
            }
            var rows = new List<Dictionary<string, object>>();
            var noSystem = new List<string>();
            var ips = new List<(string ip, string subnet, string where)>();
            foreach (var (device, _) in Each(devices, "Reading the network interfaces"))
            {
                var station = Late.Str(device, "Name");
                var failed = new Dictionary<string, object> { ["station"] = station };
                Guarded(failed, () =>
                {
                    foreach (var part in ModulesOf(device).SelectMany(m => m.Parts))
                    {
                        var net = Late.GetService(part, OpennessNames.NetworkInterface);
                        if (net == null) continue;
                        var row = Interface(station, part, net, out var ip, out var subnet, out var deviceWithoutSystem);
                        rows.Add(row);
                        if (ip != null) ips.Add((ip, subnet, station + " " + row["interface"]));
                        if (deviceWithoutSystem && !noSystem.Contains(station)) noSystem.Add(station);
                    }
                });
                if (failed.Count > 1) rows.Add(failed);
            }
            var subnets = Late.Items(Late.TryGet(project, "Subnets")).Select(s => new Dictionary<string, object>
            {
                ["name"] = Late.Str(s, "Name"),
                ["type"] = Text(s, "NetType") ?? NotAvailable,
                ["io_systems"] = Late.Items(Late.TryGet(s, "IoSystems")).Select(i => Late.Str(i, "Name")).ToList(),
            }).ToList();
            if (subnets.Count > 0) answer["subnets"] = subnets;

            var same = ips.GroupBy(x => x.ip, StringComparer.Ordinal).Where(g => g.Count() > 1).ToList();
            if (same.Count > 0)
                answer["same_ip_twice"] = same.Select(g => g.Key + ": " + string.Join(", ", g.Select(x => x.where)) +
                    (g.Select(x => x.subnet).Distinct().Count() > 1 ? " (not all in one subnet, so it can be on purpose)" : "")).ToList();
            if (noSystem.Count > 0) answer["in_no_io_system"] = noSystem;
            // "all" pages by station for the modules; its interfaces come whole
            var paged = !answer.ContainsKey("modules");
            var first = paged ? First(from) : 0;
            var shown = rows.Skip(first).Take((paged ? limit : null) ?? MostInterfaces).ToList();
            NotAllFailed(rows, devices.Count);
            answer["interfaces"] = shown;
            LeftOut(answer, "interfaces", first, shown.Count, rows.Count);
        }

        internal static Dictionary<string, object> Interface(string station, object part, object net, out string ip, out string subnet, out bool deviceWithoutSystem)
        {
            var row = new Dictionary<string, object> { ["station"] = station, ["interface"] = Text(part, "Label") ?? Late.Str(part, "Name") };
            var node = Late.Items(Late.TryGet(net, "Nodes")).FirstOrDefault();
            var bus = (Text(node, "NodeType") ?? Text(net, "InterfaceType") ?? NotAvailable);
            var address = Text(node, "Address");
            ip = null;
            subnet = Late.Str(Late.TryGet(node, "ConnectedSubnet"), "Name");
            if (bus != "Ethernet")
            {
                row["type"] = bus;
                row["address"] = address ?? NotAvailable;
            }
            else
            {
                var source = Text(node, "IpProtocolSelection");
                row["ip"] = address ?? NotAvailable;
                if (Text(node, "SubnetMask") is string mask) row["mask"] = mask;
                if (Text(node, "UseRouter") == "True" && Text(node, "RouterAddress") is string router) row["router"] = router;
                if (source != null && source != "Project") row["ip_set_by"] = source;
                else if (address != null && address != "0.0.0.0") ip = address;
                row["profinet_name"] = Text(node, "PnDeviceName") ?? NotAvailable;
            }
            row["subnet"] = subnet ?? "not connected";

            var controls = Late.Items(Late.TryGet(net, "IoControllers")).Select(c => Late.Str(Late.TryGet(c, "IoSystem"), "Name")).Where(n => n != null).ToList();
            var connectors = Late.Items(Late.TryGet(net, "IoConnectors"));
            // a device has a connector for each controller it could have; those without an IO system are free places, not a fault
            var used = connectors.Select(c => (connector: c, system: Late.Str(Late.TryGet(c, "ConnectedToIoSystem"), "Name"))).Where(c => c.system != null).ToList();
            if (controls.Count > 0) row["controller_of"] = string.Join(", ", controls);
            if (used.Count > 0)
            {
                row["io_system"] = string.Join(", ", used.Select(u => u.system));
                if (Text(used[0].connector, "PnDeviceNumber") is string number) row["device_number"] = number;
            }
            deviceWithoutSystem = connectors.Count > 0 && used.Count == 0 && controls.Count == 0 && (Text(net, "InterfaceOperatingMode") ?? "").Contains("IoDevice");
            return row;
        }

        // ---------------------------------------------------------------- the walk

        /// <summary>Every device with the group it is in (null: directly in the project).</summary>
        internal static IEnumerable<(object device, string group)> Devices(object project)
        {
            foreach (var d in Late.Items(Late.TryGet(project, "Devices"))) yield return (d, null);
            foreach (var g in Late.Items(Late.TryGet(project, "DeviceGroups")))
                foreach (var d in InGroup(g, Late.Str(g, "Name"))) yield return d;
            var ungrouped = Late.TryGet(project, "UngroupedDevicesGroup");
            if (ungrouped != null)
                foreach (var d in InGroup(ungrouped, "ungrouped devices")) yield return d;
        }

        static IEnumerable<(object device, string group)> InGroup(object group, string path)
        {
            foreach (var d in Late.Items(Late.TryGet(group, "Devices"))) yield return (d, path);
            foreach (var g in Late.Items(Late.TryGet(group, "Groups")))
                foreach (var d in InGroup(g, path + "/" + Late.Str(g, "Name"))) yield return d;
        }

        /// <summary>
        /// The rack and what is plugged in, by slot. What is built into one of them is one of its Parts. <paramref name="countOnly"/> does not look
        /// inside what is built in, where nothing is plugged in (V20, 69 devices: the same 293 modules either way).
        /// </summary>
        internal static List<Module> ModulesOf(object device, bool countOnly = false)
        {
            var found = new List<Module>();
            void Walk(object items, Module inside, int above)
            {
                foreach (var item in Late.Items(items))
                {
                    if (Late.TryGet(item, "IsPlugged") is bool plugged && !plugged) continue;
                    var at = inside;
                    var builtInto = inside != null && Late.TryGet(item, "IsBuiltIn") is bool builtIn && builtIn;
                    if (builtInto && countOnly) continue;
                    if (!builtInto)
                    {
                        var slot = Convert.ToString(Late.TryGet(item, "PositionNumber"), CultureInfo.InvariantCulture);
                        // a plugged submodule of a GSD device stands beside its module and counts from 0 again: "0" would be the head's slot (bug 175)
                        if (inside == null && IoLink.IsSubmodule(item)) slot = IoLink.SlotOf(item) ?? slot;
                        at = new Module { Item = item, IsRack = IsRack(item), Slot = inside == null || inside.IsRack ? slot : inside.Slot + "." + slot };
                        found.Add(at);
                    }
                    at.Parts.Add(item);
                    at.Above.Add(inside == null ? ((Module, int)?)null : (inside, above));
                    Walk(Late.Get(item, "DeviceItems"), at, at.Parts.Count - 1);
                }
            }
            Walk(Late.Get(device, "DeviceItems"), null, 0);
            return found.OrderBy(m => m.IsRack ? 0 : 1).ThenBy(m => int.TryParse((m.Slot ?? "").Split('.')[0], out var n) ? n : int.MaxValue).ToList();
        }

        /// <summary>A rail or rack without an order number of its own (a GSD device's is type R). A real rail with one is a part to order: a module.</summary>
        static bool IsRack(object item)
        {
            var type = Late.Str(item, "TypeIdentifier") ?? "";
            return type.StartsWith("System:Rack", StringComparison.OrdinalIgnoreCase) ||
                   (type.StartsWith("GSD", StringComparison.OrdinalIgnoreCase) && type.Split('/').Skip(1).FirstOrDefault() == "R");
        }

        internal static Module Head(List<Module> modules) =>
            modules.FirstOrDefault(m => IsA(m.Item, "CPU") || IsA(m.Item, "HM")) ?? modules.FirstOrDefault();

        /// <summary>One of TIA Portal's kinds of device item. An item can have two at once: "HM, CompactModule" (ET 200eco PN, V20, tools/HwProbe iolink, 2026-12-29).</summary>
        internal static bool IsA(object item, string kind) => (Late.Str(item, "Classification") ?? "").Split(',').Any(c => c.Trim() == kind);

        /// <summary>A CPU has no F-address of its own; its safety mode is an attribute that a standard CPU does not have.</summary>
        internal static bool IsFCpu(object item) => IsA(item, "CPU") && Text(item, "Failsafe_FCapabilityActivated") == "True";

        internal static (string order, string firmware) OrderNumber(object item)
        {
            const string prefix = "OrderNumber:";
            var type = Late.Str(item, "TypeIdentifier") ?? "";
            if (!type.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return (Text(item, "OrderNumber"), Text(item, "FirmwareVersion"));
            var parts = type.Substring(prefix.Length).Split('/');
            return (parts[0].Trim(), parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : Text(item, "FirmwareVersion"));
        }

        internal static List<string> Addresses(Module module, bool failSafeOnly = false) =>
            Ranges(module, failSafeOnly).Select(r => "%" + r.area + r.start + (r.bytes > 1 ? "…" + (r.start + r.bytes - 1) : "")).Distinct().ToList();

        /// <summary>The input and output bytes of a module, each stretch once.</summary>
        internal static List<(char area, int start, int bytes)> Ranges(Module module, bool failSafeOnly = false)
        {
            var found = new List<(char, int, int)>();
            foreach (var part in module.Parts.Where((_, i) => !failSafeOnly || module.IsFailSafe(i)))
                foreach (var address in Late.Has(part, "Addresses") ? Late.Items(Late.Get(part, "Addresses")) : new List<object>())
                {
                    var io = Late.Str(address, "IoType");
                    var area = io == "Input" ? 'I' : io == "Output" ? 'Q' : '\0';     // Diagnosis and Substitute have no I/O bytes
                    if (area == '\0' || !(Late.TryGet(address, "StartAddress") is int start) || start < 0) continue;
                    var range = (area, start, Late.TryGet(address, "Length") is int bits ? Math.Max(1, (bits + 7) / 8) : 1);
                    if (!found.Contains(range)) found.Add(range);
                }
            return found;
        }

        // ---------------------------------------------------------------- small things

        internal static List<(object device, string group)> Choose(List<(object device, string group)> all, string station)
        {
            if (string.IsNullOrWhiteSpace(station)) return all;
            station = station.Trim();
            bool Is(object x) => string.Equals(Late.Str(x, "Name"), station, StringComparison.OrdinalIgnoreCase);
            var found = all.Where(d => Is(d.device)).ToList();
            // the user knows a PLC by its CPU's name, not as "S7-1500 station_1"
            if (found.Count == 0) found = all.Where(d => Late.Items(Late.TryGet(d.device, "DeviceItems")).Any(i => Is(i) || Late.Items(Late.TryGet(i, "DeviceItems")).Any(Is))).ToList();
            if (found.Count == 0) found = all.Where(d => (Late.Str(d.device, "Name") ?? "").IndexOf(station, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (found.Count == 0) throw new UserError("No station or module is named '" + station + "'. tia_list_hardware without arguments lists the " + all.Count + " stations.");
            return found;
        }

        internal static IEnumerable<(object device, string group)> Each(List<(object device, string group)> devices, string doing)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var said = TimeSpan.Zero;
            for (var i = 0; i < devices.Count; i++)
            {
                if (i == 0 || watch.Elapsed - said >= TiaSession.PlcProgressEvery)
                {
                    said = watch.Elapsed;
                    JobProgress.Set(doing + ": station " + (i + 1) + " of " + devices.Count);
                }
                yield return devices[i];
            }
        }

        /// <summary>One station that cannot be read is said on its row; the others are still listed.</summary>
        internal static void Guarded(Dictionary<string, object> row, Action read)
        {
            try { read(); }
            catch (Exception e)
            {
                while (e.InnerException != null) e = e.InnerException;
                row["not_read"] = "TIA Portal did not answer for this station: " + e.Message;
            }
        }

        /// <summary>No station answered: TIA Portal is busy or gone, which is an error and not a list.</summary>
        static void NotAllFailed(IEnumerable<object> rows, int stations)
        {
            var failed = rows.OfType<Dictionary<string, object>>().Where(r => r.ContainsKey("not_read")).ToList();
            if (stations > 0 && failed.Count == stations) throw new UserError("The hardware could not be read. " + failed[0]["not_read"]);
        }

        internal static int First(int? from) => Math.Max(1, from ?? 1) - 1;

        internal static void LeftOut(Dictionary<string, object> answer, string things, int first, int shown, int total)
        {
            if (first == 0 && shown >= total) return;
            answer["left_out"] = shown == 0 ? "There are only " + total + " " + things + "."
                : "Only " + things + " " + (first + 1) + "–" + (first + shown) + " of " + total + " are listed" +
                  (first + shown < total ? ": go on with from=" + (first + shown + 1) + ", or name one station." : ".");
        }

        /// <summary>A property or attribute as text; null when the object does not have it, or it is empty.</summary>
        internal static string Text(object target, string name)
        {
            if (target == null) return null;
            var value = Late.TryGet(target, name);
            if (value == null)
            {
                try { value = Late.Call(target, "GetAttribute", name); }
                catch (Exception) { return null; }
            }
            var text = Convert.ToString(value, CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
    }
}
