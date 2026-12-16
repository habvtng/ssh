// Lõi sửa tệp cấu hình (JSON / YAML / .env / INI / TOML): nhận dạng định dạng, kiểm tra cú pháp, định dạng JSON,
// phân đoạn để tô màu, và các thao tác soạn thảo (thụt lề, chú thích, tự thụt lề khi xuống dòng).
// THUẦN logic (Foundation, không UI) → test được bằng swiftc. Mọi offset/range đều tính theo UTF-16 (khớp NSRange / NSTextView).
import Foundation

// MARK: - Định dạng

enum ConfigFormat: String, CaseIterable, Identifiable {
    case json, yaml, env, ini, toml, plain
    var id: String { rawValue }

    var label: String {
        switch self {
        case .json: return "JSON"
        case .yaml: return "YAML"
        case .env: return ".env"
        case .ini: return "INI / conf"
        case .toml: return "TOML"
        case .plain: return "Văn bản"
        }
    }
    /// Tiền tố chú thích một dòng (nil = định dạng không có chú thích).
    var commentPrefix: String? {
        switch self {
        case .yaml, .env, .ini, .toml: return "#"
        case .json, .plain: return nil
        }
    }
    /// Một cấp thụt lề mặc định. Văn bản thường dùng Tab thật (Makefile, mã nguồn…); các định dạng cấu hình dùng dấu cách
    /// (YAML CẤM Tab).
    var defaultIndent: String { self == .plain ? "\t" : "  " }

    static func detect(filename: String) -> ConfigFormat {
        let n = (filename as NSString).lastPathComponent.lowercased()
        if n == ".env" || n == "env" || n.hasPrefix(".env.") || n.hasSuffix(".env") { return .env }
        switch (n as NSString).pathExtension {
        case "json", "jsonc", "json5", "geojson", "webmanifest": return .json
        case "yml", "yaml": return .yaml
        case "toml": return .toml
        case "ini", "conf", "cfg", "cnf", "properties", "service", "socket", "timer", "desktop", "editorconfig": return .ini
        default: break
        }
        if [".babelrc", ".eslintrc", ".prettierrc", ".stylelintrc"].contains(n) { return .json }
        if [".gitconfig", ".editorconfig", "my.cnf", "php.ini"].contains(n) { return .ini }
        return .plain
    }

    /// Tệp không đuôi: nhìn nội dung để đoán (chỉ nhận JSON khi bắt đầu bằng { hoặc [ và thật sự đọc được).
    static func sniff(text: String) -> ConfigFormat {
        let t = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if (t.hasPrefix("{") || t.hasPrefix("[")), JSONTool.check(text, allowComments: false).allSatisfy({ $0.severity != .error }) { return .json }
        if t.hasPrefix("---") { return .yaml }
        return .plain
    }

    /// JSON cho phép chú thích // và /* */ (jsonc, tsconfig, eslintrc, VS Code settings…) — không báo là cảnh báo.
    static func allowsJSONComments(filename: String) -> Bool {
        let n = (filename as NSString).lastPathComponent.lowercased()
        let ext = (n as NSString).pathExtension
        if ext == "jsonc" || ext == "json5" { return true }
        for p in ["tsconfig", "jsconfig", ".eslintrc", ".babelrc", ".prettierrc", ".stylelintrc"] where n.hasPrefix(p) { return true }
        return ["settings.json", "launch.json", "tasks.json", "devcontainer.json", "extensions.json"].contains(n)
    }
}

// MARK: - Vấn đề (lỗi / cảnh báo)

struct ConfigIssue: Equatable, Identifiable {
    enum Severity { case error, warning }
    let line: Int       // 1-based
    let column: Int     // 1-based (đơn vị UTF-16)
    let offset: Int
    let length: Int
    let message: String
    let severity: Severity
    var id: String { "\(offset):\(length):\(message)" }
    var text: String { "Dòng \(line), cột \(column): \(message)" }
}

/// Chỉ mục đầu dòng để đổi offset ↔ (dòng, cột) nhanh (tìm nhị phân).
struct LineIndex {
    private(set) var starts: [Int] = [0]
    init(_ u: [UInt16]) {
        for (i, c) in u.enumerated() where c == 0x0A { starts.append(i + 1) }
    }
    init(_ s: String) { self.init(Array(s.utf16)) }
    var lineCount: Int { starts.count }
    func lineCol(_ offset: Int) -> (line: Int, col: Int) {
        var lo = 0, hi = starts.count - 1
        while lo < hi {
            let mid = (lo + hi + 1) / 2
            if starts[mid] <= offset { lo = mid } else { hi = mid - 1 }
        }
        return (lo + 1, offset - starts[lo] + 1)
    }
    /// Offset đầu dòng (1-based), kẹp vào phạm vi hợp lệ.
    func offset(ofLine line: Int) -> Int { starts[Swift.max(0, Swift.min(line - 1, starts.count - 1))] }
    func issue(_ offset: Int, _ length: Int, _ message: String, _ sev: ConfigIssue.Severity) -> ConfigIssue {
        let lc = lineCol(offset)
        return ConfigIssue(line: lc.line, column: lc.col, offset: offset, length: length, message: message, severity: sev)
    }
}

// MARK: - JSON

private struct JSONScan {
    struct Fail: Error { let offset: Int; let length: Int; let message: String }

    let u: [UInt16]
    let comments: Bool
    let emit: Bool
    let pretty: Bool
    let unit: [UInt16]
    var i = 0
    var out: [UInt16] = []
    var firstComment: Int?
    var trailingComma: Int?

    init(_ text: String, comments: Bool, emit: Bool, pretty: Bool, unit: String) {
        u = Array(text.utf16); self.comments = comments; self.emit = emit; self.pretty = pretty; self.unit = Array(unit.utf16)
        if emit { out.reserveCapacity(u.count + u.count / 4) }
    }

