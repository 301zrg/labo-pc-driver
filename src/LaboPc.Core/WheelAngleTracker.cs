using System.Numerics;

namespace LaboPc.Core;

public readonly record struct WheelTracking(bool Valid, double PhaseDegrees, double RelativeDegrees,
    double Steering, long SourceUs, string Reason);

/// <summary>
/// Original-slot Joy-Con rotation about its X axis: gravity Y/Z phase plus optional gyro.
/// Short acceleration impulses use gyro prediction; prolonged loss requires explicit centering.
/// </summary>
public sealed class WheelAngleTracker
{
    private double halfRange;
    private readonly double maxSpeed;
    private readonly long maximumGapUs;
    private readonly long gravityBridgeUs;
    private readonly bool autoRecover;
    private bool centered;
    private bool hasCenterReference;
    private double centerPhase;
    private bool fused;
    private double lastPhase;
    private double relative;
    private long lastUs;
    private long lastGravityUs;
    private long lastAdvancedUs;
    private double gyroBias;
    private double lastGyro;
    private byte? lastTimer;
    public double TotalRangeDegrees => halfRange * 2;
    public WheelTracking Current { get; private set; } = new(false, 0, 0, 0, 0, "center required");

    public WheelAngleTracker(double totalRangeDegrees = 900, double maxSpeedDegreesPerSecond = 1080,
        long maximumGapUs = 150_000, long gravityBridgeUs = 500_000, bool autoRecover = false)
    {
        if (!double.IsFinite(totalRangeDegrees) || totalRangeDegrees < 90 || totalRangeDegrees > 2880
            || !double.IsFinite(maxSpeedDegreesPerSecond) || maxSpeedDegreesPerSecond <= 0
            || maximumGapUs <= 0 || gravityBridgeUs <= 0)
            throw new ArgumentException("Invalid wheel tracking parameters.");
        halfRange = totalRangeDegrees / 2;
        maxSpeed = maxSpeedDegreesPerSecond;
        this.maximumGapUs = maximumGapUs;
        this.gravityBridgeUs = gravityBridgeUs;
        this.autoRecover = autoRecover;
    }

    public void SetTotalRangeDegrees(double totalRangeDegrees)
    {
        if (!double.IsFinite(totalRangeDegrees) || totalRangeDegrees < 90 || totalRangeDegrees > 2880)
            throw new ArgumentOutOfRangeException(nameof(totalRangeDegrees), "Total steering range must be between 90 and 2880 degrees.");
        halfRange = totalRangeDegrees / 2;
        if (centered && Current.Valid)
            Publish(Current.SourceUs, Current.Reason);
    }

    public static WheelAngleTracker CreateForDriving(double totalRangeDegrees = 900) =>
        new(totalRangeDegrees, maxSpeedDegreesPerSecond: 1440, maximumGapUs: 600_000, gravityBridgeUs: 1_200_000, autoRecover: true);

    public WheelTracking CenterAt(Vector3 gravity, long sourceUs, double? gyroX = null, byte? deviceTimer = null)
    {
        if (!TryPhase(gravity, out var phase) || sourceUs <= 0) return Lose("invalid gravity or time", sourceUs);
        if (gyroX.HasValue && (!double.IsFinite(gyroX.Value) || Math.Abs(gyroX.Value) > 20))
            return Lose("hold still before centering", sourceUs);
        centered = true; hasCenterReference = true; centerPhase = phase;
        fused = gyroX.HasValue; lastPhase = phase; relative = 0; lastUs = sourceUs;
        gyroBias = gyroX ?? 0; lastGyro = gyroBias; lastTimer = deviceTimer; lastGravityUs = sourceUs;
        lastAdvancedUs = sourceUs;
        return Current = new(true, phase, 0, 0, sourceUs, "centered");
    }

    internal WheelTracking SyncAbsolutePhase(Vector3 gravity, long sourceUs, double? gyroX, byte? deviceTimer)
    {
        if (!TryPhase(gravity, out var phase) || sourceUs <= 0) return Lose("invalid gravity or time", sourceUs);
        if (gyroX.HasValue && (!double.IsFinite(gyroX.Value) || Math.Abs(gyroX.Value) > maxSpeed))
            return Lose("invalid angular rate; center required", sourceUs);
        centered = true; fused = gyroX.HasValue; lastPhase = phase; relative = phase; lastUs = sourceUs;
        lastGyro = gyroX ?? gyroBias; lastTimer = deviceTimer; lastGravityUs = sourceUs;
        lastAdvancedUs = sourceUs;
        return Current = new(true, phase, relative, 0, sourceUs, "tracking: gravity + gyro");
    }

