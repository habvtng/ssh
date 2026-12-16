// Lõi theo dõi log file: cắt byte thành dòng, nhận diện mức (lỗi/cảnh báo), lọc, bộ đệm vòng, dựng lệnh `tail` an toàn,
// lưu đường dẫn gần đây. THUẦN logic (không WinForms/SSH) → test headless được.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;

namespace TreSSH.Logs
{
    public enum LogLevel { Normal = 0, Debug = 1, Warn = 2, Error = 3 }

    public class LogLine
    {
        public long Seq;              // số thứ tự tăng dần, không bao giờ lặp — dùng để cắt bộ đệm vòng gọn gàng
        public string Text = "";
        public LogLevel Level;
        public bool System;           // dòng do app chèn (kết nối lại, thông báo của tail) — luôn hiện, không bị bộ lọc ẩn
    }

    // ================= Cắt byte → dòng =================

    /// Nhận byte thô từ SSH theo từng gói bất kỳ, trả về các DÒNG hoàn chỉnh. Xử lý:
    ///  - ký tự UTF-8 (tiếng Việt) bị cắt đôi giữa hai gói; dòng đang dở đến gói sau mới đủ;
    ///  - CRLF; tab → 4 dấu cách; mã màu ANSI (nhiều app ghi log có màu) bị loại bỏ; ký tự điều khiển khác bị bỏ;
    ///  - dòng quá dài (vài MB trong một dòng JSON) bị cắt ở MaxLine để không treo giao diện.
    public class LineSplitter
    {
        public const int MaxLine = 4000;
        public const string TruncMark = "… [đã cắt]";

        readonly Decoder _dec = new UTF8Encoding(false).GetDecoder();    // byte UTF-8 hỏng → ký tự thay thế, không ném lỗi
        readonly StringBuilder _cur = new StringBuilder();
        int _esc;            // 0 thường · 1 vừa gặp ESC · 2 đang trong chuỗi CSI (ESC [ ... )
        bool _skipRest;      // dòng đã bị cắt: bỏ phần còn lại đến hết dòng

        public List<string> Feed(byte[] buf, int count)
        {
            var lines = new List<string>();
            var chars = new char[Math.Max(1, _dec.GetCharCount(buf, 0, count) + 2)];
            int n = _dec.GetChars(buf, 0, count, chars, 0);
            for (int i = 0; i < n; i++)
            {
                char c = chars[i];
                if (_esc == 1) { _esc = c == '[' ? 2 : 0; continue; }
                if (_esc == 2) { if (c >= '@' && c <= '~') _esc = 0; continue; }     // byte cuối của CSI là 0x40–0x7E
                if (c == '\u001b') { _esc = 1; continue; }
                if (c == '\n') { lines.Add(Take()); continue; }
                if (_skipRest) continue;
                if (c == '\t') { _cur.Append("    "); }
                else if (c < ' ' || c == '\u007f') { continue; }                      // \r, NUL, chuông…
                else _cur.Append(c);
                if (_cur.Length >= MaxLine) { _cur.Append(TruncMark); _skipRest = true; }
            }
            return lines;
        }

        string Take()
        {
            var s = _cur.ToString();
            _cur.Length = 0; _skipRest = false;
            return s;
        }

        /// Phần còn dở (chưa có \n) — gọi khi kết thúc luồng để không mất dòng cuối. Null nếu không có gì.
        public string Flush() { return _cur.Length == 0 ? null : Take(); }
    }

    // ================= Mức độ =================

