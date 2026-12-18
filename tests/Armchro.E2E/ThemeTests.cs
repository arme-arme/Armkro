using System.Globalization;
using System.Text.Json.Nodes;
using Armchro.Core.Themes;
using Armchro.E2E.Infrastructure;

namespace Armchro.E2E;

/// <summary>Tab look of themes: see-through and invisible tabs, neon glow and frame gradients, applied while Armchro runs.</summary>
[Collection("Armchro")]
public sealed class ThemeTests
{
    [Fact]
    public async Task SeeThroughInvisibleAndGlowingTabsAreAppliedLive()
    {
        await using var server = new TestServer();
        var ghost = Theme.Generate("custom-e2e", "E2E ghost", "#101018", "#00F0FF", true);
        ghost.TabOpacity = 0;
        await using var app = ArmchroInstance.Create(seed => seed.ProfileSettings[ArmchroInstance.ProfileA].Appearance.CustomThemes.Add(ghost));
        var page = server.Url("a.localhost", "/page?t=theme");
        await app.StartAndConnectAsync(page);
        await app.WaitForPageAsync(0, 0, page);

        // Built-in default theme: unchanged look (solid tab in the toolbar colour, no underline, no glow, plain frame).
        var look = await LookAsync(app);
        Assert.Equal("TabStrip", (string?)look["strip"]);
        Assert.Equal("#FF22242A", (string?)look["background"]);
        Assert.Equal(0d, Underline(look));
        Assert.Null(look["glow"]);
        Assert.Equal("#FFE8EAED", (string?)look["title"]);
        Assert.Equal("#FF17181C", (string?)look["frame"]);

        // Custom theme with invisible tabs: no tab background at all, the active tab is underlined in the accent colour.
        Assert.Equal("custom-e2e", (string?)await app.CallAsync("set-theme", new { theme = "custom-e2e" }));
        look = await LookAsync(app);
        Assert.Equal(0, Alpha(look["background"]));
        Assert.Equal(2d, Underline(look));
        Assert.Equal("#FF00F0FF", (string?)look["borderBrush"]);
        Assert.Null(look["glow"]);
        Assert.Equal("#FFE8EAED", (string?)look["title"]);

        // Synthwave: gradient frame, invisible tabs, glowing active tab with an accent-coloured title.
        await app.CallAsync("set-theme", new { theme = "synthwave" });
        look = await LookAsync(app);
        Assert.Equal("gradient #FF1B0B2E #FF3A0D3F", (string?)look["frame"]);
        Assert.Equal(0, Alpha(look["background"]));
        Assert.Equal("#FFFF2BD6", (string?)look["glow"]);
        Assert.Equal("#FFFF2BD6", (string?)look["title"]);

        // Neon Night: see-through tabs at 30 %.
        await app.CallAsync("set-theme", new { theme = "neon-night" });
        look = await LookAsync(app);
        Assert.Equal((int)Math.Round(255 * 0.30), Alpha(look["background"]));
        Assert.Equal("#FF00F0FF", (string?)look["glow"]);

        // Vertical tabs get the same look, with the accent bar on the left.
        await app.CallAsync("set-theme", new { theme = "neon-night", tabPosition = "Left" });
        look = await LookAsync(app);
        Assert.Equal("VerticalTabStrip", (string?)look["strip"]);
        Assert.Equal("3,0,0,0", Normalize(look["border"]));
        Assert.Equal("#FF00F0FF", (string?)look["glow"]);

        // Back to the default theme on top: solid again, nothing left over from the neon theme.
        await app.CallAsync("set-theme", new { theme = ThemePresets.DefaultId, tabPosition = "Top" });
        look = await LookAsync(app);
        Assert.Equal("TabStrip", (string?)look["strip"]);
        Assert.Equal("#FF22242A", (string?)look["background"]);
        Assert.Equal(0d, Underline(look));
        Assert.Null(look["glow"]);
        Assert.Equal("#FF17181C", (string?)look["frame"]);
    }

    private static async Task<JsonObject> LookAsync(ArmchroInstance app)
    {
        // Theme changes reach the visual tree through resource lookups on the UI thread; read once they have landed.
        await Task.Delay(300);
        return (await app.CallAsync("tab-look"))!.AsObject();
    }

    private static int Alpha(JsonNode? color) => int.Parse(((string)color!)[1..3], NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static string Normalize(JsonNode? thickness)
    {
        var parts = ((string)thickness!).Split(',').Select(p => double.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        return parts.Length == 1 ? $"{parts[0]},{parts[0]},{parts[0]},{parts[0]}" : string.Join(",", parts);
    }

    private static double Underline(JsonObject look) => double.Parse(Normalize(look["border"]).Split(',')[3], CultureInfo.InvariantCulture);
}
