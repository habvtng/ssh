// Hộp thoại mời tải bản mới + thông báo kết quả kiểm tra (chỉ macOS; iOS cập nhật theo cách cài của iOS).
import SwiftUI

#if os(macOS)
struct UpdatePrompts: ViewModifier {
    @Environment(AppModel.self) private var model
    @Environment(\.openURL) private var openURL

    func body(content: Content) -> some View {
        @Bindable var up = model.updates
        content
            // macOS chỉ hiện tối đa 3 nút trong alert — thêm nút thứ tư sẽ làm mất "Để sau".
            .alert("Có bản mới \(up.offer?.version ?? "")", isPresented: Binding(get: { up.offer != nil }, set: { if !$0 { up.offer = nil } }), presenting: up.offer) { u in
                Button("Tải về") { openURL(u.downloadURL); up.offer = nil }
                Button("Bỏ qua bản này") { up.skip(u); up.offer = nil }
                Button("Để sau", role: .cancel) { up.offer = nil }
            } message: { u in
                Text("Đang dùng \(up.currentVersion). Tải \(u.assetName), mở và kéo app vào Applications để thay bản cũ."
                     + (u.notes.isEmpty ? "" : "\n\n\(u.notes.prefix(400))"))
            }
            .alert("Kiểm tra bản mới", isPresented: Binding(get: { up.message != nil }, set: { if !$0 { up.message = nil } })) {
                Button("OK", role: .cancel) { up.message = nil }
            } message: { Text(up.message ?? "") }
            .task { await up.checkAtLaunch() }
    }
}
#endif
