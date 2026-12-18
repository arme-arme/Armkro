using Armchro.Core.Privacy;

namespace Armchro.Core.Data;

public sealed record BlockStatRow(string Day, FilterCategory Category, string Domain, int Count);

public sealed record CategoryTotal(FilterCategory Category, long Count);

public sealed record DomainTotal(string Domain, FilterCategory Category, long Count);

/// <summary>Daily blocked-request counts per category and blocked domain (no page URLs are stored).</summary>
public sealed class BlockStatsRepository
{
    private readonly ProfileDatabase _db;

    internal BlockStatsRepository(ProfileDatabase db) => _db = db;

    public void AddCounts(IEnumerable<BlockStatRow> rows)
    {
        using var c = _db.Open();
        using var tx = c.BeginTransaction();
        foreach (var row in rows)
        {
            using var cmd = c.Command("""
                INSERT INTO block_stats (day, category, domain, count) VALUES ($d, $c, $dom, $n)
                ON CONFLICT(day, category, domain) DO UPDATE SET count = count + $n
                """, ("$d", row.Day), ("$c", (int)row.Category), ("$dom", row.Domain), ("$n", row.Count));
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    public IReadOnlyList<CategoryTotal> TotalsByCategory(DateTime? since = null)
    {
        using var c = _db.Open();
        using var cmd = c.Command("SELECT category, SUM(count) FROM block_stats WHERE day >= $since GROUP BY category ORDER BY category",
            ("$since", (since ?? DateTime.MinValue).ToString("yyyy-MM-dd")));
        using var reader = cmd.ExecuteReader();
        var list = new List<CategoryTotal>();
        while (reader.Read())
        {
            list.Add(new CategoryTotal((FilterCategory)reader.GetInt32(0), reader.GetInt64(1)));
        }

        return list;
    }

    public IReadOnlyList<DomainTotal> TopDomains(int limit, DateTime? since = null)
    {
        using var c = _db.Open();
        using var cmd = c.Command("""
            SELECT domain, category, SUM(count) AS n FROM block_stats WHERE day >= $since
            GROUP BY domain, category ORDER BY n DESC LIMIT $limit
            """, ("$since", (since ?? DateTime.MinValue).ToString("yyyy-MM-dd")), ("$limit", limit));
        using var reader = cmd.ExecuteReader();
        var list = new List<DomainTotal>();
        while (reader.Read())
        {
            list.Add(new DomainTotal(reader.GetString(0), (FilterCategory)reader.GetInt32(1), reader.GetInt64(2)));
        }

        return list;
    }

    public IReadOnlyList<(DateTime Day, long Count)> DailyTotals(int days)
    {
        using var c = _db.Open();
        var since = DateTime.Today.AddDays(-(days - 1)).ToString("yyyy-MM-dd");
        using var cmd = c.Command("SELECT day, SUM(count) FROM block_stats WHERE day >= $since GROUP BY day ORDER BY day", ("$since", since));
        using var reader = cmd.ExecuteReader();
        var map = new Dictionary<string, long>();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetInt64(1);
        }

        var result = new List<(DateTime, long)>();
        for (var i = days - 1; i >= 0; i--)
        {
            var day = DateTime.Today.AddDays(-i);
            result.Add((day, map.TryGetValue(day.ToString("yyyy-MM-dd"), out var n) ? n : 0));
        }

        return result;
    }

    public void Clear()
    {
        using var c = _db.Open();
        ProfileDatabase.Execute(c, "DELETE FROM block_stats;");
    }
}
