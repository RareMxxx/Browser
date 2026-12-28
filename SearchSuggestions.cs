using System.Globalization;
using System.Net;

namespace L1Browser;

internal sealed record SearchSuggestion(string Text, string Hint, string Icon, string Url, string Completion)
{
    internal static SearchSuggestion Query(string text, bool recent = false) =>
        new(text, recent ? "История" : "Поиск Google", recent ? "\uE81C" : "\uE721",
            "https://www.google.com/search?q=" + Uri.EscapeDataString(text), text);
}

internal static class SearchSuggestions
{
    private const int Limit = 7;
    internal static bool IsDisplayText(string value) =>
        !value.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or
            UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
    private static readonly (string Name, string Domain)[] Sites =
    [
        ("Google", "google.com"), ("Google Карты", "maps.google.com"),
        ("Google Переводчик", "translate.google.com"), ("Google Диск", "drive.google.com"),
        ("YouTube", "youtube.com"), ("Яндекс", "ya.ru"), ("Яндекс Почта", "mail.yandex.ru"),
        ("ВКонтакте", "vk.com"), ("Почта Mail", "mail.ru"), ("GitHub", "github.com"),
        ("Википедия", "ru.wikipedia.org"), ("Gmail", "gmail.com")
    ];

    // Reuse the library. Clearing a visit also removes its search term, including on restart.
    internal static List<SearchSuggestion> Build(string input, BrowserLibrary library, string[]? remote = null)
    {
        string text = input.Trim();
        if (text.Length > 512 || !IsDisplayText(text)) return [];
        var items = new List<SearchSuggestion>(Limit);
        var urls = new HashSet<string>(StringComparer.Ordinal);
        var queries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Add(SearchSuggestion suggestion)
        {
            if (items.Count >= Limit) return false;
            if (suggestion.Completion == suggestion.Url ? !urls.Add(suggestion.Url) : !queries.Add(suggestion.Completion))
                return false;
            items.Add(suggestion);
            return true;
        }

        bool Matches(string value) => value.Contains(text, StringComparison.OrdinalIgnoreCase);
        void Local(List<LibraryEntry> entries, bool saved, int max)
        {
            foreach (var row in entries)
            {
                if (items.Count >= max) break;
                if (text.Length != 0 && !Matches(row.Title) && !Matches(row.Url) &&
                    !row.Url.Contains('%') && !row.Url.Contains('+')) continue;
                if (Address.WebUri(row.Url) is not { } page) continue;
                if (!saved && SearchTerm(page) is { } term)
                {
                    if (Matches(term)) Add(SearchSuggestion.Query(term, true));
                    continue;
                }
                string host = page.IdnHost;
                if (text.Length != 0 && !Matches(row.Title) && !Matches(host) &&
                    !Matches(Uri.UnescapeDataString(page.PathAndQuery))) continue;
                string label = !string.IsNullOrWhiteSpace(row.Title) && IsDisplayText(row.Title) ? row.Title : host;
                Add(new(label, host, saved ? "\uE734" : "\uE81C", page.AbsoluteUri, page.AbsoluteUri));
            }
        }

        if (text.Length == 0)
        {
            Local(library.History, false, Limit);
            Local(library.Bookmarks, true, Limit);
            return items;
        }

        // Never put a matching page title ahead of the actual typed address.
        string? url = Address.Resolve(text);
        bool search = url == "https://www.google.com/search?q=" + Uri.EscapeDataString(text);
        if (!search && Address.WebUri(url) is { } address)
            Add(new(address.IdnHost, "Перейти", "\uE774", address.AbsoluteUri, address.AbsoluteUri));
        var sites = Sites.Where(site => text.Length >= 2 &&
            (site.Name.StartsWith(text, StringComparison.OrdinalIgnoreCase) ||
             site.Domain.StartsWith(text, StringComparison.OrdinalIgnoreCase))).ToArray();
        void Site((string Name, string Domain) site)
        {
            string target = "https://" + site.Domain + "/";
            Add(new(site.Name, site.Domain, "\uE774", target, target));
        }
        if (sites.Length > 0) Site(sites[0]);
        Local(library.Bookmarks, true, items.Count + 2);
        Local(library.History, false, remote is { Length: > 0 } ? 4 : 6);
        if (remote != null)
            foreach (string query in remote)
                if (items.Count < Limit - 1 && !string.Equals(text, query, StringComparison.OrdinalIgnoreCase))
                    Add(SearchSuggestion.Query(query));
        foreach (var site in sites.Skip(1))
            if (items.Count < Limit - 1) Site(site);

        if (search) Add(SearchSuggestion.Query(text));
        return items;
    }

    private static string? SearchTerm(Uri page)
    {
        if (page.Host is not ("google.com" or "www.google.com" or "google.ru" or "www.google.ru") ||
            page.AbsolutePath != "/search" || page.Query.Length < 4) return null;
        foreach (string pair in page.Query[1..].Split('&'))
        {
            if (!pair.StartsWith("q=", StringComparison.Ordinal)) continue;
            string term = WebUtility.UrlDecode(pair[2..]).Trim();
            if (term.Length is > 0 and <= 256 && IsDisplayText(term)) return term;
        }
        return null;
    }
}
