using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace L1Browser;

internal enum AnalysisProtocol { Responses, ChatCompletions, DeepSeek }
internal enum TokenParameter { Auto, MaxTokens, MaxCompletionTokens }

internal sealed record AnalysisSettings(
    string Model = AnalysisApi.DefaultModel, bool SupportsImages = false, string Endpoint = "",
    AnalysisProtocol Protocol = AnalysisProtocol.Responses, int MaxTokens = 8192,
    double? Temperature = null, string? Effort = null, TokenParameter TokenField = TokenParameter.Auto)
{
    internal string Address => Endpoint.Length > 0 ? Endpoint : Protocol switch
    {
        AnalysisProtocol.DeepSeek => AnalysisApi.DeepSeekEndpoint,
        AnalysisProtocol.ChatCompletions => "https://api.openai.com/v1/chat/completions",
        _ => "https://api.openai.com/v1/responses"
    };

    internal bool UsesReasoning => Effort is not (null or "none") ||
        Protocol == AnalysisProtocol.DeepSeek && Effort != "none" ||
        Model.StartsWith("o1", StringComparison.OrdinalIgnoreCase) ||
        Model.StartsWith("o3", StringComparison.OrdinalIgnoreCase) ||
        Model.StartsWith("o4", StringComparison.OrdinalIgnoreCase) ||
        Model.StartsWith("gpt-5", StringComparison.OrdinalIgnoreCase) ||
        Model.StartsWith("gpt-6", StringComparison.OrdinalIgnoreCase) ||
        Model.Contains("reasoner", StringComparison.OrdinalIgnoreCase);

    internal AnalysisSettings Validate()
    {
        if (!Enum.IsDefined(Protocol) || !Enum.IsDefined(TokenField))
            throw new InvalidOperationException("Выберите формат API и параметр лимита.");
        if (MaxTokens is < 1 or > 131072)
            throw new InvalidOperationException("Лимит ответа должен быть от 1 до 131 072 токенов.");
        if (Temperature is double t && (!double.IsFinite(t) || t < 0 || t > 2))
            throw new InvalidOperationException("Температура должна быть от 0 до 2.");
        if (Effort is not (null or "none" or "low" or "medium" or "high" or "max" or "xhigh" or "minimal") ||
            Protocol != AnalysisProtocol.DeepSeek && Effort == "max")
            throw new InvalidOperationException("Проверьте режим рассуждения модели.");
        return this with { Model = AnalysisApi.ValidateModel(Model ?? ""),
            Endpoint = AnalysisApi.ValidateEndpoint(Endpoint ?? "", Protocol) };
    }
}

// Separate from BrowserSession. This file must never be included in exported settings.
internal sealed class AnalysisConnection(string dataFolder)
{
    private readonly string _file = Path.Combine(dataFolder, "openai.dpapi");
    private sealed record Credentials(string Key, AnalysisSettings Settings)
    {
        public override string ToString() => nameof(Credentials);
    }
    private sealed record Legacy(string Key, string Model, bool SupportsImages = false, string Endpoint = "")
    {
        public override string ToString() => nameof(Legacy);
    }
    private Credentials? _active;
    internal AnalysisSettings Settings => _active?.Settings ?? new();
    internal bool SupportsImages => Settings.SupportsImages;
    internal string Endpoint => Settings.Endpoint;
    internal bool Saved => File.Exists(_file);
    internal bool Connected => _active != null;
    internal string Model => Settings.Model;
    internal string Key => _active?.Key ?? throw new InvalidOperationException("Сначала укажите ключ API.");

    internal string ResolveKey(string key, AnalysisSettings settings)
    {
        if (key.Length == 0 && settings.Address != Settings.Address)
            throw new InvalidOperationException("Для нового адреса введите ключ заново.");
        return AnalysisApi.ValidateKey(key.Length == 0 ? Key : key.Trim());
    }

    internal void Load()
    {
        if (!Saved || Connected) return;
        if (new FileInfo(_file).Length > 16384) throw new CryptographicException();
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(_file), null, DataProtectionScope.CurrentUser);
        try
        {
            using var json = JsonDocument.Parse(plain);
            if (json.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();
            Credentials stored;
            if (json.RootElement.TryGetProperty(nameof(Settings), out _))
                stored = JsonSerializer.Deserialize<Credentials>(plain) ?? throw new JsonException();
            else
            {
                // Only 1.3.x inferred the wire format from the address.
                var old = JsonSerializer.Deserialize<Legacy>(plain) ?? throw new JsonException();
                string address = old.Endpoint?.Trim() ?? "";
                var protocol = address switch
                {
                    "" => AnalysisProtocol.Responses,
                    AnalysisApi.DeepSeekEndpoint => AnalysisProtocol.DeepSeek,
                    _ => AnalysisProtocol.ChatCompletions
                };
                stored = new(old.Key, new(old.Model, old.SupportsImages, address, protocol, 4096));
            }
            _active = new(AnalysisApi.ValidateKey(stored.Key ?? ""),
                stored.Settings?.Validate() ?? throw new JsonException());
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void Apply(string key, AnalysisSettings settings, bool remember)
    {
        settings = settings.Validate();
        var credentials = new Credentials(ResolveKey(key, settings), settings);
        if (remember) AnalysisStorage.Write(_file, JsonSerializer.SerializeToUtf8Bytes(credentials));
        else RemoveSaved();
        _active = credentials;
    }

    private void RemoveSaved()
    {
        try { File.Delete(_file); }
        catch (DirectoryNotFoundException) { }
    }

    internal void Forget()
    {
        RemoveSaved();
        _active = null;
    }
}

internal static class AnalysisStorage
{
    internal static void Write(string file, byte[] plain)
    {
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(temporary, encrypted);
            File.Move(temporary, file, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
