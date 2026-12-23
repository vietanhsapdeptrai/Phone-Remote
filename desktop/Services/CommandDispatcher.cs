using System.Collections.Concurrent;
using System.Text.Json;
using PhoneRemote.Desktop.Models;

namespace PhoneRemote.Desktop.Services;

public sealed class ActiveSession
{
    public string SessionId { get; } = Guid.NewGuid().ToString("N")[..8];
    public string Channel { get; }
    public string RemoteEndpoint { get; }
    public string? DeviceId { get; set; }
    public string? DeviceName { get; set; }
    public bool IsAuthenticated { get; set; }
    public Action? DisconnectAction { get; set; }

    public ActiveSession(string channel, string remoteEndpoint)
    {
        Channel = channel;
        RemoteEndpoint = remoteEndpoint;
    }
}

public sealed class CommandDispatcher
{
    private readonly AppConfig _config;
    private readonly PairingService _pairing;
    private readonly InputSimulator _input;
    private readonly ConcurrentDictionary<string, ActiveSession> _sessions = new();

    public event Action<string>? Log;
    public event Action? ActiveSessionsChanged;

    public CommandDispatcher(AppConfig config, PairingService pairing, InputSimulator input)
    {
        _config = config;
        _pairing = pairing;
        _input = input;

        _pairing.DeviceRevoked += OnDeviceRevoked;
    }

    public ActiveSession CreateSession(string channel, string remoteEndpoint, Action disconnectAction)
    {
        var session = new ActiveSession(channel, remoteEndpoint) { DisconnectAction = disconnectAction };
        _sessions[session.SessionId] = session;
        Log?.Invoke($"[{channel}] Kết nối mới từ {remoteEndpoint} (chờ xác thực).");
        return session;
    }

    public void EndSession(ActiveSession session)
    {
        _sessions.TryRemove(session.SessionId, out _);
        _input.ReleaseAllModifiers();
        if (session.IsAuthenticated)
        {
            Log?.Invoke($"[{session.Channel}] Ngắt kết nối: {session.DeviceName} ({session.RemoteEndpoint}).");
            ActiveSessionsChanged?.Invoke();
        }
    }

    public IReadOnlyList<ActiveSession> GetAuthenticatedSessions() =>
        _sessions.Values.Where(s => s.IsAuthenticated).ToList();

    public string? HandleRawMessage(ActiveSession session, string rawJson, out bool shouldClose)
    {
        shouldClose = false;
        if (string.IsNullOrWhiteSpace(rawJson) || rawJson.Length > 8192)
        {
            return null;
        }

        ClientMessage? msg;
        try
        {
            msg = JsonSerializer.Deserialize<ClientMessage>(rawJson);
        }
        catch
        {
            return null;
        }

        if (msg == null || string.IsNullOrWhiteSpace(msg.Type)) return null;

        if (!session.IsAuthenticated)
        {
            return HandleAuthPhase(session, msg, out shouldClose);
        }

        switch (msg.Type)
        {
            case "mv":
                _input.MoveRelative(msg.Dx, msg.Dy, _config.MouseSensitivity, _config.MouseAcceleration);
                return null;

            case "btn":
                if (!string.IsNullOrEmpty(msg.Button) && !string.IsNullOrEmpty(msg.Action))
                    _input.MouseButton(msg.Button, msg.Action);
                return null;

            case "scr":
                _input.Scroll(msg.Dx, msg.Dy);
                return null;

            case "txt":
                if (!string.IsNullOrEmpty(msg.Text))
                    _input.SendUnicodeText(msg.Text);
                return null;

            case "bs":
                _input.SendBackspace(msg.Count > 0 ? msg.Count : 1);
                return null;

            case "key":
                if (!string.IsNullOrEmpty(msg.Key))
                    _input.SendKey(msg.Key, msg.Action ?? "tap");
                return null;

            case "sys":
                if (!string.IsNullOrEmpty(msg.Command))
                {
                    Log?.Invoke($"[{session.Channel}] Lệnh hệ thống từ {session.DeviceName}: {msg.Command}");
                    _input.ExecuteSystemCommand(msg.Command);
                }
                return null;

            case "ping":
                return JsonSerializer.Serialize(new ServerResponse { Type = "pong" });

            default:
                return null;
        }
    }

    private string HandleAuthPhase(ActiveSession session, ClientMessage msg, out bool shouldClose)
    {
        shouldClose = false;

        if (msg.Type == "pair")
        {
            var res = _pairing.TryPair(msg.PairToken, msg.Pin, msg.DeviceId, msg.DeviceName);
            if (res.ok && res.device != null)
            {
                session.IsAuthenticated = true;
                session.DeviceId = res.device.DeviceId;
                session.DeviceName = res.device.DeviceName;
                Log?.Invoke($"[{session.Channel}] Ghép nối thành công: {res.device.DeviceName}.");
                ActiveSessionsChanged?.Invoke();
                return JsonSerializer.Serialize(new ServerResponse
                {
                    Type = "auth_ok",
                    DeviceToken = res.deviceToken,
                    HostName = Environment.MachineName,
                    Sensitivity = _config.MouseSensitivity,
                    Acceleration = _config.MouseAcceleration
                });
            }

            shouldClose = true;
            Log?.Invoke($"[{session.Channel}] Ghép nối bị từ chối ({res.errorCode}): {res.errorMessage}");
            return JsonSerializer.Serialize(new ServerResponse
            {
                Type = "auth_fail",
                Code = res.errorCode,
                Message = res.errorMessage
            });
        }

        if (msg.Type == "auth")
        {
            var res = _pairing.TryAuthenticate(msg.DeviceId, msg.DeviceToken);
            if (res.ok && res.device != null)
            {
                session.IsAuthenticated = true;
                session.DeviceId = res.device.DeviceId;
                session.DeviceName = res.device.DeviceName;
                Log?.Invoke($"[{session.Channel}] Đã kết nối: {res.device.DeviceName}.");
                ActiveSessionsChanged?.Invoke();
                return JsonSerializer.Serialize(new ServerResponse
                {
                    Type = "auth_ok",
                    DeviceToken = res.device.Token,
                    HostName = Environment.MachineName,
                    Sensitivity = _config.MouseSensitivity,
                    Acceleration = _config.MouseAcceleration
                });
            }

            shouldClose = true;
            Log?.Invoke($"[{session.Channel}] Xác thực thất bại ({res.errorCode}) từ {session.RemoteEndpoint}.");
            return JsonSerializer.Serialize(new ServerResponse
            {
                Type = "auth_fail",
                Code = res.errorCode,
                Message = res.errorMessage
            });
        }

        shouldClose = true;
        return JsonSerializer.Serialize(new ServerResponse
        {
            Type = "auth_fail",
            Code = "UNAUTHENTICATED",
            Message = "Cần xác thực trước khi gửi lệnh điều khiển."
        });
    }

    private void OnDeviceRevoked(string deviceId)
    {
        foreach (var s in _sessions.Values.Where(x => x.DeviceId == deviceId).ToList())
        {
            Log?.Invoke($"Ngắt phiên của thiết bị vừa thu hồi quyền: {s.DeviceName}.");
            try { s.DisconnectAction?.Invoke(); } catch { }
        }
    }
}
