// Giao diện: chế độ Sáng/Tối, bảng màu terminal, bảng màu tô cú pháp khi sửa tệp cấu hình.
// THUẦN dữ liệu + toán màu (Foundation) → test được bằng swiftc: đủ 16 màu ANSI, độ tương phản đọc được.
import Foundation

enum AppearanceMode: String, CaseIterable, Identifiable {
    case system, light, dark
    var id: String { rawValue }
    var label: String {
        switch self {
        case .system: return "Theo hệ thống"
        case .light: return "Sáng"
        case .dark: return "Tối"
        }
    }
    var icon: String {
        switch self {
        case .system: return "circle.lefthalf.filled"
        case .light: return "sun.max"
        case .dark: return "moon"
        }
    }
}

enum ColorMath {
    static func rgb(_ hex: UInt32) -> (r: Double, g: Double, b: Double) {
        (Double((hex >> 16) & 0xFF) / 255, Double((hex >> 8) & 0xFF) / 255, Double(hex & 0xFF) / 255)
    }
    /// Độ sáng tương đối (WCAG).
    static func luminance(_ hex: UInt32) -> Double {
        func lin(_ c: Double) -> Double { c <= 0.03928 ? c / 12.92 : pow((c + 0.055) / 1.055, 2.4) }
        let c = rgb(hex)
        return 0.2126 * lin(c.r) + 0.7152 * lin(c.g) + 0.0722 * lin(c.b)
    }
    /// Tỉ lệ tương phản WCAG 1…21 (≥ 4.5 đọc tốt, ≥ 3 chấp nhận cho chữ lớn/mã).
    static func contrast(_ a: UInt32, _ b: UInt32) -> Double {
        let la = luminance(a), lb = luminance(b)
        return (Swift.max(la, lb) + 0.05) / (Swift.min(la, lb) + 0.05)
    }
}

// MARK: - Terminal

struct TerminalTheme: Identifiable, Equatable {
    let id: String
    let name: String
    let background: UInt32
    let foreground: UInt32
    let cursor: UInt32
    let selection: UInt32
    /// 16 màu ANSI: 0–7 thường (đen, đỏ, lục, vàng, lam, tím, lơ, trắng), 8–15 sáng.
    let ansi: [UInt32]

    var isDark: Bool { ColorMath.luminance(background) < 0.4 }

    /// "default" = giữ nguyên giao diện terminal mặc định của app (không ghi đè gì).
    static let defaultID = "default"

    static let all: [TerminalTheme] = [
        // Khớp bảng màu mặc định của SwiftTerm (kiểu Terminal.app) để chọn lại "Mặc định" là về đúng như lúc đầu.
        // Nền/chữ/con trỏ/vùng chọn của theme này chỉ để xem trước — khi áp dụng, app giữ giá trị mặc định thật của terminal.
        TerminalTheme(id: defaultID, name: "Mặc định", background: 0x000000, foreground: 0xCBCCCD, cursor: 0xCBCCCD, selection: 0x3A3A3A,
                      ansi: [0x000000, 0xC23621, 0x25BC24, 0xADAD27, 0x492EE1, 0xD338D3, 0x33BBC8, 0xCBCCCD,
                             0x818383, 0xFC391F, 0x31E722, 0xEAEC23, 0x5833FF, 0xF935F8, 0x14F0F0, 0xE9EBEB]),
        TerminalTheme(id: "campbell", name: "Campbell (Windows Terminal)", background: 0x0C0C0C, foreground: 0xCCCCCC, cursor: 0xFFFFFF, selection: 0x3A3A3A,
                      ansi: [0x0C0C0C, 0xC50F1F, 0x13A10E, 0xC19C00, 0x0037DA, 0x881798, 0x3A96DD, 0xCCCCCC,
                             0x767676, 0xE74856, 0x16C60C, 0xF9F1A5, 0x3B78FF, 0xB4009E, 0x61D6D6, 0xF2F2F2]),
        TerminalTheme(id: "dracula", name: "Dracula", background: 0x282A36, foreground: 0xF8F8F2, cursor: 0xF8F8F2, selection: 0x44475A,
                      ansi: [0x21222C, 0xFF5555, 0x50FA7B, 0xF1FA8C, 0xBD93F9, 0xFF79C6, 0x8BE9FD, 0xF8F8F2,
                             0x6272A4, 0xFF6E6E, 0x69FF94, 0xFFFFA5, 0xD6ACFF, 0xFF92DF, 0xA4FFFF, 0xFFFFFF]),
        TerminalTheme(id: "solarized-dark", name: "Solarized Dark", background: 0x002B36, foreground: 0x839496, cursor: 0x93A1A1, selection: 0x073642,
                      ansi: [0x073642, 0xDC322F, 0x859900, 0xB58900, 0x268BD2, 0xD33682, 0x2AA198, 0xEEE8D5,
                             0x586E75, 0xCB4B16, 0x859900, 0xB58900, 0x268BD2, 0x6C71C4, 0x2AA198, 0xFDF6E3]),
        TerminalTheme(id: "solarized-light", name: "Solarized Light", background: 0xFDF6E3, foreground: 0x586E75, cursor: 0x586E75, selection: 0xEEE8D5,
                      ansi: [0x073642, 0xDC322F, 0x859900, 0xB58900, 0x268BD2, 0xD33682, 0x2AA198, 0xEEE8D5,
                             0x002B36, 0xCB4B16, 0x586E75, 0x657B83, 0x839496, 0x6C71C4, 0x93A1A1, 0xFDF6E3]),
        TerminalTheme(id: "one-dark", name: "One Dark", background: 0x282C34, foreground: 0xABB2BF, cursor: 0x528BFF, selection: 0x3E4451,
                      ansi: [0x282C34, 0xE06C75, 0x98C379, 0xE5C07B, 0x61AFEF, 0xC678DD, 0x56B6C2, 0xABB2BF,
                             0x5C6370, 0xE06C75, 0x98C379, 0xE5C07B, 0x61AFEF, 0xC678DD, 0x56B6C2, 0xFFFFFF]),
        TerminalTheme(id: "nord", name: "Nord", background: 0x2E3440, foreground: 0xD8DEE9, cursor: 0xD8DEE9, selection: 0x434C5E,
                      ansi: [0x3B4252, 0xBF616A, 0xA3BE8C, 0xEBCB8B, 0x81A1C1, 0xB48EAD, 0x88C0D0, 0xE5E9F0,
                             0x4C566A, 0xBF616A, 0xA3BE8C, 0xEBCB8B, 0x81A1C1, 0xB48EAD, 0x8FBCBB, 0xECEFF4]),
        TerminalTheme(id: "gruvbox-dark", name: "Gruvbox Dark", background: 0x282828, foreground: 0xEBDBB2, cursor: 0xEBDBB2, selection: 0x504945,
                      ansi: [0x282828, 0xCC241D, 0x98971A, 0xD79921, 0x458588, 0xB16286, 0x689D6A, 0xA89984,
                             0x928374, 0xFB4934, 0xB8BB26, 0xFABD2F, 0x83A598, 0xD3869B, 0x8EC07C, 0xEBDBB2]),
        TerminalTheme(id: "tomorrow-night", name: "Tomorrow Night", background: 0x1D1F21, foreground: 0xC5C8C6, cursor: 0xAEAFAD, selection: 0x373B41,
                      ansi: [0x1D1F21, 0xCC6666, 0xB5BD68, 0xF0C674, 0x81A2BE, 0xB294BB, 0x8ABEB7, 0xC5C8C6,
                             0x969896, 0xCC6666, 0xB5BD68, 0xF0C674, 0x81A2BE, 0xB294BB, 0x8ABEB7, 0xFFFFFF]),
    ]

