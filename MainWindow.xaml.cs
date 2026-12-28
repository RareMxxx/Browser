using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace L1Browser;

public partial class MainWindow : Window
{
    private readonly string _file = Path.Combine(App.DataFolder, "session.json");
    private readonly BrowserSession _session;
    private readonly BrowserLibrary _library = new();
    private readonly Dictionary<WorkspaceState, Workspace> _loaded = [];
    private readonly Stack<WorkspaceState> _closed = [];
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private readonly WindowChrome _chrome;
    private WindowState _beforeFull;
    private bool _full;
    private bool _revealed;
    private bool _closing;
    private NotebookWindow? _notebook;
    private readonly DispatcherTimer _edge = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private DateTime _hideAfter;
    private Workspace Current => _loaded[_session.Tabs[_session.SelectedTab]];
    private WorkspaceState CurrentState => _session.Tabs[_session.SelectedTab];
    private bool HideChrome => (_session.AutoHide || _full) && !_revealed;
    private bool BarsHidden => _session.HideAddresses || (HideChrome && !_session.KeepAddressesInFocus);

    // WebView2 has a native child HWND. WPF mouse coordinates can be stale over it.
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out System.Drawing.Point point);

    public MainWindow()
    {
        InitializeComponent();
        _chrome = WindowChrome.GetWindowChrome(this);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        _session = BrowserSession.Load(_file);
        Hotkey.Normalize(_session);
        SetupAnalysis();
        _save.Tick += (_, _) => SaveNow();
        _edge.Tick += (_, _) => CheckEdge();
        foreach (var state in _session.Tabs)
        {
            if (state.Name.Length == 0) state.Name = DefaultName();
            Tabs.Items.Add(state);
        }
        Tabs.SelectedIndex = _session.SelectedTab;
        UpdateBars();
        _buttons.Tick += (_, _) => CheckButtons();
        _buttons.IsEnabled = _session.SideButtons;
        ContentRendered += CheckOnLaunch;
    }

    private string DefaultName()
    {
        string name = "Работа";
        for (int i = 2; _session.Tabs.Any(t => t.Name == name); i++) name = $"Работа {i}";
        return name;
    }

    private void SaveSoon()
    {
        if (_closing) return;
        ValidateNotebookDock();
        // A fast-changing title must not keep delaying the write indefinitely.
        if (!_save.IsEnabled) _save.Start();
        UpdateDiagram();
    }

    private bool SaveNow()
    {
        _save.Stop();
        bool saved = _session.Save(_file);
        SaveWarning.Visibility = saved ? Visibility.Collapsed : Visibility.Visible;
        return saved;
    }

    private string NotebookShortcut => Hotkey.Match(_session, Key.N, ModifierKeys.Control | ModifierKeys.Alt) == "notebook"
        ? "Ctrl+Alt+N" : "";
    private void Notebook_Click(object sender, RoutedEventArgs e) => ToggleNotebook();
    private void ToggleNotebook() => ShowNotebook(true);
    private void ShowNotebook() => ShowNotebook(false);

    private void UpdateNotebookButton()
    {
        bool visible = _notebook is { IsVisible: true, WindowState: not WindowState.Minimized };
        string action = IsNotebookDocked ? "Свернуть блокнот в панели" : visible ? "Свернуть блокнот"
            : _notebook != null ? "Развернуть блокнот" : "Открыть блокнот";
        string shortcut = NotebookShortcut;
        if (_notebook != null) _notebook.ToggleShortcutEnabled = shortcut.Length > 0;
        Notebook.ToolTip = shortcut.Length == 0 ? action : $"{action} ({shortcut})";
        Notebook.Background = new SolidColorBrush(visible || IsNotebookDocked
            ? Color.FromRgb(45, 93, 82) : Color.FromRgb(34, 53, 53));
    }

    private void ShowNotebook(bool toggle)
    {
        if (_closing || HandleDockedNotebook(toggle)) return;
        if (_notebook == null)
        {
            // An owned WPF window would disappear when the browser is minimized.
            _notebook = new NotebookWindow { Topmost = true, WindowStartupLocation = WindowStartupLocation.Manual };
            ConnectNotebookDock(_notebook);
            _notebook.Width = Math.Clamp(WorkArea.ActualWidth - 24, _notebook.MinWidth, _notebook.Width);
            _notebook.Height = Math.Clamp(WorkArea.ActualHeight - 24, _notebook.MinHeight, _notebook.Height);
            _notebook.SourceInitialized += (_, _) =>
            {
                var top = WorkArea.PointToScreen(new((WorkArea.ActualWidth - _notebook.Width) / 2, 12));
                Workspace.PositionWindow(_notebook, top, 0, 0);
            };
            _notebook.StateChanged += (_, _) => UpdateNotebookButton();
            _notebook.IsVisibleChanged += (_, _) => UpdateNotebookButton();
            _notebook.Closed += (_, _) =>
            {
                ReleaseNotebookDock();
                _notebook = null;
                UpdateNotebookButton();
            };
            _notebook.Show();
            _notebook.FocusEditor();
        }
        else if (toggle && _notebook.IsVisible && _notebook.WindowState != WindowState.Minimized)
            _notebook.WindowState = WindowState.Minimized;
        else
        {
            if (!_notebook.IsVisible) _notebook.Show();
            if (_notebook.WindowState == WindowState.Minimized) _notebook.WindowState = _notebook.RestoreState;
            _notebook.Activate();
            _notebook.FocusEditor();
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _notebook == null) return;
        if (!_notebook.TryFlush())
        {
            e.Cancel = true;
            ShowNotebook();
            return;
        }
        ReleaseNotebookDock();
        _notebook.Close();
        if (_notebook != null) e.Cancel = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _edge.Stop();
        _buttons.Stop();
        _sourceTimer.Stop();
        Assistant.Reset();
        SaveNow();
        foreach (var workspace in _loaded.Values) workspace.Dispose();
        base.OnClosed(e);
    }

    private void SelectTab(object sender, SelectionChangedEventArgs e)
    {
        if (Tabs.SelectedItem is not WorkspaceState state) return;
        _session.SelectedTab = _session.Tabs.IndexOf(state);
        foreach (var item in _loaded.Values) item.Visibility = Visibility.Collapsed;
        if (!_loaded.TryGetValue(state, out var selected))
        {
            selected = new Workspace(state, SaveSoon, (url, profile) => AddTab(url, profile: profile), _session, _library);
            _loaded.Add(state, selected);
            Pages.Children.Add(selected);
        }
        selected.HideBars(BarsHidden, HideChrome);
        selected.Visibility = Visibility.Visible;
        Tabs.ScrollIntoView(state);
        RefreshAnalysisSource();
        SaveSoon();
    }

    private void AddTab(string? url = null, WorkspaceState? restored = null, int profile = 0)
    {
        var state = restored ?? WorkspaceState.NewTab(DefaultName());
        if (url != null)
        {
            state.Urls[0] = url;
            state.Options[0].Profile = profile;
        }
        _session.Tabs.Add(state);
        Tabs.Items.Add(state);
        Tabs.SelectedItem = state;
        if (url == null && restored == null) Current.EditAddress();
    }

    private void CloseTab(WorkspaceState state)
    {
        int index = _session.Tabs.IndexOf(state);
        if (index < 0) return;
        _closed.Push(state);
        if (_loaded.Remove(state, out var workspace))
        {
            Pages.Children.Remove(workspace);
            workspace.Dispose();
        }
        _session.Tabs.RemoveAt(index);
        Tabs.Items.Remove(state);
        if (Tabs.Items.Count == 0) AddTab();
        else if (Tabs.SelectedItem == null) Tabs.SelectedIndex = Math.Min(index, Tabs.Items.Count - 1);
        _session.SelectedTab = Tabs.SelectedIndex;
        SaveSoon();
    }

    private void TabTitle_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Grid grid || e.OriginalSource is TextBox) return;
        var state = (WorkspaceState)grid.DataContext;
        Tabs.SelectedItem = state;
        var box = (TextBox)grid.FindName("Rename");
        if (box.IsVisible) return;
        if (e.ClickCount == 1)
        {
            Current.Active.PressSingleTab(e);
            return;
        }
        if (e.ClickCount != 2) return;
        box.Text = state.Header;
        box.Visibility = Visibility.Visible;
        box.Focus();
        box.SelectAll();
        e.Handled = true;
    }

    private void Rename_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        if (e.Key == Key.Escape) ((TextBox)sender).Clear();
        Tabs.Focus();
        e.Handled = true;
    }

    private void Rename_End(object sender, KeyboardFocusChangedEventArgs e)
    {
        var box = (TextBox)sender;
        box.Visibility = Visibility.Collapsed;
        if (string.IsNullOrWhiteSpace(box.Text)) return;
        var state = (WorkspaceState)box.DataContext;
        if (box.Text.Trim() == state.Header) return;
        state.Name = box.Text.Trim();
        state.FollowPageTitle = false;
        state.RefreshHeader();
        SaveSoon();
    }

    private void ScrollTabs(object sender, MouseWheelEventArgs e)
    {
        if (Tabs.Items.Count == 0) return;
        Tabs.SelectedIndex = Math.Clamp(Tabs.SelectedIndex - Math.Sign(e.Delta), 0, Tabs.Items.Count - 1);
        e.Handled = true;
    }

    private void FitWorkspaceTabs(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || Tabs.SelectedItem == null) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!_closing && Tabs.SelectedItem != null) Tabs.ScrollIntoView(Tabs.SelectedItem);
        }, DispatcherPriority.Loaded);
    }

    private void FitCaption(object sender, SizeChangedEventArgs e) => UpdateAddressLabel();

    private void UpdateAddressLabel()
    {
        bool compact = Caption.ActualWidth is > 0 and < 840;
        NotebookLabel.Visibility = Caption.ActualWidth is > 0 and < 920 ? Visibility.Collapsed : Visibility.Visible;
        Eye.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        AddressAction.Text = compact ? "URL" : _session.HideAddresses ? "Показать URL" : "Скрыть URL";
    }

    private void UpdateBars()
    {
        bool hidden = _session.HideAddresses;
        UpdateAddressLabel();
        UpdateNotebookButton();
        Addresses.ToolTip = (hidden ? "Показать" : "Скрыть") + $" адресные строки ({ShortcutName("bars")})";
        AddWorkspace.ToolTip = $"Новая вкладка ({ShortcutName("new")})";
        Tabs.Tag = $"Закрыть вкладку ({ShortcutName("close")})";
        RestorePane.ToolTip = $"Вернуть сетку ({ShortcutName("expand")})";
        FullScreen.ToolTip = $"На весь экран ({ShortcutName("full")}) · Выход — Esc";
        Analyze.ToolTip = $"ИИ-ассистент ({ShortcutName("analysis")})";
        Eye.Text = hidden ? "\uED1A" : "\uE7B3";
        Addresses.Background = hidden ? new SolidColorBrush(Color.FromRgb(39, 54, 72)) : new SolidColorBrush(Color.FromRgb(34, 53, 53));
        Addresses.Foreground = hidden ? Brushes.LightBlue : (Brush)FindResource("Mint");
        Caption.Visibility = HideChrome ? Visibility.Collapsed : Visibility.Visible;
        Pages.Margin = HideChrome ? new Thickness(0) : new Thickness(8, 0, 8, 8);
        if (!_full) _chrome.CaptionHeight = HideChrome ? 0 : 40;
        _edge.IsEnabled = _full || _session.AutoHide;
        Current.HideBars(BarsHidden, HideChrome);
        UpdateShield();
    }

    private void CheckEdge()
    {
        if (!IsActive || !GetCursorPos(out var cursor)) return;
        Point mouse = PointFromScreen(new Point(cursor.X, cursor.Y));
        bool inside = mouse.X >= 0 && mouse.X < ActualWidth && mouse.Y >= 0 && mouse.Y < ActualHeight;
        if (!_revealed)
        {
            if (!inside || mouse.Y > Frame.Margin.Top + 10 || Mouse.LeftButton == MouseButtonState.Pressed) return;
            _revealed = true;
            _hideAfter = DateTime.UtcNow.AddSeconds(1);
            UpdateBars();
            return;
        }
        if ((inside && mouse.Y <= 94 + Frame.Margin.Top) || Mouse.Captured != null ||
            Keyboard.FocusedElement is TextBox || _menu?.IsOpen == true ||
            Current.Panes.Any(p => p.Bar.IsMouseOver || p.InnerStrip.IsMouseOver))
        {
            _hideAfter = DateTime.UtcNow.AddMilliseconds(600);
            return;
        }
        if (DateTime.UtcNow < _hideAfter) return;
        _revealed = false;
        UpdateBars();
    }

    internal void ToggleAddresses()
    {
        bool show = BarsHidden;
        _session.HideAddresses = !show;
        _session.KeepAddressesInFocus = show && (_full || _session.AutoHide);
        UpdateBars();
        SaveSoon();
    }

    private void ToggleFull()
    {
        _revealed = false;
        _full = !_full;
        if (_full) _beforeFull = WindowState;
        WindowState = WindowState.Normal;
        WindowChrome.SetWindowChrome(this, _full ? null : _chrome);
        ResizeMode = _full ? ResizeMode.NoResize : ResizeMode.CanResize;
        WindowState = _full ? WindowState.Maximized : _beforeFull;
        UpdateBars();
    }

    private void WindowChanged(object? sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        Max.Content = max ? "\uE923" : "\uE922";
        Max.ToolTip = max ? "Восстановить" : "Развернуть";
        Frame.Margin = max && !_full ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
    }

    internal bool HandlePaneShortcut(BrowserPane pane, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        Action? action = Hotkey.Match(_session, key, mods) switch
        {
            "inner" => () => pane.NewInner(),
            "closeInner" => pane.CloseInner,
            "prevInner" => () => pane.CycleInner(-1),
            "nextInner" => () => pane.CycleInner(1),
            "address" => pane.EditAddress,
            "bars" => pane.Detached ? pane.ToggleDetachedAddresses : ToggleAddresses,
            "pin" => pane.TogglePin,
            "mute" => pane.ToggleMute,
            "bookmark" => pane.ToggleBookmark,
            "reload" => pane.ReloadPage,
            "shot" => () => BrowserUtilities.Screenshot(pane.Core),
            "analysis" => () => ToggleAnalysis(pane),
            "notebook" => ToggleNotebook,
            "region" => () => AnalyzePane(pane, true),
            _ => (mods, key) switch
            {
                (ModifierKeys.Control, Key.OemPlus or Key.Add) => () => pane.Zoom(1),
                (ModifierKeys.Control, Key.OemMinus or Key.Subtract) => () => pane.Zoom(-1),
                (ModifierKeys.Control, Key.D0 or Key.NumPad0) => () => pane.Zoom(0),
                (ModifierKeys.None, Key.F5) => pane.ReloadPage,
                _ => null
            }
        };
        return DispatchShortcut(e, action);
    }

    private bool DispatchShortcut(KeyEventArgs e, Action? action)
    {
        if (action == null) return false;
        e.Handled = true;
        // Don't re-enter the controller while WebView2 dispatches a native accelerator.
        if (!e.IsRepeat) Dispatcher.InvokeAsync(() => { if (!_closing) action(); });
        return true;
    }

    private void CycleWorkspace(int offset) =>
        Tabs.SelectedIndex = (Tabs.SelectedIndex + Tabs.Items.Count + offset) % Tabs.Items.Count;

    private void Shortcut(object sender, KeyEventArgs e)
    {
        if (_closing || Tabs.SelectedIndex < 0 || NotebookEditorFocused) return;
        if (Assistant.IsKeyboardFocusWithin)
        {
            Key pressed = e.Key == Key.System ? e.SystemKey : e.Key;
            switch (Hotkey.Match(_session, pressed, Keyboard.Modifiers))
            {
                case "analysis": DispatchShortcut(e, CloseAnalysis); break;
                case "notebook": DispatchShortcut(e, ToggleNotebook); break;
                case "region": DispatchShortcut(e, () => Assistant.PrepareSelected(true)); break;
            }
            return;
        }
        if (HandlePaneShortcut(Current.Active, e)) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        Action? action = Hotkey.Match(_session, key, mods) switch
        {
            "expand" when e.OriginalSource is not TextBox => Current.ToggleFocus,
            "history" => () => ShowLibrary(1),
            "downloads" => () => ShowLibrary(2),
            "bookmarks" => () => ShowLibrary(0),
            "hide" => ToggleAutoHide,
            "new" => () => AddTab(),
            "close" => () => CloseTab(CurrentState),
            "restore" => () => { if (_closed.TryPop(out var tab)) AddTab(restored: tab); },
            "next" => () => CycleWorkspace(1),
            "prev" => () => CycleWorkspace(-1),
            "full" => ToggleFull,
            "settings" => OpenSettings,
            _ => (mods, key) switch
            {
                (ModifierKeys.Alt, >= Key.D1 and <= Key.D6) => () => Current.EditAddress(key - Key.D1),
                (ModifierKeys.Alt, Key.F) => OpenMore,
                (ModifierKeys.None, Key.Escape) when _full && !Current.Active.Suggestions.IsOpen => ToggleFull,
                (ModifierKeys.None, Key.Escape) when Current.IsExpanded && e.OriginalSource is not TextBox => Current.ToggleFocus,
                _ => null
            }
        };
        DispatchShortcut(e, action);
    }
    private void Add_Click(object sender, RoutedEventArgs e) => AddTab();
    private void CloseTab_Click(object sender, RoutedEventArgs e) => CloseTab((WorkspaceState)((Button)sender).DataContext);
    private void Addresses_Click(object sender, RoutedEventArgs e) => ToggleAddresses();
    private void Full_Click(object sender, RoutedEventArgs e) => ToggleFull();
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
}
