using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// The IO-Link ports of a device (backlog item 40). Reads only. Seen with tools/HwProbe find on V20 (2026-12-29, masters of three makers): in a GSD device
    /// a port is a plugged submodule ("IOL_I_ 4 Byte", "Standard digital input", "Deactivated"). It stands beside its master in the station, not below it;
    /// its attribute Container is the master, and PnSubslotNumber counts within it. That number is not the one printed at the socket: one maker's port 1
    /// has sub-slot 1, another's sub-slot 2. So the sub-slot is said, never a port number.
    /// Siemens' own masters (ET 200eco PN, tools/HwProbe iolink): each port is built in, of the kind IoLinkModule, named "Port_1" as at the socket, its
    /// setting is its TypeName ("IO-Link 2I + PQI"); ActivatePort1 on the head switches it off, ConfigurationWithoutS7PCT tells whether S7-PCT may have a say.
    /// An ET 200SP master (CM 4xIO-Link V1.0 to V2.2) is one item for all four ports, with one address range: its ports are not known one by one.
    /// </summary>
    internal static class IoLink
    {
        internal sealed class Port
        {
            internal object Item;
            public string SubSlot, Name, Set;
            /// <summary>As printed at the socket; null when TIA Portal does not say it.</summary>
            public string Number;
            public List<string> Addresses = new List<string>();
            /// <summary>Null: could not be read.</summary>
            public bool? FailSafe;
            public bool Off, Pct;
        }

        internal sealed class Master
        {
            internal object Item;
            public string Name, Slot;
            public List<Port> Ports = new List<Port>();
        }

        internal sealed class Found
        {
            public List<Master> Masters = new List<Master>();
            /// <summary>Siemens' own masters: every port is known as one.</summary>
            internal readonly List<Master> Own = new List<Master>();
            /// <summary>What says IO-Link in its name, but has no such port here.</summary>
            public List<string> Unread = new List<string>();
        }

        static readonly Regex Says = new Regex(@"IO[- ]?Link|\bIOL(?![a-z])", RegexOptions.IgnoreCase);
        // "IOL8" in a device's name is its number of ports; "/IOL" alone can be a power supply that is itself an IO-Link device
        static readonly Regex IsMaster = new Regex(@"IO[- ]?Link|IO-L\b|\bIOL\d", RegexOptions.IgnoreCase);
        static readonly Regex SaysOff = new Regex(@"^\s*(disabled|deactivated|deaktiviert|inactive|inaktiv)\b", RegexOptions.IgnoreCase);

        /// <summary>A submodule of a GSD device that is plugged in, not built in: TIA Portal gives it beside its module.</summary>
        internal static bool IsSubmodule(object item)
        {
            var type = Late.Str(item, "TypeIdentifier") ?? "";
            return type.StartsWith("GSD", StringComparison.OrdinalIgnoreCase) && type.Split('/').Skip(1).FirstOrDefault() == "SM";
        }

        internal static object Container(object item)
        {
            var found = Late.TryGet(item, "Container");
            if (found != null) return found;
            try { return Late.Call(item, "GetAttribute", "Container"); }
            catch (Exception) { return null; }
        }

        internal static string Position(object item) => Convert.ToString(Late.TryGet(item, "PositionNumber"), CultureInfo.InvariantCulture);

        /// <summary>"4.1": the slot of its module and its sub-slot; null when TIA Portal does not say them.</summary>
        internal static string SlotOf(object submodule)
        {
            var module = Container(submodule);
            var sub = Hardware.Text(submodule, "PnSubslotNumber");
            return module == null || sub == null ? null : Position(module) + "." + sub;
        }

        public static Found Of(object device)
        {
            var found = new Found();
            var groups = new List<Master>();
            var named = new List<object>();
            foreach (var item in Late.Items(Late.Get(device, "DeviceItems")))
            {
                if (Late.TryGet(item, "IsPlugged") is bool plugged && !plugged) continue;
                var set = Hardware.Text(item, "TypeName") ?? Late.Str(item, "Name") ?? "";
                if (!IsSubmodule(item))
                {
                    if (!IsMaster.IsMatch(set) && !IsMaster.IsMatch(Hardware.Text(item, "ShortDesignation") ?? "")) continue;
                    named.Add(item);
                    var own = new Master { Item = item, Name = Late.Str(item, "Name"), Slot = Position(item) };
                    if (!IsGsd(item)) BuiltIn(item, item, own.Ports);
                    if (own.Ports.Count > 0) found.Own.Add(own);
                    continue;
                }
                var container = Container(item);
                if (container == null) { if (Says.IsMatch(set)) found.Unread.Add(set.Trim() + ": TIA Portal does not say which master it belongs to"); continue; }
                var master = groups.FirstOrDefault(g => g.Item.Equals(container));
                if (master == null) groups.Add(master = new Master { Item = container, Name = Late.Str(container, "Name"), Slot = Position(container) });
                master.Ports.Add(Read(item, set.Trim()));
            }
            // one part of a master that says IO-Link makes all of it ports: the others are set to a digital input, or off
            found.Masters = groups.Where(g => Says.IsMatch(g.Name ?? "") || Says.IsMatch(Hardware.Text(g.Item, "TypeName") ?? "") || g.Ports.Any(p => Says.IsMatch(p.Set))).Concat(found.Own).ToList();
            foreach (var master in found.Masters)
                master.Ports = master.Ports.OrderBy(p => int.TryParse(p.SubSlot, out var n) ? n : int.MaxValue).ToList();
            // the head of a device names what its modules have: only one with no master at all is open
            var head = named.FirstOrDefault(i => (Late.Str(i, "TypeIdentifier") ?? "").Contains("/DAP/"));
            foreach (var item in named.Where(i => i == head ? found.Masters.Count == 0 && named.Count == 1 : !found.Masters.Any(m => m.Item.Equals(i))))
                found.Unread.Add(Late.Str(item, "Name") + (IsGsd(item) ? ": the name says IO-Link, but no IO-Link port is set up in the project" : ": TIA Portal gives the ports of this master only as one whole, not one by one" + Together(item)));
            return found;
        }

        static bool IsGsd(object item) => (Late.Str(item, "TypeIdentifier") ?? "").StartsWith("GSD", StringComparison.OrdinalIgnoreCase);

        internal const string InPct = "may set up more on these ports; the project does not show it";

        static void BuiltIn(object items, object head, List<Port> ports)
        {
            foreach (var item in Late.Items(Late.Get(items, "DeviceItems")))
            {
                var number = Regex.Match(Late.Str(item, "Name") ?? "", @"^Port_(\d+)$");
                if (number.Success && Hardware.IsA(item, "IoLinkModule"))
                {
                    var port = Read(item, Hardware.Text(item, "TypeName") ?? Hardware.NotAvailable);
                    port.Number = number.Groups[1].Value;
                    port.Off |= Hardware.Text(head, "ActivatePort" + port.Number) == "False";
                    port.Pct = Hardware.Text(item, "ConfigurationWithoutS7PCT") == "False";
                    ports.Add(port);
                }
                BuiltIn(item, head, ports);
            }
        }

        static string Together(object master)
        {
            var all = new Hardware.Module { Item = master };
            foreach (var part in new[] { master }.Concat(Late.Items(Late.Get(master, "DeviceItems")))) all.Parts.Add(part);
            var addresses = Hardware.Addresses(all);
            return addresses.Count == 0 ? "" : " (" + string.Join(", ", addresses) + ")";
        }

        static Port Read(object item, string set)
        {
            var port = new Port { Item = item, SubSlot = Hardware.Text(item, "PnSubslotNumber"), Name = Late.Str(item, "Name"), Set = set, Off = SaysOff.IsMatch(set) };
            var module = new Hardware.Module { Item = item };
            module.Parts.Add(item);
            module.Above.Add(null);
            port.Addresses = Hardware.Addresses(module);
            try { port.FailSafe = module.AnyFailSafe(); }
            catch (Exception) { port.FailSafe = null; }
            return port;
        }

        /// <summary>For tia_list_ports: every port of the stations asked for, only how many of the whole project.</summary>
        internal static Dictionary<string, object> Describe(string station, Master master, bool full)
        {
            var row = new Dictionary<string, object> { ["station"] = station, ["master"] = master.Name, ["slot"] = master.Slot };
            if (full && master.Ports.Any(p => p.Pct)) row["s7_pct"] = InPct;
            row["ports"] = !full ? master.Ports.Count : (object)master.Ports.Select(p =>
            {
                var port = new Dictionary<string, object> { ["sub_slot"] = p.SubSlot ?? Hardware.NotAvailable, ["set_to"] = p.Set };
                if (p.Number != null) port["port"] = p.Number;
                if (p.Off) port["off"] = true;
                if (p.Addresses.Count > 0) port["addresses"] = p.Addresses;
                if (p.FailSafe != false) port["fail_safe"] = p.FailSafe.HasValue ? true : (object)Hardware.NotAvailable;
                return port;
            }).ToList();
            return row;
        }
    }
}
