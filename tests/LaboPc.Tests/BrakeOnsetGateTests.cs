using LaboPc.Core;
using Xunit;

namespace LaboPc.Tests;

public sealed class BrakeOnsetGateTests
{
    [Fact]
    public void SmallOrBriefOnsetDoesNotEngageButConfirmedBrakeCanBeModulatedLightly()
    {
        var gate = new BrakeOnsetGate();
        for (var i = 0; i < 30; i++) Assert.Equal(0, gate.Update(0.0933, 1_000_000 + i * 15_000));
        Assert.Equal(0, gate.Update(0.5, 1_450_000));
        Assert.Equal(0, gate.Update(0.5, 1_465_000));
        Assert.Equal(0, gate.Update(0.1, 1_480_000));
        for (var i = 0; i < 4; i++) Assert.Equal(0, gate.Update(0.5, 1_495_000 + i * 15_000));
        Assert.Equal(0.5, gate.Update(0.5, 1_555_000));
        Assert.Equal(0.06, gate.Update(0.06, 1_570_000));
        Assert.Equal(1, gate.Update(1, 1_585_000));
        Assert.Equal(0, gate.Update(0.01, 1_600_000));
        Assert.Equal(0, gate.Update(0.06, 1_615_000));
    }

    [Fact]
    public void ResetOrNonAdvancingSourceDisarmsInsteadOfContinuingOldIntent()
    {
        var gate = new BrakeOnsetGate();
        Assert.Equal(0, gate.Update(1, 1_000_000));
        Assert.Equal(1, gate.Update(1, 1_060_000));
        Assert.Equal(0, gate.Update(1, 1_060_000));
        Assert.Equal(0, gate.Update(1, 1_075_000));
        gate.Reset();
        Assert.Equal(0, gate.Update(1, 1_090_000));
        Assert.Equal(0, gate.Update(double.NaN, 1_150_000));
        Assert.Equal(0, gate.Update(1, 1_165_000));
    }

    [Fact]
    public void SideReturnImpulseCannotEngageAndLeavingCenterRestartsConfirmation()
    {
        var gate = new BrakeOnsetGate();
        for (var i = 0; i < 16; i++)
            Assert.Equal(0, gate.Update(0.14, 1_000_000 + i * 15_000, 0.7 - i * 0.025));
        Assert.Equal(0, gate.Update(0.10, 1_240_000, 0.2));
        Assert.Equal(0, gate.Update(0, 1_255_000, 0));

        Assert.Equal(0, gate.Update(0.5, 1_270_000, 0.2));
        Assert.Equal(0, gate.Update(0.5, 1_315_000, 0.3));
        Assert.Equal(0, gate.Update(0.5, 1_330_000, 0.1));
        Assert.Equal(0, gate.Update(0.5, 1_375_000, 0.1));
        Assert.Equal(0.5, gate.Update(0.5, 1_390_000, 0.1));
        Assert.Equal(0.06, gate.Update(0.06, 1_405_000, -1));
        Assert.Equal(0.8, gate.Update(0.8, 1_420_000, 1));
        Assert.Equal(0, gate.Update(0.01, 1_435_000, 1));
        Assert.Equal(0, gate.Update(0.8, 1_510_000, 1));
    }

    [Fact]
    public void InvalidLateralInputDisarmsAnEngagedBrake()
    {
        var gate = new BrakeOnsetGate();
        Assert.Equal(0, gate.Update(1, 1_000_000));
        Assert.Equal(1, gate.Update(1, 1_060_000));
        Assert.Equal(0, gate.Update(1, 1_075_000, double.NaN));
        Assert.Equal(0, gate.Update(1, 1_090_000));
        Assert.Equal(0, gate.Update(1, 1_150_000, 1.01));
        Assert.Equal(0, gate.Update(1, 1_165_000));
    }

}
