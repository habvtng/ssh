// Lõi quản lý Docker qua SSH: phân tích đầu ra `docker ... --format '{{json .}}'`, dựng lệnh an toàn, phân loại lỗi.
// THUẦN logic (không WinForms/SSH) → test headless được.
//
// AN TOÀN (đây là công cụ phá hoại được trên server thật):
//  - Mọi định danh (ID container/image, tên volume, tham chiếu image) đều được KIỂM TRA bằng regex chặt trước khi vào lệnh shell;
//    sai định dạng → ném ArgumentException, tuyệt đối không "thử quote cho qua". Tham chiếu có ký tự lạ ($(), `, ;, khoảng trắng…) bị từ chối.
//  - Không có prune/xóa hàng loạt: chỉ tác động lên đúng những mục người dùng chọn.
//  - Không tự dùng sudo: chỉ khi người dùng bật tùy chọn, và dùng `sudo -n` (không hỏi mật khẩu → lỗi rõ ràng thay vì treo).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using TreSSH.Logs;

namespace TreSSH.Docker
{
    public class DockerContainer
    {
        public string Id = "";            // đầy đủ (64 hex) — dùng cho lệnh
        public string Name = "";
        public string Image = "";
        public string State = "";         // running · exited · paused · created · restarting · dead
        public string Status = "";        // "Up 2 hours (healthy)"
        public string Ports = "";
        public string Created = "";
        public string Project = "";       // docker compose project (từ nhãn com.docker.compose.project)
        // Thống kê tức thời (chỉ có khi đang chạy và đã bật lấy stats)
        public bool HasStats;
        public double Cpu;                // %
        public string MemUsage = "";      // "12.3MiB / 7.7GiB"
        public double MemPct;

        public string ShortId { get { return Id.Length > 12 ? Id.Substring(0, 12) : Id; } }
        public bool IsRunning { get { return State == "running"; } }
        public bool IsPaused { get { return State == "paused"; } }
        public bool Unhealthy { get { return Status.IndexOf("(unhealthy)", StringComparison.OrdinalIgnoreCase) >= 0; } }
    }

    public class DockerImage
    {
        public string Id = "";            // "sha256:…" hoặc hex
        public string Repository = "";
        public string Tag = "";
        public string Size = "";
        public string Created = "";
        public bool Dangling { get { return Repository == "<none>" || Tag == "<none>"; } }
        public string Ref { get { return Dangling ? Id : Repository + ":" + Tag; } }       // thứ dùng để `docker rmi`
        public string ShortId { get { var i = Id.StartsWith("sha256:") ? Id.Substring(7) : Id; return i.Length > 12 ? i.Substring(0, 12) : i; } }
    }

    public class DockerVolume
    {
        public string Name = "", Driver = "", Scope = "", Mountpoint = "";
    }

    public class DockerNetwork
    {
        public string Id = "", Name = "", Driver = "", Scope = "";
        public string ShortId { get { return Id.Length > 12 ? Id.Substring(0, 12) : Id; } }
        public bool IsBuiltin { get { return Name == "bridge" || Name == "host" || Name == "none"; } }
    }

    public class DockerSnapshot
    {
        public List<DockerContainer> Containers = new List<DockerContainer>();
        public List<DockerImage> Images = new List<DockerImage>();
        public List<DockerVolume> Volumes = new List<DockerVolume>();
        public List<DockerNetwork> Networks = new List<DockerNetwork>();
        public string ServerVersion = "";
        public string Error;
        public DockerErrorKind ErrorKind = DockerErrorKind.None;
        public bool Unreachable;           // lỗi KẾT NỐI SSH (khác với lỗi của Docker)
        public DateTime At = DateTime.Now;
        public bool Ok { get { return Error == null; } }
    }

    public enum DockerErrorKind { None, NotInstalled, NoPermission, DaemonDown, SudoPassword, NotFound, InUse, Conflict, Other }

