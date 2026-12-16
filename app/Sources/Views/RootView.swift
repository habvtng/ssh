// Màn chính. macOS: thanh điều hướng dọc kiểu NeoServer (Terminal · Metrics · Tiến trình · Log · Docker · SFTP · 2 Server · Server · Khóa).
// iOS: thanh tab dưới (quá 5 mục thì iOS tự gom vào "Khác").
import SwiftUI

enum NavSection: String, CaseIterable, Identifiable {
    case terminal, metrics, processes, logs, docker, sftp, dual, servers, keys
    var id: String { rawValue }
    var title: String {
        switch self {
        case .terminal: return "Terminal"
        case .metrics: return "Metrics"
        case .processes: return "Tiến trình"
        case .logs: return "Log file"
        case .docker: return "Docker"
        case .sftp: return "SFTP"
        case .dual: return "2 Server"
        case .servers: return "Server"
        case .keys: return "Khóa SSH"
        }
    }
    var icon: String {
        switch self {
        case .terminal: return "terminal"
        case .metrics: return "gauge.with.dots.needle.67percent"
        case .processes: return "cpu"
        case .logs: return "doc.text.magnifyingglass"
        case .docker: return "shippingbox"
        case .sftp: return "folder"
        case .dual: return "rectangle.split.2x1"
        case .servers: return "server.rack"
        case .keys: return "key"
        }
    }
    /// Các mục công cụ (nhóm trên) và các mục quản lý (nhóm dưới) của thanh bên.
    static let tools: [NavSection] = [.terminal, .metrics, .processes, .logs, .docker, .sftp, .dual]
    static let manage: [NavSection] = [.servers, .keys]
}

struct RootView: View {
    var body: some View {
        #if os(macOS)
        MacRootView()
        #else
        TabView {
            MetricsListView()
                .tabItem { Label("Metrics", systemImage: NavSection.metrics.icon) }
            HostPickerList(action: .terminal, title: "Terminal")
                .tabItem { Label("Terminal", systemImage: NavSection.terminal.icon) }
            HostPickerList(action: .sftp, title: "SFTP")
                .tabItem { Label("SFTP", systemImage: NavSection.sftp.icon) }
            DockerHostsView()
                .tabItem { Label("Docker", systemImage: NavSection.docker.icon) }
            HostPickerList(action: .processes, title: "Tiến trình")
                .tabItem { Label("Tiến trình", systemImage: NavSection.processes.icon) }
            HostPickerList(action: .logs, title: "Log file")
                .tabItem { Label("Log", systemImage: NavSection.logs.icon) }
            NavigationStack { DualPaneView() }
                .tabItem { Label("2 Server", systemImage: NavSection.dual.icon) }
        }
        #endif
    }
}

#if os(macOS)
// Mỗi mục là một khu riêng. Các mục đã mở được GIỮ SỐNG (ẩn đi chứ không hủy) để đổi mục không làm mất phiên terminal đang chạy.
struct MacRootView: View {
    @State private var selection: NavSection = .terminal
    @State private var visited: Set<NavSection> = [.terminal]

    var body: some View {
        NavigationSplitView {
            List(selection: Binding(get: { Optional(selection) }, set: { if let n = $0 { selection = n; visited.insert(n) } })) {
                Section {
                    ForEach(NavSection.tools) { s in Label(s.title, systemImage: s.icon).tag(s) }
                }
                Section("Quản lý") {
                    ForEach(NavSection.manage) { s in Label(s.title, systemImage: s.icon).tag(s) }
                }
            }
            .navigationSplitViewColumnWidth(min: 160, ideal: 180, max: 240)
        } detail: {
            ZStack {
                ForEach(NavSection.allCases.filter { visited.contains($0) }) { s in
                    content(s)
                        .opacity(selection == s ? 1 : 0)
                        .allowsHitTesting(selection == s)
                        .zIndex(selection == s ? 1 : 0)
                }
            }
        }
    }

    @ViewBuilder
    private func content(_ s: NavSection) -> some View {
        switch s {
        case .terminal: HostPickerList(action: .terminal, title: "Terminal")
        case .metrics: MetricsListView()
        case .processes: HostPickerList(action: .processes, title: "Tiến trình")
        case .logs: HostPickerList(action: .logs, title: "Log file")
        case .docker: DockerHostsView()
        case .sftp: HostPickerList(action: .sftp, title: "SFTP")
        case .dual: NavigationStack { DualPaneView() }
        case .servers: NavigationStack { ServerListView() }
        case .keys: NavigationStack { KeysView() }
        }
    }
}
#endif

enum HostAction { case terminal, sftp, docker, processes, logs }

// Danh sách host dùng chung cho 3 tab; chạm host để mở terminal / SFTP / metrics.
struct HostPickerList: View {
    @Environment(AppModel.self) private var model
    let action: HostAction
    let title: String
    @State private var editingHost: Host?
    @State private var showHostSheet = false

    var body: some View {
        NavigationStack {
            List {
                Section("Máy chủ") {
                    ForEach(model.hosts) { host in
                        NavigationLink(value: host) {
                            VStack(alignment: .leading, spacing: 2) {
                                Text(host.label.isEmpty ? host.host : host.label).fontWeight(.medium)
                                Text("\(host.username)@\(host.host):\(host.port)")
                                    .font(.caption).foregroundStyle(.secondary)
                            }
                        }
                        .contextMenu {
                            Button("Sửa") { editingHost = host; showHostSheet = true }
                            Button("Xóa", role: .destructive) { model.delete(host: host) }
                        }
                    }
                    if model.hosts.isEmpty {
                        Text("Chưa có host — bấm icon server ở góc trên để thêm.")
                            .font(.caption).foregroundStyle(.secondary)
                    }
                }
            }
            .navigationTitle(title)
            .navigationDestination(for: Host.self) { host in destination(host) }
            .toolbar {
                ToolbarItem { NavigationLink { KeysView() } label: { Image(systemName: "key") } }
                ToolbarItem { NavigationLink { ServerListView() } label: { Image(systemName: "server.rack") } }
            }
            .sheet(isPresented: $showHostSheet) { HostEditView(host: editingHost) }
        }
    }

    @ViewBuilder
    private func destination(_ host: Host) -> some View {
        switch action {
        case .terminal: TerminalHostView(host: host)
        case .sftp:
            SingleBrowser(host: host)
                .navigationTitle(host.label.isEmpty ? host.host : host.label)
        case .docker: DockerView(host: host)
        case .processes: ProcessesView(host: host)
        case .logs: LogTailView(host: host)
        }
    }
}

// Terminal cho một host.
struct TerminalHostView: View {
    @Environment(AppModel.self) private var model
    let host: Host
    var body: some View {
        TerminalScreenView(config: model.config(for: host), manager: model.ssh)
            .navigationTitle(host.label.isEmpty ? host.host : host.label)
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
    }
}
