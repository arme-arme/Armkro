using Armchro.Core.Settings;

namespace Armchro.Core.Performance;

/// <summary>Whether a page holds text the user typed and has not sent or saved.</summary>
public enum UnsavedWork
{
    None,

    /// <summary>The user typed into a form field or editor that still holds the text.</summary>
    Present,

    /// <summary>The page could not be checked (busy, crashed, not yet loaded): treated as present for automatic decisions.</summary>
    Unknown,
}

public enum TabAction
{
    None,
    Sleep,
    Unload,
}

/// <summary>Facts about one tab that the background-tab rules look at.</summary>
public sealed record TabFacts(
    bool IsActive,
    bool IsPinned,
    bool HasEngine,
    bool IsSleeping,
    bool IsPlayingAudio,
    DateTime? LastAudible,
    bool UsesCaptureDevices,
    bool HasPendingPermission,
    bool HasActiveDownloads,
    bool OnNeverSleepList,
    DateTime LastActivated);

/// <summary>
/// Rules for putting background tabs to sleep and unloading them. Sleeping keeps everything (the page is only
/// paused); unloading discards the page, so it never happens to a tab that is in use: playing or recently
/// playing sound, using the camera, microphone or screen sharing, waiting for a permission answer, downloading,
/// pinned, on the user's never-sleep list, or holding text the user typed (checked by the caller with
/// <see cref="UnsavedWork"/> right before unloading).
/// </summary>
public static class TabLifecyclePolicy
{
    /// <summary>A tab that played sound this recently is still "in use" (a paused video or call).</summary>
    public static readonly TimeSpan RecentAudio = TimeSpan.FromMinutes(10);

    /// <summary>Under memory pressure, only tabs unused for at least this long are unloaded.</summary>
    public static readonly TimeSpan PressureMinimumIdle = TimeSpan.FromMinutes(5);

    /// <summary>Windows memory load (percent of physical memory in use) at which background tabs are unloaded.</summary>
    public const int PressurePercent = 85;

    /// <summary>Why the tab must stay as it is (neither slept nor unloaded), or null.</summary>
    public static string? KeepAwakeReason(TabFacts tab, PerformanceSettings perf, DateTime now)
    {
        if (tab.IsActive)
        {
            return "active tab";
        }

        if (!tab.HasEngine)
        {
            return "not loaded";
        }

        if (tab.IsPlayingAudio)
        {
            return "playing sound";
        }

        if (tab.UsesCaptureDevices)
        {
            return "using the camera, microphone or screen sharing";
        }

        if (tab.HasPendingPermission)
        {
            return "waiting for a permission answer";
        }

        if (tab.HasActiveDownloads)
        {
            return "downloading";
        }

        if (!perf.SleepingTabsEnabled)
        {
            return "sleeping tabs turned off";
        }

        if (tab.OnNeverSleepList)
        {
            return "site on the never-sleep list";
        }

        return null;
    }

    /// <summary>Why the tab must not be unloaded (it may still sleep), or null.</summary>
    public static string? KeepLoadedReason(TabFacts tab, PerformanceSettings perf, DateTime now)
    {
        if (KeepAwakeReason(tab, perf, now) is { } awake)
        {
            return awake;
        }

        if (tab.IsPinned)
        {
            return "pinned";
        }

        if (tab.LastAudible is { } audible && now - audible < RecentAudio)
        {
            return "played sound recently";
        }

        return null;
    }

    /// <summary>What the timers ask for (an unload still needs the caller's unsaved-work check).</summary>
    public static TabAction Scheduled(TabFacts tab, PerformanceSettings perf, DateTime now)
    {
        var idle = now - tab.LastActivated;
        if (perf.UnloadAfterMinutes > 0 && idle >= TimeSpan.FromMinutes(perf.UnloadAfterMinutes) && KeepLoadedReason(tab, perf, now) is null)
        {
            return TabAction.Unload;
        }

        if (!tab.IsSleeping && idle >= TimeSpan.FromMinutes(perf.SleepAfterMinutes) && KeepAwakeReason(tab, perf, now) is null)
        {
            return TabAction.Sleep;
        }

        return TabAction.None;
    }

    public static bool UnderMemoryPressure(int memoryLoadPercent) => memoryLoadPercent >= PressurePercent;

    /// <summary>Tabs that may be unloaded because Windows is short of memory, least recently used first.</summary>
    public static IReadOnlyList<int> PressureCandidates(IReadOnlyList<TabFacts> tabs, PerformanceSettings perf, DateTime now)
        => tabs.Select((t, i) => (Tab: t, Index: i))
            .Where(x => KeepLoadedReason(x.Tab, perf, now) is null && now - x.Tab.LastActivated >= PressureMinimumIdle)
            .OrderBy(x => x.Tab.LastActivated)
            .Select(x => x.Index)
            .ToList();
}
