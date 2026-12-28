using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.IO;

namespace L1Browser;

internal static partial class TabTests
{
    // Only send messages to the test process's own window. Never move the
    // desktop cursor or inject clicks into other apps.
    [DllImport("user32.dll")] private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);

    private static void ScreenShot(Window host, string name)
    {
        nint hwnd = new WindowInteropHelper(host).Handle;
        var bounds = host.PointToScreen(new Point(host.ActualWidth, host.ActualHeight)) - host.PointToScreen(default);
        nint owner = GetDC(hwnd), dc = CreateCompatibleDC(owner);
        nint bitmap = CreateCompatibleBitmap(owner, (int)bounds.X, (int)bounds.Y);
        nint previous = SelectObject(dc, bitmap);
        try
        {
            if (!PrintWindow(hwnd, dc, 2)) throw new InvalidOperationException("PrintWindow");
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(App.DataFolder, name + ".png"));
            encoder.Save(file);
        }
        finally
        {
            SelectObject(dc, previous);
            DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(hwnd, owner);
        }
    }

    private static void MouseMessage(Window window, uint message, Point point)
    {
        var offset = point - window.PointToScreen(default);
        var state = new byte[256];
        GetKeyboardState(state);
        var flags = (byte[])state.Clone();
        bool down = message != 0x0202;
        flags[1] = (byte)(down ? 128 : 0);
        SetKeyboardState(flags);
        try
        {
            SendMessage(new WindowInteropHelper(window).Handle, message, down ? 1 : 0,
                ((int)Math.Round(offset.Y) << 16) | ((int)Math.Round(offset.X) & 0xffff));
        }
        finally { SetKeyboardState(state); }
    }

    private static async Task Gestures(MainWindow main, BrowserPane a, BrowserPane b)
    {
        main.Activate();
        main.UpdateLayout();
        await Task.Delay(170);
        var original = a.Core;
        var destination = b.Core;
        static Point Header(BrowserPane pane, int i) =>
            ((FrameworkElement)pane.InnerHeaders.Children[i]).PointToScreen(new(35, 13));
        static void Drag(BrowserPane pane, int index, Point point, Point? start = null)
        {
            Window host = Window.GetWindow(pane);
            host.Activate();
            host.UpdateLayout();
            Point from = start ?? Header(pane, index);
            // Prime WPF's mouse input provider even if the physical pointer is on a different monitor.
            if (!Mouse.Capture(host, CaptureMode.SubTree)) throw new InvalidOperationException("Cannot prime test input");
            MouseMessage(host, 0x0200, from);
            MouseMessage(host, 0x0201, from);
            if (!pane.IsMouseCaptured)
                Console.WriteLine($"At {from} in {host.Title}: host active {host.IsActive}, mouse {Mouse.GetPosition(host)}, captured {Mouse.Captured}, hit {Mouse.DirectlyOver}");
            Check(pane.IsMouseCaptured, "left button captures tab header");
            MouseMessage(host, 0x0200, point);
        }
        static void Release(BrowserPane pane, Point point) =>
            MouseMessage(Window.GetWindow(pane), 0x0202, point);

        var gap = Header(b, 0);
        Drag(a, 0, gap);
        main.UpdateLayout();
        Check(b.InnerDropMarker.IsVisible && a.IsMouseCaptured, "visible drop marker");
        ScreenShot(main, "drag");
        SendMessage(new WindowInteropHelper(main).Handle, 0x0100, 0x1B, 1);
        SendMessage(new WindowInteropHelper(main).Handle, 0x0101, 0x1B, 1);
        Check(!a.IsMouseCaptured && !b.InnerDropMarker.IsVisible, "Escape clears capture and marker");
        Release(a, gap);
        Check(a.Core == original && b.Core == destination, "no mutation after Escape");
        Drag(a, 0, gap);
        a.ReleaseMouseCapture();
        Release(a, gap);
        Check(a.Core == original && !b.InnerDropMarker.IsVisible, "lost capture cancels");
        Drag(a, 0, gap);
        Release(a, gap);
        Check(a.Empty && b.Core == original && b.Model.SelectedInner == 0, "drag to left of existing tab");
        await Task.Delay(100);
        var end = b.InnerStrip.PointToScreen(new(290, 12));
        Drag(b, 0, end);
        Release(b, end);
        Check(b.Model.SelectedInner == 1 && b.Core == original, "drag to reorder");
        await Task.Delay(100);
        var outside = main.PointToScreen(new(main.ActualWidth + 40, 100));
        Drag(b, 1, outside);
        Release(b, outside);
        await Task.Delay(200);
        var window = main.OpenPanes.Single(p => p.IsTabWindow);
        Check(window.Core == original && b.Core == destination, "drag outside browser creates standalone window");
        // A second independent window on the left. Keep both tab strips visible.
        b.Workspace.TearOff(b, 0, new Point(110, 220));
        var second = main.OpenPanes.Single(p => p.IsTabWindow && p != window);
        var secondHost = Window.GetWindow(second);
        await Task.Delay(200);
        var secondGap = Header(second, 0);
        Drag(window, 0, secondGap);
        Release(window, secondGap);
        Check(window.TimerStopped && second.Core == original && second.InnerCount == 2, "transfer between existing standalone windows");
        await Task.Delay(80);
        var target = Header(a, 0);
        Drag(second, 0, target);
        Release(second, target);
        Check(a.Core == original && second.Core == destination, "drag back to grid");
        ((Button)LogicalTreeHelper.FindLogicalNode(secondHost, "FloatReattach")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(b.Core == destination && !main.OpenPanes.Any(p => p.IsTabWindow), "return the other window");
        main.Activate();
        main.UpdateLayout();
        await Task.Delay(120);
        var page = b.Viewport.PointToScreen(new(110, 80));
        Drag(a, 0, page);
        Check(b.InnerDropMarker.IsVisible, "native WebView2 child is a drop target");
        Release(a, page);
        Check(b.Core == original && b.Model.SelectedInner == 1, "drop on live page appends a tab");
        b.MoveInnerTo(1, a, 0);

        a.Workspace.ChangeCount(1);
        main.UpdateLayout();
        await Task.Delay(150);
        Check(!a.InnerStrip.IsVisible && !a.PageGrip.IsVisible && a.Location.IsVisible &&
            a.Back.IsVisible && a.Forward.IsVisible && a.PageMenu.IsVisible, "single page keeps navigation and page tools");
        var caption = (FrameworkElement)main.Tabs.ItemContainerGenerator.ContainerFromIndex(main.Tabs.SelectedIndex);
        Drag(a, 0, outside, caption.PointToScreen(new(42, 16)));
        Release(a, outside);
        await Task.Delay(180);
        var torn = main.OpenPanes.Single(p => p.IsTabWindow);
        Check(torn.Core == original && a.Empty && torn.InnerStrip.IsVisible, "caption tears off the only tab");
        var reattach = (Button)LogicalTreeHelper.FindLogicalNode(Window.GetWindow(torn), "FloatReattach");
        reattach.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        main.UpdateLayout();
        Check(a.Core == original && !a.InnerStrip.IsVisible && !main.OpenPanes.Any(p => p.IsTabWindow),
            "returning the only tab keeps its live page and a single header");
        a.Workspace.ChangeCount(2);
        main.UpdateLayout();
        Check(a.InnerStrip.IsVisible && a.PageGrip.IsVisible && b.Core == destination, "grid and hidden page restored");
    }
}
