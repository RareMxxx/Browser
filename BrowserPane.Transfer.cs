using System.Runtime.InteropServices;
using System.Windows;

namespace L1Browser;

public partial class BrowserPane
{
    internal bool HostMinimized { get; private set; }

    internal void SetHostMinimized(bool minimized)
    {
        if (_disposed || HostMinimized == minimized) return;
        HostMinimized = minimized;
        if (minimized) CancelTabDrag();
        if (_view != null) _view.Visibility = minimized ? Visibility.Collapsed : Visibility.Visible;
    }

    internal int InnerCount => _tabs.Count;
    internal TabWindowState WindowFor(int index) => new()
    {
        Home = TabWindow?.Home ?? _index,
        InsertAt = TabWindow?.InsertAt ?? index,
        Options = new PaneOptions
        {
            Profile = _tabs[index].Profile, Muted = Options.Muted, Zoom = Options.Zoom,
            HideDetachedAddresses = Detached ? Options.HideDetachedAddresses : null
        }
    };

    // The slot refers to the gap before removal. Reordering never leaves the
    // visual tree and doesn't disturb the page selected before the gesture.
    private void Reorder(int index, int slot)
    {
        if (slot > index) slot--;
        if (index == slot) return;
        var selected = ActiveTab;
        var tab = _tabs[index];
        _tabs.RemoveAt(index);
        Options.InnerTabs.RemoveAt(index);
        _tabs.Insert(slot, tab);
        Options.InnerTabs.Insert(slot, tab.State);
        Options.SelectedInner = _tabs.IndexOf(selected);
        UpdateStrip();
        Changed?.Invoke();
    }

    private bool Vacant => _tabs.Count == 1 && ActiveTab.Placeholder && ActiveTab.View == null &&
        Empty && !IsPinned && ActiveTab.Draft.Length == 0 && Search.Text.Length == 0;

    private void ResetToEmpty()
    {
        var blank = new InnerTab();
        Options.InnerTabs.Clear();
        _tabs.Clear();
        Options.InnerTabs.Add(blank);
        _tabs.Add(new LiveTab(blank, this) { Placeholder = true });
        Options.SelectedInner = 0;
    }

    // Move either one tab or an entire standalone window. Commit both models
    // before notifying either workspace. Do not select/load intermediate tabs.
    internal bool MoveInnerTo(int index, BrowserPane target, int slot, bool all = false)
    {
        if (_disposed || target._disposed || index < 0 || index >= _tabs.Count ||
            _session != target._session || _library != target._library || (all && !IsTabWindow)) return false;
        slot = Math.Clamp(slot, 0, target._tabs.Count);
        if (target == this)
        {
            Reorder(index, slot);
            return true;
        }

        LiveTab[] moving = all ? [.. _tabs] : [_tabs[index]];
        var previous = ActiveTab;
        bool selected = moving.Contains(previous);
        bool replace = target.Vacant;
        var pin = moving.FirstOrDefault(t => t.State.StartupTab) ??
            (_tabs.Any(t => t.State.StartupTab) ? null : moving.FirstOrDefault(MatchesPin));

        // A WPF WebView2 owns a child HWND. Keep it alive while changing the
        // parent. If adding a view fails, put the original visuals back.
        try
        {
            foreach (var tab in moving)
            {
                if (tab.View is not { } view) continue;
                view.Visibility = Visibility.Collapsed;
                Viewport.Children.Remove(view);
                target.Viewport.Children.Add(view);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or COMException)
        {
            foreach (var tab in moving)
            {
                if (tab.View is not { } view) continue;
                target.Viewport.Children.Remove(view);
                if (view.Parent == null) Viewport.Children.Add(view);
                view.Visibility = tab == previous ? Visibility.Visible : Visibility.Collapsed;
            }
            return false;
        }

        if (selected && previous.View == null) previous.Draft = Search.Text;
        if (replace)
        {
            target._tabs.Clear();
            target.Options.InnerTabs.Clear();
            slot = 0;
        }
        else target.HideCurrent();

        bool transferPin = pin != null && IsPinned && !target.IsPinned;
        if (transferPin && pin != null)
        {
            target.Options.Pin = Options.Pin;
            target.Options.PinProfile = pin.Profile == target.Options.Profile ? null : pin.Profile;
        }
        foreach (var tab in moving)
        {
            int from = all ? 0 : index;
            _tabs.RemoveAt(from);
            Options.InnerTabs.RemoveAt(from);
            tab.State.StartupTab = transferPin && tab == pin;
            tab.State.Profile = tab.Profile == target.Options.Profile ? null : tab.Profile;
            tab.Owner = target;
            tab.LinkMenu = null;
            tab.Link = "";
            tab.Label = null;
            tab.Placeholder = false;
            target._tabs.Insert(slot, tab);
            target.Options.InnerTabs.Insert(slot++, tab.State);
        }
        if (pin != null && !_tabs.Any(MatchesPin)) ClearPin();
        bool emptied = _tabs.Count == 0;
        if (emptied) ResetToEmpty();
        Options.SelectedInner = selected ? Math.Min(index, _tabs.Count - 1) : _tabs.IndexOf(previous);
        target.Options.SelectedInner = target._tabs.IndexOf(all ? previous : moving[0]);

        foreach (var tab in moving)
        {
            try { target.ApplyViewOptions(tab); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                // A failed renderer is handled by ProcessFailed on its new owner.
            }
        }
        if (selected) DisplayCurrent(false);
        else UpdateButtons();
        UpdateStrip();
        target.DisplayCurrent(true);
        target.UpdateStrip();
        target.Activated?.Invoke();
        if (emptied && IsTabWindow) Window.GetWindow(this)?.Close();
        else Changed?.Invoke();
        target.Changed?.Invoke();
        return true;
    }
}
