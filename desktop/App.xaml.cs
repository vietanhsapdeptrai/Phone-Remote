using System.Windows;

namespace PhoneRemote.Desktop;

public partial class App : System.Windows.Application
{
    private MainWindow? _mainWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        _mainWindow = new MainWindow(startMinimized);
        if (!startMinimized)
        {
            _mainWindow.Show();
        }
    }
}
