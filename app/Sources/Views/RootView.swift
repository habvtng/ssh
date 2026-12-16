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
    /// Mục làm việc trên MỘT máy chủ đang chọn (macOS hiện cột chọn máy chủ cạnh thanh điều hướng).
    var needsHost: Bool {
        switch self {
        case .terminal, .processes, .logs, .docker, .sftp: return true
        case .metrics, .dual, .servers, .keys: return false
        }
    }
}

// View đang được giữ sống nhưng ẩn (Metrics) báo cho thanh công cụ biết để KHÔNG chồng nút của mình lên header.
private struct SectionActiveKey: EnvironmentKey { static let defaultValue = true }
// Bố cục rộng (macOS, iPad): Server/Khóa đã nằm ở thanh bên nên view con không tự thêm icon điều hướng / NavigationStack lồng.
private struct WideLayoutKey: EnvironmentKey { static let defaultValue = false }
extension EnvironmentValues {
    var wideLayout: Bool {
        get { self[WideLayoutKey.self] }
        set { self[WideLayoutKey.self] = newValue }
    }
    var sectionActive: Bool {
        get { self[SectionActiveKey.self] }
        set { self[SectionActiveKey.self] = newValue }
    }
}

struct RootView: View {
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var sizeClass
    #endif

    var body: some View {
        #if os(macOS)
        WideRootView()
        #else
        // iPad (cửa sổ đủ rộng) dùng bố cục 3 cột như macOS; iPhone / Split View hẹp giữ thanh tab dưới.
        if sizeClass == .regular {
            WideRootView()
        } else {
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
        }
        #endif
    }
}

// Bố cục kiểu NeoServer: [thanh chức năng] | [cột chọn máy chủ] | [chi tiết chức năng của máy chủ đó].
// Header chỉ hiện tên mục (+ nút riêng của mục đó). Chỉ GIỮ SỐNG Terminal (mỗi máy chủ một phiên) và Metrics
// (để đổi mục không mất phiên / lịch sử); các mục còn lại dựng lại theo máy chủ đang chọn, nên không có nút nào
// từ mục khác chồng lên header.
struct WideRootView: View {
    @Environment(AppModel.self) private var model
    @AppStorage("tressh.selectedHost") private var savedHost = ""
    @State private var selection: NavSection = .terminal
    @State private var hostId: UUID?
    @State private var openedTerminals: [UUID] = []
    @State private var metricsOpened = false
    @State private var editingHost: Host?
    @State private var showHostSheet = false
    @State private var deleting: Host?

    private var selectedHost: Host? { model.host(id: hostId) }
    private func name(_ h: Host) -> String { h.label.isEmpty ? h.host : h.label }

    var body: some View {
        NavigationSplitView {
            List(selection: Binding(get: { Optional(selection) }, set: { if let n = $0 { selection = n } })) {
                Section {
                    ForEach(NavSection.tools) { s in Label(s.title, systemImage: s.icon).tag(s) }
                }
                Section("Quản lý") {
                    ForEach(NavSection.manage) { s in Label(s.title, systemImage: s.icon).tag(s) }
                }
            }
            .navigationSplitViewColumnWidth(min: 160, ideal: 180, max: 240)
        } detail: {
            HStack(spacing: 0) {
                if selection.needsHost {
                    serverColumn.frame(width: 230)
                    Divider()
                }
                detail
            }
            #if os(macOS)
            .navigationTitle(selection.title)
            .navigationSubtitle(selection.needsHost ? (selectedHost.map(name) ?? "") : "")
            #else
            .navigationTitle(selection.needsHost ? selection.title + (selectedHost.map { " — " + name($0) } ?? "") : selection.title)
            .navigationBarTitleDisplayMode(.inline)
            #endif
        }
        .environment(\.wideLayout, true)
        .onAppear { restoreHost(); track() }
        .onChange(of: model.hosts.map(\.id)) { _, _ in restoreHost(); track() }
        .onChange(of: selection) { _, _ in track() }
        .onChange(of: hostId) { _, new in if let new { savedHost = new.uuidString }; track() }
        .sheet(isPresented: $showHostSheet) { HostEditView(host: editingHost) }
        .confirmationDialog(deleting.map { "Xóa server \"\(name($0))\"?" } ?? "", isPresented: Binding(get: { deleting != nil }, set: { if !$0 { deleting = nil } }), titleVisibility: .visible, presenting: deleting) { h in
            Button("Xóa", role: .destructive) { model.delete(host: h); deleting = nil }
            Button("Hủy", role: .cancel) { deleting = nil }
        } message: { h in Text("\(h.username)@\(h.host):\(h.port) sẽ bị xóa khỏi app cùng mật khẩu đã lưu.") }
    }

