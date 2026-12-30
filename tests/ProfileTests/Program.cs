using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using L1Browser;

internal static partial class Program
{
    private static readonly string root = Directory.CreateTempSubdirectory("L1-profile-").FullName;
    private static readonly ConcurrentQueue<int> visits = new();

    private static void Check(bool success, string scenario)
    {
        if (!success) throw new Exception(scenario);
    }

    private static void Main(string[] args)
    {
        if (args is not [var exe] || Path.GetFileName(exe) != "L1Browser.exe" || !File.Exists(exe))
            throw new ArgumentException("ProfileTests <published single-file L1Browser.exe>");
        Console.WriteLine($"Artifacts: {root}");
        var local = Path.Combine(root, "User", "AppData", "Local");
        var profile = Path.Combine(local, "L1Browser");
        var package = Path.Combine(root, "Original");
        var moved = Path.Combine(root, "Moved package");
        var data = Path.Combine(package, "Data");
        foreach (var empty in new string?[] { null, "", "  " })
        {
            Check(ProfileStorage.Resolve(empty, false, package, local) == profile &&
                  ProfileStorage.Resolve(empty, false, moved, local) == profile, "Per-user default");
            Check(ProfileStorage.Resolve(empty, true, package, local) == data, "Portable default");
        }
        try { ProfileStorage.Resolve("", false, package, ""); throw new Exception("Unsafe fallback"); }
        catch (DirectoryNotFoundException) { }
        Check(ProfileStorage.Resolve(profile, true, package, local) == profile, "Override wins");
        Check(ProfileStorage.MutexName(profile, local) == @"Local\L1Browser.Main", "1.4.0 default mutex");
        Console.WriteLine("Passed default paths, blank overrides, missing LocalAppData and 1.4.0 default mutex.");

        Directory.CreateDirectory(package);
        Directory.CreateDirectory(profile);
        File.Copy(exe, Path.Combine(package, "L1Browser.exe"));
        Environment.SetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR", Path.Combine(root, "bundle"));
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", null);
        Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
            "--disable-background-networking --disable-component-update --no-proxy-server --host-resolver-rules=\"MAP * ~NOTFOUND, EXCLUDE 127.0.0.1\"");
        desktop = CreateDesktop(DesktopName, 0, 0, 0, 0x1ff, 0);
        if (desktop == 0) throw new System.ComponentModel.Win32Exception();
        try { Test(package, moved, profile); }
        finally { CloseDesktop(desktop); }
    }

    private static void Test(string package, string moved, string profile)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        _ = Serve(server);
        string url = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/";
        var session = Path.Combine(profile, "session.json");
        File.WriteAllText(session, JsonSerializer.Serialize(new
        {
            DividerSize = 11, HideAddresses = true,
            Tabs = new[] { new { Name = "Fixture", Count = 1, Urls = new[] { url } } }
        }));

        string legacy = @"Local\L1Browser." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile.ToUpperInvariant())));
        using (var mutex = new Mutex(true, legacy))
        using (new Browser(package, profile, 2)) { }
        using (var locked = File.Open(Path.Combine(profile, ".l1browser.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        using (new Browser(package, profile, 2)) { }
        using (var locked = File.Open(session, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (new Browser(package, profile, 3)) { }
        var unavailable = Path.Combine(root, "not-a-directory");
        File.WriteAllText(unavailable, "unchanged");
        using (new Browser(package, unavailable, 3)) { }
        var badWeb = Directory.CreateDirectory(Path.Combine(root, "bad-web-profile")).FullName;
        File.WriteAllText(Path.Combine(badWeb, "WebView2"), "occupied");
        using (new Browser(package, badWeb, 3)) { }
        Check(!File.Exists(Path.Combine(badWeb, "session.json")), "No partial session");
        Check(File.ReadAllText(unavailable) == "unchanged" && Directory.GetFileSystemEntries(package).Length == 1, "No fallback");
        Console.WriteLine("Passed 1.4.0 lock, exclusive profile lock, busy session, blocked WebView2, unavailable directory and no fallback.");

        using (new Browser(package, profile))
        {
            VisitNumber(1);
            using (new Browser(package, Path.Combine(profile, ".") + "\\", 2)) { }
            var other = Path.Combine(root, "second profile");
            using (new Browser(package, other)) { }
            Check(File.Exists(Path.Combine(other, "session.json")), "Concurrent independent profile");
        }
        Check(Directory.EnumerateFiles(Path.Combine(profile, "WebView2"), "*", SearchOption.AllDirectories).Any(), "WebView2 storage");
        Check(Directory.GetFileSystemEntries(package).Length == 1, "No data beside EXE");
        Directory.Move(package, moved);
        using (new Browser(moved, profile)) VisitNumber(2);
        File.WriteAllText(Path.Combine(moved, "installed.flag"), "fixture");
        using (new Browser(moved, profile)) VisitNumber(3);
        using var saved = JsonDocument.Parse(File.ReadAllBytes(session));
        var state = saved.RootElement;
        Check(state.GetProperty("HideAddresses").GetBoolean() && state.GetProperty("DividerSize").GetInt32() == 11 &&
              state.GetProperty("Tabs")[0].GetProperty("Name").GetString() == "Fixture" &&
              state.GetProperty("Tabs")[0].GetProperty("Urls")[0].GetString() == url, "Session settings after move");
        Check(Directory.GetFileSystemEntries(moved).Length == 2, "MSI mode files");
        Console.WriteLine("Passed package move, second instance, independent profile, MSI marker, session and WebView2 localStorage.");

        File.Delete(Path.Combine(moved, "installed.flag"));
        File.WriteAllText(Path.Combine(moved, "portable.flag"), "1.4.0");
        var portable = Path.Combine(moved, "Data");
        Directory.CreateDirectory(portable);
        var portableSession = Path.Combine(portable, "session.json");
        File.WriteAllText(portableSession, """{"Tabs":[{"Name":"Portable fixture","Count":1}],"DividerSize":13}""");
        using (new Browser(moved, "  ")) { }
        using var json = JsonDocument.Parse(File.ReadAllBytes(portableSession));
        Check(json.RootElement.GetProperty("DividerSize").GetInt32() == 13 &&
              json.RootElement.GetProperty("SelectedTab").GetInt32() == 0 && !File.Exists(Path.Combine(moved, "session.json")),
              "Portable Data session restored");
        Console.WriteLine("Passed explicit portable.flag and Data with a blank override.");
    }

    private static void VisitNumber(int expected)
    {
        Check(SpinWait.SpinUntil(() => !visits.IsEmpty, 30000) && visits.TryDequeue(out int actual) && actual == expected,
            "Expected localStorage visit " + expected);
    }

    private static async Task Serve(TcpListener server)
    {
        while (true)
        {
            _ = Respond(await server.AcceptTcpClientAsync());
        }
    }

    private static async Task Respond(TcpClient socket)
    {
        using (socket)
        try
        {
            using var stream = socket.GetStream();
            using var reader = new StreamReader(stream);
            string? request = await reader.ReadLineAsync();
            if (request == null) return;
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
            string path = request.Split(' ')[1];
            if (path.StartsWith("/count/") && int.TryParse(path[7..], out int count)) visits.Enqueue(count);
            string body = path == "/" ? """
                <title>Fixture</title><script>
                const n = Number(localStorage.visits || 0) + 1;
                localStorage.visits = n;
                fetch('/count/' + n);
                </script>
                """ : "";
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
        }
        catch (IOException) { /* WebView2 may close unused speculative connections. */ }
    }
}
