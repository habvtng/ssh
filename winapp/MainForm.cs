// Cửa sổ chính kiểu NeoServer: thanh bên danh sách server + các tab bên phải.
//   - Tab "File": 2 khung duyệt file cạnh nhau (máy này / server), kéo–thả copy đủ 4 chiều.
//   - Mỗi lần mở server là một tab terminal SSH mới (nhấp đúp tên server ở thanh bên).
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
    public class MainForm : Form
    {
        readonly PaneControl _left = new PaneControl();
        readonly PaneControl _right = new PaneControl();
        readonly ToolStripStatusLabel _status = new ToolStripStatusLabel("Sẵn sàng");
        readonly ToolStripProgressBar _progress = new ToolStripProgressBar { Visible = false, Width = 180 };
        readonly ListBox _serverList = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None };
        readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill };
        List<HostInfo> _hosts;
        SplitContainer _outer, _fileSplit;
        MonitorPage _monitor;
        NotifyIcon _tray;
        TabPage _monitorTab;
        CancellationTokenSource _cts;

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
            mTab.DropDownItems.Add(new ToolStripMenuItem("Đóng tab hiện tại", null, (s, e) => CloseTab(_tabs.SelectedTab)));
            var mHelp = new ToolStripMenuItem("&Trợ giúp", null, (s, e) => ShowHelp());
            menu.Items.AddRange(new ToolStripItem[] { mServer, mTab, mHelp });

            // ----- Thanh bên: danh sách server -----
            var side = new Panel { Dock = DockStyle.Fill };
            var head = new Label { Text = "SERVER", Dock = DockStyle.Top, Height = 26, Padding = new Padding(8, 6, 0, 0),
                                   Font = new Font(Font, FontStyle.Bold), ForeColor = SystemColors.GrayText };
            var sideBtns = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Padding = new Padding(4) };
            var btnOpen = new Button { Text = "Terminal", AutoSize = true };
            var btnMon = new Button { Text = "Giám sát", AutoSize = true };
            var btnProc = new Button { Text = "Tiến trình", AutoSize = true };
            var btnLog = new Button { Text = "Log file", AutoSize = true };
            var btnDocker = new Button { Text = "Docker", AutoSize = true };
            var btnMgr = new Button { Text = "Quản lý…", AutoSize = true };
            btnOpen.Click += (s, e) => OpenTerminalForSelected();
            btnMon.Click += (s, e) => OpenMonitor();
            btnProc.Click += (s, e) => OpenProcessesForSelected();
            btnLog.Click += (s, e) => OpenLogForSelected();
            btnDocker.Click += (s, e) => OpenDockerForSelected();
            btnMgr.Click += (s, e) => ManageHosts();
            sideBtns.Controls.AddRange(new Control[] { btnOpen, btnMon, btnProc, btnLog, btnDocker, btnMgr });
            _serverList.DoubleClick += (s, e) => OpenTerminalForSelected();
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
            _serverList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { OpenTerminalForSelected(); e.Handled = true; } };
            side.Controls.Add(_serverList);
            side.Controls.Add(head);
            side.Controls.Add(sideBtns);

            // ----- Tab File: 2 khung + nút copy -----
            var filePage = new TabPage("📁 File (2 khung)");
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
            filePage.Controls.Add(split);
            filePage.Controls.Add(bar);
            _tabs.TabPages.Add(filePage);

            // Đóng tab: nhấp chuột giữa vào tiêu đề, hoặc chuột phải → Đóng tab.
            _tabs.MouseUp += Tabs_MouseUp;
            _tabs.SelectedIndexChanged += (s, e) => FocusSelectedTerminal();

            var outer = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, Panel1MinSize = 170 };
            _outer = outer; _fileSplit = split;
            outer.Panel1.Controls.Add(side);
            outer.Panel2.Controls.Add(_tabs);

            var strip = new StatusStrip();
            strip.Items.Add(_status);
            strip.Items.Add(_progress);

            foreach (var p in new[] { _left, _right })
            {
                p.Status += msg => _status.Text = msg;
                p.Dropped += async (pane, payload, destDir) => await CopyDropped(pane, payload, destDir, cancel);
            }
            RefreshHosts();

            Controls.Add(outer);
            Controls.Add(strip);
            Controls.Add(menu);
            MainMenuStrip = menu;
        }

        // SplitterDistance đặt trong constructor bị WinForms ép lại theo kích thước tạm lúc đó (SplitContainer mặc định rất nhỏ),
        // nên thanh bên chỉ còn ~130px thay vì 190px → nút bị cắt. Phải đặt SAU khi form có kích thước thật.
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            FixSplitters();
        }

        void FixSplitters()
        {
            try
            {
                if (_outer != null) _outer.SplitterDistance = Math.Max(_outer.Panel1MinSize, Math.Min(210, _outer.Width / 3));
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

        // ---------- Giám sát ----------

        void OpenMonitor()
        {
            if (_monitorTab != null && _tabs.TabPages.Contains(_monitorTab)) { _tabs.SelectedTab = _monitorTab; return; }
            _monitor = new MonitorPage();
            _monitor.AlertRaised += OnAlert;
            _monitor.ProcessesRequested += OpenProcesses;
            _monitorTab = new TabPage("📊 Giám sát");
            _monitorTab.Controls.Add(_monitor);
            _tabs.TabPages.Add(_monitorTab);
            _tabs.SelectedTab = _monitorTab;
            _monitor.SetHosts(_hosts);
            _status.Text = "Đang đo CPU/RAM " + _hosts.Count + " server";
        }

        // ---------- Tiến trình ----------

        void OpenProcessesForSelected()
        {
            var h = _serverList.SelectedItem as HostInfo;
            if (h == null)
            {
                _status.Text = _hosts.Count == 0 ? "Chưa có server — thêm ở Server → Quản lý server." : "Chọn một server ở thanh bên trước.";
                return;
            }
            OpenProcesses(h);
        }

        void OpenProcesses(HostInfo h)
        {
            // Mỗi server một tab: mở lại thì chuyển tới tab cũ thay vì tạo thêm kết nối.
            foreach (TabPage existing in _tabs.TabPages)
                if (existing.Tag is ProcessPage && ((ProcessPage)existing.Tag).ServerId == h.Id) { _tabs.SelectedTab = existing; return; }

            ProcessClient client;
            try { client = new ProcessClient(SshAuth.Build(h)); }
            catch (Exception ex) { MessageBox.Show("Không dựng được thông tin đăng nhập: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            var page = new TabPage("⚙ Tiến trình — " + h.Display) { Padding = new Padding(0) };
            var view = new ProcessPage(h.Display, client) { ServerId = h.Id };
            page.Tag = view;
            page.Controls.Add(view);
            _tabs.TabPages.Add(page);
            _tabs.SelectedTab = page;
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
            var h = _serverList.SelectedItem as HostInfo;
            if (h == null)
            {
                _status.Text = _hosts.Count == 0 ? "Chưa có server — thêm ở Server → Quản lý server." : "Chọn một server ở thanh bên trước.";
                return;
            }
            OpenDocker(h);
        }

        void OpenDocker(HostInfo h)
        {
            // Mỗi server một tab Docker (mở lại thì chuyển tới tab cũ, khỏi tạo thêm kết nối).
            foreach (TabPage existing in _tabs.TabPages)
                if (existing.Tag is DockerPage && ((DockerPage)existing.Tag).ServerId == h.Id) { _tabs.SelectedTab = existing; return; }

            Renci.SshNet.ConnectionInfo ci;
            try { ci = SshAuth.Build(h); }
            catch (Exception ex) { MessageBox.Show("Không dựng được thông tin đăng nhập: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            var page = new TabPage("🐳 Docker — " + h.Display) { Padding = new Padding(0) };
            var view = new DockerPage(h.Display, new DockerClient(ci)) { ServerId = h.Id };
            // "Xem log" → tab Log chạy `docker logs -f`; "Vào shell" → tab Terminal tự gõ `docker exec -it … sh`.
            view.LogRequested += (c, sudo) => OpenDockerLog(h, c, sudo);
            view.ShellRequested += (c, sudo) => OpenTerminal(h, DockerCmd.ExecShellInput(c.Id, sudo));
            page.Tag = view;
            page.Controls.Add(view);
            _tabs.TabPages.Add(page);
            _tabs.SelectedTab = page;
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
            _tabs.TabPages.Add(page);
            _tabs.SelectedTab = page;
            view.StartNow();
        }

        // ---------- Theo dõi log file ----------

        void OpenLogForSelected()
        {
            var h = _serverList.SelectedItem as HostInfo;
            if (h == null)
            {
                _status.Text = _hosts.Count == 0 ? "Chưa có server — thêm ở Server → Quản lý server." : "Chọn một server ở thanh bên trước.";
                return;
            }
            OpenLog(h);
        }

        void OpenLog(HostInfo h)
        {
            // Mỗi lần mở là một tab mới: theo dõi nhiều file (nginx error + access, syslog…) cùng lúc.
            Renci.SshNet.ConnectionInfo ci;
            try { ci = SshAuth.Build(h); }
            catch (Exception ex) { MessageBox.Show("Không dựng được thông tin đăng nhập: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            var page = new TabPage("📜 Log — " + h.Display) { Padding = new Padding(0) };
            var view = new LogPage(h.Display, h.Id, ci);
            page.Controls.Add(view);
            _tabs.TabPages.Add(page);
            _tabs.SelectedTab = page;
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
                _status.Text = "Chọn một server ở thanh bên trước.";
                return;
            }
            OpenTerminal(h);
        }

        void OpenTerminal(HostInfo h, string startupInput = null)
        {
            var page = new TabPage("⌨ " + h.Display) { Padding = new Padding(0), Tag = h };
            var term = new TerminalTab(h) { StartupInput = startupInput };
            // Server đặt tiêu đề (vd "root@web01: ~") → hiện trên tab, giữ tên server phía trước.
            term.TitleChanged += t => { if (!string.IsNullOrEmpty(t)) page.Text = "⌨ " + h.Display + " — " + Shorten(t, 28); };
            page.Controls.Add(term);
            _tabs.TabPages.Add(page);
            _tabs.SelectedTab = page;
            term.Start();
            term.View.Focus();
            _status.Text = "Đã mở terminal " + h.Display;
        }

        static string Shorten(string s, int max) { return s.Length <= max ? s : s.Substring(0, max - 1) + "…"; }

        void FocusSelectedTerminal()
        {
            var page = _tabs.SelectedTab;
            if (page == null) return;
            foreach (Control c in page.Controls)
            {
                var t = c as TerminalTab;
                if (t != null) { t.View.Focus(); return; }
            }
        }

        void Tabs_MouseUp(object sender, MouseEventArgs e)
        {
            for (int i = 0; i < _tabs.TabPages.Count; i++)
            {
                if (!_tabs.GetTabRect(i).Contains(e.Location)) continue;
                var page = _tabs.TabPages[i];
                if (e.Button == MouseButtons.Middle) { CloseTab(page); }
                else if (e.Button == MouseButtons.Right && i > 0)
                {
                    var m = new ContextMenuStrip();
                    m.Items.Add("Đóng tab", null, (s, a) => CloseTab(page));
                    var h = page.Tag as HostInfo;
                    if (h != null) m.Items.Add("Nhân đôi (mở phiên mới)", null, (s, a) => OpenTerminal(h));
                    m.Show(_tabs, e.Location);
                }
                return;
            }
        }

        void CloseTab(TabPage page)
        {
            if (page == null || page == _tabs.TabPages[0]) return;     // tab File không đóng
            int idx = _tabs.TabPages.IndexOf(page);
            if (page == _monitorTab) { _monitor = null; _monitorTab = null; }
            _tabs.TabPages.Remove(page);
            page.Dispose();                                             // dừng phiên SSH + timer
            _tabs.SelectedIndex = Math.Max(0, Math.Min(idx - 1, _tabs.TabPages.Count - 1));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            base.OnFormClosing(e);
            // Bắt buộc gỡ icon khay, nếu không nó nằm lại ở khay hệ thống đến khi rê chuột qua.
            if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
            foreach (var p in _tabs.TabPages.Cast<TabPage>().ToList()) if (p != _tabs.TabPages[0]) p.Dispose();
        }

        void ShowHelp()
        {
            MessageBox.Show(
                "THANH BÊN: nhấp đúp một server để mở terminal SSH trong tab mới.\r\n" +
                "Tab: chuột giữa hoặc chuột phải vào tiêu đề tab để đóng.\r\n\r\n" +
                "TERMINAL\r\n" +
                "  Ctrl+Shift+C / Ctrl+Shift+V   copy / dán      (hoặc Ctrl+Insert / Shift+Insert)\r\n" +
                "  Chuột phải                    có chọn chữ → copy, không thì dán\r\n" +
                "  Lăn chuột / Shift+PageUp      xem lại lịch sử\r\n" +
                "  Ctrl + lăn chuột (hoặc Ctrl +/-)  đổi cỡ chữ\r\n" +
                "  Mất kết nối: nhấn Enter để kết nối lại.\r\n\r\n" +
                "GIÁM SÁT: tab 📊 đo CPU/RAM (kèm tải, uptime, đĩa) của mọi server theo chu kỳ 2–30 giây,\r\n" +
                "  có biểu đồ CPU ~3 phút gần nhất. Cần server Linux (đọc /proc).\r\n\r\n" +
                "TAB FILE: mỗi khung chọn \"Máy này\" hoặc một server, kéo–thả để copy.\r\n" +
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
