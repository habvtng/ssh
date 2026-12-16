// Lõi giả lập terminal VT100/xterm: nhận byte thô từ SSH, dựng lưới ký tự để vẽ.
// CỐ Ý không tham chiếu WinForms/System.Drawing → compile được cho cả net45 (app) lẫn
// net8 (project test chạy trên máy dev), nhờ vậy parser escape sequence test được headless.
using System;
using System.Collections.Generic;
using System.Text;

namespace TreSSH.Term
{
    public struct Cell
    {
        public char Ch;
        public int Fg;      // 0xRRGGBB, hoặc -1 = màu mặc định
        public int Bg;
        public byte Attr;   // cờ bit, xem CellAttr

        public static Cell Blank(int fg, int bg, byte attr)
        {
            return new Cell { Ch = ' ', Fg = fg, Bg = bg, Attr = attr };
        }
    }

    [Flags]
    public enum CellAttr : byte
    {
        None = 0,
        Bold = 1,
        Underline = 2,
        Inverse = 4,
        Italic = 8,
        Dim = 16,
    }

    /// Lưới ký tự + con trỏ + scrollback. Feed() nạp byte, phần vẽ đọc Line().
    public class TerminalScreen
    {
        public const int DefaultColor = -1;

        public int Cols { get; private set; }
        public int Rows { get; private set; }
        public int CursorX, CursorY;
        public bool CursorVisible = true;
        /// DECCKM (CSI ?1h): vim/less/tmux muốn phím mũi tên dạng ESC O A thay vì ESC [ A.
        public bool AppCursorKeys;
        /// CSI ?2004h: shell/vim muốn đoạn dán được bọc ESC[200~ ... ESC[201~ (tránh chạy lệnh dán dở).
        public bool BracketedPaste;
        public string Title = "";
        /// Tăng mỗi lần nội dung đổi — view dựa vào đây để biết có cần vẽ lại không.
        public long Revision { get; private set; }

        Cell[] _cells;                      // Rows*Cols, dòng hiện hành
        readonly List<Cell[]> _scroll = new List<Cell[]>();   // lịch sử cuộn
        public int ScrollbackLimit = 5000;

        // Màn phụ (alt screen) cho vim/htop/less.
        Cell[] _mainSaved;
        int _mainCurX, _mainCurY;
        public bool AltScreen { get; private set; }

        // Thuộc tính vẽ hiện hành
        int _fg = DefaultColor, _bg = DefaultColor;
        byte _attr;

        // Vùng cuộn (DECSTBM), 0-based, bao gồm cả hai đầu
        int _top, _bottom;

        bool _wrapPending;      // đã chạm mép phải, ký tự kế tiếp mới xuống dòng
        bool _autoWrap = true;
        int _savedX, _savedY;

        public TerminalScreen(int cols, int rows)
        {
            Cols = Math.Max(1, cols);
            Rows = Math.Max(1, rows);
            _cells = NewBuffer(Cols, Rows);
            _top = 0; _bottom = Rows - 1;
        }

        Cell[] NewBuffer(int cols, int rows)
        {
            var b = new Cell[cols * rows];
            for (int i = 0; i < b.Length; i++) b[i] = Cell.Blank(DefaultColor, DefaultColor, 0);
            return b;
        }

        // ---------- Đọc để vẽ ----------

        public int ScrollbackCount { get { return _scroll.Count; } }

        /// row < 0 → lấy từ scrollback (-1 là dòng vừa trôi lên gần nhất).
        public Cell[] Line(int row)
        {
            if (row < 0)
            {
                int idx = _scroll.Count + row;
                if (idx < 0 || idx >= _scroll.Count) return NewBuffer(Cols, 1);
                return _scroll[idx];
            }
            if (row >= Rows) return NewBuffer(Cols, 1);
            var outp = new Cell[Cols];
            Array.Copy(_cells, row * Cols, outp, 0, Cols);
            return outp;
        }

