using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace L1Browser;

internal static class GoogleSuggestions
{
    private const int MaxBytes = 32 * 1024;
    private const string Endpoint =
        "https://suggestqueries.google.com/complete/search?client=firefox&hl=ru&ie=utf-8&oe=utf-8&q=";

    // Separate from the WebView profile and the clients that carry API/GitHub credentials.
    private static readonly HttpClient Transport = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseDefaultCredentials = false
    });

    internal static bool CanSend(string input)
    {
        // Keep URL punctuation, file paths, mail addresses and likely credentials local.
        if (input.Length > 96) return false;
        string query = input.Trim(' ');
        if (query.Length < 2 || !query.Any(char.IsLetter) || query.Count(char.IsDigit) > 4 ||
            query.Any(c => !char.IsLetterOrDigit(c) && c is not (' ' or '-'))) return false;

        foreach (string part in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Length > 24 || part.StartsWith('-') ||
                (part.Length >= 8 && part.Any(char.IsDigit) && part.Any(char.IsLetter)) ||
                (part.Length >= 12 && part.Skip(1).Any(char.IsUpper) && part.Any(char.IsLower))) return false;
            string word = part.ToLowerInvariant();
            if (word is "localhost" or "loopback" or "http" or "https" or "ftp" or "file" or "www" or "bearer" or
                "token" or "password" or "passwd" or "pass" or "secret" or "key" or "apikey" or
                "токен" or "пароль" or "ключ" or "pin" or "пин" or "otp" or "pwd" ||
                word.StartsWith("sk-", StringComparison.Ordinal) ||
                word.StartsWith("api-", StringComparison.Ordinal) ||
                word.StartsWith("xox", StringComparison.Ordinal)) return false;
        }
        return true;
    }

    internal static Task<string[]> FetchAsync(string input, CancellationToken token) =>
        FetchAsync(input, token, Transport);

    internal static async Task<string[]> FetchAsync(string input, CancellationToken token, HttpClient client)
    {
        token.ThrowIfCancellationRequested();
        if (!CanSend(input)) return [];
        string query = input.Trim(' ');
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            using var response = await client.GetAsync(Endpoint + Uri.EscapeDataString(query),
                HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxBytes)
                return [];

            await response.Content.LoadIntoBufferAsync(MaxBytes, limit.Token).ConfigureAwait(false);
            byte[] data = await response.Content.ReadAsByteArrayAsync(limit.Token).ConfigureAwait(false);
            limit.Token.ThrowIfCancellationRequested();
            using var json = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 8 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() < 2 ||
                root[0].ValueKind != JsonValueKind.String || root[0].GetString() != query ||
                root[1].ValueKind != JsonValueKind.Array) return [];

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { query };
            var results = new List<string>(8);
            foreach (var item in root[1].EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                string value = item.GetString()!.Trim();
                if (value.Length is 0 or > 120 || !SearchSuggestions.IsDisplayText(value) || !seen.Add(value)) continue;
                results.Add(value);
                if (results.Count == 8) break;
            }
            return results.ToArray();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return []; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        {
            // Local results stay available even when Google is offline or the response format changes.
            token.ThrowIfCancellationRequested();
            return [];
        }
    }
}
