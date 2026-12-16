// Lịch sử số đo của một server để vẽ biểu đồ. THUẦN logic (không WinForms/System.Drawing) → test headless được.
//
// Vẽ theo THỜI GIAN THỰC của từng mẫu (không phải theo số thứ tự): đổi chu kỳ làm mới 3s → 30s giữa chừng thì
// trục thời gian vẫn đúng, và lúc server mất kết nối (không có mẫu) biểu đồ hiện chỗ ĐỨT thay vì nối liền dối trá.
using System;
using System.Collections.Generic;

namespace TreSSH.Monitor
{
    /// Một mẫu đo. double.NaN = không có số liệu (vd máy không thấy đĩa vật lý).
    public struct MetricSample
    {
        public DateTime T;
        public double Cpu, NetDown, NetUp, IoRead, IoWrite;
    }

    public class MetricHistory
    {
        /// Giữ tối đa 1 giờ / 2000 mẫu (đủ cho cửa sổ 30 phút ở chu kỳ 30s hay 3 phút ở chu kỳ 2s).
        public const double KeepSeconds = 3600;
        public const int MaxSamples = 2000;

        // Sàn của thang: lưu lượng dưới mức này coi như "im lặng" → biểu đồ phẳng ở đáy, không phóng đại nhiễu
        // (vd 84 B/s của chính phiên SSH đang đo mà vẽ kín cả biểu đồ thì sai lệch).
        public const double NetFloor = 10 * 1024;      // 10 KB/s
        public const double IoFloor = 100 * 1024;      // 100 KB/s

        readonly List<MetricSample> _s = new List<MetricSample>();

        public int Count { get { return _s.Count; } }
        public MetricSample Last { get { return _s[_s.Count - 1]; } }

        public void Add(HostMetric m)
        {
            // Đồng hồ máy bị chỉnh lùi → bỏ mẫu đi ngược thời gian (không thì biểu đồ tự cắt chéo).
            if (_s.Count > 0 && m.At <= _s[_s.Count - 1].T) return;
            _s.Add(new MetricSample
            {
                T = m.At, Cpu = m.Cpu,
                NetDown = m.HasNet ? m.NetDown : double.NaN, NetUp = m.HasNet ? m.NetUp : double.NaN,
                IoRead = m.HasIo ? m.IoRead : double.NaN, IoWrite = m.HasIo ? m.IoWrite : double.NaN
            });
            var newest = _s[_s.Count - 1].T;
            int drop = 0;
            while (drop < _s.Count - 1 && ((newest - _s[drop].T).TotalSeconds > KeepSeconds || _s.Count - drop > MaxSamples)) drop++;
            if (drop > 0) _s.RemoveRange(0, drop);
        }

        /// Các mẫu nằm trong windowSec giây gần nhất (tính lùi từ mẫu mới nhất).
        public List<MetricSample> Window(double windowSec)
        {
            var w = new List<MetricSample>();
            if (_s.Count == 0) return w;
            var from = _s[_s.Count - 1].T.AddSeconds(-windowSec);
            foreach (var x in _s) if (x.T >= from) w.Add(x);
            return w;
        }

        /// Hai mẫu liền kề cách nhau quá xa → giữa chúng server không đo được (mất kết nối) → đứt nét, không nối liền.
        public static bool IsGap(DateTime a, DateTime b, double intervalSec)
        {
            return (b - a).TotalSeconds > 2.5 * intervalSec + 1;
        }

        /// Cửa sổ hiển thị: tối thiểu 3 phút, và đủ chứa ~60 mẫu khi chu kỳ dài (30s → 30 phút).
        public static double WindowFor(double intervalSec)
        {
            return Math.Max(180, Math.Min(1800, intervalSec * 60));
        }

        // Các bậc thang "đẹp" theo hệ nhị phân (khớp cách MetricFormat.Bytes chia 1024), để nhãn thang đọc được:
        // 1K 2K 5K 10K 20K 50K 100K 200K 500K 1.0M 2.0M 5.0M … thay vì 1.9M, 4.8M.
        static readonly double[] Steps = BuildSteps();
        static double[] BuildSteps()
        {
            var l = new List<double>();
            double unit = 1;
            for (int k = 0; k < 6; k++, unit *= 1024)
                foreach (var m in new double[] { 1, 2, 5, 10, 20, 50, 100, 200, 500 }) l.Add(m * unit);
            return l.ToArray();
        }

        /// Thang trục Y: bậc "đẹp" nhỏ nhất ≥ max(giá trị lớn nhất, sàn). Dùng chung cho cả 2 đường (nhận/gửi, đọc/ghi)
        /// để so sánh được độ lớn giữa chúng.
        public static double NiceCeil(double v, double floor)
        {
            if (double.IsNaN(v) || v < floor) v = floor;
            foreach (var s in Steps) if (s >= v) return s;
            return v;
        }

        /// Chỉ số mẫu gần thời điểm t nhất (để hiện số khi rê chuột). -1 nếu danh sách rỗng.
        public static int Nearest(List<MetricSample> w, DateTime t)
        {
            int best = -1; double bd = double.MaxValue;
            for (int i = 0; i < w.Count; i++)
            {
                var d = Math.Abs((w[i].T - t).TotalSeconds);
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }
    }
}
