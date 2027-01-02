#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using TiaMcpBridge.Setup;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Viewer;

namespace TiaMcpBridge.App
{
    /// <summary>
    /// The TIA MCP Bridge app: project tree, LAD/FBD/SCL viewer and compile results for the TIA Portal project
    /// that is open. Claude (in Claude Desktop) does the editing; this window shows the project and what changed.
    /// </summary>
    internal sealed class AppForm : Form
    {
        static Color Accent => Theme.Current.Accent;
        static Color ErrorColor => Theme.Current.Error;
        static Color WarnColor => Theme.Current.Warning;
        static Color SuccessColor => Theme.Current.Success;

        readonly TiaWorker worker;
        readonly ModernTree tree;
        readonly TabHost documents;
        readonly ListView compileList;
        readonly Label compileSummary;
        readonly Label status;
        readonly StatusPill pill;
        readonly Brand brand;
        readonly FlatButton connectButton, openProjectButton, refreshButton, compileButton, portsButton, themeButton;
        readonly Banner infoBar;
        readonly ImageList icons;
        readonly List<string> pendingXmlFiles;
        TreeItem projectRoot;
        bool connected;
        readonly TextBox treeFilter;
        readonly Timer filterTimer = new Timer { Interval = 250 };
        readonly TabHost bottomTabs;
        readonly DocPage xrefPage, compilePage;
        readonly ListView xrefList;
        readonly TextBox xrefQuery;
        readonly CheckBox xrefContains;
        readonly Label xrefStatus;
        readonly Dictionary<DocPage, Usage> pendingFocus = new Dictionary<DocPage, Usage>();
        readonly ChangeTracker changes;
        readonly DocPage changesPage;
        readonly ListView changesList;
        readonly Label changesInfo;
        readonly Dictionary<TreeItem, bool> containsChange = new Dictionary<TreeItem, bool>();
        readonly HashSet<string> reloadAfterRefresh = new HashSet<string>();
        readonly Timer changeRefresh = new Timer { Interval = 1500 };
        // review mode: Claude's changes wait here until they are applied
        readonly FlatButton reviewButton;
        readonly DocPage pendingPage;
        readonly ListView pendingList;
        readonly Label pendingInfo;
        readonly Timer pendingTimer = new Timer { Interval = 2000 };
        List<Staging.Item> pendingItems = new List<Staging.Item>();
        string pendingFingerprint = "";
        bool xrefBusy;
        (string query, bool contains)? xrefPending;
        (string query, bool contains)? xrefShown;

        public AppForm(IEnumerable<string> xmlFiles = null)
        {
            Text = "TIA MCP Bridge " + BridgeVersion.Text;
            Font = Theme.Font(9f);
            AutoScaleMode = AutoScaleMode.None;   // Theme.ScaleToScreen, once the controls are there
            StartPosition = FormStartPosition.CenterScreen;
            var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1400, 900);
            ClientSize = new Size(Math.Min(1320, area.Width - 40), Math.Min(820, area.Height - 60));
            MinimumSize = new Size(900, 560);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* default */ }
            pendingXmlFiles = xmlFiles?.ToList() ?? new List<string>();
            worker = new TiaWorker(this);
            // protected projects: TIA Portal asks on the worker thread, the window is shown on the UI thread
            worker.Session.LogonProvider = request => (ProjectLogon)Invoke(new Func<ProjectLogon>(() =>
            {
                SetStatus("Project " + request.ProjectName + " is protected: log on in the window...");
                return LogonDialog.Ask(this, request);
            }));
            icons = BuildIcons();

