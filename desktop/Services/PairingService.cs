using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using PhoneRemote.Desktop.Models;
using QRCoder;

namespace PhoneRemote.Desktop.Services;

public sealed class PairingService
{
    private readonly object _lock = new();
    private readonly AppConfig _config;
    private int _failedAttempts;
    private DateTime _lockedUntilUtc = DateTime.MinValue;

    public string PairToken { get; private set; }
    public string CurrentPin { get; private set; }

    public event Action? DevicesChanged;
    public event Action<string>? DeviceRevoked;

    public PairingService(AppConfig config)
    {
        _config = config;
        PairToken = GenerateHexToken(16);
        CurrentPin = GeneratePin();
    }

    public void RotatePairingCredentials()
    {
        lock (_lock)
        {
            PairToken = GenerateHexToken(16);
            CurrentPin = GeneratePin();
        }
    }

    public (bool ok, string? deviceToken, string? errorCode, string? errorMessage, PairedDevice? device) TryPair(
        string? pairToken, string? pin, string? deviceId, string? deviceName)
    {
        PairedDevice? pairedDevice;
        string token;
        lock (_lock)
        {
            if (DateTime.UtcNow < _lockedUntilUtc)
            {
                int sec = (int)Math.Ceiling((_lockedUntilUtc - DateTime.UtcNow).TotalSeconds);
                return (false, null, "LOCKED", $"Tạm khóa ghép nối thêm {sec} giây do sai nhiều lần.", null);
            }

            if (string.IsNullOrWhiteSpace(deviceId) || deviceId.Length > 128)
            {
                return (false, null, "INVALID_DEVICE", "Thiếu mã định danh thiết bị.", null);
            }

            if (!FixedEquals(pairToken, PairToken))
            {
                RecordFailureUnlocked();
                return (false, null, "INVALID_TOKEN", "Mã QR ghép nối không hợp lệ hoặc đã hết hạn.", null);
            }

            if (_config.RequirePin && !FixedEquals(pin, CurrentPin))
            {
                RecordFailureUnlocked();
                return (false, null, "INVALID_PIN", "Mã PIN 6 số không đúng.", null);
            }

            _failedAttempts = 0;
            string cleanName = string.IsNullOrWhiteSpace(deviceName) ? "Thiết bị Android" : deviceName.Trim();
            if (cleanName.Length > 64) cleanName = cleanName[..64];

            var existing = _config.PairedDevices.FirstOrDefault(d => d.DeviceId == deviceId);
            token = GenerateHexToken(32);

            if (existing != null)
            {
                existing.DeviceName = cleanName;
                existing.Token = token;
                existing.LastSeenAt = DateTime.Now;
            }
            else
            {
                existing = new PairedDevice
                {
                    DeviceId = deviceId,
                    DeviceName = cleanName,
                    Token = token,
                    PairedAt = DateTime.Now,
                    LastSeenAt = DateTime.Now
                };
                _config.PairedDevices.Add(existing);
            }

            _config.Save();
            pairedDevice = existing;
        }

        // Gọi sự kiện ngoài lock để tránh deadlock khi UI đọc lại danh sách thiết bị
        DevicesChanged?.Invoke();
        return (true, token, null, null, pairedDevice);
    }

    public (bool ok, PairedDevice? device, string? errorCode, string? errorMessage) TryAuthenticate(
        string? deviceId, string? deviceToken)
    {
        PairedDevice? dev;
        lock (_lock)
        {
            if (DateTime.UtcNow < _lockedUntilUtc)
            {
                return (false, null, "LOCKED", "Đang tạm khóa xác thực do nhập sai nhiều lần.");
            }

            if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(deviceToken))
            {
                return (false, null, "INVALID_TOKEN", "Thiếu thông tin xác thực.");
            }

            dev = _config.PairedDevices.FirstOrDefault(d => d.DeviceId == deviceId);
            if (dev == null || !FixedEquals(deviceToken, dev.Token))
            {
                RecordFailureUnlocked();
                return (false, null, "INVALID_TOKEN", "Thiết bị chưa ghép nối hoặc đã bị thu hồi quyền.");
            }

            _failedAttempts = 0;
            dev.LastSeenAt = DateTime.Now;
            _config.Save();
        }

        DevicesChanged?.Invoke();
        return (true, dev, null, null);
    }

    public void RevokeDevice(string deviceId)
    {
        bool removed;
        lock (_lock)
        {
            removed = _config.PairedDevices.RemoveAll(d => d.DeviceId == deviceId) > 0;
            if (removed) _config.Save();
        }

        if (removed)
        {
            DeviceRevoked?.Invoke(deviceId);
            DevicesChanged?.Invoke();
        }
    }

    public List<PairedDevice> GetPairedDevicesSnapshot()
    {
        lock (_lock)
        {
            return _config.PairedDevices.Select(d => new PairedDevice
            {
                DeviceId = d.DeviceId,
                DeviceName = d.DeviceName,
                Token = d.Token,
                PairedAt = d.PairedAt,
                LastSeenAt = d.LastSeenAt
            }).ToList();
        }
    }

    public string BuildQrJson(string? bluetoothMac, string? tunnelUrl)
    {
        var payload = new QrPairingPayload
        {
            HostId = _config.HostId,
            HostName = Environment.MachineName,
            Ips = GetLocalIpv4Addresses(),
            Port = _config.Port,
            BtMac = bluetoothMac,
            TunnelUrl = tunnelUrl,
            PairToken = PairToken,
            PinRequired = _config.RequirePin
        };
        return JsonSerializer.Serialize(payload);
    }

    public static BitmapImage GenerateQrImage(string content)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(content, QRCodeGenerator.ECCLevel.M);
        var pngQr = new PngByteQRCode(data);
        byte[] bytes = pngQr.GetGraphic(10);

        var bmp = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    public static List<string> GetLocalIpv4Addresses()
    {
        var prioritized = new List<(int score, string ip)>();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            string desc = (ni.Description + " " + ni.Name).ToLowerInvariant();
            bool isVirtual = desc.Contains("virtual") || desc.Contains("vmware") || desc.Contains("vbox")
                             || desc.Contains("hyper-v") || desc.Contains("wsl") || desc.Contains("docker")
                             || desc.Contains("tap") || desc.Contains("tailscale");

            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                if (IPAddress.IsLoopback(ua.Address)) continue;

                string ip = ua.Address.ToString();
                if (ip.StartsWith("169.254.")) continue;

                int score = isVirtual ? 50 : (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 2);
                prioritized.Add((score, ip));
            }
        }

        return prioritized
            .OrderBy(x => x.score)
            .Select(x => x.ip)
            .Distinct()
            .ToList();
    }

    private void RecordFailureUnlocked()
    {
        _failedAttempts++;
        if (_failedAttempts >= 5)
        {
            _failedAttempts = 0;
            _lockedUntilUtc = DateTime.UtcNow.AddSeconds(30);
        }
    }

    private static bool FixedEquals(string? a, string? b)
    {
        if (a == null || b == null) return false;
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    private static string GenerateHexToken(int numBytes) =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(numBytes)).ToLowerInvariant();

    private static string GeneratePin() =>
        RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
}
