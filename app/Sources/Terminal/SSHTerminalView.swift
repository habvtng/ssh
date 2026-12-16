// Terminal SSH: SwiftTerm hiển thị, Citadel mở PTY shell và stream 2 chiều.
// TerminalView cùng tên class trên macOS (NSView) lẫn iOS (UIView) nên dùng chung được.
import SwiftUI
import SwiftTerm
import Citadel
import NIOCore
import NIOSSH

#if os(macOS)
import AppKit
typealias PlatformTermFont = NSFont
typealias PlatformTermColor = NSColor
#else
import UIKit
typealias PlatformTermFont = UIFont
typealias PlatformTermColor = UIColor
#endif

private func platformColor(_ hex: UInt32) -> PlatformTermColor {
    let c = ColorMath.rgb(hex)
    return PlatformTermColor(red: c.r, green: c.g, blue: c.b, alpha: 1)
}

// Bộ điều khiển: nối phím gõ của TerminalView → PTY stdin, và PTY stdout → màn hình.
final class SSHTerminalController: NSObject, TerminalViewDelegate {
    enum State: Equatable { case connecting, connected, ended(String?) }

    let terminalView: TerminalView
    private let config: ConnectionConfig
    private let manager: SSHManager
    private let initialCommand: String?
    private var task: Task<Void, Never>?
    private var writer: TTYStdinWriter?
    private(set) var state: State = .connecting
    /// Gọi trên MainActor mỗi khi trạng thái đổi (đang nối / đã nối / đã kết thúc).
    var onStateChange: (@MainActor (State) -> Void)?
    var onTitle: (@MainActor (String) -> Void)?
    private var stopped = false
    /// Mỗi lần (re)start tăng một số để bỏ qua kết quả muộn của phiên cũ.
    private var generation = 0

    init(config: ConnectionConfig, manager: SSHManager, initialCommand: String? = nil) {
        self.config = config
        self.manager = manager
        self.initialCommand = initialCommand
        let font = PlatformTermFont.monospacedSystemFont(ofSize: 13, weight: .regular)
        self.terminalView = TerminalView(frame: .init(x: 0, y: 0, width: 600, height: 400), font: font)
        super.init()
        terminalView.terminalDelegate = self
        defaultLook = (terminalView.nativeForegroundColor, terminalView.nativeBackgroundColor, terminalView.caretColor, terminalView.selectedTextBackgroundColor)
        apply(theme: TerminalTheme.find(UserDefaults.standard.string(forKey: ThemeKeys.terminal) ?? TerminalTheme.defaultID))
        start()
    }

    /// Màu mặc định thật của TerminalView lúc tạo (để chọn lại theme "Mặc định" thì về đúng như cũ).
    private var defaultLook: (fg: PlatformTermColor, bg: PlatformTermColor, caret: PlatformTermColor, sel: PlatformTermColor)?

    /// Đổi bảng màu terminal (16 màu ANSI + nền + chữ + con trỏ + vùng chọn) ngay lập tức, giữ nguyên nội dung và phiên.
    func apply(theme t: TerminalTheme) {
        let tv = terminalView
        func term(_ hex: UInt32) -> SwiftTerm.Color {
            let c = ColorMath.rgb(hex)
            return SwiftTerm.Color(red: UInt16((c.r * 255).rounded()) * 257, green: UInt16((c.g * 255).rounded()) * 257, blue: UInt16((c.b * 255).rounded()) * 257)
        }
        tv.installColors(t.ansi.map(term))
        if t.id == TerminalTheme.defaultID, let d = defaultLook {
            tv.nativeForegroundColor = d.fg; tv.nativeBackgroundColor = d.bg; tv.caretColor = d.caret; tv.selectedTextBackgroundColor = d.sel
        } else {
            tv.nativeForegroundColor = platformColor(t.foreground)
            tv.nativeBackgroundColor = platformColor(t.background)
            tv.caretColor = platformColor(t.cursor)
            tv.selectedTextBackgroundColor = platformColor(t.selection).withAlphaComponent(0.85)
        }
        #if os(macOS)
        tv.needsDisplay = true
        #else
        tv.setNeedsDisplay()
        #endif
    }

    private func setState(_ new: State, gen: Int) async {
        await MainActor.run {
            guard gen == self.generation, !self.stopped else { return }
            self.state = new
            self.onStateChange?(new)
        }
    }

    private func start() {
        generation += 1
        let gen = generation
        state = .connecting
        let term = terminalView.getTerminal()
        let cols = Swift.max(term.cols, 1), rows = Swift.max(term.rows, 1)
        let initial = initialCommand
        let cfg = config
        task = Task { [weak self] in
            guard let self else { return }
            do {
                let client = try await self.manager.connect(cfg)
                let request = SSHChannelRequestEvent.PseudoTerminalRequest(
                    wantReply: true,
                    term: "xterm-256color",
                    terminalCharacterWidth: cols,
                    terminalRowHeight: rows,
                    terminalPixelWidth: 0,
                    terminalPixelHeight: 0,
                    terminalModes: .init([.ECHO: 1, .ICANON: 1])
                )
                try await client.withPTY(request) { inbound, outbound in
                    self.writer = outbound
                    await self.setState(.connected, gen: gen)
                    if let cmd = initial, !cmd.isEmpty {
                        try? await outbound.write(ByteBuffer(string: cmd + "\n"))
                    }
                    for try await chunk in inbound {
                        switch chunk {
                        case .stdout(let buf), .stderr(let buf):
                            let bytes = buf.getBytes(at: buf.readerIndex, length: buf.readableBytes) ?? []
                            await MainActor.run { if gen == self.generation { self.terminalView.feed(byteArray: bytes[...]) } }
                        }
                    }
                }
                // Shell thoát (gõ exit / server đóng kênh): báo để có thể nối lại.
                await self.finish(gen: gen, reason: nil)
            } catch {
                if Task.isCancelled { return }
                await self.finish(gen: gen, reason: error.localizedDescription)
            }
        }
    }