            // ---------------------------------------------------------------- header
            var header = new Bar { Dock = DockStyle.Top, Height = 56, Padding = new Padding(16, 0, 12, 0) };
            brand = new Brand { Dock = DockStyle.Left, Width = 230 };
            connectButton = new FlatButton("Connect", "plug", (s, e) => Connect(), "Connect to the TIA Portal that is running");
            openProjectButton = new FlatButton("Open project", "folder", (s, e) => OpenProject(), "Open a TIA Portal project (starts TIA Portal if needed)");
            refreshButton = new FlatButton("Refresh", "refresh", (s, e) => LoadTree(), "Read the project again (after Claude changed it)");
            compileButton = new FlatButton("Compile", "play", (s, e) => Compile(SelectedPlc()), "Compile the selected PLC") { Primary = true };
            portsButton = new FlatButton("Ports", "port", (s, e) => OpenPorts(), "The PROFINET ports: press one on a drawing of its device and read its settings") { Enabled = false };
            var xmlButton = new FlatButton("", "xml", (s, e) => OpenXmlFiles(), "Open an exported block or a backup (an .xml file)") { IconOnly = true };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(8, 12, 0, 0) };
            var exportsButton = new FlatButton("", "link", (s, e) => CompareExportFolders(),
                "Compare two export folders: the objects added, removed and changed, without TIA Portal (double-click one to see it side by side)") { IconOnly = true };
            var exportButton = new FlatButton("", "folder", (s, e) => OpenExportFolder(),
                "Open an export folder: its PLCs, folders and blocks, and what is worth a look, without TIA Portal") { IconOnly = true };
            actions.Controls.AddRange(new Control[] { connectButton, openProjectButton, refreshButton, new VSeparator(), compileButton, portsButton, new VSeparator(), xmlButton, exportButton, exportsButton });
            pill = new StatusPill();
            pill.Set(StatusPill.State.Offline, "Not connected");
            themeButton = new FlatButton("", Theme.IsDark ? "sun" : "moon", (s, e) => Theme.Toggle(), "Light / dark theme") { IconOnly = true };
            var rightGroup = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Padding = new Padding(0, 12, 0, 0) };
            reviewButton = new FlatButton("Review: off", "lock", (s, e) => ToggleReviewMode(),
                "Review first: Claude's changes do not go into TIA Portal directly; they wait under 'Pending changes' until you apply them.");
            var activityButton = new FlatButton("Activity", "activity", (s, e) => StartSelf("--dashboard"), "Activity & backups: what Claude did, restore earlier versions of blocks");
            rightGroup.Controls.AddRange(new Control[]
            {
                reviewButton,
                pill,
                activityButton,
                new FlatButton("", "gear", (s, e) => StartSelf("--setup"), "Setup") { IconOnly = true },
                themeButton,
            });
            header.Controls.Add(actions);
            header.Controls.Add(rightGroup);
            header.Controls.Add(brand);
            // a narrow window: buttons shrink to their icons (the hover text says what they do) before the last ones are hidden behind
            // "Review", as the three for files and exports were at 150% (2026-12-28)
            var fitting = false;
            void FitHeader()
            {
                if (fitting) return;
                fitting = true;
                try
                {
                    var words = new[] { activityButton, portsButton, refreshButton, openProjectButton, connectButton, compileButton };
                    foreach (var button in words) button.IconOnly = false;
                    brand.Width = Theme.Px(230);
                    bool Fits() => actions.PreferredSize.Width <= header.ClientSize.Width - header.Padding.Horizontal - brand.Width - rightGroup.PreferredSize.Width;
                    foreach (var button in words) { if (Fits()) break; button.IconOnly = true; }
                    if (!Fits()) brand.Width = Theme.Px(38);   // the logo
                }
                finally { fitting = false; }
            }
            header.SizeChanged += (s, e) => FitHeader();
            rightGroup.SizeChanged += (s, e) => FitHeader();

            infoBar = new Banner { Dock = DockStyle.Top, Visible = false };

            // ---------------------------------------------------------------- side bar: search + project tree
            tree = new ModernTree { Dock = DockStyle.Fill, ImageList = icons, HideSelection = false };
            tree.NodeMouseDoubleClick += (s, e) => OpenNode(e.Node);
            tree.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter && tree.SelectedNode != null) OpenNode(tree.SelectedNode); };
            tree.NodeMouseClick += (s, e) => { if (e.Button == MouseButtons.Right) tree.SelectedNode = e.Node; };
            var treeMenu = new ContextMenuStrip();
            treeMenu.Items.Add("Open", null, (s, e) => { if (tree.SelectedNode != null) OpenNode(tree.SelectedNode); });
            treeMenu.Items.Add("Compile PLC", null, (s, e) => Compile(SelectedPlc()));
            treeMenu.Items.Add("Where is this used / called?", null, (s, e) =>
            {
                if (tree.SelectedNode?.Tag is TreeItem item && (item.Kind == TreeKind.Block || item.Kind == TreeKind.Type))
                    FindReferences("\"" + item.Name + "\"", contains: false);
            });
            var fits = treeMenu.Items.Add("Do tags and hardware fit together?", null, (s, e) => CheckAddresses(SelectedPlc()));
            treeMenu.Opening += (s, e) => fits.Enabled = connected && SelectedPlc() != null;
            treeMenu.Items.Add("Refresh", null, (s, e) => LoadTree());
            tree.ContextMenuStrip = treeMenu;

            var search = new SearchBox("Search blocks, data types, tag tables (Ctrl+F)") { Dock = DockStyle.Top };
            treeFilter = search.Box;
            treeFilter.TextChanged += (s, e) => { filterTimer.Stop(); filterTimer.Start(); };
            treeFilter.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) treeFilter.Clear();
                else if (e.KeyCode == Keys.Down) { e.Handled = e.SuppressKeyPress = true; GoToFirstHit(); }
            };
            filterTimer.Tick += (s, e) => { filterTimer.Stop(); RenderTree(null, null); };
            var treeHeader = new Label { Text = "PROJECT IN TIA PORTAL", Dock = DockStyle.Top, Height = 26, Font = Theme.Semibold(8f), ForeColor = Color.FromArgb(90, 90, 90), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(2, 0, 0, 0) };
            var side = new SurfacePanel { Dock = DockStyle.Fill, Padding = new Padding(12, 10, 8, 8) };
            side.Controls.Add(tree);
            side.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 10 });
            side.Controls.Add(search);
            side.Controls.Add(treeHeader);

            // ---------------------------------------------------------------- documents
            documents = new TabHost { Dock = DockStyle.Fill };
            documents.CloseRequested += CloseTab;
            // a compare's result stays with its tab: it still stood there after another block was opened (owner, 2026-12-23)
            documents.SelectedChanged += page => ShowStatus(page?.Status ?? general);
            documents.TabMouseUp += (page, e) =>
            {
                if (e.Button != MouseButtons.Right) return;
                var menu = new ContextMenuStrip();
                if (page.Closable) menu.Items.Add("Close", null, (a, b) => CloseTab(page));
                menu.Items.Add("Close all", null, (a, b) => { foreach (var p in documents.Pages.Where(x => x.Closable).ToList()) CloseTab(p); });
                if (page.Tag is TreeItem item) menu.Items.Add("Reload", null, (a, b) => OpenItem(item));
                menu.Show(Cursor.Position);
            };

            // ---------------------------------------------------------------- bottom: compile results / cross-references
            compileList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None };
            compileList.Columns.Add("", 90);
            compileList.Columns.Add("Location", 380);
            compileList.Columns.Add("Description", 700);
            compileList.DoubleClick += (s, e) => OpenFromCompileMessage();
            compileSummary = new Label { Dock = DockStyle.Top, Height = 32, Padding = new Padding(12, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, Text = "Press Compile to check the PLC program.", Font = Theme.Font(9f), ForeColor = Color.FromArgb(90, 90, 90) };
            var compilePanel = new Panel { Dock = DockStyle.Fill };
            compilePanel.Controls.Add(compileList);
            compilePanel.Controls.Add(compileSummary);

            xrefList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None };
            xrefList.Columns.Add("Operand", 300);
            xrefList.Columns.Add("Access", 90);
            xrefList.Columns.Add("Block", 220);
            xrefList.Columns.Add("Where", 300);
            xrefList.Columns.Add("Instruction", 240);
            xrefList.DoubleClick += (s, e) => { if (xrefList.SelectedItems.Count > 0 && xrefList.SelectedItems[0].Tag is Usage u) OpenAt(u); };
            xrefList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter && xrefList.SelectedItems.Count > 0 && xrefList.SelectedItems[0].Tag is Usage u) OpenAt(u); };
            var xrefSearch = new SearchBox("Operand, e.g. \"DI_Start\", #Fault, %I0.0") { Width = 340, Margin = new Padding(0, 6, 8, 0) };
            xrefQuery = xrefSearch.Box;
            xrefQuery.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FindReferences(xrefQuery.Text, xrefContains.Checked); } };
            var xrefFind = new FlatButton("Find", "search", (s, e) => FindReferences(xrefQuery.Text, xrefContains.Checked)) { Margin = new Padding(0, 6, 8, 0) };
            xrefContains = new CheckBox { Text = "Match part of the name", AutoSize = true, Checked = true, Margin = new Padding(6, 13, 12, 0) };
            xrefStatus = new Label { AutoSize = true, ForeColor = Color.FromArgb(90, 90, 90), Margin = new Padding(6, 14, 3, 0) };
            var xrefBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, WrapContents = false, Padding = new Padding(10, 0, 0, 0) };
            xrefBar.Controls.AddRange(new Control[] { xrefSearch, xrefFind, xrefContains, xrefStatus });
            var xrefPanel = new Panel { Dock = DockStyle.Fill };
            xrefPanel.Controls.Add(xrefList);
            xrefPanel.Controls.Add(xrefBar);

            changesList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None, MultiSelect = false };
            changesList.Columns.Add("Time", 130);
            changesList.Columns.Add("Block", 280);
            changesList.Columns.Add("PLC", 160);
            changesList.Columns.Add("Change", 110);
            changesList.Columns.Add("By", 260);
            changesList.DoubleClick += (s, e) => OpenChange(SelectedChange());
            changesList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) OpenChange(SelectedChange()); };
            changesInfo = new Label { AutoSize = true, ForeColor = Color.FromArgb(90, 90, 90), Margin = new Padding(6, 14, 3, 0) };
            var changesBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, WrapContents = false, Padding = new Padding(10, 0, 0, 0) };
            changesBar.Controls.Add(new FlatButton("Open", "file", (s, e) => OpenChange(SelectedChange()), "Open the block with its changes marked") { Margin = new Padding(0, 6, 6, 0) });
            changesBar.Controls.Add(new FlatButton("Compare with before", "link", (s, e) => CompareChange(SelectedChange()), "Before and now side by side") { Margin = new Padding(0, 6, 6, 0) });
            changesBar.Controls.Add(new FlatButton("Mark all as seen", "close", (s, e) => changes.MarkAllSeen(), "Remove all change marks") { Margin = new Padding(0, 6, 6, 0) });
            changesBar.Controls.Add(changesInfo);
            var changesPanel = new Panel { Dock = DockStyle.Fill };
            changesPanel.Controls.Add(changesList);
            changesPanel.Controls.Add(changesBar);
            pendingList = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None, MultiSelect = false };
            pendingList.Columns.Add("Time", 90);
            pendingList.Columns.Add("Change", 150);
            pendingList.Columns.Add("What", 380);
            pendingList.Columns.Add("PLC", 140);
            pendingList.Columns.Add("Status", 320);
            pendingList.DoubleClick += (s, e) => PreviewPending(SelectedPending());
            pendingList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) PreviewPending(SelectedPending()); };
            pendingInfo = new Label { AutoSize = true, ForeColor = Color.FromArgb(90, 90, 90), Margin = new Padding(6, 14, 3, 0) };
            var pendingBar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 44, WrapContents = false, Padding = new Padding(10, 0, 0, 0) };
            pendingBar.Controls.Add(new FlatButton("Review", "link", (s, e) => PreviewPending(SelectedPending()), "Compare the current state with Claude's proposal") { Margin = new Padding(0, 6, 6, 0) });
            pendingBar.Controls.Add(new FlatButton("Apply", "play", (s, e) => ApplyPending(SelectedPending()), "Carry out the selected change in TIA Portal") { Margin = new Padding(0, 6, 6, 0), Primary = true });
            pendingBar.Controls.Add(new FlatButton("Apply all", "play", (s, e) => ApplyAllPending(), "Carry out all pending changes in TIA Portal, oldest first") { Margin = new Padding(0, 6, 6, 0) });
            pendingBar.Controls.Add(new FlatButton("Discard", "close", (s, e) => DiscardPending(SelectedPending()), "Throw the selected change away") { Margin = new Padding(0, 6, 6, 0) });
            pendingBar.Controls.Add(pendingInfo);
            var pendingPanel = new Panel { Dock = DockStyle.Fill };
            pendingPanel.Controls.Add(pendingList);
            pendingPanel.Controls.Add(pendingBar);
            pendingPage = new DocPage("Pending changes") { Closable = false };
            pendingPage.Controls.Add(pendingPanel);

            changesPage = new DocPage("Changes by Claude") { Closable = false };
            changesPage.Controls.Add(changesPanel);

            foreach (var list in new[] { compileList, xrefList, changesList, pendingList }) CellTips.Attach(list);

            bottomTabs = new TabHost(compact: true) { Dock = DockStyle.Fill };
            compilePage = new DocPage("Compile results") { Closable = false };
            compilePage.Controls.Add(compilePanel);
            xrefPage = new DocPage("Cross-references") { Closable = false };
            xrefPage.Controls.Add(xrefPanel);
            bottomTabs.Add(compilePage);
            bottomTabs.Add(xrefPage);
            bottomTabs.Add(pendingPage);
            bottomTabs.Add(changesPage);
            bottomTabs.Selected = compilePage;

            var docSurface = new SurfacePanel { Dock = DockStyle.Fill };
            docSurface.Controls.Add(documents);
            var bottomSurface = new SurfacePanel { Dock = DockStyle.Fill };
            bottomSurface.Controls.Add(bottomTabs);
            var right = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, BorderStyle = BorderStyle.None, SplitterWidth = 6 };
            right.Panel1.Controls.Add(docSurface);
            right.Panel2.Controls.Add(bottomSurface);
            var main = new SplitContainer { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, SplitterWidth = 6 };
            main.Panel1.Controls.Add(side);
            main.Panel2.Controls.Add(right);
            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 8, 8, 6) };
            body.Controls.Add(main);

            // ---------------------------------------------------------------- status line
            var statusBar = new Bar { Dock = DockStyle.Bottom, Height = 26, LineAtTop = true, Padding = new Padding(14, 0, 14, 0) };
            status = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Text = "Not connected", Font = Theme.Font(8.5f), ForeColor = Color.FromArgb(90, 90, 90), UseMnemonic = false, AutoEllipsis = true };
            statusBar.Controls.Add(status);

            Controls.Add(body);
            Controls.Add(infoBar);
            Controls.Add(header);
            Controls.Add(statusBar);
            // Tab goes the way the eye does (2026-12-21): the header, the banner, then the side panel and the documents; added in
            // the other order for docking, the body came first
            header.TabIndex = 0; infoBar.TabIndex = 1; body.TabIndex = 2; statusBar.TabIndex = 3;
            search.TabIndex = 0; tree.TabIndex = 1;
            main.TabStop = false; right.TabStop = false;   // the split bars: the mouse moves them

            // what Claude changes: marks in the tree, the blocks and the Changes list
            tree.MarkOf = MarkFor;
            changes = new ChangeTracker();
            changes.Updated += OnChangesUpdated;
            changeRefresh.Tick += (s, e) =>
            {
                changeRefresh.Stop();
                if (!connected) return;
                if (worker.Busy) { changeRefresh.Start(); return; }
                LoadTree();
            };
            FormClosed += (s, e) => { changes.Dispose(); changeRefresh.Dispose(); pendingTimer.Dispose(); };
            RefreshChangesList();
            pendingTimer.Tick += (s, e) => RefreshPending(false);
            pendingTimer.Start();
            RefreshPending(true);

            Action themeChanged = () =>
            {
                themeButton.SetIcon(Theme.IsDark ? "sun" : "moon");
                Theme.Apply(this);
                foreach (var w in signalWindows) w.Style();
                foreach (var w in addressWindows) w.Style();
                Invalidate(true);
            };
            Theme.Changed += themeChanged;
            FormClosed += (s, e) => Theme.Changed -= themeChanged;
            HandleCreated += (s, e) => Theme.ApplyTitleBar(this);
            Theme.ScaleToScreen(this);

            Load += (s, e) =>
            {
                Theme.FitToScreen(this);
                main.SplitterDistance = Theme.Px(330);   // the side panel and the bottom list keep their room at 150% too
                right.SplitterDistance = Math.Max(Theme.Px(220), right.Height - Math.Min(Theme.Px(230), right.Height / 3));   // on a laptop at 150% the drawing kept only a strip
                ShowWelcome();
                UpdateButtons();
                if (!File.Exists(SetupPaths.InstalledExe) && !SetupPaths.RunningFromInstallDir)
                    ShowInfo("To use the TIA tools in Claude, open Setup (gear icon) once. This window also works on its own.");
                Theme.Apply(this);
                foreach (var f in pendingXmlFiles) OpenXmlFile(f);
                if (pendingXmlFiles.Count == 0) Connect(silent: true);
            };
            FormClosing += OnClosing;
        }

        /// <summary>Ctrl+F: the tree's search box, from anywhere in the window (2026-12-21, the app without a mouse).</summary>
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F) && treeFilter != null && treeFilter.CanFocus)
            {
                treeFilter.Focus();
                treeFilter.SelectAll();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ==================================================================== connection & tree

        void Connect(bool silent = false)
        {
            if (worker.Busy && worker.Doing != PortsView.Doing) return;      // that one can be going on for a minute
            var updated = SelfUpdate.Replaced();
            if (updated != null)
            {
                SetStatus(updated == SelfUpdate.BeingReplaced ? "Being updated: try again in a moment"
                                                            : "Updated while open: close and reopen this window to connect");
                if (!silent) MessageBox.Show(this, updated, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            SetStatus("Looking for TIA Portal...");
            worker.Run(s =>
            {
                if (OpennessRuntime.Loaded == null && OpennessRuntime.ConfiguredMajor == null && OpennessRuntime.ConfiguredDll == null)
                    OpennessRuntime.ConfiguredMajor = SetupSettings.Load().TiaVersion;
                OpennessRuntime.EnsureLoaded();
                return TiaSession.DescribeProcesses(s.GetProcesses());
            }, processes =>
            {
                if (processes.Count == 0)
                {
                    // one window loads one Openness version: with V20 loaded, a running V21 is not seen
                    var other = OtherVersionRunning();
                    if (other != null)
                    {
                        SetStatus("No TIA Portal" + VersionText() + " is running; TIA Portal V" + other + " is.");
                        if (!silent)
                            MessageBox.Show(this, "No TIA Portal" + VersionText() + " is running, but TIA Portal V" + other + " is. This window uses" + VersionText() +
                                                  ".\n\nTo use V" + other + ": " + OpennessRuntime.HowToSwitch(other) + ".", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    // none of any version: "No TIA Portal V21 is running" puzzled someone who only uses V20 (the owner, 2026-12-28)
                    SetStatus(NoneRunning);
                    if (!silent && MessageBox.Show(this, NoneRunning + "\n\nStart TIA Portal and open a project now?", Text,
                            MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        OpenProject();
                    return;
                }
                var pid = processes.Count == 1 ? Convert.ToInt32(processes[0]["process_id"]) : ChooseProcess(processes);
                if (pid == null) { SetStatus("Not connected"); return; }
                SetStatus("Connecting to TIA Portal... (if TIA Portal asks whether to allow access: " + Tia.OpennessPrompt.HowToAnswer + ")");
                worker.Run(s => { s.Connect("attach", pid, true); return TiaSession.ProjectPath(s.CurrentProjectOrNull()) ?? ""; }, path =>
                {
                    connected = true;
                    if (path.Length > 0) SetupSettings.AddRecentProject(path);
                    LoadTree();
                },
                    e => Fail("Could not connect to TIA Portal", e));
            }, e =>
            {
                SetStatus("Not connected");
                if (!silent) Fail("Could not look for TIA Portal", e);
            });
        }

        int? ChooseProcess(List<Dictionary<string, object>> processes)
        {
            using (var dialog = new Form { Text = "Choose TIA Portal", ClientSize = new Size(560, 240), StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, Font = Font })
            {
                var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
                foreach (var p in processes) list.Items.Add("Process " + p["process_id"] + "   " + (p["project"] ?? "(no project open)"));
                list.SelectedIndex = 0;
                var ok = new Button { Text = "Connect", DialogResult = DialogResult.OK, Dock = DockStyle.Bottom, Height = 32 };
                dialog.Controls.Add(list);
                dialog.Controls.Add(ok);
                dialog.AcceptButton = ok;
                Theme.ScaleToScreen(dialog);
                dialog.KeyPreview = true;
                dialog.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) dialog.DialogResult = DialogResult.Cancel; };
                return dialog.ShowDialog(this) == DialogResult.OK ? Convert.ToInt32(processes[list.SelectedIndex]["process_id"]) : (int?)null;
            }
        }

        void OpenProject()
        {
            {
                var path = OpenProjectDialog.Choose(this);
                if (path == null) return;
                SetStatus("Opening " + Path.GetFileName(path) + "... (this can take a minute)");
                worker.Run(s =>
                {
                    if (OpennessRuntime.Loaded == null && OpennessRuntime.ConfiguredMajor == null && OpennessRuntime.ConfiguredDll == null)
                        OpennessRuntime.ConfiguredMajor = SetupSettings.Load().TiaVersion;
                    // no TIA Portal running: it is started as its own program with the project (it keeps running when this window closes)
                    s.OpenProject(path, upgrade: false);
                    return true;
                }, _ => { connected = true; SetupSettings.AddRecentProject(path); LoadTree(); }, e => Fail("Could not open the project", e), "opening the project");
            }
        }

        /// <summary>The first read of a big project takes a while: until then nobody knows whether one is open.</summary>
        bool reading;

        void LoadTree()
        {
            if (!connected) { Connect(); return; }
            reading = true;
            UpdatePill();
            SetStatus("Reading the project...");
            var expanded = new HashSet<string>(AllNodes(tree.Nodes).Where(n => n.IsExpanded).Select(n => n.FullPath));
            var selected = tree.SelectedNode?.FullPath;
            worker.Run(ProjectTree.Build, root =>
            {
                reading = false;
                projectRoot = root;
                changes?.SetProject(root.Name, root.Path);
                RenderTree(expanded, selected);
                var plcs = root.Children.Count;
                SetStatus("Connected · " + (OpennessRuntime.Loaded?.Label?.Replace(" Openness", "") ?? "TIA Portal") + " · project " + root.Name + " · " + plcs + (plcs == 1 ? " PLC" : " PLCs"));
                Text = "TIA MCP Bridge " + BridgeVersion.Text + " - " + root.Name;
                UpdateButtons();
                containsChange.Clear();
                RefreshChangesList();
                ReloadChangedTabs();
                foreach (var w in signalWindows.Cast<Form>().Concat(addressWindows).Where(w => !Equals(w.Tag, root.Path)).ToList()) w.Close();
                // another project than the one the tab was made for: its devices are not these
                if (documents.Pages.FirstOrDefault(p => p.Name == PortsKey) is DocPage ports && !Equals(ports.Tag, root.Path)) OpenPorts(select: false);
            }, e =>
            {
                reading = false;
                tree.Nodes.Clear();
                if (e is UserError && e.Message.Contains("No project is open"))
                {
                    tree.Nodes.Add(new TreeNode("No project is open in TIA Portal") { ForeColor = Color.Gray });
                    SetStatus("Connected · no project open. Use 'Open project...' or open one in TIA Portal, then Refresh.");
                }
                else Fail("Could not read the project", e);
                UpdateButtons();
            }, "reading the project");
        }

        /// <summary>Shows the project tree, filtered by the search box (matches stay inside their folders).</summary>
        void RenderTree(HashSet<string> expanded, string selected)
        {
            if (projectRoot == null) return;
            expanded = expanded ?? new HashSet<string>(AllNodes(tree.Nodes).Where(n => n.IsExpanded).Select(n => n.FullPath));
            selected = selected ?? tree.SelectedNode?.FullPath;
            var filter = treeFilter.Text.Trim();
            var root = filter.Length == 0 ? projectRoot : FilterTree(projectRoot, filter);
            tree.BeginUpdate();
            tree.Nodes.Clear();
            if (root == null) tree.Nodes.Add(new TreeNode("Nothing matches \"" + filter + "\"") { ForeColor = Color.Gray });
            else
            {
                AddNode(tree.Nodes, root, filter);
                foreach (var node in AllNodes(tree.Nodes))
                {
                    if (filter.Length > 0 || expanded.Contains(node.FullPath) || node.Level <= 1) node.Expand();
                    if (node.FullPath == selected) tree.SelectedNode = node;
                }
            }
            tree.EndUpdate();
        }

        /// <summary>Down in the search box: the first block, data type or tag table the search found, where Enter opens it.</summary>
        void GoToFirstHit()
        {
            if (filterTimer.Enabled) { filterTimer.Stop(); RenderTree(null, null); }
            var filter = treeFilter.Text.Trim();
            var hit = AllNodes(tree.Nodes).FirstOrDefault(n => n.Tag is TreeItem i && (i.Kind == TreeKind.Block || i.Kind == TreeKind.Type || i.Kind == TreeKind.TagTable) &&
                                                               (filter.Length == 0 || i.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) && (filter.Length > 0 || n.IsVisible));
            tree.SelectedNode = hit ?? tree.SelectedNode ?? tree.Nodes.Cast<TreeNode>().FirstOrDefault();
            hit?.EnsureVisible();
            tree.Focus();
        }

        static TreeItem FilterTree(TreeItem item, string filter)
        {
            var openable = item.Kind == TreeKind.Block || item.Kind == TreeKind.Type || item.Kind == TreeKind.TagTable;
            var matches = openable && item.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
            var children = item.Children.Select(c => FilterTree(c, filter)).Where(c => c != null).ToList();
            if (!matches && children.Count == 0) return null;
            var copy = new TreeItem
            {
                Kind = item.Kind, Name = item.Name, Detail = item.Detail, BlockType = item.BlockType, Language = item.Language,
                Plc = item.Plc, Inconsistent = item.Inconsistent,
            };
            copy.Children.AddRange(children);
            return copy;
        }

        TreeNode AddNode(TreeNodeCollection parent, TreeItem item, string filter = "")
        {
            var key = IconKey(item);
            var node = new TreeNode(item.Text) { Tag = item, ImageKey = key, SelectedImageKey = key };
            if (item.Inconsistent) { node.ForeColor = ErrorColor; node.ToolTipText = "Inconsistent: compile the PLC"; }
            if (filter.Length > 0 && item.Kind != TreeKind.Folder && item.Kind != TreeKind.Plc && item.Kind != TreeKind.Project
                && item.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                node.BackColor = Color.FromArgb(255, 238, 160);
            parent.Add(node);
            foreach (var child in item.Children) AddNode(node.Nodes, child, filter);
            return node;
        }

        static IEnumerable<TreeNode> AllNodes(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes)
            {
                yield return n;
                foreach (var c in AllNodes(n.Nodes)) yield return c;
            }
        }

        string SelectedPlc()
        {
            for (var n = tree.SelectedNode; n != null; n = n.Parent)
                if (n.Tag is TreeItem item && item.Plc != null) return item.Plc;
            return projectRoot?.Children.FirstOrDefault()?.Plc;
        }

        // ==================================================================== documents

        void OpenNode(TreeNode node)
        {
            if (node.Tag is TreeItem item && (item.Kind == TreeKind.Block || item.Kind == TreeKind.Type || item.Kind == TreeKind.TagTable))
                OpenItem(item);
        }

        string TitleOf(TreeItem item) => ProjectTree.NameWithPlc(item.Name, item.Plc, ProjectTree.PlcCount(projectRoot));

        void OpenItem(TreeItem item) => OpenItem(item, null);

        void OpenItem(TreeItem item, Usage focus)
        {
            var key = item.Plc + "|" + item.Kind + "|" + item.Name;
            var page = documents.Pages.FirstOrDefault(p => p.Name == key);
            if (page == null) page = documents.Add(new DocPage(TitleOf(item)) { Name = key, Tag = item, Place = "TIA Portal", ToolTipText = item.Plc + " / " + item.Text });
            documents.Selected = page;
            if (focus != null)
            {
                // already loaded: just jump there
                var loaded = Inner(page.Controls.Cast<Control>().FirstOrDefault());
                if (loaded is BlockDocumentView || loaded is RichTextBox) { ApplyFocus(loaded, focus); return; }
                pendingFocus[page] = focus;
            }
            // a block waits its turn behind what TIA Portal is already doing: "Loading Main..." alone stood there for 9 seconds (owner, 2026-12-23)
            var mine = "opening " + item.Name;
            var since = System.Diagnostics.Stopwatch.StartNew();
            var shown = LoadingText(item.Name, mine, worker.Doing, 0);
            ShowMessage(page, shown);
            var waiting = new System.Windows.Forms.Timer { Interval = 500 };
            waiting.Tick += (s, e) =>
            {
                if (page.IsDisposed) { waiting.Dispose(); return; }
                var now = LoadingText(item.Name, mine, worker.Doing, since.Elapsed.TotalSeconds);
                if (now != shown) ShowMessage(page, shown = now);
            };
            waiting.Start();
            var change = ChangeFor(item);
            var pending = PendingFor(item);
            PendingPreview preview = null;
            worker.Run(s =>
            {
                var opened = ProjectTree.Open(s, item);
                if (pending != null) preview = PendingPreview.Build(s, pending);
                else if (change != null && change.Kind != Tia.ChangeLog.Kinds.Deleted) ProjectTree.AttachChange(s, opened, change.BeforeBackup);
                return opened;
            }, opened => { waiting.Dispose(); ShowOpened(page, opened, pending != null ? null : change, preview); },
               e => { waiting.Dispose(); ShowMessage(page, "Could not open " + item.Name + ": " + Offline.PlainWords.Said(e)); }, mine);
        }

        internal static string LoadingText(string name, string mine, string doing, double seconds) =>
            "Loading " + name + "..." +
            (doing != null && doing != mine ? "\n\nIt waits its turn: the app is still " + doing + "." :
             doing == mine && seconds >= 3 ? "\n\nTIA Portal is exporting it. The first block after a project was opened takes longer." : "");

        static void ApplyFocus(Control content, Usage focus)
        {
            if (content is BlockDocumentView view) view.ShowNetwork(focus.Network, focus.Operand);
            else if (content is RichTextBox box && focus.Line > 0 && focus.Line <= box.Lines.Length)
            {
                var start = box.GetFirstCharIndexFromLine(focus.Line - 1);
                var line = box.Lines[focus.Line - 1];
                var needle = focus.Operand.Replace(" ", "");
                var at = line.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                while (at >= 0)
                {
                    box.Select(start + at, needle.Length);
                    box.SelectionBackColor = Theme.Current.Highlight;
                    at = line.IndexOf(needle, at + needle.Length, StringComparison.OrdinalIgnoreCase);
                }
                box.Select(start, 0);
                box.ScrollToCaret();
            }
        }

        void ShowOpened(DocPage page, ProjectTree.OpenedItem opened, BlockChange change = null, PendingPreview pending = null)
        {
            if (opened.Error != null) { ShowMessage(page, opened.Error); return; }
            Control content;
            if (opened.Tags != null) content = TagGrid(opened.Tags);
            else if (opened.Source != null) content = SourceView.Create(opened.Source);
            else
            {
                try { content = BlockView(SimaticMl.Parse(opened.Xml, opened.Language)); }
                catch (Exception e) { content = SourceView.Create("// This block could not be drawn (" + Offline.PlainWords.Said(e).TrimEnd('.') + "). This is the exported file.\n\n" + opened.Xml); }
            }
            var shown = content;
            if (pending != null)
            {
                // Claude proposes a change (review mode): mark what it would change, before anything is applied
                var marks = pending.MarksOnCurrent();
                if (content is BlockDocumentView view && marks.HasValue) view.SetChangeMarks(marks.Value.marks, marks.Value.texts);
                var banner = new PendingBanner(pending.Item, withReview: true, what: marks?.summary) { Dock = DockStyle.Top };
                banner.ReviewRequested += () => PreviewPending(pending.Item);
                banner.ApplyRequested += () => ApplyPending(pending.Item);
                banner.DiscardRequested += () => DiscardPending(pending.Item);
                var wrapper = new Panel { Dock = DockStyle.Fill };
                content.Dock = DockStyle.Fill;
                wrapper.Controls.Add(content);
                wrapper.Controls.Add(banner);
                shown = wrapper;
            }
            else if (change != null)
            {
                // what Claude changed: marked networks and a bar with Compare / Mark as seen
                if (content is BlockDocumentView view && opened.Diff != null) view.SetChangeMarks(opened.Diff.NewMarks, opened.Diff.NewTexts);
                var banner = new ChangeBanner(change, opened.Diff?.Summary ?? opened.CompareError, opened.After != null) { Dock = DockStyle.Top };
                banner.CompareRequested += () => OpenCompare(opened.Item, change, opened);
                banner.SeenRequested += () => { changes.MarkSeen(change); OpenItem(opened.Item); };
                var wrapper = new Panel { Dock = DockStyle.Fill };
                content.Dock = DockStyle.Fill;
                wrapper.Controls.Add(content);
                wrapper.Controls.Add(banner);
                shown = wrapper;
            }
            SetContent(page, shown);
            if (pendingFocus.TryGetValue(page, out var focus))
            {
                pendingFocus.Remove(page);
                ApplyFocus(content, focus);
            }
        }

        /// <summary>The block view inside a page (it may be wrapped with the change bar).</summary>
        static Control Inner(Control c)
        {
            if (c == null || c is BlockDocumentView || c is RichTextBox) return c;
            return c.Controls.Cast<Control>().FirstOrDefault(x => x is BlockDocumentView || x is RichTextBox) ?? c;
        }

        // ==================================================================== changes by Claude

        BlockChange ChangeFor(TreeItem item) =>
            item == null || projectRoot == null ? null : changes?.Find(projectRoot.Name, item.Plc, item.Name);

        static Color ChangeColor(BlockChange c, Palette p) =>
            c.Kind == Tia.ChangeLog.Kinds.Created ? p.Success : c.Kind == Tia.ChangeLog.Kinds.Deleted ? p.Error : c.Kind == Tia.ChangeLog.Kinds.Restored ? p.Accent : p.Warning;

        TreeMark MarkFor(TreeNode node)
        {
            if (!(node.Tag is TreeItem item) || changes == null || projectRoot == null) return null;
            if (item.Kind == TreeKind.Block || item.Kind == TreeKind.Type || item.Kind == TreeKind.TagTable)
            {
                if (IsPending(item)) return new TreeMark { Label = "pending", Color = PendingBanner.PendingColor(Theme.Current) };
                var c = ChangeFor(item);
                return c == null ? null : new TreeMark { Label = c.Label, Color = ChangeColor(c, Theme.Current) };
            }
            return ContainsChange(item) ? new TreeMark { Dot = true, Color = Theme.Current.Warning } : null;
        }

        bool ContainsChange(TreeItem item)
        {
            if (containsChange.TryGetValue(item, out var known)) return known;
            var result = item.Children.Any(c => (c.Kind == TreeKind.Block || c.Kind == TreeKind.Type || c.Kind == TreeKind.TagTable) ? ChangeFor(c) != null || IsPending(c) : ContainsChange(c));
            containsChange[item] = result;
            return result;
        }

        void OnChangesUpdated(List<BlockChange> updated)
        {
            containsChange.Clear();
            RefreshChangesList();
            tree.Invalidate();
            var mine = updated.Where(c => projectRoot != null && string.Equals(c.Project, projectRoot.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (mine.Count == 0) return;
            foreach (var c in mine) reloadAfterRefresh.Add(c.Plc + "|" + c.Block);
            var names = string.Join(", ", mine.Take(4).Select(c => c.Block + " (" + c.Label + ")")) + (mine.Count > 4 ? " and " + (mine.Count - 4) + " more" : "");
            SetStatus("Claude changed " + names + ". The tree and open blocks are refreshed.");
            // read the tree again (new blocks appear), then reload the open tabs of changed blocks
            changeRefresh.Stop();
            changeRefresh.Start();
        }

        void ReloadChangedTabs()
        {
            if (reloadAfterRefresh.Count == 0) return;
            foreach (var page in documents.Pages.ToList())
                if (page.Tag is TreeItem item && reloadAfterRefresh.Contains(item.Plc + "|" + item.Name)) OpenItem(item);
            reloadAfterRefresh.Clear();
        }

        void RefreshChangesList()
        {
            if (changes == null) return;
            var list = changes.ForProject(projectRoot?.Name).ToList();
            changesList.BeginUpdate();
            changesList.Items.Clear();
            foreach (var c in list)
            {
                var row = new ListViewItem(new[]
                {
                    c.Last.Date == DateTime.Today ? c.Last.ToString("HH:mm:ss") : c.Last.ToString("yyyy-MM-dd HH:mm"),
                    c.Block, c.Plc ?? "", c.Label + (c.Count > 1 ? " (" + c.Count + "×)" : ""), string.Join(", ", c.Tools),
                }) { Tag = c };
                row.ForeColor = c.Kind == Tia.ChangeLog.Kinds.Created ? Color.FromArgb(16, 124, 16) : c.Kind == Tia.ChangeLog.Kinds.Deleted ? Color.FromArgb(196, 43, 28) : Color.FromArgb(180, 110, 0);
                changesList.Items.Add(row);
            }
            changesList.EndUpdate();
            changesPage.Text = list.Count == 0 ? "Changes by Claude" : "Changes by Claude (" + list.Count + ")";
            changesInfo.Text = list.Count == 0 ? "No unseen changes. Changed blocks are marked in the tree." : "Double-click: open the block with its changes marked.";
            bottomTabs.Invalidate(true);
        }

        BlockChange SelectedChange() => changesList.SelectedItems.Count > 0 ? changesList.SelectedItems[0].Tag as BlockChange : null;

        TreeItem FindTreeItem(string plc, string name)
        {
            IEnumerable<TreeItem> All(TreeItem t) => new[] { t }.Concat(t.Children.SelectMany(All));
            return projectRoot == null ? null : All(projectRoot).FirstOrDefault(t =>
                (t.Kind == TreeKind.Block || t.Kind == TreeKind.Type || t.Kind == TreeKind.TagTable) && t.Plc == plc && t.Name == name);
        }

        void OpenChange(BlockChange change)
        {
            if (change == null) return;
            if (change.Kind == Tia.ChangeLog.Kinds.Deleted)
            {
                // the block is gone: show the backup made before it was deleted
                try { OpenXmlFile(Backups.Find(change.BeforeBackup).XmlPath); }
                catch (Exception e) { Fail("The backup of " + change.Block + " was not found", e); }
                return;
            }
            var item = FindTreeItem(change.Plc, change.Block);
            if (item == null) { SetStatus(change.Block + " is not in the tree yet; press Refresh."); return; }
            OpenItem(item);
        }

        void CompareChange(BlockChange change)
        {
            if (change == null) return;
            var item = FindTreeItem(change.Plc, change.Block);
            if (item == null || change.Kind == Tia.ChangeLog.Kinds.Deleted) { OpenChange(change); return; }
            ShowStatus("Comparing " + item.Name + "...");
            worker.Run(s =>
            {
                var opened = ProjectTree.Open(s, item);
                ProjectTree.AttachChange(s, opened, change.BeforeBackup);
                return opened;
            }, opened => OpenCompare(item, change, opened), e => Fail("Could not compare " + item.Name, e), "comparing " + item.Name);
        }

        // ==================================================================== review mode: pending changes

        Staging.Item PendingFor(TreeItem item) =>
            item == null ? null : pendingItems.LastOrDefault(p => p.Status == Staging.States.Pending && p.Plc == item.Plc && p.Targets.Contains(item.Name));

        bool IsPending(TreeItem item) =>
            pendingItems.Any(p => p.Status == Staging.States.Pending && p.Plc == item.Plc && p.Targets.Contains(item.Name));

        void ToggleReviewMode()
        {
            if (Switches.ReadOnly) { SetStatus(ReadOnlyText); return; }   // read-only wins over review (reviewer, 2026-12-10)
            if (Staging.ReviewModeFromSetting)
            {
                // an unfilled placeholder counts as on too (reviewer, 2026-12-07): say so instead of blaming a setting nobody chose
                var unclear = Switches.UnclearVariable("TIA_MCP_REVIEW");
                SetStatus(unclear != null ? "Review first stays on: " + unclear : "Review first is switched on in the extension settings of Claude Desktop.");
                return;
            }
            var on = !Staging.ReviewMode;
            Staging.SetReviewMode(on);
            UpdateReviewButton();
            SetStatus(on
                ? "Review first is on: Claude's changes wait under 'Pending changes' until you apply them."
                : "Review first is off: Claude changes TIA Portal directly (with backups and change marks).");
        }

        /// <summary>Read-only, said once: it wins over review mode (both on: one statement, not two).</summary>
        internal static string NoCompileText =>
            "Read-only (" + Switches.ReadOnlyBecause + "): not compiled. A compile changes no code, but TIA Portal then marks the project as changed. Compile in TIA Portal.";

        static string ReadOnlyText =>
            "Read-only (" + Switches.ReadOnlyBecause + "): Claude only reads; pending changes are shown but not applied, and backups are not " +
            "restored here. Review first has no effect while read-only is on.";

        void UpdateReviewButton()
        {
            if (Switches.ReadOnly)
            {
                reviewButton.Text = "Read-only";
                reviewButton.Primary = true;
                reviewButton.Tooltip = ReadOnlyText;
                reviewButton.Invalidate();
                return;
            }
            var on = Staging.ReviewMode;
            reviewButton.Text = on ? "Review: on" : "Review: off";
            reviewButton.Primary = on;
            var unclear = Staging.ReviewModeFromSetting ? Switches.UnclearVariable("TIA_MCP_REVIEW") : null;
            reviewButton.Tooltip = unclear != null ? "Review first stays on: " + unclear
                : Staging.ReviewModeFromSetting ? "Review first is switched on in the extension settings of Claude Desktop."
                : "Review first: Claude's changes do not go into TIA Portal directly; they wait under 'Pending changes' until you apply them.";
            reviewButton.Invalidate();
        }

        void RefreshPending(bool force)
        {
            List<Staging.Item> items;
            try { items = Staging.Listed(projectRoot?.Name, projectRoot?.Path); }        // the same rule as tia_pending_changes
            catch { return; }
            var visible = items;
            var print = string.Join(";", visible.Select(i => i.Id + i.Status + i.SaveState)) + "|" + Staging.ReviewMode;
            if (!force && print == pendingFingerprint) return;
            var newOnes = visible.Where(i => i.Status == Staging.States.Pending && !pendingItems.Any(o => o.Id == i.Id)).ToList();
            pendingFingerprint = print;
            pendingItems = visible;
            UpdateReviewButton();

            pendingList.BeginUpdate();
            pendingList.Items.Clear();
            foreach (var i in visible)                                                      // the waiting ones first
            {
                var row = new ListViewItem(new[]
                {
                    i.Time.ToString("HH:mm:ss"), PendingBanner.KindText(i), i.Summary ?? string.Join(", ", i.Targets), i.Plc ?? "",
                    StatusText(i),
                }) { Tag = i };
                row.ForeColor = i.Status == Staging.States.Failed ? Color.FromArgb(196, 43, 28)
                    : i.Status == Staging.States.Pending ? PendingBanner.PendingColor(Theme.Current) : Color.FromArgb(90, 90, 90);
                pendingList.Items.Add(row);
            }
            pendingList.EndUpdate();
            var count = visible.Count(i => i.Status == Staging.States.Pending);
            pendingPage.Text = count == 0 ? "Pending changes" : "Pending changes (" + count + ")";
            pendingInfo.Text = Switches.ReadOnly ? (count == 0 ? "Read-only: Claude only reads, so nothing waits here." : "Read-only: these changes are shown, not applied. Double-click compares one with TIA Portal.")
                : count == 0
                ? (Staging.ReviewMode ? "Nothing waiting. Claude's next changes will appear here." : "Switch on 'Review first' in the header to check Claude's changes before they go into TIA Portal.")
                : "Double-click: compare with TIA Portal. Apply carries it out (with a backup).";
            containsChange.Clear();
            tree.Invalidate();
            bottomTabs.Invalidate(true);
            ShowWaitingPorts();
            if (newOnes.Count > 0)
            {
                bottomTabs.Selected = pendingPage;
                if (newOnes.Any(n => !n.ByPerson)) SetStatus("Claude proposes " + newOnes.Count + (newOnes.Count == 1 ? " change" : " changes") + " for review: " + string.Join(", ", newOnes.SelectMany(n => n.Targets).Take(4)));
            }
        }

        void ReloadTabsOf(Staging.Item item)
        {
            foreach (var page in documents.Pages.ToList())
                if (page.Tag is TreeItem t && t.Plc == item.Plc && item.Targets.Contains(t.Name)) OpenItem(t);
            if (item.Kind == Staging.Kinds.Port && OpenPortsView is PortsView ports)
                ports.ReadAgain(PortSettings.StationsOf(PortSettings.Plan.Read(Staging.Payload(item))));
        }

        PortsView OpenPortsView => documents.Pages.FirstOrDefault(p => p.Name == PortsKey)?.Controls.OfType<PortsView>().FirstOrDefault();

        /// <summary>The Ports tab marks what waits for review, until it is applied or discarded.</summary>
        void ShowWaitingPorts()
        {
            if (!(OpenPortsView is PortsView ports)) return;
            var waiting = new List<PortWaiting>();
            foreach (var i in pendingItems.Where(i => i.Kind == Staging.Kinds.Port && (i.Status == Staging.States.Pending || i.Status == Staging.States.Failed)))
                try
                {
                    var plan = PortSettings.Plan.Read(Staging.Payload(i));
                    waiting.Add(new PortWaiting { Id = i.Id, Station = plan.Station, Port = plan.Port, Setting = plan.Setting, Value = plan.Value });
                }
                catch (Exception e) { Log.Warn("Ports tab: the waiting change " + i.Id + " could not be read: " + e.Message); }
            ports.ShowWaiting(waiting);
        }

        Staging.Item SelectedPending() => pendingList.SelectedItems.Count > 0 ? pendingList.SelectedItems[0].Tag as Staging.Item : null;

        void PreviewPending(Staging.Item item)
        {
            if (item == null) return;
            if (!connected) { SetStatus("Connect to TIA Portal to compare the change with the project."); return; }
            ShowStatus("Preparing the review of " + string.Join(", ", item.Targets) + "...");
            worker.Run(s => PendingPreview.Build(s, item), preview =>
            {
                var key = "pending|" + item.Id;
                var page = documents.Pages.FirstOrDefault(p => p.Name == key) ?? documents.Add(new DocPage("Review: " + string.Join(", ", item.Targets)) { Name = key, ToolTipText = item.Summary });
                documents.Selected = page;
                var wrapper = new Panel { Dock = DockStyle.Fill };
                var view = preview.CreateView();
                view.Dock = DockStyle.Fill;
                wrapper.Controls.Add(view);
                if (item.Status == Staging.States.Pending || item.Status == Staging.States.Failed)
                {
                    var banner = new PendingBanner(item) { Dock = DockStyle.Top };
                    banner.ApplyRequested += () => ApplyPending(item);
                    banner.DiscardRequested += () => DiscardPending(item);
                    wrapper.Controls.Add(banner);
                }
                SetContent(page, wrapper);
                SetPageStatus(page, "Review " + string.Join(", ", item.Targets) + ": left what is in TIA Portal now, right the proposal.");
            }, e => Fail("Could not prepare the review", e), "preparing a review");
        }

        void ClosePendingTab(Staging.Item item)
        {
            var page = documents.Pages.FirstOrDefault(p => p.Name == "pending|" + item.Id);
            if (page != null) CloseTab(page);
        }

        void ApplyPending(Staging.Item item)
        {
            if (item == null) return;
            if (Switches.ReadOnly) { SetStatus(ReadOnlyText); return; }   // said once, before anything is tried
            if (!connected) { SetStatus("Connect to TIA Portal first."); return; }
            if (item.Status == Staging.States.Failed) item.Status = Staging.States.Pending;   // try again
            SetStatus("Applying " + string.Join(", ", item.Targets) + " to TIA Portal...");
            worker.Run(s => Staging.Apply(s, item), result =>
            {
                ClosePendingTab(item);
                RefreshPending(true);
                changes.Poll(true);
                ReloadTabsOf(item);
                SetStatus("Applied to TIA Portal: " + item.Summary + ". Compile the PLC to check it.");
            }, e =>
            {
                RefreshPending(true);
                Fail("Could not apply " + string.Join(", ", item.Targets), e, Staging.Failure(e));
            });
        }

        /// <summary>The Status column: why a change waits again, and whether an applied one is saved.</summary>
        internal static string StatusText(Staging.Item i) =>
            (i.Status == Staging.States.Pending ? "waiting for review" : i.Status) +
            (i.SaveState == null ? "" : i.SaveState == Staging.NotSaved ? ", not saved in TIA Portal yet" : ", " + i.SaveState) +
            (string.IsNullOrEmpty(i.Result) ? "" : ": " + Tia.FailureWords.ForPeople(i.Result));

        void ApplyAllPending()        {
            if (Switches.ReadOnly) { SetStatus(ReadOnlyText); return; }   // not once per change
            var items = Staging.InApplyOrder(pendingItems.Where(i => i.Status == Staging.States.Pending));   // a new FB before the network calling it
            if (items.Count == 0 || !connected) return;
            if (MessageBox.Show(this, Staging.ApplyAllQuestion(items), Text, MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            SetStatus("Applying " + items.Count + " changes...");
            worker.Run(s => Staging.ApplyAll(s, items), failed =>
            {
                foreach (var i in items) ClosePendingTab(i);
                RefreshPending(true);
                changes.Poll(true);
                if (failed.Count == 0) SetStatus("Applied " + items.Count + " changes to TIA Portal. Compile the PLC to check them.");
                else ShowInfo("Not applied: " + string.Join("; ", failed));
            }, e => Fail("Could not apply the changes", e), "applying the changes");
        }

        void DiscardPending(Staging.Item item)
        {
            if (item == null) return;
            try { Staging.Discard(item); }
            catch (UserError e) { RefreshPending(true); SetStatus(e.Message); return; }
            ClosePendingTab(item);
            RefreshPending(true);
            ReloadTabsOf(item);
            SetStatus("Discarded: " + item.Summary + ". TIA Portal was not changed.");
        }

        void OpenCompare(TreeItem item, BlockChange change, ProjectTree.OpenedItem opened)
        {
            if (opened.After == null) { SetStatus(opened.CompareError ?? "Nothing to compare."); return; }
            var key = "compare|" + item.Plc + "|" + item.Name;
            var page = documents.Pages.FirstOrDefault(p => p.Name == key) ?? documents.Add(new DocPage("Compare: " + TitleOf(item)) { Name = key, ToolTipText = "Before and now: " + item.Plc + " / " + item.Name });
            documents.Selected = page;
            SetContent(page, new CompareView(opened.Before, opened.After, opened.BeforeLabel, "now in TIA Portal"));
            SetPageStatus(page, "Compare " + item.Name + ": " + opened.Diff?.Summary);
        }

        BlockDocumentView BlockView(BlockDocument block)
        {
            var view = new BlockDocumentView(block) { Dock = DockStyle.Fill };
            view.FindReferencesRequested += operand => FindReferences(operand, contains: false);
            return view;
        }

        void OpenXmlFiles()
        {
            using (var dialog = new OpenFileDialog { Title = "Open an exported block or a backup", Filter = "Exported block (*.xml)|*.xml|All files (*.*)|*.*", Multiselect = true })
            {
                var start = SetupSettings.Existing(SetupSettings.Load().LastBlockFolder) ?? Backups.SearchRoots().FirstOrDefault();
                if (start != null) dialog.InitialDirectory = start;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                SetupSettings.RememberFolder(Path.GetDirectoryName(dialog.FileName), export: false);
                foreach (var f in dialog.FileNames) OpenXmlFile(f);
            }
        }

        /// <summary>network, line: where to go in the block, 0 for its start.</summary>
        void OpenXmlFile(string path, int network = 0, int line = 0)
        {
            var page = documents.Add(new DocPage(Path.GetFileNameWithoutExtension(path)) { Name = "file|" + path, File = path, ToolTipText = path });
            try
            {
                var ext = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
                if (ext == "scl" || ext == "db" || ext == "udt" || ext == "awl")
                {
                    // a backup saved as source (the block could not be exported as XML), or an SCL file of an export
                    var source = SourceView.Create(File.ReadAllText(Offline.OfflineExport.Io(path)));
                    SetContent(page, WithCompareBar(source, path));
                    if (line > 0) BeginInvoke((Action)(() => ApplyFocus(source, new Usage { Line = line, Operand = "" })));
                    return;
                }
                var tags = ext == "xml" ? Offline.OfflineCompare.TagRows(path) : null;
                if (tags != null) { SetContent(page, WithCompareBar(TagGrid(tags), path)); return; }      // a tag table has no networks to draw
                var block = SimaticMl.Parse(File.ReadAllText(Offline.OfflineExport.Io(path)), Offline.OfflineExport.LanguageFor(path));
                page.Text = block.Name ?? page.Text;
                var view = BlockView(block);
                SetContent(page, WithCompareBar(view, path));
                if (network > 0) BeginInvoke((Action)(() => { if (!view.IsDisposed) view.ShowNetwork(network, null); }));
            }
            catch (Exception e) { ShowMessage(page, "Could not read " + path + ": " + Offline.PlainWords.Why(e)); }
        }

        /// <summary>
        /// A file opened with Open XML, with "Compare with another file…" above it: the same block from two exports (offline
        /// mode) side by side, in the compare view of "Compare with before" (reviewer, 2026-12-17). The other file is asked
        /// for in its own dialog, as two exports are two folders.
        /// </summary>
        Control WithCompareBar(Control view, string path)
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            var bar = new Bar { Dock = DockStyle.Top, Height = 40, Padding = new Padding(10, 0, 8, 0) };
            var button = new FlatButton("Compare with another file…", "link", (s, e) => CompareFiles(path),
                "Pick the same block in another export (or a backup) and see both side by side, changes marked") { Margin = new Padding(0, 6, 6, 0) };
            bar.Controls.Add(button);
            view.Dock = DockStyle.Fill;
            panel.Controls.Add(view);
            panel.Controls.Add(bar);
            return panel;
        }

        /// <summary>An export folder at a glance (reviewer, 2026-12-18): tree and findings, read in the background; a double-click opens the object.</summary>
        void OpenExportFolder()
        {
            string folder;
            using (var dialog = new FolderBrowserDialog { Description = "Open an export folder (the one TIA Portal exported into)", ShowNewFolderButton = false, SelectedPath = SetupSettings.Existing(SetupSettings.Load().LastExportFolder) ?? "" })
                if (dialog.ShowDialog(this) == DialogResult.OK) folder = dialog.SelectedPath; else return;
            SetupSettings.RememberFolder(folder, export: true);
            var key = "export|" + folder;
            var page = documents.Pages.FirstOrDefault(p => p.Name == key) ?? documents.Add(new DocPage("Export: " + Path.GetFileName(folder)) { Name = key, ToolTipText = folder });
            documents.Selected = page;
            ShowMessage(page, "Reading " + folder + " …");
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    Offline.OfflineExports.Open(folder);                    // read again: the folder may have changed since
                    var export = Offline.OfflineExports.FindOrOpen(folder);
                    var rows = Offline.OfflineGlance.Rows(export);
                    BeginInvoke((Action)(() =>
                    {
                        SetContent(page, new ExportView(export, rows, icons, (item, network, line) => OpenXmlFile(item.FullPath, network, line)));
                        SetStatus("Opened the export " + export.Name + ": " + export.Items.Count + " objects");
                    }));
                }
                catch (Exception e) { BeginInvoke((Action)(() => ShowMessage(page, "Could not open the export: " + Offline.PlainWords.Why(e)))); }
            });
        }

        /// <summary>
        /// Compare two export folders (reviewer, 2026-12-17): pick two folders, see the objects changed, only comments or titles,
        /// only on one side (as offline_compare lists them), and double-click one to open both files side by side. Read only.
        /// The same folder twice compares its two PLCs (mirror lines).
        /// </summary>
        void CompareExportFolders()
        {
            string Pick(string title, string start)
            {
                using (var dialog = new FolderBrowserDialog { Description = title, ShowNewFolderButton = false })
                {
                    if (start != null) dialog.SelectedPath = start;
                    return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
                }
            }
            var left = Pick("Compare two export folders: first the older export.", SetupSettings.Existing(SetupSettings.Load().LastExportFolder));
            if (left == null) return;
            var right = Pick("Now the newer export. (To compare two PLCs of one export, pick the same folder again.)", left);
            if (right == null) return;
            SetupSettings.RememberFolder(right, export: true);
            var key = "exportcompare|" + left + "|" + right;
            var page = documents.Pages.FirstOrDefault(p => p.Name == key)
                       ?? documents.Add(new DocPage("Compare: " + Path.GetFileName(left) + " / " + Path.GetFileName(right)) { Name = key, ToolTipText = left + "\n" + right });
            documents.Selected = page;
            ShowMessage(page, "Comparing " + left + " with " + right + " …");
            System.Threading.Tasks.Task.Run(() =>
            {
                var rows = new List<Offline.OfflineCompare.Row>();
                try
                {
                    var (first, second) = (left, string.Equals(left, right, StringComparison.OrdinalIgnoreCase) ? null : right);
                    var answer = Offline.OfflineReport.OldestFirst(ref first, ref second, rows);
                    BeginInvoke((Action)(() => ShowExportCompare(page, answer, rows, first, second)));
                }
                catch (Exception e) { BeginInvoke((Action)(() => ShowMessage(page, "Could not compare: " + Offline.PlainWords.Why(e)))); }
            });
        }

        void ShowExportCompare(DocPage page, Dictionary<string, object> answer, List<Offline.OfflineCompare.Row> rows, string left, string right)
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            // the words of the ticket table: one short line on the safety program, all of it only when something is to say (the owner, 2026-12-23)
            var program = answer.TryGetValue("safety_program", out var said) ? (string)said : null;
            var (safety, full, _) = program == null ? ("no safety block in the exports", false, 0) : Offline.OfflineReport.SafetyLine(program);
            var incomplete = answer.TryGetValue("incomplete", out var lost) ? Offline.OfflineIncomplete.ForPeople((string)lost) : null;
            var dated = Offline.OfflineReport.Older((string)answer["left"], left, (string)answer["right"], right) < 0;      // OldestFirst: never the other way round
            string Side(int side) => side < 0 ? (dated ? "Before" : "Left") : dated ? "After" : "Right";
            string State(string state) => !dated ? state : state == "only left" ? "removed" : state == "only right" ? "added" : state;
            var head = new Label
            {
                Dock = DockStyle.Top, Padding = new Padding(12, 8, 12, 4), Font = Theme.Font(9f), UseMnemonic = false,
                Text = (incomplete == null ? "" : incomplete + "\n") + (full ? "Safety program: " + safety + ".\n" : "") +
                       Offline.OfflineReport.Heading((string)answer["left"], left, (string)answer["right"], right ?? left).Replace("\\", "") + "\n" + (full ? "" : "Safety program: " + safety + ".\n") +
                       answer["changed"] + " changed, " + answer["only_left"] + (dated ? " removed, " : " only left, ") + answer["only_right"] + (dated ? " added, " : " only right, ") +
                       answer["texts_only"] + " only in comments or titles, " + answer["same"] + " the same. Double-click one to see it side by side. Read only.",
            };
            var more = new Label
            {
                Dock = DockStyle.Top, Padding = new Padding(12, 0, 12, 6), Font = Theme.Font(9f), UseMnemonic = false, Visible = false, ForeColor = Color.FromArgb(90, 90, 90),
                Text = left + (right == null ? "" : "\n" + right) + (program == null ? "" : "\nSafety program: " + program + "."),
            };
            void Fit(Label label)
            {
                if (label.Width > 60) label.Height = TextRenderer.MeasureText(label.Text, label.Font, new Size(label.Width - label.Padding.Horizontal, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + label.Padding.Vertical + 4;
            }
            foreach (var label in new[] { head, more }) { label.SizeChanged += (s, e) => Fit(label); label.VisibleChanged += (s, e) => Fit(label); }
            var bar = new Bar { Dock = DockStyle.Top, Height = 36, Padding = new Padding(10, 0, 8, 0) };
            FlatButton details = null;
            details = new FlatButton("What was compared", "chevron-right", (s, e) =>
            {
                more.Visible = !more.Visible;
                details.Text = more.Visible ? "Less" : "What was compared";
            }, "The two folders, and what the line on the safety program covers and what not") { Margin = new Padding(0, 4, 6, 0) };
            var barButtons = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            barButtons.Controls.Add(details);
            bar.Controls.Add(barButtons);
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, BorderStyle = BorderStyle.None };
            list.Columns.Add("", 100);
            list.Columns.Add("Type", 110);
            list.Columns.Add("Folder", 220);
            list.Columns.Add("Name", 240);
            list.Columns.Add("What differs", 600);
            foreach (var r in Offline.OfflineCompare.InOrder(rows))
                list.Items.Add(new ListViewItem(new[] { State(r.State), r.Type, r.Folder, r.Name + (r.Safety ? " (safety)" : ""), r.Shown }) { Tag = r });
            list.DoubleClick += (s, e) => OpenRow();
            void OpenRow()
            {
                if (!(list.SelectedItems.Count == 1 && list.SelectedItems[0].Tag is Offline.OfflineCompare.Row row)) return;
                if (row.Left != null && row.Right != null && !row.Left.IsLibraryLink) ShowFileCompare(row.Left.FullPath, row.Right.FullPath, Side(-1), Side(1));
                else if ((row.Left ?? row.Right).FullPath is string file && File.Exists(file)) OpenXmlFile(file);
            }
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.Handled = true; OpenRow(); } };
            panel.Controls.Add(list);
            panel.Controls.Add(more);
            panel.Controls.Add(bar);
            panel.Controls.Add(head);
            SetContent(page, panel);
            SetPageStatus(page, "Compared " + answer["left"] + " with " + answer["right"] + ": " + rows.Count + " objects differ");
        }

        void CompareFiles(string path)
        {
            string other;
            using (var dialog = new OpenFileDialog { Title = "Compare " + Path.GetFileName(path) + " with…", Filter = "Exported block (*.xml;*.scl)|*.xml;*.scl|All files (*.*)|*.*" })
            {
                dialog.InitialDirectory = Path.GetDirectoryName(path);
                dialog.FileName = Path.GetFileName(path);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                other = dialog.FileName;
            }
            ShowFileCompare(path, other, "This file", "Other file");
        }

        void ShowFileCompare(string path, string other, string leftLabel, string rightLabel)
        {
            var key = "filecompare|" + path + "|" + other;
            var page = documents.Pages.FirstOrDefault(p => p.Name == key)
                       ?? documents.Add(new DocPage("Compare: " + Path.GetFileNameWithoutExtension(path)) { Name = key, ToolTipText = path + "\n" + other });
            documents.Selected = page;
            try
            {
                var xml = Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(other).Equals(".xml", StringComparison.OrdinalIgnoreCase);
                var (leftTags, rightTags) = xml ? (Offline.OfflineCompare.TagText(path), Offline.OfflineCompare.TagText(other)) : (null, null);
                if (leftTags != null && rightTags != null)
                {
                    // the tags, not "no differences" of a block without networks (seen on a real export, 2026-12-19)
                    SetContent(page, new CompareView(Path.GetFileNameWithoutExtension(path), leftTags, rightTags, path, other, leftLabel, rightLabel));
                    SetPageStatus(page, "Compare " + Path.GetFileNameWithoutExtension(path) + ": " + CompareView.LineSummary(BlockDiff.Lines(leftTags, rightTags)));
                }
                else if (xml)
                {
                    var before = SimaticMl.Parse(File.ReadAllText(Offline.OfflineExport.Io(path)), Offline.OfflineExport.LanguageFor(path));
                    var after = SimaticMl.Parse(File.ReadAllText(Offline.OfflineExport.Io(other)), Offline.OfflineExport.LanguageFor(other));
                    SetContent(page, new CompareView(before, after, path, other, leftLabel, rightLabel));
                    SetPageStatus(page, "Compare " + (before.Name ?? Path.GetFileName(path)) + ": " + BlockDiff.Compare(before, after).Summary);
                }
                else
                {
                    SetContent(page, new CompareView(Path.GetFileName(path), File.ReadAllText(Offline.OfflineExport.Io(path)), File.ReadAllText(Offline.OfflineExport.Io(other)), path, other, leftLabel, rightLabel));
                    SetPageStatus(page, "Compare " + Path.GetFileName(path) + " with " + other);
                }
            }
            catch (Exception e) { ShowMessage(page, "Could not compare " + path + " with " + other + ": " + Offline.PlainWords.Why(e)); }
        }

        Control TagGrid(List<Dictionary<string, object>> tags)
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BackgroundColor = Color.White, BorderStyle = BorderStyle.None,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            };
            grid.Columns.Add("name", "Name");
            grid.Columns.Add("type", "Data type");
            grid.Columns.Add("address", "Address");
            grid.Columns.Add("comment", "Comment");
            grid.Columns[3].FillWeight = 200;
            foreach (var t in tags)
                grid.Rows.Add(Get(t, "name"), Get(t, "data_type"), Get(t, "address"), Get(t, "comment"));
            grid.CellMouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right || e.RowIndex < 0) return;
                grid.ClearSelection();
                grid.Rows[e.RowIndex].Selected = true;
                var name = grid.Rows[e.RowIndex].Cells[0].Value?.ToString();
                var address = grid.Rows[e.RowIndex].Cells[2].Value?.ToString();
                var menu = new ContextMenuStrip();
                menu.Items.Add("Cross-references:  \"" + name + "\"", null, (a, b) => FindReferences("\"" + name + "\"", contains: false));
                if (!string.IsNullOrEmpty(address)) menu.Items.Add("Cross-references:  " + address, null, (a, b) => FindReferences(address, contains: false));
                menu.Show(Cursor.Position);
            };
            grid.CellDoubleClick += (s, e) => { if (e.RowIndex >= 0) FindReferences("\"" + grid.Rows[e.RowIndex].Cells[0].Value + "\"", contains: false); };
            return grid;
        }

        static string Get(Dictionary<string, object> d, string key) => d.TryGetValue(key, out var v) ? v?.ToString() : "";

        static void SetContent(DocPage page, Control content)
        {
            foreach (Control c in page.Controls.Cast<Control>().ToList()) { page.Controls.Remove(c); c.Dispose(); }
            content.Dock = DockStyle.Fill;
            Theme.ScaleToScreen(content);
            page.Controls.Add(content);
            Theme.Apply(content);
        }

        static void ShowMessage(DocPage page, string text) =>
            SetContent(page, new Label { Text = text, UseMnemonic = false, Padding = new Padding(24), ForeColor = Color.FromArgb(90, 90, 90), Font = Theme.Font(9.5f) });

        const string PortsKey = "ports";

        void OpenPorts(bool again = false, bool select = true)
        {
            if (!connected || projectRoot == null) return;
            var project = projectRoot;
            var page = documents.Pages.FirstOrDefault(p => p.Name == PortsKey);
            if (page != null && select) documents.Selected = page;
            if (page != null && !again && Equals(page.Tag, project.Path)) return;
            if (page == null) page = documents.Add(new DocPage("Ports") { Name = PortsKey });
            page.Tag = project.Path;
            page.ToolTipText = "The PROFINET ports of " + project.Name;
            ShowMessage(page, "Reading the devices of the project...");
            worker.Run(s => PortPictures.Stations(s), stations =>
            {
                if (page.IsDisposed || !Equals(page.Tag, project.Path)) return;
                SetContent(page, new PortsView(project.Name, stations.Select(x => x.name).ToList(), (index, done, failed) =>
                    worker.Run(s => PortPictures.Read(stations[index].device), done, e => failed("This device could not be read: " + Offline.PlainWords.Said(e)), PortsView.Doing),
                    () => OpenPorts(again: true), Switches.ReadOnly ? (Action<string, string, string, string>)null : ProposePort,
                    id => PreviewPending(pendingItems.FirstOrDefault(i => i.Id == id)), (index, ioLink, from) => ListSignals(project.Path, stations[index].name, stations[index].device, index, ioLink, from),
                    (index, done, failed) => worker.Run(s => PortSignals.OfSockets(s, stations[index].device), done, e => failed("The tags could not be read: " + Offline.PlainWords.Said(e)), "reading the tags of " + stations[index].name), WriteIoList,
                    (done, failed) => worker.Run(s => NetworkReading.Read(s.Project, stations), done, e => failed(Offline.PlainWords.Said(e)), "reading the network")));
                ShowWaitingPorts();
                if (wantedDevice != null) PickDevice(wantedDevice);
                wantedDevice = null;
            }, e => { if (!page.IsDisposed) ShowMessage(page, "Could not read the devices: " + Offline.PlainWords.Said(e)); }, PortsView.Doing);
        }

        /// <summary>The I/O list as a file for Excel (item 53): of a whole PLC, or of the device chosen in the Ports tab. What to write is asked first, then where.</summary>
        void WriteIoList(string device, Control button)
        {
            if (!connected || projectRoot == null) return;
            var plcs = Flatten(projectRoot).Where(i => i.Kind == TreeKind.Plc).Select(i => i.Plc).Where(p => p != null).Distinct().ToList();
            if (plcs.Count == 0) { SetStatus("This project has no PLC, so there is no I/O list."); return; }
            var menu = new ContextMenuStrip();
            foreach (var plc in plcs) menu.Items.Add(("All of " + plc + "...").Replace("&", "&&"), null, (s, e) => SaveIoList(plc, null));
            if (device != null) foreach (var plc in plcs) menu.Items.Add(("Only " + device + (plcs.Count > 1 ? ", addresses of " + plc : "") + "...").Replace("&", "&&"), null, (s, e) => SaveIoList(plc, device));
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(button, new Point(0, button.Height));
        }

        void SaveIoList(string plc, string device)
        {
            string file;
            using (var dialog = new SaveFileDialog { Title = "Write the I/O list", Filter = "CSV file for Excel (*.csv)|*.csv", DefaultExt = "csv", AddExtension = true, OverwritePrompt = true, FileName = Viewer.IoList.FileName(plc, device) })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                file = dialog.FileName;
            }
            if (!connected) { SetStatus("Connect to TIA Portal first."); return; }
            ShowStatus("Writing the I/O list. The first time this reads every block...");
            void Progress(string text) { try { BeginInvoke(new Action(() => ShowStatus(text))); } catch { /* closed */ } }
            worker.Run(s => PortSignals.WriteList(s, s.ResolvePlc(plc), device, file, true, Progress),
                r => SetStatus("I/O list written: " + r.file + " (" + r.list.Said + ")" + (r.notRead.Count > 0 ? ". Not read: " + string.Join("; ", r.notRead.Take(3)) + (r.notRead.Count > 3 ? " and " + (r.notRead.Count - 3) + " more" : "") : "")),
                e => Fail("The I/O list was not written", e), "writing the I/O list of " + plc);
        }

        readonly List<SignalsWindow> signalWindows = new List<SignalsWindow>();

        /// <summary>The window with the tags behind a port (item 44); pressed again, the one that is open comes to the front.</summary>
        void ListSignals(string project, string name, object device, int index, string ioLink, string from)
        {
            var key = from + "|" + name + "|" + ioLink;
            if (signalWindows.FirstOrDefault(w => w.Name == key) is SignalsWindow open) { open.Activate(); return; }
            var window = new SignalsWindow(ioLink == null ? name : from, ioLink == null ? "On " + from : SignalsWindow.KindOf(ioLink), w =>
            {
                void Progress(string text) { try { BeginInvoke(new Action(() => w.Progress(text))); } catch { /* closed */ } }
                worker.Run(s => PortSignals.Read(s, device, ioLink), found =>
                {
                    if (w.IsDisposed) return;
                    w.Show(found);
                    if (found.Plcs.Count > 0) worker.Run(s => PortSignals.Where(s, found, Progress), w.Show, e => w.Failed(Offline.PlainWords.Said(e)), "reading the blocks to find uses");
                }, e => w.Failed("The addresses could not be read: " + Offline.PlainWords.Said(e)), "reading the addresses and tags of " + name);
            }, use =>
            {
                if (!connected || projectRoot == null || !Equals(projectRoot.Path, project)) return "The project is not open any more";
                return OpenAt(use) ? null : use.Block + " is not in the project tree any more. Press Refresh in the main window";
            }, () => { if (OpenPortsView is PortsView ports) { documents.Selected = documents.Pages.First(p => p.Name == PortsKey); ports.Pick(index, null); } }) { Name = key, StartPosition = FormStartPosition.Manual };
            var screen = Screen.FromControl(this).WorkingArea;      // at the lower right of the main window: the drawing stays in view
            window.Size = new Size(Math.Min(window.Width, screen.Width), Math.Min(window.Height, screen.Height));
            window.Location = new Point(Math.Max(screen.Left, Math.Min(Right, screen.Right) - window.Width - Theme.Px(16)), Math.Max(screen.Top, Math.Min(Bottom, screen.Bottom) - window.Height - Theme.Px(16)));
            signalWindows.Add(window);
            window.Tag = project;
            window.FormClosed += (s, e) => signalWindows.Remove(window);
            window.Show(this);
        }

        readonly List<AddressWindow> addressWindows = new List<AddressWindow>();
        string wantedDevice;

        /// <summary>Tags, program and hardware of a PLC against each other (item 46), in a window of its own.</summary>
        void CheckAddresses(string plc)
        {
            if (!connected || projectRoot == null || plc == null) return;
            var project = projectRoot.Path;
            if (addressWindows.FirstOrDefault(w => w.Name == plc) is AddressWindow open) { open.Activate(); return; }
            string Gone() => !connected || projectRoot == null || !Equals(projectRoot.Path, project) ? "The project is not open any more" : null;
            var window = new AddressWindow(plc, w =>
            {
                void Progress(string text) { try { BeginInvoke(new Action(() => w.Progress(text))); } catch { /* closed */ } }
                worker.Run(s => PortSignals.Check(s, s.ResolvePlc(plc), Progress), r => w.Show(r.check, r.notRead), e => w.Failed("The tags and devices could not be compared: " + Offline.PlainWords.Said(e)), "comparing the tags and devices of " + plc);
            }, use => Gone() ?? (OpenAt(use) ? null : use.Block + " is not in the project tree any more. Press Refresh in the main window"),
            table =>
            {
                if (Gone() is string gone) return gone;
                var item = Flatten(projectRoot).FirstOrDefault(i => i.Kind == TreeKind.TagTable && i.Name == table && i.Plc == plc);
                if (item == null) return table + " is not in the project tree any more. Press Refresh in the main window";
                OpenItem(item);
                return null;
            },
            device =>
            {
                if (Gone() is string gone) return gone;
                if (OpenPortsView == null) { wantedDevice = device; OpenPorts(); return null; }
                documents.Selected = documents.Pages.First(p => p.Name == PortsKey);
                return PickDevice(device) ? null : device + " is not in the Ports tab. Press Read again there";
            }) { Name = plc, Tag = project, StartPosition = FormStartPosition.CenterParent };
            addressWindows.Add(window);
            window.FormClosed += (s, e) => addressWindows.Remove(window);
            window.Show(this);
        }

        bool PickDevice(string name) => OpenPortsView is PortsView ports && ports.Pick(name);

        /// <summary>A change chosen in the Ports tab: checked as Claude's are, then opened for review; Apply there writes it.</summary>
        void ProposePort(string station, string port, string setting, string value)
        {
            if (Switches.ReadOnly) { SetStatus(ReadOnlyText); return; }
            if (!connected) { SetStatus("Connect to TIA Portal first."); return; }
            ShowStatus("Checking the change of " + station + "...");
            worker.Run(s => PortSettings.Propose(s, station, port, setting, value), item => { RefreshPending(true); PreviewPending(item); }, e => Fail("The port cannot be changed like this", e), "checking a change of a port");
        }

        void CloseTab(DocPage page)
        {
            documents.Remove(page);
            pendingFocus.Remove(page);
            page.Dispose();
            if (documents.Count == 0) ShowWelcome();
        }

        void ShowWelcome()
        {
            if (documents.Count > 0) return;
            var page = documents.Add(new DocPage("Start") { Name = "welcome" });
            SetContent(page, new WelcomeView());
        }

        // ==================================================================== cross-references

        void FindReferences(string query, bool contains)
        {
            query = (query ?? "").Trim();
            bottomTabs.Selected = xrefPage;
            xrefQuery.Text = query;
            xrefContains.Checked = contains;
            if (query.Length == 0) { xrefStatus.Text = "Type an operand, e.g. \"DI_Start\", \"Motor_DB\".Speed, #Fault or %Q4.0"; return; }
            if (!connected || projectRoot == null) { xrefStatus.Text = "Connect to TIA Portal first."; return; }
            if (xrefBusy) { xrefPending = (query, contains); return; }              // run the latest click when the current search ends
            if (xrefShown == (query, contains) && xrefList.Items.Count > 0) return;  // same search again: results are already there
            xrefBusy = true;
            xrefShown = null;
            xrefList.Items.Clear();
            xrefStatus.Text = "Searching...";
            void Progress(string text)
            {
                try { BeginInvoke(new Action(() => xrefStatus.Text = text + "   (first search reads every block; later ones are quick)")); } catch { /* closed */ }
            }
            worker.Run(s =>
            {
                var found = new List<Usage>();
                var failed = new List<string>();
                var addresses = new List<string>();
                var blocks = 0;
                foreach (var plc in s.Plcs)
                {
                    var r = XrefIndex.Update(s, plc, Progress);
                    blocks += r.Index.Blocks.Count;
                    failed.AddRange(r.Failed);
                    var uses = TagAddress.Search(r.Usages, query, contains, r.Tags, out var address);
                    if (address != null) addresses.Add((s.Plcs.Count > 1 ? plc.Label + ": " : "") + address.Text());
                    foreach (var u in uses) { u.Plc = plc.Label; found.Add(u); }
                }
                return (found, failed, blocks, plcs: s.Plcs.Count, address: string.Join(" ", addresses));
            }, result =>
            {
                xrefBusy = false;
                xrefList.BeginUpdate();
                foreach (var u in result.found.Take(2000))
                {
                    var item = new ListViewItem(new[]
                    {
                        u.Operand, AccessText(u.Access), ProjectTree.NameWithPlc(u.Block, u.Plc, result.plcs), u.Where + (string.IsNullOrEmpty(u.NetworkTitle) || u.Place != null ? "" : "  " + u.NetworkTitle), u.Context,
                    }) { Tag = u };
                    if (u.Access == "W" || u.Access == "RW") item.ForeColor = ErrorColor;
                    xrefList.Items.Add(item);
                }
                xrefList.EndUpdate();
                var writes = result.found.Count(u => u.Access == "W" || u.Access == "RW");
                xrefStatus.Text = result.found.Count + " uses (" + writes + " written) in " + result.found.Select(u => (u.Plc, u.Block)).Distinct().Count() + " blocks · "
                                  + result.blocks + " blocks searched" + (result.failed.Count > 0 ? " · " + result.failed.Count + " could not be read (compile the PLC)" : "")
                                  + " · double-click to open" + (result.address.Length > 0 ? " · " + result.address : "");
                xrefShown = (query, contains);
                RunPendingSearch();
            }, e => { xrefBusy = false; xrefStatus.Text = "Search failed: " + Offline.PlainWords.Said(e); RunPendingSearch(); }, "reading the blocks to find uses");
        }

        void RunPendingSearch()
        {
            if (xrefPending == null) return;
            var next = xrefPending.Value;
            xrefPending = null;
            FindReferences(next.query, next.contains);
        }

        internal static string AccessText(string access) =>
            access == "R" ? "Read" : access == "W" ? "Write" : access == "RW" ? "Read/Write" : access == "Call" ? "Call" : access == "Param" ? "Parameter" : access;

        bool OpenAt(Usage usage)
        {
            var item = projectRoot == null ? null : Flatten(projectRoot).FirstOrDefault(i => i.Kind == TreeKind.Block && i.Name == usage.Block && (usage.Plc == null || i.Plc == usage.Plc));
            if (item == null) { xrefStatus.Text = usage.Block + " is not in the project tree any more. Press Refresh."; return false; }
            OpenItem(item, usage);
            return true;
        }

        // ==================================================================== compile

        void Compile(string plc)
        {
            if (Switches.ReadOnly) { SetStatus(NoCompileText); return; }   // it would mark the project as changed (reviewer, 2026-12-29)
            if (!connected || plc == null) return;
            compileList.Items.Clear();
            bottomTabs.Selected = compilePage;
            compileSummary.Text = "Compiling " + plc + "...";
            compileSummary.ForeColor = Accent;
            worker.Run(s => PlcOps.Compile(s.ResolvePlc(plc), null, includeInfo: false), result =>
            {
                var errors = Convert.ToInt32(result["errors"] ?? 0);
                var warnings = Convert.ToInt32(result["warnings"] ?? 0);
                compileSummary.Text = "Compile results · " + plc + " · " + result["state"] + " · " + errors + " errors, " + warnings + " warnings";
                compileSummary.ForeColor = errors > 0 ? ErrorColor : warnings > 0 ? WarnColor : SuccessColor;
                foreach (var m in (IEnumerable<Dictionary<string, object>>)result["messages"])
                {
                    var state = Get(m, "state");
                    var item = new ListViewItem(new[] { state == "Error" ? "✖ Error" : "⚠ Warning", Get(m, "location"), Get(m, "description") }) { Tag = plc };
                    item.ForeColor = state == "Error" ? ErrorColor : WarnColor;
                    compileList.Items.Add(item);
                }
                LoadTree(); // consistency marks change after compiling
            }, e => { compileSummary.Text = "Compile failed: " + Offline.PlainWords.Said(e); compileSummary.ForeColor = ErrorColor; }, "compiling " + plc);
        }

        void OpenFromCompileMessage()
        {
            if (compileList.SelectedItems.Count == 0 || projectRoot == null) return;
            var location = compileList.SelectedItems[0].SubItems[1].Text;
            var plc = compileList.SelectedItems[0].Tag as string;
            // "PLC_1 > Program blocks > Main (OB1)" -> "Main"
            foreach (var segment in location.Split('>').Select(x => x.Trim()).Reverse())
            {
                var name = System.Text.RegularExpressions.Regex.Replace(segment, @"\s*\([^)]*\)\s*$", "");
                var match = Flatten(projectRoot).FirstOrDefault(i => (i.Kind == TreeKind.Block || i.Kind == TreeKind.Type) && i.Name == name && (plc == null || i.Plc == plc));
                if (match != null) { OpenItem(match); return; }
            }
        }

        static IEnumerable<TreeItem> Flatten(TreeItem item)
        {
            yield return item;
            foreach (var c in item.Children.SelectMany(Flatten)) yield return c;
        }

        // ==================================================================== misc

        void UpdateButtons()
        {
            refreshButton.Enabled = connected;
            compileButton.Enabled = portsButton.Enabled = connected && projectRoot != null;
            connectButton.Text = connected ? "Reconnect" : "Connect";
            UpdatePill();
        }

        void UpdatePill()
        {
            var version = OpennessRuntime.Loaded?.Major > 0 ? "V" + OpennessRuntime.Loaded.Major : "TIA Portal";
            if (connected && projectRoot != null) pill.Set(StatusPill.State.Connected, version + " · " + projectRoot.Name);
            else if (connected && reading) pill.Set(StatusPill.State.Busy, version + " · reading...");
            else if (connected) pill.Set(StatusPill.State.Connected, version + " · no project");
            else if (worker.Busy) pill.Set(StatusPill.State.Busy, "Connecting...");
            else pill.Set(StatusPill.State.Offline, "Not connected");
            brand.Project = connected ? projectRoot?.Name : null;
            pill.Parent?.PerformLayout();
        }

        /// <summary>What the status bar says of the app as a whole; a page in front with its own line (a compare) shows that.</summary>
        string general = "";

        void SetStatus(string text)
        {
            general = text;
            ShowStatus(text);
        }

        void SetPageStatus(DocPage page, string text)
        {
            page.Status = text;
            if (documents.Selected == page) ShowStatus(text);
        }

        void ShowStatus(string text)
        {
            status.Text = text;
            UpdatePill();
        }

        void ShowInfo(string text)
        {
            infoBar.Message = text;
            infoBar.Visible = true;
        }

        void Fail(string what, Exception e, string message = null)
        {
            message = Tia.FailureWords.ForPeople(message ?? Offline.PlainWords.Said(e));
            SetStatus(what + ": " + message);
            MessageBox.Show(this, what + ".\n\n" + message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        /// <summary>The version of a running TIA Portal other than the loaded one, or null.</summary>
        static int? OtherVersionRunning()
        {
            var loaded = OpennessRuntime.Loaded?.Major;
            try { return OpennessLocator.RunningPortals().Select(p => p.Major).FirstOrDefault(m => m.HasValue && m != loaded); }
            catch (Exception) { return null; }
        }

        internal const string NoneRunning = "No TIA Portal is running.";

        static string VersionText() => OpennessRuntime.Loaded?.Major > 0 ? " V" + OpennessRuntime.Loaded.Major : "";   // with its leading space: "TIA Portal V20", or "TIA Portal"

        static void StartSelf(string args)
        {
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, args) { UseShellExecute = true }); }
            catch (Exception e) { MessageBox.Show(Offline.PlainWords.Said(e)); }
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (worker.Session.ConnectionDescription.Contains("started by") &&
                MessageBox.Show(this, "TIA Portal was started by this window and closes together with it. Unsaved changes in TIA Portal are lost.\n\nClose anyway?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            worker.Dispose();
        }

        // ==================================================================== icons

        static string IconKey(TreeItem item)
        {
            switch (item.Kind)
            {
                case TreeKind.Project: return "project";
                case TreeKind.Plc: return "plc";
                case TreeKind.BlocksRoot:
                case TreeKind.TypesRoot:
                case TreeKind.TagsRoot:
                case TreeKind.Folder: return "folder";
                case TreeKind.Type: return "UDT";
                case TreeKind.TagTable: return "tags";
                default:
                    var t = item.BlockType ?? "";
                    return t.EndsWith("DB", StringComparison.Ordinal) ? "DB" : t == "OB" || t == "FB" || t == "FC" ? t : "FB";
            }
        }

        static ImageList BuildIcons()
        {
            var list = new ImageList { ImageSize = new Size(Theme.Px(16), Theme.Px(16)), ColorDepth = ColorDepth.Depth32Bit };
            void Badge(string key, Color color, string letters)
            {
                var bmp = new Bitmap(Theme.Px(16), Theme.Px(16));
                using (var g = Graphics.FromImage(bmp))
                using (var font = new Font("Segoe UI", (letters.Length > 2 ? 4.9f : 6.0f) * 96 / 72, FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.ScaleTransform(bmp.Width / 16f, bmp.Height / 16f);
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    Theme.FillRounded(g, color, new RectangleF(0.5f, 1.5f, 15, 13), 3.5f);
                    using (var f = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(letters, font, Brushes.White, new RectangleF(0, 1.5f, 16, 13.5f), f);
                }
                list.Images.Add(key, bmp);
            }
            void Folder()
            {
                var bmp = new Bitmap(Theme.Px(16), Theme.Px(16));
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.ScaleTransform(bmp.Width / 16f, bmp.Height / 16f);
                    Theme.FillRounded(g, Color.FromArgb(234, 160, 40), new RectangleF(1, 2.5f, 7, 4), 1.5f);
                    Theme.FillRounded(g, Color.FromArgb(245, 182, 66), new RectangleF(1, 4.5f, 14, 9.5f), 2);
                }
                list.Images.Add("folder", bmp);
            }
            Badge("project", Color.FromArgb(37, 99, 235), "P");
            Badge("plc", Color.FromArgb(51, 65, 85), "PLC");
            Folder();
            Badge("OB", Color.FromArgb(124, 58, 237), "OB");
            Badge("FB", Color.FromArgb(37, 99, 235), "FB");
            Badge("FC", Color.FromArgb(13, 148, 136), "FC");
            Badge("DB", Color.FromArgb(180, 83, 9), "DB");
            Badge("UDT", Color.FromArgb(100, 116, 139), "UDT");
            Badge("tags", Color.FromArgb(22, 163, 74), "TAG");
            return list;
        }

        public static int Run(IEnumerable<string> xmlFiles)
        {
            WinFormsHost.Init("TIA MCP Bridge");
            Application.Run(new AppForm(xmlFiles));
            return 0;
        }
    }
}
#endif
