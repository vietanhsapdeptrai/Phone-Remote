using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

namespace PhoneRemote.Desktop.Services;

public sealed class LanWebSocketServer : IAsyncDisposable
{
    private const string WsMagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    private readonly int _port;
    private readonly CommandDispatcher _dispatcher;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;

    public bool IsRunning { get; private set; }
    public event Action<string>? Log;

    public LanWebSocketServer(int port, CommandDispatcher dispatcher)
    {
        _port = port;
        _dispatcher = dispatcher;
    }

    public void Start()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, _port);
        _listener.Start();
        IsRunning = true;
        Log?.Invoke($"[Wi-Fi / LAN] Đang lắng nghe WebSocket trên cổng {_port}.");
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log?.Invoke($"[Wi-Fi / LAN] Lỗi chấp nhận kết nối: {ex.Message}");
                continue;
            }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        client.NoDelay = true;
        string remoteEp = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        try
        {
            using (client)
            using (var stream = client.GetStream())
            {
                var headers = await ReadHttpHeadersAsync(stream, connCts.Token);
                if (headers == null) return;

                if (headers.TryGetValue(":path", out string? path) &&
                    path.StartsWith("/health", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] ok = Encoding.UTF8.GetBytes(
                        "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 15\r\nConnection: close\r\n\r\n{\"status\":\"ok\"}");
                    await stream.WriteAsync(ok, connCts.Token);
                    return;
                }

                if (!headers.TryGetValue("sec-websocket-key", out string? wsKey) || string.IsNullOrWhiteSpace(wsKey))
                {
                    byte[] bad = Encoding.UTF8.GetBytes("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(bad, connCts.Token);
                    return;
                }

                string acceptKey = Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(wsKey.Trim() + WsMagicGuid)));
                string response =
                    "HTTP/1.1 101 Switching Protocols\r\n" +
                    "Upgrade: websocket\r\n" +
                    "Connection: Upgrade\r\n" +
                    $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), connCts.Token);

                bool viaTunnel = headers.ContainsKey("cf-connecting-ip") || headers.ContainsKey("cf-ray");
                string channel = viaTunnel ? "Internet" : "Wi-Fi / LAN";
                string displayIp = headers.TryGetValue("cf-connecting-ip", out string? cfIp) ? cfIp : remoteEp;

                using var ws = WebSocket.CreateFromStream(
                    stream,
                    isServer: true,
                    subProtocol: null,
                    keepAliveInterval: TimeSpan.FromSeconds(15));

                var session = _dispatcher.CreateSession(channel, displayIp, () =>
                {
                    try { connCts.Cancel(); } catch { }
                });

                try
                {
                    await RunWebSocketLoopAsync(ws, session, connCts.Token);
                }
                finally
                {
                    _dispatcher.EndSession(session);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Đóng kết nối có chủ đích
        }
        catch (Exception ex)
        {
            Log?.Invoke($"[WebSocket] Đóng kết nối {remoteEp}: {ex.Message}");
        }
    }

    private async Task RunWebSocketLoopAsync(WebSocket ws, ActiveSession session, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();

        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;

            using var authTimeoutCts = !session.IsAuthenticated
                ? CancellationTokenSource.CreateLinkedTokenSource(ct)
                : null;
            authTimeoutCts?.CancelAfter(TimeSpan.FromSeconds(6));
            var recvToken = authTimeoutCts?.Token ?? ct;

            do
            {
                result = await ws.ReceiveAsync(buffer, recvToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    try
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    }
                    catch { }
                    return;
                }

                if (ms.Length + result.Count > 16384)
                {
                    await ws.CloseAsync(WebSocketCloseStatus.MessageTooBig, "too big", CancellationToken.None);
                    return;
                }

                ms.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text) continue;

            string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            string? reply = _dispatcher.HandleRawMessage(session, text, out bool shouldClose);

            if (!string.IsNullOrEmpty(reply))
            {
                byte[] replyBytes = Encoding.UTF8.GetBytes(reply);
                await ws.SendAsync(replyBytes, WebSocketMessageType.Text, true, ct);
            }

            if (shouldClose)
            {
                try
                {
                    await ws.CloseAsync(WebSocketCloseStatus.PolicyViolation, "auth_failed", CancellationToken.None);
                }
                catch { }
                return;
            }
        }
    }

    private static async Task<Dictionary<string, string>?> ReadHttpHeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

        var raw = new List<byte>(1024);
        var buf = new byte[1];

        while (raw.Count < 16384)
        {
            int n = await stream.ReadAsync(buf, timeoutCts.Token);
            if (n <= 0) return null;
            raw.Add(buf[0]);
            int c = raw.Count;
            if (c >= 4 && raw[c - 4] == '\r' && raw[c - 3] == '\n' && raw[c - 2] == '\r' && raw[c - 1] == '\n')
            {
                break;
            }
        }

        string headerText = Encoding.ASCII.GetString(raw.ToArray());
        var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;

        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var parts = lines[0].Split(' ');
        if (parts.Length >= 2)
        {
            dict[":method"] = parts[0];
            dict[":path"] = parts[1];
        }

        for (int i = 1; i < lines.Length; i++)
        {
            int idx = lines[i].IndexOf(':');
            if (idx <= 0) continue;
            string k = lines[i][..idx].Trim().ToLowerInvariant();
            string v = lines[i][(idx + 1)..].Trim();
            dict[k] = v;
        }

        return dict;
    }

    public async ValueTask DisposeAsync()
    {
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }
        if (_acceptLoop != null)
        {
            try { await _acceptLoop; } catch { }
        }
        _cts?.Dispose();
    }
}
