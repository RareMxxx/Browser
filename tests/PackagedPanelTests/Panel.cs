using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

internal static class Panel
{
    internal static int Run(string root, string[] args)
    {
        var assembly = Assembly.LoadFrom(Path.Combine(root, "managed", "L1Browser.dll"));
        Assembly.SetEntryAssembly(assembly);
        Console.WriteLine($"{assembly.FullName} MVID={assembly.ManifestModule.ModuleVersionId} file={assembly.Location}");
        var type = assembly.GetType("L1Browser.App", throwOnError: true)!;
        var app = (Application)Activator.CreateInstance(type)!;
        type.GetMethod("InitializeComponent")!.Invoke(app, null);
        int result = 2;
        app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            try
            {
                const BindingFlags storage = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
                var profile = type.GetProperty("DataFolder", storage)?.GetValue(null) ?? type.GetField("DataFolder", storage)?.GetValue(null);
                if (profile as string != Path.Combine(root, "panel-profile")) throw new InvalidOperationException("Profile mismatch");
                var main = app.MainWindow;
                main.Width = 1360;
                main.Height = 780;
                Click(main, "Analyze");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var panel = Element<FrameworkElement>(main, "Assistant");
                await RunCase(root, main, panel, args);
                result = 0;
                Console.WriteLine("PASS WPF panel");
            }
            catch (Exception ex) { Console.WriteLine(ex); }
            finally { app.MainWindow.Close(); }
        }));
        app.Run();
        return result;
    }

    private static T Element<T>(FrameworkElement host, string name) where T : class =>
        host.FindName(name) as T ?? throw new InvalidOperationException("Missing " + name);

    private static void Click(FrameworkElement host, string name)
    {
        var control = Element<Button>(host, name);
        if (!control.IsVisible || !control.IsEnabled) throw new InvalidOperationException("Unavailable " + name);
        control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task Wait(Func<bool> ready, string label)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            if (clock.Elapsed.TotalSeconds > 7) throw new TimeoutException(label);
            await Task.Delay(20);
        }
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static IEnumerable<TextBlock> Blocks(DependencyObject source)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(source); i++)
        {
            var child = VisualTreeHelper.GetChild(source, i);
            if (child is TextBlock block && block.IsVisible) yield return block;
            else foreach (var nested in Blocks(child)) yield return nested;
        }
    }

    // TextBlock.Text can be empty for a block rendered entirely as a bold Run.
    private static string Content(TextBlock t) => new TextRange(t.ContentStart, t.ContentEnd).Text;

    private static bool Heading(TextBlock t) =>
        Content(t) == "Итог" && t.FontSize >= 16 && t.FontWeight.ToOpenTypeWeight() >= 600;

    private static bool Styled(FrameworkElement area)
    {
        var blocks = Blocks(area).ToArray();
        return blocks.Any(Heading) &&
            blocks.Any(t => Content(t) == "заголовко" && t.Inlines.OfType<Run>().Any(r =>
                r.Text == "заголовко" && r.FontWeight.ToOpenTypeWeight() >= 700)) &&
            !blocks.Select(Content).Any(t => t.Contains("**") || t.Contains("##"));
    }

    [DllImport("user32.dll")] private static extern nint GetFocus();
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint message, nint key, nint flags);

    private static async Task Enter(TextBox prompt)
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        nint handle = new WindowInteropHelper(Window.GetWindow(prompt)).Handle;
        if (!prompt.IsKeyboardFocused || handle == 0 || GetFocus() != handle)
            throw new InvalidOperationException("Expected focus in this test window's composer");
        // VK_RETURN through this window's native WPF message queue, never global input.
        if (!PostMessage(handle, 0x100, 13, 0x001C0001) ||
            !PostMessage(handle, 0x101, 13, unchecked((int)0xC01C0001)))
            throw new InvalidOperationException("Cannot post Enter");
    }

    private static async Task RunCase(string root, Window main, FrameworkElement panel, string[] args)
    {
        bool baseline = args.Contains("--baseline");
        var capture = new Capture(root, main, panel, args.Contains("--frames"));
        await capture.Matrix("start");
        var mock = new StreamFixture();
        using var client = new HttpClient(mock);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = panel.GetType();
        var transport = type.GetProperty("Client", flags) ?? throw new MissingMemberException("Client");
        transport.SetValue(panel, client);
        bool Busy() => (bool)type.GetProperty("Busy", flags)!.GetValue(panel)!;
        object Chat() => type.GetField("_chat", flags)!.GetValue(panel)!;
        Click(panel, "Config");
        Element<TextBox>(panel, "ApiAddress").Text = StreamFixture.Endpoint;
        Element<TextBox>(panel, "Model").Text = "offline-demo";
        Element<CheckBox>(panel, "Remember").IsChecked = false;
        Element<PasswordBox>(panel, "Secret").Password = "offline-placeholder";
        Click(panel, "Apply");
        var prompt = Element<TextBox>(panel, "Prompt");
        prompt.Focus();
        await capture.Hold(7);
        prompt.Text = StreamFixture.Question;
        prompt.CaretIndex = prompt.Text.Length;
        capture.Shot("wide-prompt");
        await capture.Hold(10);
        var chat = Chat();
        if (args.Contains("--enter"))
        {
            await Enter(prompt);
            await Wait(() => Busy() || prompt.Text != StreamFixture.Question, "Enter did not reach editor");
            bool newline = prompt.Text.ReplaceLineEndings("\n") == StreamFixture.Question + "\n";
            Console.WriteLine($"WM_KEYDOWN/UP Enter busy={Busy()} newline={newline}");
            if (baseline)
            {
                if (Busy() || mock.Requests != 0 || !newline)
                    throw new InvalidOperationException("Expected Enter to insert a newline without sending in 1.4.0");
                capture.Shot("wide-enter");
                await capture.Hold(4);
                Click(panel, "Send");
            }
            else if (!Busy() || prompt.Text.Length != 0) throw new InvalidOperationException("Enter did not submit");
        }
        else Click(panel, "Send");
        await Wait(() => Busy() && Volatile.Read(ref mock.Requests) == 1, "No streaming request");
        var live = Element<FrameworkElement>(panel, "Live");
        if (!baseline && Element<FrameworkElement>(panel, "LiveAnswer") is not StackPanel)
            throw new InvalidOperationException("Missing live Markdown container");
        capture.Shot("wide-request");
        await capture.Hold(5);
        Window? floating = null;
        string LiveText() => string.Join(" | ", Blocks(live).Select(Content)).ReplaceLineEndings("\\n");
        var names = new[] { "heading", "open", "one-star", "closed" };
        for (int i = 0; i < names.Length; i++)
        {
            mock.Emit(StreamFixture.Parts[i]);
            if (i == 0) await Wait(() => baseline ? LiveText().Contains("## Итог") : Blocks(live).Any(Heading), "Heading");
            if (i == 1) await Wait(() => LiveText().Contains("заголовко"), "Partial bold text");
            if (i >= 2 && baseline)
                await Wait(() => LiveText().Contains("заголовко" + new string('*', i - 1)), names[i]);
            if (i == 3 && !baseline)
            {
                try { await Wait(() => Styled(live), "Markdown before response.completed"); }
                catch (TimeoutException)
                {
                    capture.Shot("unformatted");
                    Console.WriteLine("Timed out with " + LiveText());
                    throw;
                }
            }
            await Task.Delay(180);
            if (!Busy() || !live.IsVisible) throw new InvalidOperationException("Live response ended prematurely");
            capture.Shot((floating == null ? "wide-" : "floating-") + names[i]);
            Console.WriteLine($"live {names[i]} heading={Blocks(live).Any(Heading)} completeMarkdown={Styled(live)} text={LiveText()}");
            await capture.Hold(i == 3 ? 12 : 6);
            if (i == 0 && !baseline)
            {
                Click(panel, "FloatButton");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                floating = Window.GetWindow(panel);
                if (floating?.GetType().Name != "AnalysisWindow" || !floating.IsVisible || !Busy() ||
                    Chat() != chat || !LiveText().Contains("Итог") || mock.Requests != 1)
                    throw new InvalidOperationException("Detached chat or request changed");
                floating.Left = main.Left + main.ActualWidth - floating.Width - 48;
                floating.Top = main.Top + 60;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                capture.Shot("floating-start");
                await capture.Hold(7);
                Console.WriteLine("Detached during the original SSE request");
            }
        }
        if (baseline && (Styled(live) || !LiveText().Contains("## Итог\\n**заголовко**")))
            throw new InvalidOperationException("Expected literal Markdown in 1.4.0");
        await capture.Matrix("closed");
        if (!Busy() || !live.IsVisible || Chat() != chat || Styled(live) == baseline)
            throw new InvalidOperationException("Unexpected rendering after DPI changes");
        if (floating != null)
        {
            Click(floating, "Dock");
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (Window.GetWindow(panel) != main || floating.IsVisible || !Busy() || Chat() != chat ||
                mock.Requests != 1 || !Styled(live)) throw new InvalidOperationException("Live response lost on return");
            Console.WriteLine("Docked same chat before response.completed");
            capture.Shot("docked-closed");
            await capture.Hold(8);
        }
        mock.Emit(null);
        await Wait(() => !Busy(), "Final response");
        var transcript = Element<FrameworkElement>(panel, "Transcript");
        await capture.Matrix("final");
        foreach (var t in Blocks(transcript).Where(t => Content(t) is "Итог" or "заголовко"))
            Console.WriteLine($"final [{Content(t)}] {t.FontSize} / {string.Join(", ", t.Inlines.OfType<Run>().Select(r => r.FontWeight))}");
        Console.WriteLine($"final styled={Styled(transcript)} requests={mock.Requests}");
        if (!Styled(transcript) || live.IsVisible || mock.Requests != 1 || Chat() != chat ||
            Blocks(transcript).Count(t => Content(t) == StreamFixture.Question) != 1)
            throw new InvalidOperationException("Expected one completed, formatted response");
        await capture.Hold(10);
    }
}
