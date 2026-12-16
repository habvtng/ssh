// Bộ máy cảnh báo vượt ngưỡng cho giám sát. THUẦN logic (không WinForms, thời gian truyền vào)
// → test được từng kịch bản bằng đồng hồ giả lập, không phải chờ thật.
//
// Quy tắc cho mỗi (server, loại cảnh báo):
//   - Điều kiện vi phạm phải KÉO DÀI đủ DurationSec mới báo → một cú nhảy 3 giây không làm phiền.
//   - Báo MỘT lần cho mỗi sự cố (không lặp lại mỗi lần đo); khi hồi phục báo "đã ổn".
//   - Hồi phục cần xuống dưới ngưỡng - 3 điểm % (độ trễ) → số đo dao động quanh ngưỡng không gây báo/tắt liên tục.
//   - "Mất kết nối" cần ≥ 2 lần đo lỗi liên tiếp VÀ đủ thời gian; chỉ tính lỗi kết nối thật (HostMetric.Unreachable),
//     server không phải Linux (không có /proc) KHÔNG bị báo là mất kết nối.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace TreSSH.Monitor
{
    public enum AlertRule { Cpu, Ram, Disk, Offline }
    public enum AlertKind { Fired, Cleared }

    public class AlertEvent
    {
        public DateTime Time;
        public string HostId;
        public string HostName;
        public AlertRule Rule;
        public AlertKind Kind;
        public string Message;
    }

    public class AlertSettings
    {
        public bool Enabled = true;
        public bool CpuOn = true, RamOn = true, DiskOn = true, OfflineOn = true;
        public int CpuPct = 90, RamPct = 90, DiskPct = 90;
        /// Vi phạm phải kéo dài bao lâu mới báo (giây). 0 = báo ngay.
        public int DurationSec = 60;
        public bool Sound = true;

        /// Kẹp giá trị về khoảng hợp lệ (file cấu hình có thể bị sửa tay / hỏng).
        public AlertSettings Normalized()
        {
            Func<int, int> pct = v => Math.Max(1, Math.Min(100, v));
            CpuPct = pct(CpuPct); RamPct = pct(RamPct); DiskPct = pct(DiskPct);
            DurationSec = Math.Max(0, Math.Min(3600, DurationSec));
            return this;
        }
    }

    public static class AlertStore
    {
        public static string DefaultPath { get { return Path.Combine(HostStore.Dir, "alerts.json"); } }

        public static AlertSettings Load(string path = null)
        {
            try
            {
                path = path ?? DefaultPath;
                if (!File.Exists(path)) return new AlertSettings();
                var s = JsonConvert.DeserializeObject<AlertSettings>(File.ReadAllText(path, Encoding.UTF8));
                return (s ?? new AlertSettings()).Normalized();
            }
            catch { return new AlertSettings(); }      // file hỏng → dùng mặc định, không làm app không mở được
        }

        public static void Save(AlertSettings s, string path = null)
        {
            path = path ?? DefaultPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonConvert.SerializeObject(s, Formatting.Indented), Encoding.UTF8);
        }
    }

    public class AlertEngine
    {
        /// Phải xuống dưới (ngưỡng - HysteresisPct) mới coi là đã ổn.
        public const int HysteresisPct = 3;
        /// Số lần đo lỗi liên tiếp tối thiểu trước khi báo mất kết nối (tránh báo vì 1 lần chập chờn).
        public const int MinOfflineFailures = 2;

        class RuleState
        {
            public DateTime? Since;     // lúc điều kiện vi phạm bắt đầu (null = đang không vi phạm)
            public bool Active;
            public string Text = "";    // nội dung ngắn hiển thị trên thẻ khi đang cảnh báo
        }

        class HostState
        {
            public readonly Dictionary<AlertRule, RuleState> Rules = new Dictionary<AlertRule, RuleState>();
            public int FailStreak;
            public RuleState Get(AlertRule r)
            {
                RuleState s;
                if (!Rules.TryGetValue(r, out s)) { s = new RuleState(); Rules[r] = s; }
                return s;
            }
        }

        readonly Dictionary<string, HostState> _hosts = new Dictionary<string, HostState>();
        AlertSettings _settings = new AlertSettings();

        /// Đổi cấu hình khi đang chạy: loại cảnh báo bị tắt thì xóa trạng thái của nó ngay (thẻ hết đỏ).
        public AlertSettings Settings
        {
            get { return _settings; }
            set
            {
                _settings = (value ?? new AlertSettings()).Normalized();
                foreach (var h in _hosts.Values)
                    foreach (var r in new[] { AlertRule.Cpu, AlertRule.Ram, AlertRule.Disk, AlertRule.Offline })
                        if (!_settings.Enabled || !RuleOn(r)) h.Rules.Remove(r);
            }
        }

        bool RuleOn(AlertRule r)
        {
            switch (r)
            {
                case AlertRule.Cpu: return _settings.CpuOn;
                case AlertRule.Ram: return _settings.RamOn;
                case AlertRule.Disk: return _settings.DiskOn;
                default: return _settings.OfflineOn;
            }
        }

        HostState Host(string id)
        {
            HostState h;
            if (!_hosts.TryGetValue(id, out h)) { h = new HostState(); _hosts[id] = h; }
            return h;
        }

        public void Forget(string hostId) { _hosts.Remove(hostId); }

        /// Danh sách cảnh báo ĐANG hiệu lực của server (để vẽ lên thẻ), vd ["CPU 97%", "Đĩa 93%"].
        public List<string> Active(string hostId)
        {
            var list = new List<string>();
            HostState h;
            if (!_hosts.TryGetValue(hostId, out h)) return list;
            foreach (var r in new[] { AlertRule.Offline, AlertRule.Cpu, AlertRule.Ram, AlertRule.Disk })
            {
                RuleState s;
                if (h.Rules.TryGetValue(r, out s) && s.Active) list.Add(s.Text);
            }
            return list;
        }

        /// Nạp một kết quả đo; trả về các sự kiện MỚI phát sinh (báo / đã ổn) ở lần này.
        public List<AlertEvent> Evaluate(string hostId, string hostName, HostMetric m, DateTime now)
        {
            var events = new List<AlertEvent>();
            if (!_settings.Enabled) return events;
            var h = Host(hostId);
            double need = _settings.DurationSec;

            // ---- Mất kết nối ----
            if (_settings.OfflineOn)
            {
                var rs = h.Get(AlertRule.Offline);
                if (m.Unreachable)
                {
                    h.FailStreak++;
                    rs.Text = "Mất kết nối";
                    Step(rs, h.FailStreak >= MinOfflineFailures, false, now, need, events, hostId, hostName, AlertRule.Offline,
                         "Mất kết nối: " + (m.Error ?? "không rõ lý do"), null);
                }
                else
                {
                    h.FailStreak = 0;
                    Step(rs, false, true, now, need, events, hostId, hostName, AlertRule.Offline, null, "Đã kết nối lại");
                }
            }

            // ---- CPU / RAM / Đĩa: chỉ đánh giá khi CÓ số đo (đang mất kết nối thì giữ nguyên trạng thái cũ) ----
            if (!m.HasData || m.Error != null) return events;

            if (_settings.CpuOn) Threshold(h.Get(AlertRule.Cpu), AlertRule.Cpu, m.Cpu, _settings.CpuPct,
                "CPU " + Math.Round(m.Cpu) + "%", "CPU", now, need, events, hostId, hostName, null);
            if (_settings.RamOn) Threshold(h.Get(AlertRule.Ram), AlertRule.Ram, m.MemFraction * 100, _settings.RamPct,
                "RAM " + Math.Round(m.MemFraction * 100) + "%", "RAM", now, need, events, hostId, hostName,
                MetricFormat.Bytes(m.MemUsed) + " / " + MetricFormat.Bytes(m.MemTotal));
            if (_settings.DiskOn && m.DiskSize > 0) Threshold(h.Get(AlertRule.Disk), AlertRule.Disk, m.DiskFraction * 100, _settings.DiskPct,
                "Đĩa " + Math.Round(m.DiskFraction * 100) + "%", "Đĩa", now, need, events, hostId, hostName,
                MetricFormat.Bytes(m.DiskUsed) + " / " + MetricFormat.Bytes(m.DiskSize));
            return events;
        }

        void Threshold(RuleState rs, AlertRule rule, double value, int limit, string shortText, string label,
                       DateTime now, double need, List<AlertEvent> ev, string hostId, string hostName, string detail)
        {
            bool over = value >= limit;
            bool recovered = value < limit - HysteresisPct;
            if (rs.Active) rs.Text = shortText;                       // cập nhật số mới nhất trên thẻ
            var fired = label + " " + Math.Round(value) + "%" + (detail != null ? " (" + detail + ")" : "")
                      + " ≥ ngưỡng " + limit + "%" + (need > 0 ? " liên tục " + DurationText(need) : "");
            var cleared = label + " đã về " + Math.Round(value) + "%";
            if (!rs.Active && over) rs.Text = shortText;
            Step(rs, over, recovered, now, need, ev, hostId, hostName, rule, fired, cleared);
        }

        static void Step(RuleState rs, bool cond, bool clearCond, DateTime now, double need, List<AlertEvent> ev,
                         string hostId, string hostName, AlertRule rule, string firedMsg, string clearedMsg)
        {
            if (!rs.Active)
            {
                if (cond)
                {
                    if (rs.Since == null) rs.Since = now;
                    if ((now - rs.Since.Value).TotalSeconds >= need)
                    {
                        rs.Active = true;
                        ev.Add(new AlertEvent { Time = now, HostId = hostId, HostName = hostName, Rule = rule, Kind = AlertKind.Fired, Message = firedMsg });
                    }
                }
                else rs.Since = null;                                 // hết vi phạm giữa chừng → đếm lại từ đầu
            }
            else if (clearCond)
            {
                rs.Active = false; rs.Since = null;
                ev.Add(new AlertEvent { Time = now, HostId = hostId, HostName = hostName, Rule = rule, Kind = AlertKind.Cleared, Message = clearedMsg });
            }
        }

        public static string DurationText(double sec)
        {
            if (sec < 60) return (int)sec + " giây";
            if (sec % 60 == 0) return (int)(sec / 60) + " phút";
            return (int)(sec / 60) + " phút " + (int)(sec % 60) + " giây";
        }
    }
}
