using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace L1Browser;

internal sealed class RefreshTests : App
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is not ["start" or "restart"] ||
            Environment.GetEnvironmentVariable("L1BROWSER_DATA") is not { } folder ||
            !Path.GetFileName(folder).StartsWith("L1Refresh-") ||
            !Path.GetFullPath(folder).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run tests/RefreshTests/Run.ps1 with a dedicated temporary test profile");
        Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            "--disable-background-networking --no-proxy-server --host-resolver-rules=\"MAP * ~NOTFOUND, EXCLUDE 127.0.0.1\"");
        var app = new RefreshTests { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        return app.Run();
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            bool restart = e.Args[0] == "restart";
            string file = Path.Combine(DataFolder, "refresh.json");
            var session = restart ? BrowserSession.Load(file) : new BrowserSession();
            var state = session.Tabs.Single();
            session.GoogleSearchSuggestions = false;
            using var server = new Loopback(restart ? new Uri(state.Urls[0]).Port : 0);
            if (!restart)
            {
                Migration();
                state.Count = 4;
                state.Urls[0] = server.Origin + "/a";
                state.Sanitize();
            }
            var workspace = new Workspace(state, () => { }, (_, _) => { }, session, new BrowserLibrary());
            var pane = workspace.Panes.First();
            var host = new Window
            {
                Width = 560, Height = 360, Left = -10000, Top = -10000,
                ShowActivated = false, ShowInTaskbar = false, Content = workspace
            };
            var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                host.Show();
                if (restart) await pane.RestartTest(server);
                else
                {
                    await pane.NavigationTest(server, file, host);
                    pane.Core!.Environment.BrowserProcessExited += (_, _) => exited.TrySetResult();
                }
            }
            finally
            {
                workspace.Dispose();
                host.Close();
            }
            if (!restart)
            {
                await exited.Task.WaitAsync(TimeSpan.FromSeconds(25));
                Console.WriteLine("PASS WebView2 browser exited before restart");
            }
            Shutdown(0);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex);
            Shutdown(1);
        }
    }

    internal static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
        Console.WriteLine("PASS " + scenario);
    }

    private static void Migration()
    {
        using var data = new MemoryStream(Encoding.UTF8.GetBytes("""
            {"Tabs":[{"Urls":["","","https://c.example"],"Options":[
              {"RefreshSeconds":30,"SelectedInner":1,"InnerTabs":[{"Url":"https://a.example"},{"Url":"https://b.example"}]},
              {"RefreshSeconds":15,"InnerTabs":[{"Url":"https://b.example","RefreshSeconds":60,"RefreshMode":1,
                "PrimaryUrl":"https://a.example","RefreshPaused":true,"RefreshRemainingMs":4200}]},
              {"RefreshSeconds":120},
              {"InnerTabs":[
                {"Url":"https://b.example","RefreshSeconds":30,"RefreshMode":8,"PrimaryUrl":"https://a.example"},
                {"Url":"https://b.example","RefreshSeconds":15,"RefreshMode":1,"PrimaryUrl":"javascript:alert(1)"},
                {"Url":"https://b.example","RefreshSeconds":-1,"RefreshPaused":true,"PrimaryUrl":"https://a.example"}]}
            ]}]}
            """));
        var workspace = BrowserSession.Read(data, startup: true).Tabs.Single();
        Check(workspace.Options.All(p => p.RefreshSeconds == 0) && workspace.Options[0].InnerTabs is
            [{ RefreshSeconds: 0 }, { RefreshSeconds: 30, PrimaryUrl: "https://b.example/", RefreshMode: RefreshMode.Current }],
            "Migrate only selected tab");
        Check(workspace.Options[2].InnerTabs is [{ RefreshSeconds: 120, PrimaryUrl: "https://c.example/" }],
            "Migrate sessions without inner tabs");
        Check(workspace.Options[3].InnerTabs.All(t => t.RefreshSeconds == 0 && !t.RefreshPaused && t.PrimaryUrl == ""),
            "Reject corrupt refresh settings");
        workspace.Options[0].SelectedInner = 0;
        workspace.Options[1].Pin = "https://pin.example/";
        var copy = workspace.Snapshot();
        copy.Sanitize();
        Check(copy.Options[0].InnerTabs is [{ RefreshSeconds: 0 }, { RefreshSeconds: 30 }] &&
            copy.Options[1].InnerTabs is [{ Url: "https://pin.example/", PrimaryUrl: "https://a.example/", RefreshSeconds: 60,
                RefreshMode: RefreshMode.Primary, RefreshPaused: true, RefreshRemainingMs: 4200 }],
            "No second migration, preserve explicit settings on startup pin");
    }
}
