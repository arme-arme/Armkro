using System.Diagnostics;

namespace Armkro.Core;

/// <summary>
/// Armkro was called Armchro until version 0.6.0 and kept its data in %LOCALAPPDATA%\Armchro. On the first start after
/// the rename that folder is renamed to %LOCALAPPDATA%\Armkro (a rename on the same disk: nothing is copied, nothing can
/// be half-moved), and a directory junction is left at the old place so that an older version started later (for
/// example through "Go back to the previous version") still finds the same data. If the folder cannot be renamed (an
/// old version still has files open), it is used where it is and the rename is tried again at the next start.
/// </summary>
public static class LegacyDataFolder
{
    public static (string Root, string? Note) Resolve(string legacy, string current)
    {
        if (!Directory.Exists(legacy) || IsLink(legacy))
        {
            return (current, null);
        }

        if (Directory.Exists(current))
        {
            if (Directory.EnumerateFileSystemEntries(current).Any())
            {
                return (current, $"Both {legacy} and {current} exist; {current} is used and {legacy} is left alone.");
            }

            try
            {
                Directory.Delete(current); // empty: nothing is lost, and the real data can take its place
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (current, $"{current} is empty but could not be replaced by {legacy} ({ex.Message}).");
            }
        }

        try
        {
            Directory.Move(legacy, current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (legacy, $"The data folder {legacy} could not be renamed to {current} ({ex.Message}); it is used where it is for now.");
        }

        var linked = TryCreateJunction(legacy, current);
        return (current, $"Renamed the data folder {legacy} to {current}"
            + (linked ? ", with a link at the old place for older versions." : "; the link at the old place could not be made."));
    }

    public static bool IsLink(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists && (info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget != null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A junction (not a symbolic link) needs no administrator rights or developer mode.</summary>
    internal static bool TryCreateJunction(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Environment.SystemDirectory,
            };
            foreach (var argument in new[] { "/d", "/c", "mklink", "/J", link, target })
            {
                start.ArgumentList.Add(argument);
            }

            using var process = Process.Start(start);
            if (process == null)
            {
                return false;
            }

            process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            return process.WaitForExit(10_000) && process.ExitCode == 0 && IsLink(link);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false;
        }
    }
}
