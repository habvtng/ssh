// Kiểm thử tích hợp với sshd THẬT (không giả lập): terminal + SFTP + copy 4 chiều.
// Chạy: dotnet run --project winapp.tests -- --integration <host> <port> <user> <pass> <thư-mục-test-trên-server>
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Renci.SshNet;
using TreSSH.Term;

namespace TreSSH.Tests
{
    static class Integration
    {
        static int _fail;
        static void Check(bool ok, string name, string detail = "")
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + name + (ok || detail == "" ? "" : " → " + detail));
            if (!ok) _fail++;
        }

        static bool WaitFor(Func<bool> cond, int ms = 8000)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { if (cond()) return true; Thread.Sleep(50); }
            return cond();
        }

        static string Text(TerminalScreen s) { lock (s) return s.GetText(true); }

        public static int Run(string[] a)
        {
            string host = a[1]; int port = int.Parse(a[2]); string user = a[3], pass = a[4], root = a[5];
            Func<ConnectionInfo> ci = () => new ConnectionInfo(host, port, user, new PasswordAuthenticationMethod(user, pass));

            Console.WriteLine("Tích hợp: terminal qua SSH thật");
            var screen = new TerminalScreen(80, 24);
            var sess = new TermSession(ci(), screen);
            bool closed = false;
            sess.Closed += () => closed = true;
            sess.Connect();
            Check(sess.IsOpen, "kết nối + mở shell có PTY");

            sess.Send(Encoding.UTF8.GetBytes("echo TRE-$((6*7))\r"));
            Check(WaitFor(() => Text(screen).Contains("TRE-42")), "gõ lệnh, nhận kết quả tính ra (TRE-42)", "IsOpen=" + sess.IsOpen + " lý do=" + sess.CloseReason + "\n" + Text(screen));

            sess.Send(Encoding.UTF8.GetBytes("printf '\\033[31mDO\\033[0m\\n'\r"));
            Check(WaitFor(() => { lock (screen) { for (int y = 0; y < screen.Rows; y++) { var l = screen.Line(y); for (int x = 0; x < l.Length - 1; x++) if (l[x].Ch == 'D' && l[x + 1].Ch == 'O' && l[x].Fg == TerminalScreen.Palette[1]) return true; } } return false; }),
                  "chữ ANSI đỏ từ server được tô đúng màu");

            sess.Send(Encoding.UTF8.GetBytes("echo 'Tiếng Việt: Hà Nội'\r"));
            Check(WaitFor(() => Text(screen).Contains("Tiếng Việt: Hà Nội")), "tiếng Việt UTF-8 đi–về nguyên vẹn");

            // Đổi kích thước: view gọi Screen.Resize rồi session.Resize → shell phải thấy cỡ mới.
            lock (screen) screen.Resize(100, 30);
            sess.Resize(100, 30);
            sess.Send(Encoding.UTF8.GetBytes("stty size\r"));
            Check(WaitFor(() => Text(screen).Contains("30 100")), "đổi cỡ cửa sổ tới server (stty size = 30 100)", Text(screen));

            sess.Send(Encoding.UTF8.GetBytes("exit\r"));
            Check(WaitFor(() => closed), "gõ exit → phiên báo Closed");
            sess.Dispose();

            Console.WriteLine("Tích hợp: SFTP + copy qua Transfer");
            var tmp = Path.Combine(Path.GetTempPath(), "tre-int-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Path.Combine(tmp, "up", "deep"));
            File.WriteAllText(Path.Combine(tmp, "up", "x.txt"), "xin chao");
            File.WriteAllBytes(Path.Combine(tmp, "up", "deep", "big.bin"), Enumerable.Range(0, 700 * 1024).Select(i => (byte)(i * 7)).ToArray());

            var local = new LocalSource();
            using (var sftp = new SftpSource(ci(), "test"))
            {
                var names = sftp.List(root).Select(f => f.Name).ToList();
                Check(names.Contains("a.txt") && names.Contains("sub"), "liệt kê thư mục trên server", string.Join(",", names));

                // máy → server
                long tot = Transfer.Measure(local, Path.Combine(tmp, "up"));
                long lastDone = 0; bool monotonic = true;
                var r1 = Transfer.Copy(local, Path.Combine(tmp, "up"), sftp, root, "up", tot, (d, t) => { if (d < lastDone) monotonic = false; lastDone = d; }, CancellationToken.None);
                Check(r1.Files == 2, "máy→server: 2 tệp (thư mục lồng nhau)", "files=" + r1.Files);
                Check(lastDone == tot && monotonic, "tiến độ tăng đều và đạt 100%", lastDone + "/" + tot);
                Check(sftp.Exists(root + "/up/deep/big.bin"), "tệp lồng sâu có mặt trên server");

                // server → máy (đọc lại, so byte)
                var back = Path.Combine(tmp, "down");
                Directory.CreateDirectory(back);
                var r2 = Transfer.Copy(sftp, root + "/up", local, back, "up", 0, null, CancellationToken.None);
                var same = File.ReadAllBytes(Path.Combine(tmp, "up", "deep", "big.bin"))
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(back, "up", "deep", "big.bin")));
                Check(r2.Files == 2 && same, "server→máy: nội dung 700KB khớp từng byte");

                // server → server (hai kết nối khác nhau)
                using (var sftp2 = new SftpSource(ci(), "test2"))
                {
                    var r3 = Transfer.Copy(sftp, root + "/up", sftp2, root, "up_copy", 0, null, CancellationToken.None);
                    Check(r3.Files == 2 && sftp2.Exists(root + "/up_copy/x.txt"), "server→server");
                }

                // đổi tên + xóa đệ quy
                sftp.Rename(root + "/up_copy", root + "/up_renamed");
                Check(sftp.Exists(root + "/up_renamed") && !sftp.Exists(root + "/up_copy"), "đổi tên thư mục trên server");
                sftp.Delete(root + "/up_renamed");
                sftp.Delete(root + "/up");
                Check(!sftp.Exists(root + "/up_renamed") && !sftp.Exists(root + "/up"), "xóa thư mục đệ quy trên server");

                // hủy giữa chừng
                var cts = new CancellationTokenSource();
                bool cancelled = false;
                try { Transfer.Copy(local, Path.Combine(tmp, "up"), sftp, root, "cancel_me", tot, (d, t) => cts.Cancel(), cts.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled, "nút Dừng hủy được giữa chừng");
                if (sftp.Exists(root + "/cancel_me")) sftp.Delete(root + "/cancel_me");
            }
            try { Directory.Delete(tmp, true); } catch { }

            Console.WriteLine("Tích hợp: giám sát CPU/RAM trên server thật");
            using (var poller = new Monitor.MetricsPoller(ci()))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var m = poller.Sample();
                var first = sw.ElapsedMilliseconds;
                Check(m.HasData, "đo lần đầu có dữ liệu", m.Error);
                Check(m.Cpu >= 0 && m.Cpu <= 100, "CPU trong 0..100", m.Cpu.ToString());
                Check(m.Cores >= 1, "đọc được số lõi", m.Cores.ToString());
                Check(m.MemTotal > 0 && m.MemUsed > 0 && m.MemUsed <= m.MemTotal, "RAM: 0 < dùng ≤ tổng", m.MemUsed + "/" + m.MemTotal);
                Check(m.UptimeSec > 0, "uptime > 0", m.UptimeSec.ToString());
                Check(m.DiskSize > 0 && m.DiskUsed >= 0, "đĩa gốc đọc được", m.DiskUsed + "/" + m.DiskSize);
                Check(m.Load.Length > 0, "load average", m.Load);
                Check(m.HasNet && m.NetDown >= 0 && m.NetUp >= 0, "đọc được mạng của interface vật lý", "HasNet=" + m.HasNet);
                // Đĩa vật lý có hay không tuỳ máy (VPS dùng dm-/md thì không thấy) → chỉ kiểm khi có.
                Check(!m.HasIo || (m.IoRead >= 0 && m.IoWrite >= 0), "đĩa I/O hợp lệ nếu có", "HasIo=" + m.HasIo);
                Console.WriteLine("       → mạng ↓ " + Monitor.MetricFormat.Rate(m.NetDown) + " ↑ " + Monitor.MetricFormat.Rate(m.NetUp)
                    + (m.HasIo ? "  đĩa đọc " + Monitor.MetricFormat.Rate(m.IoRead) + " ghi " + Monitor.MetricFormat.Rate(m.IoWrite) : "  (không thấy đĩa vật lý)"));
                Console.WriteLine("       → CPU " + m.Cpu + "%  " + m.Cores + " lõi  RAM " + Monitor.MetricFormat.Bytes(m.MemUsed) + "/" + Monitor.MetricFormat.Bytes(m.MemTotal)
                    + "  đĩa " + Monitor.MetricFormat.Bytes(m.DiskUsed) + "/" + Monitor.MetricFormat.Bytes(m.DiskSize) + "  load " + m.Load + "  lần đầu " + first + "ms");

                sw.Restart();
                var m2 = poller.Sample();
                Check(m2.HasData, "đo lần 2 (dùng lại kết nối)", m2.Error);
                Check(sw.ElapsedMilliseconds < first + 1500, "lần 2 không chậm hơn lần đầu (không nối lại)", sw.ElapsedMilliseconds + "ms vs " + first + "ms");
            }

            using (var bad = new Monitor.MetricsPoller(new ConnectionInfo(host, port, user, new PasswordAuthenticationMethod(user, "sai-mat-khau"))))
            {
                var mb = bad.Sample();
                Check(!mb.HasData && !string.IsNullOrEmpty(mb.Error), "sai mật khẩu → báo lỗi chứ không ném exception", mb.Error);
            }
            using (var down = new Monitor.MetricsPoller(new ConnectionInfo("127.0.0.1", 1, user, new PasswordAuthenticationMethod(user, pass))))
            {
                var md = down.Sample();
                Check(!md.HasData && !string.IsNullOrEmpty(md.Error), "server không tới được → báo lỗi", md.Error);
            }

            Console.WriteLine("Tích hợp: cảnh báo với số đo THẬT từ server");
            using (var poller = new Monitor.MetricsPoller(ci()))
            {
                var m = poller.Sample();
                var eng = new Monitor.AlertEngine { Settings = new Monitor.AlertSettings { DurationSec = 0, RamPct = 1, CpuOn = false, DiskOn = false } };
                // RAM thật chắc chắn ≥ 1% → phải báo ngay
                var ev = eng.Evaluate("h", "srv-test", m, DateTime.Now);
                Check(ev.Count == 1 && ev[0].Rule == Monitor.AlertRule.Ram && ev[0].Kind == Monitor.AlertKind.Fired, "ngưỡng RAM 1% + số đo thật → báo RAM", ev.Count > 0 ? ev[0].Message : "không có sự kiện");
                Check(ev.Count > 0 && ev[0].Message.Contains("ngưỡng 1%"), "nội dung nêu đúng ngưỡng", ev.Count > 0 ? ev[0].Message : "");
                Check(eng.Active("h").Count == 1, "thẻ có 1 cảnh báo đang hiệu lực", string.Join("|", eng.Active("h")));
                // Nâng ngưỡng lên 100% → số đo thật (<97%) phải về ổn
                eng.Settings = new Monitor.AlertSettings { DurationSec = 0, RamPct = 100, CpuOn = false, DiskOn = false };
                ev = eng.Evaluate("h", "srv-test", poller.Sample(), DateTime.Now);
                Check(eng.Active("h").Count == 0, "đổi ngưỡng lên 100% → hết cảnh báo", string.Join("|", eng.Active("h")));
            }
            using (var down = new Monitor.MetricsPoller(new ConnectionInfo("127.0.0.1", 1, user, new PasswordAuthenticationMethod(user, pass))))
            {
                var eng = new Monitor.AlertEngine { Settings = new Monitor.AlertSettings { DurationSec = 0 } };
                var e1 = eng.Evaluate("d", "srv-chet", down.Sample(), DateTime.Now);
                Check(e1.Count == 0, "server chết: lần lỗi đầu chưa báo");
                var e2 = eng.Evaluate("d", "srv-chet", down.Sample(), DateTime.Now);
                Check(e2.Count == 1 && e2[0].Rule == Monitor.AlertRule.Offline, "server chết: lỗi lần 2 → báo mất kết nối", e2.Count > 0 ? e2[0].Message : "");
                Check(e2.Count > 0 && e2[0].Message.Length > "Mất kết nối: ".Length, "kèm lý do lỗi thật", e2.Count > 0 ? e2[0].Message : "");
            }

            Console.WriteLine(_fail == 0 ? "\nTÍCH HỢP: TẤT CẢ ĐẠT" : "\nTÍCH HỢP: " + _fail + " HỎNG");
            return _fail == 0 ? 0 : 1;
        }
    }
}
