using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace L1Browser;

internal sealed class BrowserSession
{
    public List<WorkspaceState> Tabs { get; set; } = [new()];
    public int SelectedTab { get; set; }
    public bool HideAddresses { get; set; }
    public bool AutoHide { get; set; }
    public bool SleepInactive { get; set; } = true;
    public bool BlockAds { get; set; }
    public HashSet<string> AllowedSites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<LayoutPreset> Layouts { get; set; } = [];

    public static BrowserSession Load(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            var session = JsonSerializer.Deserialize<BrowserSession>(stream) ?? new();
            session.Tabs ??= [];
            session.Tabs.RemoveAll(tab => tab is null);
            if (session.Tabs.Count == 0)
                session.Tabs.Add(new());
            session.SelectedTab = Math.Clamp(session.SelectedTab, 0, session.Tabs.Count - 1);
            session.AllowedSites = new((session.AllowedSites ?? []).Where(host =>
                !string.IsNullOrWhiteSpace(host) && Uri.CheckHostName(host) != UriHostNameType.Unknown),
                StringComparer.OrdinalIgnoreCase);
            session.Layouts ??= [];
            session.Layouts.RemoveAll(p => p == null || string.IsNullOrWhiteSpace(p.Name));
            foreach (var layout in session.Layouts) layout.NormalizeLayout();
            foreach (var tab in session.Tabs)
                tab.Sanitize();
            return session;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            return new();
        }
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
            File.Move(temporary, file, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            try { File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException or ArgumentException) { }
            return false;
        }
    }
}

internal sealed class PaneOptions
{
    public string Pin { get; set; } = "";
    public double Zoom { get; set; } = 1;
    public int Profile { get; set; }
    public bool Muted { get; set; }
    public int RefreshSeconds { get; set; }

    internal void Normalize()
    {
        Pin = Address.WebUri(Pin)?.AbsoluteUri ?? "";
        if (Zoom is < .25 or > 5 || !double.IsFinite(Zoom)) Zoom = 1;
        if (Profile is < 0 or > 6) Profile = 0;
        if (RefreshSeconds is not (15 or 30 or 60 or 120 or 300 or 600 or 1800)) RefreshSeconds = 0;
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

internal sealed class WorkspaceState : LayoutPreset
{
    public string[] Urls { get; set; } = ["", "", "", "", "", ""];
    public PaneOptions[] Options { get; set; } = Enumerable.Range(0, 6).Select(_ => new PaneOptions()).ToArray();

    internal void Swap(int a, int b)
    {
        (Urls[a], Urls[b]) = (Urls[b], Urls[a]);
        (Options[a], Options[b]) = (Options[b], Options[a]);
    }

    internal void Sanitize()
    {
        NormalizeLayout();
        var saved = Urls ?? [];
        var options = Options ?? [];
        Urls = new string[6];
        Options = new PaneOptions[6];
        for (int i = 0; i < 6; i++)
        {
            Options[i] = options.ElementAtOrDefault(i) ?? new();
            Options[i].Normalize();
            // Only a cold start navigates to the pin. Switching tabs keeps the live page.
            Urls[i] = Options[i].Pin.Length != 0 ? Options[i].Pin :
                Address.WebUri(saved.ElementAtOrDefault(i))?.AbsoluteUri ?? "";
        }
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
