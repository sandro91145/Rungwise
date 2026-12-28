#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.Setup
{
    /// <summary>The window shown when TiaMcpBridge.exe is double-clicked or started from the Start Menu.</summary>
    internal sealed class SetupForm : Form
    {
        static readonly Color OkColor = Color.FromArgb(16, 124, 16);
        static readonly Color WarnColor = Color.FromArgb(180, 110, 0);
        static readonly Color BadColor = Color.FromArgb(196, 43, 28);

        readonly SetupSettings settings = SetupSettings.Load();
        readonly List<Button> actionButtons = new List<Button>();
        readonly TableLayoutPanel checksTable;
        readonly ComboBox versionBox;
        readonly CheckBox readOnlyBox, logBox, desktopBox, codeBox;
        readonly TextBox output;
        bool deleteInstallDirOnClose;

        public SetupForm()
        {
            Text = "TIA MCP Bridge Setup";
            Font = new Font("Segoe UI", 9F);
            AutoScaleMode = AutoScaleMode.None;   // Theme.ScaleToScreen, once the controls are there
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(800, 720);
            MinimumSize = new Size(700, 560);
            BackColor = SystemColors.Window;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* default icon */ }

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(16, 12, 16, 12) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(root);

            // ---------------------------------------------------------------- header
            var title = new Label { Text = "TIA MCP Bridge", Font = new Font("Segoe UI Semibold", 16F), AutoSize = true, Margin = new Padding(0, 0, 0, 2) };
            var version = BridgeVersion.Text;
            var subtitle = new Label
            {
                Text = "Connects Claude to Siemens TIA Portal V17 and later (version " + version + ").  Work through the three steps below.",
                AutoSize = true, ForeColor = Color.FromArgb(90, 90, 90), Margin = new Padding(0, 0, 0, 6),
            };
            AddRow(root, title);
            AddRow(root, subtitle);

            // ---------------------------------------------------------------- 1. checks
            checksTable = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, ColumnCount = 4 };
            checksTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            checksTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            checksTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            checksTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var recheck = MakeButton("Check again", (s, e) => RefreshChecks());
            var checksPanel = Stack(checksTable, recheck);
            AddRow(root, Group("1.  Check your PC", checksPanel));

            // ---------------------------------------------------------------- 2. settings
            var settingsTable = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, ColumnCount = 2 };
            settingsTable.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            settingsTable.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            versionBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 280, Margin = new Padding(3, 3, 3, 6) };
            settingsTable.Controls.Add(new Label { Text = "TIA Portal version:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 3) }, 0, 0);
            settingsTable.Controls.Add(versionBox, 1, 0);

            readOnlyBox = new CheckBox { Text = "Read-only mode: Claude can read and explain the project, but not change it", AutoSize = true, Checked = settings.ReadOnly };
            logBox = new CheckBox { Text = "Write a log file (helps with troubleshooting)", AutoSize = true, Checked = settings.WriteLog };
            settingsTable.Controls.Add(readOnlyBox, 0, 1);
            settingsTable.SetColumnSpan(readOnlyBox, 2);
            settingsTable.Controls.Add(logBox, 0, 2);
            settingsTable.SetColumnSpan(logBox, 2);

            desktopBox = new CheckBox { Text = "Claude Desktop", AutoSize = true, Margin = new Padding(3, 3, 16, 3) };
            codeBox = new CheckBox { Text = "Claude Code", AutoSize = true };
            var targets = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            targets.Controls.Add(desktopBox);
            targets.Controls.Add(codeBox);
            settingsTable.Controls.Add(new Label { Text = "Add the TIA tools to:", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 12, 3) }, 0, 3);
            settingsTable.Controls.Add(targets, 1, 3);
            AddRow(root, Group("2.  Choose settings", settingsTable));

            // ---------------------------------------------------------------- 3. install
            var buttons = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0) };
            var install = MakeButton("Install / Update", (s, e) => RunInstall());
            install.Font = new Font(Font, FontStyle.Bold);
            install.Tag = "primary";
            buttons.Controls.Add(install);
            buttons.Controls.Add(MakeButton("Add as Claude Desktop extension", (s, e) => RunBusy("Adding the Claude Desktop extension", log => SetupActions.InstallExtension(log), null)));
            buttons.Controls.Add(MakeButton("Test TIA Portal connection", (s, e) => RunTest()));
            buttons.Controls.Add(MakeButton("Open dashboard", (s, e) =>
            {
                try { SetupActions.OpenDashboard(); }
                catch (Exception ex) { Append("\u2716 " + ex.Message); }
            }, track: false));
            buttons.Controls.Add(MakeButton("Open log folder", (s, e) => OpenFolder(SetupPaths.DataDir), track: false));
            buttons.Controls.Add(MakeButton("Forget saved logons", (s, e) =>
            {
                // the bridge inside Claude Desktop (Microsoft Store) keeps its own copy, so clear every data folder
                var count = 0;
                foreach (var dir in SetupPaths.DataDirCandidates())
                {
                    LogonStore.FilePath = Path.Combine(dir, "logons.json");
                    count += LogonStore.ForgetAll();
                }
                LogonStore.FilePath = null;
                Append(count == 0 ? "No saved project logons." : "\u2714 Forgot the saved logons of " + count + (count == 1 ? " project." : " projects."));
            }, track: false));
            buttons.Controls.Add(MakeButton("Uninstall", (s, e) => RunUninstall()));
            var hint = new Label
            {
                Text = "Install copies the program to your user folder, adds it to Claude and creates the Start Menu entry \"" +
                       SetupPaths.StartMenuFolderName + "\". After installing, restart Claude Desktop. " +
                       "If the tools don't appear in Claude Desktop (common with the Microsoft Store version), click 'Add as Claude Desktop extension'.",
                AutoSize = true, MaximumSize = new Size(700, 0), ForeColor = Color.FromArgb(90, 90, 90), Margin = new Padding(3, 6, 3, 0),
            };
            AddRow(root, Group("3.  Install", Stack(buttons, hint)));
            AcceptButton = install;

            // ---------------------------------------------------------------- output
            output = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9F), BackColor = Color.FromArgb(248, 248, 248), Margin = new Padding(0, 4, 0, 0),
                MinimumSize = new Size(0, 90),
            };
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(output);

            FormClosed += (s, e) => { if (deleteInstallDirOnClose) SetupActions.ScheduleInstallDirDeletion(); };
            App.Theme.ScaleToScreen(this);
            HandleCreated += (s, e) => App.Theme.ApplyTitleBar(this);
            Load += (s, e) => { App.Theme.Apply(this); App.Theme.FitToScreen(this); };
            Shown += (s, e) => RefreshChecks();
            // taller than a laptop's screen at 150%: scrolls, or the box with what the install says could not be reached (2026-12-28)
            AutoScroll = true;
            void Fit()
            {
                var needed = new Size(0, root.GetPreferredSize(new Size(ClientSize.Width, 0)).Height);
                if (AutoScrollMinSize != needed) AutoScrollMinSize = needed;
            }
            SizeChanged += (s, e) => Fit();
            checksTable.SizeChanged += (s, e) => Fit();
        }

        // -------------------------------------------------------------------- layout helpers

        static void AddRow(TableLayoutPanel root, Control c)
        {
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(c);
        }

        /// <summary>A section: bold heading, thin rule, then the content. Plain auto-sized panels (no GroupBox) lay out reliably.</summary>
        static Control Group(string text, Control content)
        {
            var heading = new Label
            {
                Text = text, AutoSize = true, Font = new Font("Segoe UI Semibold", 10.5F),
                ForeColor = Color.FromArgb(30, 78, 121), Margin = new Padding(0, 6, 0, 2),
            };
            var rule = new Label { AutoSize = false, Height = 1, BackColor = Color.FromArgb(215, 220, 226), Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 0, 6) };
            content.Margin = new Padding(8, 0, 0, 8);
            return Stack(heading, rule, content);
        }

        static TableLayoutPanel Stack(params Control[] controls)
        {
            var t = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Margin = new Padding(0),
                Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
            };
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (var c in controls)
            {
                t.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                t.Controls.Add(c);
            }
            return t;
        }

        Button MakeButton(string text, EventHandler click, bool track = true)
        {
            var b = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 2, 8, 2), Margin = new Padding(3, 6, 6, 3) };
            b.Click += click;
            if (track) actionButtons.Add(b);
            return b;
        }

        // -------------------------------------------------------------------- checks

        void RefreshChecks()
        {
            Cursor = Cursors.WaitCursor;
            List<CheckItem> checks;
            List<OpennessInstall> installs;
            try
            {
                checks = SetupActions.RunChecks();
                installs = OpennessLocator.Discover();
            }
            finally { Cursor = Cursors.Default; }

            checksTable.SuspendLayout();
            checksTable.Controls.Clear();
            checksTable.RowStyles.Clear();
            checksTable.RowCount = checks.Count;
            for (var i = 0; i < checks.Count; i++)
            {
                var c = checks[i];
                checksTable.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var glyph = c.State == CheckState.Ok ? "✔" : c.State == CheckState.Warning ? "⚠" : "✖";
                var color = c.State == CheckState.Ok ? OkColor : c.State == CheckState.Warning ? WarnColor : BadColor;
                checksTable.Controls.Add(new Label { Text = glyph, ForeColor = color, AutoSize = true, Font = new Font("Segoe UI Symbol", 10F), Margin = new Padding(0, 3, 4, 3) }, 0, i);
                checksTable.Controls.Add(new Label { Text = c.Title, AutoSize = true, Font = new Font("Segoe UI Semibold", 9F), Margin = new Padding(0, 5, 10, 3) }, 1, i);
                checksTable.Controls.Add(new Label { Text = c.Message, AutoSize = true, MaximumSize = new Size(440, 0), Margin = new Padding(0, 5, 6, 3) }, 2, i);

                if (c.Title == "Openness permission" && c.State == CheckState.Problem && SetupActions.OpennessGroupState() == GroupState.NotMember)
                {
                    var fix = new Button { Text = "Fix", AutoSize = true, Margin = new Padding(0, 0, 0, 0) };
                    fix.Click += (s, e) => FixGroup();
                    checksTable.Controls.Add(fix, 3, i);
                }
            }
            checksTable.ResumeLayout();
            App.Theme.ScaleToScreen(checksTable);
            App.Theme.Apply(checksTable);

            // version list
            versionBox.Items.Clear();
            versionBox.Items.Add(new VersionChoice(null, "Automatic (recommended)"));
            foreach (var i in installs) versionBox.Items.Add(new VersionChoice(i.Major, "TIA Portal V" + i.Major));
            if (settings.TiaVersion.HasValue && installs.All(i => i.Major != settings.TiaVersion))
                versionBox.Items.Add(new VersionChoice(settings.TiaVersion, "TIA Portal V" + settings.TiaVersion + " (not found)"));
            versionBox.SelectedItem = versionBox.Items.Cast<VersionChoice>().First(v => v.Major == settings.TiaVersion);

            var desktopFound = SetupActions.ClaudeDesktopInstalled();
            var codeFound = SetupActions.FindClaudeCli() != null;
            desktopBox.Checked = settings.ClaudeDesktop && desktopFound;
            codeBox.Checked = settings.ClaudeCode && codeFound;
            codeBox.Enabled = codeFound;

            if (output.TextLength == 0)
            {
                Append(checks.All(c => c.State != CheckState.Problem)
                    ? "Your PC looks ready. Choose your settings and click 'Install / Update'."
                    : "Fix the items marked ✖ above, then click 'Check again'.");
            }
        }

        void FixGroup()
        {
            var ok = SetupActions.AddUserToOpennessGroup(out var message);
            Append(message);
            MessageBox.Show(this, message, "Openness permission", MessageBoxButtons.OK, ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            RefreshChecks();
        }

        // -------------------------------------------------------------------- actions

        SetupSettings ReadSettings()
        {
            settings.TiaVersion = (versionBox.SelectedItem as VersionChoice)?.Major;
            settings.ReadOnly = readOnlyBox.Checked;
            settings.WriteLog = logBox.Checked;
            settings.ClaudeDesktop = desktopBox.Checked;
            settings.ClaudeCode = codeBox.Checked;
            return settings;
        }

        void RunInstall()
        {
            var s = ReadSettings();
            if (!s.ClaudeDesktop && !s.ClaudeCode &&
                MessageBox.Show(this, "Neither Claude Desktop nor Claude Code is selected. Install anyway?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            RunBusy("Installing", log => SetupActions.Install(s, log), RefreshChecks);
        }

        void RunTest()
        {
            var s = ReadSettings();
            RunBusy("Testing the TIA Portal connection", log =>
            {
                if (OpennessRuntime.Loaded == null) OpennessRuntime.ConfiguredMajor = s.TiaVersion;
                else if (s.TiaVersion.HasValue && OpennessRuntime.Loaded.Major != s.TiaVersion)
                    log("Note: " + OpennessRuntime.Loaded.Label + " is already loaded in this window. Close and reopen setup to test another version.");

                using (var session = new TiaSession())
                {
                    OpennessRuntime.EnsureLoaded();
                    log("Using " + OpennessRuntime.Loaded.Label + ".");
                    var processes = session.GetProcesses();
                    if (processes.Count == 0)
                    {
                        log("⚠ No running TIA Portal V" + OpennessRuntime.Loaded.Major + " found. Open TIA Portal (and your project), then test again.");
                        return;
                    }
                    log("TIA Portal is running. Connecting... If TIA Portal asks whether to allow access: " + Tia.OpennessPrompt.HowToAnswer + " ('Yes to all' allows it for good).");
                    session.Connect("attach", Convert.ToInt32(Late.Get(processes[0], "Id")), true);

                    var project = session.CurrentProjectOrNull();
                    if (project == null) log("Connected. No project is open in TIA Portal.");
                    else
                    {
                        log("Connected to project '" + Late.Str(project, "Name") + "'.");
                        foreach (var plc in session.Plcs) log("   PLC: " + plc.Label);
                    }
                    log("✔ The connection works. Claude can now use TIA Portal.");
                    if (!SetupPaths.RunningFromInstallDir)
                        log("Tip: TIA Portal remembers the permission per program location. After installing, run this test once more from Start > " + SetupPaths.StartMenuFolderName + ".");
                }
            }, null);
        }

        void RunUninstall()
        {
            if (MessageBox.Show(this, "Remove the TIA tools from Claude, delete the Start Menu entry and the program files?", "Uninstall",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;
            RunBusy("Uninstalling", log =>
            {
                deleteInstallDirOnClose = SetupActions.Uninstall(log);
                if (deleteInstallDirOnClose) log("Close this window to finish removing the program files.");
            }, RefreshChecks);
        }

        /// <summary>Runs work on a background STA thread (Openness calls can block, e.g. while TIA Portal shows its access prompt).</summary>
        void RunBusy(string what, Action<Action<string>> work, Action after)
        {
            foreach (var b in actionButtons) b.Enabled = false;
            Cursor = Cursors.AppStarting;
            Append("");
            Append("── " + what + " ──");

            void Log(string line) => BeginInvoke(new Action(() => Append(line)));

            var thread = new Thread(() =>
            {
                try { work(Log); }
                catch (UserError e) { Log("✖ " + e.Message); }
                catch (Exception e) { Log("✖ " + e.GetType().Name + ": " + e.Message); TiaMcpBridge.Log.Error(e.ToString()); }
                finally
                {
                    BeginInvoke(new Action(() =>
                    {
                        foreach (var b in actionButtons) b.Enabled = true;
                        Cursor = Cursors.Default;
                        after?.Invoke();
                    }));
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        void Append(string line)
        {
            output.AppendText((output.TextLength > 0 ? Environment.NewLine : "") + line);
        }

        static void OpenFolder(string dir)
        {
            Directory.CreateDirectory(dir);
            Process.Start("explorer.exe", SetupActions.Quote(dir));
        }

        sealed class VersionChoice
        {
            public VersionChoice(int? major, string text) { Major = major; Text = text; }
            public int? Major { get; }
            public string Text { get; }
            public override string ToString() => Text;
        }

        // -------------------------------------------------------------------- entry point

        public static int Run()
        {
            WinFormsHost.Init("TIA MCP Bridge Setup");
            Application.Run(new SetupForm());
            return 0;
        }
    }
}
#endif