    public WheelTracking Update(Vector3 gravity, long sourceUs, double? gyroX = null, byte? deviceTimer = null)
    {
        var gravityValid = TryPhase(gravity, out var measuredPhase);
        if (sourceUs <= 0) return Lose("invalid time", sourceUs);
        if (!centered)
        {
            if (autoRecover && hasCenterReference && gravityValid && sourceUs > lastUs
                && (!gyroX.HasValue || (double.IsFinite(gyroX.Value) && Math.Abs(gyroX.Value - gyroBias) <= maxSpeed)))
            {
                var outageUs = lastUs > 0 ? sourceUs - lastUs : long.MaxValue;
                var baseAngle = outageUs <= 5_000_000 ? relative : 0.0;
                var basePhase = outageUs <= 5_000_000 ? lastPhase : centerPhase;
                relative = baseAngle + Wrap(measuredPhase - basePhase);
                lastPhase = measuredPhase;
                centered = true;
                fused = gyroX.HasValue;
                lastUs = lastGravityUs = lastAdvancedUs = sourceUs;
                lastGyro = gyroX ?? gyroBias;
                lastTimer = deviceTimer;
                return Publish(sourceUs, "tracking: auto-recovered");
            }
            return Current = new(false, measuredPhase, 0, 0, sourceUs, "center required");
        }
        var gap = sourceUs - lastUs;
        if (gap <= 0 || gap > maximumGapUs) return Lose("sample gap; center required", sourceUs);
        double delta;
        string reason;
        if (fused)
        {
            if (!gyroX.HasValue || !double.IsFinite(gyroX.Value) || Math.Abs(gyroX.Value - gyroBias) > maxSpeed)
                return Lose("invalid angular rate; center required", sourceUs);
            var sampleStepUs = lastTimer.HasValue && deviceTimer.HasValue
                ? ((deviceTimer.Value - lastTimer.Value + 256) & 255) * 5000L : gap;
            if (sampleStepUs > maximumGapUs) return Lose("sensor timer gap; center required", sourceUs);
            if (sampleStepUs > 0) lastAdvancedUs = sourceUs;
            else if (sourceUs - lastAdvancedUs > maximumGapUs) return Lose("sensor timer stopped; center required", sourceUs);
            var seconds = sampleStepUs / 1_000_000.0;
            // Gravity phase changes opposite to the physical Joy-Con X gyro sign.
            delta = -((lastGyro + gyroX.Value) / 2 - gyroBias) * seconds;
            if (Math.Abs(delta) > 120)
            {
                if (autoRecover && gravityValid)
                    delta = Wrap(measuredPhase - lastPhase);
                else
                    return Lose("ambiguous rotation; center required", sourceUs);
            }
            var predicted = Wrap(lastPhase + delta);
            var innovation = Wrap(measuredPhase - predicted);
            var trusted = gravityValid && Math.Abs(gravity.Length() - 1) <= (autoRecover ? 0.25 : 0.2)
                && Math.Abs(innovation) <= (autoRecover ? 45 : 25);
            if (trusted)
            {
                delta += innovation * (1 - Math.Exp(-seconds / 0.12));
                lastGravityUs = sourceUs;
            }
            else if (autoRecover && gravityValid && Math.Abs(gravity.Length() - 1) <= 0.12 && Math.Abs(innovation) <= 95)
            {
                // Clean ~1g gravity after a fast stop or Bluetooth burst: catch up instead of rejecting forever.
                var blend = Math.Abs(gyroX.Value - gyroBias) <= 20 || sampleStepUs >= 60_000
                    ? 1.0
                    : 1 - Math.Exp(-seconds / 0.08);
                delta += innovation * blend;
                lastGravityUs = sourceUs;
                trusted = true;
            }
            if (sourceUs - lastGravityUs > gravityBridgeUs) return Lose("gravity unavailable; center required", sourceUs);
            lastGyro = gyroX.Value; lastTimer = deviceTimer;
            reason = trusted ? "tracking: gravity + gyro" : "tracking: short gyro bridge";
        }
        else
        {
            if (!gravityValid) return Lose("invalid gravity; center required", sourceUs);
            delta = Wrap(measuredPhase - lastPhase);
            var maximumStep = Math.Min(120, maxSpeed * gap / 1_000_000.0 + 5);
            if (Math.Abs(delta) > maximumStep) return Lose("ambiguous rotation; center required", sourceUs);
            reason = "tracking: gravity";
        }
        relative += delta; lastPhase = Wrap(lastPhase + delta); lastUs = sourceUs;
        return Publish(fused ? lastAdvancedUs : sourceUs, reason);
    }

    private WheelTracking Publish(long sourceUs, string reason)
    {
        var unit = Math.Clamp(relative / halfRange, -1, 1);
        const double deadzone = 0.01;
        var steering = Math.Abs(unit) <= deadzone ? 0 : Math.Sign(unit) * (Math.Abs(unit) - deadzone) / (1 - deadzone);
        return Current = new(true, lastPhase, relative, steering, sourceUs, reason);
    }

    public WheelTracking CheckFresh(long nowUs)
    {
        if (centered && (nowUs < lastUs || nowUs - (fused ? lastAdvancedUs : lastUs) > maximumGapUs)) return Lose("sample expired; center required", nowUs);
        return Current;
    }

    private WheelTracking Lose(string reason, long sourceUs)
    {
        centered = false;
        return Current = new(false, Current.PhaseDegrees, 0, 0, sourceUs, reason);
    }

    private static double Wrap(double degrees)
    {
        degrees %= 360;
        if (degrees > 180) degrees -= 360;
        if (degrees < -180) degrees += 360;
        return degrees;
    }

    private static bool TryPhase(Vector3 gravity, out double phase)
    {
        phase = 0;
        if (!float.IsFinite(gravity.X) || !float.IsFinite(gravity.Y) || !float.IsFinite(gravity.Z)) return false;
        var magnitude = gravity.Length();
        var projection = Math.Sqrt(gravity.Y * gravity.Y + gravity.Z * gravity.Z);
        if (magnitude is < 0.7f or > 1.3f || projection < 0.35) return false;
        phase = Math.Atan2(gravity.Z, gravity.Y) * 180 / Math.PI;
        return true;
    }
}
