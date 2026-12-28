using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace L1Browser;

internal sealed class NotebookTests : App
{
    // Run the real WPF resources without opening a browser, a webview or a network connection.
    protected override void OnStartup(StartupEventArgs e) { }

    [STAThread]
    public static int Main(string[] args)
    {
        var folder = Directory.CreateTempSubdirectory("L1NotebookTests-");
        Console.WriteLine($"Test profile: {folder.FullName}");
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", folder.FullName);
        var app = new NotebookTests { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        app.Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (App.DataFolder != folder.FullName) throw new InvalidOperationException("Test profile");
                await NotebookWindow.Test(args.SingleOrDefault());
                Console.WriteLine("PASS");
                app.Shutdown();
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        }, DispatcherPriority.ApplicationIdle);
        return app.Run();
    }
}

public partial class NotebookWindow
{
    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
        Console.WriteLine($"OK {scenario}");
    }

    private static NotebookWindow Open()
    {
        var window = new NotebookWindow
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Top = -30000, Left = -30000,
            ShowActivated = false, ShowInTaskbar = false
        };
        window.Show();
        return window;
    }

    private void Capture(string? output, string file)
    {
        if (output == null) return;
        Directory.CreateDirectory(output);
        UpdateLayout();
        var content = Surface;
        var dpi = VisualTreeHelper.GetDpi(content);
        var bitmap = new RenderTargetBitmap((int)Math.Round(content.ActualWidth * dpi.DpiScaleX),
            (int)Math.Round(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, file + ".png"));
        png.Save(stream);
    }

    internal static async Task Test(string? output)
    {
        var path = Path.Combine(App.DataFolder, "notebook.json");
        var window = Open();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(window.Topmost && window.Welcome.IsVisible && !File.Exists(path), "fresh notebook");
        window.Capture(output, "empty");
        window.TogglePin(window, new());
        Check(!window.Topmost, "unpin");
        window.TogglePin(window, new());

        NotebookEntry Create(string name, bool folder = false, string text = "")
        {
            window.Add(folder);
            window.NameEditor.Text = name;
            if (!folder) window.Editor.Text = text;
            return window._active!;
        }

        var work = Create("Работа", true);
        var replies = Create("Ответы", true);
        var active = Create("Уточнить детали", text: "Добрый день!\r\n\r\nСпасибо за примеры. Подскажите, пожалуйста, для какой площадки готовим материалы и когда нужен первый вариант?\r\n\r\nЕсли есть пожелания по стилю, пришлите пару ссылок. Так я смогу точнее оценить сроки.");
        Create("Предложить встречу", text: "Как насчёт четверга?");
        Create("Подтвердить сроки", text: "Всё получил, пришлю результат в пятницу.");
        window.Navigate(work);
        Create("Итоги созвона");
        window.Navigate(null);
        var other = Create("Личное", true);
        Create("Планы на выходные");
        window.Navigate(other);
        window.SetCollapsed(other, true);
        window.Navigate(null);
        Create("Быстрые ссылки");
        window.Navigate(active);
        Check(active.Parent == replies.Id && replies.Parent == work.Id && window.Tree.Items.Count == 8,
            "folders, nested notes and collapsed branches");
        Check(window.CopyButton.IsEnabled && !window.Editor.CanUndo && !window.NameEditor.CanUndo,
            "copy available, independent undo histories");

        await Task.Delay(980);
        Check(!window._dirty && File.Exists(path) && File.Exists(path + ".bak") &&
            new NotebookStore(App.DataFolder).Load().Find(active.Id)?.Text == active.Text, "timer saves exact text");
        window.Capture(output, "notebook");
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        window.Capture(output, "compact");
        window.Editor.ScrollToEnd();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(window.Editor.VerticalOffset > 0, "body scrolls below viewport");
        window.Editor.ScrollToHome();
        window.Editor.Select(5, 6);
        const ModifierKeys toggle = ModifierKeys.Control | ModifierKeys.Alt;
        window.ToggleShortcutEnabled = false;
        Check(!window.HandleToggle(Key.N, toggle, false) && window.WindowState == WindowState.Normal, "custom shortcut takes priority");
        window.ToggleShortcutEnabled = true;
        Check(window.HandleToggle(Key.N, toggle, false) && window.WindowState == WindowState.Minimized, "minimize shortcut");
        window.WindowState = window.RestoreState;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(window._active == active && window.Editor.SelectionStart == 5 && window.Editor.SelectionLength == 6,
            "restore keeps current note and selected text");
        bool dock = false;
        int dismissals = 0;
        window.DockRequested += () => dock = true;
        window.DismissRequested += () => ++dismissals;
        window.Dock.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        window.Hide();
        var surface = window.DetachEditor();
        var host = new Window
        {
            Left = -30000, Top = -30000, Width = 326, Height = 302, WindowStyle = WindowStyle.None,
            WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false,
            ShowInTaskbar = false, Content = surface
        };
        host.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(dock && window.Content == null && window.Editor.IsVisible && !window.Pin.IsVisible && !window.Sidebar.IsVisible,
            "single editor detached into narrow pane");
        window.Capture(output, "panel");
        window.ToggleTree(window, new());
        Check(window.Sidebar.IsVisible && !window.Paper.IsVisible, "compact tree");
        window.ToggleTree(window, new());
        Check(window.HandleToggle(Key.N, toggle, false) && window.HandleToggle(Key.N, toggle, true) && dismissals == 1,
            "single shortcut dispatch in pane");
        window.CloseWindow(window, new());
        Check(dismissals == 2, "panel close routed to host");
        host.Content = null;
        host.Close();
        window.AttachEditor(surface);
        window.Show();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        Check(window.Sidebar.IsVisible && window.Pin.IsVisible && window.Editor.IsVisible
            && window.Editor.SelectionStart == 5 && window.Editor.SelectionLength == 6 && window._active == active,
            "move back without losing selection");
        window.Search.Text = "ВЫХОДНЫЕ";
        Check(window.Tree.Items.Count == 1, "search by title in collapsed folder");
        window.Search.Text = "плоЩАДКИ";
        Check(window.Tree.Items.Count == 1 && ((Row)window.Tree.Items[0]).Entry == active, "search by body");
        window.Search.Clear();
        window.NameEditor.Text = "Обновлённая реплика";
        window.Editor.Text = string.Concat(Enumerable.Repeat("Пример ответа. 🙂\r\n", 2000));
        window.Close();

        window = Open();
        Check(window._active?.Id == active.Id && window.Editor.Text.Length > 30000 &&
            window.NameEditor.Text == "Обновлённая реплика", "close flushes unsaved title, long text and selection");
        window.Navigate(window._book.Find(work.Id));
        var branch = window._book.Branch(window._active!);
        Check(branch.Count == 6, "exact count before recursive deletion");
        window.RemoveBranch(branch);
        Check(window.TryFlush() && new NotebookStore(App.DataFolder).Load().Entries.Count == 3 &&
            window._book.Find(other.Id) != null, "delete full branch, keep siblings");
        window.Navigate(window._book.Find(other.Id));
        window.NameEditor.Text = "Переименовано";
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            window.Close();
            window.Close();
            Check(window.IsVisible && !window.TryFlush() && window._dirty && window.Alert.IsVisible,
                "failed autosave blocks repeated close");
        }
        Check(window.TryFlush(), "retry after unlocking");
        window.Close();

        File.WriteAllText(path, "{broken");
        window = Open();
        Check(!window._store.ReadOnly && window.Alert.IsVisible && window._book.Entries.Count == 3,
            "restore previous good revision");
        Create("Новая запись", text: "Текст после восстановления");
        window.Close();
        Check(File.ReadAllText(Directory.GetFiles(App.DataFolder, "*.damaged").Single()) == "{broken",
            "damaged original retained");
        window = Open();
        var original = File.ReadAllBytes(path);
        File.WriteAllText(path, "external change");
        window.Editor.Text = "Правка";
        Check(!window.TryFlush() && File.ReadAllText(path) == "external change", "external edit preserved");
        File.WriteAllBytes(path, original);
        window.Close();

        var id = Guid.NewGuid();
        var cycle = new Notebook { Entries = [new() { Name = "цикл", Folder = true, Id = id, Parent = id }] };
        File.WriteAllText(path, JsonSerializer.Serialize(cycle));
        File.WriteAllText(path + ".bak", "{}");
        window = Open();
        window.Add(false);
        window.Close();
        Check(window._store.ReadOnly && !window._dirty && File.ReadAllText(path) == JsonSerializer.Serialize(cycle)
            && File.ReadAllText(path + ".bak") == "{}", "reject malformed hierarchy and malformed backup without overwriting");
    }
}
