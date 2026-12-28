using System.Windows;
using System.Windows.Controls;

namespace L1Browser;

public partial class MainWindow
{
    private sealed record NotebookDock(WorkspaceState State, BrowserPane Pane, Grid Slot, FrameworkElement Editor)
    {
        internal double? TemporarySplit;
    }

    private NotebookDock? _notebookDock;
    private bool IsNotebookDocked => _notebookDock?.Editor.IsVisible == true;
    private bool NotebookEditorFocused => _notebookDock?.Editor.IsKeyboardFocusWithin == true;

    private void ConnectNotebookDock(NotebookWindow window)
    {
        window.DockRequested += () =>
        {
            if (_notebookDock != null)
            {
                ReleaseNotebookDock();
                ShowNotebook(false);
                window.FocusEditor();
                return;
            }

            var workspace = Current;
            var state = CurrentState;
            var menu = new ContextMenu { MinWidth = 240 };
            if (state.Count == 1)
            {
                menu.Items.Add(Item("Рядом с сайтом", () =>
                {
                    if (Current != workspace || state.Count != 1) return;
                    workspace.ChangeCount(2);
                    DockNotebook(window, workspace.Panes.ElementAt(1), beside: true);
                }, icon: "\uE89F"));
                menu.Items.Add(new Separator());
            }
            int index = 0;
            foreach (var pane in workspace.Panes.Take(state.Count))
            {
                var options = state.Options[index++];
                var title = options.InnerTabs.ElementAtOrDefault(options.SelectedInner)?.Caption ?? "Новая вкладка";
                if (title.Length > 36) title = title[..35] + "…";
                var item = Item($"Панель {index} · {title.Replace("_", "__")}", () => DockNotebook(window, pane));
                item.IsEnabled = !pane.Detached;
                item.ToolTip = pane.Detached ? "Верните панель в сетку" : "Страница останется открытой под блокнотом";
                menu.Items.Add(item);
            }
            ShowMenu(window.Dock, menu);
        };
        window.DismissRequested += ToggleNotebook;
    }

    private void DockNotebook(NotebookWindow window, BrowserPane pane, bool beside = false)
    {
        if (_notebook != window || _notebookDock != null || pane.Workspace != Current ||
            pane.Detached || pane.Parent is not Grid slot) return;
        if (Current.IsExpanded && Current.Active != pane) Current.ToggleFocus();
        if (slot.Visibility != Visibility.Visible) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        var editor = window.DetachEditor();
        // Keep the native controller in its original visual tree. A WPF overlay alone
        // cannot cover a WebView2 HWND.
        var dock = _notebookDock = new(CurrentState, pane, slot, editor);
        if (beside) dock.TemporarySplit = CurrentState.LeftFraction;
        pane.Visibility = Visibility.Collapsed;
        slot.Children.Add(editor);
        window.Hide();
        Activate();
        window.FocusEditor();
        UpdateNotebookButton();
    }

    private bool HandleDockedNotebook(bool toggle)
    {
        if (_notebookDock is not { } dock) return false;
        if (dock.Pane.Workspace != Current || !dock.Slot.IsVisible)
        {
            ReleaseNotebookDock();
            return false;
        }
        bool hide = toggle && IsNotebookDocked;
        dock.Pane.Visibility = hide ? Visibility.Visible : Visibility.Collapsed;
        dock.Editor.Visibility = hide ? Visibility.Collapsed : Visibility.Visible;
        if (!hide) _notebook!.FocusEditor();
        UpdateNotebookButton();
        return true;
    }

    private void ValidateNotebookDock()
    {
        if (_notebookDock is not { } dock) return;
        if (dock.TemporarySplit is double split && (dock.State.Count != 2 || dock.State.LeftFraction != split ||
            dock.Pane.Workspace.Panes.ElementAtOrDefault(1) != dock.Pane)) dock.TemporarySplit = null;
        if (_loaded.ContainsKey(dock.State) && dock.Pane.Parent == dock.Slot &&
            dock.Slot.Visibility == Visibility.Visible)
        {
            UpdateNotebookButton();
            return;
        }
        bool show = dock.Editor.Visibility == Visibility.Visible;
        ReleaseNotebookDock();
        if (show) ShowNotebook(false);
    }

    private void ReleaseNotebookDock()
    {
        if (_notebookDock is not { } dock) return;
        _notebookDock = null;
        dock.Slot.Children.Remove(dock.Editor);
        dock.Pane.Visibility = dock.Editor.Visibility = Visibility.Visible;
        _notebook!.AttachEditor(dock.Editor);
        if (dock.TemporarySplit != null && dock.Pane.Empty && dock.Pane.InnerCount == 1 &&
            dock.Pane.Search.Text.Length == 0 && !dock.Pane.Detached && _loaded.ContainsKey(dock.State))
            dock.Pane.Workspace.ChangeCount(1);
        UpdateNotebookButton();
    }
}

