using System.Net;
using System.Net.Http;
using System.Text;

namespace L1Browser;

internal static class ProviderChecks
{
    internal static async Task Run()
    {
        static void Check(bool success, string message)
        {
            if (!success) throw new InvalidOperationException(message);
        }

        int calls = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            calls++;
            var uri = request.RequestUri!;
            Check(request.Method == HttpMethod.Get && uri.GetLeftPart(UriPartial.Path) ==
                "https://suggestqueries.google.com/complete/search" &&
                uri.Query.EndsWith("&q=" + Uri.EscapeDataString("погода в"), StringComparison.Ordinal) &&
                !request.Headers.Contains("Authorization") && !request.Headers.Contains("Cookie"), "Request isolation");
            return Task.FromResult(Json("""
                ["погода в",["погода в"," Погода в Москве ","погода в москве",1,null,{}, "","без\nстрок",
                "погода \u202eв", "погода в Пензе"],[],{}]
                """));
        }));

        foreach (string input in new[] { "", " a ", "127.0.0.1", "localhost", "localhost:80", "https://example.org",
                     "example.com", "почта.рф", "a@b", "foo/bar", @"C:\foo", "a\tb", "a\nb", "Bearer test", "sk-fake",
                     "token=abc", "мой пароль test", "key test", "1234567", "MyS3cret9", new string('a', 100),
                     "loopback", "pwd test", "pin 0000", "карта 0000 0000 0000 0000", "телефон 7 000 000 00 00" })
        {
            Check(!GoogleSuggestions.CanSend(input) &&
                (await GoogleSuggestions.FetchAsync(input, default, http)).Length == 0, "Sensitive input");
        }
        Check(calls == 0, "Blocked input sent a network request");
        Check(GoogleSuggestions.CanSend("go") && GoogleSuggestions.CanSend("погода") &&
            GoogleSuggestions.CanSend("rtx 5070") && GoogleSuggestions.CanSend("санкт-петербург"), "Ordinary queries");
        string[] words = await GoogleSuggestions.FetchAsync(" погода в ", default, http);
        Check(calls == 1 && words.SequenceEqual(["Погода в Москве", "погода в Пензе"]), "Russian response and filtering");

        foreach (string raw in new[] { "{}", "bad", """["other",["text"]]""", """["goog",null]""",
                     """["goog",["\uD800"]]""", """["goog",["a"]]""" + new string(' ', 33000) })
        {
            using var invalid = new HttpClient(new Handler((_, _) => Task.FromResult(Json(raw))));
            Check((await GoogleSuggestions.FetchAsync("goog", default, invalid)).Length == 0, "Malformed response");
        }

        using var unavailable = new HttpClient(new Handler((_, _) => throw new HttpRequestException()));
        Check((await GoogleSuggestions.FetchAsync("goog", default, unavailable)).Length == 0, "Offline fallback");
        using var busy = new HttpClient(new Handler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests))));
        Check((await GoogleSuggestions.FetchAsync("goog", default, busy)).Length == 0, "Rate limit fallback");
        using var slow = new HttpClient(new Handler(async (_, token) =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return Json("[]");
        }));
        using var cancellation = new CancellationTokenSource();
        var pending = GoogleSuggestions.FetchAsync("goog", cancellation.Token, slow);
        cancellation.Cancel();
        try { await pending; throw new InvalidOperationException("Request ignored cancellation"); }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8, "text/javascript")
    };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            send(request, token);
    }
}
