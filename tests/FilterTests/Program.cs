using System.IO;
using System.Text;
using System.Text.Json;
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
                await CheckCapture(view.CoreWebView2);
                Console.WriteLine("Shortcut, WebView2 filter and page capture tests passed.");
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

    private static async Task CheckCapture(CoreWebView2 core)
    {
        async Task Load(string html)
        {
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Loaded(object? sender, CoreWebView2NavigationCompletedEventArgs e) => ready.TrySetResult(e.IsSuccess);
            core.NavigationCompleted += Loaded;
            try
            {
                core.NavigateToString("<!doctype html><meta charset=utf-8>" + html);
                if (!await ready.Task.WaitAsync(TimeSpan.FromSeconds(30)))
                    throw new InvalidOperationException("Failed to load local capture fixture");
            }
            finally { core.NavigationCompleted -= Loaded; }
        }

        await Load("""
            <title>SECRET title</title><meta name="description" content="SECRET metadata">
            <style>body{margin:0} .hidden{display:none} /* SECRET stylesheet */</style>
            <body>
            <p>Текст <strong>страницы</strong>.</p><a href="https://test.example/SECRET">Ссылка</a>
            <input value="SECRET input"><input type=password value="SECRET password">
            <textarea>SECRET textarea</textarea><select><option>SECRET option</option></select>
            <div contenteditable><span>SECRET editor</span></div>
            <div role="textbox">SECRET textbox</div><div hidden>SECRET hidden</div>
            <div role="custom TEXTBOX">SECRET alternate role</div>
            <span style="-webkit-text-security:disc">SECRET masked</span>
            <div class="hidden"><p>SECRET CSS</p></div><div aria-hidden="true">SECRET hidden</div>
            <div style="opacity:0"><b>SECRET transparent</b></div>
            <div style="visibility:hidden">SECRET visibility</div>
            <div style="content-visibility:hidden">SECRET content</div>
            <div style="color:transparent">SECRET color</div>
            <div style="overflow:hidden;height:0">SECRET clipped</div>
            <div style="position:absolute;left:-9000px">SECRET offscreen</div>
            <div style="position:fixed;top:-300px;left:0">SECRET fixed</div>
            <details><summary>Заголовок</summary>SECRET collapsed</details>
            <script>window.getComputedStyle = () => { throw Error("SECRET script") };</script>
            <div style="height:3000px"></div><p>Ниже экрана</p>
            </body>
            """);
        var before = await core.ExecuteScriptAsync("document.body.innerHTML");
        var (text, truncated) = await PageCapture.TextAsync(core, default);
        if (truncated || !text.Contains("Текст страницы.") || !text.Contains("Ссылка") ||
            !text.Contains("Ниже экрана") || !text.Contains("Заголовок") || text.Contains("SECRET"))
            throw new InvalidOperationException($"Unexpected page text: {text}");
        if (before != await core.ExecuteScriptAsync("document.body.innerHTML") ||
            await core.ExecuteScriptAsync("scrollY") != "0")
            throw new InvalidOperationException("Capture changed the document");
        await core.ExecuteScriptAsync("scrollTo(0, document.body.scrollHeight)");
        if (await PageCapture.TextAsync(core, default) != (text, truncated))
            throw new InvalidOperationException("Document text depends on scroll offset");

        await Load("<input type=password value=SECRET><textarea>SECRET</textarea>");
        if (await PageCapture.TextAsync(core, default) != ("", false))
            throw new InvalidOperationException("Form-only page returned text");

        await Load("<p>" + new string('a', 50_000) + "</p>");
        (text, truncated) = await PageCapture.TextAsync(core, default);
        if (truncated || text.Length != 50_000) throw new InvalidOperationException("Incorrect text limit");
        await Load("<p>" + new string('b', 49_999) + "😀 tail</p>");
        (text, truncated) = await PageCapture.TextAsync(core, default);
        if (!truncated || text != new string('b', 49_999)) throw new InvalidOperationException("Split surrogate pair");

        await Load("""
            <style>body{margin:0}div{height:200vh;background:#ff0000}div+div{background:#00ff00}</style>
            <body><div></div><div></div></body>
            """);
        await core.ExecuteScriptAsync("scrollTo(0, document.body.scrollHeight)");
        await Task.Delay(200);
        var size = JsonSerializer.Deserialize<double[]>(await core.ExecuteScriptAsync(
            "[innerWidth*devicePixelRatio, innerHeight*devicePixelRatio, scrollY]"))!;
        var image = await PageCapture.ImageAsync(core, default);
        if (!image.IsFrozen || Math.Abs(image.PixelWidth - size[0]) > 2 || Math.Abs(image.PixelHeight - size[1]) > 2 ||
            image.DpiX != 96 || image.DpiY != 96 || size[2] <= 0 ||
            JsonSerializer.Deserialize<double>(await core.ExecuteScriptAsync("scrollY")) != size[2])
            throw new InvalidOperationException($"Wrong viewport {image.PixelWidth}×{image.PixelHeight} vs {size[0]}×{size[1]}");
        byte[] pixel = new byte[4];
        image.CopyPixels(new Int32Rect(image.PixelWidth / 2, image.PixelHeight / 2, 1, 1), pixel, 4, 0);
        if (pixel[1] < 230 || pixel[0] > 25 || pixel[2] > 25)
            throw new InvalidOperationException($"Wrong viewport pixel {Convert.ToHexString(pixel)}");

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try { await PageCapture.TextAsync(core, cancel.Token); throw new Exception("Text cancellation ignored"); }
        catch (OperationCanceledException) { }
        try { await PageCapture.ImageAsync(core, cancel.Token); throw new Exception("Image cancellation ignored"); }
        catch (OperationCanceledException) { }

        var navigation = Load("<body>Different document</body>");
        var pending = new Task[] { PageCapture.TextAsync(core, default), PageCapture.ImageAsync(core, default) };
        await navigation;
        foreach (var task in pending)
        {
            try { await task; throw new Exception("Capture crossed a navigation"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Страница изменилась")) { }
        }
    }

    private static void CheckShortcuts()
    {
        var session = new BrowserSession();
        foreach (var binding in Hotkey.Defaults)
            if (Hotkey.Match(session, binding.Key, binding.Modifiers) != binding.Id)
                throw new InvalidOperationException($"Unreachable shortcut {binding.Id}");
        const ModifierKeys notebookKeys = ModifierKeys.Control | ModifierKeys.Alt;
        if (Hotkey.Match(session, Key.N, notebookKeys) != "notebook")
            throw new InvalidOperationException("Notebook shortcut unavailable");
        session.Keys["inner"] = "Ctrl+Alt+N";
        Hotkey.Normalize(session);
        if (Hotkey.Match(session, Key.N, notebookKeys) != "inner")
            throw new InvalidOperationException("Notebook must respect previous shortcuts");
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
            bool loaded = await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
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
