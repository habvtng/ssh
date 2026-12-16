// Biểu đồ lịch sử 3 phút của một server (CPU, mạng ↓↑, đĩa đọc/ghi) + hộp thoại cấu hình cảnh báo + thông báo hệ thống.
import SwiftUI
import Charts
import UserNotifications

struct MetricHistoryCharts: View {
    let history: MetricHistory

    var body: some View {
        let s = history.samples
        let end = s.last?.time ?? Date()
        let domain = end.addingTimeInterval(-MetricHistory.windowSec)...end
        VStack(alignment: .leading, spacing: 8) {
            chart("CPU", unit: "%", max: 100) { seg in
                ForEach(s) { p in LineMark(x: .value("t", p.time), y: .value("CPU", p.cpu), series: .value("đoạn", "c\(p.segment)")).foregroundStyle(.orange) }
            } domain: { domain }
            let netMax = MetricHistory.niceCeil(s.map { max($0.netDown, $0.netUp) }.max() ?? 0, minimum: MetricHistory.netFloor)
            chart("Mạng  ↓ xanh  ↑ cam", unit: Self.rate(netMax), max: netMax) { _ in
                ForEach(s) { p in
                    LineMark(x: .value("t", p.time), y: .value("↓", p.netDown), series: .value("đoạn", "d\(p.segment)")).foregroundStyle(.blue)
                    LineMark(x: .value("t", p.time), y: .value("↑", p.netUp), series: .value("đoạn", "u\(p.segment)")).foregroundStyle(.orange)
                }
            } domain: { domain }
            let ioMax = MetricHistory.niceCeil(s.map { max($0.ioRead, $0.ioWrite) }.max() ?? 0, minimum: MetricHistory.ioFloor)
            chart("Đĩa  đọc xanh  ghi cam", unit: Self.rate(ioMax), max: ioMax) { _ in
                ForEach(s) { p in
                    LineMark(x: .value("t", p.time), y: .value("đọc", p.ioRead), series: .value("đoạn", "r\(p.segment)")).foregroundStyle(.blue)
                    LineMark(x: .value("t", p.time), y: .value("ghi", p.ioWrite), series: .value("đoạn", "w\(p.segment)")).foregroundStyle(.orange)
                }
            } domain: { domain }
        }
    }

    private func chart<C: ChartContent>(_ title: String, unit: String, max: Double, @ChartContentBuilder content: (Int) -> C, domain: () -> ClosedRange<Date>) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            HStack { Text(title).font(.caption2.weight(.semibold)); Spacer(); Text("0 – " + (unit == "%" ? "100%" : unit)).font(.caption2).foregroundStyle(.secondary) }
            Chart { content(0) }
                .chartYScale(domain: 0...max)
                .chartXScale(domain: domain())
                .chartXAxis(.hidden).chartYAxis(.hidden)
                .frame(height: 44)
                .background(Color.gray.opacity(0.10), in: RoundedRectangle(cornerRadius: 6))
        }
    }

    static func rate(_ v: Double) -> String {
        if v >= 1_000_000 { return String(format: "%.0f MB/s", v / 1_000_000) }
        if v >= 1_000 { return String(format: "%.0f KB/s", v / 1_000) }
        return String(format: "%.0f B/s", v)
    }
}

struct AlertSettingsView: View {
    @Binding var settings: AlertSettings
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            Form {
                Section { Toggle("Bật cảnh báo", isOn: $settings.enabled) }
                Section("Ngưỡng") {
                    rule("CPU", on: $settings.cpuOn, pct: $settings.cpuPct)
                    rule("RAM", on: $settings.ramOn, pct: $settings.ramPct)
                    rule("Đĩa gốc", on: $settings.diskOn, pct: $settings.diskPct)
                    Toggle("Mất kết nối tới server", isOn: $settings.offlineOn)
                }.disabled(!settings.enabled)
                Section {
                    Stepper("Vi phạm liên tục \(AlertEngine.durationText(Double(settings.durationSec)))", value: $settings.durationSec, in: 0...3600, step: 15)
                } header: { Text("Thời gian tối thiểu") } footer: {
                    Text("Phải vượt ngưỡng liên tục đủ thời gian này mới báo, để một cú nhảy vài giây không làm phiền. Mỗi sự cố chỉ báo một lần, và báo lại khi đã ổn. Cảnh báo chỉ hoạt động khi app đang mở.")
                }.disabled(!settings.enabled)
            }
            .formStyle(.grouped)
            .navigationTitle("Cảnh báo")
            .toolbar { ToolbarItem(placement: .confirmationAction) { Button("Xong") { dismiss() } } }
        }
        #if os(macOS)
        .frame(minWidth: 420, minHeight: 420)
        #endif
    }

    private func rule(_ name: String, on: Binding<Bool>, pct: Binding<Int>) -> some View {
        HStack {
            Toggle(name, isOn: on)
            Spacer()
            Stepper("\(pct.wrappedValue)%", value: pct, in: 1...100, step: 5).fixedSize().disabled(!on.wrappedValue)
        }
    }
}

enum Notifier {
    private static var asked = false
    /// Xin quyền thông báo MỘT lần, khi cảnh báo đầu tiên thực sự cần gửi (không hỏi ngay lúc mở app).
    static func send(title: String, body: String) {
        let c = UNUserNotificationCenter.current()
        if !asked {
            asked = true
            c.requestAuthorization(options: [.alert, .sound]) { _, _ in }
        }
        let content = UNMutableNotificationContent()
        content.title = title; content.body = body; content.sound = .default
        c.add(UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil))
    }
}
