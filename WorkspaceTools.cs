using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace L1Browser;

public partial class MainWindow
{
    private readonly DispatcherTimer _buttons = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private static long _lastSideClick = -1000;
    private bool _buttonDown;
    internal static bool SideClickRecent => Environment.TickCount64 - _lastSideClick < 350 ||
        Mouse.XButton1 == MouseButtonState.Pressed || Mouse.XButton2 == MouseButtonState.Pressed;

    private void CheckButtons()
    {
        // Only handle the two navigation buttons while this window is in front.
        if (!IsActive) { _buttonDown = false; return; }
        bool back = Mouse.XButton1 == MouseButtonState.Pressed;
        bool forward = Mouse.XButton2 == MouseButtonState.Pressed;
        bool start = (back || forward) && !_buttonDown;
        _buttonDown = back || forward;
        if (!start || !GetCursorPos(out var cursor) ||
            !new Rect(RenderSize).Contains(PointFromScreen(new Point(cursor.X, cursor.Y)))) return;
        _lastSideClick = Environment.TickCount64;
        CycleWorkspace(back ? -1 : 1);
    }

    private IEnumerable<(string, CoreWebView2?)> MonitorSources()
    {
        foreach (var (state, workspace) in _loaded)
        {
            int position = 0;
            foreach (var pane in workspace.Panes)
            {
                string label = $"{state.Name} · Панель {++position}";
                int inner = 0;
                foreach (var core in pane.AllCores)
                    yield return ($"{label} / {++inner}", core);
                if (inner == 0) yield return (label, null);
            }
        }
    }

    internal static void Translate(BrowserPane pane)
    {
        if (Address.WebUri(pane.Core?.Source) is not { } address) return;
        var owner = GetWindow(pane);
        if (address.IsLoopback || !address.Host.Contains('.') || address.HostNameType != UriHostNameType.Dns ||
            address.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(owner, "Для перевода выберите страницу с публичным доменом.", "Перевод");
            return;
        }
        string url = address.GetLeftPart(UriPartial.Query);
        if (url.Length > 2000)
        {
            MessageBox.Show(owner, "Адрес слишком длинный для перевода.", "Перевод");
            return;
        }
        if (MessageBox.Show(owner, $"Отправить этот адрес в Google Переводчик?\n\n{url}\n\nНе отправляйте ссылки с ключами или личными данными.",
            "Перевод на русский", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            pane.NewInner("https://translate.google.com/translate?sl=auto&tl=ru&u=" + Uri.EscapeDataString(url));
    }

    private string ShortcutName(string id) => Hotkey.Defaults.First(k => k.Id == id).Display(_session);

    internal UpdateSession BrowserUpdates { get; init; } = UpdateSession.Shared;

    private async void CheckOnLaunch(object? sender, EventArgs e)
    {
        ContentRendered -= CheckOnLaunch;
        BrowserUpdates.Changed += RefreshUpdateIndicator;
        Closed += (_, _) => BrowserUpdates.Changed -= RefreshUpdateIndicator;
        RefreshUpdateIndicator();
        if (Application.Current.MainWindow != this) return;
        var updates = BrowserUpdates;
        Application.Current.Exit += (_, _) => updates.Dispose();
        if (_session.AutoUpdate) await updates.CheckAsync();
    }

    private void RefreshUpdateIndicator()
    {
        UpdateIndicator.Visibility = BrowserUpdates.Available ? Visibility.Visible : Visibility.Collapsed;
        UpdateIndicator.ToolTip = $"Обновить L1 Browser до {BrowserUpdates.Release?.Version} · Что нового";
    }

    private void UpdateIndicator_Click(object sender, RoutedEventArgs e) => ShowSettings(true);
    private void OpenSettings() => ShowSettings(false);

    private void ShowSettings(bool updates)
    {
        var settings = new SettingsWindow(_session, ApplySettings, LoadBackup, SaveNow, BrowserUpdates, updates) { Owner = this };
        settings.ShowDialog();
    }

    private void ApplySettings()
    {
        _buttons.IsEnabled = _session.SideButtons;
        _revealed = false;
        foreach (var workspace in _loaded.Values)
        {
            workspace.RefreshSettings();
            foreach (var pane in workspace.Panes) pane.RefreshOptions();
        }
        UpdateBars();
        SaveSoon();
    }

    private bool LoadBackup(BrowserSession restored)
    {
        // Preserve running pages, accounts and local update credentials.
        Hotkey.Normalize(restored);
        _session.Keys = restored.Keys;
        _session.BlockAds = restored.BlockAds;
        _session.AllowedSites = restored.AllowedSites;
        _session.SideButtons = restored.SideButtons;
        _session.AutoHide = restored.AutoHide;
        _session.HideAddresses = restored.HideAddresses;
        _session.KeepAddressesInFocus = restored.KeepAddressesInFocus;
        _session.SleepInactive = restored.SleepInactive;
        _session.DividerSize = restored.DividerSize;
        _session.Layouts = restored.Layouts;
        _session.Worksets = restored.Worksets;
        foreach (var state in restored.Tabs)
        {
            if (state.Name.Length == 0) state.Name = DefaultName();
            _session.Tabs.Add(state);
            Tabs.Items.Add(state);
        }
        ApplySettings();
        return SaveNow();
    }
}
