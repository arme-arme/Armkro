using System.Collections.Concurrent;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Armchro.E2E.Infrastructure;

public sealed record LoggedRequest(DateTime Time, string Host, string PathAndQuery, string? Cookie, string? Authorization, string? SecGpc, string? Referer, string? Purpose)
{
    /// <summary>The TCP connection the request arrived on (requests sharing one could be linked by the server).</summary>
    public string ConnectionId { get; init; } = string.Empty;

    public string? UserAgent { get; init; }
}

/// <summary>
/// Local web server on 127.0.0.1 that answers for any host name, so "a.localhost" and "b.localhost" are
/// different sites to the browser (Chromium resolves *.localhost to the loopback address). Every request
/// is logged; tests add their own routes with <see cref="Handle"/>.
/// </summary>
public sealed class TestServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, Func<HttpContext, Task>> _routes = new(StringComparer.OrdinalIgnoreCase);

    public TestServer()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        // Some servers send raw UTF-8 in Content-Disposition; allow it so those downloads can be tested.
        builder.WebHost.ConfigureKestrel(o => o.ResponseHeaderEncodingSelector = _ => Encoding.UTF8);
        _app = builder.Build();
        _app.Run(async context =>
        {
            var request = context.Request;
            Requests.Enqueue(new LoggedRequest(DateTime.Now, request.Host.Host, request.Path + request.QueryString,
                request.Headers.Cookie.ToString() is { Length: > 0 } c ? c : null,
                request.Headers.Authorization.ToString() is { Length: > 0 } a ? a : null,
                request.Headers["Sec-GPC"].ToString() is { Length: > 0 } g ? g : null,
                request.Headers.Referer.ToString() is { Length: > 0 } r ? r : null,
                request.Headers["Sec-Purpose"].ToString() is { Length: > 0 } p ? p : null)
            {
                ConnectionId = context.Connection.Id,
                UserAgent = request.Headers.UserAgent.ToString(),
            });
            context.Response.Headers.CacheControl = "no-store";
            if (_routes.TryGetValue(request.Path.Value ?? "/", out var handler))
            {
                await handler(context);
            }
            else if (BuiltIn(context) is { } builtIn)
            {
                await builtIn;
            }
            else
            {
                context.Response.StatusCode = 404;
                await context.Response.WriteAsync("not found");
            }
        });
        _app.StartAsync().GetAwaiter().GetResult();
        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        Port = new Uri(address).Port;
    }

    public int Port { get; }

    public ConcurrentQueue<LoggedRequest> Requests { get; } = new();

    public string Url(string host, string pathAndQuery) => $"http://{host}:{Port}{pathAndQuery}";

    public IEnumerable<LoggedRequest> RequestsTo(string path) => Requests.Where(r => r.PathAndQuery.StartsWith(path, StringComparison.OrdinalIgnoreCase));

    public void Handle(string path, Func<HttpContext, Task> handler) => _routes[path] = handler;

    public void Html(string path, string html) => Handle(path, c =>
    {
        c.Response.ContentType = "text/html; charset=utf-8";
        return c.Response.WriteAsync(html);
    });

    private static Task? BuiltIn(HttpContext c)
    {
        var path = c.Request.Path.Value ?? "/";
        var q = c.Request.Query;
        switch (path)
        {
            case "/page":
                c.Response.ContentType = "text/html; charset=utf-8";
                return c.Response.WriteAsync($"<!doctype html><title>{System.Net.WebUtility.HtmlEncode(q["t"].ToString())}</title><p>page</p>");
            case "/set-cookie":
                c.Response.Headers.Append("Set-Cookie", $"{q["n"]}={q["v"]}; Max-Age=3600; Path=/; SameSite=Lax");
                c.Response.ContentType = "text/plain";
                return c.Response.WriteAsync("set");
            case "/cookies":
                c.Response.ContentType = "text/plain";
                return c.Response.WriteAsync(c.Request.Headers.Cookie.ToString());
            case "/basic":
                if (string.IsNullOrEmpty(c.Request.Headers.Authorization))
                {
                    // Only challenge when asked to, so a page without credentials never opens a login dialog.
                    c.Response.StatusCode = q.ContainsKey("challenge") ? 401 : 403;
                    if (q.ContainsKey("challenge"))
                    {
                        c.Response.Headers.WWWAuthenticate = "Basic realm=\"e2e\"";
                    }

                    return c.Response.WriteAsync("no-auth");
                }

                c.Response.ContentType = "text/plain";
                return c.Response.WriteAsync("auth:" + c.Request.Headers.Authorization);
            case "/cacheable":
                c.Response.Headers.CacheControl = "public, max-age=3600";
                c.Response.ContentType = "text/plain";
                return c.Response.WriteAsync("body-" + Guid.NewGuid().ToString("N"));
            case "/sw.js":
                c.Response.ContentType = "text/javascript";
                return c.Response.WriteAsync("""
                    self.addEventListener('install', () => self.skipWaiting());
                    self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));
                    self.addEventListener('fetch', e => {
                      const u = new URL(e.request.url);
                      if (u.pathname === '/sw-proxy') { e.respondWith(fetch(u.searchParams.get('u'), { mode: 'no-cors' })); }
                    });
                    """);
            case "/blank":
            case "/ad.js":
            case "/track.gif":
            case "/sw-target":
                c.Response.ContentType = path.EndsWith(".js") ? "text/javascript" : "text/plain";
                return c.Response.WriteAsync("// ok");
            case "/download":
            {
                c.Response.ContentType = q.TryGetValue("ctype", out var t) ? t.ToString() : "application/octet-stream";
                if (q.TryGetValue("cd", out var cd))
                {
                    c.Response.Headers.ContentDisposition = cd.ToString();
                }

                var bytes = Payload(q["src"].ToString(), q["body"].ToString());
                if (!q.ContainsKey("chunked"))
                {
                    c.Response.ContentLength = bytes.Length;
                }

                return c.Response.Body.WriteAsync(bytes).AsTask();
            }

            default:
                if (path.StartsWith("/dl/", StringComparison.Ordinal))
                {
                    // File name taken from the address only (no Content-Disposition).
                    c.Response.ContentType = q.TryGetValue("ctype", out var ct) ? ct.ToString() : "application/octet-stream";
                    return c.Response.Body.WriteAsync(Payload(q["src"].ToString(), null)).AsTask();
                }

                return null;
        }
    }

    /// <summary>Plain text that does not look like a program to antivirus heuristics.</summary>
    /// <summary>
    /// Plain text for test downloads, different for every download. Measured: Microsoft Defender's cloud verdict
    /// (Trojan:Script/ObfusScript.A!ml) applies to the exact bytes of a file it has seen before, so one fixed text
    /// saved as .bat or .chm many times was eventually quarantined everywhere, even outside the tests.
    /// </summary>
    public static string PlainText() => $"Armchro end-to-end test download {Guid.NewGuid():N}. Plain text, not a program.\r\n";

    /// <summary>
    /// Download bodies. Never fake a program header ("MZ...") in test files: Microsoft Defender's machine-learning
    /// model classified such a file as Trojan:Script/ObfusScript.A!ml and quarantined every download using it,
    /// which made unrelated tests time out (see docs/SECURITY_TESTING_0.3.0.md, issue E2E-1).
    /// </summary>
    public static byte[] Payload(string? source, string? body) => source switch
    {
        // A real, Microsoft-signed Windows program (content checks need genuine program bytes).
        "program" => File.ReadAllBytes(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "whoami.exe")),
        // The EICAR anti-malware test file: harmless by definition, detected by every antivirus product.
        // Assembled at run time so that no source or binary file of the test suite contains it.
        "eicar" => Encoding.ASCII.GetBytes(string.Concat(@"X5O!P%@AP[4\PZX54(P^)7CC)7}$", "EICAR-STANDARD-", "ANTIVIRUS-TEST-FILE!$H+H*")),
        "zip-with-program" => ZipWith(("readme.txt", Encoding.UTF8.GetBytes(PlainText())), ("invoice.pdf.exe", Encoding.UTF8.GetBytes(PlainText()))),
        "zip-plain" => ZipWith(("readme.txt", Encoding.UTF8.GetBytes(PlainText())), ("photo.jpg", Encoding.UTF8.GetBytes(PlainText()))),
        _ => Encoding.UTF8.GetBytes(string.IsNullOrEmpty(body) ? PlainText() : body),
    };

    private static byte[] ZipWith(params (string Name, byte[] Data)[] entries)
    {
        using var memory = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(memory, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, data) in entries)
            {
                using var s = zip.CreateEntry(name).Open();
                s.Write(data);
            }
        }

        return memory.ToArray();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
