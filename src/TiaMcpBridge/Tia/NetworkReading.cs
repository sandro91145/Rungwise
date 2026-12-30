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
        readonly Dictionary<object, MapPort> ports = new Dictionary<object, MapPort>();                   // by the part that is the port
        readonly Queue<(MapPort port, object service)> open = new Queue<(MapPort, object)>();

        sealed class Reading
        {
            public MapDevice Found;
            public object Device, Head;
            public bool Controls, Walked;
            public readonly HashSet<string> Labels = new HashSet<string>(StringComparer.Ordinal);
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
            foreach (var r in all.Where(r => r.Controls || r.Ports.Count == 0)) Try(r, () => Walk(r));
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
                var (port, service) = open.Dequeue();
                foreach (var other in Late.Items(Late.TryGet(service, "ConnectedPorts")))
                {
                    var end = Late.TryGet(other, "Parent");
                    if (end == null) continue;
                    if (!ports.ContainsKey(end) && Late.TryGet(other, "Interface") is object net) Interface(net);
                    port.Partners.Add(ports.TryGetValue(end, out var known) ? known.Key : Safety.PathOf(end));
                }
            }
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
            foreach (var service in Late.Items(Late.TryGet(net, "Ports")))
                if (Late.TryGet(service, "Parent") is object port && Late.TryGet(port, "Parent") is object holder) Port(r, label, port, service, PathOf(holder), Late.Str(port, "Name"));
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

        void Port(Reading r, string label, object item, object service, string path, string name)
        {
            if (ports.ContainsKey(item)) return;
            var port = ports[item] = new MapPort { Key = path + "/" + name, Label = Hardware.Text(item, "Label") ?? name ?? "" };
            r.Ports.Add((label, port));
            open.Enqueue((port, service));
        }

        /// <summary>Part by part: every interface and port, in a subnet or not.</summary>
        void Walk(Reading r)
        {
            object head = null, first = null;
            void Down(object items, string path, string label)
            {
                foreach (var item in Late.Items(items))
                {
                    if (Late.TryGet(item, "IsPlugged") is bool plugged && !plugged) continue;
                    var name = Late.Str(item, "Name");
                    var at = path + "/" + name;
                    if (first == null) first = item;
                    if (head == null && (Hardware.IsA(item, "CPU") || Hardware.IsA(item, "HM"))) head = item;
                    var net = Late.GetService(item, OpennessNames.NetworkInterface);
                    if (net != null) label = interfaces.Contains(item) ? Hardware.Text(item, "Label") ?? name : Interface(r, item, net);
                    var service = Late.GetService(item, OpennessNames.NetworkPort);
                    if (service != null) Port(r, label, item, service, path, name);
                    Down(Late.Get(item, "DeviceItems"), at, label);
                }
            }
            Down(Late.Get(r.Device, "DeviceItems"), r.Found.Name, null);
            r.Head = head ?? first ?? r.Head;
            r.Walked = true;
        }

        void Finish(Reading r)
        {
            // "X1 P3", where a device has several interfaces; "P3" otherwise
            foreach (var (label, port) in r.Ports) port.Label = (r.Labels.Count > 1 && label != null ? label + " " : "") + port.Label.Split(' ')[0];
            r.Found.Ports = r.Ports.Select(p => p.port).OrderBy(p => Ports.Number(p.Label.Split(' ').Last())).ToList();
            r.Found.Kind = PortPictures.KindOf(r.Head != null && Hardware.IsA(r.Head, "CPU"), r.Head == null ? null : Hardware.OrderNumber(r.Head).order, 0, r.Found.Ports.Count);
        }
    }
}
