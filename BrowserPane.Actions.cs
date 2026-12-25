using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace L1Browser;

public partial class BrowserPane
{
    private static readonly int[] ZoomLevels = [25, 33, 50, 67, 75, 80, 90, 100, 110, 120, 125, 150, 175, 200, 250, 300, 400, 500];
    private static readonly int[] Intervals = [0, 15, 30, 60, 120, 300, 600, 1800];
    private int Percent => (int)Math.Round(Options.Zoom * 100);
    private bool IsPinned => Options.Pin.Length > 0;
    private string ProfileName => Options.Profile == 0 ? "Общий" : $"Профиль {Options.Profile}";
    private string Title => Core?.DocumentTitle ?? "";
    private string FocusText => Detached ? (_expanded ? "Восстановить окно" : "Развернуть окно")
        : _expanded ? "Вернуться к сетке" : "Развернуть панель";
    private string KeyHint(string id) => Hotkey.Defaults.First(k => k.Id == id).Display(_session);

    internal void SetPosition(int index)
    {
        if (_index == index && Map.Children.Count == _state.Count) return;
        _index = index;
        Hint.Text = $"Alt + {index + 1}";
        AutomationProperties.SetName(Search, $"Страница {index + 1}, адрес или запрос");
        AutomationProperties.SetAutomationId(Search, $"Search{index + 1}");
        AutomationProperties.SetAutomationId(Location, $"Location{index + 1}");
        int scene = index % 4;
        int w = Scenes.PixelWidth / 2, h = Scenes.PixelHeight / 2;
        var tile = new CroppedBitmap(Scenes, new Int32Rect(scene % 2 * w + 3, scene / 2 * h + 3, w - 6, h - 6));
        Start.Background = new ImageBrush(tile) { Stretch = Stretch.UniformToFill };
        var accent = (Brush)new BrushConverter().ConvertFromString(Colors[scene])!;
        SearchButton.Foreground = accent;

        int columns = _state.Count switch { 1 => 1, 6 => 3, _ => 2 };
        Map.Children.Clear();
        Map.ColumnDefinitions.Clear();
        Map.RowDefinitions.Clear();
        Map.Width = columns == 3 ? 24 : 18;
        for (int i = 0; i < columns; i++) Map.ColumnDefinitions.Add(new());
        Map.RowDefinitions.Add(new());
        if (_state.Count > 2) Map.RowDefinitions.Add(new());
        for (int i = 0; i < _state.Count; i++)
        {
            var cell = new Border { CornerRadius = new(1.5), Margin = new(1),
                Background = i == index ? accent : Brushes.White, Opacity = i == index ? 1 : .35 };
            Grid.SetColumn(cell, _state.Count == 3 && i == 2 ? 1 : i % columns);
            Grid.SetRow(cell, i / columns);
            if (_state.Count == 3 && i == 0) Grid.SetRowSpan(cell, 2);
            Map.Children.Add(cell);
        }
        UpdateButtons();
    }

    internal void RefreshOptions()
    {
        RefreshAdBlock();
        UpdateButtons();
        UpdateStrip();
    }

    private void UpdateButtons()
    {
        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        bool roomy = ActualWidth >= 350;
        Label.Text = $"Страница {_index + 1}" + (Options.Profile == 0 ? "" :
            ActualWidth < 260 ? $" · P{Options.Profile}" : $" · {ProfileName}");
        HintBox.Visibility = Show(ActualWidth >= (Options.Profile > 0 ? 338 : 225));
        SearchBox.Margin = new Thickness(16, _tabs.Count > 1 && ActualHeight < 155 ? 30 : 0, 16, 0);
        ProfileLabel.Visibility = Show(Options.Profile > 0);
        ProfileLabel.ToolTip = ProfileName;
        ProfileLabel.Content = Options.Profile;
        Forward.Visibility = Show(roomy);
        Reload.Visibility = Show(ActualWidth >= 240);
        Pin.Visibility = Show(roomy);
        Pin.Foreground = IsPinned ? (Brush)FindResource("Mint") : Brushes.LightGray;
        Pin.ToolTip = IsPinned ? $"Открепить стартовую страницу ({KeyHint("pin")})\n{Options.Pin}" :
            $"Закрепить при запуске ({KeyHint("pin")})";
        Expand.Visibility = Show((_state.Count > 1 || Detached) && ActualWidth >= 280);
        Expand.Content = _expanded ? "\uE73F" : "\uE740";
        Expand.ToolTip = FocusText;
        Audio.Visibility = Show(roomy && (_playing || Options.Muted));
        Audio.Content = Options.Muted ? "\uE74F" : "\uE767";
        Audio.ToolTip = Options.Muted ? "Включить звук" : "Выключить звук";
        ZoomLabel.Visibility = Show(Percent != 100 && ActualWidth >= 410);
        ZoomLabel.Content = $"{Percent}%";
        Favorite.Visibility = Show(ActualWidth >= 460);
        NewPage.Visibility = Show(_tabs.Count == 1 && ActualWidth >= 390);
        StartPlus.Visibility = Show(_tabs.Count == 1 && ActualWidth >= 300);
        StartPlus.ToolTip = NewPage.ToolTip = InnerPlus.ToolTip = $"Новая вкладка в панели ({KeyHint("inner")})";
        if (!Location.IsKeyboardFocused)
        {
            bool saved = _library.IsBookmarked(Url);
            Favorite.Content = saved ? "\uE735" : "\uE734";
            Favorite.ToolTip = (saved ? "Убрать из закладок" : "Добавить в закладки") + $" ({KeyHint("bookmark")})";
            Favorite.Foreground = saved ? (Brush)FindResource("Mint") : Brushes.LightGray;
        }
    }

