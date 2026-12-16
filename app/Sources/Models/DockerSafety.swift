// Kiểm tra định danh + dựng nội dung xác nhận cho thao tác Docker phá hoại được (thuần logic) — port từ bản Windows (DockerCore.cs).
// Giá trị nhúng vào lệnh shell nên phải qua kiểm tra chặt TRƯỚC: sai định dạng → từ chối ngay ở phía client, không "thử quote cho qua".
import Foundation

enum DockerSafety {
    private static func all(_ s: String, _ ok: (UInt8) -> Bool) -> Bool { !s.isEmpty && s.utf8.allSatisfy(ok) }
    private static func isHex(_ c: UInt8) -> Bool { (c >= 48 && c <= 57) || (c >= 97 && c <= 102) }
    private static func isAlnum(_ c: UInt8) -> Bool { (c >= 48 && c <= 57) || (c >= 65 && c <= 90) || (c >= 97 && c <= 122) }

    /// ID container: 12–64 ký tự hex thường.
    static func isContainerId(_ s: String) -> Bool { (12...64).contains(s.utf8.count) && all(s, isHex) }

    /// ID image: hex 12–64, có thể kèm tiền tố "sha256:".
    static func isImageId(_ s: String) -> Bool {
        let body = s.hasPrefix("sha256:") ? String(s.dropFirst(7)) : s
        return (12...64).contains(body.utf8.count) && all(body, isHex)
    }

    /// Tên volume Docker: bắt đầu bằng chữ/số, còn lại chữ số _ . -
    static func isVolumeName(_ s: String) -> Bool {
        guard (1...255).contains(s.utf8.count), let f = s.utf8.first, isAlnum(f) else { return false }
        return all(s) { isAlnum($0) || $0 == 95 || $0 == 46 || $0 == 45 }
    }

    /// Tham chiếu image: [registry[:port]/]repo[:tag][@sha256:…]. Chỉ chữ số và . _ - / : @ ; không bắt đầu bằng '-' (tránh bị hiểu là tùy chọn).
    static func isImageRef(_ s: String) -> Bool {
        guard (1...255).contains(s.utf8.count), let f = s.utf8.first, isAlnum(f) else { return false }
        return all(s) { isAlnum($0) || $0 == 95 || $0 == 46 || $0 == 45 || $0 == 47 || $0 == 58 || $0 == 64 }
    }

    /// Nội dung hộp xác nhận: nêu TÊN từng mục (tối đa 8 rồi "…và N mục khác"), kèm cảnh báo.
    static func confirmText(server: String, names: [String], warning: String) -> String {
        let shown = names.prefix(8).map { "  • " + $0 }.joined(separator: "\n")
        let more = names.count > 8 ? "\n  …và \(names.count - 8) mục khác" : ""
        return "Server: \(server)\n\(shown)\(more)\n\n\(warning)"
    }
}