        /// Toàn bộ text đang hiển thị. Dòng nối bằng '\n' cố định (không theo hệ điều hành) để kết quả giống nhau mọi nền tảng.
        public string GetText(bool includeScrollback = false)
        {
            var sb = new StringBuilder();
            if (includeScrollback)
                foreach (var l in _scroll) sb.Append(LineText(l)).Append('\n');
            for (int y = 0; y < Rows; y++) sb.Append(LineText(Line(y))).Append('\n');
            return sb.ToString().TrimEnd('\r', '\n');
        }

        static string LineText(Cell[] line)
        {
            var sb = new StringBuilder(line.Length);
            foreach (var c in line) sb.Append(c.Ch == '\0' ? ' ' : c.Ch);
            return sb.ToString().TrimEnd();
        }

        // ---------- Thay đổi kích thước ----------

        public void Resize(int cols, int rows)
        {
            cols = Math.Max(1, cols); rows = Math.Max(1, rows);
            if (cols == Cols && rows == Rows) return;

            var nb = NewBuffer(cols, rows);
            int copyRows = Math.Min(rows, Rows), copyCols = Math.Min(cols, Cols);
            // Giữ phần dưới màn hình (chỗ có prompt) khi thu nhỏ chiều cao.
            int srcStart = Rows - copyRows, dstStart = rows - copyRows;
            for (int y = 0; y < copyRows; y++)
                for (int x = 0; x < copyCols; x++)
                    nb[(dstStart + y) * cols + x] = _cells[(srcStart + y) * Cols + x];

            _cells = nb;
            CursorX = Math.Min(CursorX, cols - 1);
            CursorY = Math.Min(Math.Max(0, CursorY - srcStart + dstStart), rows - 1);
            Cols = cols; Rows = rows;
            _top = 0; _bottom = rows - 1;
            _wrapPending = false;
            Revision++;
        }

        // ---------- Nạp dữ liệu ----------

        enum State { Ground, Esc, Csi, Osc, OscEsc, Charset }
        State _state = State.Ground;
        readonly StringBuilder _params = new StringBuilder();
        readonly StringBuilder _osc = new StringBuilder();
        // Bộ giải mã UTF-8 tăng dần: byte của một ký tự có thể đến tách làm nhiều gói.
        readonly Decoder _utf8 = new UTF8Encoding(false).GetDecoder();
        readonly char[] _chbuf = new char[8];

        public void Feed(byte[] data, int len)
        {
            for (int i = 0; i < len; i++) FeedByte(data[i]);
            Revision++;
        }
        public void Feed(string s) { var b = Encoding.UTF8.GetBytes(s); Feed(b, b.Length); }

        void FeedByte(byte b)
        {
            switch (_state)
            {
                case State.Ground:
                    if (b == 0x1b) { _state = State.Esc; return; }
                    if (b < 0x20) { Control(b); return; }
                    PutByte(b);
                    return;

                case State.Esc:
                    if (b == '[') { _params.Length = 0; _state = State.Csi; return; }
                    if (b == ']') { _osc.Length = 0; _state = State.Osc; return; }
                    if (b == '(' || b == ')' || b == '*' || b == '+') { _state = State.Charset; return; }
                    _state = State.Ground;
                    switch ((char)b)
                    {
                        case 'M': ReverseIndex(); break;      // cuộn ngược khi ở đỉnh
                        case 'D': Index(); break;
                        case 'E': Index(); CursorX = 0; break;
                        case '7': _savedX = CursorX; _savedY = CursorY; break;
                        case '8': CursorX = _savedX; CursorY = _savedY; break;
                        case 'c': HardReset(); break;
                    }
                    return;

                case State.Charset:
                    _state = State.Ground;   // bỏ qua chọn bộ ký tự G0/G1
                    return;

                case State.Csi:
                    if (b >= 0x40 && b <= 0x7e) { Csi((char)b, _params.ToString()); _state = State.Ground; }
                    else _params.Append((char)b);
                    return;

                case State.Osc:
                    if (b == 0x07) { Osc(_osc.ToString()); _state = State.Ground; return; }
                    if (b == 0x1b) { _state = State.OscEsc; return; }
                    _osc.Append((char)b);
                    return;

                case State.OscEsc:
                    // ESC \ = kết thúc OSC (string terminator)
                    Osc(_osc.ToString());
                    _state = State.Ground;
                    return;
            }
        }

