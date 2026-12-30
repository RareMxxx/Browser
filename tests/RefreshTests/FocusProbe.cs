using System.Diagnostics;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using static L1Browser.RefreshTests;

namespace L1Browser;

public partial class BrowserPane
{
    private static void VerifyRuntime(CoreWebView2 core)
    {
        string version = core.Environment.BrowserVersionString;
        Console.WriteLine($"WebView2 {version}, browser PID {core.BrowserProcessId}");
        Check(Version.TryParse(version, out _), "Stable WebView2 version");
    }

    // Only the isolated WebView receives input. No OS keyboard events or clipboard.
    private static async Task TypeX(CoreWebView2 core)
    {
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
            """{"type":"keyDown","key":"x","code":"KeyX","text":"x","windowsVirtualKeyCode":88}""");
        await core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
            """{"type":"keyUp","key":"x","code":"KeyX","windowsVirtualKeyCode":88}""");
    }

    private async Task CheckNeighbor(Loopback server, LiveTab background, string path, bool fullInterval)
    {
        var selected = ActiveTab;
        var core = selected.Core!;
        var view = selected.View!;
        // The off-screen host can be deactivated by unrelated desktop activity.
        // Arm the editor just before the real deadline. Never refocus it during a probe.
        long due = background.RefreshDue;
        if (fullInterval)
        {
            long wait = due - Environment.TickCount64 - 1250;
            if (wait > 0) await Task.Delay(TimeSpan.FromMilliseconds(wait));
        }
        view.Focus();
        await Task.Delay(150);
        string baseline = await core.ExecuteScriptAsync("""
            (() => {
                const f = document.getElementById('draft');
                f.focus();
                f.value = 'draft-local!';
                f.setSelectionRange(2,7,'backward');
                window.lost = 0;
                window.since = performance.now();
                window.times = [];
                window.addEventListener('blur', () => times.push(Math.round(performance.now()-since)));
                f.addEventListener('blur', () => lost++);
                window.addEventListener('blur', () => lost++);
                window.snapshot = () => [document.hasFocus(),document.activeElement===f,
                    f.value,f.selectionStart,f.selectionEnd,
                    f.selectionStart === f.selectionEnd ? 'caret' : f.selectionDirection,lost,
                    keys.down,keys.up,keys.inputs];
                return snapshot();
            })()
            """);
        Console.WriteLine($"Focus initial {baseline}, workspace={Workspace.Active == this}");
        Check(baseline == """[true,true,"draft-local!",2,7,"backward",0,0,0,0]""", "Live focused draft before refresh");

        if (fullInterval) Check(background.RefreshDue == due && Environment.TickCount64 < due,
            "Editor armed before unmodified deadline");
        var clock = Stopwatch.StartNew();
        var gaps = new List<(double Ms, long At)>();
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => { gaps.Add((clock.Elapsed.TotalMilliseconds, Environment.TickCount64)); clock.Restart(); };
        timer.Start();
        try { await ExpectGet(server, background, path, fullInterval); }
        finally { timer.Stop(); }
        gaps.Sort();
        long visit = server.LastVisit("GET " + path);
        var peak = gaps.Where(g => g.At >= visit - 250 && g.At - g.Ms <= visit + 250).Max(g => g.Ms);
        Console.WriteLine($"UI heartbeat 20ms n={gaps.Count}, p95={gaps[(int)(gaps.Count * .95)].Ms:F1}ms max={gaps[^1].Ms:F1}ms at GET{gaps[^1].At-visit:+0;-0}ms max near GET={peak:F1}ms");
        if (fullInterval)
        {
            long delta = server.LastVisit("GET " + path) - due;
            Console.WriteLine($"Primary 15000ms, GET delay from deadline {delta}ms");
            Check(delta is >= 0 and < 2500, "Primary GET within deadline tolerance");
        }
        string after = await core.ExecuteScriptAsync("snapshot()");
        string targetFocus = await background.Core!.ExecuteScriptAsync("document.hasFocus()");
        Console.WriteLine($"After GET {after}, workspace={Workspace.Active == this}, blur times={await core.ExecuteScriptAsync("times")}, target focus={targetFocus}");
        Check(Workspace.Active == this && ActiveTab == selected && selected.Core == core &&
            after == baseline && targetFocus == "false", "Focus, unfinished draft and backward selection survive refresh");
        long start = Stopwatch.GetTimestamp();
        await TypeX(core);
        Console.WriteLine($"Key pair round trip {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1}ms");
        await Task.Delay(250);
        string result = await core.ExecuteScriptAsync("snapshot()");
        Console.WriteLine("After input " + result);
        Check(result == """[true,true,"drxocal!",3,3,"caret",0,1,1,1]""", "One key pair and one edit at the selected range");
        await ExpectGet(server, background, path);
        Check(await core.ExecuteScriptAsync("snapshot()") == result, "Caret and input counts stable over another refresh");
        Check(await background.Core!.ExecuteScriptAsync("+sessionStorage.keyEvents || 0") == "0",
            "No keyboard input in refreshed view");
    }

    private async Task CheckPendingInput(Loopback server, LiveTab background)
    {
        var editor = ActiveTab;
        var core = editor.Core!;
        int next = server.Count("GET /next");
        SetRefresh(background, 30, RefreshMode.Primary, server.Origin + "/pending");
        background.RefreshDue = Environment.TickCount64 + 80;
        try
        {
            await Until(() => server.Count("GET /pending") == 1, "Held GET", 4000);
            long start = Stopwatch.GetTimestamp();
            await TypeX(core).WaitAsync(TimeSpan.FromSeconds(4));
            string edit = await core.ExecuteScriptAsync("snapshot()");
            Console.WriteLine($"Input during held GET {edit}, acknowledged in {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F1}ms");
            Check(background.Loading && server.Count("GET /next") == next &&
                edit == """[true,true,"drxxocal!",4,4,"caret",0,2,2,2]""",
                "Second key received once before the background redirect completes");
        }
        finally { server.ContinueRedirect.TrySetResult(); }
        await Until(() => server.Count("GET /next") == next + 1, "Redirect to /next");
        await LoadedAt(background, server.Origin + "/next");
        await Task.Delay(350);
        Check(await core.ExecuteScriptAsync("snapshot()") == """[true,true,"drxxocal!",4,4,"caret",0,2,2,2]""",
            "Redirect preserved focus and caret without delayed edits");
        SelectInner(_tabs.IndexOf(background));
        await Task.Delay(500);
        Check(await background.Core!.ExecuteScriptAsync("+sessionStorage.keyEvents || 0") == "0",
            "No buffered keyboard events when revealing the hidden view");
        SelectInner(_tabs.IndexOf(editor));
        await Task.Delay(500);
        Check(await core.ExecuteScriptAsync("[document.getElementById('draft').value, +sessionStorage.keyEvents]") ==
            """["drxxocal!",6]""", "Exactly two key pairs and two edits after switching back");
    }
}
