// Tab "Docker" của một server: Container / Image / Volume / Network; chạy–dừng–khởi động lại–tạm dừng–xóa, xem log, vào shell,
// inspect, pull. Mọi thao tác phá hoại (dừng, khởi động lại, xóa) đều hỏi xác nhận NÊU TÊN từng mục, nút mặc định là "Không".
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace TreSSH.Docker
{
    public class DockerPage : Panel
    {
        // ---------- Lưới dùng chung cho 4 danh sách ----------
        class Grid<T>
        {
            public ListView Lv;
            public string[] Cols;
            public Func<T, string>[] Cell;
            public Func<T, IComparable>[] SortKey;
            public Func<T, string> Key;
            public Func<T, Color?> Fore;
            public Func<T, string> SearchText;
            public int SortCol; public bool Desc;
            public List<T> Shown = new List<T>();      // thứ tự đang hiển thị (đã lọc + sắp xếp)

            public void Fill(IEnumerable<T> all, string filter)
            {
                var selKeys = new HashSet<string>(Selected().Select(Key));
                string topKey = null;
                try { if (Lv.TopItem != null && Lv.TopItem.Tag is T) topKey = Key((T)Lv.TopItem.Tag); } catch { }

                IEnumerable<T> q = all;
                if (!string.IsNullOrWhiteSpace(filter))
                    q = q.Where(x => SearchText(x).IndexOf(filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
                var key = SortKey[Math.Min(SortCol, SortKey.Length - 1)];
                // Thứ cấp theo tên khóa để thứ tự ổn định khi nhiều dòng bằng nhau
                q = (Desc ? q.OrderByDescending(key) : q.OrderBy(key)).ThenBy(x => Key(x), StringComparer.OrdinalIgnoreCase);
                Shown = q.ToList();

                Lv.BeginUpdate();
                try
                {
                    Lv.Items.Clear();
                    ListViewItem topItem = null;
                    foreach (var x in Shown)
                    {
                        var cells = Cell.Select(f => f(x)).ToArray();
                        var it = new ListViewItem(cells[0]) { Tag = x };
                        for (int i = 1; i < cells.Length; i++) it.SubItems.Add(cells[i]);
                        var c = Fore == null ? (Color?)null : Fore(x);
                        if (c.HasValue) it.ForeColor = c.Value;
                        Lv.Items.Add(it);
                        if (selKeys.Contains(Key(x))) it.Selected = true;
                        if (topKey != null && Key(x) == topKey) topItem = it;
                    }
                    if (topItem != null) { try { Lv.TopItem = topItem; } catch { } }
                }
                finally { Lv.EndUpdate(); }
                for (int i = 0; i < Cols.Length; i++) Lv.Columns[i].Text = Cols[i] + (i == SortCol ? (Desc ? " ▼" : " ▲") : "");
            }

            public List<T> Selected()
            {
                var l = new List<T>();
                foreach (ListViewItem it in Lv.SelectedItems) if (it.Tag is T) l.Add((T)it.Tag);
                return l;
            }
        }

        static ListView NewList()
        {
            var lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = true, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Clickable };
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(lv, true, null);
            return lv;
        }

        static Color Gray { get { return ThemeManager.Dim; } }
        static Color Orange { get { return ThemeManager.Warn; } }
        static Color Red { get { return ThemeManager.Err; } }
        static Color Green { get { return ThemeManager.Ok; } }

        readonly string _server;
        readonly DockerClient _client;
        readonly Grid<DockerContainer> _gC = new Grid<DockerContainer>();
        readonly Grid<DockerImage> _gI = new Grid<DockerImage>();
        readonly Grid<DockerVolume> _gV = new Grid<DockerVolume>();
        readonly Grid<DockerNetwork> _gN = new Grid<DockerNetwork>();
        DockerSnapshot _snap = new DockerSnapshot();

        readonly TextBox _filter = new TextBox { Width = 200 };
        readonly CheckBox _auto = new CheckBox { Text = "Tự làm mới (5s)", Checked = true, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly CheckBox _stats = new CheckBox { Text = "CPU/RAM", Checked = true, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly CheckBox _sudo = new CheckBox { Text = "sudo", AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly Label _summary = new Label { AutoSize = true, Padding = new Padding(10, 6, 0, 0), ForeColor = SystemColors.GrayText };
        readonly Label _banner = new Label { Dock = DockStyle.Top, Visible = false, AutoSize = false, Height = 44, Padding = new Padding(10, 6, 10, 4), ForeColor = Red, BackColor = Color.FromArgb(0xFF, 0xEE, 0xEE) };
        readonly Label _status = new Label { Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
        readonly TabControl _sub = new TabControl { Dock = DockStyle.Fill };
        readonly Timer _timer = new Timer { Interval = 5000 };

        readonly Button _bStart = Btn("▶ Chạy"), _bStop = Btn("■ Dừng"), _bRestart = Btn("↻ Khởi động lại"), _bPause = Btn("‖ Tạm dừng"), _bUnpause = Btn("▷ Bỏ tạm dừng"),
                        _bLog = Btn("Log"), _bShell = Btn("Shell"), _bInspect = Btn("Chi tiết"), _bRemove = Btn("Xóa…");
        readonly Button _bPull = Btn("⬇ Pull image…"), _bRmImage = Btn("Xóa image…"), _bRmVolume = Btn("Xóa volume…");

        bool _busy, _refreshing, _disposed;
        public string ServerId { get; set; }

        /// Người dùng bấm Log / Shell — cửa sổ chính mở tab tương ứng. Tham số thứ hai: có đang bật sudo không.
        public event Action<DockerContainer, bool> LogRequested;
        public event Action<DockerContainer, bool> ShellRequested;

        // Để selftest CI kiểm tra.
        internal Control ToolbarPanel { get; private set; }
        internal ListView ContainerList { get { return _gC.Lv; } }
        internal ListView ImageList { get { return _gI.Lv; } }
        internal TextBox FilterBox { get { return _filter; } }
        internal TabControl SubTabs { get { return _sub; } }
        internal Button StartButton { get { return _bStart; } }
        internal Button StopButton { get { return _bStop; } }
        internal Button PauseButton { get { return _bPause; } }
        internal Button UnpauseButton { get { return _bUnpause; } }
        internal Button LogButton { get { return _bLog; } }
        internal Button ShellButton { get { return _bShell; } }
        internal Button RemoveButton { get { return _bRemove; } }
        internal Label Banner { get { return _banner; } }
        internal string SummaryText { get { return _summary.Text; } }

        static Button Btn(string text) { return new Button { Text = text, AutoSize = true, Enabled = false }; }

        public DockerPage(string serverName, DockerClient client)
        {
            _server = serverName; _client = client;
            Dock = DockStyle.Fill;

            // ----- Thanh công cụ chung -----
            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 4, 8, 0), WrapContents = true };
            var refresh = new Button { Text = "Làm mới", AutoSize = true };
            refresh.Click += async (s, e) => await RefreshAsync();
            bar.Controls.Add(refresh);
            bar.Controls.Add(_auto); bar.Controls.Add(_stats); bar.Controls.Add(_sudo);
            bar.Controls.Add(new Label { Text = "Lọc:", AutoSize = true, Padding = new Padding(10, 6, 2, 0) });
            bar.Controls.Add(_filter);
            bar.Controls.Add(_summary);
            ToolbarPanel = bar;
            new ToolTip().SetToolTip(_sudo, "Chạy docker bằng `sudo -n` (không hỏi mật khẩu). Chỉ bật khi tài khoản chưa thuộc nhóm docker.");

            // ----- Bốn danh sách -----
            _gC.Lv = NewList();
            _gC.Cols = new[] { "Tên", "Trạng thái", "Image", "CPU %", "RAM", "Cổng", "Project", "Tạo lúc", "ID" };
            _gC.Cell = new Func<DockerContainer, string>[] { c => c.Name, c => c.Status, c => c.Image, c => c.HasStats ? c.Cpu.ToString("0.0") : (c.IsRunning ? "…" : ""), c => c.HasStats ? c.MemUsage.Split('/')[0].Trim() : "", c => c.Ports, c => c.Project, c => c.Created, c => c.ShortId };
            _gC.SortKey = new Func<DockerContainer, IComparable>[] { c => c.Name.ToLowerInvariant(), c => c.State, c => c.Image, c => c.Cpu, c => c.MemPct, c => c.Ports, c => c.Project, c => c.Created, c => c.Id };
            _gC.Key = c => c.Id; _gC.SearchText = c => c.Name + " " + c.Image + " " + c.Status + " " + c.Project + " " + c.Ports + " " + c.ShortId;
            _gC.Fore = c => c.Unhealthy || c.State == "dead" || c.State == "restarting" ? Red : (c.IsPaused ? Orange : (c.IsRunning ? (Color?)null : Gray));
            _gC.SortCol = 0;

            _gI.Lv = NewList();
            _gI.Cols = new[] { "Image", "ID", "Kích thước", "Tạo" };
            _gI.Cell = new Func<DockerImage, string>[] { i => i.Dangling ? "<không tên>" : i.Repository + ":" + i.Tag, i => i.ShortId, i => i.Size, i => i.Created };
            _gI.SortKey = new Func<DockerImage, IComparable>[] { i => i.Ref.ToLowerInvariant(), i => i.Id, i => i.Size, i => i.Created };
            _gI.Key = i => i.Ref + "|" + i.Id; _gI.SearchText = i => i.Ref + " " + i.Id;
            _gI.Fore = i => i.Dangling ? Gray : (Color?)null;

            _gV.Lv = NewList();
            _gV.Cols = new[] { "Tên", "Driver", "Phạm vi", "Đường dẫn trên server" };
            _gV.Cell = new Func<DockerVolume, string>[] { v => v.Name, v => v.Driver, v => v.Scope, v => v.Mountpoint };
            _gV.SortKey = new Func<DockerVolume, IComparable>[] { v => v.Name.ToLowerInvariant(), v => v.Driver, v => v.Scope, v => v.Mountpoint };
            _gV.Key = v => v.Name; _gV.SearchText = v => v.Name + " " + v.Driver;

            _gN.Lv = NewList();
            _gN.Cols = new[] { "Tên", "Driver", "Phạm vi", "ID" };
            _gN.Cell = new Func<DockerNetwork, string>[] { n => n.Name, n => n.Driver, n => n.Scope, n => n.ShortId };
            _gN.SortKey = new Func<DockerNetwork, IComparable>[] { n => n.Name.ToLowerInvariant(), n => n.Driver, n => n.Scope, n => n.Id };
            _gN.Key = n => n.Id; _gN.SearchText = n => n.Name + " " + n.Driver;
            _gN.Fore = n => n.IsBuiltin ? Gray : (Color?)null;

            SetColumns(_gC.Lv, _gC.Cols, new[] { 190, 170, 190, 60, 90, 170, 110, 140, 100 });
            SetColumns(_gI.Lv, _gI.Cols, new[] { 360, 110, 90, 130 });
            SetColumns(_gV.Lv, _gV.Cols, new[] { 300, 80, 80, 420 });
            SetColumns(_gN.Lv, _gN.Cols, new[] { 260, 100, 80, 120 });
            Hook(_gC); Hook(_gI); Hook(_gV); Hook(_gN);

            // ----- Các tab con, mỗi tab một thanh thao tác riêng -----
            _sub.TabPages.Add(Page("Container", ActionBar(_bStart, _bStop, _bRestart, _bPause, _bUnpause, _bLog, _bShell, _bInspect, _bRemove), _gC.Lv));
            _sub.TabPages.Add(Page("Image", ActionBar(_bPull, _bRmImage), _gI.Lv));
            _sub.TabPages.Add(Page("Volume", ActionBar(_bRmVolume), _gV.Lv));
            _sub.TabPages.Add(Page("Network", null, _gN.Lv));

            _bStart.Click += async (s, e) => await ContainerAction("start");
            _bStop.Click += async (s, e) => await ContainerAction("stop");
            _bRestart.Click += async (s, e) => await ContainerAction("restart");
            _bPause.Click += async (s, e) => await ContainerAction("pause");
            _bUnpause.Click += async (s, e) => await ContainerAction("unpause");
            _bRemove.Click += async (s, e) => await RemoveContainers();
            _bInspect.Click += async (s, e) => await InspectSelected();
            _bLog.Click += (s, e) => { var c = One(); var h = LogRequested; if (c != null && h != null) h(c, _sudo.Checked); };
            _bShell.Click += (s, e) => { var c = One(); var h = ShellRequested; if (c != null && h != null) h(c, _sudo.Checked); };
            _bPull.Click += async (s, e) => await PullImage();
            _bRmImage.Click += async (s, e) => await RemoveImages();
            _bRmVolume.Click += async (s, e) => await RemoveVolumes();

            _gC.Lv.DoubleClick += async (s, e) => await InspectSelected();
            var cm = new ContextMenuStrip();
            cm.Opening += (s, e) =>
            {
                cm.Items.Clear();
                var st = DockerActions.For(_gC.Selected());
                if (_sub.SelectedIndex != 0 || !st.Remove) { e.Cancel = true; return; }
                Action<string, bool, EventHandler> add = (t, en, h) => { var it = cm.Items.Add(t, null, h); it.Enabled = en; };
                add("Chạy", st.Start, async (a, b) => await ContainerAction("start"));
                add("Dừng", st.Stop, async (a, b) => await ContainerAction("stop"));
                add("Khởi động lại", st.Restart, async (a, b) => await ContainerAction("restart"));
                cm.Items.Add(new ToolStripSeparator());
                add("Xem log", st.Log, (a, b) => _bLog.PerformClick());
                add("Vào shell", st.Shell, (a, b) => _bShell.PerformClick());
                cm.Items.Add(new ToolStripSeparator());
                var sel = _gC.Selected();
                add("Chọn cả project", sel.Count == 1 && sel[0].Project.Length > 0, (a, b) => SelectProject(sel[0].Project));
                add("Sao chép ID", sel.Count == 1, (a, b) => { try { Clipboard.SetText(sel[0].Id); } catch { } });
                cm.Items.Add(new ToolStripSeparator());
                add("Xóa…", st.Remove, async (a, b) => await RemoveContainers());
            };
            _gC.Lv.ContextMenuStrip = cm;

            _filter.TextChanged += (s, e) => Rebuild();
            _sudo.CheckedChanged += async (s, e) => await RefreshAsync();
            _stats.CheckedChanged += async (s, e) => await RefreshAsync();
            _sub.SelectedIndexChanged += (s, e) => UpdateButtons();
            _auto.CheckedChanged += (s, e) => { if (_auto.Checked) _timer.Start(); else _timer.Stop(); };
            // Chỉ hỏi server khi tab ĐANG HIỂN THỊ — tab ở nền không nên gõ cửa server mỗi 5 giây.
            _timer.Tick += async (s, e) => { if (_auto.Checked && Visible && !_busy) await RefreshAsync(); };

            Controls.Add(_sub);
            Controls.Add(_banner);
            Controls.Add(_status);
            Controls.Add(bar);
            _status.Text = "Đang đọc danh sách Docker của " + serverName + " …";
            _timer.Start();
            var first = RefreshAsync();
        }

        static void SetColumns(ListView lv, string[] cols, int[] widths)
        {
            for (int i = 0; i < cols.Length; i++) lv.Columns.Add(cols[i], widths[i]);
        }

        static FlowLayoutPanel ActionBar(params Button[] buttons)
        {
            var p = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(4, 4, 4, 2) };
            p.Controls.AddRange(buttons);
            return p;
        }

        static TabPage Page(string title, Control actions, ListView lv)
        {
            var pg = new TabPage(title);
            pg.Controls.Add(lv);
            if (actions != null) pg.Controls.Add(actions);
            return pg;
        }

        void Hook<T>(Grid<T> g)
        {
            g.Lv.ColumnClick += (s, e) =>
            {
                if (g.SortCol == e.Column) g.Desc = !g.Desc; else { g.SortCol = e.Column; g.Desc = false; }
                Rebuild();
            };
            g.Lv.SelectedIndexChanged += (s, e) => UpdateButtons();
        }

        // ---------- Lấy dữ liệu ----------

        public async Task RefreshAsync()
        {
            if (_refreshing || _disposed || _client == null) return;
            _refreshing = true;
            try
            {
                bool sudo = _sudo.Checked, stats = _stats.Checked;
                var snap = await Task.Run(() => _client.Snapshot(sudo, stats));
                if (!_disposed) ApplySnapshot(snap);
            }
            catch { /* tab đã đóng giữa chừng */ }
            finally { _refreshing = false; }
        }

        internal void ApplySnapshot(DockerSnapshot snap)
        {
            if (!snap.Ok)
            {
                // Lỗi: GIỮ danh sách cũ (đã đọc được) và báo rõ — không xóa trắng bảng.
                var guide = snap.Unreachable ? "Mất kết nối SSH: " + snap.Error
                          : (snap.ErrorKind != DockerErrorKind.Other && snap.ErrorKind != DockerErrorKind.None
                              ? DockerResult.Classify(1, snap.Error).Message + "\n(" + FirstLine(snap.Error) + ")" : snap.Error);
                _banner.Text = "⚠ " + guide;
                _banner.Height = guide.Contains("\n") ? 58 : 44;
                _banner.Visible = true;
                _status.ForeColor = Red;
                _status.Text = _server + " · lỗi" + (_snap.Containers.Count + _snap.Images.Count > 0 ? " — đang hiển thị số liệu cũ lúc " + _snap.At.ToString("HH:mm:ss") : "");
                return;
            }
            _banner.Visible = false;
            _snap = snap;
            Rebuild();
            _status.ForeColor = ThemeManager.Text;
            _status.Text = _server + " · đã cập nhật lúc " + snap.At.ToString("HH:mm:ss");
        }

        static string FirstLine(string s) { foreach (var l in (s ?? "").Split('\n')) if (l.Trim().Length > 0) return l.Trim(); return s; }

        void Rebuild()
        {
            var f = _filter.Text;
            _gC.Fill(_snap.Containers, f);
            _gI.Fill(_snap.Images, f);
            _gV.Fill(_snap.Volumes, f);
            _gN.Fill(_snap.Networks, f);
            _sub.TabPages[0].Text = "Container (" + _snap.Containers.Count + ")";
            _sub.TabPages[1].Text = "Image (" + _snap.Images.Count + ")";
            _sub.TabPages[2].Text = "Volume (" + _snap.Volumes.Count + ")";
            _sub.TabPages[3].Text = "Network (" + _snap.Networks.Count + ")";
            _summary.Text = _snap.ServerVersion.Length == 0 ? "" : "Docker " + _snap.ServerVersion + " · " + _snap.Containers.Count(c => c.IsRunning) + "/" + _snap.Containers.Count + " container đang chạy";
            UpdateButtons();
        }

        // ---------- Trạng thái nút ----------

        DockerContainer One() { var s = _gC.Selected(); return s.Count == 1 ? s[0] : null; }

        void UpdateButtons()
        {
            var st = DockerActions.For(_gC.Selected());
            _bStart.Enabled = st.Start; _bStop.Enabled = st.Stop; _bRestart.Enabled = st.Restart;
            _bPause.Enabled = st.Pause; _bUnpause.Enabled = st.Unpause; _bRemove.Enabled = st.Remove;
            _bLog.Enabled = st.Log; _bShell.Enabled = st.Shell; _bInspect.Enabled = st.Inspect;
            _bRmImage.Enabled = _gI.Selected().Count > 0;
            _bRmVolume.Enabled = _gV.Selected().Count > 0;
            _bPull.Enabled = _client != null;
        }

        void SelectProject(string project)
        {
            _gC.Lv.BeginUpdate();
            try { foreach (ListViewItem it in _gC.Lv.Items) it.Selected = ((DockerContainer)it.Tag).Project == project; }
            finally { _gC.Lv.EndUpdate(); }
        }

        // ---------- Thao tác ----------

        /// Chạy một thao tác ở luồng nền, báo kết quả, rồi làm mới. Một lúc chỉ một thao tác.
        async Task Do(string busyText, Func<DockerResult> work, string okText)
        {
            if (_busy || _client == null) return;
            _busy = true;
            _status.ForeColor = ThemeManager.Text;
            _status.Text = busyText;
            try
            {
                var r = await Task.Run(work);
                if (_disposed) return;
                if (r.Ok) { _status.ForeColor = Green; _status.Text = "✔ " + okText; }
                else
                {
                    _status.ForeColor = Red; _status.Text = "✘ " + r.Message;
                    // Lỗi quyền/daemon/sudo cần đọc kỹ hướng dẫn → hộp thoại; lỗi đơn giản (đang dùng, không còn) chỉ ở thanh trạng thái.
                    if (r.Kind == DockerErrorKind.NoPermission || r.Kind == DockerErrorKind.DaemonDown || r.Kind == DockerErrorKind.SudoPassword || r.Kind == DockerErrorKind.NotInstalled || r.Kind == DockerErrorKind.Other)
                        MessageBox.Show(r.Message + (r.Output.Length > 0 && r.Kind == DockerErrorKind.Other ? "\n\n" + (r.Output.Length > 800 ? r.Output.Substring(0, 800) + "…" : r.Output) : ""), "Docker báo lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally { _busy = false; }
            await RefreshAsync();
        }

        static string Names(IEnumerable<DockerContainer> cs) { return string.Join(", ", cs.Select(c => c.Name)); }

        async Task ContainerAction(string kind)
        {
            var sel = _gC.Selected();
            if (sel.Count == 0) return;
            // Chỉ áp dụng cho những container PHÙ HỢP với thao tác (vd "Dừng" bỏ qua container đã dừng sẵn).
            IList<DockerContainer> targets = kind == "start" ? sel.Where(c => !c.IsRunning && !c.IsPaused).ToList()
                : kind == "stop" ? sel.Where(c => c.IsRunning || c.IsPaused || c.State == "restarting").ToList()
                : kind == "restart" ? sel.Where(c => c.IsRunning || c.State == "restarting").ToList()
                : kind == "pause" ? sel.Where(c => c.IsRunning).ToList()
                : sel.Where(c => c.IsPaused).ToList();
            if (targets.Count == 0) return;

            // Dừng / khởi động lại làm gián đoạn dịch vụ → xác nhận (mặc định Không). Chạy/tạm dừng/bỏ tạm dừng thì không cần.
            if (kind == "stop" || kind == "restart")
            {
                var txt = DockerConfirm.Text(kind == "stop" ? "Dừng " + targets.Count + " container?" : "Khởi động lại " + targets.Count + " container?", _server, targets.Select(c => c.Name).ToList(),
                    kind == "stop" ? "Docker gửi SIGTERM rồi chờ tối đa 10 giây trước khi buộc dừng (SIGKILL). Dịch vụ trong container sẽ gián đoạn."
                                   : "Dịch vụ trong container sẽ gián đoạn trong lúc khởi động lại.");
                if (MessageBox.Show(txt, "Xác nhận", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            }

            var ids = targets.Select(c => c.Id).ToList();
            bool sudo = _sudo.Checked;
            string cmd; string busy; string ok;
            switch (kind)
            {
                case "start": cmd = DockerCmd.Start(ids, sudo); busy = "Đang chạy " + Names(targets) + " …"; ok = "Đã chạy " + Names(targets); break;
                case "stop": cmd = DockerCmd.Stop(ids, 10, sudo); busy = "Đang dừng " + Names(targets) + " …"; ok = "Đã dừng " + Names(targets); break;
                case "restart": cmd = DockerCmd.Restart(ids, 10, sudo); busy = "Đang khởi động lại " + Names(targets) + " …"; ok = "Đã khởi động lại " + Names(targets); break;
                case "pause": cmd = DockerCmd.Pause(ids, sudo); busy = "Đang tạm dừng …"; ok = "Đã tạm dừng " + Names(targets); break;
                default: cmd = DockerCmd.Unpause(ids, sudo); busy = "Đang bỏ tạm dừng …"; ok = "Đã bỏ tạm dừng " + Names(targets); break;
            }
            await Do(busy, () => _client.Run(cmd, 90), ok);
        }

        async Task RemoveContainers()
        {
            var sel = _gC.Selected();
            if (sel.Count == 0) return;
            using (var dlg = new RemoveDialog(_server, sel))
            {
                if (dlg.ShowDialog(FindForm()) != DialogResult.Yes) return;
                var ids = sel.Select(c => c.Id).ToList();
                bool force = dlg.Force, vols = dlg.RemoveVolumes, sudo = _sudo.Checked;
                await Do("Đang xóa " + Names(sel) + " …", () => _client.Run(DockerCmd.Remove(ids, force, vols, sudo), 90), "Đã xóa " + Names(sel));
            }
        }

        async Task RemoveImages()
        {
            var sel = _gI.Selected();
            if (sel.Count == 0) return;
            var txt = DockerConfirm.Text("Xóa " + sel.Count + " image?", _server, sel.Select(i => i.Dangling ? "<không tên> " + i.ShortId : i.Ref).ToList(),
                "Xóa theo repo:tag chỉ GỠ TAG đó (image vẫn còn nếu còn tag khác). Image đang được container dùng sẽ không xóa được.");
            if (MessageBox.Show(txt, "Xác nhận xóa image", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var refs = sel.Select(i => i.Ref).ToList(); bool sudo = _sudo.Checked;
            await Do("Đang xóa image …", () => _client.Run(DockerCmd.RemoveImages(refs, false, sudo), 120), "Đã xóa " + refs.Count + " image");
        }

        async Task RemoveVolumes()
        {
            var sel = _gV.Selected();
            if (sel.Count == 0) return;
            var txt = DockerConfirm.Text("XÓA VĨNH VIỄN " + sel.Count + " volume?", _server, sel.Select(v => v.Name).ToList(),
                "⚠ Toàn bộ DỮ LIỆU trong volume sẽ MẤT và KHÔNG khôi phục được (database, file upload…). Volume đang được container gắn sẽ không xóa được.");
            if (MessageBox.Show(txt, "Xác nhận xóa volume", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            var names = sel.Select(v => v.Name).ToList(); bool sudo = _sudo.Checked;
            await Do("Đang xóa volume …", () => _client.Run(DockerCmd.RemoveVolumes(names, sudo), 60), "Đã xóa " + names.Count + " volume");
        }

        async Task PullImage()
        {
            var name = TreSSH.Prompt.Show("Tên image cần pull (vd nginx:1.27 hoặc ghcr.io/org/app:v1):", "Pull image", "");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = name.Trim();
            if (!DockerCmd.IsImageRef(name)) { MessageBox.Show("Tên image không hợp lệ. Chỉ gồm chữ, số và các ký tự . _ - / : @", "Pull image", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            bool sudo = _sudo.Checked;
            await Do("Đang pull " + name + " (có thể mất vài phút) …", () => _client.Run(DockerCmd.Pull(name, sudo), 1200), "Đã pull " + name);
        }

        async Task InspectSelected()
        {
            var c = One();
            if (c == null) return;
            bool sudo = _sudo.Checked;
            _status.Text = "Đang đọc chi tiết " + c.Name + " …";
            var r = await Task.Run(() => _client.Run(DockerCmd.Inspect(c.Id, sudo), 30));
            if (_disposed) return;
            if (!r.Ok) { _status.ForeColor = Red; _status.Text = "✘ " + r.Message; return; }
            string pretty;
            try { pretty = JToken.Parse(r.Output).ToString(Newtonsoft.Json.Formatting.Indented); } catch { pretty = r.Output; }
            using (var f = new TextViewForm("Chi tiết container " + c.Name, pretty)) f.ShowDialog(FindForm());
            _status.Text = _server;
        }

        // ---------- Hộp thoại ----------

        /// Xóa container: nêu tên, hai tùy chọn nguy hiểm tách riêng và TẮT mặc định, nút mặc định là "Không".
        class RemoveDialog : Form
        {
            readonly CheckBox _force = new CheckBox { AutoSize = true };
            readonly CheckBox _vols = new CheckBox { AutoSize = true, Text = "Xóa cả volume ẩn danh gắn với container (-v) — MẤT DỮ LIỆU trong đó" };
            public bool Force { get { return _force.Checked; } }
            public bool RemoveVolumes { get { return _vols.Checked; } }

            public RemoveDialog(string server, IList<DockerContainer> sel)
            {
                Text = "Xác nhận xóa container";
                FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent; MinimizeBox = MaximizeBox = false;
                bool anyRunning = sel.Any(c => c.IsRunning || c.IsPaused);
                var msg = DockerConfirm.Text("Xóa " + sel.Count + " container?", server, sel.Select(c => c.Name).ToList(),
                    "Container bị xóa KHÔNG khôi phục được." + (anyRunning ? "\nCó container đang chạy: phải tick 'buộc xóa' mới xóa được." : ""));
                var lb = new Label { Text = msg, Left = 14, Top = 12, Width = 520, AutoSize = false };
                lb.Height = Math.Max(60, 18 * (msg.Split('\n').Length + 1));
                _force.Text = "Buộc xóa cả container đang chạy (-f) — dừng đột ngột, có thể mất dữ liệu chưa ghi";
                _force.Enabled = anyRunning;
                int y = lb.Bottom + 8;
                _force.Left = 14; _force.Top = y; _vols.Left = 14; _vols.Top = y + 26;
                var yes = new Button { Text = "Xóa", DialogResult = DialogResult.Yes, Left = 354, Top = y + 62, Width = 84 };
                var no = new Button { Text = "Không", DialogResult = DialogResult.No, Left = 446, Top = y + 62, Width = 84 };
                Controls.AddRange(new Control[] { lb, _force, _vols, yes, no });
                AcceptButton = no; CancelButton = no;                 // Enter = Không
                ClientSize = new Size(548, y + 100);
            }
        }

        class TextViewForm : Form
        {
            public TextViewForm(string title, string text)
            {
                Text = title; StartPosition = FormStartPosition.CenterParent; ClientSize = new Size(820, 560);
                var tb = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Dock = DockStyle.Fill, Font = new Font("Consolas", 9.5f), Text = text.Replace("\r\n", "\n").Replace("\n", "\r\n") };
                var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(6, 4, 6, 4) };
                var copy = new Button { Text = "Sao chép", AutoSize = true };
                copy.Click += (s, e) => { try { Clipboard.SetText(text); } catch { } };
                var close = new Button { Text = "Đóng", AutoSize = true, DialogResult = DialogResult.Cancel };
                bar.Controls.AddRange(new Control[] { copy, close });
                Controls.Add(tb); Controls.Add(bar);
                CancelButton = close;
                tb.Select(0, 0);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposed = true;
                _timer.Stop(); _timer.Dispose();
                if (_client != null) _client.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