    // MARK: Trạng thái

    private func restoreHost() {
        if let id = hostId, model.hosts.contains(where: { $0.id == id }) { return }
        if let id = UUID(uuidString: savedHost), model.hosts.contains(where: { $0.id == id }) { hostId = id; return }
        hostId = model.hosts.first?.id
    }
    /// Ghi nhận mục/máy chủ đã mở để giữ sống đúng phần cần giữ.
    private func track() {
        if selection == .metrics { metricsOpened = true }
        if selection == .terminal, let id = hostId, !openedTerminals.contains(id) { openedTerminals.append(id) }
        openedTerminals.removeAll { id in !model.hosts.contains(where: { $0.id == id }) }
    }

    // MARK: Cột chọn máy chủ

    private var serverColumn: some View {
        VStack(spacing: 0) {
            List {
                ForEach(model.hosts) { h in
                    Button { hostId = h.id } label: {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(name(h)).fontWeight(.medium)
                            Text("\(h.username)@\(h.host):\(h.port)").font(.caption).foregroundStyle(.secondary)
                        }
                        .padding(.vertical, 2)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .listRowBackground(hostId == h.id ? Color.accentColor.opacity(0.22) : Color.clear)
                    .contextMenu {
                        Button { editingHost = h; showHostSheet = true } label: { Label("Sửa", systemImage: "pencil") }
                        Button(role: .destructive) { deleting = h } label: { Label("Xóa…", systemImage: "trash") }
                    }
                }
            }
            .listStyle(.plain)
            .overlay {
                if model.hosts.isEmpty {
                    Text("Chưa có server").font(.caption).foregroundStyle(.secondary)
                }
            }
            Divider()
            HStack {
                Button { editingHost = nil; showHostSheet = true } label: { Label("Thêm server", systemImage: "plus") }
                    .buttonStyle(.borderless)
                Spacer()
            }
            .padding(8)
        }
    }

    // MARK: Vùng chi tiết

    private var detail: some View {
        ZStack {
            // Terminal: mỗi máy chủ đã mở giữ một phiên sống, ẩn đi khi đang ở mục khác.
            ForEach(openedTerminals, id: \.self) { id in
                if let h = model.host(id: id) {
                    let active = selection == .terminal && hostId == id
                    TerminalScreenView(config: model.config(for: h), manager: model.ssh)
                        .id(h.id)
                        .opacity(active ? 1 : 0)
                        .allowsHitTesting(active)
                        .zIndex(active ? 1 : 0)
                }
            }
            if metricsOpened {
                let active = selection == .metrics
                MetricsListView()
                    .environment(\.sectionActive, active)
                    .opacity(active ? 1 : 0)
                    .allowsHitTesting(active)
                    .zIndex(active ? 1 : 0)
            }
            if selection != .terminal && selection != .metrics {
                other.background(.background).zIndex(2)
            }
            if selection == .terminal && selectedHost == nil { noHost.zIndex(2) }
        }
    }

    @ViewBuilder private var other: some View {
        switch selection {
        case .processes: perHost { ProcessesView(host: $0) }
        case .logs: perHost { LogTailView(host: $0) }
        case .docker: perHost { DockerView(host: $0) }
        case .sftp: perHost { SingleBrowser(host: $0) }
        case .dual: stacked { DualPaneView() }
        case .servers: stacked { ServerListView() }
        case .keys: stacked { KeysView() }
        case .terminal, .metrics: EmptyView()
        }
    }

    /// Dựng chi tiết cho máy chủ đang chọn; đổi máy chủ thì dựng lại hẳn (log/tiến trình/docker của máy cũ dừng, không để chạy ngầm).
    @ViewBuilder private func perHost<V: View>(@ViewBuilder _ make: (Host) -> V) -> some View {
        if let h = selectedHost {
            stacked { make(h) }.id(h.id)
        } else { noHost }
    }

    /// macOS cần NavigationStack riêng để đẩy màn con (vd chi tiết container); iPad thì cột detail của NavigationSplitView đã là stack,
    /// lồng thêm một cái sẽ ra hai thanh điều hướng.
    @ViewBuilder private func stacked<V: View>(@ViewBuilder _ content: () -> V) -> some View {
        #if os(macOS)
        NavigationStack { content() }
        #else
        content()
        #endif
    }

    private var noHost: some View {
        ContentUnavailableView("Chọn một máy chủ", systemImage: "server.rack",
                               description: Text(model.hosts.isEmpty ? "Chưa có server — bấm \"Thêm server\" ở cột bên trái." : "Chọn máy chủ ở cột bên trái."))
    }
}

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
