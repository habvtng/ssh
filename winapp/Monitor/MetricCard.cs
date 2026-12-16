// Thẻ số đo của một server: thanh CPU + RAM, biểu đồ lịch sử CPU / mạng / đĩa I/O (chung một trục thời gian),
// và dòng chi tiết (tải, uptime, đĩa…). Rê chuột vào biểu đồ → con trỏ dọc + số chính xác ở cả ba biểu đồ.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TreSSH.Monitor
{
    public class MetricCard : Control
    {
        readonly string _title;
        readonly MetricHistory _hist = new MetricHistory();
        double _intervalSec = 3;
        int _hoverX = -1;             // toạ độ X con trỏ chuột trong thẻ (-1 = không rê)
        HostMetric _m;
        List<string> _alerts = new List<string>();
        bool _waiting = true;

        // Màu theo mức: <70% xanh, <90% cam, còn lại đỏ (giống app macOS).
        static readonly Color Green = Color.FromArgb(0x2F, 0xA8, 0x4A);
        static readonly Color Orange = Color.FromArgb(0xE0, 0x9A, 0x20);
        static readonly Color Red = Color.FromArgb(0xD0, 0x40, 0x40);
        static readonly Color Down = Color.FromArgb(0x2F, 0x7D, 0xD8);     // ↓ nhận
        static readonly Color Up = Color.FromArgb(0xA3, 0x47, 0xBA);       // ↑ gửi
        static readonly Color Read = Color.FromArgb(0x2A, 0x9D, 0x8F);     // đọc đĩa (xanh ngọc)
        static readonly Color Write = Color.FromArgb(0xE7, 0x6F, 0x51);    // ghi đĩa (cam san hô)
        static readonly Color Track = Color.FromArgb(0xE4, 0xE4, 0xE8);
        static readonly Color ChartBg = Color.FromArgb(0xF4, 0xF4, 0xF7);

        public MetricCard(string title)
        {
            _title = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(380, 330);
            Margin = new Padding(8);
            BackColor = Color.White;
        }

        /// Danh sách cảnh báo đang hiệu lực (rỗng = bình thường). Thẻ viền đỏ + nêu rõ từng cảnh báo.
        public void SetAlerts(IList<string> alerts)
        {
            _alerts = alerts == null ? new List<string>() : new List<string>(alerts);
            Invalidate();
        }

        public bool HasAlerts { get { return _alerts.Count > 0; } }

        const int Pad = 12;

        /// Chu kỳ làm mới (giây) — quyết định cửa sổ thời gian của biểu đồ và khi nào coi là "đứt quãng".
        public double IntervalSec
        {
            get { return _intervalSec; }
            set { _intervalSec = Math.Max(1, value); Invalidate(); }
        }

        // Ba biểu đồ (tọa độ trong thẻ). Public nội bộ để selftest CI đếm điểm ảnh đúng vùng.
        internal Rectangle CpuChart { get { return new Rectangle(Pad, 88, Width - Pad * 2, 48); } }
        internal Rectangle NetChart { get { return new Rectangle(Pad, 160, Width - Pad * 2, 36); } }
        internal Rectangle IoChart { get { return new Rectangle(Pad, 220, Width - Pad * 2, 36); } }

        double WindowSec { get { return MetricHistory.WindowFor(_intervalSec); } }

        // ---- Rê chuột: con trỏ dọc đồng bộ thời gian trên cả ba biểu đồ ----
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool over = CpuChart.Contains(e.Location) || NetChart.Contains(e.Location) || IoChart.Contains(e.Location);
            int x = over ? e.X : -1;
            if (x != _hoverX) { _hoverX = x; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (_hoverX != -1) { _hoverX = -1; Invalidate(); }
        }

        /// Đặt vị trí con trỏ (selftest dùng thay cho chuột thật).
        internal void HoverAtX(int x) { _hoverX = x; Invalidate(); }

        /// Mẫu đang được trỏ tới (cùng thời điểm cho cả ba biểu đồ), hoặc null nếu không rê chuột / chưa có dữ liệu.
        MetricSample? HoveredSample()
        {
            if (_hoverX < 0) return null;
            var w = _hist.Window(WindowSec);
            if (w.Count == 0) return null;
            var r = CpuChart;
            var right = w[w.Count - 1].T;
            var t = right.AddSeconds(-WindowSec + (double)(_hoverX - r.Left) / r.Width * WindowSec);
            int i = MetricHistory.Nearest(w, t);
            return i < 0 ? (MetricSample?)null : w[i];
        }

        /// Biểu đồ chart (0 = CPU, 1 = mạng, 2 = đĩa) có số liệu thật nào trong cửa sổ hiện tại không (NaN = không có).
        /// Selftest dùng để kiểm "không vẽ đường khi không có số liệu" bằng logic, vì đếm điểm ảnh gần vùng chữ
        /// "không có số liệu" không đáng tin (ClearType tạo viền màu quanh chữ).
        internal bool ChartHasData(int chart)
        {
            foreach (var x in _hist.Window(WindowSec))
            {
                double v = chart == 0 ? x.Cpu : (chart == 1 ? x.NetDown : x.IoRead);
                if (!double.IsNaN(v)) return true;
            }
            return false;
        }

        /// Chữ hiện khi rê chuột ở biểu đồ chart (0 = CPU, 1 = mạng, 2 = đĩa); null nếu không rê.
        internal string Readout(int chart)
        {
            var s = HoveredSample();
            if (!s.HasValue) return null;
            var v = s.Value; var time = v.T.ToString("HH:mm:ss");
            if (chart == 0) return time + "  " + Math.Round(v.Cpu) + "%";
            if (chart == 1) return double.IsNaN(v.NetDown) ? time + "  —" : time + "  ↓" + MetricFormat.Rate(v.NetDown) + " ↑" + MetricFormat.Rate(v.NetUp);
            return double.IsNaN(v.IoRead) ? time + "  —" : time + "  đọc " + MetricFormat.Rate(v.IoRead) + " ghi " + MetricFormat.Rate(v.IoWrite);
        }

        /// Cập nhật số đo mới (gọi trên UI thread).
        public void Apply(HostMetric m)
        {
            _waiting = false;
            if (m.HasData)
            {
                _m = m;
                _hist.Add(m);          // lịch sử theo thời gian thực của từng mẫu → vẽ biểu đồ
            }
            else if (_m != null)
            {
                _m = new HostMetric   // giữ số cũ nhưng đánh dấu lỗi, để thẻ không nhấp nháy trống
                {
                    HasData = true, At = _m.At, Error = m.Error, Cpu = _m.Cpu, Cores = _m.Cores, Load = _m.Load,
                    UptimeSec = _m.UptimeSec, MemTotal = _m.MemTotal, MemUsed = _m.MemUsed,
                    DiskSize = _m.DiskSize, DiskUsed = _m.DiskUsed, TempC = _m.TempC,
                    HasNet = _m.HasNet, NetDown = _m.NetDown, NetUp = _m.NetUp,
                    HasIo = _m.HasIo, IoRead = _m.IoRead, IoWrite = _m.IoWrite
                };
            }
            else _m = m;
            Invalidate();
        }

        static Color Level(double f) { return f < 0.7 ? Green : (f < 0.9 ? Orange : Red); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(BackColor);
            bool alarm = _alerts.Count > 0;
            using (var pen = new Pen(alarm ? Red : Color.FromArgb(0xD0, 0xD0, 0xD8), alarm ? 3f : 1f))
                g.DrawRectangle(pen, alarm ? 1 : 0, alarm ? 1 : 0, alarm ? Width - 3 : Width - 1, alarm ? Height - 3 : Height - 1);

            const int pad = 12;
            int w = Width - pad * 2;
            using (var bold = new Font(Font, FontStyle.Bold))
            using (var small = new Font(Font.FontFamily, Font.Size - 0.5f))
            using (var dim = new SolidBrush(Color.FromArgb(0x70, 0x70, 0x78)))
            using (var ink = new SolidBrush(Color.FromArgb(0x20, 0x20, 0x28)))
            {
                g.DrawString(_title, bold, ink, pad, 8);

                // Trạng thái bên phải tiêu đề
                bool online = _m != null && _m.Error == null && _m.HasData;
                string state = alarm ? "⚠ cảnh báo" : (_waiting ? "đang đo…" : (online ? "● trực tuyến" : "● lỗi"));
                var stateColor = alarm ? Red : (_waiting ? Color.Gray : (online ? Green : Red));
                var ssz = g.MeasureString(state, small);
                using (var sb = new SolidBrush(stateColor)) g.DrawString(state, small, sb, Width - pad - ssz.Width, 10);

                if (alarm)
                    using (var ab = new SolidBrush(Red))
                        g.DrawString("⚠ " + string.Join("  ·  ", _alerts), bold, ab, new RectangleF(pad, Height - 60, w, 20));

                if (_m == null || !_m.HasData)
                {
                    if (!_waiting && _m != null && _m.Error != null)
                        using (var rb = new SolidBrush(Red))
                            g.DrawString(_m.Error, small, rb, new RectangleF(pad, 36, w, Height - 36 - 70));
                    return;
                }

                // CPU
                DrawBar(g, small, ink, dim, pad, 34, w, "CPU", _m.Cpu / 100.0,
                        ((int)Math.Round(_m.Cpu)) + "%" + (_m.Cores > 0 ? "  ·  " + _m.Cores + " lõi" : ""));
                // RAM
                DrawBar(g, small, ink, dim, pad, 60, w, "RAM", _m.MemFraction,
                        MetricFormat.Bytes(_m.MemUsed) + " / " + MetricFormat.Bytes(_m.MemTotal) + "  ·  " + (int)Math.Round(_m.MemFraction * 100) + "%");

                var win = _hist.Window(WindowSec);
                var right = win.Count > 0 ? win[win.Count - 1].T : _m.At;
                string windowText = WindowSec >= 600 ? (int)(WindowSec / 60) + " phút" : (WindowSec / 60).ToString("0.#") + " phút";
                var cpuS = new[] { new Series { Get = x => x.Cpu, Color = Green } };
                DrawChart(g, small, CpuChart, win, right, cpuS, 100, windowText + " gần nhất", "100%", 0);

                // Mạng + đĩa I/O: dòng chữ là tốc độ tức thời (đo ~0,5s), bên dưới là biểu đồ lịch sử cùng trục thời gian.
                // Không có số liệu thì hiện "—", không phải 0.
                g.DrawString("Mạng", small, dim, pad, 144);
                float nx = pad + 38;
                if (_m.HasNet)
                {
                    nx = Seg(g, small, Down, "↓", nx, 144, 4);
                    nx = Seg(g, small, Color.FromArgb(0x20, 0x20, 0x28), MetricFormat.Rate(_m.NetDown), nx, 144, 16);
                    nx = Seg(g, small, Up, "↑", nx, 144, 4);
                    Seg(g, small, Color.FromArgb(0x20, 0x20, 0x28), MetricFormat.Rate(_m.NetUp), nx, 144, 0);
                }
                else g.DrawString("—", small, dim, nx, 144);
                double netMax = 0;
                foreach (var x in win) { if (!double.IsNaN(x.NetDown)) netMax = Math.Max(netMax, Math.Max(x.NetDown, x.NetUp)); }
                double netScale = MetricHistory.NiceCeil(netMax, MetricHistory.NetFloor);
                DrawChart(g, small, NetChart, win, right,
                          new[] { new Series { Get = x => x.NetDown, Color = Down }, new Series { Get = x => x.NetUp, Color = Up } },
                          netScale, null, "tối đa " + MetricFormat.Rate(netScale), 1);

                g.DrawString("Đĩa", small, dim, pad, 204);
                float dx = pad + 38;
                if (_m.HasIo)
                {
                    dx = Seg(g, small, Read, "đọc", dx, 204, 4);
                    dx = Seg(g, small, Color.FromArgb(0x20, 0x20, 0x28), MetricFormat.Rate(_m.IoRead), dx, 204, 16);
                    dx = Seg(g, small, Write, "ghi", dx, 204, 4);
                    Seg(g, small, Color.FromArgb(0x20, 0x20, 0x28), MetricFormat.Rate(_m.IoWrite), dx, 204, 0);
                }
                else g.DrawString("—", small, dim, dx, 204);
                double ioMax = 0;
                foreach (var x in win) { if (!double.IsNaN(x.IoRead)) ioMax = Math.Max(ioMax, Math.Max(x.IoRead, x.IoWrite)); }
                double ioScale = MetricHistory.NiceCeil(ioMax, MetricHistory.IoFloor);
                DrawChart(g, small, IoChart, win, right,
                          new[] { new Series { Get = x => x.IoRead, Color = Read }, new Series { Get = x => x.IoWrite, Color = Write } },
                          ioScale, null, "tối đa " + MetricFormat.Rate(ioScale), 2);

                // Dòng chi tiết
                var parts = new List<string>();
                if (_m.Load.Length > 0) parts.Add("tải " + _m.Load);
                if (_m.UptimeSec > 0) parts.Add("chạy " + MetricFormat.Uptime(_m.UptimeSec));
                if (_m.DiskSize > 0) parts.Add("đĩa " + (int)Math.Round(_m.DiskFraction * 100) + "%");
                if (_m.TempC.HasValue) parts.Add(((int)Math.Round(_m.TempC.Value)) + "°C");
                g.DrawString(string.Join("  ·  ", parts), small, dim, pad, Height - 26);

                if (_m.Error != null)   // đo lỗi nhưng còn số cũ: báo nhỏ ở góc
                    using (var rb = new SolidBrush(Red))
                        g.DrawString("mất kết nối — hiển thị số cũ", small, rb, pad, Height - 42);
            }
        }

        /// Vẽ một đoạn chữ màu rồi trả về toạ độ X để vẽ đoạn kế tiếp = hết chữ + gap (pixel).
        /// GenericTypographic không cộng khoảng đệm nên các đoạn khít nhau, và khoảng cách do ta quyết định.
        static float Seg(Graphics g, Font f, Color c, string text, float x, float y, float gap)
        {
            using (var b = new SolidBrush(c))
            {
                g.DrawString(text, f, b, x, y, StringFormat.GenericTypographic);
                return x + g.MeasureString(text, f, int.MaxValue, StringFormat.GenericTypographic).Width + gap;
            }
        }

        void DrawBar(Graphics g, Font small, Brush ink, Brush dim, int x, int y, int w, string label, double f, string text)
        {
            g.DrawString(label, small, dim, x, y);
            int bx = x + 38, bw = w - 38, bh = 12;
            using (var tb = new SolidBrush(Track)) FillRound(g, tb, new Rectangle(bx, y + 2, bw, bh), 6);
            int fw = (int)Math.Round(bw * Math.Max(0, Math.Min(1, f)));
            if (fw > 0) using (var fb = new SolidBrush(Level(f))) FillRound(g, fb, new Rectangle(bx, y + 2, Math.Max(fw, 8), bh), 6);
            g.DrawString(text, small, ink, bx, y + 16);
        }

        class Series
        {
            public Func<MetricSample, double> Get;
            public Color Color;
        }

        /// Vẽ một biểu đồ vùng: trục X là THỜI GIAN thực (cửa sổ windowSec kết thúc ở mẫu mới nhất), trục Y từ 0 đến yMax.
        /// Đường bị ĐỨT ở chỗ không có số liệu (NaN) hoặc hai mẫu cách nhau quá xa (server mất kết nối) —
        /// nối liền chỗ đó sẽ vẽ ra số liệu không hề tồn tại.
        void DrawChart(Graphics g, Font small, Rectangle r, List<MetricSample> w, DateTime right, Series[] series,
                       double yMax, string leftLabel, string rightLabel, int chartIndex)
        {
            using (var bg = new SolidBrush(ChartBg)) g.FillRectangle(bg, r);
            double win = WindowSec;
            var left = right.AddSeconds(-win);
            Func<DateTime, float> X = t => r.Left + (float)((t - left).TotalSeconds / win * r.Width);
            Func<double, float> Y = v => r.Bottom - 1 - (float)(Math.Max(0, Math.Min(1, v / yMax)) * (r.Height - 2));

            bool any = false;
            foreach (var se in series)
            {
                var seg = new List<PointF>();
                MetricSample? prev = null;
                Action flush = () =>
                {
                    if (seg.Count >= 2)
                    {
                        var fill = new List<PointF>(seg);
                        fill.Add(new PointF(seg[seg.Count - 1].X, r.Bottom));
                        fill.Add(new PointF(seg[0].X, r.Bottom));
                        using (var fb = new SolidBrush(Color.FromArgb(series.Length > 1 ? 38 : 55, se.Color))) g.FillPolygon(fb, fill.ToArray());
                        using (var pen = new Pen(se.Color, 1.5f)) g.DrawLines(pen, seg.ToArray());
                    }
                    else if (seg.Count == 1)   // mẫu đứng một mình giữa hai chỗ đứt → chấm tròn nhỏ
                        using (var sb = new SolidBrush(se.Color)) g.FillEllipse(sb, seg[0].X - 1.5f, seg[0].Y - 1.5f, 3, 3);
                    seg.Clear();
                };
                foreach (var x in w)
                {
                    double v = se.Get(x);
                    bool gap = prev.HasValue && MetricHistory.IsGap(prev.Value.T, x.T, _intervalSec);
                    if (double.IsNaN(v) || gap) flush();
                    if (!double.IsNaN(v)) { seg.Add(new PointF(X(x.T), Y(v))); any = true; }
                    prev = x;
                }
                flush();
            }

            using (var dim = new SolidBrush(Color.FromArgb(0x70, 0x70, 0x78)))
            using (var bgBrush = new SolidBrush(ChartBg))
            {
                if (!any)
                {
                    const string none = "không có số liệu";
                    var sz = g.MeasureString(none, small);
                    g.DrawString(w.Count < 2 && chartIndex == 0 ? "đang thu thập…" : none, small, dim, r.Left + (r.Width - sz.Width) / 2, r.Top + (r.Height - sz.Height) / 2);
                }

                // Con trỏ dọc (cùng thời điểm ở cả ba biểu đồ) + số chính xác thay cho nhãn thang
                string rightText = rightLabel;
                var hov = HoveredSample();
                if (hov.HasValue)
                {
                    float hx = X(hov.Value.T);
                    using (var pen = new Pen(Color.FromArgb(0x50, 0x50, 0x58), 1f) { DashStyle = DashStyle.Dash }) g.DrawLine(pen, hx, r.Top, hx, r.Bottom);
                    rightText = Readout(chartIndex);
                }

                if (!string.IsNullOrEmpty(leftLabel))
                {
                    var sz = g.MeasureString(leftLabel, small);
                    g.FillRectangle(bgBrush, r.Left + 2, r.Top + 1, sz.Width - 4, sz.Height - 3);
                    g.DrawString(leftLabel, small, dim, r.Left, r.Top);
                }
                if (!string.IsNullOrEmpty(rightText))
                {
                    var sz = g.MeasureString(rightText, small);
                    float tx = r.Right - sz.Width + 2;
                    g.FillRectangle(bgBrush, tx + 2, r.Top + 1, sz.Width - 4, sz.Height - 3);
                    using (var ink = new SolidBrush(hov.HasValue ? Color.FromArgb(0x20, 0x20, 0x28) : Color.FromArgb(0x70, 0x70, 0x78)))
                        g.DrawString(rightText, small, ink, tx, r.Top);
                }
            }
        }

        static void FillRound(Graphics g, Brush b, Rectangle r, int radius)
        {
            using (var p = new GraphicsPath())
            {
                int d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
                p.AddArc(r.X, r.Y, d, d, 180, 90);
                p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                g.FillPath(b, p);
            }
        }
    }
}
