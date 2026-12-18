namespace Armchro.App.Infrastructure;

/// <summary>
/// Seams for the end-to-end test build (tests/Armchro.E2E): a shifted clock and a simulated Windows memory
/// load, so tab-lifecycle rules can be exercised without waiting hours or exhausting the test PC's memory.
/// Only code compiled with ARMCHRO_TESTHOOKS changes these values; in releases they stay at their defaults.
/// </summary>
internal static class TestOverrides
{
    public static TimeSpan ClockOffset { get; set; }

    public static int? MemoryLoad { get; set; }

    public static DateTime Now => DateTime.Now + ClockOffset;

    public static int SystemMemoryLoad() => MemoryLoad ?? NativeMethods.SystemMemoryLoad();
}
