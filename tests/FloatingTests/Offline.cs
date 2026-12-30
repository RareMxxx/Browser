using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using L1Browser;
using Microsoft.Web.WebView2.Core;

internal sealed class Offline : HttpMessageHandler
{
    internal const string Endpoint = "https://assistant.invalid/v1/responses";
    internal const string Page = "http://127.0.0.1/fixture";
    internal int Requests;
    internal TaskCompletionSource Continue = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal bool Denied;

    internal static void OpenFixture(BrowserPane pane)
    {
        pane.PageReady += Configure;
        pane.Open(Page);
        void Configure()
        {
            if (pane.Core is not { } core) return;
            pane.PageReady -= Configure;
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            core.WebResourceRequested += (_, e) =>
            {
                const string html = """
                    <!DOCTYPE html><meta charset=utf-8><title>Страница для проверки</title>
                    <style>body{background:#1b2731;color:#92e7ce;font:20px sans-serif}</style>
                    <p>Локальный материал</p><p>Второй абзац</p><input value="private-field">
                    """;
                e.Response = core.Environment.CreateWebResourceResponse(new MemoryStream(Encoding.UTF8.GetBytes(html)),
                    200, "OK", "Content-Type: text/html; charset=utf-8");
            };
        }
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri?.AbsoluteUri != Endpoint) throw new InvalidOperationException("Unexpected API endpoint");
        Requests++;
        if (Denied) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        static string Chunk(string s) => "data: " + JsonSerializer.Serialize(new
            { type = "response.output_text.delta", delta = s }) + "\n\n";
        string first = Chunk("Первый фрагмент");
        string last = Chunk(" и финал.") + "data: {\"type\":\"response.completed\"}\n\n";
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new Paused(first, last, Continue.Task))
        });
    }

    private sealed class Paused(string first, string last, Task resume) : MemoryStream(Encoding.UTF8.GetBytes(first + last))
    {
        private readonly int _boundary = Encoding.UTF8.GetByteCount(first);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (Position < _boundary) buffer = buffer[..Math.Min(buffer.Length, _boundary - (int)Position)];
            else await resume.WaitAsync(token);
            return await base.ReadAsync(buffer, token);
        }
    }
}
