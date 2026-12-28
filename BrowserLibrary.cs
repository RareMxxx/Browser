using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace L1Browser;

internal sealed record LibraryEntry(string Url, string Title, DateTimeOffset Saved)
{
    public string When => Saved.ToLocalTime().ToString("dd.MM.yyyy  HH:mm");
}

internal sealed class BrowserLibrary
{
    private const int HistoryLimit = 500;
    private readonly string _file = Path.Combine(App.DataFolder, "library.json");
    private readonly DispatcherTimer _write = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly Dictionary<string, List<WeakReference<CoreWebView2>>> _profiles = new();
    private bool _retryRead;
    private bool _preserveOriginal;
    private string? _backup;
    private LibraryWindow? _window;

    private sealed record SavedLibrary(List<LibraryEntry>? Bookmarks, List<LibraryEntry>? History);

    internal List<LibraryEntry> Bookmarks { get; } = [];
    internal List<LibraryEntry> History { get; } = [];
    internal ObservableCollection<LibraryDownload> Downloads { get; } = [];
    internal bool WriteFailed { get; private set; }
    internal string? StorageWarning => _retryRead ? "Библиотека недоступна. При сохранении браузер попробует прочитать её снова."
        : WriteFailed ? "Не удалось сохранить библиотеку. Проверьте права на папку L1Browser."
        : _preserveOriginal ? "Библиотека повреждена. При сохранении браузер оставит копию исходного файла."
        : _backup != null ? $"Копия повреждённой библиотеки сохранена рядом с library.json под именем {_backup}."
        : null;
    internal event Action? BookmarksChanged;

    internal BrowserLibrary()
    {
        try { Load(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _retryRead = true; }
        _write.Tick += (_, _) => Save();
        Application.Current.Exit += (_, _) =>
        {
            if (_write.IsEnabled || WriteFailed) Save();
            foreach (var item in Downloads) item.Detach();
        };
    }

    private void Load()
    {
        try
        {
            using var stream = File.OpenRead(_file);
            var data = JsonSerializer.Deserialize<SavedLibrary>(stream) ?? throw new JsonException();
            Merge(Bookmarks, data.Bookmarks);
            Merge(History, data.History);
            if (History.Count > HistoryLimit) History.RemoveRange(HistoryLimit, History.Count - HistoryLimit);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
        catch (JsonException) { _preserveOriginal = true; }

        // A locked file may become readable after the user has already added new entries.
        void Merge(List<LibraryEntry> current, List<LibraryEntry>? saved)
        {
            if (saved == null) { _preserveOriginal = true; return; }
            var seen = current.Select(row => row.Url).ToHashSet(StringComparer.Ordinal);
            foreach (var row in saved)
            {
                if (row?.Title == null || Address.WebUri(row.Url) == null) _preserveOriginal = true;
                else if (seen.Add(row.Url)) current.Add(row);
            }
        }
    }

    private void Save()
    {
        _write.Stop();
        string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool retry = _retryRead;
        try
        {
            Directory.CreateDirectory(App.DataFolder);
            if (retry)
            {
                Load();
                _retryRead = false;
            }
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, new SavedLibrary(Bookmarks, History));
                stream.Flush(flushToDisk: true);
            }
            if (_preserveOriginal)
            {
                string backup = Path.ChangeExtension(temporary, ".bak");
                File.Replace(temporary, _file, backup);
                _backup = Path.GetFileName(backup);
                _preserveOriginal = false;
            }
            else File.Move(temporary, _file, overwrite: true);
            WriteFailed = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            WriteFailed = true;
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
        if (retry && !_retryRead)
        {
            BookmarksChanged?.Invoke();
            _window?.RefreshPages();
        }
        _window?.UpdateSaveStatus();
    }

    internal bool IsBookmarked(string url) => Bookmarks.Any(entry => entry.Url == url);

    internal int AddBookmarks(IEnumerable<(string Url, string Title)> pages)
    {
        var seen = Bookmarks.Select(row => row.Url).ToHashSet(StringComparer.Ordinal);
        var additions = pages.Where(page => seen.Add(page.Url)).Select(page => Entry(page.Url, page.Title)).ToList();
        if (additions.Count == 0) return 0;
        Bookmarks.InsertRange(0, additions);
        Save();
        BookmarksChanged?.Invoke();
        _window?.RefreshPages();
        return additions.Count;
    }

    internal bool ToggleBookmark(string url, string title)
    {
        if (Address.WebUri(url) == null) return false;
        bool added = Bookmarks.RemoveAll(entry => entry.Url == url) == 0;
        if (added) Bookmarks.Insert(0, Entry(url, title));
        Save();
        BookmarksChanged?.Invoke();
        _window?.RefreshPages();
        return added;
    }

    private static LibraryEntry Entry(string url, string title)
    {
        string label = string.IsNullOrWhiteSpace(title) ? new Uri(url).Host : title.Trim();
        return new(url, label[..Math.Min(256, label.Length)], DateTimeOffset.UtcNow);
    }

    internal void Visit(string url, string title)
    {
        if (Address.WebUri(url) == null) return;
        // Auto-refreshing panels should never crowd other pages out of the list.
        History.RemoveAll(entry => entry.Url == url);
        History.Insert(0, Entry(url, title));
        if (History.Count > HistoryLimit) History.RemoveAt(HistoryLimit);
        _write.Start();
        _window?.RefreshPages();
    }

    internal void RemoveHistory(LibraryEntry? row)
    {
        if (row == null) History.Clear();
        else History.Remove(row);
        Save();
        _window?.RefreshPages();
    }

    internal void Attach(CoreWebView2 core)
    {
        string name = core.Profile.ProfileName;
        if (!_profiles.TryGetValue(name, out var views)) _profiles[name] = views = [];
        views.RemoveAll(item => !item.TryGetTarget(out _));
        if (views.Any(item => item.TryGetTarget(out var existing) && ReferenceEquals(existing, core))) return;
        views.Add(new(core));
        // Retain WebView2's own file prompts and safety dialogs.
        core.DownloadStarting += (_, e) => Downloads.Insert(0, new LibraryDownload(e.DownloadOperation));
    }

    internal IEnumerable<string> Profiles => _profiles.Keys.Where(name => Profile(name) != null).Order();

    internal CoreWebView2Profile? Profile(string name)
    {
        if (!_profiles.TryGetValue(name, out var views)) return null;
        foreach (var item in views)
        {
            if (!item.TryGetTarget(out var core)) continue;
            try { return core.Profile; }
            catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
        }
        return null;
    }

    internal void Show(int section, Action<string> open, CoreWebView2? core = null)
    {
        if (_window == null)
        {
            _window = new LibraryWindow(this) { Owner = Application.Current.MainWindow };
            _window.Closed += (_, _) => _window = null;
        }
        _window.Display(section, open, core?.Profile.ProfileName);
    }
}

internal sealed class LibraryDownload : INotifyPropertyChanged
{
    private CoreWebView2DownloadOperation? _operation;
    public string FilePath { get; private set; } = "";
    public string FileName => Path.GetFileName(FilePath);
    public string Status { get; private set; } = "";
    public bool CanPause { get; private set; }
    public bool CanResume { get; private set; }
    public bool Complete { get; private set; }
    public bool Active => CanPause || CanResume;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal LibraryDownload(CoreWebView2DownloadOperation operation)
    {
        _operation = operation;
        try
        {
            operation.BytesReceivedChanged += Update;
            operation.StateChanged += Update;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            Detach();
            Status = "Загрузка недоступна";
            return;
        }
        Update(null, EventArgs.Empty);
    }

