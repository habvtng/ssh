// Giao diện Sáng/Tối cho WinForms (WinForms không có sẵn dark mode) + bảng màu terminal.
//  - Đổi màu THEO NGỮ NGHĨA: chỉ đổi những màu đang là màu hệ thống/màu theme (Control, Window, ControlText, GrayText, các màu
//    lỗi/cảnh báo…), còn màu riêng của từng control (thanh điều hướng, màu trạng thái tự đặt) được giữ nguyên.
//  - Control sinh ra SAU (tab mới, trang mới) tự được áp màu nhờ hook ControlAdded.
//  - Thanh tiêu đề tối qua DWM; thanh cuộn/ô nhập tối qua SetWindowTheme("DarkMode_Explorer") (Windows 10 1809+; bản cũ bỏ qua).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;
using TreSSH.Term;

namespace TreSSH
{
    public static class ThemeManager
    {
        /// Đặt Tag = Skip để bỏ qua cả nhánh control (vd thanh điều hướng dọc có màu riêng).
        public const string Skip = "tressh:no-theme";

        public static AppSettings Settings = new AppSettings();
        public static UiColors Colors = UiColors.Light;
        public static TerminalTheme Terminal = TerminalTheme.All[0];

        public static bool IsDark { get { return Colors.Dark; } }
        /// Giao diện Sáng/Tối vừa đổi (control đã được áp màu xong).
        public static event Action Changed;
        /// Bảng màu terminal vừa đổi.
        public static event Action<TerminalTheme> TerminalChanged;

        static Color C(int rgb) { return Color.FromArgb(0xFF, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF); }
        public static Color Back { get { return C(Colors.Back); } }
        public static Color Surface { get { return C(Colors.Surface); } }
        public static Color Text { get { return C(Colors.Text); } }
        public static Color TextDim { get { return C(Colors.TextDim); } }
        public static Color Border { get { return C(Colors.Border); } }
        public static Color ButtonBack { get { return C(Colors.ButtonBack); } }
        public static Color Hover { get { return C(Colors.Hover); } }
        public static Color Accent { get { return C(Colors.Accent); } }
        public static Color TrackC { get { return C(Colors.Track); } }
        public static Color ChartBgC { get { return C(Colors.ChartBg); } }
        public static Color Err { get { return C(Colors.Err); } }
        public static Color Warn { get { return C(Colors.Warn); } }
        public static Color Ok { get { return C(Colors.Ok); } }
        public static Color Info { get { return C(Colors.Info); } }
        public static Color Dim { get { return C(Colors.Dim); } }
        public static Color TabIdle { get { return IsDark ? C(0x2C2D33) : Color.FromArgb(0xE9, 0xEB, 0xEE); } }

        // ---------- Khởi tạo / đổi cài đặt ----------

        static bool _initialized, _rendererChanged;

        /// Gọi một lần lúc khởi động (trước khi tạo form): đọc cài đặt, áp bảng màu terminal, chọn Sáng/Tối.
        public static void Initialize()
        {
            Settings = AppSettings.Load();
            Terminal = TerminalTheme.Find(Settings.TerminalTheme);
            TerminalScreen.SetPalette(Terminal.Ansi);
            Colors = Resolve(Settings.Appearance);
            ApplyRenderer();
            if (!_initialized)
            {
                _initialized = true;
                SystemEvents.UserPreferenceChanged += (s, e) =>
                {
                    if (Settings.Appearance != AppearanceMode.System) return;
                    var f = Application.OpenForms.Count > 0 ? Application.OpenForms[0] : null;
                    if (f != null && f.IsHandleCreated) f.BeginInvoke((Action)(() => SetAppearance(AppearanceMode.System, false)));
                };
            }
        }

        public static UiColors Resolve(AppearanceMode m)
        {
            if (m == AppearanceMode.Dark) return UiColors.DarkTheme;
            if (m == AppearanceMode.Light) return UiColors.Light;
            return SystemUsesDark() ? UiColors.DarkTheme : UiColors.Light;
        }

