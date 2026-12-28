using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace L1Browser;

internal partial class SettingsWindow : Window
{
    private readonly BrowserSession _session;
    private readonly Action _apply;
    private readonly Func<BrowserSession, bool> _restore;
    private Hotkey? _editing;
    private bool _ready;

    private readonly UpdateSession _updates;
    private readonly Func<bool> _save;

    internal SettingsWindow(BrowserSession session, Action apply, Func<BrowserSession, bool> restore,
        Func<bool> save, UpdateSession updates, bool showUpdates = false)
    {
        _session = session;
        _apply = apply;
        _restore = restore;
        _save = save;
        _updates = updates;
        InitializeComponent();
        Version.Text = $"L1 Browser {ReleaseUpdater.VersionText}";
        Edition.Text = App.Portable ? "Portable" : App.Installed ? "MSI" : "EXE";
        ShowSection(showUpdates ? Pages.Children.IndexOf(UpdatesPage) : 0);
        Reload();
        _updates.Changed += RefreshUpdates;
        Closing += (_, e) => { if (_updates.CommitInProgress) e.Cancel = true; };
        Closed += (_, _) => { _updates.Changed -= RefreshUpdates; Token.Clear(); };
    }

    private void Reload()
    {
        _ready = false;
        AutoHide.IsChecked = _session.AutoHide;
        HideAddresses.IsChecked = _session.HideAddresses;
        SideButtons.IsChecked = _session.SideButtons;
        Sleep.IsChecked = _session.SleepInactive;
        Ads.IsChecked = _session.BlockAds;
        GoogleSearchSuggestions.IsChecked = _session.GoogleSearchSuggestions;
        Divider.Value = _session.DividerSize;
        ThicknessLabel.Text = $"{_session.DividerSize} px";
        Updates.IsChecked = _session.AutoUpdate;
        DeleteToken.IsEnabled = ReleaseUpdater.HasToken;
        TokenState.Text = DeleteToken.IsEnabled ? "Токен GitHub сохранён" : "Токен GitHub · необязательно";
        RefreshUpdates();
        DrawKeys();
        _ready = true;
    }

