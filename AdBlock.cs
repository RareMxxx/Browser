using Microsoft.Web.WebView2.Core;

namespace L1Browser;

internal sealed class AdBlock : IDisposable
{
    private const CoreWebView2WebResourceContext All = CoreWebView2WebResourceContext.All;
    private const CoreWebView2WebResourceRequestSourceKinds Frames = CoreWebView2WebResourceRequestSourceKinds.Document;
    private readonly CoreWebView2 _core;
    private readonly BrowserSession _session;
    private bool _enabled;
    private string _page;

    internal AdBlock(CoreWebView2 core, BrowserSession session)
    {
        _core = core;
        _session = session;
        _page = core.Source;
        core.NavigationStarting += Starting;
        core.NavigationCompleted += Completed;
        Refresh();
    }

    private void Starting(object? sender, CoreWebView2NavigationStartingEventArgs e) => _page = e.Uri;
    private void Completed(object? sender, CoreWebView2NavigationCompletedEventArgs e) => _page = _core.Source;

    internal void Refresh()
    {
        if (_enabled == _session.BlockAds) return;
        if (!_session.BlockAds) { Disconnect(); return; }
        _core.AddWebResourceRequestedFilter("*", All, Frames);
        _core.WebResourceRequested += Filter;
        _enabled = true;
    }

    private void Filter(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        // Never block a navigation. Only intercept requests from page documents.
        if (e.ResourceContext == CoreWebView2WebResourceContext.Document ||
            !AdRules.Matches(_session, _page, e.Request.Uri)) return;
        e.Response = _core.Environment.CreateWebResourceResponse(null, 403, "Blocked by L1", "Cache-Control: no-store");
    }

    private void Disconnect()
    {
        if (!_enabled) return;
        _enabled = false;
        _core.WebResourceRequested -= Filter;
        _core.RemoveWebResourceRequestedFilter("*", All, Frames);
    }

    public void Dispose()
    {
        try
        {
            Disconnect();
            _core.NavigationStarting -= Starting;
            _core.NavigationCompleted -= Completed;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The browser process may have exited before the controller.
        }
    }
}
