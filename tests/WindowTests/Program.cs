using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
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

    private static string Root(string id) => Path.Combine(Path.GetTempPath(), "L1Windows-" + Guid.ParseExact(id, "N").ToString("N"));

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--worker", var id, var port, var step, var mode])
        {
            if (step is not ("save" or "restore") || Environment.GetEnvironmentVariable("L1_WINDOW_TEST") != id) return 2;
            using var log = new StreamWriter(Path.Combine(Root(id), step + ".log")) { AutoFlush = true };
            Console.SetOut(log);
            Console.SetError(log);
            try { return Worker(Root(id), int.Parse(port), step, mode); }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 2; }
        }
        if (args.Length > 1 || args.Length == 1 && args[0] is not ("--smoke" or "--addresses" or "--all" or "--stress"))
            throw new ArgumentException("WindowTests [--smoke | --addresses | --all | --stress]");
        return Run(args.FirstOrDefault() ?? "--smoke").GetAwaiter().GetResult();
    }

    private static int Worker(string root, int port, string step, string mode)
    {
        string profile = Path.Combine(root, "profile");
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", profile);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(profile, "WebView2"));
        var app = new App();
        app.InitializeComponent();
        int result = 2;
        app.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            var window = (MainWindow)app.MainWindow;
            try
            {
                var suite = new Suite(window, root, port, mode);
                await suite.Test(step);
                result = suite.Failures == 0 ? 0 : 1;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); }
            finally { window.Close(); }
        }));
        app.Run();
        return result;
    }

    private static async Task<int> Run(string mode)
    {
        string id = Guid.NewGuid().ToString("N");
        string root = Root(id), profile = Path.Combine(root, "profile");
        Directory.CreateDirectory(profile);
        Console.WriteLine($"Artifacts: {root}");
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        int port = ((IPEndPoint)server.LocalEndpoint).Port;
        _ = Serve(server);
        string url = $"http://127.0.0.1:{port}/";
        var seed = new
        {
            AutoUpdate = false, BlockAds = true, SelectedTab = 1,
            Tabs = new object[]
            {
                new { Name = "Archive", Count = 1, Urls = new[] { url + "archive" } },
                new { Name = "QA", Count = 2, Options = new object[]
                {
                    new { InnerTabs = new[] { new { Url = url + "first" }, new { Url = url + "second" } }, SelectedInner = 1 },
                    new { InnerTabs = new[] { new { Url = url + "right" } }, Profile = 2, Muted = true },
                    new { InnerTabs = new[] { new { Url = url + "hidden" } } }
                }}
            }
        };
        var file = Path.Combine(profile, "session.json");
        File.WriteAllText(file, JsonSerializer.Serialize(seed));
        // The hosted VM is already isolated. WebView2 can reject HWNDs on a
        // secondary desktop there (0x80070578). Inherit the runner's desktop.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted")
        {
            Console.WriteLine("Using the GitHub-hosted desktop with an isolated profile.");
            return await Workers(id, port, mode, null, file);
        }
        // STARTUPINFO sets the desktop before WPF/STA initialization. Do not switch the input desktop.
        string name = "L1-" + id;
        var desktop = CreateDesktop(name, 0, 0, 0, 0x1ff, 0);
        if (desktop == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try { return await Workers(id, port, mode, name, file); }
        finally { CloseDesktop(desktop); }
    }

    private static async Task<int> Workers(string id, int port, string mode, string? name, string file)
    {
        string root = Root(id), exe = Path.Combine(AppContext.BaseDirectory, "WindowTests.exe");
        Environment.SetEnvironmentVariable("L1_WINDOW_TEST", id);
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", Path.GetDirectoryName(file));
        int status = 0;
        foreach (var step in new[] { "save", "restore" })
        {
            var info = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = name };
            var args = new StringBuilder($"\"{exe}\" --worker {id} {port} {step} {mode}");
            const uint createNoWindow = 0x08000000;
            if (!CreateProcess(exe, args, 0, 0, false, createNoWindow, 0, root, ref info, out var pi))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            CloseHandle(pi.Thread);
            using var child = Process.GetProcessById(pi.Pid);
            _ = child.Handle;
            CloseHandle(pi.Process);
            Console.WriteLine($"{step} pid={child.Id} mode={mode}");
            try { await child.WaitForExitAsync().WaitAsync(TimeSpan.FromMinutes(mode == "--stress" ? 5 : 2)); }
            catch (TimeoutException)
            {
                child.Kill(entireProcessTree: true);
                throw;
            }
            string log = Path.Combine(root, step + ".log");
            if (File.Exists(log)) Console.Write(File.ReadAllText(log));
            if (child.ExitCode is not (0 or 1))
            {
                Console.Error.WriteLine($"Worker failed ({child.ExitCode})");
                return 2;
            }
            File.Copy(file, Path.Combine(root, step + ".json"));
            status |= child.ExitCode;
        }
        using var saved = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "save.json")));
        using var reopened = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "restore.json")));
        if (saved.RootElement.GetProperty("HideAddresses").GetBoolean() != (mode is "--all" or "--addresses") ||
            reopened.RootElement.GetProperty("HideAddresses").GetBoolean())
        {
            Console.Error.WriteLine("FAIL persisted HideAddresses before and after restart");
            status = 1;
        }
        foreach (var key in new[] { "Version", "SchemaVersion", "SessionVersion" })
        {
            if (!saved.RootElement.TryGetProperty(key, out var before)) continue;
            Console.WriteLine($"Session {key}={before}");
            if (!reopened.RootElement.TryGetProperty(key, out var after) || !JsonElement.DeepEquals(before, after))
            {
                Console.Error.WriteLine($"FAIL changed session {key}");
                status = 1;
            }
        }
        Console.WriteLine(status == 0 ? "PASS" : "FAIL");
        return status;
    }

    private static async Task Serve(TcpListener server)
    {
        while (true)
        {
            var client = await server.AcceptTcpClientAsync();
            _ = Reply(client);
        }
    }

    private static async Task Reply(TcpClient client)
    {
        using (client)
        try
        {
            using var stream = client.GetStream();
            using var input = new StreamReader(stream, Encoding.ASCII);
            var request = await input.ReadLineAsync();
            if (request is null) return;
            while (await input.ReadLineAsync() is { Length: > 0 }) { }
            var name = WebUtility.HtmlEncode(request.Split(' ').ElementAtOrDefault(1));
            string html = $"<!doctype html><title>{name}</title><body style='height:7000px;background:#1b202a;color:#92e7ce'>" +
                $"<header style='position:fixed;top:24px;left:28px;font:18px Segoe UI'><h1>{name}</h1><input id='draft'></header>";
            byte[] data = Encoding.UTF8.GetBytes(html);
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {data.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"));
            await stream.WriteAsync(data);
        }
        catch (IOException) { } // Chromium may cancel speculative connections.
    }
}
