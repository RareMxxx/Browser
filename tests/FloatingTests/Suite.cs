using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using L1Browser;

internal sealed partial class Suite(MainWindow main, string root)
{
    private AnalysisPanel Panel => main.Assistant;
    private AnalysisWindow Host => (AnalysisWindow)Window.GetWindow(Panel);
    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
        Console.WriteLine("OK " + scenario);
    }

    private static async Task Until(Func<bool> ready, string condition, int timeout = 7000)
    {
        long start = Environment.TickCount64;
        while (!ready())
        {
            if (Environment.TickCount64 - start > timeout) throw new TimeoutException(condition);
            await Task.Delay(35);
        }
    }

    private static void Click(Button button)
    {
        if (!button.IsEnabled || !button.IsVisible) throw new InvalidOperationException("Unavailable: " + button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Window.GetWindow(button)?.UpdateLayout();
    }

    private void Float()
    {
        Click(Panel.FloatButton);
        main.UpdateLayout();
        Host.UpdateLayout();
    }

    private void Snapshot(FrameworkElement element, string name, double scale = 1)
    {
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * scale),
            (int)Math.Ceiling(element.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var target = File.Create(Path.Combine(root, name + ".png"));
        encoder.Save(target);
    }

    public async Task Run(string step)
    {
        main.Width = 1080;
        main.Height = 720;
        main.UpdateLayout();
        Check(!Panel.IsVisible && !Application.Current.Windows.OfType<AnalysisWindow>().Any(),
            step + " startup waits for user action");
        Click(main.Analyze);
        if (step == "geometry") await Geometry();
        else if (step == "save") await Save();
        else if (step == "restore") await Restore();
        else Check(Window.GetWindow(Panel) == main && main.SidebarGrip.IsVisible, "docked preference after second restart");
    }

    private async Task Save()
    {
        var ui = Panel;
        var min = new Size(322, 428);
        var area = new Rect(-1500, -30, 1300, 680);
        var bad = new BrowserSession { AnalysisLeft = -10000, AnalysisTop = 10000, AnalysisWidth = 99999, AnalysisHeight = -5 };
        var fitted = AnalysisWindow.FitBounds(area, min, bad);
        var small = new Rect(0, 0, 680, 345);
        Check(small.Contains(AnalysisWindow.FitBounds(small, min, bad)), "short display fits the floating window");
        Check(area.Contains(fitted) && fitted.Width == area.Width && fitted.Height == min.Height,
            "off-screen position and invalid size clamped on a negative-coordinate monitor");
        Check(main.SidebarGrip.IsVisible && ui.Prompt.ActualWidth >= 245, "sidebar and editor minimum");
        using var mock = new Offline();
        using var client = new System.Net.Http.HttpClient(mock);
        ui.Client = client;
        ui.Prompt.Text = "Черновик";
        Click(ui.Config);
        ui.ApiAddress.Text = Offline.Endpoint;
        ui.Model.Text = "offline-model";
        ui.Secret.Password = "local-placeholder";
        ui.Vision.IsChecked = true;
        ui.Remember.IsChecked = false;
        ui.TokenLimit.Text = "6000";
        Float();
        var host = Host;
        Check(host.IsVisible && host.Owner == null && host.Topmost && host.Surface.Children.Count == 1 &&
            !main.SidebarGrip.IsVisible && main.SidebarColumn.ActualWidth < 1 &&
            ui == main.Assistant && ui.Parent == host.Surface, "single editor moved to independent WPF window");
        Check(ui.Settings.IsVisible && ui.Model.Text == "offline-model" && ui.TokenLimit.Text == "6000",
            "unsaved settings survive detach");
        Click(host.Dismiss);
        Check(!host.IsVisible && !ui.IsVisible, "title close hides");
        Click(main.Analyze);
        Check(Host == host && ui.Settings.IsVisible && ui.Secret.Password == "local-placeholder" &&
            ui.Prompt.Text == "Черновик", "settings, secret field and draft survive hide");
        Click(host.Dock);
        Check(!host.IsVisible && ui.Parent == main.AssistantDock && main.SidebarGrip.IsVisible &&
            ui.Settings.IsVisible && ui.Secret.Password == "local-placeholder", "dock restores same open settings");
        Click(ui.Apply);
        Check(ui.Send.Content.ToString() == "Отправить" && !File.Exists(Path.Combine(App.DataFolder, "openai.dpapi")),
            "mock API active, no credentials saved");
        Float();
        host.Width = host.MinWidth;
        host.Height = host.MinHeight;
        await Task.Delay(120);
        Check(ui.Prompt.ActualWidth >= 245 && ui.Send.IsVisible && ui.Body.ActualHeight > 30 &&
            host.Dock.IsVisible && host.Pin.IsVisible && host.Dismiss.IsVisible, "compact window editor and controls");
        var viewport = (ScrollViewer)ui.Prompt.Template.FindName("PART_ContentHost", ui.Prompt);
        Check(ui.Prompt.Text == "Черновик" && viewport.ExtentHeight <= viewport.ViewportHeight + .5,
            $"compact one-line draft fits without scrolling ({viewport.ExtentHeight}/{viewport.ViewportHeight})");
        Snapshot(host.Frame, "compact");
        host.Width = 490;
        host.Height = 650;
        await Task.Delay(120);
        Click(host.Pin);
        Check(!host.Topmost, "unpin");
        Click(host.Pin);
        Check(host.Topmost, "pin");
        main.WindowState = WindowState.Minimized;
        await Task.Delay(90);
        Check(host.IsVisible && host.WindowState != WindowState.Minimized, "browser minimize leaves assistant available");
        main.WindowState = WindowState.Normal;
        Click(host.Zoom);
        await Until(() => host.WindowState == WindowState.Maximized, "maximize");
        Click(host.Minimize);
        Check(host.WindowState == WindowState.Minimized, "minimize from maximized");
        Click(main.Analyze);
        Check(host.WindowState == WindowState.Maximized && host.IsVisible, "restore maximized via assistant command");
        Click(host.Zoom);
        await Until(() => host.WindowState == WindowState.Normal, "unmaximize");
        host.Close();
        Check(!host.IsVisible && ui.Prompt.Text == "Черновик", "Alt+F4 close route preserves draft");
        Click(main.Analyze);

        var pane = main.OpenPanes.First();
        Offline.OpenFixture(pane);
        await Until(() => pane.ReadyForAnalysis && pane.Core?.Source == Offline.Page, "offline WebView2", 50000);
        Click(ui.PageButton);
        await Until(() => !ui.Busy, "capture local page");
        Check(ui.Document.Text.Contains("Локальный материал") && !ui.Document.Text.Contains("private-field"),
            "page text captured with inputs excluded");
        ui.Document.Text = "Материал после правки";
        Click(host.Dock);
        Click(main.Analyze);
        Click(main.Analyze);
        Float();
        Check(ui.Snapshot.IsVisible && ui.Document.Text == "Материал после правки" &&
            ui.Prompt.Text == "Черновик", "docking and hiding preserve attachment edits and draft");
        Snapshot(host.Frame, "attachment");
        pane.Workspace.TearOff(pane, 0, main.PointToScreen(new(370, 220)));
        var detached = main.OpenPanes.Single(p => p.IsTabWindow);
        await Until(() => detached.ReadyForAnalysis, "detached page");
        Check(ui.ListSources().Contains(detached), "detached page listed");
        ui.SelectSource!(detached);
        await CaptureRegion(detached);
        var crop = ui.Crop.Source;
        Click(host.Dock);
        Float();
        Check(ui.Crop.Source == crop && ui.Picture.IsVisible, "same image after dock and float");

        ui.Keep.IsChecked = true;
        ui.Prompt.Text = "Опиши выделенную область";
        Click(ui.Send);
        await Until(() => ui.LiveAnswer.Children.OfType<System.Windows.Controls.TextBlock>().Any(b => b.Text.Contains("Первый фрагмент")), "offline SSE started");
        Check(ui.Busy && mock.Requests == 1, "one active stream");
        Snapshot(host.Frame, "stream");
        Click(host.Dock);
        Check(ui.Busy && ui.LiveAnswer.Children.OfType<System.Windows.Controls.TextBlock>().Any(b => b.Text.Contains("Первый фрагмент")) && ui.Parent == main.AssistantDock,
            "stream survives dock");
        Float();
        Click(host.Dismiss);
        Check(ui.Busy && !host.IsVisible && mock.Requests == 1, "stream continues behind hidden window");
        Click(main.Analyze);
        Check(ui.Busy && Host == host && ui.LiveAnswer.Children.OfType<System.Windows.Controls.TextBlock>().Any(b => b.Text.Contains("Первый фрагмент")), "reopen same stream");
        main.Activate();
        pane.Search.Focus();
        await Task.Delay(70);
        var focus = Keyboard.FocusedElement;
        int activations = 0;
        host.Activated += (_, _) => ++activations;
        mock.Continue.TrySetResult();
        await Until(() => !ui.Busy && ui.Keep.IsEnabled, "finish stream");
        await Task.Delay(620);
        Check(activations == 0 && Keyboard.FocusedElement == focus && !ui.IsKeyboardFocusWithin,
            "stream completion and source timer do not steal focus");
        var history = await new AnalysisHistory(App.DataFolder).ReadAsync();
        Check(mock.Requests == 1 && history.Single().Turns.Single() is
            { Answer: "Первый фрагмент и финал.", Input.Png.Length: > 8, Issue: null },
            "single completed answer, attached image and persisted history");
        mock.Denied = true;
        ui.Prompt.Text = "Проверка диагностики";
        Click(ui.Send);
        await Until(() => !ui.Busy && ui.Keep.IsEnabled, "mock 401");
        history = await new AnalysisHistory(App.DataFolder).ReadAsync();
        Check(history.Single().Turns.Last().Issue?.Length > 0 && ui.Transcript.Children.Count > 0,
            "diagnostic survives mock 401");
        Click(host.Dock);
        Float();
        Check(ui.Transcript.Children.Count > 0 && mock.Requests == 2, "history survives repeated reparenting");
        Window.GetWindow(detached).Close();
        Click(host.Pin);
        host.Width = 460;
        host.Height = 545;
        host.Left = 80;
        host.Top = 65;
        await Task.Delay(150);
        Check(!host.Topmost && Math.Abs(host.Width - 460) < 2, "save normal bounds and unpinned state");
        Click(host.Zoom);
        Click(host.Minimize);
    }

    private async Task CaptureRegion(BrowserPane pane)
    {
        bool correctOwner = false, behind = false;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(70) };
        timer.Tick += (_, _) =>
        {
            if (Application.Current.Windows.OfType<RegionPicker>().FirstOrDefault(w => w.IsVisible) is not { } picker)
                return;
            timer.Stop();
            correctOwner = picker.Owner == Window.GetWindow(pane);
            behind = !Host.Topmost;
            typeof(RegionPicker).GetMethod("ShowSelection", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(picker, [new Int32Rect(20, 20, 120, 80)]);
            Click(picker.Confirm);
        };
        timer.Start();
        try
        {
            Click(Panel.RegionButton);
            await Until(() => !Panel.Busy, "region picker", 18000);
        }
        finally { timer.Stop(); }
        Check(correctOwner && Panel.Crop.Source is BitmapSource { PixelWidth: 120, PixelHeight: 80 },
            "real region picker on detached window");
        Check(behind && Host.Topmost, "pinned window yields to region picker and restores pin");
    }

    private async Task Restore()
    {
        var host = Host;
        await Until(() => Panel.Transcript.Children.Count > 0, "restore encrypted history");
        Check(host.IsVisible && !host.Topmost && !main.SidebarGrip.IsVisible, "restore preferred mode and topmost");
        Check(Math.Abs(host.ActualWidth - 460) < 2 && Math.Abs(host.ActualHeight - 545) < 2 &&
            Math.Abs(host.Left - 80) < 2 && Math.Abs(host.Top - 65) < 2,
            $"restore last normal bounds ({host.Left}, {host.Top}, {host.ActualWidth}, {host.ActualHeight})");
        Snapshot(host.Frame, "restored");
        Click(host.Dock);
        Check(Panel.Transcript.Children.Count > 0 && main.SidebarGrip.IsVisible, "return restored history to sidebar");
    }
}
