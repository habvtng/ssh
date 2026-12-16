// Sửa tệp văn bản/cấu hình (JSON, YAML, .env, INI, TOML…): trên server qua SFTP, hoặc tệp trên máy.
//  - ConfigEditorPane: giao diện soạn thảo dùng lại được (không biết gì về SSH) → thanh công cụ + trình soạn thảo + thanh trạng thái.
//  - FileEditorView: tải/lưu tệp, hỏi lại khi lưu tệp có lỗi cú pháp hoặc đóng khi chưa lưu.
import SwiftUI

/// Tệp lớn hơn ngưỡng này thì tắt tô màu/kiểm tra để gõ không bị khựng.
let configHighlightLimit = 300_000

private struct LintKey: Equatable { let text: String; let format: ConfigFormat }

struct ConfigEditorPane: View {
    @Binding var text: String
    @Binding var format: ConfigFormat
    let loadID: UUID
    let filename: String
    let info: String
    var statusExtra: String = ""
    var onReload: (() -> Void)? = nil

    #if os(macOS)
    @AppStorage("tressh.editor.fontSize") private var fontSize = 13.0
    #else
    @AppStorage("tressh.editor.fontSize") private var fontSize = 15.0
    #endif
    @AppStorage("tressh.editor.wrap") private var wrap = true
    @AppStorage(ThemeKeys.syntax) private var syntaxID = SyntaxTheme.defaultID
    @Environment(\.colorScheme) private var scheme
    @State private var maskSecrets = false
    @State private var issues: [ConfigIssue] = []
    @State private var cursor = CursorInfo()
    @State private var jump: JumpRequest?
    @State private var nextIssue = 0
    @State private var notice = ""

    private var big: Bool { text.utf16.count > configHighlightLimit }
    private var indentUnit: String {
        if format == .plain { return "\t" }
        return ConfigEdit.detectIndent(text).flatMap { $0 == "\t" ? nil : $0 } ?? format.defaultIndent
    }

    var body: some View {
        VStack(spacing: 0) {
            toolStrip
            Divider()
            CodeEditor(text: $text, loadID: loadID,
                       style: CodeEditorStyle(format: format, indentUnit: indentUnit, fontSize: CGFloat(fontSize), wrap: wrap, maskSecrets: maskSecrets, highlight: !big,
                                              syntax: SyntaxTheme.find(syntaxID), dark: scheme == .dark),
                       issues: issues, jump: jump, onCursor: { cursor = $0 })
            Divider()
            statusBar
        }
        .task(id: LintKey(text: text, format: format)) {
            try? await Task.sleep(nanoseconds: 250_000_000)
            if Task.isCancelled { return }
            issues = big ? [] : ConfigLint.check(text, format: format, filename: filename)
            nextIssue = 0
        }
    }

    // MARK: Thanh công cụ

