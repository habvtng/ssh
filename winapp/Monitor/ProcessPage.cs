// Tab "Tiến trình" của một server: bảng kiểu top (CPU tức thời, RAM, thời gian chạy, dòng lệnh) + nút dừng.
// Dừng tiến trình là thao tác PHÁ HOẠI nên luôn hỏi xác nhận (mặc định "Không"), nêu rõ server/PID/người dùng/lệnh.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TreSSH.Monitor
{
    public class ProcessPage : Panel
    {
        readonly string _server;
        /// Id của HostInfo — để MainForm không mở trùng tab cho cùng một server.
        public string ServerId { get; set; }
        readonly ProcessClient _client;
        readonly ListView _lv = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false, HeaderStyle = ColumnHeaderStyle.Clickable };
        readonly TextBox _filter = new TextBox { Width = 200 };
        readonly CheckBox _hideKernel = new CheckBox { Text = "Ẩn luồng kernel", Checked = true, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly CheckBox _auto = new CheckBox { Text = "Tự làm mới (3s)", Checked = true, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly Button _btnTerm = new Button { Text = "Dừng (SIGTERM)", AutoSize = true, Enabled = false };
        readonly Button _btnKill = new Button { Text = "Buộc dừng (SIGKILL)", AutoSize = true, Enabled = false, ForeColor = Color.FromArgb(0xB0, 0x20, 0x20) };
        readonly Label _status = new Label { Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
        readonly Timer _timer = new Timer { Interval = 3000 };

        ProcSnapshot _snap = new ProcSnapshot();
        int _sortCol = 2;           // mặc định: CPU giảm dần (như top)
        bool _sortDesc = true;
        bool _busy, _disposed;

        // Để selftest CI kiểm tra.
        internal ListView List { get { return _lv; } }
        internal Control ToolbarPanel { get; private set; }
        internal Button TermButton { get { return _btnTerm; } }
        internal Button KillButton { get { return _btnKill; } }
        internal TextBox FilterBox { get { return _filter; } }
        internal CheckBox HideKernelBox { get { return _hideKernel; } }

        static readonly string[] Cols = { "PID", "Người dùng", "CPU %", "RAM %", "RAM", "Chạy được", "TT", "Lệnh" };

        public ProcessPage(string serverName, ProcessClient client)
        {
            _server = serverName;
            _client = client;
            Dock = DockStyle.Fill;

            // Giảm nhấp nháy khi làm mới (ListView không có thuộc tính DoubleBuffered công khai).
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(_lv, true, null);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 4, 8, 0), WrapContents = true };
            var refresh = new Button { Text = "Làm mới", AutoSize = true };
            refresh.Click += async (s, e) => await RefreshAsync();
            bar.Controls.Add(new Label { Text = "Lọc:", AutoSize = true, Padding = new Padding(0, 6, 4, 0) });
            bar.Controls.Add(_filter);
            bar.Controls.Add(_hideKernel);
            bar.Controls.Add(_auto);
            bar.Controls.Add(refresh);
            bar.Controls.Add(new Label { Text = "   ", AutoSize = true });
            bar.Controls.Add(_btnTerm);
            bar.Controls.Add(_btnKill);
            ToolbarPanel = bar;

            int[] widths = { 64, 100, 62, 62, 76, 90, 34, 600 };
            for (int i = 0; i < Cols.Length; i++)
                _lv.Columns.Add(Cols[i], widths[i], i >= 2 && i <= 5 ? HorizontalAlignment.Right : HorizontalAlignment.Left);
            _lv.Columns[0].TextAlign = HorizontalAlignment.Right;

            _lv.ColumnClick += (s, e) =>
            {
                if (_sortCol == e.Column) _sortDesc = !_sortDesc;
                else { _sortCol = e.Column; _sortDesc = e.Column >= 2 && e.Column <= 5; }   // cột số: lớn trước; chữ: A→Z
                Rebuild();
            };
            _lv.SelectedIndexChanged += (s, e) => UpdateButtons();
            _lv.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) { e.Handled = true; var _ = StopSelected(ProcessKiller.Term); } };
            _lv.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Right || _lv.GetItemAt(e.X, e.Y) == null) return;
                var m = new ContextMenuStrip();
                m.Items.Add("Dừng (SIGTERM)", null, async (a, b) => await StopSelected(ProcessKiller.Term)).Enabled = _btnTerm.Enabled;
                m.Items.Add("Buộc dừng (SIGKILL)", null, async (a, b) => await StopSelected(ProcessKiller.Kill)).Enabled = _btnKill.Enabled;
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add("Sao chép dòng lệnh", null, (a, b) => { var p = Selected(); if (p != null) try { Clipboard.SetText(p.Args); } catch { } });
                m.Show(_lv, e.Location);
            };
            _filter.TextChanged += (s, e) => Rebuild();
            _hideKernel.CheckedChanged += (s, e) => Rebuild();
            _btnTerm.Click += async (s, e) => await StopSelected(ProcessKiller.Term);
            _btnKill.Click += async (s, e) => await StopSelected(ProcessKiller.Kill);
            _auto.CheckedChanged += (s, e) => { if (_auto.Checked) _timer.Start(); else _timer.Stop(); };
            _timer.Tick += async (s, e) => { if (_auto.Checked) await RefreshAsync(); };

            Controls.Add(_lv);
            Controls.Add(_status);
            Controls.Add(bar);
            _status.Text = "Đang lấy danh sách tiến trình của " + serverName + " …";
            _timer.Start();
            var first = RefreshAsync();     // lần đầu ngay khi mở tab
        }

        // ---------- Lấy dữ liệu ----------

        public async Task RefreshAsync()
        {
            if (_busy || _disposed || _client == null) return;
            _busy = true;
            try
            {
                var snap = await Task.Run(() => _client.Snapshot());
                if (!_disposed) ApplySnapshot(snap);
            }
            catch { /* tab đã đóng giữa chừng */ }
            finally { _busy = false; }
        }

        internal void ApplySnapshot(ProcSnapshot snap)
        {
            if (!snap.Ok)
            {
                // Lỗi: giữ nguyên danh sách cũ (đã đo được) và báo màu đỏ, không xóa trắng bảng.
                _status.ForeColor = Color.FromArgb(0xB0, 0x20, 0x20);
                _status.Text = "Lỗi: " + snap.Error + (_snap.Procs.Count > 0 ? "  (đang hiển thị số liệu cũ lúc " + _snap.At.ToString("HH:mm:ss") + ")" : "");
                return;
            }
            _snap = snap;
            Rebuild();
        }

        // ---------- Hiển thị ----------

        string Key(ProcInfo p) { return p.Pid + ":" + p.StartTicks; }

        ProcInfo Selected()
        {
            return _lv.SelectedItems.Count == 0 ? null : _lv.SelectedItems[0].Tag as ProcInfo;
        }

        void Rebuild()
        {
            var selKey = Selected() == null ? null : Key(Selected());
            string topKey = null;
            try { if (_lv.TopItem != null && _lv.TopItem.Tag is ProcInfo) topKey = Key((ProcInfo)_lv.TopItem.Tag); } catch { }

            var q = (_filter.Text ?? "").Trim();
            IEnumerable<ProcInfo> rows = _snap.Procs;
            if (_hideKernel.Checked) rows = rows.Where(p => !p.IsKernelThread);
            if (q.Length > 0)
                rows = rows.Where(p => p.Pid.ToString().Contains(q) || p.User.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                                       || p.Args.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
            var list = Sort(rows).ToList();

            _lv.BeginUpdate();
            try
            {
                _lv.Items.Clear();
                ListViewItem selItem = null, topItem = null;
                foreach (var p in list)
                {
                    var it = new ListViewItem(p.Pid.ToString()) { Tag = p };
                    it.SubItems.Add(p.User);
                    it.SubItems.Add(p.Cpu.ToString("0.0"));
                    it.SubItems.Add(p.MemPct.ToString("0.0"));
                    it.SubItems.Add(MetricFormat.Bytes(p.RssKb * 1024.0));
                    it.SubItems.Add(Elapsed(p.ElapsedSec));
                    it.SubItems.Add(p.State.ToString());
                    it.SubItems.Add(p.Args);
                    if (p.State == 'Z') it.ForeColor = Color.Gray;                                  // zombie
                    else if (p.Cpu >= 50) it.ForeColor = Color.FromArgb(0xC0, 0x60, 0x00);          // đang ngốn CPU
                    _lv.Items.Add(it);
                    if (selKey != null && Key(p) == selKey) selItem = it;
                    if (topKey != null && Key(p) == topKey) topItem = it;
                }
                if (selItem != null) selItem.Selected = true;
                // Giữ nguyên vị trí cuộn: không có đoạn này thì mỗi lần làm mới (3s) bảng nhảy về đầu.
                if (topItem != null) { try { _lv.TopItem = topItem; } catch { } }
            }
            finally { _lv.EndUpdate(); }

            for (int i = 0; i < Cols.Length; i++)
                _lv.Columns[i].Text = Cols[i] + (i == _sortCol ? (_sortDesc ? " ▼" : " ▲") : "");

            _status.ForeColor = SystemColors.ControlText;
            _status.Text = _server + " · " + list.Count + (list.Count != _snap.Procs.Count ? " / " + _snap.Procs.Count : "") + " tiến trình · đo lúc "
                         + _snap.At.ToString("HH:mm:ss") + " · CPU 100% = một lõi đầy";
            UpdateButtons();
        }

        IEnumerable<ProcInfo> Sort(IEnumerable<ProcInfo> rows)
        {
            Func<ProcInfo, IComparable> key;
            switch (_sortCol)
            {
                case 0: key = p => p.Pid; break;
                case 1: key = p => p.User.ToLowerInvariant(); break;
                case 2: key = p => p.Cpu; break;
                case 3: key = p => p.MemPct; break;
                case 4: key = p => p.RssKb; break;
                case 5: key = p => p.ElapsedSec; break;
                case 6: key = p => p.State; break;
                default: key = p => p.Args.ToLowerInvariant(); break;
            }
            // Thứ cấp theo PID để thứ tự ổn định khi nhiều dòng bằng nhau (nhiều tiến trình cùng CPU 0.0).
            var ordered = _sortDesc ? rows.OrderByDescending(key) : rows.OrderBy(key);
            return ordered.ThenBy(p => p.Pid);
        }

        static string Elapsed(long s)
        {
            if (s >= 86400) return (s / 86400) + "n " + ((s % 86400) / 3600) + "g";
            if (s >= 3600) return (s / 3600) + "g " + ((s % 3600) / 60) + "p";
            if (s >= 60) return (s / 60) + "p " + (s % 60) + "s";
            return s + "s";
        }

        // ---------- Dừng tiến trình ----------

        /// Có được phép dừng dòng này không (và lý do nếu không). Chặn trước ở giao diện; lệnh kill còn tự chặn lần nữa.
        internal static bool CanKill(ProcInfo p, out string why)
        {
            why = null;
            if (p == null) { why = "Chọn một tiến trình trước."; return false; }
            if (p.Pid <= 1) { why = "Không được dừng PID 1 (init) — server sẽ mất ổn định."; return false; }
            if (p.IsKernelThread) { why = "Luồng kernel không dừng được."; return false; }
            if (p.State == 'Z') { why = "Đây là tiến trình zombie (đã chết, chỉ chờ tiến trình cha dọn) — dừng nó không có tác dụng. Cần dừng hoặc khởi động lại tiến trình cha."; return false; }
            return true;
        }

        /// Nội dung hộp xác nhận. Nêu đủ server/PID/người dùng/lệnh để người dùng thấy rõ mình sắp dừng cái gì.
        internal static string ConfirmText(string server, ProcInfo p, int signal)
        {
            var args = p.Args.Length > 240 ? p.Args.Substring(0, 239) + "…" : p.Args;
            var t = (signal == ProcessKiller.Kill ? "BUỘC DỪNG tiến trình này?" : "Dừng tiến trình này?") + "\n\n" +
                    "Server:       " + server + "\n" +
                    "PID:          " + p.Pid + "\n" +
                    "Người dùng:   " + p.User + "\n" +
                    "Lệnh:         " + args + "\n\n";
            if (signal == ProcessKiller.Kill)
                t += "SIGKILL giết tiến trình NGAY LẬP TỨC: nó không kịp lưu dữ liệu hay dọn dẹp, có thể làm hỏng file đang ghi " +
                     "và để lại khóa/tiến trình con mồ côi. Chỉ dùng khi SIGTERM không có tác dụng.";
            else
                t += "SIGTERM đề nghị tiến trình tự thoát gọn gàng (cách khuyên dùng). Nếu nó không thoát, bạn có thể dùng 'Buộc dừng'.";
            if (p.Name == "sshd")
                t += "\n\n⚠ Đây là sshd: dừng nó có thể làm MẤT KẾT NỐI SSH tới server này (kể cả phiên của chính Bố).";
            return t;
        }

        void UpdateButtons()
        {
            string why;
            bool ok = CanKill(Selected(), out why);
            _btnTerm.Enabled = _btnKill.Enabled = ok;
        }

        async Task StopSelected(int signal)
        {
            var p = Selected();
            string why;
            if (!CanKill(p, out why)) { if (why != null && p != null) MessageBox.Show(why, "Không dừng được", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }

            var answer = MessageBox.Show(ConfirmText(_server, p, signal), "Xác nhận dừng tiến trình",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);   // mặc định "Không"
            if (answer != DialogResult.Yes) return;

            _status.ForeColor = SystemColors.ControlText;
            _status.Text = "Đang gửi " + (signal == ProcessKiller.Kill ? "SIGKILL" : "SIGTERM") + " tới PID " + p.Pid + " …";
            var res = await Task.Run(() => _client.Kill(p.Pid, p.StartTicks, signal));
            if (_disposed) return;

            if (res.Outcome != KillOutcome.Ok)
            {
                _status.ForeColor = Color.FromArgb(0xB0, 0x20, 0x20);
                _status.Text = "PID " + p.Pid + ": " + res.Message;
                if (res.Outcome == KillOutcome.Denied || res.Outcome == KillOutcome.Failed)
                    MessageBox.Show(res.Message, "Không dừng được PID " + p.Pid, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                await RefreshAsync();
                return;
            }

            // Tín hiệu đã gửi. SIGTERM chỉ là lời đề nghị → chờ chút rồi kiểm tra thật sự đã thoát chưa.
            await Task.Delay(1200);
            if (_disposed) return;
            await RefreshAsync();
            bool alive = _snap.Procs.Any(x => x.Pid == p.Pid && x.StartTicks == p.StartTicks);
            if (!alive) { _status.ForeColor = Color.FromArgb(0x1F, 0x7A, 0x34); _status.Text = "✔ Đã dừng PID " + p.Pid + " (" + p.Name + ")"; }
            else if (signal == ProcessKiller.Term) { _status.ForeColor = Color.FromArgb(0xC0, 0x60, 0x00); _status.Text = "PID " + p.Pid + " chưa thoát sau SIGTERM — có thể nó đang dọn dẹp, hoặc cần 'Buộc dừng (SIGKILL)'."; }
            else { _status.ForeColor = Color.FromArgb(0xB0, 0x20, 0x20); _status.Text = "PID " + p.Pid + " vẫn còn sau SIGKILL (có thể đang kẹt ở trạng thái D chờ I/O của nhân)."; }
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
