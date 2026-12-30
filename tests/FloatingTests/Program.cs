using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using L1Browser;

internal static class Program
{
    // Match WindowTests: create the WPF and WebView2 windows on a private,
    // non-input desktop before initializing the worker's STA.
    [DllImport("user32.dll", EntryPoint = "CreateDesktopW", CharSet = CharSet.Unicode, SetLastError = true)]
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

    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, StringBuilder command, nint processSecurity,
        nint threadSecurity, bool inherit, uint flags, nint environment, string? cwd,
        ref StartupInfo startup, out ProcessInfo process);

    private static string Root(string id) => Path.Combine(Path.GetTempPath(), "L1Floating-" + Guid.ParseExact(id, "N").ToString("N"));

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--worker", var id, var step] && Environment.GetEnvironmentVariable("L1_FLOAT_TEST") == id &&
            step is "save" or "restore" or "docked" or "geometry")
        {
            using var log = new StreamWriter(Path.Combine(Root(id), step + ".log")) { AutoFlush = true };
            Console.SetOut(log);
            Console.SetError(log);
            try { return Worker(Root(id), step); }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args is ["--geometry"]) return Run(["geometry"]);
        if (args.Length != 0) return 2;
        return Run(["save", "restore", "docked"]);
    }

    private static int Run(string[] steps)
    {
        string id = Guid.NewGuid().ToString("N");
        string root = Root(id), name = "L1Floating-" + id;
        string profile = Directory.CreateDirectory(Path.Combine(root, "profile")).FullName;
        Environment.SetEnvironmentVariable("L1_FLOAT_TEST", id);
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", profile);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", Path.Combine(profile, "WebView2"));
        Console.WriteLine($"Artifacts: {root}");
        nint desk = CreateDesktop(name, 0, 0, 0, 0x1ff, 0);
        if (desk == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            string exe = Path.Combine(AppContext.BaseDirectory, "FloatingTests.exe");
            foreach (var step in steps)
            {
                var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = name };
                var args = new StringBuilder($"\"{exe}\" --worker {id} {step}");
                if (!CreateProcess(exe, args, 0, 0, false, 0x08000000, 0, root, ref startup, out var pi))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                CloseHandle(pi.Thread);
                using var worker = Process.GetProcessById(pi.Pid);
                _ = worker.Handle;
                CloseHandle(pi.Process);
                if (!worker.WaitForExit(120000))
                {
                    worker.Kill(entireProcessTree: true);
                    throw new TimeoutException(step);
                }
                var log = Path.Combine(root, step + ".log");
                if (File.Exists(log)) Console.Write(File.ReadAllText(log));
                if (worker.ExitCode != 0) return 1;
                File.Copy(Path.Combine(profile, "session.json"), Path.Combine(root, step + ".json"));
            }
            Console.WriteLine("PASS");
            return 0;
        }
        finally { CloseDesktop(desk); }
    }

    private static int Worker(string root, string step)
    {
        if (App.DataFolder != Path.Combine(root, "profile")) throw new InvalidOperationException("Wrong profile");
        int status = 1;
        var app = new App();
        app.InitializeComponent();
        app.Dispatcher.InvokeAsync(async () =>
        {
            var main = (MainWindow)app.MainWindow;
            try
            {
                await new Suite(main, root).Run(step).WaitAsync(TimeSpan.FromSeconds(110));
                main.Close();
                if (app.Windows.OfType<AnalysisWindow>().Any()) throw new InvalidOperationException("Orphan window");
                Console.WriteLine($"OK {step} clean shutdown");
                status = 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        }, DispatcherPriority.ApplicationIdle);
        app.Run();
        return status;
    }
}
