using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.Tia
{
    /// <summary>
    /// The devices of the project with their ports and cables for the map (backlog item 56). Every call into TIA Portal costs, and listing the parts of all devices costs most (11 s of 22 for
    /// 69 devices), so it asks the subnets for their interfaces and follows the cables from there. Only a controller, and a device not reached that way, is walked part by part. What is still
    /// missing then (a cable between two interfaces that are in no subnet) the Ports tab adds when it has read the devices: PortsView.MarkMap.
    /// </summary>
    internal sealed class NetworkReading
    {
        readonly List<(object system, string name)> systems = new List<(object, string)>();
        readonly Dictionary<object, Reading> byDevice = new Dictionary<object, Reading>();
        readonly Dictionary<object, string> paths = new Dictionary<object, string>();                    // of the parts that hold ports
        readonly HashSet<object> interfaces = new HashSet<object>();
        readonly Dictionary<object, Known> ports = new Dictionary<object, Known>();                       // by the port service
        readonly Queue<(object service, Known port)> open = new Queue<(object, Known)>();

        /// <summary>A port: named only when it has a cable. The free ones are only counted, a name costs two calls.</summary>
        sealed class Known
        {
            public Reading Of;
            public string Interface;
            public MapPort Port;
        }

        sealed class Reading
        {
            public MapDevice Found;
            public object Device, Head;
            public bool Controls, Walked;
            public readonly HashSet<string> Labels = new HashSet<string>(StringComparer.Ordinal);
            public int PortCount;
            public readonly List<(string label, MapPort port)> Ports = new List<(string, MapPort)>();
        }

        public static NetworkMap Read(object project, List<(string name, object device)> stations) => new NetworkReading().All(project, stations);

        NetworkMap All(object project, List<(string name, object device)> stations)
        {
            var all = stations.Select(s => new Reading { Found = new MapDevice { Name = s.name }, Device = s.device }).ToList();
            foreach (var r in all) byDevice[r.Device] = r;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var took = new List<long>();
            try
            {
                foreach (var subnet in Late.Items(Late.TryGet(project, "Subnets")))
                    foreach (var node in Late.Items(Late.TryGet(subnet, "Nodes")))
                        if (Late.TryGet(node, "Parent") is object net && Late.Has(net, "Ports")) Interface(net);
            }
            catch (Exception e) when (!(e is OutOfMemoryException)) { /* what it did not reach is walked below */ }
            took.Add(clock.ElapsedMilliseconds);
            foreach (var r in all.Where(r => r.Controls || r.PortCount == 0)) Try(r, () => Walk(r));
            took.Add(clock.ElapsedMilliseconds);
            Follow();
            took.Add(clock.ElapsedMilliseconds);
            foreach (var r in all) if (r.Found.Problem == null) Try(r, () => Finish(r));
            Log.Info("Network read in " + clock.ElapsedMilliseconds + " ms: " + ports.Count + " ports of " + all.Count + " devices; subnets " + took[0] + ", " + all.Count(r => r.Walked) + " devices part by part " + (took[1] - took[0]) + ", cables " + (took[2] - took[1]) + ", kinds " + (clock.ElapsedMilliseconds - took[2]));
            return new NetworkMap(all.Select(r => r.Found).ToList());
        }

        static void Try(Reading r, Action act)
        {
            try { act(); }
            catch (Exception e) when (!(e is OutOfMemoryException)) { r.Found.Problem = Offline.PlainWords.Said(e); }
        }

        /// <summary>The partner of each port; an interface nobody knew yet comes in by its cable.</summary>
        void Follow()
        {
            while (open.Count > 0)
            {
                var (service, port) = open.Dequeue();
                foreach (var other in Late.Items(Late.TryGet(service, "ConnectedPorts")))
                {
                    if (!ports.ContainsKey(other) && Late.TryGet(other, "Interface") is object net) Interface(net);
                    var key = ports.TryGetValue(other, out var end) ? Named(other, end).Key : Late.TryGet(other, "Parent") is object item ? Safety.PathOf(item) : null;
                    if (key != null) Named(service, port).Partners.Add(key);
                }
            }
        }

        MapPort Named(object service, Known known)
        {
            if (known.Port != null) return known.Port;
            var item = Late.Get(service, "Parent");
            var name = Late.Str(item, "Name");
            known.Port = new MapPort { Key = (Late.TryGet(item, "Parent") is object holder ? PathOf(holder) + "/" : "") + name, Label = Hardware.Text(item, "Label") ?? name ?? "" };
            known.Of.Ports.Add((known.Interface, known.Port));
            return known.Port;
        }

        /// <summary>The device a part is in, and the parts from it down to this one.</summary>
        Reading Owner(object item)
        {
            for (var x = item; x != null; x = Late.TryGet(x, "Parent"))
                if (Late.Has(x, "DeviceItems") && !Late.Has(x, "PositionNumber")) return byDevice.TryGetValue(x, out var r) ? r : null;
            return null;
        }

        string PathOf(object item)
        {
            if (paths.TryGetValue(item, out var path)) return path;
            return paths[item] = Safety.PathOf(item);
        }

        void Interface(object net)
        {
            var item = Late.TryGet(net, "Parent");
            if (item == null || interfaces.Contains(item)) return;
            var r = Owner(item);
            if (r == null || r.Walked) return;
            if (r.Head == null) r.Head = Late.TryGet(item, "Parent") is object above && Late.Has(above, "PositionNumber") ? above : item;
            var label = Interface(r, item, net);
            foreach (var service in Late.Items(Late.TryGet(net, "Ports"))) Port(r, label, service);
        }

        string Interface(Reading r, object item, object net)
        {
            interfaces.Add(item);
            var label = Hardware.Text(item, "Label") ?? Late.Str(item, "Name");
            if (label != null) r.Labels.Add(label);
            var controls = Late.Items(Late.TryGet(net, "IoControllers")).Select(c => Late.TryGet(c, "IoSystem")).Where(s => s != null).ToList();
            r.Controls |= controls.Count > 0;
            foreach (var system in controls.Concat(Late.Items(Late.TryGet(net, "IoConnectors")).Select(c => Late.TryGet(c, "ConnectedToIoSystem"))).Where(s => s != null))
            {
                // two IO systems can have one name (bug 177)
                var known = systems.FirstOrDefault(s => s.system.Equals(system)).name;
                if (known == null)
                {
                    var name = Late.Str(system, "Name") ?? "(no name)";
                    var same = systems.Count(s => s.name == name || s.name.StartsWith(name + " (", StringComparison.Ordinal));
                    systems.Add((system, known = same == 0 ? name : name + " (" + (same + 1) + ")"));
                }
                if (!r.Found.Systems.Contains(known)) r.Found.Systems.Add(known);
            }
            return label;
        }

        void Port(Reading r, string label, object service)
        {
            if (ports.ContainsKey(service)) return;
            var known = ports[service] = new Known { Of = r, Interface = label };
            r.PortCount++;
            open.Enqueue((service, known));
        }

        /// <summary>Part by part: every interface and port, in a subnet or not.</summary>
        void Walk(Reading r)
        {
            object head = null, first = null;
            void Down(object items, string label)
            {
                foreach (var item in Late.Items(items))
                {
                    if (Late.TryGet(item, "IsPlugged") is bool plugged && !plugged) continue;
                    if (first == null) first = item;
                    if (head == null && (Hardware.IsA(item, "CPU") || Hardware.IsA(item, "HM"))) head = item;
                    var net = Late.GetService(item, OpennessNames.NetworkInterface);
                    if (net != null) label = interfaces.Contains(item) ? Hardware.Text(item, "Label") ?? Late.Str(item, "Name") : Interface(r, item, net);
                    var service = Late.GetService(item, OpennessNames.NetworkPort);
                    if (service != null) Port(r, label, service);
                    Down(Late.Get(item, "DeviceItems"), label);
                }
            }
            Down(Late.Get(r.Device, "DeviceItems"), null);
            r.Head = head ?? first ?? r.Head;
            r.Walked = true;
        }

        void Finish(Reading r)
        {
            // "X1 P3", where a device has several interfaces; "P3" otherwise
            foreach (var (label, port) in r.Ports) port.Label = (r.Labels.Count > 1 && label != null ? label + " " : "") + port.Label.Split(' ')[0];
            r.Found.Ports = r.Ports.Select(p => p.port).OrderBy(p => Ports.Number(p.Label.Split(' ').Last())).ToList();
            r.Found.Kind = PortPictures.KindOf(r.Head != null && Hardware.IsA(r.Head, "CPU"), r.Head == null ? null : Hardware.OrderNumber(r.Head).order, 0, r.PortCount);
        }
    }
}
