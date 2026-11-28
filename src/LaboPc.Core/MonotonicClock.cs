using System.Diagnostics;

namespace LaboPc.Core;

public static class MonotonicClock
{
    // Same Windows performance counter across processes; do not serialize a per-process origin.
    public static long NowUs => (long)(Stopwatch.GetTimestamp() * (1_000_000.0 / Stopwatch.Frequency));
}