    private void Grip_Down(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (e.ClickCount == 2) FocusRequested?.Invoke();
        else if (e.ClickCount == 1) DragRequested?.Invoke();
    }

    internal void SetExpanded(bool expanded)
    {
        _expanded = expanded;
        UpdateButtons();
    }

    private void Expand_Click(object sender, RoutedEventArgs e) => FocusRequested?.Invoke();
    private void Audio_Click(object sender, RoutedEventArgs e) => ToggleMute();
    private void Pin_Click(object sender, RoutedEventArgs e) => TogglePin();
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => Zoom(0);
    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (Location.IsKeyboardFocused) Submit();
        else ToggleBookmark();
    }

    internal void TogglePin() => SetPin(IsPinned ? "" : Url);

    private void OpenPinned()
    {
        int index = _tabs.FindIndex(t => t.State.Url == Options.Pin);
        if (index >= 0) SelectInner(index);
        else Open(Options.Pin);
    }

    private void SetPin(string url)
    {
        Options.Pin = url;
        UpdateButtons();
        Changed?.Invoke();
    }

    internal void ToggleBookmark()
    {
        if (Url.Length == 0) return;
        _library.ToggleBookmark(Url, Title);
    }

    internal void Zoom(int steps)
    {
        int target = steps switch
        {
            > 0 => ZoomLevels.FirstOrDefault(z => z > Percent, ZoomLevels[^1]),
            < 0 => ZoomLevels.LastOrDefault(z => z < Percent, ZoomLevels[0]),
            _ => 100
        };
        SetZoom(target / 100.0);
    }

    private void SetZoom(double value)
    {
        value = Math.Clamp(value, .25, 5);
        if (Math.Abs(Options.Zoom - value) < 0.001) return;
        Options.Zoom = value;
        foreach (var tab in _tabs)
            if (tab.Core != null) tab.View!.ZoomFactor = value;
        UpdateButtons();
        Changed?.Invoke();
    }

    internal void ToggleMute()
    {
        Options.Muted = !Options.Muted;
        foreach (var core in AllCores) core.IsMuted = Options.Muted;
        UpdateButtons();
        Changed?.Invoke();
    }

    private void SwitchProfile(int profile)
    {
        if (Options.Profile == profile) return;
        Options.Profile = profile;
        UpdateButtons();
        Changed?.Invoke();
        foreach (var tab in _tabs)
        {
            ReleaseView(tab);
            tab.RestorePosition = tab.State.ScrollX != 0 || tab.State.ScrollY != 0;
        }
        DisplayCurrent(true);
    }

    private void ScheduleReload()
    {
        _refresh.Stop();
        if (Core == null || _loading || _sleepRequested || Options.RefreshSeconds == 0) return;
        _refresh.Interval = TimeSpan.FromSeconds(Options.RefreshSeconds);
        _refresh.Start();
    }

    internal void SetSleeping(bool sleeping)
    {
        if (_disposed) return;
        _sleepRequested = sleeping;
        _refresh.Stop();
        foreach (var tab in _tabs)
        {
            if (!sleeping && tab != ActiveTab && _session.SleepInactive) continue;
            SleepTab(tab, sleeping);
        }
        if (!sleeping) ScheduleReload();
    }

    private async void SleepTab(LiveTab tab, bool sleeping)
    {
        if (tab.Core is not { } core) return;
        try
        {
            if (!sleeping)
            {
                if (core.IsSuspended) core.Resume();
            }
            else if (tab.View?.IsVisible == false && !tab.Loading && !core.IsDocumentPlayingAudio && !core.IsSuspended)
            {
                if (await core.TrySuspendAsync() && !_sleepRequested &&
                    (tab == ActiveTab || !_session.SleepInactive) && core == tab.Core) core.Resume();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
        {
            // WebView2 can become visible or be disposed while suspension is pending.
        }
    }

    private static string TimeLabel(int seconds) => seconds switch
    {
        0 => "Выкл.",
        < 60 => $"{seconds} с",
        _ => $"{seconds / 60} мин"
    };

    private void Menu_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = PlacementMode.Bottom };
        MenuItem Item(string title, Action? action = null, bool selected = false, MenuItem? parent = null, string? icon = null)
        {
            var item = new MenuItem { Header = title, IsChecked = selected };
            if (icon != null) item.Icon = new TextBlock
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14,
                Text = icon, Foreground = Brushes.LightGray
            };
            if (action != null) item.Click += (_, _) => action();
            (parent?.Items ?? menu.Items).Add(item);
            return item;
        }

        Item("Новая вкладка в панели", () => NewInner(), icon: "\uE710").InputGestureText = KeyHint("inner");
        if (_tabs.Count > 1)
            Item("Закрыть вкладку в панели", CloseInner, icon: "\uE711").InputGestureText = KeyHint("closeInner");
        if (_state.Count > 1 || Detached)
            Item(FocusText, () => FocusRequested?.Invoke(), icon: (string)Expand.Content).InputGestureText = KeyHint("expand");
        Item(Detached ? "Вернуть панель в сетку" : "Вынести в отдельное окно",
            () => DetachRequested?.Invoke(), icon: "\uE8A7");
        if (IsPinned || Url.Length > 0)
        {
            Item(IsPinned ? "Открепить стартовую страницу" : "Закрепить при запуске", TogglePin,
                icon: "\uE718").InputGestureText = KeyHint("pin");
            if (IsPinned && Url != Options.Pin)
            {
                Item("Открыть закреплённую", OpenPinned).ToolTip = Options.Pin;
                if (Url.Length > 0) Item("Закрепить текущую вместо неё", () => SetPin(Url));
            }
        }
        if (Url.Length > 0)
        {
            bool saved = _library.IsBookmarked(Url);
            Item(saved ? "Убрать из закладок" : "Добавить в закладки", ToggleBookmark,
                icon: saved ? "\uE735" : "\uE734").InputGestureText = KeyHint("bookmark");
            Item("Снимок всей страницы", () => BrowserUtilities.Screenshot(Core),
                icon: "\uE722").InputGestureText = KeyHint("shot");
            if (Application.Current.MainWindow is MainWindow main)
            {
                Item("Анализ страницы с ИИ", () => main.AnalyzePane(this, false), icon: "\uE8A5");
                Item("Выделить область для ИИ", () => main.AnalyzePane(this, true),
                    icon: "\uE7A8").InputGestureText = KeyHint("region");
            }
            Item("Перевести на русский", () => MainWindow.Translate(this), icon: "\uE8C1");
        }
        if (menu.HasItems) menu.Items.Add(new Separator());
        var profile = Item("Профиль", icon: "\uE77B");
        profile.InputGestureText = Options.Profile == 0 ? "Общий" : Options.Profile.ToString();
        foreach (int i in Enumerable.Range(0, 7))
            Item(i == 0 ? "Общий" : $"Профиль {i}", () => SwitchProfile(i), i == Options.Profile, profile);
        var zoom = Item("Масштаб", icon: "\uE8A3");
        zoom.InputGestureText = $"{Percent}%";
        foreach (int level in ZoomLevels)
            Item($"{level}%", () => SetZoom(level / 100.0), Percent == level, zoom);
        Item(Options.Muted ? "Включить звук" : "Выключить звук", ToggleMute,
            icon: Options.Muted ? "\uE767" : "\uE74F").InputGestureText = KeyHint("mute");
        var timer = Item("Автообновление", icon: "\uE823");
        timer.InputGestureText = TimeLabel(Options.RefreshSeconds);
        foreach (int interval in Intervals)
            Item(TimeLabel(interval), () =>
            {
                Options.RefreshSeconds = interval;
                ScheduleReload();
                Changed?.Invoke();
            }, Options.RefreshSeconds == interval, timer);
        if (_session.BlockAds && Address.WebUri(Url) is { } current)
        {
            string host = current.IdnHost;
            bool allowed = _session.AllowedSites.Contains(host);
            Item(allowed ? "Блокировать рекламу на сайте" : "Разрешить рекламу на сайте", () =>
            {
                if (allowed) _session.AllowedSites.Remove(host);
                else _session.AllowedSites.Add(host);
                RefreshAdBlock();
                Changed?.Invoke();
            }, icon: "\uEA18").ToolTip = $"{host}\nОбновите страницу для применения";
        }
        if (Url.Length > 0 && (_tabs.Count == 1 || Reload.Visibility != Visibility.Visible ||
            (Forward.Visibility != Visibility.Visible && Forward.IsEnabled)))
        {
            menu.Items.Add(new Separator());
            if (Reload.Visibility != Visibility.Visible) Item("Обновить", ReloadPage, icon: "\uE72C");
            if (Forward.Visibility != Visibility.Visible && Forward.IsEnabled) Item("Вперёд", () => _view?.GoForward(), icon: "\uE72A");
            if (_tabs.Count == 1)
                Item(IsPinned ? "Очистить панель и снять закрепление" : "Очистить панель", ClearPage, icon: "\uE894");
        }
        menu.IsOpen = true;
    }
}