    private func finish(gen: Int, reason: String?) async {
        await MainActor.run {
            guard gen == self.generation, !self.stopped else { return }
            self.writer = nil
            let msg: String
            // Lỗi thô của NIO ("NIOCore.ChannelError error 6") khó hiểu → nói rõ: server/shell đã đóng kênh.
            let reason = reason.map { $0.contains("ChannelError") ? "Kênh SSH đã bị đóng (shell bị tắt hoặc server ngắt kết nối)" : $0 }
            if let reason { msg = "\r\n\u{1b}[31m[lỗi: \(reason)]\u{1b}[0m\r\n\u{1b}[90m[Nhấn Enter để kết nối lại]\u{1b}[0m\r\n" }
            else { msg = "\r\n\u{1b}[90m[Phiên đã kết thúc — nhấn Enter để kết nối lại]\u{1b}[0m\r\n" }
            self.terminalView.feed(text: msg)
            self.state = .ended(reason)
            self.onStateChange?(.ended(reason))
        }
    }

    /// Nối lại sau khi phiên đã kết thúc (cùng cửa sổ, giữ nguyên lịch sử cuộn).
    func restart() {
        guard case .ended = state, !stopped else { return }
        terminalView.feed(text: "\u{1b}[90m[Đang kết nối lại…]\u{1b}[0m\r\n")
        start()
        let cb = onStateChange
        Task { @MainActor in cb?(.connecting) }
    }

    /// Đóng phiên: hủy tác vụ → Citadel đóng kênh PTY → server gửi SIGHUP cho shell và tiến trình con.
    func stop() {
        stopped = true
        generation += 1
        task?.cancel()
        task = nil
        writer = nil
    }

    // --- TerminalViewDelegate ---
    func send(source: TerminalView, data: ArraySlice<UInt8>) {
        if case .ended = state {
            if data.contains(13) { restart() }   // Enter = nối lại
            return
        }
        let bytes = Array(data)
        Task { [weak self] in
            try? await self?.writer?.write(ByteBuffer(bytes: bytes))
        }
    }
    func sizeChanged(source: TerminalView, newCols: Int, newRows: Int) {
        // View đang bị gỡ khỏi cửa sổ (đổi tab) có khung 0 → SwiftTerm báo cột/hàng ≤ 0; đẩy số âm xuống SSH sẽ crash.
        guard newCols > 0, newRows > 0 else { return }
        Task { [weak self] in
            try? await self?.writer?.changeSize(cols: newCols, rows: newRows, pixelWidth: 0, pixelHeight: 0)
        }
    }
    func setTerminalTitle(source: TerminalView, title: String) {
        Task { @MainActor [weak self] in self?.onTitle?(title) }
    }
    func hostCurrentDirectoryUpdate(source: TerminalView, directory: String?) {}
    func scrolled(source: TerminalView, position: Double) {}
    func requestOpenLink(source: TerminalView, link: String, params: [String: String]) {}
    func bell(source: TerminalView) {}
    func clipboardCopy(source: TerminalView, content: Data) {}
    func iTermContent(source: TerminalView, content: ArraySlice<UInt8>) {}
    func rangeChanged(source: TerminalView, startY: Int, endY: Int) {}
}

// Cầu nối SwiftUI ↔ TerminalView (NSView/UIView).
struct SSHTerminalRepresentable {
    let config: ConnectionConfig
    let manager: SSHManager

    func makeController() -> SSHTerminalController {
        SSHTerminalController(config: config, manager: manager)
    }
}

#if os(macOS)
struct TerminalScreenView: NSViewRepresentable {
    let config: ConnectionConfig
    let manager: SSHManager
    var initialCommand: String? = nil

    func makeCoordinator() -> SSHTerminalController { SSHTerminalController(config: config, manager: manager, initialCommand: initialCommand) }
    func makeNSView(context: Context) -> TerminalView { context.coordinator.terminalView }
    func updateNSView(_ nsView: TerminalView, context: Context) {}
    static func dismantleNSView(_ nsView: TerminalView, coordinator: SSHTerminalController) { coordinator.stop() }
}
#else
struct TerminalScreenView: UIViewRepresentable {
    let config: ConnectionConfig
    let manager: SSHManager
    var initialCommand: String? = nil

    func makeCoordinator() -> SSHTerminalController { SSHTerminalController(config: config, manager: manager, initialCommand: initialCommand) }
    func makeUIView(context: Context) -> TerminalView { context.coordinator.terminalView }
    func updateUIView(_ uiView: TerminalView, context: Context) {}
    static func dismantleUIView(_ uiView: TerminalView, coordinator: SSHTerminalController) { coordinator.stop() }
}
#endif