        /// Windows đang ở chế độ ứng dụng Tối? (Windows 10 1809+; bản cũ/không đọc được → Sáng)
        public static bool SystemUsesDark()
        {
            try
            {
                var v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
                return v is int && (int)v == 0;
            }
            catch { return false; }
        }

        public static void SetAppearance(AppearanceMode mode, bool persist = true)
        {
            Settings.Appearance = mode;
            if (persist) Settings.Save();
            var nc = Resolve(mode);
            if (ReferenceEquals(nc, Colors)) return;
            Colors = nc;
            ApplyRenderer();
            foreach (Form f in Application.OpenForms.Cast<Form>().ToList()) ApplyAll(f);
            var h = Changed; if (h != null) h();
        }

        public static void SetTerminalTheme(string id, bool persist = true)
        {
            Terminal = TerminalTheme.Find(id);
            Settings.TerminalTheme = Terminal.Id;
            if (persist) Settings.Save();
            TerminalScreen.SetPalette(Terminal.Ansi);
            var h = TerminalChanged; if (h != null) h(Terminal);
        }

        // ---------- Áp màu ----------

        /// Áp màu cho form (và mọi control con), giữ cho control thêm sau cũng được áp, đặt thanh tiêu đề tối/sáng.
        public static void Attach(Form f)
        {
            ApplyAll(f);
            f.HandleCreated += (s, e) => { SetTitleBar(f); ApplyAll(f); };
            f.Disposed += (s, e) => { };
        }

        static readonly ConditionalWeakTable<Control, object> _hooked = new ConditionalWeakTable<Control, object>();
        static readonly ConditionalWeakTable<Control, object> _origFlat = new ConditionalWeakTable<Control, object>();

        public static void ApplyAll(Control root)
        {
            Walk(root);
            var f = root as Form; if (f != null) SetTitleBar(f);
        }

        static void Walk(Control c)
        {
            if (c is TerminalView) return;                                   // terminal có bảng màu riêng
            if (c.Tag is string && (string)c.Tag == Skip) return;
            Style(c);
            Hook(c);
            foreach (Control ch in c.Controls) Walk(ch);
            var tc = c as TabControl; if (tc != null) tc.Invalidate();
        }

        static void Hook(Control c)
        {
            object o;
            if (_hooked.TryGetValue(c, out o)) return;
            _hooked.Add(c, new object());
            c.ControlAdded += (s, e) => Walk(e.Control);
            c.HandleCreated += (s, e) => ApplyScrollTheme(c);
        }

        // ---- ánh xạ màu theo ngữ nghĩa ----
        static bool In(Color c, params int[] rgb)
        {
            if (c.A != 255) return false;
            int v = c.ToArgb() & 0xFFFFFF;
            return Array.IndexOf(rgb, v) >= 0;
        }
        static int Rgb(Color c) { return c.ToArgb() & 0xFFFFFF; }

        /// Nếu `c` là một màu hệ thống/màu theme có tên thì trả màu tương ứng của giao diện hiện tại; không thì giữ nguyên.
        public static Color Map(Color c)
        {
            var L = UiColors.Light; var D = UiColors.DarkTheme;
            if (In(c, Rgb(SystemColors.Control), L.Back, D.Back)) return Back;
            if (In(c, Rgb(SystemColors.Window), L.Surface, D.Surface)) return Surface;
            if (In(c, Rgb(SystemColors.ControlText), Rgb(SystemColors.WindowText), L.Text, D.Text)) return Text;
            if (In(c, Rgb(SystemColors.GrayText), L.TextDim, D.TextDim)) return TextDim;
            return MapSemantic(c);
        }

        /// Màu lỗi/cảnh báo/ổn/thông tin/mờ (bản Sáng ↔ bản Tối).
        public static Color MapSemantic(Color c)
        {
            var L = UiColors.Light; var D = UiColors.DarkTheme;
            if (In(c, L.Err, D.Err)) return Err;
            if (In(c, L.Warn, D.Warn)) return Warn;
            if (In(c, L.Ok, D.Ok)) return Ok;
            if (In(c, L.Info, D.Info)) return Info;
            if (In(c, L.Dim, D.Dim)) return Dim;
            if (In(c, 0xFFEEEE, 0x3A2326)) return C(IsDark ? 0x3A2326 : 0xFFEEEE);        // nền khung báo lỗi
            return c;
        }

