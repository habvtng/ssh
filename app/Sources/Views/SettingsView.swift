// Cài đặt giao diện: chế độ Sáng/Tối/Theo hệ thống, bảng màu terminal, bảng màu tô cú pháp khi sửa tệp cấu hình.
// Chọn là áp dụng ngay (terminal đang mở đổi màu tại chỗ, không mất phiên) và được nhớ cho lần mở sau.
import SwiftUI

extension AppearanceMode {
    var colorScheme: ColorScheme? {
        switch self {
        case .system: return nil
        case .light: return .light
        case .dark: return .dark
        }
    }
}

extension SwiftUI.Color {
    init(hex: UInt32) {
        let c = ColorMath.rgb(hex)
        self.init(.sRGB, red: c.r, green: c.g, blue: c.b, opacity: 1)
    }
}

/// Xem trước bảng màu terminal: vài dòng thật + 16 ô màu ANSI.
struct TerminalThemePreview: View {
    let t: TerminalTheme

    var body: some View {
        let fg = SwiftUI.Color(hex: t.foreground)
        func c(_ i: Int) -> SwiftUI.Color { SwiftUI.Color(hex: t.ansi[i]) }
        return VStack(alignment: .leading, spacing: 3) {
            (Text("tre@web01").foregroundStyle(c(10)) + Text(":").foregroundStyle(fg) + Text("~/app").foregroundStyle(c(12)) + Text("$ ls -la").foregroundStyle(fg))
            (Text("drwxr-xr-x ").foregroundStyle(c(4)) + Text("config  ").foregroundStyle(c(12)) + Text("error ").foregroundStyle(c(9)) + Text("warn ").foregroundStyle(c(11)) + Text("ok").foregroundStyle(c(2)))
            HStack(spacing: 2) {
                ForEach(0..<16, id: \.self) { i in
                    RoundedRectangle(cornerRadius: 2).fill(c(i)).frame(width: 12, height: 8)
                }
            }
            .padding(.top, 2)
        }
        .font(.system(size: 11, design: .monospaced))
        .lineLimit(1)
        .padding(8)
        .frame(width: 236, alignment: .leading)
        .background(SwiftUI.Color(hex: t.background), in: RoundedRectangle(cornerRadius: 8))
        .overlay(RoundedRectangle(cornerRadius: 8).stroke(.quaternary))
    }
}

/// Xem trước bảng màu tô cú pháp (đúng theo chế độ Sáng/Tối đang dùng).
struct SyntaxThemePreview: View {
    let theme: SyntaxTheme
    @Environment(\.colorScheme) private var scheme

    private func col(_ k: TokenKind) -> SwiftUI.Color {
        if let m = theme.colors(dark: scheme == .dark), let h = m[k] { return SwiftUI.Color(hex: h) }
        switch k {   // giống bảng màu hệ thống của trình sửa tệp
        case .comment: return .secondary
        case .key: return .teal
        case .string: return .green
        case .number: return .orange
        case .keyword: return .purple
        case .section: return .indigo
        case .anchor: return .pink
        case .secret: return .primary
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 2) {
            Text("# cấu hình ứng dụng").foregroundStyle(col(.comment))
            Text("server:").foregroundStyle(col(.key))
            (Text("  name: ").foregroundStyle(col(.key)) + Text("\"tre360\"").foregroundStyle(col(.string)))
            (Text("  port: ").foregroundStyle(col(.key)) + Text("8080").foregroundStyle(col(.number)))
            (Text("  debug: ").foregroundStyle(col(.key)) + Text("true").foregroundStyle(col(.keyword)))
            (Text("  base: ").foregroundStyle(col(.key)) + Text("&shared").foregroundStyle(col(.anchor)))
            Text("[database]").foregroundStyle(col(.section))
        }
        .font(.system(size: 11, design: .monospaced))
        .lineLimit(1)
        .padding(8)
        .frame(width: 236, alignment: .leading)
        .background(.background, in: RoundedRectangle(cornerRadius: 8))
        .overlay(RoundedRectangle(cornerRadius: 8).stroke(.quaternary))
    }
}

struct SettingsView: View {
    @Environment(AppModel.self) private var model

    private func choice<P: View>(_ title: String, selected: Bool, action: @escaping () -> Void, @ViewBuilder preview: () -> P) -> some View {
        Button(action: action) {
            HStack(alignment: .center, spacing: 12) {
                VStack(alignment: .leading, spacing: 6) {
                    Text(title).fontWeight(.medium)
                    preview()
                }
                Spacer(minLength: 8)
                if selected { Image(systemName: "checkmark.circle.fill").foregroundStyle(.tint).imageScale(.large) }
            }
            .padding(.vertical, 4)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }

    var body: some View {
        Form {
            Section("Giao diện ứng dụng") {
                Picker("Chế độ", selection: Binding(get: { model.appearance }, set: { model.setAppearance($0) })) {
                    ForEach(AppearanceMode.allCases) { Label($0.label, systemImage: $0.icon).tag($0) }
                }
                .pickerStyle(.segmented)
                Text("“Theo hệ thống” tự đổi Sáng/Tối theo cài đặt máy.").font(.caption).foregroundStyle(.secondary)
            }

            Section("Bảng màu terminal") {
                ForEach(TerminalTheme.all) { t in
                    choice(t.name, selected: model.terminalThemeID == t.id, action: { model.setTerminalTheme(t.id) }) {
                        TerminalThemePreview(t: t)
                    }
                }
                Text("Áp dụng ngay cho các phiên terminal đang mở; không làm mất phiên.").font(.caption).foregroundStyle(.secondary)
            }

            Section("Màu tô cú pháp khi sửa tệp cấu hình") {
                ForEach(SyntaxTheme.all) { th in
                    choice(th.name, selected: model.syntaxThemeID == th.id, action: { model.setSyntaxTheme(th.id) }) {
                        SyntaxThemePreview(theme: th)
                    }
                }
                Text("Dùng cho JSON, YAML, .env, INI, TOML. Mỗi bảng có phiên bản riêng cho nền sáng và nền tối.").font(.caption).foregroundStyle(.secondary)
            }

            #if os(macOS)
            Section("Cập nhật") {
                LabeledContent("Phiên bản đang dùng", value: model.updates.currentVersion)
                Toggle("Tự kiểm tra bản mới (mỗi ngày một lần)", isOn: Binding(get: { model.updates.autoCheck }, set: { model.updates.setAutoCheck($0) }))
                HStack {
                    Button("Kiểm tra ngay") { Task { await model.updates.check(manual: true) } }
                        .disabled(model.updates.checking)
                    if model.updates.checking { ProgressView().controlSize(.small) }
                    Text(model.updates.status).font(.caption).foregroundStyle(.secondary)
                }
                Text("Hỏi GitHub (api.github.com) danh sách bản phát hành; không gửi thông tin máy chủ hay tài khoản. App chỉ mở link tải, không tự cài.")
                    .font(.caption).foregroundStyle(.secondary)
            }
            #endif
        }
        .formStyle(.grouped)
        .navigationTitle("Cài đặt")
    }
}
