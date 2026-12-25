using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace L1Browser;

internal partial class BrowserMonitor : Window
{
    private readonly Func<IEnumerable<(string Label, CoreWebView2? Core)>> _sources;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _closed;

    internal BrowserMonitor(Func<IEnumerable<(string Label, CoreWebView2? Core)>> sources)
    {
        InitializeComponent();
        _sources = sources;
        _timer.Tick += (_, _) => Update();
        Loaded += (_, _) => { Update(); _timer.Start(); };
        Closed += (_, _) => { _closed = true; _timer.Stop(); };
    }

    private sealed record Pane(string Label, string Page, uint Browser, uint Frame);
    private sealed record Renderer(uint Browser, HashSet<uint> Frames, int Pid, long Bytes);
    private sealed record Row(string Label, string Page, string Separate, string Shared, string Details);

    private static string Size(long bytes) => bytes == 0 ? "—" : $"{bytes / 1048576d:N1} МБ";

    private static Renderer? Read(uint browser, CoreWebView2ProcessExtendedInfo info)
    {
        if (info.ProcessInfo.Kind != CoreWebView2ProcessKind.Renderer) return null;
        var frames = new HashSet<uint>();
        foreach (var frame in info.AssociatedFrameInfos)
        {
            // A cross-origin child can be in another process. Attribute it to the top-level pane.
            var root = frame;
            while (root.ParentFrameInfo is { } parent) root = parent;
            frames.Add(root.FrameId);
        }
        if (frames.Count == 0) return null;
        using var process = Process.GetProcessById(info.ProcessInfo.ProcessId);
        return new(browser, frames, process.Id, process.WorkingSet64);
    }

    private static bool Unavailable(Exception ex) =>
        ex is InvalidOperationException or ArgumentException or COMException or NotSupportedException or
              NotImplementedException or Win32Exception or TimeoutException;

    private async void Update()
    {
        if (!Refresh.IsEnabled || _closed) return;
        Refresh.IsEnabled = false;
        var panes = new List<Pane>();
        var environments = new Dictionary<uint, CoreWebView2Environment>();
        var processes = new Dictionary<int, Renderer>();
        bool partial = false;
        try
        {
            foreach (var (label, core) in _sources())
            {
                if (core == null) { panes.Add(new(label, "Нет активной страницы", 0, 0)); continue; }
                try
                {
                    uint browser = core.BrowserProcessId;
                    environments.TryAdd(browser, core.Environment);
                    string name = Address.WebUri(core.Source)?.Host ?? "Загрузка…";
                    panes.Add(new(label, core.IsSuspended ? name + " · Сон" : name, browser, core.FrameId));
                }
                catch (Exception ex) when (Unavailable(ex)) { panes.Add(new(label, "Нет данных", 0, 0)); partial = true; }
            }
            foreach (var (browser, env) in environments)
            {
                var snapshot = await env.GetProcessExtendedInfosAsync().WaitAsync(TimeSpan.FromSeconds(5));
                if (_closed) return;
                foreach (var info in snapshot)
                    try
                    {
                        if (Read(browser, info) is { } process &&
                            panes.Any(p => p.Browser == browser && p.Frame != 0 && process.Frames.Contains(p.Frame)))
                            processes[process.Pid] = process;
                    }
                    catch (Exception ex) when (Unavailable(ex)) { partial = true; }
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { partial = true; }
        finally { Refresh.IsEnabled = true; }
        if (_closed) return;

        Rows.ItemsSource = panes.Select(pane =>
        {
            var matches = processes.Values.Where(p => p.Browser == pane.Browser && pane.Frame != 0 &&
                p.Frames.Contains(pane.Frame)).ToList();
            string separate = Size(matches.Where(p => p.Frames.Count == 1).Sum(p => p.Bytes));
            string shared = Size(matches.Where(p => p.Frames.Count > 1).Sum(p => p.Bytes));
            string details = matches.Count == 0 ? "Нет данных о процессе" :
                string.Join("\n", matches.Select(p => $"PID {p.Pid} · {Size(p.Bytes)}" + (p.Frames.Count > 1 ? " · общий" : "")));
            return new Row(pane.Label, pane.Page, separate, shared, details);
        }).ToList();
        Empty.Text = panes.Count == 0 ? "Нет открытых страниц" : "";
        Caption.Text = partial ? "Доступны неполные данные" : $"Процессов отрисовки — {processes.Count}";
        Total.Text = Size(processes.Values.Sum(p => p.Bytes));
    }

    private void KeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
        if (e.Key == Key.F5) Update();
    }

    private void MoveWindow(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Refresh_Click(object sender, RoutedEventArgs e) => Update();
}
