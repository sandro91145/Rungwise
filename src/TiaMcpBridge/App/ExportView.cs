#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using TiaMcpBridge.Offline;

namespace TiaMcpBridge.App
{
    /// <summary>
    /// An export folder at a glance (reviewer, 2026-12-18): its PLCs, folders and objects as a tree on the left, what
    /// offline_check what='all' found on the right; a double-click or Enter on either opens the object, a finding at its network. Read only.
    /// </summary>
    internal sealed class ExportView : UserControl, IThemed
    {
        readonly Action<OfflineItem, int, int> open;

        internal ModernTree Tree { get; }
        internal ModernTree Findings { get; }

        public ExportView(OfflineExport export, List<OfflineGlance.Row> rows, ImageList icons, Action<OfflineItem, int, int> open)
        {
            this.open = open;
            Tree = new ModernTree { Dock = DockStyle.Fill, ImageList = icons, HideSelection = false };
            Findings = new ModernTree { Dock = DockStyle.Fill, HideSelection = false, ShowNodeToolTips = true };

            Tree.BeginUpdate();
            foreach (var plc in export.Plcs)
            {
                var root = Node(Tree.Nodes, plc, "plc");
                foreach (var area in export.Items.Where(i => i.Plc == plc).GroupBy(i => i.Area ?? "")
                                          .OrderBy(g => g.Key == "Program blocks" ? 0 : g.Key == "PLC tags" ? 1 : 2).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))   // TIA Portal's order
                {
                    var top = area.Key.Length == 0 ? root : Node(root.Nodes, area.Key, "folder");
                    // folders above objects, as in TIA Portal
                    var folders = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase) { [""] = top };
                    foreach (var path in area.Select(i => i.Folder ?? "").Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    {
                        var at = "";
                        foreach (var name in path.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            var full = at.Length == 0 ? name : at + "/" + name;
                            if (!folders.ContainsKey(full)) folders[full] = Node(folders[at].Nodes, name, "folder");
                            at = full;
                        }
                    }
                    foreach (var item in area.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
                        Node(folders[string.Join("/", (item.Folder ?? "").Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries))].Nodes, Label(item), Icon(item)).Tag = item;
                }
                root.Expand();
            }
            Tree.EndUpdate();

            // closed groups, one line each with its number (the owner, 2026-12-23: 13 double writes and 62 interlocks looked equally important)
            Findings.BeginUpdate();
            TreeNode group = null;
            foreach (var row in rows)
            {
                var text = !row.IsHead ? row.Text : export.Plcs.Count > 1 ? row.Plc + ": " + row.Text : char.ToUpperInvariant(row.Text[0]) + row.Text.Substring(1);
                var node = new TreeNode(text) { Tag = row, ToolTipText = row.Why ?? row.Text };
                if (!row.IsHead) { (group?.Nodes ?? Findings.Nodes).Add(node); continue; }
                Findings.Nodes.Add(group = node);
                if (row.Why != null) group.Nodes.Add(new TreeNode(row.Why) { ForeColor = SystemColors.GrayText, ToolTipText = row.Why });
            }
            Findings.EndUpdate();

