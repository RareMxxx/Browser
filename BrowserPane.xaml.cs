using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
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
    private readonly DispatcherTimer _refresh = new();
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

    internal BrowserPane(WorkspaceState state, int index, BrowserSession session, BrowserLibrary library)
    {
        InitializeComponent();
        _state = state;
        _session = session;
        _library = library;
        _index = index;
        Options = state.Options[index];
        InitInner();
        _library.BookmarksChanged += UpdateButtons;
        SetPosition(index);
        _refresh.Tick += (_, _) =>
        {
            if (!_loading && !_sleepRequested && !Location.IsKeyboardFocused) ReloadPage();
        };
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
            else Search.Clear();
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

    private async void Navigate(string uri, bool takeFocus = false)
    {
        if (_disposed) return;
        Url = Location.Text = uri;
        Page.Visibility = Visibility.Visible;
        if (takeFocus) Viewport.Focus();
        Start.Visibility = Visibility.Collapsed;
        Error.Visibility = Visibility.Collapsed;
        HideBar(_hidden);
        var tab = ActiveTab;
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
                if (Options.Profile != 0) creation.ProfileName = $"L1-{Options.Profile}";
                view = tab.View = new WebView2
                {
                    CreationProperties = creation,
                    DefaultBackgroundColor = System.Drawing.Color.FromArgb(22, 27, 35),
                    AllowExternalDrop = false
                };
                Viewport.Children.Add(view);
                view.GotFocus += (_, _) => Activated?.Invoke();
                await view.EnsureCoreWebView2Async();
                if (tab.View != view) return;
                Configure(tab, view, view.CoreWebView2);
            }
            // While the controller is starting, only the latest submitted address matters.
            if (view.CoreWebView2 is not { } core) return;
            core.Navigate(tab.State.Url);
            if (tab == ActiveTab && Viewport.IsKeyboardFocused && IsVisible) view.Focus();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or
                                   IOException or UnauthorizedAccessException or DllNotFoundException or NotSupportedException)
        {
            if (tab.View == view && !_disposed)
                ShowError(tab, "Не удалось запустить WebView2. Проверьте установку среды и повторите попытку.", ex.Message);
        }
    }

    private void Configure(LiveTab tab, WebView2 view, CoreWebView2 core)
    {
        _library.Attach(core);
        tab.Blocker = new AdBlock(core, _session);
        core.IsMuted = Options.Muted;
        view.ZoomFactor = Options.Zoom;
        view.ZoomFactorChanged += (_, _) =>
        {
            if (view == _view && !_loading) SetZoom(view.ZoomFactor);
        };
        core.IsDocumentPlayingAudioChanged += (_, _) =>
        {
            if (view != tab.View) return;
            tab.Playing = core.IsDocumentPlayingAudio;
            UpdateButtons();
            if (_sleepRequested && !tab.Playing) SetSleeping(true);
        };
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.NavigationStarting += (_, e) =>
        {
            if (_session.SideButtons && e.NavigationKind == CoreWebView2NavigationKind.BackOrForward && MainWindow.SideClickRecent)
            {
                e.Cancel = true;
                return;
            }
            if (Address.WebUri(e.Uri) == null)
            {
                e.Cancel = true;
                return;
            }
            tab.Loading = true;
            if (tab == ActiveTab) AnalysisRevision++;
            if (tab == ActiveTab)
            {
                _refresh.Stop();
                UpdateNavigation();
            }
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (view != tab.View) return;
            tab.Loading = false;
            if (Math.Abs(view.ZoomFactor - Options.Zoom) > 0.001) view.ZoomFactor = Options.Zoom;
            if (e.IsSuccess && Address.WebUri(core.Source) is { } uri)
            {
                _library.Visit(uri.AbsoluteUri, core.DocumentTitle);
                RestorePosition(tab);
            }
            if (tab == ActiveTab)
            {
                UpdateNavigation();
                PageReady?.Invoke();
                ScheduleReload();
            }
            if (_sleepRequested) SetSleeping(true);
        };
        core.SourceChanged += (_, _) =>
        {
            if (view != tab.View) return;
            if (Address.WebUri(core.Source) is not { } uri) return;
            SetTabUrl(tab, uri.AbsoluteUri);
            if (tab != ActiveTab) return;
            AnalysisRevision++;
            if (!Location.IsKeyboardFocused) Location.Text = Url;
            UpdateButtons();
        };
        core.DocumentTitleChanged += (_, _) =>
        {
            if (view != tab.View) return;
            string title = core.DocumentTitle;
            tab.State.Title = title[..Math.Min(180, title.Length)];
            tab.UpdateCaption();
            Changed?.Invoke();
        };
        core.ContextMenuRequested += (_, e) =>
        {
            if (view != _view) return;
            try { AddLinkChoices(core, tab, e); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
            {
                // Fall back to the normal WebView menu if custom items are unavailable.
            }
        };
        core.HistoryChanged += (_, _) =>
        {
            if (view != _view) return;
            Back.IsEnabled = core.CanGoBack;
            Forward.IsEnabled = core.CanGoForward;
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.IsUserInitiated && Address.WebUri(e.Uri) is { } uri)
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed && view == tab.View) NewInner(uri.AbsoluteUri);
                });
        };
        core.ProcessFailed += (_, e) =>
        {
            var failure = e.ProcessFailedKind;
            if (failure is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited)
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed && tab.View == view)
                        ShowError(tab, "Страница остановлена. Нажмите Enter, чтобы открыть снова.", failure.ToString());
                });
        };
        if (tab == ActiveTab) PageReady?.Invoke();
    }

    private void SetTabUrl(LiveTab tab, string url)
    {
        if (tab == ActiveTab) _state.Urls[_index] = url;
        if (tab.State.Url == url) return;
        tab.State.Url = url;
        tab.State.Title = "";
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
        Options.Pin = "";
        foreach (var tab in _tabs) tab.State.StartupTab = false;
        Options.RefreshSeconds = 0;
        Url = "";
        ActiveTab.Draft = "";
        ActiveTab.ErrorText = null;
        DisplayCurrent(true);
        Changed?.Invoke();
    }

    private void ReleaseView(LiveTab tab)
    {
        if (tab == ActiveTab) AnalysisRevision++;
        if (tab == ActiveTab) _refresh.Stop();
        tab.Loading = tab.Playing = false;
        tab.Blocker?.Dispose();
        tab.Blocker = null;
        tab.LinkMenu = null;
        if (tab.View is not { } previous) return;
        tab.View = null;
        Viewport.Children.Remove(previous);
        previous.Dispose();
    }

    public void Dispose()
    {
        _disposed = true;
        _position.Stop();
        _library.BookmarksChanged -= UpdateButtons;
        foreach (var tab in _tabs) ReleaseView(tab);
    }
}
