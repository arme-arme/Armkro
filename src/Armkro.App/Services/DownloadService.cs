using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Armkro.App.Infrastructure;
using Armkro.Core;
using Armkro.Core.Data;
using Armkro.Core.Logging;
using Armkro.Core.Navigation;
using Armkro.Core.Platform;
using Armkro.Core.Security;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;

namespace Armkro.App.Services;

public sealed class DownloadItem : ObservableObject
{
    private double _speed;
    private long _lastBytes;
    private DateTime _lastSample = DateTime.UtcNow;

    public DownloadItem(DownloadRecord record) => Record = record;

    public DownloadRecord Record { get; }

    public CoreWebView2DownloadOperation? Operation { get; set; }

    public CoreWebView2? Owner { get; set; }

    public string FileName => Path.GetFileName(Record.FilePath);

    public string Source => Uri.TryCreate(Record.Url, UriKind.Absolute, out var u) && !string.IsNullOrEmpty(u.Host) ? u.Host : Record.Url;

    public bool IsActive => Record.State is DownloadState.InProgress or DownloadState.Paused;

    public bool IsIndeterminate => Record.State == DownloadState.InProgress && (Record.TotalBytes is null or <= 0);

    public double Progress => Record.TotalBytes is > 0 ? Math.Clamp(Record.ReceivedBytes * 100.0 / Record.TotalBytes.Value, 0, 100) : 0;

    public bool CanPause => Record.State == DownloadState.InProgress && Operation != null;

    public bool CanResume => Operation != null && (Record.State == DownloadState.Paused || (Record.State == DownloadState.Interrupted && Operation.CanResume));

    public bool CanCancel => IsActive && Operation != null;

    /// <summary>
    /// The finished file is still being checked (Mark of the Web, the disguise check, Microsoft Defender). Saved with
    /// the download, so checks cut short by closing Armkro run again at the next start; until then it cannot be opened.
    /// </summary>
    public bool ChecksPending => Record.State == DownloadState.Completed && Record.ScanStatus == ScanStatus.Scanning;

    public bool CanOpen => Record.State == DownloadState.Completed && !ChecksPending && File.Exists(Record.FilePath);

    public bool CanShowInFolder => File.Exists(Record.FilePath) || Directory.Exists(Path.GetDirectoryName(Record.FilePath));

    public bool IsDangerous => !string.IsNullOrEmpty(Record.Danger);

    public bool IsBlocked => Record.State == DownloadState.Blocked || Record.ScanStatus == ScanStatus.ThreatDetected;

    /// <summary>
    /// The engine shows its own download panel for this file, because Microsoft Defender SmartScreen may ask the
    /// user to keep or delete it there. Armkro never makes that decision for the user.
    /// </summary>
    public bool UsesEngineUi { get; set; }

