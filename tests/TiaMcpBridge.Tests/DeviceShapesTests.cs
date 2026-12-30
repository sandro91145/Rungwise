using System;
using System.Collections.Generic;
using System.Linq;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The drawing of a device with its ports (backlog item 29): the shapes as data, on made-up devices; the pictures themselves on .NET Framework, where the app runs.</summary>
    public class DeviceShapesTests
    {
        internal static DevicePicture Device(DeviceKind kind, int ports, int modules = 0, string? name = null) => new DevicePicture
        {
            Name = name ?? kind + "_1", Kind = kind,
            Ports = Enumerable.Range(1, ports).Select(i => new PortPicture { Key = "X1/P" + i, Label = "P" + i, Partner = i % 3 == 0 ? null : "Switch_1 P" + i, Off = i == 2, Check = i == 2 }).ToList(),
            Modules = Enumerable.Range(1, modules).Select(i => new ModulePicture { Slot = i.ToString(), Name = i % 4 == 0 ? "F-DI 8x24VDC HF_" + i : "DI 16x24VDC ST_" + i, FailSafe = i % 4 != 0 ? null : i % 8 == 0 ? "F part" : "F" }).ToList(),
        };

        public static IEnumerable<object[]> Devices() =>
            from kind in new[] { "Controller", "IoStation", "Switch", "Drive", "Other" }
            from size in new[] { (0, 0), (1, 0), (2, 3), (4, 12), (8, 13), (24, 0), (52, 60) }
            select new object[] { kind, size.Item1, size.Item2 };

        [Theory]
        [MemberData(nameof(Devices))]
        public void Every_port_and_module_has_its_own_place_inside_the_device(string kind, int ports, int modules)
        {
            var layout = DeviceLayout.Of(Device((DeviceKind)Enum.Parse(typeof(DeviceKind), kind), ports, modules));
            Assert.Equal(ports, layout.Ports.Count);
            Assert.Equal(modules, layout.Modules.Count);
            Assert.All(layout.Ports, p => Assert.True(p.box.Inside(layout.Head), p.port.Label + " is outside the device"));
            Assert.All(layout.Modules, m => Assert.Contains(layout.Rails, r => m.box.Inside(r)));
            var boxes = layout.Ports.Select(p => p.box).Concat(layout.Modules.Select(m => m.box)).ToList();
            for (var i = 0; i < boxes.Count; i++)
                for (var k = i + 1; k < boxes.Count; k++) Assert.False(boxes[i].Overlaps(boxes[k]), i + " and " + k + " overlap");
            if (layout.Display is Box screen) Assert.All(layout.Ports, p => Assert.False(p.box.Overlaps(screen)));
            Assert.All(layout.Rails.Concat(new[] { layout.Head }), b => Assert.True(b.Right + DeviceLayout.Depth <= layout.Width && b.Bottom <= layout.Height && b.Y - DeviceLayout.Rise >= 0));
            // ports under each other stand in columns, also in a last row that is not full
            if (ports > 0) Assert.True(layout.Ports.Select(p => p.box.X).Distinct().Count() <= layout.Ports.Count(p => p.box.Y == layout.Ports[0].box.Y));
            // a click in the middle of a port is that port, one beside the device is none
            Assert.All(layout.Ports, p => Assert.Same(p.port, layout.At(p.box.X + p.box.W / 2, p.box.Y + p.box.H / 2)));
            Assert.Null(layout.At(1, 1));
        }

        [Theory]
        [InlineData(1)]
        [InlineData(5)]
        [InlineData(8)]
        [InlineData(24)]
        [InlineData(52)]
        public void The_arrow_keys_reach_every_port(int ports)
        {
            var layout = DeviceLayout.Of(Device(DeviceKind.Switch, ports));
            var reached = new HashSet<PortPicture> { layout.Ports[0].port };
            var open = new Queue<PortPicture>(reached);
            while (open.Count > 0)
            {
                var at = open.Dequeue();
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    if (layout.Next(at, dx, dy) is PortPicture next && reached.Add(next)) open.Enqueue(next);
            }
            Assert.Equal(ports, reached.Count);
        }

        [Fact]
        public void An_article_with_a_shape_of_its_own_gets_it_and_all_others_the_general_one()
        {
            var special = new DeviceShape { Kind = DeviceKind.Switch, Words = "Test", Article = "6GK5 208", Width = 100, Height = 100, Top = 40, PortsPerRow = 2 };
            DeviceShape.All.Add(special);
            try
            {
                Assert.Same(special, DeviceShape.For(new DevicePicture { Kind = DeviceKind.Switch, Article = "6GK5 208-0BA00-2AC2" }));
                Assert.Null(DeviceShape.For(new DevicePicture { Kind = DeviceKind.Switch, Article = "6GK5 204-0BA00-2AF2" }).Article);
                Assert.Null(DeviceShape.For(new DevicePicture { Kind = DeviceKind.Other }).Article);
            }
            finally { DeviceShape.All.Remove(special); }
        }

        /// <summary>A made-up terminal with the bus node whose front is drawn (item 33).</summary>
        static DevicePicture Terminal(int modules = 5, string node = "TN 8110370, CPX-FB44", params string[] labels)
        {
            var device = Device(DeviceKind.IoStation, 0, modules, "Terminal_1");
            device.Article = "TN 197330";
            device.Modules.Insert(0, new ModulePicture { Slot = "1", Name = "Node_1", Article = node });
            device.Ports = (labels.Length == 0 ? new[] { "P1R", "P2R" } : labels).Select((l, i) => new PortPicture { Key = l, Label = l, Partner = i == 0 ? "Switch_1 P3" : null, Check = i == 1 }).ToList();
            return device;
        }

        [Fact]
        public void A_drawn_article_has_its_ports_where_the_device_has_them()
        {
            foreach (var shape in DeviceShape.All.Where(s => s.Spots != null))
            {
                Assert.False(string.IsNullOrEmpty(shape.Source), shape.Words + " does not say what it was drawn after");
                var front = new Box(0, 0, shape.Width / shape.Scale + .01f, shape.Height / shape.Scale + .01f);
                Assert.All(shape.Spots, s => Assert.True(s.Box.Inside(front) && s.Socket.Inside(s.Box), s.Port));
                Assert.All(shape.Marks, m => Assert.True(m.Box.Inside(front), m.Kind + " " + m.Text));
                // the name is not cut: "P1R" beside its socket needs about 32 units, "P16R" 40; above it the whole width is there
                Assert.All(shape.Spots.Where(s => s.Side != 0), s =>
                    Assert.True(((s.Side < 0 ? s.Socket.X - s.Box.X : s.Box.Right - s.Socket.Right) * shape.Scale) - 2 >= 8 * (s.Port.Length + 1) + 8, shape.Words + ": no room for the name of " + s.Port));
                for (var i = 0; i < shape.Spots.Count; i++)
                    for (var k = i + 1; k < shape.Spots.Count; k++) Assert.False(shape.Spots[i].Box.Overlaps(shape.Spots[k].Box), shape.Words + " " + i + " " + k);
            }
            // the project may list the ports in any order: P1 is the left one all the same
            var layout = DeviceLayout.Of(Terminal(5, "TN 8110370, CPX-FB44", "P2R", "P1R"));
            Assert.NotNull(layout.Shape.Spots);
            Assert.Equal("Drawn after the manual of CPX terminal, 8110370.", layout.Shape.Says);
            Assert.True(layout.Ports.Single(p => p.port.Label == "P1R").box.X < layout.Ports.Single(p => p.port.Label == "P2R").box.X);
            Assert.All(layout.Ports, p => Assert.Same(p.port, layout.At(p.box.X + p.box.W / 2, p.box.Y + p.box.H / 2)));
            // the bus node is the front itself, not a module beside it
            Assert.Equal(5, layout.Modules.Count);
            Assert.DoesNotContain(layout.Modules, m => m.module.Name == "Node_1");
        }

        [Fact]
        public void A_device_that_does_not_fit_the_drawing_gets_the_general_shape()
        {
            Assert.Null(DeviceLayout.Of(Terminal(5, "TN 1912451, CPX-FB33")).Shape.Spots);                      // another bus node: round sockets
            Assert.Null(DeviceLayout.Of(Terminal(5, "TN 8110370, CPX-FB44", "P1R")).Shape.Spots);
            Assert.Null(DeviceLayout.Of(Terminal(5, "TN 8110370, CPX-FB44", "P1R", "P3R")).Shape.Spots);
            var general = DeviceLayout.Of(Terminal(5, "TN 1912451, CPX-FB33"));
            Assert.Equal(6, general.Modules.Count);
            Assert.StartsWith("General shape", general.Shape.Says);
        }

        [Fact]
        public void A_port_says_in_words_all_that_the_picture_shows()
        {
            Assert.Equal("Port P1, free", new PortPicture { Label = "P1" }.InWords);
            Assert.Equal("Port P2, connected to Switch_1 P3, off, worth a look", new PortPicture { Label = "P2", Partner = "Switch_1 P3", Off = true, Check = true }.InWords);
        }

        static void Link(DevicePicture device, ModulePicture? on, int ports)
        {
            var slot = on?.Slot ?? "0";
            for (var i = 1; i <= ports; i++)
                device.Ports.Add(new PortPicture { Key = "L" + slot + "." + i, Label = "IO-Link " + slot + "." + i, Master = "M, slot " + slot, On = on, SetTo = i % 4 == 0 ? "Deactivated" : "IO-Link 2/2", Off = i % 4 == 0 });
        }

        /// <summary>The drawn terminal with masters of 2, 9 and 1 ports, the last one fail-safe.</summary>
        static DevicePicture LinkTerminal()
        {
            var device = Terminal(5);
            Link(device, device.Modules[2], 2);
            Link(device, device.Modules[3], 9);
            Link(device, device.Modules.First(m => m.FailSafe != null), 1);
            return device;
        }

        /// <summary>A terminal with this many modules whose front is known, and what stands on them.</summary>
        internal static PortPicture Whole(ModulePicture module) => new PortPicture
        {
            Key = "Module " + module.Slot, Label = "I/Q", Title = "slot " + module.Slot + ", " + module.Name, On = module, IsModule = true, Addresses = 2,
            Channels = new List<ChannelPicture> { new ChannelPicture { Pin = "Inputs", Address = "%I0…1" }, new ChannelPicture { Pin = "Outputs", Address = "%Q4" } },
        };

        internal static DevicePicture FrontTerminal(int fronts = 3, string name = "Terminal_1")
        {
            var device = LinkTerminal();
            device.Name = name;
            var start = 100;
            for (var n = 0; n < fronts; n++, start += 2)
            {
                var module = new ModulePicture { Slot = (device.Modules.Count + 1).ToString(), Name = "16DI-D_" + (n + 1), Front = ModuleFront.All[0], HasIo = true };
                device.Modules.Add(module);
                device.Ports.AddRange(module.Front.Spots.Select(s => new PortPicture
                {
                    Key = "Socket " + module.Slot + " " + s.Printed, Label = s.Printed, Title = "slot " + module.Slot + ", " + module.Name, On = module, Addresses = 2, Spot = s,
                    Channels = s.Pins.Select(p => new ChannelPicture { Pin = p.pin, Address = "%I" + (start + p.bit / 8) + "." + p.bit % 8 }).ToList(),
                }));
            }
            return device;
        }

        [Fact]
        public void A_front_has_every_bit_once_and_its_sockets_apart_inside_the_module()
        {
            foreach (var front in ModuleFront.All)
            {
                Assert.False(string.IsNullOrEmpty(front.Source));
                Assert.All(front.Spots, s => Assert.NotEqual(s.SubSlot == null, s.Pins.Length == 0));               // a channel or an IO-Link port
                var bits = front.Spots.SelectMany(s => s.Pins.Select(p => (front.AreaOf(s), p.bit))).ToList();
                Assert.Equal(bits.Count, bits.Distinct().Count());
                if (front.Spots.All(s => !s.Terminal)) Assert.Equal(Enumerable.Range(0, front.Bytes * 8), bits.Select(b => b.bit).OrderBy(b => b));     // a fail-safe module has bytes of its own beside the channels
                var plate = new Box(0, 0, front.Width, front.Height);
                Assert.All(front.Spots, s => Assert.True(s.Box.Inside(plate) && s.Socket.Inside(s.Box), s.Printed));
                Assert.All(front.Marks, m => Assert.True(m.Box.Inside(plate) && !front.Spots.Any(s => s.Box.Overlaps(m.Box))));
            }
            Assert.Same(ModuleFront.All[0], ModuleFront.For("GSD:GSDML-V2.34-FESTO-CPX-20220412.XML/M/CPX_016_000"));
            foreach (var other in new[] { null, "", "GSD:GSDML-V2.34-FESTO-CPX-20220412.XML/M/CPX_011_000", "GSD:GSDML-OTHER.XML/M/CPX_016_000" }) Assert.Null(ModuleFront.For(other));
        }

        /// <summary>A CPX with its IO-Link master in slot 7, whose ports are these.</summary>
        internal static DevicePicture MasterTerminal(params string[] ports)
        {
            var device = FrontTerminal(0);
            var module = new ModulePicture { Slot = "7", Name = "CTEL-2-LK 8_1", Front = ModuleFront.For("GSD:GSDML-V2.34-FESTO-CPX-20220412.XML/M/CPX_194_001_008I_008O"), HasIo = true };
            device.Modules.Add(module);
            foreach (var name in ports)
                device.Ports.Add(new PortPicture { Key = "IO-Link 7 " + name, Label = "IO-Link " + name, Title = "IO-Link " + name, Master = module.Name + ", slot 7", SetTo = "IO-Link 2/2", On = module, Spot = module.Front.Spots.Find(s => s.Printed == name) });
            return device;
        }

        [Fact]
        public void The_valve_interface_is_as_high_as_the_modules_beside_it_and_is_pressed_as_a_whole()
        {
            const string gsd = "GSD:GSDML-V2.34-FESTO-CPX-20220412.XML/M/";
            var device = FrontTerminal(3);
            var valves = new ModulePicture { Slot = "9", Name = "VTSA-CB-IS_1", Front = ModuleFront.For(gsd + "CPX_193_008_CB_IS"), HasIo = true, FailSafe = "F" };
            device.Modules.Add(valves);
            device.Ports.Add(new PortPicture { Key = "Module 9", Label = "I/Q", Title = "slot 9, VTSA-CB-IS_1", On = valves, IsModule = true, Addresses = 2, Channels = new List<ChannelPicture> { new ChannelPicture { Pin = "Inputs", Address = "%I10…15" }, new ChannelPicture { Pin = "Outputs", Address = "%Q10…15" } } });
            var layout = DeviceLayout.Of(device);
            AllInPlace(layout, device);
            Assert.True(layout.ShowsFront(valves));
            Assert.Single(layout.Modules.Where(m => m.module.Front != null).Select(m => m.box.H).Distinct());
            Assert.Contains("the module as a whole", device.Ports.Last().InWords);
            foreach (var other in new[] { "CPX_193_008_CB_IS_O", "CPX_193_008", "CPX_071_010" }) Assert.Null(ModuleFront.For(gsd + other));
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            using (var chosen = Draw(layout, TiaMcpBridge.App.Theme.Light, 1.4f, device.Ports[0]))
                if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "vtsa.png"));
