namespace LaboPc.Core;

public enum OutputBackendKind
{
    VJoy = 0,
    Xbox360 = 1
}

public enum GameIntegrationKind
{
    None = 0,
    Ets2 = 1,
    Ats = 2
}

public enum XboxControlTarget
{
    None = 0,
    A = 1,
    B = 2,
    X = 3,
    Y = 4,
    LeftShoulder = 5,
    RightShoulder = 6,
    Back = 7,
    Start = 8,
    LeftThumb = 9,
    RightThumb = 10,
    Guide = 11,
    DPadUp = 12,
    DPadDown = 13,
    DPadLeft = 14,
    DPadRight = 15
}

public static class XboxControlBits
{
    public const int MaxTargetId = 15;

    public static uint MaskFor(XboxControlTarget target) =>
        target is >= XboxControlTarget.A and <= XboxControlTarget.DPadRight
            ? 1u << ((int)target - 1)
            : 0u;

    public static bool Has(uint mask, XboxControlTarget target) =>
        (mask & MaskFor(target)) != 0;

    public static string ShortLabel(XboxControlTarget target) => target switch
    {
        XboxControlTarget.None => "—",
        XboxControlTarget.A => "A",
        XboxControlTarget.B => "B",
        XboxControlTarget.X => "X",
        XboxControlTarget.Y => "Y",
        XboxControlTarget.LeftShoulder => "LB",
        XboxControlTarget.RightShoulder => "RB",
        XboxControlTarget.Back => "View",
        XboxControlTarget.Start => "Menu",
        XboxControlTarget.LeftThumb => "L3",
        XboxControlTarget.RightThumb => "R3",
        XboxControlTarget.Guide => "Xbox",
        XboxControlTarget.DPadUp => "D-Up",
        XboxControlTarget.DPadDown => "D-Down",
        XboxControlTarget.DPadLeft => "D-Left",
        XboxControlTarget.DPadRight => "D-Right",
        _ => target.ToString()
    };
}

public enum BindAssistAxisKind
{
    None = 0,
    Steering = 1,
    Throttle = 2,
    Brake = 3
}

public sealed record AxisBindAssist(BindAssistAxisKind Axis, double Value);

public sealed record ButtonEvent(long Id, int Button, long SourceUs);

public sealed record ControlSnapshot(
    Guid SessionId, long Sequence, long SentUs, bool Armed,
    double Steering, double Throttle, double Brake,
    long SteeringSourceUs, long ThrottleSourceUs, long BrakeSourceUs,
    uint HeldButtons = 0, ButtonEvent[]? Events = null, bool BrakeSourceRequired = true,
    uint BindAssistButtons = 0,
    bool BrakeCutsThrottle = true,
    double RightStickX = 0, double RightStickY = 0,
    uint XboxHeldButtons = 0, ButtonEvent[]? XboxEvents = null, uint XboxBindAssistButtons = 0,
    AxisBindAssist? BindAssistAxis = null);

