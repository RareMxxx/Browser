using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace L1Browser;

public partial class Workspace : UserControl, IDisposable
{
    private readonly BrowserPane[] _panes = new BrowserPane[4];
    private readonly WorkspaceState _state;
    private int _active;

    internal Workspace(WorkspaceState state, Action changed, Action<string> openTab)
    {
        InitializeComponent();
        _state = state;
        Changed = changed;
        ApplySizes();
        for (int i = 0; i < _panes.Length; i++)
        {
            int index = i;
            var pane = _panes[i] = new BrowserPane(state, i);
            pane.Changed += changed;
            pane.OpenTab += openTab;
            pane.Activated += () => _active = index;
            Grid.SetRow(pane, i < 2 ? 0 : 2);
            (i % 2 == 0 ? LeftSide : RightSide).Children.Add(pane);
        }
    }

    private Action Changed { get; }
    internal void EditAddress(int? index = null) => _panes[index ?? _active].EditAddress();

    internal void HideBars(bool hide)
    {
        foreach (var pane in _panes) pane.HideBar(hide);
    }

    private static GridLength Star(double value) => new(value, GridUnitType.Star);

    private void ApplySizes()
    {
        Layout.ColumnDefinitions[0].Width = Star(_state.LeftFraction);
        Layout.ColumnDefinitions[2].Width = Star(1 - _state.LeftFraction);
        LeftSide.RowDefinitions[0].Height = Star(_state.LeftTopFraction);
        LeftSide.RowDefinitions[2].Height = Star(1 - _state.LeftTopFraction);
        RightSide.RowDefinitions[0].Height = Star(_state.RightTopFraction);
        RightSide.RowDefinitions[2].Height = Star(1 - _state.RightTopFraction);
    }

    private void ResizeFinished(object sender, RoutedEventArgs e)
    {
        var grid = (Grid)((GridSplitter)sender).Parent;
        // GridSplitter writes both star weights. Keep the ratio independent of DPI and window size.
        if (grid == Layout)
        {
            var cols = grid.ColumnDefinitions;
            _state.LeftFraction = cols[0].Width.Value / (cols[0].Width.Value + cols[2].Width.Value);
        }
        else
        {
            var rows = grid.RowDefinitions;
            double fraction = rows[0].Height.Value / (rows[0].Height.Value + rows[2].Height.Value);
            if (grid == LeftSide) _state.LeftTopFraction = fraction;
            else _state.RightTopFraction = fraction;
        }
        Changed();
    }

    private void ResetDivider(object sender, MouseButtonEventArgs e)
    {
        var grid = ((GridSplitter)sender).Parent;
        if (grid == Layout) _state.LeftFraction = .5;
        else if (grid == LeftSide) _state.LeftTopFraction = .5;
        else _state.RightTopFraction = .5;
        ApplySizes();
        Changed();
        e.Handled = true;
    }

    internal void Equalize()
    {
        _state.LeftFraction = _state.LeftTopFraction = _state.RightTopFraction = .5;
        ApplySizes();
        Changed();
    }

    public void Dispose()
    {
        foreach (var pane in _panes) pane.Dispose();
    }
}
