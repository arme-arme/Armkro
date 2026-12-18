namespace Armchro.Core.Data;

public enum DownloadState
{
    InProgress = 0,
    Completed = 1,
    Interrupted = 2,
    Cancelled = 3,
    Paused = 4,
    Blocked = 5,
}

public enum ScanStatus
{
    NotScanned = 0,
    Scanning = 1,
    Clean = 2,
    ThreatDetected = 3,
    Failed = 4,
    Unavailable = 5,
}

public sealed class DownloadRecord
{
    public long Id { get; set; }

    public string Url { get; set; } = string.Empty;

    public string FilePath { get; set; } = string.Empty;

    public string? MimeType { get; set; }

    public long? TotalBytes { get; set; }

    public long ReceivedBytes { get; set; }

    public DownloadState State { get; set; }

    public DateTime Started { get; set; }

    public DateTime? Ended { get; set; }

    /// <summary>Reason the file type is considered risky, if any.</summary>
    public string? Danger { get; set; }

    public ScanStatus ScanStatus { get; set; }

    public string? ScanDetail { get; set; }
}

public sealed class DownloadRepository
{
    private readonly ProfileDatabase _db;

    internal DownloadRepository(ProfileDatabase db) => _db = db;

    public long Insert(DownloadRecord record)
    {
        using var c = _db.Open();
        using var cmd = c.Command("""
            INSERT INTO downloads (url, file_path, mime, total_bytes, received_bytes, state, started, ended, danger, scan_status, scan_detail)
            VALUES ($url, $path, $mime, $total, $received, $state, $started, $ended, $danger, $scan, $detail);
            SELECT last_insert_rowid();
            """, Parameters(record));
        record.Id = (long)cmd.ExecuteScalar()!;
        return record.Id;
    }

    public void Update(DownloadRecord record)
    {
        using var c = _db.Open();
        var parameters = Parameters(record).Append(("$id", (object?)record.Id)).ToArray();
        using var cmd = c.Command("""
            UPDATE downloads SET url = $url, file_path = $path, mime = $mime, total_bytes = $total, received_bytes = $received,
                state = $state, started = $started, ended = $ended, danger = $danger, scan_status = $scan, scan_detail = $detail
            WHERE id = $id
            """, parameters);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<DownloadRecord> List(int limit = 500)
    {
        using var c = _db.Open();
        using var cmd = c.Command("""
            SELECT id, url, file_path, mime, total_bytes, received_bytes, state, started, ended, danger, scan_status, scan_detail
            FROM downloads ORDER BY started DESC LIMIT $limit
            """, ("$limit", limit));
        using var reader = cmd.ExecuteReader();
        var list = new List<DownloadRecord>();
        while (reader.Read())
        {
            list.Add(new DownloadRecord
            {
                Id = reader.GetInt64(0),
                Url = reader.GetString(1),
                FilePath = reader.GetString(2),
                MimeType = reader.GetNullableString(3),
                TotalBytes = reader.GetNullableInt64(4),
                ReceivedBytes = reader.GetInt64(5),
                State = (DownloadState)reader.GetInt32(6),
                Started = ProfileDatabase.FromUnixMs(reader.GetInt64(7)),
                Ended = reader.GetNullableInt64(8) is long e ? ProfileDatabase.FromUnixMs(e) : null,
                Danger = reader.GetNullableString(9),
                ScanStatus = (ScanStatus)reader.GetInt32(10),
                ScanDetail = reader.GetNullableString(11),
            });
        }

        return list;
    }

    public void Delete(long id)
    {
        using var c = _db.Open();
        using var cmd = c.Command("DELETE FROM downloads WHERE id = $id", ("$id", id));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Removes finished entries from the list (files on disk are untouched).</summary>
    public void ClearFinished()
    {
        using var c = _db.Open();
        using var cmd = c.Command("DELETE FROM downloads WHERE state <> $s", ("$s", (int)DownloadState.InProgress));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Downloads that were running when the browser last exited can never resume: mark them interrupted.</summary>
    public void MarkStaleInterrupted()
    {
        using var c = _db.Open();
        using var cmd = c.Command("UPDATE downloads SET state = $i WHERE state IN ($p, $q)",
            ("$i", (int)DownloadState.Interrupted), ("$p", (int)DownloadState.InProgress), ("$q", (int)DownloadState.Paused));
        cmd.ExecuteNonQuery();
    }

    private static (string, object?)[] Parameters(DownloadRecord r) =>
    [
        ("$url", Navigation.UrlPrivacy.StripCredentials(r.Url)),
        ("$path", r.FilePath),
        ("$mime", r.MimeType),
        ("$total", r.TotalBytes),
        ("$received", r.ReceivedBytes),
        ("$state", (int)r.State),
        ("$started", ProfileDatabase.ToUnixMs(r.Started)),
        ("$ended", r.Ended is DateTime e ? ProfileDatabase.ToUnixMs(e) : null),
        ("$danger", r.Danger),
        ("$scan", (int)r.ScanStatus),
        ("$detail", r.ScanDetail),
    ];
}
