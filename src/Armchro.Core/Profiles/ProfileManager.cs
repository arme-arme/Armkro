using Armchro.Core.Logging;
using Armchro.Core.Settings;

namespace Armchro.Core.Profiles;

public sealed class ProfileInfo
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Color { get; set; } = "#7AA2F7";

    /// <summary>A short emoji or one or two letters shown as the profile avatar.</summary>
    public string Icon { get; set; } = string.Empty;

    public DateTime Created { get; set; } = DateTime.Now;

    /// <summary>The profile has a picture (<see cref="ProfileManager.PicturePath"/>, in its own folder) instead of the icon.</summary>
    public bool HasPicture { get; set; }

    /// <summary>
    /// Set when deletion was requested but some files could not be removed yet (they were in use). Such a
    /// profile cannot be opened; its remaining files are deleted at the next start, before anything opens them.
    /// </summary>
    public bool PendingDeletion { get; set; }

    public string Initials => string.IsNullOrWhiteSpace(Icon)
        ? (string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant())
        : Icon;
}

public sealed class ProfileStore
{
    public List<ProfileInfo> Profiles { get; set; } = new();
}

/// <summary>
/// Creates, edits and deletes isolated browser profiles. Each profile has its own folder containing
/// its own Chromium user data (cookies, storage, sign-ins), database and settings; nothing is shared.
/// </summary>
public sealed class ProfileManager
{
    public static readonly string[] Palette =
    [
        "#7AA2F7", "#9ECE6A", "#E0AF68", "#F7768E", "#BB9AF7", "#2AC3DE", "#FF9E64", "#73DACA", "#F49AC2", "#C0CAF5",
    ];

    private readonly string _storePath;
    private readonly ProfileStore _store;

    public ProfileManager(string? storePath = null)
    {
        _storePath = storePath ?? AppPaths.ProfilesFile;
        _store = JsonStore.Load<ProfileStore>(_storePath);
        _store.Profiles ??= new();
        _store.Profiles.RemoveAll(p => string.IsNullOrWhiteSpace(p.Id) || !IsSafeId(p.Id));
        CompletePendingDeletions();
        if (ActiveProfiles.Count == 0)
        {
            Create("Personal", Palette[0], string.Empty);
        }
    }

    public event EventHandler? Changed;

    /// <summary>All profiles, including ones whose deletion is still pending (shown as such in the profile list).</summary>
    public IReadOnlyList<ProfileInfo> Profiles => _store.Profiles;

    /// <summary>Profiles that can be opened.</summary>
    public IReadOnlyList<ProfileInfo> ActiveProfiles => _store.Profiles.Where(p => !p.PendingDeletion).ToList();

    /// <summary>An openable profile by id (never one that is being deleted).</summary>
    public ProfileInfo? Get(string? id) => _store.Profiles.FirstOrDefault(p => p.Id == id && !p.PendingDeletion);

    public ProfileInfo Default => _store.Profiles.First(p => !p.PendingDeletion);

    /// <summary>The folder holding a profile's database, settings, session and backups.</summary>
    public static string DataDirectory(string id) => Path.Combine(AppPaths.ProfilesDir, id);

    /// <summary>
    /// The profile's picture. A fixed name inside the profile's own folder: it is deleted with the profile, and an
    /// edited profiles.json cannot point it at another file.
    /// </summary>
    public static string PicturePath(string id) => Path.Combine(DataDirectory(id), "picture.png");

    public string GetDirectory(string id)
    {
        if (!IsSafeId(id))
        {
            throw new ArgumentException("Invalid profile id.", nameof(id));
        }

        return AppPaths.Ensure(Path.Combine(AppPaths.ProfilesDir, id));
    }

    public ProfileInfo Create(string name, string color, string icon)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Profile " + (_store.Profiles.Count + 1) : name.Trim();
        if (name.Length > 40)
        {
            name = name[..40];
        }