    public static class DockerParser
    {
        /// Script chạy trên server (nối bằng "\n" tường minh — CRLF khi checkout trên Windows sẽ làm hỏng script).
        /// Không chứa dữ liệu do người dùng nhập → không có chuyện chèn lệnh; tham số duy nhất là có dùng sudo hay không.
        public static string Script(bool sudo, bool stats)
        {
            string d = Prefix(sudo);
            var lines = new List<string> {
                // Kiểm tra daemon trước: lỗi (chưa cài / thiếu quyền / daemon tắt) báo một lần ở đầu thay vì lẫn trong từng danh sách.
                "v=$(" + d + " info --format '{{.ServerVersion}}' 2>&1); rc=$?",
                "if [ $rc -ne 0 ]; then echo '@@ERR'; printf '%s\\n' \"$v\"; exit 0; fi",
                "echo '@@VER'; printf '%s\\n' \"$v\"",
                "echo '@@C'; " + d + " ps -a --no-trunc --format '{{json .}}' 2>&1",
                "echo '@@I'; " + d + " images --no-trunc --format '{{json .}}' 2>&1",
                "echo '@@V'; " + d + " volume ls --format '{{json .}}' 2>&1",
                "echo '@@N'; " + d + " network ls --no-trunc --format '{{json .}}' 2>&1",
            };
            // stats chậm (đợi 2 mẫu, ~1-2s) nên là tùy chọn
            if (stats) lines.Add("echo '@@S'; " + d + " stats --no-stream --no-trunc --format '{{json .}}' 2>&1");
            lines.Add("");
            return string.Join("\n", lines);
        }

        public static string Command(bool sudo, bool stats)
        {
            return "echo " + Convert.ToBase64String(Encoding.UTF8.GetBytes(Script(sudo, stats))) + " | base64 -d | sh";
        }

        public static string Prefix(bool sudo) { return sudo ? "sudo -n docker" : "docker"; }

        static string S(JObject o, string key)
        {
            JToken t;
            return o.TryGetValue(key, StringComparison.OrdinalIgnoreCase, out t) && t.Type != JTokenType.Null ? t.ToString() : "";
        }

