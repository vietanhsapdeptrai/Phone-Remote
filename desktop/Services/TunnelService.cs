using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace PhoneRemote.Desktop.Services;

public sealed partial class TunnelService : IDisposable
{
    private readonly int _port;
    private Process? _process;
    private readonly object _lock = new();

    public bool IsRunning => _process is { HasExited: false };
    public string? CurrentWssUrl { get; private set; }
    public string StatusText { get; private set; } = "Đang tắt";

    public event Action<string>? Log;
    public event Action? StateChanged;

    [GeneratedRegex(@"https://([a-z0-9-]+\.trycloudflare\.com)", RegexOptions.IgnoreCase)]
    private static partial Regex TryCloudflareRegex();

    public TunnelService(int port)
    {
        _port = port;
    }

    public static string? FindCloudflaredPath()
    {
        string baseDir = AppContext.BaseDirectory;
        string userTools = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".local", "tools", "bin", "cloudflared.exe");

        string[] candidates =
        {
            Path.Combine(baseDir, "cloudflared.exe"),
            Path.Combine(baseDir, "tools", "cloudflared.exe"),
            userTools
        };

        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }

        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (string dir in pathEnv.Split(Path.PathSeparator))
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim(), "cloudflared.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch { }
            }
        }

        return null;
    }

    public void Start()
    {
        lock (_lock)
        {
            if (IsRunning) return;

            string? exe = FindCloudflaredPath();
            if (exe == null)
            {
                StatusText = "Không tìm thấy cloudflared.exe";
                Log?.Invoke("[Tunnel] Không tìm thấy cloudflared.exe bên cạnh ứng dụng hoặc trong PATH.");
                StateChanged?.Invoke();
                return;
            }

            CurrentWssUrl = null;
            StatusText = "Đang khởi tạo Cloudflare Tunnel...";
            StateChanged?.Invoke();

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = $"tunnel --no-autoupdate --url http://127.0.0.1:{_port}",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) => ParseLine(e.Data);
            proc.ErrorDataReceived += (_, e) => ParseLine(e.Data);
            proc.Exited += (_, _) =>
            {
                lock (_lock)
                {
                    if (_process == proc)
                    {
                        _process = null;
                        CurrentWssUrl = null;
                        StatusText = "Đã tắt";
                    }
                }
                Log?.Invoke("[Tunnel] Cloudflare Tunnel đã dừng.");
                StateChanged?.Invoke();
            };

            try
            {
                proc.Start();
                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();
                _process = proc;
                Log?.Invoke("[Tunnel] Đã khởi chạy cloudflared Quick Tunnel...");
            }
            catch (Exception ex)
            {
                StatusText = "Lỗi khởi chạy Tunnel";
                Log?.Invoke($"[Tunnel] Lỗi khởi chạy cloudflared: {ex.Message}");
                StateChanged?.Invoke();
            }
        }
    }

    private void ParseLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var m = TryCloudflareRegex().Match(line);
        if (m.Success)
        {
            string wss = $"wss://{m.Groups[1].Value}/ws";
            bool changed;
            lock (_lock)
            {
                changed = CurrentWssUrl != wss;
                CurrentWssUrl = wss;
                StatusText = wss;
            }

            if (changed)
            {
                Log?.Invoke($"[Tunnel] Đã sẵn sàng địa chỉ Internet: {wss}");
                StateChanged?.Invoke();
            }
        }
    }

    public void Stop()
    {
        Process? toKill;
        lock (_lock)
        {
            toKill = _process;
            _process = null;
            CurrentWssUrl = null;
            StatusText = "Đang tắt";
        }

        if (toKill != null)
        {
            try
            {
                if (!toKill.HasExited)
                {
                    toKill.Kill(entireProcessTree: true);
                }
            }
            catch { }
            finally
            {
                toKill.Dispose();
            }
        }

        StateChanged?.Invoke();
    }

    public void Dispose() => Stop();
}
