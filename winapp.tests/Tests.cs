// Kiểm thử lõi giả lập terminal: escape sequence hay gặp khi dùng SSH thật
// (prompt màu, vim/htop bật alt screen, less cuộn, tiếng Việt UTF-8…).
using System;
using System.Collections.Generic;
using System.Globalization;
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
            // In script đo để chạy tay trên một server: dotnet run --project winapp.tests -- --print-script | ssh host sh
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

        static string LineText(Cell[] line)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var c in line) sb.Append(c.Ch == '\0' ? ' ' : c.Ch);
            return sb.ToString().TrimEnd();
        }
    }
}
