#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace TiaMcpBridge.App
{
    /// <summary>Shows the full text of a list cell that is cut off, while the mouse is over it (click test, 2026-12-14: a failed change's status ran off the edge).</summary>
    internal static class CellTips
    {
        static readonly ToolTip Tips = new ToolTip { AutoPopDelay = 30000, UseAnimation = false };

        public static void Attach(ListView list)
        {
            string last = null;
            void Show(string text) { if (text != last) { last = text; Tips.SetToolTip(list, text); } }
            list.MouseMove += (s, e) => Show(TextAt(list, e.Location));
            list.MouseLeave += (s, e) => Show(null);
        }

        /// <summary>The text of the cell at this point when it does not fit its column or runs out of the list; else null.</summary>
        internal static string TextAt(ListView list, Point at)
        {
            var hit = list.HitTest(at);
            if (hit.Item == null || hit.SubItem == null) return null;
            var column = hit.Item.SubItems.IndexOf(hit.SubItem);
            if (column < 0 || column >= list.Columns.Count || string.IsNullOrEmpty(hit.SubItem.Text)) return null;
            var left = hit.Item.Bounds.Left;
            for (var i = 0; i < column; i++) left += list.Columns[i].Width;
            var room = Math.Min(list.Columns[column].Width, list.ClientSize.Width - left) - 10;   // the cell's own margins
            return TextRenderer.MeasureText(hit.SubItem.Text, list.Font, Size.Empty, TextFormatFlags.NoPrefix).Width <= room ? null : Wrap(hit.SubItem.Text);
        }

        /// <summary>Lines of at most about <paramref name="width"/> characters, broken at blanks: a tooltip does not wrap by itself.</summary>
        internal static string Wrap(string text, int width = 100)
        {
            var lines = new List<string>();
            foreach (var part in text.Replace("\r", "").Split('\n'))
            {
                var line = "";
                foreach (var word in part.Split(' '))
                {
                    if (line.Length > 0 && line.Length + 1 + word.Length > width) { lines.Add(line); line = word; }
                    else line = line.Length == 0 ? word : line + " " + word;
                }
                lines.Add(line);
            }
            return string.Join("\n", lines);
        }
    }

    /// <summary>Flat button with an optional line icon; "primary" buttons are filled with the accent colour.</summary>
    internal sealed class FlatButton : Control, IThemed
    {
        static readonly ToolTip Tips = new ToolTip();
        bool hover, pressed;

        bool iconOnly;
        public string Icon { get; set; }
        public bool Primary { get; set; }
        public bool IconOnly { get => iconOnly; set { iconOnly = value; UpdateWidth(); Invalidate(); } }

        /// <summary>Changes the hover text (the review switch explains why it cannot be switched off).</summary>
        public string Tooltip { set => Tips.SetToolTip(this, value); }

        public FlatButton(string text, string icon, EventHandler click, string tooltip = null)
        {
            Text = text;
            Icon = icon;
            Font = Theme.Font(9f);
            Height = 32;
            Margin = new Padding(2, 0, 2, 0);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Click += click;
            if (tooltip != null || IconOnly) Tips.SetToolTip(this, tooltip ?? text);
            AccessibleRole = AccessibleRole.PushButton;
            AccessibleName = string.IsNullOrEmpty(text) ? tooltip : text;
            AccessibleDescription = string.IsNullOrEmpty(text) ? null : tooltip;
            UpdateWidth();
        }

        // the keyboard (reviewer, 2026-12-21: a technician on a laptop at the machine): Tab reached every button, but neither Enter
        // nor Space pressed it, and nothing showed which one had the focus
        protected override bool IsInputKey(Keys keyData) => keyData == Keys.Enter || keyData == Keys.Space || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && e.Modifiers == Keys.None && Enabled)
            {
                e.Handled = e.SuppressKeyPress = true;
                OnClick(EventArgs.Empty);
                return;
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        public void SetIcon(string icon, string tooltip = null)
        {
            Icon = icon;
            if (tooltip != null) Tips.SetToolTip(this, tooltip);
            Invalidate();
        }

        protected override void OnTextChanged(EventArgs e)
        {
            // a screen reader reads the text as it is now: "Review: off" was read while the button said on, or Read-only (2026-12-22)
            if (!string.IsNullOrEmpty(Text)) AccessibleName = Text;
            base.OnTextChanged(e);
            UpdateWidth();
            Invalidate();
        }

        void UpdateWidth()
        {
            var textW = IconOnly || string.IsNullOrEmpty(Text) ? 0 : TextRenderer.MeasureText(Text, Font).Width;
            Width = IconOnly ? Theme.Px(34) : Theme.Px(Icon != null ? 42 : 26) + textW;
        }

        // the width comes from the text, which has the screen's size already
        protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); UpdateWidth(); }

        public void ApplyTheme(Palette p) => Invalidate();

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var r = new RectangleF(0.5f, 2.5f, Width - 1, Height - 5);
            Color fore;
            if (Primary)
            {
                var back = !Enabled ? p.Border : pressed ? ControlPaint.Dark(p.Accent, 0.1f) : hover ? ControlPaint.Light(p.Accent, 0.15f) : p.Accent;
                Theme.FillRounded(g, back, r, 6);
                fore = Enabled ? p.AccentText : p.Muted;
            }
            else
            {
                if (Enabled && (hover || pressed)) Theme.FillRounded(g, pressed ? p.AccentSoft : p.Hover, r, 6);
                fore = Enabled ? p.Text : Color.FromArgb(120, p.Muted);
            }
            float x = Theme.Px(8);
            if (Icon != null)
            {
                var size = Theme.Px(16);
                Icons.Draw(g, Icon, new RectangleF(IconOnly ? (Width - size) / 2f : x, (Height - size) / 2f, size, size), Primary ? fore : Enabled ? (hover ? p.Accent : p.Muted) : fore);
                x += Theme.Px(22);
            }
            if (!IconOnly && !string.IsNullOrEmpty(Text))
                TextRenderer.DrawText(g, Text, Font, new Rectangle((int)x, 0, Width - (int)x - 4, Height), fore, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (Focused && ShowFocusCues) Theme.DrawRounded(g, p.Accent, new RectangleF(1.5f, 3.5f, Width - 3, Height - 7), 5, 2f);
        }
    }

    /// <summary>Panel painted with the surface colour and a hairline border at the bottom (or top).</summary>
    internal class Bar : Panel, IThemed
    {
        public bool LineAtTop { get; set; }
        public bool Alt { get; set; }

        public Bar()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Tag = "bar";
        }

        public virtual void ApplyTheme(Palette p)
        {
            BackColor = Alt ? p.SurfaceAlt : p.Surface;
            ForeColor = p.Text;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Current.Border))
            {
                var y = LineAtTop ? 0 : Height - 1;
                e.Graphics.DrawLine(pen, 0, y, Width, y);
            }
        }
    }

    /// <summary>Panel with the surface colour (cards, side bar, tab contents).</summary>
    internal class SurfacePanel : Panel, IThemed
    {
        public bool Alt { get; set; }
        public void ApplyTheme(Palette p) { BackColor = Alt ? p.SurfaceAlt : p.Surface; ForeColor = p.Text; }
    }

    /// <summary>Thin vertical divider between groups of header buttons.</summary>
    internal sealed class VSeparator : Control, IThemed
    {
        public VSeparator() { Width = 1; Height = 22; Margin = new Padding(8, 5, 8, 0); SetStyle(ControlStyles.Selectable, false); TabStop = false; }
        public void ApplyTheme(Palette p) { BackColor = p.Border; }
    }

    /// <summary>Logo, product name and the open project in the header.</summary>
    internal sealed class Brand : Control, IThemed
    {
        string project;
        public Brand()
        {
            SetStyle(ControlStyles.Selectable, false); TabStop = false;   // only shows: Tab passes it
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Transparent;
        }

        public string Project { get => project; set { project = value; Invalidate(); } }
        public void ApplyTheme(Palette p) => Invalidate();

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int logo = Theme.Px(28), left = Theme.Px(38), top = (Height - logo) / 2;
            Icons.Draw(g, "logo", new RectangleF(0, top, logo, logo), p.Accent);
            if (string.IsNullOrEmpty(project))
                TextRenderer.DrawText(g, "TIA MCP Bridge", Theme.Semibold(11f), new Rectangle(left, 0, Width - left, Height), p.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            else
            {
                TextRenderer.DrawText(g, "TIA MCP Bridge", Theme.Semibold(10.5f), new Point(left, top - Theme.Px(3)), p.Text, TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, project, Theme.Font(8.5f), new Rectangle(left, top + Theme.Px(16), Width - left - 2, Theme.Px(16)), p.Muted, TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
    }

    /// <summary>"● Connected · V20 · Line1" pill.</summary>
    internal sealed class StatusPill : Control, IThemed
    {
        public enum State { Offline, Busy, Connected, Error }
        State state;

        public StatusPill()
        {
            SetStyle(ControlStyles.Selectable, false); TabStop = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Font = Theme.Font(8.5f);
            Height = 26;
            Margin = new Padding(6, 3, 6, 0);
        }

        public void Set(State s, string text)
        {
            state = s;
            Text = text;
            UpdateWidth();
            Invalidate();
        }

        void UpdateWidth() => Width = TextRenderer.MeasureText(Text ?? "", Font).Width + Theme.Px(34);

        protected override void ScaleControl(SizeF factor, BoundsSpecified specified) { base.ScaleControl(factor, specified); UpdateWidth(); }

        public void ApplyTheme(Palette p) => Invalidate();

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Theme.FillRounded(g, p.SurfaceAlt, r, Height / 2f);
            Theme.DrawRounded(g, p.Border, r, Height / 2f);
            var dot = state == State.Connected ? p.Success : state == State.Busy ? p.Warning : state == State.Error ? p.Error : p.Muted;
            using (var b = new SolidBrush(dot)) g.FillEllipse(b, Theme.Px(11), (Height - Theme.Px(8)) / 2f, Theme.Px(8), Theme.Px(8));
            TextRenderer.DrawText(g, Text, Font, new Rectangle(Theme.Px(24), 0, Width - Theme.Px(28), Height), p.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>Notice with an accent stripe and a close button.</summary>
    internal sealed class Banner : Panel, IThemed
    {
        readonly Label text;
        readonly FlatButton close;

        public Banner()
        {
            Height = 36;
            Padding = new Padding(16, 0, 8, 0);
            text = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Font(9f), UseMnemonic = false, Tag = "theme:skip" };
            close = new FlatButton("", "close", (s, e) => Visible = false, "Hide") { IconOnly = true, Dock = DockStyle.Right, Width = 32 };
            Controls.Add(text);
            Controls.Add(close);
        }

        public string Message { get => text.Text; set => text.Text = value; }

        public void ApplyTheme(Palette p)
        {
            BackColor = p.Banner;
            text.BackColor = p.Banner;
            text.ForeColor = p.BannerText;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var b = new SolidBrush(Theme.Current.Accent)) e.Graphics.FillRectangle(b, 0, 0, 4, Height);
        }
    }

    /// <summary>Text box with a rounded border, a search icon and a placeholder.</summary>
    internal sealed class SearchBox : Panel, IThemed
    {
        readonly Label placeholder;   // only where there is no native cue banner (Mono)
        bool focused;
        public TextBox Box { get; }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        public SearchBox(string hint)
        {
            Height = 32;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Box = new TextBox { BorderStyle = BorderStyle.None, Font = Theme.Font(9.5f), Tag = "theme:skip", AccessibleName = hint };
            Box.GotFocus += (s, e) => { focused = true; Invalidate(); };
            Box.LostFocus += (s, e) => { focused = false; Invalidate(); };
            Controls.Add(Box);
            Click += (s, e) => Box.Focus();
            if (Tia.OpennessLocator.IsWindows)
            {
                // the native "cue banner" of the Windows edit control: grey hint text while the box is empty
                Box.HandleCreated += (s, e) => { try { SendMessage(Box.Handle, 0x1501, (IntPtr)1, hint); } catch { /* old Windows */ } };
                return;
            }
            placeholder = new Label { Text = hint, AutoSize = false, Font = Theme.Font(9.5f), Cursor = Cursors.IBeam, Tag = "theme:skip", UseMnemonic = false };
            placeholder.Click += (s, e) => Box.Focus();
            Box.TextChanged += (s, e) => placeholder.Visible = Box.TextLength == 0;
            Controls.Add(placeholder);
            placeholder.BringToFront();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Box == null) return;   // layout runs while the constructor sets the size
            var h = Math.Max(Box.PreferredHeight, Font.Height + 2);
            var top = (Height - h) / 2;
            Box.SetBounds(Theme.Px(32), top, Math.Max(10, Width - Theme.Px(40)), h);
            placeholder?.SetBounds(Theme.Px(32), top, Math.Max(10, Width - Theme.Px(40)), h);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            PerformLayout();
        }

        public void ApplyTheme(Palette p)
        {
            var parentBack = Parent?.BackColor ?? p.Surface;
            BackColor = parentBack;
            Box.BackColor = p.Surface;
            Box.ForeColor = p.Text;
            if (placeholder != null)
            {
                placeholder.BackColor = p.Surface;
                placeholder.ForeColor = p.Muted;
            }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            Theme.FillRounded(g, p.Surface, r, 7);
            Theme.DrawRounded(g, focused ? p.Accent : p.Border, r, 7, focused ? 1.5f : 1f);
            Icons.Draw(g, "search", new RectangleF(Theme.Px(10), (Height - Theme.Px(14)) / 2f, Theme.Px(14), Theme.Px(14)), p.Muted, 1.5f);
        }
    }

    /// <summary>A page of a <see cref="TabHost"/>.</summary>
    internal sealed class DocPage : Panel
    {
        public DocPage(string title) { Text = title; Dock = DockStyle.Fill; Visible = false; }
        public string ToolTipText { get; set; }
        public bool Closable { get; set; } = true;
        /// <summary>The file shown, and where the page is from when there is none: they tell tabs of the same name apart.</summary>
        public string File { get; set; }
        public string Place { get; set; }
        /// <summary>What the status bar says while this page is in front (a compare's result), or null.</summary>
        public string Status { get; set; }
        /// <summary>The tab's text: the title, with its place when another tab has the same.</summary>
        public string Shown { get; internal set; }
    }

    /// <summary>Flat tab strip (accent underline, close buttons) with the page content below.</summary>
    internal sealed class TabHost : Panel, IThemed
    {
        readonly Strip strip;
        readonly Panel body;
        readonly List<DocPage> pages = new List<DocPage>();
        DocPage selected;

        public event Action<DocPage, MouseEventArgs> TabMouseUp;
        public event Action<DocPage> CloseRequested;
        public event Action<DocPage> SelectedChanged;

        public TabHost(bool compact = false)
        {
            strip = new Strip(this) { Dock = DockStyle.Top, Height = compact ? 32 : 36, TabStop = false };   // a Tab stop once it has tabs
            body = new Panel { Dock = DockStyle.Fill };
            Controls.Add(body);
            Controls.Add(strip);
        }

        public IReadOnlyList<DocPage> Pages => pages;
        public int Count => pages.Count;

        public DocPage Add(DocPage page)
        {
            pages.Add(page);
            body.Controls.Add(page);
            page.TextChanged += (s, e) => NameTabs();
            NameTabs();
            strip.TabStop = true;
            Selected = page;
            return page;
        }

        void NameTabs()
        {
            var places = ProjectTree.TabPlaces(pages.Select(p => (p.Text, p.File, p.Place)).ToList());
            for (var i = 0; i < pages.Count; i++) pages[i].Shown = pages[i].Text + (places[i] == null ? "" : " · " + places[i]);
            strip.Invalidate();
        }

        public void Remove(DocPage page)
        {
            var index = pages.IndexOf(page);
            if (index < 0) return;
            pages.Remove(page);
            body.Controls.Remove(page);
            NameTabs();
            strip.TabStop = pages.Count > 0;
            if (selected == page) Selected = pages.Count == 0 ? null : pages[Math.Min(index, pages.Count - 1)];
            strip.Invalidate();
        }

        public DocPage Selected
        {
            get => selected;
            set
            {
                if (selected == value) return;
                selected = value;
                foreach (var p in pages) p.Visible = p == value;
                strip.Invalidate();
                SelectedChanged?.Invoke(value);
            }
        }

        public void ApplyTheme(Palette p)
        {
            BackColor = p.Surface;
            body.BackColor = p.Surface;
            strip.Invalidate();
        }

        sealed class Strip : Control
        {
            readonly TabHost host;
            readonly ToolTip tips = new ToolTip();
            int hover = -1;
            bool hoverClose;
            string lastTip;

            public Strip(TabHost host)
            {
                this.host = host;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                Font = Theme.Font(9f);
            }

            List<(DocPage page, Rectangle tab, Rectangle close)> TabLayout()
            {
                var result = new List<(DocPage, Rectangle, Rectangle)>();
                var widths = host.pages.Select(p => Math.Min(Theme.Px(260), TextRenderer.MeasureText(p.Shown ?? p.Text ?? "", Theme.Semibold(9f)).Width + Theme.Px(p.Closable ? 46 : 28))).ToList();
                var total = widths.Sum();
                var available = Math.Max(100, Width - 12);
                var scale = total > available ? (float)available / total : 1f;
                var x = 8;
                for (var i = 0; i < host.pages.Count; i++)
                {
                    var w = Math.Max(Theme.Px(70), (int)(widths[i] * scale));
                    var tab = new Rectangle(x, 4, w, Height - 4);
                    var close = host.pages[i].Closable ? new Rectangle(tab.Right - Theme.Px(26), tab.Y + (tab.Height - Theme.Px(18)) / 2, Theme.Px(18), Theme.Px(18)) : Rectangle.Empty;
                    result.Add((host.pages[i], tab, close));
                    x += w + 2;
                }
                return result;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var p = Theme.Current;
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(p.Surface);
                using (var border = new Pen(p.Border)) g.DrawLine(border, 0, Height - 1, Width, Height - 1);
                var layout = TabLayout();
                for (var i = 0; i < layout.Count; i++)
                {
                    var (page, tab, close) = layout[i];
                    var active = page == host.selected;
                    if (!active && i == hover) Theme.FillRounded(g, p.Hover, new RectangleF(tab.X, tab.Y + 2, tab.Width, tab.Height - 6), 6);
                    var textRect = new Rectangle(tab.X + Theme.Px(12), tab.Y, tab.Width - Theme.Px(page.Closable ? 40 : 24), tab.Height - 2);
                    TextRenderer.DrawText(g, page.Shown ?? page.Text, active ? Theme.Semibold(9f) : Font, textRect, active ? p.Text : p.Muted,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    if (active) using (var b = new SolidBrush(p.Accent)) g.FillRectangle(b, tab.X + 8, Height - 3, tab.Width - 16, 3);
                    if (active && Focused && ShowFocusCues) Theme.DrawRounded(g, p.Accent, new RectangleF(tab.X + 1.5f, tab.Y + 2.5f, tab.Width - 3, tab.Height - 8), 5, 2f);
                    if (page.Closable && (active || i == hover))
                    {
                        if (i == hover && hoverClose) Theme.FillRounded(g, p.Hover, close, 4);
                        Icons.Draw(g, "close", new RectangleF(close.X + Theme.Px(3), close.Y + Theme.Px(3), Theme.Px(12), Theme.Px(12)), p.Muted, 1.4f);
                    }
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                var layout = TabLayout();
                var index = layout.FindIndex(t => t.tab.Contains(e.Location));
                var onClose = index >= 0 && layout[index].close.Contains(e.Location);
                if (index != hover || onClose != hoverClose) { hover = index; hoverClose = onClose; Invalidate(); }
                var tip = index >= 0 ? layout[index].page.ToolTipText : null;
                if (tip != lastTip) { tips.SetToolTip(this, tip); lastTip = tip; }
            }

            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = -1; hoverClose = false; Invalidate(); }

            // the keyboard (2026-12-21): Tab stops on the strip, the arrow keys choose a tab, Ctrl+F4 or Ctrl+W closes it
            protected override bool IsInputKey(Keys keyData) =>
                keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Home || keyData == Keys.End || base.IsInputKey(keyData);

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                var pages = host.pages;
                if (pages.Count == 0) return;
                var at = Math.Max(0, pages.IndexOf(host.selected));
                var to = e.KeyCode == Keys.Left ? Math.Max(0, at - 1) : e.KeyCode == Keys.Right ? Math.Min(pages.Count - 1, at + 1)
                       : e.KeyCode == Keys.Home ? 0 : e.KeyCode == Keys.End ? pages.Count - 1 : -1;
                if (to >= 0 && e.Modifiers == Keys.None) { host.Selected = pages[to]; e.Handled = true; return; }
                if (e.Control && (e.KeyCode == Keys.F4 || e.KeyCode == Keys.W) && host.selected != null && host.selected.Closable)
                {
                    host.CloseRequested?.Invoke(host.selected);
                    e.Handled = true;
                }
            }

            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                var layout = TabLayout();
                var index = layout.FindIndex(t => t.tab.Contains(e.Location));
                if (index < 0) return;
                var (page, _, close) = layout[index];
                if (e.Button == MouseButtons.Left)
                {
                    if (page.Closable && close.Contains(e.Location)) host.CloseRequested?.Invoke(page);
                    else host.Selected = page;
                }
                else if (e.Button == MouseButtons.Middle && page.Closable) host.CloseRequested?.Invoke(page);
                host.TabMouseUp?.Invoke(page, e);
            }
        }
    }

    /// <summary>A change mark in the tree: a label pill ("changed", "new") for an item, or a dot for a folder that contains changes.</summary>
    internal sealed class TreeMark
    {
        public string Label { get; set; }
        public Color Color { get; set; }
        public bool Dot { get; set; }
    }

    /// <summary>Project tree drawn in a modern style: chevrons, badges, muted details, rounded selection.</summary>
    internal sealed class ModernTree : TreeView, IThemed
    {
        static int IndentPx => Theme.Px(16);

        /// <summary>Change marks (what Claude changed); null for no mark.</summary>
        public Func<TreeNode, TreeMark> MarkOf { get; set; }

        internal static Color Blend(Color a, Color b, float t) =>
            Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

        public ModernTree()
        {
            DrawMode = TreeViewDrawMode.OwnerDrawAll;
            ShowLines = false;
            ShowPlusMinus = false;
            ShowRootLines = false;
            FullRowSelect = true;
            HotTracking = true;
            ItemHeight = 26;
            Indent = IndentPx;
            BorderStyle = BorderStyle.None;
            Font = Theme.Font(9f);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void ApplyTheme(Palette p)
        {
            BackColor = p.Surface;
            ForeColor = p.Text;
            Invalidate();
        }

        int ChevronX(TreeNode n) => Theme.Px(6) + n.Level * IndentPx;

        /// <summary>A click there folds the node in OnNodeMouseClick.</summary>
        internal bool OnChevron(TreeNode n, int x) => n.Nodes.Count > 0 && x >= ChevronX(n) - 2 && x <= ChevronX(n) + Theme.Px(16);

        protected override void OnNodeMouseClick(TreeNodeMouseClickEventArgs e)
        {
            if (e.Button == MouseButtons.Left && OnChevron(e.Node, e.X))
            {
                if (e.Node.IsExpanded) e.Node.Collapse(); else e.Node.Expand();
            }
            base.OnNodeMouseClick(e);
        }

        protected override void OnDrawNode(DrawTreeNodeEventArgs e)
        {
            if (e.Bounds.Height <= 0 || e.Node == null) return;
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var row = new Rectangle(0, e.Bounds.Y, ClientSize.Width, e.Bounds.Height);
            using (var back = new SolidBrush(p.Surface)) g.FillRectangle(back, row);
            var selected = (e.State & TreeNodeStates.Selected) != 0;
            var hot = (e.State & TreeNodeStates.Hot) != 0;
            if (selected) Theme.FillRounded(g, Focused ? p.AccentSoft : p.Hover, new RectangleF(4, row.Y + 1, row.Width - 8, row.Height - 2), 6);
            else if (hot) Theme.FillRounded(g, p.Hover, new RectangleF(4, row.Y + 1, row.Width - 8, row.Height - 2), 6);

            var x = ChevronX(e.Node);
            if (e.Node.Nodes.Count > 0)
                Icons.Draw(g, e.Node.IsExpanded ? "chevron-down" : "chevron-right", new RectangleF(x, row.Y + (row.Height - Theme.Px(14)) / 2f, Theme.Px(14), Theme.Px(14)), p.Muted, 1.5f);
            x += Theme.Px(18);
            if (ImageList != null && !string.IsNullOrEmpty(e.Node.ImageKey) && ImageList.Images.ContainsKey(e.Node.ImageKey))
            {
                g.DrawImage(ImageList.Images[e.Node.ImageKey], x, row.Y + (row.Height - Theme.Px(16)) / 2, Theme.Px(16), Theme.Px(16));
                x += Theme.Px(22);
            }

            string name = e.Node.Text, detail = null;
            if (e.Node.Tag is TreeItem item) { name = item.Name; detail = item.Detail; }
            var fore = e.Node.ForeColor.IsEmpty ? p.Text : Theme.MapFore(e.Node.ForeColor);
            var font = e.Node.Level <= 1 ? Theme.Semibold(9f) : Font;
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            var nameSize = TextRenderer.MeasureText(g, name, font, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (!e.Node.BackColor.IsEmpty)   // search match
                Theme.FillRounded(g, p.Highlight, new RectangleF(x - 3, row.Y + 4, nameSize.Width + 4, row.Height - 8), 4);
            // change mark at the right end of the row
            var mark = MarkOf?.Invoke(e.Node);
            var markWidth = 0;
            if (mark != null && !string.IsNullOrEmpty(mark.Label))
            {
                var labelFont = Theme.Semibold(7.5f);
                var size = TextRenderer.MeasureText(g, mark.Label, labelFont, Size.Empty, TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                markWidth = size.Width + Theme.Px(14);
                var pill = new RectangleF(row.Width - markWidth - 6, row.Y + 5, markWidth, row.Height - 10);
                Theme.FillRounded(g, Blend(p.Surface, mark.Color, p.Dark ? 0.28f : 0.18f), pill, (row.Height - 10) / 2f);
                TextRenderer.DrawText(g, mark.Label, labelFont, Rectangle.Round(pill), mark.Color,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                markWidth += 10;
            }
            var nameRect = new Rectangle(x, row.Y, Math.Max(10, row.Width - x - 6 - markWidth), row.Height);
            TextRenderer.DrawText(g, name, font, nameRect, e.Node.BackColor.IsEmpty ? fore : p.HighlightText, flags);
            if (mark != null && mark.Dot)
            {
                var dx = Math.Min(x + nameSize.Width + 4, row.Width - 14);
                using (var dot = new SolidBrush(mark.Color)) g.FillEllipse(dot, dx, row.Y + row.Height / 2f - 3.5f, 7, 7);
                nameSize.Width += 12;
            }
            if (!string.IsNullOrEmpty(detail) && x + nameSize.Width + 8 < row.Width - markWidth)
                TextRenderer.DrawText(g, detail, Theme.Font(8.25f), new Rectangle(x + nameSize.Width + 6, row.Y, row.Width - x - nameSize.Width - 10 - markWidth, row.Height), p.Muted, flags);
        }
    }

    /// <summary>Start page: title and four cards explaining what the app does.</summary>
    internal sealed class WelcomeView : Control, IThemed
    {
        static readonly (string icon, string title, string text)[] Cards =
        {
            ("folder", "Browse the project", "Double-click a block, data type or tag table in the tree. The search box filters by name."),
            ("file", "LAD, FBD, SCL, STL, GRAPH", "Diagrams like in TIA Portal. Click a network title to fold it; Ctrl + mouse wheel zooms."),
            ("link", "Cross-references", "Click any operand to see where it is read or written. Double-click a result to jump there."),
            ("activity", "Changes by Claude", "Ask Claude in Claude Desktop, then press Refresh. Activity & backups shows every change and lets you restore."),
        };

        public WelcomeView()
        {
            SetStyle(ControlStyles.Selectable, false); TabStop = false;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Fill;
        }

        public void ApplyTheme(Palette p) { BackColor = p.Window; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(p.Window);
            var left = Theme.Px(40);
            var y = Theme.Px(36);
            Icons.Draw(g, "logo", new RectangleF(left, y, Theme.Px(36), Theme.Px(36)), p.Accent);
            TextRenderer.DrawText(g, "TIA MCP Bridge", Theme.Semibold(20f), new Point(left + Theme.Px(48), y - 2), p.Text, TextFormatFlags.NoPrefix);
            y += Theme.Px(52);
            TextRenderer.DrawText(g, "Your TIA Portal project at a glance. Claude makes the changes from Claude Desktop; this window shows them.",
                Theme.Font(10f), new Rectangle(left, y, Math.Max(200, Width - 2 * left), Theme.Px(44)), p.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            y += Theme.Px(52);

            var gap = Theme.Px(16);
            var columns = Width > Theme.Px(820) ? 2 : 1;
            var cardW = Math.Min(Theme.Px(420), (Width - 2 * left - gap * (columns - 1)) / columns);
            var cardH = Theme.Px(108);
            for (var i = 0; i < Cards.Length; i++)
            {
                var col = i % columns;
                var row = i / columns;
                var r = new Rectangle(left + col * (cardW + gap), y + row * (cardH + gap), cardW, cardH);
                Theme.FillRounded(g, p.Surface, r, 10);
                Theme.DrawRounded(g, p.Border, new RectangleF(r.X + 0.5f, r.Y + 0.5f, r.Width - 1, r.Height - 1), 10);
                Theme.FillRounded(g, p.AccentSoft, new RectangleF(r.X + Theme.Px(16), r.Y + Theme.Px(18), Theme.Px(32), Theme.Px(32)), 8);
                Icons.Draw(g, Cards[i].icon, new RectangleF(r.X + Theme.Px(24), r.Y + Theme.Px(26), Theme.Px(16), Theme.Px(16)), p.Accent, 1.6f);
                TextRenderer.DrawText(g, Cards[i].title, Theme.Semibold(10f), new Point(r.X + Theme.Px(62), r.Y + Theme.Px(18)), p.Text, TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, Cards[i].text, Theme.Font(9f), new Rectangle(r.X + Theme.Px(62), r.Y + Theme.Px(42), r.Width - Theme.Px(76), r.Height - Theme.Px(50)), p.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
        }
    }
}
#endif
