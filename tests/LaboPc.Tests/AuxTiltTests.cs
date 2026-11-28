using System.Numerics;
using LaboPc.Core;
using Xunit;

namespace LaboPc.Tests;

public sealed class AuxTiltTests
{
    private static readonly Vector3 Bias = new(2.5f, -0.3f, 3.8f);

    [Fact]
    public void DesignCenterAndNaturalRearRestBothReleaseBrakeWithoutMovingTheGeometryOrigin()
    {
        var calibration = Calibration();
        Assert.True(calibration.TryPosition(Gravity(0, 0), out var center));
        Assert.Equal(0, center.Brake); Assert.Equal(0, center.Shift);
        Assert.True(calibration.TryPosition(Gravity(-20, 0), out var rear));
        Assert.Equal(0, rear.Brake); Assert.InRange(rear.ForwardDegrees, -20.001, -19.999);
        Assert.True(calibration.TryPosition(Gravity(30, 0), out var front));
        Assert.Equal(1, front.Brake);
        Assert.True(calibration.TryPosition(Gravity(0, -35), out var left));
        Assert.Equal(0, left.Brake); Assert.InRange(left.Shift, -1, -0.9999);
        Assert.True(calibration.TryPosition(Gravity(0, 40), out var right));
        Assert.Equal(0, right.Brake); Assert.InRange(right.Shift, 0.9999, 1);
        Assert.True(calibration.TryPosition(Gravity(20, 30), out var combined));
        Assert.InRange(combined.ForwardDegrees, 19.999, 20.001);
        Assert.InRange(combined.LateralDegrees, 29.999, 30.001);
        Assert.InRange(combined.Brake, 0.66, 0.67); Assert.InRange(combined.Shift, 0.7499, 0.7501);
    }

