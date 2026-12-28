using System.Diagnostics;
using System.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace L1Browser;

internal sealed class SuggestionTests : App
{
    [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktop(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        internal int Size;
        internal string? Reserved, Desktop, Title;
        internal int X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        internal short ShowWindow, ReservedSize;
        internal nint ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        internal nint Process, Thread;
        internal int Pid, Tid;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, nint processSecurity,
        nint threadSecurity, bool inherit, uint flags, nint environment, string? cwd,
        ref StartupInfo startup, out ProcessInfo process);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--worker", var id] && Environment.GetEnvironmentVariable("L1_SUGGESTION_TEST") == id)
        {
            using var log = new StreamWriter(Path.Combine(Root(id), "test.log")) { AutoFlush = true };
            Console.SetOut(log);
            Console.SetError(log);
            return Launch(Root(id));
        }
        if (args.Any(arg => arg is not ("--live" or "--snapshot")))
            throw new ArgumentException("SuggestionTests [--live] [--snapshot]");
        string run = Guid.NewGuid().ToString("N");
        string folder = Directory.CreateDirectory(Root(run)).FullName;
        Console.WriteLine("Artifacts: " + folder);
        Environment.SetEnvironmentVariable("L1_SUGGESTION_TEST", run);
        Environment.SetEnvironmentVariable("L1_SUGGESTION_OPTIONS", string.Join(' ', args));
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted")
            return Launch(folder);
        // Bind before WPF starts. Never switch desktops or inject system-wide input.
        string name = "L1-" + run;
        var desktop = CreateDesktop(name, 0, 0, 0, 0x1ff, 0);
        if (desktop == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var info = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = name };
            var exe = Path.Combine(AppContext.BaseDirectory, "SuggestionTests.exe");
            var command = new StringBuilder($"\"{exe}\" --worker {run}");
            if (!CreateProcess(exe, command, 0, 0, false, 0x08000000, 0, folder, ref info, out var pi))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            CloseHandle(pi.Thread);
            using var child = Process.GetProcessById(pi.Pid);
            _ = child.Handle;
            CloseHandle(pi.Process);
            if (!child.WaitForExit(150000)) throw new TimeoutException("WPF test");
            Console.Write(File.ReadAllText(Path.Combine(folder, "test.log")));
            return child.ExitCode;
        }
        finally { CloseDesktop(desktop); }
    }

    private static string Root(string id) =>
        Path.Combine(Path.GetTempPath(), "L1Suggestions-" + Guid.ParseExact(id, "N").ToString("N"));

    private static int Launch(string folder)
    {
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", folder);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(folder, "WebView2"));
        Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            "--disable-background-networking --host-resolver-rules=\"MAP * ~NOTFOUND, EXCLUDE 127.0.0.1\"");
        var session = new BrowserSession();
        session.Tabs.Single().Count = 1;
        if (!session.Save(Path.Combine(folder, "session.json"))) throw new IOException("Session");
        var app = new SuggestionTests();
        app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
            app.Shutdown(1);
        };
        return app.Run();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await ProviderChecks.Run();
            using var fixture = new Fixture();
            var main = (MainWindow)MainWindow;
            var pane = main.OpenPanes.Single();
            var options = Environment.GetEnvironmentVariable("L1_SUGGESTION_OPTIONS")?.Split(' ') ?? [];
            await pane.CheckSuggestions(fixture.Site, options).WaitAsync(TimeSpan.FromMinutes(2));
            Console.WriteLine("PASS");
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Shutdown(1);
        }
    }
}
