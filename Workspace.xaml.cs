using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace L1Browser;

public partial class Workspace : UserControl, IDisposable
{
    private readonly List<BrowserPane> _panes = [];
    private readonly Dictionary<BrowserPane, Grid> _slots = [];
    private readonly WorkspaceState _state;
    private readonly BrowserSession _session;
    private readonly BrowserLibrary _library;
    private readonly Action _changed;
    private readonly Action<string, int> _openTab;
    private readonly DispatcherTimer _sleep = new() { Interval = TimeSpan.FromMinutes(2) };
    private readonly Grid[] _columns;
    private readonly GridSplitter[] _rowSplitters;
    private int _active;
    private int _drag = -1;
    private bool _hidden;
    private bool _compact;
    private bool _disposed;

    internal Workspace(WorkspaceState state, Action changed, Action<string, int> openTab,
        BrowserSession session, BrowserLibrary library)
    {
        InitializeComponent();
        _state = state;
        _session = session;
        _library = library;
        _changed = changed;
        _openTab = openTab;
        _columns = [First, Second, Third];
        _rowSplitters = [RowA, RowB, RowC];
        _sleep.Tick += (_, _) =>
        {
            _sleep.Stop();
            if (_session.SleepInactive && !_disposed)
                foreach (var pane in Panes.Where(p => !p.IsVisible || p.HostMinimized)) pane.SetSleeping(true);
        };
        _scroll.Tick += SyncScrollTick;
        SizeChanged += (_, e) => { if (e.WidthChanged) FitColumns(); };
        IsVisibleChanged += (_, _) =>
        {
            RefreshSleep();
            RefreshScroll();
        };
        ArrangePanes();
        Loaded += RestoreTabWindows;
    }

    internal bool IsExpanded { get; private set; }
    internal BrowserPane Active => _panes[_active];
    internal IEnumerable<BrowserPane> Panes => _panes.Concat(_floating.Keys.Where(p => p.IsTabWindow));
    private int ColumnCount => _state.Count switch { 1 => 1, 6 => 3, _ => 2 };
    private int ColumnOf(int index) => _state.Count == 3 ? Math.Min(index, 1) : index % ColumnCount;

    private BrowserPane CreatePane(int index, TabWindowState? window = null)
    {
        var pane = new BrowserPane(this, _state, index, _session, _library, window);
        if (window == null) _slots.Add(pane, new Grid { Children = { pane } });
        pane.Changed += _changed;
        pane.OpenTab += _openTab;
        pane.Activated += () =>
        {
            if (!pane.Detached && pane.IsVisible) _active = _panes.IndexOf(pane);
        };
        pane.FocusRequested += () =>
        {
            if (_floating.TryGetValue(pane, out var host))
            {
                ToggleMaximize(host);
                return;
            }
            _active = _panes.IndexOf(pane);
            ToggleFocus();
        };
        pane.DetachRequested += () => Dispatcher.InvokeAsync(() => ToggleDetach(pane));
        pane.SendToPane += SendToPane;
        pane.PageReady += InvalidateScroll;
        pane.DragRequested += () => BeginSwap(pane);
        if (pane.IsTabWindow) pane.ApplyDetachedAddresses();
        else ApplyBars(pane);
        return pane;
    }

    internal void EditAddress(int? index = null)
    {
        if (index is int target)
        {
            if (target < 0 || target >= _state.Count) return;
            if (ActivateWindow(_panes[target]))
            {
                _panes[target].EditAddress();
                return;
            }
            _active = target;
            if (IsExpanded) ArrangePanes(updatePositions: false);
        }
        else ActivateWindow(Active);
        Active.EditAddress();
    }

    private void ApplyBars(BrowserPane pane)
    {
        pane.CompactAddresses.Visibility = _compact ? Visibility.Visible : Visibility.Collapsed;
        pane.HideBar(_hidden);
    }

    internal void HideBars(bool hide, bool compact = false)
    {
        _hidden = hide;
        _compact = compact;
        foreach (var pane in _panes.Where(p => !p.Detached)) ApplyBars(pane);
    }

    internal void RefreshSleep()
    {
        _sleep.Stop();
        if (_disposed) return;
        foreach (var pane in Panes)
        {
            // Parent IsVisibleChanged can run before WPF updates the descendants.
            if (!_session.SleepInactive || (!pane.HostMinimized && (pane.Detached || (IsVisible && _slots[pane].Visibility == Visibility.Visible))))
                pane.SetSleeping(false);
            else _sleep.Start();
        }
    }

