// Quản lý khóa SSH. Private key + passphrase lưu Keychain.
import SwiftUI
import UniformTypeIdentifiers

/// Bản nháp khóa để mở form (trống, hoặc đã điền sẵn từ tệp nhập).
struct KeyDraft: Identifiable { let id = UUID(); var name = ""; var privateKey = "" }

struct KeysView: View {
    @Environment(AppModel.self) private var model
    @State private var draft: KeyDraft?
    @State private var showImporter = false
    @State private var importError: String?

    var body: some View {
        List {
            ForEach(model.keys) { key in
                HStack {
                    Image(systemName: "key.fill").foregroundStyle(.secondary)
                    Text(key.name)
                    Spacer()
                }
                .contextMenu {
                    Button("Xóa", role: .destructive) { model.delete(key: key) }
                }
            }
            if model.keys.isEmpty {
                Text("Chưa có khóa nào").foregroundStyle(.secondary)
            }
        }
        .navigationTitle("Khóa SSH")
        .toolbar {
            ToolbarItem {
                Button { showImporter = true } label: { Label("Nhập từ tệp…", systemImage: "square.and.arrow.down") }
                    .help("Nhập private key từ một tệp (vd ~/.ssh/id_ed25519)")
            }
            ToolbarItem {
                Button { draft = KeyDraft() } label: { Label("Thêm khóa", systemImage: "plus") }
            }
        }
        .sheet(item: $draft) { d in KeyEditView(name: d.name, privateKey: d.privateKey) }
        .fileImporter(isPresented: $showImporter, allowedContentTypes: [.data], allowsMultipleSelection: false) { result in
            importFile(result)
        }
        .alert("Không nhập được khóa", isPresented: Binding(get: { importError != nil }, set: { if !$0 { importError = nil } })) {
            Button("Đóng", role: .cancel) { importError = nil }
        } message: { Text(importError ?? "") }
    }

    /// Đọc tệp → kiểm tra là private key → mở form đã điền sẵn tên + nội dung để Bố nhập passphrase (nếu có) rồi Lưu.
    private func importFile(_ result: Result<[URL], Error>) {
        switch result {
        case .failure(let e): importError = e.localizedDescription
        case .success(let urls):
            guard let url = urls.first else { return }
            let scoped = url.startAccessingSecurityScopedResource()
            defer { if scoped { url.stopAccessingSecurityScopedResource() } }
            // Kiểm tra cỡ trước khi đọc, tránh nạp cả tệp lớn vào bộ nhớ.
            if let size = try? url.resourceValues(forKeys: [.fileSizeKey]).fileSize, size > KeyImport.maxBytes {
                importError = KeyImport.Failure.tooLarge.message; return
            }
            do {
                let data = try Data(contentsOf: url)
                switch KeyImport.parse(data) {
                case .success(let pem):
                    draft = KeyDraft(name: KeyImport.suggestedName(fromFilename: url.lastPathComponent), privateKey: pem)
                case .failure(let f): importError = f.message
                }
            } catch { importError = error.localizedDescription }
        }
    }
}

struct KeyEditView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss
    @State private var name: String
    @State private var privateKey: String
    @State private var passphrase = ""

    init(name: String = "", privateKey: String = "") {
        _name = State(initialValue: name)
        _privateKey = State(initialValue: privateKey)
    }

    var body: some View {
        NavigationStack {
            Form {
                Section("Tên") { TextField("id_ed25519", text: $name) }
                Section("Private key (OpenSSH/PEM)") {
                    TextEditor(text: $privateKey)
                        .font(.system(.caption, design: .monospaced))
                        .frame(minHeight: 160)
                        #if os(iOS)
                        .textInputAutocapitalization(.never)
                        .autocorrectionDisabled()
                        #endif
                }
                Section("Passphrase (nếu có)") { SecureField("passphrase", text: $passphrase) }
            }
            .formStyle(.grouped)
            .navigationTitle("Khóa mới")
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("Hủy") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("Lưu") {
                        var k = SSHKey(); k.name = name.isEmpty ? "key" : name
                        model.upsert(key: k, privateKey: privateKey, passphrase: passphrase)
                        dismiss()
                    }.disabled(privateKey.isEmpty)
                }
            }
        }
        #if os(macOS)
        .frame(minWidth: 480, minHeight: 460)
        #endif
    }
}
