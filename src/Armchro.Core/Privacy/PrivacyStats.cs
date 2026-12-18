using Armchro.Core.Data;

namespace Armchro.Core.Privacy;

public sealed record BlockedRequest(
    DateTime Time,
    string Url,
    string? PageHost,
    FilterCategory Category,
    string Rule,
    string ListName,
    ResourceType Type);

/// <summary>
/// In-memory record of what was blocked in this session plus pending daily aggregates that are
/// periodically flushed to the profile database (only counts per domain and category are stored).
/// </summary>
public sealed class PrivacyStats
{
    private const int RecentCapacity = 1000;

    private readonly object _gate = new();
    private readonly LinkedList<BlockedRequest> _recent = new();
    private readonly Dictionary<(string Day, FilterCategory Category, string Domain), int> _pending = new();
    private readonly long[] _sessionByCategory = new long[5];

    public event EventHandler<BlockedRequest>? Blocked;

    public long SessionTotal
    {
        get
        {
            lock (_gate)
            {
                return _sessionByCategory.Sum();
            }
        }
    }

    public long SessionCount(FilterCategory category)
    {
        lock (_gate)
        {
            return _sessionByCategory[(int)category];
        }
    }

    public void Record(BlockedRequest request, string domain)
    {
        lock (_gate)
        {
            _recent.AddFirst(request);
            if (_recent.Count > RecentCapacity)
            {
                _recent.RemoveLast();
            }

            _sessionByCategory[(int)request.Category]++;
            var key = (request.Time.ToString("yyyy-MM-dd"), request.Category, domain);
            _pending[key] = _pending.TryGetValue(key, out var n) ? n + 1 : 1;
        }

        Blocked?.Invoke(this, request);
    }

    public IReadOnlyList<BlockedRequest> Recent(int max = RecentCapacity)
    {
        lock (_gate)
        {
            return _recent.Take(max).ToList();
        }
    }

    public void ClearRecent()
    {
        lock (_gate)
        {
            _recent.Clear();
        }
    }

    /// <summary>Writes pending aggregates to the database.</summary>
    public void Flush(BlockStatsRepository repository)
    {
        Dictionary<(string Day, FilterCategory Category, string Domain), int> batch;
        lock (_gate)
        {
            if (_pending.Count == 0)
            {
                return;
            }

            batch = new Dictionary<(string, FilterCategory, string), int>(_pending);
            _pending.Clear();
        }

        repository.AddCounts(batch.Select(p => new BlockStatRow(p.Key.Day, p.Key.Category, p.Key.Domain, p.Value)));
    }
}
