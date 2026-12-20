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
    /// offline_check what='all' found on the right; a double-click or Enter on either opens the object. Read only.
    /// </summary>
    internal sealed class ExportView : UserControl, IThemed
    {
        readonly Action<OfflineItem> open;

        internal ModernTree Tree { get; }
        internal ListView Findings { get; }

        public ExportView(OfflineExport export, List<OfflineGlance.Row> rows, ImageList icons, Action<OfflineItem> open)
        {
            this.open = open;
            Tree = new ModernTree { Dock = DockStyle.Fill, ImageList = icons, HideSelection = false };
            Findings = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None };
            Findings.Columns.Add("Worth a look (a list to check, not a verdict)", 900);
            CellTips.Attach(Findings);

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

            foreach (var row in rows)
                Findings.Items.Add(new ListViewItem((export.Plcs.Count > 1 && row.IsHead ? row.Plc + ": " : "") + (row.IsHead ? row.Text : "      " + row.Text))
                    { Tag = row.Item, Font = row.IsHead ? Theme.Semibold(9f) : Theme.Font(9f) });

            Tree.NodeMouseDoubleClick += (s, e) => OpenItem(e.Node.Tag as OfflineItem);
            Tree.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenItem(Tree.SelectedNode?.Tag as OfflineItem); };
            Findings.ItemActivate += (s, e) => { if (Findings.SelectedItems.Count == 1) OpenItem(Findings.SelectedItems[0].Tag as OfflineItem); };
            Findings.Resize += (s, e) => Findings.Columns[0].Width = Math.Max(300, Findings.ClientSize.Width - 4);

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
            sides.Panel2.Controls.Add(Findings);
            Controls.Add(sides);
            Controls.Add(head);
            sides.FixedPanel = FixedPanel.Panel1;                           // a wider window gives the findings the room
            PlaceSplit(this, sides, width => Math.Min(380, width / 3));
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
            if (item != null && !item.IsLibraryLink && item.FullPath != null) open(item);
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
