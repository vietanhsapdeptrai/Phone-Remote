# Giao thức PhoneRemote (v1)

Dùng chung cho cả 3 kênh:
- **Wi-Fi / LAN:** WebSocket `ws://<ip>:19780/ws` (UTF-8 Text Frame, 1 JSON mỗi frame)
- **Internet:** WebSocket qua Cloudflare Quick Tunnel `wss://<host>.trycloudflare.com/ws`
- **Bluetooth RFCOMM:** UUID `d4f5a2c0-7b1e-4c90-9f3a-1e8b6c4d2a01` (UTF-8 NDJSON, 1 JSON kết thúc bằng `\n`)

## 1. Dữ liệu mã QR
```json
{
  "v": 1,
  "hostId": "uuid-cua-laptop",
  "hostName": "DESKTOP-XYZ",
  "ips": ["192.168.1.15"],
  "port": 19780,
  "btMac": "AA:BB:CC:DD:EE:FF",
  "btUuid": "d4f5a2c0-7b1e-4c90-9f3a-1e8b6c4d2a01",
  "tunnel": "wss://example.trycloudflare.com/ws",
  "pairToken": "random-hex",
  "pinRequired": true
}
```

## 2. Xác thực (bắt buộc trong 5 giây đầu)
- Ghép nối mới (sau khi quét QR):
  `{"t":"pair","pairToken":"...","pin":"123456","deviceId":"...","deviceName":"OPPO Find X9"}`
- Kết nối lại (đã ghép nối trước đó):
  `{"t":"auth","deviceId":"...","deviceToken":"..."}`
- Phản hồi:
  - Thành công: `{"t":"auth_ok","deviceToken":"...","hostName":"...","sensitivity":1.5,"acceleration":1.2}`
  - Thất bại: `{"t":"auth_fail","code":"INVALID_PIN|INVALID_TOKEN|LOCKED","message":"..."}`

## 3. Lệnh điều khiển (chỉ chấp nhận sau `auth_ok`)
- Di chuột tương đối: `{"t":"mv","dx":10.5,"dy":-3.2}`
- Nút chuột: `{"t":"btn","b":"left|right|middle","a":"down|up|click"}`
- Cuộn trang: `{"t":"scr","dx":0,"dy":-120}`
- Gõ Unicode tiếng Việt: `{"t":"txt","s":"tiếng Việt"}`
- Xóa ký tự (Backspace): `{"t":"bs","n":1}`
- Phím chức năng: `{"t":"key","k":"ENTER|ESC|TAB|LEFT|RIGHT|UP|DOWN|F1..F12|CTRL|ALT|SHIFT|WIN|BACKSPACE|DELETE|HOME|END|PGUP|PGDN|SPACE","a":"tap|down|up"}`
- Media & Hệ thống: `{"t":"sys","cmd":"vol_up|vol_down|vol_mute|media_play|media_next|media_prev|lock|alttab_start|alttab_next|alttab_prev|alttab_end|alttab_tap|wintab"}`
- Giữ kết nối: `{"t":"ping"}` -> `{"t":"pong"}`
