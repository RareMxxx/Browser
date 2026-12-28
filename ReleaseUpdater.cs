using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("UpdateTests")]

namespace L1Browser;

internal enum PackageKind { Exe, Portable, Msi }

internal sealed record ReleaseAsset(long Id, long Size, byte[] Hash);

internal sealed record BrowserRelease(Version Version, DateTimeOffset Published, string Notes,
    PackageKind Kind, ReleaseAsset Package, ReleaseAsset Executable, bool Authenticated);

internal static class ReleaseUpdater
{
    private const string Api = "https://api.github.com/repos/RareMxxx/Browser/releases/";
    internal const long MaxSize = 512L * 1024 * 1024;
    internal const string ExeName = "L1Browser.exe";
    internal const string MsiName = "L1Browser-x64.msi";
    internal const string PortableName = "L1Browser-portable-x64.zip";
    private static string TokenPath => Path.Combine(App.DataFolder, "github-token.dpapi");
    internal static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false
    }) { MaxResponseContentBufferSize = 2 * 1024 * 1024 };

    internal static string VersionText { get; } = typeof(App).Assembly.GetName().Version!.ToString(3);
    internal static PackageKind Kind => App.Portable ? PackageKind.Portable : App.Installed ? PackageKind.Msi : PackageKind.Exe;
    internal static bool HasToken => File.Exists(TokenPath);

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
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write)) file.Write(data);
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

    private static HttpRequestMessage Request(string path, bool authenticated, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, Api + path);
        request.Headers.UserAgent.ParseAdd("L1Browser/" + VersionText);
        if (authenticated) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ReadToken());
        request.Headers.Accept.Add(new(accept));
        return request;
    }

    internal static async Task<BrowserRelease> LatestAsync(HttpClient client, PackageKind kind, CancellationToken ct)
    {
        // A public release must still work with an expired or unreadable token from an older profile.
        using var request = Request("latest", false, "application/vnd.github+json");
        using var response = await client.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode is (HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or
            HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) && HasToken)
        {
            using var retry = Request("latest", true, "application/vnd.github+json");
            using var result = await client.SendAsync(retry, ct).ConfigureAwait(false);
            return await ParseAsync(result, kind, true, ct).ConfigureAwait(false);
        }
        return await ParseAsync(response, kind, false, ct).ConfigureAwait(false);
    }

    private static void RequireSuccess(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Forbidden &&
            (response.Headers.RetryAfter != null ||
             response.Headers.TryGetValues("X-RateLimit-Remaining", out var remaining) && remaining.Contains("0")))
            throw new HttpRequestException(null, null, HttpStatusCode.TooManyRequests);
        response.EnsureSuccessStatusCode();
        if (response.StatusCode != HttpStatusCode.OK) throw new InvalidDataException();
    }

    private static async Task<BrowserRelease> ParseAsync(HttpResponseMessage response, PackageKind kind,
        bool authenticated, CancellationToken ct)
    {
        RequireSuccess(response);
        using var data = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
        var release = data.RootElement;
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            throw new InvalidDataException();
        string tag = release.GetProperty("tag_name").GetString() ?? "";
        if (tag.StartsWith('v')) tag = tag[1..];
        if (!Version.TryParse(tag, out var version) || version.Build < 0 || version.Revision >= 0 ||
            tag != version.ToString(3)) throw new InvalidDataException();

        var published = release.GetProperty("published_at").GetDateTimeOffset();
        string notes = release.GetProperty("body").GetString()?.Trim() ?? "";
        if (notes.Length > 128 * 1024) throw new InvalidDataException();
        var assets = release.GetProperty("assets");
        ReleaseAsset Find(string name)
        {
            ReleaseAsset? found = null;
            foreach (var asset in assets.EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != name) continue;
                if (found != null || asset.GetProperty("state").GetString() != "uploaded") throw new InvalidDataException();
                long id = asset.GetProperty("id").GetInt64();
                long size = asset.GetProperty("size").GetInt64();
                string digest = asset.GetProperty("digest").GetString() ?? "";
                if (id <= 0 || size is <= 0 or > MaxSize || digest.Length != 71 ||
                    !digest.StartsWith("sha256:", StringComparison.Ordinal)) throw new InvalidDataException();
                found = new(id, size, Convert.FromHexString(digest.AsSpan(7)));
            }
            return found ?? throw new InvalidDataException();
        }
        var package = Find(kind switch { PackageKind.Portable => PortableName, PackageKind.Msi => MsiName, _ => ExeName });
        return new(version, published, notes, kind, package, kind == PackageKind.Portable ? Find(ExeName) : package, authenticated);
    }

    internal static async Task DownloadAsync(HttpClient client, BrowserRelease release, Stream output,
        IProgress<long>? progress, CancellationToken ct)
    {
        var asset = release.Package;
        using var request = Request($"assets/{asset.Id}", release.Authenticated, "application/octet-stream");
        using var first = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!release.Authenticated && HasToken && first.StatusCode is (HttpStatusCode.Forbidden or
            HttpStatusCode.TooManyRequests or HttpStatusCode.Unauthorized or HttpStatusCode.NotFound))
        {
            // A rate limit may be reached after the public metadata request succeeded.
            await DownloadAsync(client, release with { Authenticated = true }, output, progress, ct).ConfigureAwait(false);
            return;
        }
        if (first.StatusCode == HttpStatusCode.Found)
        {
            // No authentication headers or cookies on the CDN request.
            var url = first.Headers.Location;
            if (url is not { IsAbsoluteUri: true } || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort ||
                url.UserInfo.Length != 0 || url.Host is not ("release-assets.githubusercontent.com" or
                    "objects.githubusercontent.com" or "github-releases.githubusercontent.com"))
                throw new InvalidDataException();
            using var redirected = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            await CopyVerified(redirected, asset, output, progress, ct).ConfigureAwait(false);
        }
        else await CopyVerified(first, asset, output, progress, ct).ConfigureAwait(false);
    }

    private static async Task CopyVerified(HttpResponseMessage response, ReleaseAsset asset, Stream output,
        IProgress<long>? progress, CancellationToken ct)
    {
        RequireSuccess(response);
        if (response.Content.Headers.ContentLength is long length && length != asset.Size)
            throw new InvalidDataException();
        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await CopyVerifiedAsync(input, asset, output, progress, ct).ConfigureAwait(false);
    }

    internal static async Task CopyVerifiedAsync(Stream input, ReleaseAsset asset, Stream output,
        IProgress<long>? progress, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[81920];
        long received = 0, lastReport = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            received += read;
            if (received > asset.Size) throw new InvalidDataException();
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            if (received == asset.Size || Environment.TickCount64 - lastReport >= 80)
            {
                lastReport = Environment.TickCount64;
                progress?.Report(received);
            }
        }
        if (received != asset.Size || !CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), asset.Hash))
            throw new InvalidDataException();
    }

    internal static void Cleanup(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
