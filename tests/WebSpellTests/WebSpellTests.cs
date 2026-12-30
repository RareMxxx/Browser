using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace L1Browser;

internal sealed class WebSpellTests : App
{
    private const string Url = "http://127.0.0.1/spell";
    private CoreWebView2 _core = null!;
    private WebView2 _view = null!;
    private int _menus;
    private int _external;

    [STAThread]
    public new static int Main()
    {
        if (Environment.GetEnvironmentVariable("L1BROWSER_DATA") is not { } root ||
            !Path.GetFileName(root).StartsWith("L1WebSpell-") ||
            !Path.GetFullPath(root).StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Environment.GetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER"),
                           Path.Combine(root, "WebView2"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run tests/WebSpellTests/Run.ps1 with a dedicated temporary test profile.");
        var app = new WebSpellTests { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        return app.Run();
    }

    protected override async void OnStartup(StartupEventArgs args)
    {
        try
        {
            var session = new BrowserSession();
            var state = session.Tabs.Single();
            state.Count = 1;
            state.Sanitize();
            using var workspace = new Workspace(state, () => { }, (_, _) => { }, session, new BrowserLibrary());
            var host = new Window
            {
                Width = 842, Height = 718, Left = 80, Top = 60,
                ShowActivated = false, ShowInTaskbar = false, Content = workspace,
                Title = "L1 Browser · Локальная проверка WebView2"
            };
            var pane = workspace.Active;
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            pane.PageReady += () =>
            {
                if (pane.Core is not { } core || core == _core) return;
                _core = core;
                _view = pane.Viewport.Children.OfType<WebView2>().Single();
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                    CoreWebView2WebResourceRequestSourceKinds.All);
                core.WebResourceRequested += LocalResponse;
                core.NavigationCompleted += (_, e) =>
                {
                    if (e.IsSuccess) ready.TrySetResult();
                    else ready.TrySetException(new Exception(e.WebErrorStatus.ToString()));
                };
                core.ContextMenuRequested += (_, e) =>
                {
                    _menus++;
                    Console.WriteLine("ContextMenuRequested spellcheck items: " +
                        e.MenuItems.Count(i => i.Name.Equals("spellcheck", StringComparison.OrdinalIgnoreCase)));
                    e.Handled = true;
                };
            };
            host.Show();
            pane.Open(Url);
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await Task.Delay(350);
            Console.WriteLine($"WebView2 {_core.Environment.BrowserVersionString}, SDK {typeof(CoreWebView2).Assembly.GetName().Version}");
            Check(!_core.Settings.IsWebMessageEnabled && !_core.Settings.AreHostObjectsAllowed, "no message bridge or host objects");
            await Scenario(pane);
            Check(_external == 0, "offline synthetic page, no outbound page requests");
            host.Close();
            Shutdown(0);
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(1); }
    }

    private void LocalResponse(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        bool local = e.Request.Uri == Url;
        if (!new Uri(e.Request.Uri).IsLoopback) _external++;
        const string headers = "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\n" +
            "Content-Security-Policy: default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'";
        e.Response = _core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(local ? Page : "")),
            local ? 200 : 404, local ? "OK" : "Not found", headers);
    }

