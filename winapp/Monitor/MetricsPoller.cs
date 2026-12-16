// Giữ MỘT kết nối SSH tới mỗi server và hỏi số đo mỗi vài giây — nhanh hơn nhiều so với
// kết nối lại mỗi lần. Mất kết nối thì lần đo sau tự nối lại.
using System;
using Renci.SshNet;

namespace TreSSH.Monitor
{
    public class MetricsPoller : IDisposable
    {
        readonly ConnectionInfo _ci;
        SshClient _client;

        public MetricsPoller(ConnectionInfo ci) { _ci = ci; }

        /// Đo một lần (chặn ~0,5–1s) → chạy trong Task.Run. Không bao giờ ném lỗi: lỗi nằm trong Error.
        public HostMetric Sample()
        {
            try
            {
                if (_client == null || !_client.IsConnected)
                {
                    Reset();
                    _client = new SshClient(_ci) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
                    _client.Connect();
                }
                using (var cmd = _client.CreateCommand(MetricsParser.Command))
                {
                    cmd.CommandTimeout = TimeSpan.FromSeconds(12);
                    var output = cmd.Execute();
                    return MetricsParser.Parse(output);
                }
            }
            catch (Exception ex)
            {
                Reset();     // lần sau dựng kết nối mới
                return new HostMetric { Error = ex.Message, Unreachable = true };
            }
        }

        void Reset()
        {
            if (_client == null) return;
            try { if (_client.IsConnected) _client.Disconnect(); } catch { }
            try { _client.Dispose(); } catch { }
            _client = null;
        }

        public void Dispose() { Reset(); }
    }
}
