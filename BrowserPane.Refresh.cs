using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace L1Browser;

public partial class BrowserPane
{
    // One clock per pane. The monotonic deadline travels with the live tab.
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private void SyncRefresh()
    {
        if (_disposed || _tabs.Count == 0) { _refresh.Stop(); return; }
        long now = Environment.TickCount64;
        bool running = false;
        foreach (var tab in _tabs)
        {
            if (!tab.State.RefreshRunning || tab.ErrorText != null) continue;
            // Restore only background tabs which explicitly requested refresh.
            if (tab != ActiveTab && tab.View == null && IsLoaded) NavigateTab(tab);
            running |= tab.View != null && tab.RefreshDue != 0;
        }
        _refresh.IsEnabled = running;
        UpdateRefreshStatus(now);
    }

    private void RefreshTick(object? sender, EventArgs e)
    {
        if (_disposed || _tabs.Count == 0) { _refresh.Stop(); return; }
        long now = Environment.TickCount64;
        foreach (var tab in _tabs)
        {
            if (!tab.State.RefreshRunning || tab.RefreshDue == 0 || tab.RefreshDue > now || tab.Loading || tab.View == null) continue;
            try
            {
                if (tab.Core is not { } core) continue;
                // Read the committed address, including redirects and History API changes.
                var target = Address.WebUri(tab.State.RefreshMode == RefreshMode.Primary
                    ? tab.State.PrimaryUrl : core.Source);
                if (target == null) continue;
                tab.RefreshDue = now + tab.State.RefreshSeconds * 1000;
                if (core.IsSuspended) core.Resume();
                // Never Reload here: the current history entry might have been a POST.
                // Chromium treats a fragment on the same document as a scroll, even
                // for an explicit GET. Fetch the document, then restore its anchor.
                string document = target.GetLeftPart(UriPartial.Query);
                tab.RefreshAnchor = target.Fragment.Length > 0 &&
                    Address.WebUri(core.Source)?.GetLeftPart(UriPartial.Query) == document ? target : null;
                tab.RefreshNavigation = null;
                core.Navigate(tab.RefreshAnchor == null ? target.AbsoluteUri : document);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                // A failed renderer may be between ProcessFailed and ReleaseView.
                tab.RefreshAnchor = null;
                tab.RefreshDue = now + tab.State.RefreshSeconds * 1000;
            }
        }
        UpdateRefreshStatus(now);
    }

    private static void RestoreRefreshAnchor(LiveTab tab, ulong navigation, bool success)
    {
        if (tab.RefreshAnchor is not { } target || tab.RefreshNavigation != navigation) return;
        tab.RefreshAnchor = null;
        if (!success || tab.Core is not { } core) return;
        try
        {
            if (Address.WebUri(core.Source)?.AbsoluteUri == target.GetLeftPart(UriPartial.Query))
                core.Navigate(target.AbsoluteUri);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { }
    }

    private void UpdateRefreshStatus(long now)
    {
        var tab = ActiveTab;
        var state = tab.State;
        if (state.RefreshSeconds == 0)
        {
            RefreshStrip.Visibility = Visibility.Collapsed;
            return;
        }
        RefreshStrip.Visibility = Visibility.Visible;
        long ms = state.RefreshPaused ? state.RefreshRemainingMs : Math.Max(0, tab.RefreshDue - now);
        long seconds = (ms + 999) / 1000;
        string mode = state.RefreshMode == RefreshMode.Primary ? "Первичный" : "Текущий";
        string text = tab.ErrorText != null ? "Ошибка" : state.RefreshPaused ? "Пауза" :
            tab.RefreshDue == 0 || (tab.Loading && ms == 0) ? "Загрузка" : "↻";
        string status = $"{text} · {mode} · {seconds / 60}:{seconds % 60:00}";
        if (Equals(RefreshStatus.Content, status) && Equals(RefreshPause.Content, state.RefreshPaused ? "\uE768" : "\uE769")) return;
        RefreshStatus.Content = status;
        RefreshStatus.Foreground = state.RefreshPaused || tab.ErrorText != null ? Brushes.Wheat : (Brush)FindResource("Mint");
        RefreshPause.Content = state.RefreshPaused ? "\uE768" : "\uE769";
        RefreshPause.ToolTip = state.RefreshPaused ? "Возобновить автообновление" : "Приостановить автообновление";
    }

    private void ToggleRefreshPause(object sender, RoutedEventArgs e)
    {
        var tab = ActiveTab;
        var state = tab.State;
        if (_disposed || state.RefreshSeconds == 0) return;
        long now = Environment.TickCount64;
        if (state.RefreshPaused)
        {
            tab.RefreshDue = now + state.RefreshRemainingMs;
            state.RefreshRemainingMs = 0;
            state.RefreshPaused = false;
        }
        else
        {
            state.RefreshRemainingMs = tab.RefreshDue == 0 ? state.RefreshSeconds * 1000 :
                (int)Math.Clamp(tab.RefreshDue - now, 1, state.RefreshSeconds * 1000);
            state.RefreshPaused = true;
            tab.RefreshDue = 0;
        }
        RefreshChanged(tab);
    }

    private void EditRefresh_Click(object sender, RoutedEventArgs e) => EditRefresh();

    private void EditRefresh()
    {
        var tab = ActiveTab;
        if (_disposed || tab.State.Url.Length == 0) return;
        var dialog = new RefreshWindow(tab.State) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true || _disposed || !_tabs.Contains(tab)) return;
        SetRefresh(tab, dialog.Seconds, dialog.Mode, dialog.PrimaryUrl);
    }

    private void SetRefresh(LiveTab tab, int seconds, RefreshMode mode, string primary)
    {
        var state = tab.State;
        if (seconds == 0)
        {
            state.DisableRefresh();
            tab.RefreshDue = 0;
        }
        else
        {
            if (seconds != state.RefreshSeconds)
            {
                tab.RefreshDue = state.RefreshPaused ? 0 : Environment.TickCount64 + seconds * 1000;
                state.RefreshRemainingMs = state.RefreshPaused ? seconds * 1000 : 0;
            }
            state.RefreshSeconds = seconds;
            state.RefreshMode = mode;
            state.PrimaryUrl = primary;
        }
        RefreshChanged(tab);
    }

    private void RefreshChanged(LiveTab tab)
    {
        tab.UpdateCaption();
        SyncRefresh();
        Changed?.Invoke();
    }
}
