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
            public bool CanChange = true;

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
            }, () => Again++, CanChange ? (station, port, setting, value) => Proposed.Add(station + " | " + port + " | " + setting + " | " + value) : (Action<string, string, string, string>?)null);

            public void Answer(int count = 100) { while (count-- > 0 && Waiting.Count > 0) { Assert.Single(Waiting); Waiting.Dequeue()(); } }
        }

        static void OnUi(Action<Form, PortsView, Plant> body, float scaling = 1f, bool dark = false)
        {
            Exception? failed = null;
            var ui = new Thread(() =>
            {
                try
                {
                    TiaMcpBridge.App.Theme.ScaleForTest = scaling;
                    var plant = new Plant();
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
                Assert.Equal("Drive_1, X1, P1 (Port_1)", view.Title);
                Assert.StartsWith("General shape: ", view.Shape);             // never passes for the real front
                Assert.EndsWith(view.Shape, view.Canvas.AccessibleName);
                plant.Answer();
                Assert.Equal(new[] { 0, 4, 1, 2, 3, 5 }, plant.Asked);
                Assert.StartsWith("6 devices, 1 port to check.", view.Head);
                Assert.Equal(new[] { "", "1 to check", "", "", "", "" }, view.Devices.Items.Cast<ListViewItem>().Select(i => i.SubItems[1].Text));
                Assert.False(view.Stop.Enabled);
            });
        }

        static void Select(PortsView view, string row)
        {
            foreach (ListViewItem i in view.Settings.Items) i.Selected = i.Text == row;
            Application.DoEvents();
        }

        [Fact]
        public void A_setting_is_only_proposed_and_what_the_port_lacks_is_grey_and_stays()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(0, null);
                Assert.False(view.Change.Enabled);                                                  // nothing selected
                Select(view, "Cable length");
                Assert.False(view.Change.Enabled);
                Assert.Equal(TiaMcpBridge.App.Theme.Current.Muted, view.Settings.SelectedItems[0].ForeColor);
                Select(view, "Speed and duplex");
                Assert.True(view.Change.Enabled);
                Assert.NotEqual(TiaMcpBridge.App.Theme.Current.Muted, view.Settings.SelectedItems[0].ForeColor);
                using (var menu = view.Menu())
                {
                    Assert.Equal(new[] { "100 Mbit/s full duplex", "10 Mbit/s half duplex" }, menu.Items.Cast<ToolStripItem>().Select(i => i.Text));
                    menu.Items[0].PerformClick();
                }
                Assert.Equal(new[] { "PLC_1 | X1 P1 (Port_1) | speed | 100 Mbit/s full duplex" }, plant.Proposed);
                Assert.Equal("Automatic", view.Settings.SelectedItems[0].SubItems[1].Text);         // still what is in TIA Portal
            });
        }

        [Fact]
        public void A_partner_is_taken_off_or_chosen_among_the_free_ports()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer(1);
                Select(view, "Connected to");
                Assert.Equal(new[] { ("partner", "(none)") }, view.Choices().Select(c => (c.setting, c.value)));
                Call(view.Canvas, "OnKeyDown", new KeyEventArgs(Keys.Right));
                Assert.Same(plant.Port("PLC_1", 2), view.Canvas.Selected);
                Select(view, "Connected to");
                Assert.False(view.Change.Enabled);                                                  // no other device read yet
                plant.Answer();
                plant.Port("Switch_1", 5).PartnerCanChange = false;
                Select(view, "Port");
                Select(view, "Connected to");
                using (var menu = view.Menu())
                {
                    Assert.Equal(new[] { "Switch_1", "IO_1", "Drive_1" }, menu.Items.Cast<ToolStripItem>().Select(i => i.Text));
                    Assert.Equal(new[] { "P6", "P7", "P8" }, ((ToolStripMenuItem)menu.Items[0]).DropDownItems.Cast<ToolStripItem>().Select(i => i.Text));
                    ((ToolStripMenuItem)menu.Items[1]).DropDownItems[0].PerformClick();
                }
                Assert.Equal(new[] { "PLC_1 | X1 P2 (Port_2) | partner | IO_1, X1 P2 (Port_2)" }, plant.Proposed);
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
        public void A_click_an_arrow_key_and_the_list_choose_the_same_port_and_its_settings_follow()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(1, null);
                Assert.Same(plant.Port("Switch_1", 4), view.Canvas.Selected);       // the one to check first
                Assert.Equal("Check: This port is off, but has a partner in the topology: Drive_1, P1 (Port_1).", view.Checks);
                foreach (var port in plant.Devices[1].Ports)
                {
                    var at = view.Canvas.Middle(port);
                    Call(view.Canvas, "OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0));
                    Assert.Same(port, view.Canvas.Selected);
                    Assert.Equal(new[] { plant.Devices[1].Ports.IndexOf(port) }, view.PortList.SelectedIndices.Cast<int>());
                    Assert.Equal(port.Partner ?? "Nothing in the topology", view.Settings.Items[0].SubItems[1].Text);
                    Assert.Equal(1 + port.Settings.Count, view.Settings.Items.Count);
                    Assert.Equal(port.Partner != null, view.Go.Enabled);
                }
                Call(view.Canvas, "OnKeyDown", new KeyEventArgs(Keys.Up));
                Assert.Same(plant.Port("Switch_1", 4), view.Canvas.Selected);
                Assert.Contains("Port P4, connected to Drive_1, P1 (Port_1), off, worth a look", view.Canvas.AccessibleName);
                view.PortList.Items[4].Selected = true;
                Assert.Same(plant.Port("Switch_1", 5), view.Canvas.Selected);
                Assert.Equal("", view.Checks);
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
                Assert.Equal("No ports in this device", view.Title);
                view.GoToPartner();                                                 // nothing to go to: stays
                Assert.Equal("No ports in this device", view.Title);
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
                // the marks are in view, also in a narrow window
                foreach (var width in new[] { form.Width, (int)(900 * scaling) })
                {
                    form.Width = width;
                    Application.DoEvents();
                    foreach (var list in new[] { view.Devices, view.PortList, view.Settings })
                        Assert.True(list.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= list.ClientSize.Width, list.AccessibleName + ": " + string.Join("+", list.Columns.Cast<ColumnHeader>().Select(c => c.Width)) + " in " + list.ClientSize.Width);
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
                foreach (var part in new Control[] { view.Devices, view.Canvas, view.PortList, view.Go, view.Settings }) Assert.Contains(part, order);
                Assert.All(order, c => Assert.False(string.IsNullOrEmpty(c.AccessibleName), c.GetType().Name + " without a name"));
                Assert.True(view.Canvas.Width > 300 * scaling && view.Settings.Height > 100 * scaling && view.PortList.Height > 100 * scaling && view.Devices.Width > 200 * scaling,
                    view.Canvas.Size + " " + view.Settings.Size + " " + view.PortList.Size + " " + view.Devices.Size);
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

        /// <summary>The pictures of the README, from made-up devices: set BRIDGE_TEST_PICTURES to a folder.</summary>
        [Fact]
        public void The_tab_can_be_drawn()
        {
            OnUi((form, view, plant) =>
            {
                plant.Answer();
                view.Pick(1, null);
                Select(view, "Speed and duplex");
                using (var picture = new Bitmap(view.Width, view.Height))
                {
                    view.DrawToBitmap(picture, new Rectangle(Point.Empty, view.Size));
                    var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                    if (!string.IsNullOrEmpty(folder))
                    {
                        picture.Save(System.IO.Path.Combine(folder, "ports-tab.png"));
                        SaveShapes(plant.Devices.Where(d => d.Ports.Count > 0).ToList(), System.IO.Path.Combine(folder, "ports-shapes.png"));
                    }
                    Assert.True(Enumerable.Range(0, picture.Width).Select(x => picture.GetPixel(x, picture.Height / 2).ToArgb()).Distinct().Count() > 5);
                }
            });
        }
    }
}
#endif
