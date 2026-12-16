// Thanh tab tự vẽ cho TabControl: nút × để đóng, chấm trạng thái (tùy chọn), tên dài rút gọn bằng "…".
// Mặc định của WinForms không có nút đóng nên trước đây chỉ đóng được bằng chuột giữa / chuột phải.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace TreSSH
{
    public static class TabStrip
    {
        static readonly Color Accent = Color.FromArgb(0x2F, 0x6F, 0xE0);
        static readonly Color IdleBack = Color.FromArgb(0xE9, 0xEB, 0xEE);

        public static Rectangle CloseRect(Rectangle tab)
        {
            return new Rectangle(tab.Right - 22, tab.Top + (tab.Height - 14) / 2 + 1, 14, 14);
        }

        public static Rectangle DotRect(Rectangle tab)
        {
            return new Rectangle(tab.Left + 9, tab.Top + (tab.Height - 8) / 2 + 1, 8, 8);
        }

        /// Chỉ số tab có nút × nằm dưới điểm `p`, hoặc -1.
        public static int CloseHit(TabControl tabs, Point p)
        {
            for (int i = 0; i < tabs.TabCount; i++)
                if (CloseRect(tabs.GetTabRect(i)).Contains(p)) return i;
            return -1;
        }

        /// dot: màu chấm trạng thái của một tab (null = không vẽ chấm). onClose: bấm × (xác nhận nếu cần nằm ở đây).
        public static void Style(TabControl tabs, Func<TabPage, Color?> dot, Action<TabPage> onClose)
        {
            tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
            tabs.SizeMode = TabSizeMode.Fixed;
            tabs.ShowToolTips = true;
            int h = tabs.Font.Height + 12;
            tabs.ItemSize = new Size(h * 7, h);

            int hover = -1;
            Action<int> invalidate = i => { if (i >= 0 && i < tabs.TabCount) tabs.Invalidate(tabs.GetTabRect(i)); };
            tabs.DrawItem += (s, e) => DrawTab(tabs, e.Graphics, e.Index, dot, e.Index == hover);
            tabs.MouseMove += (s, e) =>
            {
                int i = CloseHit(tabs, e.Location);
                if (i == hover) return;
                int old = hover; hover = i;
                invalidate(old); invalidate(i);
            };
            tabs.MouseLeave += (s, e) => { int old = hover; hover = -1; invalidate(old); };
            tabs.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                int i = CloseHit(tabs, e.Location);
                if (i >= 0 && onClose != null) onClose(tabs.TabPages[i]);
            };
        }

        static void DrawTab(TabControl tabs, Graphics g, int index, Func<TabPage, Color?> dot, bool closeHover)
        {
            if (index < 0 || index >= tabs.TabCount) return;
            var r = tabs.GetTabRect(index);
            var page = tabs.TabPages[index];
            bool sel = index == tabs.SelectedIndex;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var b = new SolidBrush(sel ? SystemColors.Window : IdleBack)) g.FillRectangle(b, r);
            if (sel) using (var b = new SolidBrush(Accent)) g.FillRectangle(b, r.Left, r.Top, r.Width, 2);

            int textLeft = r.Left + 8;
            Color? c = dot == null ? (Color?)null : dot(page);
            if (c.HasValue)
            {
                using (var b = new SolidBrush(c.Value)) g.FillEllipse(b, DotRect(r));
                textLeft = r.Left + 22;
            }
            var cr = CloseRect(r);
            var tr = new Rectangle(textLeft, r.Top, Math.Max(10, cr.Left - 2 - textLeft), r.Height);
            TextRenderer.DrawText(g, page.Text, tabs.Font, tr, SystemColors.ControlText,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            if (closeHover) using (var b = new SolidBrush(Color.FromArgb(0xD9, 0x53, 0x4F))) g.FillEllipse(b, cr);
            using (var pen = new Pen(closeHover ? Color.White : Color.FromArgb(0x70, 0x70, 0x70), 1.6f))
            {
                int x = cr.Left + 4, y = cr.Top + 4, d = 6;
                g.DrawLine(pen, x, y, x + d, y + d);
                g.DrawLine(pen, x + d, y, x, y + d);
            }
        }
    }
}
