using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using L1Browser;
using Keys = System.Windows.Input.Key;

internal static partial class Program
{
    // Input stays inside this test's WPF dispatcher. Never send keystrokes to the desktop.
    private sealed class TestKeyboard() : KeyboardDevice(InputManager.Current)
    {
        internal ModifierKeys Mods;
        protected override KeyStates GetKeyStatesFromSystem(Key key) => key switch
        {
            Keys.LeftShift when Mods.HasFlag(ModifierKeys.Shift) => KeyStates.Down,
            Keys.LeftCtrl when Mods.HasFlag(ModifierKeys.Control) => KeyStates.Down,
            Keys.LeftAlt when Mods.HasFlag(ModifierKeys.Alt) => KeyStates.Down,
            _ => KeyStates.None
        };
    }

    private static void ComposerBounds(AnalysisPanel panel)
    {
        static Rect Bounds(FrameworkElement child, FrameworkElement parent) =>
            new(child.TranslatePoint(new Point(), parent), child.RenderSize);
        var editor = Bounds(panel.Prompt, panel);
        var send = Bounds(panel.Send, panel);
        var model = Bounds(panel.Connection, panel);
        var host = new Rect(panel.RenderSize);
        host.Inflate(0.1, 0.1);
        Check(host.Contains(send) && host.Contains(model) && host.Contains(editor), "Composer outside panel");
        Check(send.Left >= model.Right && editor.Bottom <= send.Top && editor.Bottom <= model.Top,
            "Overlapping editor and actions");
        Check(Bounds(panel.AutoScroll, panel).Top >= send.Bottom &&
            host.Contains(Bounds(panel.Keep, panel)), "History overlaps composer");
        Check(panel.Send.ActualWidth >= 80 && panel.Body.ActualHeight > 15, "Body or action clipped");
        Check(panel.FloatButton.ActualWidth >= 28 && host.Contains(Bounds(panel.FloatButton, panel)),
            "Float button not visible");
    }

