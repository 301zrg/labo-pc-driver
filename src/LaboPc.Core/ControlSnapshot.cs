namespace LaboPc.Core;

public sealed record ButtonEvent(long Id, int Button, long SourceUs);

public sealed record ControlSnapshot(
    Guid SessionId, long Sequence, long SentUs, bool Armed,
    double Steering, double Throttle, double Brake,
    long SteeringSourceUs, long ThrottleSourceUs, long BrakeSourceUs,
    uint HeldButtons = 0, ButtonEvent[]? Events = null, bool BrakeSourceRequired = true,
    uint BindAssistButtons = 0);

public readonly record struct OutputState(double Steering, double Throttle, double Brake, uint Buttons)
{
    public static OutputState Neutral => new(0, 0, 0, 0);
}

public sealed class OutputSafetyGate
{
    private readonly long expiryUs;
    private readonly long pulseDurationUs;
    private readonly bool autoRecoverAtNeutral;
    private ControlSnapshot? latest;
    private long lastReceivedUs;
    private bool faulted = true;
    private bool needsDisarm = true;
    private double lastSteering;
    private long? fallbackStartUs;
    private double fallbackSteering;
    private readonly Dictionary<int, long> pulses = new();
    private long lastEventId;
    public string Status { get; private set; } = "disarmed";

    public OutputSafetyGate(long expiryUs = 150_000, long pulseDurationUs = 100_000, bool autoRecoverAtNeutral = false)
    {
        if (expiryUs <= 0) throw new ArgumentOutOfRangeException(nameof(expiryUs));
        if (pulseDurationUs <= 0) throw new ArgumentOutOfRangeException(nameof(pulseDurationUs));
        this.expiryUs = expiryUs;
        this.pulseDurationUs = pulseDurationUs;
        this.autoRecoverAtNeutral = autoRecoverAtNeutral;
    }

    public static OutputSafetyGate CreateForDriving() =>
        new(expiryUs: 650_000, pulseDurationUs: 220_000, autoRecoverAtNeutral: true);

    public bool Accept(ControlSnapshot snapshot, long nowUs)
    {
        if (latest is not null && snapshot.SessionId == latest.SessionId && snapshot.Sequence <= latest.Sequence) return false;
        if (snapshot.SessionId == Guid.Empty || snapshot.Sequence < 0 || !Fresh(snapshot.SentUs, nowUs)
            || !FiniteAxis(snapshot.Steering, -1, 1) || !FiniteAxis(snapshot.Throttle, 0, 1) || !FiniteAxis(snapshot.Brake, 0, 1))
            return false;
        if (latest is not null && snapshot.SessionId != latest.SessionId)
        {
            needsDisarm = true; faulted = true; pulses.Clear(); lastEventId = 0;
        }
        latest = snapshot; lastReceivedUs = nowUs;
        if (!snapshot.Armed) { needsDisarm = false; faulted = true; pulses.Clear(); Status = "disarmed"; return true; }
        if (needsDisarm || !SourcesFresh(snapshot, nowUs)) return true;
        if (faulted)
        {
            var maxSteer = autoRecoverAtNeutral ? 0.08 : 0.03;
            var maxPedal = autoRecoverAtNeutral ? 0.04 : 0.02;
            if (Math.Abs(snapshot.Steering) > maxSteer || snapshot.Throttle > maxPedal || snapshot.Brake > maxPedal) return true;
            faulted = false; fallbackStartUs = null;
        }
        if (snapshot.Events is not null)
            foreach (var e in snapshot.Events)
            {
                if (e.Id <= lastEventId || e.Button is < 1 or > 32 || !Fresh(e.SourceUs, nowUs)) continue;
                lastEventId = e.Id;
                pulses[e.Button] = nowUs + pulseDurationUs;
            }
        return true;
    }

    public OutputState Tick(long nowUs)
    {
        var assistMask = latest is not null && Fresh(lastReceivedUs, nowUs) ? latest.BindAssistButtons : 0u;
        if (latest is null || !latest.Armed || !Fresh(lastReceivedUs, nowUs) || !SourcesFresh(latest, nowUs))
        {
            if (latest?.Armed == true && !autoRecoverAtNeutral) needsDisarm = true;
            faulted = true; pulses.Clear();
            fallbackStartUs ??= nowUs;
            if (fallbackStartUs == nowUs) fallbackSteering = lastSteering;
            lastSteering = fallbackSteering * Math.Clamp(1 - (nowUs - fallbackStartUs.Value) / 250_000.0, 0, 1);
            Status = latest?.Armed == true
                ? (autoRecoverAtNeutral ? "recovering: waiting fresh sensor data" : "fault: expired source or heartbeat")
                : "disarmed";
            return new(lastSteering, 0, 0, latest?.Armed == true ? 0u : assistMask);
        }
        if (faulted || needsDisarm)
        {
            Status = autoRecoverAtNeutral && !needsDisarm
                ? "recovering: center wheel & release pedals to auto-resume"
                : "waiting: disarm then arm at neutral";
            return new(0, 0, 0, assistMask);
        }
        Status = "armed";
        var buttons = latest.HeldButtons | assistMask;
        foreach (var p in pulses) if (p.Value > nowUs) buttons |= 1u << (p.Key - 1);
        lastSteering = latest.Steering;
        var brakeCutThreshold = autoRecoverAtNeutral ? 0.05 : 0.01;
        return new(lastSteering, latest.Brake > brakeCutThreshold ? 0 : latest.Throttle, latest.Brake, buttons);
    }

    private bool Fresh(long sourceUs, long nowUs) => sourceUs > 0 && sourceUs <= nowUs && nowUs - sourceUs <= expiryUs;
    private bool SourcesFresh(ControlSnapshot s, long nowUs) =>
        Fresh(s.SteeringSourceUs, nowUs) && Fresh(s.ThrottleSourceUs, nowUs)
        && (s.BrakeSourceRequired ? Fresh(s.BrakeSourceUs, nowUs) : s.Brake == 0);
    private static bool FiniteAxis(double v, double min, double max) => double.IsFinite(v) && v >= min && v <= max;
}