    private var toolStrip: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) {
                Menu {
                    Picker("Định dạng", selection: $format) {
                        ForEach(ConfigFormat.allCases) { Text($0.label).tag($0) }
                    }
                } label: { Label(format.label, systemImage: "doc.text") }
                .menuStyle(.borderlessButton).fixedSize()

                if format == .json {
                    Button { formatJSON(minify: false) } label: { Label("Định dạng", systemImage: "text.alignleft") }
                        .help("Căn lại JSON (giữ nguyên thứ tự khóa và số). ⌘Z để hoàn tác.")
                    Button { formatJSON(minify: true) } label: { Label("Thu gọn", systemImage: "arrow.down.right.and.arrow.up.left") }
                        .help("Gộp JSON thành một dòng")
                }
                if format == .env {
                    Toggle(isOn: $maskSecrets) { Label("Ẩn giá trị", systemImage: maskSecrets ? "eye.slash" : "eye") }
                        .toggleStyle(.button)
                        .help("Che các giá trị (mật khẩu, khóa API) khi có người nhìn màn hình — chỉ che hiển thị, tệp không đổi")
                }
                if let onReload {
                    Button { onReload() } label: { Label("Tải lại", systemImage: "arrow.clockwise") }
                }
                Divider().frame(height: 16)
                Button { fontSize = Swift.max(9, fontSize - 1) } label: { Image(systemName: "textformat.size.smaller") }.help("Chữ nhỏ hơn")
                Button { fontSize = Swift.min(28, fontSize + 1) } label: { Image(systemName: "textformat.size.larger") }.help("Chữ lớn hơn")
                #if os(macOS)
                Toggle(isOn: $wrap) { Image(systemName: "text.word.spacing") }.toggleStyle(.button).help("Tự xuống dòng khi dòng dài")
                #endif
            }
            .labelStyle(.titleAndIcon)
            .buttonStyle(.bordered)
            .controlSize(.small)
            .padding(.horizontal, 10).padding(.vertical, 6)
        }
    }

    // MARK: Thanh trạng thái

    private var okText: String {
        switch format {
        case .json: return "JSON hợp lệ"
        case .yaml, .env: return "Không thấy lỗi cú pháp (kiểm tra cơ bản)"
        default: return ""
        }
    }

    private var statusBar: some View {
        HStack(spacing: 10) {
            if big {
                Label("Tệp lớn — tắt tô màu và kiểm tra cú pháp", systemImage: "gauge.with.dots.needle.33percent").foregroundStyle(.secondary)
            } else if let first = issues.first {
                let errs = issues.filter { $0.severity == .error }.count
                Button { goToNextIssue() } label: {
                    Label(first.text + (issues.count > 1 ? "  (+\(issues.count - 1))" : ""),
                          systemImage: errs > 0 ? "xmark.octagon.fill" : "exclamationmark.triangle.fill")
                        .foregroundStyle(errs > 0 ? Color.red : Color.orange)
                        .lineLimit(1)
                }
                .buttonStyle(.plain)
                .help("Bấm để nhảy tới lỗi (bấm tiếp để sang lỗi kế)")
            } else if !okText.isEmpty {
                Label(okText, systemImage: "checkmark.circle").foregroundStyle(.green)
            }
            if !notice.isEmpty { Text(notice).foregroundStyle(.secondary).lineLimit(1) }
            Spacer(minLength: 8)
            if !statusExtra.isEmpty { Text(statusExtra).foregroundStyle(.secondary) }
            Text("Dòng \(cursor.line), Cột \(cursor.col)" + (cursor.selected > 0 ? " · chọn \(cursor.selected)" : "")).monospacedDigit()
            Text(info).foregroundStyle(.secondary)
        }
        .font(.caption)
        .padding(.horizontal, 10).padding(.vertical, 5)
        .background(.bar)
    }

    // MARK: Thao tác

    private func goToNextIssue() {
        guard !issues.isEmpty else { return }
        let i = issues[nextIssue % issues.count]
        nextIssue = (nextIssue + 1) % issues.count
        jump = JumpRequest(offset: i.offset, length: i.length)
    }

    private func formatJSON(minify: Bool) {
        notice = ""
        let unit = ConfigEdit.detectIndent(text) ?? "  "
        switch JSONTool.format(text, indent: unit, minify: minify) {
        case .success(let s):
            if s == text { notice = minify ? "Đã gọn sẵn" : "Đã đúng định dạng" } else { text = s }
        case .failure(.issue(let i)):
            notice = "Không định dạng được: JSON đang có lỗi"
            jump = JumpRequest(offset: i.offset, length: i.length)
        case .failure(.hasComments(let i)):
            notice = i.message
            jump = JumpRequest(offset: i.offset, length: i.length)
        }
    }
}

