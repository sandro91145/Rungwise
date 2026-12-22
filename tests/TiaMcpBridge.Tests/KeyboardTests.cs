#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using TiaMcpBridge.App;
using Xunit;
using Xunit.Abstractions;

namespace TiaMcpBridge.Tests
{
    /// <summary>The app with the keyboard alone, and at 125% and 150% Windows scaling (reviewer, 2026-12-21: a laptop at the machine).</summary>
    public class KeyboardTests
    {
        readonly ITestOutputHelper output;
        public KeyboardTests(ITestOutputHelper output) { this.output = output; }

        static void OnUi(Action<AppForm> body)
        {
            Exception failed = null;
            var ui = new Thread(() =>
            {
                try
                {
                    using (var form = new AppForm())
                    {
                        form.StartPosition = FormStartPosition.Manual;
                        form.Location = new Point(-20000, -20000);       // off screen: never takes the user's focus
                        form.ShowInTaskbar = false;
                        form.Show();
                        Application.DoEvents();
                        body(form);
                        form.Close();
                    }
                }
                catch (Exception e) { failed = e; }
            });
            ui.SetApartmentState(ApartmentState.STA);
            ui.Start();
            ui.Join();
            Assert.True(failed == null, failed?.ToString());
        }

        static string Label(Control c) => c.GetType().Name + " '" + (c.AccessibleName ?? c.Text ?? "").Replace("\n", " ") + "' (" + c.Name + ")";

        static IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(x => new[] { x }.Concat(All(x)));

        /// <summary>The controls Tab reaches from the start, in order, as a Tab press moves focus.</summary>
        static List<Control> TabOrder(Form form)
        {
            var order = new List<Control>();
            Control Active() { Control c = form.ActiveControl; while (c is ContainerControl cc && cc.ActiveControl != null) c = cc.ActiveControl; return c; }
            for (var i = 0; i < 400; i++)
            {
                form.SelectNextControl(Active(), true, true, true, true);   // what a Tab press does
                var now = Active();
                if (now == null || order.Contains(now)) break;
                order.Add(now);
            }
            return order;
        }

        static readonly string[] Decorative = { "VSeparator", "Brand", "StatusPill", "WelcomeView", "SplitContainer" };

        [Fact]
        public void Tab_goes_from_the_header_to_the_search_box_and_the_tree_and_stops_only_where_a_key_does_something()
        {
            OnUi(form =>
            {
                var order = TabOrder(form);
                foreach (var c in order) output.WriteLine("tab  " + Label(c));
                Assert.DoesNotContain(order, c => Decorative.Contains(c.GetType().Name));
                Assert.All(order.Where(c => c.GetType().Name == "FlatButton"), b => Assert.False(string.IsNullOrEmpty(b.AccessibleName), "a button without a name"));
                var names = order.Select(c => c.AccessibleName ?? c.GetType().Name).ToList();
                var search = order.FindIndex(c => c is TextBox && (c.AccessibleName ?? "").Contains("(Ctrl+F)"));
                Assert.True(search > 0, string.Join(" | ", names));
                Assert.Equal("ModernTree", order[search + 1].GetType().Name);
                Assert.All(order.Take(search), c => Assert.Equal("FlatButton", c.GetType().Name));   // the header first
                foreach (var kind in new[] { "Open project", "Setup", "Activity" }) Assert.Contains(kind, names);
            });
        }

        [Fact]
        public void Enter_and_Space_press_a_button_and_Ctrl_F_reaches_the_search_box()
        {
            OnUi(form =>
            {
                var button = All(form).First(c => c.GetType().Name == "FlatButton");
                var text = button.Text;
                button.Text = "Review: on";
                Assert.Equal("Review: on", button.AccessibleName);          // a screen reader reads what it says now
                button.Text = text;
                var pressed = 0;
                button.Click += (s, e) => pressed++;
                foreach (var key in new[] { Keys.Enter, Keys.Space })
                    typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(button, new object[] { new KeyEventArgs(key) });
                Assert.Equal(2, pressed);
                Assert.True((bool)typeof(Control).GetMethod("IsInputKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(button, new object[] { Keys.Enter }));

                var tree = All(form).OfType<TreeView>().First();
                tree.Select();
                var msg = Message.Create(form.Handle, 0x100, (IntPtr)Keys.F, IntPtr.Zero);
                var handled = (bool)typeof(Form).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                                                .Invoke(form, new object[] { msg, Keys.Control | Keys.F });
                Assert.True(handled);
                Assert.Contains("(Ctrl+F)", form.ActiveControl is ContainerControl cc ? cc.ActiveControl?.AccessibleName : All(form).OfType<TextBox>().First(t => t.Focused || t.ContainsFocus || t == FocusedIn(form)).AccessibleName);
            });
        }

        static Control FocusedIn(Form form) { Control c = form.ActiveControl; while (c is ContainerControl cc && cc.ActiveControl != null) c = cc.ActiveControl; return c; }

        [Fact]
        public void At_150_percent_the_window_fits_a_laptop_screen()
        {
            foreach (var wanted in new[] { new Rectangle(0, 0, 1366, 728), new Rectangle(0, 0, 1920, 1040), new Rectangle(1920, 0, 1280, 680) })
                OnUi(form =>
                {
                    form.Scale(new SizeF(1.5f, 1.5f));
                    // Windows keeps a window about as tall as the real screen at most, and the app sizes itself from it: on the VM's
                    // 1918x878 screen (2026-12-21) the window could not get taller than 1040. Then the area is 100 px shorter than it.
                    var area = form.Height > wanted.Height || form.MinimumSize.Height > wanted.Height ? wanted
                             : new Rectangle(wanted.X, wanted.Y, wanted.Width, Math.Max(form.MinimumSize.Height, form.Height) - 100);
                    TiaMcpBridge.App.Theme.FitToScreen(form, area);
                    Assert.True(area.Contains(form.Bounds), area + ": " + form.Bounds);
                    Assert.True(form.MinimumSize.Width <= area.Width && form.MinimumSize.Height <= area.Height, form.MinimumSize.ToString());
                });
        }
    }
}
#endif
