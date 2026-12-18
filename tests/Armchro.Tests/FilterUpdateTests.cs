using System.Net;
using System.Security.Cryptography;
using System.Text;
using Armchro.Core;
using Armchro.Core.Privacy;
using Armchro.Core.Settings;

namespace Armchro.Tests;

/// <summary>Area 5/8: a failed or malformed update must never replace the last known-good list.</summary>
[Collection("AppPaths")]
public sealed class FilterUpdateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "armchro-lists-" + Guid.NewGuid().ToString("N"));

    public FilterUpdateTests() => AppPaths.SetRoot(_root);

    private static string Rules(int count, string prefix = "ad") =>
        "[Adblock Plus 2.0]\n! Title: test\n" + string.Join("\n", Enumerable.Range(0, count).Select(i => $"||{prefix}{i}.example^")) + "\n";

    private (FilterListManager Manager, FilterListSubscription List, string Cache) Setup(Func<HttpRequestMessage, Task<HttpResponseMessage>> server)
    {
        var settings = new AppSettings().Normalize();
        foreach (var l in settings.FilterLists)
        {
            l.Enabled = l.IsBuiltIn;
        }

        var list = new FilterListSubscription
        {
            Id = "test", Name = "test", Url = "https://lists.example/test.txt", Category = FilterCategory.Ads, Enabled = true,
            LastUpdated = DateTimeOffset.Now.AddDays(-30),
        };
        settings.FilterLists.Add(list);
        var manager = new FilterListManager(settings, () => { }, new FakeHandler(server));
        var cache = manager.CacheFile(list);
        File.WriteAllText(cache, Rules(500));
        return (manager, list, cache);
    }

    private static Task<HttpResponseMessage> Text(string body, HttpStatusCode status = HttpStatusCode.OK)
        => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });

    public static TheoryData<string> BadResponses() => new()
    {
        "captive portal page", "xml document", "json error", "empty body", "only whitespace", "binary data", "truncated list",
        "prose instead of rules", "http 404", "http 500", "timeout", "connection refused", "41 MB without length", "41 MB with length",
    };

    private static Task<HttpResponseMessage> Respond(string kind) => kind switch
    {
        "captive portal page" => Text("\n  <!DOCTYPE html><html><body>Sign in to the hotel Wi-Fi</body></html>"),
        "xml document" => Text("<?xml version=\"1.0\"?><error>quota</error>"),
        "json error" => Text("{\"error\":\"rate limited\",\"retry\":3600}"),
        "empty body" => Text(string.Empty),
        "only whitespace" => Text("\n\n   \r\n\t\n"),
        "binary data" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(RandomNumberGenerator.GetBytes(4096)) }),
        "truncated list" => Text(Rules(20)),
        "prose instead of rules" => Text(string.Join("\n", Enumerable.Range(0, 200).Select(i => $"This is line {i} of an ordinary text document, not filters."))),
        "http 404" => Text("not found", HttpStatusCode.NotFound),
        "http 500" => Text(Rules(600), HttpStatusCode.InternalServerError),
        "timeout" => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"),
        "connection refused" => throw new HttpRequestException("No connection could be made because the target machine actively refused it."),
        "41 MB without length" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new EndlessText(41L * 1024 * 1024)) }),
        "41 MB with length" => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[41 * 1024 * 1024]) }),
        _ => throw new ArgumentException(kind),
    };

    [Theory]
    [MemberData(nameof(BadResponses))]
    public async Task BadUpdate_KeepsTheLastKnownGoodList(string kind)
    {
        var (manager, list, cache) = Setup(_ => Respond(kind));
        var before = File.ReadAllBytes(cache);

        Assert.Equal(0, await manager.UpdateAsync(force: true));

        Assert.Equal(before, File.ReadAllBytes(cache));
        Assert.False(File.Exists(cache + ".tmp"));
        Assert.False(string.IsNullOrEmpty(list.LastError));
        await manager.RebuildAsync();
        Assert.True(manager.Engine.Match("https://ad7.example/x.js", "site.example", ResourceType.Script, CategoryMask.All).Blocked);
    }

    [Fact]
    public async Task GoodUpdate_ReplacesTheListAtomically()
    {
        var (manager, list, cache) = Setup(_ => Text(Rules(600, "tracker")));
        Assert.Equal(1, await manager.UpdateAsync(force: true));
        Assert.Contains("tracker599.example", File.ReadAllText(cache));
        Assert.Null(list.LastError);
        Assert.False(File.Exists(cache + ".tmp"));
        Assert.True(manager.Engine.Match("https://tracker3.example/x.js", "site.example", ResourceType.Script, CategoryMask.All).Blocked);
    }

    [Fact]
    public async Task HostileLinesCannotBlockOrUnblockTheWholeWeb()
    {
        var hostile = Rules(300) + "|http\n|https://\n$script\n*$third-party\n@@*$script\n@@|https://$document\n";
        var (manager, _, _) = Setup(_ => Text(hostile));
        Assert.Equal(1, await manager.UpdateAsync(force: true));
        Assert.False(manager.Engine.Match("https://news.example/app.js", "news.example", ResourceType.Script, CategoryMask.All).Blocked);
        Assert.True(manager.Engine.Match("https://ad5.example/app.js", "news.example", ResourceType.Script, CategoryMask.All).Blocked);
    }

    [Fact]
    public void Validation_AcceptsHostsFilesAndPlainDomainLists()
    {
        var hosts = "# hosts\n127.0.0.1 localhost\n" + string.Join("\n", Enumerable.Range(0, 50).Select(i => $"0.0.0.0 bad{i}.example"));
        Assert.True(FilterListValidation.Check(hosts, 0).Accepted);
        var domains = string.Join("\n", Enumerable.Range(0, 50).Select(i => $"bad{i}.example"));
        Assert.True(FilterListValidation.Check(domains, 0).Accepted);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch
        {
            // best effort
        }
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request);
    }

    /// <summary>A non-seekable stream of text with no announced length (like a chunked HTTP response).</summary>
    private sealed class EndlessText(long length) : Stream
    {
        private long _position;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - _position);
            for (var i = 0; i < n; i++)
            {
                buffer[offset + i] = (byte)(i % 64 == 63 ? '\n' : 'a');
            }

            _position += n;
            return n;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
