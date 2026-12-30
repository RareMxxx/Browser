using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace L1Browser;

public partial class NotebookWindow : Window
{
    private sealed record Row(NotebookEntry Entry, int Depth, bool Search)
    {
        public Thickness Indent => new(Search ? 2 : Math.Min(Depth, 6) * 13, 0, 0, 0);
        public string Arrow => !Entry.Folder || Search ? "" : Entry.Collapsed ? "\uE76C" : "\uE70D";
        public int ArrowWidth => Search || !Entry.Folder ? 0 : 17;
        public string Icon => Entry.Folder ? "\uE8B7" : "\uE8A5";
    }

    private readonly NotebookStore _store = new(App.DataFolder);
    private readonly Notebook _book;
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private readonly DispatcherTimer _copied = new() { Interval = TimeSpan.FromMilliseconds(1400) };
    private NotebookEntry? _active;
    private bool _refreshing, _dirty, _docked, _narrow, _browsing;
    private TextBox? _lastEditor;
    internal bool ToggleShortcutEnabled
    {
        get;
        set
        {
            field = value;
            Minimize.ToolTip = value ? "Свернуть (Ctrl+Alt+N)" : "Свернуть";
        }
    } = true;

    internal event Action? DockRequested;
    internal event Action? DismissRequested;
    internal WindowState RestoreState { get; private set; } = WindowState.Normal;

    public NotebookWindow()
    {
        _book = _store.Load();
        InitializeComponent();
        ConnectSpelling();
        Surface.GotKeyboardFocus += (_, e) =>
        {
            if (e.NewFocus is TextBox field) _lastEditor = field;
        };
        _save.Tick += (_, _) => TryFlush();
        _copied.Tick += (_, _) => ResetCopy();
        AddFolder.IsEnabled = AddNote.IsEnabled = !_store.ReadOnly;
        Tree.ContextMenu!.IsEnabled = !_store.ReadOnly;
        Status.Text = _store.ReadOnly ? "Недоступен" : "На этом компьютере";
        Notify(_store.Notice);
        ShowEntry(_book.Find(_book.Selected));
        RefreshTree();
    }

    internal FrameworkElement DetachEditor()
    {
        Content = null;
        _docked = true;
        SetMode();
        return Surface;
    }

    internal void AttachEditor(FrameworkElement content)
    {
        _docked = false;
        Content = content;
        SetMode();
    }

    private void SetMode()
    {
        DockIcon.Text = _docked ? "\uE8A7" : "\uE8A9";
        DockLabel.Text = _docked ? "В отдельное окно" : "В панель";
        Dock.ToolTip = DockLabel.Text;
        Pin.Visibility = Minimize.Visibility = Zoom.Visibility = _docked ? Visibility.Collapsed : Visibility.Visible;
        ArrangeEditor();
    }

    internal void FocusEditor()
    {
        if (_lastEditor is { IsVisible: true }) _lastEditor.Focus();
        else if (Editor.IsVisible) Editor.Focus();
        else if (Search.IsVisible) Search.Focus();
        else Start.Focus();
    }

    private void ResizeEditor(object sender, SizeChangedEventArgs e) => ArrangeEditor();

