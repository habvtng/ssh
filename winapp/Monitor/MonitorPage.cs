// Tab "Giám sát": một thẻ CPU/RAM cho mỗi server, tự làm mới theo chu kỳ.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Media;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TreSSH.Monitor
{
    public class MonitorPage : Panel
    {
        class Entry
        {
            public HostInfo Host;
            public string Signature;
            public MetricCard Card;
            public MetricsPoller Poller;
            public bool Busy;
            public bool Dead;
        }

        readonly FlowLayoutPanel _flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(8) };
        readonly Label _empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = SystemColors.GrayText,
                                            Text = "Chưa có server nào.\nThêm server ở Server → Quản lý server." };
        readonly Timer _timer = new Timer();
        readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>();
        readonly AlertEngine _engine = new AlertEngine { Settings = AlertStore.Load() };
        readonly ListView _log = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
        readonly Label _alertInfo = new Label { AutoSize = true, Padding = new Padding(14, 6, 0, 0), ForeColor = SystemColors.GrayText };
        const int MaxLog = 300;
        int _intervalSec = 3;
        bool _disposed;

        /// Có cảnh báo mới (hoặc đã ổn) — cửa sổ chính dùng để hiện thông báo ở khay hệ thống.
        public event Action<AlertEvent> AlertRaised;

        /// Nhấp đúp vào thẻ một server → cửa sổ chính mở tab Tiến trình của server đó.
        public event Action<HostInfo> ProcessesRequested;
        readonly ToolTip _tip = new ToolTip();

        // Để selftest CI kiểm tra bố cục (toolbar trên, thẻ giữa, nhật ký dưới).
        internal Control ToolbarPanel { get; private set; }
        internal Control LogPanel { get; private set; }
        internal Control CardsPanel { get { return _flow; } }

        static readonly int[] Intervals = { 2, 3, 5, 10, 30 };

        public MonitorPage()
        {
            Dock = DockStyle.Fill;

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 4, 8, 0), WrapContents = true };
            var cbo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
            foreach (var s in Intervals) cbo.Items.Add(s + " giây");
            cbo.SelectedIndex = 1;
            cbo.SelectedIndexChanged += (s, e) =>
            {
                _intervalSec = Intervals[cbo.SelectedIndex];
                _timer.Interval = _intervalSec * 1000;
                foreach (var en in _entries.Values) en.Card.IntervalSec = _intervalSec;   // đổi cửa sổ biểu đồ + ngưỡng "đứt quãng"
            };
            var now = new Button { Text = "Đo ngay", AutoSize = true };
            now.Click += (s, e) => PollAll();
            bar.Controls.Add(new Label { Text = "Làm mới mỗi:", AutoSize = true, Padding = new Padding(0, 6, 4, 0) });
            bar.Controls.Add(cbo);
            bar.Controls.Add(now);
            var alertBtn = new Button { Text = "⚠ Cảnh báo…", AutoSize = true };
            alertBtn.Click += (s, e) => ShowAlertSettings();
            bar.Controls.Add(alertBtn);
            bar.Controls.Add(_alertInfo);
            ToolbarPanel = bar;

            // Nhật ký cảnh báo ở đáy tab
            var logPanel = new Panel { Dock = DockStyle.Bottom, Height = 150 };
            var logHead = new Panel { Dock = DockStyle.Top, Height = 26 };
            var clear = new Button { Text = "Xóa nhật ký", AutoSize = true, Dock = DockStyle.Right };
            clear.Click += (s, e) => _log.Items.Clear();
            logHead.Controls.Add(clear);
            logHead.Controls.Add(new Label { Text = "NHẬT KÝ CẢNH BÁO", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                                             Padding = new Padding(10, 0, 0, 0), ForeColor = SystemColors.GrayText });
            _log.Columns.Add("Thời gian", 130);
            _log.Columns.Add("Server", 150);
            _log.Columns.Add("Mức", 80);
            _log.Columns.Add("Nội dung", 560);
            logPanel.Controls.Add(_log);
            logPanel.Controls.Add(logHead);
            LogPanel = logPanel;

            Controls.Add(_flow);
            Controls.Add(_empty);
            Controls.Add(logPanel);
            Controls.Add(bar);
            UpdateAlertSummary();
            _empty.BringToFront();

            _timer.Interval = Intervals[1] * 1000;
            _timer.Tick += (s, e) => PollAll();
            _timer.Start();
        }

        static string Sign(HostInfo h)
        {
            return string.Join("|", new[] { h.Label, h.Host, h.Port.ToString(), h.Username, h.AuthType, h.PasswordEnc, h.KeyPath, h.PassphraseEnc });
        }

        /// Đồng bộ danh sách thẻ với danh sách server (thêm / xóa / sửa).
        public void SetHosts(List<HostInfo> hosts)
        {
            var keep = new HashSet<string>(hosts.Select(h => h.Id));
            foreach (var id in _entries.Keys.Where(k => !keep.Contains(k)).ToList()) Remove(id);

            foreach (var h in hosts)
            {
                Entry e;
                string sig = Sign(h);
                if (_entries.TryGetValue(h.Id, out e) && e.Signature == sig) continue;
                if (e != null) Remove(h.Id);       // thông tin server đã sửa → tạo lại thẻ + kết nối mới
                Add(h, sig);
            }

            // Sắp lại đúng thứ tự danh sách server
            _flow.SuspendLayout();
            _flow.Controls.Clear();
            foreach (var h in hosts) _flow.Controls.Add(_entries[h.Id].Card);
            _flow.ResumeLayout();
            _empty.Visible = hosts.Count == 0;
            PollAll();
        }

        void Add(HostInfo h, string sig)
        {
            var e = new Entry { Host = h, Signature = sig, Card = new MetricCard(h.Display + "   " + h.Username + "@" + h.Host) { IntervalSec = _intervalSec } };
            try { e.Poller = new MetricsPoller(SshAuth.Build(h)); }
            catch (Exception ex) { e.Card.Apply(new HostMetric { Error = ex.Message }); }   // vd file key bị mất
            e.Card.DoubleClick += (a, b) => { var handler = ProcessesRequested; if (handler != null) handler(h); };
            _tip.SetToolTip(e.Card, "Nhấp đúp để xem danh sách tiến trình của " + h.Display);
            _entries[h.Id] = e;
        }

        void Remove(string id)
        {
            Entry e;
            if (!_entries.TryGetValue(id, out e)) return;
            e.Dead = true;
            _entries.Remove(id);
            _engine.Forget(id);
            e.Card.Dispose();
            if (e.Poller != null) e.Poller.Dispose();
        }

        void PollAll()
        {
            if (_disposed) return;
            foreach (var e in _entries.Values.ToList()) Poll(e);
        }

        // Mỗi server một luồng riêng; server chậm không làm kẹt server khác, và không dồn lượt đo chồng nhau.
        async void Poll(Entry e)
        {
            if (e.Busy || e.Dead || e.Poller == null) return;
            e.Busy = true;
            try
            {
                var poller = e.Poller;
                var m = await Task.Run(() => poller.Sample());
                if (!e.Dead && !_disposed) HandleResult(e, m);
            }
            catch { /* thẻ đã bị hủy giữa chừng */ }
            finally { e.Busy = false; }
        }

        // Chạy trên UI thread sau mỗi lần đo: cập nhật thẻ, đánh giá ngưỡng, ghi nhật ký, báo ra ngoài.
        void HandleResult(Entry e, HostMetric m)
        {
            e.Card.Apply(m);
            var events = _engine.Evaluate(e.Host.Id, e.Host.Display, m, DateTime.Now);
            e.Card.SetAlerts(_engine.Active(e.Host.Id));
            if (events.Count == 0) return;

            foreach (var ev in events)
            {
                LogEvent(ev);
                var h = AlertRaised;
                if (h != null) h(ev);
            }
            // Một tiếng cho cả đợt (nhiều cảnh báo cùng lúc không kêu chồng)
            if (_engine.Settings.Sound && events.Any(x => x.Kind == AlertKind.Fired))
                try { SystemSounds.Exclamation.Play(); } catch { }
        }

        void LogEvent(AlertEvent ev)
        {
            bool fired = ev.Kind == AlertKind.Fired;
            var it = new ListViewItem(ev.Time.ToString("dd/MM HH:mm:ss"));
            it.SubItems.Add(ev.HostName);
            it.SubItems.Add(fired ? "⚠ Cảnh báo" : "✔ Đã ổn");
            it.SubItems.Add(ev.Message);
            it.ForeColor = fired ? Color.FromArgb(0xB0, 0x20, 0x20) : Color.FromArgb(0x1F, 0x7A, 0x34);
            _log.Items.Insert(0, it);                              // mới nhất ở trên cùng
            while (_log.Items.Count > MaxLog) _log.Items.RemoveAt(_log.Items.Count - 1);
        }

        void ShowAlertSettings()
        {
            using (var f = new AlertSettingsForm(_engine.Settings))
            {
                if (f.ShowDialog(FindForm()) != DialogResult.OK || f.Result == null) return;
                try { AlertStore.Save(f.Result); }
                catch (Exception ex) { MessageBox.Show("Không lưu được cấu hình cảnh báo: " + ex.Message, "Lỗi", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                _engine.Settings = f.Result;
                foreach (var en in _entries.Values) en.Card.SetAlerts(_engine.Active(en.Host.Id));
                UpdateAlertSummary();
            }
        }

        void UpdateAlertSummary()
        {
            var s = _engine.Settings;
            if (!s.Enabled) { _alertInfo.Text = "Cảnh báo: TẮT"; return; }
            var parts = new List<string>();
            if (s.CpuOn) parts.Add("CPU ≥ " + s.CpuPct + "%");
            if (s.RamOn) parts.Add("RAM ≥ " + s.RamPct + "%");
            if (s.DiskOn) parts.Add("Đĩa ≥ " + s.DiskPct + "%");
            if (s.OfflineOn) parts.Add("mất kết nối");
            _alertInfo.Text = "Cảnh báo: " + (parts.Count == 0 ? "chưa chọn loại nào" : string.Join(" · ", parts))
                            + (s.DurationSec > 0 ? " · sau " + AlertEngine.DurationText(s.DurationSec) : " · báo ngay");
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposed = true;
                _timer.Stop(); _timer.Dispose();
                foreach (var id in _entries.Keys.ToList()) Remove(id);
                _tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
