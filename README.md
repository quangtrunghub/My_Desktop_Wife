# MyDesktopWife

> Just my wife on desktop for me

Ứng dụng desktop companion chạy ngầm siêu nhẹ trên Windows (.NET 10 + WPF + WebView2 + Spine 4.1 WebGL), hiển thị nhân vật **Marian** (*Goddess of Victory: NIKKE*) ngay trên màn hình với hoạt ảnh Spine 2D gốc, giọng nói JP/EN, nhắc uống nước và quản lý lịch trình.

## Tính năng chính
- **4 trang phục Spine 2D động (60 FPS khi tương tác, 20 FPS khi nghỉ):**
  - *Last Affection — Váy cưới* (Ngồi bắn / Đứng Lobby)
  - *Marian: Queen — Mặc định* (Ngồi bắn / Đứng Lobby)
- **Tương tác trực tiếp:**
  - **Click nhanh:** Chạy hoạt ảnh `cover_reload` (dáng ngồi) hoặc hoạt ảnh Lobby `action` (dáng đứng), kèm voice riêng của từng trang phục và phụ đề tiếng Việt đồng bộ 1-1.
  - **Nhấn giữ chuột trái (dáng ngồi):** Chuyển mượt `to_aim` → ngắm xoay theo con trỏ chuột (`aim_x`, `aim_y`) → xả đạn MG + thương năng lượng tiêu diệt **2 mini Rapture + 1 mini Boss Chatterbox** ngay trên màn hình, thả tay ra tự rút về `to_cover` → `cover_reload` → `cover_idle`.
  - **Kéo chuột trái** (hoặc `Shift + kéo` khi đang khóa vị trí) để di chuyển, **cuộn chuột** để phóng to/thu nhỏ, vùng trong suốt xung quanh tự bấm xuyên chuột (`SetWindowRgn`).
- **Chuyển đổi nhanh giọng nói JP ↔ EN** và tăng/giảm âm lượng trực tiếp từ menu chuột phải, khay hệ thống hoặc bảng Cài đặt.
- **Nhắc uống nước riêng biệt** (mặc định mỗi 20 phút, tự ẩn không cần bấm xác nhận) và **Quản lý lịch trình** (thêm/xóa/bật-tắt/nghe thử).
- **Ô thoại oval gọn bên trái sát đầu Marian** có 3 thanh trượt chỉnh kích thước & tọa độ X/Y trực tiếp.
- **Tự ẩn & dừng render WebGL (~0% CPU/GPU)** khi chơi game hoặc xem phim toàn màn hình.

## Cách build file `MyDesktopWife.exe`
Yêu cầu: Windows 10/11 có sẵn [.NET 10 SDK](https://dotnet.microsoft.com/) và WebView2 Runtime.

Chạy 1-click file:
```bat
build.bat
```
File thực thi đơn `MyDesktopWife.exe` sẽ được xuất ngay tại thư mục gốc.
