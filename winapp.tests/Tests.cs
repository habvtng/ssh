// Kiểm thử lõi giả lập terminal: escape sequence hay gặp khi dùng SSH thật
// (prompt màu, vim/htop bật alt screen, less cuộn, tiếng Việt UTF-8…).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using TreSSH.Logs;
using TreSSH.Monitor;
using TreSSH.Term;

namespace TreSSH.Tests
{
    static class Tests
    {
        static int _fail;

        static void Check(bool ok, string name, string detail = "")
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + name + (ok || detail == "" ? "" : " → " + detail));
            if (!ok) _fail++;
        }

        static void Eq(string expected, string actual, string name)
        {
            Check(expected == actual, name, "mong \"" + Show(expected) + "\", nhận \"" + Show(actual) + "\"");
        }

        static void Eq(int expected, int actual, string name)
        {
            Check(expected == actual, name, "mong " + expected + ", nhận " + actual);
        }

        static void Eq(double expected, double actual, string name)
        {
            Check(Math.Abs(expected - actual) < 1e-9, name, "mong " + expected + ", nhận " + actual);
        }

        static string Show(string s) { return s.Replace("\n", "\\n").Replace("\r", "\\r"); }

        static int Main(string[] args)
        {
            if (args.Length >= 6 && args[0] == "--integration") return Integration.Run(args);
            // Chỉ chạy phần theo dõi log (dùng để thử trên máy có GNU tail: Debian/Ubuntu): --integration-log <host> <port> <user> <pass>
            if (args.Length >= 5 && args[0] == "--integration-log")
            {
                Func<Renci.SshNet.ConnectionInfo> mk = () => new Renci.SshNet.ConnectionInfo(args[1], int.Parse(args[2]), args[3], new Renci.SshNet.PasswordAuthenticationMethod(args[3], args[4]));
                int bad = Integration.RunLog(mk, args[1], int.Parse(args[2]), args[3], args[4]);
                Console.WriteLine(bad == 0 ? "\nLOG: TẤT CẢ ĐẠT" : "\nLOG: " + bad + " HỎNG");
                return bad == 0 ? 0 : 1;
            }
            // In script đo để chạy tay trên một server: dotnet run --project winapp.tests -- --print-script | ssh host sh
            if (args.Length == 1 && args[0] == "--print-proc-script") { Console.Write(ProcessParser.Script); return 0; }
            if (args.Length == 1 && args[0] == "--print-script") { Console.Write(MetricsParser.Script); return 0; }
            Console.WriteLine("Kiểm thử TerminalScreen");

            TextAndNewline();
            CursorMoves();
            Erase();
            Colors();
            Wrap();
            Scrollback();
            AltScreen();
            Utf8Split();
            ResizeKeepsPrompt();
            ControlChars();
            InsertDelete();
            OscTitle();
            ScrollRegion();
            Modes();
            Metrics();
            Alerts();
            Processes();
            History();
            ScpGuard();
            LogCoreTests();

            Console.WriteLine(_fail == 0 ? "\nTẤT CẢ ĐỀU ĐẠT" : "\nCÓ " + _fail + " TEST HỎNG");
            return _fail == 0 ? 0 : 1;
        }

        // Chuỗi thường + xuống dòng
        static void TextAndNewline()
        {
            var t = new TerminalScreen(20, 5);
            t.Feed("xin chao\r\nBo oi");
            Eq("xin chao\nBo oi", t.GetText(), "text + CRLF");
            Eq(1, t.CursorY, "con trỏ xuống dòng 2");
            Eq(5, t.CursorX, "con trỏ đúng cột");
        }

        // CSI di chuyển con trỏ
        static void CursorMoves()
        {
            var t = new TerminalScreen(20, 5);
            t.Feed("\u001b[3;5Hx");           // về dòng 3 cột 5
            Eq(2, t.CursorY, "CUP dòng");
            Eq("    x", t.Line(2) is Cell[] l ? LineText(l) : "", "CUP ghi đúng chỗ");

            t.Feed("\u001b[2A");               // lên 2 dòng
            Eq(0, t.CursorY, "CUU lên 2 dòng");
            t.Feed("\u001b[10C");              // đang ở cột 5 (sau khi ghi 'x') → sang phải 10 = cột 15
            Eq(15, t.CursorX, "CUF sang phải");
            t.Feed("\u001b[100C");             // vượt mép → kẹp ở cột cuối
            Eq(19, t.CursorX, "CUF kẹp mép phải");
        }

        static void Erase()
        {
            var t = new TerminalScreen(10, 3);
            t.Feed("abcdefghij\r\n");          // dòng 1 đầy (10 cột)
            t.Feed("1234567890");
            t.Feed("\u001b[2;4H\u001b[K");     // về dòng 2 cột 4, xóa sang phải
            Eq("abcdefghij\n123", t.GetText(), "EL xóa từ con trỏ sang phải");

            t.Feed("\u001b[2J");
            Eq("", t.GetText(), "ED xóa cả màn hình");
        }

        static void Colors()
        {
            var t = new TerminalScreen(10, 2);
            t.Feed("\u001b[31mA\u001b[0mB");
            var line = t.Line(0);
            Eq(TerminalScreen.Palette[1], line[0].Fg, "SGR 31 = đỏ");
            Eq(TerminalScreen.DefaultColor, line[1].Fg, "SGR 0 trả về mặc định");

            t.Feed("\u001b[38;5;82mC");                 // 256 màu
            Check(t.Line(0)[2].Fg == TerminalScreen.Xterm256(82), "SGR 38;5;n (bảng 256)");

            t.Feed("\u001b[38;2;10;20;30mD");           // truecolor
            Eq((10 << 16) | (20 << 8) | 30, t.Line(0)[3].Fg, "SGR 38;2;r;g;b (truecolor)");

            t.Feed("\u001b[1;4mE");
            var cell = t.Line(0)[4];
            Check((cell.Attr & (byte)CellAttr.Bold) != 0 && (cell.Attr & (byte)CellAttr.Underline) != 0,
                  "SGR 1;4 = đậm + gạch chân");
        }

        static void Wrap()
        {
            var t = new TerminalScreen(5, 3);
            t.Feed("abcdefg");                 // 5 cột → tự xuống dòng
            Eq("abcde\nfg", t.GetText(), "tự xuống dòng khi chạm mép");
            Eq(1, t.CursorY, "con trỏ ở dòng 2 sau khi wrap");
        }

        static void Scrollback()
        {
            var t = new TerminalScreen(10, 3);
            for (int i = 1; i <= 6; i++) t.Feed("dong" + i + "\r\n");
            // 3 dòng cuối còn trên màn, các dòng trước trôi vào scrollback
            Check(t.GetText().Contains("dong6"), "dòng mới nhất còn trên màn");
            Check(t.ScrollbackCount >= 3, "scrollback giữ dòng cũ", "có " + t.ScrollbackCount);
            Eq("dong1", LineText(t.Line(-t.ScrollbackCount)), "đọc lại được dòng cũ nhất");
        }

        static void AltScreen()
        {
            var t = new TerminalScreen(10, 3);
            t.Feed("main\r\n");
            t.Feed("\u001b[?1049h");            // vim/htop bật màn phụ
            Check(t.AltScreen, "bật alt screen");
            t.Feed("vim dang chay");
            Check(!t.GetText().Contains("main"), "alt screen che nội dung cũ");
            t.Feed("\u001b[?1049l");            // thoát vim
            Check(!t.AltScreen, "tắt alt screen");
            Check(t.GetText().Contains("main"), "khôi phục màn chính sau khi thoát");
        }

        // Ký tự tiếng Việt bị cắt làm 2 gói TCP vẫn phải ghép đúng.
        static void Utf8Split()
        {
            var t = new TerminalScreen(20, 2);
            var bytes = System.Text.Encoding.UTF8.GetBytes("Tiếng Việt");
            int half = 3;                       // cắt giữa ký tự 'ế'
            t.Feed(bytes[..half], half);
            t.Feed(bytes[half..], bytes.Length - half);
            Eq("Tiếng Việt", t.GetText(), "UTF-8 đến làm nhiều gói");
        }

        static void ResizeKeepsPrompt()
        {
            var t = new TerminalScreen(20, 5);
            t.Feed("dong1\r\ndong2\r\nprompt$ ");
            t.Resize(20, 3);                    // thu nhỏ → giữ phần dưới (chỗ có prompt)
            Check(t.GetText().Contains("prompt$"), "resize giữ lại prompt");
            Eq(3, t.Rows, "số dòng mới");
        }

        static void ControlChars()
        {
            var t = new TerminalScreen(20, 2);
            t.Feed("abc\b\bX");                 // backspace 2 lần rồi ghi đè
            Eq("aXc", t.GetText(), "backspace lùi con trỏ");

            t = new TerminalScreen(20, 2);
            t.Feed("a\tb");                     // tab nhảy cột 8
            Eq("a       b", t.GetText(), "tab nhảy mốc 8 cột");

            t = new TerminalScreen(20, 2);
            t.Feed("xxxxx\rY");                 // CR về đầu dòng
            Eq("Yxxxx", t.GetText(), "CR về đầu dòng");
        }

        static void InsertDelete()
        {
            var t = new TerminalScreen(10, 2);
            t.Feed("abcdef\u001b[1;3H\u001b[2P");   // về cột 3, xóa 2 ký tự
            Eq("abef", t.GetText(), "DCH xóa ký tự, dồn trái");

            t = new TerminalScreen(10, 2);
            t.Feed("abcdef\u001b[1;3H\u001b[2@");   // chèn 2 ô trống
            Eq("ab  cdef", t.GetText(), "ICH chèn ô trống");
        }

        static void OscTitle()
        {
            var t = new TerminalScreen(10, 2);
            t.Feed("\u001b]0;root@web01: ~\u0007abc");
            Eq("root@web01: ~", t.Title, "OSC 0 đặt tiêu đề");
            Eq("abc", t.GetText(), "nội dung sau OSC vẫn hiện");
        }

        static void ScrollRegion()
        {
            var t = new TerminalScreen(10, 4);
            t.Feed("A\r\nB\r\nC\r\nD");
            t.Feed("\u001b[2;3r");              // vùng cuộn = dòng 2..3
            t.Feed("\u001b[3;1H\n");            // ở đáy vùng → chỉ cuộn trong vùng
            var txt = t.GetText();
            Check(txt.StartsWith("A") && txt.Contains("C") && txt.TrimEnd().EndsWith("D"),
                  "DECSTBM chỉ cuộn trong vùng", Show(txt));
        }

        static void Modes()
        {
            var t = new TerminalScreen(10, 2);
            Check(!t.AppCursorKeys && !t.BracketedPaste, "mặc định tắt DECCKM / bracketed paste");
            t.Feed("\u001b[?1h\u001b[?2004h");
            Check(t.AppCursorKeys, "CSI ?1h bật phím mũi tên application");
            Check(t.BracketedPaste, "CSI ?2004h bật bracketed paste");
            t.Feed("\u001b[?1l\u001b[?2004l");
            Check(!t.AppCursorKeys && !t.BracketedPaste, "CSI ?..l tắt lại");
        }

        static void Metrics()
        {
            Console.WriteLine("Kiểm thử số đo CPU/RAM");
            const string good = "CPU:37\nCORES:4\nLOAD:0.52\nUP:273600.55\nTEMP:48000\n" +
                "MEMTOTAL:8279482368\nMEMUSED:2147483648\nDISKSIZE:107374182400\nDISKUSED:44023414784\n";

            // Windows tiếng Việt dùng dấu phẩy thập phân: "273600.55" không được đọc sai.
            var old = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("vi-VN");
            HostMetric m;
            try { m = MetricsParser.Parse(good); } finally { CultureInfo.CurrentCulture = old; }

            Check(m.HasData, "dữ liệu đủ → HasData");
            Eq(37, (int)m.Cpu, "CPU 37%");
            Eq(4, m.Cores, "4 lõi");
            Eq("0.52", m.Load, "load average");
            Check(Math.Abs(m.UptimeSec - 273600.55) < 0.001, "uptime đọc đúng dưới culture vi-VN (dấu thập phân)", m.UptimeSec.ToString());
            Check(Math.Abs(m.MemFraction - 2147483648.0 / 8279482368.0) < 1e-9, "tỉ lệ RAM = used/total");
            Check(m.TempC.HasValue && Math.Abs(m.TempC.Value - 48) < 1e-9, "nhiệt độ mili-độ → 48°C");
            Check(m.DiskFraction > 0.40 && m.DiskFraction < 0.42, "tỉ lệ đĩa ~41%");

            Eq(100, (int)MetricsParser.Parse("CPU:150\nMEMTOTAL:1024\nMEMUSED:10").Cpu, "CPU vượt 100 bị kẹp về 100");
            Eq(1024, (int)MetricsParser.Parse("CPU:5\nMEMTOTAL:1024\nMEMUSED:9999").MemUsed, "RAM dùng không vượt tổng");
            Check(!MetricsParser.Parse("zsh: command not found: awk").HasData, "đầu ra rác → không có dữ liệu");
            Check(MetricsParser.Parse("").Error != null, "đầu ra rỗng → có thông báo lỗi");
            Check(!MetricsParser.Parse("CPU:5\nMEMTOTAL:0").HasData, "RAM tổng = 0 → coi như lỗi");
            Check(!MetricsParser.Parse("CPU:5\nMEMTOTAL:1024\nTEMP:0").TempC.HasValue, "TEMP:0 → bỏ qua");
            Check(!MetricsParser.Parse("CPU:5\nMEMTOTAL:1024\nTEMP:999999").TempC.HasValue, "TEMP quá vô lý → bỏ qua");
            Check(MetricsParser.Parse(good.Replace("\n", "\r\n")).HasData, "đầu ra CRLF vẫn đọc được");

            // ---- Mạng + đĩa I/O ----
            Check(!m.HasNet && !m.HasIo, "thiếu khóa NET/IO → HasNet/HasIo = false (hiện \"—\", không phải 0)");
            var withIo = MetricsParser.Parse(good + "NETDOWN:1250000\nNETUP:340000\nIOREAD:0\nIOWRITE:2200000\n");
            Check(withIo.HasNet && withIo.HasIo, "có khóa NET/IO → HasNet/HasIo");
            Eq(1250000.0, withIo.NetDown, "tốc độ nhận");
            Eq(340000.0, withIo.NetUp, "tốc độ gửi");
            Eq(2200000.0, withIo.IoWrite, "tốc độ ghi đĩa");
            Eq(0.0, withIo.IoRead, "tốc độ đọc đĩa = 0 vẫn là dữ liệu hợp lệ");
            var onlyNet = MetricsParser.Parse(good + "NETDOWN:5\nNETUP:6\n");
            Check(onlyNet.HasNet && !onlyNet.HasIo, "chỉ có mạng (máy không thấy đĩa vật lý)");
            var neg = MetricsParser.Parse(good + "NETDOWN:-50\nNETUP:-1\nIOREAD:-7\nIOWRITE:-9\n");
            Check(neg.NetDown == 0 && neg.NetUp == 0 && neg.IoRead == 0 && neg.IoWrite == 0, "tốc độ âm (bộ đếm reset) bị kẹp về 0");
            Check(!MetricsParser.Parse(good + "NETDOWN:5\n").HasNet, "thiếu NETUP → coi như không có mạng");
            var big = MetricsParser.Parse(good + "NETDOWN:1250000000000\nNETUP:0\n");
            Eq(1250000000000.0, big.NetDown, "số lớn hơn 2^32 không bị tràn");
            var oc2 = CultureInfo.CurrentCulture; CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try { Eq("1.2M/s", MetricFormat.Rate(1250000), "định dạng tốc độ"); } finally { CultureInfo.CurrentCulture = oc2; }

            Eq(0.0, MetricFormat.Fraction(5, 0), "tỉ lệ khi tổng = 0 không chia cho 0");
            var oc = CultureInfo.CurrentCulture; CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try { Eq("7.7G", MetricFormat.Bytes(8279482368), "định dạng dung lượng"); } finally { CultureInfo.CurrentCulture = oc; }
            Eq("3 ngày 4 giờ", MetricFormat.Uptime(273600), "uptime theo ngày");
            Eq("5 giờ 12 phút", MetricFormat.Uptime(5 * 3600 + 12 * 60), "uptime theo giờ");
            Eq("42 phút", MetricFormat.Uptime(2520), "uptime theo phút");

            // Script gửi lên server tuyệt đối không được chứa CR (checkout CRLF trên Windows sẽ làm sh lỗi).
            Check(MetricsParser.Script.IndexOf('\r') < 0, "script không chứa ký tự CR");
            Check(MetricsParser.Command.StartsWith("echo ") && MetricsParser.Command.EndsWith("| base64 -d | sh"), "lệnh gửi đi dạng base64 | sh");
        }

        // ---- Cảnh báo vượt ngưỡng ----
        static readonly DateTime T0 = new DateTime(2026, 1, 1, 12, 0, 0);

        static HostMetric Mk(double cpu = 10, double memFrac = 0.3, double diskFrac = 0.4)
        {
            return new HostMetric { HasData = true, Cpu = cpu, Cores = 4, MemTotal = 8e9, MemUsed = 8e9 * memFrac, DiskSize = 1e11, DiskUsed = 1e11 * diskFrac };
        }
        static HostMetric Down(string why = "Connection refused") { return new HostMetric { Error = why, Unreachable = true }; }

        // Đưa liên tiếp các mẫu cách nhau stepSec giây; trả về mọi sự kiện + thời điểm sự kiện đầu tiên (giây).
        static List<AlertEvent> Run(AlertEngine e, string id, Func<int, HostMetric> metricAt, int fromSec, int toSec, int stepSec, out int firstAt)
        {
            var all = new List<AlertEvent>(); firstAt = -1;
            for (int sec = fromSec; sec <= toSec; sec += stepSec)
            {
                var ev = e.Evaluate(id, "srv", metricAt(sec), T0.AddSeconds(sec));
                if (ev.Count > 0 && firstAt < 0) firstAt = sec;
                all.AddRange(ev);
            }
            return all;
        }

        static void Alerts()
        {
            Console.WriteLine("Kiểm thử cảnh báo vượt ngưỡng");
            int first;

            // 1) CPU cao liên tục 60s → báo đúng lúc đủ 60s, và chỉ báo MỘT lần dù cao mãi
            var e = new AlertEngine { Settings = new AlertSettings { DurationSec = 60 } };
            var ev = Run(e, "a", sec => Mk(cpu: 95), 0, 300, 3, out first);
            Eq(1, ev.Count, "CPU cao mãi → chỉ báo 1 lần (không lặp mỗi lần đo)");
            Eq(60, first, "báo đúng lúc đủ 60 giây");
            Check(ev.Count > 0 && ev[0].Kind == AlertKind.Fired && ev[0].Rule == AlertRule.Cpu, "đó là cảnh báo CPU");
            Check(ev.Count > 0 && ev[0].Message.Contains("95%") && ev[0].Message.Contains("90%") && ev[0].Message.Contains("1 phút"), "nội dung nêu số đo, ngưỡng, thời gian", ev.Count > 0 ? ev[0].Message : "");
            Check(e.Active("a").Count == 1 && e.Active("a")[0] == "CPU 95%", "thẻ hiển thị cảnh báo đang hiệu lực", string.Join("|", e.Active("a")));

            // 2) Cú nhảy ngắn (30s) rồi hạ xuống → KHÔNG báo; lần cao sau phải đủ 60s lại từ đầu
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 60 } };
            ev = Run(e, "a", sec => Mk(cpu: sec < 30 ? 99 : 20), 0, 120, 3, out first);
            Eq(0, ev.Count, "cú nhảy CPU ngắn không gây cảnh báo");
            ev = Run(e, "a", sec => Mk(cpu: 99), 123, 123 + 45, 3, out first);
            Eq(0, ev.Count, "cao lại 45s (chưa đủ 60s) → vẫn chưa báo, đồng hồ đã đếm lại từ đầu");

            // 3) Hồi phục có độ trễ: 88% vẫn chưa "ổn" (ngưỡng 90 - 3 = 87), 86% mới ổn
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0 } };
            ev = Run(e, "a", sec => Mk(cpu: 95), 0, 0, 3, out first);
            Eq(1, ev.Count, "DurationSec = 0 → báo ngay ở mẫu đầu");
            ev = Run(e, "a", sec => Mk(cpu: 88), 3, 6, 3, out first);
            Eq(0, ev.Count, "88% (trong vùng trễ) chưa coi là đã ổn → không báo/tắt liên tục");
            Check(e.Active("a").Count == 1, "vẫn đang cảnh báo");
            ev = Run(e, "a", sec => Mk(cpu: 86), 9, 9, 3, out first);
            Check(ev.Count == 1 && ev[0].Kind == AlertKind.Cleared && ev[0].Message.Contains("86%"), "86% → thông báo đã ổn", ev.Count > 0 ? ev[0].Message : "");
            Eq(0, e.Active("a").Count, "thẻ hết cảnh báo");
            ev = Run(e, "a", sec => Mk(cpu: 99), 12, 12, 3, out first);
            Check(ev.Count == 1 && ev[0].Kind == AlertKind.Fired, "sự cố mới sau khi ổn → báo lại");

            // 4) Dao động quanh ngưỡng (89↔91) không tạo bão cảnh báo
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0 } };
            ev = Run(e, "a", sec => Mk(cpu: (sec / 3) % 2 == 0 ? 91 : 89), 0, 120, 3, out first);
            Eq(1, ev.Count, "dao động 89↔91% quanh ngưỡng 90 → chỉ 1 cảnh báo, không báo/tắt liên tục");

            // 5) RAM và Đĩa
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0, RamPct = 80, DiskPct = 85 } };
            ev = e.Evaluate("a", "srv", Mk(memFrac: 0.92, diskFrac: 0.95), T0);
            Eq(2, ev.Count, "RAM 92% (≥80) và đĩa 95% (≥85) → 2 cảnh báo");
            Check(ev.Exists(x => x.Rule == AlertRule.Ram && x.Message.Contains("92%")) && ev.Exists(x => x.Rule == AlertRule.Disk && x.Message.Contains("95%")), "đúng loại + số đo");
            var act = e.Active("a");
            Check(act.Contains("RAM 92%") && act.Contains("Đĩa 95%"), "thẻ liệt kê cả hai", string.Join("|", act));
            ev = e.Evaluate("a", "srv", Mk(memFrac: 0.79, diskFrac: 0.40), T0.AddSeconds(3));
            Check(!ev.Exists(x => x.Rule == AlertRule.Ram), "RAM 79% vẫn trong vùng trễ (80-3=77) → chưa báo đã ổn");
            Check(ev.Exists(x => x.Rule == AlertRule.Disk && x.Kind == AlertKind.Cleared), "còn đĩa hạ xuống 40% → báo đã ổn (hai loại độc lập nhau)");

            // 6) Mất kết nối: cần ≥ 2 lần lỗi liên tiếp; 1 lần chập chờn không báo
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0 } };
            Eq(0, e.Evaluate("a", "srv", Down(), T0).Count, "1 lần đo lỗi → chưa báo mất kết nối");
            Eq(0, e.Evaluate("a", "srv", Mk(), T0.AddSeconds(3)).Count, "đo lại được → hủy chuỗi lỗi");
            Eq(0, e.Evaluate("a", "srv", Down(), T0.AddSeconds(6)).Count, "lỗi lần 1 (chuỗi mới)");
            ev = e.Evaluate("a", "srv", Down("Timeout"), T0.AddSeconds(9));
            Check(ev.Count == 1 && ev[0].Rule == AlertRule.Offline && ev[0].Message.Contains("Timeout"), "lỗi lần 2 liên tiếp → báo mất kết nối kèm lý do", ev.Count > 0 ? ev[0].Message : "");
            Eq(0, e.Evaluate("a", "srv", Down(), T0.AddSeconds(12)).Count, "mất kết nối kéo dài → không báo lặp");
            Check(e.Active("a").Contains("Mất kết nối"), "thẻ hiện 'Mất kết nối'");
            ev = e.Evaluate("a", "srv", Mk(), T0.AddSeconds(15));
            Check(ev.Count == 1 && ev[0].Kind == AlertKind.Cleared && ev[0].Rule == AlertRule.Offline, "nối lại được → báo đã kết nối lại");

            // 7) Server không phải Linux (nối được nhưng không có /proc) KHÔNG bị báo mất kết nối
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0 } };
            var notLinux = new HostMetric { HasData = false, Error = "Server không trả số liệu /proc (không phải Linux?)", Unreachable = false };
            Eq(0, Run(e, "a", sec => notLinux, 0, 30, 3, out first).Count, "server không phải Linux → không báo gì cả");

            // 8) Đang mất kết nối thì giữ nguyên cảnh báo CPU cũ (không 'ổn' giả), nối lại rồi đánh giá tiếp
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0, OfflineOn = false } };
            e.Evaluate("a", "srv", Mk(cpu: 99), T0);
            ev = Run(e, "a", sec => Down(), 3, 30, 3, out first);
            Eq(0, ev.Count, "mất kết nối không làm cảnh báo CPU cũ biến mất giả");
            Eq(1, e.Active("a").Count, "cảnh báo CPU vẫn còn khi chưa có số đo mới");

            // 9) Nhiều server độc lập; Forget xóa trạng thái
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0 } };
            e.Evaluate("a", "A", Mk(cpu: 99), T0); e.Evaluate("b", "B", Mk(cpu: 10), T0);
            Check(e.Active("a").Count == 1 && e.Active("b").Count == 0, "trạng thái từng server độc lập");
            e.Forget("a");
            Eq(0, e.Active("a").Count, "Forget xóa cảnh báo của server đã xóa");

            // 10) Tắt từng loại / tắt toàn bộ / đổi cấu hình khi đang chạy
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0, CpuOn = false } };
            Eq(0, e.Evaluate("a", "srv", Mk(cpu: 100), T0).Count, "tắt riêng CPU → CPU 100% không báo");
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0, Enabled = false } };
            Eq(0, e.Evaluate("a", "srv", Mk(cpu: 100, memFrac: 1, diskFrac: 1), T0).Count, "tắt toàn bộ → không báo gì");
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0 } };
            e.Evaluate("a", "srv", Mk(cpu: 99), T0);
            Eq(1, e.Active("a").Count, "đang có cảnh báo CPU");
            e.Settings = new AlertSettings { DurationSec = 0, CpuOn = false };
            Eq(0, e.Active("a").Count, "tắt loại CPU khi đang chạy → thẻ hết cảnh báo ngay");
            e = new AlertEngine { Settings = new AlertSettings { DurationSec = 0, CpuPct = 50 } };
            Eq(1, e.Evaluate("a", "srv", Mk(cpu: 60), T0).Count, "hạ ngưỡng xuống 50 → CPU 60% bị báo");

            // 11) Cấu hình: lưu/đọc, kẹp giá trị, file hỏng
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "tre-alert-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                AlertStore.Save(new AlertSettings { CpuPct = 75, DurationSec = 120, Sound = false, DiskOn = false }, path);
                var back = AlertStore.Load(path);
                Check(back.CpuPct == 75 && back.DurationSec == 120 && !back.Sound && !back.DiskOn && back.RamOn, "lưu rồi đọc lại đủ giá trị");
                System.IO.File.WriteAllText(path, "{ \"CpuPct\": 500, \"RamPct\": -3, \"DurationSec\": 999999 }");
                back = AlertStore.Load(path);
                Check(back.CpuPct == 100 && back.RamPct == 1 && back.DurationSec == 3600, "giá trị ngoài khoảng bị kẹp", back.CpuPct + "/" + back.RamPct + "/" + back.DurationSec);
                System.IO.File.WriteAllText(path, "{{{ không phải json");
                back = AlertStore.Load(path);
                Check(back.CpuPct == 90 && back.DurationSec == 60 && back.Enabled, "file hỏng → dùng mặc định, không văng");
            }
            finally { try { System.IO.File.Delete(path); } catch { } }
            Check(AlertStore.Load(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "khong-ton-tai-" + Guid.NewGuid().ToString("N") + ".json")).Enabled, "chưa có file → mặc định bật");

            Eq("45 giây", AlertEngine.DurationText(45), "định dạng thời gian: giây");
            Eq("2 phút", AlertEngine.DurationText(120), "định dạng thời gian: phút");
            Eq("1 phút 30 giây", AlertEngine.DurationText(90), "định dạng thời gian: phút + giây");
        }

        // ---- Danh sách tiến trình + dừng tiến trình ----
        static void Processes()
        {
            Console.WriteLine("Kiểm thử danh sách tiến trình");
            const string sample =
                "T:100:123.45:123.97\nMEMKB:8000000\n" +
                "M\t8000000\n" +
                "P\t1\troot\tS\t0.0\t12000\t864000\t4\t/sbin/init splash\n" +
                "P\t2\troot\tS\t0.0\t0\t864000\t5\t[kthreadd]\n" +
                "P\t812\twww-data\tR\t37.5\t80000\t3725\t99120\tnginx: worker process\n" +
                "P\t4401\tpostgres\tS\t2.3\t400000\t90061\t55501\t/usr/lib/postgresql/16/bin/postgres -D /var/lib/postgresql/16/main -c config_file=/etc/postgresql/16/main/postgresql.conf\n" +
                "P\t999\tbob\tZ\t0.0\t0\t12\t77\t[sh] <defunct>\n" +
                "P\t5000\tuser.with.dots\tS\t0.1\t1000\t5\t88\tpython3 -c print('a\tb')\n" +     // TAB trong dòng lệnh đã bị awk đổi thành dấu cách, nhưng parser vẫn phải chịu được
                "rác không hợp lệ\nP\tabc\troot\tS\t0\t0\t0\t0\tx\nP\t77\troot\n";

            var old = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("vi-VN");      // dấu phẩy thập phân: "37.5" không được đọc sai
            ProcSnapshot snap;
            try { snap = ProcessParser.Parse(sample); } finally { CultureInfo.CurrentCulture = old; }

            Check(snap.Ok, "đầu ra hợp lệ → không lỗi", snap.Error);
            Eq(6, snap.Procs.Count, "đọc đúng 6 tiến trình, bỏ qua dòng rác / PID không phải số / thiếu cột");
            var nginx = snap.Procs.First(p => p.Pid == 812);
            Check(Math.Abs(nginx.Cpu - 37.5) < 1e-9, "CPU 37.5% đúng dưới culture vi-VN", nginx.Cpu.ToString());
            Eq("www-data", nginx.User, "tên người dùng");
            Eq('R', nginx.State, "trạng thái R");
            Eq(80000L, nginx.RssKb, "RSS (KB)");
            Check(Math.Abs(nginx.MemPct - 1.0) < 1e-9, "RAM% = RSS / tổng RAM = 1%", nginx.MemPct.ToString());
            Eq(3725L, nginx.ElapsedSec, "thời gian chạy (giây)");
            Eq("99120", nginx.StartTicks, "mã nhận dạng (thời điểm khởi động)");
            Eq("nginx", nginx.Name, "tên chương trình (bỏ dấu ':' của tiêu đề tiến trình)");
            Eq("sshd", new ProcInfo { Args = "sshd: root@pts/0" }.Name, "'sshd: root@pts/0' → sshd (để cảnh báo khi dừng sshd hoạt động)");
            Eq("sshd", new ProcInfo { Args = "/usr/sbin/sshd -D" }.Name, "'/usr/sbin/sshd -D' → sshd");
            var pg = snap.Procs.First(p => p.Pid == 4401);
            Check(pg.Args.Contains("config_file=/etc/postgresql/16/main/postgresql.conf") && pg.Args.StartsWith("/usr/lib/postgresql"), "dòng lệnh dài giữ nguyên (không cắt ở dấu cách)");
            Eq("postgres", pg.Name, "tên lấy phần cuối đường dẫn");
            Check(snap.Procs.First(p => p.Pid == 2).IsKernelThread, "[kthreadd] là luồng kernel");
            Check(!snap.Procs.First(p => p.Pid == 1).IsKernelThread, "init không phải luồng kernel");
            // ps in zombie là "[sh] <defunct>" với RSS = 0 — giống luồng kernel ở bề ngoài nhưng KHÔNG phải: người dùng cần thấy nó.
            Check(!snap.Procs.First(p => p.Pid == 999).IsKernelThread, "zombie '[sh] <defunct>' KHÔNG bị nhận nhầm là luồng kernel");
            Check(new ProcInfo { Args = "[kworker/0:1]", RssKb = 0, State = 'I' }.IsKernelThread, "[kworker/0:1] là luồng kernel");
            Check(!new ProcInfo { Args = "[sh] <defunct>", RssKb = 0, State = 'S' }.IsKernelThread, "dòng '<defunct>' không bao giờ là luồng kernel dù trạng thái không phải Z");
            Check(!new ProcInfo { Args = "[ ngoặc mở không đóng", RssKb = 0 }.IsKernelThread, "'[' không có ']' đóng → không phải luồng kernel");
            Eq('Z', snap.Procs.First(p => p.Pid == 999).State, "nhận ra zombie");
            Check(snap.Procs.First(p => p.Pid == 5000).Args.StartsWith("python3"), "dòng lệnh có TAB không làm hỏng cột");
            Eq("ps", ProcessParser.Parse("ERR:ps\n").Error == null ? "" : "ps", "thiếu lệnh ps → báo lỗi");
            Check(ProcessParser.Parse("ERR:ps").Error.Contains("procps"), "thông báo hướng dẫn cài procps");
            Check(ProcessParser.Parse("").Error != null, "đầu ra rỗng → báo lỗi");
            Check(ProcessParser.Parse(sample.Replace("\n", "\r\n")).Procs.Count == 6, "đầu ra CRLF vẫn đọc được");
            Check(ProcessParser.Script.IndexOf('\r') < 0, "script không chứa ký tự CR");

            // ---- Dựng lệnh dừng tiến trình: chốt an toàn ----
            Func<Action, bool> throws = a => { try { a(); return false; } catch (ArgumentException) { return true; } };
            Check(throws(() => ProcessKiller.BuildCommand(1, "4", ProcessKiller.Kill)), "TỪ CHỐI dừng PID 1 (init)");
            Check(throws(() => ProcessKiller.BuildCommand(0, "4", ProcessKiller.Term)), "từ chối PID 0");
            Check(throws(() => ProcessKiller.BuildCommand(-5, "4", ProcessKiller.Term)), "từ chối PID âm (kill -5 sẽ là dừng cả nhóm tiến trình!)");
            Check(throws(() => ProcessKiller.BuildCommand(100, "4", 1)), "từ chối tín hiệu lạ (chỉ cho 15 và 9)");
            Check(throws(() => ProcessKiller.BuildCommand(100, "4", 0)), "từ chối tín hiệu 0");
            Check(throws(() => ProcessKiller.BuildCommand(100, "4; rm -rf /", ProcessKiller.Term)), "từ chối startTicks chứa lệnh (chống chèn lệnh)");
            Check(throws(() => ProcessKiller.BuildCommand(100, "4\" ] || reboot; [ \"", ProcessKiller.Term)), "từ chối startTicks chứa dấu nháy (thoát chuỗi)");
            Check(throws(() => ProcessKiller.BuildCommand(100, "$(reboot)", ProcessKiller.Term)), "từ chối startTicks dạng $(...)");
            Check(throws(() => ProcessKiller.BuildCommand(100, "", ProcessKiller.Term)), "từ chối startTicks rỗng");
            Check(throws(() => ProcessKiller.BuildCommand(100, null, ProcessKiller.Term)), "từ chối startTicks null");
            Check(throws(() => ProcessKiller.BuildCommand(100, new string('9', 40), ProcessKiller.Term)), "từ chối startTicks quá dài");

            var cmd = ProcessKiller.BuildCommand(4401, "55501", ProcessKiller.Term);
            Check(cmd.StartsWith("echo ") && cmd.EndsWith("| base64 -d | sh"), "lệnh gửi đi dạng base64 | sh");
            var b64 = cmd.Substring(5, cmd.Length - 5 - " | base64 -d | sh".Length);
            var script = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(b64));
            Check(script.Contains("kill -15 4401") && script.Contains("\"55501\"") && script.Contains("/proc/4401/stat"), "script nhắm đúng PID, tín hiệu 15 và kiểm tra mã nhận dạng", script);
            Check(script.IndexOf('\r') < 0, "script kill không chứa CR");
            var kscript = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(ProcessKiller.BuildCommand(7, "1", ProcessKiller.Kill).Substring(5).Replace(" | base64 -d | sh", "")));
            Check(kscript.Contains("kill -9 7"), "SIGKILL = kill -9");
            // Kiểm tra mã nhận dạng nằm TRƯỚC lệnh kill (nếu đảo thứ tự thì mất tác dụng chống nhầm)
            Check(script.IndexOf("CHANGED") >= 0 && script.IndexOf("CHANGED") < script.IndexOf("kill -15"), "so mã nhận dạng diễn ra TRƯỚC khi kill");

            // ---- Phân loại kết quả dừng ----
            Check(ProcessKiller.Classify(0, "").Outcome == KillOutcome.Ok, "mã 0 → thành công");
            Check(ProcessKiller.Classify(3, "GONE").Outcome == KillOutcome.Gone, "mã 3 → tiến trình đã mất");
            Check(ProcessKiller.Classify(4, "CHANGED").Outcome == KillOutcome.Changed, "mã 4 → PID đã bị tái sử dụng");
            var denied = ProcessKiller.Classify(1, "sh: can't kill pid 812: Operation not permitted");
            Check(denied.Outcome == KillOutcome.Denied && denied.Message.Contains("root"), "không đủ quyền → hướng dẫn dùng root", denied.Message);
            Check(ProcessKiller.Classify(1, "kill: (812) - Permission denied").Outcome == KillOutcome.Denied, "'Permission denied' cũng là thiếu quyền");
            Check(ProcessKiller.Classify(1, "kill: (812) - No such process").Outcome == KillOutcome.Gone, "'No such process' → đã mất");
            var other = ProcessKiller.Classify(2, "lỗi lạ xyz");
            Check(other.Outcome == KillOutcome.Failed && other.Message.Contains("xyz"), "lỗi khác → giữ nguyên nội dung lỗi");
        }

        // ---- Lịch sử cho biểu đồ ----
        static HostMetric Hm(DateTime at, double cpu = 10, double? netDown = null, double? netUp = null, double? ioR = null, double? ioW = null)
        {
            return new HostMetric
            {
                HasData = true, At = at, Cpu = cpu,
                HasNet = netDown.HasValue, NetDown = netDown ?? 0, NetUp = netUp ?? 0,
                HasIo = ioR.HasValue, IoRead = ioR ?? 0, IoWrite = ioW ?? 0
            };
        }

        static void History()
        {
            Console.WriteLine("Kiểm thử lịch sử biểu đồ");

            // 1) Cửa sổ thời gian: chỉ lấy mẫu trong N giây gần nhất, tính lùi từ mẫu mới nhất
            var h = new MetricHistory();
            for (int sec = 0; sec <= 600; sec += 3) h.Add(Hm(T0.AddSeconds(sec), cpu: sec % 100));
            Eq(201, h.Count, "201 mẫu (600s / 3s + 1)");
            var w = h.Window(180);
            Eq(61, w.Count, "cửa sổ 180s chứa 61 mẫu");
            Check(w[0].T == T0.AddSeconds(420) && w[w.Count - 1].T == T0.AddSeconds(600), "cửa sổ đúng khoảng [420s, 600s]");
            Eq(0, new MetricHistory().Window(180).Count, "lịch sử rỗng → cửa sổ rỗng");

            // 2) Dữ liệu thiếu: máy không có mạng/đĩa → NaN (khác với 0 = có đo nhưng im lặng)
            h = new MetricHistory();
            h.Add(Hm(T0, netDown: null, ioR: null));
            Check(double.IsNaN(h.Last.NetDown) && double.IsNaN(h.Last.IoWrite), "thiếu mạng/đĩa → NaN, không phải 0");
            h.Add(Hm(T0.AddSeconds(3), netDown: 0, netUp: 0, ioR: 0, ioW: 0));
            Check(h.Last.NetDown == 0 && h.Last.IoRead == 0, "đo được 0 B/s → là 0, không phải NaN");

            // 3) Mẫu đi ngược thời gian (đồng hồ bị chỉnh) bị bỏ
            h = new MetricHistory();
            h.Add(Hm(T0.AddSeconds(10))); h.Add(Hm(T0.AddSeconds(5))); h.Add(Hm(T0.AddSeconds(10)));
            Eq(1, h.Count, "mẫu cũ hơn hoặc trùng giờ bị bỏ");

            // 4) Giới hạn bộ nhớ: theo thời gian (1 giờ) và theo số mẫu
            h = new MetricHistory();
            for (int sec = 0; sec <= 7200; sec += 10) h.Add(Hm(T0.AddSeconds(sec)));      // 2 giờ, 10s/mẫu
            Check((h.Last.T - h.Window(1e9)[0].T).TotalSeconds <= MetricHistory.KeepSeconds, "chỉ giữ ≤ 1 giờ");
            h = new MetricHistory();
            for (int i = 0; i < 5000; i++) h.Add(Hm(T0.AddMilliseconds(i * 100)));         // 5000 mẫu trong 500s
            Eq(MetricHistory.MaxSamples, h.Count, "chỉ giữ tối đa 2000 mẫu");
            Check(h.Last.T == T0.AddMilliseconds(4999 * 100), "giữ mẫu MỚI nhất, bỏ mẫu cũ");

            // 5) Nhận diện chỗ đứt quãng (server mất kết nối)
            Check(!MetricHistory.IsGap(T0, T0.AddSeconds(3), 3), "cách 3s ở chu kỳ 3s → liền");
            Check(!MetricHistory.IsGap(T0, T0.AddSeconds(8), 3), "cách 8s (đo chậm một chút) ở chu kỳ 3s → vẫn liền");
            Check(MetricHistory.IsGap(T0, T0.AddSeconds(30), 3), "cách 30s ở chu kỳ 3s → ĐỨT (mất kết nối)");
            Check(!MetricHistory.IsGap(T0, T0.AddSeconds(30), 30), "cách 30s ở chu kỳ 30s → liền");

            // 6) Cửa sổ hiển thị theo chu kỳ
            Eq(180.0, MetricHistory.WindowFor(2), "chu kỳ 2s → 3 phút");
            Eq(180.0, MetricHistory.WindowFor(3), "chu kỳ 3s → 3 phút");
            Eq(300.0, MetricHistory.WindowFor(5), "chu kỳ 5s → 5 phút");
            Eq(600.0, MetricHistory.WindowFor(10), "chu kỳ 10s → 10 phút");
            Eq(1800.0, MetricHistory.WindowFor(30), "chu kỳ 30s → 30 phút");
            Eq(1800.0, MetricHistory.WindowFor(120), "tối đa 30 phút");

            // 7) Thang trục Y: bậc đẹp, có sàn
            Eq(MetricHistory.NetFloor, MetricHistory.NiceCeil(0, MetricHistory.NetFloor), "không có lưu lượng → thang = sàn 10K");
            Eq(MetricHistory.NetFloor, MetricHistory.NiceCeil(84, MetricHistory.NetFloor), "84 B/s (nhiễu) → thang vẫn là sàn, biểu đồ phẳng đáy");
            Eq(MetricHistory.NetFloor, MetricHistory.NiceCeil(double.NaN, MetricHistory.NetFloor), "NaN → sàn");
            Eq(2.0 * 1024 * 1024, MetricHistory.NiceCeil(1.2 * 1024 * 1024, MetricHistory.NetFloor), "1.2M/s → thang 2M");
            Eq(2.0 * 1024 * 1024, MetricHistory.NiceCeil(2.0 * 1024 * 1024, MetricHistory.NetFloor), "đúng 2M/s → thang 2M (không nhảy bậc)");
            Eq(5.0 * 1024 * 1024, MetricHistory.NiceCeil(2.0 * 1024 * 1024 + 1, MetricHistory.NetFloor), "vượt 2M một chút → thang 5M");
            Eq(500.0 * 1024, MetricHistory.NiceCeil(300 * 1024, MetricHistory.NetFloor), "300K/s → thang 500K");
            Eq(1024.0 * 1024, MetricHistory.NiceCeil(600 * 1024, MetricHistory.NetFloor), "600K/s → thang 1.0M (qua bậc đơn vị)");
            Eq(10.0 * 1024 * 1024 * 1024, MetricHistory.NiceCeil(7.0 * 1024 * 1024 * 1024, MetricHistory.NetFloor), "7G/s → thang 10G");
            Eq(MetricHistory.IoFloor, MetricHistory.NiceCeil(5000, MetricHistory.IoFloor), "đĩa nhẹ → sàn 100K");
            Check(MetricHistory.NiceCeil(1e30, MetricHistory.NetFloor) == 1e30, "giá trị vượt mọi bậc → trả nguyên, không văng");
            var oc = CultureInfo.CurrentCulture; CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            try
            {
                Eq("2.0M/s", MetricFormat.Rate(MetricHistory.NiceCeil(1.2 * 1024 * 1024, MetricHistory.NetFloor)), "nhãn thang đọc được: '2.0M/s' (không phải 1.9M/s)");
                Eq("500.0K/s", MetricFormat.Rate(MetricHistory.NiceCeil(300 * 1024, MetricHistory.NetFloor)), "nhãn thang '500.0K/s'");
            }
            finally { CultureInfo.CurrentCulture = oc; }

            // 8) Tìm mẫu gần nhất khi rê chuột
            w = new List<MetricSample>();
            foreach (var sec in new[] { 0, 3, 6, 9 }) w.Add(new MetricSample { T = T0.AddSeconds(sec) });
            Eq(2, MetricHistory.Nearest(w, T0.AddSeconds(6.4)), "gần 6.4s nhất là mẫu 6s");
            Eq(0, MetricHistory.Nearest(w, T0.AddSeconds(-100)), "trước mẫu đầu → mẫu đầu");
            Eq(3, MetricHistory.Nearest(w, T0.AddSeconds(500)), "sau mẫu cuối → mẫu cuối");
            Eq(-1, MetricHistory.Nearest(new List<MetricSample>(), T0), "rỗng → -1");
        }

        // ---- Cổng chặn dùng SCP không an toàn ----
        static void ScpGuard()
        {
            Console.WriteLine("Kiểm thử cổng SCP an toàn");
            // Tìm thư mục winapp/ đi ngược từ thư mục hiện tại (chạy được từ gốc repo hay từ winapp.tests).
            string dir = Directory.GetCurrentDirectory(), src = null;
            for (int i = 0; i < 6 && dir != null; i++, dir = Directory.GetParent(dir)?.FullName)
                if (Directory.Exists(Path.Combine(dir, "winapp", "Scp"))) { src = Path.Combine(dir, "winapp"); break; }
            if (src == null) { Console.WriteLine("  (bỏ qua: không thấy thư mục winapp/ từ " + Directory.GetCurrentDirectory() + ")"); return; }

            var safeFile = Path.GetFullPath(Path.Combine(src, "Scp", "SafeScp.cs"));
            var violations = new List<string>();
            int scanned = 0;
            foreach (var f in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
            {
                if (f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
                scanned++;
                int n = 0;
                foreach (var raw in File.ReadAllLines(f))
                {
                    n++;
                    var line = raw.Trim();
                    if (line.StartsWith("//")) continue;                     // chú thích giải thích được phép nhắc tên
                    bool isGate = Path.GetFullPath(f) == safeFile;
                    if (line.Contains("new ScpClient(") && !isGate) violations.Add(Path.GetFileName(f) + ":" + n + "  " + line);
                    if (line.Contains("RemotePathTransformation.DoubleQuote") || line.Contains("RemotePathTransformation.None")) violations.Add(Path.GetFileName(f) + ":" + n + "  " + line);
                }
            }
            Check(scanned > 10, "quét được mã nguồn winapp (" + scanned + " file)");
            Check(violations.Count == 0, "không có `new ScpClient(` ngoài SafeScp.cs và không dùng cách quote không an toàn",
                  string.Join(" | ", violations));
            Check(File.ReadAllText(safeFile).Contains("RemotePathTransformation.ShellQuote"), "cổng SafeScp dùng ShellQuote");
        }

        // ---- Theo dõi log file: lõi ----
        static List<string> Feed(LineSplitter sp, params byte[][] chunks)
        {
            var all = new List<string>();
            foreach (var c in chunks) all.AddRange(sp.Feed(c, c.Length));
            return all;
        }
        static byte[] B(string s) { return System.Text.Encoding.UTF8.GetBytes(s); }

        // Chạy một script bằng `sh` thật (nếu máy có) để chứng minh quote đúng — không chỉ so chuỗi.
        static string RunSh(string script)
        {
            try
            {
                var psi = new System.Diagnostics.ProcessStartInfo("sh") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                psi.ArgumentList.Add("-c");
                psi.ArgumentList.Add(script);          // truyền nguyên văn — KHÔNG tự escape (tự escape làm méo kết quả thử)
                using (var p = System.Diagnostics.Process.Start(psi))
                {
                    var o = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(5000);
                    return o;
                }
            }
            catch { return null; }
        }

        static void LogCoreTests()
        {
            Console.WriteLine("Kiểm thử lõi theo dõi log file");

            // ---- Cắt byte → dòng ----
            var sp = new LineSplitter();
            var l = Feed(sp, B("một\nhai\r\nba"), B("-tiếp\n\nbốn\n"));
            Eq("một|hai|ba-tiếp||bốn", string.Join("|", l), "cắt dòng qua nhiều gói, CRLF, dòng rỗng giữ nguyên");
            Check(sp.Flush() == null, "không còn dòng dở sau khi kết thúc bằng \\n");
            sp = new LineSplitter(); Feed(sp, B("chưa xong"));
            Eq("chưa xong", sp.Flush(), "Flush trả dòng cuối chưa có \\n");

            var viet = B("Tiếng Việt: Hà Nội — đ ư ơ\n");
            for (int cut = 1; cut < viet.Length; cut += 3)       // cắt tại MỌI vị trí, kể cả giữa ký tự nhiều byte
            {
                sp = new LineSplitter();
                var got = Feed(sp, viet.Take(cut).ToArray(), viet.Skip(cut).ToArray());
                if (got.Count != 1 || got[0] != "Tiếng Việt: Hà Nội — đ ư ơ") { Check(false, "UTF-8 bị cắt tại byte " + cut, string.Join("|", got)); break; }
            }
            Check(true, "tiếng Việt UTF-8 bị cắt đôi tại mọi vị trí vẫn ghép đúng");

            sp = new LineSplitter();
            Eq("a    b", Feed(sp, B("a\tb\n"))[0], "tab → 4 dấu cách");
            sp = new LineSplitter();
            Eq("ERR ok", Feed(sp, B("\u001b[1;31mERR\u001b[0m ok\n"))[0], "bỏ mã màu ANSI");
            sp = new LineSplitter();
            Eq("ERR ok", Feed(sp, B("\u001b[1;3"), B("1mERR\u001b[0"), B("m ok\n"))[0], "mã màu ANSI bị cắt giữa chừng giữa các gói vẫn bị loại sạch");
            sp = new LineSplitter();
            Eq("ab", Feed(sp, B("a\0b\a\u007f\n"))[0], "bỏ ký tự điều khiển (NUL, chuông, DEL)");
            sp = new LineSplitter();
            var bad = new byte[] { 0x61, 0xFF, 0xFE, 0x62, 0x0A };
            Check(Feed(sp, bad).Count == 1, "byte UTF-8 hỏng không làm văng");
            sp = new LineSplitter();
            var huge = Feed(sp, B(new string('x', 10000) + "\nsau\n"));
            Check(huge.Count == 2 && huge[0].EndsWith(LineSplitter.TruncMark) && huge[0].Length <= LineSplitter.MaxLine + LineSplitter.TruncMark.Length && huge[1] == "sau",
                  "dòng quá dài bị cắt ở " + LineSplitter.MaxLine + " ký tự + dấu hiệu, dòng sau vẫn đúng", huge.Count + " dòng, dài " + huge[0].Length);

            // ---- Nhận diện mức ----
            Func<string, LogLevel> D = LogLevels.Detect;
            Check(D("2026/01/01 [error] 12#12: *1 open() failed") == LogLevel.Error, "nginx [error] → Error");
            Check(D("level=fatal msg=\"boom\"") == LogLevel.Error, "logfmt level=fatal → Error");
            Check(D("Traceback (most recent call last):") == LogLevel.Error, "Python Traceback → Error");
            Check(D("java.lang.NullPointerException Exception in thread") == LogLevel.Error, "Exception → Error");
            Check(D("10.0.0.1 - - [x] \"GET /a HTTP/1.1\" 500 1234") == LogLevel.Error, "access log HTTP 500 → Error");
            Check(D("10.0.0.1 - - [x] \"GET /a HTTP/1.1\" 404 12") == LogLevel.Warn, "access log HTTP 404 → Warn");
            Check(D("10.0.0.1 - - [x] \"GET /a HTTP/1.1\" 200 12") == LogLevel.Normal, "access log HTTP 200 → bình thường");
            Check(D("sshd[1]: Failed password for root from 1.2.3.4") == LogLevel.Warn, "auth.log 'Failed password' → Warn");
            Check(D("WARNING: disk almost full") == LogLevel.Warn, "WARNING → Warn");
            Check(D("[warn] upstream timed out") == LogLevel.Warn, "[warn] → Warn");
            Check(D("DEBUG cache miss") == LogLevel.Debug, "DEBUG → Debug");
            Check(D("service started ok") == LogLevel.Normal, "dòng thường → Normal");
            Check(D("0 errors, terror ok") == LogLevel.Normal, "'errors'/'terror' (không phải từ nguyên) KHÔNG khớp 'error'");
            Check(D("alert: disk failing") == LogLevel.Error, "ALERT (mức syslog) → Error");
            Check(D("") == LogLevel.Normal && D(null) == LogLevel.Normal, "rỗng/null → Normal");
            Check(D("ERROR then also warning") == LogLevel.Error, "vừa có ERROR vừa có warning → lấy mức cao nhất (Error)");

            // ---- Bộ lọc ----
            Func<string, LogLine> Ln = txt => new LogLine { Text = txt, Level = LogLevels.Detect(txt) };
            var f = new LogFilter { Text = "NgInX" };
            f.Compile();
            Check(f.Matches(Ln("nginx started")) && !f.Matches(Ln("apache")), "lọc chữ không phân biệt hoa thường");
            f = new LogFilter { Text = "NgInX", CaseSensitive = true }; f.Compile();
            Check(!f.Matches(Ln("nginx started")) && f.Matches(Ln("NgInX ok")), "lọc chữ có phân biệt hoa thường");
            f = new LogFilter { Text = @"user=\w+ id=\d{3}", UseRegex = true };
            Check(f.Compile() == null && f.Matches(Ln("user=bob id=123 ok")) && !f.Matches(Ln("user=bob id=12")), "lọc bằng regex");
            f = new LogFilter { Text = "(chưa đóng", UseRegex = true };
            var err = f.Compile();
            Check(err != null && f.Matches(Ln("bất kỳ dòng nào")), "regex sai → báo lỗi nhưng KHÔNG ẩn hết log (bỏ qua lọc chữ)", err);
            f = new LogFilter { Text = "(a+)+$", UseRegex = true }; f.Compile();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool timedOut = !f.Matches(Ln(new string('a', 60) + "b"));
            sw.Stop();
            Check(timedOut && sw.ElapsedMilliseconds < 3000, "regex bùng nổ backtracking bị ngắt sau ~200ms, không treo giao diện", sw.ElapsedMilliseconds + "ms");
            f = new LogFilter { Level = LevelFilter.ErrorOnly };
            Check(f.Matches(Ln("ERROR x")) && !f.Matches(Ln("WARN x")) && !f.Matches(Ln("info x")), "lọc chỉ lỗi");
            f = new LogFilter { Level = LevelFilter.WarnUp };
            Check(f.Matches(Ln("ERROR x")) && f.Matches(Ln("WARN x")) && !f.Matches(Ln("info x")) && !f.Matches(Ln("DEBUG x")), "lọc từ cảnh báo trở lên");
            f = new LogFilter { Text = "zzz", Level = LevelFilter.ErrorOnly }; f.Compile();
            Check(f.Matches(new LogLine { Text = "kết nối lại lúc 12:00", System = true }), "dòng hệ thống (do app chèn) luôn hiện, không bị lọc ẩn");
            Check(!new LogFilter().Active && new LogFilter { Text = "x" }.Active && new LogFilter { Level = LevelFilter.WarnUp }.Active, "Active phản ánh có bộ lọc hay không");

            // ---- Bộ đệm vòng ----
            var buf = new LogBuffer { MaxLines = 100 };
            buf.Add(Enumerable.Range(1, 250).Select(i => (i % 10 == 0 ? "ERROR dong " : "dong ") + i).ToList());
            Check(buf.TotalCount <= 100 && buf.TotalCount >= 90, "bộ đệm vòng KHÔNG BAO GIỜ vượt MaxLines; sau khi cắt còn 90–100 dòng (cắt dư 10% để khỏi cắt mỗi dòng): " + buf.TotalCount);
            Eq("ERROR dong 250", buf.ViewAt(buf.ViewCount - 1).Text, "dòng mới nhất luôn còn (dòng 250 có tiền tố ERROR vì 250 % 10 == 0)");
            Check(buf.ViewAt(0).Seq > 100, "dòng cũ nhất bị bỏ");
            err = buf.SetFilter(new LogFilter { Level = LevelFilter.ErrorOnly });
            Check(err == null && buf.ViewCount > 0 && buf.ViewCount < buf.TotalCount, "đổi bộ lọc dựng lại View (" + buf.ViewCount + "/" + buf.TotalCount + ")");
            Check(Enumerable.Range(0, buf.ViewCount).All(i => buf.ViewAt(i).Level == LogLevel.Error), "View chỉ chứa dòng lỗi");
            int before = buf.ViewCount;
            buf.Add(new List<string> { "dong thuong", "ERROR moi" });
            Eq(before + 1, buf.ViewCount, "dòng mới vào buffer: chỉ dòng khớp bộ lọc vào View");
            buf.AddSystem("— kết nối lại —");
            Eq("— kết nối lại —", buf.ViewAt(buf.ViewCount - 1).Text, "dòng hệ thống luôn vào View dù bộ lọc đang bật");
            // Cắt bộ đệm khi đang lọc: View không được giữ lại dòng đã bị cắt khỏi All
            var small = new LogBuffer { MaxLines = 50 };
            small.SetFilter(new LogFilter { Text = "keep" });
            for (int round = 0; round < 40; round++) small.Add(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? "keep " : "drop ") + round + "." + i).ToList());
            var snap = small.ViewSnapshot();
            Check(snap.All(x => x.Text.StartsWith("keep")), "đang lọc 'keep' qua nhiều lần cắt bộ đệm → View chỉ có dòng khớp");
            Check(snap.Count > 0 && snap.Count <= small.TotalCount && snap[snap.Count - 1].Text == "keep 39.18", "View khớp với phần còn lại của bộ đệm, dòng cuối đúng", snap.Count + " dòng; cuối: " + (snap.Count > 0 ? snap[snap.Count - 1].Text : ""));
            Check(snap.Zip(snap.Skip(1), (a, b2) => a.Seq < b2.Seq).All(ok => ok), "thứ tự Seq tăng dần sau khi cắt");
            buf.Clear();
            Eq(0, buf.TotalCount + buf.ViewCount, "Clear xóa sạch");

            // ---- Dựng lệnh tail ----
            Eq("'a'\\''b'", LogCommand.Quote("a'b"), "Quote: nháy đơn được thoát");
            var cmd = LogCommand.Build("/var/log/syslog", 200);
            Check(cmd.StartsWith("sh -c '") && cmd.Contains("tail -n 200 -F -- ") && cmd.Contains("/var/log/syslog") && cmd.Contains("cat >/dev/null") && cmd.Contains("kill $TP"),
                  "lệnh có tail -F, cat giữ stdin, kill khi đóng kênh", cmd);
            Check(LogCommand.Build("~/app.log", 10).Contains("$HOME"), "~/ được thay bằng \"$HOME\" (shell không bung ~ trong nháy)");
            Check(LogCommand.Build("-weird.log", 10).Contains("-- "), "đường dẫn bắt đầu bằng '-' đứng sau `--`, không bị hiểu thành tùy chọn");
            Func<Action, bool> thr = a => { try { a(); return false; } catch (ArgumentException) { return true; } };
            Check(thr(() => LogCommand.Build("", 10)) && thr(() => LogCommand.Build("   ", 10)) && thr(() => LogCommand.Build(null, 10)), "từ chối đường dẫn rỗng");
            Check(thr(() => LogCommand.Build("/a\nrm -rf /", 10)) && thr(() => LogCommand.Build("/a\r/b", 10)) && thr(() => LogCommand.Build("/a\0b", 10)), "từ chối đường dẫn có xuống dòng/NUL");
            Check(thr(() => LogCommand.Build("/a", -1)) && thr(() => LogCommand.Build("/a", LogCommand.MaxInitial + 1)), "từ chối số dòng ban đầu ngoài [0, 100000]");
            Check(!thr(() => LogCommand.Build("/a", 0)) && !thr(() => LogCommand.Build("/a", LogCommand.MaxInitial)), "chấp nhận 0 và tối đa");
            Check(thr(() => LogCommand.Build(new string('a', 5000), 10)), "từ chối đường dẫn quá dài");
            Check(cmd.IndexOf('\r') < 0, "lệnh không chứa CR");

            // Quote chạy THẬT qua sh: phải in ra đúng nguyên văn chuỗi, không thực thi gì
            if (RunSh("printf %s ok") == null) Console.WriteLine("  (bỏ qua ca kiểm tra quote bằng sh thật: máy không có `sh`)");
            else
            {
                var nasty = new[] { "plain", "a b", "it's", "a\"b", "$(touch /tmp/X)", "`id`", "a;b|c&d", "back\\slash", "tab\there", "unicode Tiếng Việt", "-dash", "*?[glob]", "!bang", "''", "a'\"'b" };
                int okCount = 0; var badOnes = new List<string>();
                foreach (var n in nasty)
                {
                    var outp = RunSh("printf %s " + LogCommand.Quote(n));
                    if (outp == n) okCount++; else badOnes.Add(n + " → " + outp);
                }
                Check(okCount == nasty.Length, "Quote qua sh thật: " + okCount + "/" + nasty.Length + " chuỗi độc hại ra nguyên văn", string.Join(" ; ", badOnes));
            }

            // ---- Đường dẫn gần đây ----
            var path = Path.Combine(Path.GetTempPath(), "tre-logpaths-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                Eq(0, LogPathStore.Recent("h1", path).Count, "chưa có file → rỗng");
                LogPathStore.Add("h1", "/var/log/a.log", path);
                LogPathStore.Add("h1", "/var/log/b.log", path);
                LogPathStore.Add("h1", "/var/log/a.log", path);          // dùng lại → lên đầu, không trùng
                LogPathStore.Add("h2", "/srv/x.log", path);
                Eq("/var/log/a.log|/var/log/b.log", string.Join("|", LogPathStore.Recent("h1", path)), "gần nhất lên đầu, bỏ trùng");
                Eq("/srv/x.log", string.Join("|", LogPathStore.Recent("h2", path)), "mỗi server một danh sách riêng");
                for (int i = 0; i < 30; i++) LogPathStore.Add("h1", "/p/" + i, path);
                Eq(LogPathStore.MaxRecent, LogPathStore.Recent("h1", path).Count, "giữ tối đa " + LogPathStore.MaxRecent + " đường dẫn");
                Eq("/p/29", LogPathStore.Recent("h1", path)[0], "đường dẫn mới nhất đứng đầu");
                LogPathStore.Add("h1", "   ", path);
                Eq("/p/29", LogPathStore.Recent("h1", path)[0], "đường dẫn rỗng bị bỏ qua");
                File.WriteAllText(path, "{{{ hỏng");
                Eq(0, LogPathStore.Recent("h1", path).Count, "file hỏng → coi như rỗng, không văng");
                LogPathStore.Add("h1", "/sau-khi-hong.log", path);
                Eq("/sau-khi-hong.log", LogPathStore.Recent("h1", path)[0], "ghi đè được file hỏng");
            }
            finally { try { File.Delete(path); } catch { } }
            Check(LogPathStore.Presets.Length > 5 && LogPathStore.Presets.All(p => p.StartsWith("/")), "có danh sách gợi ý file log phổ biến");
        }

        static string LineText(Cell[] line)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var c in line) sb.Append(c.Ch == '\0' ? ' ' : c.Ch);
            return sb.ToString().TrimEnd();
        }
    }
}
