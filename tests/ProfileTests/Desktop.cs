using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal static partial class Program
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


    private delegate bool Visit(nint hwnd, nint state);
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(nint desktop, Visit callback, nint state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint hwnd, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern bool PostMessageW(nint hwnd, uint message, nint wparam, nint lparam);

    private static readonly string DesktopName = "L1Profile-" + Guid.NewGuid().ToString("N");
    private static nint desktop;

    // Launch only the fixture copy on a new, non-interactive desktop. Never switch desktops or send keys.
    private sealed class Browser : IDisposable
    {
        private readonly Process process;
        private readonly nint window;
        private readonly int expectedExit;
        internal Browser(string package, string profile, int expectedExit = 0)
        {
            this.expectedExit = expectedExit;
            var exe = Path.Combine(package, "L1Browser.exe");
            Check(Path.GetDirectoryName(package) == root &&
                (string.IsNullOrWhiteSpace(profile) ? File.Exists(Path.Combine(package, "portable.flag"))
                    : Path.GetFullPath(profile).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)),
                "Unsafe fixture");
            Environment.SetEnvironmentVariable("L1BROWSER_DATA", profile);
            var startup = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = DesktopName };
            if (!CreateProcess(exe, new StringBuilder($"\"{exe}\""), 0, 0, false, 0x08000000, 0, package,
                    ref startup, out var pi)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            CloseHandle(pi.Thread);
            try { process = Process.GetProcessById(pi.Pid); _ = process.Handle; }
            finally { CloseHandle(pi.Process); }
            try
            {
                nint found = 0;
                bool dialog = false;
                Check(SpinWait.SpinUntil(() =>
                {
                    if (process.HasExited) throw new Exception($"Early exit {process.ExitCode}");
                    EnumDesktopWindows(desktop, (hwnd, _) =>
                    {
                        GetWindowThreadProcessId(hwnd, out int pid);
                        if (pid != process.Id || !IsWindowVisible(hwnd)) return true;
                        var name = new StringBuilder(256);
                        GetClassName(hwnd, name, name.Capacity);
                        dialog = name.ToString() == "#32770";
                        if (!dialog && !name.ToString().StartsWith("HwndWrapper[")) return true;
                        found = hwnd;
                        return false;
                    }, 0);
                    return found != 0;
                }, 30000), "No browser window");
                window = found;
                Check(dialog == (expectedExit != 0), $"Unexpected window for {profile} (expected {expectedExit})");
                Check(process.WaitForInputIdle(15000), "Browser is not ready");
            }
            catch { Stop(); throw; }
        }

        private void Stop()
        {
            if (!process.HasExited)
            {
                process.Kill();
                process.WaitForExit(5000);
            }
            process.Dispose();
        }

        public void Dispose()
        {
            try
            {
                GetWindowThreadProcessId(window, out int owner);
                Check(!process.HasExited && owner == process.Id && PostMessageW(window, 0x10, 0, 0), "Close fixture");
                Check(process.WaitForExit(15000) && process.ExitCode == expectedExit, $"Expected exit {expectedExit}");
            }
            finally { Stop(); }
        }
    }
}
