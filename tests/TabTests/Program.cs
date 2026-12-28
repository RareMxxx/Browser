using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace L1Browser;

public partial class BrowserPane
{
    internal PaneOptions Model => Options;
    internal object CurrentLive => ActiveTab;
    internal object? CurrentView => _view;
    internal void Select(int index) => SelectInner(index);
    internal bool LoadedAt(string url) => !_loading && Core?.Source == url && Core.DocumentTitle.Length != 0;
    internal void RequestDetach() => DetachRequested?.Invoke();
    internal bool TimerStopped => !_position.IsEnabled && !_refresh.IsEnabled && !_edgeScroll.IsEnabled;
    internal void BeginRefresh() => SetRefresh(ActiveTab, 1800, RefreshMode.Primary, Url);
    internal void EndRefresh() => SetRefresh(ActiveTab, 0, RefreshMode.Current, "");
    internal long ActiveDeadline => _refresh.IsEnabled ? ActiveTab.RefreshDue : 0;
}

public partial class MainWindow
{
    internal void AddTestWorkspace() => AddTab(restored: new WorkspaceState { Count = 1, Name = "Cross" });
    internal void CloseTestWorkspace() => CloseTab(CurrentState);
}

internal static partial class TabTests
{
    private static string FileName => Path.Combine(App.DataFolder, "session.json");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(50);
    private static int _checks;

