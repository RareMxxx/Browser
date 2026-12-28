using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using L1Browser;

internal static class StreamTests
{
    internal static async Task Run()
    {
        const string key = "synthetic-token";
        var transport = new FakeTransport();
        using var client = new HttpClient(transport);
        var responses = new AnalysisSettings(Endpoint: "https://example.org/v1/responses", MaxTokens: 32768, Effort: "high");
        var chat = new AnalysisSettings("regular", Protocol: AnalysisProtocol.ChatCompletions, Temperature: 0.3);
        var deep = new AnalysisSettings("deepseek-flash", Protocol: AnalysisProtocol.DeepSeek, Effort: "high", Temperature: 1);
        var input = new AnalysisInput("Дальше");
        var context = AnalysisContext.From([new(new("вопрос", "Содержимое страницы"), "ответ"),
            new(new("ошибка"), "обрыв", "отменён")], input, true);
        var deltas = new StringBuilder();
        bool thought = false;
        string stream = "";
        JsonElement body = default;
        string? address = null;
        transport.Respond = async (request, token) =>
        {
            address = request.RequestUri?.AbsoluteUri;
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            body = doc.RootElement.Clone();
            var content = new StreamContent(new Fragmented(stream));
            content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
            return new(HttpStatusCode.OK) { Content = content };
        };
        Task<string> Ask(AnalysisSettings settings, CancellationToken token = default)
        {
            deltas.Clear();
            thought = false;
            return AnalysisApi.AskAsync(key, settings, input, token, client, s => deltas.Append(s), context, () => thought = true);
        }
        static void Check(bool success, string scenario)
        {
            if (!success) throw new Exception(scenario);
        }
        async Task Reject(AnalysisSettings settings, string expected)
        {
            try { await Ask(settings); }
            catch (InvalidOperationException ex)
            {
                Check(ex.Message.Contains(expected, StringComparison.OrdinalIgnoreCase) && !ex.ToString().Contains("SECRET"), expected);
                return;
            }
            throw new Exception("Expected error " + expected);
        }

        stream = "\uFEFF: comment\r\nid: 42\r\nevent: response.output_text.delta\r\ndata: {\r\ndata: \"delta\":\"Привет \"}\r\n\r\n" +
            "data: {\"type\":\"response.reasoning_summary_text.delta\",\"delta\":\"SECRET\"}\n\n" +
            "data:{\"type\":\"response.output_text.delta\",\"delta\":\"🌍\"}\r\r" +
            "data: {\"type\":\"response.output_text.done\",\"text\":\"Привет 🌍\"}\n\n" +
            "data: {\"type\":\"response.completed\",\"response\":{\"status\":\"completed\"}}\n\n";
        Check(await Ask(responses) == "Привет 🌍" && deltas.ToString() == "Привет 🌍" && thought, "Responses SSE + partial bytes");
        Check(address == responses.Address && body.GetProperty("max_output_tokens").GetInt32() == 32768 &&
            body.GetProperty("stream").GetBoolean() && body.GetProperty("reasoning").GetProperty("effort").GetString() == "high", "Responses parameters");
        var items = body.GetProperty("input");
        Check(items.GetArrayLength() == 3 && items[0].GetProperty("content")[1].GetProperty("text").GetString() == "Содержимое страницы" &&
            items[1].GetProperty("content").GetString() == "ответ" && items[2].GetProperty("content").GetString() == "Дальше", "History + plain user input");
        stream = "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"А\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"Б\"},\"finish_reason\":\"stop\"}]}\n\n" +
            "data: {\"choices\":[],\"usage\":{}}\n\ndata: [DONE]";
        Check(await Ask(chat) == "АБ" && !thought && deltas.ToString() == "АБ" && address == "https://api.openai.com/v1/chat/completions" &&
            body.TryGetProperty("max_completion_tokens", out _) && body.GetProperty("temperature").GetDouble() == 0.3, "OpenAI Chat");
        stream = "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"SECRET\"}}]}\n\n" + stream;
        Check(await Ask(deep) == "АБ" && thought && deltas.ToString() == "АБ" && address == AnalysisApi.DeepSeekEndpoint &&
            body.GetProperty("messages").GetArrayLength() == 4 && !body.TryGetProperty("temperature", out _) &&
            body.GetProperty("thinking").GetProperty("type").GetString() == "enabled" && body.TryGetProperty("max_tokens", out _), "DeepSeek");
        await Ask(deep with { Effort = "none" });
        Check(body.GetProperty("thinking").GetProperty("type").GetString() == "disabled" && body.TryGetProperty("temperature", out _) &&
            !body.TryGetProperty("reasoning_effort", out _), "DeepSeek non-reasoning");

        stream = "data: {\"choices\":[{\"delta\":{\"content\":\"partial\"}}]}\n\n";
        await Reject(chat, "прерван");
        stream += "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"length\"}]}\n\n";
        await Reject(chat, "лимит");
        stream = "data: {\"type\":\"response.failed\",\"response\":{\"error\":{\"code\":\"model_not_found\",\"message\":\"SECRET\"}}}\n\n";
        await Reject(responses, "модель");
        stream = "event: error\ndata: {\"message\":\"SECRET\"}\n\n";
        await Reject(responses, "ошибке");
        stream = "data: {\"type\":\"response.incomplete\"}\n\n";
        await Reject(responses, "лимит");
        stream = "data: {SECRET}\n\n";
        await Reject(chat, "формат");
        await Reject(chat with { Endpoint = responses.Endpoint }, "chat/completions");
        await Reject(responses with { Endpoint = chat.Address }, "responses");
        await Reject(chat with { Temperature = double.NaN }, "температура");
        await Reject(chat with { MaxTokens = -1 }, "лимит");
        transport.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":{"code":"context_length_exceeded","message":"SECRET"}}""")
        });
        await Reject(chat, "контекст");
        transport.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new Fragmented("data: {\"choices\":[{\"delta\":{\"content\":\"complete\"},\"finish_reason\":\"stop\"}]}\n\n", true))
        });
        Check(await Ask(chat).WaitAsync(TimeSpan.FromSeconds(2)) == "complete", "Stop without DONE or EOF");
        using var cancel = new CancellationTokenSource();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        transport.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new Fragmented("data: {\"choices\":[{\"delta\":{\"content\":\"live\"}}]}\n\n", true))
        });
        var request = AnalysisApi.AskAsync(key, chat, input, cancel.Token, client, s => gate.TrySetResult());
        await gate.Task.WaitAsync(TimeSpan.FromSeconds(4));
        Check(!request.IsCompleted, "SSE callback before EOF");
        cancel.Cancel();
        try { await request.WaitAsync(TimeSpan.FromSeconds(2)); throw new Exception("Expected stream cancellation"); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Console.WriteLine("SSE, context, provider settings, refusal, interruption and cancellation passed.");
    }

    private sealed class Fragmented(string text, bool stall = false) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (stall && Position == Length) await Task.Delay(Timeout.Infinite, token);
            return await base.ReadAsync(buffer[..1], token);
        }
    }
}
