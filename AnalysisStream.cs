using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace L1Browser;

internal static partial class AnalysisApi
{
    // One instance per request. Never surface provider error text, chain of thought or tool data.
    private sealed class AnswerReader(AnalysisProtocol protocol, Action<string>? delta, Action? reasoning)
    {
        private const int MaxAnswer = 512 * 1024;
        private const int MaxEvent = 4 * 1024 * 1024;
        private const string Refusal = "Модель отказалась отвечать на этот вопрос.";
        private const string Length = "Ответ не завершён. Увеличьте лимит токенов или сократите запрос.";
        private readonly StringBuilder _answer = new();
        private readonly StringBuilder _data = new();
        private string _event = "";
        private bool _thought;
        private bool _finished;
        private string? _finalText;

        internal async Task<string> ReadAsync(HttpContent content, CancellationTokenSource idle)
        {
            var ct = idle.Token;
            using var stream = await content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 8192);
            var buffer = new char[8192];
            var line = new StringBuilder();
            bool previousCr = false;
            bool? json = null;
            int total = 0;
            while (!_finished)
            {
                ct.ThrowIfCancellationRequested();
                idle.CancelAfter(TimeSpan.FromSeconds(120));
                int n = await reader.ReadAsync(buffer.AsMemory(), ct).AsTask().WaitAsync(ct);
                if (n == 0) break;
                if ((total += n) > 32 * 1024 * 1024) throw new AnalysisException(TooLarge);
                for (int i = 0; i < n && !_finished; i++)
                {
                    char c = buffer[i];
                    if (json == null)
                    {
                        if (c == '\uFEFF' || char.IsWhiteSpace(c)) continue;
                        // Some gateways ignore stream=true, others label SSE as application/json.
                        json = c is '{' or '[';
                    }
                    if (json == false && c is '\r' or '\n')
                    {
                        if (!previousCr || c != '\n') Line(line.ToString());
                        previousCr = c == '\r';
                        line.Clear();
                        continue;
                    }
                    previousCr = false;
                    if (line.Length >= MaxEvent) throw new AnalysisException(TooLarge);
                    line.Append(c);
                }
            }
            if (json == true)
            {
                using var doc = JsonDocument.Parse(line.ToString());
                if (protocol == AnalysisProtocol.Responses) Complete(doc.RootElement, false);
                else Chat(doc.RootElement, false);
            }
            else if (!_finished)
            {
                if (line.Length > 0) Line(line.ToString());
                if (!_finished) Dispatch();
            }
            if (!_finished)
                throw new AnalysisException("Поток ответа прерван до завершения. Проверьте сеть и повторите запрос.");
            string answer = (_finalText ?? _answer.ToString()).Trim();
            if (answer.Length == 0)
                throw new AnalysisException(_thought ? "Модель не успела дать итоговый ответ. Увеличьте лимит токенов." : InvalidResponse);
            return answer;
        }

        private void Line(string line)
        {
            if (line.Length == 0) { Dispatch(); return; }
            if (line.StartsWith(':')) return;
            int colon = line.IndexOf(':');
            string field = colon < 0 ? line : line[..colon];
            int start = colon < 0 ? line.Length : colon + 1;
            if (start < line.Length && line[start] == ' ') start++;
            if (field == "event") _event = line[start..];
            if (field != "data") return;
            if (_data.Length + line.Length - start > MaxEvent) throw new AnalysisException(TooLarge);
            if (_data.Length > 0) _data.Append('\n');
            _data.Append(line.AsSpan(start));
        }

