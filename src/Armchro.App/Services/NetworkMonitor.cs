using System.Collections.ObjectModel;
using System.Text.Json;
using Armchro.App.Browser;
using Armchro.App.Infrastructure;
using Armchro.Core.Logging;
using Armchro.Core.Privacy;
using Microsoft.Web.WebView2.Core;

namespace Armchro.App.Services;

public sealed class NetworkEntry : ObservableObject
{
    private int? _status;
    private string _statusText = "Pending";
    private string _type = string.Empty;
    private double? _durationMs;
    private long? _size;
    private string? _remote;
    private bool _failed;

    public required string RequestId { get; init; }

    public required string TabTitle { get; init; }

    public required string Url { get; init; }

    public required string Method { get; init; }

    public required DateTime Started { get; init; }

    public double StartTimestamp { get; init; }

    public bool Blocked { get; init; }

    public string? BlockCategory { get; init; }

    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? u.Host : string.Empty;

    public int? Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => Set(ref _statusText, value);
    }

    public string Type
    {
        get => _type;
        set => Set(ref _type, value);
    }

    public double? DurationMs
    {
        get => _durationMs;
        set
        {
            if (Set(ref _durationMs, value))
            {
                OnPropertyChanged(nameof(DurationText));
            }
        }
    }

    public string DurationText => DurationMs is double d ? (d >= 1000 ? $"{d / 1000:0.00} s" : $"{d:0} ms") : string.Empty;

    public long? Size
    {
        get => _size;
        set
        {
            if (Set(ref _size, value))
            {
                OnPropertyChanged(nameof(SizeText));
            }
        }
    }

    public string SizeText => Size is long s ? Core.Platform.CpuSampler.FormatBytes(s) : string.Empty;

    public string? RemoteAddress
    {
        get => _remote;
        set => Set(ref _remote, value);
    }

    public bool Failed
    {
        get => _failed;
        set => Set(ref _failed, value);
    }
}

/// <summary>
/// Optional request monitor built on the DevTools protocol "Network" domain. It is only enabled while
/// the monitor window is open, so it costs nothing the rest of the time.
/// </summary>
public sealed class NetworkMonitor : IDisposable
{
    private const int MaxEntries = 5000;
    private readonly Dictionary<Guid, List<(CoreWebView2DevToolsProtocolEventReceiver Receiver, EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> Handler)>> _subscriptions = new();
    private readonly Dictionary<(Guid, string), NetworkEntry> _byId = new();
    private readonly Dictionary<Guid, (BrowserTab Tab, CoreWebView2 Core)> _attached = new();

    public ObservableCollection<NetworkEntry> Entries { get; } = new();

    public bool Paused { get; set; }

