using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace L1Browser;

// Only a focused, visible controller has a session. No WebMessage, host object,
// document script or DOM modification. The isolated observer is a remote object
// owned by the controller, with one outstanding wait instead of a polling loop.
internal sealed partial class WebSpelling
{
    private readonly WebView2 _view;
    private readonly CoreWebView2 _core;
    private readonly Func<bool> _active;
    private int _version;
    private Task<int>? _context;
    private string? _observer;
    private Window? _host;
    private Popup? _popup;
    private bool _focused;
    private int _request;

    internal WebSpelling(WebView2 view, Func<bool> active)
    {
        _view = view;
        _core = view.CoreWebView2;
        _active = active;
        view.GotFocus += (_, _) => { _focused = true; Start(); };
        view.LostFocus += (_, _) => { _focused = false; Stop(); };
        view.Unloaded += (_, _) => Stop();
        view.IsVisibleChanged += (_, _) => { if (!view.IsVisible) Stop(); else Ready(); };
        view.SizeChanged += (_, _) => Dismiss();
        view.ZoomFactorChanged += (_, _) => Dismiss();
        _core.NavigationStarting += (_, _) => { _context = null; Stop(); };
        _core.NavigationCompleted += (_, e) => { if (e.IsSuccess) Ready(); };
        _core.ProcessFailed += (_, _) => Stop();
        _focused = view.IsFocused;
    }

    private bool Active => _focused && _view.IsVisible && _active();

    private static bool Recoverable(Exception ex) => ex is COMException or InvalidOperationException
        or ArgumentException or NotSupportedException or JsonException or KeyNotFoundException or OperationCanceledException;

    private async Task<JsonElement> Cdp(string operation, object args) =>
        JsonSerializer.Deserialize<JsonElement>(await _core.CallDevToolsProtocolMethodAsync(operation, JsonSerializer.Serialize(args)));

    private Task<JsonElement> Call(string objectId, string functionDeclaration, params object[] arguments) =>
        Cdp("Runtime.callFunctionOn", new { objectId, functionDeclaration, arguments, awaitPromise = true, returnByValue = true });

    // Allocate just a blank execution context for the foreground tab on load.
    // The first fast click can otherwise precede the cold CDP handshake.
    private async void Ready()
    {
        if (!_view.IsVisible || !_active()) return;
        if (_focused) { Start(); return; }
        if (_context != null) return;
        var setup = _context = CreateContext();
        try { await setup; }
        catch (Exception ex) when (Recoverable(ex)) { if (_context == setup) _context = null; }
    }

    private async Task<int> CreateContext()
    {
        var tree = await Cdp("Page.getFrameTree", new { });
        var frameId = tree.GetProperty("frameTree").GetProperty("frame").GetProperty("id").GetString();
        var world = await Cdp("Page.createIsolatedWorld", new { frameId, worldName = "L1Browser.LocalSpelling" });
        return world.GetProperty("executionContextId").GetInt32();
    }

    private async void Start()
    {
        if (!Active || _host != null || Window.GetWindow(_view) is not { } host) return;
        _host = host;
        host.Deactivated += Deactivate;
        host.LocationChanged += Moved;
        int version = ++_version;
        try
        {
            int contextId = await (_context ??= CreateContext());
            if (_version != version || !Active) return;
            var result = await Cdp("Runtime.evaluate", new { contextId, expression = Observer, timeout = 250 });
            if (!result.GetProperty("result").TryGetProperty("objectId", out var handle) || handle.GetString() is not { } id) return;
            if (_version != version || !Active) { Release(id); return; }
            _observer = id;
            while (_version == version && Active)
            {
                var message = await Call(id, "function(){return this.next()}");
                if (_version != version || !Active) break;
                var value = message.GetProperty("result").GetProperty("value");
                Dismiss();
                if (value.ValueKind == JsonValueKind.Null) break;
                if (value.ValueKind == JsonValueKind.Object)
                    Suggest(id, _request, value);
            }
        }
        catch (Exception ex) when (Recoverable(ex)) { if (_version == version) _context = null; }
        finally { if (_version == version) Stop(); }
    }

    private void Moved(object? sender, EventArgs e) => Dismiss();
    private void Deactivate(object? sender, EventArgs e) => Stop();

    private void Stop()
    {
        ++_version;
        Dismiss();
        if (_host is { } host)
        {
            host.Deactivated -= Deactivate;
            host.LocationChanged -= Moved;
            _host = null;
        }
        if (_observer is { } id)
        {
            _observer = null;
            Release(id);
        }
    }

    private async void Release(string id)
    {
        try
        {
            await Call(id, "function(){this.stop()}");
            await Cdp("Runtime.releaseObject", new { objectId = id });
        }
        catch (Exception ex) when (Recoverable(ex)) { } // Document already gone.
    }

    private void Dismiss()
    {
        _request++;
        if (_popup != null) _popup.IsOpen = false;
        _popup = null;
    }

    private async void Suggest(string id, int request, JsonElement hit)
    {
        try
        {
            if (hit.GetProperty("word").GetString() is not { Length: >= 2 and <= 64 } word) return;
            int serial = hit.GetProperty("serial").GetInt32();
            double x = hit.GetProperty("x").GetDouble() * _view.ZoomFactor;
            double y = hit.GetProperty("y").GetDouble() * _view.ZoomFactor;
            if (!(x >= 0 && x < _view.ActualWidth && y >= 0 && y < _view.ActualHeight)) return;
            var choices = await LocalSpelling.SuggestAsync(word);
            if (choices.Length == 0 || !Active || request != _request || _observer != id) return;
            var rows = new StackPanel();
            foreach (var choice in choices.Take(Math.Clamp((int)((y - 15) / 27), 3, 5)))
            {
                var button = new Button
                {
                    Content = choice, FontFamily = System.Windows.Documents.TextElement.GetFontFamily(_view), FontSize = 14, Focusable = false,
                    Height = 27, MinWidth = 110, MaxWidth = 280, Padding = new Thickness(12, 0, 12, 0)
                };
                button.Click += (_, _) => Apply(id, request, serial, choice);
                rows.Children.Add(button);
            }
            var frame = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(27, 32, 42)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(77, 102, 113)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4), Child = rows
            };
            frame.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _popup = new Popup
            {
                Focusable = false, StaysOpen = true, AllowsTransparency = true,
                PlacementTarget = _view, Placement = PlacementMode.Top,
                PlacementRectangle = new Rect(Math.Max(0, x - frame.DesiredSize.Width / 2), y - 5, 0, 0),
                Child = frame
            };
            _popup.IsOpen = true;
        }
        catch (Exception ex) when (Recoverable(ex)) { Dismiss(); }
    }

    private async void Apply(string id, int request, int serial, string choice)
    {
        if (request != _request || _observer != id || !Active) return;
        Dismiss();
        try
        {
            await Call(id, "function(n,text){this.apply(n,text)}", new { value = serial }, new { value = choice });
        }
        catch (Exception ex) when (Recoverable(ex)) { }
    }
}
