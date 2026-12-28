using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

namespace L1Browser;

public partial class Workspace
{
    private void RestoreTabWindows(object sender, RoutedEventArgs e)
    {
        Loaded -= RestoreTabWindows;
        if (_disposed || Window.GetWindow(this) is not MainWindow owner) return;
        foreach (var window in _state.TabWindows.ToArray())
            ShowTabWindow(owner, window, new Size(860, 590));
    }

    internal void TearOff(BrowserPane source, int index, Point screen)
    {
        if (_disposed || index < 0 || index >= source.InnerCount || Window.GetWindow(this) is not MainWindow owner)
            return;
        if (source.IsTabWindow && source.InnerCount == 1 && _floating.TryGetValue(source, out var single))
        {
            single.WindowState = WindowState.Normal;
            PositionWindow(single, screen);
            return;
        }

        var window = source.WindowFor(index);
        _state.TabWindows.Add(window);
        var target = ShowTabWindow(owner, window, source.RenderSize, screen);
        if (!source.MoveInnerTo(index, target, 0)) _floating[target].Close();
    }

    private BrowserPane ShowTabWindow(MainWindow owner, TabWindowState state, Size size, Point? screen = null)
    {
        var pane = CreatePane(state.Home, state);
        var frame = (DockPanel)((DataTemplate)Resources["FloatingFrame"]).LoadContent();
        var host = CreateHost(owner, pane, frame, size);
        var close = (Button)LogicalTreeHelper.FindLogicalNode(frame, "FloatClose");
        var reattach = (Button)LogicalTreeHelper.FindLogicalNode(frame, "FloatReattach");
        close.ToolTip = "Закрыть окно и его вкладки (Alt+F4)";
        reattach.ToolTip = "Вернуть все вкладки в сетку";

        // Independent taskbar window. Minimizing the grid must not minimize it.
        // On shutdown the session (also used by undo-close) keeps its state.
        host.Closed += (_, _) =>
        {
            _floating.Remove(pane);
            pane.Dispose();
            frame.Children.Remove(pane);
            if (_disposed) return;
            _state.TabWindows.Remove(state);
            RefreshScroll();
            _changed();
        };
        _floating.Add(pane, host);
        frame.Children.Add(pane);
        if (screen is Point cursor) host.SourceInitialized += (_, _) => PositionWindow(host, cursor);
        host.Show();
        RefreshScroll();
        return pane;
    }

    private void ReturnTabWindow(BrowserPane pane)
    {
        if (pane.TabWindow is not { } state || !_floating.ContainsKey(pane)) return;
        int home = state.Home < _state.Count ? state.Home : 0;
        var target = _panes[home];
        RevealPane(target);
        pane.MoveInnerTo(0, target, state.InsertAt, all: true);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal NativeRect Monitor, Work;
        internal uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(System.Drawing.Point point, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr handle, ref MonitorInfo info);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);

    internal static void PositionWindow(Window window, Point screen, double offsetX = 95, double offsetY = 20)
    {
        var cursor = new System.Drawing.Point((int)screen.X, (int)screen.Y);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromPoint(cursor, 2), ref info)) return;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var bounds = info.Work;
        int x = Math.Clamp(cursor.X - (int)(offsetX * dpi.DpiScaleX), bounds.Left,
            Math.Max(bounds.Left, bounds.Right - (int)(window.Width * dpi.DpiScaleX)));
        int y = Math.Clamp(cursor.Y - (int)(offsetY * dpi.DpiScaleY), bounds.Top,
            Math.Max(bounds.Top, bounds.Bottom - (int)(window.Height * dpi.DpiScaleY)));
        SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, x, y, 0, 0, 0x0015);
    }
}
