using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The map of the network (backlog item 56): every cable once, nothing on top of each other, and what loses its way to the controller. Made-up devices.</summary>
    public class NetworkMapTests
    {
        internal static MapDevice Device(string name, DeviceKind kind = DeviceKind.Other, string? system = "Line_IO") =>
            new MapDevice { Name = name, Kind = kind, Systems = system == null ? new List<string>() : new List<string> { system } };

        internal static void Link(MapDevice a, int pa, MapDevice b, int pb)
        {
            MapPort Port(MapDevice d, int n)
            {
                var key = d.Name + "/X1/Port_" + n;
                var port = d.Ports.Find(p => p.Key == key);
                if (port == null) { d.Ports.Add(port = new MapPort { Key = key, Label = "P" + n }); d.Ports.Sort((x, y) => int.Parse(x.Label.Substring(1)).CompareTo(int.Parse(y.Label.Substring(1)))); }
                return port;
            }
            Port(a, pa).Partners.Add(Port(b, pb).Key);
            Port(b, pb).Partners.Add(Port(a, pa).Key);
        }

        /// <summary>A controller, two switches, lines behind them, one of 20 devices.</summary>
        internal static List<MapDevice> Plant()
        {
            var all = new List<MapDevice> { Device("IO_0"), Device("PLC_1", DeviceKind.Controller), Device("Switch_1", DeviceKind.Switch), Device("Switch_2", DeviceKind.Switch), Device("Drive_1", DeviceKind.Drive) };
            Link(all[1], 1, all[2], 1); Link(all[2], 8, all[3], 1); Link(all[2], 2, all[0], 1); Link(all[0], 2, all[4], 1);
            var last = all[3];
            for (var i = 1; i <= 20; i++) { var d = Device("Line_" + i); Link(last, i == 1 ? 2 : 2, d, 1); all.Add(d); last = d; }
            for (var i = 3; i <= 6; i++) { var d = Device("Robot_" + i); Link(all[3], i, d, 1); all.Add(d); }
            return all;
        }

        static NetworkMap Check(NetworkMap map)
        {
            for (var i = 0; i < map.Boxes.Count; i++)
            {
                Assert.True(map.Boxes[i].W > 0 && map.Boxes[i].Right <= map.Width && map.Boxes[i].Bottom <= map.Height && map.Boxes[i].X >= 0);
                for (var k = i + 1; k < map.Boxes.Count; k++) Assert.False(map.Boxes[i].Overlaps(map.Boxes[k]), map.Devices[i].Name + " and " + map.Devices[k].Name);
                Assert.All(map.Heads, h => Assert.False(h.box.Overlaps(map.Boxes[i])));
                Assert.Equal(i, map.At(map.Boxes[i].X + 3, map.Boxes[i].Y + 3));
            }
            Assert.Equal(map.Cables.Count, map.Lines.Count);
            Assert.Equal(map.Cables, map.Lines.Select(l => l.cable));
            foreach (var (cable, way, label, extra) in map.Lines)
            {
                Box a = map.Boxes[cable.From], b = map.Boxes[cable.To];
                Assert.Equal(a.Right, way[0].x);
                Assert.Equal(extra ? b.Right : b.X, way.Last().x);
                Assert.InRange(way[0].y, a.Y, a.Bottom);
                Assert.InRange(way.Last().y, b.Y, b.Bottom);
                Assert.All(map.Boxes, box => Assert.False(box.Overlaps(label), "a name of a port under a device"));
                if (extra) continue;                                                              // runs behind the devices
                for (var i = 1; i < way.Count; i++)
                {
                    var (p, q) = (way[i - 1], way[i]);
                    Assert.True(p.x == q.x || p.y == q.y);
                    var line = new Box(Math.Min(p.x, q.x) + .5f, Math.Min(p.y, q.y) + .5f, Math.Max(Math.Abs(p.x - q.x) - 1, .1f), Math.Max(Math.Abs(p.y - q.y) - 1, .1f));
                    Assert.All(map.Boxes, box => Assert.False(box.Overlaps(line), cable.FromKey + " runs through a device"));
                }
            }
            if (map.Devices.Count == 0) return map;
            var reached = new HashSet<int> { map.InOrder().First() };
            var open = new Queue<int>(reached);
            while (open.Count > 0) { var at = open.Dequeue(); foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) }) if (reached.Add(map.Next(at, dx, dy))) open.Enqueue(map.Next(at, dx, dy)); }
            Assert.Equal(map.Devices.Count, reached.Count);
            return map;
        }

        [Fact]
        public void Each_cable_is_there_once_and_no_device_stands_on_another()
        {
            var devices = Plant();
            var map = Check(new NetworkMap(devices));
            Assert.Equal(28, map.Cables.Count);
            Assert.Equal("IO system Line_IO: 29 devices", Assert.Single(map.Heads).text);
            var plc = map.Boxes[1];
            Assert.All(map.Boxes, b => Assert.True(b.X >= plc.X && b.Y >= plc.Y));               // the controller is the beginning
            Assert.Equal((1, "P1", 2, "P1"), map.Cables.Where(c => c.From == 1).Select(c => (c.From, c.FromPort, c.To, c.ToPort)).Single());
            Assert.True(map.Boxes[0].Y < map.Boxes[3].Y, "port 2 before port 8");
            Assert.True(map.Width < 12 * (NetworkMap.BoxW + NetworkMap.Gap), "a line of 20 goes on in the next row");
            Assert.Equal("29 devices, 28 cables. From the topology of the project, not the real cabling.", map.Says);
        }

        [Fact]
        public void What_loses_its_way_to_the_controller_is_named_and_a_ring_loses_nothing()
        {
            var devices = Plant();
            var map = new NetworkMap(devices);
            Assert.Equal(new[] { 0, 3, 4 }, map.CutOff(2).Take(3));
            Assert.Equal(27, map.CutOff(2).Count);
            Assert.Equal(new[] { 4 }, map.CutOff(0));
            Assert.Empty(map.CutOff(4));
            Assert.Equal("IO_0, device: P1 to Switch_1 P2, P2 to Drive_1 P1. If it fails, 1 device has no way to the controller: Drive_1.", map.InWords(0));
            Assert.EndsWith("Line_1, Line_2, Line_3 and 21 more.", map.InWords(2));
            Assert.StartsWith("Switch_1, switch: P1 to PLC_1 P1, P2 to IO_0 P1, P8 to Switch_2 P1.", map.InWords(2));

            // a ring of four: one cable closes it, and each alone may fail
            var ring = new List<MapDevice> { Device("PLC_1", DeviceKind.Controller), Device("A"), Device("B"), Device("C") };
            Link(ring[0], 1, ring[1], 1); Link(ring[1], 2, ring[2], 1); Link(ring[2], 2, ring[3], 1); Link(ring[3], 2, ring[0], 2);
            var closed = Check(new NetworkMap(ring));
            Assert.Equal(4, closed.Cables.Count);
            Assert.Single(closed.Lines, l => l.extra);
            Assert.All(new[] { 1, 2, 3 }, d => Assert.Empty(closed.CutOff(d)));
        }

        [Fact]
        public void Devices_without_a_cable_stand_apart_by_IO_system_and_are_counted()
        {
            var devices = Plant();
            devices.Add(Device("Alone_1")); devices.Add(Device("Alone_2", system: null)); devices.Add(Device("Alone_3", system: "Other_IO")); devices.Add(Device("Alone_4", system: "Other_IO"));
            devices[29].Problem = "gone";
            devices[4].Ports.Add(new MapPort { Key = "Drive_1/X1/Port_2", Label = "P2", Partners = { "Nowhere/X1/Port_1" } });
            var map = Check(new NetworkMap(devices));
            Assert.Equal(new[] { "IO system Line_IO: 29 devices", "4 devices without a cable in the topology", "IO system Other_IO: 2", "IO system Line_IO: 1", "no IO system: 1" }, map.Heads.Select(h => h.text));
            Assert.Equal(new[] { 31, 32, 29, 30 }, map.Alone);
            Assert.StartsWith("33 devices, 28 cables, 4 without a cable, 1 cable goes to a port that is in no device here, 1 could not be read.", map.Says);
            Assert.Equal("Alone_1, device, could not be read: gone.", map.InWords(29));

            // no topology at all: said, and all by IO system, the controller first
            var none = Check(new NetworkMap(new List<MapDevice> { Device("IO_1"), Device("PLC_1", DeviceKind.Controller), Device("IO_2", system: "Other_IO") }));
            Assert.StartsWith("This project has no cables in its topology.", none.Heads[0].text);
            Assert.Equal(new[] { 1, 0, 2 }, none.Alone);
            Assert.Equal(0, Check(new NetworkMap(new List<MapDevice>())).Cables.Count);
        }

        [Fact]
        public void Two_cables_between_the_same_two_and_two_controllers_in_one_network()
        {
            var devices = new List<MapDevice> { Device("PLC_1", DeviceKind.Controller), Device("Switch_1", DeviceKind.Switch), Device("PLC_2", DeviceKind.Controller, "Other_IO"), Device("IO_1"), Device("IO_2", system: "Third"), Device("IO_3", system: "Third") };
            Link(devices[0], 1, devices[1], 1); Link(devices[0], 2, devices[1], 2); Link(devices[1], 3, devices[2], 1); Link(devices[1], 4, devices[3], 1); Link(devices[4], 1, devices[5], 1);
            var map = Check(new NetworkMap(devices));
            Assert.Equal(5, map.Cables.Count);
            Assert.Equal(new[] { "IO systems Line_IO, Other_IO: 4 devices, controllers PLC_1, PLC_2", "IO system Third: 2 devices, no controller among them" }, map.Heads.Select(h => h.text));
            Assert.Equal(new[] { 3 }, map.CutOff(1));                                          // PLC_1 and PLC_2 are controllers themselves
            Assert.Empty(map.CutOff(4));
        }

        [Fact]
        public void A_big_network_of_any_shape_keeps_the_rules()
        {
            for (var seed = 1; seed <= 25; seed++)
            {
                var any = new Random(seed);
                var devices = Enumerable.Range(0, 70).Select(i => Device("D" + i, i % 23 == 0 ? DeviceKind.Controller : i % 11 == 0 ? DeviceKind.Switch : DeviceKind.Other, "IO" + any.Next(3))).ToList();
                var cables = 0;
                for (var i = 1; i < 70; i++) if (any.Next(12) > 0) { Link(devices[any.Next(2) == 0 ? i - 1 : any.Next(i)], 100 + i, devices[i], 1); cables++; }
                for (var i = 0; i < seed % 4; i++) { Link(devices[any.Next(35)], 200 + i, devices[35 + any.Next(35)], 300 + i); cables++; }
                Assert.Equal(cables, Check(new NetworkMap(devices)).Cables.Count);
            }
        }

