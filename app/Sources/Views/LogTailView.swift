// Theo dõi log file của một server theo thời gian thực (`tail -F` qua SSH): màu theo mức lỗi, lọc, tạm dừng, tự cuộn,
// tự nối lại khi rớt mạng. Lõi ở Models/LogCore.swift. Dùng một kết nối SSH RIÊNG cho mỗi lần theo dõi để đóng được mà không ảnh hưởng tab khác.
import SwiftUI

@MainActor
@Observable
final class LogTailModel {
    var lines: [LogLine] = []
    var running = false
    var status = "Nhập đường dẫn file log rồi bấm Bắt đầu."
    var dropped = 0

    private var nextId = 0
    private var splitter = LineSplitter()
    private var task: Task<Void, Never>?
    private var cfg: ConnectionConfig?
    private let ssh: SSHManager
    static let maxLines = 5000

    init(ssh: SSHManager) { self.ssh = ssh }

    func start(base: ConnectionConfig, path: String, initial: Int, autoReconnect: Bool) {
        stop()
        let command: String
        do { command = try LogCommand.build(path: path, initialLines: initial) }
        catch { status = "✘ " + error.localizedDescription; return }

        lines = []; dropped = 0; splitter = LineSplitter()
        var c = base; c.id = UUID()                // kết nối riêng
        cfg = c
        running = true
        status = "Đang kết nối…"
        task = Task { [weak self] in
            var attempt = 0
            while !Task.isCancelled {
                guard let self else { return }
                let ended = await self.runOnce(c, command: command, initial: attempt == 0 ? initial : 0)
                if Task.isCancelled { return }
                // Lỗi xác thực: KHÔNG thử lại (tránh bị fail2ban khóa IP vì đăng nhập sai liên tục).
                if ended.fatal || !autoReconnect { self.finish(ended.message); return }
                attempt += 1
                let wait = min(30, 2 << min(attempt, 4))
                self.status = "Mất kết nối (\(ended.message)) — thử lại sau \(wait)s…"
                try? await Task.sleep(nanoseconds: UInt64(wait) * 1_000_000_000)
            }
        }
    }

    func stop() {
        task?.cancel(); task = nil
        if let c = cfg { let id = c.id; Task { [ssh] in await ssh.disconnect(id) } }   // đóng kênh → cat nhận EOF → server kill tail
        cfg = nil
        if running { running = false; status = "Đã dừng · \(lines.count) dòng" }
    }

    private func finish(_ msg: String) {
        running = false; status = msg
        if let c = cfg { let id = c.id; Task { [ssh] in await ssh.disconnect(id) } }
        cfg = nil
    }

    private func runOnce(_ c: ConnectionConfig, command: String, initial: Int) async -> (message: String, fatal: Bool) {
        do {
            let client = try await ssh.connect(c)
            status = "Đang theo dõi…"
            let stream = try await client.executeCommandStream(command)
            for try await out in stream {
                switch out {
                case .stdout(let b), .stderr(let b): append(Data(b.readableBytesView))
                }
            }
            return ("server đóng kênh", false)
        } catch {
            let m = error.localizedDescription
            let lower = m.lowercased()
            let fatal = lower.contains("sai mật khẩu") || lower.contains("authentication") || lower.contains("auth")
            return (m, fatal)
        }
    }

    private func append(_ chunk: Data) {
        for t in splitter.feed(chunk) {
            lines.append(LogLine(id: nextId, text: t, level: LogLevels.detect(t)))
            nextId += 1
        }
        if lines.count > Self.maxLines {
            let over = lines.count - Self.maxLines
            lines.removeFirst(over); dropped += over
        }
        status = "Đang theo dõi · \(lines.count) dòng" + (dropped > 0 ? " (đã bỏ \(dropped) dòng cũ)" : "")
    }
}

struct LogTailView: View {
    @Environment(AppModel.self) private var model
    let host: Host

    @State private var tail: LogTailModel?
    @State private var path = "/var/log/syslog"
    @State private var initial = 200
    @State private var autoReconnect = true
    @State private var filter = ""
    @State private var level: LevelFilter = .all
    @State private var paused = false
    @State private var frozen: [LogLine] = []
    @State private var autoScroll = true

