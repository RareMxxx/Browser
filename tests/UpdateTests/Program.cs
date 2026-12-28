using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using L1Browser;
using static L1Browser.ReleaseUpdater;

internal static partial class Program
{
    internal static string Root = null!;
    private static readonly byte[] Payload = "L1 test package"u8.ToArray();
    internal const string Latest = "https://api.github.com/repos/RareMxxx/Browser/releases/latest";

    [STAThread]
    private static int Main(string[] args)
    {
        Root = Directory.CreateTempSubdirectory("L1-update-tests-").FullName;
        Environment.SetEnvironmentVariable("L1BROWSER_DATA", Path.Combine(Root, "Data"));
        Console.WriteLine($"Isolated test root: {Root}");
        return Run(args);
    }

    private static int Run(string[] args)
    {
        Check(App.DataFolder == Path.Combine(Root, "Data"), "Unsafe profile");
        Directory.CreateDirectory(App.DataFolder);
        if (args is ["--ui"] or ["--ui-live"]) return Ui.RunTests(args[0] == "--ui-live");
        if (args is ["--live", var previous]) Packages(previous, null).GetAwaiter().GetResult();
        else if (args is ["--live-running", var portable]) Packages(portable, null, true).GetAwaiter().GetResult();
        else if (args is ["--transition-running", var from, var packages]) Packages(from, packages, true).GetAwaiter().GetResult();
        else if (args is ["--transition", var oldExe, var dist]) Packages(oldExe, dist).GetAwaiter().GetResult();
        else if (args.Length == 0) Offline().GetAwaiter().GetResult();
        else throw new ArgumentException("Expected no arguments, --ui, --live[-running] <previous.exe> or --transition[-running] <previous.exe> <dist>");
        return 0;
    }

    internal static void Check(bool success, string scenario)
    {
        if (!success) throw new Exception(scenario);
    }