        void PutByte(byte b)
        {
            int n = _utf8.GetChars(new[] { b }, 0, 1, _chbuf, 0);
            for (int i = 0; i < n; i++) PutChar(_chbuf[i]);
        }

        void PutChar(char ch)
        {
            if (_wrapPending && _autoWrap)
            {
                CursorX = 0;
                Index();
                _wrapPending = false;
            }
            if (CursorX >= Cols) { CursorX = Cols - 1; }
            int idx = CursorY * Cols + CursorX;
            if (idx >= 0 && idx < _cells.Length)
                _cells[idx] = new Cell { Ch = ch, Fg = _fg, Bg = _bg, Attr = _attr };

            if (CursorX == Cols - 1) _wrapPending = true;
            else CursorX++;
        }

        void Control(byte b)
        {
            switch (b)
            {
                case 0x08: // BS
                    if (_wrapPending) _wrapPending = false;
                    else if (CursorX > 0) CursorX--;
                    break;
                case 0x09: // TAB
                    CursorX = Math.Min(Cols - 1, (CursorX / 8 + 1) * 8);
                    _wrapPending = false;
                    break;
                case 0x0a: case 0x0b: case 0x0c: // LF
                    Index(); _wrapPending = false; break;
                case 0x0d: // CR
                    CursorX = 0; _wrapPending = false; break;
            }
        }

        /// Xuống dòng; chạm đáy vùng cuộn thì cuộn màn hình lên.
        void Index()
        {
            if (CursorY == _bottom) ScrollUp(1);
            else if (CursorY < Rows - 1) CursorY++;
        }

        void ReverseIndex()
        {
            if (CursorY == _top) ScrollDown(1);
            else if (CursorY > 0) CursorY--;
        }

        void ScrollUp(int n)
        {
            for (int k = 0; k < n; k++)
            {
                // Chỉ dòng của màn chính mới vào scrollback (alt screen thì bỏ).
                if (!AltScreen && _top == 0)
                {
                    var first = new Cell[Cols];
                    Array.Copy(_cells, _top * Cols, first, 0, Cols);
                    _scroll.Add(first);
                    if (_scroll.Count > ScrollbackLimit) _scroll.RemoveAt(0);
                }
                for (int y = _top; y < _bottom; y++)
                    Array.Copy(_cells, (y + 1) * Cols, _cells, y * Cols, Cols);
                ClearLine(_bottom);
            }
        }

        void ScrollDown(int n)
        {
            for (int k = 0; k < n; k++)
            {
                for (int y = _bottom; y > _top; y--)
                    Array.Copy(_cells, (y - 1) * Cols, _cells, y * Cols, Cols);
                ClearLine(_top);
            }
        }

        void ClearLine(int y)
        {
            for (int x = 0; x < Cols; x++) _cells[y * Cols + x] = Cell.Blank(_fg, _bg, 0);
        }

        // ---------- CSI ----------

        static int[] ParseParams(string s, out bool question)
        {
            question = s.StartsWith("?");
            if (question) s = s.Substring(1);
            s = s.TrimStart('>', '!');
            if (s.Length == 0) return new int[0];
            var parts = s.Split(';');
            var outp = new int[parts.Length];
            for (int i = 0; i < parts.Length; i++)
            {
                int v;
                // ':' dùng cho sub-param (vd 38:2::r:g:b) — lấy phần đầu.
                var p = parts[i].Split(':')[0];
                outp[i] = int.TryParse(p, out v) ? v : 0;
            }
            return outp;
        }

        static int P(int[] p, int i, int def) { return i < p.Length && p[i] > 0 ? p[i] : def; }

