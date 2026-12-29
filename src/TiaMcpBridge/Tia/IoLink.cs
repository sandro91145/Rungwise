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
    /// </summary>
    internal static class IoLink
    {
        internal sealed class Port
        {
            public string SubSlot, Name, Set;
            public List<string> Addresses = new List<string>();
            /// <summary>Null: could not be read.</summary>
            public bool? FailSafe;
            public bool Off;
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
            /// <summary>What says IO-Link in its name, but has no port that could be read.</summary>
            public List<string> Unread = new List<string>();
        }

        static readonly Regex Says = new Regex(@"IO[- ]?Link|\bIOL(?![a-z])", RegexOptions.IgnoreCase);
        // "IOL8" in a device's name is its number of ports; "/IOL" alone can be a power supply that is itself an IO-Link device
        static readonly Regex IsMaster = new Regex(@"IO[- ]?Link|\bIOL\d", RegexOptions.IgnoreCase);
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
                if (!IsSubmodule(item)) { if (IsMaster.IsMatch(set)) named.Add(item); continue; }
                var container = Container(item);
                if (container == null) { if (Says.IsMatch(set)) found.Unread.Add(set.Trim() + ": TIA Portal does not say which master it belongs to"); continue; }
                var master = groups.FirstOrDefault(g => g.Item.Equals(container));
                if (master == null) groups.Add(master = new Master { Item = container, Name = Late.Str(container, "Name"), Slot = Position(container) });
                master.Ports.Add(Read(item, set.Trim()));
            }
            // one part of a master that says IO-Link makes all of it ports: the others are set to a digital input, or off
            found.Masters = groups.Where(g => Says.IsMatch(g.Name ?? "") || Says.IsMatch(Hardware.Text(g.Item, "TypeName") ?? "") || g.Ports.Any(p => Says.IsMatch(p.Set))).ToList();
            foreach (var master in found.Masters)
                master.Ports = master.Ports.OrderBy(p => int.TryParse(p.SubSlot, out var n) ? n : int.MaxValue).ToList();
            // the head of a device names what its modules have: only one with no master at all is open
            var head = named.FirstOrDefault(i => (Late.Str(i, "TypeIdentifier") ?? "").Contains("/DAP/"));
            foreach (var item in named.Where(i => i == head ? found.Masters.Count == 0 && named.Count == 1 : !found.Masters.Any(m => m.Item.Equals(i))))
                found.Unread.Add(Late.Str(item, "Name") + ": the name says IO-Link, but its ports cannot be read here");
            return found;
        }

        static Port Read(object item, string set)
        {
            var port = new Port { SubSlot = Hardware.Text(item, "PnSubslotNumber"), Name = Late.Str(item, "Name"), Set = set, Off = SaysOff.IsMatch(set) };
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
            row["ports"] = !full ? master.Ports.Count : (object)master.Ports.Select(p =>
            {
                var port = new Dictionary<string, object> { ["sub_slot"] = p.SubSlot ?? Hardware.NotAvailable, ["set_to"] = p.Set };
                if (p.Addresses.Count > 0) port["addresses"] = p.Addresses;
                if (p.FailSafe != false) port["fail_safe"] = p.FailSafe.HasValue ? true : (object)Hardware.NotAvailable;
                return port;
            }).ToList();
            return row;
        }
    }
}
