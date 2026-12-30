using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--panel"))
        {
            if (Environment.GetEnvironmentVariable("L1_PANEL_ROOT") is not { } root ||
                root != Directory.GetCurrentDirectory()) return 2;
            using var log = new StreamWriter(Path.Combine(root, "panel.log")) { AutoFlush = true };
            Console.SetOut(log);
            try { return Panel.Run(root, args); }
            catch (Exception ex) { Console.WriteLine(ex); return 2; }
        }
        if (args.Length == 0 || !Path.GetFileName(args[0]).Equals("L1Browser.exe", StringComparison.OrdinalIgnoreCase) ||
            args.Skip(1).Any(x => x is not ("--baseline" or "--frames" or "--enter")))
            throw new ArgumentException("PackagedPanelTests <path to L1Browser.exe> [--baseline] [--frames] [--enter]");
        var output = Directory.CreateTempSubdirectory("L1-packaged-").FullName;
        Console.WriteLine($"Artifacts: {output}");
        var exe = Path.Combine(output, "L1Browser.exe");
        File.Copy(args[0], exe);
        var flag = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[0]))!, "portable.flag");
        if (File.Exists(flag)) File.Copy(flag, Path.Combine(output, "portable.flag"));
        Console.WriteLine($"{FileVersionInfo.GetVersionInfo(exe).FileVersion}, portable={File.Exists(flag)}");
        Environment.SetEnvironmentVariable("DOTNET_BUNDLE_EXTRACT_BASE_DIR", Path.Combine(output, "runtime"));
        Environment.SetEnvironmentVariable("L1_PANEL_ROOT", output);
        var name = "L1-" + Guid.NewGuid().ToString("N");
        var desktop = CreateDesktop(name, 0, 0, 0, 0x1ff, 0);
        if (desktop == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var profile = Seed(output, "exe-profile");
            using (var app = Start(exe, output, name, ""))
            {
                Smoke(app, desktop, profile);
                Console.WriteLine($"PASS packaged process {app.Id}: visible window, clean close and session write.");
            }
            Bundle.Extract(exe, Path.Combine(output, "managed"));
            Seed(output, "panel-profile");
            using var worker = Start(Path.Combine(AppContext.BaseDirectory, "PackagedPanelTests.exe"), output,
                name, "--panel " + string.Join(' ', args.Skip(1)));
            if (!worker.WaitForExit(90000))
            {
                worker.Kill(entireProcessTree: true);
                throw new TimeoutException("WPF worker");
            }
            Console.Write(File.ReadAllText(Path.Combine(output, "panel.log")));
            return worker.ExitCode;
        }
        finally { CloseDesktop(desktop); }
    }

    private static string Seed(string root, string subfolder)
    {
        var path = Directory.CreateDirectory(Path.Combine(root, subfolder)).FullName;
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", path);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(path, "WebView2"));
        File.WriteAllText(Path.Combine(path, "session.json"),
            """{"Tabs":[{"Name":"Работа","Count":1}],"AutoUpdate":false,"GoogleSearchSuggestions":false,"SideButtons":false}""");
        return path;
    }

    private static void Smoke(Process process, nint desktop, string profile)
    {
        try
        {
            nint window = 0;
            var clock = Stopwatch.StartNew();
            while (window == 0 && !process.HasExited && clock.Elapsed < TimeSpan.FromSeconds(30))
            {
                EnumDesktopWindows(desktop, (hwnd, _) =>
                {
                    GetWindowThreadProcessId(hwnd, out int pid);
                    if (pid != process.Id || !IsWindowVisible(hwnd)) return true;
                    var title = new StringBuilder(128);
                    GetWindowText(hwnd, title, title.Capacity);
                    if (title.ToString() == "L1 Browser") window = hwnd;
                    return true;
                }, 0);
                if (window == 0) Thread.Sleep(50);
            }
            if (window == 0 || !process.WaitForInputIdle(10000)) throw new TimeoutException("EXE startup");
            GetWindowThreadProcessId(window, out int owner);
            if (owner != process.Id || !PostMessage(window, 0x10, 0, 0)) throw new InvalidOperationException("WM_CLOSE");
            if (!process.WaitForExit(20000) || process.ExitCode != 0) throw new InvalidOperationException("EXE shutdown");
            using var session = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(profile, "session.json")));
            var tab = session.RootElement.GetProperty("Tabs")[0];
            if (tab.GetProperty("Options").GetArrayLength() != 6 || tab.GetProperty("Name").GetString() != "Работа")
                throw new InvalidDataException("Profile was not saved");
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    private static Process Start(string exe, string root, string desktop, string args)
    {
        var info = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = desktop };
        if (!CreateProcess(exe, new StringBuilder($"\"{exe}\" {args}"), 0, 0, false, 0x08000000, 0, root, ref info, out var pi))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var child = Process.GetProcessById(pi.Pid);
            _ = child.Handle;
            return child;
        }
        finally { CloseHandle(pi.Thread); CloseHandle(pi.Process); }
    }

    // Isolate both processes on a new Windows desktop. Never switch desktops or fall back to the input desktop.
    private delegate bool EnumWindow(nint hwnd, nint data);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(nint desktop, EnumWindow callback, nint data);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder title, int count);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint message, nint wparam, nint lparam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktop(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(nint desktop);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);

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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, nint processSecurity,
        nint threadSecurity, bool inherit, uint flags, nint environment, string cwd,
        ref StartupInfo startup, out ProcessInfo process);
}