    public static class LogLevels
    {
        // \b = ranh giới từ → "errors" hay "terror" KHÔNG khớp "error"; nginx "[error]", logfmt "level=error" khớp.
        static readonly Regex Err = new Regex(@"\b(error|err|fatal|crit(ical)?|severe|panic|emerg(ency)?|alert|exception|traceback)\b|\bHTTP/\d(\.\d)?""\s+5\d\d\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        // Đăng nhập sai / từ chối / quá hạn cũng đáng chú ý (auth.log: "Failed password for root").
        static readonly Regex Warn = new Regex(@"\b(warn(ing)?|wrn|failed|failure|denied|refused|timeout|timed out)\b|\bHTTP/\d(\.\d)?""\s+4\d\d\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        static readonly Regex Dbg = new Regex(@"\b(debug|trace|verbose)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static LogLevel Detect(string line)
        {
            if (string.IsNullOrEmpty(line)) return LogLevel.Normal;
            if (Err.IsMatch(line)) return LogLevel.Error;
            if (Warn.IsMatch(line)) return LogLevel.Warn;
            if (Dbg.IsMatch(line)) return LogLevel.Debug;
            return LogLevel.Normal;
        }
    }

    // ================= Bộ lọc =================

    public enum LevelFilter { All, WarnUp, ErrorOnly }

    public class LogFilter
    {
        public string Text = "";
        public bool UseRegex;
        public bool CaseSensitive;
        public LevelFilter Level = LevelFilter.All;

        Regex _re;
        string _error;

        /// Biên dịch bộ lọc; trả về thông báo lỗi nếu regex không hợp lệ (null nếu ổn). Regex sai KHÔNG làm văng app và
        /// không ẩn hết log: bộ lọc chữ bị bỏ qua cho tới khi sửa đúng.
        public string Compile()
        {
            _re = null; _error = null;
            if (!UseRegex || string.IsNullOrEmpty(Text)) return null;
            try
            {
                var opts = RegexOptions.CultureInvariant | (CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                // matchTimeout: regex kiểu (a+)+$ có thể chạy mãi trên dòng dài — dừng sau 200ms thay vì treo giao diện.
                _re = new Regex(Text, opts, TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException ex) { _error = ex.Message; }
            return _error;
        }

        public bool Active { get { return !string.IsNullOrEmpty(Text) || Level != LevelFilter.All; } }

        public bool Matches(LogLine l)
        {
            if (l.System) return true;
            if (Level == LevelFilter.ErrorOnly && l.Level != LogLevel.Error) return false;
            if (Level == LevelFilter.WarnUp && l.Level != LogLevel.Error && l.Level != LogLevel.Warn) return false;
            if (string.IsNullOrEmpty(Text)) return true;
            if (UseRegex)
            {
                if (_re == null) return true;      // regex sai → bỏ qua phần lọc chữ
                try { return _re.IsMatch(l.Text); }
                catch (RegexMatchTimeoutException) { return false; }
            }
            return l.Text.IndexOf(Text, CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    // ================= Bộ đệm vòng =================

    /// Giữ tối đa MaxLines dòng mới nhất; View là phần khớp bộ lọc (ListView ảo đọc trực tiếp từ đây).
    public class LogBuffer
    {
        public int MaxLines = 20000;
        readonly List<LogLine> _all = new List<LogLine>();
        List<LogLine> _view = new List<LogLine>();
        LogFilter _filter = new LogFilter();
        long _seq;

        public int TotalCount { get { return _all.Count; } }
        public int ViewCount { get { return _view.Count; } }
        public LogLine ViewAt(int i) { return _view[i]; }
        public LogFilter Filter { get { return _filter; } }
        public List<LogLine> ViewSnapshot() { return new List<LogLine>(_view); }

        /// Thêm các dòng log mới; trả về số dòng khớp bộ lọc (đã vào View).
        public int Add(IList<string> raw)
        {
            int added = 0;
            foreach (var t in raw)
            {
                var l = new LogLine { Seq = ++_seq, Text = t, Level = LogLevels.Detect(t) };
                _all.Add(l);
                if (_filter.Matches(l)) { _view.Add(l); added++; }
            }
            Trim();
            return added;
        }

        /// Thêm dòng nhận từ `tail`. Dòng bắt đầu bằng "tail: " là thông báo của chính tail (không mở được file, file bị xoay vòng,
        /// thiếu quyền…) chứ không phải nội dung log → đánh dấu là dòng hệ thống (luôn hiện, không bị lọc, không tô màu lỗi).
        /// Trả về số dòng thêm vào View.
        public int AddFromTail(IList<string> raw)
        {
            int added = 0;
            var run = new List<string>();
            foreach (var t in raw)
            {
                if (t.StartsWith("tail: ")) { if (run.Count > 0) { added += Add(run); run.Clear(); } AddSystem(t); added++; }
                else run.Add(t);
            }
            if (run.Count > 0) added += Add(run);
            return added;
        }

        public void AddSystem(string text)
        {
            var l = new LogLine { Seq = ++_seq, Text = text, System = true };
            _all.Add(l); _view.Add(l);
            Trim();
        }

        void Trim()
        {
            if (_all.Count <= MaxLines) return;
            // Cắt dư thêm 10% một lần để không phải cắt ở MỖI dòng mới (RemoveRange đầu danh sách là O(n)).
            int drop = _all.Count - MaxLines + Math.Max(1, MaxLines / 10);
            _all.RemoveRange(0, drop);
            long firstSeq = _all[0].Seq;
            int vd = 0;
            while (vd < _view.Count && _view[vd].Seq < firstSeq) vd++;
            if (vd > 0) _view.RemoveRange(0, vd);
        }

        /// Đổi bộ lọc → dựng lại View từ toàn bộ dòng đang giữ. Trả về thông báo lỗi regex (nếu có).
        public string SetFilter(LogFilter f)
        {
            _filter = f ?? new LogFilter();
            var err = _filter.Compile();
            var v = new List<LogLine>();
            foreach (var l in _all) if (_filter.Matches(l)) v.Add(l);
            _view = v;
            return err;
        }

        public void Clear() { _all.Clear(); _view.Clear(); }
    }

    // ================= Dựng lệnh tail an toàn =================

    public static class LogCommand
    {
        public const int MaxInitial = 100000;

        /// Bọc chuỗi trong nháy đơn, an toàn với MỌI ký tự (kể cả ' " $ ` \ ; & | và khoảng trắng).
        public static string Quote(string s) { return "'" + s.Replace("'", "'\\''") + "'"; }

        // "~" và "~/x": shell KHÔNG bung ~ bên trong nháy nên phải tự thay bằng "$HOME" (đặt ngoài nháy).
        static string PathExpr(string path)
        {
            if (path == "~") return "\"$HOME\"";
            if (path.StartsWith("~/")) return "\"$HOME\"/" + Quote(path.Substring(2));
            return Quote(path);
        }

        /// Dựng lệnh chạy trên server. Ném ArgumentException với đường dẫn/số dòng không hợp lệ.
        ///
        /// Thiết kế chống tiến trình `tail` mồ côi: kênh SSH không có PTY, nên khi app đóng/rớt mạng thì `tail -F` của
        /// một file log IM LẶNG sẽ không bao giờ chết (nó chỉ chết khi ghi ra và dính SIGPIPE) → mở tab vài chục lần là
        /// server đầy tiến trình thừa. Vì vậy chạy `tail` nền và để `cat` giữ stdin của kênh: kênh đóng → `cat` nhận EOF
        /// → kill `tail`. (Script truyền qua `sh -c` chứ KHÔNG qua pipe vào sh, vì pipe sẽ chiếm mất stdin.)
        public static string Build(string path, int initialLines)
        {
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Chưa nhập đường dẫn file log.");
            if (path.IndexOfAny(new[] { '\n', '\r', '\0' }) >= 0) throw new ArgumentException("Đường dẫn không được chứa ký tự xuống dòng.");
            if (path.Length > 4096) throw new ArgumentException("Đường dẫn quá dài.");
            if (initialLines < 0 || initialLines > MaxInitial) throw new ArgumentException("Số dòng ban đầu phải từ 0 đến " + MaxInitial + ".");

            // `--` chặn đường dẫn bắt đầu bằng '-' bị hiểu thành tùy chọn của tail
            return WrapFollow("tail -n " + initialLines + " -F -- " + PathExpr(path.Trim()) + " 2>&1");
        }

        /// Bọc MỘT lệnh "theo dõi liên tục" (tail -F, docker logs -f…) sao cho kênh SSH đóng thì lệnh đó cũng bị kill — chống tiến trình mồ côi.
        /// Lệnh phải tự an toàn (đã quote/kiểm tra); hàm này chỉ thêm phần chạy nền + cat giữ stdin + kill.
        public static string WrapFollow(string followCommand)
        {
            var script = string.Join("\n", new[] {
                followCommand + " &",
                "TP=$!",
                "cat >/dev/null",
                "kill $TP 2>/dev/null",
                ""
            });
            return "sh -c " + Quote(script);
        }
    }

    // ================= Đường dẫn gần đây =================

    public static class LogPathStore
    {
        /// Các file log hay gặp — gợi ý sẵn trong ô đường dẫn.
        public static readonly string[] Presets = {
            "/var/log/syslog", "/var/log/messages", "/var/log/auth.log", "/var/log/secure", "/var/log/kern.log",
            "/var/log/nginx/error.log", "/var/log/nginx/access.log", "/var/log/apache2/error.log", "/var/log/httpd/error_log",
            "/var/log/mysql/error.log", "/var/log/postgresql/postgresql.log", "/var/log/dpkg.log", "/var/log/cron"
        };

        public const int MaxRecent = 12;

        static string DefaultPath { get { return Path.Combine(HostStore.Dir, "logpaths.json"); } }

        static Dictionary<string, List<string>> Read(string path)
        {
            try
            {
                if (!File.Exists(path)) return new Dictionary<string, List<string>>();
                return JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(File.ReadAllText(path, Encoding.UTF8))
                       ?? new Dictionary<string, List<string>>();
            }
            catch { return new Dictionary<string, List<string>>(); }     // file hỏng → coi như chưa có, không làm app lỗi
        }

        public static List<string> Recent(string hostId, string file = null)
        {
            List<string> l;
            return Read(file ?? DefaultPath).TryGetValue(hostId ?? "", out l) ? l : new List<string>();
        }

        /// Ghi nhớ đường dẫn vừa dùng: đưa lên đầu, bỏ trùng, giữ tối đa MaxRecent.
        public static void Add(string hostId, string logPath, string file = null)
        {
            if (string.IsNullOrWhiteSpace(logPath)) return;
            file = file ?? DefaultPath;
            var all = Read(file);
            List<string> l;
            if (!all.TryGetValue(hostId ?? "", out l)) { l = new List<string>(); all[hostId ?? ""] = l; }
            l.RemoveAll(x => x == logPath);
            l.Insert(0, logPath);
            if (l.Count > MaxRecent) l.RemoveRange(MaxRecent, l.Count - MaxRecent);
            try
            {
                var dir = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(file, JsonConvert.SerializeObject(all, Formatting.Indented), Encoding.UTF8);
            }
            catch { /* không ghi được (thư mục chỉ đọc) thì thôi — chỉ mất gợi ý */ }
        }
    }
}