    [STAThread]
    public static int Main(string[] args)
    {
        CheckTabState();
        var folder = Directory.CreateTempSubdirectory("L1TabTests-");
        Console.WriteLine($"Test profile: {folder.FullName}");
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", folder.FullName);
        using var fixture = new Fixture();
        var session = new BrowserSession();
        session.Tabs[0].Count = 2;
        session.Tabs[0].Options[0].Profile = 2;
        session.Tabs[0].Options[1].Profile = 4;
        if (!session.Save(FileName)) throw new IOException("Cannot initialize test session");
        var app = new App();
        app.InitializeComponent();
        app.DispatcherUnhandledException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
            app.Shutdown(1);
        };
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                await Run((MainWindow)app.MainWindow, fixture.Site, args).WaitAsync(TimeSpan.FromMinutes(3));
                Console.WriteLine($"PASS ({_checks} checks)");
                app.Shutdown();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        }, DispatcherPriority.ApplicationIdle);
        return app.Run();
    }

    private static void CheckTabState()
    {
        const string page = "https://local.example/";
        var valid = new TabWindowState
        {
            Home = 99, InsertAt = -4,
            Options = new PaneOptions
            {
                Profile = 1, Pin = page, PinProfile = 3,
                InnerTabs = [new() { Url = page }, new() { Url = page, Profile = 3 },
                    new() { Url = "javascript:x", Profile = 123 }]
            }
        };
        var state = new WorkspaceState { TabWindows = [valid, new(), null!, new() { Options = null! }] };
        state.Sanitize();
        Check(state.TabWindows.Single() == valid && valid is { Home: 5, InsertAt: 0 } &&
            valid.Options.InnerTabs[2] is { Url: "", Profile: null }, "sanitize detached windows");
        Check(valid.Options.SelectedInner == 1, "same URL pin matches the correct account");
        state.Swap(5, 1);
        Check(valid.Home == 1 && state.Snapshot().TabWindows.Single().Options.InnerTabs.Count == 3,
            "return address follows swapped pane and session snapshot");
    }

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
        Console.WriteLine($"OK {++_checks}: {scenario}");
    }

    private static async Task Until(Func<bool> ready, string condition)
    {
        long start = Environment.TickCount64;
        while (!ready())
        {
            if (Environment.TickCount64 - start > Timeout.TotalMilliseconds) throw new TimeoutException(condition);
            await Task.Delay(40);
        }
    }

    private static async Task<string> Js(CoreWebView2 core, string code) =>
        await core.ExecuteScriptAsync(code).WaitAsync(Timeout);

    private static async Task ClickLink(CoreWebView2 core)
    {
        string json = await Js(core, "(()=>{const r=pop.getBoundingClientRect();return [r.left+5,r.top+5]})()");
        double[] xy = JsonSerializer.Deserialize<double[]>(json)!;
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                JsonSerializer.Serialize(new { type, x = xy[0], y = xy[1], button = "left", clickCount = 1 })).WaitAsync(Timeout);
    }

    private static (WeakReference Window, WeakReference Pane) RoundTrip(BrowserPane pane)
    {
        pane.Workspace.TearOff(pane, 0, new Point(950, 200));
        var host = pane.Workspace.Panes.Single(p => p.IsTabWindow);
        var window = Window.GetWindow(host);
        host.MoveInnerTo(0, pane, 0);
        return (new(window), new(host));
    }

    private static async Task CheckRelease(BrowserPane pane)
    {
        var core = pane.Core;
        var refs = RoundTrip(pane);
        for (int attempt = 0; attempt < 8 && (refs.Pane.IsAlive || refs.Window.IsAlive); attempt++)
        {
            await Task.Delay(150);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        Check(!refs.Window.IsAlive && !refs.Pane.IsAlive && pane.Core == core,
            $"released standalone owner (window live: {refs.Window.IsAlive}, pane live: {refs.Pane.IsAlive})");
    }

    private static async Task Run(MainWindow main, string site, string[] args)
    {
        main.Width = 856;
        main.Height = 520;
        main.Left = 10;
        main.Top = 10;
        main.UpdateLayout();
        var panes = main.OpenPanes.ToArray();
        var (a, b) = (panes[0], panes[1]);
        var ws = a.Workspace;
        var state = (WorkspaceState)main.Tabs.SelectedItem;
        main.AddWorkspace.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        main.UpdateLayout();
        var single = main.OpenPanes.Single(p => p.Workspace != ws);
        Check(single.IsVisible && single.Search.IsVisible && !single.StartGrip.IsVisible && !single.InnerStrip.IsVisible &&
            main.Tabs.SelectedItem is WorkspaceState { Count: 1, Header: "Новая вкладка" }, "ordinary plus opens one page");
        single.NewInner();
        Check(single.InnerStrip.IsVisible && single.InnerCount == 2, "inner tabs reveal their strip");
        single.CloseInner();
        Check(!single.InnerStrip.IsVisible, "closing the second tab removes the redundant strip");
        single.Workspace.HideBars(true, true);
        Check(single.InnerStrip.IsVisible && single.CompactAddresses.IsVisible, "compact mode keeps the URL toggle");
        single.Workspace.HideBars(false);
        main.CloseTestWorkspace();
        main.UpdateLayout();
        a.HideBar(true);
        Check(a.InnerStrip.IsVisible && a.InnerHeaders.Children.Count == 1, "single tab and hidden address");
        a.Open(site + "/first");
        await Until(() => a.LoadedAt(site + "/first"), "WebView2 initial navigation");
        Check(!a.Bar.IsVisible && a.InnerStrip.IsVisible, "strip remains on loaded page");
        a.HideBar(false);
        var core = a.Core!;
        a.Open(site + "/form");
        await Until(() => a.LoadedAt(site + "/form") && core.CanGoBack, "navigation history");
        var model = a.Model.InnerTabs.Single();
        var live = a.CurrentLive;
        var view = a.CurrentView;
        int visits = 0;
        core.NavigationStarting += (_, _) => ++visits;
        await Js(core, """
            window.keep=42; field.value="form"; document.cookie="login=ok;path=/";
            localStorage.account="two"; sessionStorage.tab="same"; scrollTo(0,420); document.title="Saved"
            """);
        await Until(() => model.Title == "Saved" && model.ScrollY == 420, "title and scroll checkpoint");
        async Task Preserved(BrowserPane pane, string action)
        {
            await Task.Delay(120);
            Check(pane.Core == core && pane.CurrentLive == live && pane.CurrentView == view &&
                pane.Model.InnerTabs[pane.Model.SelectedInner] == model && core.Profile.ProfileName == "L1-2" &&
                core.CanGoBack && visits == 0 &&
                await Js(core, """
                    window.keep===42 && field.value==="form" && document.cookie.includes("login=ok") &&
                    sessionStorage.tab==="same" && localStorage.account==="two" && scrollY===420
                    """) == "true", action + ": same model/live/view/core, account, history, DOM, form, storage and scroll");
        }

        await CheckRelease(a);
        a.BeginRefresh();
        long due = a.ActiveDeadline;
        Check(a.MoveInnerTo(0, b, 0) && a.Empty && a.InnerCount == 1 && b.InnerCount == 1, "move only tab into empty pane");
        Check(due > Environment.TickCount64 && a.ActiveDeadline == 0 && b.ActiveDeadline == due,
            "transfer moves the refresh deadline, leaving no active timer in the old pane");
        await Preserved(b, "cross profile move");
        Check(model.Profile == 2 && b.Model.Profile == 4 && b.ProfileLabel.Content.Equals(2), "profile override and label");
        ws.TearOff(b, 0, new Point(930, 410));
        var window = main.OpenPanes.Single(p => p.IsTabWindow);
        var host = Window.GetWindow(window);
        await Preserved(window, "tear-off");
        Check(window.ActiveDeadline == due && b.ActiveDeadline == 0 && model.PrimaryUrl == site + "/form",
            "tear-off keeps the original timer and primary URL");
        Check(host.Owner == null && state.TabWindows.Single().Options.InnerTabs.Single() == model, "independent window, one state");
        if (args.Contains("--gestures")) ScreenShot(host, "window");
        main.WindowState = WindowState.Minimized;
        await Task.Delay(180);
        Check(host.IsVisible && host.WindowState != WindowState.Minimized, "main minimization leaves tab window available");
        main.WindowState = WindowState.Normal;
        host.WindowState = WindowState.Minimized;
        await Task.Delay(180);
        Check(window.HostMinimized, "standalone minimization");
        host.WindowState = WindowState.Normal;
        await Preserved(window, "restore");
        window.NewInner(site + "/two");
        await Until(() => window.LoadedAt(site + "/two"), "second standalone page");
        window.Select(0);
        Check(window.MoveInnerTo(0, window, 2) && window.Model.SelectedInner == 1 &&
            window.Model.InnerTabs[1] == model, "reorder selection");
        await Preserved(window, "reorder");
        var button = (Button)LogicalTreeHelper.FindLogicalNode(host, "FloatReattach");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!host.IsVisible && b.InnerCount == 2 && !state.TabWindows.Any() && window.TimerStopped, "group return and empty window cleanup");
        await Preserved(b, "return window");
        Check(b.ActiveDeadline == due && model.RefreshMode == RefreshMode.Primary, "reattach keeps timer and mode");
        b.EndRefresh();
        b.RequestDetach();
        await Until(() => b.Detached, "detach pane");
        Check(!b.IsTabWindow && b.InnerCount == 2, "whole pane detaches");
        await Preserved(b, "whole pane detach");
        Window.GetWindow(b).Close();
        await Preserved(b, "whole pane reattach");
        b.Select(0);
        b.SetSleeping(true);
        await Until(() => core.IsSuspended, "suspend inactive page");
        Check(b.MoveInnerTo(1, a, 0), "move suspended tab");
        await Until(() => !core.IsSuspended, "resume on transfer");
        b.SetSleeping(false);
        await Preserved(a, "suspend and transfer");
        b.CloseInner();
        b.Open(site + "/two");
        await Until(() => b.LoadedAt(site + "/two"), "load destination account");
        Check(b.Core!.Profile.ProfileName == "L1-4" &&
            await Js(b.Core, "!document.cookie.includes('login=ok') && !localStorage.account") == "true",
            "different pane account has separate cookie and storage");
        var independent = b.Core;
        for (int i = 0; i < 12; i++)
        {
            if (!a.MoveInnerTo(0, b, 0) || !b.MoveInnerTo(0, a, 0)) throw new InvalidOperationException("repeat");
        }
        await Preserved(a, "24 transfers");
        Check(b.Core == independent && a.Viewport.Children.Count == 1 && b.Viewport.Children.Count == 1, "one physical controller per live page");
        ws.TearOff(a, 0, new Point(950, 200));
        var cross = main.OpenPanes.Single(p => p.IsTabWindow);
        main.AddTestWorkspace();
        main.UpdateLayout();
        var other = main.OpenPanes.Single(p => p.Workspace != ws);
        Check(cross.MoveInnerTo(0, other, 0) && !state.TabWindows.Any(), "workspace transfer while original grid is hidden");
        await Preserved(other, "different workspace");
        other.Workspace.TearOff(other, 0, new Point(960, 240));
        var foreignWindow = main.OpenPanes.Single(p => p.IsTabWindow);
        main.Tabs.SelectedItem = state;
        main.UpdateLayout();
        foreignWindow.MoveInnerTo(0, a, 0);
        main.Tabs.SelectedIndex = 1;
        main.CloseTestWorkspace();
        main.UpdateLayout();
        await Preserved(a, "after closing previous workspace");
        Check(a.Core == core && main.OpenPanes.Count() == 2, "closed workspace no longer owns transferred page");
        await Js(core, "history.pushState({},'', '/spa?q=1');document.title='Event title'");
        await Until(() => a.Location.Text == site + "/spa?q=1" && model.Title == "Event title", "SPA source and title event");
        Check(state.Urls[0] == site + "/spa?q=1" && state.Urls[1] == site + "/two" && a.Back.IsEnabled, "source, history and title routed to destination only");
        await ClickLink(core);
        await Until(() => a.InnerCount == 2 && a.LoadedAt(site + "/popup"), "user-initiated target blank");
        Check(b.InnerCount == 1 && a.Core!.Profile.ProfileName == "L1-2", "popup uses new pane and originating account");
        a.CloseInner();
        await Js(core, "link.click()");
        await Until(() => a.LoadedAt(site + "/linked"), "ordinary link");
        core.GoBack();
        await Until(() => a.LoadedAt(site + "/spa?q=1") && a.Forward.IsEnabled, "back and forward state");
        Check(b.Location.Text == site + "/two", "old pane unaffected by link navigation");
        a.Open(site + "/slow");
        await Until(() => !a.ReadyForAnalysis, "start delayed navigation");
        a.MoveInnerTo(0, b, 1);
        await Until(() => b.LoadedAt(site + "/slow") && b.ReadyForAnalysis, "navigation after transfer");
        Check(a.Empty && b.Core == core && b.Location.Text == site + "/slow", "in-flight request completes in new owner");
        a.Open(site + "/init");
        var starting = a.CurrentLive;
        a.MoveInnerTo(0, b, 2);
        await Until(() => b.LoadedAt(site + "/init"), "controller initialization transfer");
        Check(b.CurrentLive == starting && a.Empty, "transfer while EnsureCoreWebView2Async awaits");
        b.CloseInner();
        b.MoveInnerTo(1, a, 0);
        if (args.Contains("--gestures")) await Gestures(main, a, b);
        await Js(core, "scrollTo(0, 360)");
        await Until(() => model.ScrollY == 360, "checkpoint before shutdown");
        ws.TearOff(a, 0, new Point(950, 200));
        var pending = main.OpenPanes.Single(p => p.IsTabWindow);
        var old = pending.CurrentView;
        var saved = state.Snapshot();
        Check(saved.TabWindows.Single().Options.InnerTabs.Single().Url == site + "/slow" &&
            saved.Options.SelectMany(p => p.InnerTabs).All(t => t.Url != site + "/slow"), "snapshot has one copy");
        main.Close();
        Check(pending.TimerStopped && pending.CurrentView == null && old != null, "exit releases controller and timers");
        var second = new MainWindow();
        Application.Current.MainWindow = second;
        second.Show();
        await Until(() => second.OpenPanes.Any(p => p.IsTabWindow && p.LoadedAt(site + "/slow")), "reopen session");
        var restored = second.OpenPanes.Single(p => p.IsTabWindow);
        Check(restored.Core!.Profile.ProfileName == "L1-2", "restore URL and original account after exit");
        await Task.Delay(250);
        Check(await Js(restored.Core, "scrollY") == "360", "restore detached scroll checkpoint");
        restored.CloseInner();
        Check(restored.TimerStopped && restored.CurrentView == null && second.OpenPanes.Count() == 2, "close final standalone tab");
        second.Close();
        Check(BrowserSession.Load(FileName).Tabs.Single().TabWindows.Count == 0, "closed standalone tab stays closed");
    }

}