    private void ArrangeEditor()
    {
        bool narrow = _docked && Surface.ActualWidth < 540;
        if (narrow != _narrow)
        {
            _narrow = narrow;
            _browsing = narrow && _active == null && _book.Entries.Count > 0;
            ArrangeTree();
        }
        bool compact = narrow || _docked && Surface.ActualHeight < 360;
        bool shortPanel = _docked && Surface.ActualHeight < 328;
        Shell.Margin = compact ? new(6, 0, 6, 6) : new(12, 0, 12, 12);
        Bar.Height = compact ? 38 : 48;
        AppIcon.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        DockLabel.Visibility = Surface.ActualWidth < 410 ? Visibility.Collapsed : Visibility.Visible;
        Paper.Padding = compact ? new(10, 4, 10, 8) : new(18, 12, 18, 14);
        NameEditor.FontSize = compact ? 18 : 22;
        NameEditor.Height = compact ? 28 : 35;
        Heading.Margin = new(0, 0, 0, compact ? 4 : 12);
        Footer.Margin = Footer.Padding = new(0, compact ? 5 : 12, 0, 0);
        Badge.Visibility = shortPanel ? Visibility.Collapsed : Visibility.Visible;
        WelcomeHint.Visibility = _docked && Surface.ActualHeight < 272 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ArrangeTree()
    {
        Browse.Visibility = _narrow ? Visibility.Visible : Visibility.Collapsed;
        Browse.ToolTip = _browsing ? "Перейти к заметке" : "Показать папки и заметки";
        Browse.Content = _browsing ? "\uE72B" : "\uE700";
        Sidebar.Visibility = !_narrow || _browsing ? Visibility.Visible : Visibility.Collapsed;
        Paper.Visibility = !_narrow || !_browsing ? Visibility.Visible : Visibility.Collapsed;
        Splitter.Visibility = _narrow ? Visibility.Collapsed : Visibility.Visible;
        TreeColumn.MinWidth = _narrow ? 0 : 194;
        EditorColumn.MinWidth = _narrow ? 0 : 304;
        TreeColumn.Width = _narrow ? new(_browsing ? 1 : 0, GridUnitType.Star) : new(29, GridUnitType.Star);
        Gap.Width = new(_narrow ? 0 : 12);
        EditorColumn.Width = _narrow ? new(_browsing ? 0 : 1, GridUnitType.Star) : new(71, GridUnitType.Star);
    }

    private void DisplayTree(bool browse)
    {
        if (!_narrow || browse == _browsing) return;
        _browsing = browse;
        ArrangeTree();
    }

    private void ToggleTree(object sender, RoutedEventArgs e)
    {
        DisplayTree(!_browsing);
        if (_browsing) FocusRow();
        else FocusEditor();
    }

    private void Notify(string? warning)
    {
        Warning.Text = warning ?? "";
        Alert.Visibility = warning == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Changed()
    {
        _dirty = true;
        Status.Text = "Сохранение…";
        // Keep saving even during uninterrupted typing.
        if (!_save.IsEnabled) _save.Start();
    }

    internal bool TryFlush()
    {
        _save.Stop();
        if (!_dirty) return true;
        if (!_store.Save(_book))
        {
            Status.Text = "Не сохранено";
            Notify("Не удалось записать заметки. Проверьте доступ к notebook.json и нажмите Ctrl+S. Скопируйте важный текст перед выходом.");
            return false;
        }
        _dirty = false;
        Status.Text = "Сохранено";
        Notify(_store.Notice);
        return true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!TryFlush()) e.Cancel = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        StopSpelling();
        _save.Stop();
        _copied.Stop();
        base.OnClosed(e);
    }

    private void RefreshTree()
    {
        _refreshing = true;
        string query = Search.Text.Trim();
        var rows = _book.Rows(query).Select(row => new Row(row.Entry, row.Depth, query.Length > 0)).ToList();
        Tree.ItemsSource = rows;
        Tree.SelectedItem = rows.Find(row => row.Entry == _active);
        if (Tree.SelectedItem != null) Tree.ScrollIntoView(Tree.SelectedItem);
        NoResults.Text = rows.Count != 0 ? "" : query.Length != 0 ? "Совпадений нет" :
            _store.ReadOnly ? "" : "Здесь появятся ваши папки и заметки";
        _refreshing = false;
    }

    private void ShowEntry(NotebookEntry? entry)
    {
        ResetSpelling();
        _active = entry;
        var id = entry?.Id ?? Guid.Empty;
        if (_book.Selected != id)
        {
            _book.Selected = id;
            if (!_store.ReadOnly) Changed();
        }

        bool note = entry is { Folder: false };
        _refreshing = true;
        Heading.Visibility = entry == null ? Visibility.Collapsed : Visibility.Visible;
        Note.Visibility = note ? Visibility.Visible : Visibility.Collapsed;
        Welcome.Visibility = note ? Visibility.Collapsed : Visibility.Visible;
        Start.Visibility = _store.ReadOnly ? Visibility.Collapsed : Visibility.Visible;
        var names = new Stack<string>();
        for (var folder = _book.Find(entry?.Parent ?? Guid.Empty); folder != null; folder = _book.Find(folder.Parent))
            names.Push(folder.Name);
        Location.Text = names.Count == 0 ? "Все заметки" : string.Join("  /  ", names);

        _lastEditor = null;
        NameEditor.IsUndoEnabled = Editor.IsUndoEnabled = false;
        NameEditor.Text = entry?.Name ?? "";
        Editor.Text = entry?.Text ?? "";
        NameEditor.IsUndoEnabled = Editor.IsUndoEnabled = true;
        NameEditor.CaretIndex = Editor.CaretIndex = 0;
        Editor.ScrollToHome();
        if (!note)
        {
            bool hasChildren = _book.Entries.Any(item => item.Parent == id);
            Illustration.Text = entry == null ? "\uE70B" : "\uE8B7";
            WelcomeTitle.Text = _store.ReadOnly ? "Блокнот недоступен" : hasChildren ? "Выберите заметку" :
                entry == null ? "Первая заметка" : "В папке пока пусто";
            WelcomeHint.Text = _store.ReadOnly ? "Проверьте файлы в папке данных браузера." :
                hasChildren ? "Откройте запись слева или создайте новую." :
                "Сохраните готовый ответ, чтобы копировать его одним нажатием.";
        }
        UpdateCount();
        ResetCopy();
        _refreshing = false;
    }

    private void Navigate(NotebookEntry? entry)
    {
        if (entry != null) _book.Reveal(entry);
        ShowEntry(entry);
        DisplayTree(false);
        if (Search.Text.Length > 0) Search.Clear();
        else RefreshTree();
    }

    private void SelectRow(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || Tree.SelectedItem is not Row row) return;
        _book.Reveal(row.Entry);
        ShowEntry(row.Entry);
    }

