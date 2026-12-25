using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace L1Browser;

internal partial class RegionPicker : Window
{
    private readonly RectangleGeometry _cutout = new();
    private Point? _anchor;
    private Int32Rect _selection;
    private Int32Rect _beforeDrag;

    internal static BitmapSource? Pick(Window owner, BitmapSource screenshot)
    {
        var picker = new RegionPicker(screenshot) { Owner = owner };
        return picker.ShowDialog() == true ? RegionCrop.Copy(screenshot, picker._selection) : null;
    }

    private RegionPicker(BitmapSource screenshot)
    {
        InitializeComponent();
        Surface.Width = screenshot.PixelWidth;
        Surface.Height = screenshot.PixelHeight;
        Preview.Source = screenshot;
        var bounds = new RectangleGeometry(new Rect(0, 0, Surface.Width, Surface.Height));
        Shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, bounds, _cutout);
        Contrast.Data = Outline.Data = _cutout;
        // Wait for CenterOwner so maximization uses the monitor containing the source panel.
        Loaded += (_, _) => WindowState = WindowState.Maximized;
    }

    private void StageResized(object sender, SizeChangedEventArgs e)
    {
        double scale = Math.Min(e.NewSize.Width / Surface.Width, e.NewSize.Height / Surface.Height);
        if (scale <= 0 || !double.IsFinite(scale)) return;
        Contrast.StrokeThickness = 3.5 / scale;
        Outline.StrokeThickness = 1.5 / scale;
    }

    private void StartDrag(object sender, MouseButtonEventArgs e)
    {
        if (!Surface.CaptureMouse()) return;
        _beforeDrag = _selection;
        _anchor = e.GetPosition(Surface);
        ShowSelection(Int32Rect.Empty);
        e.Handled = true;
    }

    private void ContinueDrag(object sender, MouseEventArgs e)
    {
        if (_anchor is Point origin)
            ShowSelection(RegionCrop.Bounds(origin, e.GetPosition(Surface), (int)Surface.Width, (int)Surface.Height));
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (_anchor is not Point origin) return;
        _anchor = null;
        Surface.ReleaseMouseCapture();
        ShowSelection(RegionCrop.Bounds(origin, e.GetPosition(Surface), (int)Surface.Width, (int)Surface.Height));
        e.Handled = true;
    }

    private void CancelDrag(object sender, MouseEventArgs e)
    {
        if (_anchor == null) return;
        _anchor = null;
        ShowSelection(_beforeDrag);
    }

    private void ShowSelection(Int32Rect rect)
    {
        _selection = rect;
        Shade.Visibility = rect.IsEmpty ? Visibility.Hidden : Visibility.Visible;
        _cutout.Rect = rect.IsEmpty ? Rect.Empty : new Rect(rect.X, rect.Y, rect.Width, rect.Height);
        bool valid = RegionCrop.CanCrop(rect);
        Confirm.IsEnabled = valid && _anchor == null;
        Status.Text = valid ? $"{rect.Width} × {rect.Height} пикс."
            : $"Выделите не меньше {RegionCrop.Minimum} × {RegionCrop.Minimum} пикс.";
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) DialogResult = false;
        else if (e.Key == Key.Enter && Confirm.IsEnabled) DialogResult = true;
        else return;
        e.Handled = true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void WindowChanged(object sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        Frame.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        Maximize.Content = max ? "\uE923" : "\uE922";
        Maximize.ToolTip = max ? "Восстановить" : "Развернуть";
    }
}
