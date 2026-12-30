using System.Collections;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using L1Browser;
using Microsoft.Web.WebView2.Core;

internal static partial class Program
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static bool _preview;
    private const string Key = "test-only-synthetic-credential";

    [STAThread]
    private static int Main(string[] args)
    {
        _preview = args.Contains("--preview");
        var folder = Directory.CreateTempSubdirectory("L1-panel-").FullName;
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", folder);
        var app = new Application();
        // Load the app styles into a test host, without running App.OnStartup or its updater.
        var resources = XDocument.Load(Path.Combine(AppContext.BaseDirectory, "AppResources.xml")).Root!;
        resources.Name = resources.Name.Namespace + "ResourceDictionary";
        resources.Attribute(XName.Get("Class", "http://schemas.microsoft.com/winfx/2006/xaml"))!.Remove();
        resources.ReplaceNodes(resources.Elements().Single().Elements().ToArray());
        app.Resources = (ResourceDictionary)XamlReader.Parse(resources.ToString());
        var host = new Grid();
        host.ColumnDefinitions.Add(new ColumnDefinition());
        host.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(382) });
        var window = new Window
        {
            Width = 1000, Height = 780, ShowInTaskbar = false, Opacity = 0, ShowActivated = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Content = host
        };
        window.Loaded += async (_, _) =>
        {
            try
            {
                Check(App.DataFolder == folder, "Isolated profile");
                if (args.Contains("--composer"))
                {
                    await Composer(host).WaitAsync(TimeSpan.FromSeconds(35));
                    Console.WriteLine("Composer WPF checks passed.");
                    app.Shutdown(0);
                    return;
                }
                await StreamMarkdown(host).WaitAsync(TimeSpan.FromSeconds(15));
                Console.WriteLine("Panel Markdown stream passed.");
                if (args.Contains("--markdown-only")) { app.Shutdown(0); return; }
                await Run(host, folder).WaitAsync(TimeSpan.FromSeconds(90));
                Console.WriteLine("Panel, live SSE, WebView2, history and cancellation passed.");
                app.Shutdown(0);
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); app.Shutdown(1); }
        };
        return app.Run(window);
    }

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
    }

    private static async Task Wait(Func<bool> test, string scenario, int timeout = 6000)
    {
        long start = Environment.TickCount64;
        while (!test())
        {
            if (Environment.TickCount64 - start > timeout) throw new TimeoutException(scenario);
            await Task.Delay(20);
        }
    }

    private static void Click(Button b)
    {
        Check(b.IsEnabled && b.IsVisible, "Disabled " + b.Name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Call(AnalysisPanel panel, string method, params object?[] values) =>
        typeof(AnalysisPanel).GetMethod(method, Hidden)!.Invoke(panel, values);

    private static IList Chats(AnalysisPanel panel) =>
        (IList)typeof(AnalysisPanel).GetField("_chats", Hidden)!.GetValue(panel)!;

    private static void Preview(AnalysisPanel panel, string name)
    {
        panel.UpdateLayout();
        if (!_preview) return;
        var host = (Grid)panel.Parent;
        var offset = panel.TranslatePoint(new Point(), host);
        var bitmap = new RenderTargetBitmap((int)host.ActualWidth, (int)host.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        var crop = new CroppedBitmap(bitmap, new Int32Rect((int)offset.X, (int)offset.Y, (int)panel.ActualWidth, (int)panel.ActualHeight));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(crop));
        using var file = File.Create(Path.Combine(Path.GetTempPath(), $"assistant-{name}.png"));
        encoder.Save(file);
    }

    private static async Task Run(Grid host, string folder)
    {
        var mock = new Mock();
        using var client = new HttpClient(mock);
        using var workspace = new Workspace(new() { Count = 1 }, () => { }, (_, _) => { }, new(), new());
        var pane = workspace.Panes.Single();
        host.Children.Add(workspace);
        AnalysisPanel Open()
        {
            var panel = new AnalysisPanel { Client = client };
            Grid.SetColumn(panel, 1);
            host.Children.Add(panel);
            panel.Open();
            panel.SetSource(pane);
            host.UpdateLayout();
            return panel;
        }
        var ui = Open();
        Preview(ui, "start");
        Click(ui.Config);
        ui.Model.Text = "fake-model";
        ui.Secret.Password = Key;
        ui.Remember.IsChecked = ui.Vision.IsChecked = true;
        ui.TokenLimit.Text = "16000";
        ui.Temperature.Text = "0,6";
        Preview(ui, "settings");
        Click(ui.Test);
        await Wait(() => !ui.Busy, "Connection test");
        Check(ui.Status.Text.Contains("Модель ответила") && mock.Count == 1 && mock.Input.GetArrayLength() == 1
            && !File.Exists(Path.Combine(folder, "openai.dpapi")), "Test connected with unsaved credentials");
        Click(ui.Apply);
        Check(ui.Secret.Password == "" && File.Exists(Path.Combine(folder, "openai.dpapi")), "Applied DPAPI");
        ui.Prompt.Text = "Первый вопрос";
        Click(ui.Send);
        await Wait(() => !ui.Busy, "Plain question");
        Check(mock.Input[0].GetProperty("content").GetString() == "Первый вопрос" && ui.Retry.IsEnabled &&
            ui.Transcript.Children.Count > 0 && mock.Body.GetProperty("temperature").GetDouble() == 0.6 &&
            mock.Body.GetProperty("max_output_tokens").GetInt32() == 16000, "Plain chat");
        Check(!File.Exists(Path.Combine(folder, "assistant-history.dpapi")), "No automatic history without consent");
        ui.Keep.IsChecked = true;
        ui.Prompt.Text = "Продолжай";
        Click(ui.Send);
        await Wait(() => !ui.Busy && ui.Keep.IsEnabled, "Context");
        Check(mock.Input.GetArrayLength() == 3 && mock.Input[1].GetProperty("role").GetString() == "assistant", "Second turn");
        Preview(ui, "answer");

        // Install an in-process handler before the first navigation. No real site is opened.
        var configured = new HashSet<CoreWebView2>();
        pane.PageReady += () =>
        {
            if (pane.Core is not { } core || !configured.Add(core)) return;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                var html = """
                    <!doctype html><meta charset="utf-8"><body style="background:#83dfbd">
                    <p id="a">Избранный текст</p><p>Другой абзац</p>
                    <textarea>SECRET</textarea><input type="password" value="SECRET">
                    <div id="private"></div>
                    <script>document.getSelection=()=>'FAKE';</script></body>
                    """;
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
        };
        pane.Open("https://panel.invalid/");
        await Wait(() => pane.ReadyForAnalysis && pane.Core?.Source == "https://panel.invalid/", "WebView2 local fixture", 40000);
        ui.SetSource(pane);
        var core = pane.Core!;
        await core.ExecuteScriptAsync("window.getSelection().selectAllChildren(document.getElementById('a'))");
        Click(ui.SelectionButton);
        await Wait(() => !ui.Busy, "Capture selection");
        Check(ui.Document.Text == "Избранный текст", "Selected text only: " + ui.Status.Text);
        await core.ExecuteScriptAsync("document.querySelector('textarea').select()");
        Check((await PageCapture.TextAsync(core, default, true)).Text == "", "Form selection excluded");
        foreach (var restricted in new[] { "<span contenteditable>SECRET</span>", "<span role=textbox>SECRET</span>",
            "<input type=password value=SECRET>", "<textarea>SECRET</textarea>", "<span hidden>SECRET</span>",
            "<span style='-webkit-text-security:disc'>SECRET</span>" })
        {
            await core.ExecuteScriptAsync($$"""
                document.activeElement.blur();
                const priv = document.getElementById('private');
                priv.innerHTML = {{JsonSerializer.Serialize("<b>Before</b>" + restricted + "<b>After</b>")}};
                window.getSelection().setBaseAndExtent(priv.firstChild.firstChild, 0, priv.lastChild.firstChild, 3);
                """);
            try { await PageCapture.TextAsync(core, default, true); throw new Exception("Allowed a selection across private content"); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("пересекает")) { }
        }
        await core.ExecuteScriptAsync("document.getElementById('private').remove()");
        Click(ui.PageButton);
        await Wait(() => !ui.Busy, "Capture page");
        Check(ui.Document.Text.Contains("Другой абзац") && !ui.Document.Text.Contains("SECRET"), "Page source");
        ui.Document.Text = "Проверенная страница";
        ui.Prompt.Text = "Что здесь?";
        Click(ui.Config);
        ui.Model.Text = "pending-model";
        ui.Secret.Password = Key;
        ui.Visibility = Visibility.Collapsed;
        ui.Prepare(pane, false);
        Check(!ui.Busy && ui.Settings.Visibility == Visibility.Visible && ui.Secret.Password == Key &&
            ui.Model.Text == "pending-model", "Capture preserves pending settings in a hidden host");
        ui.Visibility = Visibility.Visible;
        host.UpdateLayout();
        ui.PrepareSelected(true);
        Check(!ui.Busy && ui.Settings.IsVisible && ui.Secret.Password == Key &&
            ui.Status.Text.Contains("Примените"), "Region shortcut keeps pending settings");
        Click(ui.Back);
        foreach (bool region in new[] { false, true })
        {
            ui.Prepare(pane, region);
            Check(ui.Busy, "Started asynchronous capture");
            ui.CancelCapture();
            ui.Visibility = Visibility.Collapsed;
            await Wait(() => !ui.Busy, "Dismissed pending capture");
            Check(ui.Document.Text == "Проверенная страница" && ui.Prompt.Text == "Что здесь?" &&
                ui.Snapshot.Visibility == Visibility.Visible && ui.Crop.Source == null, "Draft survives capture cancellation");
            ui.Visibility = Visibility.Visible;
            host.UpdateLayout();
        }
        var original = Chats(ui)[0];
        Click(ui.NewChat);
        Check(ui.Snapshot.Visibility == Visibility.Collapsed && ui.Prompt.Text.Length == 0, "New chat");
        Call(ui, "SelectChat", original);
        Check(ui.Document.Text == "Проверенная страница" && ui.Prompt.Text == "Что здесь?", "Restored draft");
        pane.NewInner();
        ui.SetSource(pane);
        Check(ui.Document.Text == "Проверенная страница", "Snapshot survives inner tab change");
        mock.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(ui.Send);
        await Wait(() => HasLiveText(ui, "Поток"), "Visible incremental output");
        ui.CancelCapture();
        ui.Visibility = Visibility.Collapsed;
        await Task.Delay(100);
        Check(ui.Busy && HasLiveText(ui, "Поток"), "Dismissing capture does not stop SSE");
        ui.Visibility = Visibility.Visible;
        host.UpdateLayout();
        Check(ui.Busy && mock.Input[4].GetProperty("content")[1].GetProperty("text").GetString() == "Проверенная страница",
            "Source frozen at send");
        pane.CycleInner(-1);
        ui.SetSource(pane);
        Check(HasLiveText(ui, "Поток") && pane.Core == core, "Inner tab switch during generation");
        Preview(ui, "stream");
        Click(ui.NewChat);
        ui.Prompt.Text = "Другой черновик";
        Check(ui.Live.Visibility == Visibility.Collapsed, "Live answer is isolated");
        mock.Pause.SetResult();
        await Wait(() => !ui.Busy, "Background completion");
        Check(ui.Prompt.Text == "Другой черновик" && ui.Transcript.Children.Count == 0, "No cross-chat writes");
        Call(ui, "SelectChat", original);
        var input = mock.Input.GetRawText();
        Click(ui.Retry);
        await Wait(() => !ui.Busy, "Retry");
        Check(mock.Input.GetRawText() == input, "No duplicated material or conversation on retry");
        mock.Fail = true;
        Click(ui.Retry);
        await Wait(() => !ui.Busy, "Retry failed");
        mock.Fail = false;
        Click(ui.Retry);
        await Wait(() => !ui.Busy, "Retry after failure");
        Check(mock.Input.GetRawText() == input, "No duplicated pair after an unsuccessful regeneration");
        mock.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.Prompt.Text = "Стоп";
        Click(ui.Send);
        await Wait(() => HasLiveText(ui, "Поток"), "Cancellation stream");
        Click(ui.Send);
        await Wait(() => !ui.Busy, "Stop");
        Check(ui.Transcript.Children.OfType<TextBlock>().Any(x => x.Text.Contains("остановлена")), "Stop feedback");
        mock.Pause = null;
        Click(ui.Retry);
        await Wait(() => !ui.Busy, "Retry interrupted");
        Check(mock.Input.GetArrayLength() == 7, "Interrupted turn excluded");

        var frame = await PageCapture.ImageAsync(core, default);
        var crop = RegionCrop.Copy(frame, new Int32Rect(5, 5, 90, 80));
        var attachment = Activator.CreateInstance(typeof(AnalysisPanel).GetNestedType("Attachment", BindingFlags.NonPublic)!,
            "Область", null, crop, false);
        Call(ui, "Display", attachment);
        ui.Prompt.Text = "Что на снимке?";
        Click(ui.Send);
        await Wait(() => !ui.Busy && ui.Keep.IsEnabled, "Image send");
        Check(mock.Input[8].GetProperty("content")[1].GetProperty("image_url").GetString()!.StartsWith("data:image/png;base64,"),
            "Screenshot payload");
        ui.HidePanel();
        ui.Open();
        Check(ui.Transcript.Children.Count > 0, "Reopen");
        ui.Height = 332;
        host.ColumnDefinitions[1].Width = new GridLength(302);
        await Task.Delay(100);
        Preview(ui, "compact");
        Check(ui.Body.ActualHeight > 30 && ui.Send.ActualWidth > 80, "Narrow panel");
        Click(ui.Config);
        Preview(ui, "compact-settings");
        ui.Protocol.SelectedIndex = 1;
        Click(ui.Test);
        Check(ui.Status.Text.Contains("заново"), "Changed destination requires a fresh key");
        Click(ui.Back);
        ui.Prompt.Text = "Выйти во время ответа";
        mock.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Click(ui.Send);
        await Wait(() => HasLiveText(ui, "Поток"), "Partial response before exit");
        ui.Reset();
        host.Children.Remove(ui);
        var history = new AnalysisHistory(folder);
        var stored = await history.ReadAsync();
        Check(stored.Length == 1 && stored[0].Turns.Length == 6 && stored[0].Turns[^2].Input.Png != null &&
            stored[0].Turns[^1].Answer == "Поток" && stored[0].Turns[^1].Issue != null, "DPAPI history including interrupted answer");
        mock.Pause = null;
        var restored = Open();
        await Wait(() => restored.Transcript.Children.Count > 0, "Reopen saved chat");
        Check(restored.Keep.IsChecked == true && restored.ConnectionName.Text == "fake-model", "Restore settings and conversation");
        Call(restored, "DeleteChat");
        await Wait(() => restored.Keep.IsEnabled, "Delete history");
        Check((await history.ReadAsync()).Length == 0 && restored.Transcript.Children.Count == 0, "Persisted deletion");
        restored.Prompt.Text = "Не отправлять другому API";
        Call(restored, "Display", attachment);
        var oldDraft = Chats(restored)[0];
        Click(restored.Config);
        restored.Protocol.SelectedIndex = 1;
        restored.Secret.Password = Key;
        Click(restored.Apply);
        Check(restored.Prompt.Text.Length == 0 && restored.Snapshot.Visibility == Visibility.Collapsed, "Provider switch creates blank chat");
        Call(restored, "SelectChat", oldDraft);
        int requests = mock.Count;
        Click(restored.Send);
        Check(restored.Status.Text.Contains("другому адресу") && mock.Count == requests, "Never route a draft to a new endpoint");
        restored.Reset();
        host.Children.Remove(restored);
        var file = Path.Combine(folder, "assistant-history.dpapi");
        foreach (int length in new[] { 17, 64 * 1024 * 1024 + 8192 })
        {
            using (var stream = File.Create(file)) stream.SetLength(length);
            var broken = Open();
            await Wait(() => broken.Status.Text.Contains("открыть историю"), "Corrupt history handled safely");
            Check(!broken.Keep.IsEnabled && broken.Keep.IsChecked == false, "History writes blocked");
            Call(broken, "DeleteChat");
            broken.Reset();
            host.Children.Remove(broken);
            Check(new FileInfo(file).Length == length, "Preserved failed archive");
        }
        File.Delete(file);
    }

    private sealed class Mock : HttpMessageHandler
    {
        internal TaskCompletionSource? Pause;
        internal bool Fail;
        internal JsonElement Body;
        internal JsonElement Input => Body.GetProperty("input");
        internal int Count;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Check(request.Headers.Authorization?.Parameter == Key, "Test-only key");
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Body = json.RootElement.Clone();
            Count++;
            if (Fail) return new(HttpStatusCode.Unauthorized);
            string first = "data: " + JsonSerializer.Serialize(new { type = "response.output_text.delta", delta = "Поток" }) + "\n\n";
            const string text = "\n\n**Ответ** на вопрос\n\n| A | Б |\n| --- | --- |\n| 1 | 2 |\n\n~~~js\nconst a = 1;\n~~~";
            string last = "data: " + JsonSerializer.Serialize(new { type = "response.output_text.delta", delta = text }) +
                "\n\ndata: {\"type\":\"response.completed\"}\n\n";
            return new(HttpStatusCode.OK) { Content = new StreamContent(new PausedStream(first, last, Pause?.Task)) };
        }
    }

    private sealed class PausedStream(string first, string last, Task? pause) : MemoryStream(Encoding.UTF8.GetBytes(first + last))
    {
        private readonly int _boundary = Encoding.UTF8.GetByteCount(first);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position < _boundary) buffer = buffer[..Math.Min(buffer.Length, _boundary - (int)Position)];
            else if (pause != null) await pause.WaitAsync(token);
            return await base.ReadAsync(buffer, token);
        }
    }
}