    private Row? HitRow(MouseButtonEventArgs e) =>
        (ItemsControl.ContainerFromElement(Tree, (DependencyObject)e.OriginalSource) as ListBoxItem)?.DataContext as Row;

    private void RightClick(object sender, MouseButtonEventArgs e)
    {
        if (HitRow(e) is { } row) Tree.SelectedItem = row;
        else Navigate(null);
    }

    private void RowClick(object sender, MouseButtonEventArgs e)
    {
        if (HitRow(e) is { Entry.Folder: true, Search: false } row && row.Entry == _active)
            SetCollapsed(row.Entry, !row.Entry.Collapsed);
        else if (_narrow && HitRow(e) is { } selected)
        {
            Navigate(selected.Entry);
            FocusEditor();
        }
    }

    private void SetCollapsed(NotebookEntry folder, bool collapsed)
    {
        folder.Collapsed = collapsed;
        RefreshTree();
        Changed();
        FocusRow();
    }

    private void FocusRow()
    {
        Tree.UpdateLayout();
        if (Tree.SelectedIndex >= 0 && Tree.ItemContainerGenerator.ContainerFromIndex(Tree.SelectedIndex) is ListBoxItem item) item.Focus();
        else Tree.Focus();
    }

    private void Add(bool folder)
    {
        if (_store.ReadOnly) return;
        var parent = _active is { Folder: true } ? _active.Id : _active?.Parent ?? Guid.Empty;
        Navigate(_book.Add(parent, folder));
        FocusTitle();
    }

    private void FocusTitle()
    {
        DisplayTree(false);
        _lastEditor = NameEditor;
        NameEditor.Focus();
        NameEditor.SelectAll();
    }

    private void EditTitle(object sender, TextChangedEventArgs e)
    {
        if (_refreshing || _active == null) return;
        var title = NameEditor.Text.Trim();
        _active.Name = title.Length > 0 ? title : "Без названия";
        Changed();
        if (Search.Text.Length != 0) RefreshTree();
    }

    private void FinishTitle(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (!_refreshing && _active != null && NameEditor.Text != _active.Name)
            NameEditor.Text = _active.Name;
    }

    private void EditText(object sender, TextChangedEventArgs e)
    {
        if (_refreshing || _active is not { Folder: false }) return;
        _active.Text = Editor.Text;
        UpdateCount();
        ResetCopy();
        Changed();
        if (Search.Text.Length != 0) RefreshTree();
    }

