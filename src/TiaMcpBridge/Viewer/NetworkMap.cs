using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpBridge.Viewer
{
    internal sealed class MapDevice
    {
        public string Name;
        public DeviceKind Kind = DeviceKind.Other;
        /// <summary>The IO systems it belongs to, by name; two with one name are told apart.</summary>
        public List<string> Systems = new List<string>();
        public List<MapPort> Ports = new List<MapPort>();
        /// <summary>Why it could not be read; null when it could.</summary>
        public string Problem;
    }

    internal sealed class MapPort
    {
        /// <summary>The same as PortPicture.Key.</summary>
        public string Key, Label;
        /// <summary>The keys of the ports at the other end.</summary>
        public List<string> Partners = new List<string>();
    }

    /// <summary>One cable of the topology, from the device nearer to the controller to the one behind it.</summary>
    internal sealed class MapCable
    {
        public int From, To;
        public string FromPort, ToPort, FromKey, ToKey;
        /// <summary>What the checks of the Ports tab found at one of its ends; null: nothing, or not read yet.</summary>
        public string Check;
    }

    /// <summary>
    /// The network of a project as the topology view has it (backlog item 56): devices and the cables between them, and where each goes on a map. The controller is on the left, what
    /// hangs behind a device stands to the right of it, one row for each end of a line. Data only: MapPainter draws it.
    /// </summary>
    internal sealed class NetworkMap
    {
        public readonly List<MapDevice> Devices;
        public readonly List<MapCable> Cables = new List<MapCable>();
        /// <summary>Cables whose other end is in no device of the list.</summary>
        public readonly int Outside;

        public const float BoxW = 216, BoxH = 30, Gap = 112, Pitch = 46, Margin = 24, HeadH = 34, LongRow = 8;
        const int LoneColumns = 5;

        public readonly List<Box> Boxes = new List<Box>();
        /// <summary>The way of each cable, corner by corner; and the place for the names of its ports. An extra one closes a ring and runs behind the boxes.</summary>
        public readonly List<(MapCable cable, List<(float x, float y)> way, Box label, bool extra)> Lines = new List<(MapCable, List<(float, float)>, Box, bool)>();
        public readonly List<(string text, Box box, bool small)> Heads = new List<(string, Box, bool)>();
        /// <summary>Devices without a cable, in the order they stand on the map.</summary>
        public readonly List<int> Alone = new List<int>();
        public float Width, Height;

        readonly List<int>[] beside, behind;
        readonly int[] before;

        public NetworkMap(List<MapDevice> devices)
        {
            Devices = devices;
            beside = devices.Select(_ => new List<int>()).ToArray();
            behind = devices.Select(_ => new List<int>()).ToArray();
            before = devices.Select(_ => -1).ToArray();
            Boxes.AddRange(devices.Select(_ => default(Box)));

            var at = new Dictionary<string, (int device, MapPort port)>(StringComparer.Ordinal);
            for (var i = 0; i < devices.Count; i++) foreach (var p in devices[i].Ports) if (!at.ContainsKey(p.Key)) at[p.Key] = (i, p);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < devices.Count; i++)
                foreach (var p in devices[i].Ports)
                    foreach (var key in p.Partners)
                    {
                        // both ends name the cable: it is there once
                        if (!seen.Add(string.CompareOrdinal(p.Key, key) < 0 ? p.Key + "\n" + key : key + "\n" + p.Key)) continue;
                        if (!at.TryGetValue(key, out var other)) { Outside++; continue; }
                        Cables.Add(new MapCable { From = i, To = other.device, FromPort = p.Label, ToPort = other.port.Label, FromKey = p.Key, ToKey = key });
                        if (other.device == i) continue;
                        beside[i].Add(other.device);
                        beside[other.device].Add(i);
                    }
            Place();
        }

        bool IsController(int i) => Devices[i].Kind == DeviceKind.Controller;

        /// <summary>All that are connected with this one, by cables, without going through another.</summary>
        HashSet<int> Reach(IEnumerable<int> from, int without)
        {
            var found = new HashSet<int>(from.Where(f => f != without));
            var open = new Stack<int>(found);
            while (open.Count > 0) foreach (var n in beside[open.Pop()]) if (n != without && found.Add(n)) open.Push(n);
            return found;
        }

        /// <summary>The devices that have no way to a controller any more when this one fails; empty also where no controller is in the topology, and for a controller itself.</summary>
        public List<int> CutOff(int device)
        {
            if (IsController(device)) return new List<int>();                 // its devices stop with it, whatever the cables
            var all = Reach(new[] { device }, -1);
            var controllers = all.Where(IsController).ToList();
            if (controllers.Count == 0) return new List<int>();
            var left = Reach(controllers, device);
            return all.Where(d => d != device && !left.Contains(d)).OrderBy(d => d).ToList();
        }

        void Place()
        {
            var groups = new List<List<int>>();
            var grouped = new HashSet<int>();
            for (var i = 0; i < Devices.Count; i++)
            {
                if (beside[i].Count == 0) { Alone.Add(i); continue; }
                if (grouped.Contains(i)) continue;
                var group = Reach(new[] { i }, -1);
                grouped.UnionWith(group);
                groups.Add(group.OrderBy(g => g).ToList());
            }
            var y = Margin;
            var inTree = new HashSet<MapCable>();
            foreach (var group in groups.OrderBy(g => g.Any(IsController) ? 0 : 1).ThenByDescending(g => g.Count))
            {
                // the controller first, else the switch: whatever has the most cables
                var root = group.OrderBy(d => IsController(d) ? 0 : 1).ThenByDescending(d => beside[d].Count).First();
                Heads.Add((Title(group), new Box(Margin, y, 700, 22), false));
                y += HeadH;
                Tree(root, inTree);
                var rows = Row(root, 0, 0, 0, 1, y);
                y += rows * Pitch + 18;
            }
            foreach (var cable in Cables) Draw(cable, inTree.Contains(cable));
            if (Alone.Count > 0)
            {
                Heads.Add((Cables.Count == 0 ? "This project has no cables in its topology. Its devices by IO system:" : (Alone.Count == 1 ? "1 device" : Alone.Count + " devices") + " without a cable in the topology", new Box(Margin, y, 700, 22), false));
                y += HeadH;
                var bySystem = Alone.GroupBy(d => Devices[d].Systems.Count == 0 ? "" : string.Join(", ", Devices[d].Systems)).OrderBy(g => g.Key == "" ? 1 : 0).ThenByDescending(g => g.Count()).ToList();
                var ordered = new List<int>();
                foreach (var system in bySystem)
                {
                    Heads.Add(((system.Key == "" ? "no IO system" : "IO system " + system.Key) + ": " + system.Count(), new Box(Margin, y, 700, 18), true));
                    y += 24;
                    var all = system.OrderBy(d => IsController(d) ? 0 : 1).ThenBy(d => d).ToList();
                    for (var n = 0; n < all.Count; n++) Boxes[all[n]] = new Box(Margin + n % LoneColumns * (BoxW + 14), y + n / LoneColumns * (BoxH + 8), BoxW, BoxH);
                    ordered.AddRange(all);
                    y += (all.Count + LoneColumns - 1) / LoneColumns * (BoxH + 8) + 14;
                }
                Alone.Clear();
                Alone.AddRange(ordered);
            }
    
            Width = new[] { 300f }.Concat(Boxes.Select(b => b.Right)).Concat(Lines.SelectMany(l => l.way).Select(p => p.x)).Concat(Lines.Select(l => l.label.Right)).Max() + Margin;
            Height = Math.Max(y, Lines.SelectMany(l => l.way).Select(p => p.y).DefaultIfEmpty(0).Max() + Margin);
        }

        string Title(List<int> group)
        {
            var systems = group.SelectMany(d => Devices[d].Systems).Distinct().ToList();
            var controllers = group.Where(IsController).Select(d => Devices[d].Name).ToList();
            return (systems.Count == 0 ? "No IO system" : (systems.Count == 1 ? "IO system " : "IO systems ") + string.Join(", ", systems)) + ": " + group.Count + " devices" +
                   (controllers.Count == 0 ? ", no controller among them" : controllers.Count == 1 ? "" : ", controllers " + string.Join(", ", controllers));
        }

        /// <summary>The shortest way from the root to each; of a ring the last cable is left over. Children by the number of the port they hang on.</summary>
        void Tree(int root, HashSet<MapCable> used)
        {
            var seen = new HashSet<int> { root };
            var open = new Queue<int>();
            open.Enqueue(root);
            while (open.Count > 0)
            {
                var at = open.Dequeue();
                foreach (var p in Devices[at].Ports)
                    foreach (var cable in Cables.Where(c => c.From == at && c.FromKey == p.Key || c.To == at && c.ToKey == p.Key).ToList())
                    {
                        var other = cable.From == at ? cable.To : cable.From;
                        if (!seen.Add(other)) continue;
                        if (cable.To == at) { (cable.From, cable.To) = (cable.To, cable.From); (cable.FromPort, cable.ToPort) = (cable.ToPort, cable.FromPort); (cable.FromKey, cable.ToKey) = (cable.ToKey, cable.FromKey); }
                        used.Add(cable);
                        before[other] = at;
                        behind[at].Add(other);
                        open.Enqueue(other);
                    }
            }
        }

        /// <summary>Gives a device its place and all behind it, and says which row is free after them. A line of more than eight goes on in the next row, below where it began.</summary>
        int Row(int device, int column, int row, int start, int length, float top)
        {
            // not one call inside the other along a line: a line can be long
            while (true)
            {
                Boxes[device] = new Box(Margin + column * (BoxW + Gap), top + row * Pitch, BoxW, BoxH);
                if (behind[device].Count == 0) return row + 1;
                if (behind[device].Count > 1) break;
                device = behind[device][0];
                if (length >= LongRow) { column = Math.Max(start, 1); row++; length = 1; } else { column++; length++; }
            }
            foreach (var next in behind[device]) row = Row(next, column + 1, row, column + 1, 1, top);
            return row;
        }

        void Draw(MapCable cable, bool tree)
        {
            Box a = Boxes[cable.From], b = Boxes[cable.To];
            float ay = a.Y + BoxH / 2, by = b.Y + BoxH / 2;
            var way = new List<(float, float)>();
            Box label;
            if (tree && b.X > a.X)
            {
                way.Add((a.Right, ay));
                if (by != ay) { way.Add((a.Right + 12, ay)); way.Add((a.Right + 12, by)); }
                way.Add((b.X, by));
                label = new Box(a.Right + 14, by - 19, Gap - 16, 18);
            }
            else if (tree)
            {
                // back to the start of the line, one row lower
                var between = a.Y + BoxH + (Pitch - BoxH) / 2;
                way.AddRange(new[] { (a.Right, ay), (a.Right + 10, ay), (a.Right + 10, between), (b.X - 14, between), (b.X - 14, by), (b.X, by) });
                label = new Box(a.Right + 14, ay - 19, Gap - 16, 18);
            }
            else
            {
                var right = Math.Max(a.Right, b.Right) + 100;   // past the names of the ports
                way.AddRange(new[] { (a.Right, ay + 8), (right, ay + 8), (right, by + 8), (b.Right, by + 8) });
                label = new Box(a.Right + 14, ay + 9, Gap - 16, 18);
            }
            Lines.Add((cable, way, label, !tree));
        }

        public int At(float x, float y) => Boxes.FindIndex(b => b.Has(x, y));

        /// <summary>The device an arrow key goes to: right is the first behind it, left the one before it, up and down the nearest above or below.</summary>
        public int Next(int from, int dx, int dy)
        {
            if (dx > 0 && behind[from].Count > 0) return behind[from][0];
            if (dx < 0 && before[from] >= 0) return before[from];
            var at = Boxes[from];
            var best = Enumerable.Range(0, Boxes.Count).Where(i => i != from)
                .Select(i => (i, along: (Boxes[i].X - at.X) * dx + (Boxes[i].Y - at.Y) * dy, aside: Math.Abs((Boxes[i].X - at.X) * dy) + Math.Abs((Boxes[i].Y - at.Y) * dx)))
                .Where(p => p.along > 1 && (dy != 0 || p.aside < 1)).OrderBy(p => p.along + p.aside / 4).ToList();
            return best.Count == 0 ? from : best[0].i;
        }

        /// <summary>From left to right and from top to bottom, for Home, End and a screen reader.</summary>
        public IEnumerable<int> InOrder() => Enumerable.Range(0, Boxes.Count).OrderBy(i => Boxes[i].Y).ThenBy(i => Boxes[i].X);

        static string Many(int n, string one, string many) => n + " " + (n == 1 ? one : many);

        /// <summary>For the line under the map, a tip and a screen reader.</summary>
        public string InWords(int device)
        {
            var d = Devices[device];
            var cables = Cables.Where(c => c.From == device || c.To == device).OrderBy(c => d.Ports.FindIndex(p => p.Key == (c.From == device ? c.FromKey : c.ToKey))).Select(c => c.From == device ? c.FromPort + " to " + Devices[c.To].Name + " " + c.ToPort : c.ToPort + " to " + Devices[c.From].Name + " " + c.FromPort).ToList();
            var cut = CutOff(device);
            var checks = Cables.Where(c => c.Check != null && (c.From == device || c.To == device)).Select(c => c.Check).Distinct().ToList();
            return d.Name + ", " + (d.Kind == DeviceKind.Controller ? "controller" : d.Kind == DeviceKind.Switch ? "switch" : d.Kind == DeviceKind.Drive ? "drive" : "device") +
                   (d.Problem != null ? ", could not be read: " + d.Problem : cables.Count == 0 ? ", no cable in the topology" : ": " + string.Join(", ", cables)) + "." +
                   (cut.Count == 0 ? "" : " If it fails, " + Many(cut.Count, "device has", "devices have") + " no way to the controller: " + string.Join(", ", cut.Take(6).Select(c => Devices[c].Name)) + (cut.Count > 6 ? " and " + (cut.Count - 6) + " more" : "") + ".") +
                   (checks.Count == 0 ? "" : " Worth a look: " + string.Join(" ", checks));
        }

        public string Says => Many(Devices.Count, "device", "devices") + ", " + Many(Cables.Count, "cable", "cables") +
                              (Alone.Count > 0 && Cables.Count > 0 ? ", " + Alone.Count + " without a cable" : "") + (Outside > 0 ? ", " + Many(Outside, "cable goes", "cables go") + " to a port that is in no device here" : "") +
                              (Devices.Any(d => d.Problem != null) ? ", " + Devices.Count(d => d.Problem != null) + " could not be read" : "") + ". From the topology of the project, not the real cabling.";
    }
}
