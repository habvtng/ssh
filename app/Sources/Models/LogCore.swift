// Lõi theo dõi log file qua SSH (thuần logic, không UI) — port từ bản Windows (Logs/LogCore.cs).
import Foundation

enum LogLevel: Sendable { case normal, debug, warn, error }

enum LogCommand {
    static let maxInitial = 100_000

    /// Bọc chuỗi trong nháy đơn, an toàn với MỌI ký tự (kể cả ' " $ ` \ ; & | và khoảng trắng).
    static func quote(_ s: String) -> String { "'" + s.replacingOccurrences(of: "'", with: "'\\''") + "'" }

    // "~" và "~/x": shell KHÔNG bung ~ trong nháy nên phải thay bằng "$HOME" đặt ngoài nháy.
    private static func pathExpr(_ path: String) -> String {
        if path == "~" { return "\"$HOME\"" }
        if path.hasPrefix("~/") { return "\"$HOME\"/" + quote(String(path.dropFirst(2))) }
        return quote(path)
    }

    /// Dựng lệnh chạy trên server. Ném lỗi với đường dẫn / số dòng không hợp lệ.
    static func build(path: String, initialLines: Int) throws -> String {
        let p = path.trimmingCharacters(in: .whitespaces)
        if p.isEmpty { throw LogError.invalid("Chưa nhập đường dẫn file log.") }
        if p.contains("\n") || p.contains("\r") || p.contains("\0") { throw LogError.invalid("Đường dẫn không được chứa ký tự xuống dòng.") }
        if p.utf8.count > 4096 { throw LogError.invalid("Đường dẫn quá dài.") }
        if initialLines < 0 || initialLines > maxInitial { throw LogError.invalid("Số dòng ban đầu phải từ 0 đến \(maxInitial).") }
        // `--` chặn đường dẫn bắt đầu bằng '-' bị hiểu thành tùy chọn của tail
        return wrapFollow("tail -n \(initialLines) -F -- \(pathExpr(p)) 2>&1")
    }

    /// Bọc MỘT lệnh "theo dõi liên tục" sao cho kênh SSH đóng thì lệnh đó cũng bị kill — chống tiến trình mồ côi.
    /// Kênh không có PTY nên `tail -F` của file log im lặng sẽ KHÔNG BAO GIỜ tự chết khi mất kết nối (chỉ chết khi ghi ra và dính SIGPIPE).
    /// Chạy tail nền, để `cat` giữ stdin của kênh: kênh đóng → cat nhận EOF → kill tail.
    static func wrapFollow(_ followCommand: String) -> String {
        let script = [followCommand + " &", "TP=$!", "cat >/dev/null", "kill $TP 2>/dev/null", ""].joined(separator: "\n")
        return "sh -c " + quote(script)
    }
}

enum LogError: LocalizedError {
    case invalid(String)
    var errorDescription: String? { if case .invalid(let m) = self { return m }; return nil }
}

enum LogLevels {
    // \b = ranh giới từ → "errors"/"terror" KHÔNG khớp "error"; nginx "[error]", logfmt "level=error" khớp.
    private static let err = try! NSRegularExpression(pattern: #"\b(error|err|fatal|crit(ical)?|severe|panic|emerg(ency)?|alert|exception|traceback)\b|\bHTTP/\d(\.\d)?"\s+5\d\d\b"#, options: .caseInsensitive)
    private static let warn = try! NSRegularExpression(pattern: #"\b(warn(ing)?|wrn|failed|failure|denied|refused|timeout|timed out)\b|\bHTTP/\d(\.\d)?"\s+4\d\d\b"#, options: .caseInsensitive)
    private static let dbg = try! NSRegularExpression(pattern: #"\b(debug|trace|verbose)\b"#, options: .caseInsensitive)

    private static func hit(_ r: NSRegularExpression, _ s: String) -> Bool {
        r.firstMatch(in: s, range: NSRange(s.startIndex..., in: s)) != nil
    }

    static func detect(_ line: String) -> LogLevel {
        if line.isEmpty { return .normal }
        if hit(err, line) { return .error }
        if hit(warn, line) { return .warn }
        if hit(dbg, line) { return .debug }
        return .normal
    }
}

/// Gộp các mẩu byte (có thể cắt giữa dòng, giữa ký tự UTF-8 nhiều byte) thành từng dòng hoàn chỉnh.
struct LineSplitter {
    private var pending = Data()

    mutating func feed(_ chunk: Data) -> [String] {
        pending.append(chunk)
        var lines: [String] = []
        while let nl = pending.firstIndex(of: 0x0A) {
            var lineData = pending[pending.startIndex..<nl]
            if lineData.last == 0x0D { lineData = lineData.dropLast() }       // CRLF
            lines.append(String(decoding: lineData, as: UTF8.self))
            pending = Data(pending[pending.index(after: nl)...])
        }
        // Dòng chưa kết thúc mà dài bất thường (không có \n) → cắt để không phình bộ nhớ.
        if pending.count > 1 << 20 { lines.append(String(decoding: pending, as: UTF8.self)); pending = Data() }
        return lines
    }

    mutating func flush() -> String? {
        defer { pending = Data() }
        return pending.isEmpty ? nil : String(decoding: pending, as: UTF8.self)
    }
}

struct LogLine: Identifiable, Sendable {
    let id: Int
    let text: String
    let level: LogLevel
}

enum LevelFilter: String, CaseIterable, Identifiable, Sendable {
    case all = "Mọi mức", warnUp = "Cảnh báo trở lên", errorOnly = "Chỉ lỗi"
    var id: String { rawValue }
    func allows(_ l: LogLevel) -> Bool {
        switch self {
        case .all: return true
        case .warnUp: return l == .warn || l == .error
        case .errorOnly: return l == .error
        }
    }
}
