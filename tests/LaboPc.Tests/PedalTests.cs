using System.Numerics;
using LaboPc.Core;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class PedalTests
{
    [Fact]
    public void CalibratesInEitherDirectionAndAnArbitraryInstallationOrientation()
    {
        foreach (var sign in new[] { -1, 1 })
        {
            var rotation = Quaternion.CreateFromYawPitchRoll(0.7f, -0.4f, 0.2f);
            Vector3 G(double degrees) => Vector3.Transform(Gravity(degrees * sign), rotation);
            var calibration = new PedalCalibration(G(0), G(40));
            Assert.True(calibration.TryAngle(G(20), out var middle));
            Assert.Equal(0.5, calibration.MapAngle(middle), 4);
            Assert.True(calibration.TryAngle(G(0), out var released)); Assert.Equal(0, calibration.MapAngle(released), 4);
            Assert.True(calibration.TryAngle(G(40), out var pressed)); Assert.Equal(1, calibration.MapAngle(pressed), 4);
        }
    }

    [Fact]
    public void LargerReleasedDeadzoneDoesNotDiscardTheSameUpperTravel()
    {
        var calibration = new PedalCalibration(Gravity(0), Gravity(40), 0.08, 0.02);
        Assert.Equal(0, calibration.MapAngle(3));
        Assert.Equal(1, calibration.MapAngle(39.2), 6);
        Assert.Equal(0.5, calibration.MapAngle(40 * 0.53), 4);
    }

    [Fact]
    public void ResumeUsesTheConfiguredReleasedZoneAndStartsAtZeroThrottle()
    {
        var tracker = new PedalAngleTracker(new(Gravity(0), Gravity(40), 0.08, 0.02));
        var neutral = tracker.ResumeAtReleased(Gravity(3), Vector3.Zero, 1_000_000, 0);
        Assert.True(neutral.Valid); Assert.Equal(0, neutral.Throttle);
        Assert.False(tracker.ResumeAtReleased(Gravity(4), Vector3.Zero, 2_000_000, 0).Valid);
        Assert.Equal(0, tracker.Current.Throttle);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(170)]
    public void IndistinguishableOrImplausibleReferencesAreRejected(double span) =>
        Assert.Throws<ArgumentException>(() => new PedalCalibration(Gravity(0), Gravity(span)));

    [Fact]
    public void HeldThrottleExpiresAndNewPacketsDoNotAutomaticallyRearm()
    {
        var tracker = new PedalAngleTracker(new(Gravity(0), Gravity(40)));
        Assert.False(tracker.ResumeAtReleased(Gravity(40), Vector3.Zero, 1_000_000, 0).Valid);
        Assert.True(tracker.ResumeAtReleased(Gravity(0), Vector3.Zero, 2_000_000, 0).Valid);
        PedalTracking state = default;
        for (var step = 1; step <= 200; step++)
            state = tracker.Update(Gravity(Math.Min(40, step * 0.5)), new(0, 0, -25),
                2_000_000 + step * 20_000, (byte)((step * 4) & 255));
        Assert.True(state.Valid); Assert.InRange(state.Throttle, 0.99, 1);
        Assert.False(tracker.CheckFresh(state.SourceUs + 150_001).Valid);
        Assert.Equal(0, tracker.Current.Throttle);
        Assert.False(tracker.Update(Gravity(0), Vector3.Zero, state.SourceUs + 160_000, 1).Valid);
        Assert.True(tracker.ResumeAtReleased(Gravity(0), Vector3.Zero, state.SourceUs + 200_000, 2).Valid);
    }

    [Fact]
    public void SustainedFootImpactCannotHoldThrottleWithoutTrustedGravity()
    {
        var tracker = new PedalAngleTracker(new(Gravity(0), Gravity(40)));
        tracker.ResumeAtReleased(Gravity(0), Vector3.Zero, 1_000_000, 0);
        PedalTracking state = default;
        for (var i = 1; i <= 8; i++)
            state = tracker.Update(new(2, 2, 2), Vector3.Zero, 1_000_000 + i * 20_000, (byte)(i * 4));
        Assert.False(state.Valid); Assert.Equal(0, state.Throttle);
    }

    [Fact]
    public void StationaryReferenceRequiresSensorProgressAndRejectsMotionOrStaleData()
    {
        var window = new StationaryImuWindow();
        for (var i = 0; i <= 35; i++) window.Add(Gravity(10), new(0.4f, -0.5f, 0), 1_000_000 + i * 20_000, (byte)(i * 4));
        Assert.True(window.TryAverage(1_700_000, out var reference, out _));
        Assert.Equal(1_700_000, reference.SourceUs);
        Assert.False(window.TryAverage(1_850_001, out _, out _));
        for (var i = 36; i <= 40; i++) window.Add(Gravity(10), new(30, 0, 0), 1_000_000 + i * 20_000, (byte)(i * 4));
        Assert.False(window.TryAverage(1_800_000, out _, out _));

        var frozen = new StationaryImuWindow();
        for (var i = 0; i < 40; i++) frozen.Add(Gravity(0), Vector3.Zero, 1_000_000 + i * 20_000, 10);
        Assert.False(frozen.TryAverage(1_780_000, out _, out _));
    }

    [Fact]
    public void ProfileRoundTripPreservesBothReferencesAndRejectsMissingOrMalformedData()
    {
        var folder = Path.Combine(Path.GetTempPath(), "labo-pedal-test-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(folder, "pedal.json");
        try
        {
            Assert.Null(PedalProfileStore.Load(path));
            var original = new PedalCalibration(Gravity(3), Gravity(43), 0.08, 0.02);
            PedalProfileStore.Save(path, original);
            var restored = PedalProfileStore.Load(path)!;
            Assert.Equal(original.SpanDegrees, restored.SpanDegrees, 6);
            Assert.Equal(original.ReleasedGravity, restored.ReleasedGravity);
            Assert.Equal(0.08, restored.Deadzone); Assert.Equal(0.02, restored.PressedDeadzone);
            File.WriteAllText(path, "{\"Version\":2,\"ReleasedG\":[0,1,0],\"PressedG\":[1,0,0]}");
            Assert.Throws<InvalidDataException>(() => PedalProfileStore.Load(path));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
    }

    private static Vector3 Gravity(double degrees) => new((float)Math.Cos(degrees * Math.PI / 180),
        (float)Math.Sin(degrees * Math.PI / 180), 0);
}