    private static let presets = ["/var/log/syslog", "/var/log/messages", "/var/log/auth.log", "/var/log/nginx/error.log", "/var/log/nginx/access.log", "/var/log/kern.log", "/var/log/dpkg.log"]


    private func visible(_ src: [LogLine]) -> [LogLine] {
        src.filter { level.allows($0.level) && (filter.isEmpty || $0.text.localizedCaseInsensitiveContains(filter)) }
    }

    var body: some View {
        if let t = tail { content(t) }
        else { ProgressView().onAppear { tail = LogTailModel(ssh: model.ssh) } }
    }

    @ViewBuilder
    private func content(_ t: LogTailModel) -> some View {
        let shown = visible(paused ? frozen : t.lines)
        VStack(spacing: 0) {
            VStack(spacing: 6) {
                HStack {
                    TextField("/var/log/…", text: $path).textFieldStyle(.roundedBorder)
                        #if os(iOS)
                        .textInputAutocapitalization(.never).autocorrectionDisabled()
                        #endif
                        .onSubmit { begin(t) }
                    Menu { ForEach(Self.presets, id: \.self) { p in Button(p) { path = p } } } label: { Image(systemName: "list.bullet") }
                    Button(t.running ? "Dừng" : "Bắt đầu") { t.running ? t.stop() : begin(t) }
                        .buttonStyle(.borderedProminent).tint(t.running ? .red : .accentColor)
                }
                HStack {
                    TextField("Lọc…", text: $filter).textFieldStyle(.roundedBorder)
                    Picker("Mức", selection: $level) { ForEach(LevelFilter.allCases) { Text($0.rawValue).tag($0) } }.labelsHidden().fixedSize()
                }
                HStack(spacing: 14) {
                    Toggle("Tạm dừng", isOn: Binding(get: { paused }, set: { on in paused = on; if on { frozen = t.lines } })).toggleStyle(.switch).controlSize(.small).fixedSize()
                    Toggle("Tự cuộn", isOn: $autoScroll).toggleStyle(.switch).controlSize(.small).fixedSize()
                    Toggle("Tự nối lại", isOn: $autoReconnect).toggleStyle(.switch).controlSize(.small).fixedSize()
                    Spacer()
                    Picker("Dòng đầu", selection: $initial) { ForEach([0, 50, 200, 1000], id: \.self) { Text("\($0) dòng").tag($0) } }.fixedSize()
                    Button { copyAll(shown) } label: { Image(systemName: "doc.on.doc") }
                }
            }
            .padding(10)
            Divider()
            ScrollViewReader { proxy in
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 1) {
                        ForEach(shown) { l in
                            Text(l.text.isEmpty ? " " : l.text)
                                .font(.system(size: 11.5, design: .monospaced))
                                .foregroundStyle(color(l.level))
                                .textSelection(.enabled)
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .id(l.id)
                        }
                    }
                    .padding(.horizontal, 8)
                }
                .onChange(of: t.lines.count) { _, _ in
                    if autoScroll && !paused, let last = shown.last { proxy.scrollTo(last.id, anchor: .bottom) }
                }
            }
            Divider()
            Text(paused ? "⏸ Tạm dừng hiển thị (server vẫn gửi) · \(t.status)" : t.status)
                .font(.caption).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 10).padding(.vertical, 4)
        }
        .navigationTitle("Log — " + (host.label.isEmpty ? host.host : host.label))
        .onDisappear { tail?.stop() }
    }

    private func begin(_ t: LogTailModel) {
        paused = false
        t.start(base: model.config(for: host), path: path, initial: initial, autoReconnect: autoReconnect)
    }

    private func color(_ l: LogLevel) -> Color {
        switch l {
        case .error: return .red
        case .warn: return .orange
        case .debug: return .secondary
        case .normal: return .primary
        }
    }

    private func copyAll(_ ls: [LogLine]) {
        let s = ls.map(\.text).joined(separator: "\n")
        #if os(macOS)
        NSPasteboard.general.clearContents(); NSPasteboard.general.setString(s, forType: .string)
        #else
        UIPasteboard.general.string = s
        #endif
    }
}
