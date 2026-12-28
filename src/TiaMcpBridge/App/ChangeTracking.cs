#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using TiaMcpBridge.Setup;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.App
{
    /// <summary>What Claude changed in one block since the user last looked: the first "before" version and the latest change.</summary>
    internal sealed class BlockChange
    {
        public string Key, Project, Plc, Block, Kind, BlockType;
        /// <summary>The last call on it was stopped before it finished (its change-log line is still "started"): it may or may not have changed.</summary>
        public bool Unfinished;
        /// <summary>Backup of the version before the first unseen change (null for a new block or a tag table).</summary>
        public string BeforeBackup;
        public DateTime First, Last;
        public int Count;
        public List<string> Tools = new List<string>();

        public string Label =>
            Kind == ChangeLog.Kinds.Created ? "new" : Kind == ChangeLog.Kinds.Deleted ? "deleted" : Kind == ChangeLog.Kinds.Restored ? "restored" : "changed";

        public string Describe() =>
            (Kind == ChangeLog.Kinds.Created ? "Created" : Kind == ChangeLog.Kinds.Deleted ? "Deleted" : Kind == ChangeLog.Kinds.Restored ? "Restored from a backup" : "Changed") +
            " by Claude" + (Unfinished ? " (not finished: the call stopped before it ended, compare with the backup)" : "") + " · " + (Last.Date == DateTime.Today ? Last.ToString("HH:mm") : Last.ToString("yyyy-MM-dd HH:mm")) +
            (Count > 1 ? " (" + Count + " changes since " + First.ToString("HH:mm") + ")" : "");
    }

    /// <summary>
    /// Reads the bridge's change log every 2 seconds (also the Microsoft Store Claude Desktop's copy) and keeps the changes the user
    /// has not marked as seen yet. Raises <see cref="Updated"/> with the blocks that changed since the last poll.
    /// </summary>
    internal sealed class ChangeTracker : IDisposable
    {
        readonly Timer timer = new Timer { Interval = 2000 };
        Dictionary<string, BlockChange> changes = new Dictionary<string, BlockChange>();
        string fingerprint;
        DateTime since;
        Dictionary<string, DateTime> seen;

        public event Action<List<BlockChange>> Updated;

        public ChangeTracker()
        {
            var settings = SetupSettings.Load();
            since = settings.ChangesSince ?? DateTime.Now.AddHours(-12);
            seen = settings.SeenChanges ?? new Dictionary<string, DateTime>();
            timer.Tick += (s, e) => Poll(false);
            Poll(true);
            timer.Start();
        }

        string projectName, projectPath;

        /// <summary>The project open in the app: changes logged for another file with the same name (a copy) are not its own.</summary>
        public void SetProject(string name, string path)
        {
            if (name == projectName && path == projectPath) return;
            projectName = name;
            projectPath = path;
            Poll(true);
        }

        public IEnumerable<BlockChange> All => changes.Values.OrderByDescending(c => c.Last);

        public IEnumerable<BlockChange> ForProject(string project) =>
            All.Where(c => project == null || string.Equals(c.Project, project, StringComparison.OrdinalIgnoreCase));

        public BlockChange Find(string project, string plc, string block)
        {
            changes.TryGetValue((project ?? "") + "|" + (plc ?? "") + "|" + (block ?? ""), out var c);
            return c;
        }

        public void Poll(bool force)
        {
            var files = ChangeLog.Files();
            var print = string.Join(";", files.SelectMany(f => new[] { f, f + ".1" }).Select(f =>
            {
                try { var i = new FileInfo(f); return i.Exists ? i.Length + "@" + i.LastWriteTimeUtc.Ticks : "-"; }
                catch { return "?"; }
            }));
            if (!force && print == fingerprint) return;
            fingerprint = print;
            Rebuild(ChangeLog.Read(files, since));
        }

        void Rebuild(List<ChangeLog.Entry> entries)
        {
            entries = ChangeLog.OwnEntries(entries, projectName, projectPath);
            var next = new Dictionary<string, BlockChange>();
            foreach (var group in entries.GroupBy(e => e.Key))
            {
                var unseen = group.Where(e => !seen.TryGetValue(group.Key, out var t) || e.Time > t).OrderBy(e => e.Time).ToList();
                if (unseen.Count == 0) continue;
                var first = unseen[0];
                var last = unseen[unseen.Count - 1];
                var kind = last.Kind == ChangeLog.Kinds.Deleted ? ChangeLog.Kinds.Deleted
                    : first.Kind == ChangeLog.Kinds.Created ? ChangeLog.Kinds.Created
                    : last.Kind == ChangeLog.Kinds.Restored ? ChangeLog.Kinds.Restored
                    : last.Kind;
                next[group.Key] = new BlockChange
                {
                    Key = group.Key, Project = first.Project, Plc = first.Plc, Block = first.Block, Kind = kind,
                    BlockType = last.BlockType ?? first.BlockType,
                    BeforeBackup = first.Kind == ChangeLog.Kinds.Created ? null : first.Backup,
                    First = first.Time, Last = last.Time, Count = unseen.Count,
                    Tools = unseen.Select(e => e.Tool).Where(t => t != null).Distinct().ToList(),
                    Unfinished = last.Status == ChangeLog.Started,
                };
            }
            var updated = next.Values.Where(c => !changes.TryGetValue(c.Key, out var old) || old.Last != c.Last || old.Kind != c.Kind || old.Unfinished != c.Unfinished).ToList();
            var removed = changes.Keys.Any(k => !next.ContainsKey(k));
            changes = next;
            if (updated.Count > 0 || removed) Updated?.Invoke(updated);
        }

        public void MarkSeen(BlockChange change)
        {
            if (change == null) return;
            seen[change.Key] = change.Last;
            Save();
            fingerprint = null;
            Poll(true);
        }

        public void MarkAllSeen()
        {
            since = DateTime.Now;
            seen.Clear();
            Save();
            Poll(true);
        }

        void Save()
        {
            try
            {
                var settings = SetupSettings.Load();
                settings.ChangesSince = since;
                // forget seen marks older than the window, so the settings file stays small
                settings.SeenChanges = seen.Where(kv => kv.Value > since).ToDictionary(kv => kv.Key, kv => kv.Value);
                seen = settings.SeenChanges;
                settings.Save();
            }
            catch (Exception e) { Log.Warn("Could not save the seen changes: " + e.Message); }
        }

        public void Dispose()
        {
            timer.Stop();
            timer.Dispose();
        }
    }

    /// <summary>The bar above a changed block: what changed, Compare with before, Mark as seen.</summary>
    internal sealed class ChangeBanner : Panel, IThemed
    {
        readonly Label text;
        readonly FlowLayoutPanel buttons;
        readonly DiffKind tone;

        public event Action CompareRequested;
        public event Action SeenRequested;

        public ChangeBanner(BlockChange change, string summary, bool canCompare)
        {
            Height = 44;
            Padding = new Padding(16, 0, 8, 0);
            tone = change.Kind == ChangeLog.Kinds.Created ? DiffKind.Added : change.Kind == ChangeLog.Kinds.Deleted ? DiffKind.Removed : DiffKind.Changed;
            text = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true, Tag = "theme:skip",
                Text = change.Describe() + (string.IsNullOrEmpty(summary) ? "" : "  ·  " + summary),
            };
            buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
            if (canCompare)
                buttons.Controls.Add(new FlatButton("Compare with before", "link", (s, e) => CompareRequested?.Invoke(), "Before (backup) and now side by side, changed networks marked") { Primary = true });
            buttons.Controls.Add(new FlatButton("Mark as seen", "close", (s, e) => SeenRequested?.Invoke(), "Remove the change marks of this block"));
            Controls.Add(text);
            Controls.Add(buttons);
            ApplyTheme(Theme.Current);
        }

        public void ApplyTheme(Palette p)
        {
            var color = DiagramCanvas.MarkColor(tone, p);
            BackColor = ModernTree.Blend(p.Surface, color, p.Dark ? 0.18f : 0.12f);
            text.BackColor = BackColor;
            text.ForeColor = p.Text;
            text.Font = Theme.Font(9f);
            buttons.BackColor = BackColor;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var b = new SolidBrush(DiagramCanvas.MarkColor(tone, Theme.Current))) e.Graphics.FillRectangle(b, 0, 0, 4, Height);
        }
    }

    /// <summary>
    /// Before (backup) and now side by side. Networks are aligned row by row, so both sides scroll together; changed rows are
    /// marked, unchanged ones folded (toggle). Code blocks (SCL/STL) are compared line by line.
    /// </summary>
    internal sealed class CompareView : UserControl, IThemed
    {
        readonly BlockDiff diff;
        readonly DiagramCanvas left, right;
        readonly List<int> changedRows = new List<int>();
        readonly Timer sync = new Timer { Interval = 40 };
        readonly RichTextBox codeLeft, codeRight;
        List<(DiffKind kind, string before, string after)> lines;
        int current = -1;

        /// <summary>The change shown, from 0 (tests); -1: none yet.</summary>
        internal int CurrentChange => current;
        bool showUnchanged;
        Point lastLeft, lastRight;
        float lastZoomLeft = 1, lastZoomRight = 1;

        public CompareView(BlockDocument before, BlockDocument after, string beforeLabel, string afterLabel, string beforeSide = "Before", string afterSide = "Now")
            : this(before, after, null, null, null, beforeLabel, afterLabel, beforeSide, afterSide) { }

        /// <summary>Two texts (SCL source, tag lists) compared line by line.</summary>
        public CompareView(string title, string beforeText, string afterText, string beforeLabel, string afterLabel, string beforeSide = "Now in TIA Portal", string afterSide = "Proposed")
            : this(null, null, title, beforeText ?? "", afterText ?? "", beforeLabel, afterLabel, beforeSide, afterSide) { }

        CompareView(BlockDocument before, BlockDocument after, string textTitle, string beforeText, string afterText,
                    string beforeLabel, string afterLabel, string beforeSide, string afterSide)
        {
            diff = BlockDiff.Compare(before, after);
            var textMode = beforeText != null;
            if (textMode) lines = BlockDiff.Lines(beforeText, afterText);
            var bar = new Bar { Dock = DockStyle.Top, Height = 44, Padding = new Padding(10, 0, 8, 0) };
            var title = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false, AutoEllipsis = true, Font = Theme.Semibold(9.5f),
                Text = textMode
                    ? textTitle + "   ·   " + LineSummary(lines)
                    : "\"" + (after ?? before)?.Name + "\"   ·   " + diff.Summary,
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
            var code = textMode || BlockDiff.IsCode(before ?? after) && BlockDiff.IsCode(after ?? before);
            bar.Controls.Add(title);
            bar.Controls.Add(buttons);

            var sides = new SplitContainer { Name = "sides", Dock = DockStyle.Fill, SplitterWidth = 6 };
            ExportView.PlaceSplit(this, sides, width => width / 2 - 3);
            sides.Panel1.Controls.Add(SideTitle(beforeSide + "  ·  " + beforeLabel, DiffKind.Removed));
            sides.Panel2.Controls.Add(SideTitle(afterSide + "  ·  " + afterLabel, DiffKind.Added));

            if (code)
            {
                if (!textMode) lines = BlockDiff.Lines(BlockDiff.CodeOf(before), BlockDiff.CodeOf(after));
                codeLeft = CodeBox();
                codeRight = CodeBox();
                sides.Panel1.Controls.Add(codeLeft);
                sides.Panel2.Controls.Add(codeRight);
                codeLeft.BringToFront();
                codeRight.BringToFront();
                for (var i = 0; i < lines.Count; i++) if (lines[i].kind != DiffKind.Same && (i == 0 || lines[i - 1].kind == DiffKind.Same)) changedRows.Add(i);
                FillCode();
                buttons.Controls.Add(new FlatButton("Previous", "chevron-up", (s, e) => Jump(-1), "Previous change"));
                buttons.Controls.Add(new FlatButton("Next change", "chevron-down", (s, e) => Jump(1), "Next change") { Primary = true });
                sync.Tick += (s, e) => SyncCode();
            }
            else
            {
                var (l, r) = AlignedViews(before, after);
                left = new DiagramCanvas { Dock = DockStyle.Fill, View = l.view, Marks = l.marks, ChangedTexts = leftTexts, ChangedPrims = leftPrims };
                right = new DiagramCanvas { Dock = DockStyle.Fill, View = r.view, Marks = r.marks, ChangedTexts = rightTexts, ChangedPrims = rightPrims };
                sides.Panel1.Controls.Add(left);
                sides.Panel2.Controls.Add(right);
                left.BringToFront();
                right.BringToFront();
                for (var i = 0; i < diff.Parts.Count; i++) if (diff.Parts[i].Kind != DiffKind.Same) changedRows.Add(i + 1);
                FlatButton toggle = null;
                toggle = new FlatButton("Show unchanged", "file", (s, e) =>
                {
                    showUnchanged = !showUnchanged;
                    toggle.Text = showUnchanged ? "Fold unchanged" : "Show unchanged";
                    Fold();
                }, "Unchanged networks are folded to their title line");
                buttons.Controls.Add(toggle);
                buttons.Controls.Add(new FlatButton("Previous", "chevron-up", (s, e) => Jump(-1), "Previous change"));
                buttons.Controls.Add(new FlatButton("Next change", "chevron-down", (s, e) => Jump(1), "Next change") { Primary = true });
                Fold();
                sync.Tick += (s, e) => SyncCanvases();
            }

            Controls.Add(sides);
            if (diff.Interface.Count > 0) Controls.Add(InterfaceList(beforeSide, afterSide));
            if (!code && WordList(before, after) is Control words) Controls.Add(words);
            Controls.Add(bar);
            Load += (s, e) =>
            {
                sync.Start();
                // open right at the first change
                BeginInvoke(new Action(() => Jump(1)));
            };
            Disposed += (s, e) => sync.Dispose();
        }

        static Control SideTitle(string text, DiffKind kind) => new SideHeader(text, kind) { Dock = DockStyle.Top };

        internal static string LineSummary(List<(DiffKind kind, string before, string after)> lines)
        {
            int changed = lines.Count(l => l.kind == DiffKind.Changed), added = lines.Count(l => l.kind == DiffKind.Added), removed = lines.Count(l => l.kind == DiffKind.Removed);
            if (changed + added + removed == 0) return "no differences";
            var parts = new List<string>();
            if (changed > 0) parts.Add(changed + (changed == 1 ? " line changed" : " lines changed"));
            if (added > 0) parts.Add(added + " added");
            if (removed > 0) parts.Add(removed + " removed");
            return string.Join(", ", parts);
        }

        // ------------------------------------------------------------- diagrams, aligned row by row

        readonly Dictionary<string, HashSet<string>> leftTexts = new Dictionary<string, HashSet<string>>(), rightTexts = new Dictionary<string, HashSet<string>>();
        readonly Dictionary<string, HashSet<Prim>> leftPrims = new Dictionary<string, HashSet<Prim>>(), rightPrims = new Dictionary<string, HashSet<Prim>>();

        ((BlockView view, Dictionary<string, DiffKind> marks) left, (BlockView view, Dictionary<string, DiffKind> marks) right) AlignedViews(BlockDocument before, BlockDocument after)
        {
            var leftParts = new List<Diagram>();
            var rightParts = new List<Diagram>();
            var leftMarks = new Dictionary<string, DiffKind>();
            var rightMarks = new Dictionary<string, DiffKind>();
            for (var i = 0; i < diff.Parts.Count; i++)
            {
                var pc = diff.Parts[i];
                var l = pc.Old ?? Placeholder(pc.Title + ": not there before (added)");
                var r = pc.New ?? Placeholder(pc.Title + ": removed");
                var h = Math.Max(l.Height, r.Height);
                var key = "R" + (i + 1);
                leftParts.Add(Copy(l, key, h));
                rightParts.Add(Copy(r, key, h));
                if (pc.Kind == DiffKind.Changed)
                {
                    leftMarks[key] = DiffKind.Changed;
                    rightMarks[key] = DiffKind.Changed;
                    if (pc.RemovedTexts.Count > 0) leftTexts[key] = pc.RemovedTexts;
                    if (pc.AddedTexts.Count > 0) rightTexts[key] = pc.AddedTexts;
                    if (pc.RemovedPrims.Count > 0) leftPrims[key] = pc.RemovedPrims;
                    if (pc.AddedPrims.Count > 0) rightPrims[key] = pc.AddedPrims;
                }
                else if (pc.Kind == DiffKind.Added) rightMarks[key] = DiffKind.Added;
                else if (pc.Kind == DiffKind.Removed) leftMarks[key] = DiffKind.Removed;
            }
            if (diff.Parts.Count == 0)
            {
                leftParts.Add(Placeholder("No networks: only the interface / data can differ (see above)."));
                rightParts.Add(Placeholder(" "));
            }
            var lv = new BlockView(before ?? after, leftParts);
            var rv = new BlockView(after ?? before, rightParts);
            var head = Math.Max(lv.Parts[0].Height, rv.Parts[0].Height);
            lv.Parts[0].Height = head;
            rv.Parts[0].Height = head;
            return ((lv, leftMarks), (rv, rightMarks));
        }

        static Diagram Placeholder(string text)
        {
            var d = new Diagram { Width = 400, Height = 34 };
            d.Text(0, 0, 2000, text, TextStyle.Muted);
            return d;
        }

        static Diagram Copy(Diagram d, string key, float height)
        {
            var c = new Diagram { Width = d.Width, Height = height, Kind = d.Kind, Key = key };
            c.Items.AddRange(d.Items);
            return c;
        }

        void Fold()
        {
            if (left == null) return;
            var unchanged = showUnchanged ? new List<int>() : Enumerable.Range(1, diff.Parts.Count).Where(i => !changedRows.Contains(i)).ToList();
            left.SetCollapsed(unchanged);
            right.SetCollapsed(unchanged);
        }

        void Jump(int step)
        {
            if (changedRows.Count == 0) return;
            current = current < 0 ? (step > 0 ? 0 : changedRows.Count - 1) : (current + step + changedRows.Count) % changedRows.Count;
            ShowCurrent();
        }

        void ShowCurrent()
        {
            var row = changedRows[current];
            if (left != null)
            {
                left.ShowNetwork(row, null);
                right.ShowNetwork(row, null);
                lastLeft = left.AutoScrollPosition;
                lastRight = right.AutoScrollPosition;
            }
            else ScrollCodeTo(row);
        }

        void SyncCanvases()
        {
            if (left == null || !Visible) return;
            var l = left.AutoScrollPosition;
            var r = right.AutoScrollPosition;
            if (left.Zoom != lastZoomLeft) { right.Zoom = left.Zoom; lastZoomLeft = lastZoomRight = left.Zoom; }
            else if (right.Zoom != lastZoomRight) { left.Zoom = right.Zoom; lastZoomLeft = lastZoomRight = right.Zoom; }
            if (l != lastLeft) { right.AutoScrollPosition = new Point(-l.X, -l.Y); lastLeft = l; lastRight = right.AutoScrollPosition; }
            else if (r != lastRight) { left.AutoScrollPosition = new Point(-r.X, -r.Y); lastRight = r; lastLeft = left.AutoScrollPosition; }
        }

        // ------------------------------------------------------------- code, line by line

        static RichTextBox CodeBox() => new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 10f),
            DetectUrls = false, Tag = "theme:skip", ScrollBars = RichTextBoxScrollBars.Both,
        };

        void FillCode()
        {
            var p = Theme.Current;
            foreach (var (box, isLeft) in new[] { (codeLeft, true), (codeRight, false) })
            {
                box.BackColor = p.CodeBack;
                box.ForeColor = p.CodeText;
                box.Text = string.Join("\n", lines.Select(l => (isLeft ? l.before : l.after) ?? ""));
                for (var i = 0; i < lines.Count; i++)
                {
                    var kind = lines[i].kind;
                    if (kind == DiffKind.Same) continue;
                    if (isLeft && kind == DiffKind.Added || !isLeft && kind == DiffKind.Removed) continue;
                    var start = box.GetFirstCharIndexFromLine(i);
                    if (start < 0) continue;
                    var length = Math.Max(1, ((isLeft ? lines[i].before : lines[i].after) ?? "").Length);
                    box.Select(start, length);
                    box.SelectionBackColor = ModernTree.Blend(p.CodeBack, DiagramCanvas.MarkColor(kind == DiffKind.Changed ? DiffKind.Changed : isLeft ? DiffKind.Removed : DiffKind.Added, p), p.Dark ? 0.35f : 0.25f);
                }
                box.Select(0, 0);
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        const int EmGetFirstVisibleLine = 0xCE, EmLineScroll = 0xB6, WmHScroll = 0x114, SbLeft = 6;
        int lastCodeLeft, lastCodeRight;

        void SyncCode()
        {
            if (codeLeft == null || !OpennessLocator.IsWindows || !codeLeft.IsHandleCreated || !codeRight.IsHandleCreated) return;
            try
            {
                var l = SendMessage(codeLeft.Handle, EmGetFirstVisibleLine, 0, 0);
                var r = SendMessage(codeRight.Handle, EmGetFirstVisibleLine, 0, 0);
                if (l != lastCodeLeft) { SendMessage(codeRight.Handle, EmLineScroll, 0, l - r); lastCodeLeft = l; lastCodeRight = l; }
                else if (r != lastCodeRight) { SendMessage(codeLeft.Handle, EmLineScroll, 0, r - l); lastCodeRight = r; lastCodeLeft = r; }
            }
            catch { /* not available */ }
        }

        void ScrollCodeTo(int line)
        {
            foreach (var box in new[] { codeLeft, codeRight })
            {
                var start = box.GetFirstCharIndexFromLine(Math.Max(0, line - 3));
                if (start < 0) continue;
                box.Select(start, 0);
                box.ScrollToCaret();
                // and back to the start of the line: a long line had moved the view sideways, so names began cut off (2026-12-19)
                if (OpennessLocator.IsWindows && box.IsHandleCreated) SendMessage(box.Handle, WmHScroll, SbLeft, 0);
            }
        }

        // ------------------------------------------------------------- interface

        /// <summary>What changed in words, the lines Claude gets too; selecting one shows its network. Null when there is nothing to say.</summary>
        Control WordList(BlockDocument before, BlockDocument after)
        {
            List<(string line, int row)> words;
            try { words = Offline.OfflineCompare.Words(before, after, diff); }
            catch (Exception e) { Log.Warn("Compare in words: " + e.Message); return null; }     // the drawings still show it
            if (words.Count == 0) return null;
            var list = new ListView { Name = "words", Dock = DockStyle.Top, View = View.Details, FullRowSelect = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None };
            list.Columns.Add("What changed (select a line to see it)", 900);
            CellTips.Attach(list);
            foreach (var (line, row) in words) list.Items.Add(new ListViewItem(line) { Tag = row });
            list.SelectedIndexChanged += (s, e) =>
            {
                if (list.SelectedItems.Count == 0) return;
                var at = changedRows.IndexOf((int)list.SelectedItems[0].Tag);
                if (at < 0) return;
                current = at;
                ShowCurrent();
            };
            list.Resize += (s, e) => list.Columns[0].Width = Math.Max(200, list.ClientSize.Width - 4);
            list.Height = Math.Min(words.Count, 6) * 20 + 30;
            return list;
        }

        Control InterfaceList(string beforeSide, string afterSide)
        {
            var list = new ListView { Dock = DockStyle.Top, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, BorderStyle = BorderStyle.None };
            list.Columns.Add("Interface", 90);
            list.Columns.Add("Section", 90);
            list.Columns.Add("Member", 260);
            list.Columns.Add(beforeSide, 300);         // the words above the two sides
            list.Columns.Add(afterSide, 300);
            CellTips.Attach(list);
            foreach (var c in diff.Interface)
            {
                var item = new ListViewItem(new[] { DiagramCanvas.MarkLabel(c.Kind), c.Section ?? "", c.Path, c.Before ?? "", c.After ?? "" });
                item.ForeColor = c.Kind == DiffKind.Added ? Color.FromArgb(16, 124, 16) : c.Kind == DiffKind.Removed ? Color.FromArgb(196, 43, 28) : Color.FromArgb(180, 110, 0);
                list.Items.Add(item);
            }
            // room for the bar at the bottom: a single changed member was half behind it in a narrow window
            void Fit() => list.Height = Theme.Px(Math.Min(diff.Interface.Count, 6) * 20 + 30) +
                                        (list.Columns.Cast<ColumnHeader>().Sum(c => c.Width) > list.Width ? SystemInformation.HorizontalScrollBarHeight : 0);
            list.SizeChanged += (s, e) => Fit();
            list.ColumnWidthChanged += (s, e) => Fit();
            Fit();
            return list;
        }

        public void ApplyTheme(Palette p)
        {
            BackColor = p.Window;
            if (codeLeft == null) return;
            FillCode();
            Theme.DarkScrollBars(codeLeft);
            Theme.DarkScrollBars(codeRight);
        }
    }

    /// <summary>"Before" / "Now" title above each side of the compare view.</summary>
    internal sealed class SideHeader : Control, IThemed
    {
        readonly DiffKind kind;

        public SideHeader(string text, DiffKind kind)
        {
            Text = text;
            this.kind = kind;
            Height = 30;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            e.Graphics.Clear(p.SurfaceAlt);
            using (var b = new SolidBrush(DiagramCanvas.MarkColor(kind, p))) e.Graphics.FillRectangle(b, 0, Height - 2, Width, 2);
            TextRenderer.DrawText(e.Graphics, Text, Theme.Semibold(9f), new Rectangle(Theme.Px(10), 0, Width - Theme.Px(20), Height), p.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        public void ApplyTheme(Palette p) => Invalidate();
    }
}
#endif
