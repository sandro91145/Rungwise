#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.App
{
    /// <summary>
    /// The addresses, tags and uses behind one port (backlog item 44), in a window of its own that can stay open beside the drawing. The addresses and tags are there at once, the uses when
    /// the cross-reference index is. A press on a use opens its block at that network in the main window.
    /// </summary>
    internal sealed class SignalsWindow : Form
    {
        internal const string NoProof = "No use found is no proof that it is not used: access by hardware identifier, by a technology object, by pointer or from an HMI is not seen here.";
        const int MostUses = 500;

        readonly Action<SignalsWindow> read;
        readonly Func<Usage, string> openUse;
        readonly Label head, summary, usesHead, note, message;
        readonly FlatButton go, again;
        readonly SearchBox search;
        readonly ComboBox only;
        readonly SplitContainer split;
        readonly Panel nothing;
        readonly string intro;
        PortSignals.Found found;
        List<string> notRead = new List<string>();
        string failed, said;

        internal ListView Rows { get; }
        internal ListView Uses { get; }
        internal string Summary => summary.Text;
        internal string Note => note.Text;
        internal string Message => split.Visible ? null : message.Text;
        internal SearchBox Search => search;
        internal ComboBox Only => only;
        internal FlatButton Go => go;
        internal string UsesHead => usesHead.Text;

        /// <param name="read">Starts the reading; it answers with <see cref="Show(PortSignals.Found)"/>, then <see cref="Show(PortSignals.Uses)"/>, or <see cref="Failed"/>.</param>
        /// <param name="openUse">Opens a use in the main window; the answer is why it could not, or null.</param>
        public SignalsWindow(string title, string intro, Action<SignalsWindow> read, Func<Usage, string> openUse, Action goThere)
        {
            this.read = read;
            this.openUse = openUse;
            this.intro = intro;
            Text = "Tags and addresses - " + title;
            Font = Theme.Font(9f);
            AutoScaleMode = AutoScaleMode.None;      // Theme.ScaleToScreen, once the controls are there
            ShowIcon = ShowInTaskbar = false;
            KeyPreview = true;
            ClientSize = new Size(980, 580);
            MinimumSize = new Size(560, 380);

            head = new Label { Dock = DockStyle.Top, Height = 30, Text = title, Font = Theme.Semibold(12f), UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            summary = new Label { Dock = DockStyle.Top, Height = 24, UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            search = new SearchBox("Search address, tag, comment, block") { Width = 280, Margin = new Padding(0, 4, 8, 0) };
            search.Box.TextChanged += (s, e) => Fill();
            only = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, Margin = new Padding(0, 8, 8, 0), AccessibleName = "Show only" };
            only.Items.AddRange(new object[] { "All addresses", "No tag", "No use found" });
            only.SelectedIndex = 0;
            only.SelectedIndexChanged += (s, e) => Fill();
            again = new FlatButton("Read again", "refresh", (s, e) => Start(), "Read the addresses, tags and uses again") { Margin = new Padding(0, 4, 0, 0) };
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, WrapContents = false };
            bar.Controls.AddRange(new Control[] { search, only, again });

            Rows = List("Addresses", ("Module", 150), ("Address", 120), ("Tag", 180), ("Type", 100), ("Comment", 160), ("Used in", 180));
            Rows.SelectedIndexChanged += (s, e) => ShowUses();
            Uses = List("Used in", ("Block", 230), ("Where", 290), ("Access", 90), ("Operand", 240));
            Uses.Activation = ItemActivation.OneClick;
            Uses.ItemActivate += (s, e) => OpenUse();
            PortsView.KeepInView(Rows, 4);
            PortsView.KeepInView(Uses, 1);
            usesHead = new Label { Dock = DockStyle.Top, Height = 28, UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Semibold(9f) };
            split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterWidth = 6, Visible = false };
            split.Panel1.Controls.Add(Rows);
            split.Panel2.Controls.Add(Uses);
            split.Panel2.Controls.Add(usesHead);

            message = new Label { Dock = DockStyle.Top, Height = 60, UseMnemonic = false, Padding = new Padding(0, 16, 0, 0) };
            go = new FlatButton("Show it in the Ports tab", "port", (s, e) => goThere?.Invoke()) { Visible = false };
            var under = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 40 };
            under.Controls.Add(go);
            nothing = new Panel { Dock = DockStyle.Fill };
            nothing.Controls.Add(under);
            nothing.Controls.Add(message);
            note = new Label { Dock = DockStyle.Bottom, Height = 54, UseMnemonic = false, Padding = new Padding(0, 6, 0, 0) };

            var all = new Panel { Dock = DockStyle.Fill, Padding = new Padding(14, 8, 14, 8) };
            all.Controls.Add(split);
            all.Controls.Add(nothing);
            all.Controls.Add(note);
            all.Controls.Add(bar);
            all.Controls.Add(summary);
            all.Controls.Add(head);
            Controls.Add(all);
            bar.TabIndex = 0; split.TabIndex = 1; nothing.TabIndex = 2;

            Theme.ScaleToScreen(this);
            split.SplitterDistance = Math.Max(split.Panel1MinSize, split.Height * 3 / 5);
            note.SizeChanged += (s, e) => FitNote();
            HandleCreated += (s, e) => Theme.ApplyTitleBar(this);
            Load += (s, e) => Style();
            Start();
        }

        internal void Style()
        {
            Theme.Apply(this);
            foreach (var l in new[] { summary, note }) l.ForeColor = Theme.Current.Muted;
            if (found != null) Fill();
        }

        internal static ListView List(string name, params (string text, int width)[] columns)
        {
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, BorderStyle = BorderStyle.None, AccessibleName = name };
            foreach (var (text, width) in columns) list.Columns.Add(text, width);
            CellTips.Attach(list);
            return list;
        }

        // ---------------------------------------------------------------- what the app answers

        void Start()
        {
            found = null;
            failed = said = null;
            notRead.Clear();
            again.Enabled = false;
            Say("Reading the addresses and tags...", false);
            summary.Text = intro;
            note.Text = "";
            read(this);
        }

        void Say(string text, bool canGo)
        {
            message.Text = text;
            go.Visible = canGo;
            split.Visible = false;
            nothing.Visible = true;
        }

        internal void Show(PortSignals.Found now)
        {
            if (IsDisposed) return;
            found = now;
            if (now.Why != null) { again.Enabled = true; Say(now.Why, true); return; }
            nothing.Visible = false;
            split.Visible = true;
            again.Enabled = now.Plcs.Count == 0;
            Fill();
        }

        internal void Show(PortSignals.Uses uses)
        {
            if (IsDisposed || found == null) return;
            foreach (var row in uses.ByRow) row.Key.Uses = row.Value;
            notRead = uses.NotRead;
            again.Enabled = true;
            Fill();
        }

        internal void Progress(string text) { if (IsDisposed || found == null) return; said = text; FillNote(); }

        internal void Failed(string why)
        {
            if (IsDisposed) return;
            again.Enabled = true;
            if (found == null) { Say(why, false); return; }
            failed = why;
            Fill();
        }

        // ---------------------------------------------------------------- showing

        void Fill()
        {
            if (found == null || found.Why != null) return;
            var chosen = Rows.SelectedItems.Count > 0 ? Rows.SelectedItems[0].Tag : null;
            var p = Theme.Current;
            Rows.BeginUpdate();
            Rows.Items.Clear();
            foreach (var row in found.Rows.Where(r => Signals.Fits(r, search.Box.Text, (Signals.Only)only.SelectedIndex)))
            {
                var item = new ListViewItem(new[]
                {
                    row.Module + (found.Plcs.Count > 1 && row.Plc != null ? " (" + row.Plc + ")" : ""), row.Address, row.Tag?.Name ?? (row.Plc == null ? "" : "no tag"), row.Tag?.Type ?? "",
                    string.Join("; ", new[] { row.Tag?.Comment, row.Note }.Where(t => !string.IsNullOrWhiteSpace(t))), Signals.UsedIn(row, failed != null),
                }) { Tag = row };
                if (row.Tag == null || row.Unsure) item.ForeColor = p.Muted;
                Rows.Items.Add(item);
                if (row == chosen) item.Selected = item.Focused = true;
            }
            if (Rows.SelectedItems.Count == 0 && Rows.Items.Count > 0) Rows.Items[0].Selected = Rows.Items[0].Focused = true;
            Rows.EndUpdate();
            var tags = found.Rows.Where(r => r.Tag != null && !r.Unsure).Select(r => r.Tag).Distinct().Count();
            var free = found.Rows.Count(r => r.Tag == null && r.Plc != null);
            summary.Text = intro + (found.Plcs.Count == 0 ? ". TIA Portal names no PLC for these addresses, so there are no tags to look up" : ". " + (found.Plcs.Count == 1 ? "PLC " : "Shared by ") + string.Join(" and ", found.Plcs))
                         + ". " + found.Ranges + (found.Ranges == 1 ? " address range, " : " address ranges, ") + tags + (tags == 1 ? " tag" : " tags") + (free > 0 ? ", " + free + (free == 1 ? " place" : " places") + " without a tag" : "")
                         + (Rows.Items.Count < found.Rows.Count ? ". " + Rows.Items.Count + " of " + found.Rows.Count + " rows shown" : "");
            ShowUses();
            FillNote();
        }

        /// <summary>What was pressed: a socket of an ordinary input module was called an IO-Link port too (bug 198).</summary>
        internal static string KindOf(string key) => key.StartsWith("IO-Link ", StringComparison.Ordinal) ? "IO-Link port" : "Inputs and outputs";

        void FillNote()
        {
            note.Text = found.Plcs.Count == 0 ? "" :
                failed != null ? "Where the tags are used could not be read: " + failed
                : found.Rows.Any(r => r.Plc != null && r.Uses == null) ? (said ?? "Looking for the uses") + " (the first time this reads every block, about a minute for 1000 of them)"
                : (notRead.Count > 0 ? "Not read, so uses there are missing: " + string.Join("; ", notRead) + ". " : "") + NoProof;
            note.AccessibleName = note.Text;
            FitNote();
        }

        /// <summary>As high as its text at this width, four lines at most; the whole text is in the hover text.</summary>
        void FitNote()
        {
            var needs = TextRenderer.MeasureText(note.Text + " ", note.Font, new Size(Math.Max(50, note.ClientSize.Width - Theme.Px(6)), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            var high = Math.Min(needs, note.Font.Height * 4) + Theme.Px(10);
            note.AutoEllipsis = true;
            if (note.Height != high) note.Height = high;
        }

        void ShowUses()
        {
            var row = Rows.SelectedItems.Count > 0 ? Rows.SelectedItems[0].Tag as SignalRow : null;
            Uses.BeginUpdate();
            Uses.Items.Clear();
            foreach (var u in (row?.Uses ?? new List<Usage>()).Take(MostUses))
                Uses.Items.Add(new ListViewItem(new[] { u.Block, u.Where + (string.IsNullOrEmpty(u.NetworkTitle) || u.Place != null ? "" : "  " + u.NetworkTitle), AppForm.AccessText(u.Access), u.Operand }) { Tag = u });
            Uses.EndUpdate();
            var what = row == null ? null : row.Tag?.Name ?? row.Address;
            usesHead.Text = row == null ? "" : row.Plc == null ? what + ": no PLC known" : row.Uses == null ? what + (failed != null ? ": the uses could not be read" : ": looking for the uses...")
                : row.Uses.Count == 0 ? what + ": no use found" : what + " is used " + row.Uses.Count + (row.Uses.Count == 1 ? " time" : " times") + (row.Uses.Count > MostUses ? ", the first " + MostUses + " are listed" : "") + ". Press one to open it";
        }

        void OpenUse()
        {
            if (Uses.SelectedItems.Count == 0 || !(Uses.SelectedItems[0].Tag is Usage use)) return;
            var why = openUse(use);
            if (why != null) usesHead.Text = why;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            if (keyData == (Keys.Control | Keys.F)) { search.Box.Focus(); search.Box.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }
}
#endif
