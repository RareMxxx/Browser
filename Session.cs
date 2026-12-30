using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace L1Browser;

internal sealed class BrowserSession
{
    private string? _recoveryPath;

    [System.Text.Json.Serialization.JsonRequired]
    public List<WorkspaceState> Tabs { get; set; } = [WorkspaceState.NewTab()];
    public int SelectedTab { get; set; }
    public bool HideAddresses { get; set; }
    public bool KeepAddressesInFocus { get; set; }
    public bool AutoHide { get; set; }
    public bool SleepInactive { get; set; } = true;
    public bool BlockAds { get; set; }
    public bool GoogleSearchSuggestions { get; set; }
    public bool SideButtons { get; set; }
    public bool AutoUpdate { get; set; }
    public int DividerSize { get; set; } = 8;
    public bool AnalysisFloating { get; set; }
    public bool AnalysisTopmost { get; set; } = true;
    public double? AnalysisLeft { get; set; }
    public double? AnalysisTop { get; set; }
    public double AnalysisWidth { get; set; } = 490;
    public double AnalysisHeight { get; set; } = 690;
    public double AnalysisSidebarWidth { get; set; } = 390;
    public Dictionary<string, string> Keys { get; set; } = [];
    public List<WorkspaceState> Worksets { get; set; } = [];
    public HashSet<string> AllowedSites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<LayoutPreset> Layouts { get; set; } = [];

    public static BrowserSession Load(string file)
    {
        try
        {
            file = Path.GetFullPath(file);
            using var stream = File.OpenRead(file);
            return Read(stream, startup: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return new() { _recoveryPath = file };
        }
    }

    internal static BrowserSession Read(Stream stream, bool startup)
    {
        var session = JsonSerializer.Deserialize<BrowserSession>(stream) ?? throw new JsonException();
        session.Tabs ??= [];
        session.Tabs.RemoveAll(tab => tab is null);
        if (session.Tabs.Count == 0)
        {
            if (!startup) throw new JsonException();
            if (stream is FileStream file) session._recoveryPath = file.Name;
            session.Tabs.Add(WorkspaceState.NewTab());
        }
        session.SelectedTab = Math.Clamp(session.SelectedTab, 0, session.Tabs.Count - 1);
        session.AllowedSites = new((session.AllowedSites ?? []).Where(host =>
            !string.IsNullOrWhiteSpace(host) && Uri.CheckHostName(host) != UriHostNameType.Unknown),
            StringComparer.OrdinalIgnoreCase);
        session.Layouts ??= [];
        session.Layouts.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Name));
        foreach (var layout in session.Layouts) layout.NormalizeLayout();
        session.DividerSize = Math.Clamp(session.DividerSize, 1, 16);
        if (!double.IsFinite(session.AnalysisLeft ?? 0)) session.AnalysisLeft = null;
        if (!double.IsFinite(session.AnalysisTop ?? 0)) session.AnalysisTop = null;
        if (!double.IsFinite(session.AnalysisWidth)) session.AnalysisWidth = 490;
        if (!double.IsFinite(session.AnalysisHeight)) session.AnalysisHeight = 690;
        if (!double.IsFinite(session.AnalysisSidebarWidth)) session.AnalysisSidebarWidth = 390;
        session.Keys ??= [];
        session.Worksets ??= [];
        session.Worksets.RemoveAll(w => w == null || string.IsNullOrWhiteSpace(w.Name));
        foreach (var set in session.Worksets) set.Sanitize(false);
        foreach (var tab in session.Tabs) tab.Sanitize(startup);
        return session;
    }

    public bool Save(string file)
    {
        // Keep the last complete session until the new file is ready to replace it.
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                JsonSerializer.Serialize(stream, this);
                stream.Flush(flushToDisk: true);
            }
            // A failed load creates an empty UI. Never let its first autosave
            // replace the source unless the original can be preserved alongside it.
            if (string.Equals(Path.GetFullPath(file), _recoveryPath, StringComparison.OrdinalIgnoreCase))
            {
                File.Replace(temporary, file, Path.ChangeExtension(temporary, ".bak"));
                _recoveryPath = null;
            }
            else File.Move(temporary, file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or NotSupportedException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or ArgumentException) { }
            return false;
        }
    }
}

internal enum RefreshMode { Current, Primary }

internal sealed class InnerTab
{
    public bool StartupTab { get; set; }
    internal static readonly int[] RefreshIntervals = [0, 15, 30, 60, 120, 300, 600, 1800];
    public int RefreshSeconds { get; set; }
    public RefreshMode RefreshMode { get; set; }
    public string PrimaryUrl { get; set; } = "";
    public bool RefreshPaused { get; set; }
    public int RefreshRemainingMs { get; set; }
    internal bool RefreshRunning => RefreshSeconds > 0 && !RefreshPaused;