public readonly record struct OutputState(
    double Steering, double Throttle, double Brake, uint Buttons,
    double RightStickX = 0, double RightStickY = 0, uint XboxButtons = 0)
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
    private readonly Dictionary<int, long> xboxPulses = new();
    private long lastEventId;
    private long lastXboxEventId;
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
            || !FiniteAxis(snapshot.Steering, -1, 1) || !FiniteAxis(snapshot.Throttle, 0, 1) || !FiniteAxis(snapshot.Brake, 0, 1)
            || !FiniteAxis(snapshot.RightStickX, -1, 1) || !FiniteAxis(snapshot.RightStickY, -1, 1))
            return false;
        if (snapshot.BindAssistAxis is { } axisAssist && !ValidAxisAssist(axisAssist))
            return false;
        if (latest is not null && snapshot.SessionId != latest.SessionId)
        {
            needsDisarm = true; faulted = true; pulses.Clear(); xboxPulses.Clear(); lastEventId = 0; lastXboxEventId = 0;
        }
        latest = snapshot; lastReceivedUs = nowUs;
        if (!snapshot.Armed)
        {
            needsDisarm = false; faulted = true; pulses.Clear(); xboxPulses.Clear(); Status = "disarmed"; return true;
        }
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
        if (snapshot.XboxEvents is not null)
            foreach (var e in snapshot.XboxEvents)
            {
                if (e.Id <= lastXboxEventId || e.Button is < 1 or > XboxControlBits.MaxTargetId || !Fresh(e.SourceUs, nowUs)) continue;
                lastXboxEventId = e.Id;
                xboxPulses[e.Button] = nowUs + pulseDurationUs;
            }
        return true;
    }

    public OutputState Tick(long nowUs)
    {
        var pipeFresh = latest is not null && Fresh(lastReceivedUs, nowUs);
        var assistMask = pipeFresh ? latest!.BindAssistButtons : 0u;
        var xboxAssistMask = pipeFresh ? latest!.XboxBindAssistButtons : 0u;
        var assistAxis = pipeFresh && latest is { Armed: false, BindAssistAxis: { Axis: not BindAssistAxisKind.None } ax }
            ? ax
            : null;

        if (latest is null || !latest.Armed || !pipeFresh || !SourcesFresh(latest, nowUs))
        {
            if (latest?.Armed == true && !autoRecoverAtNeutral) needsDisarm = true;
            faulted = true; pulses.Clear(); xboxPulses.Clear();
            fallbackStartUs ??= nowUs;
            if (fallbackStartUs == nowUs) fallbackSteering = lastSteering;
            lastSteering = fallbackSteering * Math.Clamp(1 - (nowUs - fallbackStartUs.Value) / 250_000.0, 0, 1);
            Status = latest?.Armed == true
                ? (autoRecoverAtNeutral ? "recovering: waiting fresh sensor data" : "fault: expired source or heartbeat")
                : "disarmed";

            if (latest?.Armed == true)
                return new(lastSteering, 0, 0, 0u, 0, 0, 0u);

            var steer = assistAxis is { Axis: BindAssistAxisKind.Steering } ? assistAxis.Value : lastSteering;
            var throttle = assistAxis is { Axis: BindAssistAxisKind.Throttle } ? assistAxis.Value : 0.0;
            var brake = assistAxis is { Axis: BindAssistAxisKind.Brake } ? assistAxis.Value : 0.0;
            return new(steer, throttle, brake, assistMask, 0, 0, xboxAssistMask);
        }
        if (faulted || needsDisarm)
        {
            Status = autoRecoverAtNeutral && !needsDisarm
                ? "recovering: center wheel & release pedals to auto-resume"
                : "waiting: disarm then arm at neutral";
            return new(0, 0, 0, assistMask, 0, 0, xboxAssistMask);
        }
        Status = "armed";
        var buttons = latest.HeldButtons | assistMask;
        foreach (var p in pulses) if (p.Value > nowUs) buttons |= 1u << (p.Key - 1);
        var xboxButtons = latest.XboxHeldButtons | xboxAssistMask;
        foreach (var p in xboxPulses) if (p.Value > nowUs) xboxButtons |= 1u << (p.Key - 1);
        lastSteering = latest.Steering;
        var brakeCutThreshold = autoRecoverAtNeutral ? 0.05 : 0.01;
        var effectiveThrottle = latest.BrakeCutsThrottle && latest.Brake > brakeCutThreshold ? 0 : latest.Throttle;
        return new(lastSteering, effectiveThrottle, latest.Brake, buttons, latest.RightStickX, latest.RightStickY, xboxButtons);
    }

    private bool Fresh(long sourceUs, long nowUs) => sourceUs > 0 && sourceUs <= nowUs && nowUs - sourceUs <= expiryUs;
    private bool SourcesFresh(ControlSnapshot s, long nowUs) =>
        Fresh(s.SteeringSourceUs, nowUs) && Fresh(s.ThrottleSourceUs, nowUs)
        && (s.BrakeSourceRequired ? Fresh(s.BrakeSourceUs, nowUs) : s.Brake == 0);
    private static bool FiniteAxis(double v, double min, double max) => double.IsFinite(v) && v >= min && v <= max;
    private static bool ValidAxisAssist(AxisBindAssist a) => a.Axis switch
    {
        BindAssistAxisKind.None => true,
        BindAssistAxisKind.Steering => FiniteAxis(a.Value, -1, 1),
        BindAssistAxisKind.Throttle or BindAssistAxisKind.Brake => FiniteAxis(a.Value, 0, 1),
        _ => false
    };
}
