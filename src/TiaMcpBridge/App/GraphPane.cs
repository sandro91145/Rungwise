#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.App
{
    /// <summary>
    /// GRAPH block like TIA Portal's single step view: a navigation pane on the left (permanent pre-instructions,
    /// the sequence as a small clickable chart, permanent post-instructions, alarms) and, on the right, the selected step
    /// with its actions, interlock and supervision plus the transitions after it.
    /// </summary>
    internal sealed class GraphPane : UserControl, IThemed
    {
        readonly BlockDocument block;
        readonly List<GraphSection> sections;
        readonly Panel nav;
        readonly List<NavChart> charts = new List<NavChart>();
        readonly List<NavRow> rows = new List<NavRow>();
        bool fullView;

        Dictionary<string, DiffKind> marks;

        /// <summary>Changed steps / transitions: outlined in the navigation chart and marked on the right.</summary>
        public Dictionary<string, DiffKind> Marks
        {
            get => marks;
            set
            {
                marks = value;
                foreach (var c in charts) c.Marks = value;
                Canvas.Marks = value;
            }
        }

        public DiagramCanvas Canvas { get; }
        public string Selected { get; private set; }
        public event Action SelectionChanged;

        public GraphPane(BlockDocument block)
        {
            this.block = block;
            sections = GraphLayout.Sections(block);
            Canvas = new DiagramCanvas { Dock = DockStyle.Fill };
            nav = new Panel { Dock = DockStyle.Left, Width = 320, Padding = new Padding(0, 0, 1, 0) };
            var splitter = new Splitter { Dock = DockStyle.Left, Width = 5, MinSize = 160 };

            var g = block.Graph;
            var preCount = g.PreOperations.Count(GraphLayout.HasLogic);
            var postCount = g.PostOperations.Count(GraphLayout.HasLogic);
            var alarms = GraphLayout.SupervisedSteps(block);

            // the sequences fill the middle; the other groups sit above and below it, like in TIA Portal
            var seqHeader = new GroupHeader("Sequences", g.Sequences.Count);
            var seqBody = new Panel { Dock = DockStyle.Fill };
            foreach (var seq in g.Sequences.AsEnumerable().Reverse())
            {
                var chart = new NavChart(seq) { Dock = g.Sequences.Count == 1 ? DockStyle.Fill : DockStyle.Top, Height = 320 };
                chart.SelectionRequested += key => Select(key);
                charts.Add(chart);
                seqBody.Controls.Add(chart);
                seqBody.Controls.Add(new NavTitle(seq.Index + ": " + (string.IsNullOrWhiteSpace(seq.Title) ? "<sequence>" : seq.Title)) { Dock = DockStyle.Top });
            }
            seqHeader.Toggled += open => seqBody.Visible = open;

            var pre = Group("Permanent pre-instructions", preCount, "PRE", g.PreOperations.Where(GraphLayout.HasLogic)
                .Select(n => ("Pre-instruction " + n.Index + (string.IsNullOrWhiteSpace(n.Title) ? "" : ":  " + n.Title), "PRE")), DockStyle.Top);
            var post = Group("Permanent post-instructions", postCount, "POST", g.PostOperations.Where(GraphLayout.HasLogic)
                .Select(n => ("Post-instruction " + n.Index + (string.IsNullOrWhiteSpace(n.Title) ? "" : ":  " + n.Title), "POST")), DockStyle.Bottom);
            var alarm = Group("Alarms (supervisions)", alarms.Count, null, alarms
                .Select(s => ("S" + s.Number + "  " + s.Name, "S" + s.Number)), DockStyle.Bottom);

            // WinForms docks the last added control first (outermost), so add from the inside out:
            // top:    Navigation, pre header, pre rows, Sequences header, [chart fills the rest]
            // bottom: post header, post rows, alarms header, alarm rows
            nav.Controls.Add(seqBody);
            nav.Controls.Add(seqHeader);
            nav.Controls.Add(pre.body);
            nav.Controls.Add(pre.header);
            nav.Controls.Add(new NavTitle("Navigation") { Dock = DockStyle.Top, Bold = true });
            nav.Controls.Add(post.header);
            nav.Controls.Add(post.body);
            nav.Controls.Add(alarm.header);
            nav.Controls.Add(alarm.body);

            Controls.Add(Canvas);
            Controls.Add(splitter);
            Controls.Add(nav);

            var first = g.Sequences.SelectMany(s => s.Steps).FirstOrDefault(s => s.Init) ?? g.Sequences.SelectMany(s => s.Steps).OrderBy(s => s.Number).FirstOrDefault();
            if (first != null) Select("S" + first.Number);
            else if (preCount > 0) Select("PRE");
            else Canvas.View = new BlockView(block);
        }

        /// <summary>A group of the navigation: header plus its rows (pre/post instructions, alarms).</summary>
        (GroupHeader header, Panel body) Group(string title, int count, string headerKey, IEnumerable<(string text, string key)> items, DockStyle dock)
        {
            var header = new GroupHeader(title, count) { Dock = dock };
            var body = new Panel { Dock = dock, Visible = false };
            var list = items.ToList();
            foreach (var (text, key) in list.AsEnumerable().Reverse())
            {
                var row = new NavRow(text, key) { Dock = DockStyle.Top };
                row.Click += (s, e) => Select(key);
                rows.Add(row);
                body.Controls.Add(row);
            }
            body.Height = Math.Min(list.Count, 6) * NavRow.RowHeight + 4;
            header.Toggled += open => body.Visible = open && list.Count > 0;
            if (count == 0) header.Enabled = false;
            return (header, body);
        }

        /// <summary>Shows a step (with its transitions), a transition (with its step) or PRE / POST.</summary>
        public void Select(string key, string highlight = null)
        {
            if (fullView) SetFullView(false);
            Selected = key;
            var parts = GraphLayout.SelectionView(block, key);
            Canvas.View = parts.Count > 0 ? new BlockView(block, parts) : new BlockView(block);
            Canvas.Highlight = highlight;
            Canvas.AutoScrollPosition = Point.Empty;
            var shown = GraphLayout.SelectionKeys(block, key);
            foreach (var c in charts) c.Select(key, shown);
            foreach (var r in rows) r.Selected = r.Key == key;
            SelectionChanged?.Invoke();
        }

        public bool FullView
        {
            get => fullView;
            set => SetFullView(value);
        }

        void SetFullView(bool on)
        {
            fullView = on;
            nav.Visible = !on;
            if (on) Canvas.View = new BlockView(block);
            else if (Selected != null) Select(Selected, Canvas.Highlight);
        }

        /// <summary>Cross-reference jump: section numbering as in the full view.</summary>
        public void ShowNetwork(int network, string operand)
        {
            if (fullView || network < 1 || network > sections.Count) { Canvas.ShowNetwork(network, operand); return; }
            var key = sections[network - 1].Key;
            if (key == null || key.StartsWith("CHART", StringComparison.Ordinal))
            {
                SetFullView(true);
                Canvas.ShowNetwork(network, operand);
                return;
            }
            Select(key, operand);
        }

        public void ApplyTheme(Palette p)
        {
            nav.BackColor = p.Surface;
            BackColor = p.Border;
            Invalidate(true);
        }
    }

    /// <summary>The small sequence chart of the navigation; a click on a step or transition selects it.</summary>
    internal sealed class NavChart : Panel, IThemed
    {
        readonly Diagram diagram;
        readonly List<GraphHit> hits = new List<GraphHit>();
        DiagramPainter painter;
        Palette painted;
        string selected, hover;
        HashSet<string> shown = new HashSet<string>();
        Dictionary<string, DiffKind> marks;

        public Dictionary<string, DiffKind> Marks { get => marks; set { marks = value; Invalidate(); } }

        public event Action<string> SelectionRequested;

        public NavChart(GraphSequence seq)
        {
            diagram = GraphLayout.NavigationChart(seq, hits);
            AutoScroll = true;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoScrollMinSize = new Size((int)((diagram.Width + 8) * Theme.UiScale), (int)((diagram.Height + 8) * Theme.UiScale));
            BackColor = Theme.Current.Surface;
        }

        /// <summary>The clicked step/transition (framed) and everything shown with it (shaded).</summary>
        public void Select(string key, HashSet<string> alsoShown)
        {
            selected = key;
            shown = alsoShown ?? new HashSet<string>();
            Invalidate();
            ScrollToSelected();
        }

        void ScrollToSelected()
        {
            var hit = hits.FirstOrDefault(h => h.Key == selected);
            if (hit == null || ClientSize.Height == 0) return;
            var top = -AutoScrollPosition.Y;
            var f = Theme.UiScale;
            if (hit.Y * f < top || (hit.Y + hit.H) * f > top + ClientSize.Height)
                AutoScrollPosition = new Point(-AutoScrollPosition.X, (int)Math.Max(0, hit.Y * f - ClientSize.Height / 3f));
        }

        GraphHit HitAt(Point p)
        {
            var x = (p.X - AutoScrollPosition.X) / Theme.UiScale;
            var y = (p.Y - AutoScrollPosition.Y) / Theme.UiScale;
            // a step wins over the transition below it when both are hit
            return hits.FirstOrDefault(h => h.Key[0] == 'S' && h.Contains(x, y)) ?? hits.FirstOrDefault(h => h.Contains(x, y));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var key = HitAt(e.Location)?.Key;
            if (key == hover) return;
            hover = key;
            Cursor = key != null ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = null;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            var key = HitAt(e.Location)?.Key;
            if (key != null) SelectionRequested?.Invoke(key);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var p = Theme.Current;
            if (painter == null || painted != p) { painter?.Dispose(); painter = new DiagramPainter(p); painted = p; }
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
            g.ScaleTransform(Theme.UiScale, Theme.UiScale);
            foreach (var h in hits)
            {
                // the selected step and its transitions are marked, like TIA Portal's frame
                var isSelected = h.Key == selected;
                var isShown = shown.Contains(h.Key);
                if (!isSelected && !isShown && h.Key != hover) continue;
                var r = new RectangleF(h.X - 3, h.Y - 3, h.W + 6, h.H + 6);
                Theme.FillRounded(g, isSelected || isShown ? p.AccentSoft : p.Hover, r, 4);
                if (isSelected) Theme.DrawRounded(g, p.Accent, r, 4, 1.4f);
            }
            painter.Paint(g, diagram, 0, 0);
            if (marks != null)
                foreach (var h in hits)
                    if (marks.TryGetValue(h.Key, out var kind) && kind != DiffKind.Same)
                        Theme.DrawRounded(g, DiagramCanvas.MarkColor(kind, p), new RectangleF(h.X - 2, h.Y - 2, h.W + 4, h.H + 4), 3, 2f);
        }

        public void ApplyTheme(Palette p)
        {
            BackColor = p.Surface;
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) painter?.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Header of a navigation group: chevron, title and count; a click folds it.</summary>
    internal sealed class GroupHeader : Control, IThemed
    {
        bool open = true, hover;
        readonly int count;
        public event Action<bool> Toggled;

        public GroupHeader(string title, int count)
        {
            Text = title;
            this.count = count;
            Height = 30;
            Font = Theme.Semibold(9f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            // groups other than the sequences start closed, like TIA Portal
            open = title == "Sequences";
        }

        protected override void OnCreateControl()
        {
            base.OnCreateControl();
            Toggled?.Invoke(open);
        }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            if (!Enabled) return;
            open = !open;
            Toggled?.Invoke(open);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.Clear(hover && Enabled ? p.Hover : p.SurfaceAlt);
            using (var line = new Pen(p.Border)) g.DrawLine(line, 0, Height - 1, Width, Height - 1);
            var color = Enabled ? p.Text : p.Muted;
            Icons.Draw(g, open && Enabled ? "chevron-down" : "chevron-right", new RectangleF(Theme.Px(8), (Height - Theme.Px(12)) / 2f, Theme.Px(12), Theme.Px(12)), p.Muted, 1.6f);
            TextRenderer.DrawText(g, Text + "  (" + count + ")", Font, new Rectangle(Theme.Px(26), 0, Width - Theme.Px(30), Height), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        public void ApplyTheme(Palette p) => Invalidate();
    }

    /// <summary>A clickable row of a navigation group.</summary>
    internal sealed class NavRow : Control, IThemed
    {
        public const int RowHeight = 26;
        bool hover, selected;
        public string Key { get; }

        public NavRow(string text, string key)
        {
            Text = text;
            Key = key;
            Height = RowHeight;
            Font = Theme.Font(9f);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public bool Selected { get => selected; set { selected = value; Invalidate(); } }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            e.Graphics.Clear(selected ? p.AccentSoft : hover ? p.Hover : p.Surface);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(Theme.Px(28), 0, Width - Theme.Px(32), Height), p.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        public void ApplyTheme(Palette p) => Invalidate();
    }

    /// <summary>Plain title line of the navigation.</summary>
    internal sealed class NavTitle : Control, IThemed
    {
        public bool Bold { get; set; }

        public NavTitle(string text)
        {
            Text = text;
            Height = 26;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            e.Graphics.Clear(p.Surface);
            TextRenderer.DrawText(e.Graphics, Text, Bold ? Theme.Semibold(9.5f) : Theme.Font(8.5f), new Rectangle(Theme.Px(Bold ? 10 : 14), 0, Width - Theme.Px(16), Height),
                Bold ? p.Text : p.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        public void ApplyTheme(Palette p) => Invalidate();
    }
}
#endif
