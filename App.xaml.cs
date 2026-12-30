using System.IO;
using System.Windows;

namespace L1Browser;

public partial class App : Application
{
    internal static bool Portable => File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
    internal static bool Installed => !Portable && File.Exists(Path.Combine(AppContext.BaseDirectory, "installed.flag"));
    private static readonly Lazy<string> Profile = new(() => ProfileStorage.Resolve(
        Environment.GetEnvironmentVariable("L1BROWSER_DATA"), Portable, AppContext.BaseDirectory, LocalData));
    private static string LocalData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolderOption.DoNotVerify);
    internal static string DataFolder => Profile.Value;
    private ProfileStorage? _storage;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            _storage = ProfileStorage.Open(DataFolder, LocalData);
            if (_storage == null)
            {
                MessageBox.Show("Этот профиль L1 Browser уже открыт. Переключитесь на него через Alt+Tab.", "L1 Browser");
                Shutdown(2);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                   NotSupportedException or System.Security.SecurityException or WaitHandleCannotBeOpenedException)
        {
            MessageBox.Show("Не удалось открыть профиль L1 Browser. Проверьте доступ к папке профиля и убедитесь, что её файлы не заняты.",
                "L1 Browser", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(3);
            return;
        }
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { base.OnExit(e); }
        finally { _storage?.Dispose(); }
    }
}