    internal void DisableRefresh()
    {
        RefreshSeconds = RefreshRemainingMs = 0;
        RefreshPaused = false;
        PrimaryUrl = "";
        RefreshMode = RefreshMode.Current;
    }

    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    internal string Caption => !string.IsNullOrWhiteSpace(Title) ? Title : Address.WebUri(Url)?.Host ?? "Новая вкладка";
    // Null means the panel's default. A moved tab keeps its original account.
    public int? Profile { get; set; }
    public double ScrollX { get; set; }
    public double ScrollY { get; set; }

    internal void Normalize()
    {
        Url = Address.WebUri(Url)?.AbsoluteUri ?? "";
        if (Profile is < 0 or > 6) Profile = null;
        PrimaryUrl = Address.WebUri(PrimaryUrl)?.AbsoluteUri ?? "";
        if (Url.Length == 0 || RefreshSeconds == 0 || !RefreshIntervals.Contains(RefreshSeconds) ||
            !Enum.IsDefined(RefreshMode) || PrimaryUrl.Length == 0)
            DisableRefresh();
        else if (!RefreshPaused) RefreshRemainingMs = 0;
        else if (RefreshRemainingMs < 1 || RefreshRemainingMs > RefreshSeconds * 1000)
            RefreshRemainingMs = RefreshSeconds * 1000;
        Title = Title?.Trim() ?? "";
        if (Title.Length > 256) Title = Title[..256];
        ScrollX = Math.Clamp(ScrollX, 0, 100000000);
        ScrollY = Math.Clamp(ScrollY, 0, 100000000);
    }
}

internal sealed class PaneOptions
{
    public List<InnerTab> InnerTabs { get; set; } = [];
    public int SelectedInner { get; set; }
    public string Pin { get; set; } = "";
    public int? PinProfile { get; set; }
    public double Zoom { get; set; } = 1;
    public int Profile { get; set; }
    public bool Muted { get; set; }
    public bool? HideDetachedAddresses { get; set; }
    // Read the old pane-wide setting once, after resolving the startup selection.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RefreshSeconds { get; set; }

    internal void Normalize()
    {
        InnerTabs ??= [];
        InnerTabs.RemoveAll(t => t == null);
        foreach (var tab in InnerTabs) tab.Normalize();
        SelectedInner = Math.Clamp(SelectedInner, 0, Math.Max(0, InnerTabs.Count - 1));
        Pin = Address.WebUri(Pin)?.AbsoluteUri ?? "";
        if (Pin.Length == 0 || PinProfile is < 0 or > 6) PinProfile = null;
        if (Zoom is < .25 or > 5 || !double.IsFinite(Zoom)) Zoom = 1;
        if (Profile is < 0 or > 6) Profile = 0;
    }
}

internal class LayoutPreset
{
    public string Name { get; set; } = "";
    public int Count { get; set; } = 4;
    public bool Locked { get; set; }
    public double LeftFraction { get; set; } = 0.5;
    public double LeftTopFraction { get; set; } = 0.5;
    public double RightTopFraction { get; set; } = 0.5;
    public double MiddleTopFraction { get; set; } = 0.5;
    public double ThirdFraction { get; set; } = 1.0 / 3;

    internal void CopyLayout(LayoutPreset other)
    {
        Count = other.Count;
        Locked = other.Locked;
        LeftFraction = other.LeftFraction;
        LeftTopFraction = other.LeftTopFraction;
        RightTopFraction = other.RightTopFraction;
        MiddleTopFraction = other.MiddleTopFraction;
        ThirdFraction = other.ThirdFraction;
    }

    internal void NormalizeLayout()
    {
        Name = Name?.Trim() ?? "";
        if (Count is not (1 or 2 or 3 or 4 or 6)) Count = 4;
        LeftFraction = Fraction(LeftFraction);
        LeftTopFraction = Fraction(LeftTopFraction);
        RightTopFraction = Fraction(RightTopFraction);
        MiddleTopFraction = Fraction(MiddleTopFraction);
        ThirdFraction = Fraction(ThirdFraction, 1.0 / 3);
    }

    private static double Fraction(double value, double fallback = .5) =>
        value is >= 0.01 and <= 0.99 ? value : fallback;
}

internal sealed class TabWindowState
{
    public int Home { get; set; }
    public int InsertAt { get; set; }
    public PaneOptions Options { get; set; } = new();
}

internal sealed class WorkspaceState : LayoutPreset, INotifyPropertyChanged
{
    // Older sessions without Count used four panes. Only newly created tabs start with one.
    internal static WorkspaceState NewTab(string name = "") => new() { Name = name, Count = 1, FollowPageTitle = true };
    public bool FollowPageTitle { get; set; }
    [JsonIgnore]
    public bool SinglePage => Count == 1 && Options[0].InnerTabs.Count <= 1;
    [JsonIgnore]
    public string Header => FollowPageTitle && SinglePage
        ? Options[0].InnerTabs.FirstOrDefault()?.Caption ?? "Новая вкладка" : Name;

    public event PropertyChangedEventHandler? PropertyChanged;
    internal void RefreshHeader()
    {
        PropertyChanged?.Invoke(this, new(nameof(Header)));
        PropertyChanged?.Invoke(this, new(nameof(SinglePage)));
    }