            Tree.NodeMouseDoubleClick += (s, e) => OpenItem(e.Node.Tag as OfflineItem);
            Tree.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenItem(Tree.SelectedNode?.Tag as OfflineItem); };
            Findings.NodeMouseClick += (s, e) => { if (e.Button == MouseButtons.Left && !Findings.OnChevron(e.Node, e.X)) Fold(e.Node); };
            // Windows folds on a double-click by itself, after the click has: put back what the click did
            Findings.NodeMouseDoubleClick += (s, e) => { if (e.Node.Nodes.Count > 0) Fold(e.Node); else OpenFinding(e.Node); };
            Findings.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter || Findings.SelectedNode == null) return;
                e.Handled = e.SuppressKeyPress = true;
                if (Findings.SelectedNode.Nodes.Count > 0) Fold(Findings.SelectedNode); else OpenFinding(Findings.SelectedNode);
            };

            var links = export.Items.Count(i => i.IsLibraryLink);
            var incomplete = string.Join(" ", export.Plcs.Select(p => OfflineIncomplete.ForPeople(OfflineIncomplete.Line(export, p))).Where(l => l != null));
            var head = new Label
            {
                Dock = DockStyle.Top, Height = incomplete.Length == 0 ? 48 : 84, Padding = new Padding(12, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Font(9f), UseMnemonic = false, AutoEllipsis = true,
                Text = (incomplete.Length == 0 ? "" : incomplete + "\n") + export.Folder + "\n" + (export.Items.Count - links) + " objects" + (links > 0 ? ", " + links + " library links (their inside is not in an export)" : "") +
                       (export.Unreadable.Count > 0 && incomplete.Length == 0 ? ", " + export.Unreadable.Count + " files could not be read" : "") + ". Double-click one to open it. Read only.",
            };
            var sides = new SplitContainer { Dock = DockStyle.Fill, SplitterWidth = 6 };
            sides.Panel1.Controls.Add(Tree);
            // next to it stands the project's tree when TIA Portal is connected: which one is which (the owner, 2026-12-23)
            sides.Panel1.Controls.Add(new Label { Dock = DockStyle.Top, Height = 28, Padding = new Padding(8, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Semibold(8f), UseMnemonic = false, AutoEllipsis = true,
                Text = "EXPORTED FILES, NOT TIA PORTAL" });
            sides.Panel2.Controls.Add(Findings);
            sides.Panel2.Controls.Add(new Label { Dock = DockStyle.Top, Height = 28, Padding = new Padding(8, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Font(9f), UseMnemonic = false, AutoEllipsis = true,
                Text = "Worth a look: a list to check, not a verdict. Click a line to open it; double-click a finding to go to its network." });
            Controls.Add(sides);
            Controls.Add(head);
            sides.FixedPanel = FixedPanel.Panel1;                           // a wider window gives the findings the room
            PlaceSplit(this, sides, width => Math.Min(Theme.Px(380), width / 3));
        }

        /// <summary>
        /// Sets a split once, when the view has its real width: at Load it is still the small default, and the split then grew
        /// with the window, so one side took two thirds and the other was cut off (seen on a real export, 2026-12-19).
        /// </summary>
        internal static void PlaceSplit(UserControl view, SplitContainer split, Func<int, int> distance)
        {
            var placed = false;
            void Place()
            {
                if (placed || !view.IsHandleCreated || view.Parent == null || view.Dock == DockStyle.Fill && view.Width < view.Parent.ClientSize.Width || split.Width < 250) return;
                placed = true;
                split.SplitterDistance = Math.Max(100, distance(split.Width));
            }
            view.Load += (s, e) => Place();
            split.SizeChanged += (s, e) => Place();
        }

        internal void OpenItem(OfflineItem item)
        {
            OpenItem(item, 0, 0);
        }

        void OpenItem(OfflineItem item, int network, int line)
        {
            if (item != null && !item.IsLibraryLink && item.FullPath != null) open(item, network, line);
        }

        internal void OpenFinding(TreeNode node)
        {
            if (node?.Tag is OfflineGlance.Row row) OpenItem(row.Item, row.Network, row.Line);
        }

        static void Fold(TreeNode node)
        {
            if (node.IsExpanded) node.Collapse(); else node.Expand();
        }

        static TreeNode Node(TreeNodeCollection parent, string text, string icon)
        {
            var node = new TreeNode(text) { ImageKey = icon, SelectedImageKey = icon };
            parent.Add(node);
            return node;
        }

        static string Label(OfflineItem i) =>
            i.Name + (i.Number != null && !i.IsLibraryLink && !i.IsDataType && !i.IsTagTable ? "  " + Short(i) + i.Number : "") + (i.IsLibraryLink ? "  (library link)" : "") + (i.IsSafety ? "  (safety)" : "");

        static string Short(OfflineItem i) => i.Type.EndsWith("DB", StringComparison.Ordinal) ? "DB" : i.Type;

        static string Icon(OfflineItem i) =>
            i.IsTagTable ? "tags" : i.IsDataType ? "UDT" : i.Type.EndsWith("DB", StringComparison.Ordinal) ? "DB" : i.Type == "OB" || i.Type == "FC" ? i.Type : "FB";

        public void ApplyTheme(Palette p) => BackColor = p.Window;
    }
}
#endif
