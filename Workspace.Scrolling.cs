using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace L1Browser;

public partial class Workspace
{
    private readonly DispatcherTimer _scroll = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private bool _readingScroll;
    private int _scrollGeneration;
    private CoreWebView2? _leader;
    private double _lastScroll;

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out System.Drawing.Point cursor);

    private void RefreshScroll()
    {
        InvalidateScroll();
        _scroll.IsEnabled = !_disposed && _state.SyncScroll &&
            (_floating.Count > 1 || (IsVisible && (_floating.Count > 0 || (_state.Count > 1 && !IsExpanded))));
    }

    private void InvalidateScroll()
    {
        _scrollGeneration++;
        _leader = null;
    }

    private BrowserPane? ScrollSource(BrowserPane[] pages)
    {
        // A wheel scroll over a native WebView need not transfer keyboard focus.
        var foreground = pages.Where(p => Window.GetWindow(p)?.IsActive == true).ToArray();
        if (GetCursorPos(out var cursor))
        {
            var point = new Point(cursor.X, cursor.Y);
            foreach (var pane in foreground)
                if (new Rect(pane.RenderSize).Contains(pane.PointFromScreen(point))) return pane;
        }
        return foreground.FirstOrDefault(p => p.IsKeyboardFocusWithin || p == Active) ?? foreground.FirstOrDefault();
    }

    private const string ReadScroll = """
        (() => {
            const page = document.scrollingElement;
            if (!page || page.scrollHeight <= page.clientHeight) return null;
            return [page.scrollTop, page.scrollHeight - page.clientHeight];
        })()
        """;

    private static async Task<string?> ExecuteScroll(CoreWebView2 core, string script)
    {
        try
        {
            return await core.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or TimeoutException
            or NotSupportedException or OperationCanceledException)
        {
            // The page can navigate, suspend, or close before the read completes.
            return null;
        }
    }

    private async void SyncScrollTick(object? sender, EventArgs e)
    {
        if (!_scroll.IsEnabled || _readingScroll || _disposed || _drag >= 0) return;
        _readingScroll = true;
        try
        {
            var pages = Panes.Where(p => p.IsVisible && p.Core != null &&
                Window.GetWindow(p) is { WindowState: not WindowState.Minimized }).ToArray();
            if (pages.Length < 2 || ScrollSource(pages) is not { Core: { } source } leader) return;
            int generation = _scrollGeneration;
            string? json = await ExecuteScroll(source, ReadScroll);
            if (_disposed || generation != _scrollGeneration || !leader.IsVisible || leader.Core != source) return;
            if (json is not { Length: <= 100 } ||
                JsonSerializer.Deserialize<double[]>(json) is not [double top, double range] ||
                !double.IsFinite(top) || !double.IsFinite(range) || range <= 0 || top < 0 || top > range) return;

            // Ignore subpixel rounding when the pointer crosses into a follower,
            // but still catch the first wheel event before the next timer tick.
            double ratio = top / range;
            bool align = _leader == null || Math.Abs(top - _lastScroll * range) >= (_leader == source ? .5 : 1.5);
            _leader = source;
            _lastScroll = ratio;
            if (!align) return;

            // The only data shared is the bounded number. No page messages, host
            // objects, URLs, or page-provided strings are passed between sites.
            string script = $$"""
                (() => {
                    const page = document.scrollingElement;
                    if (page) page.scrollTo({
                        top: (page.scrollHeight - page.clientHeight) * {{ratio.ToString("R", CultureInfo.InvariantCulture)}},
                        behavior: "instant"
                    });
                })()
                """;
            await Task.WhenAll(pages.Where(p => p != leader && p.IsVisible && p.Core != null)
                .Select(p => ExecuteScroll(p.Core!, script)));
        }
        catch (JsonException)
        {
            // Treat a page that returned an unexpected value as non-scrollable.
        }
        finally
        {
            _readingScroll = false;
        }
    }
}
