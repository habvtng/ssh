// Lõi kiểm tra bản mới qua GitHub Releases. THUẦN logic (Foundation) → test được bằng swiftc.
// App KHÔNG tự tải/tự chạy gì: chỉ báo có bản mới và mở link tải trên github.com cho người dùng tự cài.
import Foundation

/// Phiên bản dạng "26.7.3" (hoặc tag "v26.7.3"). Thành phần thiếu coi là 0; có chữ (vd "-beta") → không hợp lệ.
struct AppVersion: Comparable, CustomStringConvertible {
    let parts: [Int]

    init?(_ text: String) {
        var t = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if t.hasPrefix("v") || t.hasPrefix("V") { t.removeFirst() }
        let comps = t.split(separator: ".", omittingEmptySubsequences: false)
        guard !comps.isEmpty, comps.count <= 4 else { return nil }
        var p: [Int] = []
        for c in comps {
            guard !c.isEmpty, c.count <= 6, c.allSatisfy({ $0.isASCII && $0.isNumber }), let n = Int(c) else { return nil }
            p.append(n)
        }
        parts = p
    }

    private static func padded(_ v: AppVersion) -> [Int] { v.parts + Array(repeating: 0, count: 4 - v.parts.count) }
    static func < (a: AppVersion, b: AppVersion) -> Bool { padded(a).lexicographicallyPrecedes(padded(b)) }
    static func == (a: AppVersion, b: AppVersion) -> Bool { padded(a) == padded(b) }
    var description: String { parts.map(String.init).joined(separator: ".") }
}

struct GitHubAsset: Decodable {
    let name: String
    let browser_download_url: String
}

struct GitHubRelease: Decodable {
    let tag_name: String
    let body: String?
    let draft: Bool
    let prerelease: Bool
    let html_url: String
    let assets: [GitHubAsset]
}

struct UpdateInfo: Equatable, Identifiable {
    let version: String
    let notes: String
    let pageURL: URL
    let downloadURL: URL
    let assetName: String
    var id: String { version }
}

enum UpdateResult: Equatable {
    case available(UpdateInfo)
    case upToDate(latest: String)
    case noRelease          // chưa có bản phát hành nào cho nền tảng này
}

enum UpdateCore {
    static let repo = "habvtng/ssh"
    static let apiURL = URL(string: "https://api.github.com/repos/habvtng/ssh/releases?per_page=30")!

    /// Chỉ mở link HTTPS thuộc đúng repo của app trên github.com (dữ liệu release là từ mạng, không tin mù).
    static func isTrusted(_ url: URL) -> Bool {
        url.scheme?.lowercased() == "https" && url.host?.lowercased() == "github.com"
            && url.user == nil && url.port == nil && url.path.hasPrefix("/\(repo)/") && !url.path.contains("..")
    }

    static func isMacAsset(_ name: String) -> Bool { name.lowercased().hasSuffix(".dmg") }

    static func parse(_ data: Data) throws -> [GitHubRelease] { try JSONDecoder().decode([GitHubRelease].self, from: data) }

    /// Bản phát hành mới nhất (bỏ nháp / thử nghiệm) CÓ tệp cho nền tảng này, so với phiên bản đang chạy.
    static func evaluate(_ releases: [GitHubRelease], current: String, assetFilter: (String) -> Bool = isMacAsset) -> UpdateResult {
        var best: (v: AppVersion, r: GitHubRelease, a: GitHubAsset)?
        for r in releases where !r.draft && !r.prerelease {
            guard let v = AppVersion(r.tag_name), let a = r.assets.first(where: { assetFilter($0.name) }) else { continue }
            if best == nil || best!.v < v { best = (v, r, a) }
        }
        guard let b = best else { return .noRelease }
        // Phiên bản đang chạy không đọc được → coi như 0 để vẫn báo cho người dùng.
        let cur = AppVersion(current) ?? AppVersion("0")!
        guard cur < b.v else { return .upToDate(latest: b.v.description) }
        guard let page = URL(string: b.r.html_url), isTrusted(page),
              let dl = URL(string: b.a.browser_download_url), isTrusted(dl) else { return .noRelease }
        return .available(UpdateInfo(version: b.v.description, notes: String((b.r.body ?? "").prefix(2000)), pageURL: page, downloadURL: dl, assetName: b.a.name))
    }

    /// Tự kiểm tra tối đa mỗi ngày một lần (đồng hồ bị chỉnh lùi thì kiểm tra lại).
    static func shouldAutoCheck(enabled: Bool, last: Date?, now: Date) -> Bool {
        guard enabled else { return false }
        guard let last else { return true }
        let d = now.timeIntervalSince(last)
        return d >= 86_400 || d < 0
    }
}
