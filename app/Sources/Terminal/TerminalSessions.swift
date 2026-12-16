// Nhiều phiên terminal cùng lúc. Phiên SỐNG TRONG TerminalStore (không gắn với view) nên đổi mục / đổi tab / xoay iPad
// không làm mất phiên; chỉ khi bấm đóng (hoặc xóa server) phiên mới bị ngắt.
import SwiftUI
import Observation

@MainActor
@Observable
final class TerminalSession: Identifiable {
    let id = UUID()
    let hostId: UUID
    let hostName: String
    let number: Int
    var customTitle: String?
    var termTitle = ""
    var state: SSHTerminalController.State = .connecting
    let controller: SSHTerminalController

    init(host: Host, number: Int, config: ConnectionConfig, manager: SSHManager) {
        hostId = host.id
        hostName = host.label.isEmpty ? host.host : host.label
        self.number = number
        controller = SSHTerminalController(config: config, manager: manager)
        controller.onStateChange = { [weak self] in self?.state = $0 }
        controller.onTitle = { [weak self] in self?.termTitle = $0 }
    }

    /// "dev", "dev 2", "dev 3"… (phiên đầu không đánh số).
    var title: String {
        if let c = customTitle, !c.isEmpty { return c }
        return number <= 1 ? hostName : "\(hostName) \(number)"
    }
    var isLive: Bool { if case .ended = state { return false }; return true }
}

@MainActor
@Observable
final class TerminalStore {
    private(set) var sessions: [TerminalSession] = []
    var selectedID: UUID?
    private var counters: [UUID: Int] = [:]

    var selected: TerminalSession? { sessions.first { $0.id == selectedID } }

    func sessions(for hostId: UUID) -> [TerminalSession] { sessions.filter { $0.hostId == hostId } }

    /// Mở một phiên mới tới `host` (luôn là phiên mới, kể cả khi đã có phiên khác tới host đó) và chọn nó.
    @discardableResult
    func open(host: Host, config: ConnectionConfig, manager: SSHManager) -> TerminalSession {
        let n = (counters[host.id] ?? 0) + 1
        counters[host.id] = n
        let s = TerminalSession(host: host, number: n, config: config, manager: manager)
        sessions.append(s)
        selectedID = s.id
        return s
    }

    func select(_ s: TerminalSession) { selectedID = s.id }

    /// Đổi bảng màu cho MỌI phiên đang mở (phiên mới tự lấy theme đã lưu khi tạo).
    func applyTheme(_ t: TerminalTheme) { for s in sessions { s.controller.apply(theme: t) } }

    /// Đóng (kill) một phiên: ngắt kênh PTY trên server rồi bỏ khỏi danh sách; chọn phiên lân cận (ưu tiên cùng server).
    func close(_ s: TerminalSession) {
        guard let i = sessions.firstIndex(where: { $0.id == s.id }) else { return }
        s.controller.stop()
        sessions.remove(at: i)
        if selectedID == s.id {
            let same = sessions.filter { $0.hostId == s.hostId }
            selectedID = (same.last ?? (i < sessions.count ? sessions[i] : sessions.last))?.id
        }
    }

    func closeAll(hostId: UUID) {
        for s in sessions(for: hostId) { close(s) }
        counters[hostId] = nil
    }

    func closeOthers(than keep: TerminalSession) {
        for s in sessions where s.id != keep.id { close(s) }
        selectedID = keep.id
    }
}
