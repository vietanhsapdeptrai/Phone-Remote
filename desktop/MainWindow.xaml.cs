using System.ComponentModel;
using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Media;
using PhoneRemote.Desktop.Models;
using PhoneRemote.Desktop.Services;

namespace PhoneRemote.Desktop;

public sealed class DeviceViewItem
{
    public string DeviceId { get; set; } = string.Empty;
    public string DeviceName { get; set; } = string.Empty;
    public string LastSeenText { get; set; } = string.Empty;
}

public partial class MainWindow : Window
{
    private readonly AppConfig _config;
    private readonly InputSimulator _input;
    private readonly PairingService _pairing;
    private readonly CommandDispatcher _dispatcher;
    private readonly LanWebSocketServer _lanServer;
    private readonly BluetoothRfcommServer _btServer;
    private readonly TunnelService _tunnel;

    private NotifyIcon? _trayIcon;
    private bool _isExiting;
    private bool _trayHintShown;
    private bool _uiReady;

    public MainWindow(bool startMinimized)
    {
        InitializeComponent();

        _config = AppConfig.Load();
        _input = new InputSimulator();
        _pairing = new PairingService(_config);
        _dispatcher = new CommandDispatcher(_config, _pairing, _input);
        _lanServer = new LanWebSocketServer(_config.Port, _dispatcher);
        _btServer = new BluetoothRfcommServer(_dispatcher);
        _tunnel = new TunnelService(_config.Port);

        _dispatcher.Log += AppendLog;
        _lanServer.Log += AppendLog;
        _btServer.Log += AppendLog;
        _tunnel.Log += AppendLog;

        _pairing.DevicesChanged += () => Dispatcher.BeginInvoke(RefreshDevicesList);
        _dispatcher.ActiveSessionsChanged += () => Dispatcher.BeginInvoke(RefreshLiveStatus);
        _btServer.StatusChanged += () => Dispatcher.BeginInvoke(RefreshConnectionUiAndQr);
        _tunnel.StateChanged += () => Dispatcher.BeginInvoke(RefreshConnectionUiAndQr);

        InitControlsFromConfig();
        SetupTrayIcon();
        _uiReady = true;

        Loaded += async (_, _) => await StartAllServicesAsync();
        if (startMinimized)
        {
            _ = StartAllServicesAsync();
        }
    }

    private bool _servicesStarted;
    private async Task StartAllServicesAsync()
    {
        if (_servicesStarted) return;
        _servicesStarted = true;

        try
        {
            _lanServer.Start();
        }
        catch (Exception ex)
        {
            AppendLog($"[Wi-Fi / LAN] Không thể mở cổng {_config.Port}: {ex.Message}");
        }

        await _btServer.StartAsync();

        if (_config.AutoEnableTunnel)
        {
            _tunnel.Start();
        }

        Dispatcher.Invoke(() =>
        {
            RefreshConnectionUiAndQr();
            RefreshDevicesList();
            RefreshLiveStatus();
        });
    }

