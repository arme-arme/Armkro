namespace Armkro.Core.Data;

public enum SecuritySeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2,
}

public static class SecurityEventKinds
{
    public const string DownloadScanClean = "Download scanned: no threats";
    public const string DownloadThreat = "Download blocked: threat detected";
    public const string DownloadScanFailed = "Download scan failed";
    public const string DangerousDownload = "Potentially dangerous download";
    public const string MaliciousSiteBlocked = "Dangerous site blocked";
    public const string MaliciousSiteBypassed = "Dangerous site warning bypassed";
    public const string CertificateError = "Certificate error";
    public const string PermissionGranted = "Permission granted";
    public const string PermissionDenied = "Permission denied";
    public const string InsecureDownload = "Download over insecure connection";
    public const string BrowsingDataCleared = "Browsing data cleared";
}

public sealed record SecurityEvent(long Id, DateTime Time, string Kind, SecuritySeverity Severity, string? Url, string? Detail);

public sealed class SecurityEventRepository
{
    private const int MaxEvents = 5000;
    private readonly ProfileDatabase _db;

    internal SecurityEventRepository(ProfileDatabase db) => _db = db;

    public event EventHandler<SecurityEvent>? Added;

    public void Add(string kind, SecuritySeverity severity, string? url, string? detail)
    {
        url = Navigation.UrlPrivacy.StripCredentialsOrNull(url);
        detail = Navigation.UrlPrivacy.RedactTextOrNull(detail);
        var time = ProfileDatabase.Now();
        long id;
        using (var c = _db.Open())
        {
            using var cmd = c.Command("""
                INSERT INTO security_events (time, kind, severity, url, detail) VALUES ($t, $k, $s, $u, $d);
                SELECT last_insert_rowid();
                """, ("$t", time), ("$k", kind), ("$s", (int)severity), ("$u", url), ("$d", detail));
            id = (long)cmd.ExecuteScalar()!;
            if (id % 200 == 0)
            {
                // Critical events (a warning the user clicked through, a threat found) are kept: a page that causes
                // thousands of certificate errors must not be able to push them out of the log.
                using var trim = c.Command("DELETE FROM security_events WHERE (id <= $cut AND severity <> $critical) OR id <= $cutAll",
                    ("$cut", id - MaxEvents), ("$critical", (int)SecuritySeverity.Critical), ("$cutAll", id - (20 * MaxEvents)));
                trim.ExecuteNonQuery();
            }
        }

        Added?.Invoke(this, new SecurityEvent(id, ProfileDatabase.FromUnixMs(time), kind, severity, url, detail));
    }

    public IReadOnlyList<SecurityEvent> List(int limit = 500)
    {
        using var c = _db.Open();
        using var cmd = c.Command("SELECT id, time, kind, severity, url, detail FROM security_events ORDER BY time DESC, id DESC LIMIT $l", ("$l", limit));
        using var reader = cmd.ExecuteReader();
        var list = new List<SecurityEvent>();
        while (reader.Read())
        {
            list.Add(new SecurityEvent(reader.GetInt64(0), ProfileDatabase.FromUnixMs(reader.GetInt64(1)), reader.GetString(2),
                (SecuritySeverity)reader.GetInt32(3), reader.GetNullableString(4), reader.GetNullableString(5)));
        }

        return list;
    }

    public (int Total, int Warnings, int Critical) Summary(TimeSpan window)
    {
        using var c = _db.Open();
        using var cmd = c.Command("""
            SELECT COUNT(*), COALESCE(SUM(severity = 1), 0), COALESCE(SUM(severity = 2), 0)
            FROM security_events WHERE time >= $since
            """, ("$since", DateTimeOffset.UtcNow.Subtract(window).ToUnixTimeMilliseconds()));
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return (reader.GetInt32(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    public void Clear()
    {
        using var c = _db.Open();
        ProfileDatabase.Execute(c, "DELETE FROM security_events;");
    }
}
