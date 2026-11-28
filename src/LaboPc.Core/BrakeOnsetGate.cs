namespace LaboPc.Core;

/// <summary>Confirms a centered brake onset; once engaged, preserves brake while shifting.</summary>
public sealed class BrakeOnsetGate
{
    public const double EngageThreshold = 0.12;
    public const double ReleaseThreshold = 0.02;
    public const double EngageNeutral = 0.25;
    public const long EngageDwellUs = 60_000;
    private bool engaged;
    private long? aboveSince;
    private long lastSourceUs;

    public double Update(double brake, long sourceUs, double shift = 0)
    {
        if (!double.IsFinite(brake) || brake is < 0 or > 1 || !double.IsFinite(shift)
            || shift is < -1 or > 1 || sourceUs <= 0 || sourceUs <= lastSourceUs)
        { Reset(); return 0; }
        lastSourceUs = sourceUs;
        if (engaged)
        {
            if (brake <= ReleaseThreshold) { engaged = false; aboveSince = null; return 0; }
            return brake;
        }
        // A side stroke can include forward tilt. It cannot start a new brake command.
        // Returning to center starts a new dwell; time spent at the side never counts.
        if (brake < EngageThreshold || Math.Abs(shift) >= EngageNeutral)
        { aboveSince = null; return 0; }
        aboveSince ??= sourceUs;
        if (sourceUs - aboveSince < EngageDwellUs) return 0;
        engaged = true;
        return brake;
    }

    public void Reset() { engaged = false; aboveSince = null; lastSourceUs = 0; }
}
