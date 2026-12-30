using System.Text;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using L1Browser;

internal static class Program
{
    [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktop(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll")]
    private static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        internal int Size;
        internal string? Reserved, Desktop, Title;
        internal int X, Y, Width, Height, CharsX, CharsY, Fill, Flags;
        internal short ShowWindow, ReservedSize;
        internal nint ReservedData, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        internal nint Process, Thread;
        internal int Pid, Tid;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, nint processSecurity,
        nint threadSecurity, bool inherit, uint flags, nint environment, string? cwd,
        ref StartupInfo startup, out ProcessInfo process);

    [DllImport("user32.dll")] private static extern bool GetKeyboardState([Out] byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--worker"] && Environment.GetEnvironmentVariable("L1_SPELLING_TEST") is { } folder)
        {
            using var log = new StreamWriter(Path.Combine(folder, "test.log")) { AutoFlush = true };
            Console.SetOut(log);
            Console.SetError(log);
            int result = 1;
            var app = new App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.InitializeComponent();
            app.Dispatcher.InvokeAsync(async () =>
            {
                try { await Run(folder); result = 0; }
                catch (Exception ex) { Console.WriteLine(ex); }
                finally { app.Dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
            return result;
        }
        var name = "NotebookSpelling-" + Guid.NewGuid().ToString("N");
        string output = Path.Combine(Path.GetTempPath(), name);
        Directory.CreateDirectory(output);
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", Path.Combine(output, "profile"));
        Environment.SetEnvironmentVariable("L1_SPELLING_TEST", output);
        Console.WriteLine(output);
        var desktop = CreateDesktop(name, 0, 0, 0, 0x1ff, 0);
        if (desktop == 0) throw new Win32Exception();
        try
        {
            var info = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = name };
            var exe = Path.Combine(AppContext.BaseDirectory, "NotebookSpellingTests.exe");
            if (!CreateProcess(exe, new StringBuilder($"\"{exe}\" --worker"), 0, 0, false, 0x08000000, 0, output, ref info, out var pi))
                throw new Win32Exception();
            CloseHandle(pi.Thread);
            using var child = Process.GetProcessById(pi.Pid);
            _ = child.Handle;
            CloseHandle(pi.Process);
            if (!child.WaitForExit(60000)) { child.Kill(); throw new TimeoutException(); }
            Console.Write(File.ReadAllText(Path.Combine(output, "test.log")));
            return child.ExitCode;
        }
        finally { CloseDesktop(desktop); }
    }
    private static void Check(bool success, string label)
    {
        if (!success) throw new InvalidOperationException("FAIL " + label);
        Console.WriteLine("PASS " + label);
    }

    private static async Task Wait(Func<bool> ready, string label)
    {
        var time = Stopwatch.StartNew();
        while (!ready() && time.ElapsedMilliseconds < 3500) await Task.Delay(20);
        Check(ready(), label);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static void Snapshot(FrameworkElement element, string output, string file)
    {
        element.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(element);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, file + ".png"));
        png.Save(stream);
    }

    private static async Task Run(string output)
    {
        const string sample = "Список дел\r\n\r\nПроверить, нет ли ошипки в тексте.\r\n\r\n\r\nCheck the speling in the document.\r\n\r\nОтправить готовый документ.";
        var note = new NotebookWindow();
        note.Show();
        note.Activate();
        T Get<T>(string name) where T : FrameworkElement => (T)note.FindName(name);
        TextBox box = Get<TextBox>("Editor");
        Border menu = Get<Border>("SpellingMenu");
        StackPanel choices = Get<StackPanel>("SpellingChoices");
        var marks = Get<System.Windows.Shapes.Path>("SpellingMarks");
        var tree = Get<ListBox>("Tree");
        void Add() => Get<Button>("AddNote").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Add();
        Get<TextBox>("NameEditor").Text = "Проверка текста";
        box.Focus();
        box.Text = sample;
        box.CaretIndex = box.Text.Length;
        await Wait(() => marks.Data != null, "Windows dictionaries underline sample");
        Check(Get<TextBlock>("Count").ToolTip is string status && status.Contains("русский и английский"), "both Windows dictionaries available");
        await Task.Delay(650);
        Snapshot(note, output, "01-words");
        // Only this test process: no input desktop, system cursor or global hooks.
        // Route an actual WPF left down/up pair through its own input manager.
        async Task Click(FrameworkElement target, Point point)
        {
            var host = Window.GetWindow(target);
            var pixel = PresentationSource.FromVisual(host)!.CompositionTarget.TransformToDevice.Transform(target.TranslatePoint(point, host));
            var input = typeof(InputManager);
            Type Lookup(string name) => input.Assembly.GetType("System.Windows.Input." + name, true)!;
            void Report(string actions)
            {
                var report = Activator.CreateInstance(Lookup("RawMouseInputReport"), Enum.ToObject(Lookup("InputMode"), 0),
                    Environment.TickCount, PresentationSource.FromVisual(host), Enum.Parse(Lookup("RawMouseActions"), actions),
                    (int)Math.Round(pixel.X), (int)Math.Round(pixel.Y), 0, IntPtr.Zero);
                var arg = (InputEventArgs)Activator.CreateInstance(Lookup("InputReportEventArgs"), Mouse.PrimaryDevice, report)!;
                arg.RoutedEvent = (RoutedEvent)input.GetField("PreviewInputReportEvent", System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Static)!.GetValue(null)!;
                InputManager.Current.ProcessInput(arg);
            }
            Report("Activate, AbsoluteMove");
            var before = new byte[256];
            if (!GetKeyboardState(before)) throw new Win32Exception();
            var down = before.ToArray();
            down[1] = 0x80;
            if (!SetKeyboardState(down)) throw new Win32Exception();
            try { Report("Button1Press"); }
            finally { if (!SetKeyboardState(before)) throw new Win32Exception(); }
            Report("Button1Release");
            await Task.Delay(60);
        }
        async Task Word(string value)
        {
            box.Focus();
            await Wait(() => marks.Data != null, "marks ready");
            int index = box.Text.IndexOf(value, StringComparison.Ordinal) + 1;
            var rect = box.GetRectFromCharacterIndex(index);
            var point = new Point(rect.X + 2, rect.Y + rect.Height / 2);
            await Click(box, point);
            await Wait(() => menu.IsVisible, "left click opens suggestions for " + value);
            Check(menu.TranslatePoint(new Point(0, menu.ActualHeight), box).Y < rect.Top, "menu above word");
        }
        void Choose(string value)
        {
            var button = choices.Children.OfType<Button>().Single(b => (string)b.Content == value);
            // Secondary desktops cannot acquire native button capture. Check the actual hit target and invoke its WPF Click.
            var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), note);
            Check(note.InputHitTest(center) is DependencyObject obj && (button == obj || button.IsAncestorOf(obj)), "choice hit test");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!menu.IsVisible, "menu closed on explicit choice");
        }
        void Escape()
        {
            box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        }
        await Word("ошипки");
        Snapshot(note, output, "02-ru");
        Escape();
        Check(note.IsVisible && !menu.IsVisible && box.CaretIndex == sample.Length && box.Text == sample, "Esc restores caret, keeps text and window");
        await Task.Delay(750);
        await Word("ошипки");
        Choose("ошибки");
        var ru = sample.Replace("ошипки", "ошибки");
        Check(box.Text == ru && box.CaretIndex == ru.Length, "only Russian word changed");
        await Wait(() => marks.Data != null, "remaining error");
        Snapshot(note, output, "03-fixed");
        await Word("speling");
        Snapshot(note, output, "04-en");
        Choose("spelling");
        var en = ru.Replace("speling", "spelling");
        Check(box.Text == en && box.CaretIndex == en.Length, "only English word changed, caret adjusted");
        await Task.Delay(400);
        Check(marks.Data == null, "no errors in corrected text");
        Snapshot(note, output, "05-fixed");
        var savedKeys = new byte[256];
        if (!GetKeyboardState(savedKeys)) throw new Win32Exception();
        var ctrl = new byte[256];
        ctrl[0x11] = ctrl[0xa2] = 0x80;
        if (!SetKeyboardState(ctrl)) throw new Win32Exception();
        try
        {
            var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(box), Environment.TickCount, Key.Z)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            box.RaiseEvent(key);
            if (!key.Handled)
            {
                key.RoutedEvent = Keyboard.KeyDownEvent;
                box.RaiseEvent(key);
            }
        }
        finally { if (!SetKeyboardState(savedKeys)) throw new Win32Exception(); }
        Check(box.Text == ru, "Ctrl+Z restores only the English typo");
        await Word("speling");
        var stale = choices.Children.OfType<Button>().First();
        Add();
        box.Text = "Черновик";
        stale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!menu.IsVisible && box.Text == "Черновик", "stale choice cannot change a different note");
        tree.SelectedIndex = 1 - tree.SelectedIndex;
        Check(box.Text == ru, "original note draft preserved");
        await Task.Delay(750);
        await Word("speling");
        box.Text += " Текст";
        Check(!menu.IsVisible && box.Text == ru + " Текст", "new edit cancels suggestions");
        note.Width = 560;
        box.Text = sample;
        box.Select(0, 6);
        await Word("ошипки");
        Escape();
        Check(box.SelectedText == "Список", "Esc restores selection after click");
        note.Width = 1180;
        box.Text = string.Concat(Enumerable.Repeat("Строка текста\r\n", 5000)) + "speling";
        box.ScrollToHome();
        await Task.Delay(450);
        Check(marks.Data == null, "offscreen error not drawn");
        box.ScrollToEnd();
        await Word("speling");
        box.ScrollToHome();
        await Wait(() => !menu.IsVisible && marks.Data == null, "scroll dismisses suggestions and invalidates marks");
        box.Text = "ошипки speling";
        const System.Reflection.BindingFlags methods = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        var editor = (FrameworkElement)typeof(NotebookWindow).GetMethod("DetachEditor", methods)!.Invoke(note, null)!;
        var host = new Window { Width = 240, Height = 300, Content = editor, WindowStyle = WindowStyle.None };
        note.Hide();
        host.Show();
        host.Activate();
        await Word("ошипки");
        Check(menu.TranslatePoint(new Point(menu.ActualWidth, 0), host).X <= host.ActualWidth, "narrow dock menu fits");
        Snapshot(host, output, "06-narrow");
        host.Content = null;
        host.Close();
        typeof(NotebookWindow).GetMethod("AttachEditor", methods)!.Invoke(note, [editor]);
        note.Show();
        await Wait(() => marks.Data != null && !menu.IsVisible, "undock invalidates popup and redraws");
        Check(box.Text == "ошипки speling", "docking preserved draft");
        note.Close();
    }
}

