using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

[assembly: InternalsVisibleTo("FloatingTests")]

namespace L1Browser;

internal partial class AnalysisWindow : Window
{
    private readonly BrowserSession _session;
    private WindowState _restoreState = WindowState.Normal;
    private bool _shutdown;
    internal event Action? DockRequested;
    internal event Action? DismissRequested;
    internal event Action? PreferencesChanged;

    internal AnalysisWindow(BrowserSession session)
    {
        _session = session;
        InitializeComponent();
        UpdatePin();
        SizeChanged += (_, _) =>
        {
            PinLabel.Visibility = ActualWidth >= 430 ? Visibility.Visible : Visibility.Collapsed;
            RememberBounds();
        };
        LocationChanged += (_, _) => RememberBounds();
        IsVisibleChanged += (_, _) =>
        {
            // The region picker and modal dialogs must remain above a pinned chat.
            // These are WPF events on this dispatcher only.
            if (IsVisible)
            {
                ComponentDispatcher.EnterThreadModal += SuspendPin;
                ComponentDispatcher.LeaveThreadModal += RestorePin;
                UpdatePin();
            }
            else UnsubscribeModalEvents();
        };
    }

    private void UnsubscribeModalEvents()
    {
        ComponentDispatcher.EnterThreadModal -= SuspendPin;
        ComponentDispatcher.LeaveThreadModal -= RestorePin;
    }

    private void SuspendPin(object? sender, EventArgs e) => Topmost = false;
    private void RestorePin(object? sender, EventArgs e) => UpdatePin();

    private void TogglePin(object sender, RoutedEventArgs e)
    {
        _session.AnalysisTopmost = !_session.AnalysisTopmost;
        UpdatePin();
        PreferencesChanged?.Invoke();
    }

    private void UpdatePin()
    {
        Topmost = _session.AnalysisTopmost && !ComponentDispatcher.IsThreadModal;
        Pin.ToolTip = _session.AnalysisTopmost ? "Поверх всех окон · выключить" : "Поверх всех окон · включить";
    }

    // Only explicit user actions call this. No activation on timer ticks or stream updates.
    internal void Present(Window browser)
    {
        if (WindowState == WindowState.Minimized) WindowState = _restoreState;
        if (!IsVisible)
        {
            if (WindowState == WindowState.Normal)
            {
                var area = WorkArea(IsLoaded ? this : browser);
                // On short displays (e.g. high scaling) leave the caption reachable.
                MinHeight = Math.Min(428, area.Height);
                var rect = FitBounds(area, new Size(MinWidth, MinHeight), _session);
                Width = rect.Width;
                Height = rect.Height;
                Left = rect.Left;
                Top = rect.Top;
            }
            Show();
            RememberBounds();
        }
        Activate();
    }

    internal static Rect FitBounds(Rect area, Size minimum, BrowserSession session)
    {
        double width = Math.Clamp(session.AnalysisWidth, Math.Min(minimum.Width, area.Width), area.Width);
        double height = Math.Clamp(session.AnalysisHeight, Math.Min(minimum.Height, area.Height), area.Height);
        double left = session.AnalysisLeft ?? area.Right - width - 18;
        double top = session.AnalysisTop ?? area.Top + (area.Height - height) / 2;
        return new Rect(Math.Clamp(left, area.Left, Math.Max(area.Left, area.Right - width)),
            Math.Clamp(top, area.Top, Math.Max(area.Top, area.Bottom - height)), width, height);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal int Left, Top, Right, Bottom;
        internal int WorkLeft, WorkTop, WorkRight, WorkBottom;
        internal uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    private static Rect WorkArea(Window anchor)
    {
        var monitor = MonitorFromWindow(new WindowInteropHelper(anchor).Handle, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return SystemParameters.WorkArea;
        var dpi = VisualTreeHelper.GetDpi(anchor);
        return new Rect(info.WorkLeft / dpi.DpiScaleX, info.WorkTop / dpi.DpiScaleY,
            (info.WorkRight - info.WorkLeft) / dpi.DpiScaleX, (info.WorkBottom - info.WorkTop) / dpi.DpiScaleY);
    }

    private void RememberBounds()
    {
        if (_shutdown || !IsVisible || WindowState != WindowState.Normal ||
            !double.IsFinite(Left) || !double.IsFinite(Top) || ActualWidth < MinWidth || ActualHeight < MinHeight) return;
        _session.AnalysisLeft = Left;
        _session.AnalysisTop = Top;
        _session.AnalysisWidth = ActualWidth;
        _session.AnalysisHeight = ActualHeight;
        PreferencesChanged?.Invoke();
    }

    private void ReturnToPanel(object sender, RoutedEventArgs e) => DockRequested?.Invoke();
    private void HideWindow(object sender, RoutedEventArgs e) => DismissRequested?.Invoke();
    private void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void ToggleMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState == WindowState.Minimized) return;
        _restoreState = WindowState;
        bool max = WindowState == WindowState.Maximized;
        Frame.Margin = max ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        Zoom.Content = max ? "\uE923" : "\uE922";
        Zoom.ToolTip = max ? "Восстановить" : "Развернуть";
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_shutdown || e.Cancel) return;
        e.Cancel = true;
        DismissRequested?.Invoke();
    }

    internal void Shutdown()
    {
        RememberBounds();
        _shutdown = true;
        UnsubscribeModalEvents();
        Close();
    }
}