    mutating func put(_ s: String) { if emit { out.append(contentsOf: s.utf16) } }
    mutating func putRange(_ a: Int, _ b: Int) { if emit { out.append(contentsOf: u[a..<b]) } }
    mutating func newline(_ depth: Int) {
        guard emit, pretty else { return }
        out.append(0x0A)
        for _ in 0..<depth { out.append(contentsOf: unit) }
    }

    mutating func skipWS() throws {
        while i < u.count {
            let c = u[i]
            if c == 0x20 || c == 0x09 || c == 0x0A || c == 0x0D { i += 1; continue }
            if c == 0x2F, i + 1 < u.count, u[i + 1] == 0x2F || u[i + 1] == 0x2A {
                let start = i
                if firstComment == nil { firstComment = start }
                if u[i + 1] == 0x2F {
                    while i < u.count, u[i] != 0x0A { i += 1 }
                } else {
                    i += 2
                    var closed = false
                    while i + 1 < u.count {
                        if u[i] == 0x2A, u[i + 1] == 0x2F { i += 2; closed = true; break }
                        i += 1
                    }
                    if !closed { throw Fail(offset: start, length: 2, message: "Chú thích /* chưa được đóng bằng */") }
                }
                continue
            }
            break
        }
    }

    func isIdent(_ c: UInt16) -> Bool { (c >= 0x30 && c <= 0x39) || (c >= 0x41 && c <= 0x5A) || (c >= 0x61 && c <= 0x7A) || c == 0x5F || c == 0x24 }

    mutating func literal(_ w: String) -> Bool {
        let a = Array(w.utf16)
        guard i + a.count <= u.count, Array(u[i..<(i + a.count)]) == a else { return false }
        if i + a.count < u.count, isIdent(u[i + a.count]) { return false }
        putRange(i, i + a.count); i += a.count
        return true
    }

    mutating func value(_ depth: Int) throws {
        if depth > 512 { throw Fail(offset: i, length: 1, message: "Lồng quá sâu (>512 cấp)") }
        try skipWS()
        guard i < u.count else { throw Fail(offset: u.count, length: 0, message: "Tệp kết thúc đột ngột — thiếu một giá trị") }
        let c = u[i]
        switch c {
        case 0x7B: try object(depth)
        case 0x5B: try array(depth)
        case 0x22: try string()
        case 0x2D, 0x30...0x39: try number()
        default:
            if literal("true") || literal("false") || literal("null") { return }
            if c == 0x27 { throw Fail(offset: i, length: 1, message: "JSON dùng dấu \" cho chuỗi, không dùng dấu '") }
            if isIdent(c) { throw Fail(offset: i, length: 1, message: "Giá trị chữ phải đặt trong dấu \"…\" (chỉ true, false, null được viết trần)") }
            throw Fail(offset: i, length: 1, message: "Ký tự không hợp lệ ở vị trí cần một giá trị")
        }
    }

    mutating func string() throws {
        let start = i
        i += 1
        while i < u.count {
            let c = u[i]
            if c == 0x22 { i += 1; putRange(start, i); return }
            if c == 0x5C {
                guard i + 1 < u.count else { break }
                let e = u[i + 1]
                if e == 0x75 {   // \uXXXX
                    var k = 0
                    while k < 4 {
                        let p = i + 2 + k
                        guard p < u.count, isHex(u[p]) else { throw Fail(offset: i, length: 2 + Swift.min(k, 4), message: "\\u phải theo sau bởi đúng 4 chữ số hex") }
                        k += 1
                    }
                    i += 6; continue
                }
                guard [0x22, 0x5C, 0x2F, 0x62, 0x66, 0x6E, 0x72, 0x74].contains(e) else {
                    throw Fail(offset: i, length: 2, message: "Ký tự escape không hợp lệ (chỉ \\\" \\\\ \\/ \\b \\f \\n \\r \\t \\uXXXX)")
                }
                i += 2; continue
            }
            if c < 0x20 { throw Fail(offset: start, length: i - start, message: "Chuỗi bị xuống dòng/ký tự điều khiển — dùng \\n, hoặc thiếu dấu \" đóng chuỗi") }
            i += 1
        }
        throw Fail(offset: start, length: 1, message: "Chuỗi chưa được đóng bằng dấu \"")
    }

    func isHex(_ c: UInt16) -> Bool { (c >= 0x30 && c <= 0x39) || (c >= 0x41 && c <= 0x46) || (c >= 0x61 && c <= 0x66) }
    func isDigit(_ c: UInt16) -> Bool { c >= 0x30 && c <= 0x39 }

    mutating func number() throws {
        let start = i
        if u[i] == 0x2D { i += 1 }
        guard i < u.count, isDigit(u[i]) else { throw Fail(offset: start, length: 1, message: "Số không hợp lệ (sau dấu - phải là chữ số)") }
        if u[i] == 0x30 {
            i += 1
            if i < u.count, isDigit(u[i]) { throw Fail(offset: start, length: i - start + 1, message: "Số không được bắt đầu bằng 0 (vd 01)") }
        } else { while i < u.count, isDigit(u[i]) { i += 1 } }
        if i < u.count, u[i] == 0x2E {
            i += 1
            guard i < u.count, isDigit(u[i]) else { throw Fail(offset: start, length: i - start, message: "Số không hợp lệ (thiếu chữ số sau dấu .)") }
            while i < u.count, isDigit(u[i]) { i += 1 }
        }
        if i < u.count, u[i] == 0x65 || u[i] == 0x45 {
            i += 1
            if i < u.count, u[i] == 0x2B || u[i] == 0x2D { i += 1 }
            guard i < u.count, isDigit(u[i]) else { throw Fail(offset: start, length: i - start, message: "Số không hợp lệ (thiếu chữ số ở phần mũ)") }
            while i < u.count, isDigit(u[i]) { i += 1 }
        }
        putRange(start, i)
    }

