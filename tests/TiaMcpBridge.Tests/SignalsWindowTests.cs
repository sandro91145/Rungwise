#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using TiaMcpBridge.App;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Viewer;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The window with the tags behind a port (backlog item 44): first addresses and tags, then the uses; search, filter, and a press on a use.</summary>
    public class SignalsWindowTests
    {
        static PortSignals.Found Found()
        {
            var tags = new[]
            {
                new SignalTag { Name = "Infeed_Start", Type = "Bool", Address = "%I10.0", Comment = "Start button, infeed" }, new SignalTag { Name = "Infeed_Stop", Type = "Bool", Address = "%I10.1", Comment = "Stop button, infeed" },
                new SignalTag { Name = "Level", Type = "Int", Address = "%IW12", Comment = "Tank level" },
            };
            var ranges = new[] { new SignalRange { Module = "1  DI_1", Plc = "PLC_1", Area = 'I', Start = 10, Bytes = 1 }, new SignalRange { Module = "2  AI_1", Plc = "PLC_1", Area = 'I', Start = 12, Bytes = 4 } };
            return new PortSignals.Found { Plcs = { "PLC_1" }, Ranges = 2, Rows = Signals.Rows(ranges, _ => tags, (_, t) => 2) };
        }

        static PortSignals.Uses Uses(PortSignals.Found found)
        {
            Usage U(int network, string title, string access) => new Usage { Operand = "\"Infeed_Start\"", Block = "Conveyor", Network = network, NetworkTitle = title, Access = access, Plc = "PLC_1" };
            var uses = new PortSignals.Uses { NotRead = { "Recipe: know-how protected" } };
            foreach (var row in found.Rows) uses.ByRow[row] = row.Tag?.Name == "Infeed_Start" ? new List<Usage> { U(2, "Start and stop", "R"), U(5, "Lamps", "R") } : new List<Usage>();
            return uses;
        }

        static void OnUi(Action<SignalsWindow, List<string>> body, float scaling = 1f, bool dark = false, string? why = null)
        {
            Exception? failed = null;
            var ui = new Thread(() =>
            {
                try
                {
                    TiaMcpBridge.App.Theme.ScaleForTest = scaling;
                    TiaMcpBridge.App.Theme.PaletteForTest = dark ? TiaMcpBridge.App.Theme.Dark : TiaMcpBridge.App.Theme.Light;
                    var log = new List<string>();
                    using (var window = new SignalsWindow("IO_1", "On Switch_1, P2", _ => log.Add("read"), use => { log.Add(use.Block + " " + use.Network); return why; }, () => log.Add("go")) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000) })
                    {
                        window.Show();
                        Application.DoEvents();
                        body(window, log);
                    }
                }
                catch (Exception e) { failed = e; }
            });
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
        }

        static string[] Tags(SignalsWindow w) => w.Rows.Items.Cast<ListViewItem>().Select(i => i.SubItems[1].Text + " " + i.SubItems[2].Text).ToArray();
        static string UsedIn(SignalsWindow w, int row) => w.Rows.Items[row].SubItems[5].Text;

        [Fact]
        public void Addresses_and_tags_are_there_at_once_and_the_uses_when_they_are_read()
        {
            OnUi((w, log) =>
            {
                Assert.Equal(new[] { "read" }, log);
                Assert.StartsWith("Reading the addresses", w.Message);
                var found = Found();
                w.Show(found);
                Assert.Null(w.Message);
                Assert.Equal(new[] { "%I10.0 Infeed_Start", "%I10.1 Infeed_Stop", "%I10.2…7 no tag", "%IW12 Level", "%I14…15 no tag" }, Tags(w));
                Assert.Equal("On Switch_1, P2. PLC PLC_1. 2 address ranges, 3 tags, 2 places without a tag", w.Summary);
                Assert.Equal("reading...", UsedIn(w, 0));
                w.Progress("Reading Conveyor (3/40)");
                Assert.StartsWith("Reading Conveyor (3/40)", w.Note);
                w.Show(Uses(found));
                Assert.Equal("Conveyor, network 2 and 1 more", UsedIn(w, 0));
                Assert.Equal("no use found", UsedIn(w, 1));
                Assert.StartsWith("Not read, so uses there are missing: Recipe: know-how protected. No use found is no proof", w.Note);
                Assert.Equal("Infeed_Start is used 2 times. Press one to open it", w.UsesHead);
            });
        }

        [Fact]
        public void The_columns_fill_the_window_at_every_width()
        {
            OnUi((w, log) =>
            {
                w.Show(Found());
                foreach (var width in new[] { 1200, 760 })
                {
                    w.Width = width;
                    Application.DoEvents();
                    foreach (var list in new[] { w.Rows, w.Uses }) Assert.InRange(list.Columns.Cast<ColumnHeader>().Sum(c => c.Width), list.ClientSize.Width - 1, Math.Max(list.ClientSize.Width, 800));
                }
            });
        }

        [Fact]
        public void Search_and_filter_and_a_press_on_a_use()
        {
            OnUi((w, log) =>
            {
                var found = Found();
                w.Show(found);
                w.Only.SelectedIndex = 2;
                Assert.Empty(Tags(w));                       // nobody knows yet
                w.Show(Uses(found));
                Assert.Equal(new[] { "%I10.1 Infeed_Stop", "%IW12 Level" }, Tags(w));
                Assert.EndsWith("2 of 5 rows shown", w.Summary);
                w.Only.SelectedIndex = 1;
                Assert.Equal(new[] { "%I10.2…7 no tag", "%I14…15 no tag" }, Tags(w));
                w.Only.SelectedIndex = 0;
                w.Search.Box.Text = "conveyor";
                Assert.Equal(new[] { "%I10.0 Infeed_Start" }, Tags(w));
                Assert.Equal(2, w.Uses.Items.Count);
                w.Uses.Items[1].Selected = true;
                typeof(ListView).GetMethod("OnItemActivate", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w.Uses, new object[] { EventArgs.Empty });
                Assert.Equal("Conveyor 5", log.Last());
                Assert.Equal("The project is not open any more", w.UsesHead);
            }, why: "The project is not open any more");
        }

        [Fact]
        public void A_partner_without_I_O_says_so_and_offers_the_way_there()
        {
            OnUi((w, log) =>
            {
                w.Show(new PortSignals.Found { Why = "Switch_1 has no input or output addresses of its own." });
                Assert.Equal("Switch_1 has no input or output addresses of its own.", w.Message);
                Assert.True(w.Go.Visible);
                typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(w.Go, new object[] { EventArgs.Empty });
                Assert.Equal("go", log.Last());
            });
        }

        [Fact]
        public void When_the_uses_cannot_be_read_the_tags_stay_and_it_is_said()
        {
            OnUi((w, log) =>
            {
                w.Show(Found());
                w.Failed("the disk is full");
                Assert.Equal(5, w.Rows.Items.Count);
                Assert.Equal("not read", UsedIn(w, 0));
                Assert.Equal("Where the tags are used could not be read: the disk is full", w.Note);
                w.Close();
                w.Failed("late");                            // answers after it was closed
                w.Show(Found());
            });
        }

        /// <summary>Pictures to look at: set BRIDGE_TEST_PICTURES to a folder.</summary>
        [Theory]
        [InlineData(1f, false, "signals.png")]
        [InlineData(1f, true, "signals-dark.png")]
        [InlineData(1.5f, false, "signals-150.png")]
        public void The_window_can_be_drawn(float scaling, bool dark, string file)
        {
            OnUi((w, log) =>
            {
                var found = Found();
                w.Show(found);
                w.Show(Uses(found));
                Application.DoEvents();
                using (var picture = new Bitmap(w.Width, w.Height))
                {
                    w.DrawToBitmap(picture, new Rectangle(Point.Empty, w.Size));
                    var folder = Environment.GetEnvironmentVariable("BRIDGE_TEST_PICTURES");
                    if (!string.IsNullOrEmpty(folder)) picture.Save(System.IO.Path.Combine(folder, file));
                    Assert.True(Enumerable.Range(0, picture.Width).Select(x => picture.GetPixel(x, picture.Height / 4).ToArgb()).Distinct().Count() > 3);
                }
            }, scaling, dark);
        }
    }
}
#endif
