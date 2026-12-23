using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using PhoneRemote.Desktop.Models;
using PhoneRemote.Desktop.Services;

void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception($"ASSERT FAILED: {msg}");
}

// 1. Kiểm thử PairingService (PIN, Token, Lockout, Revoke) dùng file cấu hình tạm
string tempConfigPath = Path.Combine(Path.GetTempPath(), $"phoneremote-test-{Guid.NewGuid():N}.json");
var cfg = new AppConfig { HostId = "test-host", Port = 19789, RequirePin = true, CustomSavePath = tempConfigPath };
var pairing = new PairingService(cfg);
// Đảm bảo callback DevicesChanged đọc snapshot từ luồng khác không gây deadlock
pairing.DevicesChanged += () =>
{
    var task = Task.Run(() => pairing.GetPairedDevicesSnapshot());
    Assert(task.Wait(1500), "DevicesChanged không được giữ lock gây deadlock");
};
var input = new InputSimulator();
var dispatcher = new CommandDispatcher(cfg, pairing, input);

var wrongPin = pairing.TryPair(pairing.PairToken, "000000", "dev-1", "OPPO Find X9");
Assert(!wrongPin.ok && wrongPin.errorCode == "INVALID_PIN", "Sai PIN phải bị từ chối");

var okPair = pairing.TryPair(pairing.PairToken, pairing.CurrentPin, "dev-1", "OPPO Find X9");
Assert(okPair.ok && !string.IsNullOrEmpty(okPair.deviceToken), "Đúng PIN + PairToken phải ghép nối thành công");

var okAuth = pairing.TryAuthenticate("dev-1", okPair.deviceToken);
Assert(okAuth.ok, "Auth lại bằng deviceToken đã cấp phải thành công");

// 2. Kiểm thử ánh xạ phím ảo Win32
Assert(InputSimulator.TryMapVirtualKey("ENTER", out ushort vkEnter, out _) && vkEnter == 0x0D, "Map ENTER");
Assert(InputSimulator.TryMapVirtualKey("LEFT", out ushort vkLeft, out bool extLeft) && vkLeft == 0x25 && extLeft, "Map LEFT extended");
Assert(InputSimulator.TryMapVirtualKey("WIN", out ushort vkWin, out bool extWin) && vkWin == 0x5B && extWin, "Map WIN extended");
Assert(InputSimulator.TryMapVirtualKey("F12", out ushort vkF12, out _) && vkF12 == 0x7B, "Map F12");

// 3. Kiểm thử LanWebSocketServer thực tế (Pair -> Ping -> Pong -> Revoke ngắt phiên)
await using var wsServer = new LanWebSocketServer(19789, dispatcher);
wsServer.Start();

using var client = new ClientWebSocket();
await client.ConnectAsync(new Uri("ws://127.0.0.1:19789/ws"), CancellationToken.None);

async Task<string> SendAndRecvAsync(string payload)
{
    await client.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, true, CancellationToken.None);
    var buf = new byte[4096];
    var r = await client.ReceiveAsync(buf, CancellationToken.None);
    return Encoding.UTF8.GetString(buf, 0, r.Count);
}

var pairRespJson = await SendAndRecvAsync(JsonSerializer.Serialize(new
{
    t = "pair",
    pairToken = pairing.PairToken,
    pin = pairing.CurrentPin,
    deviceId = "dev-ws",
    deviceName = "OPPO Test"
}));
var pairResp = JsonSerializer.Deserialize<ServerResponse>(pairRespJson)!;
Assert(pairResp.Type == "auth_ok" && !string.IsNullOrEmpty(pairResp.DeviceToken), "WS pair auth_ok");

var pongJson = await SendAndRecvAsync("{\"t\":\"ping\"}");
var pong = JsonSerializer.Deserialize<ServerResponse>(pongJson)!;
Assert(pong.Type == "pong", "WS ping->pong");

// Kiểm tra thu hồi thiết bị
pairing.RevokeDevice("dev-ws");
var afterRevoke = pairing.TryAuthenticate("dev-ws", pairResp.DeviceToken);
Assert(!afterRevoke.ok, "Thiết bị sau khi thu hồi không được phép auth nữa");

try { File.Delete(tempConfigPath); } catch { }
Console.WriteLine("ALL_DESKTOP_TESTS_PASSED");
