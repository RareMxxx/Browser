using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace L1Browser;

internal sealed class ExtensionEntry(CoreWebView2BrowserExtension extension)
{
    internal CoreWebView2BrowserExtension Extension { get; } = extension;
    public string Name { get; } = extension.Name;
    public string Id { get; } = extension.Id;
    public string Status { get; } = extension.IsEnabled ? "Включено" : "Выключено";
    public string Action { get; } = extension.IsEnabled ? "Выключить" : "Включить";
}

internal partial class LibraryWindow : Window
{
    private readonly BrowserLibrary _library;
    private int _section;
    private string? _profile;
    private int _request;
    private Action<string> _open = null!;

    internal LibraryWindow(BrowserLibrary library)
    {
        _library = library;
        InitializeComponent();
        _library.Downloads.CollectionChanged += DownloadsChanged;
        Closed += (_, _) =>
        {
            ++_request;
            _library.Downloads.CollectionChanged -= DownloadsChanged;
        };
    }

    internal void Display(int section, Action<string> open, string? profile)
    {
        _open = open;
        _profile = profile;
        UpdateSaveStatus();
        ChangeSection(section);
        Show();
        Activate();
    }

    internal void UpdateSaveStatus()
    {
        Warning.Text = _library.StorageWarning ?? "";
        Warning.Visibility = Warning.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void SelectSection(object sender, RoutedEventArgs e) => ChangeSection(Tabs.Children.IndexOf((Button)sender));

    private void ChangeSection(int section)
    {
        _section = section;
        ++_request;
        for (int i = 0; i < Tabs.Children.Count; ++i)
        {
            var tab = (Button)Tabs.Children[i];
            tab.Background = i == section ? new SolidColorBrush(Color.FromRgb(37, 61, 59)) : Brushes.Transparent;
            tab.Foreground = i == section ? (Brush)FindResource("Mint") : Brushes.LightGray;
        }
        Query.Clear();
        PageTools.Visibility = section < 2 ? Visibility.Visible : Visibility.Collapsed;
        Import.Visibility = section == 0 ? Visibility.Visible : Visibility.Collapsed;
        Clear.Visibility = section == 1 ? Visibility.Visible : Visibility.Collapsed;
        DownloadTools.Visibility = section == 2 ? Visibility.Visible : Visibility.Collapsed;
        ExtensionTools.Visibility = section == 3 ? Visibility.Visible : Visibility.Collapsed;
        if (section < 2) RefreshPages();
        else if (section == 2)
        {
            Rows.ItemsSource = _library.Downloads;
            DownloadsChanged(null, null);
        }
        else RefreshExtensions();
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control && _section < 2)
        {
            Query.Focus();
            Query.SelectAll();
        }
        else if (e.Key == Key.Enter && Query.IsKeyboardFocused && Rows.Items.Count > 0) Open((LibraryEntry)Rows.Items[0]);
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is ListBoxItem { DataContext: LibraryEntry row }) Open(row);
        else return;
        e.Handled = true;
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void QueryChanged(object sender, TextChangedEventArgs e) => RefreshPages();