    internal void ChangeCount(int count)
    {
        if (count is not (1 or 2 or 3 or 4 or 6)) return;
        _state.Count = count;
        ApplyLayout();
    }

    internal void ApplyLayout()
    {
        IsExpanded = false;
        if (_active >= _state.Count) _active = 0;
        ArrangePanes();
        foreach (var pane in _panes.Skip(_state.Count))
            if (_floating.TryGetValue(pane, out var host)) host.Close();
        _state.RefreshHeader();
        _changed();
    }

    internal void ToggleFocus()
    {
        if (ActivateWindow(Active) || _state.Count == 1) return;
        IsExpanded = !IsExpanded;
        ArrangePanes(updatePositions: false);
        _changed();
    }

    internal void ToggleLock()
    {
        _state.Locked = !_state.Locked;
        ApplySizes();
        _changed();
    }

    private void ArrangePanes(bool updatePositions = true)
    {
        if (_drag >= 0) ReleaseMouseCapture();
        while (_panes.Count < _state.Count) _panes.Add(CreatePane(_panes.Count));

        // Keep live controls in the tree when switching to a smaller layout.
        // Reparent only when a pane really moves to another column.
        for (int i = 0; i < _panes.Count; i++)
        {
            var pane = _panes[i];
            var slot = _slots[pane];
            bool visible = i < _state.Count && (!IsExpanded || i == _active);
            slot.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) continue;
            var column = _columns[ColumnOf(i)];
            if (slot.Parent != column)
            {
                (slot.Parent as Grid)?.Children.Remove(slot);
                column.Children.Add(slot);
            }
            Grid.SetRow(slot, !IsExpanded && i >= ColumnCount ? 2 : 0);
            if (updatePositions) pane.SetPosition(i);
            if (!pane.Detached) pane.SetExpanded(IsExpanded);
        }
        RefreshSettings();
    }

    internal void RefreshSettings()
    {
        ApplySizes();
        RefreshSleep();
        RefreshScroll();
    }

    private static GridLength Star(double value) => new(value, GridUnitType.Star);

    private void FitColumns()
    {
        int count = IsExpanded ? 1 : ColumnCount;
        double available = ActualWidth - (count - 1) * Math.Clamp(_session.DividerSize, 1, 16);
        double min = ActualWidth <= 0 ? 200 : Math.Clamp(Math.Floor(available / count), 0, 200);
        for (int c = 0; c < _columns.Length; c++)
            Layout.ColumnDefinitions[c * 2].MinWidth = (IsExpanded ? c == ColumnOf(_active) : c < count) ? min : 0;
    }

    private void ApplySizes()
    {
        // With six panes the third column takes its share first. LeftFraction
        // always divides the remaining area between the first two columns.
        double third = _state.Count == 6 ? _state.ThirdFraction : 0;
        double first = (1 - third) * _state.LeftFraction;
        double[] widths = [first, 1 - first - third, third];
        double[] heights = [_state.LeftTopFraction,
            _state.Count == 6 ? _state.MiddleTopFraction : _state.RightTopFraction, _state.RightTopFraction];
        int gap = Math.Clamp(_session.DividerSize, 1, 16);

        for (int c = 0; c < _columns.Length; c++)
        {
            bool visible = IsExpanded ? c == ColumnOf(_active) : c < ColumnCount;
            var col = Layout.ColumnDefinitions[c * 2];
            col.Width = visible ? Star(IsExpanded ? 1 : widths[c]) : new GridLength(0);
            bool split = visible && !IsExpanded && (_state.Count >= 4 || (_state.Count == 3 && c == 1));
            var rows = _columns[c].RowDefinitions;
            rows[0].MinHeight = rows[2].MinHeight = split ? 130 : 0;
            rows[0].Height = Star(split ? heights[c] : 1);
            rows[1].Height = new GridLength(split ? gap : 0);
            rows[2].Height = split ? Star(1 - heights[c]) : new GridLength(0);
            SetDivider(_rowSplitters[c], split, gap);
        }

        FitColumns();
        SetDivider(ColumnA, !IsExpanded && ColumnCount > 1, gap);
        SetDivider(ColumnB, !IsExpanded && ColumnCount > 2, gap);
        Layout.ColumnDefinitions[1].Width = new GridLength(ColumnA.Visibility == Visibility.Visible ? gap : 0);
        Layout.ColumnDefinitions[3].Width = new GridLength(ColumnB.Visibility == Visibility.Visible ? gap : 0);
    }

    private void SetDivider(GridSplitter divider, bool visible, int gap)
    {
        divider.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        divider.IsEnabled = !_state.Locked;
        // Expand the transparent hit area without taking space from the pages.
        double extra = _state.Locked ? 0 : Math.Min(0, (gap - 8) / 2.0);
        divider.Margin = divider.ResizeDirection == GridResizeDirection.Columns
            ? new Thickness(extra, 0, extra, 0) : new Thickness(0, extra, 0, extra);
    }

    private void ResizeFinished(object sender, RoutedEventArgs e)
    {
        if (_state.Locked || IsExpanded) return;
        var grid = (Grid)((GridSplitter)sender).Parent;
        if (grid == Layout)
        {
            var cols = grid.ColumnDefinitions;
            double pair = cols[0].Width.Value + cols[2].Width.Value;
            _state.LeftFraction = cols[0].Width.Value / pair;
            if (_state.Count == 6)
                _state.ThirdFraction = cols[4].Width.Value / (pair + cols[4].Width.Value);
        }
        else
        {
            var rows = grid.RowDefinitions;
            StoreHeight(grid, rows[0].Height.Value / (rows[0].Height.Value + rows[2].Height.Value));
        }
        _changed();
    }

    private void StoreHeight(Grid column, double value)
    {
        if (column == First) _state.LeftTopFraction = value;
        else if (column == Second && _state.Count == 6) _state.MiddleTopFraction = value;
        else _state.RightTopFraction = value;
    }

    private void ResetDivider(object sender, MouseButtonEventArgs e)
    {
        if (_state.Locked) return;
        var grid = (Grid)((GridSplitter)sender).Parent;
        if (grid != Layout) StoreHeight(grid, .5);
        else if (sender == ColumnA) _state.LeftFraction = .5;
        else
        {
            double first = (1 - _state.ThirdFraction) * _state.LeftFraction;
            _state.ThirdFraction = (1 - first) / 2;
            _state.LeftFraction = first / (1 - _state.ThirdFraction);
        }
        ApplySizes();
        _changed();
        e.Handled = true;
    }

    internal void Equalize()
    {
        if (_state.Locked) return;
        _state.LeftFraction = _state.LeftTopFraction = _state.MiddleTopFraction = _state.RightTopFraction = .5;
        _state.ThirdFraction = 1.0 / 3;
        ApplySizes();
        _changed();
    }

    // Native WebView2 windows don't participate in WPF drag-and-drop routing.
    // Capture the mouse on the grip press and hit-test pane rectangles instead.
    private void BeginSwap(BrowserPane pane)
    {
        if (pane.Detached || IsExpanded || _state.Count == 1 || !CaptureMouse()) return;
        _drag = _panes.IndexOf(pane);
        Cursor = Cursors.SizeAll;
    }

    private int SwapTarget(MouseEventArgs e) => _panes.FindIndex(p => !p.Detached && p.IsVisible &&
        new Rect(p.RenderSize).Contains(e.GetPosition(p)));

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag < 0) return;
        int target = SwapTarget(e);
        if (target < 0 || target == _drag) SwapHint.IsOpen = false;
        else if (!SwapHint.IsOpen || SwapHint.PlacementTarget != _panes[target])
        {
            SwapHint.PlacementTarget = _panes[target];
            SwapTitle.Text = $"Поменять местами {_drag + 1} и {target + 1}";
            SwapHint.IsOpen = true;
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag < 0) return;
        int from = _drag, to = SwapTarget(e);
        ReleaseMouseCapture();
        e.Handled = true;
        if (to < 0 || from == to) return;

        _state.Swap(from, to);
        (_panes[from], _panes[to]) = (_panes[to], _panes[from]);
        // Reparenting fires visibility callbacks. Both panes must already point
        // at their own options and selected inner tab before that happens.
        _panes[from].SetPosition(from);
        _panes[to].SetPosition(to);
        _active = to;
        ArrangePanes(updatePositions: false);
        _changed();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag < 0 || IsMouseCaptured) return;
        SwapHint.IsOpen = false;
        Cursor = null;
        _drag = -1;
    }

    public void Dispose()
    {
        _disposed = true;
        Loaded -= RestoreTabWindows;
        _sleep.Stop();
        _scroll.Stop();
        foreach (var window in _floating.Values.ToArray()) window.Close();
        if (_drag >= 0) ReleaseMouseCapture();
        foreach (var pane in _panes) pane.Dispose();
    }
}
