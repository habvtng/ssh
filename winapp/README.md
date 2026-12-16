# Tre SSH — bản Windows viết riêng bằng C# (WinForms)

Dành cho máy Windows **không chạy được bản Tauri** (thiếu WebView2/UCRT — Windows 7/8/Server 2012…), và cho ai muốn một file `.exe` nhỏ gọn không cần cài đặt:

| | Bản Tauri (`desktop/`) | Bản C# này (`winapp/`) |
|---|---|---|
| Giao diện | WebView2 (Edge) | WinForms — vẽ bằng Win32 có sẵn |
| Runtime cần có | WebView2 Runtime + UCRT | **.NET Framework 4.6.2** — Windows 10 1607+ / Server 2016+ có sẵn; **Windows 8 / Server 2012 phải cài thêm** |
| Kích thước | ~416 MB (kèm WebView2 offline) | **~7 MB, một file .exe** (đã nhúng sẵn các thư viện) |
| Tính năng | đủ (terminal, SFTP, snippet…) | **terminal SSH** + quản lý server + duyệt/copy file (SFTP) |

Không cần cài đặt: chép `TreSSH.exe` vào máy rồi chạy.

> **Đổi từ .NET 4.5 lên 4.6.2 (cố ý):** bản trước nhắm `net45` (có sẵn trên Windows 8/Server 2012) với SSH.NET 2020.0.2. Bản đó
> dính 2 lỗ hổng `ScpClient` nên không được dùng SCP. Bản vá (SSH.NET ≥ 2026.0.0) chỉ còn hỗ trợ `net462` trở lên, nên đã nâng
> theo. Hệ quả: máy Windows 8 / Server 2012 **phải cài .NET Framework 4.6.2** (bản cài offline của Microsoft) trước khi chạy.
> Máy Windows 10 1607+ / Server 2016+ không cần làm gì.

## Dùng thế nào

Bố cục kiểu NeoServer: **thanh bên** liệt kê server, **tab** bên phải.

### Terminal SSH

**Nhấp đúp** một server ở thanh bên (hoặc chọn rồi bấm *Terminal*) → mở tab terminal mới, kết nối ngay.
Mở được **nhiều phiên cùng lúc**, kể cả nhiều phiên tới cùng một server (đặt tên `web`, `web 2`, `web 3`…; mỗi phiên một kết nối SSH riêng).

- **Thanh tab:** mỗi tab có **chấm trạng thái** (cam = đang nối, xanh = đã nối, xám = shell đã thoát, đỏ = lỗi/mất kết nối) và nút **×**.
  Chọn tab của server nào thì cột server nhảy theo server đó.
- **Thanh công cụ** trên tab: **＋ Phiên mới** (`Ctrl+Shift+T`) · **⧉ Nhân đôi** · **✎ Đổi tên** · **↻ Kết nối lại** · **✕ Đóng phiên** (`Ctrl+Shift+W`) · **Đóng các phiên khác**.
  Chuột phải vào tab có cùng các mục; chuột giữa = đóng.
- **Đóng (kill) phiên đang kết nối thì hỏi xác nhận** — shell và mọi tiến trình đang chạy trong phiên bị ngắt (server gửi SIGHUP); phiên khác không ảnh hưởng.
  Phiên đã thoát/lỗi đóng thẳng, không hỏi. Thoát app khi còn phiên đang nối cũng hỏi.
- Shell thoát (`exit`, bị kill, mất mạng) → báo ngay trong terminal; nhấn `Enter` (hoặc **↻ Kết nối lại**) để nối lại, giữ nguyên lịch sử cuộn.

| Thao tác | Phím |
|---|---|
| Copy / dán | `Ctrl+Shift+C` / `Ctrl+Shift+V` (hoặc `Ctrl+Insert` / `Shift+Insert`) |
| Chuột phải | đang chọn chữ → copy; không thì → dán |
| Xem lại lịch sử (5000 dòng) | lăn chuột, hoặc `Shift+PageUp/PageDown` |
| Đổi cỡ chữ | `Ctrl` + lăn chuột, hoặc `Ctrl` `+` / `-` |
| Mất kết nối | nhấn `Enter` để kết nối lại |

