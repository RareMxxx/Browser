using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace L1Browser;

// Separate from BrowserSession. This file must never be included in exported settings.
internal sealed class AnalysisConnection(string dataFolder)
{
    private readonly string _file = Path.Combine(dataFolder, "openai.dpapi");
    private record Credentials(string Key, string Model);
    private Credentials? _active;

    internal bool Saved => File.Exists(_file);
    internal bool Connected => _active != null;
    internal string Model => _active?.Model ?? AnalysisApi.DefaultModel;
    internal string Key => _active?.Key ?? throw new InvalidOperationException("Сначала укажите ключ OpenAI.");

    private static Credentials Validate(string key, string model)
    {
        key = key.Trim();
        model = model.Trim();
        if (key.Length is < 10 or > 1024 || key.Any(c => c < 33 || c > 126))
            throw new InvalidOperationException("Проверьте ключ OpenAI. В нём не должно быть пробелов и переносов строки.");
        if (model.Length is 0 or > 100 || model.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_' or ':')))
            throw new InvalidOperationException("Введите идентификатор модели, например " + AnalysisApi.DefaultModel + ".");
        return new(key, model);
    }

    internal void Load()
    {
        if (!Saved || Connected) return;
        if (new FileInfo(_file).Length > 16384) throw new CryptographicException();
        var plain = ProtectedData.Unprotect(File.ReadAllBytes(_file), null, DataProtectionScope.CurrentUser);
        try
        {
            var stored = JsonSerializer.Deserialize<Credentials>(plain);
            _active = Validate(stored?.Key ?? "", stored?.Model ?? "");
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void Apply(string key, string model, bool remember)
    {
        var credentials = Validate(key.Length == 0 ? Key : key, model);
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
        else if (Saved) File.Delete(_file);
        _active = credentials;
    }

    internal void Forget()
    {
        _active = null;
        if (Saved) File.Delete(_file);
    }
}
