using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace L1Browser;

internal sealed class NotebookEntry : INotifyPropertyChanged
{
    [JsonRequired] public Guid Id { get; init; } = Guid.NewGuid();
    [JsonRequired] public Guid Parent { get; init; }
    [JsonRequired] public bool Folder { get; init; }
    [JsonRequired] public string Text { get; set; } = "";
    public bool Collapsed { get; set; }

    [JsonRequired]
    public string Name
    {
        get;
        set
        {
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Name)));
        }
    } = "";

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class Notebook
{
    [JsonRequired] public int Version { get; init; } = 1;
    [JsonRequired] public List<NotebookEntry> Entries { get; init; } = [];
    public Guid Selected { get; set; }

    internal NotebookEntry? Find(Guid id) => Entries.Find(item => item.Id == id);

    internal NotebookEntry Add(Guid parent, bool folder)
    {
        var names = Entries.Where(item => item.Parent == parent).Select(item => item.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        string label = folder ? "Новая папка" : "Новая заметка";
        string name = label;
        for (int i = 2; names.Contains(name); i++) name = $"{label} {i}";
        var entry = new NotebookEntry { Parent = parent, Folder = folder, Name = name };
        Entries.Add(entry);
        Reveal(entry);
        return entry;
    }

    internal void Reveal(NotebookEntry entry)
    {
        for (var folder = Find(entry.Parent); folder != null; folder = Find(folder.Parent))
            folder.Collapsed = false;
    }

    internal IEnumerable<(NotebookEntry Entry, int Depth)> Rows(string query = "", Guid root = default,
        bool includeCollapsed = false)
    {
        var children = Entries.OrderByDescending(item => item.Folder).Reverse().ToLookup(item => item.Parent);
        var pending = new Stack<(NotebookEntry Entry, int Depth)>();
        foreach (var child in children[root]) pending.Push((child, 0));
        while (pending.TryPop(out var row))
        {
            var entry = row.Entry;
            if (entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || entry.Text.Contains(query, StringComparison.OrdinalIgnoreCase))
                yield return row;
            if (entry.Folder && (!entry.Collapsed || includeCollapsed || query.Length != 0))
                foreach (var child in children[entry.Id]) pending.Push((child, row.Depth + 1));
        }
    }

    internal HashSet<Guid> Branch(NotebookEntry entry)
    {
        var ids = Rows(root: entry.Id, includeCollapsed: true).Select(row => row.Entry.Id).ToHashSet();
        ids.Add(entry.Id);
        return ids;
    }

    internal void Validate()
    {
        if (Version != 1 || Entries == null) throw new JsonException();
        var ids = new HashSet<Guid>();
        foreach (var item in Entries)
            if (item == null || item.Id == Guid.Empty || !ids.Add(item.Id)
                || string.IsNullOrWhiteSpace(item.Name) || item.Text == null || item.Folder && item.Text.Length != 0)
                throw new JsonException();

        // With unique IDs a cycle, an orphan or a child of a note cannot be reached from the root.
        if (Rows(includeCollapsed: true).Count() != Entries.Count) throw new JsonException();
    }
}

internal sealed class NotebookStore(string directory)
{
    private readonly string _file = Path.Combine(directory, "notebook.json");
    private string Backup => _file + ".bak";
    private byte[]? _original;
    private bool _damaged;
    public bool ReadOnly { get; private set; }
    public string? Notice { get; private set; }

    private static byte[]? Read(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    private static Notebook? Parse(byte[]? bytes)
    {
        if (bytes == null) return null;
        try
        {
            var book = JsonSerializer.Deserialize<Notebook>(bytes);
            book?.Validate();
            return book;
        }
        catch (JsonException) { return null; }
    }

    internal Notebook Load()
    {
        try
        {
            _original = Read(_file);
            if (Parse(_original) is { } book) return book;
            _damaged = _original != null;
            var backup = Read(Backup);
            if (Parse(backup) is { } restored)
            {
                Notice = "Открыта резервная копия. Проверьте заметки перед изменением.";
                return restored;
            }
            if (!_damaged && backup == null) return new();
            Notice = "Не удалось восстановить заметки. Файлы блокнота сохранены без изменений.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = "Не удалось прочитать блокнот. Проверьте доступ и откройте его снова.";
        }
        ReadOnly = true;
        return new();
    }

    internal bool Save(Notebook book)
    {
        if (ReadOnly) return false;
        string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            book.Validate();
            Directory.CreateDirectory(directory);
            var contents = JsonSerializer.SerializeToUtf8Bytes(book);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(contents);
                stream.Flush(flushToDisk: true);
            }

            // Do not write over a notebook that changed outside this window.
            var current = Read(_file);
            if (_original == null ? current != null : current == null || !current.AsSpan().SequenceEqual(_original))
                return false;

            string preserved = Path.ChangeExtension(temporary, ".damaged");
            if (_original == null)
            {
                if (Read(Backup) == null) File.Copy(temporary, Backup);
                File.Move(temporary, _file);
            }
            else if (_damaged)
                File.Replace(temporary, _file, preserved);
            else
            {
                if (Read(Backup) is { } backup && Parse(backup) == null) File.Move(Backup, preserved);
                File.Replace(temporary, _file, Backup);
            }

            _original = contents;
            _damaged = false;
            Notice = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
