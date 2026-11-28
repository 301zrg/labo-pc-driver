using System.Numerics;

namespace LaboPc.Core;

public readonly record struct AuxTiltPosition(double ForwardDegrees, double LateralDegrees, double Brake, double Shift);

/// <summary>Design-center tilt frame; a distinct natural rear rest can still map to released brake.</summary>
public sealed class AuxTiltCalibration
{
    private readonly Vector3 radial;
    private readonly Vector3 forward;
    private readonly Vector3 lateral;
    public Vector3 CenterGravity { get; }
    public Vector3 ForwardGravity { get; }
    public Vector3 LeftGravity { get; }
    public Vector3 RightGravity { get; }
    public Vector3 ReleasedGravity { get; }
    public double ForwardSpanDegrees { get; }
    public double LeftSpanDegrees { get; }
    public double RightSpanDegrees { get; }
    public double ReleasedForwardDegrees { get; }
    public double LeftForwardDegrees { get; }
    public double RightForwardDegrees { get; }
    public double BrakeDeadzone { get; }
    public double FullBrakeDeadzone { get; }
    public double ForwardOvertravelDegrees { get; }
    public double LateralOvertravelDegrees { get; }
    public bool FilterBrakeOnset { get; }

    public AuxTiltCalibration(Vector3 center, Vector3 fullForward, Vector3 fullLeft, Vector3 fullRight,
        Vector3 released, double brakeDeadzone = 0.05, double fullBrakeDeadzone = 0.02, double forwardOvertravelDegrees = 10, double lateralOvertravelDegrees = 10, bool filterBrakeOnset = false)
    {
        if (new[] { center, fullForward, fullLeft, fullRight, released }.Any(g => !GravityValid(g))
            || !double.IsFinite(brakeDeadzone) || brakeDeadzone is < 0 or > 0.5
            || !double.IsFinite(fullBrakeDeadzone) || fullBrakeDeadzone is < 0 or > 0.1
            || !double.IsFinite(forwardOvertravelDegrees) || forwardOvertravelDegrees is < 0 or > 20
            || !double.IsFinite(lateralOvertravelDegrees) || lateralOvertravelDegrees is < 0 or > 20)
            throw new ArgumentException("Invalid auxiliary references or brake deadzone.");
        CenterGravity = center; ForwardGravity = fullForward; LeftGravity = fullLeft;
        RightGravity = fullRight; ReleasedGravity = released;
        BrakeDeadzone = brakeDeadzone; FullBrakeDeadzone = fullBrakeDeadzone;
        ForwardOvertravelDegrees = forwardOvertravelDegrees; LateralOvertravelDegrees = lateralOvertravelDegrees;
        FilterBrakeOnset = filterBrakeOnset;
        radial = Vector3.Normalize(center);
        var front = Vector3.Normalize(fullForward);
        var tangent = front - radial * Vector3.Dot(front, radial);
        if (tangent.Length() < 0.08) throw new ArgumentException("Center and forward reference are not separated.");
        forward = Vector3.Normalize(tangent);
        lateral = Vector3.Normalize(Vector3.Cross(radial, forward));
        if (Vector3.Dot(fullRight, lateral) < 0) lateral = -lateral;
        if (!Angles(fullForward, out var frontAngle, out _) || !Angles(fullLeft, out var leftPitch, out var leftAngle)
            || !Angles(fullRight, out var rightPitch, out var rightAngle) || !Angles(released, out var restPitch, out var restShift))
            throw new ArgumentException("Auxiliary references are outside the observable tilt frame.");
        ForwardSpanDegrees = frontAngle;
        LeftSpanDegrees = -leftAngle; RightSpanDegrees = rightAngle; ReleasedForwardDegrees = restPitch;
        LeftForwardDegrees = leftPitch; RightForwardDegrees = rightPitch;
        if (ForwardSpanDegrees is < 5 or > 70 || LeftSpanDegrees is < 5 or > 70 || RightSpanDegrees is < 5 or > 70
            || restPitch < -70 || restPitch > ForwardSpanDegrees * brakeDeadzone
            || Math.Abs(restShift) > Math.Min(LeftSpanDegrees, RightSpanDegrees) * 0.25)
            throw new ArgumentException("Invalid forward/lateral travel or released reference.");
        // Lateral endpoint pitch is exposed for independent cross-talk checks, not silently compensated.
    }

