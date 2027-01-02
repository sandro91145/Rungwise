#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.App
{
    /// <summary>The map of the network in the Ports tab (backlog item 56): search, zoom, and what loses its way to the controller when the device under the mouse, or the chosen one, fails. A click opens the device.</summary>
    internal sealed class MapView : UserControl, IThemed
    {
        readonly Label says;
        internal MapCanvas Canvas { get; }
        internal SearchBox Search { get; }
        internal string Says => says.Text;
        internal FlatButton Smaller { get; }
        internal FlatButton Bigger { get; }
        internal FlatButton Whole { get; }
        public event Action<int> Picked;

        public MapView()
        {
            AccessibleName = "Map of the network";
            Canvas = new MapCanvas { Dock = DockStyle.Fill };
            Search = new SearchBox("Find a device") { Width = 220, Margin = new Padding(2, 0, 8, 0) };
            Smaller = new FlatButton("Smaller", null, (s, e) => Canvas.ZoomBy(1 / 1.25f), "Smaller (Ctrl and the mouse wheel)");
            Bigger = new FlatButton("Bigger", null, (s, e) => Canvas.ZoomBy(1.25f), "Bigger (Ctrl and the mouse wheel)");
            Whole = new FlatButton("All of it", null, (s, e) => Canvas.ShowAll(), "As big as the window has room for");
            var top = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false, Padding = new Padding(8, 4, 8, 4) };
            top.Controls.AddRange(new Control[] { Search, Smaller, Bigger, Whole });
            says = new WrapLabel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 4, 8, 8), Font = Theme.Font(9f), UseMnemonic = false };
            Controls.Add(Canvas);
            Controls.Add(says);
            Controls.Add(top);
            top.TabIndex = 0; Canvas.TabIndex = 1;
            Canvas.Changed += Say;
            Canvas.Picked += i => Picked?.Invoke(i);
            Search.Box.TextChanged += (s, e) => Canvas.Find(Search.Box.Text);
            Search.Box.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.Handled = e.SuppressKeyPress = true; Canvas.NextFound(); }
                else if (e.KeyCode == Keys.Down) { e.Handled = true; Canvas.Focus(); }
            };
        }

        public void Show(NetworkMap map, string message)
        {
            Canvas.Show(map, message);
            Search.Enabled = Smaller.Enabled = Bigger.Enabled = Whole.Enabled = map != null;
            if (map != null && Search.Box.Text.Length > 0) Canvas.Find(Search.Box.Text);
            Say();
        }

        void Say()
        {
            var map = Canvas.Map;
            says.Text = map == null ? "" : Canvas.At >= 0 ? map.InWords(Canvas.At) : (Canvas.Found == null ? "" : Canvas.Found.Count + " found. ") + map.Says + " Point at a device to see what it feeds; press it to open it.";
        }

        public void ApplyTheme(Palette p) { BackColor = p.Surface; says.ForeColor = p.Muted; Canvas.Invalidate(); }
    }

    internal sealed class MapCanvas : Panel, IThemed
    {
        const float Least = .35f, Most = 2f;
        internal NetworkMap Map { get; private set; }
        string message;
        float zoom = 1f;
        bool all = true;
        int selected = -1, hover = -1;
        /// <summary>The devices the search found; null: no search.</summary>
        internal List<int> Found { get; private set; }
        /// <summary>The device to speak about: under the mouse, else the chosen one.</summary>
        internal int At => hover >= 0 ? hover : selected;
        internal int Selected => selected;
        internal float Zoom => zoom / Theme.UiScale;
        public event Action Changed;
        public event Action<int> Picked;

        public MapCanvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AutoScroll = true;
            TabStop = true;
            AccessibleRole = AccessibleRole.Graphic;
        }

        public void Show(NetworkMap map, string text)
        {
            Map = map;
            message = text;
            selected = hover = -1;
            Found = null;
            all = true;
            AutoScrollPosition = Point.Empty;
            Fit();
            Named();
        }

        /// <summary>The same devices with more cables: what is chosen, found and seen stays.</summary>
        internal void Replace(NetworkMap map) { Map = map; Fit(); Again(); }

        void Named()
        {
            AccessibleName = Map == null ? message : selected >= 0 ? Map.InWords(selected) : "Map of the network. " + Map.Says;
            if (!IsHandleCreated) return;
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            if (selected >= 0 && Focused) AccessibilityNotifyClients(AccessibleEvents.Focus, Map.InOrder().ToList().IndexOf(selected));
        }

        /// <summary>The marks came later than the map: the ports are read one device at a time.</summary>
        public void Again() { Named(); Invalidate(); Changed?.Invoke(); }

        internal void Select(int device)
        {
            if (Map == null || device < 0) return;
            selected = device;
            hover = -1;
            ScrollTo(Map.Boxes[device]);
            Again();
        }

        internal void Find(string text)
        {
            if (Map == null) return;
            text = (text ?? "").Trim();
            Found = text.Length == 0 ? null : Map.InOrder().Where(i => (Map.Devices[i].Name ?? "").IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
            if (Found?.Count > 0) Select(Found[0]);
            else { selected = -1; Again(); }
        }

        internal void NextFound()
        {
            if (Found == null || Found.Count == 0) return;
            Select(Found[(Found.IndexOf(selected) + 1) % Found.Count]);
        }

        internal void ZoomBy(float by) => ZoomBy(by, new Point(ClientSize.Width / 2, ClientSize.Height / 2));

        void ZoomBy(float by, Point keep)
        {
            if (Map == null) return;
            all = false;
            float x = (keep.X - AutoScrollPosition.X) / zoom, y = (keep.Y - AutoScrollPosition.Y) / zoom;
            zoom = Math.Max(Least * Theme.UiScale, Math.Min(Most * Theme.UiScale, zoom * by));
            Fit();
            AutoScrollPosition = new Point((int)(x * zoom) - keep.X, (int)(y * zoom) - keep.Y);
        }

        internal void ShowAll() { all = true; Fit(); }

        void Fit()
        {
            if (Map == null) { AutoScrollMinSize = Size.Empty; Invalidate(); return; }
            // smaller than this the names cannot be read: then it scrolls
            if (all) zoom = Theme.UiScale * Math.Max(.75f, Math.Min(1f, Math.Min(Width / Map.Width, Height / Map.Height) / Theme.UiScale));
            var size = new Size((int)Math.Floor(Map.Width * zoom), (int)Math.Floor(Map.Height * zoom));
            if (size.Width <= Width && size.Height <= Height) size = Size.Empty;
            if (AutoScrollMinSize != size) AutoScrollMinSize = size;
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Fit(); }

        void ScrollTo(Box box)
        {
            var edge = Theme.Px(16);
            int x = -AutoScrollPosition.X, y = -AutoScrollPosition.Y;
            int left = (int)(box.X * zoom) - edge, right = (int)(box.Right * zoom) + edge, top = (int)(box.Y * zoom) - edge, bottom = (int)(box.Bottom * zoom) + edge;
            var nx = left < x ? left : right > x + ClientSize.Width ? right - ClientSize.Width : x;
            var ny = top < y ? top : bottom > y + ClientSize.Height ? bottom - ClientSize.Height : y;
            if (nx != x || ny != y) AutoScrollPosition = new Point(nx, ny);
        }

        internal int DeviceAt(Point client) => Map == null ? -1 : Map.At((client.X - AutoScrollPosition.X) / zoom, (client.Y - AutoScrollPosition.Y) / zoom);

        internal Rectangle Place(int device)
        {
            var b = Map.Boxes[device];
            return new Rectangle((int)(b.X * zoom) + AutoScrollPosition.X, (int)(b.Y * zoom) + AutoScrollPosition.Y, (int)(b.W * zoom), (int)(b.H * zoom));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left && DeviceAt(e.Location) is int at && at >= 0) { Select(at); Picked?.Invoke(at); }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var at = DeviceAt(e.Location);
            if (at != hover)
            {
                hover = at;
                Cursor = at < 0 ? Cursors.Default : Cursors.Hand;
                Invalidate();
                Changed?.Invoke();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hover >= 0) { hover = -1; Invalidate(); Changed?.Invoke(); }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (ModifierKeys == Keys.Control) { ZoomBy(e.Delta > 0 ? 1.15f : 1 / 1.15f, e.Location); if (e is HandledMouseEventArgs h) h.Handled = true; return; }
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Enter || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (Map == null || Map.Devices.Count == 0 || e.Modifiers != Keys.None) return;
            var (dx, dy) = e.KeyCode == Keys.Left ? (-1, 0) : e.KeyCode == Keys.Right ? (1, 0) : e.KeyCode == Keys.Up ? (0, -1) : e.KeyCode == Keys.Down ? (0, 1) : (0, 0);
            if (dx != 0 || dy != 0 || e.KeyCode == Keys.Home || e.KeyCode == Keys.End)
            {
                e.Handled = true;
                Select(e.KeyCode == Keys.End ? Map.InOrder().Last() : e.KeyCode == Keys.Home || selected < 0 ? Map.InOrder().First() : Map.Next(selected, dx, dy));
            }
            else if (selected >= 0 && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)) { e.Handled = e.SuppressKeyPress = true; Picked?.Invoke(selected); }
            else if (e.KeyCode == Keys.Add || e.KeyCode == Keys.Oemplus) { e.Handled = true; ZoomBy(1.25f); }
            else if (e.KeyCode == Keys.Subtract || e.KeyCode == Keys.OemMinus) { e.Handled = true; ZoomBy(1 / 1.25f); }
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (selected < 0 && Map?.Devices.Count > 0 && MouseButtons == MouseButtons.None) Select(Map.InOrder().First());
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        public void ApplyTheme(Palette p) { BackColor = p.Window; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Map == null)
            {
                TextRenderer.DrawText(e.Graphics, message ?? "", Theme.Font(9.5f), Rectangle.Inflate(ClientRectangle, -Theme.Px(24), -Theme.Px(24)), Theme.Current.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }
            e.Graphics.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
            MapPainter.Paint(e.Graphics, Map, Theme.Current, zoom, At, Focused && At == selected, Found);
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new Drawing(this);

        /// <summary>For a screen reader: every device as a button, in the order of the map.</summary>
        sealed class Drawing : ControlAccessibleObject
        {
            readonly MapCanvas canvas;
            public Drawing(MapCanvas canvas) : base(canvas) { this.canvas = canvas; }
            public override int GetChildCount() => canvas.Map?.Devices.Count ?? 0;
            public override AccessibleObject GetChild(int index) => index >= 0 && index < GetChildCount() ? new OneDevice(this, canvas, canvas.Map, canvas.Map.InOrder().ElementAt(index)) : null;
            AccessibleObject Chosen => canvas.selected < 0 ? null : new OneDevice(this, canvas, canvas.Map, canvas.selected);
            public override AccessibleObject GetSelected() => Chosen;
            public override AccessibleObject GetFocused() => canvas.Focused ? Chosen ?? this : null;
            public override AccessibleObject HitTest(int x, int y) => canvas.DeviceAt(canvas.PointToClient(new Point(x, y))) is int at && at >= 0 ? new OneDevice(this, canvas, canvas.Map, at) : base.HitTest(x, y);
        }

        sealed class OneDevice : AccessibleObject
        {
            readonly AccessibleObject parent;
            readonly MapCanvas canvas;
            readonly NetworkMap map;
            readonly int device;
            public OneDevice(AccessibleObject parent, MapCanvas canvas, NetworkMap map, int device) { this.parent = parent; this.canvas = canvas; this.map = map; this.device = device; }
            public override string Name => map.InWords(device);
            public override AccessibleRole Role => AccessibleRole.PushButton;
            public override AccessibleObject Parent => parent;
            public override string DefaultAction => "Open";
            public override void DoDefaultAction() { if (canvas.Map == map) canvas.Picked?.Invoke(device); }
            public override AccessibleStates State => AccessibleStates.Focusable | AccessibleStates.Selectable | (canvas.Map != map || canvas.selected != device ? 0 : AccessibleStates.Selected | (canvas.Focused ? AccessibleStates.Focused : 0));
            public override Rectangle Bounds => canvas.Map == map ? canvas.RectangleToScreen(canvas.Place(device)) : Rectangle.Empty;
        }
    }
}
#endif
