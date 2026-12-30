#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using TiaMcpBridge.Setup;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.App
{
    /// <summary>All colours of one theme.</summary>
    internal sealed class Palette
    {
        public bool Dark;
        public Color Window, Surface, SurfaceAlt, Border, Text, Muted, Accent, AccentSoft, AccentText, Hover, Success, Warning, Error;
        public Color Highlight, HighlightText, Banner, BannerText;
        public Color DiagramBack, DiagramLine, DiagramBoxFill, DiagramBoxBorder, DiagramOperand, DiagramPin, DiagramHeader, DiagramComment, DiagramText;
        public Color CodeBack, CodeText, CodeKeyword, CodeComment, CodeString, CodeGlobal, CodeLocal, CodeType;
    }

    /// <summary>
    /// Light and dark theme for all windows. "system" follows the Windows app theme. Existing controls are restyled by
    /// mapping their original colours (greys, the old blue, status colours) to the palette, so a theme switch at runtime
    /// recolours everything.
    /// </summary>
    internal static class Theme
    {
        static Color C(int rgb) => Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

        public static readonly Palette Light = new Palette
        {
            Dark = false,
            Window = C(0xF4F6F9), Surface = C(0xFFFFFF), SurfaceAlt = C(0xF1F3F6), Border = C(0xE1E5EB), Text = C(0x1F2328), Muted = C(0x6B7280),
            Accent = C(0x2563EB), AccentSoft = C(0xDCE8FD), AccentText = C(0xFFFFFF), Hover = C(0xEBEFF5),
            Success = C(0x16A34A), Warning = C(0xC2780A), Error = C(0xDC2626),
            Highlight = C(0xFDE68A), HighlightText = C(0x1F2328), Banner = C(0xEEF4FF), BannerText = C(0x1E3A8A),
            DiagramBack = C(0xFFFFFF), DiagramLine = C(0x2B2F36), DiagramBoxFill = C(0xF7F9FC), DiagramBoxBorder = C(0x6B7280),
            DiagramOperand = C(0x1E3A8A), DiagramPin = C(0x6B7280), DiagramHeader = C(0x1D4ED8), DiagramComment = C(0x15803D), DiagramText = C(0x1F2328),
            CodeBack = C(0xFBFCFD), CodeText = C(0x24292F), CodeKeyword = C(0x0033B3), CodeComment = C(0x15803D), CodeString = C(0xA31515),
            CodeGlobal = C(0x8A4B00), CodeLocal = C(0x00668C), CodeType = C(0x2B91AF),
        };

        public static readonly Palette Dark = new Palette
        {
            Dark = true,
            Window = C(0x15171C), Surface = C(0x1D2026), SurfaceAlt = C(0x252932), Border = C(0x30353F), Text = C(0xE6E8EB), Muted = C(0x9AA3AF),
            Accent = C(0x4F8EF7), AccentSoft = C(0x1F3A60), AccentText = C(0xFFFFFF), Hover = C(0x2A2F39),
            Success = C(0x34D399), Warning = C(0xF5B544), Error = C(0xF87171),
            Highlight = C(0x8A6A12), HighlightText = C(0xFFF7DB), Banner = C(0x1C2A44), BannerText = C(0xC7DBFF),
            DiagramBack = C(0x1D2026), DiagramLine = C(0xC4CAD3), DiagramBoxFill = C(0x262B34), DiagramBoxBorder = C(0x8B93A1),
            DiagramOperand = C(0x9CC3FF), DiagramPin = C(0x9AA3AF), DiagramHeader = C(0x7DB0FF), DiagramComment = C(0x6EE7A0), DiagramText = C(0xE6E8EB),
            CodeBack = C(0x1A1D23), CodeText = C(0xD7DAE0), CodeKeyword = C(0x7AA2F7), CodeComment = C(0x6A9955), CodeString = C(0xE5A37E),
            CodeGlobal = C(0xE0C27A), CodeLocal = C(0x7DCFFF), CodeType = C(0x4EC9B0),
        };

        static Palette current = Light;
        [ThreadStatic] internal static Palette PaletteForTest;
        public static Palette Current { get => PaletteForTest ?? current; private set => current = value; }
        public static bool IsDark => Current.Dark;

        /// <summary>"system", "light" or "dark" (saved in settings.json).</summary>
        public static string Preference { get; private set; } = "system";

        public static event Action Changed;

        public static void Init()
        {
            try { Preference = SetupSettings.Load().Theme ?? "system"; } catch { Preference = "system"; }
            var env = Environment.GetEnvironmentVariable("TIA_MCP_THEME");
            if (!string.IsNullOrEmpty(env)) Preference = env.ToLowerInvariant();
            Current = Resolve(Preference);
        }

        static Palette Resolve(string preference) =>
            preference == "dark" ? Dark : preference == "light" ? Light : (SystemPrefersDark() ? Dark : Light);

        /// <summary>Switches between light and dark and remembers the choice.</summary>
        public static void Toggle()
        {
            Preference = IsDark ? "light" : "dark";
            Current = Resolve(Preference);
            try
            {
                var s = SetupSettings.Load();
                s.Theme = Preference;
                s.Save();
            }
            catch { /* settings not writable: theme still changes for this session */ }
            Changed?.Invoke();
        }

        static bool SystemPrefersDark()
        {
            if (!OpennessLocator.IsWindows) return false;
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                    return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }

        // ------------------------------------------------------------------ fonts

        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

        public static Font Font(float size = 9f, FontStyle style = FontStyle.Regular, string family = "Segoe UI")
        {
            size *= ScaleForTest ?? 1f;            // a real screen makes the text bigger by itself
            var key = family + size + style;
            if (!fonts.TryGetValue(key, out var f)) fonts[key] = f = new Font(family, size, style);
            return f;
        }

        public static Font Semibold(float size = 9f) => Font(size, FontStyle.Regular, "Segoe UI Semibold");

        // ------------------------------------------------------------------ window title bar

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Dark (or light) title bar on Windows 10 1809+ / 11.</summary>
        public static void ApplyTitleBar(Form form)
        {
            if (!OpennessLocator.IsWindows || !form.IsHandleCreated) return;
            try
            {
                var dark = IsDark ? 1 : 0;
                if (DwmSetWindowAttribute(form.Handle, 20, ref dark, 4) != 0) DwmSetWindowAttribute(form.Handle, 19, ref dark, 4);
            }
            catch { /* older Windows */ }
        }

        // ------------------------------------------------------------------ restyling existing controls

        sealed class Original { public Color Fore, Back; }
        static readonly ConditionalWeakTable<Control, Original> originals = new ConditionalWeakTable<Control, Original>();

        static bool Near(Color a, Color b, int tolerance = 18) =>
            Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.B - b.B) <= tolerance;

        /// <summary>Maps a colour chosen for the old fixed look to the current palette.</summary>
        public static Color MapFore(Color c)
        {
            var p = Current;
            if (c.IsEmpty || c == SystemColors.ControlText || c == SystemColors.WindowText || Near(c, Color.Black, 40)) return p.Text;
            if (c == SystemColors.GrayText || Near(c, Color.FromArgb(90, 90, 90), 40) || Near(c, Color.FromArgb(120, 120, 120), 20)) return p.Muted;
            if (Near(c, Color.FromArgb(30, 78, 121), 30) || Near(c, Color.FromArgb(20, 40, 110), 30)) return p.Accent;
            if (Near(c, Color.FromArgb(196, 43, 28), 40) || Near(c, Color.FromArgb(150, 40, 20), 30)) return p.Error;
            if (Near(c, Color.FromArgb(16, 124, 16), 30)) return p.Success;
            if (Near(c, Color.FromArgb(180, 110, 0), 30)) return p.Warning;
            if (Near(c, Color.FromArgb(90, 60, 0), 30)) return p.BannerText;
            foreach (var other in new[] { Light, Dark })
            {
                var argb = c.ToArgb();
                if (argb == other.Error.ToArgb()) return p.Error;
                if (argb == other.Warning.ToArgb()) return p.Warning;
                if (argb == other.Success.ToArgb()) return p.Success;
                if (argb == other.Accent.ToArgb()) return p.Accent;
                if (argb == other.Muted.ToArgb()) return p.Muted;
                if (argb == other.Text.ToArgb()) return p.Text;
                if (argb == other.BannerText.ToArgb()) return p.BannerText;
                if (argb == other.DiagramHeader.ToArgb()) return p.DiagramHeader;
            }
            return c;
        }

        public static Color MapBack(Color c, bool container)
        {
            var p = Current;
            if (c.IsEmpty || c == SystemColors.Control || c == SystemColors.Window || c.ToArgb() == Color.White.ToArgb() || c == SystemColors.ButtonFace) return container ? p.Window : p.Surface;
            // a control without its own colour reports its parent's, so colours of either palette come back here
            foreach (var other in new[] { Light, Dark })
            {
                var argb = c.ToArgb();
                if (argb == other.Surface.ToArgb()) return p.Surface;
                if (argb == other.Window.ToArgb()) return p.Window;
                if (argb == other.SurfaceAlt.ToArgb()) return p.SurfaceAlt;
                if (argb == other.Banner.ToArgb()) return p.Banner;
                if (argb == other.Highlight.ToArgb()) return p.Highlight;
                if (argb == other.AccentSoft.ToArgb()) return p.AccentSoft;
                if (argb == other.Border.ToArgb()) return p.Border;
                if (argb == other.CodeBack.ToArgb()) return p.CodeBack;
                if (argb == other.DiagramBack.ToArgb()) return p.DiagramBack;
            }
            if (Near(c, Color.FromArgb(240, 243, 247), 10) || Near(c, Color.FromArgb(236, 240, 245), 10) || Near(c, Color.FromArgb(248, 248, 248), 6)) return p.SurfaceAlt;
            if (Near(c, Color.FromArgb(215, 220, 226), 8)) return p.Border;
            if (Near(c, Color.FromArgb(255, 244, 206), 12)) return p.Banner;
            if (Near(c, Color.FromArgb(255, 238, 160), 12)) return p.Highlight;
            return c;
        }

        /// <summary>Restyles a control tree for the current theme. Controls with Tag "theme:skip" are left alone.</summary>
        public static void Apply(Control root)
        {
            if (root == null || Equals(root.Tag, "theme:skip")) return;
            var o = originals.GetValue(root, c => new Original { Fore = c.ForeColor, Back = c.BackColor });
            var p = Current;
            switch (root)
            {
                case IThemed themed:
                    themed.ApplyTheme(p);
                    break;
                case Form f:
                    f.BackColor = p.Window;
                    f.ForeColor = p.Text;
                    ApplyTitleBar(f);
                    break;
                case ListView lv:
                    StyleListView(lv);
                    break;
                case TreeView tv:
                    tv.BackColor = p.Surface;
                    tv.ForeColor = p.Text;
                    tv.LineColor = p.Border;
                    break;
                case DataGridView grid:
                    StyleGrid(grid);
                    break;
                case RichTextBox rtb:
                    rtb.BackColor = p.CodeBack;
                    rtb.ForeColor = p.CodeText;
                    break;
                case TextBox tb:
                    tb.BackColor = tb.ReadOnly && tb.Multiline ? p.CodeBack : p.Surface;
                    tb.ForeColor = p.Text;
                    if (tb.BorderStyle == BorderStyle.Fixed3D) tb.BorderStyle = BorderStyle.FixedSingle;
                    break;
                case ComboBox cb:
                    cb.FlatStyle = FlatStyle.Flat;
                    cb.BackColor = p.Surface;
                    cb.ForeColor = p.Text;
                    break;
                case Button b:
                    b.FlatStyle = FlatStyle.Flat;
                    b.FlatAppearance.BorderColor = p.Border;
                    b.FlatAppearance.MouseOverBackColor = p.Hover;
                    b.FlatAppearance.MouseDownBackColor = p.AccentSoft;
                    b.Cursor = Cursors.Hand;
                    if (Equals(b.Tag, "primary"))
                    {
                        // the main action of a window
                        b.BackColor = p.Accent;
                        b.ForeColor = p.AccentText;
                        b.FlatAppearance.BorderColor = p.Accent;
                        b.FlatAppearance.MouseOverBackColor = ControlPaint.Light(p.Accent, 0.15f);
                        b.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(p.Accent, 0.05f);
                    }
                    else
                    {
                        b.BackColor = p.SurfaceAlt;
                        b.ForeColor = p.Text;
                    }
                    break;
                case CheckBox _:
                case RadioButton _:
                    root.ForeColor = MapFore(o.Fore);
                    root.BackColor = Color.Transparent;
                    break;
                case Label l:
                    l.ForeColor = MapFore(o.Fore);
                    if (o.Back != Color.Transparent && o.Back != SystemColors.Control) l.BackColor = MapBack(o.Back, container: false);
                    else l.BackColor = Color.Transparent;
                    break;
                case SplitContainer sc:
                    sc.TabStop = false;        // the mouse moves it: a Tab stop there showed no ring
                    sc.BackColor = p.Window;   // the splitter shows as a quiet gap between surfaces
                    sc.Panel1.BackColor = p.Window;
                    sc.Panel2.BackColor = p.Window;
                    break;
                default:
                {
                    // panels without their own colour take their parent's; explicit old colours are mapped
                    var back = o.Back;
                    var isDefault = back.IsEmpty || back == SystemColors.Control || back == SystemColors.Window || back == Color.Transparent;
                    try { root.BackColor = isDefault ? (root.Parent?.BackColor ?? p.Window) : MapBack(back, container: false); }
                    catch (ArgumentException) { /* control does not support this colour */ }
                    root.ForeColor = MapFore(o.Fore);
                    break;
                }
            }
            DarkScrollBars(root);
            foreach (Control child in root.Controls) Apply(child);
            if (root is SplitContainer split) { Apply(split.Panel1); Apply(split.Panel2); }
        }

        /// <summary>Windows 10/11: dark scroll bars for scrollable controls in the dark theme.</summary>
        internal static void DarkScrollBars(Control c)
        {
            if (!Tia.OpennessLocator.IsWindows) return;
            var scrolls = c is TreeView || c is ListView || c is RichTextBox || (c is TextBox tb && tb.Multiline) || c is DataGridView
                || (c is ScrollableControl sc && sc.AutoScroll);
            if (!scrolls) return;
            void Set()
            {
                try { SetWindowTheme(c.Handle, IsDark ? "DarkMode_Explorer" : "Explorer", null); } catch { /* older Windows */ }
                if (c is Form) return;   // its own frame, and only one bar
                if (!corners.TryGetValue(c, out var corner)) corners.Add(c, corner = new ScrollCorner());
                if (corner.Handle != c.Handle) { corner.ReleaseHandle(); corner.AssignHandle(c.Handle); }
            }
            if (c.IsHandleCreated) Set();
            else if (!hooked.TryGetValue(c, out _))
            {
                hooked.Add(c, new object());
                c.HandleCreated += (s, e) => Set();
            }
        }

        static readonly ConditionalWeakTable<Control, ScrollCorner> corners = new ConditionalWeakTable<Control, ScrollCorner>();

        /// <summary>The square where two scroll bars meet: Windows leaves it white in the dark theme (the owner, 2026-12-23).</summary>
        sealed class ScrollCorner : NativeWindow
        {
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg != 0x85 /* WM_NCPAINT */ || Handle == IntPtr.Zero) return;
                const int both = 0x100000 | 0x200000;       // WS_HSCROLL and WS_VSCROLL
                if ((GetWindowLong(Handle, -16) & both) != both || !GetWindowRect(Handle, out var w)) return;
                var dc = GetWindowDC(Handle);
                if (dc == IntPtr.Zero) return;
                try
                {
                    using (var g = Graphics.FromHdc(dc))
                    using (var back = new SolidBrush(Current.Surface))
                    {
                        int width = SystemInformation.VerticalScrollBarWidth, height = SystemInformation.HorizontalScrollBarHeight;
                        g.FillRectangle(back, w.Right - w.Left - width, w.Bottom - w.Top - height, width, height);
                    }
                }
                finally { ReleaseDC(Handle, dc); }
            }

            [StructLayout(LayoutKind.Sequential)] struct Box { public int Left, Top, Right, Bottom; }
            [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
            [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Box box);
            [DllImport("user32.dll")] static extern IntPtr GetWindowDC(IntPtr hwnd);
            [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        }

        /// <summary>The last column reaches the right edge: Windows paints the header white where no column is (the owner, 2026-12-23).</summary>
        static void FillLastColumn(ListView lv)
        {
            var own = lv.Columns.Count == 0 ? 0 : lv.Columns[lv.Columns.Count - 1].Width;
            var busy = false;
            void Fill()
            {
                if (busy || lv.Columns.Count == 0) return;
                busy = true;
                try
                {
                    var last = lv.Columns[lv.Columns.Count - 1];
                    var width = Math.Max(own, lv.ClientSize.Width - lv.Columns.Cast<ColumnHeader>().Where(c => c != last).Sum(c => c.Width));
                    if (width > 0 && last.Width != width) last.Width = width;
                }
                finally { busy = false; }
            }
            lv.ClientSizeChanged += (s, e) => Fill();
            lv.ColumnWidthChanged += (s, e) => { if (!busy && e.ColumnIndex == lv.Columns.Count - 1) own = lv.Columns[e.ColumnIndex].Width; Fill(); };
            Fill();
        }

        static readonly ConditionalWeakTable<Control, object> hooked = new ConditionalWeakTable<Control, object>();

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

        public static void StyleListView(ListView lv)
        {
            var p = Current;
            lv.BackColor = p.Surface;
            lv.ForeColor = p.Text;
            lv.BorderStyle = BorderStyle.None;
            lv.GridLines = false;
            if (lv.View != View.Details || Equals(lv.Tag, "theme:styled")) { lv.Invalidate(); return; }
            lv.Tag = lv.Tag ?? "theme:styled";
            lv.OwnerDraw = true;
            // reached with Tab, a list without a current row showed nothing: its first row is the current one then
            lv.GotFocus += (s, e) =>
            {
                if (Control.MouseButtons == MouseButtons.None && lv.FocusedItem == null && lv.SelectedItems.Count == 0 && lv.Items.Count > 0)
                    lv.Items[0].Selected = lv.Items[0].Focused = true;
            };
            lv.DrawColumnHeader += (s, e) =>
            {
                var pal = Current;
                using (var back = new SolidBrush(pal.SurfaceAlt)) e.Graphics.FillRectangle(back, e.Bounds);
                using (var line = new Pen(pal.Border)) e.Graphics.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                var r = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.Header.Text, Semibold(8.5f), r, pal.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            };
            FillLastColumn(lv);
            lv.DrawItem += (s, e) => { };
            lv.DrawSubItem += (s, e) =>
            {
                var pal = Current;
                var selected = e.Item.Selected;
                var back = selected ? pal.AccentSoft : e.Item.BackColor.IsEmpty || e.Item.BackColor == lv.BackColor || e.Item.BackColor == SystemColors.Window ? pal.Surface : MapBack(e.Item.BackColor, false);
                using (var b = new SolidBrush(back)) e.Graphics.FillRectangle(b, e.Bounds);
                var fore = e.Item.ForeColor == lv.ForeColor || e.Item.ForeColor.IsEmpty ? pal.Text : MapFore(e.Item.ForeColor);
                var font = e.ColumnIndex == 0 ? e.Item.Font ?? lv.Font : lv.Font;
                var r = new Rectangle(e.Bounds.X + 8, e.Bounds.Y, e.Bounds.Width - 10, e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, font, r, fore, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            };
            lv.Invalidate();
        }

        public static void StyleGrid(DataGridView grid)
        {
            var p = Current;
            grid.EnableHeadersVisualStyles = false;
            grid.BackgroundColor = p.Surface;
            grid.BorderStyle = BorderStyle.None;
            grid.GridColor = p.Border;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersHeight = Px(30);
            grid.ColumnHeadersDefaultCellStyle.BackColor = p.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = p.Muted;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = p.SurfaceAlt;
            grid.ColumnHeadersDefaultCellStyle.Font = Semibold(8.5f);
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            grid.DefaultCellStyle.BackColor = p.Surface;
            grid.DefaultCellStyle.ForeColor = p.Text;
            grid.DefaultCellStyle.SelectionBackColor = p.AccentSoft;
            grid.DefaultCellStyle.SelectionForeColor = p.Text;
            grid.DefaultCellStyle.Padding = new Padding(6, 0, 0, 0);
            grid.RowTemplate.Height = Px(26);
        }

        // ------------------------------------------------------------------ drawing helpers

        public static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { path.AddRectangle(r); return path; }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRounded(Graphics g, Color color, RectangleF r, float radius)
        {
            using (var path = RoundedRect(r, radius))
            using (var b = new SolidBrush(color))
                g.FillPath(b, path);
        }

        /// <summary>
        /// Keeps a window, and its smallest size, inside the screen's working area once Windows scaling has grown it (2026-12-21: at
        /// 150% the app opened at 1996 x 1269 and could not be made smaller than 1342 x 821, taller than a laptop's 1080-pixel screen).
        /// </summary>
        public static void FitToScreen(Form form, Rectangle? workingArea = null)
        {
            var area = workingArea ?? Screen.FromControl(form).WorkingArea;
            if (area.Width <= 0 || area.Height <= 0) return;
            form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, area.Width), Math.Min(form.MinimumSize.Height, area.Height));
            var size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
            if (size == form.Size && area.Contains(form.Bounds)) return;
            form.Size = size;
            form.Location = new Point(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2);
        }

        // ------------------------------------------------------------------ Windows scaling

        [ThreadStatic] internal static float? ScaleForTest;
        static float uiScale;

        /// <summary>Windows' display scaling as this process sees it: 1 at 100%, 1.5 at 150%. Fonts (in points) follow it by themselves, pixels do not.</summary>
        public static float UiScale
        {
            get
            {
                if (ScaleForTest.HasValue) return ScaleForTest.Value;
                if (uiScale == 0)
                    try { using (var g = Graphics.FromHwnd(IntPtr.Zero)) uiScale = Math.Max(1f, g.DpiX / 96f); }
                    catch { uiScale = 1f; }
                return uiScale;
            }
        }

        /// <summary>A length written for 100%, in the pixels of this screen.</summary>
        public static int Px(int at100) => (int)Math.Round(at100 * UiScale);

        static readonly ConditionalWeakTable<Control, object> scaled = new ConditionalWeakTable<Control, object>();

        /// <summary>
        /// Brings a window or a view built for 100% to the screen's scaling, each control once: at the end of a window's constructor,
        /// and when a complete view is added later (never a part of one that is still to be put into a frame: it would grow twice). WinForms' own AutoScale did nothing here (2026-12-28, at a real
        /// 150%): it ran at the top of the constructor, before the window had any controls, so only the texts grew.
        /// </summary>
        public static void ScaleToScreen(Control root)
        {
            var f = UiScale;
            if (f == 1f) return;
            if (scaled.TryGetValue(root, out _)) { foreach (Control c in root.Controls) ScaleToScreen(c); return; }
            root.Scale(new SizeF(f, f));
            Finish(root);

            void Finish(Control c)
            {
                if (scaled.TryGetValue(c, out _)) return;
                scaled.Add(c, null);
                // what Control.Scale leaves as it is
                if (c is ListView list) foreach (ColumnHeader column in list.Columns) column.Width = Px(column.Width);
                else if (c is ModernTree tree) tree.ItemHeight = Px(tree.ItemHeight);
                else if (c is DataGridView grid) foreach (DataGridViewColumn column in grid.Columns) { if (column.InheritedAutoSizeMode == DataGridViewAutoSizeColumnMode.None) column.Width = Px(column.Width); }
                foreach (Control child in c.Controls) Finish(child);
            }
        }

        public static void DrawRounded(Graphics g, Color color, RectangleF r, float radius, float width = 1f)
        {
            using (var path = RoundedRect(r, radius))
            using (var pen = new Pen(color, width))
                g.DrawPath(pen, path);
        }
    }

    /// <summary>Controls that draw themselves with the palette.</summary>
    internal interface IThemed
    {
        void ApplyTheme(Palette palette);
    }

    /// <summary>Small line icons drawn with GDI+ (the same on every PC, no icon font needed).</summary>
    internal static class Icons
    {
        public static void Draw(Graphics g, string name, RectangleF r, Color color, float stroke = 1.6f)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var s = Math.Min(r.Width, r.Height) / 16f;
            float X(float v) => r.X + v * s;
            float Y(float v) => r.Y + v * s;
            using (var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var brush = new SolidBrush(color))
            {
                void L(float x1, float y1, float x2, float y2) => g.DrawLine(pen, X(x1), Y(y1), X(x2), Y(y2));
                switch (name)
                {
                    case "plug":
                        L(5, 2, 5, 5); L(11, 2, 11, 5);
                        g.DrawPath(pen, Path(X(3), Y(5), X(13), Y(5), X(13), Y(8), X(10), Y(11), X(6), Y(11), X(3), Y(8), true));
                        L(8, 11, 8, 14.5f);
                        break;
                    case "port":
                        g.DrawRectangle(pen, X(1.5f), Y(2.5f), 13 * s, 11 * s);
                        g.DrawPath(pen, Path(X(4.5f), Y(5.5f), X(11.5f), Y(5.5f), X(11.5f), Y(8.5f), X(9.5f), Y(8.5f), X(9.5f), Y(10.5f), X(6.5f), Y(10.5f), X(6.5f), Y(8.5f), X(4.5f), Y(8.5f), true));
                        break;
                    case "folder":
                        g.DrawPath(pen, Path(X(1.5f), Y(4), X(6), Y(4), X(7.5f), Y(5.5f), X(14.5f), Y(5.5f), X(14.5f), Y(13), X(1.5f), Y(13), true));
                        break;
                    case "refresh":
                        g.DrawArc(pen, X(2.5f), Y(2.5f), 11 * s, 11 * s, -60, 290);
                        L(12.3f, 1.8f, 12.6f, 4.9f); L(12.6f, 4.9f, 9.5f, 5.2f);
                        break;
                    case "play":
                        g.FillPolygon(brush, new[] { new PointF(X(4.5f), Y(2.5f)), new PointF(X(13), Y(8)), new PointF(X(4.5f), Y(13.5f)) });
                        break;
                    case "file":
                        g.DrawPath(pen, Path(X(3.5f), Y(1.5f), X(9.5f), Y(1.5f), X(12.5f), Y(4.5f), X(12.5f), Y(14.5f), X(3.5f), Y(14.5f), X(3.5f), Y(1.5f), true));
                        L(9.5f, 1.5f, 9.5f, 4.5f); L(9.5f, 4.5f, 12.5f, 4.5f);
                        L(6, 8, 10, 8); L(6, 11, 10, 11);
                        break;
                    case "activity":
                        g.DrawLines(pen, new[] { new PointF(X(1), Y(8)), new PointF(X(4.5f), Y(8)), new PointF(X(6.5f), Y(3)), new PointF(X(9.5f), Y(13)), new PointF(X(11.5f), Y(8)), new PointF(X(15), Y(8)) });
                        break;
                    case "gear":
                    {
                        // cog outline: 8 teeth, then the hole
                        var pts = new List<PointF>();
                        const int teeth = 8;
                        for (var i = 0; i < teeth * 4; i++)
                        {
                            var a = (i - 1.5) * Math.PI * 2 / (teeth * 4);
                            var radius = (i % 4 == 0 || i % 4 == 1) ? 7f : 5.3f;
                            pts.Add(new PointF(X(8 + (float)Math.Cos(a) * radius), Y(8 + (float)Math.Sin(a) * radius)));
                        }
                        g.DrawPolygon(pen, pts.ToArray());
                        g.DrawEllipse(pen, X(5.7f), Y(5.7f), 4.6f * s, 4.6f * s);
                        break;
                    }
                    case "sun":
                        g.DrawEllipse(pen, X(5), Y(5), 6 * s, 6 * s);
                        for (var i = 0; i < 8; i++)
                        {
                            var a = i * Math.PI / 4;
                            L(8 + (float)Math.Cos(a) * 5, 8 + (float)Math.Sin(a) * 5, 8 + (float)Math.Cos(a) * 7, 8 + (float)Math.Sin(a) * 7);
                        }
                        break;
                    case "moon":
                        using (var path = new GraphicsPath())
                        {
                            path.AddArc(X(2), Y(2), 12 * s, 12 * s, 60, 260);
                            path.AddArc(X(6), Y(0.5f), 10 * s, 10 * s, 210, -160);
                            g.DrawPath(pen, path);
                        }
                        break;
                    case "search":
                        g.DrawEllipse(pen, X(2), Y(2), 9 * s, 9 * s);
                        L(9.8f, 9.8f, 14, 14);
                        break;
                    case "close":
                        L(4, 4, 12, 12); L(12, 4, 4, 12);
                        break;
                    case "lock":
                        g.DrawArc(pen, X(4.8f), Y(1.8f), 6.4f * s, 7 * s, 180, 180);
                        L(4.8f, 5.3f, 4.8f, 7.5f); L(11.2f, 5.3f, 11.2f, 7.5f);
                        using (var body = Theme.RoundedRect(new RectangleF(X(2.8f), Y(7.2f), 10.4f * s, 7.4f * s), 1.6f * s)) g.DrawPath(pen, body);
                        L(8, 10, 8, 11.8f);
                        break;
                    case "chevron-right":
                        g.DrawLines(pen, new[] { new PointF(X(6), Y(3.5f)), new PointF(X(10.5f), Y(8)), new PointF(X(6), Y(12.5f)) });
                        break;
                    case "chevron-up":
                        g.DrawLines(pen, new[] { new PointF(X(3.5f), Y(10.5f)), new PointF(X(8), Y(6)), new PointF(X(12.5f), Y(10.5f)) });
                        break;
                    case "chevron-down":
                        g.DrawLines(pen, new[] { new PointF(X(3.5f), Y(6)), new PointF(X(8), Y(10.5f)), new PointF(X(12.5f), Y(6)) });
                        break;
                    case "xml":
                        g.DrawLines(pen, new[] { new PointF(X(5), Y(4)), new PointF(X(1.5f), Y(8)), new PointF(X(5), Y(12)) });
                        g.DrawLines(pen, new[] { new PointF(X(11), Y(4)), new PointF(X(14.5f), Y(8)), new PointF(X(11), Y(12)) });
                        L(9.3f, 3, 6.7f, 13);
                        break;
                    case "link":
                        g.DrawArc(pen, X(1.5f), Y(5), 7 * s, 6 * s, 90, 180);
                        g.DrawArc(pen, X(7.5f), Y(5), 7 * s, 6 * s, 270, 180);
                        L(5, 5, 7, 5); L(5, 11, 7, 11); L(9, 5, 11, 5); L(9, 11, 11, 11);
                        L(5.5f, 8, 10.5f, 8);
                        break;
                    case "logo":
                        Theme.FillRounded(g, color, new RectangleF(X(0.5f), Y(0.5f), 15 * s, 15 * s), 3.5f * s);
                        using (var white = new Pen(Color.White, 1.4f * s / 1.2f))
                        {
                            g.DrawRectangle(white, X(3), Y(4), 4.5f * s, 8 * s);
                            g.DrawLine(white, X(7.5f), Y(8), X(10), Y(8));
                        }
                        using (var spark = new SolidBrush(Color.FromArgb(255, 200, 70)))
                            g.FillPolygon(spark, new[] { new PointF(X(12), Y(5)), new PointF(X(12.8f), Y(7.2f)), new PointF(X(15), Y(8)), new PointF(X(12.8f), Y(8.8f)), new PointF(X(12), Y(11)), new PointF(X(11.2f), Y(8.8f)), new PointF(X(9), Y(8)), new PointF(X(11.2f), Y(7.2f)) });
                        break;
                }
            }
            g.SmoothingMode = old;
        }

        static GraphicsPath Path(params object[] points)
        {
            var close = points.Length % 2 == 1 && points[points.Length - 1] is bool b && b;
            var n = (points.Length - (close ? 1 : 0)) / 2;
            var pts = new PointF[n];
            for (var i = 0; i < n; i++) pts[i] = new PointF((float)points[2 * i], (float)points[2 * i + 1]);
            var path = new GraphicsPath();
            path.AddLines(pts);
            if (close) path.CloseFigure();
            return path;
        }
    }
}
#endif