        var profile = new ProfileInfo
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Name = name,
            Color = string.IsNullOrWhiteSpace(color) ? Palette[_store.Profiles.Count % Palette.Length] : color,
            Icon = (icon ?? string.Empty).Trim(),
            Created = DateTime.Now,
        };
        _store.Profiles.Add(profile);
        GetDirectory(profile.Id);
        Save();
        Log.Info($"Profile created ({profile.Id}).");
        return profile;
    }

    public void Update(string id, string name, string color, string icon)
    {
        var profile = Get(id) ?? throw new InvalidOperationException("Profile not found.");
        if (!string.IsNullOrWhiteSpace(name))
        {
            profile.Name = name.Trim().Length > 40 ? name.Trim()[..40] : name.Trim();
        }

        profile.Color = string.IsNullOrWhiteSpace(color) ? profile.Color : color;
        profile.Icon = (icon ?? string.Empty).Trim();
        Save();
    }

    /// <summary>Sets the profile's picture (an already scaled PNG), or removes it when <paramref name="png"/> is null.</summary>
    public void SetPicture(string id, byte[]? png)
    {
        var profile = Get(id) ?? throw new InvalidOperationException("Profile not found.");
        var path = Path.Combine(GetDirectory(id), Path.GetFileName(PicturePath(id)));
        if (png is null)
        {
            File.Delete(path);
        }
        else
        {
            File.WriteAllBytes(path, png);
        }

        profile.HasPicture = png is not null;
        Save();
    }

    /// <summary>
    /// Records that a profile is being deleted, before anything is removed: from now on it cannot be opened, and
    /// if Armchro is interrupted (crash, power loss) the deletion is finished at the next start instead of
    /// leaving a half-deleted profile that can still be used.
    /// </summary>
    public void MarkForDeletion(string id)
    {
        var profile = _store.Profiles.FirstOrDefault(p => p.Id == id) ?? throw new InvalidOperationException("Profile not found.");
        if (profile.PendingDeletion)
        {
            return;
        }

        if (ActiveProfiles.Count <= 1)
        {
            throw new InvalidOperationException("The last profile cannot be deleted.");
        }

        profile.PendingDeletion = true;
        Save();
    }

    /// <summary>
    /// Deletes a profile's own data folder. The profile is first marked as pending deletion (so it can no
    /// longer be opened, and a crash in between still finishes the job at the next start); it is removed from
    /// the list only once every file is gone. The caller must have closed the profile's windows and database.
    /// Links inside the folder (junctions, symbolic links) are removed, never followed.
    /// </summary>
    /// <returns>Files or folders that could not be deleted (empty when the profile is completely gone).</returns>
    public IReadOnlyList<string> Delete(string id, int attempts = 10, int retryDelayMs = 300)
    {
        MarkForDeletion(id);
        var profile = _store.Profiles.First(p => p.Id == id);
        var leftovers = DeleteFolder(DataDirectory(id), attempts, retryDelayMs);
        if (leftovers.Count == 0)
        {
            _store.Profiles.Remove(profile);
            Save();
            Log.Info($"Profile deleted ({id}).");
        }
        else
        {
            Log.Warn($"Profile {id} could not be deleted completely ({leftovers.Count} item(s) in use); it will be finished at the next start.");
        }

        return leftovers;
    }

    /// <summary>Finishes deletions that could not complete earlier. Runs before any profile is opened.</summary>
    private void CompletePendingDeletions()
    {
        var changed = false;
        foreach (var profile in _store.Profiles.Where(p => p.PendingDeletion).ToList())
        {
            if (DeleteFolder(DataDirectory(profile.Id), 3, 200).Count == 0)
            {
                _store.Profiles.Remove(profile);
                changed = true;
                Log.Info($"Pending profile deletion completed ({profile.Id}).");
            }
        }

        if (changed)
        {
            JsonStore.Save(_storePath, _store);
        }
    }

    /// <summary>
    /// Deletes <paramref name="directory"/> and everything in it. Junctions and symbolic links inside are removed
    /// as links; what they point to (for example another profile's folder) is never touched. Retries while files
    /// are in use; returns what is left.
    /// </summary>
    public static List<string> DeleteFolder(string directory, int attempts, int retryDelayMs)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(directory))
                {
                    DeleteTree(new DirectoryInfo(directory));
                }

                return new List<string>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= attempts)
                {
                    Log.Warn($"Could not delete {directory}: {ex.Message}");
                    return Directory.Exists(directory) ? Remaining(directory) : new List<string>();
                }

                Thread.Sleep(retryDelayMs);
            }
        }
    }

    private static void DeleteTree(DirectoryInfo directory)
    {
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            directory.Delete(recursive: false); // removes the link itself, not its target
            return;
        }

        Exception? firstError = null;
        foreach (var entry in directory.EnumerateFileSystemInfos("*", AllEntries))
        {
            try
            {
                if (entry is DirectoryInfo sub)
                {
                    DeleteTree(sub);
                }
                else
                {
                    if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
                    {
                        entry.Attributes &= ~FileAttributes.ReadOnly;
                    }

                    entry.Delete();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                firstError ??= ex; // keep going: delete everything that is not in use
            }
        }

        if (firstError != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(firstError);
        }

        directory.Delete(recursive: false);
    }

    private static readonly EnumerationOptions AllEntries = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    /// <summary>Files (and links) still present below <paramref name="directory"/>, without following links.</summary>
    private static List<string> Remaining(string directory)
    {
        var result = new List<string>();
        var pending = new Stack<string>();
        pending.Push(directory);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var entry in new DirectoryInfo(current).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 }))
            {
                if (entry is DirectoryInfo sub && !sub.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    pending.Push(sub.FullName);
                }
                else
                {
                    result.Add(entry.FullName);
                }
            }
        }

        return result.Count == 0 ? new List<string> { directory } : result;
    }

    public void Save()
    {
        JsonStore.Save(_storePath, _store);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Profile ids are short ASCII names; anything else (a path, "..") is never used to build a folder path.</summary>
    public static bool IsSafeId(string? id) => id is not null &&id.Length is > 0 and <= 40 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
}
