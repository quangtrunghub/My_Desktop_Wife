# MyDesktopWife

> Just my wife on desktop for me

Ứng dụng desktop companion kết hợp **Hình nền động phong cách Hyprland** chạy ngầm nhẹ trên Windows (`.NET 10` + `WPF` + `WinForms` + `WebView2` + `Spine 4.1 WebGL` + `NAudio WASAPI`). Hỗ trợ chạy song song và bật/tắt độc lập 2 chế độ: **Desktop Pet nổi** và **Hình nền động**.

---

## Tính năng nổi bật

### 1. Chế độ Desktop Pet nổi (Spine 2D gốc)
- **3 nhân vật / 6 bộ trang phục Spine 4.1 động:**
  - **Marian** (*Last Affection — Váy cưới* & *Queen — Mặc định*):
    - *Dáng ngồi chiến đấu:* Click nhanh nạp đạn (`cover_reload`); **nhấn giữ chuột trái** chuyển mượt sang ngắm xoay theo con trỏ chuột và bắn hạ **2 mini Rapture + 1 mini Chatterbox** ngay trên màn hình, thả tay tự rút về nghỉ.
    - *Dáng đứng Lobby:* Hoạt ảnh tương tác như trong game kèm lời thoại riêng từng trang phục.
  - **Guilty: Mighty Bunny** (*Dáng đứng*): Bấm để đổi tư thế và giữ nguyên, bấm lại để về tư thế gốc.
  - **Ade: Agent Bunny** (*Dáng đứng*): Biểu cảm đồng bộ trực tiếp theo từng câu thoại.
- **Giọng nói JP / EN phân tách riêng từng nhân vật** tại `Assets/Voices/{marian,guilty,ade}/{JP,EN}/...`, đổi ngôn ngữ & tăng/giảm âm lượng nhanh từ Cài đặt, menu chuột phải hoặc khay hệ thống.
- **Hitbox bấm xuyên chuột (tâm vùng bụng):** Ngoài vùng hitbox có thể bấm xuyên xuống cửa sổ phía sau 100%; có thể bật/tắt khung viền và chỉnh kích thước/vị trí X-Y trong Cài đặt.
- **Ô thoại (Text Box) tùy chỉnh:** 3 thanh trượt chỉnh kích thước và tọa độ X/Y trực tiếp sát đầu nhân vật.
- **Tự ẩn & tạm dừng render** khi mở game hoặc ứng dụng toàn màn hình.

### 2. Chế độ Hình nền động (Hyprland Style)
- **Vòng xoay chọn hình nền nổi (*Floating Curved Carousel*):**
  - Nhấn chuột trái vào vùng trống Desktop (chặn nhầm `SysListView32` của app khác) để mở vòng xoay vật lý lò xo 60/120 FPS.
  - Hỗ trợ **ảnh** (`.png`, `.jpg`, `.jpeg`, `.webp`) và **video** (`.mp4`, `.webm`), gán hình nền riêng cho từng màn hình, đổi tên trực tiếp (*inline rename* bằng nút `✏️` hoặc double-click tên), nút **`⚙️ Cài đặt`** ngay trên vòng xoay.
  - Hiệu ứng chuyển cảnh lan sóng mềm mượt và **tự động trích xuất bảng màu chủ đạo** để đồng bộ màu nhấn cho toàn bộ giao diện (đồng hồ, sóng nhạc, vòng xoay, menu, thanh icon bar).
- **Tự động đặt tên hình nền theo chủ đề:**
  - Tích hợp **Gemini AI** (`gemini-3.5-flash-lite`) khi nhập API Key cục bộ trong tab *Hình nền* (lưu riêng trong `Data/config.json`, không commit lên Git).
  - Tự động dùng chế độ **Offline** thông minh (làm sạch tên file & phân loại theo sắc độ màu) khi chưa có API Key hoặc mất mạng.
- **Thanh Icon Bar (*Desktop Icon Dock*):**
  - Thu gọn icon Desktop vào khay trong suốt gọn gàng phía trên Taskbar (chiều rộng tự thích nghi theo màn hình, độ dày cố định gọn `60 DIPs`).
  - **Nhấn giữ chuột trái (~0.2s) để kéo sắp xếp thứ tự icon** (tự động lưu vào `Data/config.json`, hỗ trợ tự cuộn khi kéo ra sát mép trái/phải, nhấn `Esc` để hủy).
  - Hỗ trợ cuộn ngang bằng chuột / `Ctrl + Scroll`, double-click mở app, phím `Del` đưa vào Thùng rác, và **tự động khôi phục an toàn icon gốc trên Desktop** khi thoát ứng dụng hoặc đăng xuất Windows.
- **Sóng nhạc FFT 2048-point thời gian thực (WASAPI Loopback):**
  - Bám sát ngay phía trên và đồng bộ chính xác theo chiều dài thanh Icon Bar.
  - 3 kiểu hiển thị: **Đối xứng từ giữa**, **Cava chuẩn (Trái → Phải)**, **Sóng cong mượt (Lofi Wave)**; tự ngủ `0% CPU` khi không có âm thanh.
