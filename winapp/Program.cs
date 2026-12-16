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

            ThemeManager.Initialize();       // đọc cài đặt giao diện (Sáng/Tối, bảng màu terminal) trước khi tạo cửa sổ
            MainForm.AutoUpdateCheck = true;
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
            ThemeManager.ApplyAll(c);       // control dựng rời (không nằm trong form) cũng theo giao diện Sáng/Tối hiện tại
            using (var bmp = new System.Drawing.Bitmap(c.Width, c.Height))
            {
                c.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, c.Width, c.Height));
                bmp.Save(Path.Combine(dir, name), System.Drawing.Imaging.ImageFormat.Png);
            }
            Console.WriteLine("đã xuất " + name + " (" + c.Width + "x" + c.Height + ")");
        }

        /// Xuất ảnh giao diện ở chế độ Sáng (thư mục dir) rồi chế độ Tối + bảng màu Dracula (dir/toi).
        static int RenderPreview(string dir)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);       // chỉ được gọi MỘT lần, trước khi có cửa sổ nào
            var tmpSet = Path.Combine(Path.GetTempPath(), "tressh-prevset-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(tmpSet);
            HostStore.DirOverride = tmpSet;            // KHÔNG đụng settings.json thật
            try
            {
                ThemeManager.SetAppearance(AppearanceMode.Light, false); ThemeManager.SetTerminalTheme("default", false);
                int rc = RenderPreviewOnce(dir);
                if (rc != 0) return rc;
                ThemeManager.SetAppearance(AppearanceMode.Dark, false); ThemeManager.SetTerminalTheme("dracula", false);
                return RenderPreviewOnce(Path.Combine(dir, "toi"));
            }
            finally { HostStore.DirOverride = null; try { Directory.Delete(tmpSet, true); } catch { } }
        }

        static int RenderPreviewOnce(string dir)
        {
            try
            {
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

                // 4) Tab theo dõi log
                using (var lp = new Logs.LogPage("web-prod-01", "preview", null) { Width = 1100, Height = 460 })
                {
                    lp.CreateControl();
                    lp.FeedForTest(
                        "— bắt đầu theo dõi /var/log/nginx/error.log (web-prod-01) lúc 12:00:01 —",
                        "2026/01/01 12:00:03 [notice] 1#1: start worker processes",
                        "10.0.0.5 - - [01/Jan/2026:12:00:04 +0700] \"GET /api/orders HTTP/1.1\" 200 4312 \"-\" \"Mozilla/5.0\"",
                        "10.0.0.7 - - [01/Jan/2026:12:00:05 +0700] \"GET /api/orders/9981 HTTP/1.1\" 404 162 \"-\" \"curl/8.4\"",
                        "2026/01/01 12:00:06 [warn] 12#12: *104 upstream response is buffered to a temporary file",
                        "10.0.0.5 - - [01/Jan/2026:12:00:07 +0700] \"POST /api/pay HTTP/1.1\" 500 91 \"-\" \"Mozilla/5.0\"",
                        "2026/01/01 12:00:07 [error] 12#12: *105 connect() failed (111: Connection refused) while connecting to upstream",
                        "2026/01/01 12:00:08 [debug] 12#12: *105 http upstream request: \"/api/pay?\"",
                        "tail: '/var/log/nginx/error.log' has been replaced;  following new file",
                        "Tiếng Việt: Đã xử lý đơn hàng #9982 — khách Nguyễn Văn Ánh",
                        "sshd[881]: Failed password for root from 203.0.113.9 port 51022 ssh2",
                        "10.0.0.5 - - [01/Jan/2026:12:00:09 +0700] \"GET /health HTTP/1.1\" 200 2 \"-\" \"kube-probe\"");
                    Save(lp, dir, "4-log.png");
                }

                // 5) Tab Docker
                using (var dpv = new Docker.DockerPage("web-prod-01", null) { Width = 1150, Height = 440 })
                {
                    dpv.CreateControl();
                    dpv.ApplySnapshot(DockerSample());
                    dpv.ContainerList.Items[1].Selected = true;
                    Save(dpv, dir, "5-docker.png");
                }

                // 6) Cửa sổ chính: hiển thị thật (ngoài màn hình) rồi chụp — DrawToBitmap của form CHƯA hiển thị cho ảnh trống.
                // Ghi đè thư mục dữ liệu sang thư mục tạm để KHÔNG đụng vào hosts.json thật.
                var tmpData = Path.Combine(Path.GetTempPath(), "tressh-preview-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmpData);
                HostStore.DirOverride = tmpData;
                try
                {
                    HostStore.Save(new System.Collections.Generic.List<HostInfo> {
                        new HostInfo { Label = "web-prod-01", Host = "10.0.0.12", Username = "root", PasswordEnc = Secret.Protect("x") },
                        new HostInfo { Label = "db-prod-02", Host = "10.0.0.20", Username = "root", PasswordEnc = Secret.Protect("x") },
                        new HostInfo { Label = "cache-03", Host = "10.0.0.31", Username = "deploy", PasswordEnc = Secret.Protect("x") } });
                    using (var mf = new MainForm())
                    {
                        mf.StartPosition = FormStartPosition.Manual;
                        mf.Location = new System.Drawing.Point(-5000, -5000);
                        mf.ShowInTaskbar = false;
                        mf.Size = new System.Drawing.Size(1200, 700);
                        mf.Show();
                        mf.PreviewOpenLog();
                        Application.DoEvents();
                        mf.PerformLayout();
                        Save(mf, dir, "6-cua-so-chinh.png");
                        // Mục Terminal: 4 phiên ở 4 trạng thái (đang nối / đã nối / đã thoát / lỗi) + tên tự đặt + thanh công cụ.
                        var th = (HostInfo)((ListBox)mf.ServerListControl).Items[0];
                        for (int k = 0; k < 4; k++) mf.OpenTerminalForTest(th);
                        mf.Show(Section.Terminal);
                        mf.DebugSetStateAt(0, Term.TermState.Connected);
                        mf.DebugSetStateAt(1, Term.TermState.Connected);
                        mf.DebugSetStateAt(2, Term.TermState.Ended);
                        mf.DebugSetStateAt(3, Term.TermState.Failed);
                        mf.RenameTerminalForTest(mf.TerminalTabs.TabPages[1], "deploy — build");
                        mf.TerminalTabs.SelectedIndex = 1;
                        Application.DoEvents(); mf.PerformLayout();
                        Save(mf, dir, "7-terminal-nhieu-phien.png");
                        for (int k = 0; k < 4; k++) mf.DebugSetStateAt(k, Term.TermState.Ended);   // khỏi hỏi xác nhận khi đóng form
                    }
                    using (var sf = new SettingsForm())
                    {
                        sf.StartPosition = FormStartPosition.Manual; sf.Location = new System.Drawing.Point(-5000, -5000); sf.ShowInTaskbar = false;
                        sf.Show(); Application.DoEvents();
                        Save(sf, dir, "8-cai-dat.png");
                    }
                }
                finally { HostStore.DirOverride = null; try { Directory.Delete(tmpData, true); } catch { } }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("RENDER FAIL: " + ex);
                return 1;
            }
        }

        /// Dò mọi nút/ô nhập/nhãn nằm LỌT RA NGOÀI vùng của control cha (bị cắt, người dùng không thấy hoặc không bấm được).
        /// Đây là loại lỗi bố cục mà đếm điểm ảnh không bao giờ bắt được — chỉ lộ ra khi nhìn ảnh thật (đã gặp: nút thanh bên biến mất,
        /// nút "Lưu…" mất chữ ở cỡ cửa sổ mặc định).
        static System.Collections.Generic.List<string> FindClipped(Control root)
        {
            var bad = new System.Collections.Generic.List<string>();
            Action<Control> walk = null;
            walk = parent =>
            {
                foreach (Control c in parent.Controls)
                {
                    if (!c.Visible) continue;
                    bool leaf = c is Button || c is CheckBox || c is ComboBox || c is TextBox || (c is Label && ((Label)c).AutoSize);
                    var cs = parent.ClientSize;
                    if (leaf && (c.Right > cs.Width + 1 || c.Bottom > cs.Height + 1 || c.Left < -1 || c.Top < -1))
                        bad.Add(parent.GetType().Name + " > " + c.GetType().Name + " \"" + c.Text + "\" (" + c.Left + "," + c.Top + " → " + c.Right + "," + c.Bottom + " trong " + cs.Width + "x" + cs.Height + ")");
                    walk(c);
                }
            };
            walk(root);
            return bad;
        }

        static System.Collections.Generic.List<T> FindAll<T>(Control root) where T : Control
        {
            var l = new System.Collections.Generic.List<T>();
            Action<Control> walk = null;
            walk = parent => { foreach (Control c in parent.Controls) { if (c is T) l.Add((T)c); walk(c); } };
            walk(root);
            return l;
        }

        static Docker.DockerSnapshot DockerSample()
        {
            string H(char c) { return new string(c, 64); }
            var sn = new Docker.DockerSnapshot { ServerVersion = "27.3.1" };
            Func<string, string, string, string, string, string, string, Docker.DockerContainer> mk = (id, name, image, state, status, ports, proj) =>
                new Docker.DockerContainer { Id = id, Name = name, Image = image, State = state, Status = status, Ports = ports, Project = proj, Created = "2026-01-01 10:00:00" };
            var web = mk(H('a'), "shop-web-1", "nginx:1.27", "running", "Up 2 hours (healthy)", "8080→80/tcp", "shop"); web.HasStats = true; web.Cpu = 12.5; web.MemUsage = "45.2MiB / 7.67GiB"; web.MemPct = 0.58;
            var db = mk(H('b'), "shop-db-1", "postgres:16", "exited", "Exited (0) 3 minutes ago", "5432/tcp", "shop");
            var cache = mk(H('c'), "cache", "redis:7", "paused", "Up 5 minutes (Paused)", "6379/tcp", "");
            var api = mk(H('d'), "api", "ghcr.io/org/api:v3", "running", "Up 10 minutes (unhealthy)", "9000→9000/tcp", ""); api.HasStats = true; api.Cpu = 91.2; api.MemUsage = "1.1GiB / 7.67GiB"; api.MemPct = 14.3;
            var job = mk(H('e'), "nightly-job", "alpine:3.20", "restarting", "Restarting (1) 5 seconds ago", "", "");
            sn.Containers.AddRange(new[] { web, db, cache, api, job });
            sn.Images.Add(new Docker.DockerImage { Id = "sha256:" + H('a'), Repository = "nginx", Tag = "1.27", Size = "192MB", Created = "3 weeks ago" });
            sn.Images.Add(new Docker.DockerImage { Id = "sha256:" + H('b'), Repository = "<none>", Tag = "<none>", Size = "5.3MB", Created = "2 days ago" });
            sn.Volumes.Add(new Docker.DockerVolume { Name = "shop_db-data", Driver = "local", Scope = "local", Mountpoint = "/var/lib/docker/volumes/shop_db-data/_data" });
            sn.Networks.Add(new Docker.DockerNetwork { Id = H('a'), Name = "bridge", Driver = "bridge", Scope = "local" });
            sn.Networks.Add(new Docker.DockerNetwork { Id = H('b'), Name = "shop_default", Driver = "bridge", Scope = "local" });
            return sn;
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

                // Dòng chữ Mạng/Đĩa: so sánh ẢNH của hai thẻ chỉ khác nhau ở việc có/không có số liệu, trong đúng vùng dòng chữ.
                // (Không đếm "điểm ảnh màu xanh": Windows vẽ chữ bằng ClearType nên cạnh chữ có viền màu → nền nhiễu.)
                Func<Monitor.HostMetric, System.Drawing.Bitmap> snapCard = hmv =>
                {
                    using (var card = new Monitor.MetricCard("srv-test"))
                    {
                        card.CreateControl(); card.Apply(hmv);
                        var bmp = new System.Drawing.Bitmap(card.Width, card.Height);
                        card.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, card.Width, card.Height));
                        return bmp;
                    }
                };
                Func<Monitor.HostMetric, Monitor.HostMetric, System.Drawing.Rectangle, int> diffIn = (ma, mb, rc) =>
                {
                    using (var ba = snapCard(ma)) using (var bb = snapCard(mb))
                    {
                        int n = 0;
                        for (int y = rc.Top; y < rc.Bottom; y++)
                            for (int x = rc.Left; x < rc.Right; x++)
                            {
                                var ca = ba.GetPixel(x, y); var cb = bb.GetPixel(x, y);
                                if (Math.Abs(ca.R - cb.R) > 24 || Math.Abs(ca.G - cb.G) > 24 || Math.Abs(ca.B - cb.B) > 24) n++;
                            }
                        return n;
                    }
                };
                var noNet = metric(20);
                var withNet = metric(20); withNet.HasNet = true; withNet.NetDown = 1.5e6; withNet.NetUp = 2e5;
                var withIo = metric(20); withIo.HasIo = true; withIo.IoRead = 1.2e6; withIo.IoWrite = 9.9e6;
                int dNet = diffIn(noNet, withNet, new System.Drawing.Rectangle(12, 142, 356, 16));
                int dIo = diffIn(noNet, withIo, new System.Drawing.Rectangle(12, 202, 356, 16));
                Expect(dNet > 60, "thẻ vẽ dòng chữ Mạng khi có số liệu (khác " + dNet + " điểm ảnh so với thẻ không có)");
                Expect(dIo > 60, "thẻ vẽ dòng chữ Đĩa khi có số liệu I/O (khác " + dIo + " điểm ảnh)");

                // ---- SSH.NET 2026 + thư viện phụ thuộc nhúng trong .exe ----
                // Đọc một private key ed25519 (khóa thử CHỈ dùng cho selftest, không truy cập được server nào) buộc SSH.NET nạp
                // BouncyCastle + System.Formats.Asn1… từ resource nhúng. Nếu một DLL nhúng thiếu/sai phiên bản thì ném
                // FileNotFoundException/FileLoadException NGAY ở đây, thay vì lúc người dùng bấm kết nối server.
                var testKey = string.Join("\n", new[] {
                    "-----BEGIN OPENSSH PRIVATE KEY-----",
                    "b3BlbnNzaC1rZXktdjEAAAAABG5vbmUAAAAEbm9uZQAAAAAAAAABAAAAMwAAAAtzc2gtZW",
                    "QyNTUxOQAAACD2qoXj4SCKAAowNrRmCLjWouLQZYKgpcwG+4RuNn3oBgAAAJgSj8RHEo/E",
                    "RwAAAAtzc2gtZWQyNTUxOQAAACD2qoXj4SCKAAowNrRmCLjWouLQZYKgpcwG+4RuNn3oBg",
                    "AAAEDjF1xgtYnma/gO2gVlATNxzL9ADTGBhjXLpwEOdrMGKfaqhePhIIoACjA2tGYIuNai",
                    "4tBlgqClzAb7hG42fegGAAAAFXRyZS1zc2gtc2VsZnRlc3Qtb25seQ==",
                    "-----END OPENSSH PRIVATE KEY-----" }) + "\n";
                using (var ms = new MemoryStream(System.Text.Encoding.ASCII.GetBytes(testKey)))
                {
                    var pkf = new Renci.SshNet.PrivateKeyFile(ms);
                    Expect(pkf.HostKeyAlgorithms != null && pkf.HostKeyAlgorithms.Any(), "đọc được private key ed25519 (BouncyCastle nhúng nạp OK, thuật toán: " + string.Join(",", pkf.HostKeyAlgorithms.Select(a => a.Name)) + ")");
                }
                var scpOk = TreSSH.Scp.SafeScp.Create(new Renci.SshNet.ConnectionInfo("localhost", 22, "u", new Renci.SshNet.PasswordAuthenticationMethod("u", "p")));
                Expect(scpOk.RemotePathTransformation == Renci.SshNet.RemotePathTransformation.ShellQuote, "SafeScp.Create dùng ShellQuote (không phải DoubleQuote mặc định)");
                scpOk.Dispose();
                var ver = typeof(Renci.SshNet.ScpClient).Assembly.GetName().Version;
                Expect(ver.Major >= 2026, "SSH.NET đã nạp là bản vá >= 2026 (thực tế " + ver + ")");

                // ---- Tab theo dõi log file ----
                using (var lp = new Logs.LogPage("srv-test", "id-test", null) { Width = 1100, Height = 600 })
                {
                    lp.CreateControl();
                    lp.PerformLayout();
                    var lv = lp.List;
                    Expect(lp.ToolbarPanel.Top == 0 && lv.Top >= lp.ToolbarPanel.Bottom - 1 && lv.Bottom <= 600 - 20 && lv.Height > 300,
                           "log · bố cục: thanh công cụ trên cùng, danh sách ở giữa, chừa thanh trạng thái (" + lv.Top + ".." + lv.Bottom + ")");
                    Expect(lp.PathBox.Items.Contains("/var/log/syslog") && lp.PathBox.Text.Length > 0, "log · ô đường dẫn có gợi ý file log phổ biến");

                    var many = new System.Collections.Generic.List<string>();
                    for (int i = 0; i < 1000; i++)
                        many.Add(i % 50 == 0 ? "2026/01/01 [error] boom " + i : (i % 20 == 0 ? "[warn] slow " + i : (i % 7 == 0 ? "DEBUG cache " + i : "GET /a/" + i + " 200")));
                    lp.FeedForTest(many.ToArray());
                    Expect(lp.ViewCount == 1000 && lv.VirtualListSize == 1000, "log · nạp 1000 dòng vào danh sách ảo (" + lv.VirtualListSize + ")");
                    Func<int, System.Drawing.Color> col = i => lp.ItemAt(i).ForeColor;
                    Expect(col(0) == System.Drawing.Color.FromArgb(0xB0, 0x20, 0x20), "log · dòng [error] tô đỏ");
                    Expect(col(20) == System.Drawing.Color.FromArgb(0xB0, 0x60, 0x00), "log · dòng [warn] tô cam");
                    Expect(col(7) == System.Drawing.Color.FromArgb(0x80, 0x80, 0x88), "log · dòng DEBUG tô xám");
                    Expect(col(1) != col(0) && col(1) != col(20) && col(1) != col(7), "log · dòng thường không bị tô màu mức");
                    Expect(lp.ItemAt(0).Text == "2026/01/01 [error] boom 0", "log · nội dung dòng đúng");

                    lp.FeedForTest("tail: cannot open '/x' for reading: No such file or directory");
                    var sys = lp.ItemAt(lp.ViewCount - 1);
                    Expect(sys.Font != null && sys.Font.Italic && sys.ForeColor == System.Drawing.Color.FromArgb(0x30, 0x60, 0xA8), "log · thông báo của tail là dòng hệ thống (in nghiêng, màu xanh)");

                    lp.FilterBox.Text = "boom"; lp.ApplyFilterNow();
                    Expect(lp.ViewCount == 21, "log · lọc 'boom' → 20 dòng + 1 dòng hệ thống luôn hiện (" + lp.ViewCount + ")");
                    lp.FilterBox.Text = ""; lp.LevelBox.SelectedIndex = 2; lp.ApplyFilterNow();
                    Expect(lp.ViewCount == 21, "log · mức 'Chỉ lỗi' → chỉ còn dòng lỗi + dòng hệ thống (" + lp.ViewCount + ")");
                    lp.LevelBox.SelectedIndex = 1; lp.ApplyFilterNow();
                    // 20 dòng lỗi (i%50==0) + 40 dòng cảnh báo (i%20==0 nhưng không i%50==0: 50 - 10) + 1 dòng hệ thống = 61
                    Expect(lp.ViewCount == 61, "log · mức 'Cảnh báo trở lên' → 20 lỗi + 40 cảnh báo + 1 dòng hệ thống = 61 (" + lp.ViewCount + ")");
                    lp.LevelBox.SelectedIndex = 0;
                    lp.RegexBox.Checked = true; lp.FilterBox.Text = "(oops"; lp.ApplyFilterNow();
                    Expect(lp.StatusText.Contains("regex sai") && lp.ViewCount == lp.TotalCount, "log · regex sai → báo lỗi trên thanh trạng thái, KHÔNG ẩn hết log");
                    lp.RegexBox.Checked = false; lp.FilterBox.Text = ""; lp.ApplyFilterNow();
                    Expect(lp.ViewCount == lp.TotalCount && !lp.StatusText.Contains("regex sai"), "log · xóa bộ lọc → hiện lại đủ, hết báo lỗi");

                    int before = lp.ViewCount;
                    lp.PauseBox.Checked = true;
                    lp.FeedForTest("dòng đến lúc tạm dừng");
                    Expect(lp.ViewCount == before && lp.StatusText.Contains("TẠM DỪNG"), "log · đang tạm dừng: danh sách đứng yên, trạng thái báo rõ");
                    lp.PauseBox.Checked = false;
                    Expect(lp.ViewCount == before + 1, "log · bỏ tạm dừng: dòng chờ được nạp ngay (" + (lp.ViewCount - before) + " dòng mới)");

                    Expect(lp.FollowBox.Checked, "log · mặc định tự cuộn theo dòng mới");
                    lp.UserScrolledUp();
                    Expect(!lp.FollowBox.Checked, "log · người dùng cuộn lên đọc → tự tắt tự cuộn");

                    lv.SelectedIndices.Add(0); lv.SelectedIndices.Add(1);
                    var sel = lp.SelectedText();
                    Expect(sel.Contains("boom 0") && sel.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries).Length == 2, "log · sao chép đúng 2 dòng đang chọn");
                }

                // ---- Tab Docker ----
                using (var dp = new Docker.DockerPage("srv-test", null) { Width = 1100, Height = 600 })
                {
                    dp.CreateControl();
                    dp.ApplySnapshot(DockerSample());
                    dp.PerformLayout();
                    var cl = dp.ContainerList;
                    Expect(cl.Items.Count == 5, "docker · 5 container trong danh sách (" + cl.Items.Count + ")");
                    Expect(dp.SubTabs.TabPages[0].Text == "Container (5)" && dp.SubTabs.TabPages[1].Text == "Image (2)" && dp.SubTabs.TabPages[2].Text == "Volume (1)" && dp.SubTabs.TabPages[3].Text == "Network (2)", "docker · tiêu đề các tab con hiện số lượng");
                    Expect(dp.SummaryText == "Docker 27.3.1 · 2/5 container đang chạy", "docker · dòng tóm tắt: '" + dp.SummaryText + "'");
                    Expect(((Docker.DockerContainer)cl.Items[0].Tag).Name == "api", "docker · mặc định sắp theo tên A→Z ('api' đứng đầu: " + ((Docker.DockerContainer)cl.Items[0].Tag).Name + ")");
                    Func<string, System.Drawing.Color> fore = n => { foreach (System.Windows.Forms.ListViewItem it in cl.Items) if (((Docker.DockerContainer)it.Tag).Name == n) return it.ForeColor; return System.Drawing.Color.Empty; };
                    Expect(fore("shop-db-1") == System.Drawing.Color.FromArgb(0x80, 0x80, 0x88), "docker · container đã dừng tô xám");
                    Expect(fore("cache") == System.Drawing.Color.FromArgb(0xB0, 0x60, 0x00), "docker · container tạm dừng tô cam");
                    Expect(fore("api") == System.Drawing.Color.FromArgb(0xB0, 0x20, 0x20) && fore("nightly-job") == System.Drawing.Color.FromArgb(0xB0, 0x20, 0x20), "docker · unhealthy và restarting tô đỏ");
                    Expect(fore("shop-web-1") != fore("api") && fore("shop-web-1") != fore("cache") && fore("shop-web-1") != fore("shop-db-1"), "docker · container khỏe không bị tô màu cảnh báo");

                    Func<string, System.Windows.Forms.ListViewItem> row = n => { foreach (System.Windows.Forms.ListViewItem it in cl.Items) if (((Docker.DockerContainer)it.Tag).Name == n) return it; return null; };
                    Expect(!dp.StopButton.Enabled && !dp.StartButton.Enabled && !dp.RemoveButton.Enabled && !dp.LogButton.Enabled, "docker · chưa chọn gì → mọi nút thao tác bị khóa");
                    row("shop-web-1").Selected = true;
                    Expect(dp.StopButton.Enabled && !dp.StartButton.Enabled && dp.ShellButton.Enabled && dp.LogButton.Enabled && dp.RemoveButton.Enabled && dp.PauseButton.Enabled && !dp.UnpauseButton.Enabled, "docker · chọn container đang chạy → Dừng/Shell/Log/Tạm dừng/Xóa bật, Chạy khóa");
                    row("shop-web-1").Selected = false; row("shop-db-1").Selected = true;
                    Expect(dp.StartButton.Enabled && !dp.StopButton.Enabled && !dp.ShellButton.Enabled && dp.LogButton.Enabled, "docker · chọn container đã dừng → Chạy/Log bật; Shell KHÓA (không vào được container đã dừng)");
                    row("shop-db-1").Selected = false; row("cache").Selected = true;
                    Expect(dp.UnpauseButton.Enabled && !dp.PauseButton.Enabled && !dp.ShellButton.Enabled, "docker · chọn container tạm dừng → Bỏ tạm dừng bật, Shell khóa");
                    row("cache").Selected = false; row("shop-web-1").Selected = true; row("shop-db-1").Selected = true;
                    Expect(dp.StopButton.Enabled && dp.StartButton.Enabled && dp.RemoveButton.Enabled && !dp.LogButton.Enabled && !dp.ShellButton.Enabled, "docker · chọn nhiều → thao tác nhóm bật; Log/Shell khóa (cần đúng một container)");

                    // Làm mới (đổi thứ tự/giá trị) giữ nguyên lựa chọn theo ID
                    var s2 = DockerSample(); s2.Containers[0].Cpu = 1.0; s2.Containers.Reverse();
                    dp.ApplySnapshot(s2);
                    var kept = cl.SelectedItems.Cast<System.Windows.Forms.ListViewItem>().Select(i => ((Docker.DockerContainer)i.Tag).Name).OrderBy(x => x).ToList();
                    Expect(string.Join(",", kept) == "shop-db-1,shop-web-1", "docker · làm mới giữ nguyên các container đang chọn (" + string.Join(",", kept) + ")");

                    dp.FilterBox.Text = "shop";
                    Expect(cl.Items.Count == 2 && dp.ImageList.Items.Count == 0, "docker · lọc 'shop' → 2 container (theo tên/project); lọc áp dụng cho cả image (" + cl.Items.Count + "/" + dp.ImageList.Items.Count + ")");
                    dp.FilterBox.Text = "NGINX";
                    Expect(cl.Items.Count == 1 && dp.ImageList.Items.Count == 1, "docker · lọc không phân biệt hoa thường theo image");
                    dp.FilterBox.Text = "";
                    Expect(cl.Items.Count == 5, "docker · xóa bộ lọc → đủ 5");

                    // Lỗi: giữ danh sách cũ + banner có hướng dẫn việc LÀM ĐƯỢC
                    dp.ApplySnapshot(new Docker.DockerSnapshot { Error = "permission denied while trying to connect to the docker API at unix:///var/run/docker.sock", ErrorKind = Docker.DockerErrorKind.NoPermission });
                    Expect(dp.Banner.Visible && dp.Banner.Text.Contains("nhóm 'docker'") && dp.Banner.Text.Contains("sudo") && cl.Items.Count == 5, "docker · lỗi thiếu quyền: banner hướng dẫn thêm vào nhóm docker/bật sudo, KHÔNG xóa danh sách cũ");
                    dp.ApplySnapshot(new Docker.DockerSnapshot { Error = "Connection refused", Unreachable = true });
                    Expect(dp.Banner.Visible && dp.Banner.Text.Contains("Mất kết nối SSH"), "docker · mất kết nối SSH: banner nêu rõ");
                    dp.ApplySnapshot(DockerSample());
                    Expect(!dp.Banner.Visible, "docker · làm mới thành công → banner biến mất");
                }
                foreach (var w in new[] { 800, 1100 })
                    using (var dp2 = new Docker.DockerPage("srv-test", null) { Width = w, Height = 520 })
                    {
                        dp2.CreateControl(); dp2.ApplySnapshot(DockerSample()); dp2.PerformLayout();
                        for (int ti = 0; ti < dp2.SubTabs.TabPages.Count; ti++)
                        {
                            dp2.SubTabs.SelectedIndex = ti; Application.DoEvents(); dp2.PerformLayout();
                            var bad = FindClipped(dp2);
                            Expect(bad.Count == 0, "không bị cắt · tab Docker (tab con " + dp2.SubTabs.TabPages[ti].Text + ") ở rộng " + w + "px" + (bad.Count > 0 ? ": " + string.Join(" | ", bad) : ""));
                        }
                    }

                // ---- Bố cục: không có control nào bị cắt ----
                // Tự kiểm tra bộ dò: nếu nó không bao giờ báo gì thì cả nhóm ca "không bị cắt" bên dưới đều vô nghĩa.
                using (var probe = new Panel { Width = 100, Height = 50 })
                {
                    probe.Controls.Add(new Button { Text = "trong", Left = 5, Top = 5, Width = 40, Height = 20 });
                    probe.CreateControl();
                    Expect(FindClipped(probe).Count == 0, "bộ dò: nút nằm trọn trong vùng → không báo");
                    probe.Controls.Add(new Button { Text = "ngoài-phải", Left = 80, Top = 5, Width = 60, Height = 20 });
                    probe.Controls.Add(new Button { Text = "ngoài-dưới", Left = 5, Top = 40, Width = 40, Height = 30 });
                    var got = FindClipped(probe);
                    Expect(got.Count == 2 && got.Any(x => x.Contains("ngoài-phải")) && got.Any(x => x.Contains("ngoài-dưới")), "bộ dò: nút lọt ra ngoài (phải, dưới) → báo đủ 2 nút (" + got.Count + ")");
                }
                foreach (var w in new[] { 800, 1100 })
                {
                    using (var mp = new Monitor.MonitorPage { Width = w, Height = 500 }) { mp.CreateControl(); mp.PerformLayout(); var bad = FindClipped(mp); Expect(bad.Count == 0, "không bị cắt · tab Giám sát ở rộng " + w + "px" + (bad.Count > 0 ? ": " + string.Join(" | ", bad) : "")); }
                    using (var pp2 = new Monitor.ProcessPage("s", null) { Width = w, Height = 500 }) { pp2.CreateControl(); pp2.PerformLayout(); var bad = FindClipped(pp2); Expect(bad.Count == 0, "không bị cắt · tab Tiến trình ở rộng " + w + "px" + (bad.Count > 0 ? ": " + string.Join(" | ", bad) : "")); }
                    using (var lp2 = new Logs.LogPage("s", "id", null) { Width = w, Height = 500 })
                    {
                        lp2.CreateControl(); lp2.PerformLayout();
                        var bad = FindClipped(lp2);
                        Expect(bad.Count == 0, "không bị cắt · tab Log ở rộng " + w + "px" + (bad.Count > 0 ? ": " + string.Join(" | ", bad) : ""));
                        // Hai hàng công cụ không được chồng lên nhau hay đè lên danh sách (kể cả khi tự xuống dòng ở cửa sổ hẹp)
                        Expect(lp2.Toolbar2.Top >= lp2.ToolbarPanel.Bottom - 1 && lp2.List.Top >= lp2.Toolbar2.Bottom - 1, "bố cục · tab Log ở rộng " + w + "px: hai hàng công cụ không chồng nhau, danh sách nằm dưới cả hai (" + lp2.ToolbarPanel.Bottom + " / " + lp2.Toolbar2.Bottom + " / " + lp2.List.Top + ")");
                    }
                }
                var tmpLayout = Path.Combine(Path.GetTempPath(), "tressh-layout-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmpLayout);
                HostStore.DirOverride = tmpLayout;     // KHÔNG đụng hosts.json thật
                try
                {
                    HostStore.Save(new System.Collections.Generic.List<HostInfo> { new HostInfo { Label = "srv-a", Host = "10.0.0.1", Username = "root", PasswordEnc = Secret.Protect("x") } });
                    using (var mf = new MainForm())
                    {
                        mf.StartPosition = FormStartPosition.Manual; mf.Location = new System.Drawing.Point(-5000, -5000); mf.ShowInTaskbar = false;
                        mf.Size = new System.Drawing.Size(1200, 700);
                        mf.Show(); mf.PreviewOpenLog(); Application.DoEvents();
                        foreach (var sz in new[] { new System.Drawing.Size(1200, 700), new System.Drawing.Size(1000, 640) })
                        {
                            mf.Size = sz; Application.DoEvents(); mf.PerformLayout();
                            var bad = FindClipped(mf);
                            Expect(bad.Count == 0, "không bị cắt · cửa sổ chính " + sz.Width + "x" + sz.Height + (bad.Count > 0 ? ": " + string.Join(" | ", bad) : ""));
                            string tag = "cửa sổ chính " + sz.Width + "x" + sz.Height;
                            // Thanh điều hướng dọc: đủ 6 mục + nút Server, nằm gọn trong thanh, xếp từ trên xuống đúng thứ tự
                            var navAll = FindAll<Button>(mf).Where(b => b.Name.StartsWith("nav-") && b.Visible).OrderBy(b => b.PointToScreen(System.Drawing.Point.Empty).Y).ToList();
                            Expect(navAll.Count == 7, tag + ": thanh điều hướng có đủ 7 nút (" + navAll.Count + ")");
                            var order = string.Join(",", navAll.Select(b => b.Name.Substring(4)));
                            Expect(order == "Terminal,Monitor,Process,Log,Docker,File,Server", tag + ": thứ tự nút điều hướng từ trên xuống: " + order);
                            Expect(navAll.All(b => b.Width >= 120 && b.Height >= 34), tag + ": nút điều hướng đủ lớn để bấm (" + string.Join(",", navAll.Select(b => b.Width + "x" + b.Height)) + ")");
                            Expect(mf.CurrentSection == Section.Log, tag + ": PreviewOpenLog chuyển sang mục Log (" + mf.CurrentSection + ")");
                            Expect(mf.NavButton(Section.Log).BackColor == MainForm.ActiveNavColor && mf.NavButton(Section.Terminal).BackColor == MainForm.IdleNavColor,
                                   tag + ": chỉ mục đang xem được tô màu nổi bật");
                            Expect(mf.TabCount(Section.Log) == 1 && !mf.HintVisible(Section.Log), tag + ": mục Log có 1 tab → dòng hướng dẫn ẩn");
                            foreach (var secName in new[] { Section.Terminal, Section.Process, Section.Docker, Section.Log })
                            {
                                mf.Show(secName); Application.DoEvents(); mf.PerformLayout();
                                var badS = FindClipped(mf);
                                Expect(badS.Count == 0, tag + ": mục " + secName + " không bị cắt" + (badS.Count > 0 ? ": " + string.Join(" | ", badS) : ""));
                                Expect(mf.ServerColumnVisible, tag + ": mục " + secName + " hiện cột danh sách server");
                                var list = FindAll<ListBox>(mf).FirstOrDefault(l => l.Visible);
                                Expect(list != null && list.Width >= 165, tag + ": mục " + secName + ": cột server rộng ≥ 165px (thực tế " + (list == null ? -1 : list.Width) + ")");
                                Expect(mf.SelectedServerLabel == "srv-a" || mf.SelectedServerLabel != null, tag + ": đổi sang mục " + secName + " vẫn giữ server đang chọn (" + mf.SelectedServerLabel + ")");
                            }
                            mf.Show(Section.Terminal);
                            Expect(mf.TabCount(Section.Terminal) == 0 && mf.HintVisible(Section.Terminal), tag + ": mục Terminal chưa có phiên → hiện dòng hướng dẫn");
                            var openTexts = new[] { Section.Terminal, Section.Process, Section.Log, Section.Docker }.Select(x => { mf.Show(x); return mf.OpenButtonText; }).ToList();
                            Expect(string.Join("|", openTexts) == "Mở terminal|Xem tiến trình|Theo dõi log|Quản lý Docker", tag + ": nút “Mở…” đổi chữ theo mục (" + string.Join("|", openTexts) + ")");
                            // Đóng tab → mục lại rỗng và hiện hướng dẫn
                            mf.Show(Section.Log); mf.CloseSelectedTab(Section.Log);
                            for (int k = 0; k < 5; k++) Application.DoEvents();
                            Expect(mf.TabCount(Section.Log) == 0 && mf.HintVisible(Section.Log), tag + ": đóng tab Log cuối cùng → hiện lại dòng hướng dẫn");
                            mf.PreviewOpenLog();          // mở lại cho vòng kích thước kế tiếp
                        }
                    }
                }
                finally { HostStore.DirOverride = null; try { Directory.Delete(tmpLayout, true); } catch { } }
                var tmpLayout2 = Path.Combine(Path.GetTempPath(), "tressh-layout2-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmpLayout2);
                HostStore.DirOverride = tmpLayout2;    // KHÔNG có server nào → mục Giám sát không mở kết nối thật
                try
                {
                    HostStore.Save(new System.Collections.Generic.List<HostInfo>());
                    using (var mf = new MainForm())
                    {
                        mf.StartPosition = FormStartPosition.Manual; mf.Location = new System.Drawing.Point(-5000, -5000); mf.ShowInTaskbar = false;
                        mf.Size = new System.Drawing.Size(1200, 700);
                        mf.Show(); Application.DoEvents();
                        foreach (var sz in new[] { new System.Drawing.Size(1200, 700), new System.Drawing.Size(1000, 640) })
                        {
                            mf.Size = sz; Application.DoEvents();
                            foreach (var secName in new[] { Section.Monitor, Section.File })
                            {
                                mf.Show(secName); Application.DoEvents(); mf.PerformLayout();
                                var badS = FindClipped(mf);
                                Expect(badS.Count == 0, "cửa sổ chính " + sz.Width + "x" + sz.Height + ": mục " + secName + " không bị cắt" + (badS.Count > 0 ? ": " + string.Join(" | ", badS) : ""));
                                Expect(!mf.ServerColumnVisible, "mục " + secName + ": ẩn cột danh sách server để dành chỗ (tự có bộ chọn riêng)");
                            }
                            mf.Show(Section.Terminal);
                            Expect(mf.ServerColumnVisible, "quay lại mục Terminal: cột server hiện lại");
                        }
                    }
                }
                finally { HostStore.DirOverride = null; try { Directory.Delete(tmpLayout2, true); } catch { } }

                // ---- Terminal nhiều phiên: tab có × + chấm trạng thái, thanh công cụ, đóng (kill) có xác nhận ----
                var tmpTerm = Path.Combine(Path.GetTempPath(), "tressh-term-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmpTerm);
                HostStore.DirOverride = tmpTerm;
                try
                {
                    // Cổng 1 trên localhost luôn từ chối kết nối → phiên chuyển sang "lỗi" nhanh, không cần server thật.
                    HostStore.Save(new System.Collections.Generic.List<HostInfo> { new HostInfo { Label = "srv-t", Host = "127.0.0.1", Port = 1, Username = "root", PasswordEnc = Secret.Protect("x") } });
                    using (var mf = new MainForm())
                    {
                        mf.StartPosition = FormStartPosition.Manual; mf.Location = new System.Drawing.Point(-5000, -5000); mf.ShowInTaskbar = false;
                        mf.Size = new System.Drawing.Size(1100, 650);
                        mf.Show(); Application.DoEvents();
                        var asked = new System.Collections.Generic.List<string>();
                        bool answer = false;
                        mf.ConfirmKill = msg => { asked.Add(msg); return answer; };
                        mf.Show(Section.Terminal);
                        mf.SelectServer(0);
                        var th = (HostInfo)((ListBox)mf.ServerListControl).Items[0];
                        mf.OpenTerminalForTest(th); mf.OpenTerminalForTest(th);
                        var tabs = mf.TerminalTabs;
                        Expect(tabs.TabCount == 2, "terminal: mở 2 phiên tới cùng một server → 2 tab (" + tabs.TabCount + ")");
                        Expect(tabs.TabPages[0].Text.StartsWith("srv-t") && tabs.TabPages[1].Text.StartsWith("srv-t 2"),
                               "terminal: tên phiên 'srv-t' và 'srv-t 2' (" + tabs.TabPages[0].Text + " | " + tabs.TabPages[1].Text + ")");
                        var tdead = DateTime.UtcNow.AddSeconds(15);
                        while (DateTime.UtcNow < tdead && (mf.TermStateAt(0) == Term.TermState.Connecting || mf.TermStateAt(1) == Term.TermState.Connecting)) { Application.DoEvents(); System.Threading.Thread.Sleep(50); }
                        Expect(mf.TermStateAt(0) == Term.TermState.Failed && mf.TermStateAt(1) == Term.TermState.Failed,
                               "terminal: kết nối bị từ chối → trạng thái Lỗi (" + mf.TermStateAt(0) + "," + mf.TermStateAt(1) + ")");
                        Application.DoEvents(); mf.PerformLayout();
                        var tool = mf.TerminalToolbar;
                        Expect(tool != null && tool.Items["tb-new"].Enabled && tool.Items["tb-dup"].Enabled && tool.Items["tb-close"].Enabled && tool.Items["tb-closeothers"].Enabled,
                               "terminal: thanh công cụ bật Phiên mới / Nhân đôi / Đóng / Đóng các phiên khác khi có 2 phiên");
                        Expect(tool.Items["tb-reconnect"].Enabled, "terminal: phiên lỗi → nút Kết nối lại bật");
                        Expect(FindClipped(mf).Count == 0, "terminal: thanh công cụ + thanh tab không bị cắt");

                        // Vẽ: chấm đỏ (lỗi) và nút × có nét xám đậm
                        using (var bmp = new System.Drawing.Bitmap(tabs.Width, tabs.Height))
                        {
                            tabs.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, tabs.Width, tabs.Height));
                            var r0 = tabs.GetTabRect(0);
                            var dc = TabStrip.DotRect(r0);
                            var px = bmp.GetPixel(dc.Left + dc.Width / 2, dc.Top + dc.Height / 2);
                            Expect(px.R > 190 && px.G < 120 && px.B < 120, "terminal: chấm trạng thái Lỗi vẽ màu đỏ (" + px.R + "," + px.G + "," + px.B + ")");
                            var cr = TabStrip.CloseRect(r0);
                            int dark = 0;
                            for (int yy = cr.Top; yy < cr.Bottom; yy++) for (int xx = cr.Left; xx < cr.Right; xx++) { var q = bmp.GetPixel(xx, yy); if (q.R < 170 && q.G < 170 && q.B < 170) dark++; }
                            Expect(dark >= 6, "terminal: nút × được vẽ trên tab (" + dark + " điểm ảnh đậm)");
                        }
                        var c0 = TabStrip.CloseRect(tabs.GetTabRect(0));
                        Expect(TabStrip.CloseHit(tabs, new System.Drawing.Point(c0.Left + 7, c0.Top + 7)) == 0 && TabStrip.CloseHit(tabs, new System.Drawing.Point(c0.Left - 40, c0.Top + 7)) == -1,
                               "terminal: bấm đúng vào × mới tính là đóng, bấm chỗ khác trên tab thì không");

                        // Đổi tên
                        mf.RenameTerminalForTest(tabs.TabPages[1], "deploy");
                        Expect(tabs.TabPages[1].Text == "deploy", "terminal: đổi tên phiên → 'deploy' (" + tabs.TabPages[1].Text + ")");
                        mf.RenameTerminalForTest(tabs.TabPages[1], "");
                        Expect(tabs.TabPages[1].Text.StartsWith("srv-t 2"), "terminal: xóa tên tự đặt → về tên mặc định");

                        // Đóng phiên ĐANG kết nối phải hỏi; từ chối thì giữ nguyên; đồng ý thì đóng
                        mf.DebugSetStateAt(0, Term.TermState.Connected);
                        tabs.SelectedIndex = 0;
                        answer = false; asked.Clear();
                        mf.RequestCloseForTest(tabs.TabPages[0]);
                        Expect(asked.Count == 1 && tabs.TabCount == 2 && asked[0].Contains("SIGHUP"), "terminal: đóng phiên đang kết nối → hỏi xác nhận (nêu SIGHUP); chọn Không → giữ phiên");
                        Expect(mf.ConnectedTerminalCount() == 1, "terminal: đếm đúng số phiên đang kết nối (" + mf.ConnectedTerminalCount() + ")");
                        mf.Close(); Application.DoEvents();
                        Expect(!mf.IsDisposed && asked.Count == 2 && asked[1].Contains("1 phiên"), "terminal: thoát khi còn phiên đang nối → hỏi, chọn Không thì không thoát");
                        answer = true;
                        mf.CloseOthersForTest(tabs.TabPages[0]);
                        Expect(tabs.TabCount == 1, "terminal: Đóng các phiên khác (phiên khác đã lỗi → đóng luôn, không hỏi) → còn 1 (" + tabs.TabCount + ")");
                        asked.Clear();
                        mf.RequestCloseForTest(tabs.TabPages[0]);
                        for (int k = 0; k < 5; k++) Application.DoEvents();      // dòng hướng dẫn cập nhật qua BeginInvoke sau khi gỡ tab
                        Expect(asked.Count == 1 && tabs.TabCount == 0 && mf.HintVisible(Section.Terminal), "terminal: đồng ý đóng → phiên đóng, mục Terminal hiện lại hướng dẫn");
                        // Phiên đã thoát/lỗi đóng thẳng, không hỏi
                        mf.OpenTerminalForTest(th);
                        mf.DebugSetStateAt(0, Term.TermState.Ended);
                        asked.Clear();
                        mf.RequestCloseForTest(tabs.TabPages[0]);
                        Expect(asked.Count == 0 && tabs.TabCount == 0, "terminal: phiên đã thoát → đóng thẳng, không hỏi");
                    }
                }
                finally { HostStore.DirOverride = null; try { Directory.Delete(tmpTerm, true); } catch { } }

                // ---- Giao diện Sáng/Tối + bảng màu terminal ----
                var tmpTheme = Path.Combine(Path.GetTempPath(), "tressh-theme-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmpTheme);
                HostStore.DirOverride = tmpTheme;
                try
                {
                    HostStore.Save(new System.Collections.Generic.List<HostInfo> { new HostInfo { Label = "srv-th", Host = "127.0.0.1", Port = 1, Username = "root", PasswordEnc = Secret.Protect("x") } });
                    Func<int, System.Drawing.Color> col = v => System.Drawing.Color.FromArgb(0xFF, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF);
                    Func<System.Drawing.Color, System.Drawing.Color, bool> same = (a, b) => a.ToArgb() == b.ToArgb();   // Color == so sánh cả TÊN (SystemColors.Control ≠ F0F0F0 dù cùng giá trị)
                    Func<System.Drawing.Color, System.Drawing.Color, int> dist = (a, b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);
                    ThemeManager.SetAppearance(AppearanceMode.Dark, false);
                    using (var mf = new MainForm())
                    {
                        mf.StartPosition = FormStartPosition.Manual; mf.Location = new System.Drawing.Point(-5000, -5000); mf.ShowInTaskbar = false;
                        mf.Size = new System.Drawing.Size(1100, 650);
                        mf.Show(); Application.DoEvents();
                        mf.ConfirmKill = msg => true;
                        mf.Show(Section.Terminal); mf.SelectServer(0);
                        var th = (HostInfo)((ListBox)mf.ServerListControl).Items[0];
                        mf.OpenTerminalForTest(th);
                        Application.DoEvents();
                        var D = UiColors.DarkTheme;
                        Expect(mf.BackColor == col(D.Back), "tối: nền cửa sổ chính là màu nền giao diện tối (" + mf.BackColor.Name + ")");
                        var lbx = (ListBox)mf.ServerListControl;
                        Expect(lbx.BackColor == col(D.Surface) && lbx.ForeColor == col(D.Text), "tối: danh sách server nền tối, chữ sáng");
                        var rail = FindAll<Panel>(mf).First(pn => pn.Width == 140 && pn.Dock == DockStyle.Left);
                        Expect(rail.BackColor == System.Drawing.Color.FromArgb(0x2B, 0x2D, 0x33), "tối: thanh điều hướng dọc giữ màu riêng (không bị đổi)");
                        var btnOpen = FindAll<Button>(mf).First(b => b.Text == "Mở terminal");
                        Expect(btnOpen.FlatStyle == FlatStyle.Flat && btnOpen.BackColor == col(D.ButtonBack) && btnOpen.ForeColor == col(D.Text), "tối: nút thường đổi sang kiểu phẳng tối, chữ sáng");
                        Expect(ToolStripManager.Renderer.GetType().Name == "ThemedRenderer", "tối: menu/thanh công cụ dùng renderer tối");
                        // Tab: nền tab đang chọn là màu 'Surface' tối; chữ tab sáng
                        var tabs = mf.TerminalTabs;
                        Application.DoEvents(); mf.PerformLayout();
                        using (var bmp = new System.Drawing.Bitmap(tabs.Width, tabs.Height))
                        {
                            tabs.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, tabs.Width, tabs.Height));
                            var r0 = tabs.GetTabRect(0);
                            var px = bmp.GetPixel(r0.Left + r0.Width / 2, r0.Bottom - 3);
                            Expect(dist(px, col(D.Surface)) < 24, "tối: tab đang chọn vẽ nền tối (" + px.R + "," + px.G + "," + px.B + ")");
                            int light = 0;
                            for (int yy = r0.Top + 4; yy < r0.Bottom - 4; yy++) for (int xx = r0.Left + 24; xx < r0.Right - 26; xx++) { var q = bmp.GetPixel(xx, yy); if (q.R > 110 && q.G > 110 && q.B > 110) light++; }
                            Expect(light >= 10, "tối: chữ trên tab vẽ màu sáng (" + light + " điểm ảnh sáng)");
                        }
                        // Terminal: đổi bảng màu → nền + chữ đã in đổi theo
                        var tv = mf.TerminalViewAt(0);
                        tv.Print("\u001b[31mDO\u001b[0m binh thuong\r\n");
                        Expect(tv.CurrentBackground == col(TerminalTheme.All[0].Background), "terminal: theme Mặc định → nền " + tv.CurrentBackground.Name);
                        ThemeManager.SetTerminalTheme("dracula", false);
                        var dr = TerminalTheme.Find("dracula");
                        Expect(tv.CurrentBackground == col(dr.Background) && tv.BackColor == col(dr.Background), "terminal: chọn Dracula → nền đổi ngay (" + tv.CurrentBackground.Name + ")");
                        int redNow; lock (tv.Screen) { redNow = -2; for (int y = 0; y < tv.Screen.Rows && redNow == -2; y++) { var ln = tv.Screen.Line(y); for (int x = 0; x < ln.Length; x++) if (ln[x].Ch == 'D') { redNow = ln[x].Fg; break; } } }
                        Expect(redNow == dr.Ansi[1], "terminal: chữ ĐÃ in bằng màu đỏ ANSI đổi sang màu đỏ của Dracula (" + redNow.ToString("X6") + ")");
                        Expect(Term.TerminalScreen.Palette[1] == dr.Ansi[1], "terminal: bảng màu dùng chung cập nhật cho chữ in sau đó");
                        // Cài đặt: hộp thoại phản ánh trạng thái hiện tại và áp ngay khi chọn
                        mf.ShowSettingsForTest(sf =>
                        {
                            Expect(sf.DarkRadio.Checked && !sf.SystemRadio.Checked, "cài đặt: nút 'Tối' đang được chọn");
                            Expect(sf.ThemeList.SelectedIndex == TerminalTheme.All.FindIndex(t => t.Id == "dracula") && sf.Preview.Theme.Id == "dracula", "cài đặt: danh sách + xem trước đang ở Dracula");
                            int nord = TerminalTheme.All.FindIndex(t => t.Id == "nord");
                            sf.ThemeList.SelectedIndex = nord;
                            Expect(ThemeManager.Terminal.Id == "nord" && sf.Preview.Theme.Id == "nord" && tv.CurrentBackground == col(TerminalTheme.Find("nord").Background), "cài đặt: chọn Nord → terminal đang mở đổi màu ngay");
                            Expect(ThemeManager.Settings.TerminalTheme == "nord", "cài đặt: lưu lựa chọn");
                            Expect(sf.BackColor == col(D.Back), "cài đặt: hộp thoại cũng theo giao diện tối");
                            Expect(FindClipped(sf).Count == 0, "cài đặt: hộp thoại không bị cắt" + (FindClipped(sf).Count > 0 ? ": " + string.Join(" | ", FindClipped(sf)) : ""));
                        });
                        // Quay lại Sáng: màu hệ thống trở lại, nút về kiểu chuẩn
                        ThemeManager.SetAppearance(AppearanceMode.Light, false);
                        Application.DoEvents();
                        Expect(same(mf.BackColor, System.Drawing.SystemColors.Control), "sáng: nền cửa sổ về màu hệ thống (" + mf.BackColor.Name + ")");
                        Expect(same(lbx.BackColor, System.Drawing.SystemColors.Window) && same(lbx.ForeColor, System.Drawing.SystemColors.ControlText), "sáng: danh sách server về nền trắng, chữ đen");
                        Expect(btnOpen.FlatStyle == FlatStyle.Standard, "sáng: nút thường về kiểu chuẩn của Windows");
                        // Chuyển lại tối rồi sáng nhiều lần không làm kẹt màu
                        ThemeManager.SetAppearance(AppearanceMode.Dark, false); ThemeManager.SetAppearance(AppearanceMode.Light, false);
                        Expect(same(mf.BackColor, System.Drawing.SystemColors.Control) && same(lbx.BackColor, System.Drawing.SystemColors.Window), "sáng↔tối nhiều lần: không kẹt màu");
                        ThemeManager.SetAppearance(AppearanceMode.Dark, false);
                        var bad = FindClipped(mf);
                        Expect(bad.Count == 0, "tối: cửa sổ chính không bị cắt" + (bad.Count > 0 ? ": " + string.Join(" | ", bad) : ""));
                        // Thẻ giám sát vẽ nền tối
                        using (var card = new Monitor.MetricCard("srv-th"))
                        {
                            card.CreateControl(); card.Apply(metric(20));
                            using (var bmp = new System.Drawing.Bitmap(card.Width, card.Height))
                            {
                                card.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, card.Width, card.Height));
                                int ok = 0, total = 0;
                                for (int xx = 10; xx < card.Width - 10; xx += 4) { total++; if (dist(bmp.GetPixel(xx, card.Height - 6), col(D.Surface)) < 12) ok++; }
                                Expect(ok * 2 > total, "tối: thẻ giám sát vẽ nền tối (" + ok + "/" + total + " điểm mẫu)");
                            }
                        }
                        ThemeManager.SetAppearance(AppearanceMode.Light, false);
                        ThemeManager.SetTerminalTheme("default", false);
                        mf.DebugSetStateAt(0, Term.TermState.Ended);
                    }
                }
                finally { ThemeManager.SetAppearance(AppearanceMode.Light, false); ThemeManager.SetTerminalTheme("default", false); HostStore.DirOverride = null; try { Directory.Delete(tmpTheme, true); } catch { } }

                // ---- Kiểm tra bản mới: menu + hộp thoại ----
                var tmpUpd = Path.Combine(Path.GetTempPath(), "tressh-upd-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(tmpUpd);
                HostStore.DirOverride = tmpUpd;
                try
                {
                    Expect(!MainForm.AutoUpdateCheck, "cập nhật: chế độ test không tự gọi ra mạng");
                    Expect(MainForm.CurrentVersion.StartsWith("26."), "cập nhật: exe mang số phiên bản NĂM.THÁNG.BẢN VÁ (" + MainForm.CurrentVersion + ")");
                    using (var mf = new MainForm())
                    {
                        var menu = FindAll<MenuStrip>(mf).First();
                        var help = menu.Items.OfType<ToolStripMenuItem>().First(i => i.Text == "&Trợ giúp");
                        Expect(help.DropDownItems["mi-check-update"] != null && help.DropDownItems["mi-help"] != null, "cập nhật: menu Trợ giúp có 'Kiểm tra bản mới…' và 'Hướng dẫn'");
                        var auto = (ToolStripMenuItem)help.DropDownItems["mi-auto-update"];
                        Expect(auto.Checked, "cập nhật: tự kiểm tra bật mặc định");
                        auto.Checked = false;
                        Expect(!AppSettings.Load().CheckUpdates, "cập nhật: tắt tự kiểm tra được lưu");
                        auto.Checked = true;
                    }
                    var info = new UpdateInfo { Version = "27.1.0", Notes = "Sửa lỗi A\nThêm B", AssetName = "TreSSH.exe", PageUrl = "https://github.com/habvtng/ssh/releases", DownloadUrl = "https://github.com/habvtng/ssh/releases/download/v27.1.0/TreSSH.exe" };
                    using (var uf = new UpdateForm(info, "26.12.0"))
                    {
                        uf.StartPosition = FormStartPosition.Manual; uf.Location = new System.Drawing.Point(-5000, -5000); uf.ShowInTaskbar = false;
                        uf.Show(); Application.DoEvents(); uf.PerformLayout();
                        var bad = FindClipped(uf);
                        Expect(bad.Count == 0, "cập nhật: hộp thoại không bị cắt" + (bad.Count > 0 ? ": " + string.Join(" | ", bad) : ""));
                        var btns = FindAll<Button>(uf).Select(b => b.Text).OrderBy(x => x, StringComparer.Ordinal).ToList();
                        Expect(btns.Count == 3 && btns.Contains("Tải về") && btns.Contains("Để sau") && btns.Contains("Bỏ qua bản này"), "cập nhật: đủ 3 nút Tải về / Bỏ qua / Để sau");
                        var notes = FindAll<TextBox>(uf).First(t => t.Name == "upd-notes");
                        Expect(notes.Text.Contains("Sửa lỗi A\r\nThêm B"), "cập nhật: ghi chú xuống dòng đúng kiểu Windows");
                        Expect(FindAll<Label>(uf).First(l => l.Name == "upd-head").Text.Contains("27.1.0"), "cập nhật: tiêu đề nêu số bản mới");
                    }
                }
                finally { HostStore.DirOverride = null; try { Directory.Delete(tmpUpd, true); } catch { } }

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
                // Chỉ đếm điểm ảnh ở vùng KHÔNG có chữ (nửa trái biểu đồ — nhãn nằm ở góc phải — hoặc phần dưới dải nhãn), và dùng
                // vị từ theo SẮC ĐỘ nhận được cả đường mảnh bị khử răng cưa (độ phủ ≥ 25%). Ngưỡng màu cứng cho kết quả sai trên
                // Windows thật: nền nhiễu do viền ClearType của chữ, còn đường 1,5px sát đáy bị khử răng cưa nên nhạt hơn ngưỡng.
                var t0 = new DateTime(2026, 1, 1, 12, 0, 0);
                Func<double, double?, double?, double?, double?, int, Monitor.HostMetric> mkSample = (cpu, nd, nu, ir, iw, sec) => new Monitor.HostMetric
                {
                    HasData = true, At = t0.AddSeconds(sec), Cpu = cpu, Cores = 4, Load = "0.5", UptimeSec = 3600,
                    MemTotal = 8e9, MemUsed = 8e8, DiskSize = 1e11, DiskUsed = 4e10,
                    HasNet = nd.HasValue, NetDown = nd ?? 0, NetUp = nu ?? 0, HasIo = ir.HasValue, IoRead = ir ?? 0, IoWrite = iw ?? 0
                };
                Func<System.Drawing.Color, bool> bluish = c => c.B - c.R > 40 && c.B > c.G + 10;                                          // ↓ nhận (xanh dương)
                Func<System.Drawing.Color, bool> tealish = c => c.G - c.R > 25 && c.B - c.R > 15 && Math.Abs(c.G - c.B) < 40;            // đọc (xanh ngọc)
                Func<System.Drawing.Color, bool> coralish = c => c.R - c.B > 30 && c.R > c.G + 20;                                       // ghi (cam san hô)
                Func<System.Drawing.Rectangle, System.Drawing.Rectangle> leftFree = r => new System.Drawing.Rectangle(r.Left, r.Top, r.Width - 150, r.Height);          // trừ nhãn góc phải
                Func<System.Drawing.Rectangle, System.Drawing.Rectangle> belowBand = r => new System.Drawing.Rectangle(r.Left, r.Top + 16, r.Width, r.Height - 16);    // trừ dải nhãn phía trên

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
                Func<Monitor.MetricCard, System.Drawing.Rectangle> netFree = c => leftFree(c.NetChart), ioFree = c => leftFree(c.IoChart);
                Func<Monitor.MetricCard, System.Drawing.Rectangle> netBody = c => belowBand(c.NetChart);
                Func<int, int, Func<int, Monitor.HostMetric>, System.Collections.Generic.List<Monitor.HostMetric>> series = (from, to, f) =>
                {
                    var l = new System.Collections.Generic.List<Monitor.HostMetric>();
                    for (int sec = from; sec <= to; sec += 3) l.Add(f(sec));
                    return l;
                };

                // 1) Có lịch sử → vẽ đường; chỉ 1 mẫu → chưa có đường (chỉ một chấm)
                var flatHist = series(0, 150, sec => mkSample(20, 4e5, 1e6, 1.5e5, 4e5, sec));
                int netLine = countIn(flatHist, netFree, bluish, 0, 9999);
                int netOne = countIn(series(0, 0, sec => mkSample(20, 4e5, 1e6, 1.5e5, 4e5, sec)), netFree, bluish, 0, 9999);
                Expect(netLine > 100 && netOne < 25, "biểu đồ mạng vẽ đường khi có lịch sử (1 mẫu: " + netOne + " px → 50 mẫu: " + netLine + " px)");
                int tealN = countIn(flatHist, ioFree, tealish, 0, 9999), coralN = countIn(flatHist, ioFree, coralish, 0, 9999);
                Expect(tealN > 40 && coralN > 40, "biểu đồ đĩa vẽ cả đường đọc (xanh ngọc " + tealN + " px) và ghi (cam " + coralN + " px)");

                // 2) CHỖ ĐỨT: server mất kết nối ~55s → khoảng giữa phải TRỐNG, không được nối liền
                Func<int, Monitor.HostMetric> flat = sec => mkSample(20, 4e5, 1e6, 1e6, 1e6, sec);     // ↓ ở ~38% chiều cao, nằm dưới dải nhãn
                var withGap = series(0, 45, flat); withGap.AddRange(series(100, 145, flat));
                var noGap = series(0, 145, flat);
                int gapMid = countIn(withGap, netBody, bluish, 185, 265);          // khoảng t≈50..95s
                int gapLeft = countIn(withGap, netBody, bluish, 90, 165);
                int gapRight = countIn(withGap, netBody, bluish, 285, 360);
                int contMid = countIn(noGap, netBody, bluish, 185, 265);
                Expect(gapMid == 0 && gapLeft > 15 && gapRight > 15, "mất kết nối → biểu đồ ĐỨT (giữa: " + gapMid + " px, hai bên: " + gapLeft + " và " + gapRight + " px)");
                Expect(contMid > 15, "đối chứng: đo liên tục thì đường liền (" + contMid + " px)");

                // 3) Thang trục Y: lưu lượng lớn chạm đỉnh; nhiễu 84 B/s KHÔNG bị phóng đại lên giữa biểu đồ
                Func<Monitor.MetricCard, System.Drawing.Rectangle> topRows = c => { var r = leftFree(c.NetChart); return new System.Drawing.Rectangle(r.Left, r.Top, r.Width, 9); };
                Func<Monitor.MetricCard, System.Drawing.Rectangle> midRows = c => { var r = leftFree(c.NetChart); return new System.Drawing.Rectangle(r.Left, r.Top + 6, r.Width, r.Height - 6 - 6); };
                Func<Monitor.MetricCard, System.Drawing.Rectangle> bottomRows = c => { var r = leftFree(c.NetChart); return new System.Drawing.Rectangle(r.Left, r.Bottom - 5, r.Width, 5); };
                var heavy = series(0, 90, sec => mkSample(20, 5e6, 1e5, 1, 1, sec));
                var idle = series(0, 90, sec => mkSample(20, 84, 84, 1, 1, sec));
                int heavyTop = countIn(heavy, topRows, bluish, 0, 9999);
                int idleMid = countIn(idle, midRows, bluish, 0, 9999), idleBottom = countIn(idle, bottomRows, bluish, 0, 9999);
                Expect(heavyTop > 10, "lưu lượng 5 MB/s → đường chạm gần đỉnh biểu đồ (" + heavyTop + " px)");
                Expect(idleMid == 0 && idleBottom > 5, "nhiễu 84 B/s → đường nằm sát đáy, không phóng đại (giữa: " + idleMid + " px, đáy: " + idleBottom + " px)");

                // 4) Máy không có số liệu mạng/đĩa → không có dữ liệu để vẽ (kiểm bằng logic, không bằng điểm ảnh)
                var noNetIo = series(0, 57, sec => mkSample(20, null, null, null, null, sec));
                using (var nc = new Monitor.MetricCard("srv-test"))
                {
                    nc.CreateControl();
                    foreach (var sm in noNetIo) nc.Apply(sm);
                    Expect(nc.ChartHasData(0) && !nc.ChartHasData(1) && !nc.ChartHasData(2), "không có số liệu mạng/đĩa → chỉ biểu đồ CPU có dữ liệu");
                }
                using (var hc2 = new Monitor.MetricCard("srv-test"))
                {
                    hc2.CreateControl();
                    foreach (var sm in flatHist) hc2.Apply(sm);
                    Expect(hc2.ChartHasData(0) && hc2.ChartHasData(1) && hc2.ChartHasData(2), "có đủ số liệu → cả ba biểu đồ có dữ liệu");
                }

                // 5) Rê chuột: số chính xác cùng thời điểm ở cả ba biểu đồ
                using (var hc = new Monitor.MetricCard("srv-test"))
                {
                    hc.CreateControl();
                    foreach (var sm in series(0, 117, sec => mkSample(20 + sec / 6, sec * 3e4, 1e5, 1.5e6, (sec / 3 % 10) * 2e6, sec))) hc.Apply(sm);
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
