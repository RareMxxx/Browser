using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using L1Browser;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

internal sealed partial class Suite(MainWindow main, string root, int port, string mode)
{
    internal int Failures { get; private set; }
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    private static object Get(object obj, string name) =>
        obj.GetType().GetField(name, Members)?.GetValue(obj) ?? obj.GetType().GetProperty(name, Members)?.GetValue(obj)
        ?? throw new MissingMemberException(obj.GetType().Name, name);
    private static void Call(object obj, string name, params object?[] args)
    {
        var method = obj.GetType().GetMethods(Members).Single(m => m.Name == name &&
            m.GetParameters().Length >= args.Length && m.GetParameters().Skip(args.Length).All(p => p.IsOptional));
        method.Invoke(obj, [.. args, .. method.GetParameters().Skip(args.Length).Select(p => p.DefaultValue)]);
    }

    private Workspace Current => (Workspace)Get(main, "Current");
    private BrowserPane[] Panes => ((IEnumerable)Get(Current, "Panes")).Cast<BrowserPane>().ToArray();
    private ListBox Tabs => (ListBox)Get(main, "Tabs");
    private string Url(string path) => $"http://127.0.0.1:{port}/{path}";
    private static WebView2? View(BrowserPane pane) =>
        ((Panel)Get(pane, "Viewport")).Children.OfType<WebView2>().SingleOrDefault(v => v.Visibility == Visibility.Visible);
    private static CoreWebView2 Core(BrowserPane pane) => View(pane)!.CoreWebView2;
    private static Task<string> Js(BrowserPane pane, string script) =>
        Core(pane).ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(5));

    private void Check(bool success, string scenario)
    {
        if (!success) Failures++;
        Console.WriteLine($"{(success ? "OK" : "FAIL")} {scenario}");
    }

    private static async Task Idle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static async Task Until(Func<bool> ready, string description)
    {
        var clock = Stopwatch.StartNew();
        while (!ready())
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(45)) throw new TimeoutException(description);
            await Task.Delay(40);
        }
        await Idle();
    }

    private async Task Ready(BrowserPane pane, string path)
    {
        try
        {
            await Until(() => View(pane)?.CoreWebView2 is { } core && core.Source == Url(path)
                && core.DocumentTitle == "/" + path && !(bool)Get(pane, "_loading"), "Document " + path);
        }
        catch
        {
            var error = (TextBlock)Get(pane, "Error");
            Console.Error.WriteLine($"{error.Text} {error.ToolTip} {View(pane)?.Source}");
            throw;
        }
    }

    internal async Task Test(string step)
    {
        Console.WriteLine($"L1 {typeof(MainWindow).Assembly.GetName().Version} DPI={VisualTreeHelper.GetDpi(main).PixelsPerInchX}");
        bool restore = step == "restore";
        bool addresses = mode is "--all" or "--addresses";
        Check(Tabs.SelectedIndex == 1 && Tabs.Items.Count == 2, "workspace selection");
        var pane = Panes[0];
        await Ready(pane, restore ? "saved" : "second");
        await Ready(Panes[1], "right");
        Console.WriteLine($"WebView2 {Core(pane).Environment.BrowserVersionString}");
        Check(Core(Panes[1]).IsMuted && Core(Panes[1]).Profile.ProfileName == "L1-2", "isolated pane profile and mute");
        Check(Path.GetFullPath(Core(pane).Environment.UserDataFolder).StartsWith(root + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase), "isolated WebView2 data folder");
        if (restore)
        {
            CheckTree();
            await Until(() => !(bool)Get(Get(pane, "ActiveTab"), "RestorePosition"), "scroll restoration");
            Check(await Js(pane, "Math.abs(scrollY-731)<2") == "true", "scroll after process restart");
            if (addresses) await RestoredBars(pane);
            if (mode == "--all") await NotebookAfterRestart();
            Call(pane, "SelectInner", 0);
            await Ready(pane, "first");
            Check(await Js(pane, "document.title") == "\"/first\"", "lazy inner tab after restart");
            return;
        }

        if (addresses) await Addresses(pane);
        if (mode != "--addresses") await Lifecycle(pane);
        Call(pane, "NewInner", Url("saved"));
        await Ready(pane, "saved");
        await Js(pane, "scrollTo(0,731)");
        await Until(() => Math.Abs((double)Get(Get(Get(pane, "ActiveTab"), "State"), "ScrollY") - 731) < 2,
            "scroll sampled by browser");
        if (addresses) await HideForRestart(pane);
        if (mode == "--all") await NotebookBeforeExit();
        CheckTree();
    }

    private void CheckTree()
    {
        var session = JsonSerializer.SerializeToElement(Get(main, "_session"));
        var tabs = session.GetProperty("Tabs");
        var qa = tabs[1];
        var options = qa.GetProperty("Options");
        Check(tabs.GetArrayLength() == 2 && session.GetProperty("SelectedTab").GetInt32() == 1
            && tabs[0].GetProperty("Urls")[0].GetString() == Url("archive")
            && qa.GetProperty("Name").GetString() == "QA" && qa.GetProperty("Count").GetInt32() == 2,
            "workspace order and layout");
        Check(options.GetArrayLength() == 6 && options[0].GetProperty("SelectedInner").GetInt32() == 2
            && options[0].GetProperty("InnerTabs").EnumerateArray().Select(t => t.GetProperty("Url").GetString())
                .SequenceEqual(new[] { Url("first"), Url("second"), Url("saved") })
            && qa.GetProperty("Urls")[0].GetString() == Url("saved")
            && options[2].GetProperty("InnerTabs")[0].GetProperty("Url").GetString() == Url("hidden"),
            "inner tab order, selection, hidden slot and current URL");
    }
}
