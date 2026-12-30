#if NETFRAMEWORK
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using TiaMcpBridge.Setup;
using TiaMcpBridge.Tia;

namespace TiaMcpBridge.App
{
    /// <summary>
    /// "Log on" window for a protected TIA Portal project (user management), like TIA Portal's own:
    /// user type, user name, password. The password only goes to TIA Portal (never to Claude or a log).
    /// </summary>
    internal sealed class LogonDialog : Form
    {
        readonly ComboBox userType;
        readonly TextBox userName, password;
        readonly CheckBox remember;
        ProjectLogon answer;

        internal LogonDialog(ProjectLogonRequest request)
        {
            Text = "Log on - " + request.ProjectName;
            Font = Theme.Font(9f);
            AutoScaleMode = AutoScaleMode.None;   // Theme.ScaleToScreen, once the controls are there
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowIcon = false;
            ClientSize = new Size(470, 10);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var root = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(22, 18, 22, 16), Dock = DockStyle.Fill };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 426));

            var head = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 4) };
            head.Controls.Add(new IconBox("lock") { Margin = new Padding(0, 2, 10, 0) });
            head.Controls.Add(new Label { Text = "Log on", AutoSize = true, Font = Theme.Semibold(13f), Margin = new Padding(0, 0, 0, 0) });
            root.Controls.Add(head);
            root.Controls.Add(new Label
            {
                Text = "This project is protected, log on with valid credentials.\n" + request.ProjectPath,
                AutoSize = true, MaximumSize = new Size(426, 0), ForeColor = Color.FromArgb(90, 90, 90), UseMnemonic = false, Margin = new Padding(0, 0, 0, 10),
            });
            if (!string.IsNullOrEmpty(request.Error))
            {
                root.Controls.Add(new Label
                {
                    Text = request.Error + (request.Attempt >= 3 ? "\nLast attempt." : ""),
                    AutoSize = true, MaximumSize = new Size(426, 0), ForeColor = Color.FromArgb(196, 43, 28), UseMnemonic = false, Margin = new Padding(0, 0, 0, request.Details == null ? 10 : 4),
                });
                if (request.Details != null)
                {
                    // TIA Portal's own words, to read or to copy; closed until asked for
                    var text = new TextBox
                    {
                        Text = request.Details.Replace("\r", "").Replace("\n", Environment.NewLine), Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, TabStop = false,
                        Size = new Size(420, 120), Visible = false, Margin = new Padding(0, 0, 0, 10), AccessibleName = "What TIA Portal said",
                    };
                    var details = new Button { Text = "Details", AutoSize = true, MinimumSize = new Size(80, 26), Margin = new Padding(0, 0, 0, 10), AccessibleName = "Details: what TIA Portal said" };
                    details.Click += (s, e) => { text.Visible = !text.Visible; details.Text = text.Visible ? "Hide details" : "Details"; };
                    root.Controls.Add(details);
                    root.Controls.Add(text);
                }
            }

            var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 326));
            Label Caption(string text) => new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 6, 6) };
            userType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320, Margin = new Padding(0, 4, 0, 4) };
            userType.Items.AddRange(new object[] { "Local user", "Global user (UMC)" });
            userType.SelectedIndex = request.UserType == "global" ? 1 : 0;
            userName = new TextBox { Width = 320, Text = request.UserName ?? "", Margin = new Padding(0, 4, 0, 4) };
            password = new TextBox { Width = 320, UseSystemPasswordChar = true, Margin = new Padding(0, 4, 0, 4) };
            grid.Controls.Add(Caption("User type:"), 0, 0);
            grid.Controls.Add(userType, 1, 0);
            grid.Controls.Add(Caption("User name:"), 0, 1);
            grid.Controls.Add(userName, 1, 1);
            grid.Controls.Add(Caption("Password:"), 0, 2);
            grid.Controls.Add(password, 1, 2);
            root.Controls.Add(grid);

            remember = new CheckBox
            {
                Text = "Remember the password on this PC", AutoSize = true, Margin = new Padding(100, 6, 0, 0),
                Enabled = LogonStore.CanProtect,
            };
            new ToolTip().SetToolTip(remember, "Saved encrypted for your Windows user. Setup → 'Forget saved logons' removes it.");
            root.Controls.Add(remember);
            root.Controls.Add(new Label
            {
                Text = "The password goes straight to TIA Portal. Claude never sees it.",
                AutoSize = true, ForeColor = Color.FromArgb(90, 90, 90), Margin = new Padding(100, 4, 0, 12),
            });

            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Margin = new Padding(0) };
            var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(90, 30), Margin = new Padding(8, 0, 0, 0) };
            var ok = new Button { Text = "OK", AutoSize = true, MinimumSize = new Size(90, 30), Tag = "primary", Margin = new Padding(8, 0, 0, 0) };
            ok.Click += (s, e) =>
            {
                if (userName.Text.Trim().Length == 0) { userName.Focus(); return; }
                answer = Read();   // read before the window closes (closing clears the password box)
                DialogResult = DialogResult.OK;
            };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            root.Controls.Add(buttons);
            Controls.Add(root);
            AcceptButton = ok;
            CancelButton = cancel;

            Theme.ScaleToScreen(this);
            HandleCreated += (s, e) => Theme.ApplyTitleBar(this);
            Load += (s, e) => Theme.Apply(this);
            Shown += (s, e) =>
            {
                MakeVisible(this);
                (userName.Text.Length > 0 ? password : (Control)userName).Focus();
            };
        }

        ProjectLogon Read() => new ProjectLogon
        {
            UserType = userType.SelectedIndex == 1 ? "global" : "local",
            UserName = userName.Text.Trim(),
            Password = ProjectLogon.Secure(password.Text),
            Remember = remember.Checked,
        };

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            password.Clear();
            base.OnFormClosed(e);
        }

        /// <summary>Asks on the UI thread of the app (owner). Returns null on Cancel.</summary>
        public static ProjectLogon Ask(IWin32Window owner, ProjectLogonRequest request)
        {
            using (var dialog = new LogonDialog(request) { StartPosition = FormStartPosition.CenterParent })
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
                return dialog.answer;
            }
        }

        static bool stylesEnabled;

        // ---------------------------------------------------------------- getting the window in front

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool FlashWindowEx(ref FlashInfo info);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct FlashInfo { public uint Size; public IntPtr Hwnd; public uint Flags; public uint Count; public uint Timeout; }

        const int SwHide = 0, SwShowNormal = 1;

        /// <summary>
        /// Claude Desktop starts the bridge with "start hidden" (windowsHide). Windows applies that to the FIRST window
        /// the program shows, so without this the Log on window would be created invisible. A throw-away window takes that first call.
        /// </summary>
        static void UseUpHiddenStartup()
        {
            if (!OpennessLocator.IsWindows) return;
            try
            {
                using (var dummy = new Form { ShowInTaskbar = false, Opacity = 0 })
                    ShowWindow(dummy.Handle, SwHide);
            }
            catch (Exception e) { Log.Warn("Preparing the Log on window: " + e.Message); }
        }

        /// <summary>Makes sure the window really is visible, on top, and draws attention (taskbar flashes when Windows refuses the focus).</summary>
        static void MakeVisible(Form form)
        {
            if (!OpennessLocator.IsWindows) { form.Activate(); return; }
            try
            {
                if (!IsWindowVisible(form.Handle)) ShowWindow(form.Handle, SwShowNormal);
                form.TopMost = true;
                form.Activate();
                SetForegroundWindow(form.Handle);
                var info = new FlashInfo { Hwnd = form.Handle, Flags = 3 /* caption + taskbar */ | 12 /* until it gets the focus */, Count = 0, Timeout = 0 };
                info.Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf(info);
                FlashWindowEx(ref info);
                Log.Info("Log on window shown (visible: " + IsWindowVisible(form.Handle) + ")");
            }
            catch (Exception e) { Log.Warn("Showing the Log on window: " + e.Message); }
        }

        /// <summary>After this time without an answer the window closes (as Cancel), so a forgotten window never blocks the bridge.</summary>
        public static TimeSpan AnswerTimeout { get; set; } = TimeSpan.FromMinutes(10);

        /// <summary>
        /// For the MCP server (started by Claude, no window of its own): shows the window on its own STA thread,
        /// on top of Claude Desktop, and waits for the answer.
        /// </summary>
        public static ProjectLogon AskStandalone(ProjectLogonRequest request)
        {
            ProjectLogon result = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (!stylesEnabled)
                    {
                        stylesEnabled = true;
                        Theme.Init();
                        Application.EnableVisualStyles();
                        UseUpHiddenStartup();
                    }
                    using (var dialog = new LogonDialog(request) { StartPosition = FormStartPosition.CenterScreen, TopMost = true, ShowInTaskbar = true })
                    using (var timer = new System.Windows.Forms.Timer { Interval = (int)AnswerTimeout.TotalMilliseconds })
                    {
                        timer.Tick += (s, e) =>
                        {
                            timer.Stop();
                            Log.Warn("No answer in the Log on window within " + (int)AnswerTimeout.TotalMinutes + " minutes; cancelled.");
                            dialog.DialogResult = DialogResult.Cancel;
                        };
                        timer.Start();
                        if (dialog.ShowDialog() == DialogResult.OK) result = dialog.answer;
                    }
                }
                catch (Exception e) { Log.Error("Log on window: " + e.Message); }
            }) { IsBackground = true, Name = "Log on window" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            return result;
        }
    }

    /// <summary>Small painted icon (theme coloured).</summary>
    internal sealed class IconBox : Control
    {
        readonly string icon;

        public IconBox(string icon)
        {
            this.icon = icon;
            Size = new Size(22, 22);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.UserPaint, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e) => Icons.Draw(e.Graphics, icon, new RectangleF(1, 1, Width - 2, Height - 2), Theme.Current.Accent, 1.8f);
    }

    /// <summary>"Open project" with the recently used projects, like TIA Portal's start page.</summary>
    internal sealed class OpenProjectDialog : Form
    {
        readonly ListView list;
        string chosen;

        OpenProjectDialog(List<string> recent)
        {
            Text = "Open project";
            Font = Theme.Font(9f);
            AutoScaleMode = AutoScaleMode.None;   // Theme.ScaleToScreen, once the controls are there
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(760, 380);
            MinimumSize = new Size(520, 300);
            MinimizeBox = false;
            ShowIcon = false;

            var title = new Label { Text = "Recently used", Dock = DockStyle.Top, Height = 34, Font = Theme.Semibold(11f), TextAlign = ContentAlignment.MiddleLeft };
            list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Nonclickable };
            list.Columns.Add("Project", 220);
            list.Columns.Add("Path", 500);
            CellTips.Attach(list);
            foreach (var path in recent)
            {
                var exists = File.Exists(path);
                var item = new ListViewItem(new[] { Path.GetFileName(path), Path.GetDirectoryName(path) + (exists ? "" : "   (not found)") }) { Tag = path };
                if (!exists) item.ForeColor = Color.FromArgb(120, 120, 120);
                list.Items.Add(item);
            }
            if (list.Items.Count > 0) list.Items[0].Selected = true;
            list.DoubleClick += (s, e) => OpenSelected();
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.LeftToRight, Padding = new Padding(0, 10, 0, 0) };
            Button B(string text, EventHandler click, bool primary = false)
            {
                var b = new Button { Text = text, AutoSize = true, MinimumSize = new Size(96, 30), Margin = new Padding(0, 0, 8, 0), Tag = primary ? "primary" : null };
                b.Click += click;
                return b;
            }
            var open = B("Open", (s, e) => OpenSelected(), primary: true);
            buttons.Controls.Add(open);
            buttons.Controls.Add(B("Browse...", (s, e) => Browse()));
            buttons.Controls.Add(B("Remove", (s, e) => RemoveSelected()));
            var cancel = B("Cancel", (s, e) => DialogResult = DialogResult.Cancel);
            buttons.Controls.Add(cancel);

            var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 6, 16, 8) };
            body.Controls.Add(list);
            body.Controls.Add(buttons);
            body.Controls.Add(title);
            Controls.Add(body);
            AcceptButton = open;
            CancelButton = cancel;   // Escape

            Theme.ScaleToScreen(this);
            HandleCreated += (s, e) => Theme.ApplyTitleBar(this);
            Load += (s, e) => Theme.Apply(this);
        }

        void OpenSelected()
        {
            if (list.SelectedItems.Count == 0) return;
            var path = (string)list.SelectedItems[0].Tag;
            if (!File.Exists(path))
            {
                MessageBox.Show(this, "The project file was not found:\n" + path, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            chosen = path;
            DialogResult = DialogResult.OK;
        }

        void RemoveSelected()
        {
            if (list.SelectedItems.Count == 0) return;
            var path = (string)list.SelectedItems[0].Tag;
            list.SelectedItems[0].Remove();
            var settings = SetupSettings.Load();
            settings.RecentProjects?.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
            settings.Save();
        }

        void Browse()
        {
            using (var dialog = new OpenFileDialog { Title = "Open TIA Portal project", Filter = "TIA Portal projects (*.ap*)|*.ap*|All files (*.*)|*.*" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                chosen = dialog.FileName;
                DialogResult = DialogResult.OK;
            }
        }

        /// <summary>The chosen project file, or null. Without recently used projects the file dialog opens directly.</summary>
        public static string Choose(IWin32Window owner)
        {
            var recent = SetupSettings.Load().RecentProjects ?? new List<string>();
            if (recent.Count == 0)
            {
                using (var dialog = new OpenFileDialog { Title = "Open TIA Portal project", Filter = "TIA Portal projects (*.ap*)|*.ap*|All files (*.*)|*.*" })
                    return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
            }
            using (var dialog = new OpenProjectDialog(recent))
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.chosen : null;
        }
    }
}
#endif
