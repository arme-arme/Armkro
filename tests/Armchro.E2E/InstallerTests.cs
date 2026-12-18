using System.Diagnostics;
using Microsoft.Win32;
using Xunit.Abstractions;

namespace Armchro.E2E;

/// <summary>
/// Area 7/10: install.ps1 and uninstall.ps1 in a sandbox (temporary folders and a throw-away registry key under
/// HKCU\Software\ArmchroInstallTest), never the real installation. Needs publish\Armchro.exe (an older release,
/// 0.2.x) and the test build (tests\.e2e-app\Armchro.exe, the current version).
/// </summary>
[Collection("Armchro")]
public sealed class InstallerTests : IDisposable
{
    private static readonly string Repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
    private readonly ITestOutputHelper _output;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "armchro-install-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _registrySubKey = @"Software\ArmchroInstallTest\" + Guid.NewGuid().ToString("N");

    public InstallerTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_root);
    }

    private string InstallDir => Path.Combine(_root, "Programs", "Armchro");

    private string DataDir => Path.Combine(_root, "Data");

    private string RegistryRoot => @"HKCU:\" + _registrySubKey;

    private string[] Sandbox => ["-InstallDir", InstallDir, "-ShortcutsDir", Path.Combine(_root, "StartMenu"), "-DesktopDir", Path.Combine(_root, "Desktop"), "-RegistryRoot", RegistryRoot];

    /// <summary>Builds a package folder like the release zip: exe, scripts and SHA256SUMS.txt.</summary>
    private string Package(string exeSource, string name)
    {
        var dir = Path.Combine(_root, name);
        Directory.CreateDirectory(dir);
        File.Copy(exeSource, Path.Combine(dir, "Armchro.exe"));
        File.Copy(Path.Combine(Repo, "tools", "install.ps1"), Path.Combine(dir, "install.ps1"));
        File.Copy(Path.Combine(Repo, "tools", "uninstall.ps1"), Path.Combine(dir, "uninstall.ps1"));
        var lines = Directory.GetFiles(dir).OrderBy(f => f).Select(f =>
        {
            using var s = File.OpenRead(f);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s)) + "  " + Path.GetFileName(f);
        });
        File.WriteAllLines(Path.Combine(dir, "SHA256SUMS.txt"), lines);
        return dir;
    }

    /// <summary>An earlier release (default: the 0.2.0 package kept in dist\).</summary>
    private static string OldRelease => Environment.GetEnvironmentVariable("ARMCHRO_E2E_OLD_RELEASE")
                                        ?? Path.Combine(Repo, "dist", "Armchro-0.2.0-win-x64", "Armchro.exe");

    /// <summary>The current release build (tools\build-release.ps1 output).</summary>
    private static string NewBuild => Path.Combine(Repo, "publish", "Armchro.exe");

    private (int Code, string Output) Run(string script, params string[] args)
    {
        var psi = new ProcessStartInfo("powershell.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script }.Concat(args))
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        p.WaitForExit(180_000);
        var text = stdout.Result + stderr.Result;
        _output.WriteLine($"> {Path.GetFileName(script)} {string.Join(' ', args.Where(a => !a.Contains(_root)))}\n{text}\n(exit {p.ExitCode})");
        return (p.ExitCode, text);
    }

    private string? InstalledVersion()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_registrySubKey + @"\Uninstall\ArmchroBrowser");
        return key?.GetValue("DisplayVersion") as string;
    }

    private static string Hash(string path)
    {
        using var s = File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(s));
    }

    [Fact]
    public void InstallUpgradeDowngradeRollback()
    {
        var oldPkg = Package(OldRelease, "pkg-old");
        var newPkg = Package(NewBuild, "pkg-new");
        var oldVersion = FileVersionInfo.GetVersionInfo(OldRelease);
        var newVersion = FileVersionInfo.GetVersionInfo(NewBuild);
        Assert.True(new Version(newVersion.FileVersion!) > new Version(oldVersion.FileVersion!), "the test needs an older release in publish\\");

        // Fresh install.
        Assert.Equal(0, Run(Path.Combine(oldPkg, "install.ps1"), Sandbox).Code);
        Assert.Equal(Hash(OldRelease), Hash(Path.Combine(InstallDir, "Armchro.exe")));
        Assert.True(File.Exists(Path.Combine(_root, "StartMenu", "Armchro.lnk")));
        Assert.StartsWith($"{oldVersion.FileMajorPart}.{oldVersion.FileMinorPart}", InstalledVersion());

        // Update: the new version replaces it, the old one is kept for rollback.
        var update = Run(Path.Combine(newPkg, "install.ps1"), Sandbox);
        Assert.Equal(0, update.Code);
        Assert.Contains("Browser engine: Microsoft Edge WebView2 Runtime", update.Output); // this PC's real runtime
        Assert.Equal(Hash(NewBuild), Hash(Path.Combine(InstallDir, "Armchro.exe")));
        Assert.Equal(Hash(OldRelease), Hash(Path.Combine(InstallDir, "Armchro.previous.exe")));
        Assert.StartsWith($"{newVersion.FileMajorPart}.{newVersion.FileMinorPart}", InstalledVersion());

        // Installing the older package again is refused (it would be a silent downgrade).
        var downgrade = Run(Path.Combine(oldPkg, "install.ps1"), Sandbox);
        Assert.Equal(1, downgrade.Code);
        Assert.Contains("older", downgrade.Output);
        Assert.Equal(Hash(NewBuild), Hash(Path.Combine(InstallDir, "Armchro.exe")));

        // Rollback restores the previous version (and keeps the newer one for going forward again).
        Assert.Equal(0, Run(Path.Combine(InstallDir, "install.ps1"), [.. Sandbox, "-Rollback"]).Code);
        Assert.Equal(Hash(OldRelease), Hash(Path.Combine(InstallDir, "Armchro.exe")));
        Assert.Equal(Hash(NewBuild), Hash(Path.Combine(InstallDir, "Armchro.previous.exe")));
        Assert.StartsWith($"{oldVersion.FileMajorPart}.{oldVersion.FileMinorPart}", InstalledVersion());
    }

    [Fact]
    public void DamagedOrModifiedPackageIsRefusedWithoutTouchingTheInstallation()
    {
        var good = Package(OldRelease, "pkg-good");
        Assert.Equal(0, Run(Path.Combine(good, "install.ps1"), Sandbox).Code);
        var before = Hash(Path.Combine(InstallDir, "Armchro.exe"));

        var tampered = Package(NewBuild, "pkg-tampered");
        using (var s = new FileStream(Path.Combine(tampered, "Armchro.exe"), FileMode.Open, FileAccess.ReadWrite))
        {
            s.Seek(-200, SeekOrigin.End);
            var b = s.ReadByte();
            s.Seek(-1, SeekOrigin.Current);
            s.WriteByte((byte)(b ^ 0xFF)); // one flipped byte, as from a damaged download or a patched file
        }

        var result = Run(Path.Combine(tampered, "install.ps1"), Sandbox);
        Assert.Equal(1, result.Code);
        Assert.Contains("does not match SHA256SUMS", result.Output);
        Assert.Equal(before, Hash(Path.Combine(InstallDir, "Armchro.exe")));

        var noSums = Package(NewBuild, "pkg-nosums");
        File.Delete(Path.Combine(noSums, "SHA256SUMS.txt"));
        Assert.Equal(1, Run(Path.Combine(noSums, "install.ps1"), Sandbox).Code);
        Assert.Equal(before, Hash(Path.Combine(InstallDir, "Armchro.exe")));
    }

    [Fact]
    public void FailedReplacementIsUndone()
    {
        var oldPkg = Package(OldRelease, "pkg-old");
        Assert.Equal(0, Run(Path.Combine(oldPkg, "install.ps1"), Sandbox).Code);

        var newPkg = Package(NewBuild, "pkg-new");

        // An antivirus scan or indexer reads the installed exe and blocks renaming it: the swap fails mid-way.
        using (new FileStream(Path.Combine(InstallDir, "Armchro.exe"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = Run(Path.Combine(newPkg, "install.ps1"), Sandbox);
            Assert.Equal(1, result.Code);
            Assert.Contains("undone", result.Output);
        }

        Assert.Equal(Hash(OldRelease), Hash(Path.Combine(InstallDir, "Armchro.exe")));
        Assert.False(File.Exists(Path.Combine(InstallDir, "Armchro.exe.new")));

        // A program holding it exclusively: nothing is changed, and the message says why.
        using (new FileStream(Path.Combine(InstallDir, "Armchro.exe"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var result = Run(Path.Combine(newPkg, "install.ps1"), Sandbox);
            Assert.Equal(1, result.Code);
            Assert.Contains("Nothing was changed", result.Output);
        }

        Assert.Equal(Hash(OldRelease), Hash(Path.Combine(InstallDir, "Armchro.exe")));

        // Once the file is free, the same package installs normally.
        Assert.Equal(0, Run(Path.Combine(newPkg, "install.ps1"), Sandbox).Code);
        Assert.Equal(Hash(NewBuild), Hash(Path.Combine(InstallDir, "Armchro.exe")));
    }

    /// <summary>An Authenticode-signed program from the installed WebView2 Runtime (signed by Microsoft).</summary>
    private static string SignedProgram()
    {
        var roots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) }
            .Select(p => Path.Combine(p, "Microsoft", "EdgeWebView", "Application"));
        return roots.Where(Directory.Exists)
            .SelectMany(r => Directory.GetFiles(r, "msedgewebview2.exe", SearchOption.AllDirectories))
            .First();
    }

    [Fact]
    public void SignatureChecks()
    {
        // A validly signed program is reported with its signer.
        var signed = Run(Path.Combine(Package(SignedProgram(), "pkg-signed"), "install.ps1"), Sandbox);
        Assert.Equal(0, signed.Code);
        Assert.Contains("Digital signature: valid", signed.Output);
        Assert.Contains("Microsoft", signed.Output);

        // A signed program modified afterwards, with SHA256SUMS.txt regenerated to match (what an attacker would
        // do): the checksums pass, the broken signature is refused, the installed version stays.
        var tamperedDir = Path.Combine(_root, "tampered-src");
        Directory.CreateDirectory(tamperedDir);
        var tampered = Path.Combine(tamperedDir, "Armchro.exe");
        File.Copy(SignedProgram(), tampered);
        using (var s = new FileStream(tampered, FileMode.Open, FileAccess.ReadWrite))
        {
            s.Seek(s.Length / 2, SeekOrigin.Begin);
            var b = s.ReadByte();
            s.Seek(-1, SeekOrigin.Current);
            s.WriteByte((byte)(b ^ 0xFF));
        }

        var broken = Run(Path.Combine(Package(tampered, "pkg-broken"), "install.ps1"), [.. Sandbox, "-AllowDowngrade", "-AllowSignerChange"]);
        Assert.Equal(1, broken.Code);
        Assert.Contains("signature of Armchro.exe is not valid", broken.Output);
        Assert.Equal(Hash(SignedProgram()), Hash(Path.Combine(InstallDir, "Armchro.exe")));

        // Replacing a signed installation with an unsigned build is refused unless explicitly allowed.
        var unsignedPkg = Package(NewBuild, "pkg-unsigned");
        var refused = Run(Path.Combine(unsignedPkg, "install.ps1"), [.. Sandbox, "-AllowDowngrade"]);
        Assert.Equal(1, refused.Code);
        Assert.Contains("Refusing to replace", refused.Output);
        var allowed = Run(Path.Combine(unsignedPkg, "install.ps1"), [.. Sandbox, "-AllowDowngrade", "-AllowSignerChange"]);
        Assert.Equal(0, allowed.Code);
        Assert.Contains("not digitally signed", allowed.Output);
    }

    /// <summary>
    /// The installer must say when Armchro cannot start, including when Windows lists a runtime whose files are
    /// missing (found in the clean-Windows test: Windows Sandbox inherits the host's registry entry, and the old
    /// registry-only check stayed silent). A throw-away registry key stands in for Windows' runtime entry.
    /// </summary>
    [Fact]
    public void MissingBrowserEngineIsReported()
    {
        var pkg = Package(NewBuild, "pkg");
        var keyPath = _registrySubKey + @"\RuntimeEntry";
        var runtimeArgs = new[] { "-RuntimeRegistryKeys", @"HKCU:\" + keyPath };
        var location = Path.Combine(_root, "EdgeWebView", "Application");
        static string Flat(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " "); // console line wrapping

        // No entry at all.
        var none = Run(Path.Combine(pkg, "install.ps1"), [.. Sandbox, .. runtimeArgs]);
        Assert.Equal(0, none.Code); // the installation itself succeeded
        Assert.Contains("Armchro cannot start yet", Flat(none.Output));
        Assert.Contains("not installed on this PC", Flat(none.Output));

        // An entry whose files are missing (Windows Sandbox, damaged installation).
        using (var key = Registry.CurrentUser.CreateSubKey(keyPath))
        {
            key.SetValue("pv", "1.2.3.4");
            key.SetValue("location", location);
        }

        var listedOnly = Run(Path.Combine(pkg, "install.ps1"), [.. Sandbox, .. runtimeArgs]);
        Assert.Equal(0, listedOnly.Code);
        Assert.Contains("Armchro cannot start yet", Flat(listedOnly.Output));
        Assert.Contains("lists version 1.2.3.4, but its files are missing", Flat(listedOnly.Output));
        Assert.Contains("developer.microsoft.com/microsoft-edge/webview2", Flat(listedOnly.Output));

        // The files exist: no warning, the version is reported.
        Directory.CreateDirectory(Path.Combine(location, "1.2.3.4"));
        File.WriteAllBytes(Path.Combine(location, "1.2.3.4", "msedgewebview2.exe"), []);
        var present = Run(Path.Combine(pkg, "install.ps1"), [.. Sandbox, .. runtimeArgs]);
        Assert.Equal(0, present.Code);
        Assert.Contains("Browser engine: Microsoft Edge WebView2 Runtime 1.2.3.4.", Flat(present.Output));
        Assert.DoesNotContain("cannot start", Flat(present.Output));
    }

    [Fact]
    public void UninstallKeepsDataByDefaultAndReportsWhatItCouldNotRemove()
    {
        Assert.Equal(0, Run(Path.Combine(Package(OldRelease, "pkg"), "install.ps1"), Sandbox).Code);
        Directory.CreateDirectory(Path.Combine(DataDir, "Profiles", "p1"));
        File.WriteAllText(Path.Combine(DataDir, "Profiles", "p1", "profile.db"), "user data");
        using (var run = Registry.CurrentUser.CreateSubKey(_registrySubKey + @"\Run"))
        {
            run.SetValue("ArmchroBrowser", $"\"{Path.Combine(InstallDir, "Armchro.exe")}\" --startup");
        }

        // Uninstall from the installed copy (the script deletes the folder it lives in).
        var result = Run(Path.Combine(InstallDir, "uninstall.ps1"), [.. Sandbox, "-DataDir", DataDir, "-WaitSeconds", "2"]);
        Assert.Equal(0, result.Code);
        Assert.False(Directory.Exists(InstallDir), "program folder still there");
        Assert.False(File.Exists(Path.Combine(_root, "StartMenu", "Armchro.lnk")));
        Assert.Null(InstalledVersion());
        using (var run = Registry.CurrentUser.OpenSubKey(_registrySubKey + @"\Run"))
        {
            Assert.Null(run?.GetValue("ArmchroBrowser"));
        }

        Assert.True(File.Exists(Path.Combine(DataDir, "Profiles", "p1", "profile.db")), "user data must be kept by default");
        Assert.Contains("Kept: your profiles", result.Output);

        // -RemoveUserData while a file is in use: not reported as success.
        using (new FileStream(Path.Combine(DataDir, "Profiles", "p1", "profile.db"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var partial = Run(Path.Combine(Repo, "tools", "uninstall.ps1"), [.. Sandbox, "-DataDir", DataDir, "-WaitSeconds", "2", "-RemoveUserData"]);
            Assert.Equal(1, partial.Code);
            Assert.Contains("NOT removed", partial.Output);
            Assert.DoesNotContain("Armchro was removed.", partial.Output);
        }

        var complete = Run(Path.Combine(Repo, "tools", "uninstall.ps1"), [.. Sandbox, "-DataDir", DataDir, "-WaitSeconds", "2", "-RemoveUserData"]);
        Assert.Equal(0, complete.Code);
        Assert.False(Directory.Exists(DataDir));
    }

    [Fact]
    public void UninstallLeavesAnotherCopysStartupEntryAlone()
    {
        Assert.Equal(0, Run(Path.Combine(Package(OldRelease, "pkg"), "install.ps1"), Sandbox).Code);
        using (var run = Registry.CurrentUser.CreateSubKey(_registrySubKey + @"\Run"))
        {
            run.SetValue("ArmchroBrowser", "\"D:\\Portable\\Armchro\\Armchro.exe\" --startup");
        }

        Assert.Equal(0, Run(Path.Combine(Repo, "tools", "uninstall.ps1"), [.. Sandbox, "-DataDir", DataDir, "-WaitSeconds", "2"]).Code);
        using var key = Registry.CurrentUser.OpenSubKey(_registrySubKey + @"\Run");
        Assert.Equal("\"D:\\Portable\\Armchro\\Armchro.exe\" --startup", key?.GetValue("ArmchroBrowser"));
    }

    public void Dispose()
    {
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(_registrySubKey, throwOnMissingSubKey: false);
            using var parent = Registry.CurrentUser.OpenSubKey(@"Software\ArmchroInstallTest", writable: true);
            if (parent is { SubKeyCount: 0 })
            {
                Registry.CurrentUser.DeleteSubKey(@"Software\ArmchroInstallTest", throwOnMissingSubKey: false);
            }
        }
        catch
        {
            // best effort
        }

        try
        {
            Directory.Delete(_root, true);
        }
        catch
        {
            // best effort
        }
    }
}
