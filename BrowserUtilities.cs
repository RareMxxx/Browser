using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace L1Browser;

internal static class BrowserUtilities
{
    private static BrowserMonitor? _monitor;
    private static bool _capturing;

    internal static void Monitor(Func<IEnumerable<(string Label, CoreWebView2? Core)>> sources)
    {
        if (_monitor == null)
        {
            _monitor = new BrowserMonitor(sources) { Owner = Application.Current.MainWindow };
            _monitor.Closed += (_, _) => _monitor = null;
        }
        _monitor.Show();
        _monitor.Activate();
    }

    internal static async void Screenshot(CoreWebView2? core)
    {
        var owner = Application.Current.MainWindow;
        if (_capturing || owner is not { IsVisible: true }) return;
        if (core == null)
        {
            MessageBox.Show(owner, "Сначала откройте страницу.", "Снимок страницы");
            return;
        }
        _capturing = true;
        try
        {
            byte[] png = await CapturePage(core);
            if (!owner.IsVisible) return;
            var picker = new SaveFileDialog
            {
                Title = "Сохранить снимок всей страницы",
                FileName = $"L1-{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png",
                DefaultExt = ".png",
                Filter = "Изображение PNG|*.png",
                OverwritePrompt = true
            };
            if (picker.ShowDialog(owner) == true) await SaveImage(picker.FileName, png);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or COMException or InvalidOperationException
                                   or ArgumentException or FormatException or JsonException or NotSupportedException
                                   or InvalidDataException or KeyNotFoundException or TimeoutException)
        {
            if (owner.IsVisible)
                MessageBox.Show(owner, ex is InvalidDataException ? ex.Message :
                    "Не удалось сохранить снимок. Проверьте, что страница загрузилась и папка доступна.",
                    "Снимок страницы", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _capturing = false; }
    }

    internal static async Task<byte[]> CapturePage(CoreWebView2 core)
    {
        using var metrics = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}")
            .WaitAsync(TimeSpan.FromSeconds(10)));
        var area = metrics.RootElement.GetProperty("cssContentSize");
        double width = Math.Ceiling(area.GetProperty("width").GetDouble());
        double height = Math.Ceiling(area.GetProperty("height").GetDouble());
        string pixelRatio = await core.ExecuteScriptAsync("window.devicePixelRatio").WaitAsync(TimeSpan.FromSeconds(5));
        double ratio = JsonSerializer.Deserialize<double?>(pixelRatio) ?? 1;
        double scale = CaptureScale(width, height, ratio);
        var args = JsonSerializer.Serialize(new
        {
            format = "png",
            fromSurface = true,
            captureBeyondViewport = true,
            clip = new { x = area.GetProperty("x").GetDouble(), y = area.GetProperty("y").GetDouble(), width, height, scale }
        });
        string result = await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", args)
            .WaitAsync(TimeSpan.FromSeconds(30));
        return await Task.Run(() =>
        {
            using var json = JsonDocument.Parse(result);
            var bytes = json.RootElement.GetProperty("data").GetBytesFromBase64();
            if (bytes.Length < 8 || bytes[0] != 0x89 || !bytes.AsSpan(1, 7).SequenceEqual("PNG\r\n\x1a\n"u8))
                throw new InvalidDataException("WebView2 не вернул изображение PNG.");
            return bytes;
        });
    }

    internal static double CaptureScale(double width, double height, double pixelRatio)
    {
        // Bound both the renderer surface and the base64 data transferred over CDP.
        if (width is <= 0 or > 200000 || height is <= 0 or > 200000 ||
            !double.IsFinite(width + height + pixelRatio) || pixelRatio <= 0)
            throw new InvalidDataException("Невозможно определить размер страницы или она слишком длинная.");
        double fit = Math.Min(16000 / Math.Max(width, height), Math.Sqrt(20_000_000 / (width * height)));
        return Math.Min(1, fit / Math.Max(1, pixelRatio));
    }

    private static async Task SaveImage(string path, byte[] png)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
        try
        {
            await using (stream) await stream.WriteAsync(png);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