    private void ShowSection(int index)
    {
        _editing = null;
        Status.Text = "";
        Scroll.ScrollToTop();
        for (int i = 0; i < Sections.Children.Count; i++)
        {
            var tab = (Button)Sections.Children[i];
            tab.Background = i == index ? new SolidColorBrush(Color.FromRgb(36, 61, 58)) : Brushes.Transparent;
            tab.Foreground = i == index ? (Brush)FindResource("Mint") : Brushes.LightGray;
            Pages.Children[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }
        if (index == 1) DrawKeys();
    }

    private void Choose(object sender, RoutedEventArgs e) => ShowSection(Sections.Children.IndexOf((Button)sender));
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Option_Click(object sender, RoutedEventArgs e)
    {
        _session.AutoHide = AutoHide.IsChecked == true;
        _session.HideAddresses = HideAddresses.IsChecked == true;
        _session.SideButtons = SideButtons.IsChecked == true;
        _session.SleepInactive = Sleep.IsChecked == true;
        _session.BlockAds = Ads.IsChecked == true;
        _session.GoogleSearchSuggestions = GoogleSearchSuggestions.IsChecked == true;
        _session.AutoUpdate = Updates.IsChecked == true;
        _apply();
    }

    private void DividerChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_ready) return;
        _session.DividerSize = (int)e.NewValue;
        ThicknessLabel.Text = $"{_session.DividerSize} px";
        _apply();
    }

    private void DrawKeys()
    {
        KeyRows.Children.Clear();
        foreach (var binding in Hotkey.Defaults)
        {
            var row = new DockPanel { Margin = new(0, 0, 0, 5) };
            var button = new Button
            {
                Content = _editing == binding ? "Нажмите клавиши…" : binding.Display(_session),
                Style = (Style)FindResource("ControlButton"), Width = 166, Height = 29,
                Foreground = _editing == binding ? (Brush)FindResource("Mint") : Brushes.White
            };
            button.Click += (_, _) => { _editing = binding; Status.Text = ""; DrawKeys(); Focus(); };
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
            row.Children.Add(new TextBlock { Text = binding.Title, VerticalAlignment = VerticalAlignment.Center });
            KeyRows.Children.Add(row);
        }
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (_editing == null)
        {
            if (key == Key.Escape) Close();
            return;
        }
        e.Handled = true;
        if (key != Key.Escape)
        {
            if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift) return;
            if (!Hotkey.Assignable(key, Keyboard.Modifiers))
            {
                Status.Text = "Выберите свободное сочетание с Ctrl или Alt либо функциональную клавишу.";
                return;
            }
            string value = Hotkey.Name(key, Keyboard.Modifiers);
            var conflict = Hotkey.Defaults.FirstOrDefault(b => b != _editing && b.Display(_session) == value);
            if (conflict != null)
            {
                Status.Text = $"Уже занято командой «{conflict.Title}».";
                return;
            }
            _session.Keys[_editing.Id] = value;
            _apply();
        }
        _editing = null;
        DrawKeys();
        Status.Text = "";
    }

    private void ResetKeys(object sender, RoutedEventArgs e)
    {
        _editing = null;
        _session.Keys.Clear();
        DrawKeys();
        _apply();
        Status.Text = "Стандартные сочетания восстановлены.";
    }

    private void Export(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "JSON|*.json", FileName = $"L1-{DateTime.Now:yyyy-MM-dd}.json" };
        if (dialog.ShowDialog(this) != true) return;
        Status.Text = _session.Save(dialog.FileName) ? "Копия сохранена." : "Не удалось записать файл.";
    }

    private void Import(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "JSON|*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            BrowserSession data;
            using (var stream = File.OpenRead(dialog.FileName))
            {
                if (stream.Length > 16 * 1024 * 1024) throw new JsonException();
                data = BrowserSession.Read(stream, false);
            }
            if (MessageBox.Show(this, $"Заменить настройки и наборы, добавить вкладки из копии ({data.Tabs.Count})? Текущие вкладки останутся открыты.",
                "Восстановление", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            bool saved = _restore(data);
            Reload();
            Status.Text = saved ? "Копия загружена." : "Копия загружена, но записать сеанс на диск не удалось.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            Status.Text = "Не удалось прочитать копию L1 Browser.";
        }
    }

    private void SaveToken(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Token.Password)) { Status.Text = "Сначала введите токен."; return; }
        SetToken(Token.Password.Trim());
    }
    private void ForgetToken(object sender, RoutedEventArgs e) => SetToken("");
    private void SetToken(string value)
    {
        try
        {
            ReleaseUpdater.SaveToken(value);
            Token.Clear();
            _updates.CredentialsChanged();
            Reload();
            Status.Text = ReleaseUpdater.HasToken ? "Токен сохранён." : "Токен удалён.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            Status.Text = "Не удалось изменить токен. Проверьте ввод и доступ к папке профиля.";
        }
    }

    private async void CheckUpdates(object sender, RoutedEventArgs e)
    {
        Status.Text = "";
        await _updates.CheckAsync();
    }

    private void RefreshUpdates()
    {
        static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
        var release = _updates.Release;
        LatestVersion.Text = release?.Version.ToString() ?? "—";
        Published.Text = release?.Published.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—";
        LastCheck.Text = _updates.LastCheck?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "Не выполнялась";
        NotesPanel.Visibility = Show(release != null);
        ReleaseNotes.Text = string.IsNullOrWhiteSpace(release?.Notes) ? "Описание релиза отсутствует." : release.Notes;
        UpdateMessage.Text = _updates.Message;
        UpdateMessage.Foreground = _updates.Failed ? Brushes.LightSalmon : (Brush)FindResource("Mint");
        IsEnabled = !_updates.CommitInProgress;
        Credentials.IsEnabled = !_updates.Busy && !_updates.Ready && !_updates.Applied;
        Check.Visibility = Show(!_updates.Ready && !_updates.Applied && !_updates.Busy);
        Install.Visibility = Show(!_updates.Busy && !_updates.Applied);
        Install.IsEnabled = _updates.Available;
        Install.Content = _updates.Ready ? "Установить" : "Скачать и установить";
        Cancel.Visibility = Show(_updates.CanCancel);
        Rollback.Visibility = Show(_updates.CanRestore);
        DownloadProgress.Visibility = Show(_updates.Phase == UpdatePhase.Downloading);
        if (_updates.Phase == UpdatePhase.Downloading && release != null)
        {
            double percent = 100d * _updates.Received / release.Package.Size;
            Progress.Value = percent;
            ProgressText.Text = $"{percent:F0}%  ·  {_updates.Received / 1048576d:F1} из {release.Package.Size / 1048576d:F1} МБ";
        }
    }

    private void CancelUpdate(object sender, RoutedEventArgs e) => _updates.Cancel();
    private async void RollbackUpdate(object sender, RoutedEventArgs e) => await _updates.RestoreAsync();

    private async void InstallUpdate(object sender, RoutedEventArgs e)
    {
        Status.Text = "";
        if (!_updates.Ready) await _updates.DownloadAsync();
        if (!_updates.Ready || !IsActive || !UpdatesPage.IsVisible || _updates.Release is not { } release) return;
        bool msi = release.Kind == PackageKind.Msi;
        string question = msi
            ? "Сохранить сеанс, запустить Windows Installer и закрыть браузер? Сохраните данные в открытых формах."
            : "Заменить файл программы и сохранить резервную копию? Новая версия заработает после перезапуска.";
        if (MessageBox.Show(this, $"L1 Browser {release.Version}\n\n{question}", "Обновление L1 Browser",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (await _updates.InstallAsync(_save, start =>
            {
                using var process = System.Diagnostics.Process.Start(start) ?? throw new System.ComponentModel.Win32Exception();
            }) && msi)
            Application.Current.MainWindow?.Close();
    }
}
