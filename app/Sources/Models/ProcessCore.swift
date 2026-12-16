// Lõi danh sách tiến trình + dừng tiến trình trên server Linux (thuần logic, không UI) — port từ bản Windows (ProcessInfo.cs).
// CPU% là TỨC THỜI (chênh lệch utime+stime của /proc/PID/stat giữa 2 mẫu cách ~0,5s), khớp `top`, KHÔNG phải trung bình từ lúc khởi động như cột %CPU của `ps`.
import Foundation

struct ProcInfo: Identifiable, Hashable, Sendable {
    var pid: Int
    var user: String
    var state: String          // R S D Z T …
    var cpu: Double
    var rssKB: Double
    var memPct: Double = 0
    var elapsedSec: Double
    var startTicks: String     // /proc/PID/stat trường 22 — dùng để chống nhầm khi PID bị tái sử dụng
    var args: String
    var id: Int { pid }

    var isZombie: Bool { state == "Z" }
    /// Luồng kernel ([kthreadd], [kworker/0:1]…): không dừng được và không nên. Zombie cũng in dạng "[sh] <defunct>" nhưng là tiến trình người dùng.
    var isKernelThread: Bool { !isZombie && args.hasPrefix("[") && args.hasSuffix("]") }
    /// Tên lệnh ngắn (bỏ đường dẫn, tham số, dấu ':' cuối của "nginx: worker").
    var name: String {
        var first = args.split(separator: " ", maxSplits: 1).first.map(String.init) ?? args
        if let slash = first.lastIndex(of: "/"), !first.hasPrefix("[") { first = String(first[first.index(after: slash)...]) }
        while first.hasSuffix(":") { first.removeLast() }
        return first
    }
}

struct ProcSnapshot: Sendable {
    var procs: [ProcInfo] = []
    var memTotalKB: Double = 0
    var error: String? = nil
}

enum KillOutcome: Sendable { case ok, gone, changed, denied, failed }
struct KillResult: Sendable { var outcome: KillOutcome; var message: String }

enum ProcessCore {
    static let term = 15, kill = 9

