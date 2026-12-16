// Giao diện: chế độ Sáng/Tối, màu giao diện (UiColors) và bảng màu terminal.
// THUẦN dữ liệu + toán màu (không đụng WinForms) → test được bằng winapp.tests. Màu là int 0xRRGGBB.
using System;
using System.Collections.Generic;
using System.Linq;

namespace TreSSH
{
    public enum AppearanceMode { System, Light, Dark }

    public static class Appearance
    {
        public static string Label(AppearanceMode m)
        {
            switch (m)
            {
                case AppearanceMode.Light: return "Sáng";
                case AppearanceMode.Dark: return "Tối";
                default: return "Theo hệ thống";
            }
        }
    }

    public static class ColorMath
    {
        static double Lin(double c) { return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }

        /// Độ sáng tương đối (WCAG).
        public static double Luminance(int rgb)
        {
            double r = ((rgb >> 16) & 0xFF) / 255.0, g = ((rgb >> 8) & 0xFF) / 255.0, b = (rgb & 0xFF) / 255.0;
            return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
        }

        /// Tỉ lệ tương phản WCAG 1…21 (≥ 4.5 đọc tốt, ≥ 3 chấp nhận cho chữ lớn/biểu đồ).
        public static double Contrast(int a, int b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }
    }

    /// Bộ màu giao diện ứng dụng (khung, ô nhập, chữ, các màu ngữ nghĩa lỗi/cảnh báo/ổn).
    public sealed class UiColors
    {
        public bool Dark;
        public int Back, Surface, Text, TextDim, Border, ButtonBack, Hover, Accent, SelBack, SelText;
        public int Track, ChartBg;                       // thanh/nền biểu đồ của thẻ giám sát
        public int Err, Warn, Ok, Info, Dim;             // màu ngữ nghĩa (chữ trong danh sách, trạng thái)

        /// Khớp màu hệ thống Windows (SystemColors) để chế độ Sáng trông y như trước.
        public static readonly UiColors Light = new UiColors
        {
            Dark = false, Back = 0xF0F0F0, Surface = 0xFFFFFF, Text = 0x000000, TextDim = 0x6D6D6D, Border = 0xADADAD,
            ButtonBack = 0xE1E1E1, Hover = 0xE5F1FB, Accent = 0x2F6FE0, SelBack = 0x0066CC, SelText = 0xFFFFFF,
            Track = 0xE4E4E8, ChartBg = 0xF4F4F7,
            Err = 0xB02020, Warn = 0xB06000, Ok = 0x1F7A34, Info = 0x3060A8, Dim = 0x808088,
        };

        public static readonly UiColors DarkTheme = new UiColors
        {
            Dark = true, Back = 0x25262B, Surface = 0x1B1C20, Text = 0xE6E6E8, TextDim = 0x9A9AA3, Border = 0x4A4C55,
            ButtonBack = 0x33353C, Hover = 0x3D4049, Accent = 0x4D8DF0, SelBack = 0x2F5FB8, SelText = 0xFFFFFF,
            Track = 0x383A42, ChartBg = 0x202126,
            Err = 0xFF6B6B, Warn = 0xF0A050, Ok = 0x4CC38A, Info = 0x6CA8F0, Dim = 0x8E8E98,
        };

        public int[] Semantic { get { return new[] { Err, Warn, Ok, Info, Dim }; } }
    }

    /// Bảng màu terminal: nền, chữ, con trỏ, vùng chọn + 16 màu ANSI (0–7 thường, 8–15 sáng).
    public sealed class TerminalTheme
    {
        public const string DefaultId = "default";
        public string Id, Name;
        public int Background, Foreground, Cursor, Selection;
        public int[] Ansi;

        public bool IsDark { get { return ColorMath.Luminance(Background) < 0.4; } }

        static TerminalTheme T(string id, string name, int bg, int fg, int cur, int sel, params int[] ansi)
        {
            return new TerminalTheme { Id = id, Name = name, Background = bg, Foreground = fg, Cursor = cur, Selection = sel, Ansi = ansi };
        }

