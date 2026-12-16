# Tre SSH — bản Windows viết riêng bằng C# (WinForms)

Dành cho **Windows đời cũ** (Windows 8 / Server 2012 trở lên), nơi bản Tauri không chạy được:

| | Bản Tauri (`desktop/`) | Bản C# này (`winapp/`) |
|---|---|---|
| Giao diện | WebView2 (Edge) | WinForms — vẽ bằng Win32 có sẵn |
| Runtime cần có | WebView2 Runtime + UCRT | **.NET Framework 4.5 — có sẵn trong Windows 8/Server 2012** |
| Kích thước | ~416 MB (kèm WebView2 offline) | **1.7 MB, một file .exe** |
| Tính năng | đủ (terminal, SFTP, snippet…) | **terminal SSH** + quản lý server + duyệt/copy file (SFTP) |

Không cần cài đặt: chép `TreSSH.exe` vào máy rồi chạy.

## Dùng thế nào

Bố cục kiểu NeoServer: **thanh bên** liệt kê server, **tab** bên phải.

### Terminal SSH

**Nhấp đúp** một server ở thanh bên (hoặc chọn rồi bấm *Terminal*) → mở tab terminal mới, kết nối ngay.
Mở được nhiều tab, kể cả nhiều phiên tới cùng một server. Đóng tab: chuột giữa hoặc chuột phải vào tiêu đề.

| Thao tác | Phím |
|---|---|
| Copy / dán | `Ctrl+Shift+C` / `Ctrl+Shift+V` (hoặc `Ctrl+Insert` / `Shift+Insert`) |
| Chuột phải | đang chọn chữ → copy; không thì → dán |
| Xem lại lịch sử (5000 dòng) | lăn chuột, hoặc `Shift+PageUp/PageDown` |
| Đổi cỡ chữ | `Ctrl` + lăn chuột, hoặc `Ctrl` `+` / `-` |
| Mất kết nối | nhấn `Enter` để kết nối lại |

Chạy được vim / nano / htop / less / tmux (màn hình phụ, 256 màu + truecolor, phím mũi tên application mode,
bracketed paste, đổi cỡ cửa sổ báo tới server). Gõ tiếng Việt qua Unikey/EVKey hoạt động như thường.

### Giám sát CPU / RAM / mạng / đĩa I/O

Bấm **Giám sát** ở thanh bên (hoặc *Server → Giám sát CPU / RAM*) → tab 📊 hiện một **thẻ cho mỗi server**:
thanh CPU (kèm số lõi), thanh RAM (đã dùng / tổng), biểu đồ CPU ~3 phút gần nhất, **tốc độ mạng ↓ nhận / ↑ gửi**,
**tốc độ đĩa đọc / ghi** (byte/giây), và dòng chi tiết
(tải, thời gian chạy, % đĩa gốc, nhiệt độ nếu có). Màu theo mức: xanh < 70%, cam < 90%, đỏ còn lại.
Chu kỳ làm mới chọn 2 / 3 / 5 / 10 / 30 giây; mỗi server giữ **một kết nối SSH** dùng lại mọi lần đo,
mất kết nối thì thẻ báo lỗi (giữ số cũ) và tự nối lại ở lần đo sau.

Mạng cộng byte của các interface **vật lý**: bỏ `lo` và interface ảo (`docker*`, `veth*`, `br-*`, `virbr*`, `cni*`,
`flannel*`, `cali*`, `kube*`) — không thì traffic container bị đếm lặp qua veth + docker0 + eth0 trên máy chạy Docker.
Đĩa cộng các đĩa **nguyên** (`sd*`, `vd*`, `xvd*`, `nvme*n*`, `mmcblk*`), không cộng phân vùng để khỏi đếm đôi.
Máy không có interface/đĩa vật lý nhìn thấy được (container, VPS dùng `dm-`/`md`) thì dòng đó hiện **—** thay vì số 0.

Yêu cầu server **Linux** (đọc `/proc`) có `awk`, `sh`, `base64`. Xem script đo:
`dotnet run --project winapp.tests -- --print-script`.

### Cảnh báo vượt ngưỡng

Nút **⚠ Cảnh báo…** trên thanh công cụ tab Giám sát. Mặc định bật: CPU ≥ 90%, RAM ≥ 90%, đĩa gốc ≥ 90%,
mất kết nối — mỗi loại bật/tắt và đặt ngưỡng riêng. Khi có cảnh báo:

- thẻ server **viền đỏ** và nêu rõ cảnh báo (vd `⚠ CPU 97% · Đĩa 93%`);
- **thông báo ở khay hệ thống** (bấm vào thông báo → đưa cửa sổ lên và mở tab Giám sát) + âm thanh (tắt được);
- ghi vào **nhật ký cảnh báo** ở đáy tab (300 dòng gần nhất, màu đỏ = cảnh báo, xanh = đã ổn).

