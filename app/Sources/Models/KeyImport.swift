// Kiểm tra / chuẩn hóa nội dung tệp khi nhập private key. THUẦN logic (không UI) → test được bằng swiftc.
import Foundation

enum KeyImport {
    /// Tệp private key thật chỉ vài KB; lớn hơn nhiều là chọn nhầm tệp (ảnh, nén…) — chặn trước khi đọc vào bộ nhớ.
    static let maxBytes = 64 * 1024

    enum Failure: Error, Equatable {
        case tooLarge
        case notText
        case publicKey
        case puttyFormat
        case notPrivateKey
        var message: String {
            switch self {
            case .tooLarge: return "Tệp quá lớn (>64 KB) — không phải private key."
            case .notText: return "Tệp không phải văn bản — không phải private key."
            case .publicKey: return "Đây là khóa CÔNG KHAI (.pub). Cần chọn tệp private key (vd id_ed25519, không có đuôi .pub)."
            case .puttyFormat: return "Định dạng PuTTY (.ppk) chưa được hỗ trợ. Hãy xuất sang OpenSSH bằng PuTTYgen (Conversions → Export OpenSSH key)."
            case .notPrivateKey: return "Không phải private key (thiếu dòng \"-----BEGIN … PRIVATE KEY-----\")."
            }
        }
    }

    /// Đọc dữ liệu tệp → nội dung private key đã chuẩn hóa (CRLF → LF, có xuống dòng cuối), hoặc lỗi nêu rõ lý do.
    static func parse(_ data: Data) -> Result<String, Failure> {
        if data.count > maxBytes { return .failure(.tooLarge) }
        guard let raw = String(data: data, encoding: .utf8) else { return .failure(.notText) }
        // Bỏ BOM nếu có (Notepad hay thêm).
        let text = raw.replacingOccurrences(of: "\u{FEFF}", with: "")
            .replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
        let t = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if t.hasPrefix("PuTTY-User-Key-File") { return .failure(.puttyFormat) }
        if t.hasPrefix("ssh-") || t.hasPrefix("ecdsa-") || t.hasPrefix("sk-")
            || t.contains("BEGIN PUBLIC KEY") || t.contains("BEGIN SSH2 PUBLIC KEY") { return .failure(.publicKey) }
        guard t.contains("-----BEGIN"), t.contains("PRIVATE KEY-----") else { return .failure(.notPrivateKey) }
        return .success(t + "\n")
    }

    /// Tên gợi ý từ tên tệp: giữ nguyên (id_ed25519, mykey.pem), chỉ bỏ đường dẫn.
    static func suggestedName(fromFilename f: String) -> String {
        let n = (f as NSString).lastPathComponent.trimmingCharacters(in: .whitespaces)
        return n.isEmpty ? "key" : n
    }
}
