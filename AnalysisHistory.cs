using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace L1Browser;

internal sealed record SavedChat(string Address, AnalysisTurn[] Turns);

// Opt-in, outside BrowserSession and exports. Only immutable completed snapshots go to the
// worker thread. Neither unsent drafts nor API credentials belong in the archive.
internal sealed class AnalysisHistory(string folder)
{
    private const int Limit = 64 * 1024 * 1024;
    private readonly string _file = Path.Combine(folder, "assistant-history.dpapi");
    private Task<bool> _write = Task.FromResult(true);
    internal bool Exists => File.Exists(_file);

    internal Task<SavedChat[]> ReadAsync() => Task.Run(() =>
    {
        if (new FileInfo(_file).Length > Limit + 4096) throw new InvalidDataException();
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(_file), null, DataProtectionScope.CurrentUser);
        try
        {
            var chats = JsonSerializer.Deserialize<SavedChat[]>(plain) ?? throw new JsonException();
            foreach (var chat in chats)
            {
                if (chat?.Turns is not { Length: > 0 } ||
                    !Uri.TryCreate(chat.Address, UriKind.Absolute, out var address) || address.Scheme != "https")
                    throw new JsonException();
                foreach (var turn in chat.Turns)
                {
                    if (turn?.Input == null || turn.Answer == null) throw new JsonException();
                    turn.Input.Validate();
                }
            }
            return chats;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    });

    internal Task<bool> SaveAsync(SavedChat[]? chats)
    {
        var previous = _write;
        return _write = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            try
            {
                if (chats == null)
                {
                    if (Exists) File.Delete(_file);
                    return true;
                }
                using var buffer = new MemoryStream();
                try
                {
                    using var writer = new Utf8JsonWriter(buffer);
                    writer.WriteStartArray();
                    foreach (var chat in chats)
                    {
                        JsonSerializer.Serialize(writer, chat);
                        if (buffer.Length > Limit) return false;
                    }
                    writer.WriteEndArray();
                    writer.Flush();
                    if (buffer.Length > Limit) return false;
                    AnalysisStorage.Write(_file, buffer.ToArray());
                    return true;
                }
                finally { CryptographicOperations.ZeroMemory(buffer.GetBuffer()); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
            {
                return false;
            }
        });
    }

    // Only during window shutdown. The worker never waits for the UI thread.
    internal void Flush() => _write.GetAwaiter().GetResult();
}
