// Đặt tên tab phiên terminal: "web", "web 2", "web 3"… hoặc tên người dùng tự đặt; kèm tiêu đề server đặt (vd "root@web: ~").
// Thuần logic, không đụng WinForms → test được bằng project winapp.tests.
using System;

namespace TreSSH.Term
{
    public static class TermNaming
    {
        public static string Shorten(string s, int max)
        {
            if (s == null) return "";
            return s.Length <= max ? s : s.Substring(0, Math.Max(1, max - 1)) + "…";
        }

        /// Tên phiên: tên tự đặt (nếu có) hoặc "server" / "server N" (phiên đầu không đánh số).
        public static string Name(string display, int number, string custom)
        {
            if (!string.IsNullOrWhiteSpace(custom)) return custom.Trim();
            return number <= 1 ? display : display + " " + number;
        }

        /// Chữ hiện trên tab. Tên tự đặt thì giữ NGUYÊN (không kèm tiêu đề server) để người dùng kiểm soát.
        public static string Text(string display, int number, string custom, string serverTitle)
        {
            var name = Name(display, number, custom);
            if (!string.IsNullOrWhiteSpace(custom) || string.IsNullOrEmpty(serverTitle)) return name;
            return name + " — " + Shorten(serverTitle, 28);
        }
    }
}
