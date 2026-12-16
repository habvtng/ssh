// Hộp thoại nhập một dòng chữ (WinForms không có sẵn InputBox).
using System;
using System.Drawing;
using System.Windows.Forms;

namespace TreSSH
{
    public class PromptForm : Form
    {
        readonly TextBox _tb = new TextBox { Dock = DockStyle.Top };

        PromptForm(string title, string label, string initial)
        {
            Load += (s_, e_) => ThemeManager.Attach(this);   // màu Sáng/Tối theo cài đặt
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(380, 112);
            var lb = new Label { Text = label, Dock = DockStyle.Top, Height = 24, TextAlign = ContentAlignment.BottomLeft };
            _tb.Text = initial ?? "";
            var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 80, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            var cancel = new Button { Text = "Hủy", DialogResult = DialogResult.Cancel, Width = 80, Anchor = AnchorStyles.Bottom | AnchorStyles.Right };
            cancel.Location = new Point(ClientSize.Width - 12 - cancel.Width, ClientSize.Height - 12 - cancel.Height);
            ok.Location = new Point(cancel.Left - 8 - ok.Width, cancel.Top);
            var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12, 6, 12, 0) };
            pad.Controls.Add(_tb);
            pad.Controls.Add(lb);
            Controls.Add(pad);
            Controls.Add(ok); Controls.Add(cancel);
            ok.BringToFront(); cancel.BringToFront();
            AcceptButton = ok; CancelButton = cancel;
            Shown += (s, e) => { _tb.Focus(); _tb.SelectAll(); };
        }

        /// Trả về chữ đã nhập, hoặc null nếu bấm Hủy.
        public static string Ask(IWin32Window owner, string title, string label, string initial)
        {
            using (var f = new PromptForm(title, label, initial))
                return f.ShowDialog(owner) == DialogResult.OK ? f._tb.Text : null;
        }
    }
}