    static func find(_ id: String) -> TerminalTheme { all.first { $0.id == id } ?? all[0] }
}

// MARK: - Tô cú pháp (sửa tệp cấu hình)

struct SyntaxTheme: Identifiable, Equatable {
    let id: String
    let name: String
    /// nil = dùng màu hệ thống (tự đổi theo Sáng/Tối).
    let light: [TokenKind: UInt32]?
    let dark: [TokenKind: UInt32]?

    static let defaultID = "system"

    func colors(dark isDark: Bool) -> [TokenKind: UInt32]? { isDark ? dark : light }

    static func == (a: SyntaxTheme, b: SyntaxTheme) -> Bool { a.id == b.id }

    private static func t(_ comment: UInt32, _ key: UInt32, _ string: UInt32, _ number: UInt32, _ keyword: UInt32, _ section: UInt32, _ anchor: UInt32) -> [TokenKind: UInt32] {
        [.comment: comment, .key: key, .string: string, .number: number, .keyword: keyword, .section: section, .anchor: anchor]
    }

    static let all: [SyntaxTheme] = [
        SyntaxTheme(id: defaultID, name: "Mặc định (màu hệ thống)", light: nil, dark: nil),
        SyntaxTheme(id: "github", name: "GitHub",
                    light: t(0x6E7781, 0x116329, 0x0A3069, 0x0550AE, 0xCF222E, 0x8250DF, 0x953800),
                    dark: t(0x8B949E, 0x7EE787, 0xA5D6FF, 0x79C0FF, 0xFF7B72, 0xD2A8FF, 0xFFA657)),
        SyntaxTheme(id: "solarized", name: "Solarized",
                    light: t(0x6C7C80, 0x1F6FA8, 0x1E7F78, 0xC02870, 0x6B7A00, 0x946C00, 0xB5400F),
                    dark: t(0x6E8A92, 0x268BD2, 0x2AA198, 0xD33682, 0x859900, 0xB58900, 0xCB4B16)),
        SyntaxTheme(id: "dracula", name: "Dracula",
                    light: t(0x6272A4, 0x0A7E96, 0x7A6F00, 0x7B4FD6, 0xC2318B, 0x1F8A3F, 0xB35F00),
                    dark: t(0x7A88B8, 0x8BE9FD, 0xF1FA8C, 0xBD93F9, 0xFF79C6, 0x50FA7B, 0xFFB86C)),
        SyntaxTheme(id: "one", name: "One (Atom)",
                    light: t(0x7B7C83, 0xC4392B, 0x3F8A3E, 0x986801, 0xA626A4, 0x3D6FE0, 0x016F9E),
                    dark: t(0x848A96, 0xE06C75, 0x98C379, 0xD19A66, 0xC678DD, 0x61AFEF, 0x56B6C2)),
        SyntaxTheme(id: "nord", name: "Nord",
                    light: t(0x6B7791, 0x2F7192, 0x587A3F, 0x86598A, 0x4F74A3, 0x9A7208, 0xAB5A3B),
                    dark: t(0x7A869F, 0x88C0D0, 0xA3BE8C, 0xB48EAD, 0x81A1C1, 0xEBCB8B, 0xD08770)),
    ]

    static func find(_ id: String) -> SyntaxTheme { all.first { $0.id == id } ?? all[0] }
}

// MARK: - Cài đặt đã lưu

/// Giá trị cài đặt giao diện lưu trong UserDefaults (khóa dùng chung cho @AppStorage).
enum ThemeKeys {
    static let appearance = "tressh.theme.appearance"
    static let terminal = "tressh.theme.terminal"
    static let syntax = "tressh.theme.syntax"
}
