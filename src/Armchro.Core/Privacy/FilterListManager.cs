using System.Net.Http.Headers;
using Armchro.Core.Logging;
using Armchro.Core.Settings;

namespace Armchro.Core.Privacy;

/// <summary>
/// Owns the shared filter engine: loads cached lists, downloads updates in the background and
/// rebuilds the engine off the UI thread. Downloading a list sends nothing about the user's browsing.
/// </summary>
public sealed class FilterListManager : IDisposable
{
    private const long MaxListBytes = 40L * 1024 * 1024;

    private readonly AppSettings _settings;
    private readonly Action _saveSettings;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SemaphoreSlim _cacheGate = new(1, 1);
    private int _buildGeneration;
    private Task _cacheWritten = Task.CompletedTask;

    public FilterListManager(AppSettings settings, Action saveSettings, HttpMessageHandler? handler = null)
    {
        _settings = settings;
        _saveSettings = saveSettings;
        // No cookies, no version in the user agent: list servers learn nothing that recognises this PC.
        _http = handler is null ? Net.PrivateHttp.Create(TimeSpan.FromSeconds(90)) : new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) };
    }

    public FilterEngine Engine { get; private set; } = FilterEngine.Empty;

    public bool IsUpdating { get; private set; }

    public DateTimeOffset? LastBuilt { get; private set; }

    public event EventHandler? EngineChanged;

    public event EventHandler? StatusChanged;

    public IReadOnlyList<FilterListSubscription> Subscriptions => _settings.FilterLists;

    public string CacheFile(FilterListSubscription subscription)
        => Path.Combine(AppPaths.FilterListsDir, SafeFileName(subscription.Id) + ".txt");

    public bool HasCache(FilterListSubscription subscription) => subscription.IsBuiltIn || File.Exists(CacheFile(subscription));

    /// <summary>
    /// Instantly loads only the small built-in lists so blocking is active from the first page, while the
    /// full engine is built later (see <see cref="RebuildAsync"/>) without slowing down startup.
    /// </summary>
    public void LoadBuiltInLists()
    {
        var builder = new FilterEngineBuilder();
        foreach (var subscription in _settings.FilterLists.Where(s => s.Enabled && s.IsBuiltIn))
        {
            if (BuiltInText(subscription.Id) is { } text)
            {
                builder.AddList(subscription.Name, subscription.Category, text);
            }
        }

        Engine = builder.Build();
    }

    private readonly TaskCompletionSource _fullEngineReady = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the full lists (not only the built-in ones) have been loaded the first time.</summary>
    public Task FullEngineReady => _fullEngineReady.Task;

    /// <summary>Waits until the full lists are active, at most <paramref name="timeout"/>.</summary>
    public async Task WaitForFullEngineAsync(TimeSpan timeout)
    {
        if (!_fullEngineReady.Task.IsCompleted)
        {
            await Task.WhenAny(_fullEngineReady.Task, Task.Delay(timeout)).ConfigureAwait(false);
        }
    }

    /// <summary>Rebuilds the engine from the built-in lists and the cached copies of downloaded lists.</summary>
    /// <param name="lowPriority">Build on a below-normal priority thread so it never competes with the interface.</param>
    public async Task RebuildAsync(bool lowPriority = false)
    {
        Action? writeCache = null;
        var generation = 0;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var (engine, write) = lowPriority ? await RunLowPriority(BuildEngine).ConfigureAwait(false) : await Task.Run(BuildEngine).ConfigureAwait(false);
            Engine = engine;
            LastBuilt = DateTimeOffset.Now;
            generation = Interlocked.Increment(ref _buildGeneration);
            writeCache = write;
            Log.Info($"Filter engine built: {engine.NetworkRuleCount} network rules, {engine.CosmeticRuleCount} cosmetic rules, {engine.UnsupportedRuleCount} skipped.");
        }
        finally
        {
            _gate.Release();
            _fullEngineReady.TrySetResult();
        }

        EngineChanged?.Invoke(this, EventArgs.Empty);

        // Written only after the new engine is in use: on a first start pages wait for the full lists, and writing
        // the cache (about 19 MB plus its SHA-256) before that measurably delayed the first page.
        if (writeCache is not null)
        {
            _cacheWritten = WriteCacheAsync(writeCache, generation);
        }
    }

    /// <summary>Completes when the compiled cache of the latest build has been written or skipped (for tests).</summary>
    public Task CacheWritten => _cacheWritten;

    private async Task WriteCacheAsync(Action write, int generation)
    {
        await _cacheGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // A newer engine was built meanwhile: its own write (or its loaded cache) is the current one.
            if (generation == Volatile.Read(ref _buildGeneration))
            {
                await RunLowPriority(() =>
                {
                    write();
                    return true;
                }).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // The cache only saves time: never let it affect the engine that was just built.
            Log.Warn("The compiled filter cache could not be written; the lists are parsed at the next start.", ex);
        }
        finally
        {
            _cacheGate.Release();
        }
    }

    private static Task<T> RunLowPriority<T>(Func<T> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(work());
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "Armchro filter engine build",
        };
        thread.Start();
        return completion.Task;
    }

    /// <summary>Downloads lists that are missing or older than the update interval (or all, when forced).</summary>
    public async Task<int> UpdateAsync(bool force, CancellationToken cancellationToken = default)
    {
        var due = _settings.FilterLists
            .Where(s => s.Enabled && !s.IsBuiltIn && !string.IsNullOrEmpty(s.Url))
            .Where(s => force || !File.Exists(CacheFile(s)) || s.LastUpdated is null
                        || DateTimeOffset.Now - s.LastUpdated.Value > TimeSpan.FromHours(_settings.FilterListUpdateIntervalHours))
            .ToList();

        if (due.Count == 0)
        {
            return 0;
        }

        IsUpdating = true;
        StatusChanged?.Invoke(this, EventArgs.Empty);
        var updated = 0;
        try
        {
            foreach (var subscription in due)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = CacheFile(subscription);
                var temp = path + ".tmp";
                try
                {
                    var text = await DownloadAsync(subscription.Url!, cancellationToken).ConfigureAwait(false);

                    // The cached copy is the last known-good list: it is replaced only by a download that passes
                    // every check, and only through an atomic rename.
                    var previousRules = File.Exists(path) ? Math.Max(subscription.RuleCount, CountRules(File.ReadLines(path))) : 0;
                    var verdict = FilterListValidation.Check(text, previousRules);
                    if (!verdict.Accepted)
                    {
                        throw new InvalidDataException(verdict.Error);
                    }

                    await File.WriteAllTextAsync(temp, text, cancellationToken).ConfigureAwait(false);
                    File.Move(temp, path, overwrite: true);
                    subscription.LastUpdated = DateTimeOffset.Now;
                    subscription.LastError = null;
                    updated++;
                    Log.Info($"Filter list '{subscription.Id}' updated ({text.Length / 1024} KB, {verdict.Rules} rules).");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    subscription.LastError = ex is TaskCanceledException ? "Timed out" : ex.Message;
                    Log.Warn($"Filter list '{subscription.Id}' could not be updated: {subscription.LastError} (the previous copy stays in use)");
                    try
                    {
                        File.Delete(temp);
                    }
                    catch
                    {
                        // nothing to clean up
                    }
                }
            }

            _saveSettings();
        }
        finally
        {
            IsUpdating = false;
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }

        if (updated > 0)
        {
            await RebuildAsync().ConfigureAwait(false);
        }

        return updated;
    }

    public FilterListSubscription AddCustomList(string name, string url, FilterCategory category)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("Filter list URLs must be absolute https:// addresses.");
        }

        if (_settings.FilterLists.Any(l => string.Equals(l.Url, uri.AbsoluteUri, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("This list is already subscribed.");
        }

        var subscription = new FilterListSubscription
        {
            Id = "user-" + Guid.NewGuid().ToString("N")[..10],
            Name = string.IsNullOrWhiteSpace(name) ? uri.Host : name.Trim(),
            Url = uri.AbsoluteUri,
            Category = category,
            Enabled = true,
            IsUserAdded = true,
        };
        _settings.FilterLists.Add(subscription);
        _saveSettings();
        return subscription;
    }

    public void RemoveList(FilterListSubscription subscription)
    {
        if (!subscription.IsUserAdded)
        {
            throw new InvalidOperationException("Default lists can be disabled but not removed.");
        }

        _settings.FilterLists.Remove(subscription);
        try
        {
            File.Delete(CacheFile(subscription));
        }
        catch
        {
            // ignore
        }

        _saveSettings();
    }

    /// <summary>Compiles a profile's custom rules into their own small engine.</summary>
    public static FilterEngine BuildCustomEngine(string? rules)
    {
        if (string.IsNullOrWhiteSpace(rules))
        {
            return FilterEngine.Empty;
        }

        var builder = new FilterEngineBuilder();
        builder.AddList("Custom rules", FilterCategory.Custom, rules);
        return builder.Build();
    }

    public static string? BuiltInText(string id) => id switch
    {
        "armchro-ads" => BuiltInFilters.Ads,
        "armchro-trackers" => BuiltInFilters.Trackers,
        _ => null,
    };

    /// <returns>The engine and, if it was parsed from the lists, the action that writes its compiled cache.</returns>
    private (FilterEngine Engine, Action? WriteCache) BuildEngine()
    {
#if ARMCHRO_TESTHOOKS
        // Simulates a slow PC so tests can check that pages wait for the full lists.
        if (int.TryParse(Environment.GetEnvironmentVariable("ARMCHRO_E2E_FILTER_BUILD_DELAY_MS"), out var delay))
        {
            Thread.Sleep(delay);
        }
#endif
        var sources = new List<(FilterListSubscription Subscription, EngineCache.ListSource Source)>();
        foreach (var subscription in _settings.FilterLists.ToList())
        {
            if (!subscription.Enabled)
            {
                continue;
            }

            if (subscription.IsBuiltIn)
            {
                if (BuiltInText(subscription.Id) is { } text)
                {
                    sources.Add((subscription, new EngineCache.ListSource(subscription.Name, subscription.Category, text, null)));
                }
            }
            else if (CacheFile(subscription) is var path && File.Exists(path))
            {
                sources.Add((subscription, new EngineCache.ListSource(subscription.Name, subscription.Category, null, path)));
            }
        }

        // A normal start: the compiled engine of exactly these lists (see EngineCache) instead of parsing them again.
        var key = EngineCache.ComputeKey(sources.Select(s => s.Source).ToList());
        if (key is not null && EngineCache.TryLoad(CompiledCacheFile, key, out var cachedStats) is { } cached && cachedStats.Count == sources.Count)
        {
            for (var i = 0; i < sources.Count; i++)
            {
                sources[i].Subscription.RuleCount = cachedStats[i].NetworkRules + cachedStats[i].CosmeticRules;
            }

            Log.Info("Filter engine loaded from the compiled cache.");
            return (cached, null);
        }

        var builder = new FilterEngineBuilder();
        builder.RecordResidualLines();
        foreach (var (subscription, source) in sources)
        {
            try
            {
                // Streamed through one reused buffer: a 15 MB list is never loaded as one string, nor as a string per line.
                var stats = source.BuiltInText is { } text
                    ? builder.AddList(subscription.Name, subscription.Category, text)
                    : builder.AddFile(subscription.Name, subscription.Category, source.FilePath!);
                subscription.RuleCount = stats.NetworkRules + stats.CosmeticRules;
            }
            catch (Exception ex)
            {
                Log.Warn($"Cached filter list '{subscription.Id}' could not be read.", ex);
                key = null; // an incomplete engine is never cached
            }
        }

        var engine = builder.Build();
        var cacheKey = key;
        var cachePath = CompiledCacheFile; // the folder of this build, even if the write runs later
        return key is not null && builder.GetCacheData() is { } data
            ? (engine, () => EngineCache.Save(cachePath, cacheKey!, engine, data))
            : (engine, null);
    }

    /// <summary>The compiled engine of the enabled lists (see <see cref="EngineCache"/>).</summary>
    public static string CompiledCacheFile => Path.Combine(AppPaths.FilterListsDir, "engine.cache");

    private async Task<string> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is long length && length > MaxListBytes)
        {
            throw new InvalidDataException("List is larger than 40 MB.");
        }

        // Read with a hard limit: a server that sends no length (or lies about it) cannot fill the memory.
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxListBytes)
            {
                throw new InvalidDataException("List is larger than 40 MB.");
            }

            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        if (bytes.IndexOf((byte)0) >= 0)
        {
            throw new InvalidDataException("The server sent binary data instead of a filter list.");
        }

        try
        {
            return new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart((char)0xFEFF); // without a byte order mark
        }
        catch (System.Text.DecoderFallbackException)
        {
            // Some lists are Latin-1; that is still text.
            return System.Text.Encoding.Latin1.GetString(bytes);
        }
    }

    private static int CountRules(IEnumerable<string> lines)
    {
        var builder = new FilterEngineBuilder();
        var stats = builder.AddLines("count", FilterCategory.Ads, lines);
        return stats.NetworkRules + stats.CosmeticRules;
    }

    private static string SafeFileName(string id)
        => string.Concat(id.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }
}