    private async Task Scenario(BrowserPane pane)
    {
        await Capture("before");
        await Left(77, 134);
        var ru = await WaitForButton("ошибка");
        Check(_menus == 0 && await Test("clicks===1 && trusted && ru.selectionStart===ru.selectionEnd && ru.selectionStart>0"),
            "first native left click in textarea, trusted event, no selection, no context menu");
        await Capture("ru", ru);
        var caret = await _core.ExecuteScriptAsync("ru.selectionStart");
        await Key(27, "Escape");
        await Until(() => FindChoice() == null, "Esc");
        Check(await Test($"ru.value==='ошипка, мир!' && ru.selectionStart==={caret} && ru.selectionEnd==={caret}"),
            "Escape preserves caret and text");

        await Left(90, 134);
        await Choose(await WaitForButton("ошибка"));
        Check(await Test("ru.value==='ошибка, мир!' && document.activeElement===ru && edits===1"), "one Russian word, one input event, original editor focused");
        await Capture("corrected");
        await Key(90, "z", 2);
        Check(await Test("ru.value==='ошипка, мир!'"), "Ctrl+Z restored original Russian text");
        await Capture("undo");

        await Left(77, 234);
        var en = await WaitForButton("spelling");
        await Capture("en", en);
        await Choose(en);
        Check(await Test("en.value==='spelling, world!' && document.activeElement===en"), "first left click on English input, one-word replacement");
        await Key(90, "z", 2);
        Check(await Test("en.value==='speling, world!'"), "Ctrl+Z restored English text");

        await Left(77, 134);
        var stale = await WaitForButton("ошибка");
        await _core.ExecuteScriptAsync("ru.value='Новый черновик'");
        await Choose(stale);
        Check(await Test("ru.value==='Новый черновик'"), "stale choice leaves draft alone");
        await _core.ExecuteScriptAsync("ru.value='ошипка, мир!'");
        await Left(92, 134);
        await WaitForButton("ошибка");
        await _core.ExecuteScriptAsync("ru.setSelectionRange(1,4)");
        await Task.Delay(120);
        Check(FindChoice() == null && await Test("ru.selectionStart===1 && ru.selectionEnd===4"), "selection dismissed popup without changes");
        await _core.ExecuteScriptAsync("ru.setSelectionRange(2,2);ru.dispatchEvent(new PointerEvent('click',{detail:1,button:0,pointerType:'mouse',clientX:70,clientY:134}))");
        await Task.Delay(120);
        Check(FindChoice() == null, "untrusted click ignored");

        foreach (var (x,y,label) in new[] {
            (75,330,"password"),(450,330,"spellcheck=false"),(75,416,"read-only"),
            (450,416,"non-text"),(75,502,"inherited spellcheck=false"),(450,502,"CSS-masked"),
            (260,134,"outside word bounds"),(165,134,"correct word") })
        {
            await Left(x,y);
            await Task.Delay(125);
            Check(FindChoice() == null, label);
        }
        await Left(77,134);
        await WaitForButton("ошибка");
        await Left(75,330);
        await Until(() => FindChoice() == null, "blur");
        Check(await Test("document.activeElement===masked && ru.value==='ошипка, мир!'"), "focus change closes popup, password unchanged");
        await Left(76,134);
        await WaitForButton("ошибка");
        await _core.CallDevToolsProtocolMethodAsync("Input.insertText", """{"text":"x"}""");
        await Until(() => FindChoice() == null, "editor input");
        Check(await Test("ru.value.includes('x')"), "typing remains in the editor");
        await _core.ExecuteScriptAsync("ru.value='ошипка, мир!'");
        await Left(93,134);
        await WaitForButton("ошибка");
        _core.Navigate(Url);
        await Until(() => FindChoice() == null, "navigation");
        await Task.Delay(400);
        await Left(76,134);
        await WaitForButton("ошибка");
        Check(_menus == 0, "left click after navigation, no context menu");
        pane.NewInner();
        await Until(() => FindChoice() == null, "hidden tab");
        await Task.Delay(150);
        pane.CycleInner(1);
        await Task.Delay(165);
        await Left(93,134);
        var returned = await WaitForButton("ошибка");
        Check(await Test("ru.value==='ошипка, мир!'"), "tab restored; original draft and suggestions available on first click");
        var hwnd = ((HwndSource)PresentationSource.FromVisual(returned)!).Handle;
        int activation = (int)SendMessage(hwnd, 0x21, new WindowInteropHelper(Window.GetWindow(_view)).Handle, (0x201 << 16) | 1);
        Console.WriteLine("Popup WM_MOUSEACTIVATE: " + activation);
        Check(!returned.Focusable && activation == 3 && await Test("document.hasFocus() && document.activeElement===ru"),
            "popup does not activate or steal editor focus on mouse down");
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
            await _core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                JsonSerializer.Serialize(new { type, x = 76, y = 134, button = "right", clickCount = 1 }));
        await Until(() => _menus == 1, "right click");
        Check(FindChoice() == null, "right click still uses only the native menu");