    mutating func object(_ depth: Int) throws {
        let open = i
        i += 1
        try skipWS()
        if i < u.count, u[i] == 0x7D { i += 1; put("{}"); return }
        put("{")
        var first = true
        while true {
            try skipWS()
            guard i < u.count else { throw Fail(offset: open, length: 1, message: "Thiếu } để đóng { mở ở đây") }
            if u[i] != 0x22 {
                if isIdent(u[i]) { throw Fail(offset: i, length: 1, message: "Khóa phải đặt trong dấu \"…\"") }
                throw Fail(offset: i, length: 1, message: "Cần một khóa dạng chuỗi \"…\" ở đây")
            }
            if !first { put(",") }
            first = false
            newline(depth + 1)
            try string()
            try skipWS()
            guard i < u.count, u[i] == 0x3A else { throw Fail(offset: Swift.min(i, u.count), length: 1, message: "Thiếu dấu : sau khóa") }
            i += 1
            put(pretty ? ": " : ":")
            try value(depth + 1)
            try skipWS()
            guard i < u.count else { throw Fail(offset: open, length: 1, message: "Thiếu } để đóng { mở ở đây") }
            if u[i] == 0x2C {
                let comma = i
                i += 1
                try skipWS()
                if i < u.count, u[i] == 0x7D {
                    if !comments { throw Fail(offset: comma, length: 1, message: "Dấu , thừa ở cuối (JSON không cho phép)") }
                    trailingComma = comma; i += 1; break
                }
                continue
            }
            if u[i] == 0x7D { i += 1; break }
            throw Fail(offset: i, length: 1, message: "Thiếu dấu , hoặc } ở đây")
        }
        newline(depth); put("}")
    }

    mutating func array(_ depth: Int) throws {
        let open = i
        i += 1
        try skipWS()
        if i < u.count, u[i] == 0x5D { i += 1; put("[]"); return }
        put("[")
        var first = true
        while true {
            try skipWS()
            guard i < u.count else { throw Fail(offset: open, length: 1, message: "Thiếu ] để đóng [ mở ở đây") }
            if !first { put(",") }
            first = false
            newline(depth + 1)
            try value(depth + 1)
            try skipWS()
            guard i < u.count else { throw Fail(offset: open, length: 1, message: "Thiếu ] để đóng [ mở ở đây") }
            if u[i] == 0x2C {
                let comma = i
                i += 1
                try skipWS()
                if i < u.count, u[i] == 0x5D {
                    if !comments { throw Fail(offset: comma, length: 1, message: "Dấu , thừa ở cuối (JSON không cho phép)") }
                    trailingComma = comma; i += 1; break
                }
                continue
            }
            if u[i] == 0x5D { i += 1; break }
            throw Fail(offset: i, length: 1, message: "Thiếu dấu , hoặc ] ở đây")
        }
        newline(depth); put("]")
    }

    mutating func document() throws {
        try value(0)
        try skipWS()
        if i < u.count { throw Fail(offset: i, length: 1, message: "Có nội dung thừa sau giá trị JSON") }
    }
}

enum JSONTool {
    /// Kiểm tra cú pháp. Tệp trống → không báo gì (tệp mới tạo).
    static func check(_ text: String, allowComments: Bool) -> [ConfigIssue] {
        if text.allSatisfy({ $0.isWhitespace }) { return [] }
        var s = JSONScan(text, comments: allowComments, emit: false, pretty: false, unit: "")
        let idx = LineIndex(s.u)
        do {
            try s.document()
            var out: [ConfigIssue] = []
            if !allowComments, let c = s.firstComment { out.append(idx.issue(c, 2, "JSON chuẩn không cho phép chú thích (// hoặc /* */) — nhiều chương trình sẽ từ chối tệp này", .warning)) }
            return out
        } catch let f as JSONScan.Fail {
            return [idx.issue(f.offset, f.length, f.message, .error)]
        } catch { return [] }
    }

    enum FormatFailure: Error { case issue(ConfigIssue), hasComments(ConfigIssue) }

    /// Định dạng lại, GIỮ NGUYÊN thứ tự khóa và nguyên văn các số (không đi qua Double nên 1.0, 12345678901234567890 không đổi).
    /// Tệp có chú thích bị từ chối vì định dạng lại sẽ làm mất chú thích.
    static func format(_ text: String, indent: String, minify: Bool = false) -> Result<String, FormatFailure> {
        var s = JSONScan(text, comments: false, emit: true, pretty: !minify, unit: indent)
        let idx = LineIndex(s.u)
        do {
            try s.document()
            if let c = s.firstComment {
                return .failure(.hasComments(idx.issue(c, 2, "Tệp có chú thích — định dạng tự động sẽ làm mất chú thích nên không thực hiện", .warning)))
            }
            return .success(String(decoding: s.out, as: UTF16.self) + (minify ? "" : "\n"))
        } catch let f as JSONScan.Fail {
            // Có chú thích → lỗi báo ở chú thích đầu tiên chứ không phải lỗi cú pháp giả.
            var probe = JSONScan(text, comments: true, emit: false, pretty: false, unit: "")
            if (try? probe.document()) != nil, let c = probe.firstComment {
                return .failure(.hasComments(idx.issue(c, 2, "Tệp có chú thích — định dạng tự động sẽ làm mất chú thích nên không thực hiện", .warning)))
            }
            return .failure(.issue(idx.issue(f.offset, f.length, f.message, .error)))
        } catch { return .failure(.issue(idx.issue(0, 0, "Lỗi không xác định", .error))) }
    }
}

// MARK: - Dòng

struct TextLine { let range: NSRange; let text: String }

enum Lines {
    /// Tách dòng theo \n (range KHÔNG gồm ký tự xuống dòng).
    static func split(_ text: String) -> [TextLine] {
        let ns = text as NSString
        var out: [TextLine] = []
        var loc = 0
        while loc <= ns.length {
            var end = loc
            while end < ns.length, ns.character(at: end) != 0x0A { end += 1 }
            let r = NSRange(location: loc, length: end - loc)
            out.append(TextLine(range: r, text: ns.substring(with: r)))
            if end >= ns.length { break }
            loc = end + 1
        }
        return out
    }
}

// MARK: - Kiểm tra YAML / .env

