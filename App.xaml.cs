using System.IO;
using System.Windows;

namespace L1Browser;

public partial class App : Application
{
    internal static readonly string DataFolder = Environment.GetEnvironmentVariable("L1BROWSER_DATA") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "L1Browser");
    private Mutex? _instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _instance = new Mutex(true, @"Local\L1Browser.Main", out bool first);
        if (!first)
        {
            MessageBox.Show("L1 Browser уже открыт. Переключитесь на него через Alt+Tab.", "L1 Browser");
            Shutdown();
            return;
        }
        new MainWindow().Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
