using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using L1Browser;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        var app = new Application();
        using var view = new WebView2
        {
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(AppContext.BaseDirectory, "FilterTest.WebView2")
            }
        };
        var window = new Window
        {
            Content = view, Width = 200, Height = 100, ShowInTaskbar = false, ShowActivated = false,
            Opacity = 0, WindowStyle = WindowStyle.None
        };
        window.Loaded += async (_, _) =>
        {
            try
            {
                CheckShortcuts();
                await view.EnsureCoreWebView2Async().WaitAsync(TimeSpan.FromSeconds(40));
                await Run(view.CoreWebView2);
                Console.WriteLine("Shortcut and WebView2 filter tests passed.");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run(window);
    }

    private static void CheckShortcuts()
    {
        var session = new BrowserSession();
        foreach (var binding in Hotkey.Defaults)
            if (Hotkey.Match(session, binding.Key, binding.Modifiers) != binding.Id)
                throw new InvalidOperationException($"Unreachable shortcut {binding.Id}");
        session.Keys = new()
        {
            ["inner"] = "Ctrl+W", ["close"] = "Ctrl+V", ["settings"] = null!,
            ["closeInner"] = "Ctrl+Alt+T", ["mute"] = "F8", ["unknown"] = "F6"
        };
        Hotkey.Normalize(session);
        if (session.Keys.Count != 1 || Hotkey.Match(session, Key.F8, ModifierKeys.None) != "mute" ||
            Hotkey.Match(session, Key.W, ModifierKeys.Control) != "close" ||
            Hotkey.Match(session, Key.V, ModifierKeys.Control) != null)
            throw new InvalidOperationException("Invalid imported shortcuts");
    }

    private static async Task Run(CoreWebView2 core)
    {
        // Fulfill all requests in memory, including the mock ad script.
        core.AddWebResourceRequestedFilter("https://*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.Document);
        core.WebResourceRequested += (_, e) =>
        {
            bool page = e.ResourceContext == CoreWebView2WebResourceContext.Document;
            string data = page
                ? "<!doctype html><script src='https://ads.doubleclick.net/test.js'></script>"
                : "window.loadedAd = true;";
            e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(data)),
                200, "OK", "Cache-Control: no-store\r\nContent-Type: " + (page ? "text/html" : "text/javascript"));
        };
        var session = new BrowserSession();
        using var blocker = new AdBlock(core, session);
        async Task Check(bool expected, string scenario)
        {
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Loaded(object? sender, CoreWebView2NavigationCompletedEventArgs e) => ready.TrySetResult(e.IsSuccess);
            core.NavigationCompleted += Loaded;
            core.Navigate("https://test.example/" + scenario);
            bool loaded = await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            core.NavigationCompleted -= Loaded;
            string value = await core.ExecuteScriptAsync("!!window.loadedAd");
            if (!loaded || value != (expected ? "true" : "false"))
                throw new InvalidOperationException($"{scenario} failed, navigation={loaded}, script={value}");
        }
        await Check(true, "default");
        session.BlockAds = true;
        blocker.Refresh();
        await Check(false, "enabled");
        session.AllowedSites.Add("test.example");
        await Check(true, "exception");
        session.AllowedSites.Clear();
        await Check(false, "removed");
        session.BlockAds = false;
        blocker.Refresh();
        await Check(true, "off");
    }
}
