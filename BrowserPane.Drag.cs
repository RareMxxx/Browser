using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace L1Browser;

public partial class BrowserPane
{
    private LiveTab? _pressedTab;
    private Window? _dragHost;
    private Point _pressPoint;
    private Popup? _dragHint;
    private BrowserPane? _highlight;
    private Brush? _savedBrush;
    private readonly DispatcherTimer _edgeScroll = new() { Interval = TimeSpan.FromMilliseconds(85) };
    private int _scrollDirection;
    private Point _lastPoint;
    private static readonly Brush DropColor = new SolidColorBrush(Color.FromRgb(32, 73, 71));

    private readonly record struct TabDrop(BrowserPane? Pane = null, int Slot = 0, bool NewWindow = false);

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr handle, uint flags);

    internal void PressSingleTab(MouseButtonEventArgs e)
    {
        if (!Detached && _state.SinglePage && InnerStrip.Visibility == Visibility.Collapsed)
            PressTab(ActiveTab, e);
    }

    private void PressTab(LiveTab tab, MouseButtonEventArgs e)
    {
        if (_disposed || _pressedTab != null || Window.GetWindow(this) is not { } host || !CaptureMouse()) return;
        e.Handled = true;
        _pressedTab = tab;
        _pressPoint = e.GetPosition(this);
        _dragHost = host;
        host.Deactivated += CancelGesture;
        InputManager.Current.PreProcessInput += CheckCancelKey;
        _edgeScroll.Tick += ScrollEdge;
    }

    private void CheckCancelKey(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is not KeyEventArgs key || key.RoutedEvent != Keyboard.PreviewKeyDownEvent) return;
        if (key.Key == Key.Escape) key.Handled = true;
        CancelTabDrag();
    }

    private void CancelGesture(object? sender, EventArgs e) => CancelTabDrag();

    protected override void OnPreviewMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseRightButtonDown(e);
        if (_pressedTab == null) return;
        e.Handled = true;
        CancelTabDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!IsMouseCaptured) CancelTabDrag();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_pressedTab == null) return;
        if (e.LeftButton != MouseButtonState.Pressed || !IsVisible || !IsLoaded)
        {
            CancelTabDrag();
            return;
        }
        Point local = e.GetPosition(this);
        if (_dragHint == null)
        {
            if (Math.Abs(local.X - _pressPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(local.Y - _pressPoint.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            if (InnerStrip.IsVisible) InnerStrip.Focus();
            if (_pressedTab == null) return;
            _dragHint = new Popup
            {
                Placement = PlacementMode.RelativePoint, PlacementTarget = this,
                IsHitTestVisible = false, AllowsTransparency = true, StaysOpen = true,
                Child = new Border
                {
                    CornerRadius = new(7), Padding = new(10, 6, 10, 6), BorderThickness = new(1),
                    Background = new SolidColorBrush(Color.FromArgb(245, 16, 21, 29)),
                    BorderBrush = (Brush)FindResource("Mint"),
                    Child = new TextBlock { Foreground = (Brush)FindResource("Mint"),
                        MaxWidth = 310, TextTrimming = TextTrimming.CharacterEllipsis }
                }
            };
        }
        _lastPoint = local;
        ShowDrop(local);
        e.Handled = true;
    }

    private void ScrollEdge(object? sender, EventArgs e)
    {
        if (_highlight == null || _dragHint == null) return;
        var scroll = _highlight.InnerScroll;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset + _scrollDirection * 30);
        ShowDrop(_lastPoint);
    }

    private void ShowDrop(Point local)
    {
        var drop = FindDrop(PointToScreen(local));
        if (_highlight != drop.Pane)
        {
            ClearHighlight();
            _highlight = drop.Pane;
            _savedBrush = _highlight?.InnerStrip.Background;
        }
        _edgeScroll.IsEnabled = _scrollDirection != 0;
        if (drop.Pane is { } pane && pane.InnerStrip.IsVisible)
        {
            pane.InnerStrip.Background = DropColor;
            var headers = pane.InnerHeaders;
            var header = (FrameworkElement)headers.Children[Math.Min(drop.Slot, headers.Children.Count - 1)];
            double x = header.TranslatePoint(new Point(drop.Slot == headers.Children.Count ? header.ActualWidth : 0, 0),
                pane.InnerStrip).X;
            pane.InnerDropMarker.Margin = new(Math.Clamp(x - 1, 0, Math.Max(0, pane.InnerScroll.ActualWidth - 3)), 2, 0, 2);
            pane.InnerDropMarker.Visibility = Visibility.Visible;
        }
        bool allowed = drop.NewWindow || drop.Pane != null;
        Cursor = allowed ? Cursors.SizeAll : Cursors.No;
        var hint = _dragHint!;
        var text = (TextBlock)((Border)hint.Child).Child;
        string action = drop.NewWindow ? "Отдельное окно" : drop.Pane == null ? "Отмена" :
            drop.Pane == this ? "Изменить порядок" : "Перенести вкладку";
        text.Text = $"{action}  ·  {_pressedTab!.Caption}";
        hint.HorizontalOffset = local.X + 15;
        hint.VerticalOffset = local.Y + 20;
        hint.IsOpen = true;
    }

    private TabDrop FindDrop(Point screen)
    {
        _scrollDirection = 0;
        // Hit-test actual z-order, including the native children of WebView2.
        // Screen pixels are converted separately for each window's DPI.
        var native = WindowFromPoint(new((int)Math.Round(screen.X), (int)Math.Round(screen.Y)));
        var root = GetAncestor(native, 2); // GA_ROOT
        var host = Application.Current.Windows.OfType<Window>().FirstOrDefault(w =>
            w.IsVisible && w.WindowState != WindowState.Minimized && new WindowInteropHelper(w).Handle == root);
        if (host == null)
            return new(NewWindow: _dragHost != null && !Contains(_dragHost, screen));
        if (!host.IsEnabled || Window.GetWindow(Workspace) is not MainWindow main) return default;
        foreach (var pane in main.OpenPanes)
        {
            if (!pane.IsVisible || !pane.IsLoaded || pane._disposed || Window.GetWindow(pane) != host ||
                !Contains(pane, screen)) continue;
            if (pane.InnerStrip.IsVisible && Contains(pane.InnerStrip, screen))
            {
                var scroll = pane.InnerScroll;
                double x = scroll.PointFromScreen(screen).X;
                if (x < 19 && scroll.HorizontalOffset > 0) _scrollDirection = -1;
                if (x > scroll.ActualWidth - 19 && scroll.HorizontalOffset < scroll.ScrollableWidth) _scrollDirection = 1;
                int gap = 0;
                foreach (FrameworkElement header in pane.InnerHeaders.Children)
                {
                    if (header.PointFromScreen(screen).X < header.ActualWidth * .5) break;
                    gap++;
                }
                return new(pane, gap);
            }
            if (pane != this) return new(pane, pane.InnerCount);
            // Also permit tearing off from a maximized/full-screen window.
            return new(NewWindow: PointFromScreen(screen).Y > (InnerStrip.IsVisible ? InnerStrip.ActualHeight : 0) + 55);
        }
        return default;
    }

    private static bool Contains(FrameworkElement element, Point screen) =>
        new Rect(element.RenderSize).Contains(element.PointFromScreen(screen));

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_pressedTab is not { } tab) return;
        e.Handled = true;
        int index = _tabs.IndexOf(tab);
        bool dragged = _dragHint != null;
        if (index < 0 || !IsVisible || !IsLoaded)
        {
            CancelTabDrag();
            return;
        }
        Point screen = PointToScreen(e.GetPosition(this));
        TabDrop drop = dragged ? FindDrop(screen) : default;
        CancelTabDrag();
        if (!dragged)
        {
            SelectInner(index);
            return;
        }
        if (drop.NewWindow) Workspace.TearOff(this, index, screen);
        else if (drop.Pane is { } pane && MoveInnerTo(index, pane, drop.Slot))
            Window.GetWindow(pane)?.Activate();
    }

    private void ClearHighlight()
    {
        if (_highlight == null) return;
        _highlight.InnerStrip.Background = _savedBrush;
        _savedBrush = null;
        _highlight.InnerDropMarker.Visibility = Visibility.Collapsed;
        _highlight = null;
    }

    private void CancelTabDrag()
    {
        if (_pressedTab == null) return;
        _pressedTab = null;
        if (_dragHost != null) _dragHost.Deactivated -= CancelGesture;
        _dragHost = null;
        InputManager.Current.PreProcessInput -= CheckCancelKey;
        _edgeScroll.Stop();
        _edgeScroll.Tick -= ScrollEdge;
        ClearHighlight();
        if (_dragHint != null) _dragHint.IsOpen = false;
        _dragHint = null;
        Cursor = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }
}

public partial class MainWindow
{
    internal IEnumerable<BrowserPane> OpenPanes => _loaded.Values.SelectMany(w => w.Panes);
}
