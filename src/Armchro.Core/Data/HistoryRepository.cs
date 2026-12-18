using Armchro.Core.Navigation;

namespace Armchro.Core.Data;

public sealed record HistoryEntry(long VisitId, string Url, string Title, DateTime VisitTime);

public sealed record UrlSuggestion(string Url, string Title, int VisitCount, bool IsBookmark);

public sealed record TopSite(string Url, string Title, int VisitCount);

public sealed class HistoryRepository
{
    private readonly ProfileDatabase _db;

    internal HistoryRepository(ProfileDatabase db) => _db = db;

    public event EventHandler? Changed;

    public void AddVisit(string url, string? title, DateTime? when = null, bool typed = false)
    {
        url = UrlPrivacy.StripCredentials(url); // never store a password from the address
        title = UrlPrivacy.RedactTextOrNull(title);
        if (string.IsNullOrEmpty(url) || url.Length > 4096)
        {
            return;
        }

        var time = when is null ? ProfileDatabase.Now() : ProfileDatabase.ToUnixMs(when.Value);
        using var c = _db.Open();
        using var tx = c.BeginTransaction();

        // Skip duplicate visits recorded within two seconds (redirects, SPA updates).
        using (var recent = c.Command("""
            SELECT v.visit_time FROM history_visits v JOIN history_urls u ON u.id = v.url_id
            WHERE u.url = $url ORDER BY v.visit_time DESC LIMIT 1
            """, ("$url", url)))
        {
            if (recent.ExecuteScalar() is long last && Math.Abs(time - last) < 2000)
            {
                if (!string.IsNullOrEmpty(title))
                {
                    using var t = c.Command("UPDATE history_urls SET title = $title WHERE url = $url", ("$title", title), ("$url", url));
                    t.ExecuteNonQuery();
                }

                tx.Commit();
                return;
            }
        }

        using (var upsert = c.Command("""
            INSERT INTO history_urls (url, title, visit_count, typed_count, last_visit)
            VALUES ($url, $title, 1, $typed, $time)
            ON CONFLICT(url) DO UPDATE SET
                visit_count = visit_count + 1,
                typed_count = typed_count + $typed,
                last_visit = MAX(last_visit, $time),
                title = COALESCE(NULLIF($title, ''), title)
            """, ("$url", url), ("$title", title ?? string.Empty), ("$typed", typed ? 1 : 0), ("$time", time)))
        {
            upsert.ExecuteNonQuery();
        }

        using (var visit = c.Command("""
            INSERT INTO history_visits (url_id, visit_time)
            SELECT id, $time FROM history_urls WHERE url = $url
            """, ("$url", url), ("$time", time)))
        {
            visit.ExecuteNonQuery();
        }

        tx.Commit();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateTitle(string url, string title)
    {
        url = UrlPrivacy.StripCredentials(url);
        title = UrlPrivacy.RedactText(title);
        if (string.IsNullOrEmpty(url) || string.IsNullOrEmpty(title))
        {
            return;
        }

        using var c = _db.Open();
        using var cmd = c.Command("UPDATE history_urls SET title = $title WHERE url = $url", ("$title", title), ("$url", url));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Visits newest first, optionally filtered by text in the URL or title.</summary>
    public IReadOnlyList<HistoryEntry> Search(string? query, int limit = 500, int offset = 0)
    {
        using var c = _db.Open();
        var hasQuery = !string.IsNullOrWhiteSpace(query);
        using var cmd = c.Command($"""
            SELECT v.id, u.url, COALESCE(u.title, ''), v.visit_time
            FROM history_visits v JOIN history_urls u ON u.id = v.url_id
            {(hasQuery ? @"WHERE u.url LIKE $q ESCAPE '\' OR u.title LIKE $q ESCAPE '\'" : string.Empty)}
            ORDER BY v.visit_time DESC LIMIT $limit OFFSET $offset
            """, ("$q", "%" + EscapeLike(query ?? string.Empty) + "%"), ("$limit", limit), ("$offset", offset));
        using var reader = cmd.ExecuteReader();
        var list = new List<HistoryEntry>();
        while (reader.Read())
        {
            list.Add(new HistoryEntry(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), ProfileDatabase.FromUnixMs(reader.GetInt64(3))));
        }

        return list;
    }

    /// <summary>Address-bar suggestions ranked by typed count, visit count and recency.</summary>
    public IReadOnlyList<UrlSuggestion> Suggest(string text, int limit = 6)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<UrlSuggestion>();
        }

