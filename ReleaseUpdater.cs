using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace L1Browser;

internal static class ReleaseUpdater
{
    private const string Api = "https://api.github.com/repos/RareMxxx/Browser/releases/";
    private const long MaxSize = 512L * 1024 * 1024;
    private static readonly string TokenPath = Path.Combine(App.DataFolder, "github-token.dpapi");
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { MaxResponseContentBufferSize = 2 * 1024 * 1024 };

    internal static string VersionText { get; } = Assembly.GetEntryAssembly()!.GetName().Version!.ToString(3);
    internal static bool HasToken => File.Exists(TokenPath);
    private static bool _checking;
    private static string? _pending;

    internal static void SaveToken(string value)
    {
        value = value.Trim();
        if (value.Length == 0) { File.Delete(TokenPath); return; }
        ValidateToken(value);
        Directory.CreateDirectory(App.DataFolder);
        byte[] raw = Encoding.UTF8.GetBytes(value);
        string temporary = TokenPath + "." + Guid.NewGuid().ToString("N");
        try
        {
            var data = ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);
            File.WriteAllBytes(temporary, data);
            File.Move(temporary, TokenPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(raw);
            Cleanup(temporary);
        }
    }

    private static void ValidateToken(string token)
    {
        if (token.Length is 0 or > 2048 || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new ArgumentException("Проверьте формат токена GitHub.");
    }

    private static string ReadToken()
    {
        if (new FileInfo(TokenPath).Length > 16384) throw new CryptographicException();
        var raw = ProtectedData.Unprotect(File.ReadAllBytes(TokenPath), null, DataProtectionScope.CurrentUser);
        try
        {
            string value = Encoding.UTF8.GetString(raw);
            ValidateToken(value);
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    internal static async Task<string> CheckAsync(Window owner, bool automatic)
    {
        if (_pending != null) return _pending;
        if (_checking) return "Проверка уже выполняется.";
        if (!HasToken) return "Для закрытого репозитория укажите токен GitHub с правом чтения содержимого.";
        if (!owner.IsVisible) return "Проверка отменена.";
        _checking = true;
        using var cancel = new CancellationTokenSource();
        void Closed(object? sender, EventArgs e) => cancel.Cancel();
        owner.Closed += Closed;
        string? staged = null;
        try
        {
            string token = ReadToken();
            bool msi = App.Installed;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var update = await LatestAsync(Client, token, msi, timeout.Token);
            if (update == null) return $"Установлена актуальная версия {VersionText}.";
            if (!owner.IsVisible || cancel.IsCancellationRequested) return "Проверка отменена.";
            string question = msi
                ? "Скачать обновление, запустить установщик и закрыть браузер? Сохраните данные в открытых формах."
                : "Скачать обновление и заменить файл программы? Новая версия заработает после перезапуска.";
            if (MessageBox.Show(owner, $"Доступен L1 Browser {update.Version}.\n\n{question}",
                automatic ? "Новая версия L1 Browser" : "Обновление L1 Browser", MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                return $"Доступна версия {update.Version}. Обновление отложено.";

            var current = Environment.ProcessPath!;
            if (!msi && !Path.GetFileName(current).Equals("L1Browser.exe", StringComparison.OrdinalIgnoreCase))
                return "Для обновления запустите L1Browser.exe.";
            var folder = msi ? Path.Combine(App.DataFolder, "Updates") : Path.GetDirectoryName(current)!;
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, $"L1Browser-{update.Version}-{Guid.NewGuid():N}" + (msi ? ".msi" : ".tmp"));
            cancel.CancelAfter(TimeSpan.FromMinutes(8));
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                staged = path;
                await DownloadAsync(Client, token, update, file, cancel.Token);
            }
            if (cancel.IsCancellationRequested || !owner.IsVisible) return "Обновление отменено.";
            if (msi)
            {
                var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"))
                {
                    UseShellExecute = false,
                    ArgumentList = { "/i", path }
                };
                using var installer = Process.Start(start) ?? throw new Win32Exception();
                staged = null;
                Application.Current.MainWindow?.Close();
                return "Установщик запущен.";
            }
            var info = FileVersionInfo.GetVersionInfo(path);
            if (new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart) != update.Version)
                throw new InvalidDataException();
            ReplaceExecutable(current, path);
            staged = null;
            _pending = $"Версия {update.Version} готова. Перезапустите браузер.";
            if (automatic && owner.IsVisible) MessageBox.Show(owner, _pending, "L1 Browser");
            return _pending;
        }
        catch (OperationCanceledException)
        {
            return owner.IsVisible ? "Время ожидания обновления истекло." : "Обновление отменено.";
        }
        catch (HttpRequestException ex)
        {
            return ex.StatusCode switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "GitHub отклонил запрос. Проверьте токен и права на репозиторий.",
                HttpStatusCode.NotFound => "Релиз не найден или нет доступа к репозиторию.",
                _ => "Не удалось загрузить обновление с GitHub."
            };
        }
        catch (CryptographicException) { return "Не удалось прочитать токен. Сохраните его заново в этом профиле Windows."; }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or KeyNotFoundException or FormatException)
        {
            return "Проверка релиза не пройдена. Обновление отклонено.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
                                   InvalidOperationException or ArgumentException or NotSupportedException or COMException)
        {
            return "Не удалось обновить приложение. Проверьте права на папку и свободное место.";
        }
        finally
        {
            owner.Closed -= Closed;
            _checking = false;
            if (staged != null) Cleanup(staged);
        }
    }

