using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace L1Browser;

public partial class BrowserPane
{
    // Keep every live WebView attached to the viewport so changing tabs preserves
    // DOM state, form input, media playback and independent navigation histories.
    private sealed class LiveTab(InnerTab state, BrowserPane owner)
    {
        internal BrowserPane Owner = owner;
        internal bool Placeholder;
        internal int Profile => State.Profile ?? Owner.Options.Profile;
        internal InnerTab State { get; } = state;
        internal WebView2? View;
        internal AdBlock? Blocker;
        internal CoreWebView2ContextMenuItem? LinkMenu;
        internal (int Source, int Count) MenuLayout;
        internal string Link = "";
        internal bool Loading;
        internal ulong NavigationId;
        internal bool Playing;
        internal bool Reading;
        internal bool RestorePosition = state.ScrollX != 0 || state.ScrollY != 0;
        internal string Draft = "";
        internal string? ErrorText;
        internal string? ErrorDetail;
        internal TextBlock? Label;
        internal long InactiveSince;
        internal long RefreshDue;
        internal Uri? RefreshAnchor;
        internal ulong? RefreshNavigation;
        internal CoreWebView2? Core => View?.CoreWebView2;
        internal string Caption => State.Caption;
        internal void UpdateCaption()
        {
            if (Label != null) Label.Text = (State.RefreshPaused ? "Ⅱ " : State.RefreshRunning ? "↻ " : "") + Caption;
            if (!Owner.IsTabWindow && Owner._index == 0 && this == Owner.ActiveTab)
                Owner._state.RefreshHeader();
        }
    }

    private readonly List<LiveTab> _tabs = [];
    private LiveTab ActiveTab => _tabs[Options.SelectedInner];
    private readonly DispatcherTimer _position = new() { Interval = TimeSpan.FromMilliseconds(850) };
    internal bool IsTabWindow => TabWindow != null;
    internal TabWindowState? TabWindow { get; }
    internal Workspace Workspace { get; }
    private int ActiveProfile => ActiveTab.Profile;
    private void StoreUrl(string url)
    {
        if (!IsTabWindow) _state.Urls[_index] = url;
    }

    internal bool Detached { get; set; }
    internal bool Empty => Url.Length == 0;
    internal IEnumerable<CoreWebView2> AllCores => _tabs.Select(t => t.Core).OfType<CoreWebView2>();
    internal event Action<int, string>? SendToPane;
    internal event Action? DetachRequested;
    internal event Action? PageReady;

