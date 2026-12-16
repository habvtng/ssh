// Giữ một kết nối SSH tới server để lấy danh sách tiến trình và dừng tiến trình. Không ném lỗi:
// lỗi nằm trong ProcSnapshot.Error / KillResult.
using System;
using Renci.SshNet;

namespace TreSSH.Monitor
{
    public class ProcessClient : IDisposable
    {
        readonly ConnectionInfo _ci;
        SshClient _client;
        readonly object _lock = new object();

        public ProcessClient(ConnectionInfo ci) { _ci = ci; }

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

        /// Lấy danh sách tiến trình (chặn ~0,6–1s) → chạy trong Task.Run.
        public ProcSnapshot Snapshot()
        {
            lock (_lock)
            {
                try
                {
                    using (var cmd = Connected().CreateCommand(ProcessParser.Command))
                    {
                        cmd.CommandTimeout = TimeSpan.FromSeconds(20);
                        return ProcessParser.Parse(cmd.Execute());
                    }
                }
                catch (Exception ex)
                {
                    Reset();
                    return new ProcSnapshot { Error = ex.Message, Unreachable = true };
                }
            }
        }

        /// Gửi tín hiệu dừng. pid + startTicks lấy từ chính dòng đang chọn; lệnh tự từ chối nếu PID đã bị tái sử dụng.
        public KillResult Kill(int pid, string startTicks, int signal)
        {
            string command;
            try { command = ProcessKiller.BuildCommand(pid, startTicks, signal); }
            catch (ArgumentException ex) { return new KillResult { Outcome = KillOutcome.Failed, Message = ex.Message }; }

            lock (_lock)
            {
                try
                {
                    using (var cmd = Connected().CreateCommand(command))
                    {
                        cmd.CommandTimeout = TimeSpan.FromSeconds(15);
                        var output = cmd.Execute();
                        // SSH.NET 2026: ExitStatus là int? (null = server không gửi mã thoát). Coi là -1 (lỗi), tuyệt đối không coi là 0 (thành công).
                        return ProcessKiller.Classify(cmd.ExitStatus ?? -1, output + cmd.Error);
                    }
                }
                catch (Exception ex)
                {
                    Reset();
                    return new KillResult { Outcome = KillOutcome.Failed, Message = "Mất kết nối khi gửi lệnh: " + ex.Message };
                }
            }
        }

        public void Dispose() { lock (_lock) Reset(); }
    }
}
