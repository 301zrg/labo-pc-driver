using LaboPc.Core;
using Xunit;

namespace LaboPc.Tests;

public sealed class CoreTests
{
    [Fact]
    public void AxisPreservesAsymmetricCenterAndReversedPedal()
    {
        var axis = new AxisCalibration(-40, 10, 110, Deadzone: 0);
        Assert.Equal(-1, axis.Map(-100));
        Assert.Equal(0, axis.Map(10));
        Assert.Equal(0.5, axis.Map(60), 6);
        Assert.Equal(1, axis.Map(200));
        Assert.Equal(0.5, AxisCalibration.MapPedal(50, 100, 0), 6);
        Assert.Throws<ArgumentException>(() => new AxisCalibration(-1, 0, 1, double.NaN).Map(0));
        Assert.Throws<ArgumentException>(() => AxisCalibration.MapPedal(1, 1, 1));
    }

    [Fact]
    public void ShiftRequiresNeutralDwellAndNeverRepeatsWhileHeld()
    {
        var shift = new ShiftGesture();
        Assert.Null(shift.Update(1, 1, true));
        Assert.Null(shift.Update(0, 10, true));
        Assert.Null(shift.Update(0, 100_010, true));
        Assert.Null(shift.Update(1, 110_000, true));
        Assert.Equal(ShiftDirection.Up, shift.Update(1, 150_000, true));
        Assert.Null(shift.Update(1, 1_000_000, true));
        Assert.Null(shift.Update(-1, 1_010_000, true));
        Assert.Null(shift.Update(0, 1_020_000, true));
        Assert.Null(shift.Update(0, 1_120_000, true));
        Assert.Null(shift.Update(-1, 1_130_000, true));
        Assert.Equal(ShiftDirection.Down, shift.Update(-1, 1_170_000, true));
        shift.Update(0, 1_180_000, false);
        Assert.Null(shift.Update(1, 1_500_000, true));
    }

    private static ControlSnapshot Snapshot(Guid id, long sequence, long now, bool armed = true,
        double steering = 0, double throttle = 0, double brake = 0, long? source = null,
        ButtonEvent[]? events = null, uint buttons = 0) =>
        new(id, sequence, now, armed, steering, throttle, brake, source ?? now, source ?? now, source ?? now, buttons, events);

    private static (OutputSafetyGate Gate, Guid Id) ArmedGate(long now)
    {
        var gate = new OutputSafetyGate(); var id = Guid.NewGuid();
        gate.Accept(Snapshot(id, 1, now, armed: false), now);
        gate.Accept(Snapshot(id, 2, now), now);
        Assert.Equal(OutputState.Neutral, gate.Tick(now));
        Assert.Equal("armed", gate.Status);
        return (gate, id);
    }

    [Fact]
    public void StartupAndRecoveryRequireDisarmAndNeutralArm()
    {
        var gate = new OutputSafetyGate(); var id = Guid.NewGuid(); const long now = 1_000_000;
        gate.Accept(Snapshot(id, 1, now, throttle: 1), now);
        Assert.Equal(OutputState.Neutral, gate.Tick(now));
        gate.Accept(Snapshot(id, 2, now, armed: false), now);
        gate.Accept(Snapshot(id, 3, now, throttle: 0.5), now);
        Assert.Equal(OutputState.Neutral, gate.Tick(now));
        gate.Accept(Snapshot(id, 4, now), now);
        gate.Tick(now);
        gate.Accept(Snapshot(id, 5, now, throttle: 0.5), now);
        Assert.Equal(0.5, gate.Tick(now).Throttle);
        Assert.Equal(0, gate.Tick(now + 150_001).Throttle);
        gate.Accept(Snapshot(id, 6, now + 150_002), now + 150_002);
        Assert.Equal("waiting: disarm then arm at neutral", TickStatus(gate, now + 150_002));
    }

    [Fact]
    public void HeartbeatCannotRefreshStaleSensorAndFaultReleasesButtonsAndPedals()
    {
        const long now = 1_000_000; var (gate, id) = ArmedGate(now);
        gate.Accept(Snapshot(id, 3, now, steering: 1, throttle: 0.8, buttons: 1), now);
        Assert.Equal(1, gate.Tick(now).Steering);
        gate.Accept(Snapshot(id, 4, now + 160_000, throttle: 1, source: now), now + 160_000);
        var fault = gate.Tick(now + 160_000);
        Assert.Equal(0, fault.Throttle); Assert.Equal(0, fault.Brake); Assert.Equal(0u, fault.Buttons);
        Assert.Equal(1, fault.Steering);
        Assert.Equal(0.5, gate.Tick(now + 285_000).Steering, 6);
        Assert.Equal(0, gate.Tick(now + 410_000).Steering);
    }

    [Fact]
    public void BrakeWinsAndDuplicateEventsDoNotExtendPulse()
    {
        const long now = 1_000_000; var (gate, id) = ArmedGate(now);
        var events = new[] { new ButtonEvent(1, 3, now) };
        gate.Accept(Snapshot(id, 3, now, throttle: 1, brake: 0.4, events: events), now);
        var state = gate.Tick(now);
        Assert.Equal(0, state.Throttle); Assert.Equal(0.4, state.Brake); Assert.Equal(4u, state.Buttons);
        gate.Accept(Snapshot(id, 4, now + 50_000, events: events), now + 50_000);
        Assert.Equal(4u, gate.Tick(now + 99_999).Buttons);
        Assert.Equal(0u, gate.Tick(now + 100_000).Buttons);
    }

    [Fact]
    public void RejectsNonFiniteFutureAndRepeatedSnapshotsAndDisarmsNewSession()
    {
        const long now = 1_000_000; var (gate, id) = ArmedGate(now);
        Assert.False(gate.Accept(Snapshot(id, 2, now), now));
        Assert.False(gate.Accept(Snapshot(id, 3, now, throttle: double.NaN), now));
        Assert.False(gate.Accept(Snapshot(id, 3, now + 1), now));
        gate.Accept(Snapshot(Guid.NewGuid(), 1, now, throttle: 1), now);
        Assert.Equal(OutputState.Neutral, gate.Tick(now));
    }

    private static string TickStatus(OutputSafetyGate gate, long now) { gate.Tick(now); return gate.Status; }
}
