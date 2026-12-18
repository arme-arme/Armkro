using Armchro.Core.Logging;
using Microsoft.Data.Sqlite;

namespace Armchro.Core.Data;

/// <summary>
/// One SQLite database per profile (profile.db): history, bookmarks, downloads, site permissions,
/// security events and blocking statistics. Uses WAL journaling, schema versioning via user_version,
/// automatic daily backups and recovery from a damaged file.
/// </summary>
public sealed class ProfileDatabase : IDisposable
{
    private const int SchemaVersion = 1;
    private readonly string _connectionString;
    private readonly bool _verifyIntegrity;
    private volatile bool _disposed;

    /// <param name="verifyIntegrity">
    /// Run a full <c>PRAGMA quick_check</c> when opening (cost grows with database size). The browser does this
    /// after an unclean shutdown; a damaged file is still detected on a normal start when it cannot be opened.
    /// </param>
    public ProfileDatabase(string path, string backupDirectory, bool verifyIntegrity = true)
    {
        _verifyIntegrity = verifyIntegrity;
        DatabasePath = path;
        BackupDirectory = backupDirectory;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            ForeignKeys = true,
            DefaultTimeout = 10,
        }.ToString();

        OpenOrRecover();

        History = new HistoryRepository(this);
        Bookmarks = new BookmarkRepository(this);
        Downloads = new DownloadRepository(this);
        Permissions = new PermissionRepository(this);
        SecurityEvents = new SecurityEventRepository(this);
        BlockStats = new BlockStatsRepository(this);
    }

    public string DatabasePath { get; }

    public string BackupDirectory { get; }

    public HistoryRepository History { get; }

    public BookmarkRepository Bookmarks { get; }

    public DownloadRepository Downloads { get; }

    public PermissionRepository Permissions { get; }

    public SecurityEventRepository SecurityEvents { get; }

    public BlockStatsRepository BlockStats { get; }

    /// <summary>Set when the database was damaged and had to be restored or recreated at startup.</summary>
    public string? RecoveryNote { get; private set; }

    public SqliteConnection Open()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    /// <summary>
    /// Closes the pooled connections so profile.db, -wal and -shm are no longer open (needed before the
    /// profile folder can be deleted). The database cannot be used afterwards.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }

    private void OpenOrRecover()
    {
        try
        {
            Migrate();
            if (_verifyIntegrity && !QuickCheck())
            {
                throw new SqliteException("Integrity check failed", 11);
            }
        }
        catch (SqliteException ex)
        {
            Log.Error("Profile database is damaged; attempting recovery.", ex);
            SqliteConnection.ClearAllPools();
            var damaged = DatabasePath + $".damaged-{DateTime.Now:yyyyMMddHHmmss}";
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                try
                {
                    if (File.Exists(DatabasePath + suffix))
                    {
                        File.Move(DatabasePath + suffix, damaged + suffix);
                    }
                }
                catch (Exception moveEx)
                {
                    Log.Warn("Could not move damaged database file aside.", moveEx);
                }
            }

            var latest = LatestBackup();
            if (latest != null)
            {
                File.Copy(latest, DatabasePath, overwrite: true);
                RecoveryNote = $"Your profile data was damaged and has been restored from the backup taken {File.GetLastWriteTime(latest):g}.";
            }
            else
            {
                RecoveryNote = "Your profile data was damaged and no backup was available; a new database was created.";
            }

            Migrate();
        }
    }

    private bool QuickCheck()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check;";
        return string.Equals(command.ExecuteScalar() as string, "ok", StringComparison.OrdinalIgnoreCase);
    }

    private void Migrate()
    {
        using var connection = Open();
        Execute(connection, "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;");
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"));
        if (version >= SchemaVersion)
        {
            return;
        }

        using var transaction = connection.BeginTransaction();
        if (version < 1)
        {
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS history_urls (
                    id INTEGER PRIMARY KEY,
                    url TEXT NOT NULL UNIQUE,
                    title TEXT,
                    visit_count INTEGER NOT NULL DEFAULT 0,
                    typed_count INTEGER NOT NULL DEFAULT 0,
                    last_visit INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS ix_history_urls_last ON history_urls(last_visit);

                CREATE TABLE IF NOT EXISTS history_visits (
                    id INTEGER PRIMARY KEY,
                    url_id INTEGER NOT NULL REFERENCES history_urls(id) ON DELETE CASCADE,
                    visit_time INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS ix_history_visits_time ON history_visits(visit_time);
                CREATE INDEX IF NOT EXISTS ix_history_visits_url ON history_visits(url_id);

                CREATE TABLE IF NOT EXISTS bookmarks (
                    id INTEGER PRIMARY KEY,
                    parent_id INTEGER REFERENCES bookmarks(id) ON DELETE CASCADE,
                    is_folder INTEGER NOT NULL,
                    title TEXT NOT NULL,
                    url TEXT,
                    position INTEGER NOT NULL,
                    created INTEGER NOT NULL,
                    special TEXT UNIQUE);
                CREATE INDEX IF NOT EXISTS ix_bookmarks_parent ON bookmarks(parent_id, position);
                CREATE INDEX IF NOT EXISTS ix_bookmarks_url ON bookmarks(url);

                CREATE TABLE IF NOT EXISTS downloads (
                    id INTEGER PRIMARY KEY,
                    url TEXT NOT NULL,
                    file_path TEXT NOT NULL,
                    mime TEXT,
                    total_bytes INTEGER,
                    received_bytes INTEGER NOT NULL DEFAULT 0,
                    state INTEGER NOT NULL,
                    started INTEGER NOT NULL,
                    ended INTEGER,
                    danger TEXT,
                    scan_status INTEGER NOT NULL DEFAULT 0,
                    scan_detail TEXT);
                CREATE INDEX IF NOT EXISTS ix_downloads_started ON downloads(started);

                CREATE TABLE IF NOT EXISTS permissions (
                    origin TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    state INTEGER NOT NULL,
                    updated INTEGER NOT NULL,
                    PRIMARY KEY (origin, kind));

                CREATE TABLE IF NOT EXISTS security_events (
                    id INTEGER PRIMARY KEY,
                    time INTEGER NOT NULL,
                    kind TEXT NOT NULL,
                    severity INTEGER NOT NULL,
                    url TEXT,
                    detail TEXT);
                CREATE INDEX IF NOT EXISTS ix_security_events_time ON security_events(time);

                CREATE TABLE IF NOT EXISTS block_stats (
                    day TEXT NOT NULL,
                    category INTEGER NOT NULL,
                    domain TEXT NOT NULL,
                    count INTEGER NOT NULL,
                    PRIMARY KEY (day, category, domain));
                """);
        }

        Execute(connection, $"PRAGMA user_version = {SchemaVersion};");
        transaction.Commit();
    }

    /// <summary>Takes an online backup if the newest one is older than <paramref name="minimumAge"/>.</summary>
    public string? BackupIfDue(TimeSpan minimumAge, int keep = 5)
    {
        try
        {
            Directory.CreateDirectory(BackupDirectory);
            var latest = LatestBackup();
            if (latest != null && DateTime.Now - File.GetLastWriteTime(latest) < minimumAge)
            {
                return null;
            }

            // Never replace good backups with a damaged copy.
            if (!QuickCheck())
            {
                Log.Error("Profile database failed its integrity check; backup skipped. It will be repaired from the last good backup on the next start.");
                File.WriteAllText(DatabasePath + ".verify", DateTime.Now.ToString("O"));
                return null;
            }

            return Backup(keep);
        }
        catch (Exception ex)
        {
            Log.Warn("Database backup failed.", ex);
            return null;
        }
    }

    public string Backup(int keep = 5)
    {
        Directory.CreateDirectory(BackupDirectory);
        var target = Path.Combine(BackupDirectory, $"profile-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        using (var source = Open())
        using (var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Pooling = false }.ToString()))
        {
            destination.Open();
            source.BackupDatabase(destination);
        }

        foreach (var old in Directory.GetFiles(BackupDirectory, "profile-*.db").OrderByDescending(f => f).Skip(keep))
        {
            try
            {
                File.Delete(old);
            }
            catch
            {
                // ignore
            }
        }

        Log.Info("Profile database backed up.");
        return target;
    }

    private string? LatestBackup()
        => Directory.Exists(BackupDirectory)
            ? Directory.GetFiles(BackupDirectory, "profile-*.db").OrderByDescending(f => f).FirstOrDefault()
            : null;

    internal static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    internal static object? Scalar(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }

    internal static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    internal static DateTime FromUnixMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime;

    internal static long ToUnixMs(DateTime time) => new DateTimeOffset(time.ToUniversalTime()).ToUnixTimeMilliseconds();
}

internal static class SqliteExtensions
{
    public static SqliteCommand Command(this SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    public static string? GetNullableString(this SqliteDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public static long? GetNullableInt64(this SqliteDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : reader.GetInt64(ordinal);
}
