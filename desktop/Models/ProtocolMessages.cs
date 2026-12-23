using System.Text.Json.Serialization;

namespace PhoneRemote.Desktop.Models;

public static class ProtocolConstants
{
    public static readonly Guid BluetoothServiceUuid = new("d4f5a2c0-7b1e-4c90-9f3a-1e8b6c4d2a01");
    public const int ProtocolVersion = 1;
}

public sealed class QrPairingPayload
{
    [JsonPropertyName("v")] public int Version { get; set; } = ProtocolConstants.ProtocolVersion;
    [JsonPropertyName("hostId")] public string HostId { get; set; } = string.Empty;
    [JsonPropertyName("hostName")] public string HostName { get; set; } = string.Empty;
    [JsonPropertyName("ips")] public List<string> Ips { get; set; } = new();
    [JsonPropertyName("port")] public int Port { get; set; }
    [JsonPropertyName("btMac")] public string? BtMac { get; set; }
    [JsonPropertyName("btUuid")] public string BtUuid { get; set; } = ProtocolConstants.BluetoothServiceUuid.ToString();
    [JsonPropertyName("tunnel")] public string? TunnelUrl { get; set; }
    [JsonPropertyName("pairToken")] public string PairToken { get; set; } = string.Empty;
    [JsonPropertyName("pinRequired")] public bool PinRequired { get; set; }
}

public sealed class ClientMessage
{
    [JsonPropertyName("t")] public string Type { get; set; } = string.Empty;
    [JsonPropertyName("pairToken")] public string? PairToken { get; set; }
    [JsonPropertyName("pin")] public string? Pin { get; set; }
    [JsonPropertyName("deviceId")] public string? DeviceId { get; set; }
    [JsonPropertyName("deviceName")] public string? DeviceName { get; set; }
    [JsonPropertyName("deviceToken")] public string? DeviceToken { get; set; }
    [JsonPropertyName("dx")] public double Dx { get; set; }
    [JsonPropertyName("dy")] public double Dy { get; set; }
    [JsonPropertyName("b")] public string? Button { get; set; }
    [JsonPropertyName("a")] public string? Action { get; set; }
    [JsonPropertyName("s")] public string? Text { get; set; }
    [JsonPropertyName("n")] public int Count { get; set; }
    [JsonPropertyName("k")] public string? Key { get; set; }
    [JsonPropertyName("cmd")] public string? Command { get; set; }
}

public sealed class ServerResponse
{
    [JsonPropertyName("t")] public string Type { get; set; } = string.Empty;
    [JsonPropertyName("deviceToken")] public string? DeviceToken { get; set; }
    [JsonPropertyName("hostName")] public string? HostName { get; set; }
    [JsonPropertyName("sensitivity")] public double? Sensitivity { get; set; }
    [JsonPropertyName("acceleration")] public double? Acceleration { get; set; }
    [JsonPropertyName("code")] public string? Code { get; set; }
    [JsonPropertyName("message")] public string? Message { get; set; }
}
