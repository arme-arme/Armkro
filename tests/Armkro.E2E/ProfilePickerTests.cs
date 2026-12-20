using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using Armkro.E2E.Infrastructure;

namespace Armkro.E2E;

/// <summary>The "Who's using Armkro?" window: at startup and from the profile menu, and that sign-ins survive it.</summary>
[Collection("Armkro")]
public sealed class ProfilePickerTests
{
    private const string A = ArmkroInstance.ProfileA;
    private const string B = ArmkroInstance.ProfileB;

    private static Task PickerOpensAsync(ArmkroInstance app)
        => ArmkroInstance.WaitAsync(async () => await app.CallAsync("picker") is not null, "the profile picker opens");

    private static async Task StartWithPickerAsync(ArmkroInstance app, params string[] args)
    {
        app.Start(args);
        await app.ConnectAsync();
        await PickerOpensAsync(app);
        Assert.Empty((await app.StateAsync()).AsArray()); // no browser window before the choice
    }

    private static async Task ChooseAsync(ArmkroInstance app, string profile)
    {
        await app.CallAsync("picker-open", new { profile });
        await ArmkroInstance.WaitAsync(async () => (await app.StateAsync()).AsArray().Any(w => w!["profile"]!.GetValue<string>() == profile), "the chosen profile opens");
        Assert.Null(await app.CallAsync("picker"));
    }

    private static async Task<string> CookiesAsync(ArmkroInstance app, string page)
    {
        await app.CallAsync("navigate", new { window = 0, tab = 0, url = page });
        await app.WaitForPageAsync(0, 0, page);
        return (await app.EvalAsync(0, 0, "fetch('/cookies').then(r => r.text())"))!.GetValue<string>();
    }

    [Fact]
    public async Task ASignInSurvivesRestarts_AndStaysInItsProfile()
    {
        await using var server = new TestServer();
        await using var app = ArmkroInstance.Create(seed => seed.App.ShowProfilePickerOnStartup = true);
        var page = server.Url("a.localhost", "/page?t=login");

        // Sign in once in A: a lasting cookie set by the server, as sites do for "stay signed in".
        await StartWithPickerAsync(app);
        await ChooseAsync(app, A);
        Assert.Equal(string.Empty, await CookiesAsync(app, page));
        await app.EvalAsync(0, 0, "fetch('/set-cookie?n=login&v=A').then(r => r.status)");
        await app.ShutdownAsync();

        // B, chosen at the next start, does not have it.
        await StartWithPickerAsync(app);
        await ChooseAsync(app, B);
        Assert.Equal(string.Empty, await CookiesAsync(app, page));
        await app.ShutdownAsync();

        // A still has it, without signing in again.
        await StartWithPickerAsync(app);
        await ChooseAsync(app, A);
        Assert.Contains("login=A", await CookiesAsync(app, page));
    }

    [Fact]
    public async Task SecondLaunchAndClosing_WhileThePickerIsOpen()
    {
        await using var server = new TestServer();
        await using var app = ArmkroInstance.Create(seed => seed.App.ShowProfilePickerOnStartup = true);
        var page = server.Url("a.localhost", "/page?t=second-launch");

        // Closed without a choice: Armkro exits, and the sign of an earlier crash is kept for the next start.
        var marker = Path.Combine(app.DataDir, "running.lock");
        File.WriteAllText(marker, "1");
        await StartWithPickerAsync(app);
        try
        {
            await app.CallAsync("picker-close");
        }
        catch (IOException)
        {
            // Armkro may exit before it answers: closing the picker is what ends it.
        }

        Assert.True(app.Process!.WaitForExit(15000), "Armkro exits when the picker is closed");
        Assert.True(File.Exists(marker));
        File.Delete(marker);

        // A link opened while the picker is open waits for the choice; no second Armkro starts on the same data.
        await StartWithPickerAsync(app);
        using (var second = LaunchAgain(app, page))
        {
            Assert.True(second.WaitForExit(15000), "the second launch hands its link over and exits");
        }

        Assert.NotNull(await app.CallAsync("picker"));
        await ChooseAsync(app, B);
        await ArmkroInstance.WaitAsync(async () => (await app.StateAsync()).AsArray()
            .All(w => w!["profile"]!.GetValue<string>() == B) && (await app.StateAsync()).ToJsonString().Contains("second-launch"), "the link opens in the chosen profile");
        await app.ShutdownAsync();
        Assert.False(File.Exists(marker));

        // Closing the picker while a link waits does not lose the link: it opens in the last used profile. Escape in a
        // card's menu closes only the menu.
        var keptLink = server.Url("a.localhost", "/page?t=kept-link");
        await StartWithPickerAsync(app);
        await app.CallAsync("picker-menu-escape");
        Assert.NotNull(await app.CallAsync("picker"));
        using (var third = LaunchAgain(app, keptLink))
        {
            Assert.True(third.WaitForExit(15000));
        }

        await app.CallAsync("picker-close");
        await ArmkroInstance.WaitAsync(async () => (await app.StateAsync()).ToJsonString().Contains("kept-link"), "the waiting link opens");
        Assert.Equal(B, (await app.StateAsync())[0]!["profile"]!.GetValue<string>());
        await app.ShutdownAsync();

        // A link that starts Armkro opens directly in the last used profile.
        await app.StartAndConnectAsync(page);
        Assert.Equal(B, (await app.StateAsync())[0]!["profile"]!.GetValue<string>());
    }