#endif
        }

        [Fact]
        public void The_two_ports_of_the_CPX_master_are_left_with_X1_above_X2()
        {
            var device = MasterTerminal("X2", "X1");
            var layout = DeviceLayout.Of(device);
            AllInPlace(layout, device);
            var on = layout.Modules.Single(m => m.module.Slot == "7");
            Assert.True(layout.ShowsFront(on.module));
            Box At(string name) => layout.Ports.Single(p => p.port.Key == "IO-Link 7 " + name).box;
            Assert.True(At("X1").Bottom <= At("X2").Y && At("X1").X == At("X2").X && At("X1").Right < on.box.X + on.box.W / 2);
            Assert.False(DeviceLayout.Of(MasterTerminal("X1", "X9")).ShowsFront(on.module));                    // a port without a known place: the general module
            Assert.Null(ModuleFront.For("GSD:GSDML-V2.34-FESTO-CPX-20220412.XML/M/CPX_193_001"));
        }

        [Fact]
        public void The_CAPAROC_station_has_port_1_above_port_2_and_slim_breakers()
        {
            const string gsd = "GSD:GSDML-V2.35-PHOENIX_CONTACT-CAPAROC_PM_PN-20210625.XML/M/IDM_";
            var device = new DevicePicture { Name = "Power_1", Article = "1110986", Kind = DeviceKind.IoStation };
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
            foreach (var (slot, type) in new[] { ("1", "CAPAROC_E4_12_24DC_1_10A"), ("2", "CAPAROC_E2_12_24DC_2_10A"), ("3", "CAPAROC_E4_12_24DC_1_4A"), ("17", "QUINT_4_PS_20A_3P"), ("18", "QUINT_4_PS_40A_3P") })
            {
                var module = new ModulePicture { Slot = slot, Name = type, Front = ModuleFront.For(gsd + type), HasIo = slot != "3" };
                device.Modules.Add(module);
                if (module.HasIo) device.Ports.Add(new PortPicture { Key = "Module " + slot, Label = "I/Q", Title = "slot " + slot, On = module, IsModule = true, Channels = new List<ChannelPicture>() });
            }
            var layout = DeviceLayout.Of(device);
            AllInPlace(layout, device);
            Assert.True(layout.Ports.Single(p => p.port.Key == "1").box.Bottom <= layout.Ports.Single(p => p.port.Key == "2").box.Y);
            Assert.All(device.Modules, m => Assert.True(layout.ShowsFront(m), m.Slot));                          // also the one without I/O
            Assert.Equal("CAPAROC E2", device.Modules[1].Front.Words);
            Assert.Equal(new[] { "QUINT4-PS/3AC/24DC/20/IOL", "QUINT4-PS/3AC/24DC/40/IOL" }, device.Modules.Skip(3).Select(m => m.Front.Words));
            Assert.Null(ModuleFront.For(gsd + "CAPAROC_E1_12_24DC_1A"));                                       // not looked up
            foreach (var (module, box) in layout.Modules)
            {
                if (module.Front.SlotAt is Box slotAt) Assert.All(module.Front.Marks, m => Assert.False(slotAt.Overlaps(m.Box), m.Kind + " " + m.Text));
                foreach (var (_, press) in layout.Ports.Where(p => p.port.On == module))
                    Assert.All(module.Front.Marks.Where(m => m.Kind != MarkKind.Line), m => Assert.False(press.Overlaps(DeviceLayout.OnFront(module.Front, box, m.Box)), m.Kind + " " + m.Text));
            }
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = Draw(layout, palette, 1.5f, device.Ports[2]))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "caparoc" + (palette.Dark ? "-dark" : "") + ".png"));
#endif
        }

        [Fact]
        public void The_sockets_of_a_module_are_on_its_real_front_and_every_one_can_be_reached()
        {
            foreach (var count in new[] { 1, 3, 9 })
            {
                var device = FrontTerminal(count);
                var layout = DeviceLayout.Of(device);
                AllInPlace(layout, device);
                foreach (var (port, box) in layout.Ports.Where(p => p.port.IsSocket))
                {
                    var module = layout.Modules.Single(m => m.module == port.On).box;
                    Assert.True(box.Inside(module));
                    Assert.Equal(50f / 107, module.W / module.H, 2);
                    Assert.Equal(int.Parse(port.Label.Substring(1)) > 4, box.X > module.X + module.W / 2);     // X5 to X8 are on the right
                }
            }
            var strips = Device(DeviceKind.IoStation, 2, 60, "Long_1");
            foreach (var module in strips.Modules.Where((_, i) => i % 5 != 0)) { module.HasIo = true; strips.Ports.Add(Whole(module)); }
            var many = DeviceLayout.Of(strips);
            AllInPlace(many, strips);
            Assert.All(many.Ports.Where(p => p.port.IsModule), p => Assert.True(p.box.Inside(many.Modules.Single(m => m.module == p.port.On).box)));
            Assert.All(many.Modules, m => Assert.Equal(DeviceLayout.ModuleW, m.box.W));                         // as narrow as before
            Assert.Contains("The sockets of 48 I/O modules are not known here; press", many.Says);
            var general = FrontTerminal(1);
            general.Modules[2].HasIo = general.Modules[4].HasIo = general.Modules[5].HasIo = true;              // the first and the third... with a socket or without
            var without = general.Modules.Count(m => m.HasIo && m.Front == null && !general.Ports.Any(p => p.On == m));
            Assert.Contains("The sockets of " + without + " I/O module", DeviceLayout.Of(general).Says);
        }

        [Theory]
        [InlineData(1, 1, 1)]
        [InlineData(2, 1, 2)]
        [InlineData(3, 2, 2)]
        [InlineData(4, 2, 2)]
        [InlineData(8, 2, 4)]
        [InlineData(16, 2, 8)]
        [InlineData(20, 3, 7)]
        public void Ports_without_a_known_place_stand_upright_numbered_from_top_to_bottom(int ports, int columns, int rows)
        {
            // item 62: eight ports were two rows of four, a wide module that no plant has
            var station = Device(DeviceKind.IoStation, 2, 20, "Upright_1");
            Link(station, station.Modules[3], ports);                                              // a fail-safe one: its mark stays free
            Link(station, station.Modules[15], 1);
            var drawn = FrontTerminal(3);
            var exact = DeviceLayout.Of(drawn);
            var free = drawn.Modules.Last(m => m.Front == null);
            Link(drawn, free, ports);
            var block = new DevicePicture { Name = "Block_1", Article = "54600", Kind = DeviceKind.IoStation };
            for (var i = 1; i <= ports; i++) block.Ports.Add(new PortPicture { Key = "X1/P" + i, Label = "P" + i });
            foreach (var device in new[] { station, drawn, block })
            {
                var layout = DeviceLayout.Of(device);
                AllInPlace(layout, device);
                var on = layout.Ports.Where(p => device == block || p.port.IoLink && p.port.On == (device == station ? device.Modules[3] : free)).ToList();
                Assert.Equal(ports, on.Count);
                Assert.Equal(columns, on.Select(p => p.box.X).Distinct().Count());
                Assert.Equal(rows, on.Select(p => p.box.Y).Distinct().Count());
                Assert.Equal(on.Select(p => p.port), on.OrderBy(p => p.box.X).ThenBy(p => p.box.Y).Select(p => p.port));      // down the first column, then the next
                for (var i = 1; i < rows; i++) Assert.Same(on[i].port, layout.Next(on[i - 1].port, 0, 1));                    // the arrow key down is the next number
                var body = device == block ? layout.Head : layout.Modules.Single(m => m.module == on[0].port.On).box;
                Assert.All(on, p => Assert.True(p.box.Inside(body)));
                if (device == block || ports >= 8 && ports <= 16) Assert.True(body.H > 1.4f * body.W, "not upright: " + body.W + " x " + body.H);
                Assert.All(layout.Modules, m => Assert.Contains(layout.Bodies, b => m.box.Inside(b)));
                Assert.All(layout.Rails.Concat(layout.Bodies).Concat(new[] { layout.Head, layout.Title }), b => Assert.True(b.Right <= layout.Width && b.Bottom <= layout.Height));
                foreach (var (module, box) in layout.Modules)
                {
                    if (module.FailSafe != null) Assert.All(layout.Ports.Where(p => p.port.On == module && !layout.ShowsFront(module)), p => Assert.True(p.box.Bottom <= box.Bottom - 26, "a socket covers the F mark"));
                    Assert.All(layout.Modules.Where(o => o.module != module), o => Assert.False(o.box.Overlaps(box)));
                    if (device == station) Assert.Equal(layout.Rails.Single(r => r.Y == box.Y).H, box.H);                     // no exact front: the whole row grows
                    if (!layout.ShowsFront(module)) continue;
                    var before = exact.Modules.Single(m => m.module == module).box;                                           // an exact front keeps its size
                    Assert.True(exact.ShowsFront(module));
                    Assert.Equal((before.W, before.H), (box.W, box.H));
                }
                if (device != block) Assert.All(layout.Continues, c => Assert.False(c.box.Overlaps(layout.Title) || layout.Bodies.Any(b => b.Overlaps(c.box) || b.Overlaps(layout.Title) && layout.Shape.Spots != null)));
                if (device == drawn) Assert.Equal((exact.Head.W, exact.Head.H, exact.Modules.Count(m => exact.ShowsFront(m.module))), (layout.Head.W, layout.Head.H, layout.Modules.Count(m => layout.ShowsFront(m.module))));
#if NETFRAMEWORK
                var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                    using (var picture = Draw(layout, palette, 1f, on.Last().port))
                    {
                        for (var x = 0; x < picture.Width; x += 3) Assert.Equal(palette.Window.ToArgb(), picture.GetPixel(x, picture.Height - 1).ToArgb());
                        if (!string.IsNullOrEmpty(folder)) picture.Save(System.IO.Path.Combine(folder, "upright-" + (device == block ? "block" : device == station ? "station" : "front") + "-" + ports + (palette.Dark ? "-dark" : "") + ".png"));
                    }
#endif
            }
        }

        static DevicePicture Block(string article)
        {
            var device = Device(DeviceKind.IoStation, 2, 8, "Block_1");
            device.Article = article;
            Link(device, device.Modules[5], 1);
            Link(device, device.Modules[6], 1);
            return device;
        }

        static DevicePicture LongStation()
        {
            var device = Device(DeviceKind.IoStation, 2, 40, "Station_1");
            foreach (var at in new[] { 3, 11, 12, 30 }) Link(device, device.Modules[at], 4);
            return device;
        }

        static void AllInPlace(DeviceLayout layout, DevicePicture device)
        {
            Assert.Equal(device.Ports.Count, layout.Ports.Count);
            Assert.All(device.Ports, p => Assert.Single(layout.Ports, x => x.port == p));
            for (var i = 0; i < layout.Ports.Count; i++)
                for (var k = i + 1; k < layout.Ports.Count; k++) Assert.False(layout.Ports[i].box.Overlaps(layout.Ports[k].box), layout.Ports[i].port.Key + " and " + layout.Ports[k].port.Key + " overlap");
            var reached = new HashSet<PortPicture> { layout.Ports[0].port };
            var open = new Queue<PortPicture>(reached);
            while (open.Count > 0)
            {
                var at = open.Dequeue();
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                    if (layout.Next(at, dx, dy) is PortPicture next && reached.Add(next)) open.Enqueue(next);
            }
            Assert.Equal(layout.Ports.Count, reached.Count);
        }

        [Fact]
        public void On_a_rail_every_IO_Link_socket_is_on_its_own_module_and_all_modules_touch()
        {
            foreach (var device in new[] { LinkTerminal(), LongStation() })
            {
                var layout = DeviceLayout.Of(device);
                AllInPlace(layout, device);
                foreach (var (port, box) in layout.Ports.Where(p => p.port.IoLink))
                {
                    var module = layout.Modules.Single(m => m.module == port.On);
                    Assert.True(box.Inside(module.box));
                    if (port.On.FailSafe != null) Assert.True(box.Bottom <= module.box.Bottom - 26, "the socket covers the F mark");
                }
                foreach (var rail in layout.Rails)
                {
                    var on = layout.Modules.Where(m => m.box.Y == rail.Y).ToList();
                    for (var i = 1; i < on.Count; i++) Assert.Equal(on[i - 1].box.Right, on[i].box.X, 2);
                }
                Assert.Equal(layout.Head.Right, layout.Rails[0].X, 2);                         // the first row touches the head
                Assert.Equal(device.Modules.Where(m => layout.Modules.Any(x => x.module == m)), layout.Modules.Select(m => m.module));   // in the order of the slots
                Assert.Contains("on their module", layout.Says);
                // a second row says that it is the same station
                Assert.Equal(layout.Rails.Skip(1).Select(r => "continues with slot " + layout.Modules.First(m => m.box.Y == r.Y).module.Slot), layout.Continues.Select(c => c.text));
            }
            Assert.True(DeviceLayout.Of(LongStation()).Rails.Count > 1);
            Assert.Single(DeviceLayout.Of(LinkTerminal()).Rails);                              // a short terminal stays in one row
            var plain = Terminal(5);
            Assert.Equal(DeviceLayout.Of(plain).Ports.Select(p => p.box), DeviceLayout.Of(LinkTerminal()).Ports.Take(2).Select(p => p.box));   // the drawn front stays
        }

        [Theory]
        [InlineData("55510")]
        [InlineData("55516")]
        [InlineData("55562")]
        [InlineData("54600")]
        [InlineData("6ES7 148-6JG00-0BB0")]
        public void A_field_block_is_one_housing_with_all_sockets_on_its_front(string article)
        {
            var device = Block(article);
            var layout = DeviceLayout.Of(device);
            Assert.Empty(layout.Modules);
            Assert.Empty(layout.Rails);
            AllInPlace(layout, device);
            Assert.All(layout.Ports, p => Assert.True(p.box.Inside(layout.Head)));
            Assert.Equal(device.Ports, layout.Ports.Select(p => p.port));                      // the network ports first, then by slot
            Assert.Equal("General shape of a field block, one housing: on the real device the sockets are in other places.", layout.Says);
            Assert.Equal("F part", layout.FailSafe);                                           // the mark of its modules is not lost
            foreach (var module in device.Modules) module.FailSafe = "F";
            Assert.Equal("F", DeviceLayout.Of(device).FailSafe);
            device.Modules[0].FailSafe = "F ?";
            Assert.Equal("F ?", DeviceLayout.Of(device).FailSafe);
            foreach (var module in device.Modules) module.FailSafe = null;
            Assert.Null(DeviceLayout.Of(device).FailSafe);
        }

        [Theory]
        [InlineData("123011", null)]
        [InlineData("123012", null)]
        [InlineData("123759", null)]
        [InlineData("6AV3 688-3EH47-0AX0", null)]
        [InlineData("E84DGFCAPNP", "8400 protec")]
        [InlineData("6ES7 158-3AD10-0XA0", "PN/PN Coupler X1")]
        [InlineData("55516", null)]
        [InlineData("54600", null)]
        public void One_housing_has_no_modules_and_one_place_under_it_for_all_its_addresses(string article, string? type)
        {
            // item 49: "Keys/Leds 3 Byte" and "PROFIsafe 32 Bool" stood beside the housing like plugged-in modules
            var device = new DevicePicture { Name = "Door_1", Article = article, Type = type };
            foreach (var n in new[] { 1, 2 }) device.Ports.Add(new PortPicture { Key = n.ToString(), Label = "P" + n, Title = "P" + n + " (Port_" + n + " 2xRJ45)", Partner = n == 1 ? "Switch_1, P3" : null });
            var plain = DeviceLayout.Of(device);
            foreach (var slot in new[] { 1, 2, 3 }) device.Modules.Add(new ModulePicture { Slot = slot.ToString(), Name = "Data area " + slot, HasIo = true, FailSafe = slot == 2 ? "F" : null });
            var io = new PortPicture { Key = "Inputs and outputs", Label = "I/O: 3 slots", Title = "all its inputs and outputs", IsModule = true, IsHousing = true, Addresses = 3,
                                       Channels = new List<ChannelPicture> { new ChannelPicture { Pin = "Slot 1, inputs", Address = "%I10…12" }, new ChannelPicture { Pin = "Slot 2, inputs (F)", Address = "%I20…23" }, new ChannelPicture { Pin = "Slot 3, outputs", Address = "%Q10" } } };
            device.Ports.Add(io);
            var layout = DeviceLayout.Of(device);
            Assert.True(layout.Shape.Closed);
            Assert.Same(plain.Shape.Spots, layout.Shape.Spots);                                // the place is no port: the drawing stays the same
            Assert.Equal(article == "54600", layout.Shape.Spots == null);
            Assert.Empty(layout.Modules);
            var bar = layout.Ports.Single(p => p.port == io).box;
            Assert.True(bar.Y > layout.Head.Bottom && bar.Bottom < layout.Height, "under the housing, not on it");
            Assert.Equal("F part", layout.FailSafe);
            Assert.False(layout.FailSafeAt.Overlaps(bar));
            Assert.All(layout.Ports, p => Assert.False(p.box.Overlaps(layout.FailSafeAt)));
            Assert.True(layout.FailSafeAt.Right < layout.Width && layout.FailSafeAt.Bottom < layout.Height);
            if (layout.Shape.Spots != null) Assert.True(layout.Title.Y >= bar.Bottom && layout.Title.Y >= layout.FailSafeAt.Bottom);
            Assert.Same(io, layout.At(bar.X + bar.W / 2, bar.Y + bar.H / 2));
            Assert.Same(io, layout.Next(layout.Next(device.Ports[0], 0, 1), 0, 1));            // the arrow keys get there, and back
            Assert.NotSame(io, layout.Next(io, 0, -1));
            Assert.Equal("All inputs and outputs, Slot 1, inputs %I10…12, Slot 2, inputs (F) %I20…23, Slot 3, outputs %Q10", io.InWords);
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var free = Draw(layout, palette, 1.3f, null))
                using (var chosen = Draw(layout, palette, 1.3f, io))
                {
                    int x = (int)((bar.X + 8) * 1.3f), y = (int)((bar.Y + bar.H / 2) * 1.3f);
                    Assert.NotEqual(palette.Window.ToArgb(), free.GetPixel(x, y).ToArgb());
                    Assert.NotEqual(free.GetPixel(x, y).ToArgb(), chosen.GetPixel(x, y).ToArgb());
                    if (!string.IsNullOrEmpty(folder)) (palette.Dark ? chosen : free).Save(System.IO.Path.Combine(folder, "housing-" + article.Substring(0, 5).Trim() + article.Length + (palette.Dark ? "-dark" : "") + ".png"));
                }
