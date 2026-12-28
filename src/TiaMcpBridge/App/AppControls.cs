#if NETFRAMEWORK
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.App
{
    /// <summary>Runs every Openness call on one background STA thread, one at a time, so the window never blocks.</summary>
    internal sealed class TiaWorker : IDisposable
    {
        readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        readonly Thread thread;
        readonly Control ui;

        public TiaSession Session { get; } = new TiaSession();
        public bool Busy { get; private set; }
        /// <summary>What is being done now, in words for the person who waits ("reading the project"), or null.</summary>
        public string Doing => doing;
        volatile string doing;

        public TiaWorker(Control ui)
        {
            this.ui = ui;
            thread = new Thread(() =>
            {
                foreach (var job in queue.GetConsumingEnumerable())
                {
                    try { job(); } catch (Exception e) { Log.Error("TIA worker: " + e); }
                }
            }) { IsBackground = true, Name = "TIA worker" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        /// <summary>Runs work on the TIA thread, then onDone (or onError) on the UI thread.</summary>
        public void Run<T>(Func<TiaSession, T> work, Action<T> onDone, Action<Exception> onError, string what = null)
        {
            queue.Add(() =>
            {
                doing = what;
                Busy = true;
                T result = default;
                Exception error = null;
                try { result = work(Session); }
                catch (Exception e) { error = e; }
                Busy = false;
                doing = null;
                if (ui.IsDisposed) return;
                try { ui.BeginInvoke(new Action(() => { if (error == null) onDone(result); else onError(error); })); }
                catch (InvalidOperationException) { /* window closed */ }
            });
        }

        public void Dispose()
        {
            queue.Add(() => Session.Dispose());
            queue.CompleteAdding();
            thread.Join(5000);
        }
    }

    /// <summary>
    /// Scrollable, zoomable drawing of a block's networks. Like in TIA Portal, a click on a network's title
    /// collapses it to its title line (or opens it again).
    /// </summary>
    internal sealed class DiagramCanvas : Panel, IThemed
    {
        BlockView view;
        DiagramPainter painter;
        float zoom = 1f;
        float Factor => zoom * Theme.UiScale;   // 100 % is TIA Portal's size on this screen
        const int Pad = 22;
        const float CollapsedHeight = 30;
        const float TitleHitHeight = 22;
        readonly HashSet<int> collapsed = new HashSet<int>();

        public void ApplyTheme(Palette p)
        {
            BackColor = p.DiagramBack;
            painter?.Dispose();
            painter = null;
            Invalidate();
        }

        public event EventHandler CollapsedChanged;

        /// <summary>Raised on right-click of an operand: operand text and screen position.</summary>
        public event Action<string, Point> OperandRightClicked;

        /// <summary>Raised on left-click of an operand (it is highlighted at the same time).</summary>
        public event Action<string> OperandClicked;

        string highlight;

        public string Highlight
        {
            get => highlight;
            set { highlight = value; Invalidate(); }
        }

        /// <summary>Opens a network, scrolls to it and highlights an operand (cross-reference navigation).</summary>
        public void ShowNetwork(int network, string operand)
        {
            if (view == null || network < 1 || network >= view.Parts.Count) { Highlight = operand; return; }
            collapsed.Remove(network);
            highlight = operand;
            UpdateSize();
            float top = Pad;
            for (var i = 0; i < network; i++) top += PartHeight(i);
            AutoScrollPosition = new Point(0, (int)Math.Max(0, (top - 8) * Factor));
            Invalidate();
            CollapsedChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Operand text at a point (client coordinates), or null.</summary>
        string OperandAt(Point client)
        {
            if (view == null) return null;
            var x = (client.X - AutoScrollPosition.X) / Factor;
            var y = (client.Y - AutoScrollPosition.Y) / Factor;
            float top = Pad;
            for (var i = 0; i < view.Parts.Count; i++)
            {
                var height = PartHeight(i);
                if (y >= top && y < top + height && !(i > 0 && collapsed.Contains(i)))
                {
                    foreach (var t in view.Parts[i].Items.OfType<TextPrim>().Where(t => t.Style == TextStyle.Operand))
                    {
                        var w = Math.Min(Math.Max(t.W, 1), NetworkLayout.TextWidth(t.Text));
                        var left = Pad + (t.Align == Align.Center ? t.X + (t.W - w) / 2 : t.Align == Align.Right ? t.X + t.W - w : t.X);
                        var textTop = top + t.Y;
                        if (x >= left - 2 && x <= left + w + 2 && y >= textTop && y <= textTop + 16) return t.Text;
                    }
                }
                top += height;
            }
            return null;
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Right) return;
            var operand = OperandAt(e.Location);
            if (operand != null) OperandRightClicked?.Invoke(operand, PointToScreen(e.Location));
        }

        public DiagramCanvas()
        {
            DoubleBuffered = true;
            AutoScroll = true;
            BackColor = Theme.Current.DiagramBack;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            // a click, not the pointer passing over it: a block opened with Enter under a resting mouse took the focus from the tree,
            // and nothing showed where it was (owner, 2026-12-23). Windows sends the wheel to what is under the pointer anyway.
            MouseDown += (s, e) => Focus();
        }

        public BlockView View
        {
            get => view;
            set { view = value; collapsed.Clear(); UpdateSize(); Invalidate(); }
        }

        public float Zoom
        {
            get => zoom;
            set { zoom = Math.Max(0.4f, Math.Min(2.5f, value)); UpdateSize(); Invalidate(); }
        }

        Dictionary<string, DiffKind> marks;

        /// <summary>Changed / added / removed parts (by part key), shown with a coloured bar and a tinted title.</summary>
        public Dictionary<string, DiffKind> Marks
        {
            get => marks;
            set { marks = value; Invalidate(); }
        }

        Dictionary<string, HashSet<string>> changedTexts;

        /// <summary>Per part key: the texts that changed there (highlighted inside the network).</summary>
        public Dictionary<string, HashSet<string>> ChangedTexts
        {
            get => changedTexts;
            set { changedTexts = value; Invalidate(); }
        }

        Dictionary<string, HashSet<Prim>> changedPrims;

        /// <summary>Per part key: drawing elements that changed (compare view).</summary>
        public Dictionary<string, HashSet<Prim>> ChangedPrims
        {
            get => changedPrims;
            set { changedPrims = value; Invalidate(); }
        }

        /// <summary>Folds exactly these parts (compare view: unchanged networks).</summary>
        public void SetCollapsed(IEnumerable<int> parts)
        {
            collapsed.Clear();
            foreach (var i in parts) if (i > 0) collapsed.Add(i);
            Changed();
        }

        public int NetworkCount => view == null ? 0 : view.Parts.Count - 1;
        public int CollapsedCount => collapsed.Count;

        public void CollapseAll()
        {
            for (var i = 1; i < (view?.Parts.Count ?? 0); i++) collapsed.Add(i);
            Changed();
        }

        public void ExpandAll()
        {
            collapsed.Clear();
            Changed();
        }

        void Toggle(int index)
        {
            if (!collapsed.Remove(index)) collapsed.Add(index);
            Changed();
        }

        void Changed()
        {
            UpdateSize();
            Invalidate();
            CollapsedChanged?.Invoke(this, EventArgs.Empty);
        }

        float PartHeight(int i) => i > 0 && collapsed.Contains(i) ? CollapsedHeight : view.Parts[i].Height;

        void UpdateSize()
        {
            if (view == null) { AutoScrollMinSize = Size.Empty; return; }
            float height = 0;
            for (var i = 0; i < view.Parts.Count; i++) height += PartHeight(i);
            AutoScrollMinSize = new Size((int)(view.Width * Factor) + 2 * Theme.Px(Pad), (int)(height * Factor) + 2 * Theme.Px(Pad));
        }

        /// <summary>The network whose title line is at this point (diagram coordinates), or -1.</summary>
        int TitleAt(Point client)
        {
            if (view == null) return -1;
            var x = (client.X - AutoScrollPosition.X) / Factor;
            var y = (client.Y - AutoScrollPosition.Y) / Factor;
            if (x > Pad + Math.Max(400, view.Width)) return -1;
            float top = Pad;
            for (var i = 0; i < view.Parts.Count; i++)
            {
                if (i > 0 && y >= top && y < top + TitleHitHeight) return i;
                top += PartHeight(i);
                if (top > y) break;
            }
            return -1;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            var index = TitleAt(e.Location);
            if (index > 0) { Toggle(index); return; }
            var operand = OperandAt(e.Location);
            if (operand != null)
            {
                Highlight = operand;
                OperandClicked?.Invoke(operand);
            }
            else if (highlight != null) Highlight = null; // click on empty space clears the highlight
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            Cursor = TitleAt(e.Location) > 0 || OperandAt(e.Location) != null ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != 0) { Zoom *= e.Delta > 0 ? 1.1f : 1 / 1.1f; return; }
            base.OnMouseWheel(e);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.D0) || keyData == (Keys.Control | Keys.NumPad0)) { Zoom = 1; return true; }
            if (keyData == (Keys.Control | Keys.Oemplus) || keyData == (Keys.Control | Keys.Add)) { Zoom *= 1.1f; return true; }
            if (keyData == (Keys.Control | Keys.OemMinus) || keyData == (Keys.Control | Keys.Subtract)) { Zoom /= 1.1f; return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (view == null) return;
            if (painter == null) painter = new DiagramPainter(Theme.Current);
            painter.Highlight = highlight;
            var g = e.Graphics;
            g.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
            g.ScaleTransform(Factor, Factor);
            var visibleTop = (-AutoScrollPosition.Y + e.ClipRectangle.Top) / Factor - Pad;
            var visibleBottom = (-AutoScrollPosition.Y + e.ClipRectangle.Bottom) / Factor;
            float y = Pad;
            for (var i = 0; i < view.Parts.Count; i++)
            {
                var part = view.Parts[i];
                var height = PartHeight(i);
                if (y + height >= visibleTop && y <= visibleBottom)
                {
                    if (marks != null && part.Key != null && marks.TryGetValue(part.Key, out var kind) && kind != DiffKind.Same)
                        DrawMark(g, kind, y, height, Math.Max(400, view.Width));
                    if (i > 0 && collapsed.Contains(i))
                    {
                        // title line only, like a closed network in TIA Portal
                        var title = new Diagram();
                        title.Items.AddRange(part.Items.OfType<TextPrim>().Where(t => t.Y < 4).Take(1));
                        painter.Paint(g, title, Pad, y);
                        using (var rule = new Pen(Theme.Current.Border))
                            g.DrawLine(rule, Pad, y + CollapsedHeight - 6, Pad + Math.Max(400, view.Width), y + CollapsedHeight - 6);
                    }
                    else
                    {
                        painter.Emphasis = changedTexts != null && part.Key != null && changedTexts.TryGetValue(part.Key, out var texts) ? texts : null;
                        painter.EmphasisPrims = changedPrims != null && part.Key != null && changedPrims.TryGetValue(part.Key, out var prims) ? prims : null;
                        painter.Paint(g, part, Pad, y);
                        painter.Emphasis = null;
                        painter.EmphasisPrims = null;
                    }
                    if (i > 0) DrawToggle(g, y, collapsed.Contains(i));
                }
                y += height;
            }
        }

        internal static Color MarkColor(DiffKind kind, Palette p) =>
            kind == DiffKind.Added ? p.Success : kind == DiffKind.Removed ? p.Error : p.Warning;

        internal static string MarkLabel(DiffKind kind) =>
            kind == DiffKind.Added ? "added" : kind == DiffKind.Removed ? "removed" : "changed";

        /// <summary>Changed network: a bar on the left, a tinted title line and a label at its right end.</summary>
        static void DrawMark(Graphics g, DiffKind kind, float top, float height, float width)
        {
            var p = Theme.Current;
            var color = MarkColor(kind, p);
            using (var tint = new SolidBrush(Color.FromArgb(p.Dark ? 60 : 40, color)))
                g.FillRectangle(tint, Pad - 4, top - 3, width + 12, 24);
            using (var bar = new SolidBrush(color))
                g.FillRectangle(bar, 1, top - 3, 4, Math.Max(18, height - 6));
            var label = MarkLabel(kind);
            using (var font = new Font("Segoe UI", 10f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(color))
            {
                var size = g.MeasureString(label, font);
                g.DrawString(label, font, brush, Pad + width + 6 - size.Width, top + 2);
            }
        }

        /// <summary>A small triangle left of the network title: pointing right when closed, down when open.</summary>
        static void DrawToggle(Graphics g, float top, bool closed)
        {
            const float x = 6, s = 8;
            var y = top + 5;
            var points = closed
                ? new[] { new PointF(x, y), new PointF(x + s * 0.8f, y + s / 2), new PointF(x, y + s) }
                : new[] { new PointF(x - 1, y + 1), new PointF(x + s - 1, y + 1), new PointF(x + s / 2 - 1, y + s * 0.8f + 1) };
            using (var brush = new SolidBrush(Theme.Current.Accent))
                g.FillPolygon(brush, points);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) painter?.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// A LAD/FBD block: a bar to fold the interface away (like TIA Portal's interface drop bar),
    /// buttons to collapse/expand all networks, the interface table, and the networks.
    /// </summary>
    internal sealed class BlockDocumentView : UserControl
    {
        /// <summary>Remembered for the next block that is opened.</summary>
        static bool interfaceOpen = true;

        readonly DiagramCanvas canvas;
        readonly GraphPane graph;   // GRAPH blocks: single step view with navigation
        SplitContainer split;
        Action refreshBarText;

        /// <summary>The user asked for the cross-references of an operand (right-click menu).</summary>
        public event Action<string> FindReferencesRequested;

        public void ShowNetwork(int network, string operand)
        {
            if (graph != null) graph.ShowNetwork(network, operand);
            else canvas.ShowNetwork(network, operand);
        }

        /// <summary>Marks what changed since the version before (part keys from <see cref="BlockDiff"/>).</summary>
        public void SetChangeMarks(Dictionary<string, DiffKind> marks, Dictionary<string, HashSet<string>> texts = null)
        {
            canvas.ChangedTexts = texts;
            // the changed networks need the room: fold the interface for this block (the remembered preference stays)
            if (marks != null && marks.Count > 0 && split != null && !split.Panel1Collapsed)
            {
                split.Panel1Collapsed = true;
                refreshBarText?.Invoke();
            }
            if (graph != null)
            {
                graph.Marks = marks;
                // show the first changed step or transition
                var first = marks?.Keys.Where(k => k.StartsWith("S") || k.StartsWith("T"))
                    .OrderBy(k => int.TryParse(k.Substring(1), out var n) ? n : 0).ThenBy(k => k).FirstOrDefault();
                if (first != null) graph.Select(first);
                return;
            }
            canvas.Marks = marks;
            var network = marks?.Keys.Where(k => k.StartsWith("N")).Select(k => int.TryParse(k.Substring(1), out var n) ? n : 0).Where(n => n > 0).DefaultIfEmpty(0).Min() ?? 0;
            if (network > 0) canvas.ShowNetwork(network, null);
        }

        public BlockDocumentView(BlockDocument block)
        {
            split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel1, SplitterWidth = 4 };
            var members = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable };
            members.Columns.Add("Name", 260);
            members.Columns.Add("Data type", 160);
            members.Columns.Add("Start value", 110);
            members.Columns.Add("Comment", 420);
            CellTips.Attach(members);
            foreach (var m in block.Interface)
            {
                var item = new ListViewItem(new[] { new string(' ', Math.Max(0, m.Depth - 1) * 4) + m.Name, m.Datatype ?? "", m.StartValue ?? "", m.Comment ?? "" });
                if (m.IsSection) { item.Font = new Font(members.Font, FontStyle.Bold); item.BackColor = Color.FromArgb(240, 243, 247); item.ForeColor = Color.FromArgb(30, 78, 121); }
                members.Items.Add(item);
            }
            if (block.Graph != null)
            {
                graph = new GraphPane(block) { Dock = DockStyle.Fill };
                canvas = graph.Canvas;
            }
            else canvas = new DiagramCanvas { Dock = DockStyle.Fill, View = new BlockView(block) };
            split.Panel1.Controls.Add(members);
            split.Panel2.Controls.Add((Control)graph ?? canvas);
            canvas.OperandClicked += operand => FindReferencesRequested?.Invoke(operand);
            canvas.OperandRightClicked += (operand, screen) =>
            {
                var menu = new ContextMenuStrip();
                menu.Items.Add("Cross-references:  " + operand, null, (s, e) => FindReferencesRequested?.Invoke(operand));
                menu.Items.Add("Highlight in this block", null, (s, e) => canvas.Highlight = operand);
                menu.Items.Add("Copy", null, (s, e) => { try { Clipboard.SetText(operand); } catch { /* clipboard busy */ } });
                menu.Show(screen);
            };

            // ---------------------------------------------------------------- bar: interface toggle + network buttons
            var bar = new Bar { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 0, 8, 0) };
            var interfaceToggle = new Label
            {
                AutoSize = false, Dock = DockStyle.Left, Width = 230, TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand,
                Font = Theme.Semibold(9F), ForeColor = Color.FromArgb(30, 78, 121),
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
            FlatButton Small(string text, string icon, EventHandler click) => new FlatButton(text, icon, click) { Margin = new Padding(2, 0, 2, 0) };
            Action refreshBar = null;
            if (graph != null)
            {
                FlatButton toggle = null;
                toggle = Small("Full view", "file", (s, e) =>
                {
                    graph.FullView = !graph.FullView;
                    toggle.Text = graph.FullView ? "Single step" : "Full view";
                    toggle.SetIcon(graph.FullView ? "activity" : "file");
                    refreshBar?.Invoke();
                });
                new ToolTip().SetToolTip(toggle, "Single step: navigation on the left, one step with its transitions on the right (like TIA Portal). Full view: the whole sequence and every step below each other.");
                buttons.Controls.Add(toggle);
            }
            buttons.Controls.Add(Small(block.Graph != null ? "Collapse all" : "Collapse all networks", "chevron-right", (s, e) => canvas.CollapseAll()));
            buttons.Controls.Add(Small(block.Graph != null ? "Expand all" : "Expand all networks", "chevron-down", (s, e) => canvas.ExpandAll()));
            buttons.Controls.Add(Small("100 %", "search", (s, e) => canvas.Zoom = 1));
            var networksInfo = new Label { AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleRight, ForeColor = Color.FromArgb(100, 100, 100), Padding = new Padding(0, 0, 8, 0) };
            new ToolTip().SetToolTip(networksInfo, "Click a title to fold it, click an operand for its cross-references. Ctrl + mouse wheel zooms.");
            bar.Controls.Add(networksInfo);
            bar.Controls.Add(buttons);
            bar.Controls.Add(interfaceToggle);

            void UpdateBar()
            {
                var count = block.Interface.Count(m => !m.IsSection);
                interfaceToggle.Text = block.Interface.Count == 0 ? "  (no interface)" : (split.Panel1Collapsed ? "\u25B6  Block interface" : "\u25BC  Block interface") + "  (" + count + ")";
                if (graph != null && !graph.FullView)
                {
                    var key = graph.Selected ?? "";
                    var transitions = Math.Max(0, canvas.NetworkCount - (key.StartsWith("S") || key.StartsWith("T") ? 1 : 0));
                    networksInfo.Text = key.StartsWith("S") || key.StartsWith("T")
                        ? "Single step · " + transitions + (transitions == 1 ? " transition" : " transitions")
                        : "Single step";
                    return;
                }
                networksInfo.Text = canvas.NetworkCount + (block.Graph != null ? " section" : " network") + (canvas.NetworkCount == 1 ? "" : "s") + (canvas.CollapsedCount > 0 ? " · " + canvas.CollapsedCount + " collapsed" : "");
            }
            interfaceToggle.Click += (s, e) =>
            {
                if (block.Interface.Count == 0) return;
                split.Panel1Collapsed = !split.Panel1Collapsed;
                interfaceOpen = !split.Panel1Collapsed;
                UpdateBar();
            };
            canvas.CollapsedChanged += (s, e) => UpdateBar();
            refreshBar = UpdateBar;
            refreshBarText = UpdateBar;
            if (graph != null) graph.SelectionChanged += UpdateBar;

            Controls.Add(split);
            Controls.Add(bar);
            split.Panel1Collapsed = block.Interface.Count == 0 || !interfaceOpen;
            UpdateBar();

            // The splitter can only be placed once the control has its real size.
            var placed = false;
            split.SizeChanged += (s, e) =>
            {
                if (placed || block.Interface.Count == 0 || split.Height < 200) return;
                placed = true;
                // at most two fifths: at 150% on a laptop the drawing below was left with two lines (2026-12-28)
                split.SplitterDistance = Math.Min(split.Height * 2 / 5, Theme.Px(Math.Min(180, Math.Max(60, 24 + block.Interface.Count * 18))));
            };
        }
    }

    /// <summary>SCL / DB / UDT source with syntax colours (read-only).</summary>
    internal static class SourceView
    {
        static readonly Regex Tokens = new Regex(
            @"(?<comment>//[^\n]*|\(\*[\s\S]*?\*\))|(?<string>'[^'\n]*')|(?<global>""[^""\n]+"")|(?<local>#[A-Za-z_][\w]*)|(?<word>\b[A-Za-z_][\w]*\b)",
            RegexOptions.Compiled);

        static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IF", "THEN", "ELSE", "ELSIF", "END_IF", "FOR", "TO", "BY", "DO", "END_FOR", "WHILE", "END_WHILE", "REPEAT", "UNTIL", "END_REPEAT",
            "CASE", "OF", "END_CASE", "FUNCTION_BLOCK", "END_FUNCTION_BLOCK", "FUNCTION", "END_FUNCTION", "ORGANIZATION_BLOCK", "END_ORGANIZATION_BLOCK",
            "DATA_BLOCK", "END_DATA_BLOCK", "TYPE", "END_TYPE", "STRUCT", "END_STRUCT", "VAR", "VAR_INPUT", "VAR_OUTPUT", "VAR_IN_OUT", "VAR_TEMP",
            "VAR_STAT", "VAR_CONSTANT", "CONSTANT", "END_VAR", "BEGIN", "RETURN", "EXIT", "CONTINUE", "AND", "OR", "XOR", "NOT", "MOD", "TRUE", "FALSE",
            "REGION", "END_REGION", "VERSION", "TITLE", "AUTHOR", "FAMILY", "NAME", "NON_RETAIN", "RETAIN", "ARRAY", "GOTO",
        };

        static readonly HashSet<string> Types = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Bool", "Byte", "Word", "DWord", "LWord", "SInt", "Int", "DInt", "LInt", "USInt", "UInt", "UDInt", "ULInt", "Real", "LReal", "Time", "LTime",
            "Date", "Time_Of_Day", "TOD", "DTL", "Char", "WChar", "String", "WString", "Void", "Variant", "TON_TIME", "TOF_TIME", "TP_TIME", "R_TRIG", "F_TRIG",
        };

        public static RichTextBox Create(string source) => new ThemedSourceBox(source.Replace("\r\n", "\n"));

        /// <summary>Read-only code box that recolours itself when the theme changes.</summary>
        sealed class ThemedSourceBox : RichTextBox, IThemed
        {
            readonly string source;
            Palette shown;

            public ThemedSourceBox(string source)
            {
                this.source = source;
                Dock = DockStyle.Fill;
                ReadOnly = true;
                WordWrap = false;
                BorderStyle = BorderStyle.None;
                Font = new Font("Consolas", 10f);
                DetectUrls = false;
                ApplyTheme(Theme.Current);
            }

            public void ApplyTheme(Palette p)
            {
                BackColor = p.CodeBack;
                ForeColor = p.CodeText;
                if (shown == p) return;
                shown = p;
                if (source.Length > 400_000) Text = source;
                else Rtf = ToRtf(source, p);
            }
        }

        static string Rgb(Color c) => @"\red" + c.R + @"\green" + c.G + @"\blue" + c.B + ";";

        /// <summary>Colours: 1 text, 2 keyword, 3 comment, 4 string, 5 global, 6 local, 7 type.</summary>
        static string ToRtf(string text, Palette p)
        {
            var sb = new StringBuilder();
            sb.Append(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Consolas;}}");
            sb.Append(@"{\colortbl;").Append(Rgb(p.CodeText)).Append(Rgb(p.CodeKeyword)).Append(Rgb(p.CodeComment)).Append(Rgb(p.CodeString))
              .Append(Rgb(p.CodeGlobal)).Append(Rgb(p.CodeLocal)).Append(Rgb(p.CodeType)).Append('}');
            sb.Append(@"\f0\fs20\cf1 ");
            var pos = 0;
            foreach (Match m in Tokens.Matches(text))
            {
                Escape(sb, text.Substring(pos, m.Index - pos));
                int color;
                if (m.Groups["comment"].Success) color = 3;
                else if (m.Groups["string"].Success) color = 4;
                else if (m.Groups["global"].Success) color = 5;
                else if (m.Groups["local"].Success) color = 6;
                else if (Keywords.Contains(m.Value)) color = 2;
                else if (Types.Contains(m.Value)) color = 7;
                else color = 1;
                if (color == 1) Escape(sb, m.Value);
                else
                {
                    sb.Append(@"\cf").Append(color).Append(color == 2 ? @"\b " : " ");
                    Escape(sb, m.Value);
                    sb.Append(color == 2 ? @"\b0\cf1 " : @"\cf1 ");
                }
                pos = m.Index + m.Length;
            }
            Escape(sb, text.Substring(pos));
            sb.Append('}');
            return sb.ToString();
        }

        static void Escape(StringBuilder sb, string s)
        {
            foreach (var c in s)
            {
                if (c == '\\' || c == '{' || c == '}') sb.Append('\\').Append(c);
                else if (c == '\n') sb.Append(@"\par" + "\n");
                else if (c == '\t') sb.Append(@"\tab ");
                else if (c > 127) sb.Append(@"\u").Append((int)(short)c).Append('?'); // RTF wants signed 16-bit
                else sb.Append(c);
            }
        }
    }
}
#endif