        void Csi(char final, string raw)
        {
            bool q;
            var p = ParseParams(raw, out q);
            _wrapPending = false;

            switch (final)
            {
                case 'A': CursorY = Math.Max(_top, CursorY - P(p, 0, 1)); break;
                case 'B': CursorY = Math.Min(_bottom, CursorY + P(p, 0, 1)); break;
                case 'C': CursorX = Math.Min(Cols - 1, CursorX + P(p, 0, 1)); break;
                case 'D': CursorX = Math.Max(0, CursorX - P(p, 0, 1)); break;
                case 'E': CursorY = Math.Min(_bottom, CursorY + P(p, 0, 1)); CursorX = 0; break;
                case 'F': CursorY = Math.Max(_top, CursorY - P(p, 0, 1)); CursorX = 0; break;
                case 'G': case '`': CursorX = Clamp(P(p, 0, 1) - 1, 0, Cols - 1); break;
                case 'd': CursorY = Clamp(P(p, 0, 1) - 1, 0, Rows - 1); break;
                case 'H': case 'f':
                    CursorY = Clamp(P(p, 0, 1) - 1, 0, Rows - 1);
                    CursorX = Clamp(P(p, 1, 1) - 1, 0, Cols - 1);
                    break;
                case 'J': EraseDisplay(p.Length > 0 ? p[0] : 0); break;
                case 'K': EraseLine(p.Length > 0 ? p[0] : 0); break;
                case 'L': if (InScrollRegion()) InsertLines(P(p, 0, 1)); break;
                case 'M': if (InScrollRegion()) DeleteLines(P(p, 0, 1)); break;
                case 'P': DeleteChars(P(p, 0, 1)); break;
                case '@': InsertChars(P(p, 0, 1)); break;
                case 'X': EraseChars(P(p, 0, 1)); break;
                case 'S': ScrollUp(P(p, 0, 1)); break;
                case 'T': ScrollDown(P(p, 0, 1)); break;
                case 'm': Sgr(p); break;
                case 'r':
                    _top = Clamp(P(p, 0, 1) - 1, 0, Rows - 1);
                    _bottom = Clamp(P(p, 1, Rows) - 1, _top, Rows - 1);
                    CursorX = 0; CursorY = _top;
                    break;
                case 's': _savedX = CursorX; _savedY = CursorY; break;
                case 'u': CursorX = _savedX; CursorY = _savedY; break;
                case 'h': SetMode(p, q, true); break;
                case 'l': SetMode(p, q, false); break;
            }
        }

        bool InScrollRegion() { return CursorY >= _top && CursorY <= _bottom; }
        static int Clamp(int v, int lo, int hi) { return v < lo ? lo : (v > hi ? hi : v); }

        void SetMode(int[] p, bool question, bool on)
        {
            if (!question) return;
            foreach (var mode in p)
            {
                switch (mode)
                {
                    case 1: AppCursorKeys = on; break;
                    case 7: _autoWrap = on; break;
                    case 2004: BracketedPaste = on; break;
                    case 25: CursorVisible = on; break;
                    case 1049: case 1047: case 47: SetAltScreen(on); break;
                }
            }
        }

        void SetAltScreen(bool on)
        {
            if (on == AltScreen) return;
            if (on)
            {
                _mainSaved = _cells;
                _mainCurX = CursorX; _mainCurY = CursorY;
                _cells = NewBuffer(Cols, Rows);
                CursorX = CursorY = 0;
                AltScreen = true;
            }
            else
            {
                if (_mainSaved != null && _mainSaved.Length == Cols * Rows) _cells = _mainSaved;
                else _cells = NewBuffer(Cols, Rows);
                CursorX = Math.Min(_mainCurX, Cols - 1);
                CursorY = Math.Min(_mainCurY, Rows - 1);
                AltScreen = false;
            }
            _top = 0; _bottom = Rows - 1;
        }

        void EraseDisplay(int mode)
        {
            if (mode == 2 || mode == 3)
            {
                for (int y = 0; y < Rows; y++) ClearLine(y);
                if (mode == 3) _scroll.Clear();
                return;
            }
            if (mode == 0)
            {
                EraseLine(0);
                for (int y = CursorY + 1; y < Rows; y++) ClearLine(y);
            }
            else if (mode == 1)
            {
                EraseLine(1);
                for (int y = 0; y < CursorY; y++) ClearLine(y);
            }
        }

