#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using TiaMcpBridge.App;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The app's Ports tab (backlog item 29) on made-up devices: picking, reading one at a time, the keyboard, following the cable, stopping, and a project that is closed meanwhile.</summary>
    public class PortsViewTests
    {
        /// <summary>The devices of the sketch the owner agreed to, and what the worker of the app does: one answer at a time, when the test says so.</summary>
        sealed class Plant
        {
            public readonly List<DevicePicture> Devices = new List<DevicePicture>();
            public readonly Queue<Action> Waiting = new Queue<Action>();
            public readonly List<int> Asked = new List<int>();
            public string? Broken;
            public int Again;
            public readonly List<string> Proposed = new List<string>();
            public readonly List<string> Reviewed = new List<string>();
            public bool CanChange = true, Lists;
            public readonly List<string> Listed = new List<string>();

            public Plant()
            {
                Add("PLC_1", DeviceKind.Controller, 2, 4);
                Add("Switch_1", DeviceKind.Switch, 8, 0);
                Add("IO_1", DeviceKind.IoStation, 2, 12);
                Add("Robot_1", DeviceKind.Other, 1, 0);
                Add("Drive_1", DeviceKind.Drive, 2, 0);
                Add("Panel_1", DeviceKind.Other, 0, 0);
                Link("PLC_1", 1, "Switch_1", 1); Link("Switch_1", 2, "IO_1", 1); Link("Switch_1", 3, "Robot_1", 1); Link("Switch_1", 4, "Drive_1", 1);
                var off = Port("Switch_1", 4);
                off.Off = off.Check = true;
                off.Checks.Add("This port is off, but has a partner in the topology: Drive_1, P1 (Port_1).");
            }

            void Add(string name, DeviceKind kind, int ports, int modules)
            {
                var device = DeviceShapesTests.Device(kind, 0, modules, name);
                for (var i = 1; i <= ports; i++)
                {
                    var port = new PortPicture { Key = name + "/Interface/Port_" + i, Label = "P" + i, Title = "X1, P" + i + " (Port_" + i + ")" };
                    port.Settings.AddRange(new[] { ("Port", i == 4 ? "Off" : "On"), ("Speed and duplex", "Automatic"), ("Autonegotiation", "On"), ("Port monitoring", "Off"), ("Topology discovery", "Continues"), ("Cable length", "not available") });
                    port.Address = "X1 P" + i + " (Port_" + i + ")";
                    port.PartnerCanChange = true;
                    port.Choices["Port"] = new PortChoice { Setting = "on", To = { i == 4 ? ("On", "true") : ("Off", "false") } };
                    port.Choices["Speed and duplex"] = new PortChoice { Setting = "speed", To = { ("100 Mbit/s full duplex", "100 Mbit/s full duplex"), ("10 Mbit/s half duplex", "10 Mbit/s half duplex") } };
                    device.Ports.Add(port);
                }
                Devices.Add(device);
            }

            public PortPicture Port(string device, int number) => Devices.First(d => d.Name == device).Ports[number - 1];

            void Link(string a, int pa, string b, int pb)
            {
                Port(a, pa).Partner = b + ", P" + pb + " (Port_" + pb + ")"; Port(a, pa).PartnerKey = Port(b, pb).Key; Port(a, pa).PartnerDevice = b;
                Port(b, pb).Partner = a + ", P" + pa + " (Port_" + pa + ")"; Port(b, pb).PartnerKey = Port(a, pa).Key; Port(b, pb).PartnerDevice = a;
            }

            public PortsView View() => new PortsView("Plant", Devices.Select(d => d.Name).ToList(), (index, done, failed) =>
            {
                Asked.Add(index);
                Waiting.Enqueue(() => { if (Broken == null) done(Devices[index]); else failed(Broken); });
            }, () => Again++, CanChange ? (station, port, setting, value) => Proposed.Add(station + " | " + port + " | " + setting + " | " + value) : (Action<string, string, string, string>?)null, id => Reviewed.Add(id), Lists ? (device, ioLink, from) => Listed.Add(Devices[device].Name + " | " + (ioLink ?? "-") + " | " + from) : (Action<int, string, string>?)null,
                (device, done, failed) => TagsAsked.Enqueue(() => { if (Broken == null) done(Tags); else failed(Broken); }), (device, button) => ListsWanted.Add(device),
                (done, failed) => MapsAsked.Enqueue(() => { if (Broken == null) done(Network()); else failed(Broken); }));

            public readonly Queue<Action> MapsAsked = new Queue<Action>();
            public string? Missed;
            NetworkMap Network() => new NetworkMap(Devices.Select(d => new MapDevice { Name = d.Name, Kind = d.Kind, Systems = { "Line_IO" },
                Ports = d.Ports.Where(p => !p.IsSocket && !p.IoLink && (Missed == null || d.Name != Missed && p.PartnerDevice != Missed)).Select(p => { var port = new MapPort { Key = p.Key, Label = p.Label }; if (p.PartnerKey != null) port.Partners.Add(p.PartnerKey); return port; }).ToList() }).ToList());

            public readonly List<string> ListsWanted = new List<string>();

            public readonly Queue<Action> TagsAsked = new Queue<Action>();
            public readonly Dictionary<string, List<ChannelTag>> Tags = new Dictionary<string, List<ChannelTag>>
            {
                ["%I100.0"] = new List<ChannelTag> { new ChannelTag { Name = "Door_Closed", Address = "%I100.0", Comment = "Front door is closed" }, new ChannelTag { Name = "Doors", Address = "%IW100" } },
                ["%I100.1"] = new List<ChannelTag>(),
            };

            public void Answer(int count = 100) { while (count-- > 0 && Waiting.Count > 0) { Assert.Single(Waiting); Waiting.Dequeue()(); } }
        }

        static void OnUi(Action<Form, PortsView, Plant> body, float scaling = 1f, bool canChange = true, bool dark = false, bool lists = false)
        {
            Exception? failed = null;
            var ui = new Thread(() =>
            {
                try
                {
                    TiaMcpBridge.App.Theme.ScaleForTest = scaling;
                    TiaMcpBridge.App.Theme.PaletteForTest = dark ? TiaMcpBridge.App.Theme.Dark : TiaMcpBridge.App.Theme.Light;
                    var plant = new Plant { CanChange = canChange, Lists = lists };
                    using (var form = new Form { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false, Font = TiaMcpBridge.App.Theme.Font(9f), ClientSize = new Size((int)(1240 * scaling), (int)(620 * scaling)) })
                    {
                        var view = plant.View();
                        view.Dock = DockStyle.Fill;
                        TiaMcpBridge.App.Theme.ScaleToScreen(view);
                        // as high as asked for on any screen: Windows Forms keeps a window within the screen, and at 200 % the test failed on a small one (2026-12-29)
                        var room = new Panel { Dock = DockStyle.Top, Height = (int)(620 * scaling) };
                        form.Controls.Add(room);
                        room.Controls.Add(view);
                        TiaMcpBridge.App.Theme.Apply(view);
                        form.Show();
                        Application.DoEvents();
                        body(form, view, plant);
                    }
                }
                catch (Exception e) { failed = e; }
            });
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
        }

        static void Call(Control c, string method, object argument) =>
            c.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(c, new[] { argument });

        static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x)));

        [Fact]
        public void The_IO_list_is_asked_for_with_the_chosen_device()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(1, null);
                Assert.True(view.IoList.Enabled);
                Call(view.IoList, "OnClick", EventArgs.Empty);
                Assert.Equal(new[] { plant.Devices[1].Name }, plant.ListsWanted);
            });
        }

        [Fact]
        public void The_picked_device_is_read_first_and_the_rest_one_at_a_time()
        {
            OnUi((form, view, plant) =>
            {
                Assert.Contains("0 of 6 devices read, reading the rest.", view.Head);
                Assert.Equal("Reading PLC_1...", view.Canvas.AccessibleName);
                Assert.Equal("", view.Shape);
                view.Pick(4, null);                                     // while the first is still being read
                Assert.Single(plant.Waiting);
                plant.Answer(2);
                Assert.Equal(new[] { 0, 4, 1 }, plant.Asked);
                Assert.Contains("Drive_1, X1, P1 (Port_1)", view.Card.Texts);
                Assert.StartsWith("General shape: ", view.Shape);             // never passes for the real front
                Assert.EndsWith(view.Shape, view.Canvas.AccessibleName);
                plant.Answer();
                Assert.Equal(new[] { 0, 4, 1, 2, 3, 5 }, plant.Asked);
                Assert.StartsWith("6 devices, 1 port to check.", view.Head);
                Assert.Equal(new[] { "", "1 to check", "", "", "", "" }, view.Devices.Items.Cast<ListViewItem>().Select(i => i.SubItems[1].Text));
                Assert.False(view.Stop.Enabled);
            });
        }

        [Theory]
        [InlineData(1f, false, 1240, "map-tab.png")]
        [InlineData(1.5f, true, 1240, "map-tab-dark-150.png")]
        [InlineData(1f, false, 800, "map-tab-narrow.png")]
        public void The_map_opens_a_device_finds_one_and_works_with_the_keyboard(float scaling, bool dark, int width, string file)
        {
            OnUi((form, view, plant) =>
            {
                form.Width = (int)(width * scaling);
                Call(view.MapButton, "OnClick", EventArgs.Empty);
                Assert.True(view.MapOpen);
                Assert.Equal("One device", view.MapButton.Text);
                Assert.Equal("Reading the devices and their cables...", view.Map.Canvas.AccessibleName);
                plant.MapsAsked.Dequeue()();
                Assert.Equal("PLC_1, controller: P1 to Switch_1 P1.", view.Map.Canvas.Map.InWords(0));
                Assert.All(view.Map.Canvas.Map.Cables, c => Assert.Null(c.Check));                    // the ports are not read yet
                plant.Answer();
                Assert.Equal("Drive_1", view.Map.Canvas.Map.Devices[Assert.Single(view.Map.Canvas.Map.Cables, c => c.Check != null).To].Name);

                Key(view.Map.Canvas, Keys.Home);
                Assert.Equal(0, view.Map.Canvas.Selected);
                Key(view.Map.Canvas, Keys.Right);
                Assert.Equal(1, view.Map.Canvas.Selected);
                Assert.StartsWith("Switch_1, switch: P1 to PLC_1 P1, ", view.Map.Says);
                Assert.Contains("If it fails, 3 devices have no way to the controller: IO_1, Robot_1, Drive_1.", view.Map.Says);
                Assert.Equal(view.Map.Says, view.Map.Canvas.AccessibleName);
                Application.DoEvents();
                using (var picture = new Bitmap(view.Width, view.Height))
                {
                    view.DrawToBitmap(picture, new Rectangle(Point.Empty, view.Size));
                    var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                    if (!string.IsNullOrEmpty(folder)) picture.Save(System.IO.Path.Combine(folder, file));
                }
                Assert.Equal(6, view.Map.Canvas.AccessibilityObject.GetChildCount());
                Assert.All(new Control[] { view.Map.Search, view.Map.Smaller, view.Map.Bigger, view.Map.Whole }, c => Assert.True(c.Parent!.ClientRectangle.Contains(c.Bounds), c.Name + " " + c.Bounds + " in " + c.Parent.ClientRectangle));

                view.Map.Search.Box.Text = "_1";
                Assert.Equal(6, view.Map.Canvas.Found.Count);
                view.Map.Search.Box.Text = "rob";
                Assert.Equal("Robot_1", view.Map.Canvas.Map.Devices[view.Map.Canvas.Selected].Name);
                var zoom = view.Map.Canvas.Zoom;
                Call(view.Map.Bigger, "OnClick", EventArgs.Empty);
                Assert.True(view.Map.Canvas.Zoom > zoom);
                Call(view.Map.Whole, "OnClick", EventArgs.Empty);
                Assert.Equal(zoom, view.Map.Canvas.Zoom, 3);

                Key(view.Map.Canvas, Keys.Enter);
                Assert.False(view.MapOpen);
                Assert.Equal("Robot_1", view.Devices.SelectedItems[0].Text);
                Call(view.MapButton, "OnClick", EventArgs.Empty);
                Assert.Empty(plant.MapsAsked);                                                        // it is kept
                var at = view.Map.Canvas.Place(4);
                Call(view.Map.Canvas, "OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, at.X + 5, at.Y + 5, 0));
                Assert.StartsWith("Drive_1, drive: ", view.Map.Says);
                Assert.Contains("Worth a look: This port is off", view.Map.Says);
                view.ReadAgain(new[] { "Switch_1" });                                                 // a cable was changed
                Assert.Single(plant.MapsAsked);
                view.ReadAgain(new[] { "Switch_1" });                                                 // and again, meanwhile
                plant.MapsAsked.Dequeue()();
                Assert.Null(view.Map.Canvas.Map);
                plant.Broken = "TIA Portal is gone.";
                Assert.Single(plant.MapsAsked).Invoke();
                Assert.Equal("The network could not be read: TIA Portal is gone.", view.Map.Canvas.AccessibleName);
            }, scaling, dark: dark);
        }

        [Fact]
        public void A_cable_the_quick_reading_did_not_reach_comes_with_the_devices()
        {
            OnUi((form, view, plant) =>
            {
                plant.Missed = "Drive_1";
                Call(view.MapButton, "OnClick", EventArgs.Empty);
                plant.MapsAsked.Dequeue()();
                var before = view.Map.Canvas.Map;
                Assert.Contains(4, before.Alone);
                Key(view.Map.Canvas, Keys.Home);
                Key(view.Map.Canvas, Keys.Right);
                plant.Answer();
                var after = view.Map.Canvas.Map;
                Assert.Equal(before.Cables.Count + 1, after.Cables.Count);
                Assert.DoesNotContain(4, after.Alone);
                Assert.Equal("Switch_1", after.Devices[view.Map.Canvas.Selected].Name);                   // what was chosen stays
                Assert.NotNull(Assert.Single(after.Cables, c => c.To == 4).Check);
            });
        }

        static void Key(Control c, Keys key) => Call(c, "OnKeyDown", new KeyEventArgs(key));
        static void Press(PortsView view, string part) => Call(view.Card.Part(part)!, "OnClick", EventArgs.Empty);
        static void Click(PortsView view, PortPicture port) { var at = view.Canvas.Middle(port); Call(view.Canvas, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0)); }
        static List<PortWaiting> Waits(string id, string station, int port, string setting, string value) => new List<PortWaiting> { new PortWaiting { Id = id, Station = station, Port = "X1 P" + port + " (Port_" + port + ")", Setting = setting, Value = value } };

        [Fact]
        public void The_card_says_what_matters_and_keeps_the_rest_behind_more_settings()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(1, null);
                Assert.Equal(new[] { "P4", "Off", "Switch_1, X1, P4 (Port_4)", "Check: This port is off, but has a partner in the topology: Drive_1, P1 (Port_1).", "Connected to: Drive_1, P1 (Port_1)", "Remove",
                                     "Port: Off", "Port", "Speed and duplex: Automatic", "Speed and duplex", "Off", "Port monitoring", "2 more settings" }.OrderBy(t => t), view.Card.Texts.Select(t => t == "Automatic" ? "Speed and duplex: Automatic" : t).OrderBy(t => t));
                var small = view.Card.Height;
                Press(view, "More");
                Assert.True(view.Card.Height > small);
                Assert.Contains("Topology discovery", view.Card.Texts);
                Assert.Contains("1 setting is not available on this port: Cable length.", view.Card.Texts);
                Click(view, plant.Port("Switch_1", 5));
                Assert.Contains("Free", view.Card.Texts);
                Assert.Contains("Connected to: Nothing in the topology", view.Card.Texts);
                Assert.Contains("Topology discovery", view.Card.Texts);                             // stays open from port to port
                Assert.DoesNotContain(view.Card.Texts, t => t.StartsWith("Check: "));
                Assert.False(view.Card.Part("Connected to")!.Enabled);
                Click(view, plant.Port("Switch_1", 1));
                Assert.Contains("Connected", view.Card.Texts);
            });
        }

        [Fact]
        public void An_IO_Link_port_shows_what_it_is_set_to_and_its_addresses_first()
        {
            OnUi((form, view, plant) =>
            {
                var link = new PortPicture { Key = "IO-Link 3 P1", Label = "IO-Link 3 P1", Title = "IO-Link 3 P1 (Master)", Master = "Master, slot 3", SetTo = "IO-Link, 8 bytes" };
                link.Settings.AddRange(new[] { ("Master", "Master, slot 3"), ("Set to", "IO-Link, 8 bytes"), ("Addresses", "%I20…27, %Q20…27"), ("Fail-safe", "not available") });
                plant.Devices[2].Ports.Add(link);
                plant.Answer();
                view.Pick(2, link.Key);
                Assert.Same(link, view.Canvas.Selected);
                foreach (var text in new[] { "IO-Link port", "Set to", "IO-Link, 8 bytes", "Addresses", "%I20…27, %Q20…27", "1 more setting" }) Assert.Contains(text, view.Card.Texts);
                Assert.DoesNotContain("Master, slot 3", view.Card.Texts);
                Assert.Null(view.Card.Part("Connected to"));
            });
        }

        [Fact]
        public void A_switch_only_proposes_is_marked_while_it_waits_and_falls_back_when_the_change_is_gone()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(0, null);
                CardSwitch Port() => (CardSwitch)view.Card.Part("Port")!;
                Key(Port(), Keys.Space);
                Assert.Equal(new[] { "PLC_1 | X1 P1 (Port_1) | on | false" }, plant.Proposed);
                Assert.True(Port().On && !Port().Waiting);                                          // still what is in TIA Portal; a refused change leaves nothing behind
                view.ShowWaiting(Waits("7", "PLC_1", 1, "on", "false"));
                Assert.True(!Port().On && Port().Waiting);
                Assert.Equal("Port: Off, waits for review", Port().AccessibleName);
                Assert.Contains("Waits for review: On → Off", view.Card.Texts);
                Press(view, "Port");                                                                // no second change behind the first
                Assert.Single(plant.Proposed);
                Assert.Equal(new[] { "7" }, plant.Reviewed);
                Key(view.Canvas, Keys.Right);
                Assert.False(Port().Waiting);                                                       // another port
                Key(view.Canvas, Keys.Left);
                Assert.True(Port().Waiting);
                view.ShowWaiting(new List<PortWaiting>());                                          // discarded
                Assert.True(Port().On && !Port().Waiting);
                Assert.DoesNotContain(view.Card.Texts, t => t.StartsWith("Waits"));

                using (var menu = view.Menu("Speed and duplex"))
                {
                    Assert.Equal(new[] { "100 Mbit/s full duplex", "10 Mbit/s half duplex" }, menu.Items.Cast<ToolStripItem>().Select(i => i.Text));
                    menu.Items[0].PerformClick();
                }
                Assert.Equal("PLC_1 | X1 P1 (Port_1) | speed | 100 Mbit/s full duplex", plant.Proposed.Last());
                view.ShowWaiting(Waits("8", "PLC_1", 1, "speed", "100 Mbit/s full duplex"));
                Assert.Contains("Waits for review: Automatic → 100 Mbit/s full duplex", view.Card.Texts);
                view.ShowWaiting(Waits("9", "PLC_1", 1, "partner", "(none)"));
                Assert.Contains("Waits for review: Switch_1, P1 (Port_1) → Nothing", view.Card.Texts);
                Press(view, "Partner");
                Assert.Equal(new[] { "7", "9" }, plant.Reviewed);
            });
        }

        [Fact]
        public void In_read_only_mode_everything_is_plain_text()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(0, null);
                Press(view, "More");
                Assert.Empty(view.Card.Controls.OfType<CardSwitch>());
                Assert.Null(view.Card.Part("Partner"));
                Assert.Null(view.Card.Part("Speed and duplex"));
                foreach (var text in new[] { "On", "Automatic", "Continues" }) Assert.Contains(text, view.Card.Texts);
                view.GoToPartner();                                                                 // reading goes on as before
                Assert.Same(plant.Port("Switch_1", 1), view.Canvas.Selected);
            }, canChange: false);
        }

        [Fact]
        public void A_partner_is_taken_off_or_chosen_among_the_free_ports()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer(1);
                Press(view, "Partner");
                Assert.Equal(new[] { "PLC_1 | X1 P1 (Port_1) | partner | (none)" }, plant.Proposed);
                Key(view.Canvas, Keys.Right);
                Assert.Same(plant.Port("PLC_1", 2), view.Canvas.Selected);
                using (var menu = view.Menu("Connected to")) Assert.Equal("Devices that are not read yet are missing here", Assert.Single(menu.Items.Cast<ToolStripItem>()).Text);
                plant.Answer();
                plant.Port("Switch_1", 5).PartnerCanChange = false;
                using (var menu = view.Menu("Connected to"))
                {
                    Assert.Equal(new[] { "Switch_1", "IO_1", "Drive_1" }, menu.Items.Cast<ToolStripItem>().Select(i => i.Text));
                    Assert.Equal(new[] { "P6", "P7", "P8" }, ((ToolStripMenuItem)menu.Items[0]).DropDownItems.Cast<ToolStripItem>().Select(i => i.Text));
                    ((ToolStripMenuItem)menu.Items[1]).DropDownItems[0].PerformClick();
                }
                Assert.Equal("PLC_1 | X1 P2 (Port_2) | partner | IO_1, X1 P2 (Port_2)", plant.Proposed.Last());
            });
        }

        [Fact]
        public void The_card_closes_with_its_button_Esc_Enter_or_the_same_port_and_the_drawing_gets_the_room()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(1, null);
                Application.DoEvents();
                var narrow = view.Canvas.Width;
                void Closed()
                {
                    Application.DoEvents();
                    Assert.False(view.CardOpen);
                    Assert.True(view.Canvas.Width >= narrow + PortCard.Wide);
                }
                Click(view, plant.Port("Switch_1", 4));                                             // it was picked already
                Closed();
                Key(view.Canvas, Keys.Up);
                Closed();                                                                           // the arrows only move
                var port = view.Canvas.Selected;
                Key(view.Canvas, Keys.Enter);
                Assert.True(view.CardOpen);
                Assert.Contains("Switch_1, " + port!.Title, view.Card.Texts);
                Key(view.Canvas, Keys.Enter);
                Closed();
                Click(view, plant.Port("Switch_1", 2));
                Assert.True(view.CardOpen);
                Press(view, "Close");
                Closed();
                view.Pick(0, null);
                Closed();                                                                           // stays closed on the next device
                view.Pick(1, plant.Port("Switch_1", 2).Key);
                Key(view.Canvas, Keys.Space);
                Assert.True(view.CardOpen);
                var esc = Message.Create(view.Handle, 0x100, (IntPtr)Keys.Escape, IntPtr.Zero);
                Assert.True((bool)typeof(PortsView).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(view, new object[] { esc, Keys.Escape })!);
                Closed();
                Assert.False((bool)typeof(PortsView).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(view, new object[] { esc, Keys.Escape })!);
            });
        }

        [Fact]
        public void The_arrow_keys_reach_every_port_of_every_device()
        {
            OnUi((form, view, plant) =>
            {
                for (var i = 1; i <= 3; i++) plant.Devices[2].Ports.Add(new PortPicture { Key = "L" + i, Label = "IO-Link 3 P" + i, Title = "IO-Link 3 P" + i, Master = "M, slot 3", SetTo = "IO-Link" });
                var big = new Plant().Devices[1];
                while (big.Ports.Count < 24) big.Ports.Add(new PortPicture { Key = "P" + (big.Ports.Count + 1), Label = "P" + (big.Ports.Count + 1), Title = "P" + (big.Ports.Count + 1) });
                foreach (var device in plant.Devices.Concat(new[] { big }).Where(d => d.Ports.Count > 0))
                {
                    var layout = DeviceLayout.Of(device);
                    var reached = new List<PortPicture> { device.Ports[0] };
                    for (var i = 0; i < reached.Count; i++)
                        foreach (var (x, y) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                            if (layout.Next(reached[i], x, y) is PortPicture next && !reached.Contains(next)) reached.Add(next);
                    Assert.Equal(device.Ports.Count, reached.Count);
                }
                plant.Answer();
                view.Pick(1, null);
                Key(view.Canvas, Keys.Home);
                Assert.Same(plant.Port("Switch_1", 1), view.Canvas.Selected);
                Assert.Contains("Port P1, connected to PLC_1", view.Canvas.AccessibleName);
                Key(view.Canvas, Keys.End);
                Assert.Same(plant.Port("Switch_1", 8), view.Canvas.Selected);
            });
        }

        [Fact]
        public void After_a_change_the_devices_at_both_ends_are_read_again_and_the_port_stays_picked()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer(1);
                Assert.Single(plant.Waiting);                                                       // Switch_1 is being read: its answer is an old one
                view.ReadAgain(new[] { "PLC_1", "Switch_1" });
                plant.Answer();
                Assert.Equal(new[] { 0, 1, 0, 1, 2, 3, 4, 5 }, plant.Asked);
                Call(view.Canvas, "OnKeyDown", new KeyEventArgs(Keys.Right));
                plant.Asked.Clear();
                view.ReadAgain(new[] { "PLC_1" });
                plant.Answer();
                Assert.Equal(new[] { 0, 1 }, plant.Asked);                                          // and its partner
                Assert.Same(plant.Port("PLC_1", 2), view.Canvas.Selected);
                Assert.StartsWith("6 devices, ", view.Head);
            });
        }

        [Fact]
        public void A_click_and_an_arrow_key_choose_a_port_and_the_card_follows()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(1, null);
                Assert.Same(plant.Port("Switch_1", 4), view.Canvas.Selected);       // the one to check first
                foreach (var port in plant.Devices[1].Ports)
                {
                    Click(view, port);
                    Assert.Same(port, view.Canvas.Selected);
                    Assert.Contains("Switch_1, " + port.Title, view.Card.Texts);
                    Assert.Contains("Connected to: " + (port.Partner ?? "Nothing in the topology"), view.Card.Texts);
                    Assert.Equal(port.Partner != null, view.Card.Part("Connected to")!.Enabled);
                }
                Key(view.Canvas, Keys.Up);
                Assert.Same(plant.Port("Switch_1", 4), view.Canvas.Selected);
                Assert.Contains("Switch_1, X1, P4 (Port_4)", view.Card.Texts);
                Assert.Contains("Port P4, connected to Drive_1, P1 (Port_1), off, worth a look", view.Canvas.AccessibleName);
            });
        }

        [Fact]
        public void A_screen_reader_finds_every_port_and_every_part_of_the_card_with_name_and_role()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(1, null);
                var drawing = view.Canvas.AccessibilityObject;
                var ports = Enumerable.Range(0, drawing.GetChildCount()).Select(i => drawing.GetChild(i)!).ToList();
                Assert.Equal(plant.Devices[1].Ports.Select(p => p.InWords).OrderBy(n => n), ports.Select(p => p.Name!).OrderBy(n => n));
                Assert.All(ports, p => Assert.Equal(AccessibleRole.PushButton, p.Role));
                Assert.Equal("Port P4, connected to Drive_1, P1 (Port_1), off, worth a look", drawing.GetSelected()!.Name);
                var second = ports.Single(p => p.Name!.StartsWith("Port P2,"));
                var middle = new Point(second.Bounds.X + second.Bounds.Width / 2, second.Bounds.Y + second.Bounds.Height / 2);
                Assert.Equal(second.Name, drawing.HitTest(middle.X, middle.Y)!.Name);
                second.DoDefaultAction();
                Assert.Same(plant.Port("Switch_1", 2), view.Canvas.Selected);
                Assert.Equal("Port P2 of Switch_1", view.Card.AccessibilityObject.Name);
                Assert.Equal("Devices", view.Devices.AccessibilityObject.Name);
                var on = view.Card.Part("Port")!.AccessibilityObject;
                Assert.Equal(("Port: On", AccessibleRole.CheckButton, true), (on.Name, on.Role, (on.State & AccessibleStates.Checked) != 0));
                foreach (var (part, name) in new[] { ("Connected to", "Connected to: IO_1, P1 (Port_1). Go to the partner"), ("Partner", "Remove the partner"), ("Speed and duplex", "Speed and duplex: Automatic"), ("More", "2 more settings, hidden"), ("Close", "Close the card (Esc)") })
                    Assert.Equal((name, AccessibleRole.PushButton), (view.Card.Part(part)!.AccessibilityObject.Name, view.Card.Part(part)!.AccessibilityObject.Role));
            });
        }

        [Fact]
        public void Connected_to_goes_to_the_port_at_the_other_end_also_when_that_device_is_not_read_yet()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer(1);
                view.GoToPartner();
                Assert.Equal("Reading Switch_1...", view.Canvas.AccessibleName);
                plant.Answer();
                Assert.Same(plant.Port("Switch_1", 1), view.Canvas.Selected);       // not the one to check
                Assert.Equal(new[] { 1 }, view.Devices.SelectedIndices.Cast<int>());
                view.GoToPartner();
                Assert.Same(plant.Port("PLC_1", 1), view.Canvas.Selected);
                view.Pick(5, null);
                Assert.StartsWith("No ports in this device. ", view.Shape);
                Assert.False(view.CardOpen);
                view.GoToPartner();                                                 // nothing to go to: stays
                Assert.StartsWith("No ports in this device. ", view.Shape);
            });
        }

        [Fact]
        public void Stop_stops_the_rest_and_a_picked_device_is_still_read()
        {
            OnUi((form, view, plant) =>
            {
                Call(view.Stop, "OnClick", EventArgs.Empty);
                plant.Answer();
                Assert.Equal(new[] { 0 }, plant.Asked);
                Assert.Contains("1 of 6 devices read, stopped", view.Head);
                view.Devices.Items[3].Selected = true;
                plant.Answer();
                Assert.Equal(new[] { 0, 3 }, plant.Asked);
                Assert.Equal("Go on reading", view.Stop.Text);
                Call(view.Stop, "OnClick", EventArgs.Empty);
                plant.Answer();
                Assert.Equal(6, plant.Asked.Count);
            });
        }

        [Fact]
        public void A_project_closed_meanwhile_is_not_asked_for_every_device_and_a_closed_tab_for_none()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer(1);
                plant.Broken = "This device could not be read: the project is closed.";
                plant.Answer();
                Assert.Equal(new[] { 0, 1, 2, 3 }, plant.Asked);
                Assert.Contains("3 could not be read", view.Head);
                view.Pick(2, null);
                Assert.Equal(plant.Broken, view.Canvas.AccessibleName);
                view.Pick(0, null);                                                 // what was read stays
                Assert.Same(plant.Port("PLC_1", 1), view.Canvas.Selected);
                view.Pick(5, null);
                Assert.Single(plant.Waiting);
                form.Controls.Remove(view);
                view.Dispose();
                plant.Answer();
                Assert.Equal(5, plant.Asked.Count);
            });
        }

        [Theory]
        [InlineData(1f)]
        [InlineData(1.5f)]
        [InlineData(2f)]
        public void The_keyboard_reaches_every_part_and_nothing_is_squeezed_out(float scaling)
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(1, null);
                Application.DoEvents();
                Press(view, "More");
                view.ShowWaiting(Waits("7", "Switch_1", 4, "speed", "100 Mbit/s full duplex"));
                foreach (var width in new[] { form.Width, (int)(900 * scaling) })
                {
                    form.Width = width;
                    Application.DoEvents();
                    Assert.True(view.Devices.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= view.Devices.ClientSize.Width);      // the marks are in view
                    var parts = view.Card.Controls.Cast<Control>().Where(c => c.Visible).ToList();
                    foreach (var c in parts)
                    {
                        Assert.True(view.Card.ClientRectangle.Contains(c.Bounds), c.Name + " '" + c.Text + "' " + c.Bounds + " in " + view.Card.Size);
                        Assert.All(parts.Where(o => o != c), o => Assert.False(o.Bounds.IntersectsWith(c.Bounds), "'" + o.Text + "' " + o.Bounds + " over '" + c.Text + "' " + c.Bounds));
                    }
                    Assert.True(view.Canvas.Width > 300 * scaling, "drawing " + view.Canvas.Width + " wide");
                }
                form.Width = (int)(1240 * scaling);
                Application.DoEvents();
                var order = new List<Control>();
                for (var i = 0; i < 30; i++)
                {
                    form.SelectNextControl(Active(form), true, true, true, true);
                    if (order.Contains(Active(form)!)) break;
                    order.Add(Active(form)!);
                }
                foreach (var part in new[] { view.Devices, view.Canvas, view.Card.Part("Connected to")!, view.Card.Part("Partner")!, view.Card.Part("Port")!, view.Card.Part("Speed and duplex")!, view.Card.Part("More")!, view.Card.Part("Close")! }) Assert.Contains(part, order);
                Assert.All(order, c => Assert.False(string.IsNullOrEmpty(c.AccessibleName), c.GetType().Name + " without a name"));
            }, scaling);
        }

        static void SaveShapes(List<DevicePicture> devices, string file)
        {
            const float scale = .6f;
            var layouts = devices.Select(DeviceLayout.Of).ToList();
            using (var all = new Bitmap((int)(layouts.Sum(l => l.Width) * scale) + 1, (int)(layouts.Max(l => l.Height) * scale) + 1))
            using (var g = Graphics.FromImage(all))
            {
                g.Clear(TiaMcpBridge.App.Theme.Light.Window);
                foreach (var layout in layouts)
                {
                    DevicePainter.Paint(g, layout, TiaMcpBridge.App.Theme.Light, scale);
                    g.TranslateTransform(layout.Width * scale, 0);
                }
                all.Save(file);
            }
        }

        static Control? Active(Form form) { Control? c = form.ActiveControl; while (c is ContainerControl cc && cc.ActiveControl != null) c = cc.ActiveControl; return c; }

        [Fact]
        public void A_drawing_that_fits_has_no_scroll_bars_also_after_the_window_was_small()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(1, null);
                Application.DoEvents();
                var big = form.Size;
                form.Size = new Size(620, 260);
                Application.DoEvents();
                Assert.True(view.Canvas.HorizontalScroll.Visible || view.Canvas.VerticalScroll.Visible);
                // step by step, as a hand pulls the window: at every size bars only when the drawing is larger than its place
                for (var i = 1; i <= 40; i++)
                {
                    form.Size = new Size(620 + (big.Width - 620) * i / 40, 260 + (big.Height - 260) * i / 40);
                    Application.DoEvents();
                    var canvas = view.Canvas;
                    var fits = canvas.DrawnSize.Width <= canvas.Width && canvas.DrawnSize.Height <= canvas.Height;
                    Assert.True(!fits || !canvas.HorizontalScroll.Visible && !canvas.VerticalScroll.Visible, $"{canvas.DrawnSize} fits {canvas.Size}, but there are bars");
                }
                Assert.False(view.Canvas.HorizontalScroll.Visible || view.Canvas.VerticalScroll.Visible);
            });
        }

        /// <summary>The pictures of the README, from made-up devices: set BRIDGE_TEST_PICTURES to a folder.</summary>
        [Theory]
        [InlineData(1f, false, 1240, "ports-tab.png")]
        [InlineData(1f, true, 1240, "ports-tab-dark.png")]
        [InlineData(1.5f, false, 1240, "ports-tab-150.png")]
        [InlineData(1f, true, 800, "ports-tab-narrow.png")]
        public void The_tab_can_be_drawn(float scaling, bool dark, int width, string file)
        {
            OnUi((form, view, plant) =>
            {
                form.Width = (int)(width * scaling);
                plant.Devices.First(d => d.Name == "Drive_1").Addresses = 2;
                plant.Answer();
                view.Pick(1, null);
                if (dark) { Press(view, "More"); view.ShowWaiting(Waits("7", "Switch_1", 4, "on", "true")); }
                Application.DoEvents();
                // the line under the drawing is there in full, however narrow the window
                var says = All(view).OfType<Label>().Single(l => l.Text == view.Shape && l.Text != "");
                var needs = TextRenderer.MeasureText(says.Text, says.Font, new Size(says.Width - says.Padding.Horizontal, int.MaxValue), TextFormatFlags.WordBreak).Height;
                Assert.True(says.Height >= needs && says.Right <= view.Canvas.Right && says.Bottom <= says.Parent!.ClientSize.Height, $"{says.Bounds} in {says.Parent!.ClientSize}, needs {needs}");
                using (var picture = new Bitmap(view.Width, view.Height))
                {
                    view.DrawToBitmap(picture, new Rectangle(Point.Empty, view.Size));
                    var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                    if (!string.IsNullOrEmpty(folder))
                    {
                        picture.Save(System.IO.Path.Combine(folder, file));
                        if (file == "ports-tab.png") SaveShapes(plant.Devices.Where(d => d.Ports.Count > 0).ToList(), System.IO.Path.Combine(folder, "ports-shapes.png"));
                    }
                    Assert.True(Enumerable.Range(0, picture.Width).Select(x => picture.GetPixel(x, picture.Height / 4).ToArgb()).Distinct().Count() > 5);
                }
            }, scaling, dark: dark, lists: true);
        }

        [Theory]
        [InlineData(1f, false, "ports-sockets.png")]
        [InlineData(1f, true, "ports-sockets-dark.png")]
        public void A_socket_shows_its_pins_with_address_and_tag(float scaling, bool dark, string file)
        {
            OnUi((form, view, plant) =>
            {
                plant.Devices[2] = DeviceShapesTests.FrontTerminal(3, "IO_1");
                plant.Answer();
                var device = plant.Devices[2];
                var first = device.Ports.First(p => p.IsSocket);
                view.Pick(2, first.Key);
                Assert.Same(first, view.Canvas.Selected);
                Assert.Equal(2, view.Card.Texts.Count(t => t == "Reading its tag..."));
                Assert.DoesNotContain(view.Card.Texts, t => t.StartsWith(PortCard.ConnectedTo));            // it is no network port
                plant.TagsAsked.Dequeue()();
                Assert.Contains("%I100.0", view.Card.Texts);
                Assert.Contains("Door_Closed: Front door is closed\nDoors (%IW100)", view.Card.Texts);
                Assert.Contains("No tag", view.Card.Texts);
                Press(view, "Signals");
                Assert.Equal("IO_1 | " + first.Key + " | IO_1, slot " + first.On.Slot + ", X1", plant.Listed.Last());
                Application.DoEvents();
                var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                if (!string.IsNullOrEmpty(folder))
                    using (var picture = new Bitmap(view.Width, view.Height)) { view.DrawToBitmap(picture, new Rectangle(Point.Empty, view.Size)); picture.Save(System.IO.Path.Combine(folder, file)); }
                view.Pick(2, device.Ports.Last(p => p.IsSocket).Key);
                Assert.Empty(plant.TagsAsked);                                                              // read once for the whole device
                Assert.Contains("TIA Portal names no PLC for this address.", view.Card.Texts);
            }, scaling, dark: dark, lists: true);
        }

        [Theory]
        [InlineData(false, "ports-module.png")]
        [InlineData(true, "ports-module-dark.png")]
        public void A_module_whose_sockets_are_not_known_says_so_and_leads_to_its_tags(bool dark, string file)
        {
            OnUi((form, view, plant) =>
            {
                var device = plant.Devices[2] = DeviceShapesTests.FrontTerminal(1, "IO_1");
                foreach (var module in new[] { device.Modules[1], device.Modules[5] }) { module.HasIo = true; device.Ports.Add(DeviceShapesTests.Whole(module)); }
                plant.Answer();
                var whole = device.Ports.Last();
                view.Pick(2, whole.Key);
                foreach (var text in new[] { "Slot " + whole.On.Slot, "I/O module", "Inputs", "%I0…1", "Outputs", "%Q4", "Where its sockets are and which channel each has is not known here." }) Assert.Contains(text, view.Card.Texts);
                Assert.Empty(plant.TagsAsked);
                Press(view, "Signals");
                Assert.Equal("IO_1 | " + whole.Key + " | IO_1, slot " + whole.On.Slot, plant.Listed.Last());
                Application.DoEvents();
                var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                if (!string.IsNullOrEmpty(folder))
                    using (var picture = new Bitmap(view.Width, view.Height)) { view.DrawToBitmap(picture, new Rectangle(Point.Empty, view.Size)); picture.Save(System.IO.Path.Combine(folder, file)); }
            }, dark: dark, lists: true);
        }

        [Theory]
        [InlineData(false, "ports-block.png")]
        [InlineData(true, "ports-block-dark.png")]
        public void The_card_of_a_field_block_names_socket_pin_address_and_tag(bool dark, string file)
        {
            OnUi((form, view, plant) =>
            {
                var device = plant.Devices[2] = new DevicePicture { Name = "IO_1", Article = "555280" };
                foreach (var n in new[] { 1, 2 }) device.Ports.Add(new PortPicture { Key = n.ToString(), Label = "P" + n + "R", Title = "P" + n + "R" });
                var io = new PortPicture { Key = "Inputs and outputs", Label = "I/O: 2 slots", Title = "all its inputs and outputs", IsModule = true, IsHousing = true, Addresses = 2, Channels = new List<ChannelPicture>() };
                for (var bit = 0; bit < 8; bit++) io.Channels.Add(new ChannelPicture { Pin = "Socket " + bit / 2 + ", pin " + (bit % 2 == 0 ? 4 : 2), Address = "%I100." + bit, HasTag = true });
                io.Channels.Add(new ChannelPicture { Pin = "Slot 4, inputs", Address = "%I101" });
                device.Ports.Add(io);
                plant.Answer();
                view.Pick(2, io.Key);
                Assert.Equal(8, view.Card.Texts.Count(t => t == "Reading its tag..."));                     // not under the status byte
                plant.TagsAsked.Dequeue()();
                foreach (var text in new[] { "Inputs and outputs", "2 slots", "Socket 0, pin 4", "%I100.0", "Door_Closed: Front door is closed\nDoors (%IW100)", "Slot 4, inputs", "%I101" }) Assert.Contains(text, view.Card.Texts);
                Assert.Contains(view.Card.Texts, t => t.Contains("Where each socket is on the housing is not known here."));
                Press(view, "Signals");
                Assert.Equal("IO_1 | " + io.Key + " | IO_1, all inputs and outputs", plant.Listed.Last());
                Application.DoEvents();
                var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                if (!string.IsNullOrEmpty(folder))
                    using (var picture = new Bitmap(view.Width, view.Height)) { view.DrawToBitmap(picture, new Rectangle(Point.Empty, view.Size)); picture.Save(System.IO.Path.Combine(folder, file)); }
            }, dark: dark, lists: true);
        }

        [Fact]
        public void Tags_that_cannot_be_read_are_not_called_missing()
        {
            OnUi((form, view, plant) =>
            {
                plant.Devices[2] = DeviceShapesTests.FrontTerminal(1, "IO_1");
                plant.Answer();
                view.Pick(2, plant.Devices[2].Ports.First(p => p.IsSocket).Key);
                plant.Broken = "The tags could not be read: busy";
                plant.TagsAsked.Dequeue()();
                Assert.Equal(2, view.Card.Texts.Count(t => t == "The tags could not be read: busy"));
                Assert.DoesNotContain("No tag", view.Card.Texts);
            }, lists: true);
        }

        [Fact]
        public void The_card_leads_to_the_tags_of_the_partner_and_says_when_there_are_none()
        {
            OnUi((form, view, plant) =>
            {
                plant.Devices.First(d => d.Name == "IO_1").Addresses = 4;
                plant.Devices.First(d => d.Name == "Robot_1").Addresses = 1;
                string Line(string device, int port) { view.Pick(plant.Devices.FindIndex(d => d.Name == device), plant.Port(device, port).Key); return view.Card.Texts.Single(t => t.Contains("ags")); }
                plant.Answer(2);
                Assert.Equal("Tags and addresses", Line("Switch_1", 2));                   // the partner was not read yet: no number
                plant.Answer();
                Assert.Equal("Tags and addresses (4 ranges)", Line("Switch_1", 2));
                Assert.StartsWith("Tags and addresses (4 ranges). Opens", view.Card.Part("Signals")!.AccessibleName);
                Press(view, "Signals");
                Assert.Equal("IO_1 | - | Switch_1, P2", Assert.Single(plant.Listed));
                Assert.Equal("Tags and addresses (1 range)", Line("Switch_1", 3));
                Assert.Equal("PLC_1 is a PLC: the tags are at the ports of its devices.", Line("Switch_1", 1));
                Assert.StartsWith("Tags: not known here, because the topology", Line("Switch_1", 5));
                Assert.Null(view.Card.Part("Signals"));
                view.Pick(1, plant.Port("Switch_1", 4).Key);
                Assert.Contains("Drive_1 has no input or output addresses of its own.", view.Card.Texts);
            }, lists: true);
        }
    }
}
#endif