    public async Task AttachAsync(BrowserTab tab)
    {
        var core = tab.WebView.LiveCore();
        if (core is null || _subscriptions.ContainsKey(tab.Id))
        {
            return;
        }

        var list = new List<(CoreWebView2DevToolsProtocolEventReceiver, EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs>)>();
        void Subscribe(string name, Action<JsonElement> action)
        {
            var receiver = core.GetDevToolsProtocolEventReceiver(name);
            EventHandler<CoreWebView2DevToolsProtocolEventReceivedEventArgs> handler = (_, e) =>
            {
                if (Paused)
                {
                    return;
                }

                try
                {
                    using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
                    action(doc.RootElement);
                }
                catch (Exception ex)
                {
                    Log.Debug("Network monitor parse error: " + ex.Message);
                }
            };
            receiver.DevToolsProtocolEventReceived += handler;
            list.Add((receiver, handler));
        }

        Subscribe("Network.requestWillBeSent", p => OnRequest(tab, p));
        Subscribe("Network.responseReceived", p => OnResponse(tab, p));
        Subscribe("Network.loadingFinished", p => OnFinished(tab, p));
        Subscribe("Network.loadingFailed", p => OnFailed(tab, p));
        _subscriptions[tab.Id] = list;
        _attached[tab.Id] = (tab, core);
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
        }
        catch (Exception ex)
        {
            Log.Warn("Could not enable network monitoring for a tab.", ex);
        }
    }

    public void Detach(BrowserTab tab)
    {
        if (!_subscriptions.Remove(tab.Id, out var list))
        {
            return;
        }

        foreach (var (receiver, handler) in list)
        {
            receiver.DevToolsProtocolEventReceived -= handler;
        }

        if (_attached.Remove(tab.Id, out var entry))
        {
            try
            {
                _ = entry.Core.CallDevToolsProtocolMethodAsync("Network.disable", "{}");
            }
            catch
            {
                // the tab may already be gone
            }
        }
    }

    public void AddBlocked(BrowserTab tab, BlockedRequest request)
    {
        if (Paused)
        {
            return;
        }

        Add(new NetworkEntry
        {
            RequestId = "blocked-" + Guid.NewGuid().ToString("N"),
            TabTitle = tab.Title,
            Url = Armchro.Core.Navigation.UrlPrivacy.StripCredentials(request.Url),
            Method = "GET",
            Started = request.Time,
            Blocked = true,
            BlockCategory = request.Category.DisplayName(),
            Type = request.Type.ToString(),
            StatusText = "Blocked: " + request.Category.DisplayName(),
        });
    }

    public void Clear()
    {
        Entries.Clear();
        _byId.Clear();
    }

    private void OnRequest(BrowserTab tab, JsonElement p)
    {
        var id = p.GetProperty("requestId").GetString() ?? string.Empty;
        var request = p.GetProperty("request");
        var url = request.GetProperty("url").GetString() ?? string.Empty;
        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var wall = p.TryGetProperty("wallTime", out var w) ? DateTimeOffset.FromUnixTimeMilliseconds((long)(w.GetDouble() * 1000)).LocalDateTime : DateTime.Now;
        if (_byId.TryGetValue((tab.Id, id), out var existing))
        {
            // redirect: the previous hop finished
            existing.StatusText = "Redirect";
            _byId.Remove((tab.Id, id));
        }

        var entry = new NetworkEntry
        {
            RequestId = id,
            TabTitle = tab.Title,
            Url = Armchro.Core.Navigation.UrlPrivacy.StripCredentials(url),
            Method = request.TryGetProperty("method", out var m) ? m.GetString() ?? "GET" : "GET",
            Started = wall,
            StartTimestamp = p.TryGetProperty("timestamp", out var ts) ? ts.GetDouble() : 0,
            Type = p.TryGetProperty("type", out var t) ? t.GetString() ?? string.Empty : string.Empty,
        };
        _byId[(tab.Id, id)] = entry;
        Add(entry);
    }

    private void OnResponse(BrowserTab tab, JsonElement p)
    {
        var id = p.GetProperty("requestId").GetString() ?? string.Empty;
        if (!_byId.TryGetValue((tab.Id, id), out var entry))
        {
            return;
        }

        var response = p.GetProperty("response");
        var statusText = response.TryGetProperty("statusText", out var st) ? st.GetString() : null;
        if (ContentBlocker.IsBlockedResponse(statusText))
        {
            Entries.Remove(entry); // shown separately as a blocked entry
            _byId.Remove((tab.Id, id));
            return;
        }

        entry.Status = response.TryGetProperty("status", out var s) ? (int)s.GetDouble() : null;
        entry.StatusText = string.IsNullOrEmpty(statusText) ? entry.Status?.ToString() ?? string.Empty : $"{entry.Status} {statusText}";
        if (response.TryGetProperty("fromDiskCache", out var cache) && cache.ValueKind == JsonValueKind.True)
        {
            entry.StatusText += " (cache)";
        }

        if (response.TryGetProperty("remoteIPAddress", out var ip) && ip.GetString() is { Length: > 0 } address)
        {
            var port = response.TryGetProperty("remotePort", out var rp) ? (int)rp.GetDouble() : 0;
            entry.RemoteAddress = port > 0 ? (address.Contains(':') ? $"[{address}]:{port}" : $"{address}:{port}") : address;
        }

        if (p.TryGetProperty("type", out var t) && t.GetString() is { Length: > 0 } type)
        {
            entry.Type = type;
        }
    }

    private void OnFinished(BrowserTab tab, JsonElement p)
    {
        var id = p.GetProperty("requestId").GetString() ?? string.Empty;
        if (!_byId.Remove((tab.Id, id), out var entry))
        {
            return;
        }

        if (p.TryGetProperty("timestamp", out var ts) && entry.StartTimestamp > 0)
        {
            entry.DurationMs = Math.Max(0, (ts.GetDouble() - entry.StartTimestamp) * 1000);
        }

        if (p.TryGetProperty("encodedDataLength", out var len))
        {
            entry.Size = (long)len.GetDouble();
        }
    }

    private void OnFailed(BrowserTab tab, JsonElement p)
    {
        var id = p.GetProperty("requestId").GetString() ?? string.Empty;
        if (!_byId.Remove((tab.Id, id), out var entry))
        {
            return;
        }

        if (p.TryGetProperty("timestamp", out var ts) && entry.StartTimestamp > 0)
        {
            entry.DurationMs = Math.Max(0, (ts.GetDouble() - entry.StartTimestamp) * 1000);
        }

        var canceled = p.TryGetProperty("canceled", out var c) && c.ValueKind == JsonValueKind.True;
        var error = p.TryGetProperty("errorText", out var e) ? e.GetString() : null;
        entry.Failed = !canceled;
        entry.StatusText = canceled ? "Cancelled" : "Failed: " + error;
    }

    private void Add(NetworkEntry entry)
    {
        Entries.Add(entry);
        if (Entries.Count > MaxEntries)
        {
            var removed = Entries[0];
            Entries.RemoveAt(0);
            _byId.Remove(_byId.FirstOrDefault(p => ReferenceEquals(p.Value, removed)).Key);
        }
    }

    public void Dispose()
    {
        foreach (var (tab, _) in _attached.Values.ToList())
        {
            Detach(tab);
        }
    }
}
