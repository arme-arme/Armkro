using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Armkro.Core.Logging;

namespace Armkro.Core.Updates;

/// <summary>What the update helper has to do once Armkro has closed. Written by Armkro right before it exits.</summary>
public sealed record PendingAction
{
    /// <summary>The Armkro.exe to replace.</summary>
    public string Target { get; init; } = string.Empty;

    public int ProcessId { get; init; }

    public string FromVersion { get; init; } = string.Empty;

    public string FromBuildId { get; init; } = string.Empty;

    public long FromBuildNumber { get; init; }

    /// <summary>Start Armkro again afterwards (the user chose "Restart now").</summary>
    public bool Restart { get; init; }

    /// <summary>Rolling back only: also put back the browsing data saved before the update.</summary>
    public bool RestoreData { get; init; }
}

/// <summary>The last update that was installed, and how it went (Updates\installed.json).</summary>
public sealed record InstalledUpdate
{
    public string BuildId { get; init; } = string.Empty;

    public long BuildNumber { get; init; }

    /// <summary>Folder name of the backup of the build before it, under Updates\Backups.</summary>
    public string? Backup { get; init; }

    /// <summary>The new build has shown a window and kept running. Until then a failed start counts towards going back.</summary>
    public bool Confirmed { get; init; }

    public int UnconfirmedStarts { get; init; }

    /// <summary>The user (or Armkro, after failed starts) went back from this build: do not install it, or an older one, again.</summary>
    public long SkipBuildNumber { get; init; }

    /// <summary>Attempts to install the staged update that failed (for example because a file stayed in use).</summary>
    public int FailedAttempts { get; init; }

    /// <summary>Something the user should be told at the next start; shown once.</summary>
    public string? Message { get; init; }
}

/// <summary>A copy of the build (and its browsing data) that an update replaced.</summary>
public sealed record BuildBackup
{
    public string Version { get; init; } = string.Empty;

    public string BuildId { get; init; } = string.Empty;

    public long BuildNumber { get; init; }

    public string ExeSha256 { get; init; } = string.Empty;

    public DateTimeOffset Created { get; init; }
}

/// <summary>The Updates folder inside the data folder, and the file operations every step shares.</summary>
public sealed class UpdateFiles(string dataRoot)
{
    /// <summary>The data backup holds sign-ins and history, so it is not kept longer than it is useful.</summary>
    public static readonly TimeSpan DataBackupLifetime = TimeSpan.FromDays(14);

    private const int KeptBackups = 2;

    public string DataRoot { get; } = Path.GetFullPath(dataRoot);

    public string Folder => Path.Combine(DataRoot, "Updates");

    public string StagedFolder => Path.Combine(Folder, "Staged");

    public string StagedExe => Path.Combine(StagedFolder, "Armkro.exe");

    public string StagedManifest => Path.Combine(StagedFolder, UpdateManifest.FileName);

    public string StagedSignature => Path.Combine(StagedFolder, UpdateManifest.SignatureFileName);

    public string DownloadFolder => Path.Combine(Folder, "Download");

    public string BackupsFolder => Path.Combine(Folder, "Backups");

    public string ReplacedDataFolder => Path.Combine(Folder, "Data before going back");

    private string PendingFile => Path.Combine(Folder, "pending.json");

    private string InstalledFile => Path.Combine(Folder, "installed.json");

    public bool HasInstalledRecord => File.Exists(InstalledFile);

    public string BackupFolder(string name)
    {
        if (!UpdateManifest.SafeName().IsMatch(name))
        {
            throw new UpdateException("The backup of the previous version is not usable.");
        }

        return Path.Combine(BackupsFolder, name);
    }

    /// <summary>The program in a backup; backups made before the rename hold Armchro.exe.</summary>
    public static string BackupExe(string backupFolder)
    {
        var current = Path.Combine(backupFolder, "Armkro.exe");
        var legacy = Path.Combine(backupFolder, "Armchro.exe");
        return !File.Exists(current) && File.Exists(legacy) ? legacy : current;
    }

    public static string BackupData(string backupFolder) => Path.Combine(backupFolder, "Data");

    public InstalledUpdate ReadInstalled() => Read(InstalledFile, UpdateJson.Default.InstalledUpdate) ?? new InstalledUpdate();

    public void Write(InstalledUpdate installed) => Write(InstalledFile, installed, UpdateJson.Default.InstalledUpdate);

    public PendingAction? ReadPending() => Read(PendingFile, UpdateJson.Default.PendingAction);

    public void Write(PendingAction pending) => Write(PendingFile, pending, UpdateJson.Default.PendingAction);

    public void DeletePending() => File.Delete(PendingFile);

    public BuildBackup? ReadBackup(string backupFolder) => Read(Path.Combine(backupFolder, "backup.json"), UpdateJson.Default.BuildBackup);

    public void Write(string backupFolder, BuildBackup backup) => Write(Path.Combine(backupFolder, "backup.json"), backup, UpdateJson.Default.BuildBackup);

    /// <summary>The backup that "Go back" would use, if its program is still there.</summary>
    public (string Folder, BuildBackup Info, bool HasData)? PreviousBuild()
    {
        try
        {
            if (ReadInstalled().Backup is not { } name)
            {
                return null;
            }

            var folder = BackupFolder(name);
            return File.Exists(BackupExe(folder)) && ReadBackup(folder) is { } info ? (folder, info, Directory.Exists(BackupData(folder))) : null;
        }
        catch (UpdateException)
        {
            return null;
        }
    }

