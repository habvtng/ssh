// Tab "Log file": theo dõi `tail -F` một file log trên server, hiển thị kiểu console có màu theo mức (lỗi/cảnh báo),
// lọc tức thì (chữ/regex/mức), tạm dừng, tự cuộn, sao chép, lưu ra file.
//
// Hiệu năng: ListView chế độ ẢO (VirtualMode) — chỉ dựng dòng đang nhìn thấy, nên giữ được 20.000 dòng mà vẫn mượt.
// Luồng SSH chỉ đẩy dòng vào hàng đợi; bộ định thời trên luồng giao diện (100ms) gom lại và nạp theo lô, nên log tràn
// hàng chục nghìn dòng/giây cũng không làm treo giao diện.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using Renci.SshNet;

namespace TreSSH.Logs
{
    public class LogPage : Panel
    {
        readonly string _server;
        readonly string _hostId;
        readonly ConnectionInfo _ci;
        readonly LogBuffer _buf = new LogBuffer();

        readonly ComboBox _path = new ComboBox { Width = 340, DropDownStyle = ComboBoxStyle.DropDown };
        readonly ComboBox _initial = new ComboBox { Width = 70, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly Button _btnStart = new Button { Text = "Bắt đầu", AutoSize = true };
        readonly CheckBox _auto = new CheckBox { Text = "Tự nối lại", Checked = true, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly TextBox _filter = new TextBox { Width = 220 };
        readonly CheckBox _regex = new CheckBox { Text = "Regex", AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly CheckBox _case = new CheckBox { Text = "Aa", AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly ComboBox _level = new ComboBox { Width = 130, DropDownStyle = ComboBoxStyle.DropDownList };
        readonly CheckBox _pause = new CheckBox { Text = "Tạm dừng", AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly CheckBox _follow = new CheckBox { Text = "Tự cuộn", Checked = true, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
        readonly ListView _lv = new ListView { Dock = DockStyle.Fill, View = View.Details, VirtualMode = true, FullRowSelect = true, MultiSelect = true,
                                               HeaderStyle = ColumnHeaderStyle.None, HideSelection = false, BorderStyle = BorderStyle.None };
        readonly Label _status = new Label { Dock = DockStyle.Bottom, Height = 24, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(8, 0, 0, 0) };
        readonly Timer _tick = new Timer { Interval = 100 };
        readonly Timer _filterDebounce = new Timer { Interval = 250 };

        // Hàng đợi từ luồng SSH sang luồng giao diện. Giới hạn số dòng chờ: log tràn nhanh hơn tốc độ vẽ (hoặc đang
        // tạm dừng lâu) thì bỏ dòng CŨ NHẤT và đếm lại — thà thiếu dòng cũ còn hơn hết bộ nhớ.
        readonly ConcurrentQueue<string[]> _queue = new ConcurrentQueue<string[]>();
        int _queued;
        long _dropped;
        const int MaxQueuedLines = 300000;
        const int MaxPerTick = 6000;

        LogSession _session;
        Func<int, string> _commandFor;      // khác null = theo dõi MỘT LỆNH (docker logs -f) thay vì file
        string _title;
        LogState _state = LogState.Idle;
        string _stateMsg = "";
        string _filterError;
        string _runningPath = "";
        int _maxLen;
        bool _disposed;
        bool _hadReconnect;
        Font _font, _fontSys;
        int _charW = 7;

        static Color ErrC { get { return ThemeManager.Err; } }
        static Color WarnC { get { return ThemeManager.Warn; } }
        static Color DbgC { get { return ThemeManager.Dim; } }
        static Color SysC { get { return ThemeManager.Info; } }

        // Để selftest CI kiểm tra.
        internal ListView List { get { return _lv; } }
        internal Control ToolbarPanel { get; private set; }
        internal Control Toolbar2 { get; private set; }
        internal TextBox FilterBox { get { return _filter; } }
        internal CheckBox RegexBox { get { return _regex; } }
        internal ComboBox LevelBox { get { return _level; } }
        internal CheckBox PauseBox { get { return _pause; } }
        internal CheckBox FollowBox { get { return _follow; } }
        internal ComboBox PathBox { get { return _path; } }
        internal string StatusText { get { return _status.Text; } }
        internal int ViewCount { get { return _buf.ViewCount; } }
        internal int TotalCount { get { return _buf.TotalCount; } }

        /// Theo dõi một lệnh chạy liên tục (vd `docker logs -f`) thay vì file: ô đường dẫn chỉ hiện tiêu đề và bị khóa.
        /// commandFor(n) phải trả lệnh đã bọc bằng LogCommand.WrapFollow (chống tiến trình mồ côi).
        public LogPage(string serverName, string hostId, ConnectionInfo ci, string title, Func<int, string> commandFor)
            : this(serverName, hostId, ci)
        {
            _commandFor = commandFor; _title = title;
            _path.Items.Clear();
            _path.Text = title;
            _path.Enabled = false;
        }

        /// Bắt đầu theo dõi ngay (dùng khi mở từ tab Docker — không có gì để nhập).
        public void StartNow() { if (_session == null) StartSession(); }

        static readonly int[] InitialChoices = { 0, 50, 200, 1000, 5000 };

        public LogPage(string serverName, string hostId, ConnectionInfo ci)
        {
            _server = serverName; _hostId = hostId; _ci = ci;
            Dock = DockStyle.Fill;

            string fam = FontFamily.Families.Any(f => f.Name == "Consolas") ? "Consolas" : "Courier New";
            _font = new Font(fam, 9.5f); _fontSys = new Font(fam, 9.5f, FontStyle.Italic);
            _lv.Font = _font;
            using (var g = CreateGraphics())
                _charW = Math.Max(5, TextRenderer.MeasureText(g, new string('M', 20), _font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding).Width / 20);
            // Giảm nhấp nháy khi cập nhật liên tục
            typeof(Control).GetProperty("DoubleBuffered", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(_lv, true, null);

            // ----- Thanh công cụ (hai hàng) -----
            var row1 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 4, 8, 0), WrapContents = true };
            row1.Controls.Add(new Label { Text = "File:", AutoSize = true, Padding = new Padding(0, 6, 2, 0) });
            row1.Controls.Add(_path);
            row1.Controls.Add(new Label { Text = "  Dòng đầu:", AutoSize = true, Padding = new Padding(0, 6, 2, 0) });
            foreach (var n in InitialChoices) _initial.Items.Add(n.ToString());
            _initial.SelectedIndex = 2;
            row1.Controls.Add(_initial);
            row1.Controls.Add(new Label { Text = " ", AutoSize = true });
            row1.Controls.Add(_btnStart);
            row1.Controls.Add(_auto);

            var row2 = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 2, 8, 0), WrapContents = true };
            row2.Controls.Add(new Label { Text = "Lọc:", AutoSize = true, Padding = new Padding(0, 6, 2, 0) });
            row2.Controls.Add(_filter);
            row2.Controls.Add(_regex);
            row2.Controls.Add(_case);
            foreach (var n in new[] { "Mọi mức", "Cảnh báo trở lên", "Chỉ lỗi" }) _level.Items.Add(n);
            _level.SelectedIndex = 0;
            row2.Controls.Add(_level);
            row2.Controls.Add(new Label { Text = "   ", AutoSize = true });
            row2.Controls.Add(_pause);
            row2.Controls.Add(_follow);
            var clear = new Button { Text = "Xóa", AutoSize = true };
            var copy = new Button { Text = "Sao chép", AutoSize = true };
            var save = new Button { Text = "Lưu…", AutoSize = true };
            row2.Controls.AddRange(new Control[] { clear, copy, save });
            ToolbarPanel = row1; Toolbar2 = row2;

            // Gợi ý đường dẫn: gần đây của server này trước, rồi các file log phổ biến
            var items = new List<string>(LogPathStore.Recent(_hostId));
            foreach (var p in LogPathStore.Presets) if (!items.Contains(p)) items.Add(p);
            _path.Items.AddRange(items.Cast<object>().ToArray());
            _path.Text = items.Count > 0 ? items[0] : "/var/log/syslog";

            _lv.Columns.Add("Dòng", 100);      // chiều rộng thật do FitColumn() đặt theo dòng dài nhất — đặt lớn sẵn sẽ hiện thanh cuộn ngang thừa khi danh sách rỗng
            _lv.RetrieveVirtualItem += (s, e) => e.Item = ItemFor(e.ItemIndex);
            _lv.KeyDown += Lv_KeyDown;
            _lv.MouseWheel += (s, e) => { if (e.Delta > 0) _follow.Checked = false; };     // lăn lên để đọc → thôi tự cuộn
            _lv.MouseDown += (s, e) => { _follow.Checked = false; };                         // bấm chọn dòng → thôi tự cuộn
            _lv.SizeChanged += (s, e) => FitColumn();

            _btnStart.Click += (s, e) => { if (_session == null) StartSession(); else StopSession(); };
            _path.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter && _session == null) { e.SuppressKeyPress = true; StartSession(); } };
            _filter.TextChanged += (s, e) => ScheduleFilter();
            _regex.CheckedChanged += (s, e) => ScheduleFilter();
            _case.CheckedChanged += (s, e) => ScheduleFilter();
            _level.SelectedIndexChanged += (s, e) => ScheduleFilter();
            _filterDebounce.Tick += (s, e) => { _filterDebounce.Stop(); ApplyFilterNow(); };
            _pause.CheckedChanged += (s, e) => { if (!_pause.Checked) Drain(); UpdateStatus(); };
            _follow.CheckedChanged += (s, e) => { if (_follow.Checked) ScrollToEnd(); };
            clear.Click += (s, e) => { _buf.Clear(); _maxLen = 0; RefreshList(); };
            copy.Click += (s, e) => CopySelected();
            save.Click += (s, e) => SaveToFile();
            _tick.Tick += (s, e) => Drain();

            Controls.Add(_lv);
            Controls.Add(_status);
            Controls.Add(row2);
            Controls.Add(row1);
            _tick.Start();
            UpdateStatus();
            FitColumn();
        }

        // ---------- Hiển thị dòng ----------

        ListViewItem ItemFor(int index)
        {
            if (index < 0 || index >= _buf.ViewCount) return new ListViewItem("");
            var l = _buf.ViewAt(index);
            var it = new ListViewItem(l.Text);
            if (l.System) { it.ForeColor = SysC; it.Font = _fontSys; }
            else
            {
                switch (l.Level)
                {
                    case LogLevel.Error: it.ForeColor = ErrC; break;
                    case LogLevel.Warn: it.ForeColor = WarnC; break;
                    case LogLevel.Debug: it.ForeColor = DbgC; break;
                }
            }
            return it;
        }

        internal ListViewItem ItemAt(int index) { return ItemFor(index); }

        void FitColumn()
        {
            if (_lv.Columns.Count == 0) return;
            int w = Math.Max(_lv.ClientSize.Width, _maxLen * _charW + 30);
            if (_lv.Columns[0].Width != w) _lv.Columns[0].Width = w;
        }

        void RefreshList()
        {
            _lv.VirtualListSize = _buf.ViewCount;
            FitColumn();
            if (_follow.Checked) ScrollToEnd();
            _lv.Invalidate();
            UpdateStatus();
        }

        void ScrollToEnd()
        {
            if (_buf.ViewCount > 0)
                try { _lv.EnsureVisible(_buf.ViewCount - 1); } catch { /* danh sách đang đổi kích thước */ }
        }

        // ---------- Nhận dòng từ luồng SSH ----------

        void Enqueue(string[] lines)
        {
            _queue.Enqueue(lines);
            int total = System.Threading.Interlocked.Add(ref _queued, lines.Length);
            // Quá nhiều dòng chờ (tạm dừng lâu / log tràn): bỏ gói CŨ NHẤT cho tới khi dưới ngưỡng
            while (total > MaxQueuedLines)
            {
                string[] old;
                if (!_queue.TryDequeue(out old)) break;
                total = System.Threading.Interlocked.Add(ref _queued, -old.Length);
                System.Threading.Interlocked.Add(ref _dropped, old.Length);
            }
        }

        /// Nạp tối đa MaxPerTick dòng từ hàng đợi vào bộ đệm (chạy trên luồng giao diện).
        void Drain()
        {
            if (_disposed || _pause.Checked) return;
            var batch = new List<string>();
            string[] chunk;
            while (batch.Count < MaxPerTick && _queue.TryDequeue(out chunk))
            {
                System.Threading.Interlocked.Add(ref _queued, -chunk.Length);
                batch.AddRange(chunk);
            }
            if (batch.Count == 0) return;
            _buf.AddFromTail(batch);
            foreach (var t in batch) if (t.Length > _maxLen) _maxLen = t.Length;
            RefreshList();
        }

        /// Cho selftest: nạp dòng như thể vừa nhận từ SSH rồi chạy một nhịp xử lý (không cần kết nối thật).
        internal void FeedForTest(params string[] lines) { Enqueue(lines); Drain(); }

        // ---------- Phiên theo dõi ----------

        void StartSession()
        {
            var path = _commandFor != null ? _title : (_path.Text ?? "").Trim();
            int n = InitialChoices[Math.Max(0, _initial.SelectedIndex)];
            LogSession s;
            try { s = _commandFor != null ? new LogSession(_ci, _commandFor, n, _auto.Checked) : new LogSession(_ci, path, n, _auto.Checked); }
            catch (ArgumentException ex) { MessageBox.Show(ex.Message, "Không theo dõi được", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            _runningPath = path;
            _hadReconnect = false;
            s.Lines += Enqueue;
            s.StateChanged += (st, msg) => OnState(s, st, msg);
            _session = s;
            _btnStart.Text = "Dừng";
            _path.Enabled = _initial.Enabled = _auto.Enabled = false;
            _buf.AddSystem("— bắt đầu theo dõi " + path + " (" + _server + ") lúc " + DateTime.Now.ToString("HH:mm:ss") + " —");
            RefreshList();
            s.Start();
        }

        void StopSession()
        {
            var s = _session; _session = null;
            if (s != null) s.Stop();
            _state = LogState.Stopped;
            ResetControls();
            _buf.AddSystem("— đã dừng lúc " + DateTime.Now.ToString("HH:mm:ss") + " —");
            RefreshList();
        }

        void ResetControls()
        {
            _btnStart.Text = "Bắt đầu";
            _path.Enabled = _commandFor == null;         // chế độ lệnh: ô tiêu đề luôn bị khóa
            _initial.Enabled = _auto.Enabled = true;
        }

        void OnState(LogSession from, LogState st, string msg)
        {
            if (_disposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (_disposed || from != _session) return;
                    _state = st; _stateMsg = msg;
                    if (st == LogState.Running)
                    {
                        if (_commandFor == null) LogPathStore.Add(_hostId, _runningPath);
                        if (_hadReconnect)
                            _buf.AddSystem("— đã nối lại lúc " + DateTime.Now.ToString("HH:mm:ss") + " — các dòng ghi trong lúc mất kết nối bị thiếu —");
                    }
                    else if (st == LogState.Reconnecting && msg.StartsWith("mất kết nối"))
                    {
                        _hadReconnect = true;
                        _buf.AddSystem("— " + msg + " —");
                    }
                    else if (st == LogState.Failed || st == LogState.Stopped)
                    {
                        _session = null;
                        ResetControls();
                        _buf.AddSystem("— " + (st == LogState.Failed ? "LỖI: " : "dừng: ") + msg + " —");
                    }
                    RefreshList();
                }));
            }
            catch (InvalidOperationException) { /* đang đóng form */ }
        }

