using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using L1Browser;

internal sealed partial class Suite
{
    private const string PendingNote = "Сверить список вкладок после перезапуска";
    private const string Draft = "Заметка перед сворачиванием";

    [DllImport("user32.dll")] private static extern bool GetKeyboardState([Out] byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

    private void NotebookShortcut()
    {
        // Only this test STA's input queue. Restore modifiers before yielding to the dispatcher.
        var saved = new byte[256];
        if (!GetKeyboardState(saved)) throw new InvalidOperationException("GetKeyboardState");
        var keys = new byte[256];
        keys[0x11] = keys[0xA2] = keys[0x12] = keys[0xA4] = 0x80; // Ctrl + Alt
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(main),
            Environment.TickCount, Key.N) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        if (!SetKeyboardState(keys)) throw new InvalidOperationException("SetKeyboardState");
        try { main.RaiseEvent(args); }
        finally
        {
            if (!SetKeyboardState(saved)) throw new InvalidOperationException("Restore keyboard state");
        }
        Check(args.Handled, "browser handled Ctrl+Alt+N");
    }

    private static Window[] NotebookWindows() => Application.Current.Windows.OfType<NotebookWindow>().ToArray();

    private async Task<Window?> ToggleNotebook(double width, int panes, string scenario, bool minimizeNote = false)
    {
        main.Width = width;
        await Idle();
        var caption = (FrameworkElement)Get(main, "Caption");
        var buttons = Descendants<Button>(caption).ToArray();
        var notebook = buttons.SingleOrDefault(b => b.Name == "Notebook");
        var minimize = buttons.SingleOrDefault(b => b.ToolTip as string == "Свернуть");
        var close = buttons.SingleOrDefault(b => b.ToolTip as string == "Закрыть браузер");

        bool Fits(Button? button) => button != null && Clickable(button) &&
            new Rect(caption.RenderSize).Contains(button.TransformToAncestor(caption).TransformBounds(new Rect(button.RenderSize)));

        Check(Panes.Count(p => p.IsVisible) == panes, $"{scenario} layout has {panes} visible pane(s)");
        Check(Fits((Button)Get(main, "Addresses")), $"{scenario} URL button fits and accepts clicks");
        Check(Fits(minimize) && Fits((Button)Get(main, "Max")) && Fits(close), $"{scenario} system buttons fit and accept clicks");
        bool accessible = Fits(notebook);
        Check(accessible, $"{scenario} notebook button fits and accepts clicks");
        Snapshot(main, "notebook-" + scenario);
        if (notebook == null || !accessible) return null;
        Check(Descendants<System.Windows.Shapes.Path>(notebook).Any(p => p.IsVisible && p.ActualWidth > 0 && p.ActualHeight > 0),
            $"{scenario} notebook icon visible");
        if (width >= 1100)
            Check(Descendants<TextBlock>(notebook).Any(label => label is { Text: "Блокнот", IsVisible: true, ActualWidth: > 0 }
                && new Rect(notebook.RenderSize).Contains(label.TransformToAncestor(notebook).TransformBounds(new Rect(label.RenderSize)))),
                $"{scenario} full notebook label visible at {width} DIP");

        notebook.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();
        var windows = NotebookWindows();
        Check(windows.Length == 1 && (minimizeNote ? windows[0].WindowState == WindowState.Minimized :
            windows[0] is { IsVisible: true, Topmost: true, WindowState: not WindowState.Minimized }),
            $"{scenario} exactly one notebook, minimized={minimizeNote}");
        return windows.Length == 1 ? windows[0] : null;
    }

    private async Task NotebookBeforeExit()
    {
        var original = Core(Panes[0]);
        var window = await ToggleNotebook(1100, 2, "grid");
        if (window == null) return;
        ((Button)Get(window, "AddNote")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();
        var editor = (TextBox)Get(window, "Editor");
        editor.Text = Draft;
        bool SameDraft() => Get(window, "Editor") == editor && editor.Text == Draft;
        Check(await ToggleNotebook(1100, 2, "second-click", minimizeNote: true) == window && SameDraft(),
            "second click minimizes without losing the editor");
        Check(await ToggleNotebook(1100, 2, "third-click") == window && SameDraft() && editor.IsVisible,
            "third click restores the same window and draft");
        main.Activate();
        await Idle();
        foreach (bool minimize in new[] { true, false })
        {
            NotebookShortcut();
            await Idle();
            Check(NotebookWindows() is [var current] && current == window && SameDraft() &&
                (minimize ? window.WindowState == WindowState.Minimized :
                    window.WindowState != WindowState.Minimized && window.Topmost && editor.IsVisible),
                $"Ctrl+Alt+N preserves window and draft, minimized={minimize}");
        }

        main.WindowState = WindowState.Minimized;
        await Idle();
        Check(window.IsVisible && window.Topmost && window.WindowState != WindowState.Minimized,
            "notebook stays visible when browser is minimized");
        main.WindowState = WindowState.Normal;
        await Idle();
        Tabs.SelectedIndex = 0;
        Check((bool)Get(Tabs.SelectedItem, "SinglePage"), "single-page workspace selected");
        var single = await ToggleNotebook(main.MinWidth, 1, "single", minimizeNote: true);
        Check(single == window && SameDraft(), "same notebook minimized on another workspace");
        Tabs.SelectedIndex = 1;
        await Idle();
        Call(Current, "ToggleFocus");
        var focused = await ToggleNotebook(main.MinWidth, 1, "expanded");
        var restore = (Button)Get(main, "RestorePane");
        Check(focused == window && SameDraft() && Clickable(restore), "same notebook alongside the restore-grid button");
        restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();

        Call(Panes[0], "SelectInner", 0);
        await Idle();
        Check(window.IsVisible && window.Topmost && Core(Panes[0]).Source == Url("first"), "notebook survives inner tab switch");
        Call(Panes[0], "SelectInner", 2);
        await Idle();
        Check(Core(Panes[0]) == original && Panes.Count(p => p.IsVisible) == 2, "original tab and grid restored");

        // Leave the edit pending. Program closes the browser immediately, without a separate notebook close.
        Check(SameDraft() && editor.IsVisible && editor.IsEnabled && !editor.IsReadOnly, "notebook editor ready before shutdown");
        editor.Text = PendingNote;
    }

    private async Task NotebookAfterRestart()
    {
        var window = await ToggleNotebook(840, 2, "restart");
        if (window == null) return;
        var editor = (TextBox)Get(window, "Editor");
        Check(editor.IsVisible && editor.Text == PendingNote, "browser shutdown flushed pending note across processes");
        Snapshot(window, "notebook-restored");
        await CheckNotebookDock(window);
        window.Close();
        await Idle();
        NotebookShortcut();
        await Idle();
        Check(NotebookWindows() is [{ IsVisible: true, Topmost: true, WindowState: not WindowState.Minimized } reopened]
            && ((TextBox)Get(reopened, "Editor")).Text == PendingNote, "Ctrl+Alt+N opens a closed notebook with the saved note");
    }
}