        static void Style(Control c)
        {
            var nb = Map(c.BackColor); if (nb != c.BackColor) c.BackColor = nb;
            var nf = Map(c.ForeColor); if (nf != c.ForeColor) c.ForeColor = nf;

            var b = c as Button;
            if (b != null && !(b.Name != null && b.Name.StartsWith("nav-"))) StyleButton(b);

            var tp = c as TabPage;
            if (tp != null) tp.UseVisualStyleBackColor = !IsDark;

            var lv = c as ListView;
            if (lv != null && !lv.VirtualMode)      // danh sách ảo (Log) dựng item mới mỗi lần vẽ → tự theo màu hiện tại, và cũng cấm duyệt Items
            {
                foreach (ListViewItem it in lv.Items)
                {
                    var m = MapSemantic(it.ForeColor); if (m != it.ForeColor) it.ForeColor = m;
                }
            }
            var cb = c as ComboBox;
            if (cb != null) cb.FlatStyle = IsDark ? FlatStyle.Flat : FlatStyle.Standard;

            if (c.IsHandleCreated) ApplyScrollTheme(c);
            c.Invalidate();
        }

        static void StyleButton(Button b)
        {
            object o;
            if (!_origFlat.TryGetValue(b, out o)) { o = b.FlatStyle; _origFlat.Add(b, o); }
            var orig = (FlatStyle)o;
            if (orig == FlatStyle.Flat || orig == FlatStyle.Popup) return;   // nút tự vẽ kiểu riêng → giữ nguyên
            if (IsDark)
            {
                b.FlatStyle = FlatStyle.Flat;
                b.UseVisualStyleBackColor = false;
                b.FlatAppearance.BorderColor = Border;
                b.FlatAppearance.MouseOverBackColor = Hover;
                b.FlatAppearance.MouseDownBackColor = C(Colors.Accent);
                b.BackColor = ButtonBack;
                var f = Map(b.ForeColor); b.ForeColor = f == SystemColors.GrayText ? TextDim : f;
            }
            else
            {
                b.FlatStyle = orig;
                b.UseVisualStyleBackColor = true;
                b.BackColor = SystemColors.Control;
            }
        }

        // ---- thanh cuộn / header tối (Windows 10 1809+) ----
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

        static void ApplyScrollTheme(Control c)
        {
            try
            {
                if (!(c is ListView || c is ListBox || c is TextBox || c is TreeView || c is RichTextBox || c is ComboBox || c is ScrollableControl)) return;
                if (!c.IsHandleCreated) return;
                SetWindowTheme(c.Handle, IsDark ? "DarkMode_Explorer" : "Explorer", null);
                var lv = c as ListView;
                if (lv != null)
                {
                    var hdr = SendMessage(lv.Handle, 0x101F /*LVM_GETHEADER*/, IntPtr.Zero, IntPtr.Zero);
                    if (hdr != IntPtr.Zero) SetWindowTheme(hdr, IsDark ? "DarkMode_ItemsView" : "Explorer", null);
                }
            }
            catch { /* hệ điều hành không hỗ trợ → bỏ qua */ }
        }

