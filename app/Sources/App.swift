// tre360 SSH — app native macOS + iOS. SSH/SFTP chạy thẳng trên thiết bị (Citadel).
import SwiftUI

@main
struct Tre360SSHApp: App {
    @State private var model = AppModel()

    private var mainWindow: some Scene {
        #if os(macOS)
        WindowGroup {
            RootView()
                .modifier(UpdatePrompts())
                .environment(model)
                .preferredColorScheme(model.appearance.colorScheme)
        }
        .defaultSize(width: 1100, height: 720)
        .commands {
            CommandGroup(after: .appInfo) {
                Button("Kiểm tra bản mới…") { Task { await model.updates.check(manual: true) } }
            }
        }
        #else
        WindowGroup {
            RootView().environment(model)
                .preferredColorScheme(model.appearance.colorScheme)
        }
        #endif
    }

    var body: some Scene {
        mainWindow
        #if os(macOS)
        // ⌘, mở Cài đặt như mọi app macOS.
        Settings {
            SettingsView().environment(model)
                .preferredColorScheme(model.appearance.colorScheme)
                .frame(width: 520, height: 640)
        }
        #endif
    }
}
