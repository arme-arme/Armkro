using System.Diagnostics;
using Armchro.E2E.Infrastructure;

namespace Armchro.E2E;

/// <summary>
/// A portable copy (its own data folder via ARMCHRO_DATA_DIR) must be independent of any other Armchro:
/// 0.2.0 forwarded the command line of every launch to whichever Armchro ran first, even one using other
/// profiles. A second launch on the same data folder must still go to the instance that owns it.
/// </summary>
[Collection("Armchro")]
public sealed class PortableTests
{
    [Fact]
    public async Task CopiesWithDifferentDataFoldersRunSideBySide_SameFolderForwards()
    {
        await using var server = new TestServer();
        await using var first = ArmchroInstance.Create();
        await using var portable = ArmchroInstance.Create();
        var page1 = server.Url("a.localhost", "/page?t=first");
        var page2 = server.Url("a.localhost", "/page?t=portable");
        await first.StartAndConnectAsync(page1);
        await first.WaitForPageAsync(0, 0, page1);

        // The portable copy starts its own process with its own window and data.
        await portable.StartAndConnectAsync(page2);
        await portable.WaitForPageAsync(0, 0, page2);
        Assert.NotEqual(first.Process!.Id, portable.Process!.Id);
        Assert.False(portable.Process.HasExited);
        Assert.Single((await first.StateAsync())[0]!["tabs"]!.AsArray()); // nothing arrived in the first instance
        Assert.True(File.Exists(Path.Combine(portable.DataDir, "profiles.json")));

        // Launching again on the first data folder hands the address to the first instance and exits.
        var psi = new ProcessStartInfo(ArmchroInstance.ExecutablePath) { UseShellExecute = false };
        psi.ArgumentList.Add(server.Url("a.localhost", "/page?t=forwarded"));
        psi.Environment["ARMCHRO_DATA_DIR"] = first.DataDir;
        using var forwarder = Process.Start(psi)!;
        Assert.True(forwarder.WaitForExit(20000), "the second launch should hand over and exit");
        await ArmchroInstance.WaitAsync(async () => (await first.StateAsync())[0]!["tabs"]!.AsArray().Any(t => t!["url"]!.GetValue<string>().Contains("forwarded")),
            "the forwarded address opens in the first instance");
        Assert.DoesNotContain((await portable.StateAsync())[0]!["tabs"]!.AsArray(), t => t!["url"]!.GetValue<string>().Contains("forwarded"));
    }
}
