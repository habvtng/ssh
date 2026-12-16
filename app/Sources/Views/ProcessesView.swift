// Danh sách tiến trình của một server + dừng tiến trình (SIGTERM / SIGKILL) có xác nhận.
// Logic thuần ở Models/ProcessCore.swift; mỗi lần dừng đều so thời điểm khởi động ngay trên server để không giết nhầm khi PID bị tái sử dụng.
import SwiftUI

struct ProcessesView: View {
    @Environment(AppModel.self) private var model
    let host: Host

    enum SortKey: String, CaseIterable, Identifiable {
        case cpu = "CPU", mem = "RAM", pid = "PID", name = "Tên"
        var id: String { rawValue }
    }

    @State private var snap = ProcSnapshot()
    @State private var loaded = false
    @State private var errorText: String?
    @State private var sort: SortKey = .cpu
    @State private var search = ""
    @State private var hideKernel = true
    @State private var auto = true
    @State private var pending: ProcInfo?           // tiến trình đang chờ xác nhận dừng
    @State private var pendingSignal = ProcessCore.term
    @State private var statusText = ""
    @State private var busy = false

    private var shown: [ProcInfo] {
        var l = snap.procs
        if hideKernel { l = l.filter { !$0.isKernelThread } }
        if !search.isEmpty { l = l.filter { $0.args.localizedCaseInsensitiveContains(search) || $0.user.localizedCaseInsensitiveContains(search) || String($0.pid) == search } }
        switch sort {
        case .cpu: l.sort { ($0.cpu, $1.pid) > ($1.cpu, $0.pid) }
        case .mem: l.sort { ($0.rssKB, $1.pid) > ($1.rssKB, $0.pid) }
        case .pid: l.sort { $0.pid < $1.pid }
        case .name: l.sort { ($0.name.lowercased(), $0.pid) < ($1.name.lowercased(), $1.pid) }
        }
        return l
    }

    var body: some View {
        VStack(spacing: 0) {
            controls
            if let e = errorText ?? snap.error {
                Label(e, systemImage: "exclamationmark.triangle.fill")
                    .font(.caption).foregroundStyle(.red).padding(8).frame(maxWidth: .infinity, alignment: .leading)
                    .background(Color.red.opacity(0.08))
            }
            if !loaded && errorText == nil {
                ProgressView("Đang đọc tiến trình…").frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                List(shown) { p in row(p) }
                    .listStyle(.plain)
            }
            Text(statusText).font(.caption).foregroundStyle(.secondary).frame(maxWidth: .infinity, alignment: .leading).padding(.horizontal, 10).padding(.vertical, 4)
        }
        .navigationTitle("Tiến trình — " + (host.label.isEmpty ? host.host : host.label))
        .searchable(text: $search, prompt: "Lọc theo lệnh, người dùng, PID")
        .task(id: auto) { await loop() }
        .confirmationDialog(confirmTitle, isPresented: Binding(get: { pending != nil }, set: { if !$0 { pending = nil } }), titleVisibility: .visible, presenting: pending) { p in
            Button(pendingSignal == ProcessCore.kill ? "Buộc dừng (SIGKILL)" : "Dừng (SIGTERM)", role: .destructive) { Task { await kill(p, signal: pendingSignal) } }
            Button("Không", role: .cancel) { pending = nil }
        } message: { p in
            Text(confirmMessage(p))
        }
    }

    private var controls: some View {
        HStack(spacing: 10) {
            Picker("Sắp xếp", selection: $sort) { ForEach(SortKey.allCases) { Text($0.rawValue).tag($0) } }
                .pickerStyle(.segmented).frame(maxWidth: 260)
            Toggle("Ẩn kernel", isOn: $hideKernel).toggleStyle(.switch).controlSize(.small).fixedSize()
            Toggle("Tự làm mới", isOn: $auto).toggleStyle(.switch).controlSize(.small).fixedSize()
            Spacer()
            Button { Task { await refresh() } } label: { Image(systemName: "arrow.clockwise") }.disabled(busy)
        }
        .padding(.horizontal, 10).padding(.vertical, 6)
    }