        private void Dispatch()
        {
            var name = _event;
            _event = "";
            if (_data.Length == 0) return;
            var payload = _data.ToString().Trim();
            _data.Clear();
            if (name == "ping" || payload.Length == 0) return;
            if (payload == "[DONE]") { _finished = true; return; }
            using var doc = JsonDocument.Parse(payload);
            var root = doc.RootElement;
            if (name == "error" || Field(root, "type") == "error" ||
                Property(root, "error").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
                throw Failure(root);
            if (protocol == AnalysisProtocol.Responses) Responses(root, Field(root, "type") ?? name);
            else Chat(root, true);
        }

        private static AnalysisException Failure(JsonElement root) =>
            new(KnownError(Property(root, "error")) ?? KnownError(root)
                ?? "API сообщило об ошибке генерации. Проверьте модель, параметры и доступность сервиса.");

        private void Append(string? text)
        {
            if (string.IsNullOrEmpty(text)) return;
            if (_answer.Length + text.Length > MaxAnswer) throw new AnalysisException(TooLarge);
            _answer.Append(text);
            delta?.Invoke(text);
        }

        private void Thinking()
        {
            if (_thought) return;
            _thought = true;
            reasoning?.Invoke();
        }

        private void Responses(JsonElement root, string type)
        {
            switch (type)
            {
                case "response.output_text.delta":
                    Append(Field(root, "delta"));
                    break;
                case "response.output_text.done":
                    if (_answer.Length == 0) Append(Field(root, "text"));
                    break;
                case "response.refusal.delta":
                case "response.refusal.done":
                    throw new AnalysisException(Refusal);
                case "response.completed":
                    Complete(Property(root, "response"), true);
                    break;
                case "response.incomplete":
                    throw Incomplete(Property(root, "response"));
                case "response.failed":
                case "response.cancelled":
                    throw Failure(Property(root, "response"));
                case "response.output_item.added" when Field(Property(root, "item"), "type") == "reasoning":
                case "response.reasoning_text.delta":
                case "response.reasoning_summary_text.delta":
                    Thinking();
                    break;
            }
        }

        private static AnalysisException Incomplete(JsonElement response) =>
            new(Field(Property(response, "incomplete_details"), "reason") == "content_filter" ? Refusal : Length);

        private void Complete(JsonElement root, bool streamed)
        {
            var status = Field(root, "status");
            if (status == "incomplete") throw Incomplete(root);
            if (status == "failed" || Property(root, "error").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                throw Failure(root);
            if (status != "completed" && (!streamed || status != null)) throw new AnalysisException(InvalidResponse);

            var paragraphs = new List<string>();
            var output = Property(root, "output");
            if (output.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in output.EnumerateArray())
                {
                    if (Field(item, "type") != "message" || Field(item, "role") != "assistant") continue;
                    var content = Property(item, "content");
                    if (content.ValueKind != JsonValueKind.Array) continue;
                    foreach (var part in content.EnumerateArray())
                    {
                        if (Field(part, "type") == "refusal") throw new AnalysisException(Refusal);
                        if (Field(part, "type") == "output_text" && Field(part, "text") is { } text &&
                            !string.IsNullOrWhiteSpace(text)) paragraphs.Add(text);
                    }
                }
            }
            if (paragraphs.Count > 0)
            {
                // Completed snapshots repeat the same text. Never append them to the live deltas.
                _finalText = string.Join("\n\n", paragraphs);
                if (_finalText.Length > MaxAnswer) throw new AnalysisException(TooLarge);
                if (_answer.Length == 0) Append(_finalText);
            }
            _finished = true;
        }

        private void Chat(JsonElement root, bool streamed)
        {
            if (Property(root, "error").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                throw Failure(root);
            var choices = Property(root, "choices");
            if (choices.ValueKind != JsonValueKind.Array) throw new AnalysisException(InvalidResponse);
            if (choices.GetArrayLength() == 0 && streamed) return; // Usage-only frame.
            if (choices.GetArrayLength() == 0) throw new AnalysisException(InvalidResponse);
            var choice = choices[0];
            if (Property(choice, "index") is { ValueKind: JsonValueKind.Number } index && index.GetInt32() != 0) return;
            var message = Property(choice, streamed ? "delta" : "message");
            if (!streamed && Field(message, "role") != "assistant") throw new AnalysisException(InvalidResponse);
            if (Field(message, "reasoning_content") != null || Field(message, "reasoning") != null) Thinking();
            if (Field(message, "refusal") != null) throw new AnalysisException(Refusal);
            var content = Property(message, "content");
            if (content.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in content.EnumerateArray())
                    if (Field(part, "type") == "text") Append(Field(part, "text"));
            }
            else Append(Field(message, "content"));
            switch (Field(choice, "finish_reason"))
            {
                case null when streamed: break;
                case "stop": _finished = true; break; // Some providers keep the connection open after this frame.
                case "length": throw new AnalysisException(Length);
                case "content_filter": throw new AnalysisException(Refusal);
                case "tool_calls" or "function_call":
                    throw new AnalysisException("Модель запросила недоступный инструмент. Выберите текстовую модель.");
                case "insufficient_system_resource":
                    throw new AnalysisException("Сервису не хватило ресурсов для ответа. Повторите позже.");
                default: throw new AnalysisException(InvalidResponse);
            }
        }
    }
}
