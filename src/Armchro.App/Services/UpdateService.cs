using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows.Threading;
using Armchro.App.Windows;
using Armchro.Core;
using Armchro.Core.Logging;
using Armchro.Core.Security;
using Armchro.Core.Updates;

namespace Armchro.App.Services;

public enum UpdatePhase
{
    Idle,
    Checking,
    Downloading,
    Ready,
}

/// <summary>
/// Looks for a newer signed Windows build, downloads and verifies it in the background, and has it installed when
/// Armchro closes (or restarts). The work after closing is done by <see cref="UpdateInstaller"/> in a helper process.
/// </summary>
public sealed class UpdateService
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromSeconds(90); // well after startup work has settled
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan ConfirmAfter = TimeSpan.FromSeconds(15);

    private readonly AppServices _services;
    private readonly DispatcherTimer _timer;
    private UpdateManifest? _ready;
    private bool _announced;
    private bool _windowShown;
    private bool _handedOver;

    public UpdateService(AppServices services)
    {
        _services = services;
        Files = new UpdateFiles(AppPaths.Root);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = FirstCheck };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = CheckInterval;
            if (_services.Settings.AutomaticUpdates)
            {
                await CheckAsync();
            }
        };
    }

    /// <summary>UTC build time of this program (yyyyMMddHHmm), or 0 for a build that was not made by tools/build-release.ps1.</summary>
    public static long BuildNumber { get; } =
        typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "ArmchroBuildNumber")?.Value is { } text
        && long.TryParse(text, out var number) ? number : 0;

    public static string BuildId { get; } =
        typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? App.Version;

    public UpdateFiles Files { get; }

    public UpdatePhase Phase { get; private set; }

    /// <summary>One sentence for the settings page.</summary>
    public string Status { get; private set; } = "Not checked yet.";

    public string? ReadyVersion => _ready?.Version;

    public event EventHandler? Changed;

    private static IReadOnlyList<string> TrustedKeys
    {
        get
        {
#if ARMCHRO_TESTHOOKS
            if (Environment.GetEnvironmentVariable("ARMCHRO_E2E_UPDATE_KEY") is { Length: > 0 } key)
            {
                return [key];
            }
#endif
            return UpdateKeys.Trusted;
        }
    }

    private static IUpdateSource Source
    {
        get
        {
#if ARMCHRO_TESTHOOKS
            if (Environment.GetEnvironmentVariable("ARMCHRO_E2E_UPDATE_DIR") is { Length: > 0 } folder)
            {
                return new FolderUpdateSource(folder);
            }
#endif
            return new GitHubUpdateSource();
        }
    }

    // ------------------------------------------------------------------ helper process and startup

    /// <summary>
    /// The helper process: replaces Armchro.exe (or puts the previous one back) after Armchro has closed, then starts it
    /// again if wanted. Returns null for a normal start.
    /// </summary>
    public static Action? HelperWork(string[] args)
    {
        var install = args is [UpdateInstaller.InstallArgument];
        if (!install && args is not [UpdateInstaller.GoBackArgument])
        {
            return null;
        }

        return () =>
        {
            var installer = new UpdateInstaller(new UpdateFiles(AppPaths.Root), App.ExecutablePath, TrustedKeys);
            var (action, _) = install ? installer.Install() : installer.GoBack();
            if (action is { Restart: true } && File.Exists(action.Target))
            {
                Process.Start(new ProcessStartInfo(action.Target, UpdateInstaller.RestoreSessionArgument) { UseShellExecute = false });
            }
        };
    }

    /// <summary>
    /// Called at every start, before anything else is loaded. True: this build was just installed and failed to start
    /// properly before, the previous one is being put back, and Armchro must exit now.
    /// </summary>
    public static bool GoBackAfterFailedStarts()
    {
        var files = new UpdateFiles(AppPaths.Root);
        if (!files.HasInstalledRecord || !UpdateInstaller.ShouldGoBack(files, BuildNumber))
        {
            return false;
        }

        Log.Error("The updated Armchro did not start properly twice; going back to the previous version.");
        return StartGoingBack(files, restoreData: false);
    }

    /// <summary>The first window is on screen: after some seconds without trouble the installed update counts as good.</summary>
    public void OnWindowShown()
    {
        if (_windowShown)
        {
            return;
        }

        _windowShown = true;
        _timer.Start();
        if (!Files.HasInstalledRecord && !Directory.Exists(Files.Folder))
        {
            return;
        }

        var confirm = new DispatcherTimer(DispatcherPriority.Background) { Interval = ConfirmAfter };
        confirm.Tick += (_, _) =>
        {
            confirm.Stop();
            ConfirmInstalled();
            TellMessage();
            _ = Task.Run(CleanUp);
        };
        confirm.Start();
    }

    private void ConfirmInstalled()
    {
        var installed = Files.ReadInstalled();
        if (!installed.Confirmed && installed.BuildNumber == BuildNumber && BuildNumber != 0)
        {
            Files.Write(installed with { Confirmed = true, UnconfirmedStarts = 0 });
            Log.Info($"The update to {BuildId} is running properly.");
            _services.LastActiveWindow?.ShowInfoBar($"Armchro was updated to version {App.Version}.", closeAfter: TimeSpan.FromSeconds(10));
        }
    }

    private void TellMessage()
    {
        var installed = Files.ReadInstalled();
        if (installed.Message is { } message && _services.LastActiveWindow is { } window)
        {
            window.ShowInfoBar(message, warning: true);
            Files.Write(installed with { Message = null });
        }
    }

    private void CleanUp()
    {
        try
        {
            if (!File.Exists(Files.StagedManifest))
            {
                Files.DeleteStaged();
            }

            Files.PruneBackups(DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            Log.Warn("Cleaning the update folder failed.", ex);
        }
    }

    // ------------------------------------------------------------------ checking and downloading

    /// <summary>Checks, downloads and verifies. Returns whether an update is ready to be installed.</summary>
    public async Task<bool> CheckAsync()
    {
        if (Phase is UpdatePhase.Checking or UpdatePhase.Downloading)
        {
            return false;
        }

        if (BuildNumber == 0)
        {
            Set(UpdatePhase.Idle, "This is a development build; it does not update itself.");
            return false;
        }

        Set(UpdatePhase.Checking, "Checking for updates…");
        try
        {
            var skip = Files.ReadInstalled().SkipBuildNumber;
            var manifest = await Task.Run(() => FindAndStageAsync(skip));
            if (manifest is null)
            {
                _ready = null;
                Set(UpdatePhase.Idle, $"Armchro is up to date (checked {DateTime.Now:t}).");
                return false;
            }

            _ready = manifest;
            Set(UpdatePhase.Ready, $"Version {manifest.Version} is ready. {WhenInstalled}");
            Announce(manifest);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("The update check failed.", ex);
            _ready = null;
            Set(UpdatePhase.Idle, ex is UpdateException ? ex.Message : "The update could not be downloaded: " + ex.Message);
            return false;
        }
    }

    private async Task<UpdateManifest?> FindAndStageAsync(long skipBuildNumber)
    {
        var folder = Files.DownloadFolder;
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        Directory.CreateDirectory(folder);
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(60));
            var source = Source;
            if (await source.FindAsync(folder, limit.Token) is not { } offer)
            {
                return null;
            }

            var manifest = UpdateManifest.Verify(offer.Manifest, offer.Signature, TrustedKeys);
            if (manifest.BuildNumber <= BuildNumber || manifest.BuildNumber <= skipBuildNumber)
            {
                return null;
            }

            if (StagedIs(manifest))
            {
                return manifest; // downloaded earlier
            }

            EnsureReplaceable();
            Report(UpdatePhase.Downloading, $"Downloading version {manifest.Version} ({manifest.PackageBytes >> 20} MB)…");
            await source.DownloadAsync(offer, manifest.Package, folder, limit.Token);
            var package = Path.Combine(folder, manifest.Package);
            Files.Stage(package, manifest, offer.Manifest, offer.Signature);

            // The signature already says who built it; Microsoft Defender still gets to look at it like at any download.
            var scan = await DefenderScanner.ScanFileAsync(Files.StagedExe, limit.Token);
            if (scan.Outcome == DefenderScanOutcome.ThreatFound || !File.Exists(Files.StagedExe))
            {
                Files.DeleteStaged();
                throw new UpdateException("Microsoft Defender objected to the update, so it was deleted.");
            }

            Log.Info($"Update {manifest.BuildId} downloaded and verified (Microsoft Defender: {scan.Outcome}).");
            return manifest;
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log.Warn("The download folder of the update could not be removed yet.", ex);
            }
        }
    }

    private bool StagedIs(UpdateManifest manifest)
    {
        try
        {
            return Files.ReadStaged(TrustedKeys) is { } staged && staged == manifest;
        }
        catch (UpdateException ex)
        {
            Log.Warn("The staged update is not usable and is downloaded again.", ex);
            return false;
        }
    }

    /// <summary>Fails early (before a long download) if Armchro.exe is in a folder this user cannot write to.</summary>
    private static void EnsureReplaceable()
    {
        var probe = App.ExecutablePath + ".new";
        try
        {
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException($"Armchro cannot update itself here: it may not write to {Path.GetDirectoryName(probe)}.", ex);
        }
    }

    private string WhenInstalled => _services.Settings.AutomaticUpdates ? "It is installed when you close Armchro." : "Restart Armchro here to install it.";

    private void Announce(UpdateManifest manifest)
    {
        if (_announced || _services.LastActiveWindow is not { IsClosing: false } window)
        {
            return;
        }

        _announced = true;
        window.ShowInfoBar($"Armchro {manifest.Version} is ready. {WhenInstalled}", "Restart now", () => _ = RestartAsync(window));
    }

    private void Report(UpdatePhase phase, string status) => App.Current.Dispatcher.BeginInvoke(() =>
    {
        if (Phase != UpdatePhase.Ready)
        {
            Set(phase, status);
        }
    });

    private void Set(UpdatePhase phase, string status)
    {
        Phase = phase;
        Status = status;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ installing and going back

    /// <summary>Closes Armchro, installs the update and opens the same windows and tabs again.</summary>
    public Task RestartAsync(MainWindow window) => CloseForAsync(window, () => StartInstalling(restart: true));

    public Task GoBackAsync(MainWindow window, bool restoreData) => CloseForAsync(window, () => StartGoingBack(Files, restoreData));

    private async Task CloseForAsync(MainWindow window, Func<bool> startHelper)
    {
        if (_handedOver || !await window.ConfirmExitAsync() || !window.ConfirmCancelDownloads())
        {
            return; // the user kept a page with typed text or a running download
        }

        _services.SaveAndFreezeSessions();
        if (!startHelper())
        {
            _services.UnfreezeSessions();
            window.ShowInfoBar("The update helper could not be started; nothing was changed.", warning: true);
            return;
        }

        _handedOver = true;
        foreach (var open in _services.Windows.ToList())
        {
            open.ForceClose();
        }
    }

    /// <summary>Called when Armchro exits: installs a waiting update. Not while Windows is shutting down (the helper would be cut off).</summary>
    public void OnExit()
    {
        _timer.Stop();
        if (_windowShown && Files.HasInstalledRecord)
        {
            var installed = Files.ReadInstalled();
            if (!installed.Confirmed && installed.BuildNumber == BuildNumber)
            {
                Files.Write(installed with { Confirmed = true, UnconfirmedStarts = 0 }); // used and closed normally
            }
        }

        if (!_handedOver && !MainWindow.SessionEnding && _ready is not null && _services.Settings.AutomaticUpdates)
        {
            StartInstalling(restart: false);
        }
    }

    private bool StartInstalling(bool restart)
    {
        try
        {
            if (Files.ReadStaged(TrustedKeys) is null)
            {
                return false;
            }

            Files.Write(Pending(restart, restoreData: false));
            StartHelper(Files.StagedExe, UpdateInstaller.InstallArgument);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("The update could not be started.", ex);
            return false;
        }
    }

    private static bool StartGoingBack(UpdateFiles files, bool restoreData)
    {
        try
        {
            if (files.PreviousBuild() is not { } previous || !UpdateFiles.HashMatches(UpdateFiles.BackupExe(previous.Folder), previous.Info.ExeSha256))
            {
                return false;
            }

            files.Write(Pending(restart: true, restoreData));
            StartHelper(UpdateFiles.BackupExe(previous.Folder), UpdateInstaller.GoBackArgument);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("Going back to the previous version could not be started.", ex);
            return false;
        }
    }

    private static PendingAction Pending(bool restart, bool restoreData) => new()
    {
        Target = App.ExecutablePath,
        ProcessId = Environment.ProcessId,
        FromVersion = App.Version,
        FromBuildId = BuildId,
        FromBuildNumber = BuildNumber,
        Restart = restart,
        RestoreData = restoreData,
    };

    private static void StartHelper(string program, string argument)
        => Process.Start(new ProcessStartInfo(program, argument) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(program)! })?.Dispose();
}