    private void InitControlsFromConfig()
    {
        ChkRequirePin.IsChecked = _config.RequirePin;
        SliderSensitivity.Value = _config.MouseSensitivity;
        SliderAccel.Value = _config.MouseAcceleration;
        TxtSensitivityVal.Text = $"{_config.MouseSensitivity:0.0}x";
        TxtAccelVal.Text = $"{_config.MouseAcceleration:0.00}x";
        ChkAutoStart.IsChecked = StartupService.IsEnabled();
        UpdatePinVisibility();
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new NotifyIcon
        {
            Icon = CreateAppIcon(),
            Text = "PhoneRemote — Đang chạy ngầm",
            Visible = true
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("Mở PhoneRemote", null, (_, _) => Dispatcher.Invoke(RestoreFromTray));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Thoát hoàn toàn", null, async (_, _) => await ExitApplicationAsync());
        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(RestoreFromTray);
    }

    private static Icon CreateAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var bg = new SolidBrush(System.Drawing.Color.FromArgb(15, 23, 42));
        using var accent = new SolidBrush(System.Drawing.Color.FromArgb(56, 189, 248));
        g.FillEllipse(bg, 1, 1, 30, 30);
        g.FillEllipse(accent, 9, 9, 14, 14);
        return System.Drawing.Icon.FromHandle(bmp.GetHicon());
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_isExiting)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown && _trayIcon != null)
            {
                _trayHintShown = true;
                _trayIcon.ShowBalloonTip(
                    2500,
                    "PhoneRemote vẫn đang chạy ngầm",
                    "Nhấp chuột phải vào biểu tượng ở khay hệ thống để thoát hoàn toàn.",
                    ToolTipIcon.Info);
            }
            return;
        }
        base.OnClosing(e);
    }

    private async Task ExitApplicationAsync()
    {
        _isExiting = true;
        _tunnel.Stop();
        await _lanServer.DisposeAsync();
        await _btServer.DisposeAsync();
        _input.ReleaseAllModifiers();

        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }

        Dispatcher.Invoke(() => System.Windows.Application.Current.Shutdown());
    }

    private void RefreshConnectionUiAndQr()
    {
        var ips = PairingService.GetLocalIpv4Addresses();
        TxtLanInfo.Text = ips.Count > 0
            ? string.Join(" | ", ips.Select(ip => $"{ip}:{_config.Port}"))
            : $"Chưa có IP mạng LAN (cổng {_config.Port})";

        TxtBtInfo.Text = _btServer.StatusText;

        BtnToggleTunnel.Content = _tunnel.IsRunning ? "Tắt Tunnel" : "Bật Tunnel";
        TxtTunnelInfo.Text = _tunnel.IsRunning
            ? _tunnel.StatusText
            : "Đang tắt (bật khi cần điều khiển qua 4G/mạng ngoài)";

        TxtPinCode.Text = _pairing.CurrentPin;
        UpdatePinVisibility();

        string qrJson = _pairing.BuildQrJson(_btServer.LocalBluetoothMac, _tunnel.CurrentWssUrl);
        ImgQr.Source = PairingService.GenerateQrImage(qrJson);
    }

    private void UpdatePinVisibility()
    {
        PinBox.Visibility = _config.RequirePin ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshDevicesList()
    {
        var items = _pairing.GetPairedDevicesSnapshot()
            .OrderByDescending(d => d.LastSeenAt)
            .Select(d => new DeviceViewItem
            {
                DeviceId = d.DeviceId,
                DeviceName = d.DeviceName,
                LastSeenText = $"Lần cuối: {d.LastSeenAt:dd/MM/yyyy HH:mm}"
            })
            .ToList();

        ListDevices.ItemsSource = items;
        TxtNoDevices.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshLiveStatus()
    {
        var active = _dispatcher.GetAuthenticatedSessions();
        if (active.Count == 0)
        {
            DotLiveStatus.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(100, 116, 139));
            TxtLiveStatus.Text = "Chưa có điện thoại kết nối";
        }
        else
        {
            DotLiveStatus.Fill = new SolidColorBrush(System.Windows.Media.Color.FromRgb(34, 197, 94));
            var first = active[0];
            TxtLiveStatus.Text = active.Count == 1
                ? $"{first.DeviceName} ({first.Channel})"
                : $"{active.Count} thiết bị đang kết nối ({first.Channel})";
        }
    }

    private void AppendLog(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}";
        Dispatcher.BeginInvoke(() =>
        {
            if (TxtLog.Text.Length > 24000)
            {
                TxtLog.Text = TxtLog.Text[^12000..];
            }
            TxtLog.AppendText(line);
            TxtLog.ScrollToEnd();
        });
    }

    private void BtnRefreshQr_Click(object sender, RoutedEventArgs e)
    {
        _pairing.RotatePairingCredentials();
        RefreshConnectionUiAndQr();
        AppendLog("Đã tạo mới mã QR và mã PIN ghép nối.");
    }

    private void ChkRequirePin_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        _config.RequirePin = ChkRequirePin.IsChecked == true;
        _config.Save();
        RefreshConnectionUiAndQr();
        AppendLog(_config.RequirePin ? "Đã bật yêu cầu mã PIN 6 số khi ghép nối." : "Đã tắt yêu cầu mã PIN 6 số.");
    }

    private void BtnToggleTunnel_Click(object sender, RoutedEventArgs e)
    {
        if (_tunnel.IsRunning)
        {
            _tunnel.Stop();
        }
        else
        {
            _tunnel.Start();
        }
    }

    private void BtnRevokeDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string deviceId)
        {
            _pairing.RevokeDevice(deviceId);
        }
    }

    private void SliderSensitivity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady) return;
        _config.MouseSensitivity = Math.Round(SliderSensitivity.Value, 1);
        TxtSensitivityVal.Text = $"{_config.MouseSensitivity:0.0}x";
        _config.Save();
    }

    private void SliderAccel_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady) return;
        _config.MouseAcceleration = Math.Round(SliderAccel.Value, 2);
        TxtAccelVal.Text = $"{_config.MouseAcceleration:0.00}x";
        _config.Save();
    }

    private void ChkAutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        bool enable = ChkAutoStart.IsChecked == true;
        _config.AutoStart = enable;
        _config.Save();
        StartupService.SetEnabled(enable);
        AppendLog(enable ? "Đã bật tự khởi động cùng Windows." : "Đã tắt tự khởi động cùng Windows.");
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e)
    {
        TxtLog.Clear();
    }
}
