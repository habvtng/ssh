// Danh sách tiến trình + dừng tiến trình trên server Linux. Thuần logic (không WinForms) → test headless được.
//
// CPU% là TỨC THỜI (chênh lệch utime+stime của /proc/PID/stat giữa 2 mẫu cách ~0,5s, chia cho thời gian THỰC),
// KHÔNG phải trung bình từ lúc khởi động như cột %CPU của `ps` — nên khớp với những gì `top` hiển thị.
// Giống top: 100% = đầy một lõi, tiến trình nhiều luồng có thể vượt 100%.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace TreSSH.Monitor
{
    public class ProcInfo
    {
        public int Pid;
        public string User = "";
        public char State = '?';          // R chạy · S ngủ · D chờ I/O · Z zombie · T bị dừng
        public double Cpu;                // % của MỘT lõi (có thể > 100)
        public long RssKb;
        public double MemPct;             // RSS / tổng RAM
        public long ElapsedSec;
        public string StartTicks = "";    // thời điểm khởi động (jiffies từ lúc boot) — dùng làm "danh tính" chống nhầm khi PID bị tái sử dụng
        public string Args = "";

        /// Luồng kernel ([kthreadd], [kworker/0:1]…): không dừng được và thường không cần xem.
        /// KHÔNG gồm zombie: ps cũng in zombie dạng "[sh] <defunct>" với RSS = 0, nhưng đó là tiến trình người dùng
        /// đã chết mà người dùng cần THẤY (nhận nhầm sẽ ẩn nó mặc định và báo sai lý do khi không cho dừng).
        public bool IsKernelThread
        {
            get { return State != 'Z' && RssKb == 0 && Args.StartsWith("[") && Args.TrimEnd().EndsWith("]"); }
        }

        /// Tên chương trình (phần đầu của dòng lệnh, bỏ đường dẫn).
        public string Name
        {
            get
            {
                var a = Args.Trim();
                if (a.StartsWith("[")) return a;
                int sp = a.IndexOf(' ');
                var exe = sp < 0 ? a : a.Substring(0, sp);
                int sl = exe.LastIndexOf('/');
                var name = sl >= 0 ? exe.Substring(sl + 1) : exe;
                // nginx/postgres/sshd tự đổi tiêu đề thành "nginx: worker process", "sshd: root@pts/0" → bỏ dấu ':' thừa,
                // nếu không thì so sánh tên (vd cảnh báo khi dừng sshd) sẽ không bao giờ khớp.
                return name.TrimEnd(':');
            }
        }
    }

    public class ProcSnapshot
    {
        public List<ProcInfo> Procs = new List<ProcInfo>();
        public double MemTotalKb;
        public string Error;
        public bool Unreachable;
        public DateTime At = DateTime.Now;
        public bool Ok { get { return Error == null; } }
    }

    public static class ProcessParser
    {
        // Script chạy trên server. Ghép bằng "\n" tường minh (không dùng chuỗi nguyên văn nhiều dòng: checkout CRLF
        // trên Windows sẽ làm hỏng script — xem MetricsParser). Mỗi tiến trình in một dòng, các cột cách nhau TAB:
        //   P  pid  user  state  cpu%  rssKB  etimeSec  startTicks  args
        public static readonly string Script = string.Join("\n", new[] {
            "CT=$(getconf CLK_TCK 2>/dev/null); [ -n \"$CT\" ] || CT=100",
            "t1=$(cut -d' ' -f1 /proc/uptime)",
            // cat chạy tiếp dù một số tiến trình chết giữa chừng (glob đã bung ra trước đó) → không mất cả danh sách.
            "s1=$(cat /proc/[0-9]*/stat 2>/dev/null)",
            "sleep 0.5",
            "t2=$(cut -d' ' -f1 /proc/uptime)",
            "s2=$(cat /proc/[0-9]*/stat 2>/dev/null)",
            // procps-ng: user:32 để không cắt tên user dài, ww = không cắt dòng lệnh. busybox không hiểu cú pháp đó → dùng bản đơn giản.
            "p=$(ps -ewwo pid=,user:32=,rss=,etime=,args= 2>/dev/null || ps -o pid,user,rss,etime,args 2>/dev/null)",
            "if [ -z \"$p\" ]; then echo 'ERR:ps'; exit 0; fi",
            // printf '%s\\n' thay vì echo: dash/busybox echo diễn giải \\n, \\t… trong dữ liệu (tên tiến trình có thể chứa backslash).
            "{",
            "  echo \"T:$CT:$t1:$t2\"",
            "  echo \"MEMKB:$(awk '/^MemTotal/{print $2}' /proc/meminfo)\"",
            "  echo '@S1'; printf '%s\\n' \"$s1\"; echo '@S2'; printf '%s\\n' \"$s2\"; echo '@PS'; printf '%s\\n' \"$p\"",
            "} | awk '",
            "/^T:/ { split($0,a,\":\"); ct=a[2]; dt=a[4]-a[3]; if(dt<=0)dt=0.5; next }",
            "/^MEMKB:/ { memkb=substr($0,7)+0; print \"M\\t\" memkb; next }",
            "/^@S1$/ { sec=\"s1\"; next }",
            "/^@S2$/ { sec=\"s2\"; next }",
            "/^@PS$/ { sec=\"ps\"; next }",
            // /proc/PID/stat: \"pid (comm) state ppid ...\" — comm có thể chứa dấu cách và ngoặc, nên tách theo dấu ) CUỐI CÙNG.
            "sec==\"s1\" || sec==\"s2\" {",
            "  n=split($0,c,\")\"); if(n<2) next; split(c[n],f,\" \"); pid=$1+0; if(pid<=0) next",
            "  if(sec==\"s1\") { u1[pid]=f[12]+f[13] } else { u2[pid]=f[12]+f[13]; st[pid]=f[1]; start[pid]=f[20] }",
            "  next }",
            "sec==\"ps\" {",
            "  if($1 !~ /^[0-9]+$/) next",
            "  pid=$1+0; if(!(pid in st)) next",
            "  user=$2; rss=$3+0; et=$4; args=\"\"",
            "  for(i=5;i<=NF;i++) args=args (i>5?\" \":\"\") $i",
            // etime: [[dd-]hh:]mm:ss → giây
            "  d=0; r=et; if(index(r,\"-\")>0){ split(r,x,\"-\"); d=x[1]; r=x[2] }",
            "  m=split(r,y,\":\"); if(m==3){h=y[1];mi=y[2];s=y[3]} else if(m==2){h=0;mi=y[1];s=y[2]} else {h=0;mi=0;s=y[1]}",
            "  secs=d*86400+h*3600+mi*60+s",
            "  cpu=0; if(pid in u1){ dk=u2[pid]-u1[pid]; if(dk>0) cpu=dk*100/(ct*dt) }",
            "  gsub(/\\t/,\" \",args); if(length(args)>300) args=substr(args,1,300)",
            "  printf \"P\\t%d\\t%s\\t%s\\t%.1f\\t%d\\t%.0f\\t%s\\t%s\\n\", pid, user, st[pid], cpu, rss, secs, start[pid], args",
            "}'",
            ""
        });

        public static string Command
        {
            get { return "echo " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Script)) + " | base64 -d | sh"; }
        }

        public static ProcSnapshot Parse(string output)
        {
            var snap = new ProcSnapshot();
            var inv = CultureInfo.InvariantCulture;   // Windows tiếng Việt dùng dấu phẩy thập phân
            foreach (var raw in (output ?? "").Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.StartsWith("ERR:ps")) { snap.Error = "Server không có lệnh ps (Debian/Ubuntu: cài gói procps)"; return snap; }
                if (line.StartsWith("M\t"))
                {
                    double mk; if (double.TryParse(line.Substring(2), NumberStyles.Float, inv, out mk)) snap.MemTotalKb = mk;
                    continue;
                }
                if (!line.StartsWith("P\t")) continue;

                var f = line.Split(new[] { '\t' }, 9);       // giới hạn 9 phần: dòng lệnh là phần cuối, có thể chứa mọi ký tự
                if (f.Length < 9) continue;
                int pid; double cpu; long rss, el;
                if (!int.TryParse(f[1], NumberStyles.Integer, inv, out pid) || pid <= 0) continue;
                double.TryParse(f[4], NumberStyles.Float, inv, out cpu);
                long.TryParse(f[5], NumberStyles.Integer, inv, out rss);
                long.TryParse(f[6], NumberStyles.Float, inv, out el);
                snap.Procs.Add(new ProcInfo
                {
                    Pid = pid, User = f[2], State = f[3].Length > 0 ? f[3][0] : '?',
                    Cpu = Math.Max(0, cpu), RssKb = Math.Max(0, rss), ElapsedSec = Math.Max(0, el),
                    StartTicks = f[7], Args = f[8]
                });
            }
            if (snap.MemTotalKb > 0)
                foreach (var p in snap.Procs) p.MemPct = Math.Min(100, p.RssKb * 100.0 / snap.MemTotalKb);
            if (snap.Procs.Count == 0) snap.Error = "Server không trả danh sách tiến trình (không phải Linux?)";
            return snap;
        }
    }

    public enum KillOutcome { Ok, Gone, Changed, Denied, Failed }

    public class KillResult
    {
        public KillOutcome Outcome;
        public string Message = "";
    }

    public static class ProcessKiller
    {
        public const int Term = 15, Kill = 9;

        // \z chứ không phải $: trong .NET `$` còn khớp trước một ký tự xuống dòng cuối, nên "123\n" lọt qua. Giá trị này nhúng vào lệnh shell.
        static readonly Regex Digits = new Regex(@"^[0-9]{1,20}\z");

        /// Dựng lệnh dừng tiến trình. TỪ CHỐI đầu vào nguy hiểm: PID ≤ 1 (init), tín hiệu lạ, StartTicks không phải số
        /// (giá trị này nhúng thẳng vào lệnh shell nên PHẢI là toàn chữ số — chống chèn lệnh).
        public static string BuildCommand(int pid, string startTicks, int signal)
        {
            if (pid <= 1) throw new ArgumentException("Không được dừng PID " + pid + " (init/hệ thống).");
            if (signal != Term && signal != Kill) throw new ArgumentException("Chỉ hỗ trợ SIGTERM (15) và SIGKILL (9).");
            if (startTicks == null || !Digits.IsMatch(startTicks)) throw new ArgumentException("Thiếu mã nhận dạng tiến trình (startTicks).");

            // Chống nhầm khi PID bị tái sử dụng: so thời điểm khởi động ngay trên server TRƯỚC khi kill.
            // Danh sách hiển thị có thể đã cũ vài giây — tiến trình cũ chết, PID đó được giao cho tiến trình khác.
            var script = string.Join("\n", new[] {
                "st=$(cat /proc/" + pid + "/stat 2>/dev/null | awk '{n=split($0,c,\")\"); split(c[n],f,\" \"); print f[20]}')",
                "[ -n \"$st\" ] || { echo GONE; exit 3; }",
                "[ \"$st\" = \"" + startTicks + "\" ] || { echo CHANGED; exit 4; }",
                "kill -" + signal + " " + pid + " 2>&1",
                ""
            });
            return "echo " + Convert.ToBase64String(Encoding.UTF8.GetBytes(script)) + " | base64 -d | sh";
        }

        public static KillResult Classify(int exitStatus, string output)
        {
            output = (output ?? "").Trim();
            if (exitStatus == 3) return new KillResult { Outcome = KillOutcome.Gone, Message = "Tiến trình đã kết thúc trước khi dừng." };
            if (exitStatus == 4) return new KillResult { Outcome = KillOutcome.Changed, Message = "PID này đã được giao cho tiến trình khác — hãy làm mới danh sách rồi chọn lại." };
            if (exitStatus == 0) return new KillResult { Outcome = KillOutcome.Ok, Message = "Đã gửi tín hiệu." };
            if (output.IndexOf("not permitted", StringComparison.OrdinalIgnoreCase) >= 0 || output.IndexOf("Permission denied", StringComparison.OrdinalIgnoreCase) >= 0)
                return new KillResult { Outcome = KillOutcome.Denied, Message = "Không đủ quyền: tiến trình thuộc người dùng khác. Đăng nhập bằng tài khoản root (hoặc chủ tiến trình) để dừng." };
            if (output.IndexOf("No such process", StringComparison.OrdinalIgnoreCase) >= 0)
                return new KillResult { Outcome = KillOutcome.Gone, Message = "Tiến trình đã kết thúc trước khi dừng." };
            return new KillResult { Outcome = KillOutcome.Failed, Message = output.Length > 0 ? output : "kill thất bại (mã " + exitStatus + ")" };
        }
    }
}