    // Script chạy trên server (đã kiểm chứng trên busybox, procps 3.3.12 và 4.0.2). Mỗi tiến trình một dòng, cột cách nhau TAB:
    //   P  pid  user  state  cpu%  rssKB  etimeSec  startTicks  args
    static let script: String = #"""
CT=$(getconf CLK_TCK 2>/dev/null); [ -n "$CT" ] || CT=100
t1=$(cut -d' ' -f1 /proc/uptime)
s1=$(cat /proc/[0-9]*/stat 2>/dev/null)
sleep 0.5
t2=$(cut -d' ' -f1 /proc/uptime)
s2=$(cat /proc/[0-9]*/stat 2>/dev/null)
p=$(ps -ewwo pid=,user:32=,rss=,etime=,args= 2>/dev/null || ps -o pid,user,rss,etime,args 2>/dev/null)
if [ -z "$p" ]; then echo 'ERR:ps'; exit 0; fi
{
  echo "T:$CT:$t1:$t2"
  echo "MEMKB:$(awk '/^MemTotal/{print $2}' /proc/meminfo)"
  echo '@S1'; printf '%s\n' "$s1"; echo '@S2'; printf '%s\n' "$s2"; echo '@PS'; printf '%s\n' "$p"
} | awk '
/^T:/ { split($0,a,":"); ct=a[2]; dt=a[4]-a[3]; if(dt<=0)dt=0.5; next }
/^MEMKB:/ { memkb=substr($0,7)+0; print "M\t" memkb; next }
/^@S1$/ { sec="s1"; next }
/^@S2$/ { sec="s2"; next }
/^@PS$/ { sec="ps"; next }
sec=="s1" || sec=="s2" {
  n=split($0,c,")"); if(n<2) next; split(c[n],f," "); pid=$1+0; if(pid<=0) next
  if(sec=="s1") { u1[pid]=f[12]+f[13] } else { u2[pid]=f[12]+f[13]; st[pid]=f[1]; start[pid]=f[20] }
  next }
sec=="ps" {
  if($1 !~ /^[0-9]+$/) next
  pid=$1+0; if(!(pid in st)) next
  user=$2; rss=$3+0; et=$4; args=""
  for(i=5;i<=NF;i++) args=args (i>5?" ":"") $i
  d=0; r=et; if(index(r,"-")>0){ split(r,x,"-"); d=x[1]; r=x[2] }
  m=split(r,y,":"); if(m==3){h=y[1];mi=y[2];s=y[3]} else if(m==2){h=0;mi=y[1];s=y[2]} else {h=0;mi=0;s=y[1]}
  secs=d*86400+h*3600+mi*60+s
  cpu=0; if(pid in u1){ dk=u2[pid]-u1[pid]; if(dk>0) cpu=dk*100/(ct*dt) }
  gsub(/\t/," ",args); if(length(args)>300) args=substr(args,1,300)
  printf "P\t%d\t%s\t%s\t%.1f\t%d\t%.0f\t%s\t%s\n", pid, user, st[pid], cpu, rss, secs, start[pid], args
}'
"""#

    static var command: String { "echo \(Data(script.utf8).base64EncodedString()) | base64 -d | sh" }

    static func parse(_ output: String) -> ProcSnapshot {
        var snap = ProcSnapshot()
        for raw in output.split(separator: "\n", omittingEmptySubsequences: true) {
            let line = raw.hasSuffix("\r") ? String(raw.dropLast()) : String(raw)
            if line.hasPrefix("ERR:ps") { snap.error = "Server không có lệnh ps (Debian/Ubuntu: cài gói procps)"; return snap }
            if line.hasPrefix("M\t") { snap.memTotalKB = Double(line.dropFirst(2)) ?? 0; continue }
            guard line.hasPrefix("P\t") else { continue }
            // Giới hạn 9 phần: dòng lệnh là phần cuối, có thể chứa mọi ký tự.
            let f = line.split(separator: "\t", maxSplits: 8, omittingEmptySubsequences: false).map(String.init)
            guard f.count >= 9, let pid = Int(f[1]), pid > 0 else { continue }
            snap.procs.append(ProcInfo(pid: pid, user: f[2], state: String(f[3].prefix(1)),
                                       cpu: max(0, Double(f[4]) ?? 0), rssKB: max(0, Double(f[5]) ?? 0),
                                       elapsedSec: max(0, Double(f[6]) ?? 0), startTicks: f[7], args: f[8]))
        }
        if snap.memTotalKB > 0 {
            for i in snap.procs.indices { snap.procs[i].memPct = min(100, snap.procs[i].rssKB * 100 / snap.memTotalKB) }
        }
        if snap.procs.isEmpty && snap.error == nil { snap.error = "Server không trả danh sách tiến trình (không phải Linux?)" }
        return snap
    }

    /// Chỉ cho phép dừng tiến trình người dùng bình thường. Trả lý do từ chối, nil = được phép.
    static func refusal(_ p: ProcInfo) -> String? {
        if p.pid <= 1 { return "Không được dừng PID \(p.pid) (init/hệ thống)." }
        if p.isKernelThread { return "Đây là luồng kernel — không dừng được." }
        if p.isZombie { return "Tiến trình zombie đã chết, chỉ chờ tiến trình cha dọn — kill không có tác dụng." }
        return nil
    }

    private static let digits = try! NSRegularExpression(pattern: "^[0-9]{1,20}$")

    /// Dựng lệnh dừng. TỪ CHỐI đầu vào nguy hiểm: PID ≤ 1, tín hiệu lạ, startTicks không phải toàn chữ số
    /// (giá trị này nhúng thẳng vào lệnh shell nên PHẢI là chữ số — chống chèn lệnh).
    static func killCommand(pid: Int, startTicks: String, signal: Int) throws -> String {
        guard pid > 1 else { throw ProcError.refused("Không được dừng PID \(pid) (init/hệ thống).") }
        guard signal == term || signal == kill else { throw ProcError.refused("Chỉ hỗ trợ SIGTERM (15) và SIGKILL (9).") }
        // NSRegularExpression `$` khớp trước ký tự xuống dòng cuối → kiểm thêm bằng so sánh toàn chuỗi chữ số.
        let ok = !startTicks.isEmpty && startTicks.utf8.count <= 20 && startTicks.utf8.allSatisfy { $0 >= 48 && $0 <= 57 }
        guard ok else { throw ProcError.refused("Thiếu mã nhận dạng tiến trình (startTicks).") }
        // Chống nhầm khi PID bị tái sử dụng: so thời điểm khởi động ngay trên server TRƯỚC khi kill.
        let s = [
            "st=$(cat /proc/\(pid)/stat 2>/dev/null | awk '{n=split($0,c,\")\"); split(c[n],f,\" \"); print f[20]}')",
            "[ -n \"$st\" ] || { echo '@@GONE'; exit 0; }",
            "[ \"$st\" = \"\(startTicks)\" ] || { echo '@@CHANGED'; exit 0; }",
            "if kill -\(signal) \(pid) 2>/tmp/.tressh-kill.$$; then echo '@@OK'; else echo '@@ERR'; cat /tmp/.tressh-kill.$$; fi",
            "rm -f /tmp/.tressh-kill.$$",
            ""
        ].joined(separator: "\n")
        return "echo \(Data(s.utf8).base64EncodedString()) | base64 -d | sh"
    }

    static func classifyKill(_ output: String) -> KillResult {
        let o = output.trimmingCharacters(in: .whitespacesAndNewlines)
        if o.contains("@@OK") { return KillResult(outcome: .ok, message: "Đã gửi tín hiệu.") }
        if o.contains("@@GONE") { return KillResult(outcome: .gone, message: "Tiến trình đã kết thúc trước khi dừng.") }
        if o.contains("@@CHANGED") { return KillResult(outcome: .changed, message: "PID này đã được giao cho tiến trình khác — hãy làm mới danh sách rồi chọn lại.") }
        let low = o.lowercased()
        if low.contains("not permitted") || low.contains("permission denied") {
            return KillResult(outcome: .denied, message: "Không đủ quyền: tiến trình thuộc người dùng khác. Đăng nhập bằng tài khoản root (hoặc chủ tiến trình) để dừng.")
        }
        if low.contains("no such process") { return KillResult(outcome: .gone, message: "Tiến trình đã kết thúc trước khi dừng.") }
        return KillResult(outcome: .failed, message: o.isEmpty ? "kill thất bại" : o.replacingOccurrences(of: "@@ERR", with: "").trimmingCharacters(in: .whitespacesAndNewlines))
    }

    static func formatElapsed(_ s: Double) -> String {
        let t = Int(s)
        if t >= 86400 { return "\(t / 86400)d \(t % 86400 / 3600)h" }
        if t >= 3600 { return "\(t / 3600)h \(t % 3600 / 60)m" }
        if t >= 60 { return "\(t / 60)m \(t % 60)s" }
        return "\(t)s"
    }

    static func formatKB(_ kb: Double) -> String {
        if kb >= 1_048_576 { return String(format: "%.1f GB", kb / 1_048_576) }
        if kb >= 1024 { return String(format: "%.0f MB", kb / 1024) }
        return String(format: "%.0f KB", kb)
    }
}

enum ProcError: LocalizedError {
    case refused(String)
    var errorDescription: String? { if case .refused(let m) = self { return m }; return nil }
}
