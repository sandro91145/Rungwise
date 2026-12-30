#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.App
{
    /// <summary>Tags, program and hardware of one PLC that do not fit together (backlog item 46), as a list with the way to the tag table, the device and each use.</summary>
    internal sealed class AddressWindow : Form
    {
        internal static readonly (AddressCheck.Kind kind, string one)[] Kinds =
        {
            (AddressCheck.Kind.TagOutside, "Tag outside every module"), (AddressCheck.Kind.TagPast, "Tag reaches past its module"), (AddressCheck.Kind.UseOutside, "Used, but no module there"),
            (AddressCheck.Kind.SameBits, "Also on the same bits"), (AddressCheck.Kind.ModuleUnused, "Module without tag or use"),
        };

        readonly Action<AddressWindow> read;
        readonly Func<Usage, string> openUse;
        readonly Func<string, string> openTable, showDevice;
        readonly Label summary, usesHead, note, message;
        readonly FlatButton go, again;
        readonly SearchBox search;
        readonly ComboBox only;
        readonly SplitContainer split;
        AddressCheck check;
        List<string> notRead = new List<string>();

        internal ListView Rows { get; }
        internal ListView Uses { get; }
        internal string Summary => summary.Text;
        internal string Note => note.Text;
        internal string Message => split.Visible ? null : message.Text;
        internal string UsesHead => usesHead.Text;
        internal SearchBox Search => search;
        internal ComboBox Only => only;
        internal FlatButton Go => go;

        /// <param name="read">Starts the reading; it answers with <see cref="Show(AddressCheck, List{string})"/> or <see cref="Failed"/>.</param>
        /// <param name="openUse">Opens a use, a tag table or a device in the main window; the answer is why it could not, or null.</param>
        public AddressWindow(string plc, Action<AddressWindow> read, Func<Usage, string> openUse, Func<string, string> openTable, Func<string, string> showDevice)
        {
            this.read = read;
            this.openUse = openUse;
            this.openTable = openTable;
            this.showDevice = showDevice;
            Text = "Tags and hardware - " + plc;
            Font = Theme.Font(9f);
            AutoScaleMode = AutoScaleMode.None;      // Theme.ScaleToScreen, once the controls are there
            ShowIcon = ShowInTaskbar = false;
            KeyPreview = true;
            ClientSize = new Size(980, 580);
            MinimumSize = new Size(620, 400);

            var head = new Label { Dock = DockStyle.Top, Height = 30, Text = "Tags and hardware of " + plc, Font = Theme.Semibold(12f), UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            summary = new Label { Dock = DockStyle.Top, Height = 24, UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            search = new SearchBox("Search address, tag, device, block") { Width = 260, Margin = new Padding(0, 4, 8, 0) };
            search.Box.TextChanged += (s, e) => Fill();
            only = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230, Margin = new Padding(0, 8, 8, 0), AccessibleName = "Show only" };
            only.Items.Add("Everything");
            foreach (var k in Kinds) only.Items.Add(k.one);
            only.SelectedIndex = 0;
            only.SelectedIndexChanged += (s, e) => Fill();
            go = new FlatButton("Show the device", "port", (s, e) => GoThere(), "To the tag table or the device of the chosen line; a double-click does the same") { Margin = new Padding(0, 4, 8, 0), Enabled = false };
            again = new FlatButton("Read again", "refresh", (s, e) => Start(), "Read the devices, tags and blocks again") { Margin = new Padding(0, 4, 0, 0) };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, WrapContents = false };
            bar.Controls.AddRange(new Control[] { search, only, go, again });

            Rows = SignalsWindow.List("Findings", ("What", 180), ("Address", 150), ("Tag or module", 300), ("Type", 110), ("Used in", 220));
            Rows.SelectedIndexChanged += (s, e) => ShowUses();
            Rows.ItemActivate += (s, e) => GoThere();
            Uses = SignalsWindow.List("Used in", ("Block", 230), ("Where", 290), ("Access", 90), ("Operand", 240));
            Uses.Activation = ItemActivation.OneClick;
            Uses.ItemActivate += (s, e) => { if (Uses.SelectedItems.Count > 0 && Uses.SelectedItems[0].Tag is Usage use) Said(openUse(use)); };
            PortsView.KeepInView(Rows, 2);
            PortsView.KeepInView(Uses, 1);
            usesHead = new Label { Dock = DockStyle.Top, Height = 28, UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Semibold(9f) };
            split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 6, Visible = false };
            split.Panel1.Controls.Add(Rows);
            split.Panel2.Controls.Add(Uses);
            split.Panel2.Controls.Add(usesHead);
            message = new Label { Dock = DockStyle.Fill, UseMnemonic = false, Padding = new Padding(0, 16, 0, 0) };
            note = new Label { Dock = DockStyle.Bottom, Height = 70, UseMnemonic = false, AutoEllipsis = true, Padding = new Padding(0, 6, 0, 0) };

            var all = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 8, 14, 8) };
            all.Controls.AddRange(new Control[] { split, message, note, bar, summary, head });
            Controls.Add(all);
            bar.TabIndex = 0; split.TabIndex = 1;

            Theme.ScaleToScreen(this);
            split.SplitterDistance = Math.Max(split.Panel1MinSize, split.Height * 2 / 3);
            HandleCreated += (s, e) => Theme.ApplyTitleBar(this);
            Load += (s, e) => Style();
            Start();
        }

        internal void Style()
        {
            Theme.Apply(this);
            foreach (var l in new[] { summary, note }) l.ForeColor = Theme.Current.Muted;
        }

        void Start()
        {
            check = null;
            again.Enabled = go.Enabled = false;
            summary.Text = note.Text = "";
            Say("Reading the devices...");
            read(this);
        }

        void Say(string text) { message.Text = text; split.Visible = false; message.Visible = true; }

        internal void Progress(string text) { if (!IsDisposed && check == null) message.Text = text + "\n\nThe first time this reads every block, about a minute for 1000 of them."; }

        internal void Failed(string why) { if (IsDisposed) return; again.Enabled = true; Say(why); }

        internal void Show(AddressCheck now, List<string> notRead)
        {
            if (IsDisposed) return;
            check = now;
            this.notRead = notRead;
            again.Enabled = true;
            summary.Text = now.Tags + " input and output tags and " + now.Modules + " modules with addresses compared. " + (now.Findings.Count == 1 ? "1 line" : now.Findings.Count + " lines") + " to check";
            for (var i = 0; i < Kinds.Length; i++) only.Items[i + 1] = Kinds[i].one + " (" + now.Of(Kinds[i].kind).Count() + ")";
            note.Text = (notRead.Count > 0 ? "Not read: " + string.Join("; ", notRead) + ". " : "")
                      + string.Concat(now.LeftOut().Select(l => "Not listed: " + l + ". "))
                      + "A list to check, not a verdict: an address can be kept for a later station or be exchanged with another PLC. " + SignalsWindow.NoProof;
            note.AccessibleName = note.Text;
            if (now.Findings.Count == 0) { Say("Nothing found: every tag has its module and every module a tag or a use."); return; }
            message.Visible = false;
            split.Visible = true;
            Fill();
        }

        void Fill()
        {
            if (check == null) return;
            var text = search.Box.Text.Trim();
            bool Has(string s) => s != null && s.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
            var chosen = Chosen;
            Rows.BeginUpdate();
            Rows.Items.Clear();
            foreach (var f in check.Findings.Where(f => only.SelectedIndex <= 0 || f.Kind == Kinds[only.SelectedIndex - 1].kind))
            {
                if (text.Length > 0 && !Has(f.Address) && !Has(f.What) && !f.Tags.Any(t => Has(t.Comment)) && !f.Uses.Any(u => Has(u.Block))) continue;
                var item = new ListViewItem(new[]
                {
                    Kinds.First(k => k.kind == f.Kind).one, f.Address, f.What + (f.Note == null ? "" : "  (" + f.Note + ")"), string.Join(", ", f.Tags.Select(t => t.Type).Distinct()),
                    f.Kind == AddressCheck.Kind.SameBits ? "" : f.UsedIn,
                }) { Tag = f };
                Rows.Items.Add(item);
                if (f == chosen) item.Selected = item.Focused = true;
            }
            if (Rows.SelectedItems.Count == 0 && Rows.Items.Count > 0) Rows.Items[0].Selected = Rows.Items[0].Focused = true;
            Rows.EndUpdate();
            ShowUses();
        }

        AddressCheck.Finding Chosen => Rows.SelectedItems.Count > 0 ? Rows.SelectedItems[0].Tag as AddressCheck.Finding : null;

        void ShowUses()
        {
            var f = Chosen;
            Uses.BeginUpdate();
            Uses.Items.Clear();
            foreach (var u in (f?.Uses ?? new List<Usage>()).Take(500))
                Uses.Items.Add(new ListViewItem(new[] { u.Block, u.Where + (string.IsNullOrEmpty(u.NetworkTitle) || u.Place != null ? "" : "  " + u.NetworkTitle), AppForm.AccessText(u.Access), u.Operand }) { Tag = u });
            Uses.EndUpdate();
            go.Text = f?.Device != null ? "Show the device" : "Open the tag table";
            go.Enabled = f != null && (f.Device != null || f.Tags.Any(t => t.Table != null));
            usesHead.Text = f == null ? "" : f.Kind == AddressCheck.Kind.SameBits ? "Two names for the same bits: search each tag to see its uses"
                : f.Uses.Count == 0 ? f.What + ": no use found" : (f.Tags.Count > 0 ? f.What : f.Address) + " is used " + f.Uses.Count + (f.Uses.Count == 1 ? " time" : " times") + ". Press one to open it";
        }

        void GoThere()
        {
            var f = Chosen;
            if (f == null || !go.Enabled) return;
            Said(f.Device != null ? showDevice(f.Device) : openTable(f.Tags.First(t => t.Table != null).Table));
        }

        void Said(string why) { if (why != null) usesHead.Text = why; }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            if (keyData == (Keys.Control | Keys.F)) { search.Box.Focus(); search.Box.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
#endif