#endif
        }

        [Theory]
        [InlineData("1", "2")]
        [InlineData("2")]
        [InlineData()]
        public void The_block_55516_has_its_IO_Link_sockets_at_the_end_of_the_left_row(params string[] used)
        {
            var device = new DevicePicture { Name = "Block_1", Article = "55516" };
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
            var master = new ModulePicture { Slot = "2", Name = "IO-Link master_1" };
            device.Modules.Add(master);
            foreach (var sub in used) device.Ports.Add(new PortPicture { Key = "IO-Link " + sub, Label = "IO-Link 2 P" + sub, Master = "IO-Link master_1, slot 2", SetTo = "IO-Link 2/2", On = master, SubSlot = sub });
            var layout = DeviceLayout.Of(device);
            Assert.NotNull(layout.Shape.Spots);
            Assert.Empty(layout.Modules);
            AllInPlace(layout, device);
            Assert.EndsWith("which of X6 and X7 is IO-Link port 1, is not known.", layout.Says);
            Assert.All(layout.Ports.Where(p => p.port.IoLink), p => Assert.True(p.box.Right < layout.Head.X + layout.Head.W / 2 && p.box.Y > layout.Head.Y + layout.Head.H * .7f));
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = Draw(layout, palette, 1.3f, device.Ports.Last()))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "mvk55516-" + used.Length + (palette.Dark ? "-dark" : "") + ".png"));
#endif
            device.Ports.Add(new PortPicture { Key = "IO-Link 9", Label = "IO-Link 2 P9", Master = "IO-Link master_1, slot 2", On = master, SubSlot = "9" });
            Assert.Null(DeviceLayout.Of(device).Shape.Spots);                                  // a port without a place: the general block, with all of them
            AllInPlace(DeviceLayout.Of(device), device);
        }

        [Theory]
        [InlineData("555280", "555280 MVK IRT DI8 DI8", null)]
        [InlineData("555290", "555290 MVK IRT DO8 DI8", null)]
        [InlineData("SZ-Vxxxx", "SZ-V Series", "F")]
        public void Drawings_of_the_makers_documents_say_what_these_do_not_show(string article, string type, string? safe)
        {
            var device = new DevicePicture { Name = "Block_1", Article = article, Type = type };
            foreach (var n in new[] { 1, 2 }) device.Ports.Add(new PortPicture { Key = n.ToString(), Label = "P" + n + "R", Title = "X1, P" + n + "R (Port " + n + ")", Partner = n == 1 ? "Switch_1, P3" : null });
            device.Modules.Add(new ModulePicture { Slot = "1", Name = "Data", HasIo = true, FailSafe = safe });
            device.Ports.Add(new PortPicture { Key = "Inputs and outputs", Label = "I/O: 1 slot", IsModule = true, IsHousing = true, Channels = new List<ChannelPicture> { new ChannelPicture { Pin = "Slot 1, inputs", Address = "%I10" } } });
            var layout = DeviceLayout.Of(device);
            Assert.NotNull(layout.Shape.Spots);
            Assert.Empty(layout.Modules);
            Assert.Equal(safe, layout.FailSafe);
            Assert.Contains("Which network socket is port 1", layout.Says);
            // the numbers beside the sockets cannot be read in the documents: none is drawn
            Assert.DoesNotContain(layout.Shape.Marks, m => m.Text != null && System.Text.RegularExpressions.Regex.IsMatch(m.Text, "^X[0-7]$"));
            Assert.All(layout.Ports.Where(p => !p.port.IsHousing), p => Assert.True(p.box.Inside(layout.Head)));
            Assert.All(layout.Ports, p => Assert.Single(layout.Ports, o => o.box.Overlaps(p.box)));
            Assert.All(layout.Shape.Marks, m => Assert.True(m.Box.X >= 0 && m.Box.Y >= 0 && m.Box.Right <= layout.Shape.Width / layout.Shape.Scale + .5f && m.Box.Bottom <= layout.Shape.Height / layout.Shape.Scale + .5f, m.Kind + " " + m.Text));
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var picture = Draw(layout, palette, 1.3f, null))
                    if (!string.IsNullOrEmpty(folder)) picture.Save(System.IO.Path.Combine(folder, "docs-" + article + (palette.Dark ? "-dark" : "") + ".png"));
