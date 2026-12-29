#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Windows.Forms;
using TiaMcpBridge.Mcp;
using TiaMcpBridge.Tia;
using TiaMcpBridge.Tools;

namespace TiaMcpBridge.Setup
{
    /// <summary>
    /// A window next to Claude Desktop: live activity of the bridge, block backups (with restore) and the log.
    /// It reads the files the bridge writes, so it works whether or not the bridge runs inside Claude Desktop's container.
    /// </summary>
    internal sealed class DashboardForm : Form
    {
        static readonly Color ErrorColor = Color.FromArgb(196, 43, 28);
        static readonly Color OkColor = Color.FromArgb(16, 124, 16);
        static readonly Color MutedColor = Color.FromArgb(100, 100, 100);
        static readonly Color Accent = Color.FromArgb(30, 78, 121);

        readonly Dictionary<string, string> toolTitles;
        readonly Label bridgeStatus, tiaStatus, lastActivity;
        readonly ListView activityList, backupList;
        readonly TextBox activityDetails, backupPreview, backupFilter, logBox;
        readonly Label backupCount;
        readonly List<Button> backupButtons = new List<Button>();
        readonly Button cleanUp;
        readonly System.Windows.Forms.Timer timer;
        readonly Dictionary<string, string> fileStamps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        List<ActivityJournal.Entry> activity = new List<ActivityJournal.Entry>();
        List<Backups.Entry> backups = new List<Backups.Entry>();
        string backupSignature = "";
        long backupBytes;
        int tick;
        bool busy;

        public DashboardForm()
        {
            Text = "TIA MCP Bridge Dashboard";
            Font = new Font("Segoe UI", 9F);
            AutoScaleMode = AutoScaleMode.None;   // Theme.ScaleToScreen, once the controls are there
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1040, 680);
            MinimumSize = new Size(760, 480);
            BackColor = SystemColors.Window;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* default icon */ }

            using (var session = new TiaSession())
                toolTitles = ToolCatalog.Build(session, readOnly: false).ToDictionary(t => t.Name, t => t.Title);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(14, 10, 14, 12) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(root);

