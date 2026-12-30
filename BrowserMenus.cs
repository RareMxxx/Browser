using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace L1Browser;

public partial class MainWindow
{
    private ContextMenu? _menu;
    private static Geometry LayoutIcon(int count) => Geometry.Parse("M0,0H18V14H0Z " + (count switch
    {
        1 => "",
        2 => "M9,0V14",
        3 => "M9,0V14 M9,7H18",
        6 => "M6,0V14 M12,0V14 M0,7H18",
        _ => "M9,0V14 M0,7H18"
    }));

    private void UpdateDiagram()
    {
        if (Tabs.SelectedItem is not WorkspaceState state || !_loaded.TryGetValue(state, out var view)) return;
        if (Diagram.Tag is not int count || count != state.Count)
        {
            Diagram.Tag = state.Count;
            Diagram.Data = LayoutIcon(state.Count);
        }
        RestorePane.Visibility = view.IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        LockSymbol.Visibility = state.Locked ? Visibility.Visible : Visibility.Collapsed;
    }

    private static MenuItem Item(string title, Action action, string shortcut = "", bool? check = null, string? icon = null)
    {
        var item = new MenuItem { Header = title, InputGestureText = shortcut, IsCheckable = check.HasValue, IsChecked = check == true };
        if (icon != null)
            item.Icon = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Text = icon, FontSize = 14 };
        item.Click += (_, _) => action();
        return item;
    }

    private void ShowMenu(Button target, ContextMenu menu)
    {
        if (_menu != null) _menu.IsOpen = false;
        _menu = menu;
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Bottom;
        menu.HorizontalOffset = target.ActualWidth - menu.MinWidth;
        menu.VerticalOffset = 5;
        menu.Closed += (_, _) =>
        {
            if (_menu == menu) _menu = null;
            _hideAfter = DateTime.UtcNow.AddMilliseconds(800);
        };
        menu.IsOpen = true;
    }

    private void Layout_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { MinWidth = 240 };
        var state = CurrentState;
        foreach (int count in new[] { 1, 2, 3, 4, 6 })
        {
            string title = count switch { 1 => "Одна панель", 6 => "6 панелей", _ => $"{count} панели" };
            var item = Item(title, () => Current.ChangeCount(count));
            item.Icon = new System.Windows.Shapes.Path
            {
                Data = LayoutIcon(count), StrokeThickness = 1.2,
                Stroke = state.Count == count ? (Brush)FindResource("Mint") : Brushes.LightGray
            };
            if (state.Count == count) item.Foreground = (Brush)FindResource("Mint");
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var equal = Item("Выровнять панели", Current.Equalize, icon: "\uECA5");
        equal.IsEnabled = state.Count > 1 && !state.Locked;
        menu.Items.Add(equal);
        menu.Items.Add(Item("Закрепить размеры", Current.ToggleLock, check: state.Locked));
        menu.Items.Add(Item("Синхронная прокрутка", () =>
        {
            state.SyncScroll = !state.SyncScroll;
            Current.RefreshSettings();
            SaveSoon();
        }, check: state.SyncScroll));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Сохранить раскладку…", () => SaveLayout(false), icon: "\uE74E"));
        menu.Items.Add(Item("Сохранить набор с сайтами…", () => SaveLayout(true), icon: "\uE8B7"));
        if (_session.Worksets.Count > 0)
        {
            var open = new MenuItem { Header = "Открыть набор в новой вкладке" };
            var forget = new MenuItem { Header = "Удалить набор" };
            foreach (var set in _session.Worksets)
            {
                open.Items.Add(Item(set.Name, () => AddTab(restored: set.Snapshot())));
                forget.Items.Add(Item(set.Name, () => { _session.Worksets.Remove(set); SaveSoon(); }));
            }
            menu.Items.Add(open);
            menu.Items.Add(forget);
        }
        if (_session.Layouts.Count > 0)
        {
            var apply = new MenuItem { Header = "Мои раскладки" };
            var remove = new MenuItem { Header = "Удалить раскладку" };
            foreach (var preset in _session.Layouts)
            {
                apply.Items.Add(Item(preset.Name, () =>
                {
                    state.CopyLayout(preset);
                    Current.ApplyLayout();
                }, $"{preset.Count}"));
                remove.Items.Add(Item(preset.Name, () =>
                {
                    _session.Layouts.Remove(preset);
                    SaveSoon();
                }));
            }
            menu.Items.Add(apply);
            menu.Items.Add(remove);
        }
        ShowMenu(LayoutButton, menu);
    }

    private void SaveLayout(bool includeSites)
    {
        var input = new TextBox { Text = CurrentState.Name, MaxLength = 36, Height = 34, Padding = new Thickness(8, 0, 8, 0),
                                  Background = new SolidColorBrush(Color.FromRgb(43, 51, 65)) };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(new TextBlock { Text = includeSites ? "Название рабочего набора" : "Название раскладки", Margin = new Thickness(0, 0, 0, 8), FontSize = 14 });
        panel.Children.Add(input);
        var button = new Button { IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0),
                                  MinWidth = 106, Foreground = (Brush)FindResource("Mint"),
                                  Background = new SolidColorBrush(Color.FromRgb(34, 53, 53)) };
        button.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        panel.Children.Add(button);
        var dialog = new Window
        {
            Owner = this, Title = includeSites ? "Сохранить набор" : "Сохранить раскладку", Width = 350, SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Content = panel,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Background, Foreground = Foreground
        };
        dialog.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        LayoutPreset? Existing() => (includeSites ? _session.Worksets.Cast<LayoutPreset>() : _session.Layouts)
            .FirstOrDefault(p => p.Name.Equals(input.Text.Trim(), StringComparison.OrdinalIgnoreCase));
        void Update()
        {
            button.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
            button.Content = Existing() is null ? "Сохранить" : "Заменить";
        }
        Update();
        input.TextChanged += (_, _) => Update();
        dialog.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        dialog.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) dialog.Close(); };
        button.Click += (_, _) => dialog.DialogResult = true;
        if (dialog.ShowDialog() != true) return;
        var preset = Existing();
        if (includeSites)
        {
            var saved = CurrentState.Snapshot();
            saved.Name = input.Text.Trim();
            saved.FollowPageTitle = false;
            if (preset is WorkspaceState old) _session.Worksets.Remove(old);
            _session.Worksets.Add(saved);
            SaveSoon();
            return;
        }
        if (preset == null) _session.Layouts.Add(preset = new LayoutPreset { Name = input.Text.Trim() });
        preset.CopyLayout(CurrentState);
        SaveSoon();
    }

    private void RestorePane_Click(object sender, RoutedEventArgs e) => Current.ToggleFocus();
    private void More_Click(object sender, RoutedEventArgs e) => OpenMore();
    private void ShowLibrary(int section) => _library.Show(section, url => Current.Active.Open(url), Current.Active.Core);

    private void OpenMore()
    {
        if (HideChrome)
        {
            _revealed = true;
            UpdateBars();
            Caption.UpdateLayout();
        }
        var menu = new ContextMenu { MinWidth = 266 };
        menu.Items.Add(Item("Закладки", () => ShowLibrary(0), ShortcutName("bookmarks"), icon: "\uE734"));
        menu.Items.Add(Item("История", () => ShowLibrary(1), ShortcutName("history"), icon: "\uE81C"));
        menu.Items.Add(Item("Загрузки", () => ShowLibrary(2), ShortcutName("downloads"), icon: "\uE896"));
        menu.Items.Add(Item("Расширения", () => ShowLibrary(3), icon: "\uEA86"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("ИИ-ассистент", () => ToggleAnalysis(Current.Active), ShortcutName("analysis"), icon: "\uE8A5"));
        menu.Items.Add(Item("Блокнот", ShowNotebook, NotebookShortcut, icon: "\uE70B"));
        menu.Items.Add(Item("Память панелей", () => BrowserUtilities.Monitor(MonitorSources), icon: "\uE9D9"));
        menu.Items.Add(Item(_session.HideAddresses ? "Показать адресные строки" : "Скрыть адресные строки",
            ToggleAddresses, ShortcutName("bars"), icon: _session.HideAddresses ? "\uED1A" : "\uE7B3"));
        menu.Items.Add(Item("Скрывать интерфейс", ToggleAutoHide, ShortcutName("hide"), _session.AutoHide));
        menu.Items.Add(Item("Усыплять скрытые панели", () =>
        {
            _session.SleepInactive = !_session.SleepInactive;
            foreach (var view in _loaded.Values) view.RefreshSleep();
            SaveSoon();
        }, check: _session.SleepInactive));
        menu.Items.Add(Item("Блокировать рекламу", ToggleBlock, check: _session.BlockAds));
        if (_session.AllowedSites.Count > 0)
        {
            var exceptions = new MenuItem { Header = "Исключения блокировщика", ToolTip = "Нажмите на сайт, чтобы убрать исключение" };
            foreach (var host in _session.AllowedSites.Order())
                exceptions.Items.Add(Item(host, () => { _session.AllowedSites.Remove(host); SaveSoon(); }, "Убрать"));
            menu.Items.Add(exceptions);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Настройки", OpenSettings, ShortcutName("settings"), icon: "\uE713"));
        ShowMenu(More, menu);
    }

    private void ToggleAutoHide()
    {
        _session.AutoHide = !_session.AutoHide;
        _revealed = false;
        UpdateBars();
        SaveSoon();
    }

    private void Shield_Click(object sender, RoutedEventArgs e) => ToggleBlock();
    private void UpdateShield()
    {
        ShieldCheck.Visibility = _session.BlockAds ? Visibility.Visible : Visibility.Collapsed;
        Shield.Foreground = _session.BlockAds ? (Brush)FindResource("Mint") : Brushes.LightGray;
        Shield.ToolTip = _session.BlockAds
            ? "Блокировка рекламы включена. Исключения — в меню панели"
            : "Включить блокировку рекламы";
    }

    private void ToggleBlock()
    {
        _session.BlockAds = !_session.BlockAds;
        foreach (var pane in _loaded.Values.SelectMany(view => view.Panes)) pane.RefreshAdBlock();
        UpdateShield();
        SaveSoon();
    }
}
