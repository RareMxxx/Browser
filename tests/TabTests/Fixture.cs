using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace L1Browser;

internal sealed class Fixture : IDisposable
{
    private readonly TcpListener _server = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    public string Site => $"http://127.0.0.1:{((IPEndPoint)_server.LocalEndpoint).Port}";

    public Fixture()
    {
        _server.Start();
        _ = Task.Run(Serve);
    }

    private async Task Serve()
    {
        try
        {
            while (true)
                _ = Respond(await _server.AcceptTcpClientAsync(_stop.Token));
        }
        catch (Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or SocketException) { }
    }

    private static async Task Respond(TcpClient client)
    {
        using (client)
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream);
            string? request = await reader.ReadLineAsync();
            if (request == null) return;
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync())) { }
            string route = request.Split(' ')[1];
            if (route == "/slow") await Task.Delay(750);
            var body = Encoding.UTF8.GetBytes($$"""
                <!doctype html><meta charset=utf-8><title>{{WebUtility.HtmlEncode(route)}}</title>
                <style>body{height:4000px;font:18px sans-serif}main{position:fixed;inset:30px;background:#d7e8eb;padding:15px}</style>
                <main><h1>L1 Browser</h1><input id="field"><br>
                <a id="link" href="/linked">Переход</a>
                <a id="pop" href="/popup" target="_blank">Новая вкладка</a></main>
                """);
            string header = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(header));
            await stream.WriteAsync(body);
        }
        catch (IOException) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _server.Stop();
    }
}
