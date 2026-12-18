namespace Armchro.Core.Settings;

/// <summary>
/// A settings backup is a file from anywhere (a download, a shared folder, someone else's PC). Restoring it must not
/// silently switch off protection, send data somewhere new or move downloads: this lists every such change so the
/// user can decide, and <see cref="KeepProtections"/> keeps the current values for all of them.
/// </summary>
public static class RestoreSafety
{
    /// <summary>The protection-weakening changes restoring <paramref name="restored"/> would make, in plain words.</summary>
    public static IReadOnlyList<string> WeakerChanges(BrowserSettings current, BrowserSettings restored)
    {
        var changes = new List<string>();
        foreach (var check in Checks)
        {
            if (check.IsWeaker(current, restored))
            {
                changes.Add(check.Describe(current, restored));
            }
        }

        return changes;
    }

    /// <summary>Keeps the current value of every setting <see cref="WeakerChanges"/> would report.</summary>
    public static void KeepProtections(BrowserSettings current, BrowserSettings restored)
    {
        foreach (var check in Checks)
        {
            if (check.IsWeaker(current, restored))
            {
                check.Keep(current, restored);
            }
        }
    }

    private sealed record Check(
        Func<BrowserSettings, BrowserSettings, bool> IsWeaker,
        Func<BrowserSettings, BrowserSettings, string> Describe,
        Action<BrowserSettings, BrowserSettings> Keep);

    private static Check TurnsOff(Func<BrowserSettings, bool> get, Action<BrowserSettings, bool> set, string name)
        => new((c, r) => get(c) && !get(r), (_, _) => name + " would be turned off", (c, r) => set(r, get(c)));

    private static readonly Check[] Checks =
    [
        TurnsOff(s => s.Privacy.BlockingEnabled, (s, v) => s.Privacy.BlockingEnabled = v, "Blocking"),
        TurnsOff(s => s.Privacy.BlockMalicious, (s, v) => s.Privacy.BlockMalicious = v, "Blocking of dangerous sites"),
        TurnsOff(s => s.Privacy.BlockAds, (s, v) => s.Privacy.BlockAds = v, "Ad blocking"),
        TurnsOff(s => s.Privacy.BlockTrackers, (s, v) => s.Privacy.BlockTrackers = v, "Tracker blocking"),
        TurnsOff(s => s.Privacy.CosmeticFiltering, (s, v) => s.Privacy.CosmeticFiltering = v, "Hiding of ad elements"),
        TurnsOff(s => s.Privacy.SendGlobalPrivacyControl, (s, v) => s.Privacy.SendGlobalPrivacyControl = v, "Global Privacy Control"),
        TurnsOff(s => s.Security.ScanDownloadsWithDefender, (s, v) => s.Security.ScanDownloadsWithDefender = v, "Scanning downloads with Microsoft Defender"),
        TurnsOff(s => s.Security.WarnDangerousDownloads, (s, v) => s.Security.WarnDangerousDownloads = v, "Warnings for dangerous downloads"),
        TurnsOff(s => s.Security.AddMarkOfTheWeb, (s, v) => s.Security.AddMarkOfTheWeb = v, "Marking downloads as from the internet"),
        new((c, r) => r.Privacy.TrackingPrevention < c.Privacy.TrackingPrevention,
            (c, r) => $"Tracking prevention would be lowered from {c.Privacy.TrackingPrevention} to {r.Privacy.TrackingPrevention}",
            (c, r) => r.Privacy.TrackingPrevention = c.Privacy.TrackingPrevention),
        new((c, r) => !c.Search.RemoteSuggestions && r.Search.RemoteSuggestions,
            (_, _) => "What you type in the address bar would be sent to the search engine for suggestions",
            (c, r) => r.Search.RemoteSuggestions = c.Search.RemoteSuggestions),
        new((c, r) => !c.Privacy.PasswordAutosave && r.Privacy.PasswordAutosave,
            (_, _) => "Passwords would be saved automatically",
            (c, r) => r.Privacy.PasswordAutosave = c.Privacy.PasswordAutosave),
        new((c, r) => NewEntries(c.Privacy.AllowlistedSites, r.Privacy.AllowlistedSites).Count > 0,
            (c, r) => "Blocking would be paused on: " + string.Join(", ", NewEntries(c.Privacy.AllowlistedSites, r.Privacy.AllowlistedSites)),
            (c, r) => r.Privacy.AllowlistedSites = [.. c.Privacy.AllowlistedSites]),
        new((c, r) => !string.Equals(Trimmed(c.Privacy.CustomRules), Trimmed(r.Privacy.CustomRules), StringComparison.Ordinal),
            (_, _) => "Your own filter rules would be replaced (they can unblock sites)",
            (c, r) => r.Privacy.CustomRules = c.Privacy.CustomRules),
        new((c, r) => SearchTarget(r) is { } target && !string.Equals(target, SearchTarget(c), StringComparison.OrdinalIgnoreCase),
            (_, r) => "Searches would go to " + SearchTarget(r),
            (c, r) =>
            {
                r.Search.EngineId = c.Search.EngineId;
                r.Search.CustomEngines = [.. c.Search.CustomEngines];
            }),
        new((c, r) => !string.Equals(c.Downloads.Folder ?? string.Empty, r.Downloads.Folder ?? string.Empty, StringComparison.OrdinalIgnoreCase),
            (_, r) => "Downloads would be saved to " + (string.IsNullOrEmpty(r.Downloads.Folder) ? "the Downloads folder" : r.Downloads.Folder),
            (c, r) =>
            {
                r.Downloads.Folder = c.Downloads.Folder;
                r.Downloads.AskWhereToSave = c.Downloads.AskWhereToSave;
            }),
    ];

    private static List<string> NewEntries(List<string> current, List<string> restored)
        => restored.Where(s => !current.Contains(s, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static string Trimmed(string? text) => (text ?? string.Empty).Trim();

    /// <summary>The query address of a custom search engine the settings select, or null for a built-in engine.</summary>
    private static string? SearchTarget(BrowserSettings s)
        => s.Search.CustomEngines.FirstOrDefault(e => e.Id == s.Search.EngineId)?.QueryUrl;
}