enum ConfigLint {
    static func check(_ text: String, format: ConfigFormat, filename: String = "") -> [ConfigIssue] {
        switch format {
        case .json: return JSONTool.check(text, allowComments: ConfigFormat.allowsJSONComments(filename: filename))
        case .yaml: return lintYAML(text)
        case .env: return lintEnv(text)
        case .ini, .toml, .plain: return []
        }
    }

    /// Bỏ phần chú thích " #…" nằm ngoài dấu nháy.
    static func stripComment(_ s: String) -> String {
        let u = Array(s.utf16)
        var q: UInt16 = 0
        for (i, c) in u.enumerated() {
            if q != 0 { if c == q { q = 0 }; continue }
            if c == 0x22 || c == 0x27 { q = c; continue }
            if c == 0x23, i == 0 || u[i - 1] == 0x20 || u[i - 1] == 0x09 { return String(decoding: u[0..<i], as: UTF16.self) }
        }
        return s
    }

    /// Tách "khóa: giá trị" của YAML. Trả (khóa, vị trí UTF-16 của dấu : trong chuỗi, độ dài khóa tính từ start).
    static func splitYAMLKey(_ rest: String) -> (key: String, keyStart: Int, keyLen: Int, colon: Int)? {
        let u = Array(rest.utf16)
        guard let f = u.first else { return nil }
        if f == 0x5B || f == 0x7B || f == 0x23 || f == 0x7C || f == 0x3E || f == 0x25 || f == 0x40 || f == 0x60 { return nil }
        var colon = -1
        if f == 0x22 || f == 0x27 {
            var j = 1
            while j < u.count, u[j] != f { if u[j] == 0x5C, f == 0x22 { j += 1 }; j += 1 }
            guard j < u.count else { return nil }
            var k = j + 1
            while k < u.count, u[k] == 0x20 { k += 1 }
            guard k < u.count, u[k] == 0x3A, k + 1 == u.count || u[k + 1] == 0x20 || u[k + 1] == 0x09 else { return nil }
            return (String(decoding: u[1..<j], as: UTF16.self), 1, j - 1, k)
        }
        for j in 0..<u.count where u[j] == 0x3A && (j + 1 == u.count || u[j + 1] == 0x20 || u[j + 1] == 0x09) { colon = j; break }
        guard colon > 0 else { return nil }
        // Dấu " #" trước dấu : nghĩa là cả dòng là chú thích kèm nội dung — không phải khóa.
        for j in 1..<colon where u[j] == 0x23 && u[j - 1] == 0x20 { return nil }
        var e = colon
        while e > 0, u[e - 1] == 0x20 || u[e - 1] == 0x09 { e -= 1 }
        guard e > 0 else { return nil }
        return (String(decoding: u[0..<e], as: UTF16.self), 0, e, colon)
    }

    static func bracketBalance(_ s: String) -> Int {
        var d = 0; var q: UInt16 = 0
        for c in s.utf16 {
            if q != 0 { if c == q { q = 0 }; continue }
            if c == 0x22 || c == 0x27 { q = c; continue }
            if c == 0x5B || c == 0x7B { d += 1 } else if c == 0x5D || c == 0x7D { d -= 1 }
        }
        return d
    }

    static func lintYAML(_ text: String) -> [ConfigIssue] {
        let idx = LineIndex(text)
        var issues: [ConfigIssue] = []
        var scopes: [(indent: Int, keys: Set<String>)] = []
        var blockIndent: Int?
        var flow = 0
        for l in Lines.split(text) {
            let s = l.text
            let u = Array(s.utf16)
            var lead = 0
            while lead < u.count, u[lead] == 0x20 || u[lead] == 0x09 { lead += 1 }
            let trimmed = s.trimmingCharacters(in: .whitespaces)
            if let b = blockIndent {
                if trimmed.isEmpty || lead > b { continue }
                blockIndent = nil
            }
            if trimmed.isEmpty || trimmed.hasPrefix("#") { continue }
            if u[0..<lead].contains(0x09) {
                issues.append(idx.issue(l.range.location, lead, "YAML không cho phép dùng Tab để thụt lề — hãy dùng dấu cách", .error))
            }
            if trimmed == "---" || trimmed.hasPrefix("--- ") || trimmed == "..." { scopes = []; flow = 0; continue }
            if flow > 0 { flow = Swift.max(0, flow + bracketBalance(stripComment(s))); continue }

            var col = lead
            var dashIndent = lead
            var isDash = false
            while col < u.count, u[col] == 0x2D, col + 1 == u.count || u[col + 1] == 0x20 {
                if !isDash { dashIndent = col }
                isDash = true
                col += 1
                while col < u.count, u[col] == 0x20 { col += 1 }
            }
            let rest = String(decoding: u[col...], as: UTF16.self)
            if let k = splitYAMLKey(rest) {
                if isDash {
                    while let t = scopes.last, t.indent > dashIndent { scopes.removeLast() }
                    scopes.append((col, []))
                } else {
                    while let t = scopes.last, t.indent > col { scopes.removeLast() }
                    if scopes.last?.indent != col { scopes.append((col, [])) }
                }
                if scopes[scopes.count - 1].keys.contains(k.key) {
                    issues.append(idx.issue(l.range.location + col + k.keyStart, Swift.max(k.keyLen, 1), "Khóa \"\(k.key)\" bị trùng trong cùng một khối (giá trị sau thường ghi đè giá trị trước, có công cụ báo lỗi)", .warning))
                } else { scopes[scopes.count - 1].keys.insert(k.key) }
                let afterColon = String(decoding: Array(rest.utf16)[(k.colon + 1)...], as: UTF16.self)
                let value = stripComment(afterColon).trimmingCharacters(in: .whitespaces)
                if let f = value.first {
                    if f == "|" || f == ">" { blockIndent = isDash ? dashIndent : col }
                    else if "\"'[{&*!%@`".contains(f) {
                        if f == "[" || f == "{" { flow = Swift.max(0, bracketBalance(value)) }
                    } else if value.contains(": ") || value.hasSuffix(":") {
                        issues.append(idx.issue(l.range.location + col + k.colon + 1, Swift.max(1, afterColon.utf16.count), "Giá trị chứa \": \" nên YAML đọc sai — hãy đặt cả giá trị trong dấu \"…\"", .warning))
                    }
                }
            } else {
                let body = stripComment(rest).trimmingCharacters(in: .whitespaces)
                if body == "|" || body == ">" || body.hasPrefix("|") && body.count <= 3 || body.hasPrefix(">") && body.count <= 3 { blockIndent = isDash ? dashIndent : col }
                else if body.hasPrefix("[") || body.hasPrefix("{") { flow = Swift.max(0, bracketBalance(body)) }
            }
        }
        return issues
    }