#endif
        }

        [Theory]
        [InlineData("55510", 4, "F part")]
        [InlineData("55562", 8, "F")]
        [InlineData("55563", 8, "F")]
        public void The_fail_safe_blocks_have_yellow_sockets_and_a_mark_that_covers_nothing(string article, int yellow, string says)
        {
            var device = new DevicePicture { Name = "Block_1", Article = article };
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
            device.Modules.Add(new ModulePicture { Slot = "1", Name = "X0...X3", FailSafe = "F" });
            if (article == "55510")
                foreach (var name in new[] { "X7", "X6" })
                {
                    var master = new ModulePicture { Slot = name.Substring(1), Name = name + " IO-Link" };
                    device.Modules.Add(master);
                    device.Ports.Add(new PortPicture { Key = "IO-Link " + name, Label = "IO-Link " + name, Master = name + " IO-Link, slot " + master.Slot, SetTo = "IO-Link 2/2", On = master, SubSlot = "1" });
                }
            var layout = DeviceLayout.Of(device);
            Assert.NotNull(layout.Shape.Spots);
            AllInPlace(layout, device);
            Assert.EndsWith("Which network socket is port 1 is not known.", layout.Says);
            Assert.Equal(says, layout.FailSafe);
            Assert.Equal(yellow, layout.Shape.Marks.Count(m => m.Yellow));
            var mark = layout.OnFront(layout.Shape.FailSafeAt.Value);
            Assert.All(layout.Ports, p => Assert.False(p.box.Overlaps(mark)));
            Assert.All(layout.Shape.Marks, m => Assert.False(layout.OnFront(m.Box).Overlaps(mark), m.Kind + " " + m.Text));
            if (article == "55510") Assert.True(layout.Ports.Single(p => p.port.Key == "IO-Link X6").box.Bottom <= layout.Ports.Single(p => p.port.Key == "IO-Link X7").box.Y);
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = Draw(layout, palette, 1.3f, device.Ports.Last()))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "mvk" + article + (palette.Dark ? "-dark" : "") + ".png"));
#endif
        }

        [Fact]
        public void The_ET_200SP_head_has_port_1_in_front_and_its_adapter_is_part_of_it()
        {
            DevicePicture Station(string adapter)
            {
                var device = new DevicePicture { Name = "Station_1", Article = "6ES7 155-6AU01-0CN0", Kind = DeviceKind.IoStation };
                device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
                device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
                for (var slot = 1; slot < 4; slot++) device.Modules.Add(new ModulePicture { Slot = slot.ToString(), Name = "DI 8x24VDC HF_" + slot, Article = "6ES7 131-6BF00-0CA0" });
                device.PortParts.Add(adapter);
                return device;
            }
            var station = Station("6ES7 193-6AR00-0AA0");
            var layout = DeviceLayout.Of(station);
            Assert.NotNull(layout.Shape.Spots);
            AllInPlace(layout, station);
            Assert.True(layout.Ports.Single(p => p.port.Label == "P1R").box.Bottom <= layout.Ports.Single(p => p.port.Label == "P2R").box.Y);
            Assert.Equal(new[] { "1", "2", "3" }, layout.Modules.Select(m => m.module.Slot));
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
            Assert.Null(DeviceLayout.Of(Station("6ES7 193-6AF00-0AA0")).Shape.Spots);           // another adapter has other sockets
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = Draw(layout, palette, 1.4f, station.Ports[1]))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "im155" + (palette.Dark ? "-dark" : "") + ".png"));
#endif
        }

        [Theory]
        [InlineData("X1")]
        [InlineData("X2")]
        public void Each_side_of_the_coupler_has_its_sockets_at_its_own_adapter(string side)
        {
            DevicePicture Half(string type, string adapter)
            {
                var device = new DevicePicture { Name = "Coupler_1", Type = type, Article = "6ES7 158-3AD10-0XA0" };
                device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Title = "P1R (Port 1 (" + adapter + "))", Partner = "Switch_1, P3" });
                device.Ports.Add(new PortPicture { Key = "2", Label = "P2R", Title = "P2R (Port 2 (" + adapter + "))" });
                return device;
            }
            var half = Half("PN/PN Coupler " + side, "2xRJ45");
            var layout = DeviceLayout.Of(half);
            Assert.Contains("side " + side, layout.Says);
            AllInPlace(layout, half);
            Assert.All(layout.Ports, p => Assert.Equal(side == "X1", p.box.Right < layout.Head.X + layout.Head.W / 4));
            Assert.True(layout.Ports[0].box.Bottom <= layout.Ports[1].box.Y);
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
            Assert.Null(DeviceLayout.Of(Half("PN/PN Coupler " + side, "2xFC")).Shape.Spots);     // another adapter
            Assert.Null(DeviceLayout.Of(Half("PN/PN Coupler", "2xRJ45")).Shape.Spots);           // which side is not known
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = Draw(layout, palette, 1.4f, half.Ports[1]))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "coupler-" + side + (palette.Dark ? "-dark" : "") + ".png"));
#endif
        }

        [Fact]
        public void The_drive_8400_protec_has_X31_left_of_X32_and_says_what_is_not_known()
        {
            var device = new DevicePicture { Name = "Drive_1", Article = "E84DxxxxxxxxRxxxxx", Type = "E84DGYRN 8400 protec", Kind = DeviceKind.Drive };
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
            var layout = DeviceLayout.Of(device);
            AllInPlace(layout, device);
            Assert.True(layout.Ports.Single(p => p.port.Key == "1").box.Right <= layout.Ports.Single(p => p.port.Key == "2").box.X);
            Assert.Contains("Port 1 is taken to be X31", layout.Says);
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = Draw(layout, palette, 1.4f, device.Ports[0]))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "protec" + (palette.Dark ? "-dark" : "") + ".png"));
#endif
        }

        [Fact]
        public void The_drive_i950_has_its_two_sockets_above_each_other_and_says_that_port_1_is_not_known()
        {
            var device = new DevicePicture { Name = "Drive_1", Article = "IOFW91ARXX", Type = "i950", Kind = DeviceKind.Drive };
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
            var layout = DeviceLayout.Of(device);
            AllInPlace(layout, device);
            Assert.True(layout.Ports.Single(p => p.port.Key == "1").box.Bottom <= layout.Ports.Single(p => p.port.Key == "2").box.Y);
            Assert.Contains("which of them is port 1 is not known", layout.Says);
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
#if NETFRAMEWORK
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = Draw(layout, palette, 1.4f, device.Ports[0]))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "i950" + (palette.Dark ? "-dark" : "") + ".png"));
#endif
        }

        [Fact]
        public void Sockets_that_no_module_carries_are_on_the_front_and_a_drawing_without_a_place_for_them_is_not_used()
        {
            var device = Terminal(5);
            Assert.NotNull(DeviceLayout.Of(device).Shape.Spots);
            Link(device, null, 2);
            var layout = DeviceLayout.Of(device);
            Assert.Null(layout.Shape.Spots);
            AllInPlace(layout, device);
            Assert.All(layout.Ports, p => Assert.True(p.box.Inside(layout.Head)));
        }