    internal void RefreshPages()
    {
        if (_section >= 2) return;
        bool history = _section == 1;
        string filter = Query.Text.Trim();
        Placeholder.Visibility = Query.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        Clear.IsEnabled = _library.History.Count != 0;
        Rows.ItemsSource = (history ? _library.History : _library.Bookmarks).Where(row =>
            row.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            row.Url.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToList();
        Empty.Text = Rows.Items.Count > 0 ? "" : filter.Length > 0 ? "Совпадений нет" :
            history ? "История пока пуста" : "Откройте страницу и нажмите Ctrl+D, чтобы добавить закладку.";
    }

    private static LibraryEntry Entry(object sender) => (LibraryEntry)((FrameworkElement)sender).DataContext;
    private void Open_Click(object sender, RoutedEventArgs e) => Open(Entry(sender));
    private void OpenPage(object sender, MouseButtonEventArgs e) => Open(Entry(sender));

    private void Open(LibraryEntry entry)
    {
        Close();
        _open(entry.Url);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        var entry = Entry(sender);
        if (_section == 0) _library.ToggleBookmark(entry.Url, entry.Title);
        else _library.RemoveHistory(entry);
    }

    private void ClearHistory(object sender, RoutedEventArgs e)
    {
        if (Confirm("Очистить историю посещений L1 Browser для всех профилей?"))
            _library.RemoveHistory(null);
    }

    private async void ImportBookmarks(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "Закладки Chrome или Edge",
            Filter = "Закладки (HTML, JSON, Bookmarks)|*.html;*.htm;*.json;Bookmarks|Все файлы|*.*"
        };
        if (picker.ShowDialog(this) != true) return;
        Import.IsEnabled = false;
        try
        {
            string file = picker.FileName;
            var pages = await Task.Run(() => BrowserImport.Read(file));
            if (!IsVisible) return;
            int added = _library.AddBookmarks(pages);
            if (_section == 0) Query.Clear();
            string result = pages.Count == 0 ? "В файле нет закладок HTTP или HTTPS." :
                added == 0 ? "Все закладки уже есть в библиотеке." : $"Добавлено закладок — {added}.";
            MessageBox.Show(this, result, "Импорт закладок", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (InvalidDataException ex) { if (IsVisible) Error(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            if (IsVisible) Error("Не удалось прочитать файл. Выберите экспорт закладок HTML или файл Bookmarks.");
        }
        finally { Import.IsEnabled = true; }
    }

    private void DownloadsChanged(object? sender, NotifyCollectionChangedEventArgs? args)
    {
        if (_section == 2) Empty.Text = _library.Downloads.Count == 0 ? "В этом сеансе пока нет загрузок" : "";
    }

    private void ClearDownloads(object sender, RoutedEventArgs e)
    {
        foreach (var item in _library.Downloads.Where(item => !item.Active).ToList()) _library.Downloads.Remove(item);
    }

    private void PauseDownload(object sender, RoutedEventArgs e) => DownloadAction(sender, item => item.PauseOrResume());
    private void CancelDownload(object sender, RoutedEventArgs e) => DownloadAction(sender, item => item.Cancel());

    private void ShowFile(object sender, RoutedEventArgs e) => DownloadAction(sender, item =>
    {
        if (!File.Exists(item.FilePath)) { Error("Файл перемещён или удалён."); return; }
        var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        explorer.ArgumentList.Add("/select,");
        explorer.ArgumentList.Add(item.FilePath);
        Process.Start(explorer);
    });

    private void DownloadAction(object sender, Action<LibraryDownload> action)
    {
        try { action((LibraryDownload)((Button)sender).DataContext); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or Win32Exception)
        {
            Error("Не удалось выполнить действие с загрузкой.");
        }
    }

    private static string ProfileLabel(string? name)
    {
        if (name == null) return "Выбрать профиль";
        if (name.Equals("Default", StringComparison.OrdinalIgnoreCase)) return "Общий";
        return "Профиль " + name.Replace("L1-", "", StringComparison.OrdinalIgnoreCase);
    }

    private void ChooseProfile(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = ProfileChoice };
        foreach (string name in _library.Profiles)
        {
            var item = new MenuItem { Header = ProfileLabel(name), IsChecked = name == _profile };
            item.Click += (_, _) => { _profile = name; RefreshExtensions(); };
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) RefreshExtensions();
        else menu.IsOpen = true;
    }

    private async void RefreshExtensions()
    {
        int request = ++_request;
        Rows.ItemsSource = null;
        var profiles = _library.Profiles.ToList();
        if (_profile == null && profiles.Count == 1) _profile = profiles[0];
        ProfileChoice.Content = $"{ProfileLabel(_profile)}  ▾";
        var profile = _profile == null ? null : _library.Profile(_profile);
        Install.IsEnabled = profile != null;
        if (profile == null)
        {
            Empty.Text = profiles.Count == 0 ? "Откройте сайт в нужном профиле и выберите его в списке." : "Выберите открытый профиль.";
            return;
        }
        Empty.Text = "Загружаем список…";
        try
        {
            var extensions = await profile.GetBrowserExtensionsAsync();
            if (request != _request) return;
            Rows.ItemsSource = extensions.Select(ext => new ExtensionEntry(ext)).ToList();
            Empty.Text = Rows.Items.Count > 0 ? "" : "В этом профиле нет расширений";
        }
        catch (Exception ex) when (ExtensionFailure(ex))
        {
            if (request == _request) Empty.Text = "Список расширений недоступен. Проверьте, что профиль открыт.";
        }
    }

    private void InstallExtension(object sender, RoutedEventArgs e)
    {
        if (_profile == null || _library.Profile(_profile) is not { } profile) { RefreshExtensions(); return; }
        var picker = new OpenFolderDialog { Title = "Выберите папку распакованного расширения с manifest.json" };
        if (picker.ShowDialog(this) != true) return;
        if (!File.Exists(Path.Combine(picker.FolderName, "manifest.json")))
        {
            Error("В этой папке нет manifest.json.");
            return;
        }
        if (Confirm($"Установить расширение в «{ProfileLabel(_profile)}»? Оно запустится сразу. Оставьте папку на месте.\n\n{picker.FolderName}"))
            ChangeExtension(() => profile.AddBrowserExtensionAsync(picker.FolderName));
    }

    private void ToggleExtension(object sender, RoutedEventArgs e)
    {
        var row = (ExtensionEntry)((Button)sender).DataContext;
        ChangeExtension(() => row.Extension.EnableAsync(!row.Extension.IsEnabled));
    }

    private void RemoveExtension(object sender, RoutedEventArgs e)
    {
        var row = (ExtensionEntry)((Button)sender).DataContext;
        if (Confirm($"Удалить «{row.Name}» из профиля?")) ChangeExtension(() => row.Extension.RemoveAsync());
    }

    private static bool ExtensionFailure(Exception ex) =>
        ex is COMException or InvalidOperationException or NotSupportedException or IOException or
              UnauthorizedAccessException or ArgumentException or NotImplementedException;

    private async void ChangeExtension(Func<Task> action)
    {
        ExtensionTools.IsEnabled = Rows.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) when (ExtensionFailure(ex))
        {
            if (IsVisible) Error("WebView2 не смог изменить расширение. Проверьте папку, совместимость и профиль.");
        }
        finally
        {
            ExtensionTools.IsEnabled = Rows.IsEnabled = true;
            if (IsVisible && _section == 3) RefreshExtensions();
        }
    }

    private bool Confirm(string message) => MessageBox.Show(this, message, "L1 Browser", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void Error(string message) => MessageBox.Show(this, message, "L1 Browser", MessageBoxButton.OK, MessageBoxImage.Information);
}