    private static async Task Reject(Func<Task> action, string scenario)
    {
        try { await action(); }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or JsonException or KeyNotFoundException) { return; }
        throw new Exception($"Expected rejection: {scenario}");
    }

    internal sealed class Mock : HttpMessageHandler
    {
        internal Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond = null!;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Respond(request, ct);
    }

    internal static object Asset(string name, long id, long size, byte[] hash) =>
        new { name, state = "uploaded", id, size, digest = "sha256:" + Convert.ToHexString(hash) };

    internal static string Json(string tag = "v1.10.0", object[]? assets = null) =>
        JsonSerializer.Serialize(new
        {
            draft = false, prerelease = false, tag_name = tag, published_at = "2026-12-25T23:57:15Z",
            body = "Добавил дополнительные настройки вкладок.\n\nОбновил проверку пакетов и сохранение сеанса.",
            assets = assets ?? [Asset(ExeName, 13, Payload.Length, SHA256.HashData(Payload))]
        });

    internal static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };

    private static async Task Offline()
    {
        var mock = new Mock();
        using var client = new HttpClient(mock);
        var installed = new Version(1, 9, 0);
        string current = Path.Combine(Root, ExeName);
        using var session = new UpdateSession(client, PackageKind.Exe, current, installed);
        string metadata = Json();
        int calls = 0;
        mock.Respond = (request, _) =>
        {
            Check(request.RequestUri!.AbsoluteUri == Latest && request.Headers.Authorization == null &&
                  request.Headers.UserAgent.Count > 0, "Anonymous latest request");
            calls++;
            return Task.FromResult(Reply(metadata));
        };
        await session.CheckAsync();
        Check(calls == 1 && session.Available && session.Release!.Published.Year == 2026 &&
              session.Release.Notes.Contains("настройки") && session.LastCheck != null, "Numeric versions, date and notes");
        using var reopened = new UpdateSession(client, PackageKind.Exe, current, installed);
        Check(reopened.LastCheck?.ToUnixTimeSeconds() == session.LastCheck?.ToUnixTimeSeconds(), "Persistent timestamp");
        foreach (var tag in new[] { "v1.8.99", "1.9.0" })
        {
            metadata = Json(tag);
            await session.CheckAsync();
            Check(!session.Failed && !session.Available && session.Release != null, "No downgrade or reinstall");
            await session.DownloadAsync();
            Check(!session.Ready, "Disabled download");
        }
        foreach (var bad in new[]
        {
            Json("v1.10.0-rc.1"), Json("v1.10.0.0"), Json("v1.10"), Json("v01.10.0"), Json("v999999999999999.0.0"),
            Json().Replace("draft\":false", "draft\":true"), Json().Replace("prerelease\":false", "prerelease\":true"),
            Json().Replace("sha256:", "sha512:"), Json().Replace("uploaded", "open"), "{",
            Json().Replace("L1Browser.exe", "L1Browser.bat"), Json().Replace("2026-", "invalid-"),
            Json(assets: [Asset(ExeName, 1, MaxSize + 1, SHA256.HashData(Payload))]),
            Json(assets: [Asset(ExeName, 1, 1, SHA256.HashData(Payload)), Asset(ExeName, 2, 1, SHA256.HashData(Payload))])
        })
        {
            metadata = bad;
            await session.CheckAsync();
            Check(session.Failed && session.Release == null && !session.Available, "Invalid release " + bad);
        }
        foreach (var (code, expected) in new[] { (0, "интернет"), (401, "отклонил"), (404, "не найден"),
            (403, "лимит"), (429, "лимит"), (503, "недоступен") })
        {
            mock.Respond = (_, _) =>
            {
                if (code == 0) throw new HttpRequestException("RAW_ERROR");
                var reply = new HttpResponseMessage((HttpStatusCode)code);
                if (code == 403) reply.Headers.Add("X-RateLimit-Remaining", "0");
                return Task.FromResult(reply);
            };
            await session.CheckAsync();
            Check(session.Failed && session.Message.Contains(expected) && !session.Message.Contains("RAW_ERROR"), "Network " + code);
        }
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        mock.Respond = async (_, ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new Exception();
        };
        var running = session.CheckAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await session.CheckAsync();
        Check(session.CanCancel && session.Busy, "No duplicate checks");
        session.Cancel();
        await running;
        Check(!session.Busy && !session.Failed && !session.Available, "Cancelled check");

        var synthetic = "test_" + Guid.NewGuid().ToString("N");
        SaveToken(synthetic);
        string tokenFile = Path.Combine(App.DataFolder, "github-token.dpapi");
        Check(HasToken && !Encoding.UTF8.GetString(File.ReadAllBytes(tokenFile)).Contains(synthetic), "DPAPI storage");
        int step = 0;
        mock.Respond = (request, _) =>
        {
            var url = request.RequestUri!;
            bool auth = request.Headers.Authorization?.Parameter == synthetic;
            step++;
            Check(auth == (step is 2 or 3), "Token scope");
            return Task.FromResult(step switch
            {
                1 when url.AbsoluteUri == Latest => new HttpResponseMessage(HttpStatusCode.NotFound),
                2 when url.AbsoluteUri == Latest => Reply(Json()),
                3 when url.AbsoluteUri.EndsWith("/assets/13") && request.Headers.Accept.Single().MediaType == "application/octet-stream" =>
                    new HttpResponseMessage(HttpStatusCode.Found) { Headers = { Location = new Uri("https://release-assets.githubusercontent.com/asset") } },
                4 when url.Host == "release-assets.githubusercontent.com" && request.Headers.Authorization == null =>
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) },
                _ => throw new Exception("Unexpected API request")
            });
        };
        var release = await LatestAsync(client, PackageKind.Exe, default);
        using var output = new MemoryStream();
        await DownloadAsync(client, release, output, null, default);
        Check(step == 4 && output.ToArray().SequenceEqual(Payload), "Authenticated fallback, anonymous CDN");
        int assetCalls = 0;
        mock.Respond = (request, _) =>
        {
            assetCalls++;
            Check(request.RequestUri!.Host == "api.github.com" &&
                request.Headers.Authorization?.Parameter == (assetCalls == 1 ? null : synthetic), "Asset token scope");
            return Task.FromResult(assetCalls == 1 ? new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        };
        output.SetLength(0);
        await DownloadAsync(client, release with { Authenticated = false }, output, null, default);
        Check(assetCalls == 2 && output.ToArray().SequenceEqual(Payload), "Asset limit retries once with saved token");
        SaveToken("");
        Check(!HasToken, "Token removed");
        release = release with { Authenticated = false };
        foreach (var url in new[] { "https://example.org/a", "http://objects.githubusercontent.com/a",
            "https://login@objects.githubusercontent.com/a", "https://objects.githubusercontent.com:8443/a", "/a" })
        {
            mock.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
                { Headers = { Location = new Uri(url, UriKind.RelativeOrAbsolute) } });
            await Reject(() => DownloadAsync(client, release, output, null, default), url);
        }
        foreach (var bytes in new[] { Payload[..^1], new byte[Payload.Length], new byte[Payload.Length + 1] })
        {
            mock.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) });
            await Reject(() => DownloadAsync(client, release, output, null, default), "Length or SHA");
            await Reject(() => CopyVerifiedAsync(new MemoryStream(bytes), release.Package, output, default, default), "Unbounded stream");
        }

        foreach (var (name, marker, extra) in new[] { (ExeName, "1.10.0", false), ("../L1Browser.exe", "1.10.0", false),
            (ExeName, "1.9.0", false), (ExeName, "1.10.0", true) })
        {
            using var zip = new MemoryStream();
            using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, true))
            {
                using (var data = archive.CreateEntry(name).Open()) data.Write(Payload);
                using (var data = archive.CreateEntry("portable.flag").Open()) data.Write(Encoding.ASCII.GetBytes(marker));
                if (extra) archive.CreateEntry("Data/session.json");
            }
            zip.Position = 0;
            using var extracted = new MemoryStream();
            if (name == ExeName && !extra && marker == "1.10.0")
            {
                await UpdatePackage.ExtractAsync(zip, release, extracted, default);
                Check(extracted.ToArray().SequenceEqual(Payload), "Portable output");
                zip.Position = 0;
                var wrong = release with { Executable = release.Executable with { Hash = new byte[32] } };
                await Reject(() => UpdatePackage.ExtractAsync(zip, wrong, output, default), "Inner EXE hash");
            }
            else await Reject(() => UpdatePackage.ExtractAsync(zip, release, extracted, default), "ZIP structure or marker");
        }
        mock.Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        await Reject(() => UpdatePackage.StageAsync(client, release, current, null, default), "Bad version resource");
        Check(!Directory.EnumerateFiles(Root).Any(), "Stage cleanup");
        Console.WriteLine("Passed release policy, public/private API, DPAPI, cancellation, errors, SHA-256 and ZIP rejection tests.");
    }
}
