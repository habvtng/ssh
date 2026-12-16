// Lịch sử số đo + bộ máy cảnh báo vượt ngưỡng cho Metrics (thuần logic, thời gian truyền vào → test được bằng đồng hồ giả lập).
// Port từ bản Windows (Monitor/AlertEngine.cs, MetricHistory.cs).
import Foundation

// MARK: - Lịch sử

struct MetricSample: Identifiable, Sendable {
    let id: Int
    let time: Date
    let segment: Int          // các mẫu liên tiếp có số đo chung một đoạn; mất kết nối ngắt đoạn → biểu đồ có KHOẢNG ĐỨT thay vì nối liền
    let cpu: Double
    let netDown: Double, netUp: Double
    let ioRead: Double, ioWrite: Double
}

struct MetricHistory: Sendable {
    static let windowSec: TimeInterval = 180
    private(set) var samples: [MetricSample] = []
    private var nextId = 0
    private var segment = 0
    private var inGap = false

    mutating func add(_ m: HostMetric, at now: Date = Date()) {
        if !m.hasData || m.error != nil {
            if !inGap { segment += 1; inGap = true }       // lần đo kế tiếp sẽ nằm ở đoạn mới
            trim(now); return
        }
        inGap = false
        samples.append(MetricSample(id: nextId, time: now, segment: segment, cpu: m.cpu,
                                    netDown: m.netDown, netUp: m.netUp, ioRead: m.ioRead, ioWrite: m.ioWrite))
        nextId += 1
        trim(now)
    }

    private mutating func trim(_ now: Date) {
        let cut = now.addingTimeInterval(-Self.windowSec)
        if let first = samples.firstIndex(where: { $0.time >= cut }), first > 0 { samples.removeFirst(first) }
        else if samples.last.map({ $0.time < cut }) == true { samples.removeAll() }
    }

    /// Trần trục Y "đẹp" (1/2/5 × 10ⁿ) có SÀN: nhiễu vài chục B/s của chính phiên SSH không bị phóng thành đầy biểu đồ.
    static func niceCeil(_ v: Double, minimum: Double) -> Double {
        let x = max(v, minimum)
        let p = pow(10, floor(log10(x)))
        for m in [1.0, 2, 5, 10] where m * p >= x { return m * p }
        return 10 * p
    }
    static let netFloor = 10_000.0, ioFloor = 100_000.0
}

// MARK: - Cảnh báo

enum AlertRule: String, CaseIterable, Sendable { case cpu, ram, disk, offline }
enum AlertKind: Sendable { case fired, cleared }

struct AlertEvent: Sendable {
    var time: Date
    var hostId: UUID
    var hostName: String
    var rule: AlertRule
    var kind: AlertKind
    var message: String
}

struct AlertSettings: Codable, Equatable, Sendable {
    var enabled = true
    var cpuOn = true, ramOn = true, diskOn = true, offlineOn = true
    var cpuPct = 90, ramPct = 90, diskPct = 90
    var durationSec = 60

    func normalized() -> AlertSettings {
        var s = self
        func pct(_ v: Int) -> Int { max(1, min(100, v)) }
        s.cpuPct = pct(cpuPct); s.ramPct = pct(ramPct); s.diskPct = pct(diskPct)
        s.durationSec = max(0, min(3600, durationSec))
        return s
    }

    private static let key = "tressh.alertSettings"
    static func load(_ d: UserDefaults = .standard) -> AlertSettings {
        guard let data = d.data(forKey: key), let s = try? JSONDecoder().decode(AlertSettings.self, from: data) else { return AlertSettings() }
        return s.normalized()       // dữ liệu hỏng → mặc định, không làm app không mở được
    }
    func save(_ d: UserDefaults = .standard) { if let data = try? JSONEncoder().encode(self) { d.set(data, forKey: Self.key) } }
}

/// Quy tắc cho mỗi (server, loại): điều kiện phải KÉO DÀI đủ durationSec mới báo; báo MỘT lần mỗi sự cố; hồi phục cần xuống dưới ngưỡng − 3 điểm %
/// (số đo dao động quanh ngưỡng không gây báo/tắt liên tục); "mất kết nối" cần ≥ 2 lần lỗi liên tiếp.
struct AlertEngine {
    static let hysteresisPct = 3.0
    static let minOfflineFailures = 2

    private struct RuleState { var since: Date?; var active = false; var text = "" }
    private struct HostState { var rules: [AlertRule: RuleState] = [:]; var failStreak = 0 }

    private var hosts: [UUID: HostState] = [:]
    var settings = AlertSettings() {
        didSet {
            settings = settings.normalized()
            for id in hosts.keys { for r in AlertRule.allCases where !settings.enabled || !on(r) { hosts[id]?.rules[r] = nil } }
        }
    }