    [Fact]
    public async Task FromTheMenu_PictureDeleteAndStartupSwitch()
    {
        await using var app = ArmkroInstance.Create(seed => seed.ExtraProfiles.Add(("e2eprofilec", "Games")));
        await app.StartAndConnectAsync(); // the picker is off: straight into the last used profile
        Assert.Equal(A, (await app.StateAsync())[0]!["profile"]!.GetValue<string>());

        var photo = Path.Combine(app.DownloadsDir, "photo.jpg");
        using (var bitmap = new Bitmap(1600, 900))
        {
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.DarkOrange);
                g.FillEllipse(Brushes.DarkBlue, 600, 250, 400, 400);
            }

            bitmap.Save(photo, ImageFormat.Jpeg);
        }

        await app.CallAsync("profile-picture", new { profile = B, file = photo });
        var picture = Path.Combine(app.ProfileDir(B), "picture.png");
        using (var saved = new Bitmap(picture))
        {
            Assert.Equal((256, 256), (saved.Width, saved.Height));
            Assert.True(saved.GetPixel(128, 128).B > 100 && saved.GetPixel(5, 5).R > 200, "the centre of the photo is kept");
        }

        await app.CallAsync("picker-show", new { window = 0 });
        await PickerOpensAsync(app);
        if (Environment.GetEnvironmentVariable("ARMKRO_E2E_SCREENSHOTS") is { Length: > 0 } folder)
        {
            await Task.Delay(1000);
            app.Screenshot(Path.Combine(folder, "picker.png"), window: (await app.CallAsync("picker"))!["handle"]!.GetValue<long>());
        }

        await app.CallAsync("set-overrides", new { dialogAnswer = true });
        await app.CallAsync("picker-delete", new { profile = A }); // the profile of the window it was opened from
        Assert.Contains(A, Ids(await app.CallAsync("picker")));
        await app.CallAsync("picker-delete", new { profile = "e2eprofilec" });
        Assert.Equal([A, B], Ids(await app.CallAsync("picker")));
        await app.CallAsync("picker-startup", new { show = true });
        await ChooseAsync(app, B);
        await app.CallAsync("profile-picture", new { profile = B });
        Assert.False(File.Exists(picture));
        await app.ShutdownAsync();

        await StartWithPickerAsync(app);
    }

    private static string[] Ids(JsonNode? picker) => picker!["profiles"]!.AsArray().Select(p => p!.GetValue<string>()).ToArray();

    private static System.Diagnostics.Process LaunchAgain(ArmkroInstance app, string url)
    {
        var info = new System.Diagnostics.ProcessStartInfo(ArmkroInstance.ExecutablePath) { UseShellExecute = false };
        info.ArgumentList.Add(url);
        info.Environment["ARMKRO_DATA_DIR"] = app.DataDir;
        info.Environment["ARMCHRO_DATA_DIR"] = app.DataDir; // builds from before the rename (0.5.2 and older)
        return System.Diagnostics.Process.Start(info)!;
    }
}
