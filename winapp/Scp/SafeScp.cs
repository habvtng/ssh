// CỔNG DUY NHẤT để tạo ScpClient trong app. Mọi nơi cần SCP phải gọi SafeScp.Create(), không `new ScpClient(...)` trực tiếp.
//
// VÌ SAO: nâng SSH.NET lên >= 2026.0.0 KHÔNG tự làm SCP an toàn. Bản vá chỉ (1) đánh dấu lỗi thời các constructor tự chọn
// cách quote mặc định, và (2) bắt buộc truyền cách quote tường minh — còn cách quote mặc định (DoubleQuote) vẫn giữ nguyên
// và vẫn CHÈN LỆNH ĐƯỢC: tải file tên `evil$(touch PWNED).txt` làm server chạy `touch PWNED` (đã kiểm chứng trên sshd thật,
// cả bản 2020.0.2 lẫn constructor mặc định của 2026.0.1; xem GHSA-mggc-4xg6-vcxf). Chỉ RemotePathTransformation.ShellQuote
// quote đúng cho shell POSIX.
//
// Hai lớp chặn để không ai quên:
//   1. winapp.csproj đặt WarningsAsErrors=CS0618 → gọi constructor lỗi thời là LỖI BIÊN DỊCH.
//   2. winapp.tests quét mã nguồn: ngoài file này không được có `new ScpClient(` hay `RemotePathTransformation.DoubleQuote/None`.
//
// Hạn chế: ShellQuote giả định server dùng shell POSIX (bash/dash/ash/zsh) — đúng với Linux. Server dùng shell lạ
// (csh, shell của thiết bị mạng…) thì dùng SFTP (SftpClient) — không qua shell nên không có loại lỗi này.
using Renci.SshNet;

namespace TreSSH.Scp
{
    public static class SafeScp
    {
        /// Tạo ScpClient với cách quote an toàn cho shell POSIX. Gọi Connect() như bình thường.
        public static ScpClient Create(ConnectionInfo ci)
        {
            return new ScpClient(ci, RemotePathTransformation.ShellQuote);
        }
    }
}
