using System.Diagnostics;
using Armchro.Core.Logging;

namespace Armchro.Core.Security;

public enum DefenderScanOutcome
{
    Clean,
    ThreatFound,
    Failed,
    Unavailable,
}

public sealed record DefenderScanResult(DefenderScanOutcome Outcome, string Detail);

/// <summary>
/// Scans a downloaded file with Microsoft Defender's command-line scanner (MpCmdRun.exe).
/// Armchro does not contain an antivirus engine; when Defender is missing or disabled the result says so.
/// </summary>
public static class DefenderScanner
{
    private static string? _cachedPath;

    public static string? FindScanner()
    {
        if (_cachedPath != null && File.Exists(_cachedPath))
        {
            return _cachedPath;
        }

        try
        {
            var platform = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Microsoft", "Windows Defender", "Platform");
            if (Directory.Exists(platform))
            {
                var newest = Directory.GetDirectories(platform)
                    .Select(d => (Dir: d, Version: Version.TryParse(Path.GetFileName(d).Split('-')[0], out var v) ? v : new Version(0, 0)))
                    .OrderByDescending(x => x.Version)
                    .Select(x => Path.Combine(x.Dir, "MpCmdRun.exe"))
                    .FirstOrDefault(File.Exists);
                if (newest != null)
                {
                    return _cachedPath = newest;
                }
            }

            var programFiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
            if (File.Exists(programFiles))
            {
                return _cachedPath = programFiles;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not locate Microsoft Defender.", ex);
        }

        return null;
    }

    public static bool IsAvailable => FindScanner() != null;

    public static async Task<DefenderScanResult> ScanFileAsync(string path, CancellationToken cancellationToken = default)
    {
        var scanner = FindScanner();
        if (scanner is null)
        {
            return new DefenderScanResult(DefenderScanOutcome.Unavailable, "Microsoft Defender was not found on this PC.");
        }

        if (!File.Exists(path))
        {
            return new DefenderScanResult(DefenderScanOutcome.Failed, "The file no longer exists (it may have been removed by real-time protection).");
        }

        var psi = new ProcessStartInfo(scanner)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-Scan");
        psi.ArgumentList.Add("-ScanType");
        psi.ArgumentList.Add("3");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(path);

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
            {
                return new DefenderScanResult(DefenderScanOutcome.Failed, "The scanner could not be started.");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            var outputTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errorTask = process.StandardError.ReadToEndAsync(timeout.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // ignore
                }

                return new DefenderScanResult(DefenderScanOutcome.Failed, "The scan timed out.");
            }

            var output = (await outputTask.ConfigureAwait(false)) + (await errorTask.ConfigureAwait(false));
            return Interpret(process.ExitCode, output);
        }
        catch (Exception ex)
        {
            Log.Warn("Defender scan failed to run.", ex);
            return new DefenderScanResult(DefenderScanOutcome.Failed, ex.Message);
        }
    }

    internal static DefenderScanResult Interpret(int exitCode, string output)
    {
        var summary = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => l.Contains("threat", StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        return exitCode switch
        {
            0 => new DefenderScanResult(DefenderScanOutcome.Clean, "Microsoft Defender found no threats."),
            2 => new DefenderScanResult(DefenderScanOutcome.ThreatFound,
                string.IsNullOrEmpty(summary) ? "Microsoft Defender detected a threat in this file." : summary),
            _ when output.Contains("0x800106ba", StringComparison.OrdinalIgnoreCase) || output.Contains("not running", StringComparison.OrdinalIgnoreCase)
                => new DefenderScanResult(DefenderScanOutcome.Unavailable, "Microsoft Defender is turned off or another antivirus is active."),
            _ => new DefenderScanResult(DefenderScanOutcome.Failed, $"Scanner exit code {exitCode}. {summary}".Trim()),
        };
    }
}
