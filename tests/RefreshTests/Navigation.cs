using System.Windows;
using System.Windows.Controls;
using static L1Browser.RefreshTests;

namespace L1Browser;

public partial class BrowserPane
{
    private static async Task Until(Func<bool> ready, string scenario, int timeout = 10000)
    {
        long end = Environment.TickCount64 + timeout;
        while (!ready())
        {
            if (Environment.TickCount64 > end) throw new TimeoutException(scenario);
            await Task.Delay(30);
        }
    }

    private static Task LoadedAt(LiveTab tab, string url) =>
        Until(() => !tab.Loading && tab.State.Url == url && tab.Core?.Source == url, "Open " + url, 40000);

    // Advance only the deadline. The production dispatcher must perform all navigations.
    private static async Task ExpectGet(Loopback server, LiveTab tab, string path, bool fullInterval = false)
    {
        int count = server.Count("GET " + path);
        if (!fullInterval) tab.RefreshDue = Environment.TickCount64 + 80;
        try { await Until(() => server.Count("GET " + path) > count, "GET " + path, fullInterval ? 18000 : 4000); }
        catch (TimeoutException)
        {
            Console.Error.WriteLine($"Source {tab.Core?.Source}, loading {tab.Loading}, remaining {tab.RefreshDue - Environment.TickCount64} ms");
            throw;
        }
        await Until(() => !tab.Loading, "Complete " + path);
        await Task.Delay(300);
        Check(server.Count("GET " + path) == count + 1, "Exactly one GET " + path);
    }

