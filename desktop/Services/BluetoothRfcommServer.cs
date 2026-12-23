using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using PhoneRemote.Desktop.Models;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace PhoneRemote.Desktop.Services;

public sealed class BluetoothRfcommServer : IAsyncDisposable
{
    private const uint SdpServiceNameAttributeId = 0x0100;
    private const byte SdpServiceNameAttributeType = (4 << 3) | 5;
    private const string ServiceName = "PhoneRemote";

    private readonly CommandDispatcher _dispatcher;
    private RfcommServiceProvider? _provider;
    private StreamSocketListener? _listener;
    private CancellationTokenSource? _cts;

    public bool IsRunning { get; private set; }
    public string? LocalBluetoothMac { get; private set; }
    public string StatusText { get; private set; } = "Đang khởi tạo Bluetooth...";
    public event Action<string>? Log;
    public event Action? StatusChanged;

    public BluetoothRfcommServer(CommandDispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public async Task StartAsync()
    {
        if (IsRunning) return;
        _cts = new CancellationTokenSource();

        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync();
            if (adapter == null)
            {
                StatusText = "Không tìm thấy thiết bị Bluetooth";
                Log?.Invoke("[Bluetooth] Không tìm thấy bộ thu phát Bluetooth trên máy.");
                StatusChanged?.Invoke();
                return;
            }

            LocalBluetoothMac = FormatBluetoothAddress(adapter.BluetoothAddress);

            var serviceId = RfcommServiceId.FromUuid(ProtocolConstants.BluetoothServiceUuid);
            _provider = await RfcommServiceProvider.CreateAsync(serviceId);
            if (_provider == null)
            {
                StatusText = "Bluetooth đang tắt hoặc không hỗ trợ RFCOMM";
                Log?.Invoke("[Bluetooth] Không thể tạo RFCOMM Service Provider (hãy kiểm tra Bluetooth đã bật).");
                StatusChanged?.Invoke();
                return;
            }

            _listener = new StreamSocketListener();
            _listener.ConnectionReceived += OnConnectionReceived;

            await _listener.BindServiceNameAsync(
                _provider.ServiceId.AsString(),
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);

            using (var writer = new DataWriter())
            {
                writer.WriteByte(SdpServiceNameAttributeType);
                writer.WriteByte((byte)Encoding.UTF8.GetByteCount(ServiceName));
                writer.UnicodeEncoding = Windows.Storage.Streams.UnicodeEncoding.Utf8;
                writer.WriteString(ServiceName);
                _provider.SdpRawAttributes[SdpServiceNameAttributeId] = writer.DetachBuffer();
            }

            _provider.StartAdvertising(_listener, radioDiscoverable: true);
            IsRunning = true;
            StatusText = $"Sẵn sàng ({LocalBluetoothMac})";
            Log?.Invoke($"[Bluetooth] Đang phát RFCOMM UUID {ProtocolConstants.BluetoothServiceUuid} tại MAC {LocalBluetoothMac}.");
            StatusChanged?.Invoke();
        }
        catch (Exception ex)
        {
            IsRunning = false;
            StatusText = "Bluetooth chưa bật hoặc lỗi khởi tạo";
            Log?.Invoke($"[Bluetooth] Không thể khởi động RFCOMM: {ex.Message}");
            StatusChanged?.Invoke();
        }
    }

    private void OnConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
    {
        var socket = args.Socket;
        _ = Task.Run(() => HandleBluetoothSocketAsync(socket, _cts?.Token ?? CancellationToken.None));
    }

    private async Task HandleBluetoothSocketAsync(StreamSocket socket, CancellationToken ct)
    {
        string remoteHost = socket.Information.RemoteHostName?.DisplayName ?? "Bluetooth";
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        using (socket)
        {
            var session = _dispatcher.CreateSession("Bluetooth", remoteHost, () =>
            {
                try { connCts.Cancel(); } catch { }
                try { socket.Dispose(); } catch { }
            });

            try
            {
                // bufferSize = 0 để đọc trực tiếp từ WinRT InputStream không bị giữ đệm
                using var inStream = socket.InputStream.AsStreamForRead(0);
                using var reader = new StreamReader(inStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);

                while (!connCts.IsCancellationRequested)
                {
                    using var authTimeoutCts = !session.IsAuthenticated
                        ? CancellationTokenSource.CreateLinkedTokenSource(connCts.Token)
                        : null;
                    authTimeoutCts?.CancelAfter(TimeSpan.FromSeconds(8));
                    var readToken = authTimeoutCts?.Token ?? connCts.Token;

                    string? line = await reader.ReadLineAsync(readToken);
                    if (line == null) break;

                    string? reply = _dispatcher.HandleRawMessage(session, line, out bool shouldClose);
                    if (!string.IsNullOrEmpty(reply))
                    {
                        // Ghi và flush trực tiếp qua WinRT OutputStream để tránh kẹt bộ đệm 16KB mặc định
                        byte[] payload = Encoding.UTF8.GetBytes(reply + "\n");
                        await socket.OutputStream.WriteAsync(payload.AsBuffer()).AsTask(connCts.Token);
                        await socket.OutputStream.FlushAsync().AsTask(connCts.Token);
                    }

                    if (shouldClose) break;
                }
            }
            catch (OperationCanceledException)
            {
                // Đóng có chủ đích
            }
            catch (Exception ex)
            {
                Log?.Invoke($"[Bluetooth] Đóng kết nối {remoteHost}: {ex.Message}");
            }
            finally
            {
                _dispatcher.EndSession(session);
            }
        }
    }

    private static string FormatBluetoothAddress(ulong addr)
    {
        var bytes = new byte[6];
        for (int i = 0; i < 6; i++)
        {
            bytes[5 - i] = (byte)((addr >> (i * 8)) & 0xFF);
        }
        return string.Join(":", bytes.Select(b => b.ToString("X2")));
    }

    public ValueTask DisposeAsync()
    {
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _provider?.StopAdvertising(); } catch { }
        try { _listener?.Dispose(); } catch { }
        _cts?.Dispose();
        return ValueTask.CompletedTask;
    }
}