- **Đồng hồ màn chính & bố cục tự thích nghi đa màn hình / mixed-DPI:**
  - Tự co giãn theo kích thước `WorkingArea` và DPI từng màn hình (100%–200%+); đồng hồ chỉ hiển thị trên màn hình chính.
  - 3 kiểu đồng hồ: **Theo Video**, **Viền Neon**, **Tối giản**. Có chế độ **luôn nổi (Always-on-Top)** xuyên chuột, tự mờ khi rê chuột qua và nút di chuyển/đặt lại vị trí.

### 3. Lịch trình, Nhắc uống nước & Tự động dọn sâu RAM
- **Công tắc bật/tắt nhanh độc lập** cho cả **Lịch trình** (có checkbox hoàn thành hôm nay trực tiếp trên hình nền) và **Nhắc uống nước** trong cửa sổ Cài đặt, menu khay hệ thống và menu chuột phải của thanh Icon Bar.
- **Tab `🧹 Dọn RAM` (Admin • 0 UAC lặp lại):**
  - Dọn *Working Set* (trừ tiến trình đang dùng) và xả *Standby List* giống MSI Center.
  - Tùy chỉnh chu kỳ (`5–240 phút`), ngưỡng % RAM kích hoạt và tùy chọn bỏ qua khi toàn màn hình.
  - Sử dụng **Windows Scheduled Task** (`MyDesktopWife_AutoCleanRam`, SDDL) — chỉ duyệt UAC **1 lần duy nhất**, các lần tự dọn và bấm tay về sau không hỏi UAC nữa.

---

## Điều khiển nhanh

| Thao tác | Chức năng |
| --- | --- |
| Click nhanh vào Pet | Chạy hoạt ảnh tương tác / đổi tư thế + phát voice & phụ đề |
| Nhấn giữ chuột trái vào Pet *(Marian ngồi)* | Ngắm và bắn hạ mini Rapture & Chatterbox |
| Kéo Pet *(hoặc `Shift + kéo` khi khóa)* | Di chuyển vị trí nhân vật |
| Cuộn chuột trên Pet | Phóng to / thu nhỏ nhân vật |
| Click vùng trống Desktop | Mở vòng xoay chọn Hình nền (*Carousel*) |
| Click thẻ giữa / Double-click / `Enter` trong Carousel | Áp dụng hình nền đang chọn cho màn hình đó |
| Cuộn / Kéo ngang / `←` `→` trong Carousel | Chuyển qua lại giữa các hình nền |
| Nhấn giữ chuột trái icon trên Icon Bar | Kéo sắp xếp thứ tự icon (lưu tự động) |
| Cuộn / `Ctrl + Scroll` trên Icon Bar | Lướt danh sách icon theo chiều ngang |
| Phím `Del` trên Icon Bar | Đưa mục đang chọn vào Thùng rác |

---

## Tham số dòng lệnh (CLI)

| Tham số | Mô tả |
| --- | --- |
| `MyDesktopWife.exe --clean-ram [--force]` | Dọn sâu RAM (`--force` bỏ qua điều kiện ngưỡng/toàn màn hình) |
| `MyDesktopWife.exe --install-ram-task <phút>` | Đăng ký/cập nhật Scheduled Task dọn RAM *(cần quyền Admin)* |
| `MyDesktopWife.exe --remove-ram-task` | Gỡ Scheduled Task dọn RAM *(cần quyền Admin)* |
| `MyDesktopWife.exe --restore-icons` | Khôi phục khẩn cấp hiển thị icon gốc trên Windows Desktop |

---

## Cấu trúc thư mục

```text
MyDesktopWife/
├── build.bat                 # Script publish 1-click ra MyDesktopWife.exe
├── Assets/
│   ├── Images/               # Icon ứng dụng & ảnh chân dung nhân vật
│   ├── Spine/                # Model Spine 4.1, viewer.html, wallpaper.html, carousel.html
│   └── Voices/               # Voice JP/EN tách riêng: marian/, guilty/, ade/
├── src/
│   ├── Models/               # AppConfig, WallpaperConfig, ScheduleItem
│   ├── Services/             # AudioVisualizer, DesktopIcon, DesktopClickHook,
│   │                         # MemoryCleaner, WallpaperNaming, Reminder, Voice, Tray, Config
│   ├── MainWindow.*          # Điều phối Pet, Hitbox, Hình nền, Carousel, Dock & Đồng hồ
│   ├── ManagerWindow.*       # Cửa sổ Cài đặt 5 tab (Lịch trình, Nước & Giọng, Nhân vật, Hình nền, Dọn RAM)
│   ├── DesktopIconDockWindow.*
│   ├── FloatingClockWindow.*
│   ├── WallpaperHostForm.cs
│   └── WallpaperCarouselForm.cs
└── Data/                     # [Git-ignored] config.json, Wallpapers/, cache WebView2, log
```

---

## Hướng dẫn build `MyDesktopWife.exe`

**Yêu cầu:** Windows 10/11 đã cài [.NET 10 SDK](https://dotnet.microsoft.com/) và Microsoft Edge WebView2 Runtime.

Chạy file batch tại thư mục gốc:
```bat
build.bat
```
File thực thi đơn `MyDesktopWife.exe` sẽ được xuất ngay tại thư mục gốc. *(Dữ liệu cá nhân trong `Data/` và file `MyDesktopWife.exe` đã được loại trừ qua `.gitignore`.)*
