using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace L1Browser;

public partial class MainWindow
{
    private readonly DispatcherTimer _sourceTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private double _sideWidth = 390;
    private BrowserPane? _picked;
    private BrowserPane? _lastActive;

    private void SetupAnalysis()
    {
        Assistant.CloseRequested += CloseAnalysis;
        Assistant.SyncSource = RefreshAnalysisSource;
        Assistant.ListSources = () => Current.Panes.Where(p => p.IsVisible).ToArray();
        Assistant.SelectSource = pane =>
        {
            _picked = pane;
            _lastActive = Current.Active;
            RefreshAnalysisSource();
        };
        Assistant.RevealRequested += RevealAnalysis;
        _sourceTimer.Tick += (_, _) => RefreshAnalysisSource();
    }

    private void Analysis_Click(object sender, RoutedEventArgs e) => ToggleAnalysis(Current.Active);

    private void ToggleAnalysis(BrowserPane pane)
    {
        if (Assistant.Visibility == Visibility.Visible) CloseAnalysis();
        else RevealAnalysis(pane);
    }

    internal void AnalyzePane(BrowserPane pane, bool region)
    {
        if (_closing || !pane.IsVisible || Assistant.Busy) return;
        // Capture at the original pane size before opening the sidebar reflows the document.
        Assistant.Prepare(pane, region);
    }

    private void RevealAnalysis(BrowserPane pane)
    {
        if (_closing) return;
        if (pane.Detached && !Current.Panes.Contains(pane))
        {
            var group = _loaded.FirstOrDefault(pair => pair.Value.Panes.Contains(pane)).Key;
            if (group != null) Tabs.SelectedItem = group;
        }
        _picked = pane;
        _lastActive = Current.Active;
        SidebarGrip.Visibility = Assistant.Visibility = Visibility.Visible;
        ResizeSidebar();
        _sourceTimer.Start();
        RefreshAnalysisSource();
        Assistant.Open();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (!Assistant.Busy) Assistant.FocusQuestion();
    }

    private void RefreshAnalysisSource()
    {
        if (_closing || !_sourceTimer.IsEnabled || Tabs.SelectedIndex < 0) return;
        if (_lastActive != Current.Active || _picked?.IsVisible != true || !Current.Panes.Contains(_picked))
        {
            _lastActive = Current.Active;
            _picked = Current.Active.IsVisible ? Current.Active : Current.Panes.FirstOrDefault(p => p.IsVisible);
        }
        Assistant.SetSource(_picked);
    }

    private void CloseAnalysis()
    {
        _sourceTimer.Stop();
        Assistant.HidePanel();
        SidebarGrip.Visibility = Assistant.Visibility = Visibility.Collapsed;
        SidebarColumn.MinWidth = 0;
        SidebarColumn.Width = new GridLength(0);
        _lastActive = _picked = null;
    }

    private void ResizeSidebar()
    {
        if (Assistant.Visibility != Visibility.Visible || WorkArea.ActualWidth <= 0) return;
        const double minimum = 310;
        double maximum = Math.Max(minimum, Math.Min(780, WorkArea.ActualWidth * .52));
        SidebarColumn.MinWidth = minimum;
        SidebarColumn.MaxWidth = maximum;
        SidebarColumn.Width = new GridLength(Math.Clamp(_sideWidth, minimum, maximum));
    }

    private void AreaResized(object sender, SizeChangedEventArgs e) => ResizeSidebar();
    private void SidebarResized(object sender, DragCompletedEventArgs e) => _sideWidth = SidebarColumn.ActualWidth;
}