        public static readonly List<TerminalTheme> All = new List<TerminalTheme>
        {
            // Khớp giao diện terminal mặc định cũ của app (để chọn "Mặc định" là về đúng như ban đầu).
            T(DefaultId, "Mặc định", 0x16161A, 0xD8D8D8, 0xD8D8D8, 0x3A5A8C,
              0x000000, 0xCC3131, 0x2FBF3F, 0xC9A227, 0x3B7DD8, 0xA347BA, 0x00A0A0, 0xC7C7C7,
              0x6E6E6E, 0xFF5C57, 0x5AF78E, 0xF3F99D, 0x57C7FF, 0xD57BFF, 0x9AEDFE, 0xFFFFFF),
            T("campbell", "Campbell (Windows Terminal)", 0x0C0C0C, 0xCCCCCC, 0xFFFFFF, 0x3A3A3A,
              0x0C0C0C, 0xC50F1F, 0x13A10E, 0xC19C00, 0x0037DA, 0x881798, 0x3A96DD, 0xCCCCCC,
              0x767676, 0xE74856, 0x16C60C, 0xF9F1A5, 0x3B78FF, 0xB4009E, 0x61D6D6, 0xF2F2F2),
            T("dracula", "Dracula", 0x282A36, 0xF8F8F2, 0xF8F8F2, 0x44475A,
              0x21222C, 0xFF5555, 0x50FA7B, 0xF1FA8C, 0xBD93F9, 0xFF79C6, 0x8BE9FD, 0xF8F8F2,
              0x6272A4, 0xFF6E6E, 0x69FF94, 0xFFFFA5, 0xD6ACFF, 0xFF92DF, 0xA4FFFF, 0xFFFFFF),
            T("solarized-dark", "Solarized Dark", 0x002B36, 0x839496, 0x93A1A1, 0x073642,
              0x073642, 0xDC322F, 0x859900, 0xB58900, 0x268BD2, 0xD33682, 0x2AA198, 0xEEE8D5,
              0x586E75, 0xCB4B16, 0x859900, 0xB58900, 0x268BD2, 0x6C71C4, 0x2AA198, 0xFDF6E3),
            T("solarized-light", "Solarized Light", 0xFDF6E3, 0x586E75, 0x586E75, 0xEEE8D5,
              0x073642, 0xDC322F, 0x859900, 0xB58900, 0x268BD2, 0xD33682, 0x2AA198, 0xEEE8D5,
              0x002B36, 0xCB4B16, 0x586E75, 0x657B83, 0x839496, 0x6C71C4, 0x93A1A1, 0xFDF6E3),
            T("one-dark", "One Dark", 0x282C34, 0xABB2BF, 0x528BFF, 0x3E4451,
              0x282C34, 0xE06C75, 0x98C379, 0xE5C07B, 0x61AFEF, 0xC678DD, 0x56B6C2, 0xABB2BF,
              0x5C6370, 0xE06C75, 0x98C379, 0xE5C07B, 0x61AFEF, 0xC678DD, 0x56B6C2, 0xFFFFFF),
            T("nord", "Nord", 0x2E3440, 0xD8DEE9, 0xD8DEE9, 0x434C5E,
              0x3B4252, 0xBF616A, 0xA3BE8C, 0xEBCB8B, 0x81A1C1, 0xB48EAD, 0x88C0D0, 0xE5E9F0,
              0x4C566A, 0xBF616A, 0xA3BE8C, 0xEBCB8B, 0x81A1C1, 0xB48EAD, 0x8FBCBB, 0xECEFF4),
            T("gruvbox-dark", "Gruvbox Dark", 0x282828, 0xEBDBB2, 0xEBDBB2, 0x504945,
              0x282828, 0xCC241D, 0x98971A, 0xD79921, 0x458588, 0xB16286, 0x689D6A, 0xA89984,
              0x928374, 0xFB4934, 0xB8BB26, 0xFABD2F, 0x83A598, 0xD3869B, 0x8EC07C, 0xEBDBB2),
            T("tomorrow-night", "Tomorrow Night", 0x1D1F21, 0xC5C8C6, 0xAEAFAD, 0x373B41,
              0x1D1F21, 0xCC6666, 0xB5BD68, 0xF0C674, 0x81A2BE, 0xB294BB, 0x8ABEB7, 0xC5C8C6,
              0x969896, 0xCC6666, 0xB5BD68, 0xF0C674, 0x81A2BE, 0xB294BB, 0x8ABEB7, 0xFFFFFF),
        };

        public static TerminalTheme Find(string id)
        {
            return All.FirstOrDefault(t => t.Id == id) ?? All[0];
        }
    }
}
