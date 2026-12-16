// Thẻ số đo của một server: thanh CPU + RAM, biểu đồ CPU lịch sử, và dòng chi tiết (tải, uptime, đĩa…).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TreSSH.Monitor
{
    public class MetricCard : Control
    {
        public const int HistorySize = 60;

        readonly string _title;
        readonly List<double> _history = new List<double>();
        HostMetric _m;
        List<string> _alerts = new List<string>();
        bool _waiting = true;

        // Màu theo mức: <70% xanh, <90% cam, còn lại đỏ (giống app macOS).
        static readonly Color Green = Color.FromArgb(0x2F, 0xA8, 0x4A);
        static readonly Color Orange = Color.FromArgb(0xE0, 0x9A, 0x20);
        static readonly Color Red = Color.FromArgb(0xD0, 0x40, 0x40);
        static readonly Color Down = Color.FromArgb(0x2F, 0x7D, 0xD8);     // ↓ nhận
        static readonly Color Up = Color.FromArgb(0xA3, 0x47, 0xBA);       // ↑ gửi
        static readonly Color Track = Color.FromArgb(0xE4, 0xE4, 0xE8);

        public MetricCard(string title)
        {
            _title = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Size = new Size(380, 246);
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

        /// Cập nhật số đo mới (gọi trên UI thread).
        public void Apply(HostMetric m)
        {
            _waiting = false;
            if (m.HasData)
            {
                _m = m;
                _history.Add(m.Cpu);
                if (_history.Count > HistorySize) _history.RemoveAt(0);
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

                DrawSparkline(g, new Rectangle(pad, 88, w, 48));

                // Mạng + đĩa I/O: tốc độ tức thời (đo ~0,5s). Không có số liệu thì hiện "—", không phải 0.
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

                g.DrawString("Đĩa", small, dim, pad, 168);
                float dx = pad + 38;
                if (_m.HasIo)
                {
                    dx = Seg(g, small, Color.FromArgb(0x70, 0x70, 0x78), "đọc", dx, 168, 4);
                    dx = Seg(g, small, Color.FromArgb(0x20, 0x20, 0x28), MetricFormat.Rate(_m.IoRead), dx, 168, 16);
                    dx = Seg(g, small, Color.FromArgb(0x70, 0x70, 0x78), "ghi", dx, 168, 4);
                    Seg(g, small, Color.FromArgb(0x20, 0x20, 0x28), MetricFormat.Rate(_m.IoWrite), dx, 168, 0);
                }
                else g.DrawString("—", small, dim, dx, 168);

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

        // Biểu đồ vùng của CPU trong ~3 phút gần nhất (60 mẫu x 3s).
        void DrawSparkline(Graphics g, Rectangle r)
        {
            using (var bg = new SolidBrush(Color.FromArgb(0xF4, 0xF4, 0xF7))) g.FillRectangle(bg, r);
            if (_history.Count < 2) return;

            var pts = new List<PointF>();
            float step = r.Width / (float)(HistorySize - 1);
            float startX = r.Right - step * (_history.Count - 1);
            for (int i = 0; i < _history.Count; i++)
            {
                float yy = r.Bottom - (float)(_history[i] / 100.0) * (r.Height - 2) - 1;
                pts.Add(new PointF(startX + step * i, yy));
            }
            var fill = new List<PointF>(pts);
            fill.Add(new PointF(pts[pts.Count - 1].X, r.Bottom));
            fill.Add(new PointF(pts[0].X, r.Bottom));
            using (var fb = new SolidBrush(Color.FromArgb(50, Green))) g.FillPolygon(fb, fill.ToArray());
            using (var pen = new Pen(Green, 1.5f)) g.DrawLines(pen, pts.ToArray());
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
