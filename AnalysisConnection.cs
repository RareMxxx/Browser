using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace L1Browser;

// Separate from BrowserSession. This file must never be included in exported settings.
internal sealed class AnalysisConnection(string dataFolder)
{
    private readonly string _file = Path.Combine(dataFolder, "openai.dpapi");
    private record Credentials(string Key, string Model, bool SupportsImages = false, string Endpoint = "");
    private Credentials? _active;

    internal bool SupportsImages => _active?.SupportsImages == true;
    internal string Endpoint => _active?.Endpoint ?? "";
    internal bool Saved => File.Exists(_file);
    internal bool Connected => _active != null;
    internal string Model => _active?.Model ?? AnalysisApi.DefaultModel;
    internal string Key => _active?.Key ?? throw new InvalidOperationException("Сначала укажите ключ API.");

    private static Credentials Validate(string key, string model, bool supportsImages, string endpoint)
    {
        endpoint = AnalysisApi.ValidateEndpoint(endpoint);
        key = key.Trim();
        model = AnalysisApi.ValidateModel(model);
        if (key.Length is < 10 or > 1024 || key.Any(c => c < 33 || c > 126))
            throw new InvalidOperationException("Проверьте ключ API. В нём не должно быть пробелов и переносов строки.");
        return new(key, model, supportsImages, endpoint);
    }

    internal void Load()
    {
        if (!Saved || Connected) return;
        if (new FileInfo(_file).Length > 16384) throw new CryptographicException();
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(_file), null, DataProtectionScope.CurrentUser);
        try
        {
            var stored = JsonSerializer.Deserialize<Credentials>(plain);
            _active = Validate(stored?.Key ?? "", stored?.Model ?? "", stored?.SupportsImages == true, stored?.Endpoint ?? "");
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void Apply(string key, string model, bool remember, string endpoint = "", bool supportsImages = false)
    {
        if (key.Length == 0 && endpoint.Trim() != Endpoint)
            throw new InvalidOperationException("Для нового адреса введите ключ заново.");
        Save(Validate(key.Length == 0 ? Key : key, model, supportsImages, endpoint), remember);
    }

    private void Save(Credentials credentials, bool remember)
    {
        if (remember)
        {
            Directory.CreateDirectory(dataFolder);
            string temporary = _file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            byte[] plain = JsonSerializer.SerializeToUtf8Bytes(credentials);
            try
            {
                var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(temporary, encrypted);
                File.Move(temporary, _file, overwrite: true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
                try { File.Delete(temporary); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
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
