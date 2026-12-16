// Kiểm thử tích hợp với sshd THẬT (không giả lập): terminal + SFTP + copy 4 chiều.
// Chạy: dotnet run --project winapp.tests -- --integration <host> <port> <user> <pass> <thư-mục-test-trên-server>
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Renci.SshNet;
using Renci.SshNet.Common;
using TreSSH.Term;

namespace TreSSH.Tests
{
    static class Integration
    {
        static int _fail;
        static void Check(bool ok, string name, string detail = "")
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + name + (ok || detail == "" ? "" : " → " + detail));
            if (!ok) _fail++;
        }

        static bool WaitFor(Func<bool> cond, int ms = 8000)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { if (cond()) return true; Thread.Sleep(50); }
            return cond();
        }

        static string Text(TerminalScreen s) { lock (s) return s.GetText(true); }


        sealed class LogProbe
        {
            readonly object _l = new object();
            readonly System.Collections.Generic.List<string> _lines = new System.Collections.Generic.List<string>();
            readonly System.Collections.Generic.List<string> _states = new System.Collections.Generic.List<string>();
            public LogProbe(TreSSH.Logs.LogSession s)
            {
                s.Lines += a => { lock (_l) _lines.AddRange(a); };
                s.StateChanged += (st, m) => { lock (_l) _states.Add(st.ToString()); };
            }
            public string[] Lines { get { lock (_l) return _lines.ToArray(); } }
            public string[] States { get { lock (_l) return _states.ToArray(); } }
            public bool Has(string t) { return Lines.Any(x => x.Contains(t)); }
        }

        /// Kiểm thử theo dõi log trên sshd THẬT. Chạy được trên busybox (Alpine) lẫn GNU coreutils (Debian/Ubuntu).
        public static int RunLog(Func<ConnectionInfo> ci, string host, int port, string user, string pass)
        {
            Console.WriteLine("Tích hợp: theo dõi log file (tail -F qua SSH)");
            using (var adm = new SshClient(ci()))
            {
                adm.Connect();
                Func<string, string> sh = c => { var r = adm.RunCommand(c); return (r.Result + r.Error).Trim(); };
                var dir = "/tmp/tre-log-test";
                sh("rm -rf " + dir + "; mkdir -p " + dir + "; rm -f \"$HOME/PWNED2\" \"$HOME/tre-home.log\"");
                Func<string> tails = () => sh("for p in /proc/[0-9]*; do [ \"$(cat $p/comm 2>/dev/null)\" = tail ] && echo $p; done | wc -l");
                Check(tails() == "0", "(điều kiện đầu) server chưa có tiến trình tail nào", tails());

                var f = dir + "/app.log";
                sh("printf 'l1\\nl2\\nl3\\nl4\\nl5\\n' > " + f);

                // A) n dòng đầu + B) theo dõi dòng mới + UTF-8 + C) xoay vòng file
                using (var s = new TreSSH.Logs.LogSession(ci(), f, 3, true))
                {
                    var pr = new LogProbe(s);
                    s.Start();
                    Check(WaitFor(() => pr.Lines.Length >= 3, 8000), "nhận 3 dòng cuối khi bắt đầu", string.Join("|", pr.Lines));
                    Check(string.Join("|", pr.Lines.Take(3)) == "l3|l4|l5", "đúng 3 dòng cuối, đúng thứ tự (l3|l4|l5)", string.Join("|", pr.Lines));
                    Check(s.State == TreSSH.Logs.LogState.Running, "trạng thái Running");
                    sh("echo l6 >> " + f + "; echo 'Tiếng Việt: Hà Nội — đ ư ơ' >> " + f);
                    Check(WaitFor(() => pr.Has("l6") && pr.Has("Tiếng Việt: Hà Nội — đ ư ơ"), 8000), "dòng mới + tiếng Việt UTF-8 đến nguyên vẹn", string.Join("|", pr.Lines));
                    sh("mv " + f + " " + f + ".1; echo rotated-line > " + f);
                    Check(WaitFor(() => pr.Has("rotated-line"), 12000), "xoay vòng log (mv + tạo lại) → vẫn theo dõi file mới (tail -F)", string.Join("|", pr.Lines));
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    s.Stop();
                    Check(sw.ElapsedMilliseconds < 3000, "Stop() trả về nhanh", sw.ElapsedMilliseconds + "ms");
                }
                // G) KHÔNG để lại tiến trình tail mồ côi trên server sau khi dừng
                Check(WaitFor(() => tails() == "0", 6000), "sau khi dừng: server KHÔNG còn tiến trình tail mồ côi", tails());

                // D) file chưa tồn tại → có thông báo của tail, rồi tự theo dõi khi file xuất hiện
                var late = dir + "/later.log";
                using (var s = new TreSSH.Logs.LogSession(ci(), late, 10, true))
                {
                    var pr = new LogProbe(s);
                    s.Start();
                    Check(WaitFor(() => pr.Lines.Any(l => l.StartsWith("tail: ")), 8000), "file chưa có → nhận thông báo 'tail: …' (không văng)", string.Join("|", pr.Lines));
                    Check(s.State == TreSSH.Logs.LogState.Running, "vẫn Running khi file chưa có (chờ file xuất hiện)");
                    sh("echo appeared-later > " + late);
                    Check(WaitFor(() => pr.Has("appeared-later"), 15000), "file xuất hiện sau → tự theo dõi được", string.Join("|", pr.Lines));
                }

                // E) burst 50.000 dòng: đủ số, đúng thứ tự, không trùng
                var burst = dir + "/burst.log";
                sh("echo start > " + burst);
                using (var s = new TreSSH.Logs.LogSession(ci(), burst, 0, true))
                {
                    var pr = new LogProbe(s);
                    s.Start();
                    Check(WaitFor(() => s.State == TreSSH.Logs.LogState.Running, 8000), "sẵn sàng nhận burst");
                    System.Threading.Thread.Sleep(800);
                    sh("seq 1 50000 | sed 's/^/line /' >> " + burst);
                    bool all = WaitFor(() => pr.Lines.Length >= 50000, 40000);
                    var got = pr.Lines;
                    Check(all && got.Length == 50000, "burst 50.000 dòng: nhận đủ", got.Length + " dòng");
                    bool ordered = true; for (int k = 0; k < got.Length && ordered; k++) if (got[k] != "line " + (k + 1)) { ordered = false; Console.WriteLine("       lệch ở #" + k + ": " + got[k]); }
                    Check(ordered, "đúng thứ tự, không trùng, không mất dòng nào");
                }

                // F) tên file độc hại không được thực thi gì; ~ được bung đúng
                var evilDir = dir + "/we ird'$(touch PWNED2)`x";
                var q = TreSSH.Logs.LogCommand.Quote(evilDir);
                sh("mkdir -p " + q + " && echo first > " + q + "/\"a b.log\"");
                using (var s = new TreSSH.Logs.LogSession(ci(), evilDir + "/a b.log", 10, true))
                {
                    var pr = new LogProbe(s);
                    s.Start();
                    Check(WaitFor(() => pr.Has("first"), 8000), "đường dẫn có khoảng trắng/nháy/$()/backtick vẫn theo dõi được", string.Join("|", pr.Lines));
                }
                Check(sh("test -e \"$HOME/PWNED2\" && echo YES || echo NO") == "NO", "đường dẫn độc hại KHÔNG làm server chạy lệnh");
                sh("echo from-home > \"$HOME/tre-home.log\"");
                using (var s = new TreSSH.Logs.LogSession(ci(), "~/tre-home.log", 5, true))
                {
                    var pr = new LogProbe(s);
                    s.Start();
                    Check(WaitFor(() => pr.Has("from-home"), 8000), "đường dẫn ~/… được bung thành thư mục home", string.Join("|", pr.Lines));
                }
                sh("rm -f \"$HOME/tre-home.log\"");

                // H) rớt kết nối giữa chừng → tự nối lại, rồi tiếp tục nhận dòng mới
                var live = dir + "/live.log";
                sh("echo boot > " + live);
                using (var s = new TreSSH.Logs.LogSession(ci(), live, 0, true))
                {
                    var pr = new LogProbe(s);
                    s.Start();
                    Check(WaitFor(() => s.State == TreSSH.Logs.LogState.Running, 8000), "phiên chạy");
                    System.Threading.Thread.Sleep(600);
                    // Giết tiến trình phiên SSH phía server (cha của sh -c, cha của tail) → kênh bị đóng đột ngột
                    sh("for p in /proc/[0-9]*; do if [ \"$(cat $p/comm 2>/dev/null)\" = tail ]; then S=$(awk '{print $4}' /proc/${p#/proc/}/stat); SS=$(awk '{print $4}' /proc/$S/stat); kill $SS; fi; done");
                    Check(WaitFor(() => pr.States.Contains("Reconnecting"), 10000), "rớt kết nối → chuyển sang Reconnecting", string.Join(",", pr.States));
                    Check(WaitFor(() => pr.States.Count(t => t == "Running") >= 2, 25000), "tự nối lại thành công → Running lần 2", string.Join(",", pr.States));
                    sh("echo after-reconnect >> " + live);
                    Check(WaitFor(() => pr.Has("after-reconnect"), 10000), "sau khi nối lại vẫn nhận dòng mới", string.Join("|", pr.Lines));
                }
                Check(WaitFor(() => tails() == "0", 6000), "sau nối lại rồi dừng: không còn tail mồ côi", tails());

                // I/J) Sai mật khẩu / server không tới được → DỪNG ngay, không thử lại lặp
                var badCi = new ConnectionInfo(host, port, user, new PasswordAuthenticationMethod(user, "sai-mat-khau"));
                using (var s = new TreSSH.Logs.LogSession(badCi, f, 10, true))
                {
                    var pr = new LogProbe(s);
                    s.Start();
                    Check(WaitFor(() => s.State == TreSSH.Logs.LogState.Failed, 15000), "sai mật khẩu → Failed", string.Join(",", pr.States));
                    System.Threading.Thread.Sleep(4000);
                    Check(!pr.States.Contains("Reconnecting") && pr.States.Count(t => t == "Connecting") == 1, "sai mật khẩu: KHÔNG thử lại (tránh bị fail2ban khóa)", string.Join(",", pr.States));
                }
                var downCi = new ConnectionInfo("127.0.0.1", 1, user, new PasswordAuthenticationMethod(user, pass));
                using (var s = new TreSSH.Logs.LogSession(downCi, f, 10, true))
                {
                    var pr = new LogProbe(s);
                    s.Start();
                    Check(WaitFor(() => s.State == TreSSH.Logs.LogState.Failed, 10000) && !pr.States.Contains("Reconnecting"), "server không tới được lần đầu → Failed, không lặp", string.Join(",", pr.States));
                }

                // K) thiếu quyền đọc → nhận thông báo của tail (user thường 'bob' có sẵn từ phần trước, nếu có)
                if (sh("id bob >/dev/null 2>&1 && echo YES || echo NO") == "YES")
                {
                    sh("echo secret > " + dir + "/secret.log; chmod 600 " + dir + "/secret.log; chmod 755 " + dir);
                    var bobCi = new ConnectionInfo(host, port, "bob", new PasswordAuthenticationMethod("bob", "BobTest456"));
                    using (var s = new TreSSH.Logs.LogSession(bobCi, dir + "/secret.log", 5, true))
                    {
                        var pr = new LogProbe(s);
                        s.Start();
                        Check(WaitFor(() => pr.Lines.Any(l => l.Contains("ermission denied")), 10000), "file không đủ quyền → thông báo 'Permission denied' hiện ra, không văng", string.Join("|", pr.Lines));
                    }
                }
                Check(WaitFor(() => tails() == "0", 8000), "kết thúc: server sạch tiến trình tail", tails());
                sh("rm -rf " + dir);
            }
            return _fail;
        }


        // ---- Docker: chạy các lệnh của tab Docker NGAY TRÊN MÁY NÀY bằng docker CLI có sẵn ----
        // Không dùng SSH/container: lớp SSH đã được kiểm chứng ở các tab khác, còn thứ cần xác nhận ở đây là lệnh docker thật + định dạng
        // JSON thật + thông báo lỗi thật. KHÔNG gắn docker.sock vào container (trao quyền điều khiển toàn bộ Docker của người chạy test).
        static string LSh(string script, out int exit, params string[] env)
        {
            var psi = new System.Diagnostics.ProcessStartInfo("sh") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(script);
            for (int k = 0; k + 1 < env.Length; k += 2) psi.Environment[env[k]] = env[k + 1];
            using (var p = System.Diagnostics.Process.Start(psi))
            {
                var so = p.StandardOutput.ReadToEndAsync(); var se = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(180000)) { try { p.Kill(); } catch { } exit = -1; return "(quá hạn 180s)"; }
                exit = p.ExitCode;
                return (so.Result + se.Result);
            }
        }
        static string LSh(string script) { int e; return LSh(script, out e).Trim(); }

        /// AN TOÀN cho daemon đang có dữ liệu thật: mọi thứ test tạo ra mang nhãn tre.test=1 và tiền tố tre-dk-; dọn dẹp CHỈ lọc theo nhãn đó
        /// (không bao giờ theo tên chung, không prune); các ca thao tác chỉ dùng ID của chính container test vừa tạo.
        public static int RunDockerLocal()
        {
            Console.WriteLine("Kiểm thử Docker trên daemon thật của máy này (chỉ đụng tới thứ có nhãn tre.test=1)");
            int ex;
            var ver = LSh("docker version --format '{{.Server.Version}}' 2>&1", out ex).Trim();
            if (ex != 0) { Console.WriteLine("  (bỏ qua: máy này không có Docker daemon chạy — " + ver.Split('\n')[0] + ")"); return _fail; }

            Func<string, TreSSH.Docker.DockerResult> run = cmd => { int e; var o = LSh(cmd, out e); return TreSSH.Docker.DockerResult.Classify(e, o); };
            Func<bool, TreSSH.Docker.DockerSnapshot> snap = st => { int e; return TreSSH.Docker.DockerParser.Parse(LSh(TreSSH.Docker.DockerParser.Command(false, st), out e)); };
            Func<string, TreSSH.Docker.DockerContainer> mine = n => snap(false).Containers.FirstOrDefault(c => c.Name == n);
            Action cleanup = () => LSh(
                "ids=$(docker ps -aq --filter label=tre.test=1); [ -n \"$ids\" ] && docker rm -f $ids >/dev/null 2>&1; " +
                "v=$(docker volume ls -q --filter label=tre.test=1); [ -n \"$v\" ] && docker volume rm $v >/dev/null 2>&1; " +
                "docker rmi tre-dk-test:1 tre-dk-test:2 >/dev/null 2>&1; true");
            cleanup();

            var s0 = snap(false);
            Check(s0.Ok && s0.ServerVersion == ver, "đọc được phiên bản daemon qua đúng script/lệnh của app (base64 | sh)", s0.Error);
            Console.WriteLine("       → Docker " + s0.ServerVersion + " · " + s0.Containers.Count + " container · " + s0.Images.Count + " image · " + s0.Volumes.Count + " volume · " + s0.Networks.Count + " network (phân tích được cả dữ liệu thật có sẵn, không văng)");
            Check(s0.Containers.All(c => TreSSH.Docker.DockerCmd.IsContainerId(c.Id)), "mọi container thật đều có ID đúng định dạng 64 hex (bộ kiểm tra ID không loại nhầm container thật nào)");
            Check(s0.Images.All(im => TreSSH.Docker.DockerCmd.IsImageId(im.Id) && (im.Dangling || TreSSH.Docker.DockerCmd.IsImageRef(im.Ref))), "mọi image thật đều có ID/tham chiếu vượt qua bộ kiểm tra (không loại nhầm image thật nào)",
                  string.Join(" | ", s0.Images.Where(im => !(TreSSH.Docker.DockerCmd.IsImageId(im.Id) && (im.Dangling || TreSSH.Docker.DockerCmd.IsImageRef(im.Ref)))).Select(im => im.Ref).Take(3)));
            Check(s0.Volumes.All(v => TreSSH.Docker.DockerCmd.IsVolumeName(v.Name) || v.Name.Length == 64), "mọi volume thật có tên vượt qua bộ kiểm tra (hoặc là volume ẩn danh 64 ký tự)",
                  string.Join(" | ", s0.Volumes.Where(v => !(TreSSH.Docker.DockerCmd.IsVolumeName(v.Name) || v.Name.Length == 64)).Select(v => v.Name).Take(3)));

            try
            {
                LSh("docker run -d --name tre-dk-web --label tre.test=1 --label com.docker.compose.project=tre-dk-proj alpine:3.20 sh -c 'echo started; while :; do echo tick; sleep 1; done'");
                LSh("docker create --name tre-dk-idle --label tre.test=1 alpine:3.20 sleep 600");
                LSh("docker volume create --label tre.test=1 tre-dk-vol");
                System.Threading.Thread.Sleep(1500);

                var web = mine("tre-dk-web"); var idle = mine("tre-dk-idle");
                Check(web != null && web.IsRunning && web.Image == "alpine:3.20" && web.Id.Length == 64, "thấy container test đang chạy: tên/image/trạng thái/ID 64 hex");
                Check(web != null && web.Project == "tre-dk-proj", "nhận ra nhãn compose project từ JSON thật", web == null ? "" : web.Project);
                Check(idle != null && idle.State == "created", "container mới tạo chưa chạy → 'created'", idle == null ? "" : idle.State);
                if (web == null || idle == null) return _fail;

                var ws = snap(true).Containers.First(c => c.Name == "tre-dk-web");
                Check(ws.HasStats && ws.Cpu >= 0 && ws.MemUsage.Contains("/") && ws.MemPct >= 0, "stats thật: CPU/RAM của container đang chạy", ws.Cpu + "% " + ws.MemUsage);
                Check(snap(false).Images.Any(im => im.Ref == "alpine:3.20"), "danh sách image có alpine:3.20");
                Check(snap(false).Networks.Any(n => n.Name == "bridge" && n.IsBuiltin), "danh sách network có bridge");
                Check(snap(false).Volumes.Any(v => v.Name == "tre-dk-vol"), "danh sách volume có volume test");

                // Vòng đời container (đúng chuỗi lệnh app gửi)
                Func<string, string[], TreSSH.Docker.DockerResult> act = (kind, ids) =>
                    run(kind == "stop" ? TreSSH.Docker.DockerCmd.Stop(ids, 2, false) : kind == "start" ? TreSSH.Docker.DockerCmd.Start(ids, false)
                      : kind == "restart" ? TreSSH.Docker.DockerCmd.Restart(ids, 2, false) : kind == "pause" ? TreSSH.Docker.DockerCmd.Pause(ids, false)
                      : TreSSH.Docker.DockerCmd.Unpause(ids, false));
                var r = act("stop", new[] { web.Id });
                Check(r.Ok && mine("tre-dk-web").State == "exited", "dừng → exited", r.Message);
                r = act("start", new[] { web.Id });
                Check(r.Ok && mine("tre-dk-web").IsRunning, "chạy lại → running", r.Message);
                r = act("restart", new[] { web.Id });
                Check(r.Ok && mine("tre-dk-web").IsRunning, "khởi động lại → running", r.Message);
                r = act("pause", new[] { web.Id });
                Check(r.Ok && mine("tre-dk-web").IsPaused, "tạm dừng → paused", r.Message);
                r = act("unpause", new[] { web.Id });
                Check(r.Ok && mine("tre-dk-web").IsRunning, "bỏ tạm dừng → running", r.Message);
                r = act("start", new[] { idle.Id, web.Id });
                Check(r.Ok && mine("tre-dk-idle").IsRunning, "chạy nhiều container một lệnh", r.Message);
                r = act("stop", new[] { idle.Id, web.Id });
                Check(r.Ok && !mine("tre-dk-idle").IsRunning && !mine("tre-dk-web").IsRunning, "dừng nhiều container một lệnh", r.Message);
                act("start", new[] { web.Id });

                var ins = run(TreSSH.Docker.DockerCmd.Inspect(web.Id, false));
                Check(ins.Ok && Newtonsoft.Json.Linq.JArray.Parse(ins.Output)[0]["Name"].ToString() == "/tre-dk-web", "inspect trả JSON hợp lệ", ins.Message);

                // Theo dõi log + KHÔNG để lại tiến trình `docker logs -f` mồ côi khi đóng kênh (stdin)
                Func<string> logProcs = () => LSh("ps -axo command | grep -c '[d]ocker logs --tail'");
                Check(logProcs() == "0", "(điều kiện đầu) chưa có tiến trình `docker logs --tail` nào", logProcs());
                var psi = new System.Diagnostics.ProcessStartInfo("sh") { RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false };
                psi.ArgumentList.Add("-c"); psi.ArgumentList.Add(TreSSH.Docker.DockerCmd.LogsFollow(web.Id, 5, false));
                var got = new System.Collections.Generic.List<string>();
                using (var lp = System.Diagnostics.Process.Start(psi))
                {
                    var reader = new System.Threading.Thread(() => { string l; while ((l = lp.StandardOutput.ReadLine()) != null) lock (got) got.Add(l); }) { IsBackground = true };
                    reader.Start();
                    Check(WaitFor(() => { lock (got) return got.Count(l => l == "tick") >= 3; }, 12000), "docker logs -f thật: nhận các dòng log mới đều đặn", string.Join("|", got.Take(8)));
                    Check(logProcs() != "0", "trong lúc theo dõi: có tiến trình `docker logs` đang chạy (đúng như mong đợi)");
                    lp.StandardInput.Close();                  // = kênh SSH đóng: `cat` nhận EOF → kill docker logs
                    Check(lp.WaitForExit(8000), "đóng stdin → toàn bộ lệnh bọc tự kết thúc");
                }
                Check(WaitFor(() => logProcs() == "0", 6000), "sau khi đóng kênh: KHÔNG còn tiến trình `docker logs -f` mồ côi", logProcs());

                // Xóa: container đang chạy bị từ chối nếu không -f (an toàn mặc định)
                r = run(TreSSH.Docker.DockerCmd.Remove(new[] { web.Id }, false, false, false));
                Check(!r.Ok && mine("tre-dk-web") != null, "xóa container ĐANG CHẠY không có -f → bị từ chối, container còn nguyên", r.Message);
                r = run(TreSSH.Docker.DockerCmd.Remove(new[] { web.Id }, true, false, false));
                Check(r.Ok && mine("tre-dk-web") == null, "xóa với -f → mất khỏi danh sách", r.Message);
                // `docker rm -f` với container không tồn tại THÀNH CÔNG im lặng (-f bỏ qua container không có); không có -f thì mới báo lỗi.
                r = run(TreSSH.Docker.DockerCmd.Remove(new[] { web.Id }, true, false, false));
                Check(r.Ok, "rm -f container đã bị xóa → thành công im lặng (idempotent, đúng hành vi thật của docker)", r.Kind + ": " + r.Output);
                r = run(TreSSH.Docker.DockerCmd.Remove(new[] { web.Id }, false, false, false));
                Check(!r.Ok && r.Kind == TreSSH.Docker.DockerErrorKind.NotFound, "rm (không -f) container không tồn tại → NotFound (phân loại đúng thông báo thật)", r.Kind + ": " + r.Output);

                // Image: gỡ tag KHÔNG làm mất image gốc
                LSh("docker tag alpine:3.20 tre-dk-test:1");
                Check(snap(false).Images.Any(im => im.Ref == "tre-dk-test:1"), "thấy tag test mới tạo");
                r = run(TreSSH.Docker.DockerCmd.RemoveImages(new[] { "tre-dk-test:1" }, false, false));
                var after = snap(false);
                Check(r.Ok && !after.Images.Any(im => im.Ref == "tre-dk-test:1") && after.Images.Any(im => im.Ref == "alpine:3.20"), "rmi repo:tag chỉ gỡ TAG đó — alpine:3.20 gốc vẫn còn", r.Message);
                LSh("docker tag alpine:3.20 tre-dk-test:2; docker create --name tre-dk-useimg --label tre.test=1 tre-dk-test:2 sleep 5");
                r = run(TreSSH.Docker.DockerCmd.RemoveImages(new[] { "tre-dk-test:2" }, false, false));
                Check(r.Ok || r.Kind == TreSSH.Docker.DockerErrorKind.InUse, "gỡ tag của image có container dùng: gỡ được tag hoặc báo InUse", r.Kind + ": " + r.Output);

                // Volume
                r = run(TreSSH.Docker.DockerCmd.RemoveVolumes(new[] { "tre-dk-vol" }, false));
                Check(r.Ok && !snap(false).Volumes.Any(v => v.Name == "tre-dk-vol"), "xóa volume test", r.Message);
                LSh("docker volume create --label tre.test=1 tre-dk-vol; docker create --name tre-dk-usevol --label tre.test=1 -v tre-dk-vol:/data alpine:3.20 true");
                r = run(TreSSH.Docker.DockerCmd.RemoveVolumes(new[] { "tre-dk-vol" }, false));
                Check(!r.Ok && r.Kind == TreSSH.Docker.DockerErrorKind.InUse && snap(false).Volumes.Any(v => v.Name == "tre-dk-vol"), "xóa volume ĐANG được container gắn → InUse (đúng thông báo thật), volume còn nguyên", r.Kind + ": " + r.Output);

                // Pull
                r = run(TreSSH.Docker.DockerCmd.Pull("alpine:3.20", false));
                Check(r.Ok, "pull image có sẵn → thành công", r.Output);
                r = run(TreSSH.Docker.DockerCmd.Pull("tre-dk-khong-ton-tai-xyz:1", false));
                Check(!r.Ok && r.Message.Length > 0, "pull image không tồn tại → thất bại có thông báo", r.Kind + ": " + r.Message);

                // Vào shell container: đoạn `sh -c` chọn bash/sh chạy được thật (bỏ -t vì không có tty)
                LSh("docker run -d --name tre-dk-shell --label tre.test=1 alpine:3.20 sleep 120");
                var shellC = mine("tre-dk-shell");
                var shellIn = TreSSH.Docker.DockerCmd.ExecShellInput(shellC.Id, false).Replace("exec -it", "exec -i");
                var shOut = LSh("echo 'echo SHELL_OK; exit' | " + shellIn);
                Check(shOut.Contains("SHELL_OK"), "lệnh vào shell container chạy được (bash nếu có, không thì sh)", shOut);

                // Phân loại lỗi THẬT của docker CLI (không dùng chuỗi bịa)
                int e2;
                var dd = LSh("docker ps 2>&1", out e2, "DOCKER_HOST", "unix:///tmp/tre-khong-co-daemon.sock");
                Check(TreSSH.Docker.DockerResult.Classify(e2, dd).Kind == TreSSH.Docker.DockerErrorKind.DaemonDown, "daemon không kết nối được → DaemonDown (thông báo thật)", dd.Split('\n')[0]);
                var ni = LSh("PATH=/khong/co/gi docker ps 2>&1", out e2);
                Check(TreSSH.Docker.DockerResult.Classify(e2, ni).Kind == TreSSH.Docker.DockerErrorKind.NotInstalled, "không có lệnh docker → NotInstalled (thông báo thật)", ni.Split('\n')[0]);
                var sd = LSh("sudo -n true 2>&1", out e2);
                if (e2 != 0) Check(TreSSH.Docker.DockerResult.Classify(e2, sd).Kind == TreSSH.Docker.DockerErrorKind.SudoPassword, "sudo -n cần mật khẩu → SudoPassword (thông báo thật)", sd.Split('\n')[0]);
                else Console.WriteLine("       (bỏ qua ca SudoPassword: máy này có sudo không cần mật khẩu)");
                LSh("rm -f /tmp/tre-nosock; touch /tmp/tre-nosock; chmod 000 /tmp/tre-nosock");
                var np = LSh("docker ps 2>&1", out e2, "DOCKER_HOST", "unix:///tmp/tre-nosock");
                var npKind = TreSSH.Docker.DockerResult.Classify(e2, np).Kind;
                Console.WriteLine("       (thông tin) socket không đủ quyền trên macOS báo: \"" + np.Split('\n')[0].Trim() + "\" → " + npKind);
                LSh("rm -f /tmp/tre-nosock");
                Check(npKind == TreSSH.Docker.DockerErrorKind.NoPermission || npKind == TreSSH.Docker.DockerErrorKind.DaemonDown, "socket không truy cập được → báo NoPermission hoặc DaemonDown (có hướng dẫn), không rơi vào 'Other'", npKind + ": " + np.Split('\n')[0]);
            }
            finally { cleanup(); }
            var left = LSh("docker ps -aq --filter label=tre.test=1 | wc -l | tr -d ' '");
            Check(left == "0", "dọn sạch: không còn container test nào (chỉ lọc theo nhãn tre.test=1)", left);
            Check(LSh("docker volume ls -q --filter label=tre.test=1 | wc -l | tr -d ' '") == "0", "dọn sạch: không còn volume test nào");
            return _fail;
        }

        public static int Run(string[] a)
        {
            string host = a[1]; int port = int.Parse(a[2]); string user = a[3], pass = a[4], root = a[5];
            Func<ConnectionInfo> ci = () => new ConnectionInfo(host, port, user, new PasswordAuthenticationMethod(user, pass));

            Console.WriteLine("Tích hợp: terminal qua SSH thật");
            var screen = new TerminalScreen(80, 24);
            var sess = new TermSession(ci(), screen);
            bool closed = false;
            sess.Closed += () => closed = true;
            sess.Connect();
            Check(sess.IsOpen, "kết nối + mở shell có PTY");

            sess.Send(Encoding.UTF8.GetBytes("echo TRE-$((6*7))\r"));
            Check(WaitFor(() => Text(screen).Contains("TRE-42")), "gõ lệnh, nhận kết quả tính ra (TRE-42)", "IsOpen=" + sess.IsOpen + " lý do=" + sess.CloseReason + "\n" + Text(screen));

            sess.Send(Encoding.UTF8.GetBytes("printf '\\033[31mDO\\033[0m\\n'\r"));
            Check(WaitFor(() => { lock (screen) { for (int y = 0; y < screen.Rows; y++) { var l = screen.Line(y); for (int x = 0; x < l.Length - 1; x++) if (l[x].Ch == 'D' && l[x + 1].Ch == 'O' && l[x].Fg == TerminalScreen.Palette[1]) return true; } } return false; }),
                  "chữ ANSI đỏ từ server được tô đúng màu");

            sess.Send(Encoding.UTF8.GetBytes("echo 'Tiếng Việt: Hà Nội'\r"));
            Check(WaitFor(() => Text(screen).Contains("Tiếng Việt: Hà Nội")), "tiếng Việt UTF-8 đi–về nguyên vẹn");

            // Đổi kích thước: view gọi Screen.Resize rồi session.Resize → shell phải thấy cỡ mới.
            lock (screen) screen.Resize(100, 30);
            sess.Resize(100, 30);
            sess.Send(Encoding.UTF8.GetBytes("stty size\r"));
            Check(WaitFor(() => Text(screen).Contains("30 100")), "đổi cỡ cửa sổ tới server (stty size = 30 100)", Text(screen));

            sess.Send(Encoding.UTF8.GetBytes("exit\r"));
            Check(WaitFor(() => closed), "gõ exit → phiên báo Closed");
            sess.Dispose();

            Console.WriteLine("Tích hợp: SFTP + copy qua Transfer");
            var tmp = Path.Combine(Path.GetTempPath(), "tre-int-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(Path.Combine(tmp, "up", "deep"));
            File.WriteAllText(Path.Combine(tmp, "up", "x.txt"), "xin chao");
            File.WriteAllBytes(Path.Combine(tmp, "up", "deep", "big.bin"), Enumerable.Range(0, 700 * 1024).Select(i => (byte)(i * 7)).ToArray());

            var local = new LocalSource();
            using (var sftp = new SftpSource(ci(), "test"))
            {
                var names = sftp.List(root).Select(f => f.Name).ToList();
                Check(names.Contains("a.txt") && names.Contains("sub"), "liệt kê thư mục trên server", string.Join(",", names));

                // máy → server
                long tot = Transfer.Measure(local, Path.Combine(tmp, "up"));
                long lastDone = 0; bool monotonic = true;
                var r1 = Transfer.Copy(local, Path.Combine(tmp, "up"), sftp, root, "up", tot, (d, t) => { if (d < lastDone) monotonic = false; lastDone = d; }, CancellationToken.None);
                Check(r1.Files == 2, "máy→server: 2 tệp (thư mục lồng nhau)", "files=" + r1.Files);
                Check(lastDone == tot && monotonic, "tiến độ tăng đều và đạt 100%", lastDone + "/" + tot);
                Check(sftp.Exists(root + "/up/deep/big.bin"), "tệp lồng sâu có mặt trên server");

                // server → máy (đọc lại, so byte)
                var back = Path.Combine(tmp, "down");
                Directory.CreateDirectory(back);
                var r2 = Transfer.Copy(sftp, root + "/up", local, back, "up", 0, null, CancellationToken.None);
                var same = File.ReadAllBytes(Path.Combine(tmp, "up", "deep", "big.bin"))
                    .SequenceEqual(File.ReadAllBytes(Path.Combine(back, "up", "deep", "big.bin")));
                Check(r2.Files == 2 && same, "server→máy: nội dung 700KB khớp từng byte");

                // server → server (hai kết nối khác nhau)
                using (var sftp2 = new SftpSource(ci(), "test2"))
                {
                    var r3 = Transfer.Copy(sftp, root + "/up", sftp2, root, "up_copy", 0, null, CancellationToken.None);
                    Check(r3.Files == 2 && sftp2.Exists(root + "/up_copy/x.txt"), "server→server");
                }

                // đổi tên + xóa đệ quy
                sftp.Rename(root + "/up_copy", root + "/up_renamed");
                Check(sftp.Exists(root + "/up_renamed") && !sftp.Exists(root + "/up_copy"), "đổi tên thư mục trên server");
                sftp.Delete(root + "/up_renamed");
                sftp.Delete(root + "/up");
                Check(!sftp.Exists(root + "/up_renamed") && !sftp.Exists(root + "/up"), "xóa thư mục đệ quy trên server");

                // hủy giữa chừng
                var cts = new CancellationTokenSource();
                bool cancelled = false;
                try { Transfer.Copy(local, Path.Combine(tmp, "up"), sftp, root, "cancel_me", tot, (d, t) => cts.Cancel(), cts.Token); }
                catch (OperationCanceledException) { cancelled = true; }
                Check(cancelled, "nút Dừng hủy được giữa chừng");
                if (sftp.Exists(root + "/cancel_me")) sftp.Delete(root + "/cancel_me");
            }
            try { Directory.Delete(tmp, true); } catch { }

            Console.WriteLine("Tích hợp: giám sát CPU/RAM trên server thật");
            using (var poller = new Monitor.MetricsPoller(ci()))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var m = poller.Sample();
                var first = sw.ElapsedMilliseconds;
                Check(m.HasData, "đo lần đầu có dữ liệu", m.Error);
                Check(m.Cpu >= 0 && m.Cpu <= 100, "CPU trong 0..100", m.Cpu.ToString());
                Check(m.Cores >= 1, "đọc được số lõi", m.Cores.ToString());
                Check(m.MemTotal > 0 && m.MemUsed > 0 && m.MemUsed <= m.MemTotal, "RAM: 0 < dùng ≤ tổng", m.MemUsed + "/" + m.MemTotal);
                Check(m.UptimeSec > 0, "uptime > 0", m.UptimeSec.ToString());
                Check(m.DiskSize > 0 && m.DiskUsed >= 0, "đĩa gốc đọc được", m.DiskUsed + "/" + m.DiskSize);
                Check(m.Load.Length > 0, "load average", m.Load);
                Check(m.HasNet && m.NetDown >= 0 && m.NetUp >= 0, "đọc được mạng của interface vật lý", "HasNet=" + m.HasNet);
                // Đĩa vật lý có hay không tuỳ máy (VPS dùng dm-/md thì không thấy) → chỉ kiểm khi có.
                Check(!m.HasIo || (m.IoRead >= 0 && m.IoWrite >= 0), "đĩa I/O hợp lệ nếu có", "HasIo=" + m.HasIo);
                Console.WriteLine("       → mạng ↓ " + Monitor.MetricFormat.Rate(m.NetDown) + " ↑ " + Monitor.MetricFormat.Rate(m.NetUp)
                    + (m.HasIo ? "  đĩa đọc " + Monitor.MetricFormat.Rate(m.IoRead) + " ghi " + Monitor.MetricFormat.Rate(m.IoWrite) : "  (không thấy đĩa vật lý)"));
                Console.WriteLine("       → CPU " + m.Cpu + "%  " + m.Cores + " lõi  RAM " + Monitor.MetricFormat.Bytes(m.MemUsed) + "/" + Monitor.MetricFormat.Bytes(m.MemTotal)
                    + "  đĩa " + Monitor.MetricFormat.Bytes(m.DiskUsed) + "/" + Monitor.MetricFormat.Bytes(m.DiskSize) + "  load " + m.Load + "  lần đầu " + first + "ms");

                sw.Restart();
                var m2 = poller.Sample();
                Check(m2.HasData, "đo lần 2 (dùng lại kết nối)", m2.Error);
                Check(sw.ElapsedMilliseconds < first + 1500, "lần 2 không chậm hơn lần đầu (không nối lại)", sw.ElapsedMilliseconds + "ms vs " + first + "ms");
            }

            using (var bad = new Monitor.MetricsPoller(new ConnectionInfo(host, port, user, new PasswordAuthenticationMethod(user, "sai-mat-khau"))))
            {
                var mb = bad.Sample();
                Check(!mb.HasData && !string.IsNullOrEmpty(mb.Error), "sai mật khẩu → báo lỗi chứ không ném exception", mb.Error);
            }
            using (var down = new Monitor.MetricsPoller(new ConnectionInfo("127.0.0.1", 1, user, new PasswordAuthenticationMethod(user, pass))))
            {
                var md = down.Sample();
                Check(!md.HasData && !string.IsNullOrEmpty(md.Error), "server không tới được → báo lỗi", md.Error);
            }

            Console.WriteLine("Tích hợp: cảnh báo với số đo THẬT từ server");
            using (var poller = new Monitor.MetricsPoller(ci()))
            {
                var m = poller.Sample();
                var eng = new Monitor.AlertEngine { Settings = new Monitor.AlertSettings { DurationSec = 0, RamPct = 1, CpuOn = false, DiskOn = false } };
                // RAM thật chắc chắn ≥ 1% → phải báo ngay
                var ev = eng.Evaluate("h", "srv-test", m, DateTime.Now);
                Check(ev.Count == 1 && ev[0].Rule == Monitor.AlertRule.Ram && ev[0].Kind == Monitor.AlertKind.Fired, "ngưỡng RAM 1% + số đo thật → báo RAM", ev.Count > 0 ? ev[0].Message : "không có sự kiện");
                Check(ev.Count > 0 && ev[0].Message.Contains("ngưỡng 1%"), "nội dung nêu đúng ngưỡng", ev.Count > 0 ? ev[0].Message : "");
                Check(eng.Active("h").Count == 1, "thẻ có 1 cảnh báo đang hiệu lực", string.Join("|", eng.Active("h")));
                // Nâng ngưỡng lên 100% → số đo thật (<97%) phải về ổn
                eng.Settings = new Monitor.AlertSettings { DurationSec = 0, RamPct = 100, CpuOn = false, DiskOn = false };
                ev = eng.Evaluate("h", "srv-test", poller.Sample(), DateTime.Now);
                Check(eng.Active("h").Count == 0, "đổi ngưỡng lên 100% → hết cảnh báo", string.Join("|", eng.Active("h")));
            }
            using (var down = new Monitor.MetricsPoller(new ConnectionInfo("127.0.0.1", 1, user, new PasswordAuthenticationMethod(user, pass))))
            {
                var eng = new Monitor.AlertEngine { Settings = new Monitor.AlertSettings { DurationSec = 0 } };
                var e1 = eng.Evaluate("d", "srv-chet", down.Sample(), DateTime.Now);
                Check(e1.Count == 0, "server chết: lần lỗi đầu chưa báo");
                var e2 = eng.Evaluate("d", "srv-chet", down.Sample(), DateTime.Now);
                Check(e2.Count == 1 && e2[0].Rule == Monitor.AlertRule.Offline, "server chết: lỗi lần 2 → báo mất kết nối", e2.Count > 0 ? e2[0].Message : "");
                Check(e2.Count > 0 && e2[0].Message.Length > "Mất kết nối: ".Length, "kèm lý do lỗi thật", e2.Count > 0 ? e2[0].Message : "");
            }

            Console.WriteLine("Tích hợp: danh sách tiến trình + dừng tiến trình (thật)");
            using (var admin = new SshClient(ci()))
            {
                admin.Connect();
                Func<string, int> spawn = c => int.Parse(admin.RunCommand("nohup " + c + " >/dev/null 2>&1 & echo $!").Result.Trim());
                Func<Monitor.ProcSnapshot, int, Monitor.ProcInfo> find = (s, pid) => s.Procs.FirstOrDefault(p => p.Pid == pid);
                var spawned = new System.Collections.Generic.List<int>();

                using (var pc = new Monitor.ProcessClient(ci()))
                {
                    // 1) Liệt kê: thấy đúng tiến trình vừa tạo, đủ thông tin
                    int sleepPid = spawn("sh -c 'exec sleep 777'"); spawned.Add(sleepPid);
                    int busyPid = spawn("sh -c 'while :; do :; done'"); spawned.Add(busyPid);
                    Thread.Sleep(1200);
                    var s1 = pc.Snapshot();
                    Check(s1.Ok && s1.Procs.Count > 2, "liệt kê được tiến trình", s1.Error);
                    var sl = find(s1, sleepPid);
                    Check(sl != null && sl.Name == "sleep" && sl.User == "root" && sl.Args.Contains("sleep 777"), "thấy tiến trình sleep: đúng tên/người dùng/dòng lệnh", sl == null ? "không thấy" : sl.Args);
                    Check(sl != null && System.Text.RegularExpressions.Regex.IsMatch(sl.StartTicks, "^[0-9]+$") && sl.RssKb > 0 && sl.MemPct > 0, "có mã nhận dạng, RSS và RAM%");
                    var bz = find(s1, busyPid);
                    Check(bz != null && bz.Cpu > 50 && bz.State == 'R', "vòng lặp đốt CPU: CPU > 50% và trạng thái R", bz == null ? "không thấy" : bz.Cpu + "% " + bz.State);
                    Check(sl != null && sl.Cpu < 5, "tiến trình ngủ: CPU ~0%", sl == null ? "" : sl.Cpu.ToString());
                    Check(s1.MemTotalKb > 0, "đọc được tổng RAM");

                    // 2) SIGTERM: dừng đúng tiến trình
                    var r = pc.Kill(sleepPid, sl.StartTicks, Monitor.ProcessKiller.Term);
                    Check(r.Outcome == Monitor.KillOutcome.Ok, "SIGTERM tiến trình sleep → thành công", r.Message);
                    Thread.Sleep(800);
                    Check(find(pc.Snapshot(), sleepPid) == null, "tiến trình đã biến mất khỏi danh sách");

                    // 3) Dừng lại lần nữa → báo đã mất, không lỗi lạ
                    r = pc.Kill(sleepPid, sl.StartTicks, Monitor.ProcessKiller.Term);
                    Check(r.Outcome == Monitor.KillOutcome.Gone, "dừng tiến trình đã chết → 'Gone'", r.Outcome + ": " + r.Message);

                    // 4) CHỐNG NHẦM PID: mã nhận dạng không khớp → từ chối, tiến trình KHÔNG bị giết
                    int victim = spawn("sh -c 'exec sleep 778'"); spawned.Add(victim);
                    Thread.Sleep(500);
                    var vs = find(pc.Snapshot(), victim);
                    r = pc.Kill(victim, "1", Monitor.ProcessKiller.Kill);
                    Check(r.Outcome == Monitor.KillOutcome.Changed, "mã nhận dạng sai (PID bị tái sử dụng) → 'Changed', không giết", r.Outcome + ": " + r.Message);
                    Check(find(pc.Snapshot(), victim) != null, "tiến trình vẫn sống sau lần kill bị từ chối");
                    r = pc.Kill(victim, vs.StartTicks, Monitor.ProcessKiller.Kill);
                    Check(r.Outcome == Monitor.KillOutcome.Ok, "mã nhận dạng đúng → giết được", r.Message);

                    // 5) Tiến trình phớt lờ SIGTERM: SIGTERM không đủ, SIGKILL mới được
                    int stubborn = spawn("sh -c 'trap \"\" TERM; while :; do sleep 1; done'"); spawned.Add(stubborn);
                    Thread.Sleep(700);
                    var st = find(pc.Snapshot(), stubborn);
                    r = pc.Kill(stubborn, st.StartTicks, Monitor.ProcessKiller.Term);
                    Check(r.Outcome == Monitor.KillOutcome.Ok, "gửi SIGTERM tới tiến trình cứng đầu → gửi được", r.Message);
                    Thread.Sleep(1500);
                    Check(find(pc.Snapshot(), stubborn) != null, "…nhưng nó phớt lờ, vẫn sống (đúng như UI sẽ báo 'chưa thoát')");
                    r = pc.Kill(stubborn, st.StartTicks, Monitor.ProcessKiller.Kill);
                    Thread.Sleep(800);
                    Check(r.Outcome == Monitor.KillOutcome.Ok && find(pc.Snapshot(), stubborn) == null, "SIGKILL → chết hẳn", r.Message);

                    // 6) PID 1 bị từ chối ngay từ phía client
                    r = pc.Kill(1, "1", Monitor.ProcessKiller.Kill);
                    Check(r.Outcome == Monitor.KillOutcome.Failed && r.Message.Contains("PID 1"), "từ chối dừng PID 1", r.Message);
                    Check(find(pc.Snapshot(), 1) != null, "PID 1 vẫn còn nguyên");
                }

                // 7) Người dùng thường không được dừng tiến trình của root
                var mk = admin.RunCommand("(id bob >/dev/null 2>&1 || adduser -D -s /bin/sh bob) && echo 'bob:BobTest456' | chpasswd"); // chạy lại được dù user đã tồn tại
                Check(mk.ExitStatus == 0, "tạo user thường 'bob' để thử quyền", mk.Error);
                int rootProc = spawn("sh -c 'exec sleep 779'"); spawned.Add(rootProc);
                Thread.Sleep(500);
                using (var bobc = new Monitor.ProcessClient(new ConnectionInfo(host, port, "bob", new PasswordAuthenticationMethod("bob", "BobTest456"))))
                {
                    var sb = bobc.Snapshot();
                    var target = find(sb, rootProc);
                    Check(sb.Ok && target != null, "bob xem được tiến trình của root", sb.Error);
                    var rb = bobc.Kill(rootProc, target.StartTicks, Monitor.ProcessKiller.Term);
                    Check(rb.Outcome == Monitor.KillOutcome.Denied, "bob dừng tiến trình của root → 'Denied' + hướng dẫn", rb.Outcome + ": " + rb.Message);
                    Check(find(bobc.Snapshot(), rootProc) != null, "tiến trình của root không bị ảnh hưởng");
                }

                foreach (var pid in spawned) admin.RunCommand("kill -9 " + pid + " 2>/dev/null");
            }

            Console.WriteLine("Tích hợp: SCP an toàn (SSH.NET ≥ 2026 + ShellQuote) trên sshd thật");
            using (var adm = new SshClient(ci()))
            {
                adm.Connect();
                Func<string, string> sh = c => { var r = adm.RunCommand(c); return (r.Result + r.Error).Trim(); };
                sh("rm -rf \"$HOME/PWNED\" " + root + "/evil* " + root + "/scp_*");

                // 1) Khứ hồi nhị phân 300KB
                var blob = Enumerable.Range(0, 300 * 1024).Select(k => (byte)(k * 13)).ToArray();
                using (var scp = TreSSH.Scp.SafeScp.Create(ci()))
                {
                    scp.Connect();
                    scp.Upload(new MemoryStream(blob), root + "/scp_up.bin");
                    var got = new MemoryStream(); scp.Download(root + "/scp_up.bin", got);
                    Check(got.ToArray().SequenceEqual(blob), "SCP upload rồi download 300KB khớp từng byte");
                }

                // 2) Tải đệ quy một thư mục bình thường
                sh("mkdir -p " + root + "/scp_t/sub && echo A > " + root + "/scp_t/a.txt && echo B > " + root + "/scp_t/sub/b.txt");
                var dlDir = Path.Combine(Path.GetTempPath(), "tre-scp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                Directory.CreateDirectory(dlDir);
                using (var scp = TreSSH.Scp.SafeScp.Create(ci()))
                {
                    scp.Connect();
                    scp.Download(root + "/scp_t", new DirectoryInfo(dlDir));
                    Check(File.Exists(Path.Combine(dlDir, "a.txt")) && File.ReadAllText(Path.Combine(dlDir, "sub", "b.txt")).Trim() == "B", "SCP tải đệ quy thư mục lồng nhau");
                }
                try { Directory.Delete(dlDir, true); } catch { }

                // 3) CHÈN LỆNH qua tên file: tên chứa $(...) — shell phía server diễn giải bên trong nháy kép.
                sh("f='" + root + "/evil$(touch PWNED).txt'; echo hi > \"$f\"");
                Check(sh("ls " + root + " | grep -c evil") == "1", "tạo được file có tên độc hại (nháy đơn → chưa chạy lệnh)");
                Check(sh("test -e \"$HOME/PWNED\" && echo YES || echo NO") == "NO", "tạo file KHÔNG làm lệnh chạy");
                using (var scp = TreSSH.Scp.SafeScp.Create(ci()))
                {
                    scp.Connect();
                    var ms = new MemoryStream(); scp.Download(root + "/evil$(touch PWNED).txt", ms);
                    Check(System.Text.Encoding.UTF8.GetString(ms.ToArray()).Trim() == "hi", "SafeScp tải ĐÚNG file tên có $(...) (đường dẫn được quote nguyên văn)");
                }
                Check(sh("test -e \"$HOME/PWNED\" && echo YES || echo NO") == "NO", "SafeScp: lệnh nhúng trong tên file KHÔNG chạy trên server");

                // Thông tin (không tính đạt/hỏng): constructor mặc định cũ của chính SSH.NET có còn chèn lệnh được không?
                sh("rm -f \"$HOME/PWNED\"");
#pragma warning disable CS0618
                try { using (var bad = new ScpClient(ci())) { bad.Connect(); bad.Download(root + "/evil$(touch PWNED).txt", new MemoryStream()); } } catch { }
#pragma warning restore CS0618
                Console.WriteLine("       (thông tin) constructor mặc định cũ của SSH.NET " +
                    (sh("test -e \"$HOME/PWNED\" && echo YES || echo NO") == "YES" ? "VẪN bị chèn lệnh — đây là lý do bắt buộc dùng SafeScp.Create()" : "không bị chèn lệnh trên máy này"));
                sh("rm -rf \"$HOME/PWNED\" " + root + "/evil*");

                // 4) SERVER ĐỘC HẠI: trả tên chứa ../ khi tải đệ quy (path traversal, GHSA-q939-rpr3-3284). Dựng bằng một "scp" giả
                //    nói đúng giao thức SCP rồi thay tạm /usr/bin/scp; luôn khôi phục bản thật ở finally.
                var evilBase = Path.Combine(Path.GetTempPath(), "tre-scp-evil-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                var evilDl = Directory.CreateDirectory(Path.Combine(evilBase, "dl"));
                bool threw = false;
                try
                {
                    sh("[ -e /usr/bin/scp.real ] || cp /usr/bin/scp /usr/bin/scp.real");
                    sh("cat > /usr/bin/scp <<'EOS'\n#!/bin/sh\nrd() { dd bs=1 count=1 2>/dev/null >/dev/null; }\nrd\nprintf 'D0755 0 top\\n'; rd\nprintf 'C0644 5 ../ESCAPED_FILE.txt\\n'; rd\nprintf 'hello'; printf '\\000'; rd\nprintf 'D0755 0 ../EVIL_DIR\\n'; rd\nprintf 'C0644 5 pwn.txt\\n'; rd\nprintf 'hello'; printf '\\000'; rd\nprintf 'E\\n'; rd\nprintf 'E\\n'; rd\nEOS\nchmod +x /usr/bin/scp");
                    using (var scp = TreSSH.Scp.SafeScp.Create(ci()))
                    {
                        scp.Connect();
                        try { scp.Download(root + "/bat-ky", evilDl); } catch (ScpException) { threw = true; }
                    }
                }
                finally { sh("[ -e /usr/bin/scp.real ] && mv -f /usr/bin/scp.real /usr/bin/scp"); }
                Check(threw, "server độc hại trả tên '../' → client ném ScpException");
                Check(!File.Exists(Path.Combine(evilBase, "ESCAPED_FILE.txt")) && !Directory.Exists(Path.Combine(evilBase, "EVIL_DIR")),
                      "không có file/thư mục nào bị ghi ra NGOÀI thư mục đích");
                try { Directory.Delete(evilBase, true); } catch { }
                Check(sh("head -c 4 /usr/bin/scp | od -c | head -1").Contains("E   L   F"), "đã khôi phục scp thật của server sau bài thử");
                sh("rm -rf " + root + "/scp_*");
            }

            RunLog(ci, host, port, user, pass);

            Console.WriteLine(_fail == 0 ? "\nTÍCH HỢP: TẤT CẢ ĐẠT" : "\nTÍCH HỢP: " + _fail + " HỎNG");
            return _fail == 0 ? 0 : 1;
        }
    }
}
