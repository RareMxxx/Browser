using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace L1Browser;

public partial class BrowserPane : UserControl, IDisposable
{
    private static readonly BitmapImage Scenes = new(new Uri("pack://application:,,,/Assets/Scenes.png"));
    private static readonly string[] Colors = ["#92E7CE", "#A2C7FF", "#FFC290", "#D7B5FF"];
    private readonly WorkspaceState _state;
    private readonly BrowserSession _session;
    private readonly BrowserLibrary _library;
    private int _index;
    private PaneOptions Options { get; }
    private WebView2? _view => ActiveTab.View;
    private bool _sleepRequested;
    private bool _expanded;
    private bool _loading => ActiveTab.Loading;
    private bool _playing => _tabs.Any(tab => tab.Playing);
    private bool _hidden;
    private bool _disposed;
    internal CoreWebView2? Core => _view?.CoreWebView2;
    private string Url { get => ActiveTab.State.Url; set => SetTabUrl(ActiveTab, value); }

    internal event Action? Changed;
    internal event Action<string, int>? OpenTab;
    internal event Action? Activated;
    internal event Action? DragRequested;
    internal event Action? FocusRequested;

    internal BrowserPane(Workspace workspace, WorkspaceState state, int index, BrowserSession session, BrowserLibrary library,
        TabWindowState? window = null)
    {
        InitializeComponent();
        _state = state;
        _session = session;
        _library = library;
        _index = index;
        Workspace = workspace;
        TabWindow = window;
        Detached = IsTabWindow;
        Options = window?.Options ?? state.Options[index];
        InitInner();
        InitSuggestions();
        _library.BookmarksChanged += UpdateButtons;
        SetPosition(index);
        _refresh.Tick += RefreshTick;
        SizeChanged += (_, _) => UpdateButtons();
        IsVisibleChanged += (_, _) => { if (IsVisible) UpdateButtons(); };
        GotKeyboardFocus += (_, _) => Activated?.Invoke();
        PreviewMouseDown += (_, _) => Activated?.Invoke();
        Loaded += Restore;
    }

    private void Restore(object sender, RoutedEventArgs e)
    {
        Loaded -= Restore;
        if (Url.Length > 0 && _view == null) Navigate(Url);
        else if (Empty && _state.SinglePage && !Detached && IsVisible && Keyboard.FocusedElement is not TextBox)
            EditAddress();
        SyncRefresh();
    }

    internal void Open(string url)
    {
        if (Address.WebUri(url) is { } uri) Navigate(uri.AbsoluteUri, takeFocus: true);
    }

    internal void RefreshAdBlock()
    {
        foreach (var tab in _tabs) tab.Blocker?.Refresh();
    }

    internal void HideBar(bool hide)
    {
        _hidden = hide;
        UpdateStripVisibility();
        Bar.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        CompactAddresses.ToolTip = (hide ? "Показать" : "Скрыть") + $" адресные строки ({KeyHint("bars")})";
    }

