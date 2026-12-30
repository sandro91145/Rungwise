using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Tia
{
    /// <summary>The devices of the project with their ports and cables for the map (backlog item 56): only what the map shows, because every setting more is a call into TIA Portal.</summary>
    internal static class NetworkReading
    {
        public static NetworkMap Read(List<(string name, object device)> stations)
        {
            var systems = new List<(object system, string name)>();
            var devices = new List<MapDevice>();
            foreach (var (name, device) in stations)
            {
                var found = new MapDevice { Name = name };
                try { Fill(found, device, systems); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { found.Problem = Offline.PlainWords.Said(e); }
                devices.Add(found);
            }
            return new NetworkMap(devices);
        }

        static void Fill(MapDevice found, object device, List<(object system, string name)> systems)
        {
            object head = null, first = null;
            var interfaces = new HashSet<string>(StringComparer.Ordinal);
            var ports = new List<(string label, MapPort port)>();
            void Walk(object items, string path, string label)
            {
                foreach (var item in Late.Items(items))
                {
                    if (Late.TryGet(item, "IsPlugged") is bool plugged && !plugged) continue;
                    var at = path + "/" + Late.Str(item, "Name");
                    if (first == null) first = item;
                    if (head == null && (Hardware.IsA(item, "CPU") || Hardware.IsA(item, "HM"))) head = item;
                    var net = Late.GetService(item, OpennessNames.NetworkInterface);
                    if (net != null)
                    {
                        label = Hardware.Text(item, "Label") ?? Late.Str(item, "Name");
                        if (label != null) interfaces.Add(label);
                        foreach (var system in Late.Items(Late.TryGet(net, "IoControllers")).Select(c => Late.TryGet(c, "IoSystem")).Concat(Late.Items(Late.TryGet(net, "IoConnectors")).Select(c => Late.TryGet(c, "ConnectedToIoSystem"))).Where(s => s != null))
                        {
                            // two IO systems can have one name (bug 177)
                            var known = systems.FirstOrDefault(s => s.system.Equals(system)).name;
                            if (known == null)
                            {
                                var name = Late.Str(system, "Name") ?? "(no name)";
                                var same = systems.Count(s => s.name == name || s.name.StartsWith(name + " (", StringComparison.Ordinal));
                                systems.Add((system, known = same == 0 ? name : name + " (" + (same + 1) + ")"));
                            }
                            if (!found.Systems.Contains(known)) found.Systems.Add(known);
                        }
                    }
                    var service = Late.GetService(item, OpennessNames.NetworkPort);
                    if (service != null)
                    {
                        var port = new MapPort { Key = at, Label = Ports.PortName(item) };
                        foreach (var other in Late.Items(Late.TryGet(service, "ConnectedPorts")))
                            if (Late.TryGet(other, "Parent") is object end) port.Partners.Add(Safety.PathOf(end));
                        ports.Add((label, port));
                    }
                    Walk(Late.Get(item, "DeviceItems"), at, label);
                }
            }
            Walk(Late.Get(device, "DeviceItems"), found.Name, null);
            // "X1 P3", where a device has several interfaces; "P3" otherwise
            foreach (var (label, port) in ports) port.Label = (interfaces.Count > 1 && label != null ? label + " " : "") + port.Label.Split(' ')[0];
            found.Ports = ports.Select(p => p.port).OrderBy(p => Ports.Number(p.Label.Split(' ').Last())).ToList();
            var of = head ?? first;
            found.Kind = PortPictures.KindOf(head != null && Hardware.IsA(head, "CPU"), of == null ? null : Hardware.OrderNumber(of).order, 0, found.Ports.Count);
        }
    }
}