    internal void Detach()
    {
        if (_operation is not { } op) return;
        _operation = null;
        // The controller may already be closing. Try both even if one removal fails.
        try { op.BytesReceivedChanged -= Update; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        try { op.StateChanged -= Update; }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    }

    private static string Size(double bytes) => bytes >= 1024 * 1024
        ? $"{bytes / 1048576d:N1} МБ" : $"{bytes / 1024d:N1} КБ";

    private void Update(object? sender, object args)
    {
        if (_operation is not { } op) return;
        try
        {
            FilePath = op.ResultFilePath;
            var state = op.State;
            CanPause = state == CoreWebView2DownloadState.InProgress;
            CanResume = state == CoreWebView2DownloadState.Interrupted && op.CanResume;
            Complete = state == CoreWebView2DownloadState.Completed;
            string received = Size(op.BytesReceived);
            string total = op.TotalBytesToReceive is ulong bytes && bytes > 0 ? $" из {Size(bytes)}" : "";
            Status = state switch
            {
                CoreWebView2DownloadState.Completed => $"Загружено · {received}",
                CoreWebView2DownloadState.InProgress => $"Загрузка · {received}{total}",
                _ when op.InterruptReason == CoreWebView2DownloadInterruptReason.UserPaused => $"Пауза · {received}{total}",
                _ when op.InterruptReason == CoreWebView2DownloadInterruptReason.UserCanceled => "Отменено",
                _ => $"Прервано · {received}{total}"
            };
            if (!Active) Detach();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            Detach();
            CanPause = CanResume = false;
            Status = "Загрузка недоступна";
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    internal void PauseOrResume()
    {
        if (CanResume) _operation?.Resume();
        else if (CanPause) _operation?.Pause();
    }

    internal void Cancel() => _operation?.Cancel();
}