        void UpdateStatus()
        {
            string st;
            switch (_state)
            {
                case LogState.Connecting: st = "đang kết nối…"; break;
                case LogState.Running: st = "đang theo dõi " + _runningPath; break;
                case LogState.Reconnecting: st = "mất kết nối — " + _stateMsg; break;
                case LogState.Failed: st = "lỗi: " + _stateMsg; break;
                case LogState.Stopped: st = "đã dừng"; break;
                default: st = "chưa bắt đầu — nhập đường dẫn file log rồi bấm Bắt đầu"; break;
            }
            var sb = new StringBuilder(_server + " · " + st + " · " + _buf.TotalCount + " dòng");
            if (_buf.Filter.Active) sb.Append(" (hiện " + _buf.ViewCount + ")");
            if (_pause.Checked) sb.Append(" · ĐANG TẠM DỪNG" + (_queued > 0 ? " (" + _queued + " dòng chờ)" : ""));
            if (_dropped > 0) sb.Append(" · đã bỏ " + _dropped + " dòng cũ do tràn");
            if (_filterError != null) { _status.ForeColor = ErrC; sb.Append(" · regex sai: " + _filterError); }
            else _status.ForeColor = (_state == LogState.Failed || _state == LogState.Reconnecting) ? ErrC : ThemeManager.Text;
            _status.Text = sb.ToString();
        }

