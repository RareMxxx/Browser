using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace L1Browser;

internal sealed class Loopback : IDisposable
{
    private readonly TcpListener _listener;
    private readonly ConcurrentQueue<string> _requests = new();
    public string Origin { get; }
    public int Count(string request) => _requests.Count(x => x == request);

    public Loopback(int port)
    {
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
            while (await reader.ReadLineAsync() is { Length: > 0 } line)
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = int.Parse(line[15..]);
            if (length > 0 && length < 4096) await reader.ReadBlockAsync(new char[length]);
            _requests.Enqueue($"{method} {path}");
            if (path != "/favicon.ico") Console.WriteLine($"HTTP {method} {path}");
            string status = path == "/redirect" ? "302 Found\r\nLocation: /landing?redirect=1" : "200 OK";
            const string page = """
                <!doctype html><title>Local test</title><a href="/b">B</a>
                <form method="post" action="/submitted"><input name="field" value="local"></form>
                """;
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Type: text/html\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: {page.Length}\r\n\r\n{page}"));
        }
        catch (IOException) { }
    }

    public void Dispose() => _listener.Stop();
}
