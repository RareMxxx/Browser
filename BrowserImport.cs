using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace L1Browser;

internal static class BrowserImport
{
    private const int FileLimit = 32 * 1024 * 1024;
    private const int LinkLimit = 50000;

    // Netscape bookmarks HTML exported by Edge and Chrome. No HTML is rendered.
    private static readonly Regex Anchor = new(
        """<a\s+[^>]*?\bhref\s*=\s*(?:"(?<url>[^"]*)"|'(?<url>[^']*)'|(?<url>[^\s>]+))[^>]*>(?<title>.*?)</a\s*>""",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static List<(string Url, string Title)> Read(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > FileLimit) throw new InvalidDataException("Выберите файл закладок до 32 МБ.");
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
        string text = reader.ReadToEnd().TrimStart();
        var result = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Add(string? address, string? title)
        {
            if (address == null || address.Any(char.IsControl) ||
                Address.WebUri(address.Trim()) is not { } uri || !seen.Add(uri.AbsoluteUri)) return;
            if (result.Count >= LinkLimit) throw new InvalidDataException("В файле больше 50 000 закладок.");
            string label = string.IsNullOrWhiteSpace(title) ? uri.Host : title.Trim();
            label = new string(label.Where(c => !char.IsControl(c)).Take(256).ToArray());
            result.Add((uri.AbsoluteUri, label));
        }

        static string? Field(JsonElement node, string key) =>
            node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        void Visit(JsonElement node)
        {
            if (node.ValueKind != JsonValueKind.Object) return;
            if (Field(node, "type") == "url") Add(Field(node, "url"), Field(node, "name"));
            if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
                foreach (var child in children.EnumerateArray()) Visit(child);
        }

        if (text.StartsWith('{'))
        {
            using var json = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 256 });
            if (!json.RootElement.TryGetProperty("roots", out var roots) || roots.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("В этом JSON нет дерева закладок Chrome или Edge.");
            foreach (var root in roots.EnumerateObject()) Visit(root.Value);
        }
        else if (text.StartsWith('<'))
        {
            foreach (Match match in Anchor.Matches(text))
                Add(WebUtility.HtmlDecode(match.Groups["url"].Value), WebUtility.HtmlDecode(match.Groups["title"].Value));
        }
        else throw new InvalidDataException("Выберите экспорт закладок HTML или файл Bookmarks от Chrome или Edge.");
        return result;
    }
}