    private void UpdateCount()
    {
        Count.Text = $"Знаков: {Editor.Text.Length:N0}";
        CopyButton.IsEnabled = Editor.Text.Length > 0;
        EditorHint.Visibility = Editor.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Delete(object sender, RoutedEventArgs e)
    {
        if (_active == null) return;
        var branch = _book.Branch(_active);
        var question = _active.Folder ? $"Удалить папку «{_active.Name}» со всем содержимым? Внутри объектов: {branch.Count - 1}."
            : $"Удалить заметку «{_active.Name}»?";
        if (MessageBox.Show(Window.GetWindow(Surface) ?? this, question, "Блокнот", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes) RemoveBranch(branch);
    }

    private void RemoveBranch(HashSet<Guid> branch)
    {
        var parent = _book.Find(_active!.Parent);
        _book.Entries.RemoveAll(item => branch.Contains(item.Id));
        Navigate(parent);
    }

    private void CopyNote(object sender, RoutedEventArgs e)
    {
        if (_active is not { Folder: false } || !CopyButton.IsEnabled) return;
        try
        {
            Clipboard.SetText(Editor.Text);
            CopyLabel.Text = "Скопировано";
            CopyIcon.Text = "\uE73E";
        }
        catch (ExternalException)
        {
            CopyLabel.Text = "Буфер занят";
            CopyIcon.Text = "\uE7BA";
        }
        _copied.Stop();
        _copied.Start();
    }

    private void ResetCopy()
    {
        _copied.Stop();
        CopyLabel.Text = "Копировать";
        CopyIcon.Text = "\uE8C8";
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearSearch.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        RefreshTree();
    }

    private bool HandleToggle(Key key, ModifierKeys modifiers, bool repeat)
    {
        if (!ToggleShortcutEnabled || key != Key.N || modifiers != (ModifierKeys.Control | ModifierKeys.Alt)) return false;
        if (!repeat) MinimizeWindow(this, new());
        return true;
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (DismissSpelling(key == Key.Escape) && key == Key.Escape)
        {
            e.Handled = true;
            return;
        }
        if (HandleToggle(key, Keyboard.Modifiers, e.IsRepeat))
        {
            e.Handled = true;
            return;
        }
        switch (Keyboard.Modifiers, key)
        {
            case (ModifierKeys.Control, Key.N): Add(false); break;
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.N): Add(true); break;
            case (ModifierKeys.Control | ModifierKeys.Shift, Key.C): CopyNote(this, e); break;
            case (ModifierKeys.Control, Key.F): DisplayTree(true); Search.Focus(); Search.SelectAll(); break;
            case (ModifierKeys.Control, Key.S): TryFlush(); break;
            case (ModifierKeys.None, Key.F2) when _active != null: FocusTitle(); break;
            case (ModifierKeys.None, Key.Delete) when Tree.IsKeyboardFocusWithin: Delete(this, e); break;
            case (ModifierKeys.None, Key.Escape) when Search.Text.Length > 0: Search.Clear(); break;
            case (ModifierKeys.None, Key.Escape) when _narrow && _browsing: ToggleTree(this, e); break;
            case (ModifierKeys.None, Key.Escape): CloseWindow(this, e); break;
            case (ModifierKeys.None, Key.Enter) when Search.IsKeyboardFocused && Tree.Items.Count > 0:
                Navigate(((Row)Tree.Items[0]).Entry);
                if (_narrow) FocusEditor();
                else FocusRow();
                break;
            case (ModifierKeys.None, Key.Enter) when NameEditor.IsKeyboardFocused:
                if (_active is { Folder: false }) Editor.Focus();
                else { DisplayTree(true); FocusRow(); }
                break;
            case (ModifierKeys.None, Key.Enter) when Tree.IsKeyboardFocusWithin && Tree.SelectedItem is Row row:
                if (row.Entry.Folder) SetCollapsed(row.Entry, !row.Entry.Collapsed);
                else { DisplayTree(false); Editor.Focus(); }
                break;
            case (ModifierKeys.None, Key.Left or Key.Right) when Tree.IsKeyboardFocusWithin && Tree.SelectedItem is Row selected:
                bool left = key == Key.Left;
                if (selected.Entry.Folder && selected.Entry.Collapsed != left)
                    SetCollapsed(selected.Entry, left);
                else if (left)
                {
                    Navigate(_book.Find(selected.Entry.Parent));
                    FocusRow();
                }
                else if (selected.Entry.Folder && Tree.SelectedIndex + 1 < Tree.Items.Count &&
                    ((Row)Tree.Items[Tree.SelectedIndex + 1]).Entry.Parent == selected.Entry.Id) ++Tree.SelectedIndex;
                break;
            default: return;
        }
        e.Handled = true;
    }

    private void GoToParent(object sender, RoutedEventArgs e) => Navigate(_book.Find(_active!.Parent));
    private void GoToRoot(object sender, RoutedEventArgs e) => Navigate(null);
    private void NewFolder(object sender, RoutedEventArgs e) => Add(true);
    private void NewNote(object sender, RoutedEventArgs e) => Add(false);
    private void Rename(object sender, RoutedEventArgs e) => FocusTitle();
    private void ResetSearch(object sender, RoutedEventArgs e) => Search.Clear();
    private void TogglePin(object sender, RoutedEventArgs e) => Topmost = !Topmost;
    private void ToggleDock(object sender, RoutedEventArgs e) => DockRequested?.Invoke();

    private void MinimizeWindow(object sender, RoutedEventArgs e)
    {
        if (_docked) DismissRequested?.Invoke();
        else WindowState = WindowState.Minimized;
    }

    private void ZoomWindow(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized) return;
        RestoreState = WindowState;
        Zoom.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        Zoom.ToolTip = WindowState == WindowState.Maximized ? "Вернуть размер" : "Развернуть";
        if (!_docked && IsActive) FocusEditor();
    }

    private void CloseWindow(object sender, RoutedEventArgs e)
    {
        if (_docked) DismissRequested?.Invoke();
        else Close();
    }
}
