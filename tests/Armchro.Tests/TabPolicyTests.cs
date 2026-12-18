using Armchro.Core.Performance;
using Armchro.Core.Settings;

namespace Armchro.Tests;

/// <summary>Area 3/4/9: when background tabs may sleep or be unloaded, and when they must be left alone.</summary>
public sealed class TabPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0);
    private static readonly PerformanceSettings Perf = new() { SleepingTabsEnabled = true, SleepAfterMinutes = 15, UnloadAfterMinutes = 120 };

    private static TabFacts Tab(int idleMinutes = 200, bool active = false, bool pinned = false, bool engine = true, bool sleeping = false,
        bool audio = false, int? audibleMinutesAgo = null, bool capture = false, bool prompt = false, bool download = false, bool neverSleep = false)
        => new(active, pinned, engine, sleeping, audio, audibleMinutesAgo is { } a ? Now.AddMinutes(-a) : null, capture, prompt, download, neverSleep,
            Now.AddMinutes(-idleMinutes));

    [Fact]
    public void IdleBackgroundTab_SleepsThenUnloads()
    {
        Assert.Equal(TabAction.None, TabLifecyclePolicy.Scheduled(Tab(idleMinutes: 5), Perf, Now));
        Assert.Equal(TabAction.Sleep, TabLifecyclePolicy.Scheduled(Tab(idleMinutes: 20), Perf, Now));
        Assert.Equal(TabAction.None, TabLifecyclePolicy.Scheduled(Tab(idleMinutes: 20, sleeping: true), Perf, Now));
        Assert.Equal(TabAction.Unload, TabLifecyclePolicy.Scheduled(Tab(idleMinutes: 130, sleeping: true), Perf, Now));
    }

    public static TheoryData<string, TabFacts, TabAction> InUse() => new()
    {
        { "active", Tab(active: true), TabAction.None },
        { "playing sound", Tab(audio: true), TabAction.None },
        { "camera or microphone", Tab(capture: true), TabAction.None },
        { "permission prompt", Tab(prompt: true), TabAction.None },
        { "downloading", Tab(download: true), TabAction.None },
        { "never-sleep site", Tab(neverSleep: true), TabAction.None },
        { "not loaded", Tab(engine: false), TabAction.None },
        { "pinned: may sleep, never unloaded", Tab(pinned: true), TabAction.Sleep },
        { "paused video 5 min ago: may sleep, not unloaded", Tab(audibleMinutesAgo: 5), TabAction.Sleep },
        { "sound 30 min ago: unloaded", Tab(audibleMinutesAgo: 30), TabAction.Unload },
    };

    [Theory]
    [MemberData(nameof(InUse))]
    public void TabsInUse_AreLeftAlone(string why, TabFacts tab, TabAction expected)
        => Assert.True(expected == TabLifecyclePolicy.Scheduled(tab, Perf, Now), why);

    [Fact]
    public void SleepingTabsTurnedOff_NothingHappensAutomatically()
    {
        var off = new PerformanceSettings { SleepingTabsEnabled = false, SleepAfterMinutes = 15, UnloadAfterMinutes = 120 };
        Assert.Equal(TabAction.None, TabLifecyclePolicy.Scheduled(Tab(idleMinutes: 500), off, Now));
        Assert.Empty(TabLifecyclePolicy.PressureCandidates([Tab(idleMinutes: 500)], off, Now));
    }

    [Theory]
    [InlineData(84, false)]
    [InlineData(85, true)]
    [InlineData(99, true)]
    [InlineData(-1, false)]
    public void MemoryPressure_StartsAt85Percent(int load, bool pressure)
        => Assert.Equal(pressure, TabLifecyclePolicy.UnderMemoryPressure(load));

    [Fact]
    public void MemoryPressure_UnloadsLeastRecentlyUsedEligibleTabsFirst()
    {
        var tabs = new[]
        {
            Tab(idleMinutes: 30),               // 0: eligible
            Tab(idleMinutes: 90),               // 1: eligible, oldest
            Tab(idleMinutes: 3),                // 2: used within 5 minutes
            Tab(idleMinutes: 200, audio: true), // 3: playing sound
            Tab(idleMinutes: 300, pinned: true),// 4: pinned
            Tab(idleMinutes: 60, active: true), // 5: active
            Tab(idleMinutes: 400, engine: false),// 6: already unloaded
        };
        Assert.Equal([1, 0], TabLifecyclePolicy.PressureCandidates(tabs, Perf, Now));
    }

    [Fact]
    public void RepeatedPressure_RunsOutOfCandidatesInsteadOfLooping()
    {
        var tabs = new List<TabFacts> { Tab(idleMinutes: 30), Tab(idleMinutes: 40) };
        for (var round = 0; round < 2; round++)
        {
            var next = TabLifecyclePolicy.PressureCandidates(tabs, Perf, Now)[0];
            tabs[next] = tabs[next] with { HasEngine = false }; // unloaded
        }

        Assert.Empty(TabLifecyclePolicy.PressureCandidates(tabs, Perf, Now));
    }
}
