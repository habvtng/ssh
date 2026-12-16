// Tab "Giám sát": một thẻ CPU/RAM cho mỗi server, tự làm mới theo chu kỳ.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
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
        bool _disposed;

        static readonly int[] Intervals = { 2, 3, 5, 10, 30 };

        public MonitorPage()
        {
            Dock = DockStyle.Fill;

            var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(8, 4, 8, 0) };
            var cbo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
            foreach (var s in Intervals) cbo.Items.Add(s + " giây");
            cbo.SelectedIndex = 1;
            cbo.SelectedIndexChanged += (s, e) => { _timer.Interval = Intervals[cbo.SelectedIndex] * 1000; };
            var now = new Button { Text = "Đo ngay", AutoSize = true };
            now.Click += (s, e) => PollAll();
            bar.Controls.Add(new Label { Text = "Làm mới mỗi:", AutoSize = true, Padding = new Padding(0, 6, 4, 0) });
            bar.Controls.Add(cbo);
            bar.Controls.Add(now);

            Controls.Add(_flow);
            Controls.Add(_empty);
            Controls.Add(bar);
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
            var e = new Entry { Host = h, Signature = sig, Card = new MetricCard(h.Display + "   " + h.Username + "@" + h.Host) };
            try { e.Poller = new MetricsPoller(SshAuth.Build(h)); }
            catch (Exception ex) { e.Card.Apply(new HostMetric { Error = ex.Message }); }   // vd file key bị mất
            _entries[h.Id] = e;
        }

        void Remove(string id)
        {
            Entry e;
            if (!_entries.TryGetValue(id, out e)) return;
            e.Dead = true;
            _entries.Remove(id);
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
                if (!e.Dead && !_disposed) e.Card.Apply(m);
            }
            catch { /* thẻ đã bị hủy giữa chừng */ }
            finally { e.Busy = false; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposed = true;
                _timer.Stop(); _timer.Dispose();
                foreach (var id in _entries.Keys.ToList()) Remove(id);
            }
            base.Dispose(disposing);
        }
    }
}
