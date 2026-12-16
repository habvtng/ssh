// Điểm vào. Trước khi chạy form, cắm handler nạp DLL phụ thuộc từ resource nhúng trong .exe
// (xem target NhungDll trong .csproj) — nhờ vậy phát hành chỉ một file TreSSH.exe.
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace TreSSH
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveEmbedded;

            // CI gọi `TreSSH.exe --selftest`: kiểm tra DLL nhúng nạp được, khỏi cần mở cửa sổ.
            if (args.Length > 0 && args[0] == "--selftest") return SelfTest();

            // CI gọi `TreSSH.exe --render-preview <thư mục>`: xuất ảnh PNG của các giao diện thật để xem bằng mắt.
            if (args.Length > 1 && args[0] == "--render-preview") return RenderPreview(args[1]);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => Report(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Report(e.ExceptionObject as Exception);

            Application.Run(new MainForm());
            return 0;
        }

        // Dữ liệu mô phỏng cho ảnh xem trước: ~3 phút, CPU dao động + một đợt tăng, mạng có đợt tải lớn, đĩa có đợt ghi dài.
        static Monitor.HostMetric Demo(int i, DateTime t0, bool gap)
        {
            double cpu = Math.Min(99, 35 + 22 * Math.Sin(i / 6.0) + (i > 40 ? 28 : 0));
            double down = 400e3 + 300e3 * Math.Sin(i / 4.0) + (i % 17 == 0 ? 3.2e6 : 0);
            double up = 80e3 + 40e3 * Math.Sin(i / 5.0);
            double ior = i % 13 == 0 ? 4e6 : 2e5;
            double iow = (i > 20 && i < 35) ? 6e6 : 3e5;
            return new Monitor.HostMetric
            {
                HasData = true, At = t0.AddSeconds(i * 3 + (gap && i >= 20 ? 60 : 0)), Cpu = cpu, Cores = 8, Load = "1.42", UptimeSec = 3 * 86400 + 4 * 3600,
                MemTotal = 16e9, MemUsed = 9.6e9, DiskSize = 5e11, DiskUsed = 3.1e11,
                HasNet = true, NetDown = down, NetUp = up, HasIo = true, IoRead = ior, IoWrite = iow
            };
        }

        static void Save(System.Windows.Forms.Control c, string dir, string name)
        {
            using (var bmp = new System.Drawing.Bitmap(c.Width, c.Height))
            {
                c.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, c.Width, c.Height));
                bmp.Save(Path.Combine(dir, name), System.Drawing.Imaging.ImageFormat.Png);
            }
            Console.WriteLine("đã xuất " + name + " (" + c.Width + "x" + c.Height + ")");
        }

        static int RenderPreview(string dir)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Directory.CreateDirectory(dir);
                var t0 = new DateTime(2026, 1, 1, 12, 0, 0);

                // 1) Ba thẻ giám sát: khỏe mạnh (đang rê chuột), có cảnh báo, và đã từng mất kết nối (đứt quãng)
                using (var panel = new System.Windows.Forms.Panel { Width = 1260, Height = 360, BackColor = System.Drawing.Color.FromArgb(0xF0, 0xF0, 0xF0) })
                {
                    var c1 = new Monitor.MetricCard("web-prod-01   root@10.0.0.12") { Left = 8, Top = 8 };
                    var c2 = new Monitor.MetricCard("db-prod-02   root@10.0.0.20") { Left = 418, Top = 8 };
                    var c3 = new Monitor.MetricCard("cache-03   deploy@10.0.0.31") { Left = 828, Top = 8 };
                    panel.Controls.AddRange(new System.Windows.Forms.Control[] { c1, c2, c3 });
                    panel.CreateControl();
                    for (int i = 0; i < 60; i++) { c1.Apply(Demo(i, t0, false)); c3.Apply(Demo(i, t0, true)); }
                    for (int i = 0; i < 60; i++) { var m = Demo(i, t0, false); m.Cpu = 90 + (i % 7); m.DiskUsed = 4.7e11; c2.Apply(m); }
                    c2.SetAlerts(new[] { "CPU 97%", "Đĩa 94%" });
                    c1.HoverAtX(c1.CpuChart.Left + 230);
                    Save(panel, dir, "1-the-giam-sat.png");
                }

                // 2) Bảng tiến trình
                using (var pp = new Monitor.ProcessPage("web-prod-01", null) { Width = 1100, Height = 460 })
                {
                    pp.CreateControl();
                    var sn = new Monitor.ProcSnapshot { MemTotalKb = 16e6 };
                    Action<int, string, char, double, long, string, string> add = (pid, user, st, cpu, rss, start, args) =>
                        sn.Procs.Add(new Monitor.ProcInfo { Pid = pid, User = user, State = st, Cpu = cpu, RssKb = rss, MemPct = rss * 100.0 / 16e6, ElapsedSec = 90061 + pid, StartTicks = start, Args = args });
                    add(4401, "postgres", 'R', 88.3, 1840000, "1", "postgres: app app 10.0.0.5(51234) SELECT");
                    add(812, "www-data", 'R', 37.5, 280000, "2", "nginx: worker process");
                    add(813, "www-data", 'S', 12.1, 275000, "3", "nginx: worker process");
                    add(2210, "deploy", 'S', 6.4, 920000, "4", "/usr/bin/java -Xmx1g -jar /srv/app/orders-service.jar --spring.profiles.active=prod");
                    add(1500, "root", 'S', 0.4, 9000, "5", "sshd: root@pts/0");
                    add(3302, "redis", 'S', 0.3, 64000, "6", "/usr/bin/redis-server 127.0.0.1:6379");
                    add(999, "deploy", 'Z', 0.0, 0, "7", "[sh] <defunct>");
                    add(1, "root", 'S', 0.0, 12000, "8", "/sbin/init splash");
                    add(640, "root", 'S', 0.0, 35000, "9", "/usr/sbin/cron -f");
                    add(2, "root", 'S', 0.0, 0, "10", "[kthreadd]");
                    pp.ApplySnapshot(sn);
                    pp.List.Items[0].Selected = true;
                    Save(pp, dir, "2-tien-trinh.png");
                }

                // 3) Terminal có màu
                using (var tv = new Term.TerminalView { Width = 760, Height = 300 })
                {
                    tv.CreateControl();
                    tv.Print("\u001b[1;32mroot@web-prod-01\u001b[0m:\u001b[1;34m/var/log\u001b[0m# ls --color\r\n" +
                             "\u001b[1;34mnginx\u001b[0m  \u001b[1;34mpostgresql\u001b[0m  \u001b[0;32mdeploy.sh\u001b[0m  \u001b[1;31mapp.log.gz\u001b[0m  syslog\r\n" +
                             "root@web-prod-01:/var/log# echo \"Tiếng Việt: Hà Nội — đ ư ơ ă â\"\r\nTiếng Việt: Hà Nội — đ ư ơ ă â\r\n" +
                             "root@web-prod-01:/var/log# \u001b[7m top \u001b[0m \u001b[4mgạch chân\u001b[0m \u001b[38;5;208m256 màu\u001b[0m \u001b[38;2;120;200;255mtruecolor\u001b[0m\r\n");
                    Save(tv, dir, "3-terminal.png");
                }

                // 4) Cửa sổ chính (có thể trống nếu TabControl gốc không chụp được qua DrawToBitmap)
                using (var mf = new MainForm())
                {
                    mf.CreateControl();
                    mf.Width = 1200; mf.Height = 700;
                    Save(mf, dir, "4-cua-so-chinh.png");
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("RENDER FAIL: " + ex);
                return 1;
            }
        }

        static int _selfFail;
        static void Expect(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _selfFail++;
        }

        // CI chạy `TreSSH.exe --selftest` trên Windows thật: DLL nhúng nạp được, control terminal
        // vẽ được ra bitmap (đúng màu), và bảng mã phím đúng. Không mở cửa sổ.
        static int SelfTest()
        {
            try
            {
                var sftp = typeof(Renci.SshNet.SftpClient).FullName;
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(new HostInfo());
                Console.WriteLine("OK " + sftp + " | hosts.json mẫu " + json.Length + " ký tự");

                using (var v = new Term.TerminalView { Width = 640, Height = 320 })
                {
                    v.CreateControl();
                    v.Print("Hello \u001b[31mRED\u001b[0m world\r\n\u001b[44;37m nen xanh \u001b[0m\r\n");
                    using (var bmp = new System.Drawing.Bitmap(640, 320))
                    {
                        v.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, 640, 320));
                        // Màu nền mong đợi lấy thẳng từ bảng màu (SGR 44 = Palette[4]) rồi so từng pixel,
                        // thay vì ngưỡng cứng — để kiểm đúng "ô nền được tô đúng màu".
                        int bgRgb = Term.TerminalScreen.Palette[4];
                        int bgR = (bgRgb >> 16) & 0xFF, bgG = (bgRgb >> 8) & 0xFF, bgB = bgRgb & 0xFF;
                        int red = 0, light = 0, blue = 0;
                        for (int y = 0; y < bmp.Height; y++)
                            for (int x = 0; x < bmp.Width; x++)
                            {
                                var c = bmp.GetPixel(x, y);
                                if (c.R > 150 && c.G < 90 && c.B < 90) red++;
                                if (c.R > 150 && c.G > 150 && c.B > 150) light++;
                                if (Math.Abs(c.R - bgR) < 12 && Math.Abs(c.G - bgG) < 12 && Math.Abs(c.B - bgB) < 12) blue++;
                            }
                        Expect(light > 20, "vẽ chữ sáng ra bitmap (" + light + " px)");
                        Expect(red > 10, "chữ ANSI đỏ được tô đỏ (" + red + " px)");
                        // 10 ô ký tự x (~8x16 px) ≈ 1.300 px nền; đòi ≥ 500 để chắc là cả khối nền chứ không phải viền chữ.
                        Expect(blue >= 500, "nền ANSI xanh được tô đúng màu (" + blue + " px)");
                    }

                    Expect(v.KeySeq(System.Windows.Forms.Keys.Up, false, false, false) == "\u001b[A", "phím Up = ESC [ A");
                    Expect(v.KeySeq(System.Windows.Forms.Keys.Up, false, true, false) == "\u001b[1;5A", "Ctrl+Up = ESC [ 1;5 A");
                    Expect(v.KeySeq(System.Windows.Forms.Keys.F5, false, false, false) == "\u001b[15~", "F5 = ESC [ 15 ~");
                    Expect(v.KeySeq(System.Windows.Forms.Keys.Delete, false, false, false) == "\u001b[3~", "Delete = ESC [ 3 ~");
                    v.Print("\u001b[?1h");     // vim bật application cursor keys
                    Expect(v.KeySeq(System.Windows.Forms.Keys.Up, false, false, false) == "\u001bOA", "DECCKM bật: Up = ESC O A");
                }

                // ---- Thẻ giám sát CPU/RAM ----
                Func<Monitor.HostMetric, Func<System.Drawing.Color, bool>, int> countOnCard = (hm, pred) =>
                {
                    using (var card = new Monitor.MetricCard("srv-test"))
                    {
                        card.CreateControl();
                        card.Apply(hm);
                        using (var bmp = new System.Drawing.Bitmap(card.Width, card.Height))
                        {
                            card.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, card.Width, card.Height));
                            int n = 0;
                            for (int y = 0; y < bmp.Height; y++)
                                for (int x = 0; x < bmp.Width; x++) if (pred(bmp.GetPixel(x, y))) n++;
                            return n;
                        }
                    }
                };
                Func<double, Monitor.HostMetric> metric = cpu => new Monitor.HostMetric
                {
                    HasData = true, Cpu = cpu, Cores = 4, Load = "0.5", UptimeSec = 3600,
                    MemTotal = 8e9, MemUsed = 8e8, DiskSize = 1e11, DiskUsed = 4e10
                };
                Func<System.Drawing.Color, bool> isGreen = c => Math.Abs(c.R - 0x2F) < 14 && Math.Abs(c.G - 0xA8) < 14 && Math.Abs(c.B - 0x4A) < 14;
                Func<System.Drawing.Color, bool> isOrange = c => Math.Abs(c.R - 0xE0) < 14 && Math.Abs(c.G - 0x9A) < 14 && Math.Abs(c.B - 0x20) < 14;
                Func<System.Drawing.Color, bool> isRed = c => Math.Abs(c.R - 0xD0) < 14 && Math.Abs(c.G - 0x40) < 14 && Math.Abs(c.B - 0x40) < 14;

                int g20 = countOnCard(metric(20), isGreen), g60 = countOnCard(metric(60), isGreen);
                Expect(g20 > 200, "thẻ vẽ thanh xanh khi CPU 20% (" + g20 + " px)");
                // Thanh CPU 60% dài hơn 20% khoảng 0,4 x 318px x 12px ≈ 1.500 px xanh.
                Expect(g60 > g20 + 800, "thanh CPU dài tỉ lệ với số đo (" + g20 + " → " + g60 + " px)");
                Expect(countOnCard(metric(80), isOrange) > 800, "CPU 80% đổi sang màu cam");
                Expect(countOnCard(metric(95), isRed) > 800, "CPU 95% đổi sang màu đỏ");
                Expect(countOnCard(new Monitor.HostMetric { Error = "Connection refused" }, isRed) > 20, "thẻ lỗi hiện chữ đỏ");

                // Dòng Mạng/Đĩa: mũi tên ↓ và chữ "nhận" vẽ màu xanh dương chỉ khi có số liệu mạng. So sánh
                // hai thẻ chỉ khác HasNet để tránh phụ thuộc vào độ đậm của chữ khử răng cưa.
                Func<System.Drawing.Color, bool> isBlue = c => c.B > 160 && c.R < 120 && c.G > 80 && c.G < 170;
                var noNet = metric(20);
                var withNet = metric(20); withNet.HasNet = true; withNet.NetDown = 1.5e6; withNet.NetUp = 2e5;
                withNet.HasIo = true; withNet.IoRead = 0; withNet.IoWrite = 3e6;
                int blueNo = countOnCard(noNet, isBlue), blueYes = countOnCard(withNet, isBlue);
                Expect(blueYes > blueNo + 5, "thẻ vẽ dòng Mạng khi có số liệu (" + blueNo + " → " + blueYes + " px xanh dương)");
                // Có số liệu đĩa: chữ "đọc/ghi" + số làm thẻ có thêm điểm ảnh tối so với thẻ chỉ có "—".
                Func<System.Drawing.Color, bool> isDark = c => c.R < 100 && c.G < 100 && c.B < 110;
                var ioOnly = metric(20); ioOnly.HasIo = true; ioOnly.IoRead = 1.2e6; ioOnly.IoWrite = 9.9e6;
                Expect(countOnCard(ioOnly, isDark) > countOnCard(noNet, isDark), "thẻ vẽ dòng Đĩa khi có số liệu I/O");

                // ---- Cảnh báo: thẻ đỏ khi có cảnh báo ----
                Func<bool, int> redBorder = withAlert =>
                {
                    using (var card = new Monitor.MetricCard("srv-test"))
                    {
                        card.CreateControl();
                        card.Apply(metric(20));
                        if (withAlert) card.SetAlerts(new[] { "CPU 97%", "Đĩa 93%" });
                        using (var bmp = new System.Drawing.Bitmap(card.Width, card.Height))
                        {
                            card.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, card.Width, card.Height));
                            int n = 0;
                            for (int y = 0; y < bmp.Height; y++)
                                for (int x = 0; x < bmp.Width; x++) if (isRed(bmp.GetPixel(x, y))) n++;
                            return n;
                        }
                    }
                };
                int redNo = redBorder(false), redYes = redBorder(true);
                // Viền 3px quanh thẻ 380x246 ≈ 3.700 px đỏ, chưa kể dòng chữ cảnh báo.
                Expect(redYes > redNo + 2000, "thẻ có cảnh báo viền đỏ rõ rệt (" + redNo + " → " + redYes + " px đỏ)");

                // ---- Cảnh báo: bố cục tab Giám sát ----
                using (var page = new Monitor.MonitorPage { Width = 1000, Height = 700 })
                {
                    page.CreateControl();
                    page.SetHosts(new System.Collections.Generic.List<HostInfo>());
                    page.PerformLayout();
                    var bar = page.ToolbarPanel; var log = page.LogPanel; var cards = page.CardsPanel;
                    Expect(bar.Top == 0 && bar.Width == 1000, "bố cục: thanh công cụ nằm trên cùng, rộng hết tab (" + bar.Top + "," + bar.Width + ")");
                    Expect(log.Bottom == 700 && log.Height > 80, "bố cục: nhật ký cảnh báo nằm sát đáy (bottom=" + log.Bottom + ", cao " + log.Height + ")");
                    Expect(cards.Top >= bar.Bottom - 1 && cards.Bottom <= log.Top + 1 && cards.Height > 150,
                           "bố cục: vùng thẻ nằm giữa, không bị đè (" + cards.Top + ".." + cards.Bottom + ", cao " + cards.Height + ")");
                }

                // ---- Cảnh báo: hộp thoại cấu hình đọc/ghi đúng giá trị ----
                using (var dlg = new Monitor.AlertSettingsForm(new Monitor.AlertSettings { CpuPct = 77, RamPct = 66, DiskPct = 55, DurationSec = 100, Sound = false, OfflineOn = false }))
                {
                    var snap = dlg.Snapshot();
                    Expect(snap.CpuPct == 77 && snap.RamPct == 66 && snap.DiskPct == 55, "hộp thoại: các ngưỡng % giữ nguyên (" + snap.CpuPct + "/" + snap.RamPct + "/" + snap.DiskPct + ")");
                    Expect(!snap.Sound && !snap.OfflineOn && snap.CpuOn, "hộp thoại: các ô bật/tắt giữ nguyên");
                    Expect(snap.DurationSec == 120, "hộp thoại: thời gian lạ (100s) chọn mức gần nhất = 120s (" + snap.DurationSec + ")");
                }

                // ---- Tiến trình: bảng, sắp xếp, lọc, nút dừng ----
                Func<Monitor.ProcSnapshot> sample = () =>
                {
                    var sn = new Monitor.ProcSnapshot { MemTotalKb = 8000000 };
                    Action<int, string, char, double, long, string, string> add = (pid, user, st, cpu, rss, start, args) =>
                        sn.Procs.Add(new Monitor.ProcInfo { Pid = pid, User = user, State = st, Cpu = cpu, RssKb = rss, MemPct = rss * 100.0 / 8000000, ElapsedSec = 3725, StartTicks = start, Args = args });
                    add(1, "root", 'S', 0.0, 12000, "4", "/sbin/init splash");
                    add(2, "root", 'S', 0.0, 0, "5", "[kthreadd]");
                    add(812, "www-data", 'R', 37.5, 80000, "99120", "nginx: worker process");
                    add(4401, "postgres", 'S', 2.3, 400000, "55501", "/usr/lib/postgresql/16/bin/postgres -D /var/lib/postgresql/16/main");
                    add(999, "bob", 'Z', 0.0, 0, "77", "[sh] <defunct>");
                    add(1500, "root", 'S', 0.0, 9000, "88", "sshd: root@pts/0");
                    return sn;
                };
                using (var pp = new Monitor.ProcessPage("srv-test", null) { Width = 1100, Height = 700 })
                {
                    pp.CreateControl();
                    pp.ApplySnapshot(sample());
                    pp.PerformLayout();
                    var lv = pp.List;
                    Expect(pp.ToolbarPanel.Top == 0 && pp.ToolbarPanel.Width == 1100, "tiến trình · bố cục: thanh công cụ ở trên cùng");
                    Expect(lv.Top >= pp.ToolbarPanel.Bottom - 1 && lv.Bottom <= 700 - 20 && lv.Height > 300, "tiến trình · bố cục: bảng ở giữa, chừa chỗ cho thanh trạng thái (" + lv.Top + ".." + lv.Bottom + ")");
                    Expect(lv.Items.Count == 5, "ẩn luồng kernel: 6 tiến trình còn 5 dòng (" + lv.Items.Count + ")");
                    Expect(lv.Items.Count > 0 && ((Monitor.ProcInfo)lv.Items[0].Tag).Pid == 812, "mặc định sắp theo CPU giảm dần: nginx 37.5% đứng đầu");
                    Expect(lv.Columns[2].Text.Contains("▼"), "tiêu đề cột CPU có mũi tên sắp xếp");

                    pp.HideKernelBox.Checked = false;
                    Expect(lv.Items.Count == 6, "bỏ ẩn kernel → đủ 6 dòng (" + lv.Items.Count + ")");
                    pp.HideKernelBox.Checked = true;

                    pp.FilterBox.Text = "postgres";
                    Expect(lv.Items.Count == 1 && ((Monitor.ProcInfo)lv.Items[0].Tag).Pid == 4401, "lọc theo tên 'postgres' → 1 dòng");
                    pp.FilterBox.Text = "4401";
                    Expect(lv.Items.Count == 1, "lọc theo PID 4401 → 1 dòng");
                    pp.FilterBox.Text = "WWW-DATA";
                    Expect(lv.Items.Count == 1, "lọc theo người dùng, không phân biệt hoa thường");
                    pp.FilterBox.Text = "";
                    Expect(lv.Items.Count == 5, "xóa bộ lọc → trở lại 5 dòng");

                    // Chọn dòng → nút dừng bật; làm mới (đổi thứ tự/giá trị) → lựa chọn phải được giữ nguyên
                    Func<int, int> idx = pid => { for (int i = 0; i < lv.Items.Count; i++) if (((Monitor.ProcInfo)lv.Items[i].Tag).Pid == pid) return i; return -1; };
                    Expect(!pp.TermButton.Enabled && !pp.KillButton.Enabled, "chưa chọn dòng nào → 2 nút dừng bị khóa");
                    lv.Items[idx(812)].Selected = true;
                    Expect(pp.TermButton.Enabled && pp.KillButton.Enabled, "chọn nginx → 2 nút dừng bật");
                    var s2 = sample();
                    s2.Procs.First(x => x.Pid == 812).Cpu = 1.0;                      // đổi thứ tự sắp xếp
                    s2.Procs.First(x => x.Pid == 4401).Cpu = 88.0;
                    pp.ApplySnapshot(s2);
                    Expect(lv.SelectedItems.Count == 1 && ((Monitor.ProcInfo)lv.SelectedItems[0].Tag).Pid == 812, "làm mới (đổi thứ tự) vẫn giữ nguyên dòng đang chọn");
                    Expect(((Monitor.ProcInfo)lv.Items[0].Tag).Pid == 4401, "thứ tự mới theo CPU: postgres 88% lên đầu");

                    // Chọn dòng không được phép dừng → nút bị khóa
                    lv.Items[idx(1)].Selected = true;
                    Expect(!pp.TermButton.Enabled && !pp.KillButton.Enabled, "chọn PID 1 (init) → nút dừng bị khóa");
                    lv.Items[idx(999)].Selected = true;
                    Expect(!pp.TermButton.Enabled, "chọn tiến trình zombie → nút dừng bị khóa");
                    pp.HideKernelBox.Checked = false;
                    lv.Items[idx(2)].Selected = true;
                    Expect(!pp.TermButton.Enabled, "chọn luồng kernel → nút dừng bị khóa");

                    // Lỗi kết nối: giữ nguyên bảng cũ, không xóa trắng
                    int before = lv.Items.Count;
                    pp.ApplySnapshot(new Monitor.ProcSnapshot { Error = "Connection refused", Unreachable = true });
                    Expect(lv.Items.Count == before, "đo lỗi → giữ nguyên bảng cũ (" + before + " dòng)");
                }

                string whyNot;
                Expect(!Monitor.ProcessPage.CanKill(null, out whyNot) && whyNot != null, "CanKill: chưa chọn → từ chối kèm lý do");
                Expect(Monitor.ProcessPage.CanKill(new Monitor.ProcInfo { Pid = 812, Args = "nginx", RssKb = 100 }, out whyNot), "CanKill: tiến trình thường → cho phép");
                Expect(!Monitor.ProcessPage.CanKill(new Monitor.ProcInfo { Pid = 1, Args = "init", RssKb = 100 }, out whyNot) && whyNot.Contains("PID 1"), "CanKill: PID 1 → từ chối");
                Expect(!Monitor.ProcessPage.CanKill(new Monitor.ProcInfo { Pid = 5, Args = "x", State = 'Z' }, out whyNot) && whyNot.Contains("zombie"), "CanKill: zombie → từ chối + giải thích");

                var victim = new Monitor.ProcInfo { Pid = 4401, User = "postgres", Args = "/usr/lib/postgresql/16/bin/postgres -D /data", RssKb = 100 };
                var txtTerm = Monitor.ProcessPage.ConfirmText("db-prod", victim, Monitor.ProcessKiller.Term);
                var txtKill = Monitor.ProcessPage.ConfirmText("db-prod", victim, Monitor.ProcessKiller.Kill);
                Expect(txtTerm.Contains("db-prod") && txtTerm.Contains("4401") && txtTerm.Contains("postgres") && txtTerm.Contains("-D /data"), "hộp xác nhận nêu rõ server, PID, người dùng, dòng lệnh");
                Expect(txtKill.Contains("NGAY LẬP TỨC") && !txtTerm.Contains("NGAY LẬP TỨC"), "SIGKILL có cảnh báo mất dữ liệu, SIGTERM thì không");
                Expect(!txtTerm.Contains("sshd"), "tiến trình thường không có cảnh báo sshd");
                Expect(Monitor.ProcessPage.ConfirmText("s", new Monitor.ProcInfo { Pid = 1500, User = "root", Args = "sshd: root@pts/0", RssKb = 1 }, Monitor.ProcessKiller.Term).Contains("MẤT KẾT NỐI SSH"), "dừng sshd → cảnh báo có thể mất kết nối SSH");

                // ---- Biểu đồ lịch sử CPU / mạng / đĩa ----
                var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
                Func<double, double?, double?, double?, double?, int, Monitor.HostMetric> mkSample = (cpu, nd, nu, ir, iw, sec) => new Monitor.HostMetric
                {
                    HasData = true, At = t0.AddSeconds(sec), Cpu = cpu, Cores = 4, Load = "0.5", UptimeSec = 3600,
                    MemTotal = 8e9, MemUsed = 8e8, DiskSize = 1e11, DiskUsed = 4e10,
                    HasNet = nd.HasValue, NetDown = nd ?? 0, NetUp = nu ?? 0, HasIo = ir.HasValue, IoRead = ir ?? 0, IoWrite = iw ?? 0
                };
                Func<System.Collections.Generic.List<Monitor.HostMetric>, Func<Monitor.MetricCard, System.Drawing.Rectangle>, Func<System.Drawing.Color, bool>, int, int, int> countIn =
                    (samples, rectOf, pred, x0, x1) =>
                    {
                        using (var card = new Monitor.MetricCard("srv-test"))
                        {
                            card.CreateControl();
                            foreach (var sm in samples) card.Apply(sm);
                            using (var bmp = new System.Drawing.Bitmap(card.Width, card.Height))
                            {
                                card.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, card.Width, card.Height));
                                var rc = rectOf(card); int n = 0;
                                for (int y = rc.Top; y < rc.Bottom; y++)
                                    for (int x = Math.Max(rc.Left, x0); x <= Math.Min(rc.Right - 1, x1); x++) if (pred(bmp.GetPixel(x, y))) n++;
                                return n;
                            }
                        }
                    };
                Func<System.Drawing.Color, bool> isTeal = c => Math.Abs(c.R - 0x2A) < 24 && Math.Abs(c.G - 0x9D) < 24 && Math.Abs(c.B - 0x8F) < 24;
                Func<System.Drawing.Color, bool> isCoral = c => Math.Abs(c.R - 0xE7) < 24 && Math.Abs(c.G - 0x6F) < 24 && Math.Abs(c.B - 0x51) < 24;
                Func<Monitor.MetricCard, System.Drawing.Rectangle> netR = c => c.NetChart, ioR = c => c.IoChart;
                Func<int, int, Func<int, Monitor.HostMetric>, System.Collections.Generic.List<Monitor.HostMetric>> series = (from, to, f) =>
                {
                    var l = new System.Collections.Generic.List<Monitor.HostMetric>();
                    for (int sec = from; sec <= to; sec += 3) l.Add(f(sec));
                    return l;
                };

                // 1) Có lịch sử → vẽ đường; chỉ 1 mẫu → chưa có đường để vẽ
                var ramp = series(0, 117, sec => mkSample(20 + sec / 6, sec * 3e4, 1e5, 1.5e6, (sec / 3 % 10) * 2e6, sec));
                int netLine = countIn(ramp, netR, isBlue, 0, 9999);
                int netOne = countIn(series(0, 0, sec => mkSample(20, 1e6, 1e5, 1e6, 1e6, sec)), netR, isBlue, 0, 9999);
                Expect(netLine > 150 && netOne < 30, "biểu đồ mạng vẽ đường khi có lịch sử (" + netOne + " → " + netLine + " px xanh dương)");
                int tealN = countIn(ramp, ioR, isTeal, 0, 9999), coralN = countIn(ramp, ioR, isCoral, 0, 9999);
                Expect(tealN > 40 && coralN > 40, "biểu đồ đĩa vẽ cả đường đọc (xanh ngọc " + tealN + " px) và ghi (cam " + coralN + " px)");

                // 2) CHỖ ĐỨT: server mất kết nối 55s → khoảng giữa phải TRỐNG, không được nối liền
                Func<int, Monitor.HostMetric> flat = sec => mkSample(20, 1e6, 1e5, 1e6, 1e6, sec);
                var withGap = series(0, 45, flat); withGap.AddRange(series(100, 145, flat));
                var noGap = series(0, 145, flat);
                int gapMid = countIn(withGap, netR, isBlue, 185, 265);         // khoảng t≈50..95s
                int gapLeft = countIn(withGap, netR, isBlue, 90, 165);
                int gapRight = countIn(withGap, netR, isBlue, 285, 360);
                int contMid = countIn(noGap, netR, isBlue, 185, 265);
                Expect(gapMid == 0 && gapLeft > 20 && gapRight > 20, "mất kết nối → biểu đồ ĐỨT (giữa: " + gapMid + " px, hai bên: " + gapLeft + " và " + gapRight + " px)");
                Expect(contMid > 20, "đối chứng: đo liên tục thì đường liền (" + contMid + " px)");

                // 3) Thang trục Y: lưu lượng lớn chạm đỉnh; nhiễu 84 B/s KHÔNG bị phóng đại lên đầy biểu đồ
                Func<Monitor.MetricCard, System.Drawing.Rectangle> netTop = c => new System.Drawing.Rectangle(c.NetChart.Left, c.NetChart.Top, c.NetChart.Width, 9);
                Func<Monitor.MetricCard, System.Drawing.Rectangle> netUpperHalf = c => new System.Drawing.Rectangle(c.NetChart.Left, c.NetChart.Top, c.NetChart.Width, c.NetChart.Height / 2);
                Func<Monitor.MetricCard, System.Drawing.Rectangle> netBottom = c => new System.Drawing.Rectangle(c.NetChart.Left, c.NetChart.Bottom - 8, c.NetChart.Width, 8);
                var heavy = series(0, 57, sec => mkSample(20, 5e6, 1e5, 1, 1, sec));
                var idle = series(0, 57, sec => mkSample(20, 84, 84, 1, 1, sec));
                int heavyTop = countIn(heavy, netTop, isBlue, 0, 300), idleUpper = countIn(idle, netUpperHalf, isBlue, 0, 9999), idleBottom = countIn(idle, netBottom, isBlue, 0, 9999);
                Expect(heavyTop > 10, "lưu lượng 5 MB/s → đường chạm gần đỉnh biểu đồ (" + heavyTop + " px)");
                Expect(idleUpper == 0 && idleBottom > 5, "nhiễu 84 B/s → đường nằm sát đáy, không phóng đại (nửa trên: " + idleUpper + " px, đáy: " + idleBottom + " px)");

                // 4) Máy không có số liệu mạng/đĩa → không vẽ đường nào
                var noNetIo = series(0, 57, sec => mkSample(20, null, null, null, null, sec));
                Expect(countIn(noNetIo, netR, isBlue, 0, 9999) == 0, "không có số liệu mạng → biểu đồ mạng không vẽ đường");
                Expect(countIn(noNetIo, ioR, isTeal, 0, 9999) == 0 && countIn(noNetIo, ioR, isCoral, 0, 9999) == 0, "không có số liệu đĩa → biểu đồ đĩa không vẽ đường");

                // 5) Rê chuột: số chính xác cùng thời điểm ở cả ba biểu đồ
                using (var hc = new Monitor.MetricCard("srv-test"))
                {
                    hc.CreateControl();
                    foreach (var sm in ramp) hc.Apply(sm);
                    Expect(hc.Readout(0) == null, "chưa rê chuột → không có số đọc");
                    hc.HoverAtX(hc.CpuChart.Right - 2);
                    var r0 = hc.Readout(0); var r1 = hc.Readout(1); var r2 = hc.Readout(2);
                    Expect(r0 != null && r0.Contains("%") && r0.Contains(":"), "rê chuột: biểu đồ CPU hiện giờ + % (" + r0 + ")");
                    Expect(r1 != null && r1.Contains("↓") && r1.Contains("↑") && r1.Contains("/s"), "rê chuột: biểu đồ mạng hiện ↓ ↑ (" + r1 + ")");
                    Expect(r2 != null && r2.Contains("đọc") && r2.Contains("ghi"), "rê chuột: biểu đồ đĩa hiện đọc/ghi (" + r2 + ")");
                    hc.HoverAtX(-1);
                    Expect(hc.Readout(1) == null, "rời chuột → hết số đọc");
                }
                using (var hn = new Monitor.MetricCard("srv-test"))
                {
                    hn.CreateControl();
                    foreach (var sm in noNetIo) hn.Apply(sm);
                    hn.HoverAtX(hn.CpuChart.Right - 2);
                    Expect(hn.Readout(1) != null && hn.Readout(1).Contains("—"), "rê chuột trên máy không có mạng → hiện '—', không phải số 0");
                }
                return _selfFail == 0 ? 0 : 1;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("SELFTEST FAIL: " + ex);
                return 1;
            }
        }

        static Assembly ResolveEmbedded(object sender, ResolveEventArgs args)
        {
            var name = new AssemblyName(args.Name).Name;
            using (var st = Assembly.GetExecutingAssembly().GetManifestResourceStream("dep." + name + ".dll"))
            {
                if (st == null) return null;
                var bytes = new byte[st.Length];
                st.Read(bytes, 0, bytes.Length);
                return Assembly.Load(bytes);
            }
        }

        static void Report(Exception ex)
        {
            if (ex == null) return;
            MessageBox.Show(ex.ToString(), "Lỗi không mong đợi", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
