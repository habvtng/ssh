// Thu thập + phân tích số đo CPU/RAM của server Linux qua SSH. Không đụng WinForms → test headless được.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace TreSSH.Monitor
{
    public class HostMetric
    {
        public bool HasData;
        public string Error;
        /// Lỗi KẾT NỐI thật (không nối được / mất mạng / quá hạn) — khác với "nối được nhưng server không phải Linux".
        public bool Unreachable;
        public DateTime At = DateTime.Now;

        public double Cpu;            // 0..100
        public int Cores;
        public string Load = "";      // load average 1 phút
        public double UptimeSec;
        public double MemTotal, MemUsed;     // byte
        public double DiskSize, DiskUsed;    // byte, phân vùng gốc "/"
        public double? TempC;

        // Tốc độ (byte/giây) đo trong ~0,5s. Có/không tách riêng: máy không có interface vật lý hoặc
        // đĩa vật lý nhìn thấy được (container, VPS dùng dm-/md) thì hiện "—" chứ không phải số 0 gây hiểu nhầm.
        public bool HasNet, HasIo;
        public double NetDown, NetUp;
        public double IoRead, IoWrite;

        public double MemFraction { get { return MetricFormat.Fraction(MemUsed, MemTotal); } }
        public double DiskFraction { get { return MetricFormat.Fraction(DiskUsed, DiskSize); } }
    }

    public static class MetricsParser
    {
        // Script lấy 2 mẫu /proc/stat cách nhau 0,5s trong cùng một lần chạy → tính %CPU mà không
        // phải giữ trạng thái giữa các lần đo (cùng cách với app macOS). Ghép bằng "\n" tường minh:
        // KHÔNG dùng chuỗi nguyên văn nhiều dòng vì checkout trên Windows có thể đổi thành CRLF
        // và làm hỏng script.
        public static readonly string Script = string.Join("\n", new[] {
            // Mẫu 1 — thời điểm lấy từ /proc/uptime để tính tốc độ theo thời gian THỰC (sleep + chạy lệnh > 0,5s).
            "t1=$(cut -d' ' -f1 /proc/uptime)",
            "c1=$(awk '/^cpu /{print $2+$3+$4+$5+$6+$7+$8+$9, $5+$6}' /proc/stat)",
            // Mạng: cộng byte nhận/gửi của interface VẬT LÝ. Bỏ lo và interface ảo của Docker/K8s/libvirt, nếu
            // không traffic của container bị đếm lặp (veth + docker0 + eth0). sub() tách "name:123" dính liền
            // khi tên interface dài 15 ký tự.
            "n1=$(awk 'NR>2{sub(/:/,\" \"); n=$1; if(n==\"lo\"||n~/^(docker|veth|br-|virbr|cni|flannel|cali|kube)/)next; f=1; rx+=$2; tx+=$10} END{if(f)printf \"%.0f %.0f\",rx,tx; else print \"NA\"}' /proc/net/dev)",
            // Đĩa: chỉ đĩa nguyên (không cộng phân vùng sda1… để khỏi đếm đôi). Sector luôn là 512 byte.
            "k1=$(awk '$3~/^(sd[a-z]+|vd[a-z]+|xvd[a-z]+|nvme[0-9]+n[0-9]+|mmcblk[0-9]+)$/{f=1; rd+=$6; wr+=$10} END{if(f)printf \"%.0f %.0f\",rd*512,wr*512; else print \"NA\"}' /proc/diskstats 2>/dev/null)",
            "sleep 0.5",
            // Mẫu 2
            "t2=$(cut -d' ' -f1 /proc/uptime)",
            "c2=$(awk '/^cpu /{print $2+$3+$4+$5+$6+$7+$8+$9, $5+$6}' /proc/stat)",
            "n2=$(awk 'NR>2{sub(/:/,\" \"); n=$1; if(n==\"lo\"||n~/^(docker|veth|br-|virbr|cni|flannel|cali|kube)/)next; f=1; rx+=$2; tx+=$10} END{if(f)printf \"%.0f %.0f\",rx,tx; else print \"NA\"}' /proc/net/dev)",
            "k2=$(awk '$3~/^(sd[a-z]+|vd[a-z]+|xvd[a-z]+|nvme[0-9]+n[0-9]+|mmcblk[0-9]+)$/{f=1; rd+=$6; wr+=$10} END{if(f)printf \"%.0f %.0f\",rd*512,wr*512; else print \"NA\"}' /proc/diskstats 2>/dev/null)",
            "set -- $c1; ct1=$1; ci1=$2; set -- $c2; ct2=$1; ci2=$2",
            "echo \"CPU:$(awk -v a=$ct1 -v b=$ci1 -v c=$ct2 -v d=$ci2 'BEGIN{dt=c-a;di=d-b; if(dt<=0)print 0; else printf \"%d\",(1-di/dt)*100}')\"",
            "echo \"CORES:$(nproc 2>/dev/null || grep -c ^processor /proc/cpuinfo)\"",
            "echo \"LOAD:$(cut -d' ' -f1 /proc/loadavg)\"",
            "echo \"UP:$(cut -d' ' -f1 /proc/uptime)\"",
            "echo \"TEMP:$(cat /sys/class/thermal/thermal_zone*/temp 2>/dev/null | sort -rn | head -1)\"",
            // printf %.0f: một số awk cũ (mawk 1.3.3) in số >= 2^31 ra dạng khoa học (2.14748e+09) làm mất độ chính xác.
            // MemAvailable có từ kernel 3.14; máy cũ hơn thì tự tính từ Free+Buffers+Cached.
            "awk '/^MemTotal/{t=$2} /^MemAvailable/{a=$2;h=1} /^MemFree/{f=$2} /^Buffers/{b=$2} /^Cached/{c=$2} END{if(!h)a=f+b+c; printf \"MEMTOTAL:%.0f\\nMEMUSED:%.0f\\n\",t*1024,(t-a)*1024}' /proc/meminfo",
            "df -B1 / 2>/dev/null | awk 'NR==2{print \"DISKSIZE:\"$2; print \"DISKUSED:\"$3}'",
            // Tốc độ = chênh lệch / thời gian thực giữa 2 mẫu; chênh âm (bộ đếm reset) thì coi là 0.
            "if [ \"$n1\" != NA ] && [ \"$n2\" != NA ]; then echo \"$n1 $n2 $t1 $t2\" | awk '{s=$6-$5; if(s<=0)s=0.5; d=$3-$1; u=$4-$2; if(d<0)d=0; if(u<0)u=0; printf \"NETDOWN:%.0f\\nNETUP:%.0f\\n\",d/s,u/s}'; fi",
            "if [ \"$k1\" != NA ] && [ \"$k2\" != NA ]; then echo \"$k1 $k2 $t1 $t2\" | awk '{s=$6-$5; if(s<=0)s=0.5; r=$3-$1; w=$4-$2; if(r<0)r=0; if(w<0)w=0; printf \"IOREAD:%.0f\\nIOWRITE:%.0f\\n\",r/s,w/s}'; fi",
            ""
        });

        /// Lệnh gửi lên server: nhúng script bằng base64 rồi pipe vào sh — chạy được dù shell đăng nhập
        /// của user là bash, fish hay csh (pipe thì shell nào cũng hiểu, còn $(...) thì không).
        public static string Command
        {
            get
            {
                var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(Script));
                return "echo " + b64 + " | base64 -d | sh";
            }
        }

        static double Num(Dictionary<string, string> d, string key)
        {
            string v; double r;
            // InvariantCulture: Windows tiếng Việt dùng dấu phẩy thập phân, "273600.55" sẽ đọc sai nếu không có.
            if (d.TryGetValue(key, out v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out r)) return r;
            return 0;
        }

        public static HostMetric Parse(string output)
        {
            var m = new HostMetric();
            var d = new Dictionary<string, string>();
            foreach (var raw in (output ?? "").Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                int i = line.IndexOf(':');
                if (i <= 0) continue;
                d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }

            // Thiếu CPU hoặc tổng RAM = server không phải Linux (không có /proc) hoặc script lỗi.
            m.HasData = d.ContainsKey("CPU") && d.ContainsKey("MEMTOTAL") && Num(d, "MEMTOTAL") > 0;
            if (!m.HasData) { m.Error = "Server không trả số liệu /proc (không phải Linux?)"; return m; }

            m.Cpu = Math.Max(0, Math.Min(100, Num(d, "CPU")));
            m.Cores = (int)Num(d, "CORES");
            string load; m.Load = d.TryGetValue("LOAD", out load) ? load : "";
            m.UptimeSec = Num(d, "UP");
            m.MemTotal = Num(d, "MEMTOTAL");
            m.MemUsed = Math.Max(0, Math.Min(m.MemTotal, Num(d, "MEMUSED")));
            m.DiskSize = Num(d, "DISKSIZE");
            m.DiskUsed = Num(d, "DISKUSED");
            double t = Num(d, "TEMP");
            if (t > 0 && t < 200000) m.TempC = t / 1000.0;   // /sys báo mili-độ C; ngoài khoảng này là rác

            // Mạng/đĩa: thiếu khóa = máy không có interface/đĩa vật lý để đo → HasNet/HasIo = false.
            m.HasNet = d.ContainsKey("NETDOWN") && d.ContainsKey("NETUP");
            if (m.HasNet) { m.NetDown = Math.Max(0, Num(d, "NETDOWN")); m.NetUp = Math.Max(0, Num(d, "NETUP")); }
            m.HasIo = d.ContainsKey("IOREAD") && d.ContainsKey("IOWRITE");
            if (m.HasIo) { m.IoRead = Math.Max(0, Num(d, "IOREAD")); m.IoWrite = Math.Max(0, Num(d, "IOWRITE")); }
            return m;
        }
    }

    public static class MetricFormat
    {
        public static double Fraction(double used, double total)
        {
            if (total <= 0) return 0;
            return Math.Max(0, Math.Min(1, used / total));
        }

        public static string Bytes(double n)
        {
            string[] u = { "B", "K", "M", "G", "T" };
            double x = n; int i = 0;
            while (x >= 1024 && i < u.Length - 1) { x /= 1024; i++; }
            return i == 0 ? ((long)x) + u[i] : x.ToString("0.0") + u[i];
        }

        /// Tốc độ byte/giây → "1.2M/s".
        public static string Rate(double bytesPerSec) { return Bytes(bytesPerSec) + "/s"; }

        public static string Uptime(double sec)
        {
            long s = (long)sec;
            long d = s / 86400, h = (s % 86400) / 3600, m = (s % 3600) / 60;
            if (d > 0) return d + " ngày " + h + " giờ";
            if (h > 0) return h + " giờ " + m + " phút";
            if (m > 0) return m + " phút";
            return s + " giây";
        }
    }
}
