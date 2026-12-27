using System.Diagnostics;

namespace Voce.Sync;

/// <summary>
/// Orologio monotono Windows basato su QueryPerformanceCounter convertito in nanosecondi interi (Int128).
/// </summary>
public static class QpcClock
{
    private static readonly long Frequency = Stopwatch.Frequency;

    public static long NowNs()
    {
        long ticks = Stopwatch.GetTimestamp();
        Int128 ns = (Int128)ticks * 1_000_000_000L / Frequency;
        return (long)ns;
    }
}
