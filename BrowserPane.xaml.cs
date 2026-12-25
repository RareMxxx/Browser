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
    private readonly int _index;
    private WebView2? _view;
    private bool _hidden;
    private bool _disposed;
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
    internal event Action<string>? OpenTab;
    internal event Action? Activated;

    internal BrowserPane(WorkspaceState state, int index)
    {
        InitializeComponent();
        _state = state;
        _index = index;
        Label.Text = $"Страница {index + 1}";
        Hint.Text = $"Alt + {index + 1}";
        System.Windows.Automation.AutomationProperties.SetName(Search, Label.Text + ", адрес или запрос");
        System.Windows.Automation.AutomationProperties.SetAutomationId(Search, $"Search{index + 1}");
        System.Windows.Automation.AutomationProperties.SetAutomationId(Location, $"Location{index + 1}");
        var accent = (Brush)new BrushConverter().ConvertFromString(Colors[index])!;
        SearchButton.Foreground = accent;
        for (int i = 0; i < 4; i++)
            Map.Children.Add(new Border { CornerRadius = new(1.5), Margin = new(1),
                Background = i == index ? accent : Brushes.White, Opacity = i == index ? 1 : .35 });
        int w = Scenes.PixelWidth / 2, h = Scenes.PixelHeight / 2;
        var tile = new CroppedBitmap(Scenes, new Int32Rect(index % 2 * w + 3, index / 2 * h + 3, w - 6, h - 6));
        Start.Background = new ImageBrush(tile) { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Center };
        GotKeyboardFocus += (_, _) => Activated?.Invoke();
        PreviewMouseDown += (_, _) => Activated?.Invoke();
        Loaded += Restore;
    }

    private void Restore(object sender, RoutedEventArgs e)
    {
        Loaded -= Restore;
        if (Url.Length > 0) Navigate(Url);
    }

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

    private void Location_Focus(object sender, KeyboardFocusChangedEventArgs e) => Location.SelectAll();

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
                view = _view = new WebView2
                {
                    CreationProperties = new CoreWebView2CreationProperties
                    {
                        UserDataFolder = Path.Combine(App.DataFolder, "WebView2")
                    },
                    DefaultBackgroundColor = System.Drawing.Color.FromArgb(22, 27, 35),
                    AllowExternalDrop = false
                };
                Viewport.Children.Add(view);
                view.GotFocus += (_, _) => Activated?.Invoke();
                await view.EnsureCoreWebView2Async();
                if (_view != view) return;
                Configure(view.CoreWebView2);
            }
            // While the controller is starting, only the latest submitted address matters.
            if (view.CoreWebView2 is not { } core) return;
            core.Navigate(Url);
            if (Viewport.IsKeyboardFocused && IsVisible) view.Focus();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or
                                   IOException or UnauthorizedAccessException or DllNotFoundException)
        {
            if (_view == view && !_disposed)
                ShowError("Не удалось запустить WebView2. Проверьте установку среды и повторите попытку.", ex.Message);
        }
    }

    private void Configure(CoreWebView2 core)
    {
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
            Reload.Content = "\uE711";
            Reload.ToolTip = "Остановить";
        };
        core.NavigationCompleted += (_, _) =>
        {
            Reload.Content = "\uE72C";
            Reload.ToolTip = "Обновить (F5)";
        };
        core.SourceChanged += (_, _) =>
        {
            if (Address.WebUri(core.Source) is not { } uri) return;
            Url = uri.AbsoluteUri;
            if (!Location.IsKeyboardFocused) Location.Text = Url;
        };
        core.HistoryChanged += (_, _) =>
        {
            Back.IsEnabled = core.CanGoBack;
            Forward.IsEnabled = core.CanGoForward;
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.IsUserInitiated && Address.WebUri(e.Uri) is { } uri)
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed) OpenTab?.Invoke(uri.AbsoluteUri);
                });
        };
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or
                CoreWebView2ProcessFailedKind.RenderProcessExited)
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed && _view?.CoreWebView2 == core)
                        ShowError("Страница остановлена. Нажмите Enter, чтобы открыть снова.", e.ProcessFailedKind.ToString());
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
        if ((string)Reload.Content == "\uE711") _view?.CoreWebView2?.Stop();
        else _view?.CoreWebView2?.Reload();
    }

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        ShowStart();
        Url = "";
        Search.Clear();
        Search.Focus();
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
        var previous = _view;
        _view = null;
        Viewport.Children.Clear();
        previous?.Dispose();
    }

    public void Dispose()
    {
        _disposed = true;
        ReleaseView();
    }
}