        var term = EscapeLike(text.Trim());
        using var c = _db.Open();
        using var cmd = c.Command("""
            SELECT url, COALESCE(title, ''), visit_count,
                   (CASE WHEN url LIKE $prefix1 ESCAPE '\' OR url LIKE $prefix2 ESCAPE '\' OR url LIKE $prefix3 ESCAPE '\' THEN 1 ELSE 0 END) AS prefix_hit
            FROM history_urls
            WHERE url LIKE $any ESCAPE '\' OR title LIKE $any ESCAPE '\'
            ORDER BY prefix_hit DESC, typed_count DESC, visit_count DESC, last_visit DESC
            LIMIT $limit
            """,
            ("$any", "%" + term + "%"),
            ("$prefix1", "https://" + term + "%"),
            ("$prefix2", "https://www." + term + "%"),
            ("$prefix3", "http://" + term + "%"),
            ("$limit", limit));
        using var reader = cmd.ExecuteReader();
        var list = new List<UrlSuggestion>();
        while (reader.Read())
        {
            list.Add(new UrlSuggestion(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), false));
        }

        return list;
    }

    /// <summary>Most visited sites (one entry per URL) for the new tab page.</summary>
    public IReadOnlyList<TopSite> TopSites(int limit, IEnumerable<string>? exclude = null)
    {
        var excluded = new HashSet<string>(exclude ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        using var c = _db.Open();
        var since = DateTimeOffset.UtcNow.AddDays(-60).ToUnixTimeMilliseconds();
        using var cmd = c.Command("""
            SELECT url, COALESCE(title, ''), visit_count FROM history_urls
            WHERE last_visit > $since AND (url LIKE 'https://%' OR url LIKE 'http://%')
            ORDER BY visit_count DESC, last_visit DESC LIMIT $limit
            """, ("$since", since), ("$limit", (limit * 4) + excluded.Count));
        using var reader = cmd.ExecuteReader();
        var list = new List<TopSite>();
        var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read() && list.Count < limit)
        {
            var url = reader.GetString(0);
            if (excluded.Contains(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                continue;
            }

            // One tile per site: prefer the most visited page of each host.
            if (!seenHosts.Add(uri.Host))
            {
                continue;
            }

            list.Add(new TopSite(url, reader.GetString(1), reader.GetInt32(2)));
        }

        return list;
    }

    public int Count()
    {
        using var c = _db.Open();
        return Convert.ToInt32(ProfileDatabase.Scalar(c, "SELECT COUNT(*) FROM history_visits"));
    }

    public void DeleteVisits(IEnumerable<long> visitIds)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        foreach (var id in visitIds)
        {
            using var cmd = c.Command("DELETE FROM history_visits WHERE id = $id", ("$id", id));
            cmd.ExecuteNonQuery();
        }

        RemoveOrphans(c);
        tx.Commit();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void DeleteUrl(string url)
    {
        using var c = _db.Open();
        using var cmd = c.Command("DELETE FROM history_urls WHERE url = $url", ("$url", url));
        cmd.ExecuteNonQuery();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Deletes visits in [from, to). Pass null for an open bound.</summary>
    public void DeleteRange(DateTime? from, DateTime? to)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        using (var cmd = c.Command(
                   "DELETE FROM history_visits WHERE visit_time >= $from AND visit_time < $to",
                   ("$from", from is null ? long.MinValue : ProfileDatabase.ToUnixMs(from.Value)),
                   ("$to", to is null ? long.MaxValue : ProfileDatabase.ToUnixMs(to.Value))))
        {
            cmd.ExecuteNonQuery();
        }

        RemoveOrphans(c);
        tx.Commit();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Clear() => DeleteRange(null, null);

    private static void RemoveOrphans(Microsoft.Data.Sqlite.SqliteConnection c)
    {
        ProfileDatabase.Execute(c, "DELETE FROM history_urls WHERE id NOT IN (SELECT DISTINCT url_id FROM history_visits);");
        ProfileDatabase.Execute(c, """
            UPDATE history_urls SET
                visit_count = (SELECT COUNT(*) FROM history_visits v WHERE v.url_id = history_urls.id),
                last_visit = (SELECT MAX(visit_time) FROM history_visits v WHERE v.url_id = history_urls.id);
            """);
    }

    internal static string EscapeLike(string text)
        => text.Replace("\\", "\\\\", StringComparison.Ordinal)
               .Replace("%", "\\%", StringComparison.Ordinal)
               .Replace("_", "\\_", StringComparison.Ordinal);
}