    static let envKey = try! NSRegularExpression(pattern: "^[A-Za-z_][A-Za-z0-9_.\\-]*$")

    static func lintEnv(_ text: String) -> [ConfigIssue] {
        let idx = LineIndex(text)
        var issues: [ConfigIssue] = []
        var seen: [String: Int] = [:]
        let lines = Lines.split(text)
        var n = 0
        while n < lines.count {
            let l = lines[n]; n += 1
            let trimmed = l.text.trimmingCharacters(in: .whitespaces)
            if trimmed.isEmpty || trimmed.hasPrefix("#") { continue }
            var body = l.text
            var shift = 0
            let lt = body.drop(while: { $0 == " " || $0 == "\t" })
            shift = body.utf16.count - lt.utf16.count
            body = String(lt)
            if body.hasPrefix("export ") { body = String(body.dropFirst(7)); shift += 7 }
            guard let eq = body.firstIndex(of: "=") else {
                issues.append(idx.issue(l.range.location + shift, Swift.max(1, body.utf16.count), "Thiếu dấu = (dạng đúng: TÊN=giá trị)", .error)); continue
            }
            let keyRaw = String(body[..<eq])
            let key = keyRaw.trimmingCharacters(in: .whitespaces)
            let kr = NSRange(location: 0, length: key.utf16.count)
            if key.isEmpty {
                issues.append(idx.issue(l.range.location + shift, 1, "Thiếu tên biến trước dấu =", .error))
            } else if envKey.firstMatch(in: key, range: kr) == nil {
                issues.append(idx.issue(l.range.location + shift, Swift.max(1, keyRaw.utf16.count), "Tên biến \"\(key)\" chứa ký tự không hợp lệ (chỉ chữ, số, _ và không bắt đầu bằng số)", .warning))
            } else if let first = seen[key] {
                issues.append(idx.issue(l.range.location + shift, key.utf16.count, "Biến \(key) bị khai báo trùng (đã có ở dòng \(first)) — giá trị sau thường ghi đè", .warning))
            } else { seen[key] = idx.lineCol(l.range.location).line }
            if keyRaw.hasSuffix(" ") || keyRaw.hasSuffix("\t") {
                issues.append(idx.issue(l.range.location + shift + key.utf16.count, 1, "Khoảng trắng trước dấu = — một số chương trình đọc nhầm tên biến", .warning))
            }
            // Giá trị đặt trong nháy phải được đóng (dotenv cho phép nháy kép trải nhiều dòng).
            let value = String(body[body.index(after: eq)...]).drop(while: { $0 == " " || $0 == "\t" })
            if let q = value.first, q == "\"" || q == "'" {
                var closed = ConfigLint.closes(String(value.dropFirst()), quote: q)
                var m = n
                if !closed, q == "\"" {
                    while m < lines.count {
                        if ConfigLint.closes(lines[m].text, quote: q) { closed = true; m += 1; break }
                        m += 1
                    }
                    if closed { n = m }
                }
                if !closed {
                    issues.append(idx.issue(l.range.location + (l.range.length - value.utf16.count), 1, "Dấu nháy \(q) mở ra nhưng không có dấu đóng", .error))
                }
            }
        }
        return issues
    }

    /// Có dấu nháy đóng chưa bị escape trong chuỗi không.
    static func closes(_ s: String, quote: Character) -> Bool {
        var esc = false
        for ch in s {
            if esc { esc = false; continue }
            if ch == "\\" && quote == "\"" { esc = true; continue }
            if ch == quote { return true }
        }
        return false
    }
}

// MARK: - Tô màu

enum TokenKind { case comment, key, string, number, keyword, section, anchor, secret }
struct Token { let range: NSRange; let kind: TokenKind }

enum ConfigHighlighter {
    static func tokens(_ text: String, format: ConfigFormat) -> [Token] {
        switch format {
        case .json: return json(text)
        case .yaml: return yaml(text)
        case .env, .ini, .toml: return keyValue(text, format: format)
        case .plain: return []
        }
    }

    // JSON
    static func json(_ text: String) -> [Token] {
        let u = Array(text.utf16)
        var t: [Token] = []
        var i = 0
        func isDigit(_ c: UInt16) -> Bool { c >= 0x30 && c <= 0x39 }
        while i < u.count {
            let c = u[i]
            if c == 0x22 {
                let s = i; i += 1
                while i < u.count, u[i] != 0x22, u[i] != 0x0A { if u[i] == 0x5C { i += 1 }; i += 1 }
                if i < u.count, u[i] == 0x22 { i += 1 }
                var j = i
                while j < u.count, u[j] == 0x20 || u[j] == 0x09 { j += 1 }
                t.append(Token(range: NSRange(location: s, length: Swift.min(i, u.count) - s), kind: j < u.count && u[j] == 0x3A ? .key : .string))
            } else if c == 0x2F, i + 1 < u.count, u[i + 1] == 0x2F {
                let s = i
                while i < u.count, u[i] != 0x0A { i += 1 }
                t.append(Token(range: NSRange(location: s, length: i - s), kind: .comment))
            } else if c == 0x2F, i + 1 < u.count, u[i + 1] == 0x2A {
                let s = i; i += 2
                while i + 1 < u.count, !(u[i] == 0x2A && u[i + 1] == 0x2F) { i += 1 }
                i = Swift.min(i + 2, u.count)
                t.append(Token(range: NSRange(location: s, length: i - s), kind: .comment))
            } else if c == 0x2D || isDigit(c) {
                let s = i; i += 1
                while i < u.count, isDigit(u[i]) || u[i] == 0x2E || u[i] == 0x65 || u[i] == 0x45 || u[i] == 0x2B || u[i] == 0x2D { i += 1 }
                t.append(Token(range: NSRange(location: s, length: i - s), kind: .number))
            } else if (c >= 0x61 && c <= 0x7A) {
                let s = i
                while i < u.count, u[i] >= 0x61 && u[i] <= 0x7A { i += 1 }
                let w = String(decoding: u[s..<i], as: UTF16.self)
                if w == "true" || w == "false" || w == "null" { t.append(Token(range: NSRange(location: s, length: i - s), kind: .keyword)) }
            } else { i += 1 }
        }
        return t
    }

