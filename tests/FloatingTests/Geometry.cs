using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using L1Browser;

internal sealed partial class Suite
{
    // Use WPF focus traversal and routed keys only, on the worker's private desktop.
    private static bool Space(Button button, UIElement start)
    {
        if (!button.Focusable || !KeyboardNavigation.GetIsTabStop(button) || !start.Focus()) return false;
        var seen = new HashSet<UIElement>();
        while (!button.IsKeyboardFocused)
        {
            if (Keyboard.FocusedElement is not UIElement current || !seen.Add(current) ||
                !current.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next))) return false;
        }
        foreach (var route in new[] { Keyboard.KeyDownEvent, Keyboard.KeyUpEvent })
            button.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(button),
                Environment.TickCount, Key.Space) { RoutedEvent = route });
        return true;
    }

    private async Task Geometry()
    {
        int failures = 0;
        void Verify(bool ok, string detail)
        {
            if (!ok) { failures++; Console.WriteLine("FAIL " + detail); }
        }

        var ui = Panel;
        var draft = string.Join("\r\n", Enumerable.Repeat("Черновик для проверки переноса строки", 95));
        ui.Prompt.Text = draft;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool floated = Space(ui.FloatButton, ui.Config) && Window.GetWindow(ui) is AnalysisWindow;
        Verify(floated, "Tab + Space detach via FloatButton");
        if (!floated) Float();
        var host = Host;
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        bool initial = host.Topmost;
        bool pin = Space(host.Pin, ui.Config) && host.Topmost != initial &&
                   Space(host.Pin, ui.Config) && host.Topmost == initial;
        Verify(pin, $"Tab + Space toggle Topmost twice (Pin.Focusable={host.Pin.Focusable})");
        Click(host.Pin);
        bool clicked = host.Topmost != initial;
        Click(host.Pin);
        Verify(clicked && host.Topmost == initial, "toggle Topmost twice by click");
        bool docked = Space(host.Dock, ui.Config) && Window.GetWindow(ui) == main;
        Verify(docked, "Tab + Space dock via title bar");
        if (!docked) Click(host.Dock);
        Console.WriteLine($"Keyboard detach={floated} dock={docked} topmost={pin} click={clicked} title Dock.Focusable={host.Dock.Focusable}");
        Check(Panel == ui && ui.Prompt.Text == draft, "same editor and draft after round trip");

        foreach (bool floating in new[] { false, true })
        {
            if (floating) Float();
            Window window = floating ? host : main;
            FrameworkElement frame = floating ? host.Frame : ui;
            foreach (double scale in new[] { 1.0, 1.25, 1.5 })
            foreach (bool wide in new[] { false, true })
            {
                string name = $"{(floating ? "window" : "sidebar")}-{scale * 100}-{(wide ? "wide" : "narrow")}";
                window.Width = wide ? (floating ? 760 : 1400) : window.MinWidth;
                window.Height = wide ? (floating ? 750 : 900) : window.MinHeight;
                // Emulate DPI on this visual tree only. Check propagation to the actual editor.
                VisualTreeHelper.SetRootDpi(window, new DpiScale(scale, scale));
                window.InvalidateMeasure();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!floating) main.SidebarColumn.Width = new GridLength(wide ? 600 : 310);
                window.UpdateLayout();
                Verify(floating ? host.PinLabel.IsVisible == wide : Math.Abs(main.SidebarColumn.ActualWidth - (wide ? 600 : 310)) <= 1,
                    name + " layout width");
                foreach (bool many in new[] { false, true })
                {
                    ui.Prompt.Text = many ? draft : "Привет!";
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();
                    string label = $"{name}-{(many ? "long" : "short")}";
                    var viewport = (ScrollViewer)ui.Prompt.Template.FindName("PART_ContentHost", ui.Prompt);
                    var dpi = VisualTreeHelper.GetDpi(ui.Prompt);
                    Verify(dpi.DpiScaleX == scale && dpi.DpiScaleY == scale, label + " DPI");
                    Verify(ui.Prompt.ActualWidth >= 245 && ui.Body.ActualHeight > 30, label + " editor or conversation size");
                    Verify(many ? viewport.ScrollableHeight > 0 : viewport.ScrollableHeight <= .5, label + " editor scrolling");
                    List<Button> buttons = [ui.NewChat, ui.Clear, ui.Config, ui.Send, ui.Connection];
                    if (floating) buttons.AddRange([host.Dock, host.Pin, host.Minimize, host.Zoom, host.Dismiss]);
                    else buttons.AddRange([ui.FloatButton, ui.HidePanelButton]);
                    Verify(ui.FloatButton.IsVisible != floating && ui.HidePanelButton.IsVisible != floating, label + " one set of window controls");
                    var rects = new List<Rect>();
                    foreach (var b in buttons)
                    {
                        var r = b.TransformToAncestor(frame).TransformBounds(new Rect(b.RenderSize));
                        Verify(b.IsVisible && r.Width >= Math.Max(30, b.MinWidth) - 1 && r.Height >= 29 &&
                            r.X >= -1 && r.Y >= -1 && r.Right <= frame.ActualWidth + 1 && r.Bottom <= frame.ActualHeight + 1 &&
                            !rects.Any(other => Rect.Intersect(r, other) is { Width: > 1, Height: > 1 }),
                            $"{label} {b.Name} {r}");
                        rects.Add(r);
                    }
                    Console.WriteLine($"{label} panel={ui.RenderSize} editor={ui.Prompt.RenderSize} body={ui.Body.ActualHeight:F1} " +
                        $"scroll={viewport.ScrollableHeight:F1} float={ui.FloatButton.RenderSize} send={ui.Send.RenderSize}" +
                        (floating ? $" dock={host.Dock.RenderSize} pin={host.Pin.RenderSize}" : ""));
                    Snapshot(frame, label, scale);
                }
            }
        }
        Check(failures == 0, $"WPF geometry and keyboard ({failures} failures)");
    }
}
