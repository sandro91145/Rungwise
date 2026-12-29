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

        static void OnUi(Action<AppForm> body, float scaling = 1f)
        {
            Exception failed = null;
            var ui = new Thread(() =>
            {
                try
                {
                    TiaMcpBridge.App.Theme.ScaleForTest = scaling;   // of this thread only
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
        public void With_read_only_on_the_app_does_not_compile_and_says_why()
        {
            // reviewer, 2026-12-29: a compile marks the project as changed, and read-only promises that nothing is
            Switches.ReadOnly = true; Switches.ReadOnlyBecause = "test";
            try
            {
                OnUi(form =>
                {
                    var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                    typeof(AppForm).GetField("connected", flags)!.SetValue(form, true);
                    typeof(AppForm).GetMethod("Compile", flags)!.Invoke(form, new object[] { "PLC_1" });
                    Assert.Contains(All(form).OfType<Label>(), l => l.Text == AppForm.NoCompileText);
                    Assert.DoesNotContain(All(form).OfType<Label>(), l => l.Text.StartsWith("Compiling"));
                });
            }
            finally { Switches.ReadOnly = false; Switches.ReadOnlyBecause = null; }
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

        /// <summary>
        /// At 150% on a real screen (2026-12-28) only the texts grew: bars, icons, columns and tabs kept their size, three buttons were
        /// hidden behind "Review" and a diagram's texts were cut off. The old test above scaled the window itself, so it saw nothing.
        /// </summary>
        [Theory]
        [InlineData(1.5f)]
        [InlineData(2f)]
        public void Windows_scaling_reaches_every_control_once(float scaling)
        {
            Dictionary<string, Size> Sizes(AppForm form)
            {
                var file = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "V20_ZZ_Test_LAD.xml");
                Do(form, "OpenXmlFile", file, 0, 0);                 // a view added after the window was scaled
                Application.DoEvents();
                TiaMcpBridge.App.Theme.Apply(form);                  // the theme switch goes over everything again
                var found = new Dictionary<string, Size>
                {
                    ["icon button"] = All(form).OfType<FlatButton>().First(b => b.Icon == "gear").Size,
                    ["row"] = new Size(1, All(form).OfType<TreeView>().First().ItemHeight),
                };
                var lists = 0;
                foreach (var list in All(form).OfType<ListView>()) found["list " + lists++] = new Size(list.Columns[0].Width, 1);
                var bars = 0;
                foreach (var bar in All(form).OfType<Bar>()) found["bar " + bars++] = new Size(1, bar.Height);
                Assert.True(lists >= 5 && bars >= 4, lists + " lists, " + bars + " bars");
                return found;
            }
            Dictionary<string, Size> plain = null, grown = null;
            OnUi(form => plain = Sizes(form));
            OnUi(form => grown = Sizes(form), scaling);
            Assert.Equal(plain.Keys, grown.Keys);
            foreach (var key in plain.Keys)
            {
                if (plain[key].Width > 1) Assert.True(Math.Abs(grown[key].Width - plain[key].Width * scaling) <= 2, key + ": " + plain[key] + " became " + grown[key]);
                if (plain[key].Height > 1) Assert.True(Math.Abs(grown[key].Height - plain[key].Height * scaling) <= 2, key + ": " + plain[key] + " became " + grown[key]);
            }
        }

        [Theory]
        [InlineData(1f)]
        [InlineData(1.5f)]
        public void No_button_of_the_header_is_hidden_in_a_narrow_window(float scaling)
        {
            OnUi(form =>
            {
                foreach (var width in new[] { form.MinimumSize.Width, 1100, 1320 })
                {
                    form.Width = Math.Max(form.MinimumSize.Width, width);
                    Application.DoEvents();
                    var buttons = All(form).OfType<FlatButton>().Where(b => b.Parent is FlowLayoutPanel && b.Parent.Parent is Bar bar && bar.Dock == DockStyle.Top && All(bar).OfType<Brand>().Any()).ToList();
                    Assert.Equal(12, buttons.Count);
                    foreach (var b in buttons)
                        Assert.True(b.Parent.RectangleToScreen(b.Parent.ClientRectangle).Contains(b.RectangleToScreen(b.ClientRectangle)), form.Width + ": '" + b.AccessibleName + "' is cut off");
                    var groups = buttons.Select(b => b.Parent).Distinct().Select(g => g.Bounds).ToList();
                    Assert.False(groups[0].IntersectsWith(groups[1]), form.Width + ": the two button groups overlap");
                }
            }, scaling);
        }

        [Fact]
        public void The_header_does_not_say_no_project_while_the_project_is_read()
        {
            OnUi(form =>
            {
                const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var type = typeof(AppForm);
                void Set(string field, object value) => type.GetField(field, hidden).SetValue(form, value);
                string Pill()
                {
                    type.GetMethod("UpdatePill", hidden).Invoke(form, null);
                    return ((Control)type.GetField("pill", hidden).GetValue(form)).Text;
                }
                Set("connected", true);
                Set("reading", true);
                Assert.EndsWith("reading...", Pill());
                Set("reading", false);
                Assert.EndsWith("no project", Pill());
                Set("connected", false);
            });
        }

        [Fact]
        public void Setup_scrolls_when_the_screen_is_too_low_for_it()
        {
            Exception failed = null;
            var ui = new Thread(() =>
            {
                try
                {
                    TiaMcpBridge.App.Theme.ScaleForTest = 1.5f;
                    using (var form = new TiaMcpBridge.Setup.SetupForm { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false })
                    {
                        form.Show();
                        Application.DoEvents();
                        form.MinimumSize = Size.Empty;
                        form.Height = 500;
                        Application.DoEvents();
                        var output = All(form).OfType<TextBox>().First(t => t.Multiline);
                        Assert.True(output.Height >= 90, "the result box is " + output.Height + " high");
                        Assert.True(form.VerticalScroll.Visible, "no scroll bar");
                        form.ScrollControlIntoView(output);
                        Assert.True(form.RectangleToScreen(form.ClientRectangle).IntersectsWith(output.RectangleToScreen(output.ClientRectangle)), "the result box cannot be reached");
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
        public void A_diagram_grows_as_a_whole_with_Windows_scaling()
        {
            // its fonts are in pixels, like its lines and boxes; the canvas zooms both
            using (var painter = new TiaMcpBridge.Viewer.DiagramPainter())
            {
                var fonts = (System.Collections.IDictionary)typeof(TiaMcpBridge.Viewer.DiagramPainter)
                    .GetField("fonts", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(painter);
                Assert.NotEmpty(fonts.Values);
                foreach (Font font in fonts.Values) Assert.Equal(GraphicsUnit.Pixel, font.Unit);
            }
        }

        static object Do(object target, string method, params object[] args) =>
            target.GetType().GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                  .First(m => m.Name == method && m.GetParameters().Length == args.Length).Invoke(target, args);

        [Fact]
        public void Opened_blocks_leave_the_focus_where_it_was_have_no_stop_without_a_ring_and_tabs_of_their_own_name()
        {
            // the owner, 2026-12-23: after Enter opened a block nothing showed the focus; two files' tabs were both called "Main"
            var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tia-mcp-tests", "keys-" + Guid.NewGuid().ToString("N"));
            try
            {
                var files = new[] { "Monday", "Friday" }.Select(day =>
                {
                    var folder = System.IO.Directory.CreateDirectory(System.IO.Path.Combine(root, day, "Program blocks")).FullName;
                    var file = System.IO.Path.Combine(folder, "Main.xml");
                    System.IO.File.Copy(System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "SimaticML", "Main.xml"), file);
                    return file;
                }).ToArray();
                OnUi(form =>
                {
                    var tree = All(form).OfType<TreeView>().First();
                    tree.Select();
                    foreach (var file in files) Do(form, "OpenXmlFile", file, 0, 0);
                    Application.DoEvents();
                    Assert.Same(tree, FocusedIn(form));
                    var host = All(form).OfType<TabHost>().First(h => h.Pages.Any(p => p.File != null));
                    Assert.Equal(new[] { "Main · Monday", "Main · Friday" }, host.Pages.Where(p => p.File != null).Select(p => p.Shown).ToArray());
                    Assert.DoesNotContain(TabOrder(form), c => c is SplitContainer);

                    // a compare's result stands in the status bar only while its tab is in front
                    Do(form, "ShowFileCompare", files[0], files[1], "Left", "Right");
                    var texts = new Func<bool>(() => All(form).Any(c => (c.Text ?? "").StartsWith("Compare Main:", StringComparison.Ordinal) && !(c is DocPage)) ||
                        All(form).OfType<StatusStrip>().Any(st => st.Items.Cast<ToolStripItem>().Any(i => i.Text.StartsWith("Compare Main:", StringComparison.Ordinal))));
                    Assert.True(texts());
                    host.Selected = host.Pages.First(p => p.File == files[0]);
                    Assert.False(texts());
                    host.Selected = host.Pages.First(p => p.Status != null);
                    Assert.True(texts());
                });
            }
            finally { try { System.IO.Directory.Delete(root, true); } catch { } }
        }

        [Fact]
        public void Down_in_the_search_box_goes_to_the_first_hit_and_Escape_closes_Open_project()
        {
            OnUi(form =>
            {
                var project = new TreeItem { Kind = TreeKind.Project, Name = "Line1" };
                var plc = new TreeItem { Kind = TreeKind.Plc, Name = "PLC_1", Plc = "PLC_1" };
                var folder = new TreeItem { Kind = TreeKind.Folder, Name = "Motors", Plc = "PLC_1" };
                foreach (var name in new[] { "Belt", "Motor_1", "Motor_2" }) folder.Children.Add(new TreeItem { Kind = TreeKind.Block, Name = name, Plc = "PLC_1", BlockType = "FB" });
                plc.Children.Add(folder);
                project.Children.Add(plc);
                form.GetType().GetField("projectRoot", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(form, project);
                Do(form, "RenderTree", null, null);
                var box = All(form).OfType<TextBox>().First(t => (t.AccessibleName ?? "").Contains("(Ctrl+F)"));
                box.Select();
                box.Text = "motor_";                                        // the search waits a moment before it filters: Down does not
                Do(box, "OnKeyDown", new KeyEventArgs(Keys.Down));
                var tree = All(form).OfType<TreeView>().First();
                Assert.Equal("Motor_1", ((TreeItem)tree.SelectedNode.Tag).Name);   // not the folder "Motors"
                Assert.Same(tree, FocusedIn(form));

                var dialog = (Form)Activator.CreateInstance(typeof(AppForm).Assembly.GetType("TiaMcpBridge.App.OpenProjectDialog"), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic,
                                                            null, new object[] { new List<string>() }, null);
                using (dialog) Assert.Equal("Cancel", ((Button)dialog.CancelButton).Text);
            });
        }

        [Fact]
        public void A_block_that_waits_for_TIA_Portal_says_what_for()
        {
            // the owner, 2026-12-23: "Loading Main..." alone for more than 9 seconds, behind the reading of the project
            Assert.Equal("Loading Main...", AppForm.LoadingText("Main", "opening Main", null, 0));
            Assert.EndsWith("the app is still reading the project.", AppForm.LoadingText("Main", "opening Main", "reading the project", 0));
            Assert.Equal("Loading Main...", AppForm.LoadingText("Main", "opening Main", "opening Main", 1));
            Assert.Contains("The first block after a project was opened takes longer", AppForm.LoadingText("Main", "opening Main", "opening Main", 4));
        }

        [Fact]
        public void A_single_changed_member_is_whole_above_the_scroll_bar_and_under_the_words_of_the_two_sides()
        {
            // seen 2026-12-24 in a narrow window: the only line was half behind the bar, and its columns said "Now" where the side said "After"
            OnUi(form =>
            {
                var xml = System.IO.File.ReadAllText(System.IO.Directory.GetFiles(AppContext.BaseDirectory, "Conveyor_Ctrl.xml", System.IO.SearchOption.AllDirectories).First());
                var view = new CompareView(Viewer.SimaticMl.Parse(xml), Viewer.SimaticMl.Parse(xml.Replace("<StartValue>100</StartValue>", "<StartValue>120</StartValue>")), "a", "b", "Before", "After")
                    { Dock = DockStyle.None, Size = new Size(900, 500) };
                form.Controls.Add(view);
                view.BringToFront();
                Application.DoEvents();
                var list = All(view).OfType<ListView>().First(l => l.Columns[0].Text == "Interface");
                Assert.Equal(new[] { "Before", "After" }, list.Columns.Cast<ColumnHeader>().Skip(3).Select(c => c.Text).ToArray());
                Assert.Single(list.Items);
                Assert.True(list.Items[0].Bounds.Bottom <= list.ClientSize.Height, list.Items[0].Bounds + " in " + list.ClientSize);
            });
        }
    }
}
#endif
