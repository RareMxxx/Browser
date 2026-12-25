using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using L1Browser;

internal static class RegionCropTests
{
    private const int Width = 1280;
    private const int Height = 720;
    private static readonly Int32Rect Selection = new(100, 90, 401, 210);

    internal static void Run()
    {
        CheckBounds();
        foreach (var (width, height) in new[] { (640, 480), (3440, 1440), (768, 1200), (921, 683) })
        {
            foreach (int dpi in new[] { 96, 120, 144, 192 })
                CheckMapping(width, height, dpi);
        }
        foreach (var format in new[] { PixelFormats.Bgr24, PixelFormats.Bgra32, PixelFormats.Gray8, PixelFormats.Pbgra32 })
            CheckPixels(format);
        Console.WriteLine("Region crop tests passed.");
    }

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
    }

    private static void CheckBounds()
    {
        Check(!RegionCrop.CanCrop(new(0, 0, 3, 200)), "Reject narrow selection");
        Check(!RegionCrop.CanCrop(new(0, 0, 200, 3)), "Reject short selection");
        Check(RegionCrop.CanCrop(new(0, 0, 4, 4)), "Accept minimum selection");
        Check(RegionCrop.Bounds(new(1.05, 1.05), new(1.1, 1.1), Width, Height).IsEmpty, "No complete pixels");
        Check(RegionCrop.Bounds(new(99.7, 89.77), new(501.09, 300.6), Width, Height) == Selection, "Round edges inward");
        Check(RegionCrop.Bounds(new(-201, -4), new(-2, 81), Width, Height).IsEmpty, "Outside screenshot");
        Check(RegionCrop.Bounds(new(8000, -7), new(-101, 3200), Width, Height) == new Int32Rect(0, 0, Width, Height),
            "Clip drag to screenshot bounds");
    }

    private static void CheckMapping(int stageWidth, int stageHeight, int dpi)
    {
        // Model the uniform Viewbox scale, centered margins and monitor scaling.
        double zoom = dpi / 96d;
        double scale = Math.Min(stageWidth / (double)Width, stageHeight / (double)Height) * zoom;
        var toScreen = new Matrix(scale, 0, 0, scale,
            (stageWidth * zoom - Width * scale) / 2, (stageHeight * zoom - Height * scale) / 2);
        var toSource = toScreen;
        toSource.Invert();

        Point Map(Point point) => toSource.Transform(toScreen.Transform(point));
        Point start = new(Selection.X, Selection.Y);
        Point end = new(Selection.X + Selection.Width, Selection.Y + Selection.Height);
        foreach (var (a, b) in new[] { (start, end), (new Point(start.X, end.Y), new Point(end.X, start.Y)) })
        {
            string scenario = $"Selection at {stageWidth}x{stageHeight}, {dpi} DPI, from {a} to {b}";
            Check(RegionCrop.Bounds(Map(a), Map(b), Width, Height) == Selection, scenario);
            Check(RegionCrop.Bounds(Map(b), Map(a), Width, Height) == Selection, "Reverse " + scenario);
        }
    }

    private static void CheckPixels(PixelFormat format)
    {
        // Odd dimensions exercise unaligned rows in both the source and result.
        var source = new WriteableBitmap(31, 19, 144, 144, format, null);
        var full = new Int32Rect(0, 0, source.PixelWidth, source.PixelHeight);
        var area = new Int32Rect(3, 6, 13, 9);
        int bytesPerPixel = format.BitsPerPixel / 8;
        int sourceStride = full.Width * bytesPerPixel;
        int resultStride = area.Width * bytesPerPixel;
        var original = new byte[sourceStride * full.Height];
        new Random(0).NextBytes(original);
        source.WritePixels(full, original, sourceStride, 0);

        var result = RegionCrop.Copy(source, area);
        source.WritePixels(full, new byte[original.Length], sourceStride, 0);
        Check(result.IsFrozen && result is not CroppedBitmap && result.Format == format &&
            result.PixelWidth == area.Width && result.PixelHeight == area.Height &&
            result.DpiX == source.DpiX && result.DpiY == source.DpiY, $"Independent bitmap in {format}");

        var pixels = new byte[resultStride * area.Height];
        result.CopyPixels(pixels, resultStride, 0);
        for (int row = 0; row < area.Height; row++)
        {
            int offset = (area.Y + row) * sourceStride + area.X * bytesPerPixel;
            Check(pixels.AsSpan(row * resultStride, resultStride).SequenceEqual(original.AsSpan(offset, resultStride)),
                $"Exact pixel range in {format}, row {row}");
        }
        foreach (var invalid in new Int32Rect[] { new(0, 0, 3, 4), new(28, 0, 4, 4), new(0, 16, 4, 4) })
        {
            try { RegionCrop.Copy(source, invalid); }
            catch (ArgumentOutOfRangeException) { continue; }
            throw new InvalidOperationException($"Unexpectedly accepted {invalid}");
        }
    }
}