Chạy được vim / nano / htop / less / tmux (màn hình phụ, 256 màu + truecolor, phím mũi tên application mode,
bracketed paste, đổi cỡ cửa sổ báo tới server). Gõ tiếng Việt qua Unikey/EVKey hoạt động như thường.

### Kiểm tra bản mới

**Trợ giúp → Kiểm tra bản mới…**, và tự kiểm tra lúc mở app (tối đa mỗi ngày một lần, tắt được ở cùng menu). App hỏi GitHub Releases
của `habvtng/ssh`, lấy bản mới nhất có tệp `TreSSH.exe` (bỏ nháp/thử nghiệm); có bản mới thì hiện ghi chú và nút **Tải về** (mở link trên
github.com — app **không** tự tải hay tự chạy gì). Không gửi thông tin server/tài khoản nào.

**Phát hành bản mới:** số phiên bản dạng `NĂM.THÁNG.BẢN VÁ` (vd `26.12.1`). Windows: push tag `v26.12.1` — CI tự đóng số đó vào exe và đưa lên Releases.
macOS: sửa `MARKETING_VERSION` trong `app/project.yml`, `xcodegen generate`, build, đóng `.dmg` và đính kèm vào cùng release.

### Giao diện: Sáng / Tối + bảng màu terminal

Menu **Cài đặt → Giao diện…** (`Ctrl+,`). Chọn là **áp dụng ngay** và được nhớ (`%APPDATA%\TreSSH\settings.json`).

- **Chế độ:** Theo hệ thống (tự đổi Sáng/Tối theo Windows) · Sáng · Tối. Bản Tối đổi cả thanh tiêu đề, menu, thanh công cụ, ô nhập, danh sách,
  thanh cuộn (Windows 10 1809+; bản cũ hơn chỉ đổi phần còn lại), tab, thẻ giám sát. Thanh điều hướng dọc bên trái luôn tối.
  Hộp thoại hệ thống (`MessageBox` hỏi xác nhận) vẫn theo giao diện Sáng của Windows — WinForms không đổi màu được.
- **Bảng màu terminal:** Mặc định, Campbell, Dracula, Solarized Dark/Light, One Dark, Nord, Gruvbox Dark, Tomorrow Night (có xem trước).
  Đổi là terminal đang mở đổi ngay — **kể cả chữ đã in** bằng màu ANSI (cả trong lịch sử cuộn); không mất phiên.
- Cách làm: `ThemeManager` đổi màu theo *ngữ nghĩa* — chỉ đổi những màu đang là màu hệ thống/màu theme (nền, chữ, chữ mờ, lỗi/cảnh báo/ổn…), còn màu
  riêng của từng control được giữ; control sinh ra sau (tab mới) tự được áp.

### Giám sát CPU / RAM / mạng / đĩa I/O

Bấm **Giám sát** ở thanh bên (hoặc *Server → Giám sát CPU / RAM*) → tab 📊 hiện một **thẻ cho mỗi server**:
thanh CPU (kèm số lõi), thanh RAM (đã dùng / tổng), **tốc độ mạng ↓ nhận / ↑ gửi**, **tốc độ đĩa đọc / ghi** (byte/giây),
và dòng chi tiết
(tải, thời gian chạy, % đĩa gốc, nhiệt độ nếu có). Màu theo mức: xanh < 70%, cam < 90%, đỏ còn lại.
**Biểu đồ lịch sử** cho CPU, mạng (↓ xanh dương, ↑ tím) và đĩa (đọc xanh ngọc, ghi cam), **chung một trục thời gian**:

