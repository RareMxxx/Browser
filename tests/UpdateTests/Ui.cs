using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using L1Browser;
using static Program;

internal sealed class Ui(bool live) : Application
{
    internal static int RunTests(bool live)
    {
        var app = new Ui(live) { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "App.xaml"));
        string resources = source.Split("<Application.Resources>")[1].Split("</Application.Resources>")[0];
        app.Resources = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
            """ + resources + "</ResourceDictionary>");
        return app.Run();
    }

    private sealed class SlowDownload(byte[] data) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position > 0) await Task.Delay(Timeout.Infinite, ct);
            return await base.ReadAsync(buffer, ct);
        }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            var data = new byte[200000];
            string json = Json(assets: [Asset(ReleaseUpdater.ExeName, 13, data.Length, SHA256.HashData(data))]);
            int calls = 0;
            var mock = new Mock { Respond = (request, _) =>
            {
                Check(request.Headers.Authorization == null, "Anonymous UI");
                Interlocked.Increment(ref calls);
                return Task.FromResult(request.RequestUri!.AbsoluteUri == Latest ? Reply(json) :
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SlowDownload(data)) });
            } };
            using var client = new HttpClient(mock);
            using var updates = new UpdateSession(client, PackageKind.Exe, Path.Combine(Root, ReleaseUpdater.ExeName),
                Version.Parse(ReleaseUpdater.VersionText));
            var session = new BrowserSession { AutoUpdate = true };
            Check(session.Save(Path.Combine(App.DataFolder, "session.json")), "Save isolated startup check");
            var main = new MainWindow { BrowserUpdates = updates, ShowInTaskbar = false, ShowActivated = false,
                Opacity = 0, Width = 900, Height = 480 };
            MainWindow = main;
            main.Show();
            await Until(() => updates.Available && !updates.Busy);
            main.UpdateLayout();
            Check(calls == 1 && main.UpdateIndicator.IsVisible && main.More.IsVisible, "One silent startup check");
            Capture(main.Caption, "indicator");
            await Indicator(main, async settings =>
            {
                Check(settings.UpdatesPage.IsVisible && settings.Updates.IsEnabled && settings.Updates.IsChecked == true,
                    "Updates section, auto check without token");
                Check(settings.LatestVersion.Text == "1.10.0" && settings.Published.Text.Contains("2026") &&
                      settings.LastCheck.Text.Contains('.') && settings.ReleaseNotes.Text.Contains("настройки"), "Release details");
                Capture((FrameworkElement)settings.Content, "updates");
                settings.Width = settings.MinWidth;
                settings.Height = settings.MinHeight;
                settings.UpdateLayout();
                Check(settings.Install.IsEnabled && settings.Install.ActualWidth > 100 && settings.Check.ActualWidth > 90,
                    "Actions at minimum size");
                Capture((FrameworkElement)settings.Content, "minimum");
                Click(settings.Install);
                await Until(() => settings.Progress.Value is > 0 and < 100);
                Check(settings.Cancel.IsVisible, "Progress and cancellation");
                Capture((FrameworkElement)settings.Content, "progress");
            });
            Check(updates.Busy, "Closing settings keeps download alive");
            await Indicator(main, async settings =>
            {
                Check(settings.Cancel.IsVisible && settings.Progress.Value > 0, "Restored progress");
                Click(settings.Cancel);
                await Until(() => !updates.Busy);
                Check(!updates.Ready && !updates.Failed && updates.Available && !Directory.EnumerateFiles(Root, "*.tmp").Any(),
                    "Cancelled download, files removed");
                mock.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                Click(settings.Check);
                await Until(() => !updates.Busy);
                Check(updates.Failed && !main.UpdateIndicator.IsVisible && !settings.Install.IsEnabled, "Failed refresh clears offer");
            });
            if (live)
            {
                using var real = new UpdateSession(ReleaseUpdater.Client, PackageKind.Exe,
                    Path.Combine(Root, ReleaseUpdater.ExeName), Version.Parse(ReleaseUpdater.VersionText));
                var settings = new SettingsWindow(session, () => { }, _ => false, () => false, real, true)
                    { ShowInTaskbar = false, Opacity = 0, ShowActivated = false, Height = 680 };
                settings.Show();
                Click(settings.Check);
                await Until(() => !real.Busy);
                Check(real.Release != null && !real.Release.Authenticated && settings.LatestVersion.Text == real.Release.Version.ToString()
                      && settings.ReleaseNotes.Text == real.Release.Notes && settings.Install.IsEnabled == real.Available, real.Message);
                Capture((FrameworkElement)settings.Content, "updates-live");
                Console.WriteLine($"Anonymous UI: {settings.LatestVersion.Text}, {settings.UpdateMessage.Text}");
                settings.Close();
            }
            main.Close();
            Console.WriteLine("Passed WPF startup, indicator click, settings, progress, background, cancellation and failure UI.");
            Shutdown(0);
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); Shutdown(1); }
    }

    private async Task Indicator(MainWindow main, Func<SettingsWindow, Task> test)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Dispatcher.InvokeAsync(async () =>
        {
            var settings = Windows.OfType<SettingsWindow>().Single();
            settings.Opacity = 0;
            try
            {
                settings.UpdateLayout();
                await test(settings);
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
            finally { settings.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Click(main.UpdateIndicator);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static void Click(Button button)
    {
        Check(button.IsVisible && button.IsEnabled, "Button unavailable " + button.Name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static async Task Until(Func<bool> ready)
    {
        for (int i = 0; i < 250 && !ready(); i++) await Task.Delay(20);
        Check(ready(), "UI timeout");
    }

    private static void Capture(FrameworkElement element, string name)
    {
        var owner = Window.GetWindow(element);
        if (element is Border border) border.Background = owner.Background;
        if (element is Grid grid) grid.Background = owner.Background;
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Root, name + ".png"));
        encoder.Save(file);
    }
}