    public bool TryPosition(Vector3 gravity, out AuxTiltPosition position)
    {
        position = default;
        if (!Angles(gravity, out var pitch, out var roll)) return false;
        var unit = Math.Clamp(pitch / ForwardSpanDegrees, 0, 1);
        var brake = unit <= BrakeDeadzone ? 0 : unit >= 1 - FullBrakeDeadzone ? 1
            : (unit - BrakeDeadzone) / (1 - BrakeDeadzone - FullBrakeDeadzone);
        var shift = Math.Clamp(roll / (roll < 0 ? LeftSpanDegrees : RightSpanDegrees), -1, 1);
        position = new(pitch, roll, brake, shift);
        return true;
    }

    public bool IsReleased(Vector3 gravity)
    {
        if (!TryPosition(gravity, out var position) || position.Brake != 0 || Math.Abs(position.Shift) >= 0.25)
            return false;
        var cosine = Math.Clamp(Vector3.Dot(Vector3.Normalize(gravity), Vector3.Normalize(ReleasedGravity)), -1f, 1f);
        return Math.Acos(cosine) * 180 / Math.PI <= 5;
    }

    public bool InTravel(AuxTiltPosition position) =>
        position.ForwardDegrees >= Math.Min(-10, ReleasedForwardDegrees - 10)
        && position.ForwardDegrees <= ForwardSpanDegrees + ForwardOvertravelDegrees
        && position.LateralDegrees >= -LeftSpanDegrees - LateralOvertravelDegrees
        && position.LateralDegrees <= RightSpanDegrees + LateralOvertravelDegrees;

    /// <summary>
    /// Builds a sag-tolerant driving tilt frame directly around the Plane joystick's current resting gravity
    /// (including forward-sagged aged cardboard, rear-resting rubber band, or desk tilt).
    /// Extracts pure lateral roll (+/-Z) orthogonal to the resting shaft so forward sag never flips or twists Left/Right shifting.
    /// </summary>
    public AuxTiltCalibration AdaptToRest(Vector3 currentRestGravity, bool invertLateral = false)
    {
        if (!GravityValid(currentRestGravity) || currentRestGravity.X < 0.25f)
            throw new InvalidOperationException("请将右手柄装入钥匙并竖直插入飞机摇杆插槽（当前姿态不是飞机槽静止位）。");

        var r = Vector3.Normalize(currentRestGravity);
        var forwardSeed = -Vector3.UnitY;
        var fTan = forwardSeed - r * Vector3.Dot(forwardSeed, r);
        if (fTan.Length() < 0.15f)
            fTan = Vector3.UnitX - r * Vector3.Dot(Vector3.UnitX, r);
        var fDir = Vector3.Normalize(fTan);

        var lDir = Vector3.Normalize(Vector3.Cross(r, fDir));
        if (lDir.Z < 0f) lDir = -lDir;
        if (invertLateral) lDir = -lDir;

        static Vector3 TiltFrom(Vector3 unitCenter, Vector3 unitOrtho, double degrees)
        {
            var rad = degrees * Math.PI / 180.0;
            return Vector3.Normalize(unitCenter * (float)Math.Cos(rad) + unitOrtho * (float)Math.Sin(rad));
        }

        const double drivingLeftSpanDeg = 14.0;
        const double drivingRightSpanDeg = 18.0;
        const double drivingForwardSpanDeg = 25.0;

        return new AuxTiltCalibration(
            center: currentRestGravity,
            fullForward: TiltFrom(r, fDir, drivingForwardSpanDeg),
            fullLeft: TiltFrom(r, -lDir, drivingLeftSpanDeg),
            fullRight: TiltFrom(r, lDir, drivingRightSpanDeg),
            released: currentRestGravity,
            BrakeDeadzone,
            FullBrakeDeadzone,
            Math.Max(ForwardOvertravelDegrees, 15.0),
            Math.Max(LateralOvertravelDegrees, 20.0),
            FilterBrakeOnset);
    }

