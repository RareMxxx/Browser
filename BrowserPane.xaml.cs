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
    private PaneOptions Options => _state.Options[_index];
    private WebView2? _view;
    private AdBlock? _blocker;
    private readonly DispatcherTimer _refresh = new();
    private bool _sleepRequested;
    private bool _expanded;
    private bool _loading;
    private bool _playing;
    private bool _hidden;
    private bool _disposed;
    internal CoreWebView2? Core => _view?.CoreWebView2;
    private string Url
    {
        get => _state.Urls[_index];
        set
        {
            if (Url == value) return;
            _state.Urls[_index] = value;
            Changed?.Invoke();
        }
    }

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

    internal void RefreshAdBlock() => _blocker?.Refresh();

    internal void HideBar(bool hide)
    {
        _hidden = hide;
        Bar.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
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
            if (_hidden && !Bar.IsKeyboardFocusWithin) Bar.Visibility = Visibility.Collapsed;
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
        var view = _view;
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
                view = _view = new WebView2
                {
                    CreationProperties = creation,
                    DefaultBackgroundColor = System.Drawing.Color.FromArgb(22, 27, 35),
                    AllowExternalDrop = false
                };
                Viewport.Children.Add(view);
                view.GotFocus += (_, _) => Activated?.Invoke();
                await view.EnsureCoreWebView2Async();
                if (_view != view) return;
                Configure(view, view.CoreWebView2);
            }
            // While the controller is starting, only the latest submitted address matters.
            if (view.CoreWebView2 is not { } core) return;
            core.Navigate(Url);
            if (Viewport.IsKeyboardFocused && IsVisible) view.Focus();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or
                                   IOException or UnauthorizedAccessException or DllNotFoundException or NotSupportedException)
        {
            if (_view == view && !_disposed)
                ShowError("Не удалось запустить WebView2. Проверьте установку среды и повторите попытку.", ex.Message);
        }
    }

    private void Configure(WebView2 view, CoreWebView2 core)
    {
        _library.Attach(core);
        _blocker = new AdBlock(core, _session);
        core.IsMuted = Options.Muted;
        view.ZoomFactor = Options.Zoom;
        view.ZoomFactorChanged += (_, _) =>
        {
            if (view == _view && !_loading) SetZoom(view.ZoomFactor);
        };
        core.IsDocumentPlayingAudioChanged += (_, _) =>
        {
            if (view != _view) return;
            _playing = core.IsDocumentPlayingAudio;
            UpdateButtons();
            if (_sleepRequested && !_playing) SetSleeping(true);
        };
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        core.NavigationStarting += (_, e) =>
        {
            if (Address.WebUri(e.Uri) == null)
            {
                e.Cancel = true;
                return;
            }
            _loading = true;
            _refresh.Stop();
            Reload.Content = "\uE711";
            Reload.ToolTip = "Остановить";
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (view != _view) return;
            _loading = false;
            if (Math.Abs(view.ZoomFactor - Options.Zoom) > 0.001) view.ZoomFactor = Options.Zoom;
            Reload.Content = "\uE72C";
            Reload.ToolTip = "Обновить (F5)";
            if (e.IsSuccess && Address.WebUri(core.Source) is { } uri)
                _library.Visit(uri.AbsoluteUri, core.DocumentTitle);
            if (_sleepRequested) SetSleeping(true);
            else ScheduleReload();
        };
        core.SourceChanged += (_, _) =>
        {
            if (view != _view) return;
            if (Address.WebUri(core.Source) is not { } uri) return;
            Url = uri.AbsoluteUri;
            if (!Location.IsKeyboardFocused) Location.Text = Url;
            UpdateButtons();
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
            int profile = Options.Profile;
            if (e.IsUserInitiated && Address.WebUri(e.Uri) is { } uri)
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed && view == _view) OpenTab?.Invoke(uri.AbsoluteUri, profile);
                });
        };
        core.ProcessFailed += (_, e) =>
        {
            var failure = e.ProcessFailedKind;
            if (failure is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited)
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed && _view == view)
                        ShowError("Страница остановлена. Нажмите Enter, чтобы открыть снова.", failure.ToString());
                });
        };
    }

    private void ShowError(string message, string details)
    {
        ShowStart();
        Search.Text = Url;
        Error.Text = message;
        Error.ToolTip = details;
        Error.Visibility = Visibility.Visible;
        if (IsVisible) Search.Focus();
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
        ShowStart();
        Options.Pin = "";
        Options.RefreshSeconds = 0;
        Url = "";
        Error.Visibility = Visibility.Collapsed;
        Search.Clear();
        Search.Focus();
        UpdateButtons();
        Changed?.Invoke();
    }

    private void ShowStart()
    {
        ReleaseView();
        Back.IsEnabled = Forward.IsEnabled = false;
        Page.Visibility = Visibility.Collapsed;
        Start.Visibility = Visibility.Visible;
    }

    private void ReleaseView()
    {
        _refresh.Stop();
        _loading = _playing = false;
        _blocker?.Dispose();
        _blocker = null;
        var previous = _view;
        _view = null;
        Viewport.Children.Clear();
        previous?.Dispose();
        Reload.Content = "\uE72C";
        Reload.ToolTip = "Обновить (F5)";
    }

    public void Dispose()
    {
        _disposed = true;
        _library.BookmarksChanged -= UpdateButtons;
        ReleaseView();
    }
}