    private static HttpRequestMessage Request(string path, string token, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
        request.Headers.UserAgent.ParseAdd("L1Browser/" + VersionText);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new(accept));
        return request;
    }

    internal sealed record Asset(Version Version, long Id, long Size, byte[] Hash);

    internal static async Task<Asset?> LatestAsync(HttpClient client, string token, bool msi, CancellationToken ct)
    {
        using var request = Request("latest", token, "application/vnd.github+json");
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var data = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        var release = data.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            return null;
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (tag.StartsWith('v')) tag = tag[1..];
        if (!Version.TryParse(tag, out var version) || version.Build < 0 || version.Revision >= 0 ||
            tag != version.ToString(3) || version <= Version.Parse(VersionText)) return null;
        string name = msi ? "L1Browser-x64.msi" : "L1Browser.exe";
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name || asset.GetProperty("state").GetString() != "uploaded") continue;
            long id = asset.GetProperty("id").GetInt64();
            long size = asset.GetProperty("size").GetInt64();
            string digest = asset.GetProperty("digest").GetString() ?? "";
            if (id <= 0 || size is <= 0 or > MaxSize || digest.Length != 71 || !digest.StartsWith("sha256:", StringComparison.Ordinal))
                throw new InvalidDataException();
            return new Asset(version, id, size, Convert.FromHexString(digest.AsSpan(7)));
        }
        throw new InvalidDataException();
    }

    internal static async Task DownloadAsync(HttpClient client, string token, Asset asset, Stream output, CancellationToken ct)
    {
        // Never follow a caller-supplied asset URL. Authenticate only the fixed GitHub API request.
        using var request = Request($"assets/{asset.Id}", token, "application/octet-stream");
        using var first = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (first.StatusCode == HttpStatusCode.Found)
        {
            var url = first.Headers.Location;
            if (url is not { IsAbsoluteUri: true } || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort ||
                url.UserInfo.Length != 0 || url.Host is not ("release-assets.githubusercontent.com" or
                    "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                throw new InvalidDataException();
            using var redirected = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            await CopyVerified(redirected, asset, output, ct).ConfigureAwait(false);
        }
        else await CopyVerified(first, asset, output, ct).ConfigureAwait(false);
    }

    private static async Task CopyVerified(HttpResponseMessage response, Asset asset, Stream output, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.OK ||
            response.Content.Headers.ContentLength is long length && length != asset.Size)
            throw new InvalidDataException();
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long received = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            received += read;
            if (received > asset.Size) throw new InvalidDataException();
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        if (received != asset.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), asset.Hash))
            throw new InvalidDataException();
    }

    internal static void ReplaceExecutable(string current, string verified)
    {
        string backup = current + "." + Guid.NewGuid().ToString("N") + ".bak";
        File.Move(current, backup);
        try { File.Move(verified, current); }
        catch
        {
            File.Move(backup, current);
            throw;
        }
    }

    private static void Cleanup(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