#if NETFRAMEWORK
        [Theory]
        [MemberData(nameof(Devices))]
        public void Each_shape_is_drawn_in_both_themes_and_the_selected_port_stands_out(string kind, int ports, int modules)
        {
            var layout = DeviceLayout.Of(Device((DeviceKind)Enum.Parse(typeof(DeviceKind), kind), ports, modules, ports == 2 ? "A very long station name that does not fit on the device at all" : null));
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                foreach (var scale in new[] { 1f, 2f })
                {
                    using (var plain = Draw(layout, palette, scale, null))
                    using (var chosen = Draw(layout, palette, scale, layout.Ports.Select(p => p.port).LastOrDefault()))
                    {
                        // something is drawn in the head, and nothing in the outermost pixels: not cut off
                        Assert.NotEqual(palette.Window.ToArgb(), plain.GetPixel((int)((layout.Head.X + 4) * scale), (int)((layout.Head.Y + 4) * scale)).ToArgb());
                        for (var x = 0; x < plain.Width; x += 3) Assert.Equal(palette.Window.ToArgb(), plain.GetPixel(x, plain.Height - 1).ToArgb());
                        for (var y = 0; y < plain.Height; y += 3) Assert.Equal(palette.Window.ToArgb(), plain.GetPixel(plain.Width - 1, y).ToArgb());
                        if (ports == 0) continue;
                        var box = layout.Ports.Last().box;
                        int px = (int)((box.X + 5) * scale), py = (int)((box.Y + box.H / 2) * scale);
                        Assert.NotEqual(plain.GetPixel(px, py).ToArgb(), chosen.GetPixel(px, py).ToArgb());
                    }
                    // to look at them: set BRIDGE_TEST_PICTURES to a folder
                    var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                    if (string.IsNullOrEmpty(folder) || scale != 1f) continue;
                    using (var picture = Draw(layout, palette, scale, layout.Ports.Select(p => p.port).FirstOrDefault()))
                        picture.Save(System.IO.Path.Combine(folder, kind + "-" + ports + "-" + modules + (palette.Dark ? "-dark" : "") + ".png"));
                }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(5)]
        [InlineData(20)]
        public void A_drawn_article_is_painted_in_both_themes(int modules)
        {
            var layout = DeviceLayout.Of(Terminal(modules));
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                foreach (var scale in new[] { 1f, 2f })
                    using (var plain = Draw(layout, palette, scale, null))
                    using (var chosen = Draw(layout, palette, scale, layout.Ports[1].port))
                    {
                        for (var x = 0; x < plain.Width; x += 3) Assert.Equal(palette.Window.ToArgb(), plain.GetPixel(x, plain.Height - 1).ToArgb());
                        for (var y = 0; y < plain.Height; y += 3) Assert.Equal(palette.Window.ToArgb(), plain.GetPixel(plain.Width - 1, y).ToArgb());
                        var box = layout.Ports[1].box;
                        int px = (int)((box.X + 6) * scale), py = (int)((box.Y + box.H / 2) * scale);
                        Assert.NotEqual(plain.GetPixel(px, py).ToArgb(), chosen.GetPixel(px, py).ToArgb());
                        var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                        if (string.IsNullOrEmpty(folder) || scale != 2f) continue;
                        plain.Save(System.IO.Path.Combine(folder, "article-" + modules + (palette.Dark ? "-dark" : "") + ".png"));
                        chosen.Save(System.IO.Path.Combine(folder, "article-" + modules + (palette.Dark ? "-dark" : "") + "-selected.png"));
                    }
        }

        [Theory]
        [InlineData("6GT2 811-6CA10-0AA0", true)]
        [InlineData("6GT2 811-6CA10-1AA0", true)]
        [InlineData("6GT2 811-6AA10-0AA0", false)]
        public void The_reader_is_drawn_for_its_own_order_numbers_only(string article, bool drawn)
        {
            var device = new DevicePicture { Name = "Reader_1", Article = article };
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
            var layout = DeviceLayout.Of(device);
            Assert.Equal(drawn, layout.Shape.Spots != null);
            if (!drawn) return;
            Assert.True(layout.Ports[0].box.X < layout.Ports[1].box.X, "seen from the front P1 is left of P2 (System Manual, page 187)");
            Assert.All(layout.Ports, p => Assert.True(p.box.Inside(layout.Head)));
            Assert.All(layout.Shape.Marks.Where(m => m.Kind == MarkKind.Round), m => Assert.All(layout.Ports, p => Assert.False(p.box.Overlaps(layout.OnFront(m.Box)))));
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var plain = Draw(layout, palette, 2f, null))
                using (var chosen = Draw(layout, palette, 2f, device.Ports[1]))
                {
                    var box = layout.Ports[1].box;
                    int px = (int)((box.X + 6) * 2), py = (int)((box.Y + box.H / 2) * 2);
                    Assert.NotEqual(plain.GetPixel(px, py).ToArgb(), chosen.GetPixel(px, py).ToArgb());
                    var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "rf685r" + (palette.Dark ? "-dark" : "") + ".png"));
                }
        }

        [Theory]
        [InlineData("123011", "R")]
        [InlineData("123012", "L")]
        [InlineData("123759", "")]
        public void On_the_door_safety_system_PN2_is_left_of_PN1(string article, string side)
        {
            var device = new DevicePicture { Name = "Door_1", Article = article };
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1", Partner = "Switch_1, P3" });
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2" });
            var layout = DeviceLayout.Of(device);
            Assert.EndsWith(side == "" ? "MGB-B-A1W2A2-PN" : "PNC-" + side, layout.Shape.Words);
            var one = layout.Ports.Single(p => p.port.Label == "P1").box;
            var two = layout.Ports.Single(p => p.port.Label == "P2").box;
            Assert.True(two.X < one.X, "X3 (PN2) is left of X4 (PN1): Operating Instructions, page 20");
            Assert.All(layout.Shape.Marks, m => Assert.True(m.Kind == MarkKind.Label || m.Kind == MarkKind.Line || layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " covers a port"));
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            if (!string.IsNullOrEmpty(folder) && side == "")
                foreach (var one1 in new[] { MasterTerminal("X1", "X2"), MasterTerminal("X2") })
                    using (var master = Draw(DeviceLayout.Of(one1), TiaMcpBridge.App.Theme.Light, 1.5f, one1.Ports.Last())) master.Save(System.IO.Path.Combine(folder, "ctel-" + one1.Ports.Count(p => p.Spot != null) + ".png"));
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = Draw(layout, palette, 2f, device.Ports[1]))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "mgb-" + side + (palette.Dark ? "-dark" : "") + ".png"));
        }

        [Theory]
        [InlineData("6GK5 204-0BA00-2AF2", 4, "SCALANCE XF204")]
        [InlineData("6GK5 204-0BA00-2AF2", 3, null)]
        [InlineData("6GK5 204-2BC00-2AF2", 4, null)]
        [InlineData("6GF3 5**-*****", 1, "optical reader MV500")]
        [InlineData("6GF3 440-1CD10", 1, null)]
        public void The_flat_switch_and_the_code_reader_are_drawn_for_their_own_numbers(string article, int ports, string? words)
        {
            var device = new DevicePicture { Name = "Device_1", Article = article };
            for (var i = ports; i > 0; i--) device.Ports.Add(new PortPicture { Key = i.ToString(), Label = "P" + i + "R", Partner = i == 1 ? "Switch_1, P3" : null, Off = i == 3 });
            var layout = DeviceLayout.Of(device);
            Assert.Equal(words != null, layout.Shape.Spots != null);
            if (words == null) return;
            Assert.Equal(words, layout.Shape.Words);
            Assert.Equal(Enumerable.Range(1, ports).Select(i => "P" + i + "R"), layout.Ports.OrderBy(p => p.box.X).Select(p => p.port.Label));
            Assert.All(layout.Shape.Marks, m => Assert.True(m.Kind == MarkKind.Line || layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var chosen = Draw(layout, palette, 2f, ports > 1 ? device.Ports.Single(p => p.Label == "P2R") : null))
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "drawn-" + words.Split(' ').Last() + (palette.Dark ? "-dark" : "") + ".png"));
        }

        [Theory]
        [InlineData("6GK5 216-0BA00-2AC2", 16, "SCALANCE XC216")]
        [InlineData("6GK5 224-0BA00-2AC2", 24, "SCALANCE XC224")]
        [InlineData("6GK5 216-4BS00-2AC2", 16, null)]
        public void The_XC_switches_count_their_ports_from_the_top_in_columns_of_eight(string article, int ports, string? words)
        {
            var device = new DevicePicture { Name = "Switch_1", Article = article };
            for (var i = 1; i <= ports; i++) device.Ports.Add(new PortPicture { Key = i.ToString(), Label = "P" + i + "R", Partner = i % 3 == 1 ? "Station_" + i + ", P1" : null, Off = i % 7 == 0, Check = i == 10 });
            var layout = DeviceLayout.Of(device);
            Assert.Equal(words, layout.Shape.Spots == null ? null : layout.Shape.Words);
            if (words == null) return;
            Assert.Equal(ports, layout.Ports.Count);
            Assert.Equal(device.Ports.Select(p => p.Label), layout.Ports.OrderBy(p => p.box.X).ThenBy(p => p.box.Y).Select(p => p.port.Label));
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
            Save(layout, words, device.Ports[1]);
        }

        [Fact]
        public void A_combo_port_is_drawn_where_the_project_has_it_as_RJ45_socket_or_as_SFP()
        {
            DevicePicture Switch(params int[] sfp)
            {
                var device = new DevicePicture { Name = "Switch_1", Article = "6GK5 416-4GS00-2AM2" };
                for (var i = 16; i >= 1; i--)
                    device.Ports.Add(new PortPicture { Key = i.ToString(), Label = "P" + i + "R", Title = "X1, P" + i + "R (" + (sfp.Contains(i) ? "SFP992-1LD_" : "RJ45 1000mbit_1-") + i + ")", Partner = i == 1 || i == 12 ? "Switch_2, P1" : null });
                return device;
            }
            var layout = DeviceLayout.Of(Switch(1, 2));
            Assert.Equal("SCALANCE XM416-4C", layout.Shape.Words);
            Assert.Equal(16, layout.Ports.Select(p => p.port).Distinct().Count());
            Assert.Equal(16, layout.Ports.Count);
            float Y(string label) => layout.Ports.Single(p => p.port.Label == label).box.Y;
            Assert.True(Y("P1R") > Y("P4R"), "P1 is an SFP, below; P4 is the RJ45 socket at the top");
            Assert.True(Y("P1R") < Y("P2R"));
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Shape.Spots.All(s => !s.Box.Overlaps(m.Box)), m.Kind + " " + m.Text + " covers a port"));
            for (var i = 0; i < 16; i++)
                for (var k = i + 1; k < 16; k++) Assert.False(layout.Ports[i].box.Overlaps(layout.Ports[k].box));
            Save(layout, "XM416", layout.Ports.Single(p => p.port.Label == "P2R").port);

            var all = DeviceLayout.Of(Switch());
            Assert.True(all.Ports.Single(p => p.port.Label == "P1R").box.Y < all.Ports.Single(p => p.port.Label == "P5R").box.Y);
            var twice = Switch(1, 2);
            twice.Ports[0].Label = "P1R";                                                                    // two ports of one name, P16 missing
            Assert.Null(DeviceLayout.Of(twice).Shape.Spots);
        }

        [Fact]
        public void The_gateway_has_LAN1_above_LAN2()
        {
            var device = new DevicePicture { Name = "Gateway_1", Article = "9233.920" };
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
            var layout = DeviceLayout.Of(device);
            Assert.Equal("gateway EU5C-SWD-PROFINET", layout.Shape.Words);
            Assert.True(layout.Ports.Single(p => p.port.Label == "P1R").box.Y < layout.Ports.Single(p => p.port.Label == "P2R").box.Y, "User Manual, page 27");
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
            Save(layout, "EU5C", device.Ports[0]);
        }

        [Fact]
        public void The_SmartWire_module_has_its_inputs_one_by_one_and_its_outputs_as_a_whole()
        {
            const string gsd = "GSD:GSDML-V2.25-HILSCHER-EU5C-SWD-20200103.XML/M/";
            var front = ModuleFront.For(gsd + "mod_eu5e_swd_4d4d_r");
            Assert.Null(ModuleFront.For(gsd + "mod_eu5e_swd_4d4d"));                                        // not looked up
            var ranges = new List<(char area, int start, int bytes)> { ('I', 700, 2), ('Q', 700, 1) };
            Assert.Equal(new[] { "%I701.0", "%I701.1", "%I701.2", "%I701.3" }, front.Spots.Select(s => front.AddressOf(s, s.Pins[0].bit, ranges)));
            var device = new DevicePicture { Name = "Gateway_1", Article = "9233.920", Kind = DeviceKind.IoStation };
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
            var module = new ModulePicture { Slot = "1", Name = "EU5E-SWD-4D4D-R_1", Front = front, HasIo = true };
            device.Modules.Add(module);
            foreach (var spot in front.Spots) device.Ports.Add(new PortPicture { Key = "Socket 1 " + spot.Printed, Label = spot.Printed, Title = "slot 1", On = module, Spot = spot, Channels = new List<ChannelPicture>() });
            device.Ports.Add(new PortPicture { Key = "Module 1", Label = "I/Q", Title = "slot 1", On = module, IsModule = true, Channels = new List<ChannelPicture>() });
            var layout = DeviceLayout.Of(device);
            AllInPlace(layout, device);
            Assert.True(layout.ShowsFront(module));
            var (_, box) = layout.Modules.Single();
            foreach (var (_, press) in layout.Ports.Where(p => p.port.On == module))
                Assert.All(front.Marks, m => Assert.False(press.Overlaps(DeviceLayout.OnFront(front, box, m.Box)), m.Kind + " " + m.Text));
            Save(layout, "EU5E", device.Ports[3]);
        }

        [Fact]
        public void The_NT_100_is_known_by_its_type_because_it_has_no_order_number()
        {
            var device = new DevicePicture { Name = "Gateway_1", Type = "NT 100-RE/PNS" };
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1", Partner = "Switch_1, P3" });
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2" });
            var layout = DeviceLayout.Of(device);
            Assert.Equal("gateway netTAP NT 100-RE", layout.Shape.Words);
            Assert.Contains("NT 100-RE/PNS", layout.Shape.Says);
            Assert.True(layout.Ports.Single(p => p.port.Label == "P1").box.Y < layout.Ports.Single(p => p.port.Label == "P2").box.Y);
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
            Save(layout, "NT100", device.Ports[0]);
            device.Type = "NT 100-RE/PNM";
            Assert.Null(DeviceLayout.Of(device).Shape.Spots);
            Assert.Null(DeviceLayout.Of(new DevicePicture { Name = "Other_1" }).Shape.Spots);
        }

        [Fact]
        public void The_key_panel_is_drawn_from_behind_with_P2_left_of_P1()
        {
            var device = new DevicePicture { Name = "Panel_1", Article = "6AV3 688-3EH47-0AX0" };
            device.Ports.Add(new PortPicture { Key = "1", Label = "P1R", Partner = "Switch_1, P3" });
            device.Ports.Add(new PortPicture { Key = "2", Label = "P2R" });
            var layout = DeviceLayout.Of(device);
            Assert.Equal("key panel KP32F", layout.Shape.Words);
            Assert.True(layout.Ports.Single(p => p.port.Label == "P2R").box.X < layout.Ports.Single(p => p.port.Label == "P1R").box.X, "Operating Instructions, page 67");
            Assert.All(layout.Shape.Marks, m => Assert.True(layout.Ports.All(p => !p.box.Overlaps(layout.OnFront(m.Box))), m.Kind + " " + m.Text + " covers a port"));
            Save(layout, "KP32F", device.Ports[1]);
        }

        static void Save(DeviceLayout layout, string name, PortPicture chosen)
        {
            var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var picture = Draw(layout, palette, 2f, chosen))
                    if (!string.IsNullOrEmpty(folder)) picture.Save(System.IO.Path.Combine(folder, "drawn-" + name.Split(' ').Last() + (palette.Dark ? "-dark" : "") + ".png"));
        }

        [Theory]
        [InlineData("rail")]
        [InlineData("block")]
        [InlineData("long")]
        public void IO_Link_sockets_are_painted_on_the_device_and_stand_out_when_chosen(string which)
        {
            var layout = DeviceLayout.Of(which == "rail" ? LinkTerminal() : which == "block" ? Block("55510") : LongStation());
            var link = layout.Ports.First(p => p.port.IoLink);
            foreach (var palette in new[] { TiaMcpBridge.App.Theme.Light, TiaMcpBridge.App.Theme.Dark })
                using (var plain = Draw(layout, palette, 2f, null))
                using (var chosen = Draw(layout, palette, 2f, link.port))
                {
                    int px = (int)((link.box.X + 6) * 2), py = (int)((link.box.Y + link.box.H / 2) * 2);
                    Assert.NotEqual(plain.GetPixel(px, py).ToArgb(), chosen.GetPixel(px, py).ToArgb());
                    for (var x = 0; x < plain.Width; x += 3) Assert.Equal(palette.Window.ToArgb(), plain.GetPixel(x, plain.Height - 1).ToArgb());
                    var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                    if (!string.IsNullOrEmpty(folder)) chosen.Save(System.IO.Path.Combine(folder, "io-link-" + which + (palette.Dark ? "-dark" : "") + ".png"));
                }
        }

        internal static System.Drawing.Bitmap Draw(DeviceLayout layout, TiaMcpBridge.App.Palette palette, float scale, PortPicture? selected)
        {
            var bitmap = new System.Drawing.Bitmap((int)Math.Ceiling(layout.Width * scale), (int)Math.Ceiling(layout.Height * scale));
            using (var g = System.Drawing.Graphics.FromImage(bitmap))
            {
                g.Clear(palette.Window);
                DevicePainter.Paint(g, layout, palette, scale, selected, focused: true);
            }
            return bitmap;
        }
#endif
    }
}
