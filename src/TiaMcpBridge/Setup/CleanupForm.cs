#if NETFRAMEWORK
using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.Setup
{
    /// <summary>What the clean-up would delete, before anything goes. Enter, Esc and closing the window all mean No.</summary>
    internal sealed class CleanupForm : Form
    {
        internal readonly Label Summary;
        internal readonly ListView List;
        internal readonly Button Yes, No;

        public CleanupForm(BackupCleanup.Plan plan)
        {
            Text = "Clean up old backups";
            Font = new Font("Segoe UI", 9F);
            AutoScaleMode = AutoScaleMode.None;   // Theme.ScaleToScreen, once the controls are there
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 460);
            MinimumSize = new Size(560, 320);
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = SystemColors.Window;

            Summary = new Label { Text = Words(plan), AutoSize = true, MaximumSize = new Size(730, 0), Margin = new Padding(3, 0, 3, 8) };
            // virtual: thousands of lines cost nothing until they are looked at
            List = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, VirtualMode = true, VirtualListSize = plan.Go.Count };
            foreach (var (text, width) in new[] { ("Created", 130), ("Block", 190), ("Type", 70), ("Project", 130), ("PLC", 190) }) List.Columns.Add(text, width);
            List.RetrieveVirtualItem += (s, e) =>
            {
                var b = plan.Go[e.ItemIndex];
                e.Item = new ListViewItem(new[] { b.Created.ToString("yyyy-MM-dd HH:mm:ss"), b.Block, b.BlockType ?? "", b.Project ?? "", b.Plc ?? "" });
            };
            App.CellTips.Attach(List);
            No = new Button { Text = "No, keep them", AutoSize = true, DialogResult = DialogResult.No, Padding = new Padding(6, 1, 6, 1), Margin = new Padding(3, 8, 3, 0) };
            Yes = new Button { Text = "Delete " + Count(plan.Go.Count), AutoSize = true, DialogResult = DialogResult.Yes, Padding = new Padding(6, 1, 6, 1), Margin = new Padding(3, 8, 3, 0) };
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Anchor = AnchorStyles.Right, Margin = new Padding(0) };
            buttons.Controls.AddRange(new Control[] { No, Yes });
            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(14, 12, 14, 12) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(Summary, 0, 0);
            root.Controls.Add(List, 0, 1);
            root.Controls.Add(buttons, 0, 2);
            Controls.Add(root);
            AcceptButton = No;
            CancelButton = No;
            ActiveControl = No;
            App.Theme.ScaleToScreen(this);
            HandleCreated += (s, e) => App.Theme.ApplyTitleBar(this);
            Load += (s, e) => { App.Theme.Apply(this); App.Theme.FitToScreen(this); };
        }

        static string Count(int n) => n + (n == 1 ? " backup" : " backups");

        const string Rule = "For each block of each project and PLC, everything of the last 30 days stays, and of the older backups the newest 20. What a pending change or an undo still needs stays too.";

        internal static string Words(BackupCleanup.Plan plan) =>
            Count(plan.Go.Count) + (plan.Go.Count == 1 ? " goes" : " go") + " (" + Backups.SizeText(plan.GoBytes) + "). " +
            Count(plan.StayCount) + (plan.StayCount == 1 ? " stays" : " stay") + "; the backup folder is then " + Backups.SizeText(plan.StayBytes) + "." +
            Environment.NewLine + Environment.NewLine + Rule + Environment.NewLine + Environment.NewLine +
            "Delete the backups in this list? This cannot be undone.";

        internal static string NothingToDo(BackupCleanup.Plan plan) =>
            "There is nothing to clean up. " + Rule + Environment.NewLine + Environment.NewLine + "You have " + Count(plan.StayCount) + ", " + Backups.SizeText(plan.StayBytes) + ".";

        internal static string Words(BackupCleanup.Result result) =>
            "Deleted " + Count(result.Deleted) + (result.Deleted > 0 ? ", " + Backups.SizeText(result.Bytes) : "") + "." +
            (result.Skipped.Count == 0 ? "" : Environment.NewLine + Environment.NewLine + "Not deleted (" + result.Skipped.Count + "):" + Environment.NewLine +
                string.Join(Environment.NewLine, result.Skipped.Take(10)) + (result.Skipped.Count > 10 ? Environment.NewLine + "and " + (result.Skipped.Count - 10) + " more" : ""));
    }
}
#endif
