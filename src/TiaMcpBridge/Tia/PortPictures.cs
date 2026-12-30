using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Tia
{
    /// <summary>What the app's Ports tab shows of one device (backlog item 29): the same reading and checks as tia_list_ports, as plain data without a TIA Portal object in it.</summary>
    internal static class PortPictures
    {
        // the settings of item 28 in the words of the tab
        static readonly Dictionary<string, string> Labels = new Dictionary<string, string>
        {
            ["on"] = "Port", ["speed"] = "Speed and duplex", ["autonegotiation"] = "Autonegotiation", ["monitoring"] = "Port monitoring",
            ["end_of_topology_discovery"] = "Topology discovery", ["end_of_accessible_devices"] = "Detection of accessible devices", ["end_of_sync_domain"] = "Sync domain",
            ["alternative_partners"] = "Alternative partners", ["medium"] = "Medium", ["cable"] = "Cable", ["cable_length"] = "Cable length",
            ["signal_delay_by"] = "Signal delay set by", ["signal_delay_time"] = "Signal delay",
        };

        public static List<(string name, object device)> Stations(TiaSession session) =>
            Hardware.Devices(session.Project).Select(d => (Late.Str(d.device, "Name") ?? "(no name)", d.device)).ToList();

        public static DevicePicture Read(object device)
        {
            var all = Hardware.ModulesOf(device);
            var modules = all.Where(m => !m.IsRack).ToList();
            var head = Hardware.Head(modules);
            var ports = Ports.Of(device);
            Ports.CheckPorts(ports);
            var several = ports.Select(p => p.Interface).Distinct().Count() > 1;
            // a module in a module ("1.1": a bus adapter, a submodule of a GSD device) has no slot of its own on the rail
            var plugged = modules.Where(m => m != head && !(m.Slot ?? "").Contains(".") && !IsRail(m) && !IsPortOnly(m))
                .OrderBy(m => BySlot(m.Slot)).Select(m => (item: m.Item, module: m, picture: new ModulePicture { Slot = m.Slot, Name = Late.Str(m.Item, "Name"), Article = Hardware.OrderNumber(m.Item).order, FailSafe = FailSafe(m) , Front = ModuleFront.For(Late.Str(m.Item, "TypeIdentifier")), HasIo = Inside(modules, m).Any(x => Hardware.Ranges(x).Count > 0) })).ToList();
            var picture = new DevicePicture
            {
                Name = Late.Str(device, "Name"),
                Type = head == null ? null : Hardware.Text(head.Item, "TypeName"),
                Article = head == null ? null : Hardware.OrderNumber(head.Item).order,
                Modules = plugged.Select(m => m.picture).ToList(),
                PortParts = modules.Where(m => m != head && IsPortOnly(m)).Select(m => Hardware.OrderNumber(m.Item).order).Where(o => o != null).Distinct().ToList(),
                Ports = ports.Select(p => Picture(p, several)).ToList(),
            };
            var links = IoLink.Of(device);
            if (links.Unread.Count > 0) picture.Note = "IO-Link: " + string.Join("; ", links.Unread) + ".";
            picture.Addresses = all.Sum(m => Hardware.Addresses(m).Count);
            picture.Kind = KindOf(head != null && Hardware.IsA(head.Item, "CPU"), picture.Article, picture.Modules.Count, picture.Ports.Count);
            var sockets = links.Masters.ToDictionary(m => m, Printed);
            foreach (var master in links.Masters.OrderBy(m => BySlot(m.Slot)))
            {
                var on = plugged.FirstOrDefault(m => m.item.Equals(master.Item)).picture;
                var printed = sockets[master] != null && sockets.Values.Count(s => s == sockets[master]) == 1 ? sockets[master] : null;
                picture.Ports.AddRange(master.Ports.Select(p =>
                {
                    var spot = p.SubSlot == null ? null : on?.Front?.Spots.Find(s => s.SubSlot == p.SubSlot);
                    var port = Picture(master, p, on, spot?.Printed ?? printed);
                    port.Spot = spot;
                    return port;
                }));
            }
            foreach (var (item, module, drawn) in plugged)
                if (drawn.Front != null) picture.Ports.AddRange(drawn.Front.Spots.Where(s => s.Pins.Length > 0).Select(s => Picture(drawn, s, Hardware.Ranges(module))));
            // one housing: its data areas are no modules, and a place for each would look like one more socket, so one place opens them all (item 49)
            if (DeviceLayout.Of(picture).Shape.Closed) { if (Housing(modules, links.Masters.SelectMany(m => m.Ports).SelectMany(p => p.Addresses)) is PortPicture io) picture.Ports.Add(io); }
            else
                foreach (var (item, module, drawn) in plugged)
                    if (drawn.HasIo && (drawn.Front?.Whole != null || !picture.Ports.Any(p => p.On == drawn))) picture.Ports.Add(Whole(drawn, Inside(modules, module).SelectMany(m => Hardware.Ranges(m)).Distinct().ToList()));
            return picture;
        }

        internal const string SocketKey = "Socket ", ModuleKey = "Module ", HousingKey = "Inputs and outputs";

        /// <summary>All inputs and outputs of a device that is one housing, by slot; null when it has none, or when each of them is at an IO-Link socket already.</summary>
        static PortPicture Housing(List<Hardware.Module> modules, IEnumerable<string> atSockets)
        {
            if (modules.SelectMany(m => Hardware.Addresses(m)).All(new HashSet<string>(atSockets).Contains)) return null;
            var seen = new HashSet<(char, int, int)>();
            var areas = modules.OrderBy(m => BySlot((m.Slot ?? "").Split('.')[0])).ThenBy(m => m.Slot, StringComparer.Ordinal)
                .Select(m => (module: m, ranges: Hardware.Ranges(m).Where(r => seen.Add(r)).ToList())).Where(m => m.ranges.Count > 0).ToList();
            if (areas.Count == 0) return null;
            var picture = new PortPicture { Key = HousingKey, Label = "I/O: " + areas.Count + (areas.Count == 1 ? " slot" : " slots"), Title = "all its inputs and outputs", IsModule = true, IsHousing = true, Channels = new List<ChannelPicture>() };
            foreach (var (module, ranges) in areas)
            {
                var safe = FailSafe(module);
                if (Bits(module, ranges) is List<ChannelPicture> bits) { picture.Channels.AddRange(bits); continue; }
                picture.Channels.AddRange(ranges.Select(r => new ChannelPicture { Pin = "Slot " + (module.Slot ?? "?") + (r.area == 'I' ? ", inputs" : ", outputs") + (safe == null ? "" : " (" + safe + ")"), Address = Signals.Bytes(r.area, r.start, r.bytes) }));
            }
            picture.Addresses = areas.Sum(a => a.ranges.Count);
            return picture;
        }

        /// <summary>Socket and pin of every bit of a field block's module, where the maker's device file names them; null when it does not, or the project has another size than that.</summary>
        internal static List<ChannelPicture> Bits(Hardware.Module module, List<(char area, int start, int bytes)> ranges)
        {
            var words = BlockBits.Of(Late.Str(module.Item, "TypeIdentifier"));
            return words == null || ranges.Count != 1 || ranges[0].bytes != 1 ? null
                 : words.Select((w, bit) => new ChannelPicture { Pin = w, Address = "%" + ranges[0].area + ranges[0].start + "." + bit, HasTag = true }).ToList();
        }

        /// <summary>Socket and pin of each bit of a module, by address; null when they are not known. The words of a field block's device file stand as the pin.</summary>
        internal static Dictionary<string, (string socket, string pin)> Pins(Hardware.Module module)
        {
            var ranges = Hardware.Ranges(module);
            if (Bits(module, ranges) is List<ChannelPicture> bits) return bits.ToDictionary(b => b.Address, b => ((string)null, b.Pin));
            if (!(ModuleFront.For(Late.Str(module.Item, "TypeIdentifier")) is ModuleFront front)) return null;
            var found = new Dictionary<string, (string, string)>();
            foreach (var spot in front.Spots)
                foreach (var (pin, bit) in spot.Pins)
                    if (front.AddressOf(spot, bit, ranges) is string address) found[address] = found.TryGetValue(address, out var other) ? (other.Item1 + ", " + spot.Printed, other.Item2 == pin ? pin : other.Item2 + ", " + pin) : (spot.Printed, pin);
            return found.Count == 0 ? null : found;
        }

        /// <summary>The IO-Link port behind each stretch of addresses of a device: the socket as printed, or the number of the port.</summary>
        internal static Dictionary<string, string> LinkSockets(object device)
        {
            var found = new Dictionary<string, string>();
            foreach (var master in IoLink.Of(device).Masters)
            {
                var front = ModuleFront.For(Late.Str(master.Item, "TypeIdentifier"));
                foreach (var port in master.Ports)
                    if ((port.SubSlot == null ? null : front?.Spots.Find(s => s.SubSlot == port.SubSlot))?.Printed is string printed) foreach (var a in port.Addresses) found[a] = printed;
                    else if (port.Number != null) foreach (var a in port.Addresses) found[a] = "IO-Link port " + port.Number;
            }
            return found;
        }

        /// <summary>A module and what is plugged into it ("2" and "2.1").</summary>
        internal static List<Hardware.Module> Inside(List<Hardware.Module> modules, Hardware.Module module) =>
            modules.Where(m => m == module || module.Slot != null && (m.Slot ?? "").StartsWith(module.Slot + ".", StringComparison.Ordinal)).ToList();

        static PortPicture Whole(ModulePicture module, List<(char area, int start, int bytes)> ranges) => new PortPicture
        {
            Key = ModuleKey + module.Slot, Label = string.Join("/", ranges.Select(r => r.area).Distinct().OrderBy(a => a)), Title = "slot " + module.Slot + ", " + module.Name, On = module, IsModule = true, Addresses = ranges.Count,
            Channels = ranges.Select(r => new ChannelPicture { Pin = r.area == 'I' ? "Inputs" : "Outputs", Address = Signals.Bytes(r.area, r.start, r.bytes) }).ToList(),
        };

        static PortPicture Picture(ModulePicture module, SocketSpot spot, List<(char area, int start, int bytes)> ranges)
        {
            var picture = new PortPicture
            {
                Key = SocketKey + module.Slot + " " + spot.Printed, Label = spot.Printed, Title = "slot " + module.Slot + ", " + module.Name, On = module, Spot = spot,
                Channels = spot.Pins.Select(p => new ChannelPicture { Pin = p.pin, Address = module.Front.AddressOf(spot, p.bit, ranges) }).ToList(),
            };
            picture.Addresses = picture.Channels.Count(c => c.Address != null);
            picture.Settings.Add(("Module", module.Front.Words));
            return picture;
        }

        /// <summary>The module and the channels of a socket by its key, read again from the project; null when it is not there any more.</summary>
        internal static (Hardware.Module module, List<string> addresses)? SocketAt(object device, string key)
        {
            foreach (var module in Hardware.ModulesOf(device).Where(m => !m.IsRack))
                if (ModuleFront.For(Late.Str(module.Item, "TypeIdentifier")) is ModuleFront front && front.Spots.Find(s => s.Pins.Length > 0 && SocketKey + module.Slot + " " + s.Printed == key) is SocketSpot spot)
                    return (module, spot.Pins.Select(p => front.AddressOf(spot, p.bit, Hardware.Ranges(module))).Where(a => a != null).ToList());
            return null;
        }

        /// <summary>Which general shape: a wrong guess draws another box, never another port.</summary>
        internal static DeviceKind KindOf(bool cpu, string article, int modules, int ports)
        {
            bool Is(string start) => (article ?? "").Replace(" ", "").StartsWith(start, StringComparison.OrdinalIgnoreCase);
            return cpu ? DeviceKind.Controller : Is("6GK5") ? DeviceKind.Switch : Is("6SL3") ? DeviceKind.Drive
                 : modules > 0 || Is("6ES715") ? DeviceKind.IoStation : ports > 4 ? DeviceKind.Switch : DeviceKind.Other;
        }

        /// <summary>A mounting rail has an order number, and so a line in the hardware list, but is no module to draw.</summary>
        internal static bool IsRail(Hardware.Module module)
        {
            var order = (Hardware.OrderNumber(module.Item).order ?? "").Replace(" ", "");
            return order.StartsWith("6ES7590", StringComparison.OrdinalIgnoreCase) || order.StartsWith("6ES7390", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A port that is plugged in (an SFP or RJ45 module of a switch): it is drawn as a port, so not as a module beside the device too (the owner, 2026-12-29).
        /// A communication module has ports as well, but with an interface of its own: it stays a module.</summary>
        internal static bool IsPortOnly(Hardware.Module module) =>
            module.Parts.Any(p => Late.GetService(p, OpennessNames.NetworkPort) != null) && module.Parts.All(p => Late.GetService(p, OpennessNames.NetworkInterface) == null);

        /// <summary>The mark on the drawing, as tia_list_hardware says it: all of the module, only some of its addresses, or not known.</summary>
        internal static string FailSafe(Hardware.Module module)
        {
            try
            {
                if (!module.AnyFailSafe()) return null;
                return Hardware.Addresses(module, failSafeOnly: true).Count < Hardware.Addresses(module).Count ? "F part" : "F";
            }
            catch (Exception) { return "F ?"; }
        }

        static int BySlot(string slot) => int.TryParse(slot, out var n) ? n : int.MaxValue;

        /// <summary>"X6" when the module is named after its one socket ("X6 IO-Link"), first as the maker names it, else as the project does; null when it is not.</summary>
        internal static string Printed(IoLink.Master master)
        {
            if (master.Ports.Count != 1) return null;
            return new[] { Hardware.Text(master.Item, "TypeName"), master.Name }.Select(n => Regex.Match(n ?? "", @"^\s*(X\d+)(?![A-Za-z0-9])")).Where(m => m.Success).Select(m => m.Groups[1].Value).FirstOrDefault();
        }

        static string At(IoLink.Master master, IoLink.Port port) => port.Number != null ? master.Slot + " P" + port.Number : master.Slot + "." + (port.SubSlot ?? "?");

        internal static string KeyOf(IoLink.Master master, IoLink.Port port) => "IO-Link " + At(master, port) + " " + port.Name;

        static PortPicture Picture(IoLink.Master master, IoLink.Port port, ModulePicture on, string printed)
        {
            var at = printed ?? At(master, port);
            var picture = new PortPicture
            {
                Key = KeyOf(master, port), On = on, Label = "IO-Link " + at, Title = "IO-Link " + at + " (" + master.Name + ")",
                Master = master.Name + ", slot " + master.Slot, SetTo = port.Set, Off = port.Off, SubSlot = port.SubSlot, Addresses = port.Addresses.Count,
            };
            picture.Settings.Add(("Set to", port.Set));
            picture.Settings.Add(("Addresses", port.Addresses.Count == 0 ? "None of its own" : string.Join(", ", port.Addresses)));
            picture.Settings.Add(("Fail-safe", port.FailSafe == null ? Hardware.NotAvailable : port.FailSafe.Value ? "Yes" : "No"));
            picture.Settings.Add(("Master", picture.Master));
            if (port.Pct) picture.Settings.Add(("S7-PCT", IoLink.InPct));
            picture.Settings.Add(("Sub-slot", (port.SubSlot ?? Hardware.NotAvailable) + (port.Number != null ? "" : " (the number printed at the socket can differ)")));
            return picture;
        }

        static PortPicture Picture(Ports.Port port, bool several)
        {
            var label = port.Name.Split(' ')[0];
            var picture = new PortPicture
            {
                Key = port.Path,
                Label = several && port.Interface != null ? port.Interface + " " + label : label,
                Title = (port.Interface == null ? "" : port.Interface + ", ") + port.Name,
                Partner = port.Partners.Count == 0 ? null : string.Join("; ", port.Partners.Select(p => p.Text)),
                PartnerKey = port.Partners.Count == 0 ? null : port.Partners[0].Path,
                PartnerDevice = port.Partners.Count == 0 ? null : port.Partners[0].Station,
                Off = port.On == false,
                Check = port.Check.Count > 0,
                Checks = port.Check.Select(c => char.ToUpperInvariant(c.text[0]) + c.text.Substring(1) + ".").ToList(),
            };
            picture.Address = PortSettings.Name(port);
            picture.PartnerCanChange = true;
            foreach (var (name, value) in Ports.SettingsOf(port))
            {
                picture.Settings.Add((Labels[name], InWords(name, value)));
                if (name == "alternative_partners" && value is true) picture.PartnerCanChange = false;
                if (value == null || !PortSettings.Settable(name)) continue;
                var choice = new PortChoice { Setting = name };
                if (value is bool now) choice.To.Add((InWords(name, !now), now ? "false" : "true"));
                else choice.To.AddRange(PortSettings.Speeds(port.Service).Where(s => s != (string)value).Select(s => (InWords(name, s), s)));
                if (choice.To.Count > 0) picture.Choices[Labels[name]] = choice;
            }
            return picture;
        }

        internal static string InWords(string name, object value)
        {
            if (value == null) return Hardware.NotAvailable;
            if (!(value is bool yes)) return char.ToUpperInvariant(((string)value)[0]) + ((string)value).Substring(1);
            return name.StartsWith("end_of_", StringComparison.Ordinal) ? (yes ? "Stops here" : "Continues")
                 : name == "alternative_partners" ? (yes ? "Yes" : "No") : yes ? "On" : "Off";
        }
    }
}
