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
    /// The Ports tab (backlog item 29, after docs/port-view-sketch.html): pick a device, press a port on its drawing, read what matters on a small card (item 43), follow the cable. Press the port again, or Esc, and the drawing has the room.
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
        readonly Label head, shape;
        readonly FlatButton stop;
        readonly Panel side;
        readonly Action<string, string, string, string> propose;
        readonly Action<int, string, string> signals;
        readonly Action<int, Action<Dictionary<string, List<ChannelTag>>>, Action<string>> tags;
        List<PortWaiting> waiting = new List<PortWaiting>();
        int current = -1, failed, readingAt = -1;
        bool outdated, reading, stopped, filling, closed;
        string wantedPort;

        internal ListView Devices { get; }
        internal DeviceCanvas Canvas { get; }
        internal PortCard Card { get; }
        internal FlatButton Stop => stop;
        /// <summary>Null where no list can be written.</summary>
        internal FlatButton IoList { get; }
        internal string Head => head.Text;
        internal string Shape => shape.Text;
        internal bool CardOpen => side.Visible;
        readonly Control devicePart;
        readonly Action<Action<NetworkMap>, Action<string>> readMap;
        NetworkMap network;
        bool readingMap, mapOutdated;
        /// <summary>Null where no map can be read.</summary>
        internal FlatButton MapButton { get; }
        internal MapView Map { get; }
        internal bool MapOpen => Map != null && Map.Visible;

        public PortsView(string project, List<string> names, Action<int, Action<DevicePicture>, Action<string>> read, Action again, Action<string, string, string, string> propose = null, Action<string> review = null, Action<int, string, string> signals = null,
                         Action<int, Action<Dictionary<string, List<ChannelTag>>>, Action<string>> tags = null, Action<string, Control> ioList = null, Action<Action<NetworkMap>, Action<string>> readMap = null)
        {
            this.tags = tags;
            this.signals = signals;
            this.propose = propose;
            this.names = names;
            this.read = read;
            pictures = new DevicePicture[names.Count];
            problems = new string[names.Count];
            AccessibleName = "Ports of " + project;

            head = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Font(9f), UseMnemonic = false };
            stop = new FlatButton("Stop reading", "close", (s, e) => { stopped = !stopped; failed = 0; Next(); }, "The devices are read one after the other; one you pick is always read");
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
            this.readMap = readMap;
            if (readMap != null)
            {
                Map = new MapView { Dock = DockStyle.Fill, Visible = false };
                Map.Picked += i => { ShowMap(false); Pick(i, null); Canvas.Focus(); };
                MapButton = new FlatButton(ToMap, "link", (s, e) => ShowMap(!MapOpen), "Which switch feeds which device, from the topology of the project") { Enabled = names.Count > 0 };
                buttons.Controls.Add(MapButton);
            }
            buttons.Controls.Add(stop);
            if (ioList != null)
            {
                IoList = new FlatButton("I/O list for Excel...", "file", (s, e) => ioList(current < 0 ? null : names[current], IoList), "Write a CSV file: address, tag, comment, station, module, socket and use") { Enabled = names.Count > 0 };
                buttons.Controls.Add(IoList);
            }
            buttons.Controls.Add(new FlatButton("Read again", "refresh", (s, e) => again?.Invoke(), "Read the devices of the project again"));
            var top = new Panel { Dock = DockStyle.Top, Height = 48, Padding = new Padding(12, 0, 8, 0) };
            top.Controls.Add(head);
            top.Controls.Add(buttons);

            Devices = List("Devices", ("Device", 190), ("", 90));
            for (var i = 0; i < names.Count; i++) Devices.Items.Add(new ListViewItem(new[] { names[i], "" }));
            Devices.SelectedIndexChanged += (s, e) => { if (!filling && Devices.SelectedIndices.Count > 0) Pick(Devices.SelectedIndices[0], null); };

            Canvas = new DeviceCanvas { Dock = DockStyle.Fill };
            Canvas.PortPicked += port => { if (port == Canvas.Selected && CardOpen) CloseCard(); else { closed = false; Show(port); } };
            Canvas.PortMoved += Show;
            // a general shape must not pass for the real front (item 33)
            shape = new WrapLabel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(12, 4, 8, 8), Font = Theme.Font(9f), UseMnemonic = false };   // on as many lines as it needs

            Card = new PortCard();
            Card.Closed += CloseCard;
            Card.ToPartner += GoToPartner;
            Card.Asked += Ask;
            Card.Signals += ListSignals;
            Card.Review += id => review?.Invoke(id);
            side = new Panel { Dock = DockStyle.Right, Width = PortCard.Wide + 28, AutoScroll = true, AutoScrollMargin = new Size(0, 12), Visible = false, BackColor = Theme.Light.Window };
            side.Controls.Add(Card);
            side.Layout += (s, e) => PlaceCard();
            var middle = new Panel { Dock = DockStyle.Fill };
            middle.Controls.Add(Canvas);
            middle.Controls.Add(shape);
            middle.Controls.Add(side);
            Canvas.TabIndex = 0; side.TabIndex = 1;
            var all = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 6, FixedPanel = FixedPanel.Panel1 };
            all.Panel1.Controls.Add(Devices);
            all.Panel2.Controls.Add(middle);
            devicePart = all;
            Controls.Add(all);
            if (Map != null) Controls.Add(Map);
            Controls.Add(top);
            top.TabIndex = 1; all.TabIndex = 0;
            // a quarter at most, also when the window gets narrow later: the drawing needs the room; unless somebody moved the bar
            var moved = false;
            void Quarter() { if (!moved && all.Width > Theme.Px(200)) { var wide = Math.Min(Theme.Px(300), all.Width / 4); if (all.SplitterDistance != wide) all.SplitterDistance = wide; } }
            all.SplitterMoving += (s, e) => moved = true;
            all.SizeChanged += (s, e) => Quarter();
            Quarter();
            // the mark "to check" must not be pushed out of a narrow list: the names give way, and are whole in the hover text
            KeepInView(Devices, 0);

            Clear();
            if (names.Count == 0) { head.Text = "This project has no devices."; stop.Enabled = false; }
            else Pick(0, null);
        }

        static ListView List(string name, params (string text, int width)[] columns)
        {
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None, AccessibleName = name };
            foreach (var (text, width) in columns) list.Columns.Add(text, width);
            CellTips.Attach(list);
            return list;
        }

        /// <summary>One column gives way or takes the room, so that the others stay in view at every width.</summary>
        internal static void KeepInView(ListView list, int gives)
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
            MarkMap();
            Next();
        }

        // ---------------------------------------------------------------- the map (item 56)

        const string ToMap = "Map of the network", ToDevice = "One device";

        internal void ShowMap(bool show)
        {
            if (Map == null || show == MapOpen) return;
            devicePart.Visible = !show;
            Map.Visible = show;
            MapButton.Text = show ? ToDevice : ToMap;
            if (!show) return;
            if (network == null) ReadMap();
            Map.Canvas.Focus();
        }

        void ReadMap()
        {
            if (readingMap) return;
            readingMap = true;
            Map.Show(null, "Reading the devices and their cables...");
            readMap(found => MapRead(found, null), problem => MapRead(null, "The network could not be read: " + problem));
        }

        void MapRead(NetworkMap found, string problem)
        {
            if (IsDisposed) return;
            readingMap = false;
            if (mapOutdated) { mapOutdated = false; if (MapOpen) ReadMap(); return; }      // a cable was changed while it was read
            network = found;
            Map.Show(found, problem);
            MarkMap();
        }

        /// <summary>The findings of the port checks at their cables, as far as the devices were read.</summary>
        void MarkMap()
        {
            if (network == null) return;
            if (Complete()) Map.Canvas.Replace(network);
            var checks = pictures.Where(p => p != null).SelectMany(p => p.Ports).Where(p => p.Check && p.Key != null).GroupBy(p => p.Key).ToDictionary(g => g.Key, g => string.Join(" ", g.First().Checks));
            var changed = false;
            foreach (var cable in network.Cables)
            {
                var said = string.Join(" ", new[] { cable.FromKey, cable.ToKey }.Where(checks.ContainsKey).Select(k => checks[k]));
                if (said.Length == 0) said = null;
                changed |= said != cable.Check;
                cable.Check = said;
            }
            if (changed) Map.Canvas.Again();
        }

        /// <summary>The map is read the quick way (NetworkReading); a cable or a controller only the full reading of the devices shows is added here.</summary>
        bool Complete()
        {
            var known = new HashSet<string>(network.Devices.SelectMany(d => d.Ports).SelectMany(p => p.Partners.SelectMany(o => new[] { p.Key + "\n" + o, o + "\n" + p.Key })));
            var read = pictures.Select((p, i) => (p, i)).Where(x => x.p != null && x.i < network.Devices.Count).ToList();
            var all = new Dictionary<string, (int device, PortPicture port)>();
            foreach (var (p, i) in read) foreach (var port in p.Ports.Where(o => o.Key != null && !o.IsSocket && !o.IoLink)) all[port.Key] = (i, port);
            MapPort Of(int device, PortPicture port)
            {
                var there = network.Devices[device].Ports.Find(p => p.Key == port.Key);
                if (there == null) network.Devices[device].Ports.Add(there = new MapPort { Key = port.Key, Label = (port.Label ?? "").Split(' ')[0] });
                return there;
            }
            var more = false;
            foreach (var (device, port) in all.Values)
            {
                if (port.PartnerKey == null || known.Contains(port.Key + "\n" + port.PartnerKey) || !all.TryGetValue(port.PartnerKey, out var other)) continue;
                Of(other.device, other.port);
                Of(device, port).Partners.Add(port.PartnerKey);
                known.Add(port.Key + "\n" + port.PartnerKey);
                known.Add(port.PartnerKey + "\n" + port.Key);
                more = true;
            }
            foreach (var (p, i) in read)
                if (p.Kind == DeviceKind.Controller && network.Devices[i].Kind != DeviceKind.Controller) { network.Devices[i].Kind = p.Kind; more = true; }
            if (more) network = new NetworkMap(network.Devices);
            return more;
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

        internal bool Pick(string name)
        {
            var index = names.IndexOf(name);
            if (index >= 0) Pick(index, null);
            return index >= 0;
        }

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
            shape.Text = "";
            side.Visible = false;
        }

        void ShowDevice()
        {
            var inCard = side.ContainsFocus;                // the card goes away for a moment: the keyboard stays in the tab
            Clear();
            if (inCard) Canvas.Focus();
            var picture = pictures[current];
            Canvas.Show(picture, picture != null ? null : problems[current] ?? "Reading " + names[current] + "...");
            if (picture == null) return;
            shape.Text = (picture.Ports.Count == 0 ? "No ports in this device. " : "") + (picture.Note == null ? "" : picture.Note + " ") + Canvas.Says;
            if (picture.Ports.Count == 0) return;
            var wanted = picture.Ports.FirstOrDefault(p => p.Key == wantedPort) ?? picture.Ports.FirstOrDefault(p => p.Check) ?? picture.Ports[0];
            wantedPort = null;
            Show(wanted);
        }

        void Show(PortPicture port)
        {
            Canvas.Selected = port;
            if (closed) return;
            if (port.IsSocket && (!port.IsModule || port.Channels.Any(c => c.HasTag))) ReadTags(current);
            var (text, canList) = SignalsOf(port);
            Card.Show(names[current], port, propose != null, Choices(PortCard.ConnectedTo).Count > 0 || port.PartnerCanChange && port.Partner == null, Partner(port) >= 0,
                      waiting.Where(w => w.Station == names[current] && w.Port == port.Address).ToList(), text, canList, c => TagOf(pictures[current], c));
            side.Visible = true;
            side.AutoScrollPosition = Point.Empty;
            PlaceCard();
        }

        readonly HashSet<DevicePicture> tagsAsked = new HashSet<DevicePicture>();

        /// <summary>The tags of all sockets of a device at once, when the first of them is pressed.</summary>
        void ReadTags(int index)
        {
            var picture = pictures[index];
            if (tags == null || picture.Tags != null || !tagsAsked.Add(picture)) return;
            void There()
            {
                if (IsDisposed || current != index || pictures[index] != picture) return;
                if (CardOpen && Canvas.Selected?.IsSocket == true) Show(Canvas.Selected);
            }
            tags(index, found => { picture.Tags = found; There(); }, problem => { picture.TagsProblem = problem; There(); });
        }

        /// <summary>What the card says under a channel.</summary>
        static string TagOf(DevicePicture picture, ChannelPicture channel)
        {
            if (channel.Address == null) return "The addresses of this module are not as its manual says.";
            if (picture.TagsProblem != null) return picture.TagsProblem;
            if (picture.Tags == null) return "Reading its tag...";
            if (!picture.Tags.TryGetValue(channel.Address, out var on)) return "TIA Portal names no PLC for this address.";
            if (on.Count == 0) return "No tag";
            string One(ChannelTag t) => t.Name + (t.Address == channel.Address ? "" : " (" + t.Address + ")") + (string.IsNullOrWhiteSpace(t.Comment) ? "" : ": " + t.Comment.Trim());
            return string.Join("\n", on.Take(3).Select(One)) + (on.Count > 3 ? "\nand " + (on.Count - 3) + " more" : "");
        }

        void PlaceCard()
        {
            Card.Arrange();
            Card.Location = new Point(Theme.Px(8) + side.AutoScrollPosition.X, Theme.Px(12) + side.AutoScrollPosition.Y);
        }

        internal void CloseCard()
        {
            closed = true;
            var inCard = side.ContainsFocus;
            side.Visible = false;
            if (inCard) Canvas.Focus();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && MapOpen) { ShowMap(false); return true; }
            if (keyData != Keys.Escape || !CardOpen) return base.ProcessCmdKey(ref msg, keyData);
            CloseCard();
            return true;
        }

        /// <summary>The changes of ports that wait for review now, of a person or of Claude: the card marks them, and falls back when one is gone.</summary>
        internal void ShowWaiting(List<PortWaiting> now)
        {
            string Print(List<PortWaiting> all) => string.Join("\n", all.Select(w => w.Id + " " + w.Value));
            if (Print(now) == Print(waiting)) return;
            waiting = now;
            if (CardOpen && Canvas.Selected != null) Show(Canvas.Selected);
        }

        // ---------------------------------------------------------------- changing

        /// <summary>What a setting of the selected port can be set to: words, the value for tia_set_port, and for a partner its device. Empty: it cannot be changed here.</summary>
        internal List<(string device, string text, string setting, string value)> Choices(string row)
        {
            var found = new List<(string, string, string, string)>();
            var port = Canvas.Selected;
            if (propose == null || port == null) return found;
            if (port.Choices.TryGetValue(row, out var choice)) found.AddRange(choice.To.Select(t => ((string)null, t.text, choice.Setting, t.value)));
            if (row != PortCard.ConnectedTo || !port.PartnerCanChange) return found;
            if (port.Partner != null) { found.Add((null, "Nothing (remove the partner)", "partner", "(none)")); return found; }
            for (var i = 0; i < names.Count; i++)
                if (pictures[i] != null)
                    found.AddRange(pictures[i].Ports.Where(p => p != port && p.PartnerCanChange && p.Partner == null).Select(p => (names[i], p.Label + (p.Off ? " (off)" : ""), "partner", names[i] + ", " + p.Address)));
            return found;
        }

        internal ContextMenuStrip Menu(string row)
        {
            var menu = new ContextMenuStrip();
            string station = names[current], port = Canvas.Selected?.Address;
            foreach (var group in Choices(row).GroupBy(c => c.device ?? ""))
            {
                var at = menu.Items;
                if (group.Key.Length > 0) { var device = new ToolStripMenuItem(group.Key.Replace("&", "&&")); menu.Items.Add(device); at = device.DropDownItems; }
                foreach (var c in group) at.Add(new ToolStripMenuItem(c.text.Replace("&", "&&"), null, (s, e) => propose(station, port, c.setting, c.value)));
            }
            if (row == PortCard.ConnectedTo && Canvas.Selected?.Partner == null && pictures.Any(p => p == null))
                menu.Items.Add(new ToolStripMenuItem("Devices that are not read yet are missing here") { Enabled = false });
            else if (menu.Items.Count == 0) menu.Items.Add(new ToolStripMenuItem("No other port is free") { Enabled = false });
            return menu;
        }

        /// <summary>A switch and "Remove" have one answer; the rest is a list. Either way the change only goes to the review.</summary>
        void Ask(string row, Control at)
        {
            var choices = Choices(row);
            if (at is CardSwitch || row == PortCard.ConnectedTo && Canvas.Selected?.Partner != null)
            {
                if (choices.Count == 1) propose(names[current], Canvas.Selected.Address, choices[0].setting, choices[0].value);
            }
            else Menu(row).Show(at, new Point(0, at.Height));
        }

        /// <summary>After a change was applied: these devices once more, and those at the other end of their cables.</summary>
        internal void ReadAgain(IEnumerable<string> stations)
        {
            var again = new HashSet<string>(stations);
            network = null;                                  // a cable may have changed
            mapOutdated = readingMap;
            if (MapOpen) ReadMap();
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

        /// <summary>The line about tags and addresses (item 44): the button, or why there is none. A partner that was not read yet gets the button without a number.</summary>
        (string text, bool canList) SignalsOf(PortPicture port)
        {
            string Button(int? ranges) => "Tags and addresses" + (ranges == null ? "" : " (" + ranges + (ranges == 1 ? " range)" : " ranges)"));
            if (signals == null) return (null, false);
            if (port.IsSocket) return port.Addresses == 0 ? (null, false) : ("Tags and where they are used", true);
            if (port.IoLink) return port.Addresses == 0 ? ("No addresses of its own, so no tags.", false) : (Button(port.Addresses), true);
            if (port.Partner == null) return ("Tags: not known here, because the topology of the project names no partner.", false);
            var at = Partner(port);
            if (at < 0) return ("Tags: not known here, because the partner is not among the devices.", false);
            var partner = pictures[at];
            return partner == null ? (Button(null), true)
                 : partner.Kind == DeviceKind.Controller ? (names[at] + " is a PLC: the tags are at the ports of its devices.", false)
                 : partner.Addresses == 0 ? (names[at] + " has no input or output addresses of its own.", false) : (Button(partner.Addresses), true);
        }

        void ListSignals()
        {
            var port = Canvas.Selected;
            if (port == null) return;
            if (port.IoLink || port.IsSocket) signals(current, port.Key, names[current] + ", " + (port.IsHousing ? "all inputs and outputs" : port.IsModule ? "slot " + port.On.Slot : (port.IsSocket ? "slot " + port.On.Slot + ", " : "") + port.Label));
            else signals(Partner(port), null, names[current] + ", " + port.Label);
        }

        int Partner(PortPicture port) => port?.PartnerDevice == null ? -1 : names.IndexOf(port.PartnerDevice);

        internal void GoToPartner()
        {
            var port = Canvas.Selected;
            var at = Partner(port);
            if (at >= 0) Pick(at, port.PartnerKey);
        }

        public void ApplyTheme(Palette p)
        {
            BackColor = p.Surface;
            head.ForeColor = p.Muted;
            shape.ForeColor = p.Muted;
            Canvas.Invalidate();
        }
    }

    /// <summary>A docked label as high as its text needs at the width that is left for it: a plain one stays on one line.</summary>
    internal sealed class WrapLabel : Label
    {
        int left;

        /// <summary>The layout asks with the width that is left; the label itself, when its text changes, asks with none: then the last one counts.</summary>
        public override Size GetPreferredSize(Size proposed)
        {
            if (proposed.Width > 1) left = proposed.Width;
            return base.GetPreferredSize(new Size(left, 0));
        }
    }

    /// <summary>The drawing of one device: a click or the arrow keys choose a port, Home and End the first and the last; Enter, or a click on the same port, opens and closes its card.</summary>
    internal sealed class DeviceCanvas : Panel, IThemed
    {
        static readonly ToolTip Tips = new ToolTip();
        DeviceLayout layout;
        PortPicture selected, tipped;
        string message;
        float zoom = 1f;
        internal Size DrawnSize { get; private set; }

        /// <summary>Pressed, with the mouse or with Enter; and only gone to, with the arrow keys.</summary>
        public event Action<PortPicture> PortPicked, PortMoved;
        internal string Says => layout == null ? "" : layout.Says;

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

        void Name4Readers()
        {
            AccessibleName = layout == null ? message : layout.Shape.Words + " " + layout.Device.Name + (selected == null ? "" : ". " + selected.InWords) + ". " + Says;
            if (!IsHandleCreated) return;
            AccessibilityNotifyClients(AccessibleEvents.NameChange, -1);
            var at = layout == null || selected == null ? -1 : layout.Ports.FindIndex(p => p.port == selected);
            if (at >= 0 && Focused) AccessibilityNotifyClients(AccessibleEvents.Focus, at);      // so that a screen reader says each port
        }

        protected override AccessibleObject CreateAccessibilityInstance() => new Drawing(this);

        /// <summary>For a screen reader: the drawing, with every port in it as a button.</summary>
        sealed class Drawing : ControlAccessibleObject
        {
            readonly DeviceCanvas canvas;
            public Drawing(DeviceCanvas canvas) : base(canvas) { this.canvas = canvas; }
            int Count => canvas.layout?.Ports.Count ?? 0;
            public override int GetChildCount() => Count;
            public override AccessibleObject GetChild(int index) => index >= 0 && index < Count ? new OnePort(this, canvas, canvas.layout.Ports[index].port) : null;
            AccessibleObject Chosen => canvas.selected == null ? null : new OnePort(this, canvas, canvas.selected);
            public override AccessibleObject GetSelected() => Chosen;
            public override AccessibleObject GetFocused() => canvas.Focused ? Chosen ?? this : null;
            public override AccessibleObject HitTest(int x, int y) => canvas.PortAt(canvas.PointToClient(new Point(x, y))) is PortPicture port ? new OnePort(this, canvas, port) : base.HitTest(x, y);
        }

        sealed class OnePort : AccessibleObject
        {
            readonly AccessibleObject parent;
            readonly DeviceCanvas canvas;
            readonly PortPicture port;
            public OnePort(AccessibleObject parent, DeviceCanvas canvas, PortPicture port) { this.parent = parent; this.canvas = canvas; this.port = port; }
            public override string Name => port.InWords;
            public override AccessibleRole Role => AccessibleRole.PushButton;
            public override AccessibleObject Parent => parent;
            public override string DefaultAction => "Press";
            public override void DoDefaultAction() => canvas.PortPicked?.Invoke(port);
            public override AccessibleStates State => AccessibleStates.Focusable | AccessibleStates.Selectable | (canvas.selected != port ? 0 : AccessibleStates.Selected | (canvas.Focused ? AccessibleStates.Focused : 0));
            public override Rectangle Bounds
            {
                get
                {
                    if (canvas.layout == null || !canvas.layout.Ports.Any(p => p.port == port)) return Rectangle.Empty;       // another device by now
                    var box = canvas.layout.Ports.First(p => p.port == port).box;
                    return canvas.RectangleToScreen(new Rectangle((int)(box.X * canvas.zoom) + canvas.AutoScrollPosition.X, (int)(box.Y * canvas.zoom) + canvas.AutoScrollPosition.Y, (int)(box.W * canvas.zoom), (int)(box.H * canvas.zoom)));
                }
            }
        }

        /// <summary>As big as there is room for, up to 100 % of this screen; below 60 % the labels could not be read, so then it scrolls.</summary>
        void Fit()
        {
            if (layout != null)
            {
                var room = Math.Min((float)Width / layout.Width, (float)Height / layout.Height);
                zoom = Theme.UiScale * Math.Max(.6f, Math.Min(1f, room / Theme.UiScale));
                var size = new Size((int)Math.Floor(layout.Width * zoom), (int)Math.Floor(layout.Height * zoom));
                DrawnSize = size;
                // a bar takes room itself: with an area that fits only without bars, two of them would keep each other alive
                if (size.Width <= Width && size.Height <= Height) size = Size.Empty;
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
            keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Up || keyData == Keys.Down || keyData == Keys.Enter || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            var (dx, dy) = e.KeyCode == Keys.Left ? (-1, 0) : e.KeyCode == Keys.Right ? (1, 0) : e.KeyCode == Keys.Up ? (0, -1) : e.KeyCode == Keys.Down ? (0, 1) : (0, 0);
            if (layout != null && e.Modifiers == Keys.None && (dx != 0 || dy != 0))
            {
                e.Handled = true;
                var next = layout.Next(selected, dx, dy);
                if (next != null && next != selected) PortMoved?.Invoke(next);
            }
            else if (layout != null && layout.Ports.Count > 0 && e.Modifiers == Keys.None && (e.KeyCode == Keys.Home || e.KeyCode == Keys.End))
            {
                e.Handled = true;
                PortMoved?.Invoke((e.KeyCode == Keys.Home ? layout.Ports.First() : layout.Ports.Last()).port);
            }
            else if (selected != null && e.Modifiers == Keys.None && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space))
            {
                e.Handled = e.SuppressKeyPress = true;
                PortPicked?.Invoke(selected);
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
