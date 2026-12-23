using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PhoneRemote.Desktop.Models;

public sealed class PairedDevice
{
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = "Thiết bị Android";
    public string Token { get; set; } = string.Empty;
    public DateTime PairedAt { get; set; } = DateTime.Now;
    public DateTime LastSeenAt { get; set; } = DateTime.Now;
}

public sealed class AppConfig
{
    public string HostId { get; set; } = Guid.NewGuid().ToString("N");
    public int Port { get; set; } = 19780;
    public bool RequirePin { get; set; } = false;
    public double MouseSensitivity { get; set; } = 1.6;
    public double MouseAcceleration { get; set; } = 1.25;
    public bool AutoStart { get; set; } = false;
    public bool AutoEnableTunnel { get; set; } = false;
    public List<PairedDevice> PairedDevices { get; set; } = new();

    [JsonIgnore]
    public string? CustomSavePath { get; set; }

    public static string ConfigPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhoneRemote", "config.json");

    public static AppConfig Load(string? path = null)
    {
        string targetPath = path ?? ConfigPath;
        try
        {
            if (File.Exists(targetPath))
            {
                var json = File.ReadAllText(targetPath);
                var cfg = JsonSerializer.Deserialize<AppConfig>(json);
                if (cfg != null)
                {
                    cfg.CustomSavePath = path;
                    if (string.IsNullOrWhiteSpace(cfg.HostId))
                        cfg.HostId = Guid.NewGuid().ToString("N");
                    cfg.MouseSensitivity = Math.Clamp(cfg.MouseSensitivity, 0.3, 5.0);
                    cfg.MouseAcceleration = Math.Clamp(cfg.MouseAcceleration, 1.0, 2.5);
                    if (cfg.Port is < 1024 or > 65535)
                        cfg.Port = 19780;
                    cfg.PairedDevices ??= new();
                    return cfg;
                }
            }
        }
        catch
        {
            // Bỏ qua file cấu hình lỗi và tạo mới mặc định
        }

        var created = new AppConfig { CustomSavePath = path };
        created.Save();
        return created;
    }

    public void Save()
    {
        string targetPath = CustomSavePath ?? ConfigPath;
        var dir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(dir);
        var tmp = targetPath + ".tmp";
        var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(tmp, json);
        File.Move(tmp, targetPath, overwrite: true);
    }
}
