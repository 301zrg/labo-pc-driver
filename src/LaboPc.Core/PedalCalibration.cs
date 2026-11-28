using System.Numerics;

namespace LaboPc.Core;

/// <summary>Two stationary original-slot gravity references; no fixed Joy-Con axis assumption.</summary>
public sealed class PedalCalibration
{
    private readonly Vector3 radial;
    private readonly Vector3 tangent;
    private readonly Vector3 normal;
    public Vector3 ReleasedGravity { get; }
    public Vector3 PressedGravity { get; }
    public double SpanDegrees { get; }
    public double Deadzone { get; }
    public double PressedDeadzone { get; }

    public PedalCalibration(Vector3 releasedGravity, Vector3 pressedGravity, double deadzone = 0.02, double pressedDeadzone = 0.02)
    {
        if (!GravityValid(releasedGravity) || !GravityValid(pressedGravity)
            || !double.IsFinite(deadzone) || deadzone is < 0 or > 0.1
            || !double.IsFinite(pressedDeadzone) || pressedDeadzone is < 0 or > 0.1)
            throw new ArgumentException("Invalid pedal references or deadzone.");
        ReleasedGravity = releasedGravity; PressedGravity = pressedGravity; Deadzone = deadzone; PressedDeadzone = pressedDeadzone;
        radial = Vector3.Normalize(releasedGravity);
        var pressed = Vector3.Normalize(pressedGravity);
        var cosine = Math.Clamp(Vector3.Dot(radial, pressed), -1f, 1f);
        SpanDegrees = Math.Acos(cosine) * 180 / Math.PI;
        if (SpanDegrees is < 5 or > 120)
            throw new ArgumentException("Pedal reference separation must be 5–120 degrees; collect both positions again.");
        tangent = Vector3.Normalize(pressed - radial * cosine);
        normal = Vector3.Normalize(Vector3.Cross(radial, tangent));
    }

    public bool TryProject(Vector3 gravity, out Vector3 projected)
    {
        projected = default;
        if (!GravityValid(gravity)) return false;
        projected = new(Vector3.Dot(gravity, normal), Vector3.Dot(gravity, radial), Vector3.Dot(gravity, tangent));
        // The original pedal should follow the calibrated plane; substantial base tilt is not pedal travel.
        return Math.Abs(projected.X) <= 0.25 && Math.Sqrt(projected.Y * projected.Y + projected.Z * projected.Z) >= 0.7;
    }

    public double ProjectGyro(Vector3 gyro) => Vector3.Dot(gyro, normal);

    public bool TryAngle(Vector3 gravity, out double degrees)
    {
        degrees = 0;
        if (!TryProject(gravity, out var projected)) return false;
        degrees = Math.Atan2(projected.Z, projected.Y) * 180 / Math.PI;
        return true;
    }

    public double MapAngle(double degrees)
    {
        if (!double.IsFinite(degrees)) throw new ArgumentException("Invalid pedal angle.");
        var unit = Math.Clamp(degrees / SpanDegrees, 0, 1);
        if (unit <= Deadzone) return 0;
        if (unit >= 1 - PressedDeadzone) return 1;
        return (unit - Deadzone) / (1 - Deadzone - PressedDeadzone);
    }

    private static bool GravityValid(Vector3 gravity) =>
        float.IsFinite(gravity.X) && float.IsFinite(gravity.Y) && float.IsFinite(gravity.Z)
        && gravity.Length() is >= 0.8f and <= 1.2f;
}

public readonly record struct PedalTracking(bool Valid, double Degrees, double Throttle, long SourceUs, string Reason);

/// <summary>Uses the wheel's tested sensor timing/fusion in the pedal's calibrated coordinate frame.</summary>
public sealed class PedalAngleTracker
{
    private readonly WheelAngleTracker fusion;
    private readonly long gravityBridgeUs;
    private readonly double overtravelMarginDegrees;
    private readonly bool autoRecover;
    private bool hasResumedOnce;
    private long lastTrustedGravityUs;
    private long lastFaultUs;
    public PedalCalibration Calibration { get; }
    public PedalTracking Current { get; private set; } = new(false, 0, 0, 0, "release and resume required");

