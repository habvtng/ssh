// Cửa sổ chính kiểu NeoServer: thanh điều hướng dọc bên trái (Terminal / Giám sát / Tiến trình / Log / Docker / File / Server),
// cột danh sách server, và vùng nội dung. MỖI MỤC là một khu riêng có thanh tab của nó (nhiều phiên terminal, nhiều tab log…).
//   - Chọn server ở cột giữa rồi chuyển mục: server đang chọn được giữ nguyên.
//   - Nhấp đúp server (hoặc nút "Mở…" dưới cột) = mở phiên của MỤC ĐANG XEM.
//   - Giám sát chạy nền sau lần mở đầu tiên: sang mục khác thì vẫn đo và vẫn báo cảnh báo.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using TreSSH.Docker;
using TreSSH.Logs;
using TreSSH.Monitor;
using TreSSH.Term;

namespace TreSSH
{
    public enum Section { Terminal, Monitor, Process, Log, Docker, File }

    public class MainForm : Form
    {
        // Một mục của thanh điều hướng: vùng nội dung + (nếu là mục nhiều phiên) thanh tab riêng.
        class SectionView
        {
            public Panel Root;
            public TabControl Tabs;         // null với Giám sát / File
            public Label Hint;              // dòng hướng dẫn khi chưa có tab nào
            public ToolStrip Toolbar;       // chỉ mục Terminal: Phiên mới / Nhân đôi / Đổi tên / Kết nối lại / Đóng
            public bool NeedsServer;        // có hiện cột danh sách server không
            public string OpenText;         // chữ của nút "Mở…" dưới cột server
            public string NavText;
        }

        static readonly Color NavBack = Color.FromArgb(0x2B, 0x2D, 0x33), NavHover = Color.FromArgb(0x3B, 0x3E, 0x47), NavActive = Color.FromArgb(0x2F, 0x6F, 0xE0);

        readonly PaneControl _left = new PaneControl();
        readonly PaneControl _right = new PaneControl();
        readonly ToolStripStatusLabel _status = new ToolStripStatusLabel("Sẵn sàng");
        readonly ToolStripProgressBar _progress = new ToolStripProgressBar { Visible = false, Width = 180 };
        readonly ListBox _serverList = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None };
        readonly Dictionary<Section, SectionView> _sec = new Dictionary<Section, SectionView>();
        readonly Dictionary<Section, Button> _nav = new Dictionary<Section, Button>();
        readonly Button _btnOpen = new Button { Dock = DockStyle.Bottom, Height = 34, Text = "Mở terminal" };
        List<HostInfo> _hosts;
        SplitContainer _outer, _fileSplit;
        MonitorPage _monitor;
        NotifyIcon _tray;
        CancellationTokenSource _cts;
        Section _current = Section.Terminal;

        // Cho selftest CI
        internal Section CurrentSection { get { return _current; } }
        internal bool ServerColumnVisible { get { return _outer != null && !_outer.Panel1Collapsed; } }
        internal string OpenButtonText { get { return _btnOpen.Text; } }
        internal int TabCount(Section s) { return _sec[s].Tabs == null ? 0 : _sec[s].Tabs.TabCount; }
        internal bool HintVisible(Section s) { return _sec[s].Hint != null && _sec[s].Hint.Visible; }
        internal IList<Button> NavButtons { get { return _nav.Values.ToList(); } }
        internal Button NavButton(Section s) { return _nav[s]; }
        internal void Show(Section s) { ShowSection(s); }
        internal void CloseSelectedTab(Section s) { var t = _sec[s].Tabs; if (t != null) CloseTab(t.SelectedTab); }
        internal static Color ActiveNavColor { get { return NavActive; } }
        internal static Color IdleNavColor { get { return NavBack; } }
        internal string SelectedServerLabel { get { var h = _serverList.SelectedItem as HostInfo; return h == null ? null : h.Display; } }
        internal void SelectServer(int i) { _serverList.SelectedIndex = i; }
        internal Control ServerListControl { get { return _serverList; } }

