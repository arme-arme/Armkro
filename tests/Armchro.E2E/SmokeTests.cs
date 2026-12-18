using Armchro.E2E.Infrastructure;

namespace Armchro.E2E;

[Collection("Armchro")]
public sealed class SmokeTests
{
    [Fact]
    public async Task StartsLoadsAPageAndShutsDownCleanly()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        await app.StartAndConnectAsync(server.Url("a.localhost", "/page?t=hello"));
        await app.WaitForPageAsync(0, 0, server.Url("a.localhost", "/page"));
        Assert.Equal("hello", (await app.EvalAsync(0, 0, "document.title"))!.GetValue<string>());
        await app.ShutdownAsync();
        Assert.False(File.Exists(Path.Combine(app.DataDir, "running.lock")));
    }

    /// <summary>
    /// An address entered while the tab's page is still being created (right after startup or Ctrl+T) is opened.
    /// Found by the 0.4.0 performance benchmarks: 0.3.0 navigated to the new tab page instead and lost the address.
    /// </summary>
    [Fact]
    public async Task AddressEnteredWhileThePageIsCreated_IsOpened()
    {
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        await app.StartAndConnectAsync();
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost", "/page?t=startup") });
        await app.WaitForPageAsync(0, 0, server.Url("a.localhost", "/page"));
        Assert.Equal("startup", (await app.EvalAsync(0, 0, "document.title"))!.GetValue<string>());

        var index = (await app.CallAsync("new-tab", new { window = 0 }))!.GetValue<int>();
        await app.CallAsync("navigate", new { window = 0, tab = index, url = server.Url("b.localhost", "/page?t=newtab") });
        await app.WaitForPageAsync(0, index, server.Url("b.localhost", "/page"));
        Assert.Equal("newtab", (await app.EvalAsync(0, index, "document.title"))!.GetValue<string>());
    }
}
