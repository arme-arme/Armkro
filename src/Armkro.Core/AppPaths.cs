namespace Armkro.Core;

/// <summary>
/// Central place for every on-disk location the browser uses.
/// Everything lives under %LOCALAPPDATA%\Armkro unless ARMKRO_DATA_DIR overrides it
/// (used by tests and for portable installs).
/// </summary>
public static class AppPaths
{
    private static string? _root;

    public static string Root => _root ??= InitRoot();

    /// <summary>Overrides the data root (tests, portable mode).</summary>
    public static void SetRoot(string root)
    {
        Directory.CreateDirectory(root);
        _root = root;
    }

    /// <summary>What happened to the data folder of the old name (Armchro) at this start, for the log.</summary>
    public static string? MigrationNote { get; private set; }

    private static string InitRoot()
    {
        // ARMCHRO_DATA_DIR: the name before the rename, still honoured so that old scripts keep a test away from real data.
        var env = Environment.GetEnvironmentVariable("ARMKRO_DATA_DIR");
        if (string.IsNullOrWhiteSpace(env))
        {
            env = Environment.GetEnvironmentVariable("ARMCHRO_DATA_DIR");
        }

        string root;
        if (string.IsNullOrWhiteSpace(env))
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            (root, MigrationNote) = LegacyDataFolder.Resolve(Path.Combine(local, "Armchro"), Path.Combine(local, "Armkro"));
        }
        else
        {
            root = env;
        }

        Directory.CreateDirectory(root);
        return root;
    }

    public static string ProfilesDir => Ensure(Path.Combine(Root, "Profiles"));
    public static string LogsDir => Ensure(Path.Combine(Root, "Logs"));
    public static string FilterListsDir => Ensure(Path.Combine(Root, "FilterLists"));
    public static string AssetsDir => Ensure(Path.Combine(Root, "Assets"));
    public static string AppSettingsFile => Path.Combine(Root, "app.json");
    public static string ProfilesFile => Path.Combine(Root, "profiles.json");
    public static string RunningMarkerFile => Path.Combine(Root, "running.lock");

    public static string Ensure(string path)
    {
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>The user's Downloads known folder, falling back to %USERPROFILE%\Downloads.</summary>
    public static string DefaultDownloadsFolder
    {
        get
        {
            try
            {
                var guid = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                if (NativeMethods.SHGetKnownFolderPath(guid, 0, IntPtr.Zero, out var path) == 0 && !string.IsNullOrEmpty(path))
                {
                    return path;
                }
            }
            catch
            {
                // fall through
            }

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }
    }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern int SHGetKnownFolderPath(
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPStruct)] Guid rfid,
            uint dwFlags, IntPtr hToken, out string pszPath);
    }
}
