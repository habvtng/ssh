// Một phiên theo dõi log file trên server: chạy `tail -F` qua SSH, đọc luồng ra, cắt thành dòng, và TỰ NỐI LẠI khi rớt mạng.
// Không đụng WinForms → test được với sshd thật bằng project winapp.tests.
//
// Quy tắc nối lại (cố ý thận trọng, vì thử đăng nhập lặp lại là cách nhanh nhất để bị fail2ban khóa IP):
//   - Chưa từng chạy được lần nào (sai host/mật khẩu/khóa) → DỪNG ngay (Failed), không thử lại.
//   - Lỗi XÁC THỰC ở bất kỳ lúc nào (kể cả khi đang nối lại, vd đổi mật khẩu) → DỪNG ngay.
//   - Mất kết nối sau khi đã chạy → thử lại với độ trễ tăng dần 3s,3s,5s,5s,10s,10s,20s,30s…, tối đa MaxReconnects lần liên tiếp.
//   - Sau khi nối lại chỉ lấy dòng MỚI (-n 0): các dòng ghi trong lúc mất kết nối sẽ thiếu (giao diện chèn dòng báo rõ điều này).
using System;
using System.Threading;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace TreSSH.Logs
{
    public enum LogState { Idle, Connecting, Running, Reconnecting, Stopped, Failed }

    public class LogSession : IDisposable
    {
        public const int MaxReconnects = 40;
        static readonly int[] Backoff = { 3, 3, 5, 5, 10, 10, 20, 30 };

        readonly ConnectionInfo _ci;
        readonly Func<int, string> _commandFor;     // dựng lệnh theo số dòng đầu (lần nối lại dùng 0)
        readonly int _initialLines;
        readonly bool _autoReconnect;
        readonly ManualResetEventSlim _wake = new ManualResetEventSlim(false);

        volatile bool _stop;
        Thread _thread;
        SshClient _client;
        readonly object _lock = new object();

        public LogState State { get; private set; }

        /// Các dòng mới (gọi từ luồng nền — nơi nhận phải tự chuyển về luồng giao diện).
        public event Action<string[]> Lines;
        /// Đổi trạng thái + thông điệp (gọi từ luồng nền).
        public event Action<LogState, string> StateChanged;

        /// Theo dõi một file log (tail -F).
        public LogSession(ConnectionInfo ci, string path, int initialLines, bool autoReconnect)
            : this(ci, n => LogCommand.Build(path, n), initialLines, autoReconnect) { }

        /// Theo dõi MỘT LỆNH bất kỳ chạy liên tục (vd `docker logs -f`). commandFor phải trả về lệnh đã bọc bằng LogCommand.WrapFollow
        /// để kênh đóng thì lệnh cũng bị kill. Dùng chung cơ chế tự nối lại / không thử lại khi lỗi xác thực.
        public LogSession(ConnectionInfo ci, Func<int, string> commandFor, int initialLines, bool autoReconnect)
        {
            // Dựng thử lệnh ngay để báo lỗi đường dẫn/số dòng/ID sớm (ném ArgumentException) thay vì lúc đang kết nối.
            commandFor(initialLines);
            _ci = ci; _commandFor = commandFor; _initialLines = initialLines; _autoReconnect = autoReconnect;
        }

        public void Start()
        {
            if (_thread != null) throw new InvalidOperationException("Phiên đã được bắt đầu.");
            _thread = new Thread(Loop) { IsBackground = true, Name = "log-tail" };
            _thread.Start();
        }

        void SetState(LogState s, string msg)
        {
            State = s;
            var h = StateChanged;
            if (h != null) h(s, msg ?? "");
        }

        void Loop()
        {
            int fails = 0;
            bool first = true;
            bool everRan = false;
            while (!_stop)
            {
                SetState(first ? LogState.Connecting : LogState.Reconnecting, first ? "" : "lần " + (fails + 1));
                string reason = null;
                bool authFail = false;
                try { RunOnce(first ? _initialLines : 0, () => { everRan = true; fails = 0; }); }
                catch (SshAuthenticationException ex) { reason = ex.Message; authFail = true; }
                catch (Exception ex) { reason = ex.Message; }
                CloseClient();
                if (_stop) break;

                if (authFail) { SetState(LogState.Failed, "Xác thực thất bại — không thử lại để tránh bị khóa tài khoản: " + reason); return; }
                if (!everRan) { SetState(LogState.Failed, reason ?? "Không kết nối được"); return; }
                if (!_autoReconnect) { SetState(LogState.Stopped, "Mất kết nối" + (reason == null ? "" : ": " + reason)); return; }
                if (++fails > MaxReconnects) { SetState(LogState.Failed, "Đã thử nối lại " + MaxReconnects + " lần không được" + (reason == null ? "" : ": " + reason)); return; }

                SetState(LogState.Reconnecting, "mất kết nối" + (reason == null ? "" : " (" + reason + ")") + " — thử lại sau " + Backoff[Math.Min(fails - 1, Backoff.Length - 1)] + "s");
                _wake.Reset();
                _wake.Wait(TimeSpan.FromSeconds(Backoff[Math.Min(fails - 1, Backoff.Length - 1)]));
                first = false;
            }
            SetState(LogState.Stopped, "");
        }

        /// Kết nối, chạy tail, đọc cho tới khi luồng đóng. onRunning gọi ngay khi tail đã được chạy.
        void RunOnce(int initialLines, Action onRunning)
        {
            var client = new SshClient(_ci) { KeepAliveInterval = TimeSpan.FromSeconds(15) };
            lock (_lock) { if (_stop) { client.Dispose(); return; } _client = client; }
            client.Connect();

            using (var cmd = client.CreateCommand(_commandFor(initialLines)))
            {
                var ar = cmd.BeginExecute();
                onRunning();
                SetState(LogState.Running, "");

                var splitter = new LineSplitter();
                var buf = new byte[16384];
                var stream = cmd.OutputStream;
                while (!_stop)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n > 0)
                    {
                        var lines = splitter.Feed(buf, n);
                        if (lines.Count > 0) { var h = Lines; if (h != null) h(lines.ToArray()); }
                        continue;
                    }
                    // Đọc được 0 byte: hoặc kênh đã đóng, hoặc Read() không chặn chờ và hiện chưa có dữ liệu — phân biệt bằng
                    // trạng thái lệnh/kết nối (đúng với cả hai kiểu hành vi của Read).
                    if (ar.IsCompleted || !client.IsConnected) break;
                    Thread.Sleep(40);
                }
                var rest = splitter.Flush();
                if (rest != null) { var h = Lines; if (h != null) h(new[] { rest }); }
                if (!_stop && !client.IsConnected) throw new SshConnectionException("Mất kết nối tới server");
            }
        }

        void CloseClient()
        {
            SshClient c;
            lock (_lock) { c = _client; _client = null; }
            if (c == null) return;
            // Đóng kết nối → kênh SSH đóng → `cat` phía server nhận EOF → kill `tail` (xem LogCommand.Build).
            try { if (c.IsConnected) c.Disconnect(); } catch { }
            try { c.Dispose(); } catch { }
        }

        /// Dừng theo dõi. An toàn khi gọi nhiều lần / từ luồng giao diện.
        public void Stop()
        {
            _stop = true;
            _wake.Set();
            CloseClient();
        }

        public void Dispose() { Stop(); }
    }
}