    [Fact]
    public void DegenerateWrongSideAndHeldBrakeReferencesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => new AuxTiltCalibration(Gravity(0, 0), Gravity(0, 0),
            Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0)));
        Assert.Throws<ArgumentException>(() => new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
            Gravity(0, 35), Gravity(0, 40), Gravity(-20, 0)));
        Assert.Throws<ArgumentException>(() => new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
            Gravity(0, -35), Gravity(0, 40), Gravity(20, 0)));
        Assert.False(Calibration().TryPosition(new Vector3(float.NaN, 0, 0), out _));
        Assert.False(Calibration().TryPosition(-Vector3.UnitX, out _));
    }

    [Fact]
    public void FrozenReportsKeepOldSourceTimeAndADataGapRequiresExplicitReleasedResume()
    {
        var tracker = new AuxTiltTracker(Calibration());
        Assert.True(tracker.ResumeAtReleased(new(Gravity(-20, 0), Bias, 1_000_000, 250)).Valid);
        for (var i = 1; i <= 10; i++)
        {
            var result = tracker.Update(Gravity(-20, 0), Bias, 1_000_000 + i * 15_000, 250);
            Assert.True(result.Valid); Assert.Equal(1_000_000, result.SourceUs);
        }
        Assert.False(tracker.Update(Gravity(-20, 0), Bias, 1_165_000, 250).Valid);
        Assert.False(tracker.Update(Gravity(-20, 0), Bias, 1_180_000, 253).Valid);
        Assert.False(tracker.ResumeAtReleased(new(Gravity(0, 0), Bias, 1_200_000, 0)).Valid);
        Assert.True(tracker.ResumeAtReleased(new(Gravity(-20, 0), Bias, 1_200_000, 0)).Valid);
        Assert.False(tracker.Update(Gravity(-20, 0), Bias, 1_350_001, 30).Valid);
        Assert.Equal(0, tracker.Current.Position.Brake);
        Assert.Equal(0, tracker.Current.Position.Shift);
    }

    [Fact]
    public void FullGyroVectorBridgesAShortAccelerationImpulseAndLongLossLatches()
    {
        var tracker = new AuxTiltTracker(Calibration());
        Assert.True(tracker.ResumeAtReleased(new(Gravity(-20, 0), Bias, 1_000_000, 0)).Valid);
        for (var i = 1; i <= 6; i++)
            Assert.True(tracker.Update(Gravity(-20, 0) * 1.6f, Bias + new Vector3(0, 20, 40),
                1_000_000 + i * 15_000, (byte)(i * 3)).Valid);
        Assert.Contains("gyro bridge", tracker.Current.Reason);
        Assert.InRange(tracker.Current.Position.ForwardDegrees, -18, -15);
        Assert.InRange(tracker.Current.Position.LateralDegrees, 1, 3);
        for (var i = 7; i <= 11; i++)
            tracker.Update(Gravity(-20, 0) * 1.6f, Bias + new Vector3(0, 20, 40),
                1_000_000 + i * 15_000, (byte)(i * 3));
        Assert.False(tracker.Current.Valid);
        Assert.Contains("gravity unavailable", tracker.Current.Reason);
        Assert.Equal(0, tracker.Current.Position.Brake);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SimultaneousForwardAndLateralMotionUsesThreeAxisPredictionAndTrueSourceTime(bool filterOnset)
    {
        var tracker = new AuxTiltTracker(new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
            Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0), filterBrakeOnset: filterOnset));
        var previous = Gravity(-20, 0);
        Assert.True(tracker.ResumeAtReleased(new(previous, Bias, 1_000_000, 0)).Valid);
        for (var i = 1; i <= 200; i++)
        {
            var next = i <= 100 ? Gravity(-20 + i * 0.4, 0) : Gravity(20, (i - 100) * 0.3);
            var axis = Vector3.Cross(previous, next);
            var angle = Math.Acos(Math.Clamp(Vector3.Dot(previous, next), -1f, 1f)) * 180 / Math.PI;
            var gyro = axis.Length() > 0.000001f ? -Vector3.Normalize(axis) * (float)(angle / 0.015) + Bias : Bias;
            var result = tracker.Update(next, gyro, 1_000_000 + i * 15_000, (byte)((i * 3) & 255));
            Assert.True(result.Valid, result.Reason);
            Assert.Equal(1_000_000 + i * 15_000, result.SourceUs);
            previous = next;
        }
        Assert.InRange(tracker.Current.Position.Brake, 0.6, 0.7);
        Assert.InRange(tracker.Current.Position.ForwardDegrees, 19, 21);
        Assert.InRange(tracker.Current.Position.LateralDegrees, 29, 31);
        Assert.False(tracker.CheckFresh(4_150_001).Valid);
    }


    [Fact]
    public void ForwardTravelMarginDoesNotChangeBrakeMappingOrOtherFaultLimits()
    {
        var original = Calibration();
        var flexible = new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
            Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0), forwardOvertravelDegrees: 15);
        foreach (var angle in new[] { -20, 0, 10, 20, 30, 44 })
        {
            Assert.True(original.TryPosition(Gravity(angle, 0), out var before));
            Assert.True(flexible.TryPosition(Gravity(angle, 0), out var after));
            Assert.Equal(before, after);
        }
        Assert.True(flexible.TryPosition(Gravity(44, 0), out var within));
        Assert.False(original.InTravel(within)); Assert.True(flexible.InTravel(within));
        Assert.True(flexible.TryPosition(Gravity(46, 0), out var beyond));
        Assert.False(flexible.InTravel(beyond));
        Assert.True(flexible.TryPosition(Gravity(-31, 0), out var rear));
        Assert.False(flexible.InTravel(rear));
        Assert.True(flexible.TryPosition(Gravity(0, 51), out var lateral));
        Assert.False(flexible.InTravel(lateral));

        var tracker = new AuxTiltTracker(flexible);
        var previous = Gravity(-20, 0);
        Assert.True(tracker.ResumeAtReleased(new(previous, Bias, 1_000_000, 0)).Valid);
        for (var i = 1; i <= 650; i++)
        {
            var angle = -20 + i * 0.1;
            var next = Gravity(angle, 0);
            var axis = Vector3.Cross(previous, next);
            var rotation = Math.Acos(Math.Clamp(Vector3.Dot(previous, next), -1f, 1f)) * 180 / Math.PI;
            var gyro = -Vector3.Normalize(axis) * (float)(rotation / 0.015) + Bias;
            var result = tracker.Update(next, gyro, 1_000_000 + i * 15_000, (byte)((i * 3) & 255));
            if (angle <= 44) Assert.True(result.Valid, result.Reason);
            previous = next;
        }
        // Stepping beyond the configured bound still latches zero output.
        tracker.Update(Gravity(50, 0), Bias + new Vector3(0, 0, 300),
            10_765_000, (byte)((651 * 3) & 255));
        Assert.False(tracker.Current.Valid);
        Assert.Equal(0, tracker.Current.Position.Brake);
        Assert.False(tracker.Update(Gravity(-20, 0), Bias, 10_780_000, (byte)((654 * 3) & 255)).Valid);
        Assert.True(tracker.ResumeAtReleased(new(Gravity(-20, 0), Bias, 10_800_000, 0)).Valid);
        Assert.False(tracker.CheckFresh(10_950_001).Valid);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(21)]
    [InlineData(double.NaN)]
    public void InvalidForwardTravelMarginsAreRejected(double margin) =>
        Assert.Throws<ArgumentException>(() => new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
            Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0), forwardOvertravelDegrees: margin));


    [Fact]
    public void LateralTravelMarginPreservesMappingAndStillRejectsExcessAndInvalidSettings()
    {
        var old = Calibration();
        var next = new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0), Gravity(0, -35),
            Gravity(0, 40), Gravity(-20, 0), lateralOvertravelDegrees: 15);
        Assert.True(next.TryPosition(Gravity(0, 53), out var position));
        Assert.Equal(0, position.Brake); Assert.Equal(1, position.Shift);
        Assert.False(old.InTravel(position)); Assert.True(next.InTravel(position));
        Assert.True(next.TryPosition(Gravity(0, 56), out position));
        Assert.False(next.InTravel(position));
        Assert.True(next.TryPosition(Gravity(41, 0), out position));
        Assert.False(next.InTravel(position));
        foreach (var invalid in new[] { -1.0, 21.0, double.NaN })
            Assert.Throws<ArgumentException>(() => new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
                Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0), lateralOvertravelDegrees: invalid));
    }

    private static AuxTiltCalibration Calibration() => new(Gravity(0, 0), Gravity(30, 0),
        Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0));
    private static Vector3 Gravity(double forwardDegrees, double rightDegrees) =>
        Vector3.Normalize(new(1, (float)-Math.Tan(forwardDegrees * Math.PI / 180),
            (float)Math.Tan(rightDegrees * Math.PI / 180)));

    [Fact]
    public void WideBrakeZeroZonePreservesContinuousRangeFullScaleAndTravelProtection()
    {
        var calibration = new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
            Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0), brakeDeadzone: 0.4,
            fullBrakeDeadzone: 0.05);
        Assert.True(calibration.TryPosition(Gravity(11.5, 0), out var zero));
        Assert.Equal(0, zero.Brake);
        Assert.True(calibration.TryPosition(Gravity(20.25, 0), out var middle));
        Assert.InRange(middle.Brake, 0.4999, 0.5001);
        Assert.True(calibration.TryPosition(Gravity(29, 0), out var full));
        Assert.Equal(1, full.Brake);
        Assert.True(calibration.TryPosition(Gravity(41, 0), out var beyond));
        Assert.False(calibration.InTravel(beyond));
        foreach (var invalid in new[] { -0.01, 0.50001, double.NaN })
            Assert.Throws<ArgumentException>(() => new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
                Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0), brakeDeadzone: invalid));
    }

}