        static double Pct(string s)
        {
            double v;
            return double.TryParse((s ?? "").Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        static readonly Regex ProjectLabel = new Regex(@"(?:^|,)com\.docker\.compose\.project=([^,]*)", RegexOptions.Compiled);

        /// Trạng thái chuẩn hóa: ưu tiên trường State; nếu docker cũ không có thì suy ra từ Status ("Up 3 hours", "Exited (0) …").
        public static string NormalizeState(string state, string status)
        {
            if (!string.IsNullOrEmpty(state)) return state.ToLowerInvariant();
            var s = (status ?? "").Trim();
            if (s.StartsWith("Up", StringComparison.OrdinalIgnoreCase)) return s.IndexOf("(Paused)", StringComparison.OrdinalIgnoreCase) >= 0 ? "paused" : "running";
            if (s.StartsWith("Exited", StringComparison.OrdinalIgnoreCase)) return "exited";
            if (s.StartsWith("Created", StringComparison.OrdinalIgnoreCase)) return "created";
            if (s.StartsWith("Restarting", StringComparison.OrdinalIgnoreCase)) return "restarting";
            if (s.StartsWith("Dead", StringComparison.OrdinalIgnoreCase)) return "dead";
            return "unknown";
        }

        /// Gọn hóa cột Ports: bỏ phần trùng IPv4/IPv6 ("0.0.0.0:80->80/tcp, :::80->80/tcp" → "80→80/tcp").
        public static string ShortPorts(string ports)
        {
            if (string.IsNullOrWhiteSpace(ports)) return "";
            var seen = new List<string>();
            foreach (var raw in ports.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries))
            {
                var p = raw.Trim();
                if (p.StartsWith("0.0.0.0:")) p = p.Substring(8);
                else if (p.StartsWith("[::]:")) p = p.Substring(5);
                else if (p.StartsWith(":::")) p = p.Substring(3);
                p = p.Replace("->", "→");
                if (!seen.Contains(p)) seen.Add(p);
            }
            return string.Join(", ", seen);
        }

        static IEnumerable<JObject> Objects(IEnumerable<string> lines)
        {
            foreach (var raw in lines)
            {
                var l = raw.Trim();
                if (l.Length == 0 || l[0] != '{') continue;      // bỏ dòng cảnh báo/lỗi lẫn trong đầu ra
                JObject o = null;
                try { o = JObject.Parse(l); } catch { /* dòng hỏng: bỏ qua, không làm mất cả danh sách */ }
                if (o != null) yield return o;
            }
        }

        public static DockerSnapshot Parse(string output)
        {
            var snap = new DockerSnapshot();
            var sections = new Dictionary<string, List<string>>();
            List<string> cur = null;
            foreach (var raw in (output ?? "").Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                if (line.StartsWith("@@") && line.Length <= 6) { cur = new List<string>(); sections[line.Substring(2)] = cur; continue; }
                if (cur != null) cur.Add(line);
            }

            List<string> err;
            if (sections.TryGetValue("ERR", out err))
            {
                snap.Error = string.Join(" ", err).Trim();
                if (snap.Error.Length == 0) snap.Error = "Docker trả lỗi không rõ";
                snap.ErrorKind = DockerResult.Classify(1, snap.Error).Kind;
                return snap;
            }
            List<string> ver;
            if (!sections.TryGetValue("VER", out ver)) { snap.Error = "Server không trả dữ liệu Docker (thiếu docker?)"; snap.ErrorKind = DockerErrorKind.NotInstalled; return snap; }
            snap.ServerVersion = string.Join("", ver).Trim();

            List<string> list;
            if (sections.TryGetValue("C", out list))
                foreach (var o in Objects(list))
                {
                    var state = NormalizeState(S(o, "State"), S(o, "Status"));
                    var m = ProjectLabel.Match(S(o, "Labels"));
                    snap.Containers.Add(new DockerContainer
                    {
                        Id = S(o, "ID"), Name = S(o, "Names").Split(',')[0], Image = S(o, "Image"), State = state, Status = S(o, "Status"),
                        Ports = ShortPorts(S(o, "Ports")), Created = Trim19(S(o, "CreatedAt")), Project = m.Success ? m.Groups[1].Value : ""
                    });
                }
            if (sections.TryGetValue("I", out list))
                foreach (var o in Objects(list))
                    snap.Images.Add(new DockerImage { Id = S(o, "ID"), Repository = S(o, "Repository"), Tag = S(o, "Tag"), Size = S(o, "Size"), Created = S(o, "CreatedSince") });
            if (sections.TryGetValue("V", out list))
                foreach (var o in Objects(list))
                    snap.Volumes.Add(new DockerVolume { Name = S(o, "Name"), Driver = S(o, "Driver"), Scope = S(o, "Scope"), Mountpoint = S(o, "Mountpoint") });
            if (sections.TryGetValue("N", out list))
                foreach (var o in Objects(list))
                    snap.Networks.Add(new DockerNetwork { Id = S(o, "ID"), Name = S(o, "Name"), Driver = S(o, "Driver"), Scope = S(o, "Scope") });

            if (sections.TryGetValue("S", out list))
                foreach (var o in Objects(list))
                {
                    var id = S(o, "ID"); if (id.Length == 0) id = S(o, "Container");
                    var name = S(o, "Name");
                    var c = snap.Containers.FirstOrDefault(x => (id.Length > 0 && (x.Id == id || x.Id.StartsWith(id) || id.StartsWith(x.ShortId))) || (name.Length > 0 && x.Name == name));
                    if (c == null) continue;
                    c.HasStats = true; c.Cpu = Pct(S(o, "CPUPerc")); c.MemUsage = S(o, "MemUsage"); c.MemPct = Pct(S(o, "MemPerc"));
                }
            return snap;
        }

        static string Trim19(string s) { return s != null && s.Length > 19 ? s.Substring(0, 19) : (s ?? ""); }
    }

    // ================= Kết quả + phân loại lỗi =================

    public class DockerResult
    {
        public bool Ok;
        public string Output = "";
        public DockerErrorKind Kind = DockerErrorKind.None;
        public string Message = "";