    private static async Task Composer(Grid host)
    {
        var mock = new Mock();
        using var client = new HttpClient(mock);
        var connection = new AnalysisConnection(App.DataFolder);
        connection.Apply(Key, new("local/mock-chat-very-long-model-name", Endpoint: "https://assistant.invalid/v1/responses"), true);
        var panel = new AnalysisPanel { Client = client };
        Grid.SetColumn(panel, 1);
        host.Children.Add(panel);
        panel.Open();
        panel.SetSource(null);

        async Task Layout(int width, int height, string label, string text)
        {
            host.ColumnDefinitions[1].Width = new GridLength(width);
            panel.Height = height;
            panel.Prompt.Text = text;
            panel.Prompt.CaretIndex = text.Length;
            await Task.Delay(60);
            host.UpdateLayout();
            Preview(panel, "after-" + label);
            ComposerBounds(panel);
            Console.WriteLine($"{width}x{height} {label} input={panel.Prompt.ActualWidth}x{panel.Prompt.ActualHeight} body={panel.Body.ActualHeight} send={panel.Send.ActualWidth}");
        }
        const string query = "Сравни эти данные с предыдущим ответом и объясни различия.\r\nСводку оформи таблицей.";
        await Layout(302, 332, "narrow", query);
        await Layout(382, 660, "normal", "");
        await Layout(720, 780, "wide", query);
        var keyboard = new TestKeyboard();
        bool KeyDown(UIElement target, Key key, ModifierKeys mods = ModifierKeys.None, bool repeat = false)
        {
            panel.UpdateLayout();
            keyboard.Mods = mods;
            var args = new KeyEventArgs(keyboard, PresentationSource.FromVisual(target), 0,
                key == Keys.DeadCharProcessed ? Keys.Enter : key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            if (key == Keys.DeadCharProcessed)
                typeof(KeyEventArgs).GetMethod("MarkDeadCharProcessed", Hidden)!.Invoke(args, null);
            if (repeat)
                typeof(KeyEventArgs).GetMethod("SetRepeat", Hidden)!.Invoke(args, [true]);
            target.RaiseEvent(args);
            return args.Handled;
        }

        var prompt = panel.Prompt;
        double twoLines = prompt.ActualHeight;
        prompt.Text = "Одна строка";
        host.UpdateLayout();
        Check(prompt.ActualHeight < twoLines, "Composer did not shrink");
        await Layout(302, 660, "wrapped", new string('я', 180));
        Check(prompt.ActualHeight > twoLines, "Growth on wrap");
        string longDraft = string.Join("\r\n", Enumerable.Repeat("Очень длинный черновик.", 80));
        await Layout(720, 780, "long", longDraft);
        void CheckLongDraft(int lines)
        {
            double expected = twoLines / 2 * lines;
            Check(Math.Abs(prompt.ActualHeight - expected) <= 1 &&
                Math.Abs(prompt.MaxHeight - expected) <= 1 && prompt.ExtentHeight > prompt.ViewportHeight,
                $"Scrollable draft should show {lines} lines ({expected} DIP), got {prompt.ActualHeight} / {prompt.MaxHeight}");
            Check(prompt.Text == longDraft && prompt.CaretIndex == longDraft.Length, "Draft lost during resize");
        }
        CheckLongDraft(8);
        await Layout(302, 332, "long-narrow", longDraft);
        Check(prompt.ActualHeight < 90 && prompt.ExtentHeight > prompt.ViewportHeight, "Small height cap");
        CheckLongDraft(3);
        // Keep the text and caret untouched across both measure passes.
        for (int i = 0; i < 10; i++)
        {
            bool wide = i % 2 == 0;
            host.ColumnDefinitions[1].Width = new GridLength(wide ? 720 : 302);
            panel.Height = wide ? 780 : 332;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            ComposerBounds(panel);
            CheckLongDraft(wide ? 8 : 3);
        }
        Call(panel, "ShowMessage", "Подробное сообщение о состоянии подключения. Проверьте адрес модели и повторите запрос.");
        await Layout(302, 332, "status", longDraft);
        CheckLongDraft(2);
        await Layout(280, 332, "extra-narrow", longDraft);
        Call(panel, "ShowMessage", "");
        await Layout(382, 660, "empty", " \r\n ");
        Check(!panel.Send.IsEnabled && KeyDown(prompt, Keys.Enter) && mock.Count == 0 && !panel.Busy, "Whitespace submitted");
        prompt.Text = "abXYcd";
        prompt.Select(2, 2);
        KeyDown(prompt, Keys.Enter, ModifierKeys.Shift);
        Check(prompt.Text == "ab\r\ncd" && prompt.CaretIndex == 4 && prompt.SelectionLength == 0, "Shift+Enter selection replacement");
        prompt.Text = new string('x', prompt.MaxLength - 1);
        KeyDown(prompt, Keys.Enter, ModifierKeys.Shift);
        Check(prompt.Text.Length == prompt.MaxLength - 1, "Do not split CRLF past maximum length");
        prompt.Text = "Первая строка";
        prompt.CaretIndex = prompt.Text.Length;
        Check(KeyDown(prompt, Keys.Enter, ModifierKeys.Shift) && prompt.AcceptsReturn, "Shift+Enter ignored");
        Check(prompt.Text.EndsWith('\n') && mock.Count == 0, "Line break");
        prompt.AppendText("Вторая строка");
        Check(!KeyDown(prompt, Keys.Enter, ModifierKeys.Alt), "Alt+Enter intercepted");
        Check(!KeyDown(prompt, Keys.ImeProcessed), "IME processed key intercepted");
        Check(!KeyDown(prompt, Keys.DeadCharProcessed), "Dead key intercepted");
        var composition = new TextComposition(InputManager.Current, prompt, "文", TextCompositionAutoComplete.Off);
        void Compose(RoutedEvent routedEvent) => prompt.RaiseEvent(
            new TextCompositionEventArgs(keyboard, composition) { RoutedEvent = routedEvent });
        Compose(TextCompositionManager.PreviewTextInputStartEvent);
        Compose(TextCompositionManager.PreviewTextInputUpdateEvent);
        Check(!panel.Send.IsEnabled && !KeyDown(prompt, Keys.Enter) && !KeyDown(prompt, Keys.Escape) && !panel.Busy,
            "IME confirmation/cancellation intercepted");
        Compose(TextCompositionManager.PreviewTextInputEvent);
        Check(panel.Send.IsEnabled && KeyDown(prompt, Keys.Enter, repeat: true) && !panel.Busy, "Held key submitted");
        var editorDraft = prompt.Text;
        panel.ClearValue(FrameworkElement.HeightProperty);
        var detached = new Grid();
        var floating = new Window
        {
            Content = detached, Width = 480, Height = 580, Opacity = 0, ShowActivated = false,
            ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize
        };
        floating.Show();
        bool away = false;
        int moves = 0;
        var dockedIcon = panel.FloatIcon.Data.ToString();
        var dockedHint = panel.FloatButton.ToolTip;
        panel.FloatRequested += () =>
        {
            ((Grid)panel.Parent).Children.Remove(panel);
            away = !away;
            (away ? detached : host).Children.Add(panel);
            panel.SetFloating(away);
            moves++;
        };
        async Task Move()
        {
            int previous = moves;
            var priorFocus = Keyboard.FocusedElement;
            Click(panel.FloatButton);
            await Task.Delay(60);
            Check(moves == previous + 1 && (panel.FloatIcon.Data.ToString() != dockedIcon) == away &&
                (!Equals(panel.FloatButton.ToolTip, dockedHint)) == away, "Float event/icon/hint");
            Check(ReferenceEquals(priorFocus, Keyboard.FocusedElement), "Reparent stole keyboard focus");
        }
        Click(panel.Config);
        panel.Model.Text = "unsaved-model";
        panel.Secret.Password = "temporary-credential";
        Check(!KeyDown(panel.Model, Keys.Enter) && !KeyDown(panel.Secret, Keys.Enter), "Settings field intercepted");
        await Move();
        Check(panel.Settings.IsVisible && panel.Secret.Password == "temporary-credential" &&
            panel.Model.Text == "unsaved-model", "Settings lost");
        await Move();
        Click(panel.Back);
        Check(prompt.Text == editorDraft && mock.Count == 0, "Settings changed draft");
        var attachment = Activator.CreateInstance(typeof(AnalysisPanel).GetNestedType("Attachment",
            System.Reflection.BindingFlags.NonPublic)!, "Страница", "Офлайн", null, false);
        Call(panel, "Display", attachment);
        Check(!KeyDown(panel.Document, Keys.Enter) && !KeyDown(panel.Document, Keys.Enter, ModifierKeys.Control),
            "Attachment editor intercepted");
        await Move();
        await Move();
        Check(panel.Document.Text == "Офлайн" && prompt.Text == editorDraft, "Attachment lost on docking");
        Call(panel, "Display", (object?)null);
        mock.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Check(KeyDown(prompt, Keys.Enter) && panel.Busy, "Enter did not start");
        await Wait(() => HasLiveText(panel, "Поток"), "Incremental output");
        Check(mock.Count == 1 && mock.Input[0].GetProperty("content").GetString() == editorDraft &&
            prompt.Text.Length == 0 && panel.Send.IsEnabled && panel.Send.Content.Equals("Стоп"), "Single submission");
        prompt.Text = "Черновик во время ответа";
        prompt.Select(2, 4);
        Check(KeyDown(prompt, Keys.Enter) && KeyDown(prompt, Keys.Enter, repeat: true), "Enter leaked during stream");
        await Move();
        Check(prompt.SelectedText == "рнов" && panel.Busy && HasLiveText(panel, "Поток"), "Reparent lost selection/stream");
        Preview(panel, "after-stream-floating");
        await Move();
        Check(mock.Count == 1 && panel.Busy, "Enter duplicated or stopped request");
        mock.Pause.SetResult();
        await Wait(() => !panel.Busy, "Reply did not complete");
        Check(prompt.Text == "Черновик во время ответа" && panel.Transcript.Children.Count > 0, "Lost next draft or Markdown");
        var markdown = panel.Transcript.Children[1];
        await Move();
        await Move();
        Check(ReferenceEquals(markdown, panel.Transcript.Children[1]), "Reparent rebuilt Markdown");
        Check(KeyDown(prompt, Keys.Enter, repeat: true) && !panel.Busy, "Repeat submitted after completion");
        mock.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Check(KeyDown(prompt, Keys.Enter, ModifierKeys.Control), "Ctrl+Enter compatibility");
        await Wait(() => mock.Count == 2 && HasLiveText(panel, "Поток"), "Ctrl+Enter response");
        prompt.Text = "После отмены";
        Click(panel.Send);
        Check(!panel.Send.IsEnabled && KeyDown(prompt, Keys.Enter), "Cancellation race");
        await Wait(() => !panel.Busy, "Stop failed");
        Check(prompt.Text == "После отмены" && panel.Send.IsEnabled && mock.Count == 2, "Draft lost after stop");
        mock.Pause = null;
        Click(panel.Send);
        await Wait(() => !panel.Busy, "Button send failed");
        Check(mock.Count == 3 && !panel.Send.IsEnabled && prompt.Text.Length == 0, "Button did not submit exactly once");
        Preview(panel, "after-markdown");
        mock.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        prompt.Text = "Отменить по Esc";
        KeyDown(prompt, Keys.Enter);
        await Wait(() => mock.Count == 4 && HasLiveText(panel, "Поток"), "Escape scenario");
        Check(KeyDown(prompt, Keys.Escape) && !panel.Send.IsEnabled, "Escape did not stop");
        await Wait(() => !panel.Busy, "Cancellation did not settle");
        Check(!panel.Send.IsEnabled && mock.Count == 4, "Empty input re-enabled after stop");
        floating.Close();
        panel.Reset();
    }
}
