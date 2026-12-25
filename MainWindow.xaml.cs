using System.IO;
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
    private readonly Dictionary<WorkspaceState, Workspace> _loaded = [];
    private readonly Stack<WorkspaceState> _closed = [];
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(550) };
    private readonly WindowChrome _chrome;
    private WindowState _beforeFull;
    private bool _full;
    private Workspace Current => _loaded[_session.Tabs[_session.SelectedTab]];

    public MainWindow()
    {
        InitializeComponent();
        _chrome = WindowChrome.GetWindowChrome(this);
        Width = Math.Min(Width, SystemParameters.WorkArea.Width * .92);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height * .92);
        _session = BrowserSession.Load(_file);
        _save.Tick += (_, _) => SaveNow();
        foreach (var state in _session.Tabs)
        {
            if (state.Name.Length == 0) state.Name = DefaultName();
            Tabs.Items.Add(state);
        }
        Tabs.SelectedIndex = _session.SelectedTab;
        UpdateBars();
    }

    private string DefaultName()
    {
        string name = "Работа";
        for (int i = 2; _session.Tabs.Any(t => t.Name == name); i++) name = $"Работа {i}";
        return name;
    }

    private void SaveSoon()
    {
        _save.Stop();
        _save.Start();
    }

    private void SaveNow()
    {
        _save.Stop();
        SaveWarning.Visibility = _session.Save(_file) ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnClosed(EventArgs e)
    {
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
            selected = new Workspace(state, SaveSoon, url => AddTab(url));
            _loaded.Add(state, selected);
            Pages.Children.Add(selected);
        }
        selected.HideBars(_full || _session.HideAddresses);
        selected.Visibility = Visibility.Visible;
        Tabs.ScrollIntoView(state);
        SaveSoon();
    }

    private void AddTab(string? url = null, WorkspaceState? restored = null)
    {
        var state = restored ?? new WorkspaceState { Name = DefaultName() };
        if (url != null) state.Urls[0] = url;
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
        if (e.ClickCount != 2 || sender is not Grid grid) return;
        var state = (WorkspaceState)grid.DataContext;
        Tabs.SelectedItem = state;
        var box = (TextBox)grid.FindName("Rename");
        box.Text = state.Name;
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
        state.Name = box.Text.Trim();
        var label = (TextBlock)((Grid)box.Parent).Children[0];
        label.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();
        SaveSoon();
    }

    private void ScrollTabs(object sender, MouseWheelEventArgs e)
    {
        if (Tabs.Items.Count == 0) return;
        Tabs.SelectedIndex = Math.Clamp(Tabs.SelectedIndex - Math.Sign(e.Delta), 0, Tabs.Items.Count - 1);
        e.Handled = true;
    }

    private void UpdateBars()
    {
        bool hidden = _session.HideAddresses;
        Addresses.ToolTip = (hidden ? "Показать" : "Скрыть") + " адресные строки (Ctrl+Shift+L)";
        Eye.Text = hidden ? "\uED1A" : "\uE7B3";
        Addresses.Background = hidden ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(34, 53, 53));
        Addresses.Foreground = hidden ? Brushes.LightGray : (Brush)FindResource("Mint");
        Current.HideBars(hidden || _full);
    }

    private void ToggleAddresses()
    {
        _session.HideAddresses = !_session.HideAddresses;
        UpdateBars();
        SaveSoon();
    }

    private void ToggleFull()
    {
        _full = !_full;
        if (_full) _beforeFull = WindowState;
        WindowState = WindowState.Normal;
        WindowChrome.SetWindowChrome(this, _full ? null : _chrome);
        ResizeMode = _full ? ResizeMode.NoResize : ResizeMode.CanResize;
        Caption.Visibility = _full ? Visibility.Collapsed : Visibility.Visible;
        Pages.Margin = _full ? new Thickness(0) : new Thickness(8, 0, 8, 8);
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

    private void Shortcut(object sender, KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        const ModifierKeys ctrl = ModifierKeys.Control;
        const ModifierKeys shift = ModifierKeys.Shift;
        Action? action = (Keyboard.Modifiers, key) switch
        {
            (ctrl, Key.L) => () => Current.EditAddress(),
            (ModifierKeys.Alt, >= Key.D1 and <= Key.D4) => () => Current.EditAddress(key - Key.D1),
            (ctrl | shift, Key.L) => ToggleAddresses,
            (ctrl, Key.T) => () => AddTab(),
            (ctrl, Key.W) => () => CloseTab(_session.Tabs[_session.SelectedTab]),
            (ctrl | shift, Key.T) => () => { if (_closed.TryPop(out var tab)) AddTab(restored: tab); },
            (ctrl, Key.Tab) => () => Tabs.SelectedIndex = (Tabs.SelectedIndex + 1) % Tabs.Items.Count,
            (ctrl | shift, Key.Tab) => () => Tabs.SelectedIndex = (Tabs.SelectedIndex + Tabs.Items.Count - 1) % Tabs.Items.Count,
            (ModifierKeys.None, Key.F11) => ToggleFull,
            (ModifierKeys.None, Key.Escape) when _full => ToggleFull,
            _ => null
        };
        if (action == null) return;
        e.Handled = true;
        // Avoid re-entering WebView2 while it dispatches a native accelerator.
        if (!e.IsRepeat) Dispatcher.InvokeAsync(action);
    }

    private void Add_Click(object sender, RoutedEventArgs e) => AddTab();
    private void CloseTab_Click(object sender, RoutedEventArgs e) => CloseTab((WorkspaceState)((Button)sender).DataContext);
    private void Equalize_Click(object sender, RoutedEventArgs e) => Current.Equalize();
    private void Addresses_Click(object sender, RoutedEventArgs e) => ToggleAddresses();
    private void Full_Click(object sender, RoutedEventArgs e) => ToggleFull();
    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Exit_Click(object sender, RoutedEventArgs e) => Close();
}
