// Trạng thái kiểm tra bản mới của app (gọi GitHub API, nhớ lần kiểm tra và phiên bản đã bỏ qua).
import Foundation
import Observation

@MainActor
@Observable
final class UpdateChecker {
    private enum Keys {
        static let auto = "tressh.update.auto"
        static let last = "tressh.update.lastCheck"
        static let skipped = "tressh.update.skipped"
    }

    var checking = false
    /// Dòng trạng thái hiện ở màn Cài đặt.
    var status = ""
    /// Có giá trị → hiện hộp thoại mời tải.
    var offer: UpdateInfo?
    /// Kết quả của lần kiểm tra bấm tay khi không có bản mới (hoặc lỗi) → hiện thông báo.
    var message: String?
    private(set) var autoCheck: Bool = (UserDefaults.standard.object(forKey: Keys.auto) as? Bool) ?? true

    var currentVersion: String { Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0" }

    func setAutoCheck(_ on: Bool) { autoCheck = on; UserDefaults.standard.set(on, forKey: Keys.auto) }

    func skip(_ u: UpdateInfo) { UserDefaults.standard.set(u.version, forKey: Keys.skipped) }

    /// Gọi lúc mở app: chỉ chạy nếu đang bật và đã quá một ngày; chỉ lên tiếng khi có bản mới chưa bị bỏ qua.
    func checkAtLaunch() async {
        let last = UserDefaults.standard.object(forKey: Keys.last) as? Date
        guard UpdateCore.shouldAutoCheck(enabled: autoCheck, last: last, now: Date()) else { return }
        await check(manual: false)
    }

    func check(manual: Bool) async {
        if checking { return }
        checking = true
        defer { checking = false }
        status = "Đang kiểm tra…"
        do {
            var req = URLRequest(url: UpdateCore.apiURL, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 10)
            req.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
            req.setValue("TreSSH-UpdateCheck", forHTTPHeaderField: "User-Agent")     // không gửi thông tin người dùng
            let (data, resp) = try await URLSession.shared.data(for: req)
            let code = (resp as? HTTPURLResponse)?.statusCode ?? 0
            guard code == 200 else {
                throw SSHFriendlyError(message: code == 403 || code == 429 ? "GitHub đang tạm giới hạn số lần hỏi, thử lại sau ít phút." : "GitHub trả lỗi \(code).")
            }
            UserDefaults.standard.set(Date(), forKey: Keys.last)
            switch UpdateCore.evaluate(try UpdateCore.parse(data), current: currentVersion) {
            case .available(let u):
                status = "Có bản mới \(u.version)"
                if manual || UserDefaults.standard.string(forKey: Keys.skipped) != u.version { offer = u }
            case .upToDate(let latest):
                status = "Đang dùng bản mới nhất (\(currentVersion))"
                if manual { message = "Bố đang dùng bản \(currentVersion). Bản phát hành mới nhất là \(latest)." }
            case .noRelease:
                status = "Chưa có bản phát hành cho macOS"
                if manual { message = "Chưa có bản phát hành nào cho macOS trên GitHub." }
            }
        } catch {
            status = "Không kiểm tra được"
            if manual { message = "Không kiểm tra được bản mới: \(error.localizedDescription)" }
        }
    }
}