        /// Hiểu lỗi docker để nói với người dùng điều có thể LÀM ĐƯỢC (thêm vào nhóm docker, bật sudo…), thay vì ném nguyên văn.
        public static DockerResult Classify(int exitStatus, string output)
        {
            output = (output ?? "").Trim();
            var r = new DockerResult { Output = output, Ok = exitStatus == 0 };
            if (r.Ok) return r;
            var l = output.ToLowerInvariant();
            if (l.Contains("a password is required") || l.Contains("no tty present") || l.Contains("sudo: not found") || l.Contains("sudo: command not found"))
            { r.Kind = DockerErrorKind.SudoPassword; r.Message = "sudo cần mật khẩu hoặc chưa cài. Hãy đăng nhập bằng root / user trong nhóm docker, hoặc cấu hình sudo không mật khẩu cho docker (NOPASSWD)."; }
            else if (l.Contains("permission denied") && (l.Contains("docker.sock") || l.Contains("docker daemon") || l.Contains("docker api")))
            { r.Kind = DockerErrorKind.NoPermission; r.Message = "Không đủ quyền dùng Docker: tài khoản chưa thuộc nhóm 'docker'. Đăng nhập bằng root, thêm user vào nhóm docker (sudo usermod -aG docker <user>), hoặc bật 'sudo' ở thanh công cụ."; }
            // Docker <= 27: "Cannot connect to the Docker daemon at … Is the docker daemon running?"
            // Docker >= 28: "failed to connect to the docker API at unix:///…; check if the path is correct and if the daemon is running"
            else if (l.Contains("cannot connect to the docker daemon") || l.Contains("is the docker daemon running") || l.Contains("error during connect")
                     || l.Contains("failed to connect to the docker api") || l.Contains("if the daemon is running"))
            { r.Kind = DockerErrorKind.DaemonDown; r.Message = "Docker daemon không chạy hoặc không kết nối được (thử: sudo systemctl start docker)."; }
            else if (l.Contains("command not found") || l.Contains("docker: not found") || l.Contains("is not recognized"))
            { r.Kind = DockerErrorKind.NotInstalled; r.Message = "Server chưa cài Docker (không tìm thấy lệnh docker)."; }
            else if (l.Contains("no such container") || l.Contains("no such image") || l.Contains("no such volume") || l.Contains("no such object") || l.Contains("not found: manifest"))
            { r.Kind = DockerErrorKind.NotFound; r.Message = "Không còn tồn tại (có thể vừa bị xóa) — hãy làm mới danh sách."; }
            else if (l.Contains("is using its referenced image") || l.Contains("being used by") || l.Contains("is in use") || l.Contains("in use"))
            { r.Kind = DockerErrorKind.InUse; r.Message = "Đang được sử dụng bởi container khác nên không xóa được. Xóa/dừng container đó trước."; }
            else if (l.Contains("conflict"))
            { r.Kind = DockerErrorKind.Conflict; r.Message = "Xung đột trạng thái: " + FirstLine(output); }
            else { r.Kind = DockerErrorKind.Other; r.Message = output.Length > 0 ? FirstLine(output) : "docker thất bại (mã " + exitStatus + ")"; }
            return r;
        }

        static string FirstLine(string s)
        {
            foreach (var l in s.Split('\n')) { var t = l.Trim(); if (t.Length > 0) return t.Length > 300 ? t.Substring(0, 299) + "…" : t; }
            return s;
        }
    }

    // ================= Dựng lệnh =================

    public static class DockerCmd
    {
        // LƯU Ý: dùng \z (hết chuỗi THẬT SỰ), KHÔNG dùng $ — trong .NET `$` còn khớp trước một ký tự xuống dòng cuối, nên "abc\n" lọt qua bộ kiểm tra.
        // Với định danh nhúng vào lệnh shell thì xuống dòng là dấu phân tách lệnh: tuyệt đối không được lọt.
        static readonly Regex ContainerId = new Regex(@"^[0-9a-f]{12,64}\z", RegexOptions.Compiled);
        static readonly Regex ImageId = new Regex(@"^(sha256:)?[0-9a-f]{12,64}\z", RegexOptions.Compiled);
        // Tham chiếu image: [registry[:port]/]repo[/sub][:tag][@sha256:…] — chỉ ký tự an toàn, KHÔNG có khoảng trắng/$/`/;/&/|/'/"…
        static readonly Regex ImageRef = new Regex(
            @"^([a-zA-Z0-9][a-zA-Z0-9.-]*(:[0-9]{1,5})?/)?[a-zA-Z0-9][a-zA-Z0-9._/-]*(:[a-zA-Z0-9_][a-zA-Z0-9_.-]{0,127})?(@sha256:[0-9a-f]{64})?\z", RegexOptions.Compiled);
        static readonly Regex VolumeName = new Regex(@"^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,254}\z", RegexOptions.Compiled);