Quy tắc để không bị làm phiền:

| Quy tắc | Chi tiết |
|---|---|
| Phải kéo dài mới báo | mặc định **1 phút** (chọn: ngay / 30 giây / 1 / 2 / 5 / 10 phút) — một cú nhảy 3 giây không báo |
| Mỗi sự cố báo một lần | cao mãi không báo lặp; khi hồi phục báo **"đã ổn"** |
| Độ trễ 3 điểm % | đã báo ở 90% thì phải xuống dưới 87% mới coi là ổn → số đo dao động 89↔91% không gây báo/tắt liên tục |
| Mất kết nối | cần ≥ 2 lần đo lỗi liên tiếp **và** đủ thời gian; chỉ tính lỗi kết nối thật — server không phải Linux **không** bị báo là mất kết nối |
| Đang mất kết nối | giữ nguyên cảnh báo CPU/RAM cũ (không "ổn" giả vì thiếu số đo) |

Cấu hình lưu ở `%APPDATA%\TreSSH\alerts.json` (file hỏng → dùng mặc định, không làm app không mở được).

> ⚠ **Giới hạn quan trọng:** cảnh báo chỉ hoạt động **khi tab 📊 Giám sát còn mở** (để ở nền được, không cần đang xem).
> Đóng tab hoặc đóng app = ngừng giám sát, không có cảnh báo nào. Đây chưa phải dịch vụ chạy nền.
> Windows bật **Focus Assist / Không làm phiền** có thể ẩn thông báo ở khay (nhật ký và viền đỏ vẫn có).

### Tab File (2 khung)

1. **Server → Quản lý server**: thêm server (mật khẩu hoặc file private key + passphrase).
2. Mỗi khung (trái/phải) chọn nguồn: **Máy này** hoặc một server.
3. **Kéo–thả** file/thư mục từ khung này sang khung kia để copy — hoặc chọn rồi bấm `Copy →`.
   - Thả lên một thư mục trong danh sách = copy vào bên trong thư mục đó.
   - Kéo thẳng file/thư mục **từ Explorer** vào khung server cũng upload được.
4. Nút `Dừng` hủy giữa chừng; thanh dưới cùng hiện tiến độ (đã copy / tổng, %).

Copy thư mục là đệ quy, đọc–ghi theo chunk 256 KB nên file lớn không ngốn RAM.

