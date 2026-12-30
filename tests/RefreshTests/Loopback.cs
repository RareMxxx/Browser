using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace L1Browser;

internal sealed class Loopback : IDisposable
{
    private readonly TcpListener _listener;
    public TaskCompletionSource ContinueRedirect { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentQueue<(string Request, bool SignedIn, long Time)> _visits = new();
    private readonly bool _restart;
    private const string Cookie = "local_test=sample";
    public bool FirstSignedIn(string request) => _visits.First(x => x.Request == request).SignedIn;
    public long LastVisit(string request) => _visits.Last(x => x.Request == request).Time;
    public string Origin { get; }
    public int Count(string request) => _visits.Count(x => x.Request == request);

    public Loopback(int port)
    {
        _restart = port != 0;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Origin = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _ = Task.Run(Listen);
    }

    private async Task Listen()
    {
        try
        {
            while (true) _ = Respond(await _listener.AcceptTcpClientAsync());
        }
        catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
    }

    private async Task Respond(TcpClient client)
    {
        using (client)
        try
        {
            var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            if ((await reader.ReadLineAsync())?.Split(' ') is not [var method, var path, _]) return;
            int length = 0;
            bool signedIn = false;
            while (await reader.ReadLineAsync() is { Length: > 0 } line)
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line[15..]);
                if (line.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
                    signedIn = line[7..].Split(';', StringSplitOptions.TrimEntries).Contains(Cookie);
            }
            if (length > 0 && length < 4096) await reader.ReadBlockAsync(new char[length]);
            _visits.Enqueue(($"{method} {path}", signedIn, Environment.TickCount64));
            if (path != "/favicon.ico") Console.WriteLine($"HTTP {method} {path}");
            string status = path == "/redirect" ? "302 Found\r\nLocation: /landing?redirect=1" : "200 OK";
            if (path == "/pending")
            {
                if (!_restart) await Task.WhenAny(ContinueRedirect.Task, Task.Delay(10000));
                status = "302 Found\r\nLocation: /next";
            }
            if (!_restart && path == "/a" && !signedIn)
                status += $"\r\nSet-Cookie: {Cookie}; Path=/; Max-Age=3600; HttpOnly; SameSite=Lax";
            if (path == "/submitted" && !signedIn) status = "401 Unauthorized";
            string page = """
                <!doctype html><title>Local test</title><a href="/b">B</a>
                <form method="post" action="/submitted"><input id="draft" name="field" value="local"></form>
                <script>
                  window.keys = {down:0,up:0,inputs:0};
                  for (const [name, counter] of [['keydown','down'], ['keyup','up'], ['input','inputs']]) {
                    document.addEventListener(name, () => {
                      keys[counter]++;
                      sessionStorage.keyEvents = (+sessionStorage.keyEvents || 0) + 1;
                    });
                  }
                </script>
                """;
            if (signedIn) page += "<span id='signed-in'>Local session</span>";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Type: text/html\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: {page.Length}\r\n\r\n{page}"));
        }
        catch (IOException) { }
    }

    public void Dispose() => _listener.Stop();
}