        public static bool IsContainerId(string s) { return s != null && ContainerId.IsMatch(s); }
        public static bool IsImageId(string s) { return s != null && ImageId.IsMatch(s); }
        public static bool IsImageRef(string s) { return s != null && s.Length <= 300 && ImageRef.IsMatch(s); }
        public static bool IsVolumeName(string s) { return s != null && VolumeName.IsMatch(s); }

        static string Ids(IEnumerable<string> ids)
        {
            var l = ids == null ? new List<string>() : ids.ToList();
            if (l.Count == 0) throw new ArgumentException("Chưa chọn container nào.");
            foreach (var id in l) if (!IsContainerId(id)) throw new ArgumentException("ID container không hợp lệ: " + (id ?? "(null)"));
            return string.Join(" ", l);
        }

        static void Timeout(int t) { if (t < 0 || t > 3600) throw new ArgumentException("Thời gian chờ phải từ 0 đến 3600 giây."); }

        public static string Start(IEnumerable<string> ids, bool sudo) { return DockerParser.Prefix(sudo) + " start " + Ids(ids) + " 2>&1"; }
        public static string Stop(IEnumerable<string> ids, int timeoutSec, bool sudo) { Timeout(timeoutSec); return DockerParser.Prefix(sudo) + " stop -t " + timeoutSec + " " + Ids(ids) + " 2>&1"; }
        public static string Restart(IEnumerable<string> ids, int timeoutSec, bool sudo) { Timeout(timeoutSec); return DockerParser.Prefix(sudo) + " restart -t " + timeoutSec + " " + Ids(ids) + " 2>&1"; }
        public static string Pause(IEnumerable<string> ids, bool sudo) { return DockerParser.Prefix(sudo) + " pause " + Ids(ids) + " 2>&1"; }
        public static string Unpause(IEnumerable<string> ids, bool sudo) { return DockerParser.Prefix(sudo) + " unpause " + Ids(ids) + " 2>&1"; }

        /// force = -f (xóa được cả container đang chạy); removeAnonVolumes = -v (xóa cả volume ẩn danh gắn với container — mất dữ liệu).
        public static string Remove(IEnumerable<string> ids, bool force, bool removeAnonVolumes, bool sudo)
        {
            return DockerParser.Prefix(sudo) + " rm" + (force ? " -f" : "") + (removeAnonVolumes ? " -v" : "") + " " + Ids(ids) + " 2>&1";
        }

        public static string Inspect(string id, bool sudo)
        {
            if (!IsContainerId(id) && !IsImageId(id)) throw new ArgumentException("ID không hợp lệ: " + id);
            return DockerParser.Prefix(sudo) + " inspect " + id + " 2>&1";
        }

        /// Xóa image theo tham chiếu (repo:tag → chỉ gỡ TAG đó) hoặc ID (image không tên).
        public static string RemoveImages(IEnumerable<string> refs, bool force, bool sudo)
        {
            var l = refs == null ? new List<string>() : refs.ToList();
            if (l.Count == 0) throw new ArgumentException("Chưa chọn image nào.");
            foreach (var r in l) if (!IsImageRef(r) && !IsImageId(r)) throw new ArgumentException("Tham chiếu image không hợp lệ: " + (r ?? "(null)"));
            return DockerParser.Prefix(sudo) + " rmi" + (force ? " -f" : "") + " " + string.Join(" ", l.Select(LogCommand.Quote)) + " 2>&1";
        }

        public static string Pull(string imageRef, bool sudo)
        {
            if (!IsImageRef(imageRef)) throw new ArgumentException("Tham chiếu image không hợp lệ (chỉ chữ, số, . _ - / : @): " + imageRef);
            return DockerParser.Prefix(sudo) + " pull " + LogCommand.Quote(imageRef) + " 2>&1";
        }