- Cửa sổ tự co theo chu kỳ làm mới: 2–3s → 3 phút · 5s → 5 phút · 10s → 10 phút · 30s → 30 phút (luôn ~60 mẫu).
- **Rê chuột vào một biểu đồ** → con trỏ dọc xuất hiện ở cả ba biểu đồ cùng thời điểm kèm số chính xác (`12:03:41  ↓1.2M/s ↑340K/s`).
- **Server mất kết nối thì biểu đồ ĐỨT** ở khoảng đó (không nối liền, vì nối liền là vẽ ra số liệu không hề tồn tại).
- Thang trục Y tự co giãn theo bậc "đẹp" (… 500K · 1.0M · 2.0M · 5.0M …) và có **sàn** (mạng 10K/s, đĩa 100K/s): lưu lượng
  nhiễu như 84 B/s của chính phiên SSH đang đo không bị phóng đại thành đầy biểu đồ. Nhãn thang ghi ở góc (`tối đa 2.0M/s`).
- Lịch sử chỉ nằm trong bộ nhớ (tối đa 1 giờ / 2000 mẫu mỗi server) — đóng tab Giám sát là mất.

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

### Tiến trình + nút dừng (kill)

Mở bằng một trong các cách: nút **Tiến trình** ở thanh bên, chuột phải một server → *Xem tiến trình*, hoặc
**nhấp đúp vào thẻ** server ở tab Giám sát. Mỗi server một tab (mở lại sẽ chuyển tới tab cũ).

Bảng kiểu `top`: PID, người dùng, **CPU % tức thời**, RAM %, RAM, thời gian chạy, trạng thái (R chạy · S ngủ ·
D chờ I/O · Z zombie), dòng lệnh đầy đủ. Bấm tiêu đề cột để sắp xếp (mặc định CPU giảm dần), ô **Lọc** theo tên/PID/người
dùng, tự làm mới mỗi 3 giây (giữ nguyên dòng đang chọn và vị trí cuộn). CPU 100% = đầy một lõi (như `top`); tiến trình
nhiều luồng có thể vượt 100%. Luồng kernel (`[kworker/…]`) mặc định được ẩn.

**Dừng tiến trình** — chọn dòng rồi bấm nút, chuột phải, hoặc phím `Delete`:

| | Tín hiệu | Khi nào dùng |
|---|---|---|
| **Dừng (SIGTERM)** | 15 | Cách khuyên dùng: nhờ tiến trình tự thoát gọn gàng. Sau 1,2s app kiểm tra thật sự đã thoát chưa; nếu chưa sẽ báo để Bố cân nhắc *Buộc dừng* |
| **Buộc dừng (SIGKILL)** | 9 | Giết tức thì, tiến trình không kịp lưu dữ liệu/dọn dẹp. Chỉ dùng khi SIGTERM không có tác dụng |

Các chốt an toàn (kill là thao tác phá hoại trên server thật):

- Hộp xác nhận nêu rõ **server, PID, người dùng, dòng lệnh**; nút mặc định là **Không**. SIGKILL có thêm cảnh báo mất dữ liệu.
- Chỉ dừng **một** tiến trình mỗi lần (không chọn nhiều để tránh bấm nhầm hàng loạt).
- **Cấm** dừng PID 1, luồng kernel, và zombie (đã chết, chỉ tiến trình cha dọn được). Dừng `sshd` có cảnh báo riêng
  (có thể mất kết nối SSH tới server).
