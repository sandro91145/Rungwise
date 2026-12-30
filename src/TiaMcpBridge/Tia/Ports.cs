using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// tia_list_ports (backlog item 28): the PROFINET ports as the project has them, their partners in the topology, and four things worth a look.
    /// Reads only. The settings are dynamic attributes: of 58 ports looked at on V20 (tools/HwProbe show, 2026-12-29) all had a speed, 51 could be
    /// switched off, 26 had the topology boundary. One a port lacks is "not available", never "off".
    /// </summary>
    internal static class Ports
    {
        public const int MostPorts = 150;

        // what a port may have, in the order TIA Portal shows it, with the name used in the answer
        internal static readonly (string attribute, string name)[] Settings =
        {
            ("PortActivation", "on"), ("TransmissionRateAndDuplex", "speed"), ("TransmissionRateAutoNegotiation", "autonegotiation"), ("PortMonitoring", "monitoring"),
            ("EndOfTopologyDiscovery", "end_of_topology_discovery"), ("EndOfDetectionOfAccessibleDevices", "end_of_accessible_devices"), ("EndOfSyncDomain", "end_of_sync_domain"),
            ("AlternativePartnerPorts", "alternative_partners"), ("MediumAttachmentType", "medium"), ("CableName", "cable"), ("CableLength", "cable_length"),
            ("SignalDelaySelection", "signal_delay_by"), ("SignalDelayTime", "signal_delay_time"),
        };

        internal sealed class Port
        {
            public string Station, Interface, Name, Path;
            /// <summary>The IO system itself: two of them can have the same name, also in one subnet (V20, tools/HwProbe iosystem, 2026-12-30, bug 177).</summary>
            public object IoSystem;
            public object Service;
            public bool? On, Monitoring;
            public string Speed;
            public readonly List<Partner> Partners = new List<Partner>();
            public readonly List<(string kind, string text)> Check = new List<(string, string)>();
        }

        internal sealed class Partner { public string Text, Path, Station, Speed; }

        public static Dictionary<string, object> List(TiaSession session, string station, bool onlyToCheck, int? from, int? limit)
        {
            var answer = new Dictionary<string, object> { ["note"] = "From the project, not the real cables: no online values, no diagnostics." };
            if (OpennessRuntime.FindType(OpennessNames.NetworkPort) == null)
            {
                answer["ports"] = Hardware.NotAvailable + ": this TIA Portal version does not offer ports to programs";
                return answer;
            }
            var all = Hardware.Devices(session.Project).ToList();
            var chosen = Hardware.Choose(all, station);
            var ports = new List<Port>();
            var without = new List<string>();
            var notRead = new List<string>();
            var masters = new List<(string station, IoLink.Master master)>();
            var unread = new List<string>();
            var before = JobProgress.Current;
            try
            {
                foreach (var (device, _) in Hardware.Each(chosen, "Reading the ports"))
                {
                    var name = Late.Str(device, "Name");
                    var row = new Dictionary<string, object>();
                    var found = new List<Port>();
                    var links = new IoLink.Found();
                    Hardware.Guarded(row, () => { found = Of(device); links = IoLink.Of(device); });
                    masters.AddRange(links.Masters.Select(m => (name, m)));
                    unread.AddRange(links.Unread.Select(u => name + ", " + u));
                    if (row.TryGetValue("not_read", out var why)) notRead.Add(name + ": " + why);
                    else if (found.Count == 0) without.Add(name);
                    ports.AddRange(found);
                }
            }
            finally { JobProgress.Restore(before); }
            if (chosen.Count > 0 && notRead.Count == chosen.Count) throw new UserError("The ports could not be read. " + notRead[0]);

            CheckPorts(ports);
            var whole = chosen.Count == all.Count;
            var lonely = whole ? NotInTopology(ports) : new List<(string system, int connected, int all, List<string> stations)>();

            answer["port_count"] = ports.Count;
            answer["connected"] = ports.Count(p => p.Partners.Count > 0);
            var kinds = ports.SelectMany(p => p.Check).GroupBy(c => c.kind).ToDictionary(g => g.Key, g => (object)g.Count());
            if (lonely.Count > 0) kinds["no partner, though the rest of the IO system has them"] = lonely.Sum(l => l.stations.Count);
            answer["to_check"] = kinds.Count > 0 ? kinds : (object)"nothing found";
            if (kinds.Count > 0) answer["to_check_note"] = "A list to look at; each can be on purpose.";
            if (lonely.Count > 0) answer["stations_without_partner"] = lonely.Select(l => new Dictionary<string, object>
            {
                ["io_system"] = l.system, ["stations_with_partner"] = l.connected + " of " + l.all, ["without"] = l.stations,
            }).ToList();
            if (without.Count > 0) answer["stations_without_ports"] = without;
            if (notRead.Count > 0) answer["not_read"] = notRead;

            var rows = onlyToCheck ? ports.Where(p => p.Check.Count > 0).ToList() : ports;
            var first = Hardware.First(from);
            var shown = rows.Skip(first).Take(limit ?? MostPorts).ToList();
            // every setting of a port costs a call each into TIA Portal and a line in the answer: only for the stations asked for
            var full = !whole || all.Count == 1;
            answer["ports"] = shown.Select(p => Describe(p, full)).ToList();
            if (rows.Count > 0) Hardware.LeftOut(answer, "ports", first, shown.Count, rows.Count);
            if (!onlyToCheck && masters.Count > 0)
            {
                answer["io_link"] = masters.Select(m => IoLink.Describe(m.station, m.master, full)).ToList();
                answer["io_link_note"] = "sub_slot is TIA Portal's number; the number printed at the socket can differ.";
            }
            if (!onlyToCheck && unread.Count > 0) answer["io_link_none"] = unread;
            if (!full && shown.Count > 0) answer["more"] = "station='<name>' gives every setting of that station's ports, IO-Link too.";
            return answer;
        }

        static Dictionary<string, object> Describe(Port port, bool full)
        {
            var row = new Dictionary<string, object> { ["station"] = port.Station };
            if (port.Interface != null) row["interface"] = port.Interface;
            row["port"] = port.Name;
            row["connected_to"] = port.Partners.Count == 0 ? (object)"no partner in the topology" : port.Partners.Select(p => p.Text).ToList();
            if (!full)
            {
                row["on"] = port.On.HasValue ? port.On.Value : (object)Hardware.NotAvailable;
                row["speed"] = Speed(port.Speed);
            }
            else
            {
                var lacks = new List<string>();
                foreach (var (name, value) in SettingsOf(port))
                    if (value == null) lacks.Add(name); else row[name] = value;
                if (lacks.Count > 0) row["not_available"] = lacks;
            }
            if (port.Check.Count > 0) row["check"] = port.Check.Select(c => c.text).ToList();
            return row;
        }

        /// <summary>Every setting in TIA Portal's order: true, false, words, or null for one the port does not have.</summary>
        internal static IEnumerable<(string name, object value)> SettingsOf(Port port)
        {
            foreach (var (attribute, name) in Settings)
            {
                // a fibre port nobody ever touched answers a cable too ("FO_Standard_Cable_GP_50"), and nothing tells it from a chosen one; TIA Portal shows
                // a cable only with a partner (V20, tools/HwProbe cables, 2026-12-29, bug 171)
                var value = attribute == "CableName" && port.Partners.Count == 0 ? null : Hardware.Text(port.Service, attribute);
                yield return (name, value == null ? null : value == "True" ? true : value == "False" ? false : attribute == "TransmissionRateAndDuplex" ? Speed(value) : (object)Words(value));
            }
        }

        // ---------------------------------------------------------------- the checks

        internal static void CheckPorts(List<Port> ports)
        {
            var pairs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var port in ports)
            {
                if (port.On == false && port.Partners.Count > 0)
                    port.Check.Add(("off, but connected", "this port is off, but has a partner in the topology: " + port.Partners[0].Text));
                foreach (var partner in port.Partners)
                {
                    if (port.Speed == null || partner.Speed == null || Rate(port.Speed) == Rate(partner.Speed)) continue;
                    // a pair is said once, on the port that comes first
                    if (!pairs.Add(string.CompareOrdinal(port.Path, partner.Path) < 0 ? port.Path + "|" + partner.Path : partner.Path + "|" + port.Path)) continue;
                    port.Check.Add(("speeds differ", "this port is set to " + Speed(port.Speed) + ", its partner " + partner.Text + " to " + Speed(partner.Speed)));
                }
            }
            // on for some of the connected ports of one station and off for others: often a port that was forgotten
            foreach (var station in ports.Where(p => p.Partners.Count > 0 && p.Monitoring.HasValue).GroupBy(p => p.Station))
            {
                var on = station.Count(p => p.Monitoring == true);
                if (on == 0 || on == station.Count()) continue;
                foreach (var port in station.Where(p => p.Monitoring == false))
                    port.Check.Add(("monitoring only on some ports", "monitoring is off here, but on for " + on + " of the " + station.Count() + " connected ports of this station"));
            }
        }

        /// <summary>Stations of an IO system without any partner while most of the others have one: left out of the topology, or never drawn.</summary>
        internal static List<(string system, int connected, int all, List<string> stations)> NotInTopology(List<Port> ports)
        {
            var found = new List<(string, int, int, List<string>)>();
            foreach (var system in ports.Where(p => p.IoSystem != null).GroupBy(p => p.IoSystem))
            {
                var stations = system.GroupBy(p => p.Station).Select(g => (name: g.Key, connected: g.Any(p => p.Partners.Count > 0))).ToList();
                var connected = stations.Count(s => s.connected);
                if (connected * 2 <= stations.Count || connected == stations.Count) continue;      // no topology kept for this IO system, or a complete one
                found.Add((Late.Str(system.Key, "Name"), connected, stations.Count, stations.Where(s => !s.connected).Select(s => s.name).ToList()));
            }
            return found;
        }

        // ---------------------------------------------------------------- reading

        internal static List<Port> Of(object device)
        {
            var found = new List<Port>();
            var systems = new HashSet<object>();
            var interfaces = new HashSet<string>(StringComparer.Ordinal);
            var station = Late.Str(device, "Name");
            void Walk(object items, string path, string label, object system)
            {
                foreach (var item in Late.Items(items))
                {
                    if (Late.TryGet(item, "IsPlugged") is bool plugged && !plugged) continue;
                    var at = path + "/" + Late.Str(item, "Name");
                    var net = Late.GetService(item, OpennessNames.NetworkInterface);
                    if (net != null)
                    {
                        label = Hardware.Text(item, "Label") ?? Late.Str(item, "Name");
                        if (label != null) interfaces.Add(label);
                        system = Late.Items(Late.TryGet(net, "IoControllers")).Select(c => Late.TryGet(c, "IoSystem"))
                            .Concat(Late.Items(Late.TryGet(net, "IoConnectors")).Select(c => Late.TryGet(c, "ConnectedToIoSystem"))).FirstOrDefault(i => i != null);
                        if (system != null) systems.Add(system);
                    }
                    var service = Late.GetService(item, OpennessNames.NetworkPort);
                    if (service != null) found.Add(Read(station, label, system, at, item, service));
                    Walk(Late.Get(item, "DeviceItems"), at, label, system);
                }
            }
            Walk(Late.Get(device, "DeviceItems"), station, null, null);
            // ports of a bus adapter are not below the interface: they belong to the station's only one
            if (systems.Count == 1) foreach (var port in found.Where(p => p.IoSystem == null && p.Interface == null)) port.IoSystem = systems.First();
            // nor are those of a plug-in module (a 16-port switch, V20, 2026-12-29: P1 to P4); TIA Portal calls them X1 P1 too
            if (interfaces.Count == 1) foreach (var port in found.Where(p => p.Interface == null)) port.Interface = interfaces.First();
            // by interface as they come, then by number: the plug-in modules were read after the built-in ports, as P4, P3, P1, P2
            var order = found.Select(p => p.Interface).Distinct().ToList();
            return found.OrderBy(p => order.IndexOf(p.Interface)).ThenBy(p => Number(p.Name)).ToList();
        }

        /// <summary>7 of "P7R (RJ45_7)"; a port without a number stays behind the others, in the order it was read.</summary>
        internal static int Number(string name)
        {
            var m = Regex.Match(name ?? "", @"^P(?<n>\d{1,4})(?!\d)", RegexOptions.IgnoreCase);
            return m.Success ? int.Parse(m.Groups["n"].Value) : int.MaxValue;
        }

        static Port Read(string station, string label, object system, string path, object item, object service)
        {
            var port = new Port { Station = station, Interface = label, IoSystem = system, Path = path, Name = PortName(item), Service = service };
            port.On = Flag(service, "PortActivation");
            port.Monitoring = Flag(service, "PortMonitoring");
            port.Speed = Hardware.Text(service, "TransmissionRateAndDuplex");
            ReadPartners(port);
            return port;
        }

        /// <summary>The same port with the partners it has now, for tia_set_port.</summary>
        internal static Port Again(Port of)
        {
            var port = new Port { Station = of.Station, Interface = of.Interface, IoSystem = of.IoSystem, Path = of.Path, Name = of.Name, Service = of.Service };
            ReadPartners(port);
            return port;
        }

        static void ReadPartners(Port port)
        {
            foreach (var other in Late.Items(Late.TryGet(port.Service, "ConnectedPorts")))
            {
                // the partner is a port again; the device item it belongs to is its parent
                var at = Late.TryGet(other, "Parent");
                var where = at == null ? "" : Safety.PathOf(at);
                var name = at == null ? "" : Safety.StationOf(at);
                port.Partners.Add(new Partner
                {
                    Path = where,
                    Station = name,
                    Text = name.Length == 0 ? "a port whose station is not available" : name + ", " + PortName(at),
                    Speed = Hardware.Text(other, "TransmissionRateAndDuplex"),
                });
            }
        }

        internal static string PortName(object item)
        {
            var name = Late.Str(item, "Name");
            var label = Hardware.Text(item, "Label");
            return label == null || label == name ? name : label + " (" + name + ")";
        }

        static bool? Flag(object target, string attribute)
        {
            var text = Hardware.Text(target, attribute);
            return text == "True" ? true : text == "False" ? false : (bool?)null;
        }

        // ---------------------------------------------------------------- words

        static readonly Regex Known = new Regex(@"^(?<medium>[A-Za-z]*?)(?<rate>\d+)Mbps(?<duplex>Half|Full)Duplex(?<ld>LD)?$");

        /// <summary>"TP100MbpsFullDuplex" in words; TIA Portal's own value for one that is not known.</summary>
        internal static string Speed(string value)
        {
            if (value == null) return Hardware.NotAvailable;
            if (value == "Automatic") return "automatic";
            var m = Known.Match(value);
            if (!m.Success) return Regex.IsMatch(value, "^AUI10Mbps$") ? "10 Mbit/s AUI" : value + " (TIA Portal's own value)";
            var medium = m.Groups["medium"].Value;
            return m.Groups["rate"].Value + " Mbit/s " + m.Groups["duplex"].Value.ToLowerInvariant() + " duplex" +
                   (medium == "TP" || medium == "X" ? "" : medium.Contains("FO") || medium.Contains("PCF") || medium.Contains("Fiber") ? " (fibre)" : " (" + value + ")");
        }

        /// <summary>Rate and duplex only: copper and fibre names of the same speed are not a difference.</summary>
        static string Rate(string value)
        {
            var m = Known.Match(value);
            return m.Success ? m.Groups["rate"].Value + m.Groups["duplex"].Value : value;
        }

        /// <summary>"Length100m", "FO_Standard_Cable_9", "FiberOptic" as TIA Portal's own names with spaces.</summary>
        static string Words(string value)
        {
            var length = Regex.Match(value, @"^Length(\d+)m$");
            return length.Success ? length.Groups[1].Value + " m" : value == "FiberOptic" ? "fibre" : value == "Copper" ? "copper" : value == "None" ? "none" : value.Replace('_', ' ');
        }
    }
}