    /// <summary>When bytes last arrived (used to notice a held download whose size the server did not announce).</summary>
    public DateTime LastProgress { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// All bytes have arrived but the engine has not released the file: a security check or a SmartScreen
    /// decision is pending. Without an announced size, a file the engine may hold that has stopped growing
    /// for three seconds counts as held.
    /// </summary>
    /// <remarks>
    /// Measured with WebView2 150: while SmartScreen holds a program the engine reports 0 bytes received even
    /// though the complete file is already at its final path, so that is checked as well.
    /// </remarks>
    public bool IsHeld => Record.State == DownloadState.InProgress && Operation != null
                          && ((Record.TotalBytes is > 0 && Record.ReceivedBytes >= Record.TotalBytes)
                              || (UsesEngineUi && DateTime.UtcNow - LastProgress > TimeSpan.FromSeconds(3) && File.Exists(Record.FilePath)));

    /// <summary>"Review" opens the engine's download panel, where SmartScreen's Keep/Delete choice is made.</summary>
    public bool CanReview => UsesEngineUi && IsActive && Owner != null;

    public string StatusText
    {
        get
        {
            var size = Record.TotalBytes is > 0
                ? $"{CpuSampler.FormatBytes(Record.ReceivedBytes)} of {CpuSampler.FormatBytes(Record.TotalBytes.Value)}"
                : CpuSampler.FormatBytes(Record.ReceivedBytes);
            return Record.State switch
            {
                DownloadState.InProgress when IsHeld => UsesEngineUi
                    ? "Waiting for your decision · Microsoft Defender SmartScreen checked this file. Use Review to keep or delete it."
                    : "Waiting for the security check to finish",
                DownloadState.InProgress => _speed > 0 ? $"{size} · {CpuSampler.FormatBytes((long)_speed)}/s" : size,
                DownloadState.Paused => "Paused · " + size,
                DownloadState.Cancelled => "Cancelled",
                DownloadState.Interrupted => "Failed" + (Record.ScanDetail is { Length: > 0 } d ? " · " + d : string.Empty),
                DownloadState.Blocked => "Blocked · " + (Record.ScanDetail ?? "threat detected"),
                DownloadState.Completed => Record.ScanStatus switch
                {
                    ScanStatus.Scanning => "Checking the file for threats…",
                    ScanStatus.Clean => $"{CpuSampler.FormatBytes(Record.ReceivedBytes)} · Scanned: no threats found",
                    ScanStatus.ThreatDetected => "Threat detected · " + Record.ScanDetail,
                    ScanStatus.Failed => $"{CpuSampler.FormatBytes(Record.ReceivedBytes)} · Scan failed: {Record.ScanDetail}",
                    ScanStatus.Unavailable => $"{CpuSampler.FormatBytes(Record.ReceivedBytes)} · Not scanned: {Record.ScanDetail}",
                    _ => File.Exists(Record.FilePath) ? CpuSampler.FormatBytes(Record.ReceivedBytes) : "File deleted or moved",
                },
                _ => string.Empty,
            };
        }
    }

    /// <summary>What a screen reader announces for the row: file, state and any security warning.</summary>
    public string AccessibleName => FileName + ", " + StatusText + (IsDangerous ? ". Warning: " + Record.Danger : string.Empty);

    public override string ToString() => AccessibleName; // lists without their own item names (sidebar, library)

    internal void SampleSpeed()
    {
        var now = DateTime.UtcNow;
        var dt = (now - _lastSample).TotalSeconds;
        if (dt >= 0.5)
        {
            var instant = (Record.ReceivedBytes - _lastBytes) / dt;
            _speed = _speed <= 0 ? instant : (_speed * 0.6) + (instant * 0.4);
            _lastBytes = Record.ReceivedBytes;
            _lastSample = now;
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Progress));
        OnPropertyChanged(nameof(IsIndeterminate));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanPause));
        OnPropertyChanged(nameof(CanResume));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(CanOpen));
        OnPropertyChanged(nameof(CanShowInFolder));
        OnPropertyChanged(nameof(IsDangerous));
        OnPropertyChanged(nameof(IsBlocked));
        OnPropertyChanged(nameof(IsHeld));
        OnPropertyChanged(nameof(CanReview));
        OnPropertyChanged(nameof(FileName));
        OnPropertyChanged(nameof(AccessibleName));
    }
}

/// <summary>
/// Download manager: decides where files go, tracks progress, applies the Mark of the Web,
/// flags risky file types and scans finished files with Microsoft Defender.
/// </summary>
public sealed class DownloadService
{
    private readonly ProfileContext _context;
    private readonly bool _persistent;
    private readonly System.Windows.Threading.DispatcherTimer _activityTimer;