    public PedalAngleTracker(PedalCalibration calibration, long maximumGapUs = 150_000,
        long gravityBridgeUs = 150_000, double overtravelMarginDegrees = 10, bool autoRecover = false)
    {
        Calibration = calibration;
        this.gravityBridgeUs = gravityBridgeUs;
        this.overtravelMarginDegrees = overtravelMarginDegrees;
        this.autoRecover = autoRecover;
        fusion = new WheelAngleTracker(
            maxSpeedDegreesPerSecond: autoRecover ? 1440 : 1080,
            maximumGapUs: maximumGapUs,
            gravityBridgeUs: Math.Max(500_000, gravityBridgeUs),
            autoRecover: autoRecover);
    }

    public static PedalAngleTracker CreateForDriving(PedalCalibration calibration) =>
        new(calibration, maximumGapUs: 600_000, gravityBridgeUs: 900_000, overtravelMarginDegrees: 45, autoRecover: true);

    public PedalTracking ResumeAtReleased(Vector3 gravity, Vector3 gyro, long sourceUs, byte deviceTimer)
    {
        if (!Calibration.TryProject(gravity, out var projected) || !GyroValid(gyro)
            || !Calibration.TryAngle(gravity, out var degrees) || degrees < -5
            || degrees > Calibration.SpanDegrees * (Calibration.Deadzone + 0.00001))
            return Fault("hold the pedal released before resuming", sourceUs);
        var result = fusion.CenterAt(projected, sourceUs, Calibration.ProjectGyro(gyro), deviceTimer);
        if (!result.Valid) return Fault(result.Reason, sourceUs);
        hasResumedOnce = true;
        lastTrustedGravityUs = sourceUs;
        return Apply(result);
    }

    public PedalTracking Update(Vector3 gravity, Vector3 gyro, long sourceUs, byte deviceTimer)
    {
        if (!Current.Valid)
        {
            if (autoRecover && hasResumedOnce && GyroValid(gyro)
                && Calibration.TryProject(gravity, out var recProj)
                && Calibration.TryAngle(gravity, out var recDeg)
                && recDeg >= -overtravelMarginDegrees && recDeg <= Calibration.SpanDegrees + overtravelMarginDegrees)
            {
                var outageUs = lastFaultUs > 0 && sourceUs > lastFaultUs ? sourceUs - lastFaultUs : long.MaxValue;
                if (Calibration.MapAngle(recDeg) <= 0.06 || outageUs <= 1_500_000)
                {
                    var synced = fusion.SyncAbsolutePhase(recProj, sourceUs, Calibration.ProjectGyro(gyro), deviceTimer);
                    if (synced.Valid)
                    {
                        lastTrustedGravityUs = sourceUs;
                        return Apply(synced);
                    }
                }
            }
            return Current; // Reconnection alone cannot resume throttle without recovery check.
        }
        if (!GyroValid(gyro)) return Fault("invalid pedal angular rate", sourceUs);
        var projected = Calibration.TryProject(gravity, out var value) ? value : Vector3.Zero;
        var result = fusion.Update(projected, sourceUs, Calibration.ProjectGyro(gyro), deviceTimer);
        if (!result.Valid) return Fault(result.Reason, sourceUs);
        if (result.Reason == "tracking: gravity + gyro") lastTrustedGravityUs = result.SourceUs;
        // Pedal acceleration impulses get a shorter bridge than steering in strict diagnostic mode.
        if (sourceUs - lastTrustedGravityUs > gravityBridgeUs) return Fault("pedal gravity unavailable; release and resume required", sourceUs);
        return Apply(result);
    }

    public PedalTracking CheckFresh(long nowUs)
    {
        if (!Current.Valid) return Current;
        var result = fusion.CheckFresh(nowUs);
        return result.Valid ? Current : Fault(result.Reason, nowUs);
    }

    private PedalTracking Apply(WheelTracking result)
    {
        var angle = result.PhaseDegrees;
        if (angle < -overtravelMarginDegrees || angle > Calibration.SpanDegrees + overtravelMarginDegrees)
            return Fault("pedal outside calibrated travel; release and resume required", result.SourceUs);
        return Current = new(true, angle, Calibration.MapAngle(angle), result.SourceUs, result.Reason);
    }

    private PedalTracking Fault(string reason, long sourceUs)
    {
        lastFaultUs = sourceUs;
        return Current = new(false, Current.Degrees, 0, sourceUs, reason);
    }

    private bool GyroValid(Vector3 gyro) =>
        float.IsFinite(gyro.X) && float.IsFinite(gyro.Y) && float.IsFinite(gyro.Z) && gyro.Length() < (autoRecover ? 1440 : 1080);
}
