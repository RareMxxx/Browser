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
    private int Percent => (int)Math.Round(Options.Zoom * 100);
    private bool IsPinned => Options.Pin.Length > 0;
    private string ProfileName => ActiveProfile == 0 ? "Общий" : $"Профиль {ActiveProfile}";
    private string Title => Core?.DocumentTitle ?? "";
    private string FocusText => Detached ? (_expanded ? "Восстановить окно" : "Развернуть окно")
        : _expanded ? "Вернуться к сетке" : "Развернуть панель";
    private string KeyHint(string id) => Hotkey.Defaults.First(k => k.Id == id).Display(_session);

    internal void SetPosition(int index)
    {
        if (_index == index && Map.Children.Count == _state.Count) return;
        _index = index;
        Hint.Text = $"Alt + {index + 1}";
        AutomationProperties.SetName(Search, _state.Count == 1 ? "Адрес или поиск в Google" : $"Страница {index + 1}, адрес или запрос");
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

    private void UpdateStripVisibility()
    {
        // The caption represents the only page. In compact mode this strip also hosts the URL toggle.
        InnerStrip.Visibility = !Detached && _state.SinglePage && CompactAddresses.Visibility != Visibility.Visible
            ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateButtons()
    {
        static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
        UpdateStripVisibility();
        bool single = _state.Count == 1 && !Detached;
        StartGrip.Visibility = PageGrip.Visibility = Show(!single);
        StartProfile.Visibility = Show(single && ActiveProfile > 0);
        StartProfile.Content = ProfileName;
        SearchBox.MaxWidth = single ? 580 : 390;
        bool roomy = ActualWidth >= 350;
        Label.Text = (IsTabWindow ? "Вкладка" : $"Страница {_index + 1}") + (ActiveProfile == 0 ? "" :
            ActualWidth < 260 ? $" · P{ActiveProfile}" : $" · {ProfileName}");
        HintBox.Visibility = Show(!single && !IsTabWindow && ActualWidth >= (ActiveProfile > 0 ? 338 : 225));
        SearchBox.Margin = new Thickness(16, ActualHeight < 155 ? 30 : 0, 16, 0);
        ProfileLabel.Visibility = Show(ActiveProfile > 0);
        ProfileLabel.ToolTip = ProfileName;
        ProfileLabel.Content = ActiveProfile;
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
        InnerPlus.ToolTip = $"Новая вкладка в панели ({KeyHint("inner")})";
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
        int index = _tabs.FindIndex(MatchesPin);
        if (index >= 0) SelectInner(index);
        else AddInner(Options.Pin, Options.PinProfile ?? Options.Profile);
    }

    private bool MatchesPin(LiveTab tab) => IsPinned && tab.State.Url == Options.Pin &&
        tab.Profile == (Options.PinProfile ?? Options.Profile);

    private void ClearPin()
    {
        Options.Pin = "";
        Options.PinProfile = null;
        foreach (var tab in _tabs) tab.State.StartupTab = false;
    }

    private void SetPin(string url)
    {
        Options.Pin = url;
        foreach (var tab in _tabs) tab.State.StartupTab = url.Length > 0 && tab == ActiveTab;
        Options.PinProfile = url.Length == 0 ? null : ActiveTab.State.Profile;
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
        if (ActiveProfile == profile) return;
        // An imported account must never change the other tabs' accounts.
        bool individual = ActiveTab.State.Profile != null;
        if (individual) ActiveTab.State.Profile = profile == Options.Profile ? null : profile;
        else Options.Profile = profile;
        UpdateButtons();
        Changed?.Invoke();
        foreach (var tab in _tabs)
        {
            if (individual ? tab != ActiveTab : tab.State.Profile != null) continue;
            ReleaseView(tab);
            tab.RestorePosition = tab.State.ScrollX != 0 || tab.State.ScrollY != 0;
        }
        DisplayCurrent(true);
    }

    internal void SetSleeping(bool sleeping)
    {
        if (_disposed) return;
        _sleepRequested = sleeping;
        foreach (var tab in _tabs)
        {
            if (!sleeping && tab != ActiveTab && _session.SleepInactive) continue;
            SleepTab(tab, sleeping);
        }
    }

    private async void SleepTab(LiveTab tab, bool sleeping)
    {
        if (tab.State.RefreshRunning && sleeping) return;
        if (tab.Core is not { } core) return;
        try
        {
            if (!sleeping)
            {
                if (core.IsSuspended) core.Resume();
            }
            else if (tab.View?.IsVisible == false && !tab.Loading && !core.IsDocumentPlayingAudio && !core.IsSuspended)
            {
                if (await core.TrySuspendAsync() && core == tab.Core &&
                    (tab.State.RefreshRunning || (!tab.Owner._sleepRequested && (tab == tab.Owner.ActiveTab || !tab.Owner._session.SleepInactive))))
                    core.Resume();
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException)
        {
            // WebView2 can become visible or be disposed while suspension is pending.
        }
    }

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
        if (_tabs.Count > 1 || IsTabWindow)
            Item("Закрыть вкладку в панели", CloseInner, icon: "\uE711").InputGestureText = KeyHint("closeInner");
        if (_state.Count > 1 || Detached)
            Item(FocusText, () => FocusRequested?.Invoke(), icon: (string)Expand.Content).InputGestureText = KeyHint("expand");
        Item(IsTabWindow ? "Вернуть вкладки в сетку" : Detached ? "Вернуть панель в сетку" : "Вынести панель в отдельное окно",
            () => DetachRequested?.Invoke(), icon: "\uE8A7");
        if (IsPinned || Url.Length > 0)
        {
            Item(IsPinned ? "Открепить стартовую страницу" : "Закрепить при запуске", TogglePin,
                icon: "\uE718").InputGestureText = KeyHint("pin");
            if (IsPinned && !MatchesPin(ActiveTab))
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
        var profile = Item(ActiveTab.State.Profile != null ? "Профиль вкладки" : "Профиль", icon: "\uE77B");
        profile.InputGestureText = ActiveProfile == 0 ? "Общий" : ActiveProfile.ToString();
        foreach (int i in Enumerable.Range(0, 7))
            Item(i == 0 ? "Общий" : $"Профиль {i}", () => SwitchProfile(i), i == ActiveProfile, profile);
        var zoom = Item("Масштаб", icon: "\uE8A3");
        zoom.InputGestureText = $"{Percent}%";
        foreach (int level in ZoomLevels)
            Item($"{level}%", () => SetZoom(level / 100.0), Percent == level, zoom);
        Item(Options.Muted ? "Включить звук" : "Выключить звук", ToggleMute,
            icon: Options.Muted ? "\uE767" : "\uE74F").InputGestureText = KeyHint("mute");
        var timer = Item("Автообновление…", EditRefresh, icon: "\uE823");
        timer.IsEnabled = Url.Length > 0;
        timer.InputGestureText = ActiveTab.State.RefreshPaused ? "Пауза" : RefreshWindow.IntervalLabel(ActiveTab.State.RefreshSeconds);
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