- **Chống nhầm do PID bị tái sử dụng:** danh sách đã cũ vài giây thì PID có thể thuộc tiến trình khác. Lệnh kill so
  *thời điểm khởi động* của tiến trình ngay trên server **trước khi** kill; không khớp thì từ chối ("PID này đã được giao cho
  tiến trình khác"). Đã kiểm chứng trên server thật: tiến trình không bị giết nhầm.
- Không đủ quyền (tiến trình thuộc người khác): báo rõ và hướng dẫn đăng nhập bằng root. App **không** tự dùng `sudo`.

Yêu cầu server Linux có lệnh `ps` (busybox hoặc procps — Debian/Ubuntu tối giản cần `apt install procps`).

### Theo dõi log file (`tail -F`)

Nút **Log file** ở thanh bên, chuột phải một server → *Theo dõi log file*, hoặc *Server → Theo dõi log file…*. Mỗi lần mở là một tab mới
(theo dõi nhiều file cùng lúc: nginx error + access, syslog…). Nhập đường dẫn (có gợi ý file log phổ biến + 12 đường dẫn gần đây của
server đó), chọn số dòng cuối muốn xem trước (0 – 5000), bấm **Bắt đầu** (hoặc Enter).

- **Màu theo mức**: lỗi đỏ (`[error]`, `fatal`, `Traceback`, HTTP 5xx…), cảnh báo cam (`warn`, `Failed password`, HTTP 4xx…), debug xám.
  Thông báo của chính `tail` (file bị xoay vòng, thiếu quyền…) và dòng của app (nối lại…) in nghiêng xanh, luôn hiện kể cả khi đang lọc.
- **Lọc tức thì** (gõ là lọc): chữ thường / **Regex** / phân biệt hoa-thường (**Aa**) / mức (*Cảnh báo trở lên*, *Chỉ lỗi*). Regex sai không làm
  mất log — ô lọc đỏ lên, thanh trạng thái báo lỗi. Regex bùng nổ backtracking bị ngắt sau 200ms thay vì treo giao diện. `Ctrl+F` focus ô lọc.
- **Tạm dừng** (log vẫn được nhận, chỉ ngừng cập nhật màn hình để Bố đọc), **Tự cuộn** (tự tắt khi Bố lăn chuột lên/bấm chọn dòng; `End` bật lại).
- `Ctrl+A` chọn hết, `Ctrl+C` sao chép dòng đã chọn, **Lưu…** ghi các dòng đang hiển thị (đã lọc) ra file.
- Giữ **20.000 dòng** gần nhất (danh sách ảo nên vẫn mượt). Log tràn nhanh hơn tốc độ vẽ hoặc tạm dừng quá lâu (> 300.000 dòng chờ) thì bỏ dòng
  *cũ nhất* và hiện bộ đếm "đã bỏ N dòng" trên thanh trạng thái.
- **Tự nối lại** khi rớt mạng (3s, 3s, 5s, 5s, 10s, 10s, 20s, 30s…, tối đa 40 lần liên tiếp). Các dòng ghi *trong lúc mất kết nối bị thiếu*
  (app chèn dòng báo rõ điều này). **Không bao giờ thử lại khi lỗi xác thực** (sai mật khẩu/khóa) hay khi chưa từng kết nối được lần nào —
  thử đăng nhập lặp là cách nhanh nhất để bị fail2ban khóa IP.

**Không để lại tiến trình `tail` mồ côi trên server.** `tail -F` chạy qua SSH không có PTY, khi app đóng hoặc rớt mạng thì `tail` của một file
log *im lặng* **không bao giờ chết** (chỉ chết khi ghi ra và dính SIGPIPE) — đã đo: chạy `tail -F` trần rồi đóng kết nối, 4 giây sau server vẫn còn
1 tiến trình `tail`. Mở tab vài chục lần là server tích đầy tiến trình thừa. Vì vậy lệnh gửi lên là `sh -c '… tail -F … & TP=$!; cat >/dev/null;
kill $TP'`: `cat` giữ stdin của kênh, kênh đóng thì `cat` nhận EOF và kill `tail`. Đã kiểm chứng trên server thật: dừng bình thường, nối lại, đóng tab
đều không còn `tail` nào.

**Đường dẫn được quote tuyệt đối** (nó nhúng vào lệnh shell): `LogCommand.Quote` + `--` + `~`→`"$HOME"`, từ chối xuống dòng/NUL. Test chạy thật qua
`sh`: 15 chuỗi độc hại (`$(…)`, backtick, `;`, `'`, `"`, `\`, khoảng trắng…) ra đúng nguyên văn; test tích hợp theo dõi file tên
`we ird'$(touch PWNED2)`x` — server không chạy lệnh nào. Yêu cầu server có `tail` hỗ trợ `-F` (GNU coreutils và busybox đều có; đã chạy trên
GNU coreutils 9.1 và busybox).

### Quản lý Docker

Nút **Docker** ở thanh bên (hoặc chuột phải server → *Quản lý Docker*). Mỗi server một tab, bốn tab con: **Container · Image · Volume · Network**
(tiêu đề hiện số lượng). Tự làm mới 5 giây — **chỉ khi tab đang hiển thị**, tab ở nền không gõ cửa server.

**Container** — cột tên, trạng thái, image, CPU %, RAM (có thể tắt ô *CPU/RAM* vì `docker stats` chậm ~1–2s), cổng (đã gộp trùng IPv4/IPv6), compose
project, thời điểm tạo, ID. Đã dừng → xám, tạm dừng → cam, `unhealthy`/`restarting`/`dead` → đỏ. Chọn nhiều dòng được:
**Chạy · Dừng · Khởi động lại · Tạm dừng · Bỏ tạm dừng · Xóa…** áp dụng cho cả nhóm (bỏ qua container không phù hợp, vd *Dừng* bỏ qua cái đã dừng).
Chọn đúng một container: **Log** (mở tab Log chạy `docker logs -f`, dùng chung bộ lọc/màu/tự nối lại), **Shell** (mở Terminal và tự gõ
`docker exec -it … bash||sh`; khóa nếu container không chạy), **Chi tiết** (`docker inspect` định dạng JSON, nhấp đúp cũng được). Chuột phải: *Chọn cả project*,
*Sao chép ID*.

**Image** — Pull… (có kiểm tra tên), Xóa (xóa theo `repo:tag` chỉ **gỡ tag đó**, image gốc còn nếu còn tag khác). **Volume** — Xóa (cảnh báo mất dữ liệu).
**Network** — chỉ xem (bridge/host/none là mạng có sẵn).

**Các chốt an toàn** (đây là công cụ phá hoại được trên server thật):

- **Định danh bị kiểm tra chặt trước khi vào lệnh shell**: ID container 12–64 hex thường, tên volume, tham chiếu image (`registry:port/repo:tag@sha256:…`). Sai định
  dạng (có `; $() \` ' " |`, khoảng trắng, bắt đầu bằng `-`, xuống dòng…) → **từ chối ngay ở phía client**, không "thử quote cho qua".
- **Dừng / Khởi động lại / Xóa đều hỏi xác nhận nêu TÊN từng mục** (tối đa 8 tên rồi "…và N mục khác"), nút mặc định là *Không*. Xóa container có hộp riêng:
  **-f** (buộc xóa container đang chạy) và **-v** (xóa cả volume ẩn danh) là hai ô tick tách rời, **tắt mặc định**; không tick -f thì container đang chạy
  không bị xóa. Xóa volume ghi rõ dữ liệu mất vĩnh viễn.
- **Không có `prune` / xóa hàng loạt**: chỉ tác động lên đúng những mục đang chọn.
- Lỗi được **dịch ra việc làm được**: thiếu quyền → "thêm user vào nhóm docker hoặc bật sudo"; daemon tắt → "systemctl start docker"; chưa cài docker; đang được dùng (image/volume).
  Nhận cả thông báo của Docker ≥ 28 (`failed to connect to the docker API…`) lẫn bản cũ (`Cannot connect to the Docker daemon…`).
- Ô **sudo** (mặc định tắt) chạy `sudo -n docker …`: `-n` = không hỏi mật khẩu, nên nếu cần mật khẩu thì báo lỗi rõ chứ không treo.

**Đã kiểm chứng trên Docker thật** (Docker 29.10.2, chạy ngay các lệnh của tab Docker trên máy dev; chỉ đụng tới đối tượng có nhãn `tre.test=1`, dọn theo nhãn đó):
42 ca — đọc đúng JSON thật (kể cả dữ liệu có sẵn: không bộ kiểm tra ID/tên nào loại nhầm container/image/volume thật), vòng đời
chạy/dừng/khởi động lại/tạm dừng, `docker logs -f` **không để lại tiến trình mồ côi** khi đóng kênh, `rm` không `-f` từ chối container đang chạy, gỡ tag không làm mất image gốc,
volume đang dùng → `InUse`, pull, vào shell, và phân loại lỗi bằng **thông báo thật của docker**. Việc này bắt được một lỗi: Docker mới đổi câu báo daemon tắt nên bộ phân loại cũ không nhận ra.

**Chưa kiểm chứng:** chưa chạy `docker` qua một kết nối SSH tới server có Docker thật (lớp SSH dùng chung với các tab khác và đã được test; còn lệnh docker thì đã test trực tiếp). Chưa có: `docker compose up/down`,
`prune`, theo dõi tiến độ khi pull (chỉ báo xong/lỗi), xem `docker events`. Rootless Docker / Podman chưa thử.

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
dotnet build -c Release        # → bin/Release/net462/TreSSH.exe
```

### Kiểm thử

```bash
# 359 ca: parser terminal + số đo + cảnh báo (đồng hồ giả lập) + tiến trình/kill + lịch sử biểu đồ + cổng SCP an toàn + lõi theo dõi log + lõi Docker (chạy được trên macOS/Linux, không cần server)
dotnet run --project winapp.tests

# 92 ca tích hợp với sshd THẬT: terminal (lệnh, màu, tiếng Việt, đổi cỡ cửa sổ, exit) + SFTP + copy 4 chiều + đo CPU/RAM/mạng/đĩa + cảnh báo + liệt kê/dừng tiến trình + SCP an toàn (gồm server độc hại giả) + theo dõi log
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

- `TargetFramework=net462` là mức thấp nhất mà **SSH.NET 2026.x** (bản đã vá lỗ hổng `ScpClient`) còn hỗ trợ — xem ghi chú ở đầu file.
  Muốn chạy lại trên .NET 4.5 thì phải lùi về SSH.NET 2020.0.2 và **không được dùng SCP** (mất cả bản vá).
- Các DLL phụ thuộc (SSH.NET, BouncyCastle, Newtonsoft.Json, System.Memory… — 14 file) được **nhúng vào .exe** (target `NhungDll`
  trong `.csproj`) và nạp lại lúc chạy bằng `AppDomain.AssemblyResolve` (xem `Program.cs`) → phát hành đúng một file.
  Selftest CI đọc một private key ed25519 để chắc chắn BouncyCastle nhúng nạp được trên Windows thật.
- Kiến trúc: `IFileSource` (trong `FileSources.cs`) có 2 hiện thực `LocalSource` / `SftpSource`,
  nên `Transfer.Copy` chỉ viết một lần mà chạy đủ 4 chiều máy↔server, server↔server, máy↔máy.
- **Terminal** gồm 4 lớp, tách để test được: `Terminal/TerminalScreen.cs` (parser VT100/xterm → lưới ký tự,
  không phụ thuộc WinForms) → `TermSession.cs` (SSH.NET `ShellStream`) → `TerminalView.cs` (vẽ GDI + phím + chuột)
  → `TerminalTab.cs` (tab, kết nối lại).
- **Terminal và SSH.NET:** bản 2020.0.2 buộc phải lách 3 chỗ (`ShellStream.Read` không chặn chờ; không có sự kiện `Closed`;
  không có API đổi cỡ cửa sổ → phải gọi `SendWindowChangeRequest` bằng reflection vào `ShellStream._channel`). Từ SSH.NET 2026 đã có
  `ShellStream.Closed` và `ChangeWindowSize` công khai nên **không còn reflection**; vòng đọc vẫn chờ bằng sự kiện nên đúng
  dù `Read()` chặn chờ hay không. `SshCommand.ExitStatus` giờ là `int?` — `null` (server không gửi mã thoát) phải coi là **lỗi**
  chứ không phải thành công (xem `ProcessClient.Kill`).
- **Giám sát** (`Monitor/`): `MetricsParser` (script + phân tích, không phụ thuộc WinForms) → `MetricsPoller`
  (một `SshClient` giữ lâu, không ném lỗi — lỗi nằm trong `HostMetric.Error`) → `MetricCard`/`MonitorPage`.
  Script lấy 2 mẫu `/proc/stat` cách 0,5s trong cùng một lần chạy nên không cần giữ trạng thái giữa các lần đo
  (cùng cách với app macOS). Lệnh gửi đi là `echo <base64> | base64 -d | sh` để chạy được dù shell đăng nhập là
  bash/fish/csh. Tốc độ tính theo **thời gian thực** giữa 2 mẫu (đọc từ `/proc/uptime`) chứ không giả định đúng 0,5s; số lớn in bằng
  `printf "%.0f"` vì `mawk 1.3.3` (Ubuntu 18.04) in số ≥ 2³¹ ra dạng khoa học. Đã chạy script trên busybox awk,
  mawk 1.3.3 và 1.3.4. Số đọc bằng `InvariantCulture` (Windows tiếng Việt dùng dấu phẩy thập phân). Script ghép bằng
  `"\n"` tường minh, không dùng chuỗi nguyên văn nhiều dòng (checkout CRLF trên Windows sẽ làm hỏng script).
- **Docker** (`Docker/`): `DockerCore.cs` thuần logic (`DockerParser` đọc `--format '{{json .}}'` — JSON chứ không tách bằng `|` vì tên/cổng có thể chứa ký tự lạ;
  `DockerCmd` kiểm tra định danh + dựng lệnh; `DockerResult.Classify`; `DockerActions` trạng thái nút theo lựa chọn; `DockerConfirm`) → `DockerClient.cs` (một `SshClient`
  giữ lâu) → `DockerPage.cs` (bốn lưới dùng chung `Grid<T>`, giữ lựa chọn theo ID qua các lần làm mới). Regex định danh dùng `\z` chứ **không** `$`: `$` của .NET còn khớp
  trước một ký tự xuống dòng cuối nên `"abc\n"` lọt qua (đã gặp ở Docker và ở bộ kiểm tra `startTicks` của nút dừng tiến trình — cả hai đã sửa, có test).
  `docker logs -f` dùng lại `LogCommand.WrapFollow` (chống tiến trình mồ côi) và `LogSession` nhận một hàm dựng lệnh thay vì chỉ đường dẫn file.
- **Log** (`Logs/`): `LogCore.cs` thuần logic (`LineSplitter` cắt byte → dòng chịu được UTF-8 bị cắt đôi giữa hai gói, ANSI bị cắt giữa chừng,
  dòng dài; `LogLevels`, `LogFilter`, `LogBuffer` bộ đệm vòng cắt dư 10% để không cắt ở mỗi dòng, `LogCommand`, `LogPathStore`) → `LogSession.cs`
  (kết nối + tự nối lại, đọc `SshCommand.OutputStream`; vòng đọc đúng dù `Read()` chặn chờ hay trả 0) → `LogPage.cs` (ListView `VirtualMode`,
  hàng đợi + bộ định thời 100ms để luồng SSH không đụng giao diện).
- **Biểu đồ** (`Monitor/MetricHistory.cs` thuần logic + vẽ trong `MetricCard`): X là THỜI GIAN thực của từng mẫu chứ không
  phải số thứ tự → đổi chu kỳ giữa chừng trục vẫn đúng. Đoạn đứt = ô NaN hoặc hai mẫu cách nhau > 2,5 × chu kỳ + 1s
  (`IsGap`). Thang dùng bậc nhị phân (1/2/5 × 1024ᵏ) để nhãn khớp `MetricFormat.Bytes` (không ra "1.9M/s").
- **Tiến trình** (`Monitor/ProcessInfo.cs`, `ProcessClient.cs`, `ProcessPage.cs`): CPU% lấy từ chênh lệch `utime+stime`
  của `/proc/PID/stat` giữa 2 mẫu cách ~0,5s (KHÔNG dùng cột `%CPU` của `ps` — đó là trung bình từ lúc khởi động, không
  khớp `top`). `/proc/PID/stat` có `comm` chứa dấu cách/ngoặc nên tách theo dấu `)` **cuối cùng**. Tên + dòng lệnh +
  RSS lấy từ `ps` (procps dùng `-ewwo pid=,user:32=,…`, busybox dùng cú pháp đơn giản — script tự thử cả hai; đã chạy trên
  busybox, procps-ng 3.3.12 và 4.0.2). `ProcInfo.Name` bỏ dấu `:` thừa (`nginx: worker` → `nginx`) — không thì cảnh báo
  khi dừng `sshd` không bao giờ khớp. `ProcessKiller.BuildCommand` từ chối PID ≤ 1, tín hiệu khác 15/9 và `startTicks`
  không phải toàn chữ số (giá trị này nhúng vào lệnh shell → chống chèn lệnh).
- **Cảnh báo** (`Monitor/AlertEngine.cs`): bộ máy THUẦN logic, thời gian truyền vào (`Evaluate(id, name, metric, now)`)
  nên test được bằng đồng hồ giả lập — không cần chờ 60 giây thật. `HostMetric.Unreachable` phân biệt lỗi kết nối thật
  với "nối được nhưng không có /proc". Hằng số `HysteresisPct = 3`, `MinOfflineFailures = 2`. Icon khay phải gỡ ở
  `OnFormClosing` (`Visible = false; Dispose()`), nếu không nó nằm lại ở khay đến khi rê chuột qua.
- **Giới hạn terminal hiện tại:** chưa có chuột cho vim/tmux (mouse reporting), chưa vẽ ký tự rộng 2 ô (CJK/emoji),
  chưa chia pane, chưa có theme tùy chỉnh. **Giám sát** chưa chạy nền khi đóng tab (xem mục Cảnh báo), chưa cảnh báo theo mạng/đĩa I/O, và lịch sử biểu đồ không được lưu lại giữa các lần mở app.
- **SCP — chỉ được dùng qua `SafeScp.Create()`** (`Scp/SafeScp.cs`). Nâng SSH.NET lên ≥ 2026.0.0 **không tự làm SCP an toàn**:
  - *GHSA-q939-rpr3-3284* (server độc hại ghi file ra ngoài thư mục đích khi tải đệ quy qua tên `../`): **đã vá bằng việc nâng phiên bản**
    — client ném `ScpException`. Đã kiểm chứng bằng một server SCP giả độc hại: bản 2020.0.2 ghi được file/thư mục ra ngoài, bản 2026.0.1 thì không.
  - *GHSA-mggc-4xg6-vcxf* (chèn lệnh qua đường dẫn): bản vá **không đổi cách quote mặc định** (`DoubleQuote`) — chỉ đánh dấu lỗi thời
    các constructor tự chọn mặc định và thêm constructor bắt buộc truyền cách quote. Đã kiểm chứng trên sshd thật: tải file tên
    `evil$(touch PWNED).txt` bằng constructor mặc định **vẫn chạy lệnh `touch PWNED` trên server, cả ở 2020.0.2 lẫn 2026.0.1**;
    với `RemotePathTransformation.ShellQuote` thì tải đúng nội dung và không chạy lệnh nào.
  - Vì vậy: `winapp.csproj` đặt `WarningsAsErrors=CS0618` (gọi constructor lỗi thời = lỗi biên dịch), và `winapp.tests` quét mã
    nguồn — ngoài `SafeScp.cs` không được có `new ScpClient(` hay `RemotePathTransformation.DoubleQuote/None`.
  - Giới hạn: `ShellQuote` giả định server dùng shell POSIX (bash/dash/ash/zsh) — đúng với Linux. Server dùng shell lạ (csh, thiết bị
    mạng) thì dùng SFTP (`SftpClient`, không qua shell nên không có loại lỗi này). SSH.NET khuyến nghị SFTP khi có thể.
  - Hiện app chưa có tính năng nào dùng SCP (copy file vẫn qua SFTP); `SafeScp` là cổng sẵn sàng khi cần, ví dụ cho server tắt
    subsystem SFTP.