#if NETFRAMEWORK
        [Theory]
        [InlineData(1f)]
        [InlineData(1.5f)]
        public void It_is_drawn_in_both_themes(float scale)
        {
            var devices = Plant();
            var ring = new[] { Device("Ring_1"), Device("Ring_2") };
            Link(devices[2], 5, ring[0], 1); Link(ring[0], 2, ring[1], 1); Link(ring[1], 2, devices[2], 6);
            devices.AddRange(ring);
            devices.Add(Device("Panel_1")); devices.Add(Device("A device with a very long name indeed", system: null));
            var map = Check(new NetworkMap(devices));
            map.Cables[3].Check = "This port is off, but has a partner in the topology.";
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                foreach (var chosen in new[] { -1, 3 })
                    using (var bitmap = new System.Drawing.Bitmap((int)Math.Ceiling(map.Width * scale), (int)Math.Ceiling(map.Height * scale)))
                    using (var g = System.Drawing.Graphics.FromImage(bitmap))
                    {
                        g.Clear(palette.Window);
                        MapPainter.Paint(g, map, palette, scale, chosen, chosen >= 0, chosen < 0 ? new[] { 0 } : null);
                        for (var x = 0; x < bitmap.Width; x += 3) Assert.Equal(palette.Window.ToArgb(), bitmap.GetPixel(x, bitmap.Height - 1).ToArgb());
                        for (var y = 0; y < bitmap.Height; y += 3) Assert.Equal(palette.Window.ToArgb(), bitmap.GetPixel(bitmap.Width - 1, y).ToArgb());
                        var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                        if (!string.IsNullOrEmpty(folder)) bitmap.Save(System.IO.Path.Combine(folder, "map" + (chosen < 0 ? "-found" : "") + (palette.Dark ? "-dark" : "") + (scale > 1 ? "-150" : "") + ".png"));
                    }
        }
#endif
    }
}