            // ---------------------------------------------------------------- header + status
            var title = new Label { Text = "TIA MCP Bridge Dashboard", Font = new Font("Segoe UI Semibold", 15F), AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
            var subtitle = new Label { Text = "What Claude does in TIA Portal, live. Keep this window open next to Claude Desktop.", AutoSize = true, ForeColor = MutedColor, Margin = new Padding(0, 0, 0, 8) };
            bridgeStatus = StatusLabel();
            tiaStatus = StatusLabel();
            lastActivity = StatusLabel();
            var status = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 8) };
            status.Controls.AddRange(new Control[] { bridgeStatus, tiaStatus, lastActivity });
            AddRow(root, title);
            AddRow(root, subtitle);
            AddRow(root, status);

            var tabs = new App.TabHost { Dock = DockStyle.Fill };
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(tabs);

            // ---------------------------------------------------------------- activity
            activityList = MakeList(("Time", 130), ("Action", 190), ("Result", 560), ("Duration", 80));
            activityList.SelectedIndexChanged += (s, e) => ShowActivityDetails();
            activityDetails = Mono(readOnly: true);
            var activitySplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 300 };
            activitySplit.Panel1.Controls.Add(activityList);
            activitySplit.Panel2.Controls.Add(activityDetails);
            var activityButtons = Buttons(
                MakeButton("Open activity file", (s, e) => OpenFile(NewestExisting(JournalFiles()))));
            tabs.Add(Page("Activity", activitySplit, activityButtons));

            // ---------------------------------------------------------------- backups
            backupList = MakeList(("Created", 130), ("Block", 170), ("Type", 70), ("Language", 75), ("Project", 110), ("PLC", 170), ("Reason", 260));
            backupList.SelectedIndexChanged += (s, e) => ShowBackupPreview();
            backupList.DoubleClick += (s, e) => ViewSelectedBackup();
            backupPreview = Mono(readOnly: true);
            var backupSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 280 };
            backupSplit.Panel1.Controls.Add(backupList);
            backupSplit.Panel2.Controls.Add(backupPreview);

            backupFilter = new TextBox { Width = 180, Margin = new Padding(3, 8, 12, 3) };
            backupFilter.TextChanged += (s, e) => FillBackups();
            backupCount = new Label { AutoSize = true, ForeColor = MutedColor, Margin = new Padding(3, 11, 3, 3) };
            var restore = MakeButton("Restore...", (s, e) => RestoreSelected());
            restore.Font = new Font(Font, FontStyle.Bold);
            restore.Tag = "primary";
            var view = MakeButton("View", (s, e) => ViewSelectedBackup());
            var openFolder = MakeButton("Show file", (s, e) => ShowSelectedBackupFile());
            var delete = MakeButton("Delete backup...", (s, e) => DeleteSelected());
            backupButtons.AddRange(new[] { view, restore, openFolder, delete });
            var backupBar = Buttons(
                new Label { Text = "Block:", AutoSize = true, Margin = new Padding(3, 11, 0, 3) },
                backupFilter, view, restore, openFolder, delete,
                cleanUp = MakeButton("Clean up old backups...", (s, e) => CleanUp()),
                MakeButton("Refresh", (s, e) => LoadBackups(force: true)),
                backupCount);
            var backupHint = new Label
            {
                Text = "Restore connects to TIA Portal directly and backs up the current version first. Don't restore while Claude is changing the same project.",
                AutoSize = true, ForeColor = MutedColor, Margin = new Padding(3, 0, 3, 4),
            };
            tabs.Add(Page("Backups", backupSplit, Stack(backupBar, backupHint)));

            // ---------------------------------------------------------------- log
            logBox = Mono(readOnly: true);
            logBox.WordWrap = false;
            logBox.ScrollBars = ScrollBars.Both;
            tabs.Add(Page("Log", logBox, Buttons(
                MakeButton("Open log folder", (s, e) => OpenFolder(Path.GetDirectoryName(NewestExisting(LogFiles()) ?? SetupPaths.LogFile))))));

            UpdateBackupButtons();
            timer = new System.Windows.Forms.Timer { Interval = 1500 };
            timer.Tick += (s, e) => RefreshAll(force: false);
            foreach (var page in tabs.Pages)
                if (string.Equals(page.Text, SetupPaths.DashboardTab, StringComparison.OrdinalIgnoreCase)) tabs.Selected = page;
            App.Theme.ScaleToScreen(this);
            HandleCreated += (s, e) => App.Theme.ApplyTitleBar(this);
            Load += (s, e) => { App.Theme.Apply(this); App.Theme.FitToScreen(this); };
            Shown += (s, e) => { RefreshAll(force: true); timer.Start(); };
            FormClosed += (s, e) => timer.Stop();
        }

        // ==================================================================== refreshing

        void RefreshAll(bool force)
        {
            tick++;
            try
            {
                if (force || Changed(JournalFiles())) LoadActivity();
                if (force || tick % 3 == 0) LoadBackups(force);
                if (force || Changed(LogFiles())) LoadLog();
                if (force || tick % 2 == 0) UpdateStatus();
            }
            catch (Exception e)
            {
                Log.Warn("Dashboard refresh failed: " + e.Message);
            }
        }

        static List<string> JournalFiles() => SetupPaths.DataDirCandidates().Select(d => Path.Combine(d, ActivityJournal.FileName)).ToList();
        static List<string> LogFiles() => SetupPaths.DataDirCandidates().Select(d => Path.Combine(d, "bridge.log")).ToList();

        static string NewestExisting(IEnumerable<string> files) =>
            files.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();

        /// <summary>True when any of the files changed since the last call (size or time).</summary>
        bool Changed(IEnumerable<string> files)
        {
            var changed = false;
            foreach (var f in files)
            {
                var stamp = File.Exists(f) ? new FileInfo(f).Length + "@" + File.GetLastWriteTimeUtc(f).Ticks : "-";
                if (!fileStamps.TryGetValue(f, out var old) || old != stamp) changed = true;
                fileStamps[f] = stamp;
            }
            return changed;
        }

        void UpdateStatus()
        {
            var bridges = BridgeProcesses();
            if (bridges.Count == 0)
                SetStatus(bridgeStatus, MutedColor, "Bridge: not running. Claude Desktop starts it when you open a chat");
            else
                SetStatus(bridgeStatus, OkColor, "Bridge: running" + (bridges.Any(b => b.inClaude) ? " in Claude Desktop" : "") +
                                                 (bridges.Count > 1 ? " (" + bridges.Count + " instances)" : ""));

            var portals = OpennessLocator.RunningPortals();
            if (portals.Count == 0) SetStatus(tiaStatus, MutedColor, "TIA Portal: not running");
            else SetStatus(tiaStatus, OkColor, "TIA Portal: " + string.Join(", ", portals.Select(p => p.Major.HasValue ? "V" + p.Major : "running")) + " running");

            var last = activity.FirstOrDefault();
            SetStatus(lastActivity, last == null ? MutedColor : last.Ok ? Accent : ErrorColor,
                last == null ? "No activity yet" : "Last action: " + Title(last.Tool) + ", " + Ago(last.Time));
        }

        static List<(int pid, bool inClaude)> BridgeProcesses()
        {
            var me = Process.GetCurrentProcess().Id;
            var result = new List<(int, bool)>();
            foreach (var p in Process.GetProcessesByName("TiaMcpBridge"))
            {
                try
                {
                    if (p.Id == me) continue;
                    string path = null;
                    try { path = p.MainModule?.FileName; } catch { /* access denied */ }
                    // Dashboard and setup windows have a main window; the MCP server does not.
                    if (p.MainWindowHandle != IntPtr.Zero) continue;
                    result.Add((p.Id, path != null && path.IndexOf("Claude", StringComparison.OrdinalIgnoreCase) >= 0));
                }
                finally { p.Dispose(); }
            }
            return result;
        }

        // ==================================================================== activity

        void LoadActivity()
        {
            var selected = activityList.SelectedItems.Count > 0 ? activityList.SelectedItems[0].Tag as ActivityJournal.Entry : null;
            activity = ActivityJournal.Read(JournalFiles(), 400);

            activityList.BeginUpdate();
            activityList.Items.Clear();
            foreach (var e in activity)
            {
                var item = new ListViewItem(new[]
                {
                    e.Time.ToString(e.Time.Date == DateTime.Today ? "HH:mm:ss" : "dd.MM. HH:mm:ss"),
                    Title(e.Tool),
                    (e.Ok ? "" : "✖ ") + e.Summary,
                    e.Ms >= 1000 ? (e.Ms / 1000.0).ToString("0.0") + " s" : e.Ms + " ms",
                }) { Tag = e };
                if (!e.Ok) item.ForeColor = ErrorColor;
                activityList.Items.Add(item);
                if (selected != null && e.Time == selected.Time && e.Tool == selected.Tool) item.Selected = true;
            }
            activityList.EndUpdate();
            if (activityList.SelectedItems.Count == 0) activityDetails.Text = activity.Count == 0
                ? "Nothing yet. Ask Claude something about your TIA project, e.g. \"List the blocks of my PLC\"."
                : "Select an action to see its details.";
        }

        void ShowActivityDetails()
        {
            if (activityList.SelectedItems.Count == 0 || !(activityList.SelectedItems[0].Tag is ActivityJournal.Entry e)) return;
            var sb = new StringBuilder();
            sb.AppendLine(e.Time.ToString("yyyy-MM-dd HH:mm:ss.fff") + "   " + e.Tool + "   " + (e.Ok ? "OK" : "FAILED") + "   " + e.Ms + " ms");
            sb.AppendLine();
            sb.AppendLine(e.Ok ? "Result:" : "Error:");
            sb.AppendLine(e.Summary);
            sb.AppendLine();
            sb.AppendLine("Arguments:");
            sb.AppendLine(e.Args);
            activityDetails.Text = sb.ToString().Replace("\n", Environment.NewLine).Replace("\r\r", "\r");
        }

        string Title(string tool) => tool != null && toolTitles.TryGetValue(tool, out var t) ? t : tool;

        // ==================================================================== backups

        void LoadBackups(bool force)
        {
            var list = Backups.List(null, null, null);
            var signature = list.Count + "|" + (list.FirstOrDefault()?.Id ?? "");
            if (!force && signature == backupSignature) return;
            backupSignature = signature;
            backups = list;
            backupBytes = Backups.FolderSize();
            FillBackups();
        }

        void FillBackups()
        {
            var selectedId = (backupList.SelectedItems.Count > 0 ? backupList.SelectedItems[0].Tag as Backups.Entry : null)?.Id;
            var filter = backupFilter.Text.Trim();
            var shown = backups.Where(b => filter.Length == 0 || (b.Block ?? "").IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0).ToList();

            backupList.BeginUpdate();
            backupList.Items.Clear();
            foreach (var b in shown)
            {
                var item = new ListViewItem(new[]
                {
                    b.Created.ToString("yyyy-MM-dd HH:mm:ss"), b.Block, b.BlockType, b.Language ?? "", b.Project, b.Plc, b.Reason + (b.Note != null ? " (" + b.Note + ")" : ""),
                }) { Tag = b };
                backupList.Items.Add(item);
                if (b.Id == selectedId) item.Selected = true;
            }
            backupList.EndUpdate();
            // read-only: backups are never deleted automatically, so the folder only grows (about 10 MB after three heavy days)
            backupCount.Text = (shown.Count == backups.Count ? backups.Count + " backups" : shown.Count + " of " + backups.Count + " backups") +
                               " · " + Backups.SizeText(backupBytes);
            if (backupList.SelectedItems.Count == 0)
                backupPreview.Text = backups.Count == 0
                    ? "No backups yet. The bridge backs up every block before it is replaced or deleted."
                    : "Select a backup to see its contents.";
            UpdateBackupButtons();
        }

        Backups.Entry SelectedBackup() => backupList.SelectedItems.Count > 0 ? backupList.SelectedItems[0].Tag as Backups.Entry : null;

        void UpdateBackupButtons()
        {
            var has = SelectedBackup() != null;
            foreach (var b in backupButtons) b.Enabled = has && !busy;
            cleanUp.Enabled = !busy;
        }

        void ShowBackupPreview()
        {
            UpdateBackupButtons();
            var b = SelectedBackup();
            if (b == null) return;
            string xml;
            try { xml = File.ReadAllText(b.XmlPath); }
            catch (Exception e) { xml = "(cannot read the file: " + Offline.PlainWords.Said(e) + ")"; }
            if (xml.Length > 40000) xml = xml.Substring(0, 40000) + Environment.NewLine + "... (" + xml.Length + " characters in total)";
            backupPreview.Text =
                b.Block + "  " + b.BlockType + (b.Language != null ? ", " + b.Language : "") + Environment.NewLine +
                "Project " + b.Project + ", PLC " + b.Plc + (string.IsNullOrEmpty(b.Folder) ? "" : ", folder " + b.Folder) + Environment.NewLine +
                "Backed up " + b.Created.ToString("yyyy-MM-dd HH:mm:ss") + ": " + b.Reason + (b.Note != null ? " (" + b.Note + ")" : "") + Environment.NewLine +
                "Id " + b.Id + Environment.NewLine + b.XmlPath + Environment.NewLine + Environment.NewLine +
                xml.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
        }

        void RestoreSelected()
        {
            var b = SelectedBackup();
            if (b == null || busy) return;
            var answer = MessageBox.Show(this,
                "Restore '" + b.Block + "' to the version from " + b.Created.ToString("yyyy-MM-dd HH:mm:ss") + "?" + Environment.NewLine + Environment.NewLine +
                "Project: " + b.Project + Environment.NewLine + "PLC: " + b.Plc + Environment.NewLine + Environment.NewLine +
                "The current version is backed up first, and the PLC is compiled afterwards. TIA Portal must be running with this project open. " +
                "It may ask you to allow access.",
                "Restore backup", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            busy = true;
            UpdateBackupButtons();
            Cursor = Cursors.AppStarting;
            backupPreview.Text = "Restoring " + b.Block + "..." + Environment.NewLine + "If TIA Portal asks whether to allow access, click 'Yes'.";

            var thread = new Thread(() =>
            {
                string message;
                var ok = false;
                var started = DateTime.UtcNow;
                var args = new JsonObject { ["id"] = b.Id, ["from"] = "dashboard" };
                try
                {
                    Tia.Staging.RefuseIfReadOnly("backups are not restored");
                    if (OpennessRuntime.Loaded == null && OpennessRuntime.ConfiguredMajor == null && OpennessRuntime.ConfiguredDll == null)
                        OpennessRuntime.ConfiguredMajor = SetupSettings.Load().TiaVersion;
                    using (var session = new TiaSession())
                    {
                        var result = PlcOps.RestoreAndCompile(session, b);
                        var summary = ActivityJournal.Summarize(result);
                        ActivityJournal.Record("tia_restore_backup", args, true, (long)(DateTime.UtcNow - started).TotalMilliseconds, result, null);
                        message = "Restored " + b.Block + "." + Environment.NewLine + summary + Environment.NewLine + Environment.NewLine +
                                  "The project is not saved. Save it in TIA Portal (or ask Claude) when you are happy with it.";
                        ok = true;
                    }
                }
                catch (Exception e)
                {
                    message = "Restore failed: " + Tia.FailureWords.ForPeople(Tia.Staging.Failure(e));
                    ActivityJournal.Record("tia_restore_backup", args, false, (long)(DateTime.UtcNow - started).TotalMilliseconds, null, Tia.Staging.Failure(e));
                }

                BeginInvoke(new Action(() =>
                {
                    busy = false;
                    Cursor = Cursors.Default;
                    LoadBackups(force: true);
                    UpdateBackupButtons();
                    MessageBox.Show(this, message, "Restore backup", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }));
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        void DeleteSelected()
        {
            var b = SelectedBackup();
            if (b == null) return;
            if (MessageBox.Show(this, "Delete the backup of '" + b.Block + "' from " + b.Created.ToString("yyyy-MM-dd HH:mm:ss") + "? This cannot be undone.",
                    "Delete backup", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
            try { Backups.Delete(b); }
            catch (Exception e) { MessageBox.Show(this, "Could not delete it: " + Offline.PlainWords.Said(e), "Delete backup"); }
            LoadBackups(force: true);
        }

        /// <summary>Shows what the rule would delete, asks (No is the default), and deletes exactly that. Also with read-only on: it changes no project.</summary>
        void CleanUp()
        {
            if (busy) return;
            InBackground(() => BackupCleanup.Make(), plan =>
            {
                if (plan.Go.Count == 0)
                {
                    MessageBox.Show(this, CleanupForm.NothingToDo(plan), "Clean up old backups", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                using (var form = new CleanupForm(plan))
                    if (form.ShowDialog(this) != DialogResult.Yes) return;
                InBackground(() => BackupCleanup.Delete(plan), result =>
                {
                    LoadBackups(force: true);
                    MessageBox.Show(this, CleanupForm.Words(result), "Clean up old backups", MessageBoxButtons.OK, result.Skipped.Count == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                });
            });
        }

        /// <summary>Thousands of files take a while: the window stays usable meanwhile.</summary>
        void InBackground<T>(Func<T> work, Action<T> then)
        {
            busy = true;
            UpdateBackupButtons();
            Cursor = Cursors.AppStarting;
            var thread = new Thread(() =>
            {
                var result = default(T);
                Exception failed = null;
                try { result = work(); } catch (Exception e) { failed = e; }
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        busy = false;
                        Cursor = Cursors.Default;
                        UpdateBackupButtons();
                        if (failed != null) MessageBox.Show(this, Offline.PlainWords.Said(failed), "Clean up old backups", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        else then(result);
                    }));
                }
                catch (InvalidOperationException) { /* the window was closed meanwhile */ }
            }) { IsBackground = false };                                                     // closing the window does not cut a deletion in half
            thread.Start();
        }

        /// <summary>Opens the backup in the app window, drawn like the live block (LAD/FBD as diagrams).</summary>
        void ViewSelectedBackup()
        {
            var b = SelectedBackup();
            if (b == null) return;
            try { Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--app " + SetupActions.Quote(b.XmlPath)) { UseShellExecute = true }); }
            catch (Exception e) { MessageBox.Show(this, Offline.PlainWords.Said(e), "View backup"); }
        }

        void ShowSelectedBackupFile()
        {
            var b = SelectedBackup();
            if (b != null) Process.Start("explorer.exe", "/select," + SetupActions.Quote(b.XmlPath));
        }

        // ==================================================================== log

        void LoadLog()
        {
            var file = NewestExisting(LogFiles());
            if (file == null) { logBox.Text = "No log yet. It is written when Claude Desktop starts the bridge."; return; }
            string[] lines;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                if (stream.Length > 400_000) stream.Seek(-400_000, SeekOrigin.End);
                lines = reader.ReadToEnd().Split('\n');
            }
            logBox.Text = file + Environment.NewLine + Environment.NewLine +
                          string.Join(Environment.NewLine, lines.Skip(Math.Max(0, lines.Length - 500)).Select(l => l.TrimEnd('\r')));
            logBox.SelectionStart = logBox.TextLength;
            logBox.ScrollToCaret();
        }

        // ==================================================================== helpers

        static string Ago(DateTime time)
        {
            var span = DateTime.Now - time;
            if (span.TotalSeconds < 60) return "just now";
            if (span.TotalMinutes < 60) return (int)span.TotalMinutes + " min ago";
            if (span.TotalHours < 24) return (int)span.TotalHours + " h ago";
            return time.ToString("yyyy-MM-dd HH:mm");
        }

        static Label StatusLabel() => new Label { AutoSize = true, Margin = new Padding(0, 0, 22, 0), Font = new Font("Segoe UI", 9F) };

        static void SetStatus(Label label, Color color, string text)
        {
            label.ForeColor = App.Theme.MapFore(color);
            label.Text = "● " + text;
        }

        static void AddRow(TableLayoutPanel root, Control c)
        {
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(c);
        }

        static ListView MakeList(params (string text, int width)[] columns)
        {
            var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
            foreach (var (text, width) in columns) list.Columns.Add(text, width);
            App.CellTips.Attach(list);
            return list;
        }

        static TextBox Mono(bool readOnly) => new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = readOnly, ScrollBars = ScrollBars.Vertical,
            Font = new Font("Consolas", 9F), BackColor = Color.FromArgb(248, 248, 248),
        };

        Button MakeButton(string text, EventHandler click)
        {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 1, 6, 1), Margin = new Padding(3, 6, 6, 4) };
            b.Click += click;
            return b;
        }

        static FlowLayoutPanel Buttons(params Control[] controls)
        {
            var p = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0), Anchor = AnchorStyles.Left | AnchorStyles.Right };
            p.Controls.AddRange(controls);
            return p;
        }

        static TableLayoutPanel Stack(params Control[] controls)
        {
            var t = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(0), Anchor = AnchorStyles.Left | AnchorStyles.Right };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var c in controls)
            {
                t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                t.Controls.Add(c);
            }
            return t;
        }

        /// <summary>A tab page with a toolbar on top and the main content filling the rest.</summary>
        static App.DocPage Page(string text, Control content, Control toolbar)
        {
            var page = new App.DocPage(text) { Padding = new Padding(8, 6, 8, 8), Closable = false };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.Controls.Add(toolbar, 0, 0);
            layout.Controls.Add(content, 0, 1);
            page.Controls.Add(layout);
            return page;
        }

        static void OpenFile(string file)
        {
            if (file != null && File.Exists(file)) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
        }

        static void OpenFolder(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return;
            Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", SetupActions.Quote(dir));
        }

        public static int Run()
        {
            WinFormsHost.Init("TIA MCP Bridge Dashboard");
            Application.Run(new DashboardForm());
            return 0;
        }
    }
}
#endif
