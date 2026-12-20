#if NETFRAMEWORK
using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using TiaMcpBridge.App;
using Xunit;

namespace TiaMcpBridge.Tests
{
    /// <summary>The full text of a cut-off cell in the app's lists (click test with the owner, 2026-12-14).</summary>
    public class CellTipsTests
    {
        const string Long = "failed: interrupted: an apply started 2026-12-14 10:54:38 stopped before it finished (the bridge or the app was closed or crashed). " +
                            "TIA Portal may have changed part of it: check ZZ_Many_02, then apply it again or discard it.";

        [Fact]
        public void A_cut_off_cell_shows_its_whole_text_and_one_that_fits_shows_nothing()
        {
            Exception failed = null;
            var ui = new Thread(() =>
            {
                try
                {
                    using (var form = new Form { ClientSize = new Size(600, 200) })
                    using (var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true })
                    {
                        list.Columns.Add("What", 150);
                        list.Columns.Add("PLC", 60);
                        list.Columns.Add("Status", 320);
                        list.Columns.Add("Wide", 900);                                          // runs out of the list, not of its column
                        list.Items.Add(new ListViewItem(new[] { "ZZ_Many_02 (new)", "S71500/ET200MP station_1/Line1", Long, new string('x', 60) }));
                        form.Controls.Add(list);
                        form.CreateControl();
                        var handle = list.Handle;
                        var y = list.Items[0].Bounds.Top + list.Items[0].Bounds.Height / 2;
                        Assert.Null(CellTips.TextAt(list, new Point(20, y)));
                        Assert.Equal("S71500/ET200MP station_1/Line1", CellTips.TextAt(list, new Point(170, y)));
                        Assert.Equal(Long, CellTips.TextAt(list, new Point(300, y)).Replace("\n", " "));
                        Assert.Equal(new string('x', 60), CellTips.TextAt(list, new Point(560, y)));
                        Assert.Null(CellTips.TextAt(list, new Point(300, y + 100)));            // no row there
                    }
                }
                catch (Exception e) { failed = e; }
            });
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
        }

        [Fact]
        public void A_long_tip_is_broken_into_lines()
        {
            var lines = CellTips.Wrap(Long).Split('\n');
            Assert.True(lines.Length >= 3);
            Assert.All(lines, l => Assert.True(l.Length <= 100, l));
            Assert.Equal("one\ntwo", CellTips.Wrap("one\r\ntwo"));
        }
    }
}
#endif
