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
    /// <summary>A change of a port that waits for review: Value as tia_set_port takes it.</summary>
    internal sealed class PortWaiting
    {
        public string Id, Station, Port, Setting, Value;
    }

    /// <summary>
    /// The small card beside the drawing (backlog item 43, after docs/port-panel-sketch.html): what matters about the selected port, the rest behind "more settings".
    /// Nothing here changes the project: a switch or a list only asks for a change (<see cref="Asked"/>), and until it is applied the card shows it hollow, with the old and the new value.
    /// It places its parts itself, in the pixels of the screen, so it is as high as its content at every scaling.
    /// </summary>
    internal sealed class PortCard : Panel, IThemed
    {
        public const int Wide = 300;
        internal const string ConnectedTo = "Connected to", NotThere = "not available";
        static readonly string[] First = { "Port", "Speed and duplex", "Port monitoring" }, FirstIoLink = { "Set to", "Addresses" };

        /// <summary>One line of the card: what stands left, right and below.</summary>
        sealed class Line { public Control Left, Right, Below; public bool More, Whole; public int Gap; }

        readonly List<Line> lines = new List<Line>();
        CardLabel title, where, pill;
        FlatButton close;
        CardButton more;
        bool open;

        public event Action Closed, ToPartner, Signals;
        /// <summary>A setting was pressed: its name, and the control to open a list at.</summary>
        public event Action<string, Control> Asked;
        /// <summary>A setting that waits was pressed: the id of its change.</summary>
        public event Action<string> Review;

        public PortCard()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AccessibleRole = AccessibleRole.Grouping;
        }

        /// <summary>Every text on the card that can be seen now, for tests and a look from outside.</summary>
        internal List<string> Texts => Controls.Cast<Control>().Where(c => c.Tag as string != "hidden" && !(c is FlatButton)).Select(c => c is CardButton b && b.Caption != null ? b.Caption + ": " + b.Text : c is CardSwitch ? c.AccessibleName : c.Text).ToList();
        internal Control Part(string name) => Controls.Cast<Control>().FirstOrDefault(c => c.Name == name && c.Tag as string != "hidden");

        public void Show(string device, PortPicture port, bool canChange, bool canChoosePartner, bool partnerThere, List<PortWaiting> waiting, string signals = null, bool canList = false, Func<ChannelPicture, string> tagOf = null)
        {
            var focused = Controls.Cast<Control>().FirstOrDefault(c => c.Focused)?.Name;
            SuspendLayout();
            foreach (var c in Controls.Cast<Control>().ToList()) { Controls.Remove(c); c.Dispose(); }
            lines.Clear();
            more = null;
            AccessibleName = (port.IsHousing ? "Inputs and outputs, " : port.IsModule ? "I/O module, " : port.Spot?.Terminal == true ? "Terminal " : port.IsSocket ? "Socket " : "Port ") + port.Label + " of " + device;

            title = Words(port.IsHousing ? "Inputs and outputs" : port.IsModule ? "Slot " + port.On.Slot : port.Label, p => p.Text, Theme.Semibold(13f));
            pill = Words(port.IsHousing ? port.Label.Substring(5) : port.IsModule ? "I/O module" : port.IsSocket ? (port.On.Front.AreaOf(port.Spot) == 'I' ? "Inputs" : "Outputs") : port.Off ? "Off" : port.IoLink ? "IO-Link port" : port.Partner != null ? "Connected" : "Free", p => !port.Off && (port.IoLink || port.Partner != null) ? p.Success : p.Muted, Theme.Semibold(8.5f));
            where = Words(device + ", " + port.Title, p => p.Muted, Theme.Font(8.5f));
            if (port.Checks.Count > 0)
            {
                var check = Words(string.Join("\n", port.Checks.Select(c => "Check: " + c)), p => p.Error, Theme.Font(9f));
                check.Paper = p => Mix(p.Error, p.Surface, .1f);
                check.Padding = new Padding(Theme.Px(8), Theme.Px(6), Theme.Px(8), Theme.Px(6));
                lines.Add(new Line { Left = check, Whole = true, Gap = 6 });
            }

            foreach (var channel in port.Channels ?? new List<ChannelPicture>())
                lines.Add(new Line { Left = Words(port.IsModule ? channel.Pin : (port.Spot?.Terminal == true ? "Terminal " : "Pin ") + channel.Pin, p => p.Muted, Theme.Font(9f)), Right = Words(channel.Address ?? NotThere, p => channel.Address == null ? p.Muted : p.Text, Theme.Semibold(9f)),
                                     Below = tagOf == null || port.IsModule && !channel.HasTag ? null : Words(tagOf(channel), p => p.Text, Theme.Font(9f)) });

            if (port.IsModule) lines.Add(new Line { Left = Words(port.IsHousing && port.Channels.Any(c => c.HasTag) ? "Sockets and pins are named as in the maker's device file. Where each socket is on the housing is not known here." : port.IsHousing ? "The device is one housing; the slots are how the project divides its data. Which of its connections an address belongs to is not known here." : port.On?.Front?.About is string about ? about : port.On?.Front?.Whole != null ? "The addresses are those of the whole module, not of one of its connections." : "Where its sockets are and which channel each has is not known here.", p => p.Muted, Theme.Font(8.5f)), Whole = true, Gap = 4 });

            if (!port.IoLink && !port.IsSocket)
            {
                var asked = waiting.FirstOrDefault(w => w.Setting == "partner");
                var go = Add(new CardButton { Name = ConnectedTo, Caption = ConnectedTo, Text = port.Partner ?? "Nothing in the topology", Glyph = partnerThere ? '>' : ' ', Enabled = partnerThere, Border = true });
                go.AccessibleName = ConnectedTo + ": " + go.Text + (partnerThere ? ". Go to the partner" : "");
                go.Click += (s, e) => ToPartner?.Invoke();
                CardButton choose = null;
                if (canChange && (canChoosePartner || asked != null))
                {
                    choose = Add(new CardButton { Name = "Partner", Text = asked != null ? "Review" : port.Partner == null ? "Choose" : "Remove", Border = true });
                    choose.AccessibleName = asked != null ? "Review the change of the partner" : port.Partner == null ? "Choose a partner" : "Remove the partner";
                    Press(choose, ConnectedTo, asked);
                }
                lines.Add(new Line { Left = go, Right = choose, Whole = true, Gap = 6, Below = asked == null ? null : Note(port.Partner ?? "Nothing", asked.Value == "(none)" ? "Nothing" : asked.Value) });
            }

            if (signals != null && !canList) lines.Add(new Line { Left = Words(signals, p => p.Muted, Theme.Font(8.5f)), Whole = true, Gap = 4 });
            else if (signals != null)
            {
                var list = Add(new CardButton { Name = "Signals", Text = signals, Glyph = '>', Border = true });
                list.AccessibleName = signals + ". Opens a window";
                list.Click += (s, e) => Signals?.Invoke();
                lines.Add(new Line { Left = list, Whole = true, Gap = 6 });
            }

            var first = port.IoLink ? FirstIoLink : First;
            var rest = port.Settings.Where(s => !first.Contains(s.name)).ToList();
            foreach (var name in first)
                foreach (var s in port.Settings.Where(s => s.name == name)) Row(port, s.name, s.value, canChange, waiting, false);
            var there = rest.Where(s => s.value != NotThere).ToList();
            var gone = rest.Where(s => s.value == NotThere).Select(s => s.name).ToList();
            if (there.Count > 0)
            {
                more = Add(new CardButton { Name = "More", Text = there.Count + (there.Count == 1 ? " more setting" : " more settings"), Quiet = true });
                more.Click += (s, e) => { open = !open; Arrange(); };
                lines.Add(new Line { Left = more, Whole = true, Gap = 4 });
                foreach (var (name, value) in there) Row(port, name, value, canChange, waiting, true);
            }
            if (gone.Count > 0)
            {
                var left = Words(gone.Count + (gone.Count == 1 ? " setting is" : " settings are") + " not available on this port: " + string.Join(", ", gone) + ".", p => p.Muted, Theme.Font(8.5f));
                lines.Add(new Line { Left = left, Whole = true, More = there.Count > 0, Gap = 2 });
            }

            close = Add(new FlatButton("", "close", (s, e) => Closed?.Invoke(), "Close the card (Esc)") { IconOnly = true, Name = "Close" });
            var tab = 0;
            foreach (Control c in Controls) c.TabIndex = tab++;
            foreach (Control c in Controls) { Theme.ScaleToScreen(c); Theme.Apply(c); }
            ResumeLayout(false);
            Arrange();
            if (focused != null) (Part(focused) ?? close).Focus();
        }

        void Row(PortPicture port, string name, string value, bool canChange, List<PortWaiting> waiting, bool behind)
        {
            port.Choices.TryGetValue(name, out var choice);
            var asked = choice == null ? null : waiting.FirstOrDefault(w => w.Setting == choice.Setting);
            var wanted = asked == null ? null : choice.To.Where(t => string.Equals(t.value, asked.Value, StringComparison.OrdinalIgnoreCase)).Select(t => t.text).FirstOrDefault() ?? asked.Value;
            Control right;
            if (choice == null || !canChange) right = Words(value, p => value == NotThere ? p.Muted : p.Text, Theme.Semibold(9f));
            else if (value == "On" || value == "Off") right = Add(new CardSwitch { On = (wanted ?? value) == "On", Waiting = asked != null, Name = name });
            else right = Add(new CardButton { Text = wanted ?? value, Glyph = 'v', Border = true, Waiting = asked != null, Name = name });
            if (right is CardButton || right is CardSwitch)
            {
                right.AccessibleName = name + ": " + (wanted ?? value) + (asked == null ? "" : ", waits for review");
                Press(right, name, asked);
            }
            lines.Add(new Line { Left = Words(name, p => p.Muted, Theme.Font(9f)), Right = right, More = behind, Below = asked == null ? null : Note(value, wanted) });
        }

        /// <summary>A setting that waits already opens its review: a second change of it would only wait behind the first.</summary>
        void Press(Control c, string name, PortWaiting asked) => c.Click += (s, e) => { if (asked != null) Review?.Invoke(asked.Id); else Asked?.Invoke(name, c); };

        CardLabel Note(string old, string wanted) => Words("Waits for review: " + old + " → " + wanted, p => p.Accent, Theme.Font(8.5f));

        T Add<T>(T c) where T : Control { Controls.Add(c); return c; }
        CardLabel Words(string text, Func<Palette, Color> ink, Font font) => Add(new CardLabel { Text = text, Ink = ink, Font = font, UseMnemonic = false, AutoSize = false, TabStop = false });

        static Color Mix(Color a, Color b, float part) => Color.FromArgb((int)(a.R * part + b.R * (1 - part)), (int)(a.G * part + b.G * (1 - part)), (int)(a.B * part + b.B * (1 - part)));

        // ---------------------------------------------------------------- places

        static int High(Control c, int width) => TextRenderer.MeasureText(c.Text, c.Font, new Size(Math.Max(20, width - c.Padding.Horizontal - Theme.Px(6)), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + c.Padding.Vertical + Theme.Px(2);      // a label keeps a margin of its own
        static int Long(Control c) => TextRenderer.MeasureText(c.Text, c.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + Theme.Px(6);

        internal void Arrange()
        {
            if (lines.Count == 0) return;
            int side = Theme.Px(14), width = Theme.Px(Wide), inner = width - 2 * side, button = Theme.Px(32), y = Theme.Px(10);
            SuspendLayout();
            var pillWidth = Long(pill);
            close.SetBounds(width - Theme.Px(6) - close.Width, y - Theme.Px(3), close.Width, button);
            pill.SetBounds(close.Left - pillWidth - Theme.Px(2), y, pillWidth, Theme.Px(26));
            title.SetBounds(side, y, pill.Left - side, Theme.Px(26));
            pill.TextAlign = title.TextAlign = ContentAlignment.MiddleLeft;
            title.AutoEllipsis = true;
            y += Theme.Px(30);
            where.SetBounds(side, y, inner, High(where, inner));
            y = where.Bottom + Theme.Px(6);
            foreach (var line in lines)
            {
                var seen = !line.More || open;
                foreach (var c in new[] { line.Left, line.Right, line.Below }) if (c != null) { c.Visible = seen; c.Tag = seen ? null : "hidden"; }
                if (!seen) continue;
                y += Theme.Px(line.Gap);
                if (line.Whole)
                {
                    var beside = line.Right == null ? 0 : ((CardButton)line.Right).Needs + Theme.Px(6);
                    var high = line.Left is CardButton b ? b.Caption == null ? button : Theme.Px(48) : High(line.Left, inner);
                    line.Left.SetBounds(side, y, inner - beside, high);
                    line.Right?.SetBounds(side + inner - beside + Theme.Px(6), y, beside - Theme.Px(6), high);
                    y += high;
                }
                else
                {
                    int name = Long(line.Left), room = inner - name - Theme.Px(10), high = Theme.Px(34);
                    var needs = line.Right is CardButton b ? b.Needs : line.Right is CardSwitch ? Theme.Px(CardSwitch.Wide) : Long(line.Right);
                    if (needs <= room)
                    {
                        line.Left.SetBounds(side, y, name, high);
                        line.Right.SetBounds(side + inner - needs, y + (line.Right is CardLabel ? 0 : Theme.Px(2)), needs, line.Right is CardLabel ? high : Theme.Px(30));
                        foreach (var l in new[] { line.Left, line.Right }.OfType<CardLabel>()) l.TextAlign = ContentAlignment.MiddleLeft;
                        y += high;
                    }
                    else                // a long value gets the whole width below its name
                    {
                        line.Left.SetBounds(side, y + Theme.Px(6), inner, High(line.Left, inner));
                        line.Right.SetBounds(side, line.Left.Bottom, inner, line.Right is CardLabel ? High(line.Right, inner) : Theme.Px(30));
                        foreach (var l in new[] { line.Left, line.Right }.OfType<CardLabel>()) l.TextAlign = ContentAlignment.TopLeft;
                        y = line.Right.Bottom + Theme.Px(4);
                    }
                }
                if (line.Below == null) continue;
                line.Below.SetBounds(side, y, inner, High(line.Below, inner));
                y = line.Below.Bottom + Theme.Px(4);
            }
            if (more != null) { more.Glyph = open ? '^' : 'v'; more.AccessibleName = more.Text + (open ? ", shown" : ", hidden"); more.Invalidate(); }
            Size = new Size(width, y + Theme.Px(12));
            ResumeLayout(false);
            Invalidate();
        }

        public void ApplyTheme(Palette p) { BackColor = p.Window; Invalidate(true); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRounded(e.Graphics, Theme.Current.Surface, r, Theme.Px(10));
            Theme.DrawRounded(e.Graphics, Theme.Current.Border, r, Theme.Px(10));
        }
    }

    /// <summary>A text on the card, in a colour of the theme.</summary>
    internal sealed class CardLabel : Label, IThemed
    {
        public Func<Palette, Color> Ink, Paper = p => p.Surface;
        public void ApplyTheme(Palette p) { ForeColor = Ink(p); BackColor = Paper(p); }
    }

    /// <summary>What the keyboard and the mouse do is the same for the card's buttons and switches.</summary>
    internal abstract class CardPart : Control, IThemed
    {
        protected bool Hover;
        /// <summary>Its change waits for review: drawn hollow, so that it does not look like the project.</summary>
        public bool Waiting { get; set; }

        protected CardPart()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Font = Theme.Font(9f);
            Cursor = Cursors.Hand;
        }

        public void ApplyTheme(Palette p) { BackColor = p.Surface; Invalidate(); }
        protected override bool IsInputKey(Keys keyData) => keyData == Keys.Enter || keyData == Keys.Space || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && e.Modifiers == Keys.None && Enabled) { e.Handled = e.SuppressKeyPress = true; OnClick(EventArgs.Empty); return; }
            base.OnKeyDown(e);
        }

        protected override void OnMouseDown(MouseEventArgs e) { Focus(); base.OnMouseDown(e); }
        protected override void OnMouseEnter(EventArgs e) { Hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Draw(e.Graphics, Theme.Current);
            if (Focused && ShowFocusCues) Theme.DrawRounded(e.Graphics, Theme.Current.Accent, new RectangleF(1f, 1f, Width - 2.5f, Height - 2.5f), Theme.Px(6), 2f);
        }

        protected abstract void Draw(Graphics g, Palette p);
    }

    /// <summary>A button with an optional small line above its text and an arrow at its end: '>' goes somewhere, 'v' and '^' open and close.</summary>
    internal sealed class CardButton : CardPart
    {
        static readonly ToolTip Tips = new ToolTip();
        public string Caption;
        public char Glyph = ' ';
        public bool Border, Quiet;

        public CardButton() { AccessibleRole = AccessibleRole.PushButton; }

        internal int Needs => TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.NoPrefix).Width + Theme.Px(Glyph == ' ' ? 18 : 34);

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Tips.SetToolTip(this, Needs > Width ? Text : null);
        }

        protected override void Draw(Graphics g, Palette p)
        {
            var r = new RectangleF(.5f, .5f, Width - 1.5f, Height - 1.5f);
            if (Enabled && Hover) Theme.FillRounded(g, p.Hover, r, Theme.Px(6));
            if (Border) Theme.DrawRounded(g, Waiting ? p.Accent : p.Border, r, Theme.Px(6));
            int left = Quiet ? 0 : Theme.Px(9), end = Glyph == ' ' ? Theme.Px(6) : Theme.Px(24);
            const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
            var ink = Waiting ? p.Accent : Quiet || !Enabled ? p.Muted : p.Text;
            if (Caption == null) TextRenderer.DrawText(g, Text, Font, new Rectangle(left, 0, Width - left - end, Height), ink, flags);
            else
            {
                TextRenderer.DrawText(g, Caption, Theme.Font(8.5f), new Rectangle(left, Theme.Px(5), Width - left - end, Height / 2 - Theme.Px(5)), p.Muted, flags);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(left, Height / 2, Width - left - end, Height / 2 - Theme.Px(5)), ink, flags);
            }
            if (Glyph == ' ') return;
            float x = Width - Theme.Px(14), y = Height / 2f, a = Theme.Px(4);
            var points = Glyph == '>' ? new[] { new PointF(x - a / 2, y - a), new PointF(x + a / 2, y), new PointF(x - a / 2, y + a) }
                       : Glyph == 'v' ? new[] { new PointF(x - a, y - a / 2), new PointF(x, y + a / 2), new PointF(x + a, y - a / 2) }
                       : new[] { new PointF(x - a, y + a / 2), new PointF(x, y - a / 2), new PointF(x + a, y + a / 2) };
            using (var pen = new Pen(p.Muted, Theme.Px(2))) g.DrawLines(pen, points);
        }
    }

    /// <summary>On or off. A press only asks; the owner of the card says when it is something else.</summary>
    internal sealed class CardSwitch : CardPart
    {
        public const int Wide = 50;
        public bool On;

        public CardSwitch() { AccessibleRole = AccessibleRole.CheckButton; }

        protected override AccessibleObject CreateAccessibilityInstance() => new Said(this);

        sealed class Said : ControlAccessibleObject
        {
            readonly CardSwitch owner;
            public Said(CardSwitch owner) : base(owner) { this.owner = owner; }
            public override AccessibleStates State => base.State | (owner.On ? AccessibleStates.Checked : 0);
        }

        protected override void Draw(Graphics g, Palette p)
        {
            float w = Theme.Px(38), h = Theme.Px(20), x = Width - w - Theme.Px(5), y = (Height - h) / 2f, knob = h - Theme.Px(6);
            var track = new RectangleF(x, y, w, h);
            if (Waiting) Theme.DrawRounded(g, p.Accent, track, h / 2, Theme.Px(2));
            else Theme.FillRounded(g, On ? p.Accent : p.Muted, track, h / 2);
            using (var brush = new SolidBrush(Waiting ? p.Accent : Color.White))
                g.FillEllipse(brush, On ? x + w - knob - Theme.Px(3) : x + Theme.Px(3), y + Theme.Px(3), knob, knob);
        }
    }
}
#endif
