// Thanh tab nhiều phiên terminal + view bọc TerminalView của phiên (phiên nằm trong TerminalStore, view chỉ hiển thị).
import SwiftUI
import SwiftTerm

#if os(macOS)
struct TerminalSessionHost: NSViewRepresentable {
    let session: TerminalSession
    final class Coord { var focused = false }
    func makeCoordinator() -> Coord { Coord() }
    func makeNSView(context: Context) -> TerminalView { session.controller.terminalView }
    func updateNSView(_ v: TerminalView, context: Context) {
        // Chọn tab xong thì gõ được ngay (chỉ lần đầu hiện ra, không giành focus của ô khác về sau).
        if !context.coordinator.focused {
            context.coordinator.focused = true
            DispatchQueue.main.async { v.window?.makeFirstResponder(v) }
        }
    }
    // Cố ý KHÔNG stop() khi view biến mất: phiên chỉ đóng khi người dùng bấm đóng.
}
#else
struct TerminalSessionHost: UIViewRepresentable {
    let session: TerminalSession
    final class Coord { var focused = false }
    func makeCoordinator() -> Coord { Coord() }
    func makeUIView(context: Context) -> TerminalView { session.controller.terminalView }
    func updateUIView(_ v: TerminalView, context: Context) {
        if !context.coordinator.focused {
            context.coordinator.focused = true
            DispatchQueue.main.async { _ = v.becomeFirstResponder() }
        }
    }
}
#endif

struct TerminalTabBar: View {
    let store: TerminalStore
    let sessions: [TerminalSession]
    let canOpen: Bool
    /// Mở phiên mới: nil = tới server đang chọn; có giá trị = tới server của phiên được nhân bản.
    var onNew: (UUID?) -> Void

    private enum Pending: Identifiable {
        case one(TerminalSession), others(TerminalSession)
        var id: UUID { switch self { case .one(let s), .others(let s): return s.id } }
    }
    @State private var pending: Pending?
    @State private var renaming: TerminalSession?
    @State private var renameText = ""

    var body: some View {
        HStack(spacing: 0) {
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 3) { ForEach(sessions) { tab($0) } }
                    .padding(.horizontal, 6)
            }
            Divider().frame(height: 18)
            Button { onNew(nil) } label: { Image(systemName: "plus").frame(width: 30, height: 28) }
                .buttonStyle(.plain)
                .keyboardShortcut("t", modifiers: .command)
                .disabled(!canOpen)
                .help("Mở phiên terminal mới tới server đang chọn (⌘T)")
        }
        .frame(height: 36)
        .background(.bar)
        .confirmationDialog(title(for: pending), isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } }), titleVisibility: .visible, presenting: pending) { p in
            Button("Đóng phiên", role: .destructive) {
                switch p { case .one(let s): store.close(s); case .others(let s): store.closeOthers(than: s) }
                pending = nil
            }
            Button("Hủy", role: .cancel) { pending = nil }
        } message: { _ in
            Text("Shell và mọi tiến trình đang chạy trong phiên sẽ bị ngắt (server gửi SIGHUP). Phiên của server khác không bị ảnh hưởng.")
        }
        .alert("Đổi tên phiên", isPresented: Binding(get: { renaming != nil }, set: { if !$0 { renaming = nil } })) {
            TextField("Tên phiên", text: $renameText)
            Button("Lưu") { renaming?.customTitle = renameText.trimmingCharacters(in: .whitespaces); renaming = nil }
            Button("Hủy", role: .cancel) { renaming = nil }
        }
    }

    private func title(for p: Pending?) -> String {
        switch p {
        case .one(let s): return "Đóng phiên \"\(s.title)\"?"
        case .others: return "Đóng tất cả phiên khác?"
        case nil: return ""
        }
    }

    /// Phiên đang kết nối thật mới cần hỏi; phiên đã kết thúc / đang nối dở đóng thẳng.
    private func requestClose(_ s: TerminalSession) {
        if s.state == .connected { pending = .one(s) } else { store.close(s) }
    }

    private func dot(_ s: TerminalSession) -> SwiftUI.Color {
        switch s.state {
        case .connecting: return .orange
        case .connected: return .green
        case .ended(let r): return r == nil ? .gray : .red
        }
    }

    private func tab(_ s: TerminalSession) -> some View {
        let selected = store.selectedID == s.id
        return HStack(spacing: 6) {
            Circle().fill(dot(s)).frame(width: 7, height: 7)
            Text(s.title).font(.callout).lineLimit(1)
            Button { requestClose(s) } label: { Image(systemName: "xmark").font(.system(size: 9, weight: .bold)).frame(width: 16, height: 16) }
                .buttonStyle(.plain)
                .foregroundStyle(.secondary)
                .help("Đóng phiên này")
        }
        .padding(.horizontal, 9).padding(.vertical, 5)
        .background(selected ? SwiftUI.Color.accentColor.opacity(0.22) : SwiftUI.Color.secondary.opacity(0.08), in: RoundedRectangle(cornerRadius: 7))
        .contentShape(RoundedRectangle(cornerRadius: 7))
        .onTapGesture { store.select(s) }
        .help(s.termTitle.isEmpty ? s.title : s.termTitle)
        .contextMenu {
            Button { renameText = s.customTitle ?? s.title; renaming = s } label: { Label("Đổi tên…", systemImage: "pencil") }
            Button { onNew(s.hostId) } label: { Label("Phiên mới tới server này", systemImage: "plus.square.on.square") }
            if !s.isLive { Button { s.controller.restart() } label: { Label("Kết nối lại", systemImage: "arrow.clockwise") } }
            Divider()
            Button(role: .destructive) { requestClose(s) } label: { Label("Đóng phiên", systemImage: "xmark.circle") }
            if sessions.count > 1 {
                Button(role: .destructive) { pending = .others(s) } label: { Label("Đóng các phiên khác…", systemImage: "xmark.circle.fill") }
            }
        }
    }
}