    private void InitInner()
    {
        if (Options.InnerTabs.Count == 0)
            Options.InnerTabs.Add(new InnerTab { Url = IsTabWindow ? "" : _state.Urls[_index] });
        Options.SelectedInner = Math.Clamp(Options.SelectedInner, 0, Options.InnerTabs.Count - 1);
        foreach (var item in Options.InnerTabs) _tabs.Add(new LiveTab(item, this));
        ActiveTab.Placeholder = _tabs.Count == 1 && Empty && !IsPinned;
        StoreUrl(ActiveTab.State.Url);
        _position.Tick += (_, _) =>
        {
            ReadPosition(ActiveTab);
            if (!_session.SleepInactive) return;
            foreach (var tab in _tabs)
            {
                if (tab == ActiveTab || tab.InactiveSince == 0 || tab.Playing ||
                    Environment.TickCount64 - tab.InactiveSince < 120000) continue;
                tab.InactiveSince = 0;
                SleepTab(tab, true);
            }
        };
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) CancelTabDrag();
            _position.IsEnabled = IsVisible && !_disposed;
        };
        UpdateStrip();
    }

    internal void NewInner(string? url = null)
    {
        if (_disposed) return;
        AddInner(url, ActiveProfile);
    }

    private void AddInner(string? url, int profile)
    {
        var state = new InnerTab { Url = Address.WebUri(url)?.AbsoluteUri ?? "",
            Profile = profile == Options.Profile ? null : profile };
        Options.InnerTabs.Add(state);
        _tabs.Add(new LiveTab(state, this));
        SelectInner(_tabs.Count - 1);
    }

    internal void CycleInner(int offset)
    {
        if (_tabs.Count > 1)
            SelectInner(((Options.SelectedInner + offset) % _tabs.Count + _tabs.Count) % _tabs.Count);
    }

    internal void CloseInner() => CloseInner(ActiveTab);

    private void CloseInner(LiveTab tab)
    {
        int index = _tabs.IndexOf(tab);
        if (index < 0 || _disposed) return;
        if (_tabs.Count == 1)
        {
            if (IsTabWindow) Window.GetWindow(this)?.Close();
            else
            {
                ReleaseView(tab);
                ClearPin();
                ResetToEmpty();
                DisplayCurrent(true);
                UpdateStrip();
                Changed?.Invoke();
            }
            return;
        }
        bool selected = tab == ActiveTab;
        ReleaseView(tab);
        _tabs.RemoveAt(index);
        Options.InnerTabs.RemoveAt(index);
        if ((tab.State.StartupTab || MatchesPin(tab)) && !_tabs.Any(MatchesPin)) ClearPin();
        if (index < Options.SelectedInner) Options.SelectedInner--;
        if (selected)
        {
            Options.SelectedInner = Math.Min(index, _tabs.Count - 1);
            DisplayCurrent(true);
        }
        else UpdateButtons();
        UpdateStrip();
        Changed?.Invoke();
    }

    private void SelectInner(int index)
    {
        if (_disposed || index < 0 || index >= _tabs.Count || index == Options.SelectedInner) return;
        HideCurrent();
        Options.SelectedInner = index;
        DisplayCurrent(true);
        UpdateStrip();
        Changed?.Invoke();
    }

    private void HideCurrent()
    {
        var previous = ActiveTab;
        ReadPosition(previous);
        previous.InactiveSince = Environment.TickCount64;
        if (previous.View != null) previous.View.Visibility = Visibility.Collapsed;
        else previous.Draft = Search.Text;
    }

    private void DisplayCurrent(bool focus)
    {
        AnalysisRevision++;
        var tab = ActiveTab;
        tab.InactiveSince = 0;
        SetFields(tab.State.Url, tab.Draft);
        StoreUrl(tab.State.Url);
        Error.Visibility = Visibility.Collapsed;
        if (tab.View == null)
        {
            Page.Visibility = Visibility.Collapsed;
            Start.Visibility = Visibility.Visible;
            if (tab.ErrorText != null)
            {
                Error.Text = tab.ErrorText;
                Error.ToolTip = tab.ErrorDetail;
                Error.Visibility = Visibility.Visible;
            }
            else if (Url.Length > 0) Navigate(Url, takeFocus: focus);
            if (focus && tab.View == null) EditAddress();
        }
        else
        {
            Start.Visibility = Visibility.Collapsed;
            Page.Visibility = Visibility.Visible;
            if (!_sleepRequested) SleepTab(tab, false);
            tab.View.Visibility = HostMinimized ? Visibility.Collapsed : Visibility.Visible;
            HideBar(_hidden);
            if (focus && IsVisible) tab.View.Focus();
        }
        UpdateNavigation();
        UpdateButtons();
        SyncRefresh();
        PageReady?.Invoke();
    }

    private void UpdateNavigation()
    {
        Back.IsEnabled = Core?.CanGoBack ?? false;
        Forward.IsEnabled = Core?.CanGoForward ?? false;
        Reload.Content = _loading ? "\uE711" : "\uE72C";
        Reload.ToolTip = _loading ? "Остановить" : "Обновить (F5)";
    }

    private void UpdateStrip()
    {
        UpdateStripVisibility();
        SyncRefresh();
        InnerHeaders.Children.Clear();
        foreach (var tab in _tabs)
        {
            bool selected = tab == ActiveTab;
            var title = tab.Label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 12, Margin = new(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Foreground = selected ? (Brush)FindResource("Mint") : Brushes.LightGray };
            tab.UpdateCaption();
            var close = new Button { Content = "\uE711", MinWidth = 22, Height = 21, FontSize = 9,
                Visibility = _tabs.Count == 1 ? Visibility.Collapsed : Visibility.Visible,
                ToolTip = $"Закрыть вкладку в панели ({KeyHint("closeInner")})" };
            close.Click += (_, _) => CloseInner(tab);
            var row = new DockPanel();
            DockPanel.SetDock(close, Dock.Right);
            row.Children.Add(close);
            row.Children.Add(title);
            var header = new Border
            {
                CornerRadius = new(5), Margin = new(1, 0, 2, 0), Width = 134, Cursor = Cursors.Hand,
                Background = selected ? new SolidColorBrush(Color.FromRgb(39, 54, 60)) : Brushes.Transparent,
                Child = row
            };
            header.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("Text") { Source = title });
            header.MouseLeftButtonDown += (_, e) => PressTab(tab, e);
            header.MouseDown += (_, e) => { if (e.ChangedButton == MouseButton.Middle) CloseInner(tab); };
            System.Windows.Automation.AutomationProperties.SetAutomationId(header, $"InnerTab{InnerHeaders.Children.Count + 1}");
            InnerHeaders.Children.Add(header);
            if (selected) Dispatcher.InvokeAsync(() =>
            {
                if (!_disposed && header.Parent == InnerHeaders && _pressedTab == null) header.BringIntoView();
            }, DispatcherPriority.Loaded);
        }
    }

    private void NewInner_Click(object sender, RoutedEventArgs e) => NewInner();
    private void ScrollInner(object sender, MouseWheelEventArgs e)
    {
        CycleInner(-Math.Sign(e.Delta));
        e.Handled = true;
    }

    private void AddLinkChoices(CoreWebView2 core, LiveTab tab, CoreWebView2ContextMenuRequestedEventArgs e)
    {
        if (!e.ContextMenuTarget.HasLinkUri || Address.WebUri(e.ContextMenuTarget.LinkUri) is not { } link) return;
        tab.Link = link.AbsoluteUri;
        if (tab.LinkMenu != null && tab.MenuLayout == (IsTabWindow ? -1 : _index, _state.Count))
        {
            e.MenuItems.Insert(0, tab.LinkMenu);
            return;
        }
        var env = core.Environment;
        var choices = env.CreateContextMenuItem("Открыть ссылку в панели", null, CoreWebView2ContextMenuItemKind.Submenu);
        void Add(string name, Action<string> open)
        {
            var item = env.CreateContextMenuItem(name, null, CoreWebView2ContextMenuItemKind.Command);
            item.CustomItemSelected += (_, _) =>
            {
                string url = tab.Link;
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed && tab == ActiveTab && core == tab.Core) open(url);
                });
            };
            choices.Children.Add(item);
        }
        Add("Новая вкладка в этой панели", NewInner);
        foreach (int i in Enumerable.Range(0, _state.Count))
            if (IsTabWindow || i != _index) Add($"Панель {i + 1}", url => SendToPane?.Invoke(i, url));
        Add("Новая рабочая вкладка", url => OpenTab?.Invoke(url, tab.Profile));
        tab.MenuLayout = (_index, _state.Count);
        tab.LinkMenu = choices;
        e.MenuItems.Insert(0, choices);
    }

    // Read only two coordinates, never page content. No site-to-host message bridge.
    private async void ReadPosition(LiveTab tab)
    {
        if (_disposed || !IsVisible || HostMinimized || tab.Reading || tab.Loading || tab.RestorePosition ||
            tab.Core is not { } core || tab.State.Url.Length == 0) return;
        string url = tab.State.Url;
        tab.Reading = true;
        try
        {
            string json = await core.ExecuteScriptAsync("[window.scrollX, window.scrollY]")
                .WaitAsync(TimeSpan.FromSeconds(3));
            if (tab.Owner._disposed || tab.Core != core || tab.Loading || tab.State.Url != url ||
                json.Length > 100 || JsonSerializer.Deserialize<double[]>(json) is not [double x, double y] ||
                !double.IsFinite(x) || !double.IsFinite(y)) return;
            if (tab.State.ScrollX == x && tab.State.ScrollY == y) return;
            tab.State.ScrollX = x;
            tab.State.ScrollY = y;
            tab.Owner.Changed?.Invoke();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or JsonException
            or TimeoutException or OperationCanceledException or NotSupportedException)
        {
            // A navigation or close can interrupt the read.
        }
        finally { tab.Reading = false; }
    }

    private static async void RestorePosition(LiveTab tab)
    {
        if (!tab.RestorePosition || tab.Core is not { } core) return;
        string url = tab.State.Url;
        try
        {
            var script = FormattableString.Invariant(
                $"window.scrollTo({{left:{tab.State.ScrollX},top:{tab.State.ScrollY},behavior:'instant'}})");
            if (Address.WebUri(core.Source)?.AbsoluteUri == url)
                await core.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException
            or OperationCanceledException or NotSupportedException) { }
        finally { if (tab.Core == core) tab.RestorePosition = false; }
    }
}