        static void SetTitleBar(Form f)
        {
            try
            {
                if (!f.IsHandleCreated) return;
                int v = IsDark ? 1 : 0;
                if (DwmSetWindowAttribute(f.Handle, 20, ref v, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref v, 4);
            }
            catch { /* Windows cũ */ }
        }

        // ---------- Menu / thanh công cụ / thanh trạng thái ----------

        static void ApplyRenderer()
        {
            if (IsDark) { ToolStripManager.Renderer = new ThemedRenderer(new DarkColorTable()); _rendererChanged = true; }
            else if (_rendererChanged) { ToolStripManager.RenderMode = ToolStripManagerRenderMode.Professional; _rendererChanged = false; }
        }

        sealed class ThemedRenderer : ToolStripProfessionalRenderer
        {
            public ThemedRenderer(ProfessionalColorTable t) : base(t) { RoundedEdges = false; }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor = e.Item.Enabled ? Text : TextDim;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = Text; base.OnRenderArrow(e); }
            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                var r = e.Item.ContentRectangle;
                using (var p = new Pen(Border))
                {
                    if (e.Vertical) e.Graphics.DrawLine(p, r.Width / 2, 2, r.Width / 2, e.Item.Height - 2);
                    else e.Graphics.DrawLine(p, 4, r.Height / 2, e.Item.Width - 4, r.Height / 2);
                }
            }
        }

        sealed class DarkColorTable : ProfessionalColorTable
        {
            Color Bk { get { return Back; } }
            public DarkColorTable() { UseSystemColors = false; }
            public override Color ToolStripDropDownBackground { get { return Surface; } }
            public override Color MenuBorder { get { return Border; } }
            public override Color MenuItemBorder { get { return Border; } }
            public override Color MenuItemSelected { get { return Hover; } }
            public override Color MenuItemSelectedGradientBegin { get { return Hover; } }
            public override Color MenuItemSelectedGradientEnd { get { return Hover; } }
            public override Color MenuItemPressedGradientBegin { get { return ButtonBack; } }
            public override Color MenuItemPressedGradientMiddle { get { return ButtonBack; } }
            public override Color MenuItemPressedGradientEnd { get { return ButtonBack; } }
            public override Color MenuStripGradientBegin { get { return Bk; } }
            public override Color MenuStripGradientEnd { get { return Bk; } }
            public override Color ToolStripGradientBegin { get { return Bk; } }
            public override Color ToolStripGradientMiddle { get { return Bk; } }
            public override Color ToolStripGradientEnd { get { return Bk; } }
            public override Color ToolStripBorder { get { return Border; } }
            public override Color ToolStripContentPanelGradientBegin { get { return Bk; } }
            public override Color ToolStripContentPanelGradientEnd { get { return Bk; } }
            public override Color ToolStripPanelGradientBegin { get { return Bk; } }
            public override Color ToolStripPanelGradientEnd { get { return Bk; } }
            public override Color StatusStripGradientBegin { get { return Bk; } }
            public override Color StatusStripGradientEnd { get { return Bk; } }
            public override Color ImageMarginGradientBegin { get { return Surface; } }
            public override Color ImageMarginGradientMiddle { get { return Surface; } }
            public override Color ImageMarginGradientEnd { get { return Surface; } }
            public override Color ButtonSelectedBorder { get { return Border; } }
            public override Color ButtonSelectedHighlight { get { return Hover; } }
            public override Color ButtonSelectedGradientBegin { get { return Hover; } }
            public override Color ButtonSelectedGradientMiddle { get { return Hover; } }
            public override Color ButtonSelectedGradientEnd { get { return Hover; } }
            public override Color ButtonPressedBorder { get { return Border; } }
            public override Color ButtonPressedGradientBegin { get { return ButtonBack; } }
            public override Color ButtonPressedGradientMiddle { get { return ButtonBack; } }
            public override Color ButtonPressedGradientEnd { get { return ButtonBack; } }
            public override Color ButtonCheckedGradientBegin { get { return ButtonBack; } }
            public override Color ButtonCheckedGradientMiddle { get { return ButtonBack; } }
            public override Color ButtonCheckedGradientEnd { get { return ButtonBack; } }
            public override Color OverflowButtonGradientBegin { get { return Bk; } }
            public override Color OverflowButtonGradientMiddle { get { return Bk; } }
            public override Color OverflowButtonGradientEnd { get { return Bk; } }
            public override Color SeparatorDark { get { return Border; } }
            public override Color SeparatorLight { get { return Border; } }
            public override Color GripDark { get { return Border; } }
            public override Color GripLight { get { return Border; } }
            public override Color CheckBackground { get { return ButtonBack; } }
        }
    }
}