    private func on(_ r: AlertRule) -> Bool {
        switch r { case .cpu: return settings.cpuOn; case .ram: return settings.ramOn; case .disk: return settings.diskOn; case .offline: return settings.offlineOn }
    }

    mutating func forget(_ id: UUID) { hosts[id] = nil }

    /// Các cảnh báo đang hiệu lực (chữ ngắn hiện trên thẻ).
    func active(_ id: UUID) -> [String] {
        guard let h = hosts[id] else { return [] }
        return [AlertRule.offline, .cpu, .ram, .disk].compactMap { r in h.rules[r].flatMap { $0.active ? $0.text : nil } }
    }

    mutating func evaluate(hostId: UUID, hostName: String, _ m: HostMetric, now: Date) -> [AlertEvent] {
        var events: [AlertEvent] = []
        guard settings.enabled else { return events }
        var h = hosts[hostId] ?? HostState()
        defer { hosts[hostId] = h }
        let need = Double(settings.durationSec)

        if settings.offlineOn {
            var rs = h.rules[.offline] ?? RuleState()
            if m.unreachable {
                h.failStreak += 1
                rs.text = "Mất kết nối"
                Self.step(&rs, cond: h.failStreak >= Self.minOfflineFailures, clear: false, now, need, &events, hostId, hostName, .offline, "Mất kết nối: " + (m.error ?? "không rõ lý do"), "")
            } else {
                h.failStreak = 0
                Self.step(&rs, cond: false, clear: true, now, need, &events, hostId, hostName, .offline, "", "Đã kết nối lại")
            }
            h.rules[.offline] = rs
        }

        // CPU/RAM/Đĩa: chỉ đánh giá khi CÓ số đo (đang mất kết nối thì giữ nguyên trạng thái cũ)
        guard m.hasData, m.error == nil else { return events }
        let mem = m.memTotal > 0 ? m.memUsed / m.memTotal * 100 : 0
        let disk = m.diskSize > 0 ? m.diskUsed / m.diskSize * 100 : 0
        if settings.cpuOn { threshold(&h, .cpu, m.cpu, Double(settings.cpuPct), "CPU", nil, now, need, &events, hostId, hostName) }
        if settings.ramOn { threshold(&h, .ram, mem, Double(settings.ramPct), "RAM", nil, now, need, &events, hostId, hostName) }
        if settings.diskOn && m.diskSize > 0 { threshold(&h, .disk, disk, Double(settings.diskPct), "Đĩa", nil, now, need, &events, hostId, hostName) }
        return events
    }

    private func threshold(_ h: inout HostState, _ rule: AlertRule, _ value: Double, _ limit: Double, _ label: String, _ detail: String?,
                           _ now: Date, _ need: Double, _ ev: inout [AlertEvent], _ hostId: UUID, _ hostName: String) {
        var rs = h.rules[rule] ?? RuleState()
        let over = value >= limit
        let recovered = value < limit - Self.hysteresisPct
        let short = "\(label) \(Int(value.rounded()))%"
        if rs.active || over { rs.text = short }                       // cập nhật số mới nhất trên thẻ
        let fired = "\(label) \(Int(value.rounded()))% ≥ ngưỡng \(Int(limit))%" + (need > 0 ? " liên tục " + Self.durationText(need) : "")
        let cleared = "\(label) đã về \(Int(value.rounded()))%"
        Self.step(&rs, cond: over, clear: recovered, now, need, &ev, hostId, hostName, rule, fired, cleared)
        h.rules[rule] = rs
    }

    private static func step(_ rs: inout RuleState, cond: Bool, clear: Bool, _ now: Date, _ need: Double, _ ev: inout [AlertEvent],
                             _ hostId: UUID, _ hostName: String, _ rule: AlertRule, _ firedMsg: String, _ clearedMsg: String) {
        if !rs.active {
            if cond {
                if rs.since == nil { rs.since = now }
                if now.timeIntervalSince(rs.since!) >= need {
                    rs.active = true
                    ev.append(AlertEvent(time: now, hostId: hostId, hostName: hostName, rule: rule, kind: .fired, message: firedMsg))
                }
            } else { rs.since = nil }                                   // hết vi phạm giữa chừng → đếm lại từ đầu
        } else if clear {
            rs.active = false; rs.since = nil
            ev.append(AlertEvent(time: now, hostId: hostId, hostName: hostName, rule: rule, kind: .cleared, message: clearedMsg))
        }
    }

    static func durationText(_ sec: Double) -> String {
        let s = Int(sec)
        if s < 60 { return "\(s) giây" }
        if s % 60 == 0 { return "\(s / 60) phút" }
        return "\(s / 60) phút \(s % 60) giây"
    }
}