    /// Giá trị vô hướng (chuỗi nháy, số, true/false/null…) trong khoảng [from, to) của dòng bắt đầu ở `base`.
    static func scalar(_ u: [UInt16], from: Int, to: Int, base: Int, commentChar: UInt16 = 0x23, into t: inout [Token]) {
        var i = from
        while i < to, u[i] == 0x20 || u[i] == 0x09 { i += 1 }
        guard i < to else { return }
        let c = u[i]
        if c == 0x22 || c == 0x27 {
            var j = i + 1
            while j < to, u[j] != c { if u[j] == 0x5C, c == 0x22 { j += 1 }; j += 1 }
            let e = Swift.min(j + 1, to)
            t.append(Token(range: NSRange(location: base + i, length: e - i), kind: .string))
            i = e
        } else if c == 0x26 || c == 0x2A || c == 0x21 {   // &anchor *alias !tag
            var j = i + 1
            while j < to, u[j] != 0x20 { j += 1 }
            t.append(Token(range: NSRange(location: base + i, length: j - i), kind: .anchor)); i = j
        } else {
            var j = i
            while j < to {
                if u[j] == commentChar, j == i || u[j - 1] == 0x20 || u[j - 1] == 0x09 { break }
                j += 1
            }
            var e = j
            while e > i, u[e - 1] == 0x20 || u[e - 1] == 0x09 { e -= 1 }
            if e > i {
                let w = String(decoding: u[i..<e], as: UTF16.self)
                let lw = w.lowercased()
                if ["true", "false", "null", "yes", "no", "on", "off", "~"].contains(lw) { t.append(Token(range: NSRange(location: base + i, length: e - i), kind: .keyword)) }
                else if Double(w) != nil || w.hasPrefix("0x") && Int(w.dropFirst(2), radix: 16) != nil { t.append(Token(range: NSRange(location: base + i, length: e - i), kind: .number)) }
            }
            i = j
        }
        // Chú thích cuối dòng.
        var k = i
        while k < to, u[k] == 0x20 || u[k] == 0x09 { k += 1 }
        if k < to, u[k] == commentChar { t.append(Token(range: NSRange(location: base + k, length: to - k), kind: .comment)) }
    }

    static func yaml(_ text: String) -> [Token] {
        var t: [Token] = []
        var blockIndent: Int?
        for l in Lines.split(text) {
            let u = Array(l.text.utf16)
            let base = l.range.location
            var lead = 0
            while lead < u.count, u[lead] == 0x20 || u[lead] == 0x09 { lead += 1 }
            if let b = blockIndent {
                if lead == u.count || lead > b {
                    if lead < u.count { t.append(Token(range: NSRange(location: base + lead, length: u.count - lead), kind: .string)) }
                    continue
                }
                blockIndent = nil
            }
            if lead == u.count { continue }
            if u[lead] == 0x23 { t.append(Token(range: NSRange(location: base + lead, length: u.count - lead), kind: .comment)); continue }
            if u.count - lead >= 3, u[lead] == 0x2D, u[lead + 1] == 0x2D, u[lead + 2] == 0x2D { continue }
            var col = lead, dashIndent = lead
            var isDash = false
            while col < u.count, u[col] == 0x2D, col + 1 == u.count || u[col + 1] == 0x20 {
                if !isDash { dashIndent = col }
                isDash = true; col += 1
                while col < u.count, u[col] == 0x20 { col += 1 }
            }
            let rest = String(decoding: u[col...], as: UTF16.self)
            if let k = ConfigLint.splitYAMLKey(rest) {
                t.append(Token(range: NSRange(location: base + col + k.keyStart, length: k.keyLen), kind: .key))
                let vs = col + k.colon + 1
                let val = String(decoding: u[Swift.min(vs, u.count)...], as: UTF16.self).trimmingCharacters(in: .whitespaces)
                if val.hasPrefix("|") || val.hasPrefix(">") { blockIndent = isDash ? dashIndent : col }
                scalar(u, from: vs, to: u.count, base: base, into: &t)
            } else {
                let body = ConfigLint.stripComment(rest).trimmingCharacters(in: .whitespaces)
                if body.hasPrefix("|") || body.hasPrefix(">"), body.count <= 3 { blockIndent = isDash ? dashIndent : col }
                scalar(u, from: col, to: u.count, base: base, into: &t)
            }
        }
        return t
    }

