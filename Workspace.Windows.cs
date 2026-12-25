using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shell;

namespace L1Browser;

public partial class Workspace
{
    private readonly Dictionary<BrowserPane, Window> _floating = [];

    private void SendToPane(int index, string url)
    {
        if (_disposed || index < 0 || index >= _state.Count || Address.WebUri(url) == null) return;
        var target = _panes[index];
        if (IsExpanded && !target.Detached && target != Active) ToggleFocus();
        ActivateWindow(target);
        if (target.Empty) target.Open(url);
        else target.NewInner(url);
    }

    private bool ActivateWindow(BrowserPane pane)
    {
        if (!_floating.TryGetValue(pane, out var host)) return false;
        if (host.WindowState == WindowState.Minimized) host.WindowState = WindowState.Normal;
        host.Activate();
        return true;
    }

    private void ToggleDetach(BrowserPane pane)
    {
        if (_disposed) return;
        if (_floating.TryGetValue(pane, out var existing))
        {
            existing.Close();
            return;
        }
        if (Window.GetWindow(this) is not MainWindow owner) return;
        var slot = _slots[pane];
        var placeholder = (FrameworkElement)((DataTemplate)Resources["DetachedSlot"]).LoadContent();
        var frame = (DockPanel)((DataTemplate)Resources["FloatingFrame"]).LoadContent();
        var host = new Window
        {
            Owner = owner, Icon = owner.Icon, WindowStyle = WindowStyle.None,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = owner.Background, UseLayoutRounding = true,
            Title = $"{_state.Name} · Панель {_panes.IndexOf(pane) + 1}",
            Width = Math.Clamp(pane.ActualWidth, 540, 1300),
            Height = Math.Clamp(pane.ActualHeight + 40, 390, 950),
            MinWidth = 390, MinHeight = 245, Content = frame
        };
        WindowChrome.SetWindowChrome(host, new WindowChrome
        {
            CaptionHeight = 33, ResizeBorderThickness = new Thickness(5),
            GlassFrameThickness = new Thickness(0), UseAeroCaptionButtons = false
        });
        host.StateChanged += (_, _) =>
        {
            bool maximized = host.WindowState == WindowState.Maximized;
            frame.Margin = maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
            pane.SetExpanded(maximized);
        };
        host.PreviewKeyDown += (_, e) =>
        {
            if (owner.HandlePaneShortcut(pane, e)) return;
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            bool maximize = Hotkey.Match(_session, key, Keyboard.Modifiers) == "expand";
            bool restore = Keyboard.Modifiers == ModifierKeys.None && key == Key.Escape && host.WindowState == WindowState.Maximized;
            if ((!maximize && !restore) || e.OriginalSource is TextBox) return;
            e.Handled = true;
            if (!e.IsRepeat) Dispatcher.InvokeAsync(() => { if (host.IsVisible) ToggleMaximize(host); });
        };

        // Move the entire control, including every live WebView. Reattach it before
        // Windows tears down the detached HWND. Closing the workspace disposes it.
        host.Closing += (_, _) =>
        {
            _floating.Remove(pane);
            frame.Children.Remove(pane);
            pane.Detached = false;
            if (_disposed) return;
            slot.Children.Clear();
            slot.Children.Add(pane);
            pane.SetExpanded(false);
            pane.HideBar(_hidden);
            RefreshSleep();
            RefreshScroll();
        };
        host.Closed += (_, _) => _floating.Remove(pane);
        _floating.Add(pane, host);
        placeholder.DataContext = pane;
        slot.Children.Remove(pane);
        slot.Children.Add(placeholder);
        pane.Detached = true;
        pane.SetExpanded(false);
        pane.HideBar(false);
        frame.Children.Add(pane);
        IsExpanded = false;
        int next = _panes.FindIndex(0, _state.Count, p => !p.Detached);
        if (next >= 0) _active = next;
        ArrangePanes(updatePositions: false);
        host.Show();
        _changed();
    }

    private void ActivateDetached(object sender, RoutedEventArgs e) =>
        ActivateWindow((BrowserPane)((Button)sender).DataContext);

    private void ReturnDetached(object sender, RoutedEventArgs e) =>
        ToggleDetach((BrowserPane)((Button)sender).DataContext);

    private static void ToggleMaximize(Window host) => host.WindowState =
        host.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void FloatAddresses(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var host = Window.GetWindow(button);
        var pane = _floating.First(entry => entry.Value == host).Key;
        bool hide = pane.Bar.Visibility == Visibility.Visible;
        pane.HideBar(hide);
        button.Content = hide ? "\uED1A" : "\uE7B3";
    }

    private void FloatMinimize(object sender, RoutedEventArgs e) =>
        Window.GetWindow((Button)sender).WindowState = WindowState.Minimized;

    private void FloatMaximize(object sender, RoutedEventArgs e) => ToggleMaximize(Window.GetWindow((Button)sender));
    private void FloatReturn(object sender, RoutedEventArgs e) => Window.GetWindow((Button)sender).Close();
}
