// Giữ một kết nối SSH tới server để chạy lệnh docker. Không ném lỗi: lỗi nằm trong DockerSnapshot / DockerResult.
using System;
using Renci.SshNet;

namespace TreSSH.Docker
{
    public class DockerClient : IDisposable
    {
        readonly ConnectionInfo _ci;
        SshClient _client;
        readonly object _lock = new object();

        public DockerClient(ConnectionInfo ci) { _ci = ci; }

        SshClient Connected()
        {
            if (_client == null || !_client.IsConnected)
            {
                Reset();
                _client = new SshClient(_ci) { KeepAliveInterval = TimeSpan.FromSeconds(30) };
                _client.Connect();
            }
            return _client;
        }

        void Reset()
        {
            if (_client == null) return;
            try { if (_client.IsConnected) _client.Disconnect(); } catch { }
            try { _client.Dispose(); } catch { }
            _client = null;
        }

        /// Lấy toàn bộ danh sách (container/image/volume/network). stats = kèm CPU/RAM từng container (chậm hơn ~1–2s).
        public DockerSnapshot Snapshot(bool sudo, bool stats)
        {
            lock (_lock)
            {
                try
                {
                    using (var cmd = Connected().CreateCommand(DockerParser.Command(sudo, stats)))
                    {
                        cmd.CommandTimeout = TimeSpan.FromSeconds(stats ? 45 : 25);
                        return DockerParser.Parse(cmd.Execute());
                    }
                }
                catch (Exception ex)
                {
                    Reset();
                    return new DockerSnapshot { Error = ex.Message, Unreachable = true };
                }
            }
        }

        /// Chạy một lệnh docker đã dựng bằng DockerCmd và phân loại kết quả. timeoutSec: pull có thể rất lâu.
        public DockerResult Run(string command, int timeoutSec)
        {
            lock (_lock)
            {
                try
                {
                    using (var cmd = Connected().CreateCommand(command))
                    {
                        cmd.CommandTimeout = TimeSpan.FromSeconds(timeoutSec);
                        var output = cmd.Execute();
                        // SSH.NET 2026: ExitStatus là int? — null (không có mã thoát) phải coi là LỖI, không phải thành công.
                        return DockerResult.Classify(cmd.ExitStatus ?? -1, output + cmd.Error);
                    }
                }
                catch (Exception ex)
                {
                    Reset();
                    return new DockerResult { Ok = false, Kind = DockerErrorKind.Other, Message = "Mất kết nối khi chạy lệnh: " + ex.Message, Output = ex.Message };
                }
            }
        }

        public void Dispose() { lock (_lock) Reset(); }
    }
}