        public MainForm()
        {
            Text = "Tre SSH";
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { /* chạy không có icon cũng được */ }
            ClientSize = new Size(1200, 700);
            StartPosition = FormStartPosition.CenterScreen;

            _hosts = HostStore.Load();

            // ----- Menu -----
            var menu = new MenuStrip();
            var mServer = new ToolStripMenuItem("&Server");
            mServer.DropDownItems.AddRange(new ToolStripItem[] {
                new ToolStripMenuItem("Mở terminal", null, (s, e) => OpenTerminalForSelected()),
                new ToolStripMenuItem("Giám sát CPU / RAM", null, (s, e) => OpenMonitor()),
                new ToolStripMenuItem("Tiến trình của server đã chọn", null, (s, e) => OpenProcessesForSelected()),
                new ToolStripMenuItem("Theo dõi log file của server đã chọn", null, (s, e) => OpenLogForSelected()),
                new ToolStripMenuItem("Quản lý Docker của server đã chọn", null, (s, e) => OpenDockerForSelected()),
                new ToolStripMenuItem("Quản lý server…", null, (s, e) => ManageHosts()),
                new ToolStripSeparator(),
                new ToolStripMenuItem("Thoát", null, (s, e) => Close()) });
            var mTab = new ToolStripMenuItem("&Tab");
            mTab.DropDownItems.Add(new ToolStripMenuItem("Phiên terminal mới tới server đang chọn", null, (s, e) => OpenTerminalForSelected()) { ShortcutKeys = Keys.Control | Keys.Shift | Keys.T });
            mTab.DropDownItems.Add(new ToolStripMenuItem("Đóng tab hiện tại", null, (s, e) => { var t = _sec[_current].Tabs; if (t != null) RequestClose(t.SelectedTab); }) { ShortcutKeys = Keys.Control | Keys.Shift | Keys.W });
            var mSettings = new ToolStripMenuItem("&Cài đặt");
            mSettings.DropDownItems.Add(new ToolStripMenuItem("Giao diện (Sáng/Tối, màu terminal)…", null, (s, e) => ShowSettings()) { ShortcutKeys = Keys.Control | Keys.Oemcomma });
            var mHelp = new ToolStripMenuItem("&Trợ giúp");
            mHelp.DropDownItems.Add(new ToolStripMenuItem("Hướng dẫn sử dụng", null, (s, e) => ShowHelp()) { Name = "mi-help" });
            mHelp.DropDownItems.Add(new ToolStripMenuItem("Kiểm tra bản mới…", null, (s, e) => CheckForUpdates(true)) { Name = "mi-check-update" });
            var miAuto = new ToolStripMenuItem("Tự kiểm tra khi mở app (mỗi ngày một lần)") { Name = "mi-auto-update", CheckOnClick = true, Checked = ThemeManager.Settings.CheckUpdates };
            miAuto.CheckedChanged += (s, e) => { ThemeManager.Settings.CheckUpdates = miAuto.Checked; ThemeManager.Settings.Save(); };
            mHelp.DropDownItems.Add(miAuto);
            mHelp.DropDownItems.Add(new ToolStripSeparator());
            mHelp.DropDownItems.Add(new ToolStripMenuItem("Phiên bản " + CurrentVersion) { Name = "mi-version", Enabled = false });
            menu.Items.AddRange(new ToolStripItem[] { mServer, mTab, mSettings, mHelp });

            // ----- Các mục -----
            BuildSection(Section.Terminal, "⌨  Terminal", "Mở terminal", true,
                "Chưa có phiên terminal nào.\r\n\r\nChọn một server ở cột bên trái rồi nhấp đúp (hoặc bấm “Mở terminal”).");
            BuildSection(Section.Monitor, "📊  Giám sát", null, false, null);
            BuildSection(Section.Process, "⚙  Tiến trình", "Xem tiến trình", true,
                "Chưa mở danh sách tiến trình nào.\r\n\r\nChọn một server rồi nhấp đúp để xem tiến trình và dừng tiến trình.");
            BuildSection(Section.Log, "📜  Log file", "Theo dõi log", true,
                "Chưa theo dõi log nào.\r\n\r\nChọn một server rồi nhấp đúp, nhập đường dẫn file log và bấm Bắt đầu.");
            BuildSection(Section.Docker, "🐳  Docker", "Quản lý Docker", true,
                "Chưa mở Docker của server nào.\r\n\r\nChọn một server rồi nhấp đúp để quản lý container, image, volume, network.");
            BuildSection(Section.File, "📁  File", null, false, null);

            // ----- Mục File: 2 khung + nút copy -----
            var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 440 };
            split.Panel1.Controls.Add(_left);
            split.Panel2.Controls.Add(_right);
            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(6, 4, 6, 4) };
            var toRight = new Button { Text = "Copy  →", AutoSize = true };
            var toLeft = new Button { Text = "←  Copy", AutoSize = true };
            var cancel = new Button { Text = "Dừng", AutoSize = true, Enabled = false };
            toRight.Click += async (s, e) => await CopySelection(_left, _right, cancel);
            toLeft.Click += async (s, e) => await CopySelection(_right, _left, cancel);
            cancel.Click += (s, e) => { if (_cts != null) _cts.Cancel(); };
            bar.Controls.AddRange(new Control[] { toRight, toLeft, cancel });
            _sec[Section.File].Root.Controls.Add(split);
            _sec[Section.File].Root.Controls.Add(bar);
            _fileSplit = split;

            // ----- Thanh điều hướng dọc -----
            var rail = new Panel { Dock = DockStyle.Left, Width = 140, BackColor = NavBack, Tag = ThemeManager.Skip };   // thanh điều hướng luôn tối, có màu riêng
            var order = new[] { Section.Terminal, Section.Monitor, Section.Process, Section.Log, Section.Docker, Section.File };
            // Add theo thứ tự ngược vì Dock.Top xếp control thêm SAU lên trên.
            var serverBtn = MakeNavButton("🖥  Server", null);
            serverBtn.Name = "nav-Server";
            serverBtn.Dock = DockStyle.Bottom;
            serverBtn.Click += (s, e) => ManageHosts();
            rail.Controls.Add(serverBtn);
            foreach (var sc in order.Reverse())
            {
                var sectionCopy = sc;
                var b = MakeNavButton(_sec[sc].NavText, null);
                b.Name = "nav-" + sc;
                b.Click += (s, e) => ShowSection(sectionCopy);
                _nav[sc] = b;
                rail.Controls.Add(b);
            }

            // ----- Cột danh sách server -----
            var side = new Panel { Dock = DockStyle.Fill };
            var head = new Label { Text = "SERVER", Dock = DockStyle.Top, Height = 26, Padding = new Padding(8, 6, 0, 0),
                                   Font = new Font(Font, FontStyle.Bold), ForeColor = SystemColors.GrayText };
            _btnOpen.Click += (s, e) => OpenForCurrentSection();
            _serverList.DoubleClick += (s, e) => OpenForCurrentSection();
            _serverList.MouseDown += (s, e) =>
            {
                // Chuột phải chọn luôn dòng dưới con trỏ (ListBox mặc định không làm vậy) rồi hiện menu.
                if (e.Button != MouseButtons.Right) return;
                int i = _serverList.IndexFromPoint(e.Location);
                if (i < 0) return;
                _serverList.SelectedIndex = i;
                var m = new ContextMenuStrip();
                m.Items.Add("Mở terminal", null, (a, b) => OpenTerminalForSelected());
                m.Items.Add("Xem tiến trình", null, (a, b) => OpenProcessesForSelected());
                m.Items.Add("Theo dõi log file", null, (a, b) => OpenLogForSelected());
                m.Items.Add("Quản lý Docker", null, (a, b) => OpenDockerForSelected());
                m.Show(_serverList, e.Location);
            };
            _serverList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { OpenForCurrentSection(); e.Handled = true; } };
            // Đổi server đang chọn: nếu mục hiện tại đã có tab của server đó (Tiến trình / Docker) thì chuyển tới luôn.
            _serverList.SelectedIndexChanged += (s, e) => ActivateExistingTabForSelected();
            side.Controls.Add(_serverList);
            side.Controls.Add(head);
            side.Controls.Add(_btnOpen);

            // ----- Ghép: [rail] [cột server | nội dung] -----
            var content = new Panel { Dock = DockStyle.Fill };
            foreach (var sc in order) content.Controls.Add(_sec[sc].Root);
            var outer = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, Panel1MinSize = 170 };
            _outer = outer;
            outer.Panel1.Controls.Add(side);
            outer.Panel2.Controls.Add(content);

            var strip = new StatusStrip();
            strip.Items.Add(_status);
            strip.Items.Add(_progress);

            foreach (var p in new[] { _left, _right })
            {
                p.Status += msg => _status.Text = msg;
                p.Dropped += async (pane, payload, destDir) => await CopyDropped(pane, payload, destDir, cancel);
            }
            RefreshHosts();

            // Thứ tự Add quyết định thứ tự dock: control Add SAU cùng được dock TRƯỚC.
            Controls.Add(outer);
            Controls.Add(rail);
            Controls.Add(strip);
            Controls.Add(menu);
            MainMenuStrip = menu;
            ShowSection(Section.Terminal);
            ThemeManager.Attach(this);
        }

        // ---------- Kiểm tra bản mới ----------

        /// Chỉ Program.Main bật (chạy thật): test/xuất ảnh không được tự gọi ra mạng.
        public static bool AutoUpdateCheck;
        bool _checkingUpdate;

        public static string CurrentVersion
        {
            get { var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version; return v.Major + "." + v.Minor + "." + v.Build; }
        }

        async void CheckForUpdates(bool manual)
        {
            if (_checkingUpdate) return;
            _checkingUpdate = true;
            if (manual) _status.Text = "Đang kiểm tra bản mới…";
            try
            {
                var result = await Task.Run(() => UpdateCore.Evaluate(UpdateCore.Parse(UpdateClient.FetchReleasesJson()), CurrentVersion));
                if (IsDisposed) return;
                ThemeManager.Settings.LastUpdateCheckUtc = DateTime.UtcNow;
                ThemeManager.Settings.Save();
                if (result.State == UpdateState.Available)
                {
                    _status.Text = "Có bản mới " + result.Info.Version;
                    if (manual || ThemeManager.Settings.SkippedVersion != result.Info.Version) OfferUpdate(result.Info);
                }
                else if (manual)
                {
                    var msg = result.State == UpdateState.UpToDate
                        ? "Đang dùng bản " + CurrentVersion + ". Bản phát hành mới nhất cho Windows là " + result.Latest + "."
                        : "Chưa có bản phát hành nào cho Windows trên GitHub.";
                    _status.Text = msg;
                    MessageBox.Show(this, msg, "Kiểm tra bản mới", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception ex)
            {
                // Tự kiểm tra lúc mở app mà mất mạng thì im lặng.
                if (manual && !IsDisposed)
                {
                    _status.Text = "Không kiểm tra được bản mới";
                    MessageBox.Show(this, "Không kiểm tra được bản mới: " + ex.Message, "Kiểm tra bản mới", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally { _checkingUpdate = false; }
        }

        void OfferUpdate(UpdateInfo u)
        {
            using (var f = new UpdateForm(u, CurrentVersion))
            {
                var r = f.ShowDialog(this);
                if (r == DialogResult.Yes && UpdateCore.IsTrusted(u.DownloadUrl))
                {
                    try { System.Diagnostics.Process.Start(u.DownloadUrl); }
                    catch (Exception ex) { MessageBox.Show(this, "Không mở được trình duyệt: " + ex.Message + "\r\n\r\n" + u.DownloadUrl, "Tải bản mới"); }
                }
                else if (r == DialogResult.Ignore) { ThemeManager.Settings.SkippedVersion = u.Version; ThemeManager.Settings.Save(); }
            }
        }

        void ShowSettings()
        {
            using (var f = new SettingsForm()) f.ShowDialog(this);
        }

        internal void ShowSettingsForTest(Action<SettingsForm> inspect)
        {
            using (var f = new SettingsForm())
            {
                f.Shown += (s, e) => { try { inspect(f); } finally { f.Close(); } };
                f.ShowDialog(this);
            }
        }

        static Button MakeNavButton(string text, object unused)
        {
            var b = new Button
            {
                Text = text, Dock = DockStyle.Top, Height = 40, FlatStyle = FlatStyle.Flat, TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(14, 0, 0, 0), BackColor = NavBack, ForeColor = Color.White, UseVisualStyleBackColor = false, TabStop = false,
                Font = new Font("Segoe UI", 10f)
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = NavHover;
            b.FlatAppearance.MouseDownBackColor = NavActive;
            return b;
        }

        // Dựng vùng nội dung của một mục. Mục nhiều phiên có TabControl + dòng hướng dẫn lúc rỗng.
        void BuildSection(Section sec, string navText, string openText, bool needsServer, string hint)
        {
            var v = new SectionView { Root = new Panel { Dock = DockStyle.Fill, Visible = false }, NeedsServer = needsServer, OpenText = openText, NavText = navText };
            if (hint != null)
            {
                v.Tabs = new TabControl { Dock = DockStyle.Fill };
                v.Hint = new Label { Dock = DockStyle.Fill, Text = hint, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText, Font = new Font("Segoe UI", 11f), BackColor = SystemColors.Control };
                var tabs = v.Tabs; var lb = v.Hint;
                Action sync = () => { lb.Visible = tabs.TabCount == 0; tabs.Visible = tabs.TabCount > 0; };
                tabs.ControlAdded += (s, e) => sync();
                tabs.ControlRemoved += (s, e) => { if (IsHandleCreated) BeginInvoke(sync); else sync(); };   // TabCount chỉ cập nhật sau khi gỡ xong
                // Đóng tab: nhấp chuột giữa vào tiêu đề, hoặc chuột phải → Đóng tab.
                tabs.MouseUp += Tabs_MouseUp;
                TabStrip.Style(tabs, DotFor, RequestClose);             // nút × + chấm trạng thái (chỉ terminal có chấm)
                tabs.SelectedIndexChanged += (s, e) =>
                {
                    if (sec != Section.Terminal) return;
                    if (_current == Section.Terminal) FocusSelectedTerminal();
                    SyncServerToSelectedTerminal();
                    UpdateTerminalToolbar();
                };
                tabs.ControlAdded += (s, e) => { if (sec == Section.Terminal) UpdateTerminalToolbar(); };
                tabs.ControlRemoved += (s, e) => { if (sec == Section.Terminal) { if (IsHandleCreated) BeginInvoke((Action)UpdateTerminalToolbar); else UpdateTerminalToolbar(); } };
                v.Root.Controls.Add(tabs);
                v.Root.Controls.Add(lb);
                if (sec == Section.Terminal)
                {
                    v.Toolbar = BuildTerminalToolbar();
                    v.Root.Controls.Add(v.Toolbar);                       // Add SAU cùng → dock trên cùng
                }
                sync();
            }
            _sec[sec] = v;
        }

        void ShowSection(Section sec)
        {
            _current = sec;
            foreach (var kv in _sec) kv.Value.Root.Visible = kv.Key == sec;
            foreach (var kv in _nav)
            {
                bool on = kv.Key == sec;
                kv.Value.BackColor = on ? NavActive : NavBack;
                kv.Value.FlatAppearance.MouseOverBackColor = on ? NavActive : NavHover;
            }
            var v = _sec[sec];
            if (sec == Section.Monitor) EnsureMonitor();
            // Mục cần chọn server thì hiện cột danh sách; Giám sát / File tự có bộ chọn riêng nên ẩn cho rộng chỗ.
            if (_outer != null)
            {
                _outer.Panel1Collapsed = !v.NeedsServer;
                v.Root.PerformLayout();            // mục vừa hiện: phải bố trí xong rồi mới chia đôi khung File
                FixSplitters();
            }
            if (v.OpenText != null) _btnOpen.Text = v.OpenText;
            if (sec == Section.Terminal) FocusSelectedTerminal();
            ActivateExistingTabForSelected();
        }

        // SplitterDistance đặt trong constructor bị WinForms ép lại theo kích thước tạm lúc đó (SplitContainer mặc định rất nhỏ),
        // nên cột chỉ còn ~130px → nút bị cắt. Phải đặt SAU khi form có kích thước thật.
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FixSplitters();
            if (AutoUpdateCheck && UpdateCore.ShouldAutoCheck(ThemeManager.Settings.CheckUpdates, ThemeManager.Settings.LastUpdateCheckUtc, DateTime.UtcNow))
                CheckForUpdates(false);
        }

        void FixSplitters()
        {
            try
            {
                if (_outer != null && !_outer.Panel1Collapsed) _outer.SplitterDistance = Math.Max(_outer.Panel1MinSize, Math.Min(210, _outer.Width / 3));
                if (_fileSplit != null && _fileSplit.Width > 200) _fileSplit.SplitterDistance = _fileSplit.Width / 2;
            }
            catch (InvalidOperationException) { /* kích thước chưa đủ — giữ mặc định */ }
        }

        internal void FixSplittersForTest() { FixSplitters(); }

        void RefreshHosts()
        {
            _serverList.Items.Clear();
            foreach (var h in _hosts) _serverList.Items.Add(h);
            _left.SetHosts(_hosts);
            _right.SetHosts(_hosts);
            if (_monitor != null) _monitor.SetHosts(_hosts);
        }

        HostInfo SelectedHostOrHint()
        {
            var h = _serverList.SelectedItem as HostInfo;
            if (h == null) _status.Text = _hosts.Count == 0 ? "Chưa có server — bấm “Server” ở thanh bên trái để thêm." : "Chọn một server ở cột bên trái trước.";
            return h;
        }

        /// Nhấp đúp / Enter / nút "Mở…": mở phiên của MỤC ĐANG XEM cho server đang chọn.
        void OpenForCurrentSection()
        {
            switch (_current)
            {
                case Section.Terminal: OpenTerminalForSelected(); break;
                case Section.Process: OpenProcessesForSelected(); break;
                case Section.Log: OpenLogForSelected(); break;
                case Section.Docker: OpenDockerForSelected(); break;
            }
        }

        void ActivateExistingTabForSelected()
        {
            var h = _serverList.SelectedItem as HostInfo;
            var tabs = _sec[_current].Tabs;
            if (h == null || tabs == null) return;
            if (_current != Section.Process && _current != Section.Docker) return;     // các mục nhiều phiên khác: mỗi lần mở là tab mới
            var ex = FindTab(_current, h.Id);
            if (ex != null && tabs.SelectedTab != ex) tabs.SelectedTab = ex;
        }

        TabPage FindTab(Section sec, string hostId)
        {
            var tabs = _sec[sec].Tabs;
            foreach (TabPage p in tabs.TabPages)
            {
                var pp = p.Tag as ProcessPage; if (pp != null && pp.ServerId == hostId) return p;
                var dp = p.Tag as DockerPage; if (dp != null && dp.ServerId == hostId) return p;
            }
            return null;
        }

        void AddTab(Section sec, TabPage page)
        {
            var tabs = _sec[sec].Tabs;
            tabs.TabPages.Add(page);
            ShowSection(sec);
            tabs.SelectedTab = page;
        }

        // ---------- Giám sát ----------

        void EnsureMonitor()
        {
            if (_monitor != null) return;
            _monitor = new MonitorPage { Dock = DockStyle.Fill };
            _monitor.AlertRaised += OnAlert;
            _monitor.ProcessesRequested += OpenProcesses;
            _sec[Section.Monitor].Root.Controls.Add(_monitor);
            _monitor.SetHosts(_hosts);
            _status.Text = "Đang đo CPU/RAM " + _hosts.Count + " server";
        }

        void OpenMonitor() { ShowSection(Section.Monitor); }

        // ---------- Tiến trình ----------

        void OpenProcessesForSelected()
        {
            var h = SelectedHostOrHint();
            if (h != null) OpenProcesses(h);
        }

        void OpenProcesses(HostInfo h)
        {
            // Mỗi server một tab: mở lại thì chuyển tới tab cũ thay vì tạo thêm kết nối.
            var existing = FindTab(Section.Process, h.Id);
            if (existing != null) { ShowSection(Section.Process); _sec[Section.Process].Tabs.SelectedTab = existing; return; }

            ProcessClient client;
            try { client = new ProcessClient(SshAuth.Build(h)); }
            catch (Exception ex) { MessageBox.Show("Không dựng được thông tin đăng nhập: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            var page = new TabPage("⚙ " + h.Display) { Padding = new Padding(0) };
            var view = new ProcessPage(h.Display, client) { ServerId = h.Id };
            page.Tag = view;
            page.Controls.Add(view);
            AddTab(Section.Process, page);
            _status.Text = "Đã mở danh sách tiến trình của " + h.Display;
        }

        /// Cho --render-preview: mở tab log của server đầu tiên (không kết nối cho tới khi bấm Bắt đầu).
        internal void PreviewOpenLog()
        {
            if (_serverList.Items.Count == 0) return;
            _serverList.SelectedIndex = 0;
            OpenLogForSelected();
        }

        // ---------- Docker ----------

        void OpenDockerForSelected()
        {
            var h = SelectedHostOrHint();
            if (h != null) OpenDocker(h);
        }

        void OpenDocker(HostInfo h)
        {
            // Mỗi server một tab Docker (mở lại thì chuyển tới tab cũ, khỏi tạo thêm kết nối).
            var existing = FindTab(Section.Docker, h.Id);
            if (existing != null) { ShowSection(Section.Docker); _sec[Section.Docker].Tabs.SelectedTab = existing; return; }

            Renci.SshNet.ConnectionInfo ci;
            try { ci = SshAuth.Build(h); }
            catch (Exception ex) { MessageBox.Show("Không dựng được thông tin đăng nhập: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            var page = new TabPage("🐳 " + h.Display) { Padding = new Padding(0) };
            var view = new DockerPage(h.Display, new DockerClient(ci)) { ServerId = h.Id };
            // "Xem log" → mục Log chạy `docker logs -f`; "Vào shell" → mục Terminal tự gõ `docker exec -it … sh`.
            view.LogRequested += (c, sudo) => OpenDockerLog(h, c, sudo);
            view.ShellRequested += (c, sudo) => OpenTerminal(h, DockerCmd.ExecShellInput(c.Id, sudo));
            page.Tag = view;
            page.Controls.Add(view);
            AddTab(Section.Docker, page);
            _status.Text = "Đã mở Docker của " + h.Display;
        }

        void OpenDockerLog(HostInfo h, DockerContainer c, bool sudo)
        {
            Renci.SshNet.ConnectionInfo ci;
            try { ci = SshAuth.Build(h); }
            catch (Exception ex) { MessageBox.Show("Không dựng được thông tin đăng nhập: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            var id = c.Id;
            var page = new TabPage("📜 " + c.Name + " — " + h.Display) { Padding = new Padding(0) };
            var view = new LogPage(h.Display, h.Id, ci, "docker logs " + c.Name, n => DockerCmd.LogsFollow(id, n, sudo));
            page.Controls.Add(view);
            AddTab(Section.Log, page);
            view.StartNow();
        }

        // ---------- Theo dõi log file ----------

        void OpenLogForSelected()
        {
            var h = SelectedHostOrHint();
            if (h != null) OpenLog(h);
        }

        void OpenLog(HostInfo h)
        {
            // Mỗi lần mở là một tab mới: theo dõi nhiều file (nginx error + access, syslog…) cùng lúc.
            Renci.SshNet.ConnectionInfo ci;
            try { ci = SshAuth.Build(h); }
            catch (Exception ex) { MessageBox.Show("Không dựng được thông tin đăng nhập: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            var page = new TabPage("📜 " + h.Display) { Padding = new Padding(0) };
            var view = new LogPage(h.Display, h.Id, ci);
            page.Controls.Add(view);
            AddTab(Section.Log, page);
            view.PathBox.Focus();
            _status.Text = "Nhập đường dẫn file log rồi bấm Bắt đầu (Enter)";
        }

        // ---------- Thông báo cảnh báo (khay hệ thống) ----------

        void EnsureTray()
        {
            if (_tray != null) return;
            _tray = new NotifyIcon { Icon = Icon ?? SystemIcons.Warning, Text = "Tre SSH — giám sát", Visible = true };
            // Bấm vào thông báo → đưa cửa sổ lên và mở tab Giám sát.
            _tray.BalloonTipClicked += (s, e) =>
            {
                Show();
                if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                Activate();
                OpenMonitor();
            };
            _tray.MouseClick += (s, e) => { Show(); if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal; Activate(); };
        }

        void OnAlert(AlertEvent ev)
        {
            EnsureTray();
            bool fired = ev.Kind == AlertKind.Fired;
            _status.Text = (fired ? "⚠ " : "✔ ") + ev.HostName + ": " + ev.Message;
            // Giới hạn độ dài: Windows cắt thông báo bóng ở ~255 ký tự.
            var msg = ev.Message.Length > 200 ? ev.Message.Substring(0, 199) + "…" : ev.Message;
            _tray.ShowBalloonTip(fired ? 12000 : 5000, (fired ? "⚠ Cảnh báo — " : "✔ Đã ổn — ") + ev.HostName, msg,
                                 fired ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }

        void ManageHosts()
        {
            using (var f = new HostsForm(_hosts))
            {
                f.ShowDialog(this);
                _hosts = f.Hosts;
            }
            RefreshHosts();
        }

        // ---------- Terminal ----------

        void OpenTerminalForSelected()
        {
            var h = _serverList.SelectedItem as HostInfo;
            if (h == null)
            {
                if (_hosts.Count == 0) { ManageHosts(); return; }
                _status.Text = "Chọn một server ở cột bên trái trước.";
                return;
            }
            OpenTerminal(h);
        }

        /// Một phiên terminal = một TabPage; Tag trỏ tới đây để tab biết server / số thứ tự / tên tự đặt.
        class TermPage
        {
            public HostInfo Host;
            public int Number;
            public string Custom;
            public string ServerTitle;
            public TerminalTab Term;
        }

        readonly Dictionary<string, int> _termCounter = new Dictionary<string, int>();

        /// Hỏi xác nhận trước khi ngắt phiên đang chạy. Test gán hàm này để khỏi hiện hộp thoại thật.
        internal Func<string, bool> ConfirmKill;
        bool Confirm(string msg)
        {
            if (ConfirmKill != null) return ConfirmKill(msg);
            return MessageBox.Show(this, msg, "Tre SSH", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        internal TabControl TerminalTabs { get { return _sec[Section.Terminal].Tabs; } }
        internal ToolStrip TerminalToolbar { get { return _sec[Section.Terminal].Toolbar; } }

        TermPage TermOf(TabPage p) { return p == null ? null : p.Tag as TermPage; }
        TabPage SelectedTermPage() { var t = TerminalTabs; return t == null ? null : t.SelectedTab; }

        Color? DotFor(TabPage p)
        {
            var tp = TermOf(p);
            if (tp == null) return null;
            switch (tp.Term.State)
            {
                case TermState.Connecting: return Color.FromArgb(0xF0, 0xA0, 0x30);
                case TermState.Connected: return Color.FromArgb(0x2E, 0xA0, 0x43);
                case TermState.Failed: return Color.FromArgb(0xD9, 0x53, 0x4F);
                default: return Color.FromArgb(0x90, 0x90, 0x90);
            }
        }

        void RefreshTermText(TabPage page)
        {
            var tp = TermOf(page);
            if (tp == null) return;
            page.Text = TermNaming.Text(tp.Host.Display, tp.Number, tp.Custom, tp.ServerTitle);
            page.ToolTipText = page.Text + "  (" + tp.Host.Username + "@" + tp.Host.Host + ":" + tp.Host.Port + ")";
            var t = TerminalTabs; if (t != null) t.Invalidate();
        }

        void OpenTerminal(HostInfo h, string startupInput = null)
        {
            int n; _termCounter.TryGetValue(h.Id, out n); n++; _termCounter[h.Id] = n;
            var page = new TabPage { Padding = new Padding(0) };
            var term = new TerminalTab(h) { StartupInput = startupInput };
            var tp = new TermPage { Host = h, Number = n, Term = term };
            page.Tag = tp;
            // Server đặt tiêu đề (vd "root@web01: ~") → hiện sau tên phiên, trừ khi người dùng đã tự đặt tên.
            term.TitleChanged += t => { tp.ServerTitle = t; RefreshTermText(page); };
            term.StateChanged += () => { var tt = TerminalTabs; if (tt != null) tt.Invalidate(); UpdateTerminalToolbar(); };
            page.Controls.Add(term);
            RefreshTermText(page);
            AddTab(Section.Terminal, page);
            term.Start();
            term.View.Focus();
            _status.Text = "Đã mở terminal " + page.Text;
        }

        internal void OpenTerminalForTest(HostInfo h) { OpenTerminal(h); }

        void FocusSelectedTerminal()
        {
            var tabs = _sec[Section.Terminal].Tabs;
            var page = tabs == null ? null : tabs.SelectedTab;
            if (page == null) return;
            foreach (Control c in page.Controls)
            {
                var t = c as TerminalTab;
                if (t != null) { t.View.Focus(); return; }
            }
        }

        /// Chọn tab phiên của server nào thì cột server nhảy theo server đó.
        void SyncServerToSelectedTerminal()
        {
            var tp = TermOf(SelectedTermPage());
            if (tp == null) return;
            for (int i = 0; i < _serverList.Items.Count; i++)
            {
                var h = _serverList.Items[i] as HostInfo;
                if (h != null && h.Id == tp.Host.Id) { if (_serverList.SelectedIndex != i) _serverList.SelectedIndex = i; return; }
            }
        }

        ToolStrip BuildTerminalToolbar()
        {
            var ts = new ToolStrip { Dock = DockStyle.Top, GripStyle = ToolStripGripStyle.Hidden, Name = "term-toolbar" };
            ToolStripButton Btn(string name, string text, string tip, EventHandler click)
            {
                var b = new ToolStripButton(text) { Name = name, ToolTipText = tip, DisplayStyle = ToolStripItemDisplayStyle.Text };
                b.Click += click;
                return b;
            }
            ts.Items.Add(Btn("tb-new", "＋ Phiên mới", "Mở phiên terminal mới tới server đang chọn (Ctrl+Shift+T)", (s, e) => OpenTerminalForSelected()));
            ts.Items.Add(Btn("tb-dup", "⧉ Nhân đôi", "Mở phiên mới tới cùng server với tab đang chọn", (s, e) => DuplicateSelectedTerminal()));
            ts.Items.Add(Btn("tb-rename", "✎ Đổi tên", "Đặt tên cho phiên đang chọn", (s, e) => RenameTerminal(SelectedTermPage())));
            ts.Items.Add(Btn("tb-reconnect", "↻ Kết nối lại", "Nối lại phiên đã thoát hoặc bị lỗi (hoặc nhấn Enter trong terminal)", (s, e) => ReconnectTerminal(SelectedTermPage())));
            ts.Items.Add(new ToolStripSeparator());
            ts.Items.Add(Btn("tb-close", "✕ Đóng phiên", "Đóng (kill) phiên đang chọn (Ctrl+Shift+W)", (s, e) => RequestClose(SelectedTermPage())));
            ts.Items.Add(Btn("tb-closeothers", "Đóng các phiên khác", "Đóng mọi phiên trừ phiên đang chọn", (s, e) => CloseOtherTerminals(SelectedTermPage())));
            return ts;
        }

        void UpdateTerminalToolbar()
        {
            var ts = _sec.ContainsKey(Section.Terminal) ? _sec[Section.Terminal].Toolbar : null;
            var tabs = TerminalTabs;
            if (ts == null || tabs == null) return;
            var tp = TermOf(tabs.SelectedTab);
            bool has = tp != null;
            ts.Items["tb-dup"].Enabled = has;
            ts.Items["tb-rename"].Enabled = has;
            ts.Items["tb-close"].Enabled = has;
            ts.Items["tb-closeothers"].Enabled = has && tabs.TabCount > 1;
            ts.Items["tb-reconnect"].Enabled = has && (tp.Term.State == TermState.Ended || tp.Term.State == TermState.Failed);
        }

        void DuplicateSelectedTerminal()
        {
            var tp = TermOf(SelectedTermPage());
            if (tp != null) OpenTerminal(tp.Host);
        }

        void ReconnectTerminal(TabPage page)
        {
            var tp = TermOf(page);
            if (tp == null) return;
            if (tp.Term.State == TermState.Ended || tp.Term.State == TermState.Failed) { tp.Term.Reconnect(); tp.Term.View.Focus(); }
        }

        void RenameTerminal(TabPage page)
        {
            var tp = TermOf(page);
            if (tp == null) return;
            var cur = TermNaming.Name(tp.Host.Display, tp.Number, tp.Custom);
            var name = PromptForm.Ask(this, "Đổi tên phiên", "Tên phiên (để trống = tên mặc định):", cur);
            if (name == null) return;
            tp.Custom = name.Trim().Length == 0 ? null : name.Trim();
            RefreshTermText(page);
        }

        internal void RenameTerminalForTest(TabPage page, string name) { var tp = TermOf(page); if (tp != null) { tp.Custom = string.IsNullOrWhiteSpace(name) ? null : name.Trim(); RefreshTermText(page); } }

        void Tabs_MouseUp(object sender, MouseEventArgs e)
        {
            var tabs = (TabControl)sender;
            for (int i = 0; i < tabs.TabPages.Count; i++)
            {
                if (!tabs.GetTabRect(i).Contains(e.Location)) continue;
                var page = tabs.TabPages[i];
                if (e.Button == MouseButtons.Middle) { RequestClose(page); }
                else if (e.Button == MouseButtons.Right)
                {
                    var m = new ContextMenuStrip();
                    var tp = TermOf(page);
                    if (tp != null)
                    {
                        m.Items.Add("Đổi tên…", null, (s, a) => RenameTerminal(page));
                        m.Items.Add("Phiên mới tới server này", null, (s, a) => OpenTerminal(tp.Host));
                        if (tp.Term.State == TermState.Ended || tp.Term.State == TermState.Failed) m.Items.Add("Kết nối lại", null, (s, a) => ReconnectTerminal(page));
                        m.Items.Add(new ToolStripSeparator());
                    }
                    m.Items.Add("Đóng tab", null, (s, a) => RequestClose(page));
                    if (tp != null && tabs.TabCount > 1) m.Items.Add("Đóng các phiên khác…", null, (s, a) => CloseOtherTerminals(page));
                    m.Show(tabs, e.Location);
                }
                return;
            }
        }

        /// Đóng tab có hỏi xác nhận nếu là phiên terminal ĐANG kết nối (đóng = ngắt shell và tiến trình trong phiên).
        void RequestClose(TabPage page)
        {
            if (page == null) return;
            var tp = TermOf(page);
            if (tp != null && tp.Term.State == TermState.Connected &&
                !Confirm("Đóng phiên \"" + page.Text + "\"?\r\n\r\nShell và mọi tiến trình đang chạy trong phiên sẽ bị ngắt (server gửi SIGHUP). Các phiên khác không bị ảnh hưởng."))
                return;
            CloseTab(page);
        }

        void CloseOtherTerminals(TabPage keep)
        {
            var tabs = TerminalTabs;
            if (tabs == null || keep == null) return;
            var others = tabs.TabPages.Cast<TabPage>().Where(p => p != keep && TermOf(p) != null).ToList();
            if (others.Count == 0) return;
            int live = others.Count(p => TermOf(p).Term.State == TermState.Connected);
            if (live > 0 && !Confirm("Đóng " + others.Count + " phiên khác?\r\n\r\n" + live + " phiên đang kết nối — shell và tiến trình trong đó sẽ bị ngắt (server gửi SIGHUP).")) return;
            foreach (var p in others) CloseTab(p);
            tabs.SelectedTab = keep;
        }

        /// Đóng tab KHÔNG hỏi (dùng nội bộ / test). Giao diện dùng RequestClose.
        void CloseTab(TabPage page)
        {
            if (page == null) return;
            var tabs = page.Parent as TabControl;
            if (tabs == null) return;
            int idx = tabs.TabPages.IndexOf(page);
            tabs.TabPages.Remove(page);
            page.Dispose();                                             // dừng phiên SSH + timer → server đóng kênh, shell nhận SIGHUP
            if (tabs.TabPages.Count > 0) tabs.SelectedIndex = Math.Max(0, Math.Min(idx - 1, tabs.TabPages.Count - 1));
        }

        internal void RequestCloseForTest(TabPage p) { RequestClose(p); }
        internal TerminalView TerminalViewAt(int i) { return TermOf(TerminalTabs.TabPages[i]).Term.View; }
        internal TermState TermStateAt(int i) { return TermOf(TerminalTabs.TabPages[i]).Term.State; }
        internal void DebugSetStateAt(int i, TermState st) { TermOf(TerminalTabs.TabPages[i]).Term.DebugSetState(st); }
        internal void CloseOthersForTest(TabPage keep) { CloseOtherTerminals(keep); }
        internal int ConnectedTerminalCount()
        {
            var tabs = TerminalTabs;
            return tabs == null ? 0 : tabs.TabPages.Cast<TabPage>().Count(p => TermOf(p) != null && TermOf(p).Term.State == TermState.Connected);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            int live = ConnectedTerminalCount();
            if (live > 0 && e.CloseReason != CloseReason.WindowsShutDown && e.CloseReason != CloseReason.TaskManagerClosing &&
                !Confirm("Còn " + live + " phiên terminal đang kết nối.\r\n\r\nThoát sẽ ngắt tất cả (shell và tiến trình trong phiên nhận SIGHUP). Thoát?"))
            {
                e.Cancel = true;
                return;
            }
            base.OnFormClosing(e);
            // Bắt buộc gỡ icon khay, nếu không nó nằm lại ở khay hệ thống đến khi rê chuột qua.
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            foreach (var v in _sec.Values)
                if (v.Tabs != null) foreach (var p in v.Tabs.TabPages.Cast<TabPage>().ToList()) p.Dispose();
            if (_monitor != null) { _monitor.Dispose(); _monitor = null; }
        }

        void ShowHelp()
        {
            MessageBox.Show(
                "THANH BÊN TRÁI: chọn mục Terminal / Giám sát / Tiến trình / Log file / Docker / File. Mỗi mục là một khu riêng có thanh tab riêng.\r\n" +
                "Chọn server ở cột danh sách rồi nhấp đúp (hoặc bấm nút “Mở…” dưới cột): mở phiên của mục đang xem. Đổi mục thì server đang chọn được giữ nguyên.\r\n" +
                "Tab: chuột giữa hoặc chuột phải vào tiêu đề tab để đóng. “Server” ở đáy thanh bên: thêm/sửa/xóa server.\r\n\r\n" +
                "TERMINAL\r\n" +
                "  Ctrl+Shift+C / Ctrl+Shift+V   copy / dán      (hoặc Ctrl+Insert / Shift+Insert)\r\n" +
                "  Chuột phải                    có chọn chữ → copy, không thì dán\r\n" +
                "  Lăn chuột / Shift+PageUp      xem lại lịch sử\r\n" +
                "  Ctrl + lăn chuột (hoặc Ctrl +/-)  đổi cỡ chữ\r\n" +
                "  Mất kết nối: nhấn Enter để kết nối lại.\r\n\r\n" +
                "GIÁM SÁT: đo CPU/RAM/mạng/đĩa của mọi server theo chu kỳ 2–30 giây, có biểu đồ và cảnh báo vượt ngưỡng.\r\n" +
                "  Sau lần mở đầu tiên, giám sát chạy NỀN: sang mục khác vẫn đo và vẫn báo cảnh báo. Cần server Linux (đọc /proc).\r\n\r\n" +
                "FILE: mỗi khung chọn \"Máy này\" hoặc một server, kéo–thả để copy.\r\n" +
                "  Thả lên thư mục = copy vào trong. Kéo thẳng từ Explorer vào khung server để upload.\r\n\r\n" +
                "Dữ liệu server: " + HostStore.Dir + "\r\n" +
                "Mật khẩu mã hóa bằng DPAPI theo tài khoản Windows hiện tại.",
                "Hướng dẫn", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Nút Copy →: lấy các mục đang chọn ở khung nguồn.
        async Task CopySelection(PaneControl from, PaneControl to, Button cancelBtn)
        {
            if (from.Source == null || to.Source == null) { _status.Text = "Chọn nguồn cho cả hai khung trước."; return; }
            var items = from.SelectedItems();
            if (items.Count == 0) { _status.Text = "Chọn file/thư mục cần copy ở khung nguồn."; return; }

            var payload = new DragPayload { From = from };
            foreach (var it in items)
            {
                payload.Paths.Add(from.Source.Combine(from.CurrentPath, it.Name));
                payload.Names.Add(it.Name);
            }
            await CopyDropped(to, payload, to.CurrentPath, cancelBtn);
        }

        // Copy thật: nguồn có thể là khung kia, hoặc file kéo từ Explorer (From == null → máy này).
        async Task CopyDropped(PaneControl to, DragPayload payload, string destDir, Button cancelBtn)
        {
            if (to.Source == null) return;
            if (to.Source.IsLocal && destDir == LocalSource.Drives)
            {
                _status.Text = "Mở một ổ đĩa/thư mục ở khung đích trước đã.";
                return;
            }

            IFileSource src = payload.From != null ? payload.From.Source : new LocalSource();
            bool disposeSrc = payload.From == null;
            IFileSource dst = to.Source;

            _cts = new CancellationTokenSource();
            cancelBtn.Enabled = true;
            _progress.Visible = true;
            _progress.Value = 0;

            var report = new Progress<string>(m => _status.Text = m);
            var pct = new Progress<int>(v => _progress.Value = Math.Max(0, Math.Min(100, v)));
            var ct = _cts.Token;
            var paths = payload.Paths;
            var names = payload.Names;

            try
            {
                var res = await Task.Run(() =>
                {
                    var all = new TransferResult();
                    for (int i = 0; i < paths.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        string sp = paths[i], nm = names[i];
                        ((IProgress<string>)report).Report("⏳ Đang copy \"" + nm + "\"…");

                        long total = Transfer.Measure(src, sp);
                        var r = Transfer.Copy(src, sp, dst, destDir, nm, total, (done, tot) =>
                        {
                            if (tot > 0) ((IProgress<int>)pct).Report((int)(done * 100 / tot));
                            ((IProgress<string>)report).Report(
                                "⏳ \"" + nm + "\" — " + Transfer.FormatSize(done) + " / " + Transfer.FormatSize(tot));
                        }, ct);
                        all.Files += r.Files;
                        all.Bytes += r.Bytes;
                    }
                    return all;
                }, ct);

                _status.Text = "✓ Xong — " + res.Files + " tệp, " + Transfer.FormatSize(res.Bytes);
                await to.Reload();
            }
            catch (OperationCanceledException)
            {
                _status.Text = "Đã dừng theo yêu cầu.";
                await to.Reload();
            }
            catch (Exception ex)
            {
                _status.Text = "Lỗi copy: " + ex.Message;
                MessageBox.Show(ex.Message, "Lỗi copy", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (disposeSrc) src.Dispose();
                _progress.Visible = false;
                cancelBtn.Enabled = false;
                _cts.Dispose();
                _cts = null;
            }
        }
    }
}
