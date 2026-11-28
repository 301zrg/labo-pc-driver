namespace LaboPc.Core;

public enum ShiftDirection { Down = -1, Up = 1 }

public sealed class ShiftGesture
{
    private readonly double trigger;
    private readonly double neutral;
    private readonly long dwellUs;
    private readonly long rearmUs;
    private bool armed;
    private long? neutralSince;
    private int candidate;
    private long candidateSince;
    private long lastUs = -1;

    public ShiftGesture(double trigger = 0.65, double neutral = 0.25, long dwellUs = 40_000, long rearmUs = 100_000)
    {
        if (!double.IsFinite(neutral) || !double.IsFinite(trigger) || neutral < 0 || trigger <= neutral || trigger > 1 || dwellUs < 0 || rearmUs <= 0)
            throw new ArgumentException("Invalid gesture thresholds.");
        this.trigger = trigger; this.neutral = neutral; this.dwellUs = dwellUs; this.rearmUs = rearmUs;
    }

    public static ShiftGesture CreateForDriving() =>
        new(trigger: 0.38, neutral: 0.24, dwellUs: 20_000, rearmUs: 55_000);

    public ShiftDirection? Update(double position, long nowUs, bool valid)
    {
        if (!valid || !double.IsFinite(position) || nowUs < lastUs) { Reset(); lastUs = nowUs; return null; }
        lastUs = nowUs;
        if (Math.Abs(position) < neutral)
        {
            neutralSince ??= nowUs;
            if (nowUs - neutralSince >= rearmUs) armed = true;
            candidate = 0;
            return null;
        }
        neutralSince = null;
        if (!armed) return null;
        var direction = position >= trigger ? 1 : position <= -trigger ? -1 : 0;
        if (direction == 0) { candidate = 0; return null; }
        if (candidate != direction) { candidate = direction; candidateSince = nowUs; }
        if (nowUs - candidateSince < dwellUs) return null;
        armed = false; candidate = 0;
        return (ShiftDirection)direction;
    }

    public void Reset() { armed = false; neutralSince = null; candidate = 0; lastUs = -1; }
}
