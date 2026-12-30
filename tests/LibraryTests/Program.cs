using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal static class Program
{
    private const BindingFlags Internal = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly Type Library = typeof(L1Browser.App).Assembly.GetType("L1Browser.BrowserLibrary", true)!;
    private static object Open() => Activator.CreateInstance(Library, nonPublic: true)!;
    private static void Call(object instance, string method, params object[] args) =>
        Library.GetMethod(method, Internal)!.Invoke(instance, args);
    private static T Get<T>(object instance, string property) =>
        (T)Library.GetProperty(property, Internal)!.GetValue(instance)!;
    private static void Check(bool success, string scenario)
    {
        if (!success) throw new InvalidOperationException(scenario);
    }

    [STAThread]
    private static int Main()
    {
        var profile = Directory.CreateTempSubdirectory("L1LibraryTests-");
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", profile.FullName);
        var app = new Application();
        using var view = new WebView2
        {
            CreationProperties = new CoreWebView2CreationProperties
            {
                UserDataFolder = Path.Combine(AppContext.BaseDirectory, "LibraryTest.WebView2")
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
                await CheckFiles(profile.FullName);
                await view.EnsureCoreWebView2Async().WaitAsync(TimeSpan.FromSeconds(40));
                await CheckDownload(view.CoreWebView2, profile.FullName);
                Console.WriteLine("Library recovery, delayed writes and WebView2 download tests passed.");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                Console.Error.WriteLine($"Test profile: {profile.FullName}");
                app.Shutdown(1);
            }
        };
        int result = app.Run(window);
        if (result == 0)
        {
            foreach (var file in profile.EnumerateFiles())
                if (!file.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                    (file.Name.StartsWith("library.json", StringComparison.Ordinal) || file.Name == "fixture.txt"))
                    file.Delete();
            profile.Delete();
        }
        return result;
    }

    private static async Task Until(Func<bool> done, string scenario)
    {
        for (int attempt = 0; attempt < 200; attempt++)
        {
            if (done()) return;
            await Task.Delay(50);
        }
        throw new TimeoutException(scenario);
    }

    private static async Task CheckFiles(string folder)
    {
        var dataFolder = typeof(L1Browser.App).GetProperty("DataFolder", BindingFlags.Static | BindingFlags.NonPublic);
        Check(Equals(dataFolder?.GetValue(null), folder), "Test profile not isolated");
        string path = Path.Combine(folder, "library.json");
        string[] Backups() => Directory.GetFiles(folder, "library.json.*.bak");
        string[] Urls(string list)
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            return json.RootElement.GetProperty(list).EnumerateArray().Select(e => e.GetProperty("Url").GetString()!).ToArray();
        }

        const string first = "https://first.example/", second = "https://second.example/";
        File.WriteAllText(path + ".tmp", "existing");
        var initial = Open();
        Call(initial, "ToggleBookmark", first, "First");
        Call(initial, "Visit", first, "First");
        await Until(() => Urls("History").SequenceEqual([first]), "Delayed history write");
        Check(File.ReadAllText(path + ".tmp") == "existing", "Overwrote an unrelated temporary file");
        byte[] original = File.ReadAllBytes(path);
        object locked;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            locked = Open();
            Call(locked, "ToggleBookmark", second, "Second");
            Check(Get<bool>(locked, "WriteFailed"), "Exclusive lock did not block saving");
            Call(locked, "Visit", second, "Second");
        }
        Check(File.ReadAllBytes(path).SequenceEqual(original), "Locked original changed");
        await Until(() => !Get<bool>(locked, "WriteFailed"), "Retry after unlock");
        Check(Urls("Bookmarks").SequenceEqual([second, first]) && Urls("History").SequenceEqual([second, first]) &&
            Backups().Length == 0, "Retry must merge existing and pending entries");

        foreach (string text in new[] { "{\"Bookmarks\":[", "null", "{}", """
            {"Bookmarks":[null,{"Title":"First","Url":"https://first.example/"}],"History":null}
            """ })
        {
            byte[] damaged = Encoding.UTF8.GetBytes(text);
            File.WriteAllBytes(path, damaged);
            string[] old = Backups();
            var recovery = Open();
            Check(Get<string?>(recovery, "StorageWarning") != null, "Missing damaged library warning");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Call(recovery, "ToggleBookmark", second, "Second");
            Check(Get<bool>(recovery, "WriteFailed") && File.ReadAllBytes(path).SequenceEqual(damaged) &&
                Backups().Length == old.Length, "Failed backup must leave the damaged original in place");
            Call(recovery, "Visit", second, "Second");
            await Until(() => Backups().Length > old.Length, "Missing backup after unlock");
            Call(recovery, "ToggleBookmark", second, "Second");
            Check(File.ReadAllBytes(Backups().Except(old).Single()).SequenceEqual(damaged), "Incorrect backup");
            Check(Urls("History").SequenceEqual([second]), "Lost recent visit");
            if (text.Contains(first)) Check(Urls("Bookmarks").SequenceEqual([first]), "Lost recoverable bookmark");
        }
        Check(!Directory.EnumerateFiles(folder, "library.json.*.tmp").Any(), "Staging file left behind");
    }

    private static async Task CheckDownload(CoreWebView2 core, string folder)
    {
        var library = Open();
        Call(library, "Attach", core);
        Call(library, "Attach", core);
        var downloads = Get<IList>(library, "Downloads");
        string file = Path.Combine(folder, "fixture.txt");
        core.DownloadStarting += (_, e) => { e.ResultFilePath = file; e.Handled = true; };
        core.NavigateToString("""
            <!doctype html><body><script>
            const a = document.createElement('a');
            a.href = URL.createObjectURL(new Blob(['fixture'], {type:'text/plain'}));
            a.download = 'fixture.txt'; document.body.append(a); a.click();
            </script></body>
            """);
        await Until(() => downloads.Count != 0 && downloads[0]!.GetType()
            .GetField("_operation", Internal)!.GetValue(downloads[0]) == null, "Terminal download not detached");
        Check(downloads.Count == 1 && File.ReadAllText(file) == "fixture", "Duplicate handler or incomplete file");
    }
}
