using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using L1Browser;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal sealed partial class Suite
{
    private readonly List<WeakReference> closedViews = [], closedCores = [], closedPanes = [], hosts = [], workspaces = [];

    private int Subscribers()
    {
        var library = Get(main, "_library");
        var field = library.GetType().GetField("BookmarksChanged", Members) ?? throw new MissingFieldException("BookmarksChanged");
        return (field.GetValue(library) as Delegate)?.GetInvocationList().Length ?? 0;
    }

    private static int RunningTimers(object instance) =>
        instance.GetType().GetFields(Members).Count(f => f.FieldType == typeof(DispatcherTimer)
            && f.GetValue(instance) is DispatcherTimer { IsEnabled: true });

    [DllImport("user32.dll")]
    private static extern uint GetGuiResources(nint process, uint flags);

    private static void Resources(string step)
    {
        using var process = Process.GetCurrentProcess();
        Console.WriteLine($"INFO {step} handles={process.HandleCount} GDI={GetGuiResources(process.Handle, 0)} " +
            $"USER={GetGuiResources(process.Handle, 1)} privateMiB={process.PrivateMemorySize64 >> 20} managedMiB={GC.GetTotalMemory(false) >> 20}");
    }

    private async Task Lifecycle(BrowserPane pane)
    {
        var core = Core(pane);
        await Js(pane, "history.pushState(null,'','?qa=1');draft.value='kept';scrollTo(0,513);document.cookie='qa=local;path=/'");
        Call(pane, "SelectInner", 0);
        await Ready(pane, "first");
        Call(pane, "SelectInner", 1);
        await Idle();
        Check(Core(pane) == core && core.CanGoBack && core.Source == Url("second?qa=1"), "inner history and SPA URL");
        Check(await Js(Panes[1], "!document.cookie.includes('qa=local')") == "true", "cookie isolation across profiles");

        var right = Panes[1];
        Call(Current, "SendToPane", 1, Url("sent"));
        await Ready(right, "sent");
        Check(Core(right).Profile.ProfileName == "L1-2" && Core(right).IsMuted, "link opened in destination pane");
        Call(right, "CloseInner");
        await Ready(right, "right");
        Call(Current, "ChangeCount", 6);
        await Ready(Panes[2], "hidden");
        var hidden = Core(Panes[2]);
        foreach (int count in new[] { 4, 3, 1, 6, 2 })
        {
            Call(Current, "ChangeCount", count);
            await Idle();
            Check(Panes.Count(p => p.IsVisible) == count && Core(Panes[2]) == hidden, $"layout {count}, same third WebView");
        }
        Tabs.SelectedIndex = 0;
        await Ready(Panes[0], "archive");
        Tabs.SelectedIndex = 1;
        await Idle();

        for (int i = 0; i < 6; i++)
        {
            var host = await Detach(pane);
            hosts.Add(new(host));
            Check(Core(pane) == core && core.CanGoBack && await Js(pane,
                "draft.value==='kept' && Math.abs(scrollY-513)<2 && document.cookie.includes('qa=local')") == "true",
                $"detach {i + 1} same document, history, form, scroll and cookie");
            if (i == 0)
            {
                using var output = File.Create(Path.Combine(root, "floating-page.png"));
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, output).WaitAsync(TimeSpan.FromSeconds(8));
                Check(output.Length > 0, "WebView2 page capture");
            }
            host.Close();
            await Idle();
            Check(Window.GetWindow(pane) == main && Core(pane) == core && main.OwnedWindows.Count == 0,
                $"reattach {i + 1} same core, no orphan window");
        }
        core.GoBack();
        await Ready(pane, "second");
        Check(core.CanGoForward && await Js(pane, "draft.value==='kept'") == "true", "history after reparenting");
        Check(core.DocumentTitle == (string)Get(Get(Get(pane, "ActiveTab"), "State"), "Title"), "Title after pushState/back");
        Call(pane, "NewInner", Url("second"));
        await Ready(pane, "second");
        Check(Core(pane) != core && await Js(pane, "draft.value===''") == "true", "duplicate URL has independent DOM");
        Call(pane, "CloseInner");
        await Idle();
        Check(Core(pane) == core && await Js(pane, "draft.value==='kept'") == "true", "closing duplicate preserves original");

        int subscribers = Subscribers();
        Resources("before cycles");
        int cycles = mode == "--stress" ? 10 : 2;
        for (int cycle = 1; cycle <= cycles; cycle++)
        {
            await Cycle(pane, cycle);
            await Collect();
            Check(Subscribers() == subscribers, $"cycle {cycle} balanced bookmark subscriptions");
            Check(Application.Current.Windows.Count == 1, $"cycle {cycle} only main window");
            Check(((IDictionary)Get(main, "_loaded")).Count == 2, $"cycle {cycle} workspace cache");
            Resources("after cycle " + cycle);
        }
        await Collect();
        Report("WebView2", closedViews);
        Report("CoreWebView2", closedCores);
        Report("BrowserPane", closedPanes);
        Report("Workspace", workspaces);
        Report("floating HWND host", hosts);
    }

    private void Track(BrowserPane pane)
    {
        closedViews.Add(new(View(pane)));
        closedCores.Add(new(Core(pane)));
    }

    private async Task Cycle(BrowserPane pane, int cycle)
    {
        var viewport = (Panel)Get(pane, "Viewport");
        int initial = viewport.Children.Count;
        Call(pane, "NewInner", Url("cancel-before-ready"));
        Call(pane, "CloseInner");
        await Idle();
        Check(viewport.Children.Count == initial, $"cycle {cycle} close during WebView initialization");
        for (int i = 0; i < 8; i++)
        {
            string path = $"batch-{cycle}-{i}";
            Call(pane, "NewInner", Url(path));
            await Ready(pane, path);
            Track(pane);
        }
        Check(viewport.Children.OfType<WebView2>().Count(v => v.IsVisible) == 1 && viewport.Children.Count == initial + 8,
            $"cycle {cycle} one visible WebView, eight extra controllers");
        for (int i = 0; i < 8; i++) Call(pane, "CloseInner");
        await Idle();
        Check(viewport.Children.Count == initial, $"cycle {cycle} controllers removed from visual tree");
        for (int i = 0; i < 3; i++)
        {
            string path = $"temporary-{cycle}-{i}";
            Call(main, "AddTab", Url(path), null, 0);
            var workspace = Current;
            var panes = Panes;
            await Ready(panes[0], path);
            Track(panes[0]);
            workspaces.Add(new(workspace));
            foreach (var item in panes) closedPanes.Add(new(item));
            if (i == 0) hosts.Add(new(await Detach(panes[0])));
            Call(main, "CloseTab", Tabs.SelectedItem);
            await Idle();
            Check(RunningTimers(workspace) == 0 && panes.All(p => RunningTimers(p) == 0),
                $"cycle {cycle}.{i + 1} workspace and pane timers stopped");
        }
    }

    private static async Task Collect()
    {
        // Yield between collections so deferred WPF/COM cleanup can run on the STA.
        for (int i = 0; i < 3; i++)
        {
            await Idle();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    private void Report(string type, List<WeakReference> references)
    {
        // JIT locals can hold the last instance. Retention of the whole cohort is a regression.
        int alive = references.Count(item => item.IsAlive);
        Check(alive < references.Count, $"{type} weak references still alive={alive}/{references.Count}");
    }
}
