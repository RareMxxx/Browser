using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace L1Browser;

public partial class MainWindow
{
    private readonly DispatcherTimer _sourceTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private AnalysisWindow? _analysisWindow;
    private BrowserPane? _picked;
    private BrowserPane? _lastActive;
    private bool _revealCapture;

    private void SetupAnalysis()
    {
        Assistant.CloseRequested += CloseAnalysis;
        Assistant.FloatRequested += ToggleAnalysisFloating;
        Assistant.SetFloating(false);
        Assistant.SyncSource = RefreshAnalysisSource;
        Assistant.ListSources = () => AnalysisSources().ToArray();
        Assistant.SelectSource = SelectAnalysisSource;
        Assistant.RevealRequested += pane =>
        {
            // Closing the assistant during a capture must not reopen it on completion.
            if (_revealCapture && !_closing) RevealAnalysis(pane);
        };
        _sourceTimer.Tick += (_, _) => RefreshAnalysisSource();
    }

    private IEnumerable<BrowserPane> AnalysisSources() =>
        _loaded.Values.SelectMany(w => w.Panes).Where(p => p.IsVisible && (p.Detached || p.Workspace == Current));

    private void SelectAnalysisSource(BrowserPane pane)
    {
        _picked = pane;
        _lastActive = Current.Active;
        RefreshAnalysisSource();
    }

    private void AnalysisShortcut(object sender, KeyEventArgs e)
    {
        if (_closing || Tabs.SelectedIndex < 0) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (Hotkey.Match(_session, key, Keyboard.Modifiers))
        {
            case "analysis": DispatchShortcut(e, CloseAnalysis); break;
            case "notebook": DispatchShortcut(e, ToggleNotebook); break;
            case "region": DispatchShortcut(e, () => Assistant.PrepareSelected(true)); break;
        }
    }

    private void Analysis_Click(object sender, RoutedEventArgs e) => ToggleAnalysis(Current.Active);

    private void ToggleAnalysis(BrowserPane pane)
    {
        if (_closing) return;
        if (Assistant.Visibility == Visibility.Visible &&
            _analysisWindow is not { IsVisible: true, WindowState: WindowState.Minimized })
            CloseAnalysis();
        else RevealAnalysis(pane);
    }

    internal void AnalyzePane(BrowserPane pane, bool region)
    {
        if (_closing || !pane.IsVisible || Assistant.Busy) return;
        // Capture at the original pane size before opening the sidebar reflows the document.
        _revealCapture = !Assistant.IsVisible;
        if (!_revealCapture)
        {
            SelectAnalysisSource(pane);
            if (_session.AnalysisFloating) _analysisWindow?.Present(this);
        }
        Assistant.Prepare(pane, region);
    }

    private void RevealAnalysis(BrowserPane pane)
    {
        if (_closing) return;
        _revealCapture = false;
        if (!_session.AnalysisFloating && pane.Detached && !Current.Panes.Contains(pane))
        {
            var group = _loaded.FirstOrDefault(pair => pair.Value.Panes.Contains(pane)).Key;
            if (group != null) Tabs.SelectedItem = group;
        }
        _sourceTimer.Start();
        SelectAnalysisSource(pane);
        Assistant.Open();
        ShowAnalysisHost();
    }

    private void ToggleAnalysisFloating()
    {
        if (_closing || Assistant.Visibility != Visibility.Visible) return;
        _session.AnalysisFloating = !_session.AnalysisFloating;
        ShowAnalysisHost();
        SaveSoon();
    }

    private AnalysisWindow CreateAnalysisWindow()
    {
        // No Owner: minimizing the grid should leave the independent chat usable.
        var window = new AnalysisWindow(_session);
        window.DockRequested += ToggleAnalysisFloating;
        window.DismissRequested += CloseAnalysis;
        window.PreferencesChanged += SaveSoon;
        window.PreviewKeyDown += AnalysisShortcut;
        return window;
    }

    private void ShowAnalysisHost()
    {
        var focused = Assistant.IsKeyboardFocusWithin ? Keyboard.FocusedElement as UIElement : null;
        bool floating = _session.AnalysisFloating;
        if (floating) _analysisWindow ??= CreateAnalysisWindow();
        Grid target = floating ? _analysisWindow!.Surface : AssistantDock;
        if (Assistant.Parent != target)
        {
            ((Grid)Assistant.Parent).Children.Remove(Assistant);
            target.Children.Add(Assistant);
            Assistant.SetFloating(floating);
            // The floating title bar has its own dock and dismiss controls.
            Assistant.HidePanelButton.Visibility = Assistant.FloatButton.Visibility =
                floating ? Visibility.Collapsed : Visibility.Visible;
        }
        Assistant.Visibility = Visibility.Visible;
        if (floating)
        {
            CollapseSidebar();
            _analysisWindow!.Present(this);
        }
        else
        {
            _analysisWindow?.Hide();
            SidebarGrip.Visibility = AssistantDock.Visibility = Visibility.Visible;
            ResizeSidebar();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }
        if (focused is { IsVisible: true, IsEnabled: true } && focused.Focus()) return;
        if (Assistant.Prompt.IsVisible && !Assistant.Prompt.IsReadOnly) Assistant.FocusQuestion();
    }

    private void RefreshAnalysisSource()
    {
        if (_closing || !_sourceTimer.IsEnabled || Tabs.SelectedIndex < 0) return;
        if (_lastActive != Current.Active || _picked?.IsVisible != true || !AnalysisSources().Contains(_picked))
        {
            _lastActive = Current.Active;
            _picked = Current.Active.IsVisible ? Current.Active : AnalysisSources().FirstOrDefault();
        }
        Assistant.SetSource(_picked);
    }

    private void CollapseSidebar()
    {
        SidebarGrip.Visibility = AssistantDock.Visibility = Visibility.Collapsed;
        SidebarColumn.MinWidth = 0;
        SidebarColumn.Width = new GridLength(0);
    }

    private void CloseAnalysis()
    {
        _revealCapture = false;
        _sourceTimer.Stop();
        Assistant.CancelCapture();
        // Keep the entire editor, including unsaved settings and an in-flight request.
        Assistant.Visibility = Visibility.Collapsed;
        _analysisWindow?.Hide();
        CollapseSidebar();
        _lastActive = _picked = null;
        Assistant.SetSource(null);
    }

    private void ShutdownAnalysis()
    {
        _sourceTimer.Stop();
        Assistant.Reset();
        _analysisWindow?.Shutdown();
        _analysisWindow = null;
    }

    private void ResizeSidebar()
    {
        if (AssistantDock.Visibility != Visibility.Visible || WorkArea.ActualWidth <= 0) return;
        const double minimum = 310;
        double maximum = Math.Max(minimum, Math.Min(780, WorkArea.ActualWidth * .52));
        SidebarColumn.MinWidth = minimum;
        SidebarColumn.MaxWidth = maximum;
        SidebarColumn.Width = new GridLength(Math.Clamp(_session.AnalysisSidebarWidth, minimum, maximum));
    }

    private void AreaResized(object sender, SizeChangedEventArgs e) => ResizeSidebar();

    private void SidebarResized(object sender, DragCompletedEventArgs e)
    {
        if (e.Canceled || !AssistantDock.IsVisible) return;
        _session.AnalysisSidebarWidth = SidebarColumn.ActualWidth;
        SaveSoon();
    }
}
