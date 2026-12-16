// Cài đặt giao diện: Sáng/Tối/Theo hệ thống + bảng màu terminal (có xem trước). Chọn là áp dụng ngay và được nhớ.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace TreSSH
{
    /// Xem trước bảng màu terminal: vài dòng thật + 16 ô màu ANSI.
    public class ThemePreview : Control
    {
        TerminalTheme _t = TerminalTheme.All[0];
        public ThemePreview()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = new Font("Consolas", 10.5f);
            Size = new Size(320, 140);
        }
        public TerminalTheme Theme { get { return _t; } set { _t = value ?? TerminalTheme.All[0]; Invalidate(); } }

        static Color C(int rgb) { return Color.FromArgb(0xFF, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(C(_t.Background));
            var fl = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int x = 12, y = 12;
            Action<string, int> put = (txt, rgb) =>
            {
                TextRenderer.DrawText(g, txt, Font, new Point(x, y), C(rgb), fl);
                x += TextRenderer.MeasureText(g, txt, Font, new Size(int.MaxValue, int.MaxValue), fl).Width;
            };
            put("tre@web01", _t.Ansi[10]); put(":", _t.Foreground); put("~/app", _t.Ansi[12]); put("$ ls -la", _t.Foreground);
            x = 12; y += 22;
            put("drwxr-xr-x ", _t.Ansi[4]); put("config  ", _t.Ansi[12]); put("error ", _t.Ansi[9]); put("warn ", _t.Ansi[11]); put("ok", _t.Ansi[2]);
            // con trỏ + vùng chọn
            x = 12; y += 24;
            using (var b = new SolidBrush(C(_t.Selection))) g.FillRectangle(b, x, y, 96, 18);
            TextRenderer.DrawText(g, "đang chọn", Font, new Point(x, y), C(_t.Foreground), fl);
            using (var b = new SolidBrush(C(_t.Cursor))) g.FillRectangle(b, x + 108, y, 9, 18);
            // 16 ô ANSI
            int cw = Math.Max(8, (Width - 24) / 16);
            for (int i = 0; i < 16; i++)
                using (var b = new SolidBrush(C(_t.Ansi[i]))) g.FillRectangle(b, 12 + i * cw, Height - 30, cw - 2, 16);
            using (var pen = new Pen(Color.FromArgb(90, 128, 128, 128))) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }
    }

    public class SettingsForm : Form
    {
        readonly RadioButton _sys = new RadioButton { Text = "Theo hệ thống", AutoSize = true, Name = "rb-system" };
        readonly RadioButton _light = new RadioButton { Text = "Sáng", AutoSize = true, Name = "rb-light" };
        readonly RadioButton _dark = new RadioButton { Text = "Tối", AutoSize = true, Name = "rb-dark" };
        readonly ListBox _themes = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, Name = "lst-terminal-theme" };
        readonly ThemePreview _preview = new ThemePreview { Dock = DockStyle.Top, Height = 150, Name = "theme-preview" };
        bool _loading;

        internal ListBox ThemeList { get { return _themes; } }
        internal ThemePreview Preview { get { return _preview; } }
        internal RadioButton DarkRadio { get { return _dark; } }
        internal RadioButton SystemRadio { get { return _sys; } }

        public SettingsForm()
        {
            Text = "Cài đặt giao diện";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(680, 400);

            var gbApp = new GroupBox { Text = "Giao diện ứng dụng", Dock = DockStyle.Top, Height = 64, Padding = new Padding(10, 6, 10, 6) };
            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
            flow.Controls.AddRange(new Control[] { _sys, _light, _dark });
            foreach (Control c in flow.Controls) c.Margin = new Padding(0, 4, 22, 0);
            gbApp.Controls.Add(flow);

            var note = new Label { Text = "“Theo hệ thống” tự đổi Sáng/Tối theo cài đặt Windows.", Dock = DockStyle.Top, Height = 24, ForeColor = SystemColors.GrayText, TextAlign = ContentAlignment.MiddleLeft };

            var gbTerm = new GroupBox { Text = "Bảng màu terminal", Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 10) };
            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, SplitterDistance = 230, Name = "settings-split" };
            foreach (var t in TerminalTheme.All) _themes.Items.Add(t.Name);
            split.Panel1.Controls.Add(_themes);
            var hint = new Label { Text = "Áp dụng ngay cho mọi terminal đang mở (kể cả chữ đã in); không làm mất phiên.",
                                   Dock = DockStyle.Top, Height = 40, ForeColor = SystemColors.GrayText, Padding = new Padding(0, 8, 0, 0) };
            var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 0, 0, 0) };
            pad.Controls.Add(hint);
            pad.Controls.Add(_preview);
            split.Panel2.Controls.Add(pad);
            gbTerm.Controls.Add(split);

            var close = new Button { Text = "Đóng", DialogResult = DialogResult.OK, Width = 90, Dock = DockStyle.Right };
            var bar = new Panel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 6, 10, 6) };
            bar.Controls.Add(close);

            Controls.Add(gbTerm);
            Controls.Add(note);
            Controls.Add(gbApp);
            Controls.Add(bar);
            AcceptButton = close; CancelButton = close;

            // trạng thái hiện tại
            _loading = true;
            var m = ThemeManager.Settings.Appearance;
            _sys.Checked = m == AppearanceMode.System; _light.Checked = m == AppearanceMode.Light; _dark.Checked = m == AppearanceMode.Dark;
            int idx = TerminalTheme.All.FindIndex(t => t.Id == ThemeManager.Terminal.Id);
            _themes.SelectedIndex = idx < 0 ? 0 : idx;
            _preview.Theme = ThemeManager.Terminal;
            _loading = false;

            EventHandler pick = (s, e) =>
            {
                if (_loading) return;
                var rb = (RadioButton)s;
                if (!rb.Checked) return;
                ThemeManager.SetAppearance(rb == _light ? AppearanceMode.Light : (rb == _dark ? AppearanceMode.Dark : AppearanceMode.System));
            };
            _sys.CheckedChanged += pick; _light.CheckedChanged += pick; _dark.CheckedChanged += pick;
            _themes.SelectedIndexChanged += (s, e) =>
            {
                if (_loading || _themes.SelectedIndex < 0) return;
                var t = TerminalTheme.All[_themes.SelectedIndex];
                _preview.Theme = t;
                ThemeManager.SetTerminalTheme(t.Id);
            };
            ThemeManager.Attach(this);
        }
    }
}