        void EraseLine(int mode)
        {
            int from = 0, to = Cols - 1;
            if (mode == 0) from = CursorX;
            else if (mode == 1) to = CursorX;
            for (int x = from; x <= to && x < Cols; x++)
                _cells[CursorY * Cols + x] = Cell.Blank(_fg, _bg, 0);
        }

        void EraseChars(int n)
        {
            for (int x = CursorX; x < Math.Min(Cols, CursorX + n); x++)
                _cells[CursorY * Cols + x] = Cell.Blank(_fg, _bg, 0);
        }

        void InsertLines(int n)
        {
            for (int k = 0; k < n; k++)
            {
                for (int y = _bottom; y > CursorY; y--)
                    Array.Copy(_cells, (y - 1) * Cols, _cells, y * Cols, Cols);
                ClearLine(CursorY);
            }
        }

        void DeleteLines(int n)
        {
            for (int k = 0; k < n; k++)
            {
                for (int y = CursorY; y < _bottom; y++)
                    Array.Copy(_cells, (y + 1) * Cols, _cells, y * Cols, Cols);
                ClearLine(_bottom);
            }
        }

        void DeleteChars(int n)
        {
            int row = CursorY * Cols;
            for (int x = CursorX; x < Cols; x++)
            {
                int src = x + n;
                _cells[row + x] = src < Cols ? _cells[row + src] : Cell.Blank(_fg, _bg, 0);
            }
        }

        void InsertChars(int n)
        {
            int row = CursorY * Cols;
            for (int x = Cols - 1; x >= CursorX; x--)
            {
                int src = x - n;
                _cells[row + x] = src >= CursorX ? _cells[row + src] : Cell.Blank(_fg, _bg, 0);
            }
        }

        // ---------- Màu sắc ----------

        void Sgr(int[] p)
        {
            if (p.Length == 0) { _fg = _bg = DefaultColor; _attr = 0; return; }
            for (int i = 0; i < p.Length; i++)
            {
                int c = p[i];
                switch (c)
                {
                    case 0: _fg = _bg = DefaultColor; _attr = 0; break;
                    case 1: _attr |= (byte)CellAttr.Bold; break;
                    case 2: _attr |= (byte)CellAttr.Dim; break;
                    case 3: _attr |= (byte)CellAttr.Italic; break;
                    case 4: _attr |= (byte)CellAttr.Underline; break;
                    case 7: _attr |= (byte)CellAttr.Inverse; break;
                    case 22: _attr &= unchecked((byte)~(byte)(CellAttr.Bold | CellAttr.Dim)); break;
                    case 23: _attr &= unchecked((byte)~(byte)CellAttr.Italic); break;
                    case 24: _attr &= unchecked((byte)~(byte)CellAttr.Underline); break;
                    case 27: _attr &= unchecked((byte)~(byte)CellAttr.Inverse); break;
                    case 39: _fg = DefaultColor; break;
                    case 49: _bg = DefaultColor; break;
                    case 38: case 48:
                        {
                            int color;
                            int used = ReadExtendedColor(p, i, out color);
                            if (used > 0) { if (c == 38) _fg = color; else _bg = color; i += used; }
                            break;
                        }
                    default:
                        if (c >= 30 && c <= 37) _fg = Palette[c - 30];
                        else if (c >= 40 && c <= 47) _bg = Palette[c - 40];
                        else if (c >= 90 && c <= 97) _fg = Palette[c - 90 + 8];
                        else if (c >= 100 && c <= 107) _bg = Palette[c - 100 + 8];
                        break;
                }
            }
        }

