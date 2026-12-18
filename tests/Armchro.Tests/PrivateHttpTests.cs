using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Armchro.Core.Net;

namespace Armchro.Tests;

/// <summary>Area 7/8: Armchro's own HTTP requests never carry cookies a server set earlier.</summary>
public sealed class PrivateHttpTests
{
    [Fact]
    public async Task DefaultHttpClient_ResendsCookies_WhichIsWhy02SharedSuggestionClientCouldLinkProfiles()
    {
        using var server = new CookieServer();
        using var old = new HttpClient(); // 0.2.0: one static client like this served every profile
        await old.GetStringAsync(server.Url);
        await old.GetStringAsync(server.Url);
        Assert.NotNull(server.CookiesReceived.Last()); // the server recognised the second request
    }

    [Fact]
    public async Task PrivateClient_NeverSendsCookiesBack()
    {
        using var server = new CookieServer();
        using var profileA = PrivateHttp.Create(TimeSpan.FromSeconds(5));
        using var profileB = PrivateHttp.Create(TimeSpan.FromSeconds(5));
        await profileA.GetStringAsync(server.Url);
        await profileA.GetStringAsync(server.Url);
        await profileB.GetStringAsync(server.Url);
        Assert.All(server.CookiesReceived, Assert.Null);
        Assert.DoesNotContain("/0.", profileA.DefaultRequestHeaders.UserAgent.ToString());
    }

    /// <summary>Minimal HTTP/1.1 server on a raw socket: sets a tracking cookie and records the Cookie header it gets.</summary>
    private sealed class CookieServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();

        public CookieServer()
        {
            _listener.Start();
            _ = Task.Run(AcceptLoop);
        }

        public string Url => $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/suggest";

        public ConcurrentQueue<string?> CookiesReceived { get; } = new();

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    return;
                }

                _ = Task.Run(() => Serve(client));
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                var stream = client.GetStream();
                var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                while (true)
                {
                    var requestLine = await reader.ReadLineAsync();
                    if (string.IsNullOrEmpty(requestLine))
                    {
                        return;
                    }

                    string? cookie = null;
                    string? line;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                    {
                        if (line.StartsWith("Cookie:", StringComparison.OrdinalIgnoreCase))
                        {
                            cookie = line[7..].Trim();
                        }
                    }

                    CookiesReceived.Enqueue(cookie);
                    var body = "[\"q\",[]]";
                    var response = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nSet-Cookie: tracker={Guid.NewGuid():N}; Max-Age=86400; Path=/\r\nContent-Length: {body.Length}\r\n\r\n{body}";
                    var bytes = Encoding.ASCII.GetBytes(response);
                    await stream.WriteAsync(bytes);
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
        }
    }
}