struct FileEditorView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    let source: PaneSource
    let path: String
    let name: String
    var onSaved: () -> Void = {}

    @State private var text = ""
    @State private var original = ""
    @State private var loadID = UUID()
    @State private var format: ConfigFormat = .plain
    @State private var meta: DecodedText?
    @State private var loading = true
    @State private var binary = false
    @State private var saving = false
    @State private var error: String?
    @State private var saveError: String?
    @State private var savedAt: Date?
    @State private var confirmClose = false
    @State private var confirmReload = false
    @State private var confirmSaveInvalid = false
    @State private var invalidCount = 0

    private var dirty: Bool { text != original }
    private var canEdit: Bool { !loading && !binary && error == nil }

    private var info: String {
        guard let m = meta else { return "UTF-8" }
        return "UTF-8" + (m.hasBOM ? " BOM" : "") + " · " + m.lineEnding.rawValue + (m.mixedEndings ? " (lẫn → chuẩn hóa)" : "")
    }

    private var statusExtra: String {
        if let t = savedAt { return "✓ Đã lưu " + t.formatted(date: .omitted, time: .standard) }
        return dirty ? "● Chưa lưu" : ""
    }

    private func reloadTapped() {
        if dirty { confirmReload = true } else { Task { await load() } }
    }

    @ViewBuilder private var content: some View {
        if loading {
            ProgressView("Đang tải…")
        } else if let error {
            ContentUnavailableView("Không mở được", systemImage: "exclamationmark.triangle", description: Text(error))
        } else if binary {
            ContentUnavailableView("Tệp nhị phân", systemImage: "doc.questionmark",
                                   description: Text("Không phải văn bản UTF-8 nên không sửa được."))
        } else {
            ConfigEditorPane(text: $text, format: $format, loadID: loadID, filename: name, info: info,
                             statusExtra: statusExtra, onReload: reloadTapped)
        }
    }

    var body: some View {
        NavigationStack {
            content
            .navigationTitle(name + (dirty ? " •" : ""))
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("Đóng") { if dirty { confirmClose = true } else { dismiss() } }
                        .keyboardShortcut(.cancelAction)
                }
                ToolbarItem(placement: .confirmationAction) {
                    Button(saving ? "Đang lưu…" : "Lưu") { trySave(thenClose: false) }
                        .keyboardShortcut("s", modifiers: .command)
                        .disabled(!canEdit || saving || !dirty)
                }
            }
        }
        .task { await load() }
        #if os(iOS)
        .interactiveDismissDisabled(dirty)
        #endif
        #if os(macOS)
        .frame(minWidth: 760, minHeight: 540)
        .frame(idealWidth: 920, idealHeight: 660)
        #endif
        .confirmationDialog("Có thay đổi chưa lưu", isPresented: $confirmClose, titleVisibility: .visible) {
            Button("Lưu rồi đóng") { trySave(thenClose: true) }
            Button("Bỏ thay đổi", role: .destructive) { dismiss() }
            Button("Tiếp tục sửa", role: .cancel) {}
        } message: { Text("\"\(name)\" đã được sửa nhưng chưa lưu.") }
        .confirmationDialog("Tải lại từ nguồn?", isPresented: $confirmReload, titleVisibility: .visible) {
            Button("Bỏ thay đổi và tải lại", role: .destructive) { Task { await load() } }
            Button("Giữ lại", role: .cancel) {}
        } message: { Text("Các thay đổi chưa lưu sẽ mất.") }
        .alert("Tệp có \(invalidCount) lỗi cú pháp", isPresented: $confirmSaveInvalid) {
            Button("Vẫn lưu", role: .destructive) { save(thenClose: closeAfterInvalid) }
            Button("Quay lại sửa", role: .cancel) {}
        } message: { Text("Lưu tệp cấu hình sai cú pháp có thể làm dịch vụ đọc nó không khởi động được.") }
        .alert("Không lưu được", isPresented: Binding(get: { saveError != nil }, set: { if !$0 { saveError = nil } })) {
            Button("Đóng", role: .cancel) { saveError = nil }
        } message: { Text(saveError ?? "") }
    }

    @State private var closeAfterInvalid = false

    private func trySave(thenClose: Bool) {
        let errs = ConfigLint.check(text, format: format, filename: name).filter { $0.severity == .error }
        if errs.isEmpty { save(thenClose: thenClose) }
        else { invalidCount = errs.count; closeAfterInvalid = thenClose; confirmSaveInvalid = true }
    }

    private func load() async {
        loading = true; error = nil; binary = false
        defer { loading = false }
        do {
            let data: Data
            switch source {
            case .local:
                data = try LocalFS.read(path)
                if data.count > (2 << 20) { error = "Tệp quá lớn để sửa (\(formatSize(UInt64(data.count)))). Chỉ hỗ trợ tệp ≤ 2 MB."; return }
            case .host(let id):
                guard let cfg = model.config(forHostId: id) else { error = "Không tìm thấy server."; return }
                data = try await model.ssh.readFile(cfg, path: path)
            case .unset:
                error = "Chưa chọn nguồn."; return
            }
            guard let d = FileCodec.decode(data) else { binary = true; return }
            meta = d
            text = d.text
            original = d.text
            savedAt = nil
            var f = ConfigFormat.detect(filename: name)
            if f == .plain { f = ConfigFormat.sniff(text: d.text) }
            format = f
            loadID = UUID()
        } catch {
            self.error = error.localizedDescription
        }
    }

    private func save(thenClose: Bool) {
        saving = true
        let snapshot = text
        let data = FileCodec.encode(snapshot, hasBOM: meta?.hasBOM ?? false, lineEnding: meta?.lineEnding ?? .lf)
        Task {
            defer { saving = false }
            do {
                switch source {
                case .local:
                    try LocalFS.write(data, to: path)
                case .host(let id):
                    guard let cfg = model.config(forHostId: id) else { saveError = "Không tìm thấy server."; return }
                    try await model.ssh.writeFile(cfg, path: path, data: data)
                case .unset:
                    return
                }
                original = snapshot
                savedAt = Date()
                onSaved()
                if thenClose { dismiss() }
            } catch {
                saveError = error.localizedDescription
            }
        }
    }
}
