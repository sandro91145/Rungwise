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
    /// <summary>The window of backlog item 46: the counts, the four kinds, and the ways to the tag table, the device and a use.</summary>
    public class AddressWindowTests
    {
        static AddressCheck Check()
        {
            SignalTag T(string name, string address) => new SignalTag { Name = name, Type = "Bool", Address = address, Table = "Infeed" };
            SignalRange M(string name, int start) => new SignalRange { Device = "IO_1", Module = "slot 2, " + name, Item = name, Plc = "PLC_1", Area = 'I', Start = start, Bytes = 2 };
            Usage U(string operand, int network) => new Usage { Operand = operand, Block = "Conveyor", BlockType = "FC", Network = network, Access = "R", Plc = "PLC_1" };
            return AddressCheck.Of("PLC_1", new List<SignalRange> { M("DI_1", 0), M("DI_2", 10) }, new List<SignalTag> { T("Start", "%I0.0"), T("Go", "%I0.0"), T("Old", "%I5.0") },
                                   new List<Usage> { U("\"Old\"", 2), U("\"Old\"", 7), U("%I7.1", 3) }, _ => -1);
        }

        static void OnUi(Action<AddressWindow, List<string>> body, float scaling = 1f, bool dark = false, string? why = null)
        {
            Exception? failed = null;
            var ui = new Thread(() =>
            {
                try
                {
                    TiaMcpBridge.App.Theme.ScaleForTest = scaling;
                    TiaMcpBridge.App.Theme.PaletteForTest = dark ? TiaMcpBridge.App.Theme.Dark : TiaMcpBridge.App.Theme.Light;
                    var log = new List<string>();
                    string? Log(string text) { log.Add(text); return why; }
                    using (var window = new AddressWindow("PLC_1", _ => log.Add("read"), use => Log(use.Block + " " + use.Network), t => Log("table " + t), d => Log("device " + d)) { StartPosition = FormStartPosition.Manual, Location = new Point(-3000, 0) })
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

        static string[] Said(AddressWindow w) => w.Rows.Items.Cast<ListViewItem>().Select(i => i.SubItems[0].Text + ": " + i.SubItems[1].Text + " " + i.SubItems[2].Text).ToArray();
        static void Press(Control c, string method) => c.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(c, new object[] { EventArgs.Empty });

        [Fact]
        public void The_counts_the_five_kinds_and_the_filter()
        {
            OnUi((w, log) =>
            {
                Assert.Equal(new[] { "read" }, log);
                w.Progress("Reading the addresses of IO_1 (1 of 1)");
                Assert.StartsWith("Reading the addresses of IO_1", w.Message);
                w.Show(Check(), new List<string> { "Recipe: know-how protected" });
                Assert.Null(w.Message);
                Assert.Equal("3 input and output tags and 2 modules with addresses compared. 4 lines to check", w.Summary);
                Assert.Equal("Tag reaches past its module (0)", w.Only.Items[2]);
                Assert.Equal("Module without tag or use (1)", w.Only.Items[5]);
                Assert.Equal(new[] { "Tag outside every module: %I5.0 Old", "Used, but no module there: %I7.1 no tag", "Also on the same bits: %I0.0 Start, Go", "Module without tag or use: %I10…11 IO_1, slot 2, DI_2" }, Said(w));
                Assert.StartsWith("Not read: Recipe: know-how protected. A list to check, not a verdict", w.Note);
                w.Only.SelectedIndex = 5;
                Assert.Single(Said(w));
                w.Only.SelectedIndex = 0;
                w.Search.Box.Text = "old";
                Assert.Equal(new[] { "Tag outside every module: %I5.0 Old" }, Said(w));
            });
        }

        [Fact]
        public void From_a_line_to_the_tag_table_the_device_and_a_use()
        {
            OnUi((w, log) =>
            {
                w.Show(Check(), new List<string>());
                Assert.Equal("Old is used 2 times. Press one to open it", w.UsesHead);
                w.Uses.Items[1].Selected = true;
                Press(w.Uses, "OnItemActivate");
                Press(w.Go, "OnClick");
                w.Rows.Items[1].Selected = true;                       // an address without a tag has no table
                Assert.False(w.Go.Enabled);
                w.Rows.Items[3].Selected = true;
                Assert.Equal("Show the device", w.Go.Text);
                Press(w.Rows, "OnItemActivate");
                Assert.Equal(new[] { "read", "Conveyor 7", "table Infeed", "device IO_1" }, log);
                Assert.Equal("not open any more", w.UsesHead);
            }, why: "not open any more");
        }

        [Fact]
        public void Nothing_found_and_a_failure_are_said()
        {
            OnUi((w, log) =>
            {
                w.Failed("TIA Portal was closed");
                Assert.Equal("TIA Portal was closed", w.Message);
                w.Show(AddressCheck.Of("PLC_1", new List<SignalRange>(), new List<SignalTag>(), new List<Usage>(), _ => -1), new List<string>());
                Assert.StartsWith("Nothing found", w.Message);
                w.Close();
                w.Failed("late");                                      // answers after it was closed
                w.Show(Check(), new List<string>());
            });
        }

        /// <summary>Pictures to look at: set BRIDGE_TEST_PICTURES to a folder.</summary>
        [Theory]
        [InlineData(1f, false, "addresses.png")]
        [InlineData(1f, true, "addresses-dark.png")]
        [InlineData(1.5f, false, "addresses-150.png")]
        public void The_window_can_be_drawn(float scaling, bool dark, string file)
        {
            OnUi((w, log) =>
            {
                w.Show(Check(), new List<string>());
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
