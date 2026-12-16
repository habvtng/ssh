// Một phiên shell SSH: nối ShellStream của SSH.NET với TerminalScreen.
// Không đụng WinForms → test được với sshd thật bằng project winapp.tests.
using System;
using System.Reflection;
using System.Threading;
using Renci.SshNet;

namespace TreSSH.Term
{
    public class TermSession : IDisposable
    {
        readonly ConnectionInfo _ci;
        SshClient _client;
        ShellStream _shell;
        Thread _reader;
        volatile bool _disposed;
        volatile bool _channelClosed;
        // Báo cho luồng đọc có dữ liệu mới / kênh đóng. ShellStream.Read của SSH.NET 2020.0.2
        // KHÔNG chặn chờ (hết dữ liệu là trả 0 ngay), nên phải tự chờ bằng sự kiện này.
        readonly ManualResetEventSlim _signal = new ManualResetEventSlim(false);

        public TerminalScreen Screen { get; private set; }
        public bool IsOpen { get; private set; }
        /// Lý do phiên đóng (rỗng nếu đóng bình thường) — hiện cho người dùng thay vì im lặng.
        public string CloseReason { get; private set; }

        /// Phiên đóng (server ngắt, gõ exit, mất mạng). Gọi từ luồng đọc — view tự BeginInvoke.
        public event Action Closed;

        public TermSession(ConnectionInfo ci, TerminalScreen screen)
        {
            _ci = ci;
            Screen = screen;
        }

        /// Kết nối + mở shell có PTY. Chặn luồng gọi → chạy trong Task.Run.
        public void Connect()
        {
            _client = new SshClient(_ci);
            _client.KeepAliveInterval = TimeSpan.FromSeconds(30);
            _client.Connect();

            int cols, rows;
            lock (Screen) { cols = Screen.Cols; rows = Screen.Rows; }
            _shell = _client.CreateShellStream("xterm-256color", (uint)cols, (uint)rows, 0, 0, 16384);
            _shell.DataReceived += (s, e) => _signal.Set();
            _shell.ErrorOccurred += (s, e) => { CloseReason = e.Exception == null ? "lỗi kênh SSH" : e.Exception.Message; _channelClosed = true; _signal.Set(); };
            BindChannel();
            IsOpen = true;

            _reader = new Thread(ReadLoop) { IsBackground = true, Name = "ssh-term-reader" };
            _reader.Start();
        }

        // ShellStream 2020.0.2 không có sự kiện Closed công khai; kênh SSH bên trong thì có
        // thuộc tính IsOpen → lấy qua reflection (cùng cách với Resize).
        object _chan;
        PropertyInfo _isOpen;
        void BindChannel()
        {
            try
            {
                var f = typeof(ShellStream).GetField("_channel", BindingFlags.NonPublic | BindingFlags.Instance);
                _chan = f == null ? null : f.GetValue(_shell);
                if (_chan != null) _isOpen = _chan.GetType().GetProperty("IsOpen");
            }
            catch { _chan = null; }
        }
        bool ChannelOpen()
        {
            try
            {
                if (_chan == null || _isOpen == null) return true;   // không biết thì coi như còn mở
                object v = _isOpen.GetValue(_chan, null);
                return !(v is bool) || (bool)v;
            }
            catch { return true; }
        }

        void ReadLoop()
        {
            var buf = new byte[16384];
            try
            {
                while (!_disposed && _shell != null)
                {
                    // Đọc cờ đóng TRƯỚC khi đọc dữ liệu: dữ liệu đến trước lúc đóng vẫn được lấy hết.
                    bool closing = _channelClosed || !_client.IsConnected || !ChannelOpen();
                    int n = _shell.Read(buf, 0, buf.Length);
                    if (n > 0) { lock (Screen) Screen.Feed(buf, n); continue; }
                    if (closing) break;
                    _signal.Wait(200);
                    _signal.Reset();
                }
            }
            catch (Exception ex) { CloseReason = ex.GetType().Name + ": " + ex.Message; }
            finally
            {
                IsOpen = false;
                var h = Closed;
                if (h != null && !_disposed) h();
            }
        }

        public void Send(byte[] data)
        {
            if (!IsOpen || _shell == null || data == null || data.Length == 0) return;
            try { _shell.Write(data, 0, data.Length); _shell.Flush(); }
            catch { /* đang đóng */ }
        }

        /// Báo cho server kích thước cửa sổ mới (SIGWINCH). SSH.NET 2020.0.2 không có API
        /// công khai cho việc này nên gọi qua reflection vào kênh nội bộ của ShellStream.
        public void Resize(int cols, int rows)
        {
            if (!IsOpen || _shell == null) return;
            try
            {
                if (_chan == null) return;
                var m = _chan.GetType().GetMethod("SendWindowChangeRequest",
                    BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (m != null) m.Invoke(_chan, new object[] { (uint)cols, (uint)rows, 0u, 0u });
            }
            catch { /* thất bại thì giữ nguyên kích thước cũ phía server */ }
        }

        public void Dispose()
        {
            _disposed = true;
            IsOpen = false;
            try { if (_shell != null) _shell.Dispose(); } catch { }
            try { if (_client != null) { if (_client.IsConnected) _client.Disconnect(); _client.Dispose(); } } catch { }
        }
    }
}
