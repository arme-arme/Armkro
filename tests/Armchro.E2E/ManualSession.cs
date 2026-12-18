using System.Text.Json.Nodes;
using Armchro.E2E.Infrastructure;

namespace Armchro.E2E;

/// <summary>
/// Not an automated test: a harness for checks a person (or a screen-driving assistant) does by hand, such as
/// pressing SmartScreen's own Keep and Delete buttons, which no automation interface reaches. Does nothing
/// unless ARMCHRO_E2E_MANUAL_DIR names a folder. Commands are lines appended to cmd.txt in that folder:
/// "download &lt;name&gt;" (an unknown program, held by SmartScreen), "review &lt;item&gt;", "cancel &lt;item&gt;",
/// "focus" (bring the window to the front) and "quit". state.json is rewritten every second.
/// </summary>
[Collection("Armchro")]
public sealed class ManualSession
{
    [Fact]
    public async Task Run()
    {
        if (Environment.GetEnvironmentVariable("ARMCHRO_E2E_MANUAL_DIR") is not { Length: > 0 } dir)
        {
            return;
        }

        Directory.CreateDirectory(dir);
        var commands = Path.Combine(dir, "cmd.txt");
        File.WriteAllText(commands, string.Empty);
        await using var server = new TestServer();
        await using var app = ArmchroInstance.Create();
        var home = server.Url("a.localhost", "/page?t=manual");
        await app.StartAndConnectAsync(home);
        await app.WaitForPageAsync(0, 0, home);
        var handled = 0;
        var log = new List<string>();
        var until = DateTime.UtcNow + TimeSpan.FromMinutes(40);
        while (DateTime.UtcNow < until)
        {
            var lines = File.ReadAllLines(commands);
            for (; handled < lines.Length; handled++)
            {
                var parts = lines[handled].Trim().Split(' ', 2);
                try
                {
                    switch (parts[0])
                    {
                        case "download":
                            await app.CallAsync("navigate", new { window = 0, tab = 0, url = server.Url("a.localhost",
                                $"/download?body={Guid.NewGuid():N}&cd=" + Uri.EscapeDataString($"attachment; filename=\"{parts[1]}\"")) });
                            break;
                        case "review":
                            log.Add("review: " + await app.CallAsync("review-download", new { window = 0, item = int.Parse(parts[1]) }));
                            break;
                        case "cancel":
                            await app.CallAsync("cancel-download", new { window = 0, item = int.Parse(parts[1]) });
                            break;
                        case "focus":
                            await app.CallAsync("topmost", new { window = 0, value = true });
                            await app.CallAsync("topmost", new { window = 0, value = false });
                            break;
                        case "quit":
                            return;
                    }

                    log.Add("done: " + lines[handled]);
                }
                catch (Exception ex)
                {
                    log.Add("failed: " + lines[handled] + ": " + ex.Message);
                }
            }

            var state = new JsonObject
            {
                ["time"] = DateTime.Now.ToString("HH:mm:ss"),
                ["panelOpen"] = await Safe(async () => (await app.CallAsync("engine-download-dialog-open", new { window = 0, tab = 0 }))!.DeepClone()),
                ["downloads"] = await Safe(async () => (await app.CallAsync("downloads", new { window = 0 }))!.DeepClone()),
                ["filesInDownloadFolder"] = new JsonArray(Directory.GetFiles(app.DownloadsDir).Select(f => (JsonNode)Path.GetFileName(f)).ToArray()),
                ["log"] = new JsonArray(log.Select(l => (JsonNode)l).ToArray()),
                ["window"] = await Safe(async () => (await app.StateAsync())[0]!.DeepClone()),
                ["events"] = await Safe(async () => (await app.EventsAsync()).DeepClone()),
            };
            File.WriteAllText(Path.Combine(dir, "state.json"), state.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            await Task.Delay(1000);
        }
    }

    private static async Task<JsonNode?> Safe(Func<Task<JsonNode>> read)
    {
        try
        {
            return await read();
        }
        catch (Exception ex)
        {
            return "error: " + ex.Message;
        }
    }
}
