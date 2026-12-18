using System.Diagnostics;
using Armchro.E2E.Infrastructure;
using Xunit.Abstractions;

namespace Armchro.E2E;

/// <summary>
/// Scratch probe for investigating engine behaviour by hand; does nothing unless ARMCHRO_E2E_PROBE=1.
/// Currently: how long the engine holds a ZIP that contains a program before releasing it.
/// </summary>
[Collection("Armchro")]
public sealed class DebugProbe(ITestOutputHelper output)
{
    [Fact]
    public async Task Probe()
    {
        if (Environment.GetEnvironmentVariable("ARMCHRO_E2E_PROBE") != "1")
        {
            return;
        }

        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var page = server.Url("a.localhost", "/page?t=probe");
        await app.StartAndConnectAsync(page);
        await app.WaitForPageAsync(0, 0, page);
        for (var i = 0; i < 3; i++)
        {
            var before = (await app.CallAsync("downloads"))!.AsArray().Count;
            var sw = Stopwatch.StartNew();
            await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost",
                $"/download?ctype=application/zip&src=zip-with-program&cd=" + Uri.EscapeDataString($"attachment; filename=\"docs{i}.zip\"")) });
            var state = "none";
            var heldSince = TimeSpan.Zero;
            while (sw.Elapsed < TimeSpan.FromSeconds(120))
            {
                if (await app.CallAsync("pending-permission", new { window = 0, tab = 0 }) is not null)
                {
                    await app.CallAsync("answer-permission", new { window = 0, tab = 0, allow = true, remember = true });
                }

                var list = (await app.CallAsync("downloads"))!.AsArray();
                if (list.Count > before)
                {
                    state = list[0]!["state"]!.GetValue<string>();
                    if (list[0]!["held"]!.GetValue<bool>() && heldSince == TimeSpan.Zero)
                    {
                        heldSince = sw.Elapsed;
                    }

                    if (state != "InProgress")
                    {
                        break;
                    }
                }

                await Task.Delay(250);
            }

            output.WriteLine($"docs{i}.zip: {state} after {sw.Elapsed.TotalSeconds:N1} s (held from {heldSince.TotalSeconds:N1} s)");
        }
    }
}
