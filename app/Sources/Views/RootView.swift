// Màn chính. macOS: thanh điều hướng dọc kiểu NeoServer (Terminal · Metrics · Tiến trình · Log · Docker · SFTP · 2 Server · Server · Khóa).
// iOS: thanh tab dưới (quá 5 mục thì iOS tự gom vào "Khác").
import SwiftUI

enum NavSection: String, CaseIterable, Identifiable {
    case terminal, metrics, processes, logs, docker, sftp, dual, servers, keys, settings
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
        case .settings: return "Cài đặt"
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
        case .settings: return "gearshape"
        }
    }
    /// Các mục công cụ (nhóm trên) và các mục quản lý (nhóm dưới) của thanh bên.
    static let tools: [NavSection] = [.terminal, .metrics, .processes, .logs, .docker, .sftp, .dual]
    static let manage: [NavSection] = [.servers, .keys, .settings]
    /// Mục làm việc trên MỘT máy chủ đang chọn (macOS hiện cột chọn máy chủ cạnh thanh điều hướng).
    var needsHost: Bool {
        switch self {
        case .terminal, .processes, .logs, .docker, .sftp: return true
        case .metrics, .dual, .servers, .keys, .settings: return false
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
                NavigationStack { SettingsView() }
                    .tabItem { Label("Cài đặt", systemImage: NavSection.settings.icon) }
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
    @State private var metricsOpened = false
    @State private var hostSheet: HostSheetItem?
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
        .onAppear { restoreHost(); track(); ensureSession() }
        .onChange(of: model.hosts.map(\.id)) { _, _ in restoreHost(); track() }
        .onChange(of: selection) { _, _ in track(); ensureSession() }
        .onChange(of: hostId) { _, new in if let new { savedHost = new.uuidString }; track(); ensureSession() }
        // Chọn tab phiên của server khác → cột máy chủ nhảy theo.
        .onChange(of: model.terminals.selectedID) { _, _ in
            if selection == .terminal, let s = store.selected, s.hostId != hostId { hostId = s.hostId }
        }
        .sheet(item: $hostSheet) { HostEditView(host: $0.host) }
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
    /// Ghi nhận mục đã mở để giữ sống Metrics.
    private func track() {
        if selection == .metrics { metricsOpened = true }
    }

    private var store: TerminalStore { model.terminals }

    /// Vào mục Terminal / đổi máy chủ: chưa có phiên nào tới máy chủ đó thì mở phiên đầu; có rồi thì chọn phiên gần nhất.
    /// (Không gọi sau khi đóng phiên — đóng hết phiên thì để trống chứ không tự mở lại.)
    private func ensureSession() {
        guard selection == .terminal, let h = selectedHost else { return }
        let mine = store.sessions(for: h.id)
        if mine.isEmpty { openSession(h) }
        else if store.selected?.hostId != h.id, let last = mine.last { store.select(last) }
    }

    private func openSession(_ h: Host) {
        store.open(host: h, config: model.config(for: h), manager: model.ssh)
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
                        Button { hostSheet = HostSheetItem(host: h) } label: { Label("Sửa", systemImage: "pencil") }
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
                Button { hostSheet = HostSheetItem(host: nil) } label: { Label("Thêm server", systemImage: "plus") }
                    .buttonStyle(.borderless)
                Spacer()
            }
            .padding(8)
        }
    }

    // MARK: Vùng chi tiết

    private var detail: some View {
        ZStack {
            if selection == .terminal { terminalPane.background(.background).zIndex(2) }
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
        }
    }

    /// Terminal: thanh tab MỌI phiên (mọi server) + phiên đang chọn. Phiên sống trong store nên rời mục này không mất phiên.
    private var terminalPane: some View {
        VStack(spacing: 0) {
            TerminalTabBar(store: store, sessions: store.sessions, canOpen: selectedHost != nil) { hid in
                if let h = model.host(id: hid ?? hostId) { openSession(h) }
            }
            Divider()
            if let s = store.selected {
                TerminalSessionHost(session: s).id(s.id)
            } else {
                ContentUnavailableView {
                    Label("Chưa có phiên terminal", systemImage: "terminal")
                } description: {
                    Text(selectedHost == nil ? "Chọn một máy chủ ở cột bên trái." : "Bấm ＋ (⌘T) để mở phiên mới tới \(selectedHost.map(name) ?? "").")
                } actions: {
                    if let h = selectedHost { Button("Mở phiên mới") { openSession(h) } }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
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
        case .settings: stacked { SettingsView() }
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
    @State private var hostSheet: HostSheetItem?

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
                                if action == .terminal {
                                    let n = model.terminals.sessions(for: host.id).count
                                    if n > 0 { Label("\(n) phiên đang mở", systemImage: "terminal").font(.caption2).foregroundStyle(.green) }
                                }
                            }
                        }
                        .contextMenu {
                            Button("Sửa") { hostSheet = HostSheetItem(host: host) }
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
            .sheet(item: $hostSheet) { HostEditView(host: $0.host) }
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

// Terminal cho một host (iPhone / cửa sổ hẹp): thanh tab các phiên của host này. Phiên sống trong store nên quay lại danh sách
// host KHÔNG đóng phiên — muốn ngắt thì bấm × trên tab.
struct TerminalHostView: View {
    @Environment(AppModel.self) private var model
    let host: Host
    private var store: TerminalStore { model.terminals }
    private var mine: [TerminalSession] { store.sessions(for: host.id) }
    private var current: TerminalSession? {
        if let s = store.selected, s.hostId == host.id { return s }
        return mine.last
    }
    private func open() { store.open(host: host, config: model.config(for: host), manager: model.ssh) }

    var body: some View {
        VStack(spacing: 0) {
            TerminalTabBar(store: store, sessions: mine, canOpen: true) { _ in open() }
            Divider()
            if let s = current {
                TerminalSessionHost(session: s).id(s.id)
            } else {
                ContentUnavailableView {
                    Label("Chưa có phiên terminal", systemImage: "terminal")
                } actions: {
                    Button("Mở phiên mới") { open() }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
        .navigationTitle(host.label.isEmpty ? host.host : host.label)
        #if os(iOS)
        .navigationBarTitleDisplayMode(.inline)
        #endif
        .onAppear {
            if mine.isEmpty { open() } else if let c = current { store.select(c) }
        }
    }
}