    private static Quaternion ShortestArcQuaternion(Vector3 fromUnit, Vector3 toUnit)
    {
        var dot = Math.Clamp(Vector3.Dot(fromUnit, toUnit), -1f, 1f);
        if (dot > 0.99999f) return Quaternion.Identity;
        if (dot < -0.9999f)
        {
            var ortho = Math.Abs(fromUnit.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY;
            var axis = Vector3.Normalize(Vector3.Cross(fromUnit, ortho));
            return Quaternion.CreateFromAxisAngle(axis, MathF.PI);
        }
        var cross = Vector3.Cross(fromUnit, toUnit);
        return Quaternion.Normalize(new Quaternion(cross.X, cross.Y, cross.Z, 1f + dot));
    }

    private bool Angles(Vector3 gravity, out double pitch, out double roll)
    {
        pitch = roll = 0;
        if (!GravityValid(gravity)) return false;
        var along = Vector3.Dot(gravity, radial);
        if (along < gravity.Length() * 0.25) return false;
        pitch = Math.Atan2(Vector3.Dot(gravity, forward), along) * 180 / Math.PI;
        roll = Math.Atan2(Vector3.Dot(gravity, lateral), along) * 180 / Math.PI;
        return true;
    }
    public static bool GravityValid(Vector3 gravity) => Finite(gravity) && gravity.Length() is >= 0.8f and <= 1.2f;
    internal static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

public readonly record struct AuxTracking(bool Valid, AuxTiltPosition Position, long SourceUs, string Reason);

/// <summary>Full three-axis gravity prediction; tilt only, no unobservable heading input.</summary>
public sealed class AuxTiltTracker
{
    private readonly long maximumGapUs;
    private readonly long gravityBridgeUs;
    private readonly bool clampOvertravel;
    private readonly bool autoRecover;
    private readonly BrakeOnsetGate brakeOnset = new();
    private bool hasResumedOnce;
    private Vector3 estimated;
    private Vector3 gyroBias;
    private Vector3 previousGyro;
    private byte lastTimer;
    private long lastReceivedUs;
    private long lastAdvancedUs;
    private long lastTrustedGravityUs;
    private long lastFaultUs;
    public AuxTiltCalibration Calibration { get; private set; }
    public AuxTracking Current { get; private set; } = new(false, default, 0, "release and resume required");

    public AuxTiltTracker(AuxTiltCalibration calibration, long maximumGapUs = 150_000,
        long gravityBridgeUs = 150_000, bool clampOvertravel = false, bool autoRecover = false)
    {
        Calibration = calibration;
        this.maximumGapUs = maximumGapUs;
        this.gravityBridgeUs = gravityBridgeUs;
        this.clampOvertravel = clampOvertravel;
        this.autoRecover = autoRecover;
    }

    public static AuxTiltTracker CreateForDriving(AuxTiltCalibration calibration) =>
        new(calibration, maximumGapUs: 600_000, gravityBridgeUs: 900_000, clampOvertravel: true, autoRecover: true);

    public AuxTracking ResumeForDriving(StationaryReference reference, bool invertLateral = false)
    {
        if (reference.SourceUs <= 0 || !AuxTiltCalibration.Finite(reference.Gyro) || reference.Gyro.Length() > 20)
            return Fault("hold the natural released position before resuming", reference.SourceUs);
        Calibration = Calibration.AdaptToRest(reference.Gravity, invertLateral);
        brakeOnset.Reset();
        hasResumedOnce = true;
        estimated = Vector3.Normalize(reference.Gravity);
        gyroBias = reference.Gyro;
        previousGyro = reference.Gyro;
        lastTimer = reference.DeviceTimer;
        lastReceivedUs = lastAdvancedUs = lastTrustedGravityUs = reference.SourceUs;
        return Apply(reference.SourceUs, "resumed at adapted released position");
    }

    public AuxTracking ResumeAtReleased(StationaryReference reference)
    {
        if (reference.SourceUs <= 0 || !AuxTiltCalibration.Finite(reference.Gyro) || reference.Gyro.Length() > 8
            || !Calibration.IsReleased(reference.Gravity))
            return Fault("hold the natural released position before resuming", reference.SourceUs);
        brakeOnset.Reset();
        hasResumedOnce = true;
        estimated = Vector3.Normalize(reference.Gravity);
        gyroBias = reference.Gyro; previousGyro = reference.Gyro;
        lastTimer = reference.DeviceTimer; lastReceivedUs = lastAdvancedUs = lastTrustedGravityUs = reference.SourceUs;
        return Apply(reference.SourceUs, "resumed at released position");
    }

    public AuxTracking Update(Vector3 gravity, Vector3 gyro, long sourceUs, byte timer)
    {
        if (!Current.Valid)
        {
            if (autoRecover && hasResumedOnce && sourceUs > 0
                && AuxTiltCalibration.Finite(gyro) && (gyro - gyroBias).Length() <= 1440
                && Calibration.TryPosition(gravity, out var recPos))
            {
                var outageUs = lastFaultUs > 0 && sourceUs > lastFaultUs ? sourceUs - lastFaultUs : long.MaxValue;
                if (recPos.Brake <= 0.05 || outageUs <= 2_000_000)
                {
                    estimated = Vector3.Normalize(gravity);
                    previousGyro = gyro;
                    lastTimer = timer;
                    lastReceivedUs = lastAdvancedUs = lastTrustedGravityUs = sourceUs;
                    return Apply(sourceUs, "tracking: auto-recovered");
                }
            }
            return Current; // New packets cannot disarm a latched fault in strict diagnostic mode.
        }
        var hostGap = sourceUs - lastReceivedUs;
        if (sourceUs <= 0 || hostGap <= 0 || hostGap > maximumGapUs)
            return Fault("sample gap; release and resume required", sourceUs);
        if (!AuxTiltCalibration.Finite(gyro) || (gyro - gyroBias).Length() > (autoRecover ? 1440 : 1080))
            return Fault("invalid auxiliary angular rate", sourceUs);
        var sensorStepUs = ((timer - lastTimer + 256) & 255) * 5000L;
        if (sensorStepUs > maximumGapUs) return Fault("sensor timer gap; release and resume required", sourceUs);
        lastReceivedUs = sourceUs;
        if (sensorStepUs == 0)
        {
            if (sourceUs - lastAdvancedUs > maximumGapUs)
                return Fault("sensor timer stopped; release and resume required", sourceUs);
            return Current; // No prediction, correction, or source-time renewal from a repeated sensor report.
        }
        var seconds = sensorStepUs / 1_000_000.0;
        var angularRate = (previousGyro + gyro) * 0.5f - gyroBias;
        var rotationDegrees = angularRate.Length() * seconds;
        if (rotationDegrees > 120) return Fault("ambiguous auxiliary rotation", sourceUs);
        var predicted = estimated;
        if (angularRate.Length() > 0.000001f)
        {
            // Body-frame gravity rotates opposite to the controller's physical angular velocity.
            var rotation = Quaternion.CreateFromAxisAngle(Vector3.Normalize(angularRate),
                (float)(-rotationDegrees * Math.PI / 180));
            predicted = Vector3.Normalize(Vector3.Transform(estimated, rotation));
        }
        var trusted = AuxTiltCalibration.GravityValid(gravity);
        if (trusted)
        {
            var measurement = Vector3.Normalize(gravity);
            var innovation = Math.Acos(Math.Clamp(Vector3.Dot(measurement, predicted), -1f, 1f)) * 180 / Math.PI;
            trusted = innovation <= (autoRecover ? 38 : 25);
            if (trusted)
            {
                predicted = Vector3.Normalize(Vector3.Lerp(predicted, measurement, (float)(1 - Math.Exp(-seconds / 0.12))));
                lastTrustedGravityUs = sourceUs;
            }
        }
        if (sourceUs - lastTrustedGravityUs > gravityBridgeUs)
            return Fault("auxiliary gravity unavailable; release and resume required", sourceUs);
        estimated = predicted; previousGyro = gyro; lastTimer = timer; lastAdvancedUs = sourceUs;
        return Apply(sourceUs, trusted ? "tracking: gravity + gyro" : "tracking: short gyro bridge");
    }

    public AuxTracking CheckFresh(long nowUs)
    {
        if (Current.Valid && (nowUs < lastReceivedUs || nowUs - lastAdvancedUs > maximumGapUs))
            return Fault("auxiliary input expired; release and resume required", nowUs);
        return Current;
    }

    private AuxTracking Apply(long sourceUs, string reason)
    {
        if (!Calibration.TryPosition(estimated, out var position) || (!clampOvertravel && !Calibration.InTravel(position)))
            return Fault("auxiliary pose outside calibrated travel", sourceUs);
        if (Calibration.FilterBrakeOnset) position = position with { Brake = brakeOnset.Update(position.Brake, sourceUs, position.Shift) };
        return Current = new(true, position, sourceUs, reason);
    }

    private AuxTracking Fault(string reason, long sourceUs)
    {
        lastFaultUs = sourceUs;
        brakeOnset.Reset();
        return Current = new(false, new(Current.Position.ForwardDegrees, Current.Position.LateralDegrees, 0, 0), sourceUs, reason);
    }
}