    public List<TabWindowState> TabWindows { get; set; } = [];
    public bool SyncScroll { get; set; }
    public string[] Urls { get; set; } = ["", "", "", "", "", ""];
    public PaneOptions[] Options { get; set; } = Enumerable.Range(0, 6).Select(_ => new PaneOptions()).ToArray();

    internal void Swap(int a, int b)
    {
        foreach (var window in TabWindows)
        {
            if (window.Home == a) window.Home = b;
            else if (window.Home == b) window.Home = a;
        }
        (Urls[a], Urls[b]) = (Urls[b], Urls[a]);
        (Options[a], Options[b]) = (Options[b], Options[a]);
    }

    internal WorkspaceState Snapshot()
    {
        var copy = JsonSerializer.Deserialize<WorkspaceState>(JsonSerializer.SerializeToUtf8Bytes(this))!;
        copy.Sanitize(false);
        return copy;
    }

    internal void Sanitize(bool startup = true)
    {
        NormalizeLayout();
        TabWindows ??= [];
        TabWindows.RemoveAll(w => w?.Options == null);
        foreach (var window in TabWindows)
        {
            window.Home = Math.Clamp(window.Home, 0, 5);
            window.InsertAt = Math.Max(0, window.InsertAt);
            window.Options.Normalize();
            ApplyPin(window.Options, startup);
        }
        TabWindows.RemoveAll(w => w.Options.InnerTabs.Count == 0);
        var saved = Urls ?? [];
        var options = Options ?? [];
        Urls = new string[6];
        Options = new PaneOptions[6];
        for (int i = 0; i < 6; i++)
        {
            var pane = Options[i] = options.ElementAtOrDefault(i) ?? new();
            pane.Normalize();
            var address = Address.WebUri(saved.ElementAtOrDefault(i))?.AbsoluteUri ?? "";
            if (pane.InnerTabs.Count == 0) pane.InnerTabs.Add(new InnerTab { Url = address });
            ApplyPin(pane, startup);
            var selected = pane.InnerTabs[pane.SelectedInner];
            if (selected.RefreshSeconds == 0 && selected.Url.Length > 0 &&
                pane.RefreshSeconds > 0 && InnerTab.RefreshIntervals.Contains(pane.RefreshSeconds))
            {
                selected.RefreshSeconds = pane.RefreshSeconds;
                selected.PrimaryUrl = selected.Url;
            }
            pane.RefreshSeconds = 0;
            Urls[i] = selected.Url;
        }
    }

    private static void ApplyPin(PaneOptions pane, bool startup)
    {
        // A redirect changes Url. Keep the startup tab and its independent refresh settings.
        bool RightProfile(InnerTab t) => (t.Profile ?? pane.Profile) == (pane.PinProfile ?? pane.Profile);
        int pinned = pane.InnerTabs.FindIndex(t => t.StartupTab && RightProfile(t));
        foreach (var t in pane.InnerTabs) t.StartupTab = false;
        if (pane.Pin.Length == 0) return;
        if (pinned < 0) pinned = pane.InnerTabs.FindIndex(t => t.Url == pane.Pin && RightProfile(t));
        if (!startup)
        {
            if (pinned >= 0) pane.InnerTabs[pinned].StartupTab = true;
            return;
        }
        if (pinned < 0)
        {
            if (pane.InnerTabs is not [var single] || !RightProfile(single))
                pane.InnerTabs.Insert(0, new InnerTab { Url = pane.Pin, Profile = pane.PinProfile });
            pinned = 0;
        }
        var target = pane.InnerTabs[pinned];
        target.StartupTab = true;
        if (target.Url != pane.Pin)
        {
            target.Url = pane.Pin;
            target.Title = "";
            target.ScrollX = target.ScrollY = 0;
        }
        pane.SelectedInner = pinned;
    }
}

internal static class Address
{
    public static string? Resolve(string input)
    {
        string text = input.Trim();
        if (text.Length == 0 || text.Any(char.IsControl))
            return null;

        if (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return WebUri(text)?.AbsoluteUri;

        // Uri also interprets single numbers such as "2026" as packed IPv4 addresses.
        if (!text.Any(char.IsWhiteSpace) && !text.All(char.IsDigit))
        {
            var candidate = WebUri("https://" + text);
            if (candidate is not null)
            {
                if (candidate.IsLoopback)
                    return WebUri("http://" + text)?.AbsoluteUri;
                if (candidate.Host.Contains('.') || candidate.HostNameType == UriHostNameType.IPv6)
                    return candidate.AbsoluteUri;
            }
        }

        // Check for a scheme after trying host:port, since both may start with a colon-delimited name.
        int colon = text.IndexOf(':');
        if (colon > 0 && Uri.CheckSchemeName(text[..colon]))
            return null;

        return "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
    }

    internal static Uri? WebUri(string? address)
    {
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
            uri.Scheme is "http" or "https" && uri.Host.Length > 0 && uri.UserInfo.Length == 0)
            return uri;
        return null;
    }
}