        // 38;5;n (bảng 256) hoặc 38;2;r;g;b (truecolor). Trả về số tham số đã dùng thêm.
        static int ReadExtendedColor(int[] p, int i, out int color)
        {
            color = DefaultColor;
            if (i + 1 >= p.Length) return 0;
            if (p[i + 1] == 5 && i + 2 < p.Length) { color = Xterm256(p[i + 2]); return 2; }
            if (p[i + 1] == 2 && i + 4 < p.Length)
            {
                color = (p[i + 2] << 16) | (p[i + 3] << 8) | p[i + 4];
                return 4;
            }
            return 0;
        }

        /// 16 màu ANSI cơ bản (tông tối kiểu terminal hiện đại).
        public static readonly int[] Palette = {
            0x000000, 0xCC3131, 0x2FBF3F, 0xC9A227, 0x3B7DD8, 0xA347BA, 0x00A0A0, 0xC7C7C7,
            0x6E6E6E, 0xFF5C57, 0x5AF78E, 0xF3F99D, 0x57C7FF, 0xD57BFF, 0x9AEDFE, 0xFFFFFF,
        };

        /// Đặt 16 màu ANSI (theme terminal). Mảng dùng chung cho mọi màn hình nên theme là cài đặt TOÀN APP.
        public static void SetPalette(int[] ansi)
        {
            if (ansi == null || ansi.Length < 16) return;
            for (int i = 0; i < 16; i++) Palette[i] = ansi[i];
        }

        /// Đổi các ô đã in bằng màu ANSI cũ sang màu mới (khớp đúng giá trị RGB cũ) — để đổi theme thì chữ đã có trên màn
        /// và trong lịch sử cuộn cũng đổi màu theo, không chỉ chữ in sau đó. Gọi trong lock(Screen).
        public void RemapColors(int[] oldPal, int[] newPal)
        {
            var map = new System.Collections.Generic.Dictionary<int, int>();
            for (int i = 0; i < 16; i++) if (oldPal[i] != newPal[i] && !map.ContainsKey(oldPal[i])) map[oldPal[i]] = newPal[i];
            if (map.Count == 0) return;
            Action<Cell[]> fix = arr =>
            {
                for (int i = 0; i < arr.Length; i++)
                {
                    var c = arr[i]; int v;
                    bool ch = false;
                    if (c.Fg >= 0 && map.TryGetValue(c.Fg, out v)) { c.Fg = v; ch = true; }
                    if (c.Bg >= 0 && map.TryGetValue(c.Bg, out v)) { c.Bg = v; ch = true; }
                    if (ch) arr[i] = c;
                }
            };
            fix(_cells);
            if (_mainSaved != null) fix(_mainSaved);
            foreach (var l in _scroll) fix(l);
            int nv;
            if (_fg >= 0 && map.TryGetValue(_fg, out nv)) _fg = nv;
            if (_bg >= 0 && map.TryGetValue(_bg, out nv)) _bg = nv;
            Revision++;
        }

        public static int Xterm256(int n)
        {
            if (n < 16) return Palette[n];
            if (n < 232)
            {
                n -= 16;
                int[] steps = { 0, 95, 135, 175, 215, 255 };
                return (steps[(n / 36) % 6] << 16) | (steps[(n / 6) % 6] << 8) | steps[n % 6];
            }
            int g = 8 + (n - 232) * 10;
            return (g << 16) | (g << 8) | g;
        }

        // ---------- OSC / reset ----------

        void Osc(string s)
        {
            // "0;title" hoặc "2;title" = đặt tiêu đề cửa sổ
            int sep = s.IndexOf(';');
            if (sep <= 0) return;
            var code = s.Substring(0, sep);
            if (code == "0" || code == "2") Title = s.Substring(sep + 1);
        }

        public void HardReset()
        {
            _cells = NewBuffer(Cols, Rows);
            _scroll.Clear();
            CursorX = CursorY = 0;
            _fg = _bg = DefaultColor; _attr = 0;
            _top = 0; _bottom = Rows - 1;
            _autoWrap = true; CursorVisible = true; _wrapPending = false;
            AppCursorKeys = false; BracketedPaste = false;
            AltScreen = false; _mainSaved = null;
            Revision++;
        }
    }
}
