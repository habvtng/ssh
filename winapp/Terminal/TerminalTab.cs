// Một tab terminal: TerminalView + phiên SSH của một server. Tự kết nối khi mở;
// mất kết nối thì báo ngay trên màn hình và nhấn Enter để kết nối lại.
using System;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TreSSH.Term
{
    /// Trạng thái phiên: đang nối / đã nối / đã thoát (shell exit, server đóng) / lỗi (không nối được, mất kết nối).
    public enum TermState { Connecting, Connected, Ended, Failed }

    public class TerminalTab : Panel
    {
        readonly HostInfo _host;
        readonly TerminalView _view = new TerminalView { Dock = DockStyle.Fill };
        readonly Timer _titleTimer = new Timer { Interval = 500 };
        TermSession _sess;
        bool _connecting, _disposed;
        string _lastTitle = "";

        /// Server chương trình đặt tiêu đề (OSC 0/2) — vd "root@web01: /var/log".
        public event Action<string> TitleChanged;

        public TermState State { get; private set; }
        /// Đổi trạng thái (luôn gọi trên luồng UI).
        public event Action StateChanged;

        void SetState(TermState s)
        {
            if (State == s) return;
            State = s;
            var h = StateChanged; if (h != null) h();
        }

        /// Chỉ cho test giao diện: ép trạng thái mà không cần server thật.
        internal void DebugSetState(TermState s) { SetState(s); }

        public TerminalView View { get { return _view; } }

        /// Chữ tự gõ vào shell NGAY SAU lần kết nối đầu tiên thành công (kèm Enter) — vd `docker exec -it … sh` khi mở shell container.
        /// Chỉ gửi một lần: kết nối lại (Enter sau khi mất kết nối) không chạy lại lệnh.
        public string StartupInput { get; set; }

        public TerminalTab(HostInfo host)
        {
            _host = host;
            Dock = DockStyle.Fill;
            Controls.Add(_view);
            _view.UserInput += OnUserInput;
            _view.GridResized += (c, r) => { var s = _sess; if (s != null) s.Resize(c, r); };

            _titleTimer.Tick += (s, e) =>
            {
                string t; lock (_view.Screen) t = _view.Screen.Title;
                if (t != _lastTitle) { _lastTitle = t; var h = TitleChanged; if (h != null) h(t); }
            };
            _titleTimer.Start();
        }

        /// Kết nối (hoặc kết nối lại). An toàn khi gọi nhiều lần.
        public async void Start()
        {
            if (_connecting || _disposed) return;
            if (_sess != null && _sess.IsOpen) return;
            _connecting = true;
            SetState(TermState.Connecting);

            if (_sess != null) { _sess.Dispose(); _sess = null; }
            _view.Print("\u001b[2mĐang kết nối " + _host.Username + "@" + _host.Host + ":" + _host.Port + " …\u001b[0m\r\n");

            TermSession sess = null;
            try
            {
                // Dựng ConnectionInfo trên UI thread không sao (chỉ đọc file key / giải mã DPAPI).
                var ci = SshAuth.Build(_host);
                sess = new TermSession(ci, _view.Screen);
                sess.Closed += () => OnSessionClosed(sess);
                await Task.Run(() => sess.Connect());
                if (_disposed) { sess.Dispose(); return; }
                _sess = sess;
                SetState(TermState.Connected);
                _view.Focus();
                var startup = StartupInput; StartupInput = null;
                if (!string.IsNullOrEmpty(startup)) sess.Send(System.Text.Encoding.UTF8.GetBytes(startup + "\r"));
            }
            catch (Exception ex)
            {
                if (sess != null) sess.Dispose();
                if (!_disposed) SetState(TermState.Failed);
                _view.Print("\u001b[31mKhông kết nối được: " + ex.Message + "\u001b[0m\r\n" +
                            "Nhấn Enter để thử lại.\r\n");
            }
            finally { _connecting = false; }
        }

        /// Kết nối lại khi phiên đã thoát/lỗi (nút "Kết nối lại" và phím Enter trong terminal). Phiên đang mở thì không làm gì.
        public void Reconnect() { Start(); }

        void OnSessionClosed(TermSession which)
        {
            if (_disposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (_disposed || which != _sess) return;
                    SetState(string.IsNullOrEmpty(which.CloseReason) ? TermState.Ended : TermState.Failed);
                    var why = string.IsNullOrEmpty(which.CloseReason) ? "" : " (" + which.CloseReason + ")";
                    _view.Print("\r\n\u001b[33m[Phiên đã đóng" + why + "] — nhấn Enter để kết nối lại.\u001b[0m\r\n");
                }));
            }
            catch (InvalidOperationException) { /* form đang đóng */ }
        }

        void OnUserInput(byte[] data)
        {
            var s = _sess;
            if (s != null && s.IsOpen) { s.Send(data); return; }
            // Chưa/không còn kết nối: Enter = thử lại.
            if (!_connecting && Array.IndexOf(data, (byte)'\r') >= 0) Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _disposed = true;
                _titleTimer.Stop(); _titleTimer.Dispose();
                var s = _sess; _sess = null;
                if (s != null) s.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
