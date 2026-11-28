using System.Numerics;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class IrImuAlignmentTests
{
    [Fact]
    public void UsesCalibratedGyroAndGravityBeforeFrameSourceWithoutRecentering()
    {
        var samples = Still(0, 80).ToList();
        for (var i = 80; i < 180; i++)
        {
            var phase = (i - 79) * .675; // 45 degrees/sec, 15 ms packets
            samples.Add(Sample(i, phase, -45));
        }
        var alignment = new IrImuAlignment(samples);
        var pose = alignment.ForFrame(Time(140), Time(150));
        Assert.True(pose.Valid, pose.Reason);
        Assert.InRange(pose.ImageRotationDegrees!.Value, -42, -40);
        Assert.InRange(pose.AngularTravelDegrees!.Value, 6, 8);
        Assert.False(alignment.ForFrame(Time(2), Time(10)).Valid); // no stable initialization yet
    }

    [Fact]
    public void RejectsStaleEndpointsInternalGapsAndMotionDuringAssembly()
    {
        var alignment = new IrImuAlignment(Still(0, 80));
        Assert.False(alignment.ForFrame(Time(70), Time(100)).Valid);
        var withGap = Still(0, 80).Concat(Still(100, 180));
        Assert.False(new IrImuAlignment(withGap).ForFrame(Time(120), Time(130)).Valid);
        var moving = Still(0, 80).Concat(Enumerable.Range(80, 100).Select(i => Sample(i, (i - 79) * 1.35, -90)));
        Assert.Equal("ImuMotionDuringFrame", new IrImuAlignment(moving).ForFrame(Time(100), Time(120)).Reason);
    }

    [Fact]
    public void DoesNotUseUnverifiedOrNonMonotonicSamples()
    {
        Assert.False(new IrImuAlignment(Still(0, 80).Select(s => s with { Calibration = "default-unverified" }))
            .ForFrame(Time(60), Time(70)).Valid);
        Assert.Throws<InvalidDataException>(() => new IrImuAlignment(Still(0, 80).Append(Sample(70, 0, 0))));
    }

    private static long Time(int index) => 1_000_000 + index * 15_000L;
    private static IrImuSample Sample(int i, double phase, double rate) => new(Time(i), (byte)(i * 3),
        new(0, (float)Math.Cos(phase * Math.PI / 180), (float)Math.Sin(phase * Math.PI / 180)), new((float)rate, 0, 0), "factory");
    private static IEnumerable<IrImuSample> Still(int start, int end) =>
        Enumerable.Range(start, end - start).Select(i => Sample(i, 0, 0));
}