    private void CompactAddresses_Click(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main) main.ToggleAddresses();
    }

    internal void ApplyDetachedAddresses()
    {
        CompactAddresses.Visibility = Visibility.Collapsed;
        HideBar(Options.HideDetachedAddresses ?? _session.HideAddresses);
    }

    internal void ToggleDetachedAddresses()
    {
        Options.HideDetachedAddresses = !_hidden;
        ApplyDetachedAddresses();
        Changed?.Invoke();
    }

    internal void EditAddress()
    {
        if (_view == null)
        {
            Search.Focus();
            Search.SelectAll();
            return;
        }
        Bar.Visibility = Visibility.Visible;
        Location.Focus();
        Location.SelectAll();
    }

    private void Location_Focus(object sender, KeyboardFocusChangedEventArgs e)
    {
        Location.SelectAll();
        Favorite.Content = "\uE72A";
        Favorite.Foreground = Brushes.LightGray;
        Favorite.ToolTip = "Перейти";
    }

    private void Location_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Location.IsKeyboardFocused) return;
        EditAddress();
        e.Handled = true;
    }

    private void Bar_Blur(object sender, KeyboardFocusChangedEventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (Location.IsKeyboardFocused) return;
            Location.Text = Url;
            Location.ScrollToHome();
            UpdateButtons();
            if (_hidden && !Bar.IsKeyboardFocusWithin) HideBar(true);
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void Input_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Submit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_view != null) _view.Focus();
            else SetFields(Url, "");
            e.Handled = true;
        }
    }

    private void Go_Click(object sender, RoutedEventArgs e) => Submit();

    private void Submit()
    {
        var box = _view == null ? Search : Location;
        if (Address.Resolve(box.Text) is string uri)
            Navigate(uri, takeFocus: true);
        else
            EditAddress();
    }

    private void Navigate(string uri, bool takeFocus = false)
    {
        if (_disposed) return;
        ActiveTab.Placeholder = false;
        Url = uri;
        SetFields(uri);
        Page.Visibility = Visibility.Visible;
        if (takeFocus) Viewport.Focus();
        Start.Visibility = Visibility.Collapsed;
        Error.Visibility = Visibility.Collapsed;
        HideBar(_hidden);
        NavigateTab(ActiveTab);
    }

    private async void NavigateTab(LiveTab tab)
    {
        tab.ErrorText = null;
        var view = tab.View;
        try
        {
            if (view == null)
            {
                var creation = new CoreWebView2CreationProperties
                {
                    UserDataFolder = Path.Combine(App.DataFolder, "WebView2"),
                    AreBrowserExtensionsEnabled = true
                };
                if (tab.Profile != 0) creation.ProfileName = $"L1-{tab.Profile}";
                view = tab.View = new WebView2
                {
                    CreationProperties = creation,
                    Visibility = tab == ActiveTab ? Visibility.Visible : Visibility.Collapsed,
                    DefaultBackgroundColor = System.Drawing.Color.FromArgb(22, 27, 35),
                    AllowExternalDrop = false
                };
                Viewport.Children.Add(view);
                view.GotFocus += (_, _) => { if (view == tab.View) tab.Owner.Activated?.Invoke(); };
                await view.EnsureCoreWebView2Async();
                if (tab.View != view) return;
                Configure(tab, view, view.CoreWebView2);
            }
            // While the controller is starting, only the latest submitted address matters.
            if (view.CoreWebView2 is not { } core) return;
            core.Navigate(tab.State.Url);
            if (tab == tab.Owner.ActiveTab && tab.Owner.Viewport.IsKeyboardFocused && tab.Owner.IsVisible) view.Focus();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or
                                   IOException or UnauthorizedAccessException or DllNotFoundException or NotSupportedException or OperationCanceledException)
        {
            if (tab.View == view && !tab.Owner._disposed)
                tab.Owner.ShowError(tab, "Не удалось запустить WebView2. Проверьте установку среды и повторите попытку.", ex.Message);
        }
    }

    // Only the tab and the originating controller belong in these closures.
    // Transfers can also finish while EnsureCoreWebView2Async is awaiting.
    private static void Configure(LiveTab tab, WebView2 view, CoreWebView2 core)
    {
        tab.Owner._library.Attach(core);
        tab.Blocker = new AdBlock(core, tab.Owner._session);
        tab.Owner.ApplyViewOptions(tab);
        view.ZoomFactorChanged += (_, _) =>
        {
            var pane = tab.Owner;
            if (view == pane._view && !pane._loading) pane.SetZoom(view.ZoomFactor);
        };
        core.IsDocumentPlayingAudioChanged += (_, _) =>
        {
            if (view != tab.View) return;
            var pane = tab.Owner;
            tab.Playing = core.IsDocumentPlayingAudio;
            pane.UpdateButtons();
            if (pane._sleepRequested && !tab.Playing) pane.SetSleeping(true);
        };
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.NavigationStarting += (_, e) =>
        {
            var pane = tab.Owner;
            if (view != tab.View || Address.WebUri(e.Uri) == null ||
                (pane._session.SideButtons && e.NavigationKind == CoreWebView2NavigationKind.BackOrForward && MainWindow.SideClickRecent))
            {
                e.Cancel = true;
                return;
            }
            tab.NavigationId = e.NavigationId;
            tab.Loading = true;
            if (tab.RefreshAnchor is { } anchor)
            {
                if (anchor.GetLeftPart(UriPartial.Query) != Address.WebUri(e.Uri)?.AbsoluteUri ||
                    tab.RefreshNavigation.HasValue) tab.RefreshAnchor = null;
                else tab.RefreshNavigation = e.NavigationId;
            }
            if (tab == pane.ActiveTab)
            {
                pane.AnalysisRevision++;
                pane.UpdateNavigation();
            }
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (view != tab.View || e.NavigationId != tab.NavigationId) return;
            var pane = tab.Owner;
            tab.Loading = false;
            RestoreRefreshAnchor(tab, e.NavigationId, e.IsSuccess);
            if (Math.Abs(view.ZoomFactor - pane.Options.Zoom) > 0.001) view.ZoomFactor = pane.Options.Zoom;
            if (e.IsSuccess && Address.WebUri(core.Source) is { } uri)
            {
                UpdatePageTitle(tab, core.DocumentTitle);
                pane._library.Visit(uri.AbsoluteUri, core.DocumentTitle);
                RestorePosition(tab);
            }
            if (tab == pane.ActiveTab)
            {
                pane.UpdateNavigation();
                pane.PageReady?.Invoke();
            }
            if (tab.State.RefreshRunning && (tab.RefreshDue == 0 || !pane._refresh.IsEnabled))
            {
                if (tab.RefreshDue == 0) tab.RefreshDue = Environment.TickCount64 + tab.State.RefreshSeconds * 1000;
                pane.SyncRefresh();
            }
            if (pane._sleepRequested) pane.SetSleeping(true);
        };
        _ = new WebSpelling(view, () => tab.View == view && tab.Owner._view == view && !tab.Loading &&
            (tab.Owner.Detached || tab.Owner.Workspace.Active == tab.Owner));
        core.SourceChanged += (_, e) =>
        {
            if (view != tab.View || Address.WebUri(core.Source) is not { } uri) return;
            var pane = tab.Owner;
            pane.SetTabUrl(tab, uri.AbsoluteUri, e.IsNewDocument);
            // Same-document navigation may not raise DocumentTitleChanged.
            if (!e.IsNewDocument) UpdatePageTitle(tab, core.DocumentTitle);
            if (tab != pane.ActiveTab) return;
            pane.AnalysisRevision++;
            if (!pane.Location.IsKeyboardFocused) pane.Location.Text = pane.Url;
            pane.UpdateButtons();
        };
        core.DocumentTitleChanged += (_, _) =>
        {
            if (view != tab.View) return;
            UpdatePageTitle(tab, core.DocumentTitle);
        };
        core.ContextMenuRequested += (_, e) =>
        {
            if (view != tab.Owner._view) return;
            try { tab.Owner.AddLinkChoices(core, tab, e); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
            {
                // Fall back to the normal WebView menu if custom items are unavailable.
            }
        };
        core.HistoryChanged += (_, _) =>
        {
            if (view != tab.Owner._view) return;
            tab.Owner.UpdateNavigation();
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (view == tab.View && e.IsUserInitiated && Address.WebUri(e.Uri) is { } uri)
                view.Dispatcher.InvokeAsync(() =>
                {
                    if (!tab.Owner._disposed && view == tab.View) tab.Owner.AddInner(uri.AbsoluteUri, tab.Profile);
                });
        };
        core.ProcessFailed += (_, e) =>
        {
            var failure = e.ProcessFailedKind;
            if (failure is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited)
                view.Dispatcher.InvokeAsync(() =>
                {
                    if (!tab.Owner._disposed && tab.View == view)
                        tab.Owner.ShowError(tab, "Страница остановлена. Нажмите Enter, чтобы открыть снова.", failure.ToString());
                });
        };
        if (tab == tab.Owner.ActiveTab) tab.Owner.PageReady?.Invoke();
    }

    private static void UpdatePageTitle(LiveTab tab, string title)
    {
        string value = title[..Math.Min(180, title.Length)];
        if (value == tab.State.Title) return;
        tab.State.Title = value;
        tab.UpdateCaption();
        tab.Owner.Changed?.Invoke();
    }

    private void ApplyViewOptions(LiveTab tab)
    {
        if (tab.Core is not { } core) return;
        core.IsMuted = Options.Muted;
        if (Math.Abs(tab.View!.ZoomFactor - Options.Zoom) > .001) tab.View.ZoomFactor = Options.Zoom;
    }

    private void SetTabUrl(LiveTab tab, string url, bool newDocument = true)
    {
        if (tab == ActiveTab) StoreUrl(url);
        if (tab.State.Url == url) return;
        tab.State.Url = url;
        if (newDocument) tab.State.Title = "";
        tab.State.ScrollX = tab.State.ScrollY = 0;
        tab.RestorePosition = false;
        tab.UpdateCaption();
        Changed?.Invoke();
    }

    private void ShowError(LiveTab tab, string message, string details)
    {
        ReleaseView(tab);
        tab.Draft = tab.State.Url;
        tab.ErrorText = message;
        tab.ErrorDetail = details;
        if (tab == ActiveTab) DisplayCurrent(IsVisible);
        else SyncRefresh();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => _view?.GoBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => _view?.GoForward();
    private void Reload_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) Core?.Stop();
        else ReloadPage();
    }

    internal void ReloadPage() => Core?.Reload();

    private void ClearPage()
    {
        ReleaseView(ActiveTab);
        ClearPin();
        ActiveTab.State.DisableRefresh();
        ActiveTab.RefreshDue = 0;
        Url = "";
        ActiveTab.Draft = "";
        ActiveTab.ErrorText = null;
        DisplayCurrent(true);
        Changed?.Invoke();
    }

    private void ReleaseView(LiveTab tab)
    {
        if (tab == ActiveTab) AnalysisRevision++;
        tab.Loading = tab.Playing = false;
        tab.RefreshAnchor = null;
        tab.Blocker?.Dispose();
        tab.Blocker = null;
        tab.LinkMenu = null;
        if (tab.View is not { } previous) return;
        tab.View = null;
        Viewport.Children.Remove(previous);
        // Let WPF detach the native child window before releasing its WebView2 controller.
        if (Dispatcher.HasShutdownStarted || Application.Current?.MainWindow?.IsVisible != true)
            previous.Dispose();
        else
            _ = Dispatcher.InvokeAsync(previous.Dispose, System.Windows.Threading.DispatcherPriority.Background);
    }

    public void Dispose()
    {
        if (_disposed) return;
        CancelTabDrag();
        CloseSuggestions();
        _disposed = true;
        _refresh.Stop();
        _refresh.Tick -= RefreshTick;
        Loaded -= Restore;
        _position.Stop();
        _library.BookmarksChanged -= UpdateButtons;
        foreach (var tab in _tabs) ReleaseView(tab);
    }
}