        // ---------- Bộ lọc ----------

        void ScheduleFilter() { _filterDebounce.Stop(); _filterDebounce.Start(); }

        internal void ApplyFilterNow()
        {
            var f = new LogFilter
            {
                Text = _filter.Text ?? "", UseRegex = _regex.Checked, CaseSensitive = _case.Checked,
                Level = _level.SelectedIndex == 2 ? LevelFilter.ErrorOnly : (_level.SelectedIndex == 1 ? LevelFilter.WarnUp : LevelFilter.All)
            };
            _filterError = _buf.SetFilter(f);
            _filter.BackColor = _filterError != null ? (ThemeManager.IsDark ? Color.FromArgb(0x5A, 0x2A, 0x2A) : Color.FromArgb(0xFF, 0xE0, 0xE0)) : ThemeManager.Surface;     // báo regex sai ngay trên ô nhập
            RefreshList();
        }

        // ---------- Bàn phím / sao chép / lưu ----------

        void Lv_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.C) { CopySelected(); e.Handled = true; }
            else if (e.Control && e.KeyCode == Keys.A) { SelectAll(); e.Handled = true; }
            else if (e.KeyCode == Keys.End) { _follow.Checked = true; ScrollToEnd(); }
            else if (e.KeyCode == Keys.Up || e.KeyCode == Keys.PageUp || e.KeyCode == Keys.Home) _follow.Checked = false;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.F)) { _filter.Focus(); _filter.SelectAll(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void SelectAll()
        {
            _lv.BeginUpdate();
            try { for (int i = 0; i < _buf.ViewCount; i++) _lv.SelectedIndices.Add(i); }
            finally { _lv.EndUpdate(); }
        }

        /// Nội dung các dòng đang chọn (mỗi dòng một hàng). Rỗng nếu chưa chọn gì.
        internal string SelectedText()
        {
            var sb = new StringBuilder();
            foreach (int i in _lv.SelectedIndices.Cast<int>().OrderBy(x => x))
                if (i < _buf.ViewCount) sb.Append(_buf.ViewAt(i).Text).Append("\r\n");
            return sb.ToString();
        }

        void CopySelected()
        {
            var t = SelectedText();
            if (t.Length == 0) { _status.Text = "Chọn dòng cần sao chép trước (Ctrl+A chọn tất cả)."; return; }
            try { Clipboard.SetText(t); } catch { /* clipboard đang bị app khác giữ */ }
        }

        void SaveToFile()
        {
            using (var d = new SaveFileDialog
            {
                Title = "Lưu log đang hiển thị", Filter = "Log (*.log;*.txt)|*.log;*.txt|Mọi tệp|*.*",
                FileName = (_server + "-" + Path.GetFileName((_runningPath ?? "").TrimEnd('/'))).Trim('-') + ".log"
            })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                try
                {
                    // Chỉ lưu các dòng ĐANG HIỂN THỊ (đã lọc), kể cả dòng hệ thống — người dùng thấy gì lưu nấy.
                    File.WriteAllLines(d.FileName, _buf.ViewSnapshot().Select(l => l.Text), new UTF8Encoding(false));
                    _status.Text = "Đã lưu " + _buf.ViewCount + " dòng vào " + d.FileName;
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Không lưu được", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        /// Người dùng đã cuộn lên đọc / nhảy xuống cuối — để selftest kiểm tra logic tự cuộn.
        internal void UserScrolledUp() { _follow.Checked = false; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposed = true;
                _tick.Stop(); _tick.Dispose();
                _filterDebounce.Stop(); _filterDebounce.Dispose();
                var s = _session; _session = null;
                if (s != null) s.Dispose();        // đóng kênh SSH → server dọn tail (xem LogCommand.Build)
                if (_font != null) _font.Dispose();
                if (_fontSys != null) _fontSys.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
