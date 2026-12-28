using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using L1Browser;

internal sealed partial class Suite
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint hwnd, out Bounds bounds);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wparam, ref Bounds bounds);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wparam, nint lparam);

    private static IEnumerable<T> Descendants<T>(DependencyObject source)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(source); i++)
        {
            var child = VisualTreeHelper.GetChild(source, i);
            if (child is T t) yield return t;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static bool Clickable(Button button)
    {
        if (!button.IsVisible || !button.IsEnabled || !button.IsHitTestVisible ||
            button.ActualWidth < 16 || button.ActualHeight < 16 || Window.GetWindow(button) is not { } window) return false;
        var point = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), window);
        var hit = window.InputHitTest(point);
        if (hit is not DependencyObject element || (element != button && !button.IsAncestorOf(element))) return false;
        // A visible caption child can still behave as draggable non-client area.
        var screen = window.PointToScreen(point);
        var packed = ((int)screen.Y << 16) | ((int)screen.X & 0xffff);
        return SendMessage(new WindowInteropHelper(window).Handle, 0x0084, 0, packed) == 1; // WM_NCHITTEST, HTCLIENT
    }

    private Button? Toggle(Window window)
    {
        if (window == main && main.FindName("Addresses") is Button standard && Clickable(standard)) return standard;
        return Descendants<Button>(window).FirstOrDefault(b =>
            (b.Name.Contains("Addresses", StringComparison.OrdinalIgnoreCase) ||
             b.ToolTip?.ToString()?.Contains("адрес", StringComparison.OrdinalIgnoreCase) == true)
            && !Descendants<BrowserPane>(window).Any(p => p.IsAncestorOf(b)) && Clickable(b));
    }

    private async Task Press(Window window, string name)
    {
        var button = Toggle(window);
        Check(button != null, name + " address toggle hit-test");
        if (button == null) return;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();
    }

    private void Bars(BrowserPane pane, bool hidden, string label)
    {
        var field = (TextBox)Get(pane, "Location");
        var strip = (FrameworkElement)Get(pane, "InnerStrip");
        var headers = (Panel)Get(pane, "InnerHeaders");
        Check(hidden ? !field.IsVisible : field.IsVisible && field.ActualWidth > 5, label + $" hidden={hidden}");
        Check(strip.IsVisible && strip.ActualHeight > 0 && headers.Children.Count >= 2 &&
            headers.Children.Cast<UIElement>().Any(h => h.IsVisible && h.RenderSize.Width > 0), label + " inner headers visible");
    }

    private void Snapshot(Window window, string name)
    {
        var dpi = VisualTreeHelper.GetDpi(window);
        var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(window); // WPF only. Native WebView2 content is captured separately.
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(root, name + ".png"));
        png.Save(file);
    }

    private async Task RoundTrip(Window window, BrowserPane pane, string label)
    {
        await Idle();
        Console.WriteLine($"{label} {window.ActualWidth}x{window.ActualHeight} DIP, {VisualTreeHelper.GetDpi(window).PixelsPerInchX} DPI");
        Bars(pane, false, label);
        Snapshot(window, label);
        await Press(window, label);
        Bars(pane, true, label);
        Snapshot(window, label + "-hidden");
        await Press(window, label + " restore");
        Bars(pane, false, label + " restored");
    }

    private async Task Addresses(BrowserPane pane)
    {
        main.Width = main.MinWidth;
        main.Height = main.MinHeight;
        await RoundTrip(main, pane, "min");
        if (Tabs.ItemContainerGenerator.ContainerFromIndex(Tabs.SelectedIndex) is FrameworkElement item)
        {
            var bounds = item.TransformToAncestor(Tabs).TransformBounds(new Rect(item.RenderSize));
            Check(Rect.Intersect(bounds, new Rect(Tabs.RenderSize)).Width >= Math.Min(bounds.Width, Tabs.ActualWidth) - 5,
                "selected workspace remains visible at minimum width");
        }
        main.Width = 1100;
        main.Height = 720;
        await RoundTrip(main, pane, "normal");
        main.WindowState = WindowState.Maximized;
        await RoundTrip(main, pane, "max");
        main.WindowState = WindowState.Normal;
        await Idle();

        var native = new WindowInteropHelper(main).Handle;
        int original = (int)VisualTreeHelper.GetDpi(main).PixelsPerInchX;
        foreach (int dpi in new[] { 120, 144, 192, original })
        {
            if (!GetWindowRect(native, out var rect)) throw new InvalidOperationException("Window bounds");
            SendMessage(native, 0x02e0, dpi | dpi << 16, ref rect); // simulated WM_DPICHANGED on this test HWND only
            await Idle();
            if (Math.Abs(VisualTreeHelper.GetDpi(main).PixelsPerInchX - dpi) > .5)
            {
                Check(false, $"simulated {dpi} DPI (WPF ignored WM_DPICHANGED)");
                continue;
            }
            if (dpi != original) await RoundTrip(main, pane, "dpi" + dpi);
        }

        Call(main, "ToggleAutoHide");
        await Idle();
        var compact = (Button)Get(pane, "CompactAddresses");
        Check(Clickable(compact), "URL toggle stays available in compact mode");
        compact.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();
        Bars(pane, false, "compact URL control restores addresses");
        Snapshot(main, "auto-hide");
        Call(main, "ToggleAutoHide");
        await Idle();
        Check(Toggle(main) != null, "address toggle after exiting AutoHide");
        var host = await Detach(pane);
        host.Width = host.MinWidth;
        host.Height = host.MinHeight;
        await RoundTrip(host, pane, "floating-min");
        host.WindowState = WindowState.Maximized;
        await RoundTrip(host, pane, "floating-max");
        host.Close();
        await Idle();
        Check(Window.GetWindow(pane) == main, "floating pane reattached");
    }

    private async Task<Window> Detach(BrowserPane pane)
    {
        Call(Current, "ToggleDetach", pane);
        await Idle();
        var host = Window.GetWindow(pane);
        if (host == null || host == main || !host.IsVisible) throw new InvalidOperationException("Detach failed");
        return host;
    }

    private async Task HideForRestart(BrowserPane pane)
    {
        await Press(main, "hide before shutdown");
        Call(pane, "NewInner", Url("temporary"));
        await Ready(pane, "temporary");
        Bars(pane, true, "add tab with hidden addresses");
        Call(pane, "CloseInner");
        await Idle();
        Bars(pane, true, "close tab with hidden addresses");
        Call(pane, "SelectInner", 0);
        await Ready(pane, "first");
        Bars(pane, true, "switch with hidden addresses");
        Call(pane, "SelectInner", 2);
        await Idle();
        Bars(pane, true, "before restart");
    }

    private async Task RestoredBars(BrowserPane pane)
    {
        Check((bool)Get(Get(main, "_session"), "HideAddresses"), "saved HideAddresses in new process");
        Bars(pane, true, "after restart");
        Snapshot(main, "restart");
        await Press(main, "restore after restart");
        Bars(pane, false, "restored after restart");
    }
}