    private func row(_ p: ProcInfo) -> some View {
        VStack(alignment: .leading, spacing: 3) {
            HStack {
                Text(p.name).fontWeight(.semibold).lineLimit(1)
                Text("PID \(p.pid)").font(.caption).foregroundStyle(.secondary)
                Spacer()
                Text(String(format: "CPU %.1f%%", p.cpu)).font(.caption.monospacedDigit()).foregroundStyle(p.cpu >= 80 ? .red : (p.cpu >= 40 ? .orange : .secondary))
                Text(ProcessCore.formatKB(p.rssKB)).font(.caption.monospacedDigit()).foregroundStyle(.secondary)
            }
            Text(p.args).font(.caption2).foregroundStyle(.secondary).lineLimit(2)
            Text("\(p.user) · \(p.state) · chạy \(ProcessCore.formatElapsed(p.elapsedSec))").font(.caption2).foregroundStyle(.tertiary)
        }
        .padding(.vertical, 2)
        .contextMenu {
            if let why = ProcessCore.refusal(p) {
                Text(why)
            } else {
                Button("Dừng (SIGTERM)…") { ask(p, ProcessCore.term) }
                Button("Buộc dừng (SIGKILL)…", role: .destructive) { ask(p, ProcessCore.kill) }
            }
            Button("Sao chép dòng lệnh") { copy(p.args) }
        }
        #if os(iOS)
        .swipeActions(edge: .trailing) {
            if ProcessCore.refusal(p) == nil {
                Button("Dừng") { ask(p, ProcessCore.term) }.tint(.orange)
                Button("Buộc dừng", role: .destructive) { ask(p, ProcessCore.kill) }
            }
        }
        #endif
    }

    private func copy(_ s: String) {
        #if os(macOS)
        NSPasteboard.general.clearContents(); NSPasteboard.general.setString(s, forType: .string)
        #else
        UIPasteboard.general.string = s
        #endif
    }

    // MARK: Dừng tiến trình

    private var confirmTitle: String { pendingSignal == ProcessCore.kill ? "Buộc dừng tiến trình?" : "Dừng tiến trình?" }

    private func confirmMessage(_ p: ProcInfo) -> String {
        let cmd = p.args.count > 160 ? String(p.args.prefix(160)) + "…" : p.args
        var t = "Server: \(host.label.isEmpty ? host.host : host.label)\nPID \(p.pid) · người dùng \(p.user)\n\(cmd)\n\n"
        t += pendingSignal == ProcessCore.kill
            ? "SIGKILL giết ngay, tiến trình không kịp lưu dữ liệu hay dọn dẹp."
            : "SIGTERM nhờ tiến trình tự thoát gọn. Con sẽ kiểm tra xem nó đã thoát chưa."
        if p.name == "sshd" || p.name == "systemd" { t += "\n\n⚠ Dừng \(p.name) có thể làm mất kết nối tới server." }
        return t
    }

    private func ask(_ p: ProcInfo, _ sig: Int) {
        if let why = ProcessCore.refusal(p) { statusText = why; return }
        pendingSignal = sig
        pending = p
    }

    private func kill(_ p: ProcInfo, signal: Int) async {
        pending = nil
        busy = true; defer { busy = false }
        do {
            let cmd = try ProcessCore.killCommand(pid: p.pid, startTicks: p.startTicks, signal: signal)
            let out = try await model.ssh.run(model.config(for: host), command: cmd)
            let r = ProcessCore.classifyKill(out)
            if r.outcome != .ok { statusText = "✘ " + r.message; await refresh(); return }
            if signal == ProcessCore.term {
                // SIGTERM chỉ là lời nhờ: chờ 1,5s rồi kiểm tra tiến trình còn sống không.
                try? await Task.sleep(nanoseconds: 1_500_000_000)
                await refresh()
                let alive = snap.procs.contains { $0.pid == p.pid && $0.startTicks == p.startTicks }
                statusText = alive ? "⚠ \(p.name) (PID \(p.pid)) chưa thoát — có thể bỏ qua SIGTERM, dùng “Buộc dừng”." : "✔ Đã dừng \(p.name) (PID \(p.pid))."
            } else {
                await refresh()
                statusText = "✔ Đã buộc dừng \(p.name) (PID \(p.pid))."
            }
        } catch {
            statusText = "✘ " + error.localizedDescription
        }
    }

    // MARK: Nạp dữ liệu

    private func loop() async {
        await refresh()
        while auto && !Task.isCancelled {
            try? await Task.sleep(nanoseconds: 3_000_000_000)
            if Task.isCancelled { break }
            if pending == nil && !busy { await refresh() }
        }
    }

    private func refresh() async {
        do {
            let out = try await model.ssh.run(model.config(for: host), command: ProcessCore.command)
            let s = ProcessCore.parse(out)
            snap = s; errorText = nil; loaded = true
            if s.error == nil { statusText = "\(s.procs.count) tiến trình · cập nhật \(Date().formatted(date: .omitted, time: .standard))" }
        } catch {
            errorText = "Không đọc được tiến trình: \(error.localizedDescription)"
            loaded = true
        }
    }
}