    /// .env / INI / TOML: mỗi dòng "khóa = giá trị", [mục], chú thích # (INI thêm ;).
    static func keyValue(_ text: String, format: ConfigFormat) -> [Token] {
        var t: [Token] = []
        var secrets: [Token] = []
        for l in Lines.split(text) {
            let u = Array(l.text.utf16)
            let base = l.range.location
            var lead = 0
            while lead < u.count, u[lead] == 0x20 || u[lead] == 0x09 { lead += 1 }
            if lead == u.count { continue }
            let c = u[lead]
            if c == 0x23 || (format == .ini && c == 0x3B) { t.append(Token(range: NSRange(location: base + lead, length: u.count - lead), kind: .comment)); continue }
            if c == 0x5B, format != .env { t.append(Token(range: NSRange(location: base + lead, length: u.count - lead), kind: .section)); continue }
            var ks = lead
            if format == .env, u.count - lead > 7, String(decoding: u[lead..<(lead + 7)], as: UTF16.self) == "export " {
                ks = lead + 7
                while ks < u.count, u[ks] == 0x20 { ks += 1 }
            }
            var eq = -1
            var j = ks
            var q: UInt16 = 0
            while j < u.count {
                let ch = u[j]
                if q != 0 { if ch == q { q = 0 } } else if ch == 0x22 || ch == 0x27 { q = ch } else if ch == 0x3D || (format == .ini && ch == 0x3A) { eq = j; break }
                j += 1
            }
            guard eq > ks else { continue }
            var ke = eq
            while ke > ks, u[ke - 1] == 0x20 || u[ke - 1] == 0x09 { ke -= 1 }
            t.append(Token(range: NSRange(location: base + ks, length: ke - ks), kind: .key))
            scalar(u, from: eq + 1, to: u.count, base: base, into: &t)
            if format == .env {
                var vs = eq + 1
                while vs < u.count, u[vs] == 0x20 || u[vs] == 0x09 { vs += 1 }
                var ve = u.count
                if vs < u.count, u[vs] != 0x22, u[vs] != 0x27 {
                    for p in vs..<u.count where u[p] == 0x23 && p > vs && (u[p - 1] == 0x20 || u[p - 1] == 0x09) { ve = p; break }
                }
                while ve > vs, u[ve - 1] == 0x20 || u[ve - 1] == 0x09 { ve -= 1 }
                if ve > vs { secrets.append(Token(range: NSRange(location: base + vs, length: ve - vs), kind: .secret)) }
            }
        }
        return t + secrets
    }
}

// MARK: - Soạn thảo

struct TextEdit {
    let range: NSRange          // đoạn bị thay (trong văn bản cũ)
    let replacement: String
    let selection: NSRange      // vùng chọn sau khi sửa (trong văn bản mới)
}

enum ConfigEdit {
    /// Kiểu thụt lề đang dùng trong tệp (dòng thụt lề đầu tiên): Tab thật, hoặc 2/4/8 dấu cách.
    static func detectIndent(_ text: String) -> String? {
        for l in Lines.split(text) {
            guard let f = l.text.first, f == " " || f == "\t" else { continue }
            if l.text.trimmingCharacters(in: .whitespaces).isEmpty { continue }
            if f == "\t" { return "\t" }
            let n = l.text.prefix(while: { $0 == " " }).count
            if n >= 1 && n <= 8 { return String(repeating: " ", count: n) }
        }
        return nil
    }

    /// Phần thụt lề cần chèn sau "\n" khi nhấn Enter tại `cursor`.
    static func newlineIndent(text: String, cursor: Int, format: ConfigFormat, unit: String) -> String {
        let ns = text as NSString
        let c = Swift.min(Swift.max(cursor, 0), ns.length)
        let lr = ns.lineRange(for: NSRange(location: c, length: 0))
        let before = ns.substring(with: NSRange(location: lr.location, length: c - lr.location))
        let lead = String(before.prefix(while: { $0 == " " || $0 == "\t" }))
        let body = before.trimmingCharacters(in: .whitespaces)
        let trimmedRight = ConfigLint.stripComment(body).trimmingCharacters(in: .whitespaces)
        switch format {
        case .json:
            if let l = trimmedRight.last, l == "{" || l == "[" { return lead + unit }
            return lead
        case .yaml:
            if body.hasPrefix("- ") || body == "-" {
                // Mục danh sách: dòng kế thẳng hàng với nội dung sau "- ".
                var extra = 0
                var s = Substring(body)
                while s.hasPrefix("-") { extra += 1; s = s.dropFirst(); let sp = s.prefix(while: { $0 == " " }).count; extra += sp; s = s.dropFirst(sp) }
                if s.isEmpty { return lead }                       // "- " rỗng: giữ nguyên cấp
                let key = ConfigLint.splitYAMLKey(String(s))
                if key != nil, trimmedRight.hasSuffix(":") { return lead + String(repeating: " ", count: extra) + unit }
                return lead + String(repeating: " ", count: extra)
            }
            if trimmedRight.hasSuffix(":") || trimmedRight.hasSuffix("|") || trimmedRight.hasSuffix(">") || trimmedRight.hasSuffix("|-") || trimmedRight.hasSuffix(">-") { return lead + unit }
            return lead
        default:
            if let l = trimmedRight.last, l == "{" || l == "[" { return lead + unit }
            return lead
        }
    }

    /// Các dòng (kể cả ký tự xuống dòng cuối) chứa vùng chọn; vùng chọn kết thúc ngay đầu một dòng thì không tính dòng đó.
    static func lineBlock(_ text: String, selection: NSRange) -> NSRange {
        let ns = text as NSString
        var sel = selection
        sel.location = Swift.min(sel.location, ns.length)
        sel.length = Swift.min(sel.length, ns.length - sel.location)
        if sel.length > 0, ns.character(at: sel.location + sel.length - 1) == 0x0A { sel.length -= 1 }
        return ns.lineRange(for: sel)
    }

    private static func lineParts(_ body: String) -> (parts: [String], trailingNewline: Bool) {
        var parts = body.components(separatedBy: "\n")
        let tn = body.hasSuffix("\n")
        if tn { parts.removeLast() }
        return (parts, tn)
    }
    private static func joined(_ parts: [String], _ tn: Bool) -> String { parts.joined(separator: "\n") + (tn ? "\n" : "") }

    private static func result(_ block: NSRange, _ new: String, caretDelta: Int?, oldSel: NSRange) -> TextEdit {
        let len = new.utf16.count - (new.hasSuffix("\n") ? 1 : 0)
        if let d = caretDelta, oldSel.length == 0 {
            return TextEdit(range: block, replacement: new, selection: NSRange(location: Swift.max(block.location, oldSel.location + d), length: 0))
        }
        return TextEdit(range: block, replacement: new, selection: NSRange(location: block.location, length: Swift.max(len, 0)))
    }