    private void PauseOrResume() => RefreshPause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private void ConfigureInDialog(int seconds, RefreshMode mode, string? manual = null, bool useCurrent = false)
    {
        var dialog = new RefreshWindow(ActiveTab.State)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, ShowActivated = false
        };
        dialog.ContentRendered += (_, _) =>
        {
            dialog.Interval.SelectedIndex = Array.IndexOf(InnerTab.RefreshIntervals, seconds);
            dialog.Primary.IsChecked = mode == RefreshMode.Primary;
            dialog.Current.IsChecked = mode == RefreshMode.Current;
            if (manual != null) dialog.PrimaryAddress.Text = manual;
            if (useCurrent) dialog.UseCurrent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            dialog.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (dialog.IsVisible) dialog.Close();
        };
        Check(dialog.ShowDialog() == true, "Save dialog " + mode);
        SetRefresh(ActiveTab, dialog.Seconds, dialog.Mode, dialog.PrimaryUrl);
    }

    internal async Task NavigationTest(Loopback server, string file, Window host)
    {
        string root = server.Origin;
        var first = ActiveTab;
        await LoadedAt(first, root + "/a");
        VerifyRuntime(first.Core!);
        Check(!server.FirstSignedIn("GET /a"), "Clean test profile");
        ConfigureInDialog(15, RefreshMode.Primary);
        long due = first.RefreshDue;
        HideBar(true);
        Check(RefreshStrip.IsVisible && !Bar.IsVisible && InnerStrip.IsVisible &&
            RefreshStatus.Content.ToString()!.Contains("Первичный"), "Hidden address bar with visible status");
        await first.Core!.ExecuteScriptAsync("document.querySelector('a').click()");
        await LoadedAt(first, root + "/b");
        Check(first.State.PrimaryUrl == root + "/a" && first.RefreshDue == due, "Link preserves primary URL and deadline");
        var other = new Window { Left = -10000, Top = -10000, Width = 480, Height = 300, ShowActivated = false, ShowInTaskbar = false };
        host.Content = null;
        other.Content = Workspace;
        other.Show();
        await Task.Delay(400);
        other.Content = null;
        host.Content = Workspace;
        other.Close();
        Check(first.RefreshDue == due && first.Core.Source == root + "/b", "Live pane reparented between windows");
        var neighbor = Workspace.Panes.ElementAt(1);
        neighbor.Navigate(root + "/editor");
        await LoadedAt(neighbor.ActiveTab, root + "/editor");
        await neighbor.CheckNeighbor(server, first, "/a", fullInterval: true);
        neighbor.CloseInner();
        await LoadedAt(first, root + "/a");
        Check(Environment.TickCount64 >= due, "Actual 15-second primary timer");

        ConfigureInDialog(15, RefreshMode.Current);
        due = first.RefreshDue;
        Open(root + "/b");
        await LoadedAt(first, root + "/b");
        Check(first.RefreshDue == due && first.State.PrimaryUrl == root + "/a", "Manual A to B keeps deadline");
        await ExpectGet(server, first, "/b");
        await first.Core.ExecuteScriptAsync("history.pushState({},'', '/spa?item=1');history.replaceState({},'', '/spa?item=2#part')");
        await LoadedAt(first, root + "/spa?item=2#part");
        await ExpectGet(server, first, "/spa?item=2");
        await LoadedAt(first, root + "/spa?item=2#part");
        Check(first.State.PrimaryUrl == root + "/a", "SPA query and fragment");

        ConfigureInDialog(15, RefreshMode.Primary, root + "/redirect");
        await ExpectGet(server, first, "/redirect");
        await LoadedAt(first, root + "/landing?redirect=1");
        await ExpectGet(server, first, "/redirect");
        ConfigureInDialog(15, RefreshMode.Current);
        await ExpectGet(server, first, "/landing?redirect=1");
        Check(first.State.PrimaryUrl == root + "/redirect", "Redirect preserved in primary only");
        ConfigureInDialog(15, RefreshMode.Current, useCurrent: true);
        Check(first.State.PrimaryUrl == root + "/landing?redirect=1", "Promote current URL");

        await first.Core.ExecuteScriptAsync("document.forms[0].submit()");
        await LoadedAt(first, root + "/submitted");
        await ExpectGet(server, first, "/submitted");
        Check(server.Count("POST /submitted") == 1, "POST once, then GET");
        await first.Core.ExecuteScriptAsync("document.forms[0].submit()");
        await Until(() => server.Count("POST /submitted") == 2, "Second explicit submission");
        await LoadedAt(first, root + "/submitted");
        await first.Core.ExecuteScriptAsync("history.replaceState({},'', '/submitted#result')");
        await LoadedAt(first, root + "/submitted#result");
        await ExpectGet(server, first, "/submitted");
        await LoadedAt(first, root + "/submitted#result");
        Check(server.Count("POST /submitted") == 2, "No POST replay after same-document navigation");
        first.RefreshDue = Environment.TickCount64 + 750;
        PauseOrResume();
        int remaining = first.State.RefreshRemainingMs;
        await Task.Delay(1100);
        Check(!_refresh.IsEnabled && first.State.RefreshPaused && remaining is > 0 and <= 750 &&
            server.Count("GET /submitted") == 2, "Paused countdown frozen");
        PauseOrResume();
        await Until(() => server.Count("GET /submitted") == 3, "Resume remaining time", 2200);
        await LoadedAt(first, root + "/submitted#result");
        await first.Core.ExecuteScriptAsync("history.replaceState({},'', '/submitted')");
        await LoadedAt(first, root + "/submitted");

        NewInner(root + "/background");
        var second = ActiveTab;
        await LoadedAt(second, root + "/background");
        SetRefresh(second, 30, RefreshMode.Primary, root + "/next");
        due = second.RefreshDue;
        CycleInner(1);
        SetSleeping(true);
        Check(second.RefreshDue == due && first.State.RefreshSeconds == 15, "Independent deadlines");
        await CheckNeighbor(server, second, "/next", fullInterval: false);
        SetSleeping(false);
        await CheckPendingInput(server, second);
        Check(ActiveTab == first && Url == root + "/submitted", "Background refresh leaves selection intact");

        NewInner(root + "/close");
        var closing = ActiveTab;
        await LoadedAt(closing, root + "/close");
        SetRefresh(closing, 15, RefreshMode.Current, root + "/close");
        closing.RefreshDue = Environment.TickCount64 + 200;
        CloseInner();
        await Task.Delay(780);
        Check(closing.View == null && server.Count("GET /close") == 1, "Closed tab released, no pending request");
        SelectInner(0);
        first.RefreshDue = Environment.TickCount64 + 3500;
        PauseOrResume();
        Check(_session.Save(file), "Save live and paused tabs");
    }

    internal async Task RestartTest(Loopback server)
    {
        var first = ActiveTab;
        var second = _tabs[1];
        await LoadedAt(first, server.Origin + "/submitted");
        await LoadedAt(second, server.Origin + "/next");
        VerifyRuntime(first.Core!);
        Check(server.FirstSignedIn("GET /submitted") && server.FirstSignedIn("GET /next") &&
            await first.Core!.ExecuteScriptAsync("!!document.getElementById('signed-in')") == "true",
            "Persistent cookie accepted on first active and background GET after browser exit");
        Check(first.State is { RefreshSeconds: 15, RefreshMode: RefreshMode.Current, RefreshPaused: true,
            RefreshRemainingMs: > 0 and <= 3500 } && first.State.PrimaryUrl == server.Origin + "/landing?redirect=1" &&
            second.State is { RefreshSeconds: 30, RefreshMode: RefreshMode.Primary, RefreshRunning: true } &&
            second.State.PrimaryUrl == server.Origin + "/pending", "Restore in second process");
        await ExpectGet(server, second, "/pending");
        await LoadedAt(second, server.Origin + "/next");
        Check(server.Count("GET /next") == 2 && server.FirstSignedIn("GET /pending") &&
            second.State.PrimaryUrl == server.Origin + "/pending", "Restarted timer uses authenticated primary URL before redirect");
        Check(server.Count("POST /submitted") == 0 && server.Count("GET /submitted") == 1, "No POST on cold start");
        PauseOrResume();
        await Until(() => server.Count("GET /submitted") == 2, "Resume paused tab after restart", 5200);
        SetRefresh(first, 0, RefreshMode.Current, "");
        CloseInner(second);
        Check(!_refresh.IsEnabled && !RefreshStrip.IsVisible && first.State.PrimaryUrl == "", "Last timer stopped");
        SetRefresh(first, 15, RefreshMode.Current, first.State.Url);
        first.RefreshDue = Environment.TickCount64 + 100;
        Dispose();
        await Task.Delay(600);
        Check(!_refresh.IsEnabled && first.View == null && server.Count("GET /submitted") == 2, "Dispose cancels refresh");
    }
}
