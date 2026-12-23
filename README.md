# PhoneRemote — Điều khiển Laptop Windows từ Điện thoại Android

Ứng dụng gồm 2 phần chạy song song:
- **Laptop (`desktop/`):** Windows Desktop App viết bằng C# / .NET 8 (WPF), giao diện Dark Mode, tiếng Việt.
- **Điện thoại (`android/`):** Android App viết bằng Kotlin Native, giao diện Dark Mode, tiếng Việt.

## Tính năng chính
- **3 kênh kết nối tự động (Wi-Fi LAN → Bluetooth RFCOMM → Internet Cloudflare Quick Tunnel)** và cho phép chọn thủ công.
- **Trackpad đa điểm:** 1 ngón di chuột/click trái/chạm đúp giữ để kéo thả; 2 ngón click phải & cuộn dọc/ngang; 3 ngón vuốt ngang để `Alt+Tab`; kèm 3 nút chuột Trái/Giữa/Phải hỗ trợ giữ kéo.
- **Gõ tiếng Việt trực tiếp thời gian thực** bằng bàn phím Android sẵn có (Gboard / Laban Key), không xung đột với UniKey/EVKey; kèm thanh phím chức năng (`Ctrl`, `Alt`, `Shift`, `Win`, `Esc`, `Tab`, mũi tên, `F1–F12`).
- **Media & Hệ thống:** Tăng/Giảm/Tắt âm lượng, Phát/Dừng, Bài trước/Tiếp, Khóa máy tính, `Alt+Tab`.
- **Bảo mật & Quản lý:** Ghép nối bằng mã QR (+ tùy chọn mã PIN 6 số), thu hồi thiết bị đã ghép nối, chỉnh độ nhạy & gia tốc chuột, thu nhỏ xuống khay hệ thống (System Tray), tự khởi động cùng Windows.

## Hướng dẫn sử dụng nhanh
1. **Trên Laptop:** Chạy file `dist/windows/PhoneRemote.exe` (đi kèm `cloudflared.exe` cùng thư mục).
   - Khi Windows Firewall hỏi quyền truy cập mạng LAN, chọn **Allow / Cho phép** cho mạng Private.
   - Nếu muốn dùng thêm kênh **Bluetooth**, hãy đảm bảo điện thoại và laptop đã ghép đôi Bluetooth trong Cài đặt của Windows/Android (chỉ cần làm 1 lần).
   - Nếu muốn điều khiển từ xa qua **4G/mạng ngoài**, bấm **Bật Tunnel** trên app laptop và đợi vài giây hiện địa chỉ `wss://...trycloudflare.com/ws`.
2. **Trên Điện thoại Android:** Cài file `dist/android/PhoneRemote.apk`, mở app, bấm **Quét QR** và hướng camera vào mã QR trên laptop.