    /// Phím Tab: không chọn gì / chọn trong một dòng → chèn thụt lề (căn theo cột); chọn nhiều dòng → thụt cả khối.
    static func indent(text: String, selection: NSRange, unit: String) -> TextEdit {
        let ns = text as NSString
        let block = lineBlock(text, selection: selection)
        let multi = ns.substring(with: selection).contains("\n")
        if !multi {
            var ins = unit
            if unit.first == " ", !unit.isEmpty {
                let lr = ns.lineRange(for: NSRange(location: selection.location, length: 0))
                let col = selection.location - lr.location
                ins = String(repeating: " ", count: unit.count - (col % unit.count))
            }
            return TextEdit(range: selection, replacement: ins, selection: NSRange(location: selection.location + ins.utf16.count, length: 0))
        }
        let body = ns.substring(with: block)
        let lp = lineParts(body)
        let out = joined(lp.parts.map { $0.isEmpty ? $0 : unit + $0 }, lp.trailingNewline)
        return result(block, out, caretDelta: nil, oldSel: selection)
    }

    /// Shift+Tab: bỏ một cấp thụt lề ở mỗi dòng.
    static func outdent(text: String, selection: NSRange, unit: String) -> TextEdit {
        let ns = text as NSString
        let block = lineBlock(text, selection: selection)
        let body = ns.substring(with: block)
        let width = Swift.max(unit.count, 1)
        let lp = lineParts(body)
        var firstDelta = 0
        var outParts: [String] = []
        for (n, part) in lp.parts.enumerated() {
            var p = Substring(part)
            var removed = 0
            if p.first == "\t" { p = p.dropFirst(); removed = 1 }
            else { let sp = Swift.min(p.prefix(while: { $0 == " " }).count, width); p = p.dropFirst(sp); removed = sp }
            if n == 0 { firstDelta = -removed }
            outParts.append(String(p))
        }
        return result(block, joined(outParts, lp.trailingNewline), caretDelta: firstDelta, oldSel: selection)
    }

    /// Bật/tắt chú thích cho các dòng đang chọn (tất cả đã là chú thích → bỏ; ngược lại → thêm ở cấp thụt lề nhỏ nhất).
    static func toggleComment(text: String, selection: NSRange, prefix: String) -> TextEdit {
        let ns = text as NSString
        let block = lineBlock(text, selection: selection)
        let body = ns.substring(with: block)
        let lp = lineParts(body)
        let parts = lp.parts
        let work = parts.enumerated().filter { !($0.element.trimmingCharacters(in: .whitespaces).isEmpty) }.map { $0.offset }
        let allCommented = !work.isEmpty && work.allSatisfy { parts[$0].drop(while: { $0 == " " || $0 == "\t" }).hasPrefix(prefix) }
        var minLead = Int.max
        for n in work { minLead = Swift.min(minLead, parts[n].prefix(while: { $0 == " " || $0 == "\t" }).count) }
        var outParts: [String] = []
        var firstDelta = 0
        for (n, p) in parts.enumerated() {
            var line = p
            if work.contains(n) {
                if allCommented {
                    let lead = line.prefix(while: { $0 == " " || $0 == "\t" })
                    var rest = line.dropFirst(lead.count).dropFirst(prefix.count)
                    var removed = prefix.count
                    if rest.first == " " { rest = rest.dropFirst(); removed += 1 }
                    line = String(lead) + String(rest)
                    if n == 0 { firstDelta = -removed }
                } else {
                    let i = line.index(line.startIndex, offsetBy: minLead)
                    line.insert(contentsOf: prefix + " ", at: i)
                    if n == 0 { firstDelta = prefix.count + 1 }
                }
            }
            outParts.append(line)
        }
        return result(block, joined(outParts, lp.trailingNewline), caretDelta: firstDelta, oldSel: selection)
    }
}

// MARK: - Mã hóa tệp

enum LineEnding: String {
    case lf = "LF", crlf = "CRLF", cr = "CR"
    var chars: String { self == .lf ? "\n" : (self == .crlf ? "\r\n" : "\r") }
}

struct DecodedText {
    var text: String            // đã chuẩn hóa về \n
    var hasBOM: Bool
    var lineEnding: LineEnding
    var mixedEndings: Bool
}

enum FileCodec {
    /// nil nếu không phải văn bản UTF-8 (có byte NUL hoặc UTF-8 sai).
    static func decode(_ data: Data) -> DecodedText? {
        var d = data
        var bom = false
        if d.count >= 3, d[d.startIndex] == 0xEF, d[d.startIndex + 1] == 0xBB, d[d.startIndex + 2] == 0xBF { bom = true; d = d.dropFirst(3) }
        if d.contains(0) { return nil }
        guard let s = String(data: d, encoding: .utf8) else { return nil }
        var crlf = 0, lf = 0, cr = 0
        var prevCR = false
        for b in d {
            if b == 0x0D { if prevCR { cr += 1 }; prevCR = true; continue }
            if b == 0x0A { if prevCR { crlf += 1 } else { lf += 1 }; prevCR = false; continue }
            if prevCR { cr += 1; prevCR = false }
        }
        if prevCR { cr += 1 }
        let kinds = [crlf, lf, cr].filter { $0 > 0 }.count
        let ending: LineEnding = crlf >= lf && crlf >= cr && crlf > 0 ? .crlf : (cr > lf && cr > 0 ? .cr : .lf)
        let norm = s.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
        return DecodedText(text: norm, hasBOM: bom, lineEnding: ending, mixedEndings: kinds > 1)
    }

    static func encode(_ text: String, hasBOM: Bool, lineEnding: LineEnding) -> Data {
        var out = Data()
        if hasBOM { out.append(contentsOf: [0xEF, 0xBB, 0xBF]) }
        let s = lineEnding == .lf ? text : text.replacingOccurrences(of: "\n", with: lineEnding.chars)
        out.append(Data(s.utf8))
        return out
    }
}
