using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Armchro.Core.Updates;

namespace Armchro.Tests;

/// <summary>Automatic updates: nothing unsigned, changed or older is installed, and every failure leaves the installed version alone.</summary>
public sealed class UpdateTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("armchro-update-").FullName;
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _newExe = Encoding.UTF8.GetBytes("the new program");
    private readonly byte[] _oldExe = Encoding.UTF8.GetBytes("the installed program");

    private string Data => Path.Combine(_root, "data");

    private string Target => Path.Combine(_root, "app", "Armchro.exe");

    private UpdateFiles Files => new(Data);

    private string[] Keys => [PublicKey(_key)];

    public UpdateTests()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        File.WriteAllBytes(Target, _oldExe);
        Put("app.json", "settings");
        Put("profiles.json", "profiles");
        Put(@"Profiles\p1\profile.db", "bookmarks");
        Put(@"Engine\EBWebView\WV2Profile_p1\Network\Cookies", "cookies");
        Put(@"Engine\EBWebView\WV2Profile_p1\Cache\Cache_Data\f_1", "cache");
        Put(@"Engine\EBWebView\WV2Profile_p1\IndexedDB\site\Cache\x", "site data");
        Put(@"Engine\EBWebView\GrShaderCache\y", "cache");
    }

    public void Dispose()
    {
        _key.Dispose();
        Directory.Delete(_root, true);
    }

    private static string PublicKey(ECDsa key)
    {
        var q = key.ExportParameters(false).Q;
        return Convert.ToBase64String([.. q.X!, .. q.Y!]);
    }

    private void Put(string relative, string text)
    {
        var path = Path.Combine(Data, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Get(string relative) => File.ReadAllText(Path.Combine(Data, relative));

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private byte[] Package(string entryName = "Armchro.exe", byte[]? content = null)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var stream = zip.CreateEntry(entryName).Open();
            stream.Write(content ?? _newExe);
        }

        return memory.ToArray();
    }

    private byte[] Manifest(byte[] package, Action<JsonObject>? change = null)
    {
        var json = new JsonObject
        {
            ["product"] = "Armchro", ["platform"] = "win-x64", ["version"] = "0.6.0", ["buildId"] = "0.6.0+src.abcdef", ["buildNumber"] = 202612210000,
            ["package"] = "Armchro-0.6.0-win-x64.zip", ["packageBytes"] = package.Length, ["packageSha256"] = Sha(package),
            ["exeBytes"] = _newExe.Length, ["exeSha256"] = Sha(_newExe),
        };
        change?.Invoke(json);
        return Encoding.UTF8.GetBytes(json.ToJsonString());
    }

    private byte[] Sign(byte[] manifest, ECDsa? key = null) => Encoding.ASCII.GetBytes(Convert.ToBase64String((key ?? _key).SignData(manifest, HashAlgorithmName.SHA256)));

    private UpdateManifest Stage(Action<JsonObject>? change = null)
    {
        var package = Package();
        var manifestBytes = Manifest(package, change);
        var signature = Sign(manifestBytes);
        var manifest = UpdateManifest.Verify(manifestBytes, signature, Keys);
        var zip = Path.Combine(_root, "package.zip");
        File.WriteAllBytes(zip, package);
        Files.Stage(zip, manifest, manifestBytes, signature);
        return manifest;
    }

    private UpdateInstaller Helper(string self) => new(Files, self, Keys) { WaitForClose = TimeSpan.FromMilliseconds(600) };

    private PendingAction Pending(bool restoreData = false, long from = 202612200000) => new()
    {
        Target = Target, FromVersion = "0.5.0", FromBuildId = "0.5.0+src.111111", FromBuildNumber = from, Restart = true, RestoreData = restoreData,
    };

    private void InstallOk()
    {
        Stage();
        Files.Write(Pending());
        Assert.Null(Helper(Files.StagedExe).Install().Error);
        Assert.Equal(_newExe, File.ReadAllBytes(Target));
    }

    // ------------------------------------------------------------------ what is accepted

    [Fact]
    public void SignedManifest_IsAccepted() => Assert.Equal(202612210000, UpdateManifest.Verify(Manifest(Package()), Sign(Manifest(Package())), Keys).BuildNumber);

    [Fact]
    public void ManifestWithAnotherKey_ChangedOrWithoutSignature_IsRefused()
    {
        var manifest = Manifest(Package());
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(manifest, Sign(manifest, other), Keys));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(manifest, [], Keys));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(manifest, "not base64 !"u8.ToArray(), Keys));
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(manifest, Encoding.ASCII.GetBytes(Convert.ToBase64String(new byte[64])), Keys));
        var signature = Sign(manifest);
        for (var i = 0; i < manifest.Length; i += 7)
        {
            var changed = (byte[])manifest.Clone();
            changed[i] ^= 1;
            Assert.Throws<UpdateException>(() => UpdateManifest.Verify(changed, signature, Keys));
        }

        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(manifest, signature, UpdateKeys.Trusted)); // the real key did not sign it
    }

    [Theory]
    [InlineData("product", "Other")]
    [InlineData("platform", "android")]
    [InlineData("package", @"..\evil.zip")]
    [InlineData("package", "--repo.zip")]
    [InlineData("package", "a/b.zip")]
    [InlineData("packageSha256", "abc")]
    [InlineData("exeSha256", "")]
    [InlineData("buildId", "a b")]
    public void SignedManifestWithBadFields_IsRefused(string field, string value)
    {
        var manifest = Manifest(Package(), m => m[field] = value);
        Assert.Throws<UpdateException>(() => UpdateManifest.Verify(manifest, Sign(manifest), Keys));
    }

    [Fact]
    public void RealUpdateKey_IsAValidPoint()
    {
        foreach (var key in UpdateKeys.Trusted)
        {
            var point = Convert.FromBase64String(key);
            Assert.Equal(64, point.Length);
            using var ecdsa = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[..32], Y = point[32..] } });
        }
    }

    [Fact]
    public void PackageThatDoesNotMatch_IsRefused_AndNothingStaysStaged()
    {
        var good = Package();
        void Refused(byte[] package, byte[] described, Action<JsonObject>? change = null)
        {
            var bytes = Manifest(described, change);
            var zip = Path.Combine(_root, "bad.zip");
            File.WriteAllBytes(zip, package);
            Assert.Throws<UpdateException>(() => Files.Stage(zip, UpdateManifest.Verify(bytes, Sign(bytes), Keys), bytes, Sign(bytes)));
            Assert.Null(Files.ReadStaged(Keys));
            Assert.False(File.Exists(Files.StagedExe));
        }

        var flipped = (byte[])good.Clone();
        flipped[^1] ^= 1;
        Refused(flipped, good);                                                   // changed on the way
        Refused(good[..^1], good);                                                // cut short
        Refused(Package("sub/Armchro.exe"), Package("sub/Armchro.exe"));          // program not where it belongs
        Refused(Package(@"..\Armchro.exe"), Package(@"..\Armchro.exe"));
        var longer = Package(content: [.. _newExe, 1]);
        Refused(longer, longer);                                                  // another size than signed
        var other = Package(content: new byte[_newExe.Length]);
        Refused(other, other);                                                    // same size, other content
        var noZip = new byte[500];
        Refused(noZip, noZip);
    }

    [Fact]
    public void ProgramChangedAfterTheDownload_IsNotInstalled()
    {
        Stage();
        File.WriteAllText(Files.StagedExe, "something else");
        Assert.Throws<UpdateException>(() => Files.ReadStaged(Keys));
        Files.Write(Pending());
        Assert.NotNull(Helper(Files.StagedExe).Install().Error);
        Assert.Equal(_oldExe, File.ReadAllBytes(Target));
    }

    // ------------------------------------------------------------------ installing

    [Fact]
    public void Install_BacksUpProgramAndDataWithoutCaches_ThenReplacesTheProgram()
    {
        InstallOk();
        var previous = Files.PreviousBuild();
        Assert.NotNull(previous);
        Assert.Equal(_oldExe, File.ReadAllBytes(UpdateFiles.BackupExe(previous.Value.Folder)));
        var data = UpdateFiles.BackupData(previous.Value.Folder);
        var saved = Directory.GetFiles(data, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(data, f)).Order().ToArray();
        Assert.Equal(new[]
        {
            "app.json", @"Engine\EBWebView\WV2Profile_p1\IndexedDB\site\Cache\x", @"Engine\EBWebView\WV2Profile_p1\Network\Cookies",
            @"Profiles\p1\profile.db", "profiles.json",
        }.Order(), saved);
        Assert.Equal("cookies", Get(@"Engine\EBWebView\WV2Profile_p1\Network\Cookies")); // the data in use was not touched
        Assert.False(Files.ReadInstalled().Confirmed);
        Assert.False(File.Exists(Target + ".new"));
        Assert.Null(Files.ReadStaged(Keys));
    }

    [Fact]
    public void Install_WhileArmchroRuns_ChangesNothing_AndIsTriedAgain_ButNotForever()
    {
        Stage();
        using (new FileStream(Target, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                Assert.NotNull(Files.ReadStaged(Keys));
                Files.Write(Pending());
                Assert.Contains("still running", Helper(Files.StagedExe).Install().Error);
            }
        }

        Assert.Null(Files.ReadStaged(Keys)); // dropped after three failures
        Assert.Equal(_oldExe, File.ReadAllBytes(Target));
        Assert.Null(Files.PreviousBuild());
        Assert.Contains("you still have the version you had", Files.ReadInstalled().Message);
    }

    [Fact]
    public void Install_WhenDataCannotBeBackedUp_ChangesNothing()
    {
        Stage();
        Files.Write(Pending());
        using (new FileStream(Path.Combine(Data, @"Engine\EBWebView\WV2Profile_p1\Network\Cookies"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.NotNull(Helper(Files.StagedExe).Install().Error);
        }

        Assert.Equal(_oldExe, File.ReadAllBytes(Target));
        Assert.Null(Files.PreviousBuild());
        Assert.Empty(Directory.GetDirectories(Files.BackupsFolder));
    }

    [Fact]
    public void Install_OfAnOlderOrSkippedBuild_IsRefused()
    {
        Stage();
        Files.Write(Pending(from: 202612210000));
        Assert.Contains("not newer", Helper(Files.StagedExe).Install().Error);

        Stage();
        Files.Write(new InstalledUpdate { SkipBuildNumber = 202612210000 });
        Files.Write(Pending());
        Assert.Contains("not newer", Helper(Files.StagedExe).Install().Error);
        Assert.Equal(_oldExe, File.ReadAllBytes(Target));
    }

    [Fact]
    public void Install_FromAnotherPlace_OrWithoutARequest_IsRefused()
    {
        Assert.NotNull(Helper(Files.StagedExe).Install().Error); // no pending action
        Stage();
        Files.Write(Pending());
        Assert.NotNull(Helper(Path.Combine(_root, "elsewhere.exe")).Install().Error);
        Assert.Equal(_oldExe, File.ReadAllBytes(Target));
    }

    // ------------------------------------------------------------------ going back

    [Fact]
    public void GoBack_PutsTheProgramBack_KeepsTodaysData_AndSkipsThatBuild()
    {
        InstallOk();
        Put(@"Profiles\p1\profile.db", "newer bookmarks");
        Files.Write(Files.ReadInstalled() with { Confirmed = true });
        Files.Write(Pending(from: 202612210000));
        Assert.Null(Helper(UpdateFiles.BackupExe(Files.PreviousBuild()!.Value.Folder)).GoBack().Error);
        Assert.Equal(_oldExe, File.ReadAllBytes(Target));
        Assert.Equal("newer bookmarks", Get(@"Profiles\p1\profile.db"));
        Assert.Equal(202612210000, Files.ReadInstalled().SkipBuildNumber);
        Assert.Null(Files.PreviousBuild());
    }

    [Fact]
    public void GoBack_WithData_RestoresIt_AndKeepsTodaysDataAside()
    {
        InstallOk();
        Put(@"Profiles\p1\profile.db", "newer bookmarks");
        Put(@"Profiles\p2\profile.db", "a newer profile");
        Files.Write(Pending(restoreData: true, from: 202612210000));
        Assert.Null(Helper(UpdateFiles.BackupExe(Files.PreviousBuild()!.Value.Folder)).GoBack().Error);
        Assert.Equal("bookmarks", Get(@"Profiles\p1\profile.db"));
        Assert.Equal("cookies", Get(@"Engine\EBWebView\WV2Profile_p1\Network\Cookies"));
        Assert.False(Directory.Exists(Path.Combine(Data, @"Profiles\p2")));
        Assert.Equal("newer bookmarks", File.ReadAllText(Path.Combine(Files.ReplacedDataFolder, @"Profiles\p1\profile.db")));
        Assert.Equal("a newer profile", File.ReadAllText(Path.Combine(Files.ReplacedDataFolder, @"Profiles\p2\profile.db")));
    }

    [Fact]
    public void GoBack_WithData_ThatFails_PutsTodaysDataBack()
    {
        InstallOk();
        Put(@"Profiles\p1\profile.db", "newer bookmarks");
        Files.Write(Pending(restoreData: true, from: 202612210000));
        using (new FileStream(Path.Combine(UpdateFiles.BackupData(Files.PreviousBuild()!.Value.Folder), "profiles.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.NotNull(Helper(UpdateFiles.BackupExe(Files.PreviousBuild()!.Value.Folder)).GoBack().Error);
        }

        Assert.Equal(_newExe, File.ReadAllBytes(Target));
        Assert.Equal("newer bookmarks", Get(@"Profiles\p1\profile.db"));
        Assert.Equal("profiles", Get("profiles.json"));
        Assert.Equal("settings", Get("app.json"));
    }

    [Fact]
    public void GoBack_WithADamagedBackup_ChangesNothing()
    {
        InstallOk();
        var backup = UpdateFiles.BackupExe(Files.PreviousBuild()!.Value.Folder);
        File.WriteAllText(backup, "damaged");
        Files.Write(Pending(from: 202612210000));
        Assert.Contains("damaged", Helper(backup).GoBack().Error);
        Assert.Equal(_newExe, File.ReadAllBytes(Target));
    }

    [Fact]
    public void TwoFailedStarts_LeadBack_AConfirmedBuildNeverDoes()
    {
        InstallOk();
        Assert.False(UpdateInstaller.ShouldGoBack(Files, 202612210000));
        Assert.False(UpdateInstaller.ShouldGoBack(Files, 202612210000));
        Assert.False(UpdateInstaller.ShouldGoBack(Files, 202612200000)); // another build
        Assert.True(UpdateInstaller.ShouldGoBack(Files, 202612210000));
        Files.Write(Files.ReadInstalled() with { Confirmed = true });
        Assert.False(UpdateInstaller.ShouldGoBack(Files, 202612210000));
    }

    // ------------------------------------------------------------------ keeping backups

    [Fact]
    public void DataBackups_AreDeletedOnRequest_AndAfterTwoWeeks_TheProgramStays()
    {
        InstallOk();
        Files.PruneBackups(DateTimeOffset.UtcNow);
        Assert.True(Files.PreviousBuild()!.Value.HasData);
        Files.PruneBackups(DateTimeOffset.UtcNow.AddDays(15));
        Assert.False(Files.PreviousBuild()!.Value.HasData);

        Directory.CreateDirectory(UpdateFiles.BackupData(Files.PreviousBuild()!.Value.Folder));
        Directory.CreateDirectory(Files.ReplacedDataFolder);
        Files.DeleteDataBackups();
        Assert.False(Files.PreviousBuild()!.Value.HasData);
        Assert.False(Directory.Exists(Files.ReplacedDataFolder));
    }

    // ------------------------------------------------------------------ finding the release

    [Fact]
    public void NewestTag_SkipsAndroidDraftsAndPrereleases()
    {
        static string Release(string tag, string date, bool draft, bool pre, params string[] assets)
            => $$"""{"tag_name":"{{tag}}","published_at":"{{date}}","draft":{{(draft ? "true" : "false")}},"prerelease":{{(pre ? "true" : "false")}},"assets":[{{string.Join(",", assets.Select(a => $$"""{"name":"{{a}}"}"""))}}]}""";
        string[] both = [UpdateManifest.FileName, UpdateManifest.SignatureFileName];
        var json = "[" + string.Join(",",
            Release("android", "2026-12-25T00:00:00Z", false, false, "Armchro.apk"),
            Release("draft", "2026-12-24T00:00:00Z", true, false, both),
            Release("beta", "2026-12-24T00:00:00Z", false, true, both),
            Release("v1", "2026-12-20T00:00:00Z", false, false, both),
            Release("v2", "2026-12-22T00:00:00Z", false, false, both)) + "]";
        Assert.Equal("v2", GitHubUpdateSource.NewestTag(json));
        Assert.Null(GitHubUpdateSource.NewestTag("[]"));
        Assert.Throws<UpdateException>(() => GitHubUpdateSource.NewestTag("{\"message\":\"Not Found\"}"));
    }
}