        public static string RemoveVolumes(IEnumerable<string> names, bool sudo)
        {
            var l = names == null ? new List<string>() : names.ToList();
            if (l.Count == 0) throw new ArgumentException("Chưa chọn volume nào.");
            foreach (var n in l) if (!IsVolumeName(n)) throw new ArgumentException("Tên volume không hợp lệ: " + (n ?? "(null)"));
            return DockerParser.Prefix(sudo) + " volume rm " + string.Join(" ", l.Select(LogCommand.Quote)) + " 2>&1";
        }

        /// Lệnh theo dõi log container — bọc để KHÔNG để lại tiến trình `docker logs -f` mồ côi khi đóng kênh (xem LogCommand.WrapFollow).
        public static string LogsFollow(string id, int tailLines, bool sudo)
        {
            if (!IsContainerId(id)) throw new ArgumentException("ID container không hợp lệ: " + id);
            if (tailLines < 0 || tailLines > LogCommand.MaxInitial) throw new ArgumentException("Số dòng phải từ 0 đến " + LogCommand.MaxInitial + ".");
            return LogCommand.WrapFollow(DockerParser.Prefix(sudo) + " logs --tail " + tailLines + " -f " + id + " 2>&1");
        }

        /// Chữ gõ vào terminal để vào shell trong container (ưu tiên bash, không có thì sh).
        public static string ExecShellInput(string id, bool sudo)
        {
            if (!IsContainerId(id)) throw new ArgumentException("ID container không hợp lệ: " + id);
            return DockerParser.Prefix(sudo) + " exec -it " + id + " sh -c 'command -v bash >/dev/null 2>&1 && exec bash || exec sh'";
        }
    }

    // ================= Trạng thái nút theo lựa chọn =================

    public class DockerActionState
    {
        public bool Start, Stop, Restart, Pause, Unpause, Remove;
        public bool Single, Log, Shell, Inspect;      // chỉ có nghĩa khi chọn đúng MỘT container
    }

    public static class DockerActions
    {
        /// Nút nào dùng được với các container đang chọn. Chọn nhiều thì Chạy/Dừng/… áp dụng cho cả nhóm; Log/Shell/Chi tiết cần đúng một container.
        public static DockerActionState For(IList<DockerContainer> sel)
        {
            var st = new DockerActionState();
            if (sel == null || sel.Count == 0) return st;
            st.Start = sel.Any(c => !c.IsRunning && !c.IsPaused);
            st.Stop = sel.Any(c => c.IsRunning || c.IsPaused || c.State == "restarting");
            st.Restart = sel.Any(c => c.IsRunning || c.State == "restarting");
            st.Pause = sel.Any(c => c.IsRunning);
            st.Unpause = sel.Any(c => c.IsPaused);
            st.Remove = true;
            st.Single = sel.Count == 1;
            if (st.Single)
            {
                st.Log = true; st.Inspect = true;
                st.Shell = sel[0].IsRunning;          // không vào shell được container đã dừng/tạm dừng
            }
            return st;
        }
    }

    // ================= Câu xác nhận =================

    public static class DockerConfirm
    {
        public const int MaxListed = 8;

        /// "Dừng 3 container trên db-prod?" + danh sách tên (tối đa 8, còn lại gộp "…và N mục khác") + cảnh báo.
        /// Luôn NÊU TÊN những thứ sắp bị tác động — người dùng phải thấy rõ mình sắp làm gì với cái gì.
        public static string Text(string title, string server, IList<string> names, string warning)
        {
            var sb = new StringBuilder();
            sb.Append(title).Append(" (server: ").Append(server).Append(")\n\n");
            for (int i = 0; i < names.Count && i < MaxListed; i++) sb.Append("  • ").Append(names[i]).Append('\n');
            if (names.Count > MaxListed) sb.Append("  …và ").Append(names.Count - MaxListed).Append(" mục khác\n");
            if (!string.IsNullOrEmpty(warning)) sb.Append('\n').Append(warning);
            return sb.ToString().TrimEnd();
        }
    }
}