        await Left(77,234);
        var nowProtected = await WaitForButton("spelling");
        await _core.ExecuteScriptAsync("en.type='password'");
        if (FindChoice() != null) await Choose(nowProtected);
        Check(await Test("en.value==='speling, world!'"), "input turned into password refuses pending correction");
        await _core.ExecuteScriptAsync("en.type='text';en.maxLength=en.value.length");
        await Left(95,234);
        var limited = await WaitForButton("spelling");
        await Choose(limited);
        Check(await Test("en.value==='speling, world!'"), "maxlength cannot silently truncate a correction");
        await _core.ExecuteScriptAsync("en.removeAttribute('maxlength')");
        foreach (var factor in new[] { 1.25, 1.50 })
        {
            _view.ZoomFactor = factor;
            await Task.Delay(250);
            await Left(76,134);
            var choice = await WaitForButton("ошибка");
            var root = (FrameworkElement)PresentationSource.FromVisual(choice)!.RootVisual;
            Point anchor = _view.PointFromScreen(root.PointToScreen(new Point(root.ActualWidth/2, root.ActualHeight)));
            Check(Math.Abs(anchor.X - 77.6*factor) < 4 && Math.Abs(anchor.Y + 5 - 113*factor) < 4,
                $"popup anchored above word at {factor:P0} WebView zoom");
            await Capture("zoom-" + (int)(factor*100), choice);
            await Key(27, "Escape");
        }
    }


    private async Task<bool> Test(string expression) => await _core.ExecuteScriptAsync(expression) == "true";

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
        Console.WriteLine("PASS " + scenario);
    }

    private static async Task Until(Func<bool> ready, string scenario)
    {
        long end = Environment.TickCount64 + 3400;
        while (!ready())
        {
            if (Environment.TickCount64 > end) throw new TimeoutException(scenario);
            await Task.Delay(24);
        }
    }

    private async Task Key(int code, string key, int modifiers = 0)
    {
        foreach (var type in new[] { "rawKeyDown", "keyUp" })
            await _core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(
                new { type, windowsVirtualKeyCode = code, key, code = key == "z" ? "KeyZ" : key, modifiers }));
        await Task.Delay(100);
    }

    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, int cmd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, StringBuilder cls, int size);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint hwnd, int msg, nint wp, nint lp);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, int msg, nint wp, nint lp);

    // Stay inside this test's WebView2 child. No SendInput, global hooks or cursor movement.
    private static nint FindRender(nint hwnd)
    {
        var sb = new StringBuilder(255);
        GetClassName(hwnd, sb, sb.Capacity);
        if (sb.ToString() == "Chrome_RenderWidgetHostHWND") return hwnd;
        for (nint child = GetWindow(hwnd,5); child != 0; child = GetWindow(child,2))
            if (FindRender(child) is var render && render != 0) return render;
        return 0;
    }

    private async Task Left(int x, int y)
    {
        var render = FindRender(_view.Handle);
        double scale = VisualTreeHelper.GetDpi(_view).DpiScaleX * _view.ZoomFactor;
        int pos = (int)(x*scale) | ((int)(y*scale) << 16);
        if (render == 0 || !PostMessage(render, 0x201, 1, pos)) throw new Exception("Mouse down");
        await Task.Delay(35);
        if (!PostMessage(render, 0x202, 0, pos)) throw new Exception("Mouse up");
    }

    private static Button? FindChoice(string? text = null) =>
        PresentationSource.CurrentSources.OfType<HwndSource>()
            .Where(s => s.RootVisual?.GetType().Name == "PopupRoot")
            .SelectMany(s => Buttons(s.RootVisual)).FirstOrDefault(b => text == null || b.Content as string == text);

    private static IEnumerable<Button> Buttons(DependencyObject root)
    {
        if (root is Button b) yield return b;
        else for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Buttons(VisualTreeHelper.GetChild(root, i))) yield return child;
    }

    private async Task<Button> WaitForButton(string word)
    {
        try { await Until(() => FindChoice(word) != null, "choice " + word); }
        catch
        {
            Console.WriteLine(await _core.ExecuteScriptAsync("({clicks, trusted, detail, start:ru.selectionStart,end:ru.selectionEnd,id:document.activeElement.id, focus:document.hasFocus()})"));
            throw;
        }
        return FindChoice(word)!;
    }

    private static async Task Choose(Button choice)
    {
        var peer = new ButtonAutomationPeer(choice);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();
        await Task.Delay(155);
    }

    private async Task Capture(string name, Button? choice = null)
    {
        await Task.Delay(100);
        using var output = File.Create(Path.Combine(DataFolder, name + ".png"));
        await _core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output);
        if (choice == null) return;
        var source = (HwndSource)PresentationSource.FromVisual(choice)!;
        var root = (FrameworkElement)source.RootVisual;
        var dpi = VisualTreeHelper.GetDpi(root);
        var target = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth*dpi.DpiScaleX),
            (int)Math.Ceiling(root.ActualHeight*dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        target.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(target));
        using var popup = File.Create(Path.Combine(DataFolder, name + "-popup.png"));
        png.Save(popup);
        Point offset = _view.PointFromScreen(root.PointToScreen(new Point()));
        Console.WriteLine($"Popup {name}: ({offset.X},{offset.Y}), {root.ActualWidth} x {root.ActualHeight} DIP");
        // WebView2 and the WPF Popup use separate native surfaces. Keep each
        // original and combine their actual renders at their measured offsets.
        output.Position = 0;
        var page = BitmapFrame.Create(output,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        var scene = new DrawingVisual();
        using (var dc = scene.RenderOpen())
        {
            dc.DrawImage(page,new Rect(0,0,_view.ActualWidth,_view.ActualHeight));
            dc.DrawImage(target,new Rect(offset, root.RenderSize));
        }
        var rendered = new RenderTargetBitmap(page.PixelWidth,page.PixelHeight,dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
        rendered.Render(scene);
        var composed = new PngBitmapEncoder();
        composed.Frames.Add(BitmapFrame.Create(rendered));
        using var all = File.Create(Path.Combine(DataFolder,name+"-combined.png"));
        composed.Save(all);
    }

    private const string Page = """
    <!DOCTYPE html><html lang="ru"><meta charset="utf-8"><title>Орфография · Локальный тест</title>
    <style>body{background:#121927;color:#e5e9f4;margin:22px;font:18px Arial}
    textarea,input{box-sizing:border-box;position:absolute;left:20px;width:365px;height:60px;padding:8px;
      border-radius:8px;background:#1f2938;border:1px solid #536478;color:#e0e5f1;font:28px Arial;}
    p{position:absolute;margin:0;color:#9daaca;font-size:16px}</style>
    <h3 style="text-align:center">WebView2 · Проверка правописания</h3>
    <p style="top:80px;left:205px">Русский · Многострочное поле</p>
    <textarea id="ru" style="top:104px;width:750px" lang="ru" spellcheck="true">ошипка, мир!</textarea>
    <p style="top:180px;left:205px">Английский · Однострочное поле</p>
    <input id="en" style="top:204px;width:750px" lang="en" spellcheck="true" value="speling, world!">
    <p style="top:278px">Пароль</p><p style="top:278px;left:405px">Проверка отключена</p>
    <input id="masked" style="top:300px" type="password" value="ошипка">
    <textarea style="top:300px;left:405px" spellcheck="false">ошипка</textarea>
    <p style="top:364px">Только чтение</p><p style="top:364px;left:405px">URL</p>
    <input style="top:386px" readonly spellcheck="true" value="ошипка">
    <input style="top:386px;left:405px" type="url" spellcheck="true" value="ошипка">
    <p style="top:450px">Проверка отключена у родителя</p><p style="top:450px;left:405px">Скрытый текст</p>
    <div spellcheck="false"><textarea style="top:472px">ошипка</textarea></div>
    <input style="top:472px;left:405px;-webkit-text-security:disc" type="text" spellcheck="true" value="ошипка">
    <script>
      let clicks=0, edits=0, trusted=false, detail=0;
      document.addEventListener('click',e=>{clicks++;trusted=e.isTrusted;detail=e.detail});
      document.addEventListener('input',()=>edits++);
    </script>
    """;
}
