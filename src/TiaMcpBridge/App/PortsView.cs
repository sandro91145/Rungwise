#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.App
{
    /// <summary>
    /// The Ports tab (backlog item 29, after docs/port-view-sketch.html): pick a device, press a port on its drawing, read its settings, follow the cable.
    /// A change (item 26, step 4) is only proposed here: the app opens it for review, with old and new value, and nothing is written before Apply there. The devices are read one at a time, the picked one first, so that other work of the app gets its turn in between and Stop acts at once.
    /// </summary>
    internal sealed class PortsView : UserControl, IThemed
    {
        /// <summary>What the worker is doing meanwhile, for a tab that waits its turn.</summary>
        public const string Doing = "reading the ports";
        const int FailuresInARow = 3;                      // the project was closed, or TIA Portal is gone: do not ask it for every device

        readonly List<string> names;
        readonly Action<int, Action<DevicePicture>, Action<string>> read;
        readonly DevicePicture[] pictures;
        readonly string[] problems;
        readonly Label head, title, checks, shape;
        readonly FlatButton stop, go, change;
        readonly Action<string, string, string, string> propose;
        int current = -1, failed, readingAt = -1;
        bool outdated, reading, stopped, filling;
        string wantedPort;

        internal ListView Devices { get; }
        internal ListView PortList { get; }
        internal ListView Settings { get; }
        internal DeviceCanvas Canvas { get; }
        internal FlatButton Go => go;
        internal FlatButton Stop => stop;
        internal FlatButton Change => change;
        internal string Head => head.Text;
        internal string Title => title.Text;
        internal string Checks => checks.Text;
        internal string Shape => shape.Text;

        public PortsView(string project, List<string> names, Action<int, Action<DevicePicture>, Action<string>> read, Action again, Action<string, string, string, string> propose = null)
        {
            this.propose = propose;
            this.names = names;
            this.read = read;
            pictures = new DevicePicture[names.Count];
            problems = new string[names.Count];
            AccessibleName = "Ports of " + project;

            head = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Font(9f), UseMnemonic = false };
            stop = new FlatButton("Stop reading", "close", (s, e) => { stopped = !stopped; failed = 0; Next(); }, "The devices are read one after the other; one you pick is always read");
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
            buttons.Controls.Add(stop);
            buttons.Controls.Add(new FlatButton("Read again", "refresh", (s, e) => again?.Invoke(), "Read the devices of the project again"));
            var top = new Panel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(12, 0, 8, 0) };
            top.Controls.Add(head);
            top.Controls.Add(buttons);

            Devices = List("Devices", ("Device", 190), ("", 90));
            for (var i = 0; i < names.Count; i++) Devices.Items.Add(new ListViewItem(new[] { names[i], "" }));
            Devices.SelectedIndexChanged += (s, e) => { if (!filling && Devices.SelectedIndices.Count > 0) Pick(Devices.SelectedIndices[0], null); };

            Canvas = new DeviceCanvas { Dock = DockStyle.Fill };
            Canvas.PortPicked += Show;
            // a general shape must not pass for the real front (item 33)
            shape = new Label { Dock = DockStyle.Bottom, Height = 28, Padding = new Padding(12, 4, 8, 0), Font = Theme.Font(9f), UseMnemonic = false, AutoEllipsis = true };

            PortList = List("Ports of the device", ("Port", 90), ("Connected to", 200), ("", 60));
            PortList.SelectedIndexChanged += (s, e) =>
            {
                if (!filling && PortList.SelectedIndices.Count > 0) Show(pictures[current].Ports[PortList.SelectedIndices[0]]);
            };
            title = new Label { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 8, 0, 0), Font = Theme.Semibold(11f), UseMnemonic = false, AutoEllipsis = true };
            checks = new Label { Dock = DockStyle.Top, Height = 0, Padding = new Padding(8, 2, 8, 2), Font = Theme.Font(9f), UseMnemonic = false };
            checks.SizeChanged += (s, e) => FitChecks();
            go = new FlatButton("Go to the partner", "link", (s, e) => GoToPartner(), "Show the port at the other end of the cable");
            var goRow = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40, WrapContents = false, Padding = new Padding(6, 4, 0, 0) };
            goRow.Controls.Add(go);
            change = new FlatButton("Change...", "gear", (s, e) => OpenChoices(), "Choose another value for the selected setting; you see old and new before it is applied") { Enabled = false };
            if (propose != null) goRow.Controls.Add(change);
            Settings = List("Settings of the port", ("Setting", 190), ("Value", 170));
            Settings.SelectedIndexChanged += (s, e) => change.Enabled = Choices().Count > 0;
            Settings.ItemActivate += (s, e) => OpenChoices();
            var details = new Panel { Dock = DockStyle.Fill };
            details.Controls.Add(Settings);
            details.Controls.Add(goRow);
            details.Controls.Add(checks);
            details.Controls.Add(title);

            var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 6 };
            right.Panel1.Controls.Add(PortList);
            right.Panel2.Controls.Add(details);
            var middle = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 6, FixedPanel = FixedPanel.Panel2 };
            middle.Panel1.Controls.Add(Canvas);
            middle.Panel1.Controls.Add(shape);
            middle.Panel2.Controls.Add(right);
            var all = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 6, FixedPanel = FixedPanel.Panel1 };
            all.Panel1.Controls.Add(Devices);
            all.Panel2.Controls.Add(middle);
            Controls.Add(all);
            Controls.Add(top);
            top.TabIndex = 1; all.TabIndex = 0;
            ExportView.PlaceSplit(this, all, width => Math.Min(Theme.Px(300), width / 4));
            ExportView.PlaceSplit(this, middle, width => width - Math.Min(Theme.Px(380), width * 45 / 100));
            // the mark "to check" must not be pushed out of a narrow list: the names give way, and are whole in the hover text
            KeepInView(Devices, 0);
            KeepInView(PortList, 1);
            KeepInView(Settings, 1);
            foreach (var list in new[] { Devices, PortList, Settings }) CellTips.Attach(list);

            Clear();
            if (names.Count == 0) { head.Text = "This project has no devices."; stop.Enabled = false; }
            else Pick(0, null);
        }

        static ListView List(string name, params (string text, int width)[] columns)
        {
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None, AccessibleName = name };
            foreach (var (text, width) in columns) list.Columns.Add(text, width);
            return list;
        }

        static void KeepInView(ListView list, int gives)
        {
            void Fit()
            {
                var others = list.Columns.Cast<ColumnHeader>().Where(c => c.Index != gives).Sum(c => c.Width);
                var width = Math.Max(Theme.Px(60), list.ClientSize.Width - others);
                if (list.ClientSize.Width > 0 && list.Columns[gives].Width != width) list.Columns[gives].Width = width;
            }
            list.ClientSizeChanged += (s, e) => { if (list.IsHandleCreated) list.BeginInvoke(new Action(Fit)); };
            list.HandleCreated += (s, e) => list.BeginInvoke(new Action(Fit));
        }

        // ---------------------------------------------------------------- reading

        /// <summary>Asks for one device: the picked one if it is not there yet, else the next one. Never two at a time.</summary>
        void Next()
        {
            if (IsDisposed) return;
            var next = current >= 0 && pictures[current] == null && problems[current] == null ? current
                     : stopped ? -1 : Enumerable.Range(0, names.Count).Where(i => pictures[i] == null && problems[i] == null).DefaultIfEmpty(-1).First();
            if (reading || next < 0) { Say(); return; }
            reading = true;
            readingAt = next;
            Say();
            read(next, picture => Done(next, picture, null), problem => Done(next, null, problem));
        }

        void Done(int index, DevicePicture picture, string problem)
        {
            if (IsDisposed) return;
            reading = false;
            if (outdated) { outdated = false; Next(); return; }      // changed while it was read
            pictures[index] = picture;
            problems[index] = problem;
            failed = problem == null ? 0 : failed + 1;
            if (failed >= FailuresInARow) stopped = true;
            var check = picture?.Ports.Count(p => p.Check) ?? 0;
            Devices.Items[index].SubItems[1].Text = problem != null ? "not read" : check > 0 ? check + " to check" : "";
            if (index == current) ShowDevice();
            Next();
        }

        void Say()
        {
            var done = pictures.Count(p => p != null);
            var left = names.Count - done - problems.Count(p => p != null);
            var check = pictures.Where(p => p != null).Sum(p => p.Ports.Count(x => x.Check));
            head.Text = (left == 0 ? names.Count + " devices" : done + " of " + names.Count + " devices read" + (stopped ? ", stopped" : ", reading the rest")) +
                        (check == 0 ? "" : ", " + check + (check == 1 ? " port" : " ports") + " to check") +
                        (names.Count - done - left > 0 ? ", " + (names.Count - done - left) + " could not be read" : "") +
                        ". From the project, not the real cables.";
            stop.Enabled = left > 0;
            stop.Text = stopped ? "Go on reading" : "Stop reading";
        }

        // ---------------------------------------------------------------- showing

        internal void Pick(int index, string port)
        {
            wantedPort = port;
            if (index == current) { if (pictures[index] != null && port != null) ShowDevice(); return; }
            current = index;
            if (!Devices.Items[index].Selected)
            {
                filling = true;                             // its own event would forget which port is wanted
                Devices.Items[index].Selected = Devices.Items[index].Focused = true;
                filling = false;
                if (Devices.IsHandleCreated) Devices.EnsureVisible(index);
            }
            ShowDevice();
            Next();
        }

        void Clear()
        {
            filling = true;
            PortList.Items.Clear();
            filling = false;
            Settings.Items.Clear();
            title.Text = "";
            checks.Text = "";
            shape.Text = "";
            FitChecks();
            go.Enabled = change.Enabled = false;
        }

        void ShowDevice()
        {
            Clear();
            var picture = pictures[current];
            Canvas.Show(picture, picture != null ? null : problems[current] ?? "Reading " + names[current] + "...");
            if (picture == null) return;
            shape.Text = (picture.Note == null ? "" : picture.Note + " ") + Canvas.Says;
            filling = true;
            foreach (var port in picture.Ports) PortList.Items.Add(new ListViewItem(new[] { port.Label + (port.Off ? " (off)" : ""), port.SetTo ?? port.Partner ?? "nothing", port.Check ? "check" : "" }));
            filling = false;
            if (picture.Ports.Count == 0) { title.Text = "No ports in this device"; return; }
            var wanted = picture.Ports.FirstOrDefault(p => p.Key == wantedPort) ?? picture.Ports.FirstOrDefault(p => p.Check) ?? picture.Ports[0];
            wantedPort = null;
            Show(wanted);
        }

        void Show(PortPicture port)
        {
            var index = pictures[current].Ports.IndexOf(port);
            filling = true;
            PortList.Items[index].Selected = PortList.Items[index].Focused = true;
            if (PortList.IsHandleCreated) PortList.EnsureVisible(index);
            filling = false;
            Canvas.Selected = port;
            title.Text = names[current] + ", " + port.Title;
            checks.Text = string.Join("\n", port.Checks.Select(c => "Check: " + c));
            FitChecks();
            Settings.BeginUpdate();
            Settings.Items.Clear();
            if (!port.IoLink) Settings.Items.Add(new ListViewItem(new[] { ConnectedTo, port.Partner ?? "Nothing in the topology" }));
            foreach (var (name, value) in port.Settings) Settings.Items.Add(new ListViewItem(new[] { name, value }) { ForeColor = value == NotThere ? Theme.Current.Muted : Settings.ForeColor });
            Settings.EndUpdate();
            change.Enabled = false;
            go.Enabled = Partner(port) >= 0;
        }

        const string NotThere = "not available", ConnectedTo = "Connected to";

        // ---------------------------------------------------------------- changing

        /// <summary>What the selected setting can be set to: words, the value for tia_set_port, and for a partner its device. Empty: it cannot be changed here.</summary>
        internal List<(string device, string text, string setting, string value)> Choices()
        {
            var found = new List<(string, string, string, string)>();
            var port = Canvas.Selected;
            if (propose == null || port == null || Settings.SelectedItems.Count == 0) return found;
            var row = Settings.SelectedItems[0].Text;
            if (port.Choices.TryGetValue(row, out var choice)) found.AddRange(choice.To.Select(t => ((string)null, t.text, choice.Setting, t.value)));
            if (row != ConnectedTo || !port.PartnerCanChange) return found;
            if (port.Partner != null) { found.Add((null, "Nothing (take the partner off)", "partner", "(none)")); return found; }
            for (var i = 0; i < names.Count; i++)
                if (pictures[i] != null)
                    found.AddRange(pictures[i].Ports.Where(p => p != port && p.PartnerCanChange && p.Partner == null).Select(p => (names[i], p.Label + (p.Off ? " (off)" : ""), "partner", names[i] + ", " + p.Address)));
            return found;
        }

        internal ContextMenuStrip Menu()
        {
            var menu = new ContextMenuStrip();
            string station = names[current], port = Canvas.Selected?.Address;
            foreach (var group in Choices().GroupBy(c => c.device ?? ""))
            {
                var at = menu.Items;
                if (group.Key.Length > 0) { var device = new ToolStripMenuItem(group.Key.Replace("&", "&&")); menu.Items.Add(device); at = device.DropDownItems; }
                foreach (var c in group) at.Add(new ToolStripMenuItem(c.text.Replace("&", "&&"), null, (s, e) => propose(station, port, c.setting, c.value)));
            }
            if (menu.Items.Count > 0 && menu.Items[0] is ToolStripMenuItem first && first.HasDropDownItems && pictures.Any(p => p == null))
                menu.Items.Add(new ToolStripMenuItem("Devices that are not read yet are missing here") { Enabled = false });
            return menu;
        }

        void OpenChoices()
        {
            if (Choices().Count == 0) return;
            var row = Settings.SelectedItems[0].Bounds;
            Menu().Show(Settings, new Point(row.Left + Settings.Columns[0].Width, row.Bottom));
        }

        /// <summary>After a change was applied: these devices once more, and those at the other end of their cables.</summary>
        internal void ReadAgain(IEnumerable<string> stations)
        {
            var again = new HashSet<string>(stations);
            foreach (var partner in Enumerable.Range(0, names.Count).Where(i => again.Contains(names[i]) && pictures[i] != null).SelectMany(i => pictures[i].Ports).Select(p => p.PartnerDevice).Where(d => d != null).ToList()) again.Add(partner);
            var port = Canvas.Selected?.Key;
            for (var i = 0; i < names.Count; i++)
            {
                if (!again.Contains(names[i])) continue;
                pictures[i] = null;
                problems[i] = null;
                Devices.Items[i].SubItems[1].Text = "";
                if (reading && readingAt == i) outdated = true;
            }
            if (current >= 0 && pictures[current] == null) { ShowDevice(); wantedPort = port; }
            Next();
        }

        int Partner(PortPicture port) => port?.PartnerDevice == null ? -1 : names.IndexOf(port.PartnerDevice);

        internal void GoToPartner()
        {
            var port = Canvas.Selected;
            var at = Partner(port);
            if (at >= 0) Pick(at, port.PartnerKey);
        }

        void FitChecks()
        {
            var height = checks.Text.Length == 0 ? 0 : checks.Padding.Vertical + TextRenderer.MeasureText(checks.Text, checks.Font, new Size(Math.Max(40, checks.Width - checks.Padding.Horizontal), 0),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            if (checks.Height != height) checks.Height = height;
        }

        public void ApplyTheme(Palette p)
        {
            BackColor = p.Surface;
            head.ForeColor = p.Muted;
            shape.ForeColor = p.Muted;
            Canvas.Invalidate();
            // the general restyling of labels comes after this and maps the original colour
            checks.ForeColor = p.Error;
        }
    }

    /// <summary>The drawing of one device: a click or the arrow keys choose a port.</summary>
    internal sealed class DeviceCanvas : Panel, IThemed
    {
        static readonly ToolTip Tips = new ToolTip();
        DeviceLayout layout;
        PortPicture selected, tipped;
        string message;
        float zoom = 1f;

        public event Action<PortPicture> PortPicked;
        internal string Says => layout == null ? "" : layout.Shape.Says + (layout.Masters.Count == 0 ? "" : " The IO-Link ports are below it, by slot: where they are on the real device is not known.");

        public DeviceCanvas()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            AutoScroll = true;
            TabStop = true;
            AccessibleRole = AccessibleRole.Graphic;
        }

        public PortPicture Selected
        {
            get => selected;
            set
            {
                selected = value;
                Name4Readers();
                if (value != null) ScrollTo(layout.Ports.First(p => p.port == value).box);
                Invalidate();
            }
        }

        public void Show(DevicePicture device, string text)
        {
            layout = device == null ? null : DeviceLayout.Of(device);
            message = text;
            selected = null;
            Name4Readers();
            AutoScrollPosition = Point.Empty;
            Fit();
        }

        void Name4Readers() =>
            AccessibleName = layout == null ? message : layout.Shape.Words + " " + layout.Device.Name + (selected == null ? "" : ". " + selected.InWords) + ". " + Says;

        /// <summary>As big as there is room for, up to 100 % of this screen; below 60 % the labels could not be read, so then it scrolls.</summary>
        void Fit()
        {
            if (layout != null)
            {
                var room = Math.Min((float)Width / layout.Width, (float)Height / layout.Height);
                zoom = Theme.UiScale * Math.Max(.6f, Math.Min(1f, room / Theme.UiScale));
                var size = new Size((int)Math.Floor(layout.Width * zoom), (int)Math.Floor(layout.Height * zoom));
                if (AutoScrollMinSize != size) AutoScrollMinSize = size;
            }
            else AutoScrollMinSize = Size.Empty;
            Invalidate();
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Fit(); }

        void ScrollTo(Box box)
        {
            int x = -AutoScrollPosition.X, y = -AutoScrollPosition.Y;
            int left = (int)(box.X * zoom), right = (int)(box.Right * zoom), top = (int)(box.Y * zoom), bottom = (int)(box.Bottom * zoom);
            var nx = left < x ? left : right > x + ClientSize.Width ? right - ClientSize.Width : x;
            var ny = top < y ? top : bottom > y + ClientSize.Height ? bottom - ClientSize.Height : y;
            if (nx != x || ny != y) AutoScrollPosition = new Point(nx, ny);
        }

        internal PortPicture PortAt(Point client) => layout?.At((client.X - AutoScrollPosition.X) / zoom, (client.Y - AutoScrollPosition.Y) / zoom);

        /// <summary>The middle of a port on the screen, in client coordinates.</summary>
        internal Point Middle(PortPicture port)
        {
            var box = layout.Ports.First(p => p.port == port).box;
            return new Point((int)((box.X + box.W / 2) * zoom) + AutoScrollPosition.X, (int)((box.Y + box.H / 2) * zoom) + AutoScrollPosition.Y);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left && PortAt(e.Location) is PortPicture port) PortPicked?.Invoke(port);
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var port = PortAt(e.Location);
            if (port != tipped)
            {
                tipped = port;
                Cursor = port == null ? Cursors.Default : Cursors.Hand;
                Tips.SetToolTip(this, port?.InWords);
            }
            base.OnMouseMove(e);
        }

        protected override bool IsInputKey(Keys keyData) =>
            keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Up || keyData == Keys.Down || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            var (dx, dy) = e.KeyCode == Keys.Left ? (-1, 0) : e.KeyCode == Keys.Right ? (1, 0) : e.KeyCode == Keys.Up ? (0, -1) : e.KeyCode == Keys.Down ? (0, 1) : (0, 0);
            if (layout != null && e.Modifiers == Keys.None && (dx != 0 || dy != 0))
            {
                e.Handled = true;
                var next = layout.Next(selected, dx, dy);
                if (next != null && next != selected) PortPicked?.Invoke(next);
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        public void ApplyTheme(Palette p) { BackColor = p.Window; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (layout == null)
            {
                var room = Rectangle.Inflate(ClientRectangle, -Theme.Px(24), -Theme.Px(24));
                TextRenderer.DrawText(e.Graphics, message ?? "", Theme.Font(9.5f), room, Theme.Current.Muted, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return;
            }
            e.Graphics.TranslateTransform(AutoScrollPosition.X, AutoScrollPosition.Y);
            DevicePainter.Paint(e.Graphics, layout, Theme.Current, zoom, selected, Focused);
        }
    }
}
#endif
