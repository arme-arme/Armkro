using System.Diagnostics;
using Armkro.Core.Logging;

namespace Armkro.Core.Updates;

/// <summary>
/// Replaces Armkro.exe after Armkro has closed. Runs in a separate process started from the staged update (installing)
/// or from the backup (going back), because a running program cannot replace itself. Takes no paths from its command
/// line: everything comes from the Updates folder, and the update's signature and hash are checked once more here.
/// Any failure leaves the installed program as it was.
/// </summary>
public sealed class UpdateInstaller(UpdateFiles files, string selfPath, IReadOnlyList<string> trustedKeys)
{
    public const string InstallArgument = "--apply-update";
    public const string GoBackArgument = "--go-back";
    public const string RestoreSessionArgument = "--restore-session";

    /// <summary>After this many failed attempts the staged update is dropped instead of being tried at every exit.</summary>
    private const int MaxAttempts = 3;

    /// <summary>Folders of the browser engine that it can rebuild or download again; everything else is backed up.</summary>
    private static readonly HashSet<string> RebuildableEngineFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "GraphiteDawnCache", "ShaderCache",
        "component_crx_cache", "extensions_crx_cache", "WidevineCdm", "Subresource Filter", "BrowserMetrics", "Crashpad", "Speech Recognition", "hyphen-data",
    };

    private static readonly string[] DataFolders = ["Profiles", "Engine"];
    private static readonly string[] DataFiles = ["app.json", "profiles.json"];

    /// <summary>How long to wait for Armkro and its engine to let go of their files (shorter in tests).</summary>
    public TimeSpan WaitForClose { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Installs the staged update. Returns the action to finish (start Armkro again or not); never throws for an expected failure.</summary>
    public (PendingAction? Action, string? Error) Install()
    {
        var pending = files.ReadPending();
        if (pending is null)
        {
            return (null, "There is nothing to install.");
        }

        files.DeletePending();
        var before = files.ReadInstalled();
        string? backupFolder = null;
        try
        {
            if (!SamePath(selfPath, files.StagedExe))
            {
                throw new UpdateException("The update helper was started from an unexpected place.");
            }

            var manifest = files.ReadStaged(trustedKeys) ?? throw new UpdateException("There is no downloaded update.");
            if (manifest.BuildNumber <= pending.FromBuildNumber || manifest.BuildNumber <= before.SkipBuildNumber)
            {
                throw new UpdateException("The downloaded update is not newer than the installed version.");
            }

            WaitUntilClosed(pending);
            var dataBytes = DataFilesToCopy().Sum(f => f.Length);
            EnsureSpace(files.Folder, dataBytes + new FileInfo(pending.Target).Length);
            EnsureSpace(Path.GetDirectoryName(pending.Target)!, manifest.ExeBytes);

            var name = $"{pending.FromVersion}-{pending.FromBuildNumber}";
            backupFolder = files.BackupFolder(name);
            BackUp(pending, backupFolder);

            // Recorded before the program is replaced: if the new build cannot start properly, it finds this and goes back.
            files.Write(new InstalledUpdate
            {
                BuildId = manifest.BuildId,
                BuildNumber = manifest.BuildNumber,
                Backup = name,
                SkipBuildNumber = before.SkipBuildNumber,
            });
            Replace(pending.Target, manifest.ExeSha256);
            TryDelete(files.StagedManifest); // the program itself is still running from that folder; the next start removes it
            files.PruneBackups(DateTimeOffset.UtcNow);
            Log.Info($"Updated to {manifest.BuildId} (from {pending.FromBuildId}).");
            return (pending, null);
        }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException)
        {
            Log.Error("The update was not installed; the installed version is unchanged.", ex);
            if (backupFolder is not null)
            {
                UpdateFiles.DeleteFolder(backupFolder);
            }

            var attempts = before.FailedAttempts + 1;
            files.Write(before with
            {
                FailedAttempts = attempts >= MaxAttempts ? 0 : attempts,
                Message = "Armkro could not be updated; you still have the version you had. " + Sentence(ex.Message),
            });
            if (attempts >= MaxAttempts || ex is UpdateException)
            {
                TryDelete(files.StagedManifest); // downloaded and checked again at the next check for updates
            }

            return (pending, ex.Message);
        }
    }

    /// <summary>Puts the previous build back (and its browsing data, if asked for).</summary>
    public (PendingAction? Action, string? Error) GoBack()
    {
        var pending = files.ReadPending();
        if (pending is null)
        {
            return (null, "There is nothing to go back to.");
        }

        files.DeletePending();
        var installed = files.ReadInstalled();
        try
        {
            if (files.PreviousBuild() is not { } previous || !SamePath(selfPath, UpdateFiles.BackupExe(previous.Folder)))
            {
                throw new UpdateException("The backup of the previous version was not found.");
            }

            if (!UpdateFiles.HashMatches(selfPath, previous.Info.ExeSha256))
            {
                throw new UpdateException("The backup of the previous version is damaged.");
            }

            WaitUntilClosed(pending);
            EnsureSpace(Path.GetDirectoryName(pending.Target)!, new FileInfo(selfPath).Length);
            if (pending.RestoreData)
            {
                if (!previous.HasData)
                {
                    throw new UpdateException("The browsing data saved before the update no longer exists.");
                }

                RestoreData(UpdateFiles.BackupData(previous.Folder), () => Replace(pending.Target, previous.Info.ExeSha256));
            }
            else
            {
                Replace(pending.Target, previous.Info.ExeSha256);
            }

            files.Write(new InstalledUpdate
            {
                BuildId = previous.Info.BuildId,
                BuildNumber = previous.Info.BuildNumber,
                Confirmed = true,
                SkipBuildNumber = Math.Max(installed.SkipBuildNumber, pending.FromBuildNumber),
                Message = installed.Confirmed || installed.BuildNumber != pending.FromBuildNumber
                    ? $"Armkro went back to version {previous.Info.Version}. The version you left is not installed again; the next one will be."
                    : $"The last update did not start properly, so Armkro went back to version {previous.Info.Version}. Your tabs, bookmarks and settings were kept.",
            });
            Log.Info($"Went back from {pending.FromBuildId} to {previous.Info.BuildId}{(pending.RestoreData ? " with the browsing data from before the update" : string.Empty)}.");
            return (pending, null);
        }
        catch (Exception ex) when (ex is UpdateException or IOException or UnauthorizedAccessException)
        {
            Log.Error("Going back to the previous version failed; nothing was changed.", ex);

            // Confirmed: a build that cannot be replaced must not ask for it at every start.
            files.Write(installed with { Confirmed = true, Message = "Armkro could not go back to the previous version; nothing was changed. " + Sentence(ex.Message) });
            return (pending, ex.Message);
        }
    }

    /// <summary>
    /// Counts a start of a build that was just installed. Returns true if its earlier starts all failed (no window, or
    /// closed unexpectedly within seconds), so the previous build should be put back.
    /// </summary>
    public static bool ShouldGoBack(UpdateFiles files, long buildNumber)
    {
        var installed = files.ReadInstalled();
        if (installed.Confirmed || installed.BuildNumber != buildNumber || buildNumber == 0)
        {
            return false;
        }

        if (installed.UnconfirmedStarts >= 2 && files.PreviousBuild() is not null)
        {
            return true;
        }

        files.Write(installed with { UnconfirmedStarts = installed.UnconfirmedStarts + 1 });
        return false;
    }

    // ------------------------------------------------------------------ steps

    private void WaitUntilClosed(PendingAction pending)
    {
        if (!Path.IsPathFullyQualified(pending.Target) || !File.Exists(pending.Target)
            || !Path.GetExtension(pending.Target).Equals(".exe", StringComparison.OrdinalIgnoreCase) || SamePath(pending.Target, selfPath))
        {
            throw new UpdateException("The installed Armkro.exe was not found.");
        }

        var deadline = Stopwatch.StartNew();
        while (ProcessRuns(pending.ProcessId) || InUse(pending.Target))
        {
            if (deadline.Elapsed > WaitForClose)
            {
                throw new IOException("Armkro is still running.");
            }

            Thread.Sleep(250);
        }
    }

    private static bool ProcessRuns(int id)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return id != 0 && !process.HasExited && (process.ProcessName.StartsWith("Armkro", StringComparison.OrdinalIgnoreCase) || process.ProcessName.StartsWith("Armchro", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    /// <summary>A program that is running (from any data folder) cannot be opened for writing.</summary>
    private static bool InUse(string exe)
    {
        try
        {
            using var stream = new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    private void BackUp(PendingAction pending, string folder)
    {
        UpdateFiles.DeleteFolder(folder);
        Directory.CreateDirectory(folder);
        var exe = UpdateFiles.BackupExe(folder);
        File.Copy(pending.Target, exe, overwrite: true);
        var hash = UpdateFiles.Hash(pending.Target);
        if (!UpdateFiles.HashMatches(exe, hash))
        {
            throw new IOException("The backup of the installed version could not be verified.");
        }

        var data = UpdateFiles.BackupData(folder);
        foreach (var file in DataFilesToCopy())
        {
            CopyWhenFree(file.FullName, Path.Combine(data, Path.GetRelativePath(files.DataRoot, file.FullName)));
        }

        // Last: a folder without backup.json is an unfinished backup and is never used.
        files.Write(folder, new BuildBackup
        {
            Version = pending.FromVersion,
            BuildId = pending.FromBuildId,
            BuildNumber = pending.FromBuildNumber,
            ExeSha256 = hash,
            Created = DateTimeOffset.UtcNow,
        });
    }

    private void Replace(string target, string expectedSha256)
    {
        var incoming = target + ".new";
        try
        {
            using (var input = new FileStream(selfPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var output = new FileStream(incoming, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                input.CopyTo(output, 1 << 20);
                output.Flush(flushToDisk: true);
            }

            if (!UpdateFiles.HashMatches(incoming, expectedSha256))
            {
                throw new IOException("The new program could not be written correctly (disk error?).");
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(incoming, target, overwrite: true); // one step on the same drive: either the old or the new file is there
                    return;
                }
                catch (Exception ex) when (attempt < 5 && ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt >= 5)
                    {
                        throw;
                    }

                    Thread.Sleep(500); // an antivirus scan of the new file
                }
            }
        }
        finally
        {
            TryDelete(incoming);
        }
    }

    /// <summary>Moves today's data aside (it is kept), copies the saved data back, and undoes both if anything fails.</summary>
    private void RestoreData(string backup, Action replaceProgram)
    {
        UpdateFiles.DeleteFolder(files.ReplacedDataFolder);
        if (Directory.Exists(files.ReplacedDataFolder))
        {
            throw new IOException("An older copy of your data is in use.");
        }

        Directory.CreateDirectory(files.ReplacedDataFolder);
        var moved = new List<string>();
        try
        {
            foreach (var name in DataFolders.Concat(DataFiles))
            {
                var current = Path.Combine(files.DataRoot, name);
                if (Path.Exists(current))
                {
                    MoveWhenFree(current, Path.Combine(files.ReplacedDataFolder, name));
                    moved.Add(name);
                }
            }

            foreach (var file in new DirectoryInfo(backup).EnumerateFiles("*", SearchOption.AllDirectories))
            {
                CopyWhenFree(file.FullName, Path.Combine(files.DataRoot, Path.GetRelativePath(backup, file.FullName)));
            }

            replaceProgram();
        }
        catch
        {
            foreach (var name in moved)
            {
                var current = Path.Combine(files.DataRoot, name);
                if (Directory.Exists(current))
                {
                    UpdateFiles.DeleteFolder(current);
                }
                else
                {
                    File.Delete(current);
                }

                MoveWhenFree(Path.Combine(files.ReplacedDataFolder, name), current);
            }

            throw;
        }
    }

    /// <summary>Settings, profiles (bookmarks, history, tabs) and the engine's data (sign-ins, site storage), without caches.</summary>
    internal List<FileInfo> DataFilesToCopy()
    {
        var result = new List<FileInfo>();
        foreach (var name in DataFiles)
        {
            var file = new FileInfo(Path.Combine(files.DataRoot, name));
            if (file.Exists)
            {
                result.Add(file);
            }
        }

        foreach (var name in DataFolders)
        {
            Collect(new DirectoryInfo(Path.Combine(files.DataRoot, name)), name == "Engine" ? 0 : int.MinValue, result);
        }

        return result;
    }

    private static void Collect(DirectoryInfo folder, int engineDepth, List<FileInfo> result)
    {
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return; // links are not followed out of the data folder
        }

        result.AddRange(folder.EnumerateFiles());
        foreach (var sub in folder.EnumerateDirectories())
        {
            // Engine\EBWebView\<name> and Engine\EBWebView\WV2Profile_x\<name>; deeper names belong to web sites.
            if (engineDepth is 1 or 2 && RebuildableEngineFolders.Contains(sub.Name))
            {
                continue;
            }

            Collect(sub, engineDepth == int.MinValue ? engineDepth : engineDepth + 1, result);
        }
    }

    private void CopyWhenFree(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        WhenFree(() => File.Copy(source, destination, overwrite: true), source);
    }

    private void MoveWhenFree(string source, string destination) => WhenFree(() =>
    {
        if (Directory.Exists(source))
        {
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination, overwrite: true);
        }
    }, source);

    /// <summary>The browser engine ends a moment after Armkro and keeps its files open until then.</summary>
    private void WhenFree(Action action, string path)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                action();
                return;
            }
            catch (FileNotFoundException) when (!File.Exists(path))
            {
                return; // a temporary file that its owner removed meanwhile
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && waited.Elapsed < WaitForClose)
            {
                Thread.Sleep(300);
            }
        }
    }

    private static void EnsureSpace(string folder, long needed)
    {
        Directory.CreateDirectory(folder);
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
        if (free < needed + (500L << 20))
        {
            throw new IOException($"There is not enough free disk space ({needed >> 20} MB plus a reserve is needed).");
        }
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    private static string Sentence(string text) => text.TrimEnd().TrimEnd('.') + ".";

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"{Path.GetFileName(file)} is still in use and stays for now.");
        }
    }
}
