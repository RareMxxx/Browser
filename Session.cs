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

internal sealed class WorkspaceState
{
    public string Name { get; set; } = "";
    public string[] Urls { get; set; } = ["", "", "", ""];
    public double LeftFraction { get; set; } = 0.5;
    public double LeftTopFraction { get; set; } = 0.5;
    public double RightTopFraction { get; set; } = 0.5;

    internal void Sanitize()
    {
        Name = Name?.Trim() ?? "";
        var saved = Urls ?? [];
        Urls = ["", "", "", ""];
        for (int i = 0; i < Math.Min(saved.Length, Urls.Length); i++)
        {
            // Never send a malformed saved URL to the search engine during startup.
            Urls[i] = Address.WebUri(saved[i])?.AbsoluteUri ?? "";
        }
        LeftFraction = Fraction(LeftFraction);
        LeftTopFraction = Fraction(LeftTopFraction);
        RightTopFraction = Fraction(RightTopFraction);
    }

    private static double Fraction(double value) => value is >= 0.01 and <= 0.99 ? value : 0.5;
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