Đi lên quá gốc ổ đĩa (`C:\`) thì khung hiện **danh sách ổ đĩa** để chọn ổ khác.

## Dữ liệu

`%APPDATA%\TreSSH\hosts.json` — danh sách server. Mật khẩu và passphrase mã hóa bằng **DPAPI**
theo tài khoản Windows đang đăng nhập: chép file sang máy khác hoặc user khác thì phần mật khẩu
không giải mã được (phải nhập lại), các thông tin còn lại vẫn dùng được.

## Build

Cần .NET SDK (bản nào cũng được, ≥ 6). Build được **cả trên macOS/Linux** vì reference assemblies
của .NET Framework lấy từ NuGet:

```bash
cd winapp
dotnet build -c Release        # → bin/Release/net45/TreSSH.exe
```

### Kiểm thử

```bash
# 116 ca: parser terminal + phân tích số đo + bộ máy cảnh báo (đồng hồ giả lập) (chạy được trên macOS/Linux, không cần server)
dotnet run --project winapp.tests

# 35 ca tích hợp với sshd THẬT: terminal (lệnh, màu, tiếng Việt, đổi cỡ cửa sổ, exit) + SFTP + copy 4 chiều + đo CPU/RAM/mạng/đĩa + cảnh báo với số đo thật
docker run -d --name tre-sshd -p 2299:22 alpine:3.20 sh -c "apk add --no-cache openssh openssh-sftp-server bash >/dev/null \
  && ssh-keygen -A >/dev/null && echo 'root:treTest123' | chpasswd \
  && sed -i 's/^#\?PermitRootLogin.*/PermitRootLogin yes/; s/^#\?PasswordAuthentication.*/PasswordAuthentication yes/' /etc/ssh/sshd_config \
  && mkdir -p /srv/data/sub && echo hello > /srv/data/a.txt && exec /usr/sbin/sshd -D -e"
dotnet run --project winapp.tests -- --integration 127.0.0.1 2299 root treTest123 /srv/data
docker rm -f tre-sshd
```

CI: [`.github/workflows/windows-csharp.yml`](../.github/workflows/windows-csharp.yml) build trên
`windows-latest`, tự kiểm tra `.exe` chạy độc lập (`--selftest`) rồi đưa lên artifact
`tre-ssh-winforms`; push tag `v*` thì lên Releases.

## Ghi chú kỹ thuật

- `TargetFramework=net45` là **cố ý** — đó là bản .NET Framework in-box của Windows 8/Server 2012.
  Nâng lên net462/net48 là máy đời đó phải cài thêm runtime, đúng cái bẫy đang muốn tránh.
- `SSH.NET 2020.0.2` là bản cuối còn asset `net40` (chạy được trên 4.5). Bản mới hơn đòi net462.
- Hai DLL phụ thuộc được **nhúng vào .exe** (target `NhungDll` trong `.csproj`) và nạp lại lúc chạy
  bằng `AppDomain.AssemblyResolve` (xem `Program.cs`) → phát hành đúng một file.
- Kiến trúc: `IFileSource` (trong `FileSources.cs`) có 2 hiện thực `LocalSource` / `SftpSource`,
  nên `Transfer.Copy` chỉ viết một lần mà chạy đủ 4 chiều máy↔server, server↔server, máy↔máy.
- **Terminal** gồm 4 lớp, tách để test được: `Terminal/TerminalScreen.cs` (parser VT100/xterm → lưới ký tự,
  không phụ thuộc WinForms) → `TermSession.cs` (SSH.NET `ShellStream`) → `TerminalView.cs` (vẽ GDI + phím + chuột)
  → `TerminalTab.cs` (tab, kết nối lại).
- **Bẫy SSH.NET 2020.0.2** (đã gặp khi test với sshd thật, đừng quên): `ShellStream.Read` **không chặn chờ**
  (hết dữ liệu là trả 0 ngay) nên phải chờ bằng sự kiện `DataReceived`; không có sự kiện `Closed` nên đọc
  `IsOpen` của kênh nội bộ; không có API đổi cỡ cửa sổ nên gọi `SendWindowChangeRequest` bằng reflection.
  Hai việc sau đều đi qua reflection vào `ShellStream._channel` — nâng SSH.NET lên bản khác thì chạy lại test tích hợp.
- **Giám sát** (`Monitor/`): `MetricsParser` (script + phân tích, không phụ thuộc WinForms) → `MetricsPoller`
  (một `SshClient` giữ lâu, không ném lỗi — lỗi nằm trong `HostMetric.Error`) → `MetricCard`/`MonitorPage`.
  Script lấy 2 mẫu `/proc/stat` cách 0,5s trong cùng một lần chạy nên không cần giữ trạng thái giữa các lần đo
  (cùng cách với app macOS). Lệnh gửi đi là `echo <base64> | base64 -d | sh` để chạy được dù shell đăng nhập là
  bash/fish/csh. Tốc độ tính theo **thời gian thực** giữa 2 mẫu (đọc từ `/proc/uptime`) chứ không giả định đúng 0,5s; số lớn in bằng
  `printf "%.0f"` vì `mawk 1.3.3` (Ubuntu 18.04) in số ≥ 2³¹ ra dạng khoa học. Đã chạy script trên busybox awk,
  mawk 1.3.3 và 1.3.4. Số đọc bằng `InvariantCulture` (Windows tiếng Việt dùng dấu phẩy thập phân). Script ghép bằng
  `"\n"` tường minh, không dùng chuỗi nguyên văn nhiều dòng (checkout CRLF trên Windows sẽ làm hỏng script).
- **Cảnh báo** (`Monitor/AlertEngine.cs`): bộ máy THUẦN logic, thời gian truyền vào (`Evaluate(id, name, metric, now)`)
  nên test được bằng đồng hồ giả lập — không cần chờ 60 giây thật. `HostMetric.Unreachable` phân biệt lỗi kết nối thật
  với "nối được nhưng không có /proc". Hằng số `HysteresisPct = 3`, `MinOfflineFailures = 2`. Icon khay phải gỡ ở
  `OnFormClosing` (`Visible = false; Dispose()`), nếu không nó nằm lại ở khay đến khi rê chuột qua.
- **Giới hạn terminal hiện tại:** chưa có chuột cho vim/tmux (mouse reporting), chưa vẽ ký tự rộng 2 ô (CJK/emoji),
  chưa chia pane, chưa có theme tùy chỉnh. **Giám sát** chưa có danh sách tiến trình, chưa chạy nền khi đóng tab (xem mục Cảnh báo), chưa cảnh báo theo mạng/đĩa I/O, và chưa vẽ biểu đồ lịch sử cho mạng/đĩa (chỉ CPU).
- **Lỗ hổng đã biết của SSH.NET 2020.0.2:** GHSA-mggc-4xg6-vcxf và GHSA-q939-rpr3-3284 — cả hai nằm ở `ScpClient`.
  App chỉ dùng `SftpClient` + `ShellStream` nên không bị ảnh hưởng. **Đừng thêm `ScpClient`** nếu chưa nâng
  SSH.NET lên ≥ 2026.0.0 (bản đó không còn target net45 → phải bỏ ràng buộc chạy trên Windows 8/Server 2012).
