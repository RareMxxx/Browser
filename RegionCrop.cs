using System.Windows;
using System.Windows.Media.Imaging;

namespace L1Browser;

internal static class RegionCrop
{
    internal const int Minimum = 4;

    internal static Int32Rect Bounds(Point from, Point to, int width, int height)
    {
        // Round inward to avoid including any part of an unselected edge pixel.
        // Snap only numerical noise from the inverse Viewbox transform.
        const double epsilon = 1e-9;
        int left = (int)Math.Ceiling(Math.Clamp(Math.Min(from.X, to.X), 0, width) - epsilon);
        int right = (int)Math.Floor(Math.Clamp(Math.Max(from.X, to.X), 0, width) + epsilon);
        int top = (int)Math.Ceiling(Math.Clamp(Math.Min(from.Y, to.Y), 0, height) - epsilon);
        int bottom = (int)Math.Floor(Math.Clamp(Math.Max(from.Y, to.Y), 0, height) + epsilon);
        return right <= left || bottom <= top ? Int32Rect.Empty : new(left, top, right - left, bottom - top);
    }

    internal static bool CanCrop(Int32Rect rect) => rect.Width >= Minimum && rect.Height >= Minimum;

    internal static BitmapSource Copy(BitmapSource source, Int32Rect rect)
    {
        if (!CanCrop(rect) || rect.X < 0 || rect.Y < 0 ||
            rect.X > source.PixelWidth - rect.Width || rect.Y > source.PixelHeight - rect.Height)
            throw new ArgumentOutOfRangeException(nameof(rect));

        // Copy only the chosen pixels. A CroppedBitmap would retain the entire page.
        int stride = checked((rect.Width * source.Format.BitsPerPixel + 7) / 8);
        byte[] pixels = new byte[checked(stride * rect.Height)];
        source.CopyPixels(rect, pixels, stride, 0);
        var result = BitmapSource.Create(rect.Width, rect.Height, source.DpiX, source.DpiY,
            source.Format, source.Palette, pixels, stride);
        result.Freeze();
        return result;
    }
}