    public DownloadService(ProfileContext context, bool persistent)
    {
        _context = context;
        _persistent = persistent;
        if (persistent)
        {
            foreach (var record in context.Db.Downloads.List(200))
            {
                Items.Add(new DownloadItem(record));
            }

            if (Items.Any(i => i.ChecksPending))
            {
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(async () => await ResumeChecksAsync(),
                    System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        // Held downloads raise no events; refresh active items once a second so their status stays truthful.
        _activityTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _activityTimer.Tick += (_, _) =>
        {
            var active = Items.Where(i => i.IsActive).ToList();
            foreach (var item in active)
            {
                if (item.Operation is { } op && (long)op.BytesReceived != item.Record.ReceivedBytes)
                {
                    item.Record.ReceivedBytes = (long)op.BytesReceived;
                    item.LastProgress = DateTime.UtcNow;
                }

                item.Refresh();
            }

            if (active.Count == 0)
            {
                _activityTimer.Stop();
            }
        };
    }

    public ObservableCollection<DownloadItem> Items { get; } = new();

    public int ActiveCount => Items.Count(i => i.IsActive);

    public event EventHandler<DownloadItem>? Started;

    public event EventHandler<DownloadItem>? Finished;

    /// <summary>Raised when the last running download owned by a web view finishes (so a closed tab's engine can be released).</summary>
    public event EventHandler<CoreWebView2>? OwnerIdle;

    public bool HasActiveDownloads(CoreWebView2? owner)
        => owner != null && Items.Any(i => i.IsActive && ReferenceEquals(i.Owner, owner));

    public async void HandleDownloadStarting(CoreWebView2 sender, CoreWebView2DownloadStartingEventArgs e, Window owner)
    {
        var deferral = e.GetDeferral();
        try
        {
            e.Handled = true; // Armkro's download UI instead of the engine's panel (except for risky files, below)
            var settings = _context.Settings;
            var operation = e.DownloadOperation;
            var folder = settings.Downloads.Folder;
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                folder = AppPaths.DefaultDownloadsFolder;
            }

            var suggestedName = SanitizeFileName(Path.GetFileName(e.ResultFilePath));
            string target;
            if (settings.Downloads.AskWhereToSave)
            {
                var dialog = new SaveFileDialog
                {
                    FileName = suggestedName,
                    InitialDirectory = folder,
                    Title = "Save download",
                    Filter = "All files|*.*",
                };
                if (dialog.ShowDialog(owner) != true)
                {
                    e.Cancel = true;
                    return;
                }

                target = dialog.FileName;
            }
            else
            {
                Directory.CreateDirectory(folder);
                target = UniquePath(Path.Combine(folder, suggestedName));
            }

            e.ResultFilePath = target;
            var risk = DownloadRiskAnalyzer.Analyze(target, operation.Uri, operation.MimeType);

            // Microsoft Defender SmartScreen can hold a program until the user chooses Keep or Delete, and that
            // choice exists only in the engine's own download panel. For every file that can run code the panel
            // is therefore shown (it opens by itself); Armkro's list mirrors the download and offers "Review" to
            // reopen the panel. SmartScreen's verdict is never accepted on the user's behalf.
            var engineUi = risk.Risk == DownloadRisk.Dangerous;
            e.Handled = !engineUi;
            var record = new DownloadRecord
            {
                Url = UrlPrivacy.StripCredentials(operation.Uri),
                FilePath = target,
                MimeType = operation.MimeType,
                TotalBytes = operation.TotalBytesToReceive is ulong total && total > 0 ? (long)total : null,
                State = DownloadState.InProgress,
                Started = DateTime.Now,
                Danger = settings.Security.WarnDangerousDownloads && risk.Warn ? risk.Reason : null,
            };

            var item = new DownloadItem(record) { Operation = operation, Owner = sender, UsesEngineUi = engineUi };
            if (_persistent)
            {
                _context.Db.Downloads.Insert(record);
            }

            Items.Insert(0, item);
            var pageUrl = UrlPrivacy.StripCredentials(sender.Source);
            operation.BytesReceivedChanged += (_, _) =>
            {
                record.ReceivedBytes = operation.BytesReceived;
                item.LastProgress = DateTime.UtcNow;
                if (operation.TotalBytesToReceive is ulong t && t > 0)
                {
                    record.TotalBytes = (long)t;
                }

                item.SampleSpeed();
                item.Refresh();
            };
            operation.StateChanged += (_, _) => OnStateChanged(item, operation, pageUrl, risk);

            if (risk.Warn)
            {
                LogSecurity(SecurityEventKinds.DangerousDownload, SecuritySeverity.Warning, operation.Uri, $"{item.FileName}: {risk.Reason}");
            }
            else if (risk.Risk == DownloadRisk.Caution && operation.Uri.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            {
                LogSecurity(SecurityEventKinds.InsecureDownload, SecuritySeverity.Info, operation.Uri, item.FileName);
            }

            _activityTimer.Start();
            Started?.Invoke(this, item);
        }
        catch (Exception ex)
        {
            // Fail closed: a download that cannot be tracked would get no list entry, no checks and no scan.
            e.Cancel = true;
            Log.Error("Download could not be started, so it was stopped.", ex);
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void OnStateChanged(DownloadItem item, CoreWebView2DownloadOperation operation, string? pageUrl, DownloadRiskReport risk)
    {
        var record = item.Record;
        record.ReceivedBytes = operation.BytesReceived;
        switch (operation.State)
        {
            case CoreWebView2DownloadState.InProgress:
                record.State = DownloadState.InProgress;
                break;
            case CoreWebView2DownloadState.Interrupted:
                var reason = operation.InterruptReason;
                record.State = reason switch
                {
                    CoreWebView2DownloadInterruptReason.UserCanceled => DownloadState.Cancelled,
                    CoreWebView2DownloadInterruptReason.UserPaused => DownloadState.Paused,
                    // Antivirus (Microsoft Defender via the Windows attachment check), SmartScreen or policy said no.
                    CoreWebView2DownloadInterruptReason.FileMalicious or CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed
                        or CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => DownloadState.Blocked,
                    _ => DownloadState.Interrupted,
                };
                if (record.State is DownloadState.Interrupted or DownloadState.Blocked)
                {
                    record.ScanDetail = Describe(reason);
                }

                if (record.State == DownloadState.Blocked)
                {
                    LogSecurity(SecurityEventKinds.DownloadThreat, SecuritySeverity.Critical, record.Url, $"{item.FileName}: {record.ScanDetail}");
                }

                record.Ended = record.State is DownloadState.Cancelled or DownloadState.Interrupted or DownloadState.Blocked ? DateTime.Now : null;
                break;
            case CoreWebView2DownloadState.Completed:
                record.State = DownloadState.Completed;
                record.Ended = DateTime.Now;
                record.FilePath = operation.ResultFilePath;
                break;
        }

        Save(item);
        item.Refresh();

        if (record.State is DownloadState.Cancelled or DownloadState.Interrupted or DownloadState.Completed)
        {
            if (item.Owner is { } owner && !HasActiveDownloads(owner))
            {
                OwnerIdle?.Invoke(this, owner);
            }
        }

        if (record.State == DownloadState.Completed)
        {
            await PostProcessAsync(item, pageUrl, risk);
            Finished?.Invoke(this, item);
        }
    }

    private async Task PostProcessAsync(DownloadItem item, string? pageUrl, DownloadRiskReport risk)
    {
        var record = item.Record;
        record.ScanStatus = ScanStatus.Scanning; // saved: until the checks end the file cannot be opened, even after a restart
        Save(item);
        item.Refresh();
        try
        {
            await CheckFinishedFileAsync(item, pageUrl, risk);
        }
        catch (Exception ex)
        {
            Log.Error("A downloaded file could not be checked.", ex);
            record.ScanStatus = ScanStatus.Failed;
            record.ScanDetail = "the check could not be completed";
        }

        if (record.ScanStatus == ScanStatus.Scanning)
        {
            record.ScanStatus = ScanStatus.NotScanned; // checks done; Defender scanning is turned off
        }

        Save(item);
        item.Refresh();
    }

    /// <summary>Runs the checks again for files whose checks were cut short when Armkro closed.</summary>
    private async Task ResumeChecksAsync()
    {
        foreach (var item in Items.Where(i => i.ChecksPending).ToList())
        {
            if (!File.Exists(item.Record.FilePath))
            {
                item.Record.ScanStatus = ScanStatus.Failed;
                item.Record.ScanDetail = "the file was removed before it could be checked";
                Save(item);
                item.Refresh();
                continue;
            }

            var record = item.Record;
            await PostProcessAsync(item, null, DownloadRiskAnalyzer.Analyze(record.FilePath, record.Url, record.MimeType));
        }
    }

    private async Task CheckFinishedFileAsync(DownloadItem item, string? pageUrl, DownloadRiskReport risk)
    {
        var record = item.Record;
        var settings = _context.Settings.Security;
        if (settings.AddMarkOfTheWeb)
        {
            // The engine normally writes the mark itself; this covers the cases where it did not. Private
            // windows get the zone only, never the addresses they visited.
            MarkOfTheWeb.Apply(record.FilePath, _persistent ? record.Url : null, _persistent ? pageUrl : null);
        }

        // Second opinion on the finished file: a Windows program behind a harmless name, programs inside a ZIP.
        var content = await Task.Run(() => DownloadRiskAnalyzer.AnalyzeContent(record.FilePath, risk));
        if (!ReferenceEquals(content, risk) && content.Warn && settings.WarnDangerousDownloads)
        {
            record.Danger = content.Reason;
            Save(item);
            item.Refresh();
            LogSecurity(SecurityEventKinds.DangerousDownload, SecuritySeverity.Warning, record.Url, $"{item.FileName}: {content.Reason}");
        }

        if (!settings.ScanDownloadsWithDefender)
        {
            return;
        }

        if (!File.Exists(record.FilePath))
        {
            record.ScanStatus = ScanStatus.Failed;
            record.ScanDetail = "the file was removed right after downloading (possibly by real-time antivirus protection)";
            Save(item);
            item.Refresh();
            LogSecurity(SecurityEventKinds.DownloadScanFailed, SecuritySeverity.Warning, record.Url, $"{item.FileName}: {record.ScanDetail}");
            return;
        }

        record.ScanStatus = ScanStatus.Scanning;
        item.Refresh();
        var result = await DefenderScanner.ScanFileAsync(record.FilePath);
        if (result.Outcome == DefenderScanOutcome.Clean && !File.Exists(record.FilePath))
        {
            // "Clean" with the file gone: Defender removed what it found (MpCmdRun reports that as success).
            result = new DefenderScanResult(DefenderScanOutcome.ThreatFound, "Microsoft Defender removed this file as a threat.");
        }

        switch (result.Outcome)
        {
            case DefenderScanOutcome.Clean:
                record.ScanStatus = ScanStatus.Clean;
                record.ScanDetail = null;
                LogSecurity(SecurityEventKinds.DownloadScanClean, SecuritySeverity.Info, record.Url, item.FileName);
                break;
            case DefenderScanOutcome.ThreatFound:
                record.ScanStatus = ScanStatus.ThreatDetected;
                record.State = DownloadState.Blocked;
                record.ScanDetail = result.Detail;
                LogSecurity(SecurityEventKinds.DownloadThreat, SecuritySeverity.Critical, record.Url, $"{item.FileName}: {result.Detail}");
                break;
            case DefenderScanOutcome.Unavailable:
                record.ScanStatus = ScanStatus.Unavailable;
                record.ScanDetail = result.Detail;
                break;
            default:
                record.ScanStatus = ScanStatus.Failed;
                record.ScanDetail = result.Detail;
                LogSecurity(SecurityEventKinds.DownloadScanFailed, SecuritySeverity.Warning, record.Url, $"{item.FileName}: {result.Detail}");
                break;
        }

        Save(item);
        item.Refresh();
    }

    public void Pause(DownloadItem item)
    {
        if (item.CanPause)
        {
            item.Operation!.Pause();
        }
    }

    public void Resume(DownloadItem item)
    {
        if (item.CanResume)
        {
            item.Operation!.Resume();
        }
    }

    /// <summary>
    /// Shows the engine's download panel, where SmartScreen's Keep/Delete decision is made: the window and tab that
    /// started the download come to the front first (the panel belongs to that page and is drawn only while it
    /// is visible), also when that tab has been closed in the meantime.
    /// </summary>
    public static bool Review(DownloadItem item)
    {
        if (!item.CanReview)
        {
            return false;
        }

        foreach (var window in App.Services.Windows.ToList())
        {
            if (window.ShowEngineDownloadPanel(item.Owner!))
            {
                return true;
            }
        }

        Log.Warn("The page that started a download held by SmartScreen is gone; its download panel cannot be shown.");
        return false;
    }

    public void Cancel(DownloadItem item)
    {
        if (item.CanCancel)
        {
            item.Operation!.Cancel();
        }
    }

    public bool Open(DownloadItem item, Window owner)
    {
        if (!item.CanOpen || item.IsBlocked)
        {
            return false;
        }

        if (item.IsDangerous && !Dialogs.Confirm(owner, "Open this file?",
                $"{item.FileName}\n\n{item.Record.Danger}\n\nOnly open it if you trust {item.Source}.", "Open", danger: true))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(item.Record.FilePath) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Dialogs.Error(owner, "The file could not be opened.", ex.Message);
            return false;
        }
    }

    public static void ShowInFolder(DownloadItem item)
    {
        try
        {
            if (File.Exists(item.Record.FilePath))
            {
                // Full path: a bare "explorer.exe" is looked up in Armkro's own folder first.
                Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{item.Record.FilePath}\"");
            }
            else if (Path.GetDirectoryName(item.Record.FilePath) is { } dir && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not open the download folder.", ex);
        }
    }

    public void Remove(DownloadItem item)
    {
        if (item.IsActive)
        {
            return;
        }

        Items.Remove(item);
        if (_persistent)
        {
            _context.Db.Downloads.Delete(item.Record.Id);
        }
    }

    public void ClearFinished()
    {
        foreach (var item in Items.Where(i => !i.IsActive).ToList())
        {
            Items.Remove(item);
        }

        if (_persistent)
        {
            _context.Db.Downloads.ClearFinished();
        }
    }

    private void Save(DownloadItem item)
    {
        if (!_persistent || item.Record.Id == 0)
        {
            return;
        }

        try
        {
            _context.Db.Downloads.Update(item.Record);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not save download state.", ex);
        }
    }

    private void LogSecurity(string kind, SecuritySeverity severity, string url, string detail)
    {
        if (!_persistent)
        {
            return;
        }

        try
        {
            _context.Db.SecurityEvents.Add(kind, severity, url, detail);
        }
        catch (Exception ex)
        {
            Log.Warn("Could not record a security event.", ex);
        }
    }

    private static string Describe(CoreWebView2DownloadInterruptReason reason) => reason switch
    {
        CoreWebView2DownloadInterruptReason.FileNoSpace => "disk full",
        CoreWebView2DownloadInterruptReason.FileAccessDenied => "access denied",
        CoreWebView2DownloadInterruptReason.FileBlockedByPolicy => "blocked by Windows security policy",
        CoreWebView2DownloadInterruptReason.FileSecurityCheckFailed => "blocked by Microsoft Defender or another antivirus check",
        CoreWebView2DownloadInterruptReason.FileTooLarge => "file too large",
        CoreWebView2DownloadInterruptReason.FileMalicious => "blocked as malware",
        CoreWebView2DownloadInterruptReason.NetworkFailed or CoreWebView2DownloadInterruptReason.NetworkDisconnected => "network error",
        CoreWebView2DownloadInterruptReason.NetworkTimeout => "network timeout",
        CoreWebView2DownloadInterruptReason.ServerUnauthorized or CoreWebView2DownloadInterruptReason.ServerForbidden => "the server refused the download",
        CoreWebView2DownloadInterruptReason.ServerBadContent => "file not available on the server",
        CoreWebView2DownloadInterruptReason.DownloadProcessCrashed => "the download process crashed",
        CoreWebView2DownloadInterruptReason.UserShutdown => "the browser was closed",
        _ => reason.ToString(),
    };

    private static string SanitizeFileName(string name) => DownloadRiskAnalyzer.SanitizeFileName(name);

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; i < 10000; i++)
        {
            var candidate = Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(dir, $"{stem} ({Guid.NewGuid():N}){ext}");
    }
}

