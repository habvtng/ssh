// Control WinForms vẽ TerminalScreen: lưới ký tự có màu, con trỏ, cuộn lại lịch sử,
// chọn–copy bằng chuột, dán, và đổi phím bấm thành chuỗi byte gửi lên SSH.
using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace TreSSH.Term
{
    public class TerminalView : Control
    {
        public TerminalScreen Screen { get; private set; }

        /// Người dùng gõ phím / dán → byte cần gửi lên server.
        public event Action<byte[]> UserInput;
        /// Số cột/dòng đổi do cửa sổ co giãn → báo server (window-change).
        public event Action<int, int> GridResized;

        // Màu nền/chữ mặc định, con trỏ, vùng chọn — lấy từ bảng màu terminal đang chọn (Cài đặt → Giao diện).
        Color DefFg = Color.FromArgb(0xD8, 0xD8, 0xD8);
        Color DefBg = Color.FromArgb(0x16, 0x16, 0x1A);
        Color SelBg = Color.FromArgb(0x3A, 0x5A, 0x8C);
        Color CurC = Color.FromArgb(0xD8, 0xD8, 0xD8);
        int[] _pal;                      // bảng ANSI mà các ô trên màn hình này đang dùng (để đổi màu chữ đã in khi đổi theme)

        Font _font, _fontBold;
        int _cw = 8, _ch = 16;
        int _scrollOffset;               // số dòng đang cuộn ngược lên (0 = bám đáy)
        long _paintedRevision = -1;
        readonly Timer _tick = new Timer { Interval = 33 };

        // Vùng chọn, toạ độ tuyệt đối: dòng = ScrollbackCount + hàng trên màn.
        bool _selecting, _hasSel;
        int _selAx, _selAy, _selBx, _selBy;

        public TerminalView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable |
                     ControlStyles.ResizeRedraw, true);
            TabStop = true;
            LoadTheme(ThemeManager.Terminal);
            BackColor = DefBg;
            Cursor = Cursors.IBeam;
            SetFont(11f);
            Screen = new TerminalScreen(80, 24);

            // Luồng SSH chỉ đổi Screen; timer này (UI thread) vẽ lại khi nội dung đổi.
            _tick.Tick += (s, e) =>
            {
                long rev;
                lock (Screen) rev = Screen.Revision;
                if (rev != _paintedRevision) { Invalidate(); }
            };
            _tick.Start();
            ThemeManager.TerminalChanged += OnThemeChanged;
        }

        static Color Rgb(int v) { return Color.FromArgb(0xFF, (v >> 16) & 0xFF, (v >> 8) & 0xFF, v & 0xFF); }

        void LoadTheme(TerminalTheme t)
        {
            DefFg = Rgb(t.Foreground); DefBg = Rgb(t.Background); SelBg = Rgb(t.Selection); CurC = Rgb(t.Cursor);
            _pal = (int[])t.Ansi.Clone();
        }

        /// Đổi bảng màu: nền/chữ/con trỏ/vùng chọn đổi ngay, chữ đã in bằng màu ANSI cũng đổi theo (kể cả lịch sử cuộn).
        void OnThemeChanged(TerminalTheme t)
        {
            var old = _pal;
            LoadTheme(t);
            if (old != null && Screen != null) lock (Screen) Screen.RemapColors(old, _pal);
            BackColor = DefBg;
            Invalidate();
        }

        /// Màu nền hiện tại (test/kiểm tra).
        internal Color CurrentBackground { get { return DefBg; } }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { ThemeManager.TerminalChanged -= OnThemeChanged; }
            if (disposing) { _tick.Stop(); _tick.Dispose(); if (_font != null) _font.Dispose(); if (_fontBold != null) _fontBold.Dispose(); }
            base.Dispose(disposing);
        }

        // ---------- Font & kích thước ----------

        void SetFont(float size)
        {
            if (_font != null) _font.Dispose();
            if (_fontBold != null) _fontBold.Dispose();
            string name = FontFamily.Families.Any(f => f.Name == "Consolas") ? "Consolas" : "Courier New";
            _font = new Font(name, size, FontStyle.Regular, GraphicsUnit.Point);
            _fontBold = new Font(name, size, FontStyle.Bold, GraphicsUnit.Point);
            using (var g = CreateGraphics())
            {
                var sz = TextRenderer.MeasureText(g, new string('M', 20), _font,
                    new Size(int.MaxValue, int.MaxValue), Flags);
                _cw = Math.Max(1, (int)Math.Round(sz.Width / 20.0));
                _ch = Math.Max(1, sz.Height);
            }
        }

        static readonly TextFormatFlags Flags =
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.Left |
            TextFormatFlags.Top | TextFormatFlags.NoClipping;

        public int Columns { get { return Math.Max(2, ClientSize.Width / _cw); } }
        public int RowsCount { get { return Math.Max(1, ClientSize.Height / _ch); } }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (Screen == null || ClientSize.Width < _cw || ClientSize.Height < _ch) return;
            int c = Columns, r = RowsCount;
            bool changed;
            lock (Screen)
            {
                changed = c != Screen.Cols || r != Screen.Rows;
                if (changed) Screen.Resize(c, r);
            }
            if (changed)
            {
                _scrollOffset = 0; _hasSel = false;
                var h = GridResized; if (h != null) h(c, r);
            }
        }

        /// Đổi cỡ chữ (Ctrl + lăn chuột) rồi tính lại lưới.
        void Zoom(int delta)
        {
            float size = Math.Max(7f, Math.Min(28f, _font.SizeInPoints + delta));
            SetFont(size);
            OnResize(EventArgs.Empty);
            Invalidate();
        }

        // ---------- Vẽ ----------

        static Color FromRgb(int rgb) { return Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(DefBg);

            lock (Screen)
            {
                _paintedRevision = Screen.Revision;
                int sb = Screen.ScrollbackCount;
                if (_scrollOffset > sb) _scrollOffset = sb;

                for (int r = 0; r < Screen.Rows; r++)
                {
                    int abs = sb - _scrollOffset + r;
                    var line = abs < sb ? Screen.Line(abs - sb) : Screen.Line(abs - sb);
                    DrawLine(g, line, r, abs);
                }

                // Con trỏ: khối đặc khi có focus, khung rỗng khi mất focus; ẩn khi đang xem lịch sử.
                if (_scrollOffset == 0 && Screen.CursorVisible)
                {
                    var rc = new Rectangle(Screen.CursorX * _cw, Screen.CursorY * _ch, _cw, _ch);
                    if (Focused) { using (var br = new SolidBrush(Color.FromArgb(200, CurC))) g.FillRectangle(br, rc); }
                    else { using (var pen = new Pen(CurC)) g.DrawRectangle(pen, rc.X, rc.Y, rc.Width - 1, rc.Height - 1); }
                    if (Focused && Screen.CursorX < Screen.Cols)
                    {
                        var c = Screen.Line(Screen.CursorY)[Screen.CursorX];
                        if (c.Ch > ' ')
                            TextRenderer.DrawText(g, c.Ch.ToString(), _font, new Point(rc.X, rc.Y), DefBg, Flags);
                    }
                }
            }
        }

        void DrawLine(Graphics g, Cell[] line, int row, int absRow)
        {
            int y = row * _ch;
            int x = 0;
            while (x < line.Length)
            {
                // Gom một đoạn liên tiếp cùng màu/thuộc tính/trạng thái chọn để vẽ một lần.
                var c0 = line[x];
                bool sel0 = IsSelected(x, absRow);
                int end = x + 1;
                while (end < line.Length && SameStyle(line[end], c0) && IsSelected(end, absRow) == sel0) end++;

                bool inverse = (c0.Attr & (byte)CellAttr.Inverse) != 0;
                Color fg = c0.Fg == TerminalScreen.DefaultColor ? DefFg : FromRgb(c0.Fg);
                Color bg = c0.Bg == TerminalScreen.DefaultColor ? DefBg : FromRgb(c0.Bg);
                if (inverse) { var t = fg; fg = bg; bg = t; }
                if (sel0) bg = SelBg;
                if ((c0.Attr & (byte)CellAttr.Dim) != 0) fg = Blend(fg, bg, 0.5);

                var rc = new Rectangle(x * _cw, y, (end - x) * _cw, _ch);
                if (bg != DefBg) { using (var br = new SolidBrush(bg)) g.FillRectangle(br, rc); }

                var sb = new StringBuilder(end - x);
                bool any = false;
                for (int i = x; i < end; i++) { char ch = line[i].Ch == '\0' ? ' ' : line[i].Ch; sb.Append(ch); if (ch != ' ') any = true; }
                if (any)
                {
                    bool bold = (c0.Attr & (byte)CellAttr.Bold) != 0;
                    TextRenderer.DrawText(g, sb.ToString(), bold ? _fontBold : _font, new Point(rc.X, y), fg, Flags);
                }
                if ((c0.Attr & (byte)CellAttr.Underline) != 0)
                    using (var pen = new Pen(fg)) g.DrawLine(pen, rc.Left, y + _ch - 2, rc.Right, y + _ch - 2);
                x = end;
            }
        }

        static bool SameStyle(Cell a, Cell b) { return a.Fg == b.Fg && a.Bg == b.Bg && a.Attr == b.Attr; }
        static Color Blend(Color a, Color b, double t)
        {
            return Color.FromArgb((int)(a.R * (1 - t) + b.R * t), (int)(a.G * (1 - t) + b.G * t), (int)(a.B * (1 - t) + b.B * t));
        }

        // ---------- Chọn / copy / dán ----------

        int AbsRowAt(int viewRow)
        {
            lock (Screen) return Screen.ScrollbackCount - _scrollOffset + viewRow;
        }

        bool IsSelected(int col, int absRow)
        {
            if (!_hasSel) return false;
            int y0 = _selAy, x0 = _selAx, y1 = _selBy, x1 = _selBx;
            if (y1 < y0 || (y1 == y0 && x1 < x0)) { var ty = y0; y0 = y1; y1 = ty; var tx = x0; x0 = x1; x1 = tx; }
            if (absRow < y0 || absRow > y1) return false;
            if (absRow == y0 && col < x0) return false;
            if (absRow == y1 && col > x1) return false;
            return true;
        }

        string SelectedText()
        {
            if (!_hasSel) return "";
            int y0 = _selAy, x0 = _selAx, y1 = _selBy, x1 = _selBx;
            if (y1 < y0 || (y1 == y0 && x1 < x0)) { var ty = y0; y0 = y1; y1 = ty; var tx = x0; x0 = x1; x1 = tx; }
            var sb = new StringBuilder();
            lock (Screen)
            {
                int sbc = Screen.ScrollbackCount;
                for (int y = y0; y <= y1; y++)
                {
                    if (y < 0 || y >= sbc + Screen.Rows) continue;
                    var line = Screen.Line(y - sbc);
                    int a = y == y0 ? x0 : 0, b = y == y1 ? Math.Min(x1, line.Length - 1) : line.Length - 1;
                    var seg = new StringBuilder();
                    for (int x = a; x <= b && x < line.Length; x++) seg.Append(line[x].Ch == '\0' ? ' ' : line[x].Ch);
                    sb.Append(seg.ToString().TrimEnd());
                    if (y < y1) sb.Append("\r\n");
                }
            }
            return sb.ToString();
        }

        public void CopySelection()
        {
            var t = SelectedText();
            if (t.Length == 0) return;
            try { Clipboard.SetText(t); } catch { /* clipboard đang bị app khác giữ */ }
        }

        public void PasteClipboard()
        {
            string t;
            try { t = Clipboard.ContainsText() ? Clipboard.GetText() : ""; } catch { return; }
            if (string.IsNullOrEmpty(t)) return;
            t = t.Replace("\r\n", "\r").Replace('\n', '\r');
            bool bracketed; lock (Screen) bracketed = Screen.BracketedPaste;
            if (bracketed) t = "\u001b[200~" + t + "\u001b[201~";
            Send(t);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Right)
            {
                // Kiểu PuTTY/Windows Terminal: có chọn thì copy, không thì dán.
                if (_hasSel) { CopySelection(); _hasSel = false; Invalidate(); } else PasteClipboard();
                return;
            }
            if (e.Button != MouseButtons.Left) return;
            _selecting = true; _hasSel = false;
            _selAx = _selBx = Math.Max(0, Math.Min(Screen.Cols - 1, e.X / _cw));
            _selAy = _selBy = AbsRowAt(Math.Max(0, Math.Min(Screen.Rows - 1, e.Y / _ch)));
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!_selecting) return;
            _selBx = Math.Max(0, Math.Min(Screen.Cols - 1, e.X / _cw));
            _selBy = AbsRowAt(Math.Max(0, Math.Min(Screen.Rows - 1, e.Y / _ch)));
            _hasSel = _selAx != _selBx || _selAy != _selBy;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) _selecting = false;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if ((ModifierKeys & Keys.Control) != 0) { Zoom(e.Delta > 0 ? 1 : -1); return; }
            int lines = Math.Max(1, Math.Abs(e.Delta) / 120) * 3;
            ScrollBy(e.Delta > 0 ? lines : -lines);
        }

        void ScrollBy(int lines)
        {
            int max; lock (Screen) max = Screen.ScrollbackCount;
            _scrollOffset = Math.Max(0, Math.Min(max, _scrollOffset + lines));
            Invalidate();
        }

        // ---------- Bàn phím ----------

        void Send(string s) { Send(Encoding.UTF8.GetBytes(s)); }
        void Send(byte[] b)
        {
            _scrollOffset = 0;              // gõ phím thì nhảy về đáy
            var h = UserInput; if (h != null) h(b);
        }

        internal string KeySeq(Keys key, bool shift, bool ctrl, bool alt)
        {
            bool app; lock (Screen) app = Screen.AppCursorKeys;
            int mod = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);
            Func<char, string> arrow = c => mod > 1 ? "\u001b[1;" + mod + c : (app ? "\u001bO" + c : "\u001b[" + c);
            Func<int, string> tilde = n => mod > 1 ? "\u001b[" + n + ";" + mod + "~" : "\u001b[" + n + "~";
            switch (key)
            {
                case Keys.Up: return arrow('A');
                case Keys.Down: return arrow('B');
                case Keys.Right: return arrow('C');
                case Keys.Left: return arrow('D');
                case Keys.Home: return mod > 1 ? "\u001b[1;" + mod + "H" : (app ? "\u001bOH" : "\u001b[H");
                case Keys.End: return mod > 1 ? "\u001b[1;" + mod + "F" : (app ? "\u001bOF" : "\u001b[F");
                case Keys.Insert: return tilde(2);
                case Keys.Delete: return tilde(3);
                case Keys.PageUp: return tilde(5);
                case Keys.PageDown: return tilde(6);
                case Keys.F1: return "\u001bOP";
                case Keys.F2: return "\u001bOQ";
                case Keys.F3: return "\u001bOR";
                case Keys.F4: return "\u001bOS";
                case Keys.F5: return tilde(15);
                case Keys.F6: return tilde(17);
                case Keys.F7: return tilde(18);
                case Keys.F8: return tilde(19);
                case Keys.F9: return tilde(20);
                case Keys.F10: return tilde(21);
                case Keys.F11: return tilde(23);
                case Keys.F12: return tilde(24);
            }
            return null;
        }

        // Chặn các phím điều hướng của WinForms (Tab, mũi tên, Esc, Enter…) trước khi form nuốt mất.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            bool shift = (keyData & Keys.Shift) != 0, ctrl = (keyData & Keys.Control) != 0, alt = (keyData & Keys.Alt) != 0;

            // Phím tắt của terminal (không gửi lên server)
            if (ctrl && shift && key == Keys.C) { CopySelection(); return true; }
            if (ctrl && shift && key == Keys.V) { PasteClipboard(); return true; }
            if (ctrl && key == Keys.Insert) { CopySelection(); return true; }
            if (shift && !ctrl && key == Keys.Insert) { PasteClipboard(); return true; }
            if (shift && key == Keys.PageUp) { ScrollBy(Math.Max(1, RowsCount - 1)); return true; }
            if (shift && key == Keys.PageDown) { ScrollBy(-Math.Max(1, RowsCount - 1)); return true; }
            if (ctrl && !shift && (key == Keys.Oemplus || key == Keys.Add)) { Zoom(1); return true; }
            if (ctrl && !shift && (key == Keys.OemMinus || key == Keys.Subtract)) { Zoom(-1); return true; }

            switch (key)
            {
                case Keys.Enter: Send("\r"); return true;
                case Keys.Escape: Send("\u001b"); return true;
                case Keys.Back: Send(new byte[] { 0x7f }); return true;     // DEL, không phải BS
                case Keys.Tab: Send(shift ? "\u001b[Z" : "\t"); return true;
            }

            var seq = KeySeq(key, shift, ctrl, alt);
            if (seq != null) { Send(seq); return true; }

            // Alt + phím chữ/số → ESC + ký tự (Alt+B/F trong readline, Alt+. …). Không đụng AltGr (= Ctrl+Alt).
            if (alt && !ctrl && ((key >= Keys.A && key <= Keys.Z) || (key >= Keys.D0 && key <= Keys.D9)))
            {
                char c = key >= Keys.A && key <= Keys.Z ? (char)('a' + (key - Keys.A)) : (char)('0' + (key - Keys.D0));
                if (shift && c >= 'a' && c <= 'z') c = char.ToUpper(c);
                Send("\u001b" + c);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Ký tự gõ ra (gồm cả tiếng Việt từ bộ gõ) và Ctrl+chữ → byte 0x01..0x1A.
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            char c = e.KeyChar;
            if (c == '\r' || c == '\t' || c == '\b' || c == '\u001b') { e.Handled = true; return; }   // đã xử lý ở ProcessCmdKey
            Send(c.ToString());
            e.Handled = true;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        /// Ghi thẳng chữ vào màn hình (thông báo "đang kết nối…", "mất kết nối") — không gửi lên server.
        public void Print(string text)
        {
            lock (Screen) Screen.Feed(text);
        }
    }
}
