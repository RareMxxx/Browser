using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal sealed class Capture(string root, Window main, FrameworkElement panel, bool record)
{
    private int _frame;

    private static BitmapSource Render(Window host)
    {
        if (host.Dispatcher != Application.Current.Dispatcher || !host.IsVisible)
            throw new InvalidOperationException("Expected visible test host");
        host.UpdateLayout();
        var scale = VisualTreeHelper.GetDpi(host);
        int X(double x) => (int)Math.Round(x * scale.DpiScaleX);
        int Y(double y) => (int)Math.Round(y * scale.DpiScaleY);
        var image = new RenderTargetBitmap(X(host.ActualWidth), Y(host.ActualHeight),
            scale.PixelsPerInchX, scale.PixelsPerInchY, PixelFormats.Pbgra32);
        image.Render(host);
        return image;
    }

    private void Save(BitmapSource image, string name)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = File.Create(Path.Combine(root, name + ".png"));
        encoder.Save(output);
    }

    internal void Shot(string name)
    {
        if (!panel.IsVisible) throw new InvalidOperationException("Panel hidden");
        var host = Window.GetWindow(panel);
        var image = Render(host);
        var scale = VisualTreeHelper.GetDpi(host);
        var offset = panel.TranslatePoint(new Point(), host);
        var rect = new Int32Rect((int)Math.Round(offset.X * scale.DpiScaleX), (int)Math.Round(offset.Y * scale.DpiScaleY),
            (int)Math.Round(panel.ActualWidth * scale.DpiScaleX), (int)Math.Round(panel.ActualHeight * scale.DpiScaleY));
        Save(new CroppedBitmap(image, rect), name);
        if (host != main || name.EndsWith("-closed") || name.EndsWith("-final")) Save(image, name + "-host");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Bounds bounds);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wparam, ref Bounds bounds);

    // Simulate monitor changes on the test HWND. Verify the DPI reported by WPF itself.
    private static async Task SetDpi(Window window, int dpi)
    {
        if (Math.Abs(VisualTreeHelper.GetDpi(window).PixelsPerInchX - dpi) > .5)
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (!GetWindowRect(handle, out var rect)) throw new InvalidOperationException("No bounds");
            rect.Right = rect.Left + (int)Math.Round(window.ActualWidth * dpi / 96);
            rect.Bottom = rect.Top + (int)Math.Round(window.ActualHeight * dpi / 96);
            SendMessage(handle, 0x02e0, dpi | dpi << 16, ref rect);
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        if (Math.Abs(VisualTreeHelper.GetDpi(window).PixelsPerInchX - dpi) > .5)
            throw new InvalidOperationException("WM_DPICHANGED ignored: " + dpi);
    }

    internal async Task Matrix(string step)
    {
        var host = Window.GetWindow(panel);
        var sidebar = (ColumnDefinition)main.FindName("SidebarColumn");
        double initialWidth = host.Width;
        foreach (int percent in new[] { 100, 125, 150 })
        {
            await SetDpi(host, percent * 96 / 100);
            foreach (bool narrow in new[] { true, false })
            {
                if (host == main) sidebar.Width = new GridLength(narrow ? 310 : 640);
                else host.Width = narrow ? host.MinWidth : 656;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var name = (narrow ? "narrow-" : "wide-") + step + (percent == 100 ? "" : "-" + percent);
                Shot(name);
                Console.WriteLine($"{name} {host.GetType().Name} {panel.ActualWidth:F1}x{panel.ActualHeight:F1} DIP at {percent}%");
                if ((panel.ActualWidth < 450) != narrow || !((TextBox)panel.FindName("Prompt")).IsVisible)
                    throw new InvalidOperationException("Unexpected panel layout: " + name);
            }
        }
        await SetDpi(host, 96);
        if (host != main) host.Width = initialWidth;
        else sidebar.Width = new GridLength(640);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private BitmapSource Frame()
    {
        var host = Window.GetWindow(panel);
        var background = Render(main);
        if (host == main) return background;
        var floating = Render(host);
        // Compose only our two WPF visuals using their actual relative device coordinates.
        var offset = host.PointToScreen(default) - main.PointToScreen(default);
        var canvas = new DrawingVisual();
        using (var dc = canvas.RenderOpen())
        {
            dc.DrawImage(background, new Rect(0, 0, background.PixelWidth, background.PixelHeight));
            dc.DrawImage(floating, new Rect(offset.X, offset.Y, floating.PixelWidth, floating.PixelHeight));
        }
        var result = new RenderTargetBitmap(background.PixelWidth, background.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        result.Render(canvas);
        return result;
    }

    // Sample the actual window on the STA. Do not copy any desktop pixels.
    internal async Task Hold(int count)
    {
        if (!record) return;
        Directory.CreateDirectory(Path.Combine(root, "frames"));
        for (int i = 0; i < count; i++)
        {
            var next = Task.Delay(125);
            Save(Frame(), $"frames/frame{_frame++:D4}");
            await next;
        }
    }
}
