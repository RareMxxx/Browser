using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

// No network transport. Each gate opens only after the previous chunk has reached the UI.
internal sealed class StreamFixture : HttpMessageHandler
{
    internal const string Endpoint = "https://offline.invalid/v1/responses";
    internal const string Question = "Покажи итог с заголовком и выделением.";
    internal static readonly string[] Parts = ["## Итог\n", "**заголовко", "*", "*"];
    internal int Requests;
    private readonly Feed _feed = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri?.AbsoluteUri != Endpoint || request.Method != HttpMethod.Post)
            throw new InvalidOperationException("Unexpected request");
        using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
        if (!doc.RootElement.GetProperty("stream").GetBoolean() ||
            doc.RootElement.GetProperty("input")[0].GetProperty("content").GetString() != Question)
            throw new InvalidOperationException("Expected plain streaming question");
        Interlocked.Increment(ref Requests);
        return new(HttpStatusCode.OK) { Content = new StreamContent(_feed)
            { Headers = { ContentType = new("text/event-stream") } } };
    }

    internal void Emit(string? part)
    {
        string json = part == null ? """{"type":"response.completed"}""" :
            JsonSerializer.Serialize(new { type = "response.output_text.delta", delta = part });
        if (!_feed.Events.Writer.TryWrite(Encoding.UTF8.GetBytes($"data: {json}\n\n")))
            throw new InvalidOperationException("Stream already closed");
        if (part == null) _feed.Events.Writer.Complete();
    }

    private sealed class Feed : MemoryStream
    {
        internal readonly Channel<byte[]> Events = Channel.CreateUnbounded<byte[]>();
        private ReadOnlyMemory<byte> _remaining;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (_remaining.IsEmpty)
            {
                if (!await Events.Reader.WaitToReadAsync(token)) return 0;
                _remaining = await Events.Reader.ReadAsync(token);
            }
            int n = Math.Min(buffer.Length, _remaining.Length);
            _remaining[..n].CopyTo(buffer);
            _remaining = _remaining[n..];
            return n;
        }
    }
}
