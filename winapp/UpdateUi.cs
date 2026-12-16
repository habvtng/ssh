// Gọi GitHub Releases + hộp thoại mời tải bản mới.
using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Text;
using System.Windows.Forms;

namespace TreSSH
{
    public static class UpdateClient
    {
        /// Chặn luồng gọi → chạy trong Task.Run. Không gửi gì về máy chủ/tài khoản của người dùng.
        public static string FetchReleasesJson()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;    // .NET 4.6.2 có thể mặc định TLS cũ, GitHub từ chối
            var req = (HttpWebRequest)WebRequest.Create(UpdateCore.ApiUrl);
            req.UserAgent = "TreSSH-UpdateCheck";
            req.Accept = "application/vnd.github+json";
            req.Timeout = 10000; req.ReadWriteTimeout = 10000;
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    var buf = new char[2 * 1024 * 1024];
                    int n = rd.ReadBlock(buf, 0, buf.Length);
                    return new string(buf, 0, n);
                }
            }
            catch (WebException ex)
            {
                var r = ex.Response as HttpWebResponse;
                if (r != null && ((int)r.StatusCode == 403 || (int)r.StatusCode == 429))
                    throw new InvalidOperationException("GitHub đang tạm giới hạn số lần hỏi, thử lại sau ít phút.");
                throw;
            }
        }
    }

    public class UpdateForm : Form
    {
        public UpdateForm(UpdateInfo u, string current)
        {
            Load += (s_, e_) => ThemeManager.Attach(this);
            Text = "Có bản mới";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(480, 320);

            var head = new Label { Text = "Có bản mới " + u.Version + "  (đang dùng " + current + ")", Dock = DockStyle.Top, Height = 30,
                                   Font = new Font(Font, FontStyle.Bold), Padding = new Padding(10, 8, 10, 0), Name = "upd-head" };
            var how = new Label { Text = "Tải " + u.AssetName + " về, thoát Tre SSH rồi chép đè tệp cũ. Cài đặt và danh sách server được giữ nguyên.",
                                  Dock = DockStyle.Top, Height = 40, Padding = new Padding(10, 4, 10, 0) };
            var notes = new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Name = "upd-notes",
                                      Text = (string.IsNullOrEmpty(u.Notes) ? "(Không có ghi chú phát hành.)" : u.Notes).Replace("\r\n", "\n").Replace("\n", "\r\n") };
            var pad = new Panel { Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 4) };
            pad.Controls.Add(notes);

            var bar = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
            var later = new Button { Text = "Để sau", AutoSize = true, DialogResult = DialogResult.Cancel, Name = "upd-later" };
            var skip = new Button { Text = "Bỏ qua bản này", AutoSize = true, DialogResult = DialogResult.Ignore, Name = "upd-skip" };
            var get = new Button { Text = "Tải về", AutoSize = true, DialogResult = DialogResult.Yes, Name = "upd-get" };
            bar.Controls.AddRange(new Control[] { later, skip, get });

            Controls.Add(pad);
            Controls.Add(how);
            Controls.Add(head);
            Controls.Add(bar);
            AcceptButton = get; CancelButton = later;
        }
    }
}
