using System.Numerics;
using LaboPc.Core;
using Xunit;

namespace LaboPc.Tests;

public sealed class WheelTests
{
    [Fact]
    public void FusionBridgesShortAccelerationImpulseWithoutInventingAngle()
    {
        var tracker = new WheelAngleTracker();
        tracker.CenterAt(Gravity(0), 1_000_000, gyroX: 2.5, deviceTimer: 250);
        var normal = tracker.Update(Gravity(0), 1_020_000, 2.5, 254);
        Assert.True(normal.Valid);
        var impulse = tracker.Update(new(0.4f, 0.1f, 0.7f), 1_040_000, 2.5, 2);
        Assert.True(impulse.Valid); Assert.Equal(0, impulse.RelativeDegrees, 3);
        var invalidMagnitude = tracker.Update(new(1, 1, 1), 1_060_000, 2.5, 6);
        Assert.True(invalidMagnitude.Valid);
        var recovered = tracker.Update(Gravity(0), 1_080_000, 2.5, 10);
        Assert.True(recovered.Valid); Assert.Equal(0, recovered.RelativeDegrees, 3);
    }

    [Fact]
    public void FusionTracksFullCircleUsingSensorTimeAndConstantGyroBias()
    {
        var tracker = new WheelAngleTracker();
        tracker.CenterAt(Gravity(0), 1_000_000, 2.5, 250);
        WheelTracking current = default;
        for (var step = 1; step <= 200; step++)
            current = tracker.Update(Gravity(step * 1.8), 1_000_000 + step * 20_000,
                -87.5, (byte)((250 + step * 4) & 255));
        Assert.True(current.Valid); Assert.InRange(current.RelativeDegrees, 359.99, 360.01);
    }

    [Fact]
    public void FusionCannotBridgeSustainedMissingGravity()
    {
        var tracker = new WheelAngleTracker();
        tracker.CenterAt(Gravity(0), 1_000_000, 0, 0);
        WheelTracking current = default;
        for (var step = 1; step <= 26; step++)
            current = tracker.Update(Vector3.Zero, 1_000_000 + step * 20_000, 0, (byte)(step * 4));
        Assert.False(current.Valid);
        Assert.Contains("gravity unavailable", current.Reason);
    }

    [Fact]
    public void RepeatedSensorTimerDoesNotRefreshSource()
    {
        var tracker = new WheelAngleTracker();
        tracker.CenterAt(Gravity(0), 1_000_000, 0, 10);
        Assert.Equal(1_000_000, tracker.Update(Gravity(0), 1_100_000, 0, 10).SourceUs);
        Assert.False(tracker.Update(Gravity(0), 1_200_000, 0, 10).Valid);
    }
    private static Vector3 Gravity(double degrees) =>
        new(0.4f, (float)(0.9165 * Math.Cos(degrees * Math.PI / 180)), (float)(0.9165 * Math.Sin(degrees * Math.PI / 180)));

    [Fact]
    public void TracksMultipleTurnsAcrossPhaseWrapWithoutMechanicalEndpoints()
    {
        var tracker = new WheelAngleTracker(); const long start = 1_000_000;
        Assert.True(tracker.CenterAt(Gravity(170), start).Valid);
        WheelTracking current = default;
        for (var step = 1; step <= 80; step++)
            current = tracker.Update(Gravity(170 + step * 10), start + step * 20_000);
        Assert.True(current.Valid); Assert.Equal(800, current.RelativeDegrees, 3); Assert.Equal(1, current.Steering);
        for (var step = 81; step <= 160; step++)
            current = tracker.Update(Gravity(170 + (160 - step) * 10), start + step * 20_000);
        Assert.True(current.Valid); Assert.Equal(0, current.RelativeDegrees, 3); Assert.Equal(0, current.Steering);
    }

    [Fact]
    public void CounterclockwiseMotionIsNegativeAndStaleInputRequiresExplicitCenter()
    {
        var tracker = new WheelAngleTracker(); tracker.CenterAt(Gravity(0), 1_000_000);
        var current = tracker.Update(Gravity(-90), 1_100_000);
        Assert.True(current.Valid); Assert.Equal(-90, current.RelativeDegrees, 3); Assert.True(current.Steering < 0);
        Assert.False(tracker.CheckFresh(1_250_001).Valid);
        Assert.False(tracker.Update(Gravity(-80), 1_260_000).Valid);
        Assert.True(tracker.CenterAt(Gravity(-80), 1_270_000).Valid);
    }

    [Fact]
    public void ExcessiveJumpAndInvalidGravityCannotInventTurnCount()
    {
        var tracker = new WheelAngleTracker(); tracker.CenterAt(Gravity(0), 1_000_000);
        Assert.False(tracker.Update(Gravity(170), 1_010_000).Valid);
        tracker.CenterAt(Gravity(0), 2_000_000);
        Assert.False(tracker.Update(new(1, 0, 0), 2_010_000).Valid);
        tracker.CenterAt(Gravity(0), 3_000_000);
        Assert.False(tracker.Update(Gravity(1), 3_000_000).Valid);
    }
}
