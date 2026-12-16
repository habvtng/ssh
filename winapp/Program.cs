// Điểm vào. Trước khi chạy form, cắm handler nạp DLL phụ thuộc từ resource nhúng trong .exe
// (xem target NhungDll trong .csproj) — nhờ vậy phát hành chỉ một file TreSSH.exe.
using System;
using System.IO;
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

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => Report(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Report(e.ExceptionObject as Exception);

            Application.Run(new MainForm());
            return 0;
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
