using System.IO;
using System.Windows;

namespace L1Browser;

public partial class App : Application
{
    internal static bool Portable => File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
    internal static bool Installed => !Portable && File.Exists(Path.Combine(AppContext.BaseDirectory, "installed.flag"));
    internal static readonly string DataFolder = Environment.GetEnvironmentVariable("L1BROWSER_DATA") ??
        (Portable ? Path.Combine(AppContext.BaseDirectory, "Data") :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "L1Browser"));
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DataFolder)).ToUpperInvariant();
        var defaultProfile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "L1Browser");
        string suffix = profile.Equals(defaultProfile, StringComparison.OrdinalIgnoreCase) ? "Main"
            : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(profile)));
        _instance = new Mutex(true, @"Local\L1Browser." + suffix, out bool first);
        if (!first)
        {
            MessageBox.Show("L1 Browser уже открыт. Переключитесь на него через Alt+Tab.", "L1 Browser");
            Shutdown();
            return;
        }
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