    /// <summary>The verified update waiting to be installed, or null. Checks the signature and the program's hash again.</summary>
    public UpdateManifest? ReadStaged(IReadOnlyList<string> trustedKeys)
    {
        if (!File.Exists(StagedManifest) || !File.Exists(StagedSignature) || !File.Exists(StagedExe))
        {
            return null;
        }

        var manifest = UpdateManifest.Verify(File.ReadAllBytes(StagedManifest), File.ReadAllBytes(StagedSignature), trustedKeys);
        return HashMatches(StagedExe, manifest.ExeSha256)
            ? manifest
            : throw new UpdateException("The downloaded update was changed on this PC, so it was refused.");
    }

    /// <summary>
    /// Checks the package against the signed manifest, unpacks only Armkro.exe from it, checks that too, and puts it
    /// in the Staged folder. The manifest is written last: without it the folder does not count as an update.
    /// </summary>
    public void Stage(string package, UpdateManifest manifest, byte[] manifestBytes, byte[] signature)
    {
        if (new FileInfo(package).Length != manifest.PackageBytes || !HashMatches(package, manifest.PackageSha256))
        {
            throw new UpdateException("The download does not match the signed update description, so it was refused.");
        }

        DeleteFolder(StagedFolder);
        Directory.CreateDirectory(StagedFolder);
        try
        {
            using (var zip = ZipFile.OpenRead(package))
            {
                var entries = zip.Entries.Where(e => e.FullName.Equals("Armkro.exe", StringComparison.OrdinalIgnoreCase)).ToList();
                if (entries.Count != 1 || entries[0].Length != manifest.ExeBytes)
                {
                    throw new UpdateException("The update package does not contain the expected program.");
                }

                // Only one file is taken out, to a fixed name: entry names in the package never become paths. The size
                // is limited to the signed one, whatever the package claims.
                using var input = entries[0].Open();
                using var output = new FileStream(StagedExe, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                CopyAtMost(input, output, manifest.ExeBytes);
            }

            if (!HashMatches(StagedExe, manifest.ExeSha256))
            {
                throw new UpdateException("The program in the update package does not match the signed description, so it was refused.");
            }

            File.WriteAllBytes(StagedSignature, signature);
            File.WriteAllBytes(StagedManifest, manifestBytes);
        }
        catch (Exception ex)
        {
            DeleteFolder(StagedFolder);
            if (ex is InvalidDataException)
            {
                throw new UpdateException("The update package is damaged.", ex);
            }

            throw;
        }
    }

    private static void CopyAtMost(Stream input, Stream output, long limit)
    {
        var buffer = new byte[1 << 20];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > limit)
            {
                throw new UpdateException("The update package does not contain the expected program.");
            }

            output.Write(buffer, 0, read);
        }
    }

    public void DeleteStaged() => DeleteFolder(StagedFolder);

    /// <summary>
    /// Deletes every copy of browsing data kept for going back. Called when the user deletes a profile or clears
    /// browsing data: what they removed must not live on in a backup.
    /// </summary>
    public void DeleteDataBackups()
    {
        DeleteFolder(ReplacedDataFolder);
        if (Directory.Exists(BackupsFolder))
        {
            foreach (var backup in Directory.GetDirectories(BackupsFolder))
            {
                DeleteFolder(BackupData(backup));
            }
        }
    }

    /// <summary>Keeps the two newest program backups, and one data backup for at most two weeks.</summary>
    public void PruneBackups(DateTimeOffset now)
    {
        if (Directory.Exists(ReplacedDataFolder) && now - Directory.GetCreationTimeUtc(ReplacedDataFolder) > DataBackupLifetime)
        {
            DeleteFolder(ReplacedDataFolder);
        }

        if (!Directory.Exists(BackupsFolder))
        {
            return;
        }

        var current = ReadInstalled().Backup;
        var backups = Directory.GetDirectories(BackupsFolder)
            .Select(folder => (Folder: folder, Info: ReadBackup(folder)))
            .OrderByDescending(b => string.Equals(Path.GetFileName(b.Folder), current, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(b => b.Info?.Created ?? DateTimeOffset.MinValue)
            .ToList();
        for (var i = 0; i < backups.Count; i++)
        {
            if (i >= KeptBackups || backups[i].Info is null)
            {
                DeleteFolder(backups[i].Folder); // also an unfinished one, which has no backup.json
            }
            else if (i > 0 || now - backups[i].Info!.Created > DataBackupLifetime)
            {
                DeleteFolder(BackupData(backups[i].Folder));
            }
        }
    }

    public static bool HashMatches(string file, string sha256)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    public static string Hash(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    internal static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        var leftovers = Profiles.ProfileManager.DeleteFolder(folder, 3, 200); // removes links without following them
        if (leftovers.Count > 0)
        {
            Log.Warn($"{leftovers.Count} item(s) in the update folder are still in use and stay for now.");
        }
    }

    private static T? Read<T>(string path, JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllBytes(path), type) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Could not read {Path.GetFileName(path)}.", ex);
            return null;
        }
    }

    private static void Write<T>(string path, T value, JsonTypeInfo<T> type)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, type));
        File.Move(temp, path, overwrite: true);
    }
}
