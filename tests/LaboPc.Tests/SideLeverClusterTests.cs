using LaboPc.Core;
using Xunit;

namespace LaboPc.Tests;

/// <summary>
/// Lever A (car left side lever) in 320×240 cluster mode. The rest-area of A's sticker differs per user/setup
/// (43 px on the probe capture, 93 px on the maintainer's real wheel), so detection must be purely relative
/// to the learned rest baseline — never capped by absolute pixel limits tuned to one capture.
/// </summary>
public class SideLeverClusterTests
{
    private const double Phase = 170.99;

    private static IrBlob[] Frame(int sideLeverAreaPx, int extraBlobAreaPx = 0)
    {
        var list = new List<IrBlob>
        {
            new(0, 153.78, 128.30, 81, 151, 149, 125, 159, 132, false),
            new(1, 176.39, 131.39, 124, 139, 170, 126, 183, 137, false),
            new(2, 151.11, 148.55, 75, 132, 146, 145, 156, 152, false),
            new(3, 173.66, 151.77, 77, 127, 169, 148, 179, 156, false),
            new(5, 167.64, 179.11, 80, 115, 165, 172, 171, 186, false)
        };
        if (sideLeverAreaPx > 0)
            list.Add(new(8, 122.52, 166.23, sideLeverAreaPx, sideLeverAreaPx >= 30 ? (byte)115 : (byte)79, 119, 163, 126, 170, false));
        if (extraBlobAreaPx > 0)
            list.Add(new(9, 124.0, 165.0, extraBlobAreaPx, 130, 115, 158, 133, 173, false));
        return list.ToArray();
    }

    // Rotate the whole synthetic frame as if the wheel (camera) turned by (phase - Phase) degrees.
    internal static double RotationSign = -1.0;

    private static IrBlob[] RotatedFrame(double phase, int sideLeverAreaPx)
    {
        const double cx = 163.7, cy = 140.0;
        var rad = RotationSign * (phase - Phase) * Math.PI / 180.0;
        var (s, c) = Math.SinCos(rad);
        return Frame(sideLeverAreaPx).Select(b =>
        {
            var dx = b.X - cx; var dy = b.Y - cy;
            var x = cx + dx * c - dy * s;
            var y = cy + dx * s + dy * c;
            var hx = (b.Right - b.Left) / 2.0; var hy = (b.Bottom - b.Top) / 2.0;
            return b with
            {
                X = x, Y = y,
                Left = (int)Math.Round(x - hx), Right = (int)Math.Round(x + hx),
                Top = (int)Math.Round(y - hy), Bottom = (int)Math.Round(y + hy)
            };
        }).ToArray();
    }

    [Fact]
    public void RotatedSyntheticFrameKeepsLeverAInItsZone()
    {
        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        for (var phase = Phase; phase >= Phase - 120; phase -= 2)
        {
            var st = decoder.UpdateFromClusters(RotatedFrame(phase, 93), 320, 240, phase, t += 25_000);
            Assert.True(st.ReferenceLocked, $"phase {phase}: {st.GeometryStatus}");
            Assert.Equal(93, st.SideLeverContrast, 1);
        }
    }

    /// <summary>
    /// Real hardware: with lever A up, its rest area changes ~2x with wheel angle (83 px vs 164 px).
    /// A baseline learned at the big-area angle must not make the small-area angle look "pulled down".
    /// </summary>
    [Fact]
    public void RestAreaVaryingWithWheelAngleNeverPhantomBrakesAndLeverStillWorksEverywhere()
    {
        static int RestAt(double phase) => (int)Math.Round(164 - (Phase - phase) / 120.0 * (164 - 83));

        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        // Start at the big-area angle, slowly turn to the small-area angle and back (2°/frame = 80°/s at 40 Hz is
        // "moderate" but not fast-gated because the IMU speed passed here is 0; the phase jump is 2° < 4°).
        for (var phase = Phase; phase >= Phase - 120; phase -= 2)
            Assert.False(decoder.UpdateFromClusters(RotatedFrame(phase, RestAt(phase)), 320, 240, phase, t += 25_000).SideLeverActive,
                $"phantom brake at phase {phase}");
        for (var phase = Phase - 120; phase <= Phase; phase += 2)
            Assert.False(decoder.UpdateFromClusters(RotatedFrame(phase, RestAt(phase)), 320, 240, phase, t += 25_000).SideLeverActive,
                $"phantom brake at phase {phase} (return)");

        // Lever works at both extremes with a ~37% residual.
        foreach (var phase in new[] { Phase, Phase - 120, Phase - 60 })
        {
            var rest = RestAt(phase);
            var down = (int)Math.Round(rest * 0.37);
            // settle at this angle
            for (var i = 0; i < 3; i++) decoder.UpdateFromClusters(RotatedFrame(phase, rest), 320, 240, phase, t += 25_000);
            decoder.UpdateFromClusters(RotatedFrame(phase, down), 320, 240, phase, t += 25_000);
            Assert.True(decoder.UpdateFromClusters(RotatedFrame(phase, down), 320, 240, phase, t += 25_000).SideLeverActive,
                $"lever down not detected at phase {phase} (rest {rest}, down {down})");
            Assert.False(decoder.UpdateFromClusters(RotatedFrame(phase, rest), 320, 240, phase, t += 25_000).SideLeverActive,
                $"lever release not detected at phase {phase}");
        }
    }

    [Fact]
    public void BaselineLearnedAtBigAreaAngleDoesNotPhantomBrakeAfterFastTurnToSmallAreaAngle()
    {
        // Exactly the field report: rest learned at the 164 px angle (baseline 174), wheel then turned to where the
        // lever-up area is 83 px -> old global baseline gave threshold 90 >= 83 -> "lever down", arming refused.
        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        for (var i = 0; i < 6; i++)
            decoder.UpdateFromClusters(RotatedFrame(Phase, 164), 320, 240, Phase, t += 25_000);

        var far = Phase - 120;
        for (var k = 1; k <= 6; k++)
        {
            var p = Phase - 20 * k;
            decoder.UpdateFromClusters(RotatedFrame(p, 120), 320, 240, p, t += 25_000, wheelAngularSpeedDps: 400, framePhaseSpanDegrees: 12);
        }
        for (var i = 0; i < 30; i++)
            Assert.False(decoder.UpdateFromClusters(RotatedFrame(far, 83), 320, 240, far, t += 25_000).SideLeverActive,
                $"phantom brake after fast turn, frame {i}");

        decoder.UpdateFromClusters(RotatedFrame(far, 31), 320, 240, far, t += 25_000);
        Assert.True(decoder.UpdateFromClusters(RotatedFrame(far, 31), 320, 240, far, t += 25_000).SideLeverActive);
    }

    private static (CarMechanismDecoder Decoder, long T) WarmUp(int restAreaPx, int frames = 6)
    {
        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        for (var i = 0; i < frames; i++)
        {
            var s = decoder.UpdateFromClusters(Frame(restAreaPx), 320, 240, Phase, t += 25_000);
            Assert.True(s.ReferenceLocked);
            Assert.False(s.SideLeverActive);
        }
        return (decoder, t);
    }

    [Theory]
    [InlineData(43, 16)]
    [InlineData(93, 34)]
    [InlineData(150, 56)]
    [InlineData(200, 74)]
    public void LeverDownTriggersAndReleasesRegardlessOfAbsoluteStickerSize(int restArea, int downArea)
    {
        var (decoder, t) = WarmUp(restArea);

        Assert.False(decoder.UpdateFromClusters(Frame(downArea), 320, 240, Phase, t += 25_000).SideLeverActive);
        var down = decoder.UpdateFromClusters(Frame(downArea), 320, 240, Phase, t += 25_000);
        Assert.True(down.SideLeverActive, $"rest={restArea} down={downArea}: lever A pull-down must brake");

        for (var i = 0; i < 10; i++)
            Assert.True(decoder.UpdateFromClusters(Frame(downArea), 320, 240, Phase, t += 25_000).SideLeverActive);

        var up = decoder.UpdateFromClusters(Frame(restArea), 320, 240, Phase, t += 25_000);
        Assert.False(up.SideLeverActive, $"rest={restArea}: flipping A back up must release in one frame");
    }

    [Fact]
    public void OversizedMergedStickerBlobNeverFalseTriggersBrake()
    {
        var (decoder, t) = WarmUp(93);

        // A's sticker plus an adjacent reflection merge into one ~260 px blob for a few frames.
        for (var i = 0; i < 6; i++)
            Assert.False(decoder.UpdateFromClusters(Frame(93, extraBlobAreaPx: 170), 320, 240, Phase, t += 25_000).SideLeverActive);

        for (var i = 0; i < 6; i++)
            Assert.False(decoder.UpdateFromClusters(Frame(93), 320, 240, Phase, t += 25_000).SideLeverActive);
    }

    [Fact]
    public void SustainedGlareCannotInflateBaselineIntoPhantomBrake()
    {
        var (decoder, t) = WarmUp(93);

        // 1 s of glare doubling A's apparent area (the original stuck-brake report: rest 93 px, "下拨刹住", 43 edges).
        for (var i = 0; i < 40; i++)
            Assert.False(decoder.UpdateFromClusters(Frame(93, extraBlobAreaPx: 100), 320, 240, Phase, t += 25_000).SideLeverActive);

        for (var i = 0; i < 20; i++)
            Assert.False(decoder.UpdateFromClusters(Frame(93), 320, 240, Phase, t += 25_000).SideLeverActive);

        // Lever still works afterwards.
        decoder.UpdateFromClusters(Frame(34), 320, 240, Phase, t += 25_000);
        Assert.True(decoder.UpdateFromClusters(Frame(34), 320, 240, Phase, t += 25_000).SideLeverActive);
        Assert.False(decoder.UpdateFromClusters(Frame(93), 320, 240, Phase, t += 25_000).SideLeverActive);
    }

    [Fact]
    public void ExtendedMultiSecondGlareNeverCreepsBaselineIntoPhantomBrake()
    {
        var (decoder, t) = WarmUp(93);

        // 6 full seconds (240 frames) of continuous merged glare: uncapped EMA would inflate baseline >180 px and
        // phantom-brake as soon as glare cleared. Anchor-capped adaptation must stay rock-solid indefinitely.
        for (var i = 0; i < 240; i++)
            Assert.False(decoder.UpdateFromClusters(Frame(93, extraBlobAreaPx: 100), 320, 240, Phase, t += 25_000).SideLeverActive);

        for (var i = 0; i < 30; i++)
            Assert.False(decoder.UpdateFromClusters(Frame(93), 320, 240, Phase, t += 25_000).SideLeverActive,
                $"phantom brake after extended glare at frame {i}");

        decoder.UpdateFromClusters(Frame(34), 320, 240, Phase, t += 25_000);
        Assert.True(decoder.UpdateFromClusters(Frame(34), 320, 240, Phase, t += 25_000).SideLeverActive);
        Assert.False(decoder.UpdateFromClusters(Frame(93), 320, 240, Phase, t += 25_000).SideLeverActive);
    }

    [Fact]
    public void ImmediatePullDownAfterFastTurnToUnvisitedAngleTriggersWithoutWarmupDelay()
    {
        // Direction 1: learned at 164 px angle, fast turn 120° to unvisited angle, immediate pull-down (0 stationary up frames).
        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        for (var i = 0; i < 6; i++)
            decoder.UpdateFromClusters(RotatedFrame(Phase, 164), 320, 240, Phase, t += 25_000);

        var far = Phase - 120;
        for (var k = 1; k <= 6; k++)
        {
            var p = Phase - 20 * k;
            decoder.UpdateFromClusters(RotatedFrame(p, 120), 320, 240, p, t += 25_000, wheelAngularSpeedDps: 380, framePhaseSpanDegrees: 11);
        }

        Assert.False(decoder.UpdateFromClusters(RotatedFrame(far, 28), 320, 240, far, t += 25_000).SideLeverActive);
        Assert.True(decoder.UpdateFromClusters(RotatedFrame(far, 28), 320, 240, far, t += 25_000).SideLeverActive);
        Assert.False(decoder.UpdateFromClusters(RotatedFrame(far, 83), 320, 240, far, t += 25_000).SideLeverActive);

        // Direction 2: learned at 83 px angle, fast turn 120° to 164 px angle, immediate pull-down, hold across 34 px sliver, 1-frame release.
        var decoder2 = new CarMechanismDecoder();
        long t2 = 1_000_000;
        for (var i = 0; i < 6; i++)
            decoder2.UpdateFromClusters(RotatedFrame(Phase, 83), 320, 240, Phase, t2 += 25_000);
        for (var k = 1; k <= 6; k++)
        {
            var p = Phase - 20 * k;
            decoder2.UpdateFromClusters(RotatedFrame(p, 110), 320, 240, p, t2 += 25_000, wheelAngularSpeedDps: 380, framePhaseSpanDegrees: 11);
        }

        Assert.False(decoder2.UpdateFromClusters(RotatedFrame(far, 28), 320, 240, far, t2 += 25_000).SideLeverActive);
        Assert.True(decoder2.UpdateFromClusters(RotatedFrame(far, 28), 320, 240, far, t2 += 25_000).SideLeverActive);
        Assert.True(decoder2.UpdateFromClusters(RotatedFrame(far, 34), 320, 240, far, t2 += 25_000).SideLeverActive);
        Assert.False(decoder2.UpdateFromClusters(RotatedFrame(far, 164), 320, 240, far, t2 += 25_000).SideLeverActive);
    }

    [Fact]
    public void PulledAtBigAngleThenTurnedToSmallUnvisitedAngleReleasesInOneFrameWithoutDeadlock()
    {
        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        for (var i = 0; i < 6; i++)
            decoder.UpdateFromClusters(RotatedFrame(Phase, 164), 320, 240, Phase, t += 25_000);

        // Pull lever A down at 164 px angle.
        decoder.UpdateFromClusters(RotatedFrame(Phase, 0), 320, 240, Phase, t += 25_000);
        Assert.True(decoder.UpdateFromClusters(RotatedFrame(Phase, 0), 320, 240, Phase, t += 25_000).SideLeverActive);

        // Turn 120° while holding lever A down to an unvisited angle whose UP area is only 83 px.
        var far = Phase - 120;
        for (var k = 1; k <= 6; k++)
        {
            var p = Phase - 20 * k;
            Assert.True(decoder.UpdateFromClusters(RotatedFrame(p, 18), 320, 240, p, t += 25_000, wheelAngularSpeedDps: 180, framePhaseSpanDegrees: 5).SideLeverActive);
        }

        // Flipping lever A back UP to 83 px at the new angle must release immediately on frame 1 (no stuck-brake deadlock!).
        var released = decoder.UpdateFromClusters(RotatedFrame(far, 83), 320, 240, far, t += 25_000);
        Assert.False(released.SideLeverActive);
        Assert.True(released.SideLeverChanged);
    }

    [Fact]
    public void PullingLeverDuringActiveCorneringTriggersAndReleasesCleanly()
    {
        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        var phase = Phase;
        for (var i = 0; i < 6; i++)
            decoder.UpdateFromClusters(RotatedFrame(phase, 93), 320, 240, phase, t += 25_000);

        // Actively steering into a corner at 120 °/s (3° per 25ms frame) while pulling lever A down to brake.
        phase -= 3;
        var f1 = decoder.UpdateFromClusters(RotatedFrame(phase, 20), 320, 240, phase, t += 25_000, wheelAngularSpeedDps: 120, framePhaseSpanDegrees: 3.0);
        Assert.False(f1.SideLeverActive);

        phase -= 3;
        var f2 = decoder.UpdateFromClusters(RotatedFrame(phase, 20), 320, 240, phase, t += 25_000, wheelAngularSpeedDps: 120, framePhaseSpanDegrees: 3.0);
        Assert.True(f2.SideLeverActive);
        Assert.True(f2.SideLeverChanged);

        // Flip back UP mid-corner -> 1-frame release.
        phase -= 3;
        var f3 = decoder.UpdateFromClusters(RotatedFrame(phase, 93), 320, 240, phase, t += 25_000, wheelAngularSpeedDps: 120, framePhaseSpanDegrees: 3.0);
        Assert.False(f3.SideLeverActive);
        Assert.True(f3.SideLeverChanged);
    }

    [Fact]
    public void AdjacentHousingReflectionDoesNotMaskLeverPullDown()
    {
        static IrBlob[] FrameWithHousingReflection(int sideLeverAreaPx, int housingReflectionAreaPx)
        {
            var baseBlobs = Frame(sideLeverAreaPx).ToList();
            // Nearby housing/slot edge reflection at (u ≈ 1.68, v ≈ -0.68): inside the old wide [1.62..2.72]x[-1.58..-0.58]
            // box, which previously masked lever A's disappearance via Max(Area320).
            baseBlobs.Add(new(11, 133.92, 160.22, housingReflectionAreaPx, 118, 129, 156, 139, 165, false));
            return baseBlobs.ToArray();
        }

        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        for (var i = 0; i < 6; i++)
            Assert.False(decoder.UpdateFromClusters(FrameWithHousingReflection(83, 85), 320, 240, Phase, t += 25_000).SideLeverActive);

        // Pull lever A down (16 px residual) while the 85 px adjacent reflection stays bright.
        Assert.False(decoder.UpdateFromClusters(FrameWithHousingReflection(16, 85), 320, 240, Phase, t += 25_000).SideLeverActive);
        Assert.True(decoder.UpdateFromClusters(FrameWithHousingReflection(16, 85), 320, 240, Phase, t += 25_000).SideLeverActive);
        Assert.False(decoder.UpdateFromClusters(FrameWithHousingReflection(83, 85), 320, 240, Phase, t += 25_000).SideLeverActive);
    }

    [Fact]
    public void CalibrateNeutralPreservesLearnedBinsAndAggregatorHandlesSideLeverPulseModes()
    {
        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        for (var i = 0; i < 6; i++)
            decoder.UpdateFromClusters(RotatedFrame(Phase, 150), 320, 240, Phase, t += 25_000);
        for (var i = 0; i < 4; i++)
            decoder.UpdateFromClusters(RotatedFrame(Phase - 60, 110), 320, 240, Phase - 60, t += 25_000);

        Assert.True(decoder.SideLeverLearnedBins >= 2);
        decoder.CalibrateNeutral();
        decoder.UpdateFromClusters(RotatedFrame(Phase - 60, 110), 320, 240, Phase - 60, t += 25_000);
        Assert.True(decoder.SideLeverLearnedBins >= 2);

        // Verify DrivingControllerAggregator PulseOnPress vs PulseOnBothEdges for car.sideLever, plus non-SCS hold brake.
        var profile = ControllerMappingProfile.CreateDefaultEts2();
        profile.SetupMode = ControllerSetupMode.ThreeController;
        profile.TwoControllerBrake = TwoControllerBrakeMode.AuxPlaneAnalog;
        profile.Bindings =
        [
            new LogicalBinding("car.sideLever", "A Lever", "PressOnly", 7, ButtonBindBehavior.PulseOnPress),
            new LogicalBinding("car.sideLever", "A Lever", "BothEdges", 8, ButtonBindBehavior.PulseOnBothEdges)
        ];
        var agg = DrivingControllerAggregator.CreateForDriving(profile);
        var wheel = new WheelTracking(true, 0, 0, 0, t, "centered");
        var pedal = new PedalTracking(true, 0, 0, t, "released");

        var downCar = decoder.UpdateFromClusters(RotatedFrame(Phase - 60, 0), 320, 240, Phase - 60, t += 25_000);
        downCar = decoder.UpdateFromClusters(RotatedFrame(Phase - 60, 0), 320, 240, Phase - 60, t += 25_000);
        Assert.True(downCar.SideLeverActive && downCar.SideLeverChanged);

        var (_, downDiag) = agg.BuildSnapshot(t, wheel with { SourceUs = t }, 0, t, pedal with { SourceUs = t }, 0, t, null, null, 0, t, downCar, carHasFreshEvents: true);
        Assert.Contains(7, downDiag.PulsedButtons);
        Assert.Contains(8, downDiag.PulsedButtons);

        var upCar = decoder.UpdateFromClusters(RotatedFrame(Phase - 60, 110), 320, 240, Phase - 60, t += 25_000);
        Assert.True(!upCar.SideLeverActive && upCar.SideLeverChanged);

        var (_, upDiag) = agg.BuildSnapshot(t, wheel with { SourceUs = t }, 0, t, pedal with { SourceUs = t }, 0, t, null, null, 0, t, upCar, carHasFreshEvents: true);
        Assert.DoesNotContain(7, upDiag.PulsedButtons);
        Assert.Contains(8, upDiag.PulsedButtons);

        // Non-SCS racing profile must never emit ETS2 1.25s hold-to-reverse brake release dips even if SimpleAutoHoldToReverse=true.
        var racingProfile = ControllerMappingProfile.CreateDefaultForzaHorizon6VJoy();
        racingProfile.SetupMode = ControllerSetupMode.TwoController;
        racingProfile.TwoControllerBrake = TwoControllerBrakeMode.CarSideLeverHold;
        racingProfile.Transmission = Ets2TransmissionOption.SimpleAutomatic;
        racingProfile.SimpleAutoHoldToReverse = true;
        var racingAgg = DrivingControllerAggregator.CreateForDriving(racingProfile);
        Assert.True(racingAgg.TryArm(wheel with { SourceUs = t }, pedal with { SourceUs = t }, null, upCar, t).Ok);

        var heldCar = upCar with { SideLeverActive = true, SourceUs = t };
        _ = racingAgg.BuildSnapshot(t, wheel with { SourceUs = t }, 0, t, pedal with { SourceUs = t }, 0, t, null, null, 0, 0, heldCar, false);
        var tDipWindow = t + 1_300_000;
        var (dipSnap, _) = racingAgg.BuildSnapshot(tDipWindow, wheel with { SourceUs = tDipWindow }, 0, tDipWindow, pedal with { SourceUs = tDipWindow }, 0, tDipWindow, null, null, 0, 0, heldCar with { SourceUs = tDipWindow }, false);
        Assert.Equal(1.0, dipSnap.Brake, 3);
    }

    [Fact]
    public void WarmupGlareFrameDoesNotPoisonInitialBaseline()
    {
        var decoder = new CarMechanismDecoder();
        long t = 1_000_000;
        // First qualifying frame is a glare spike, the rest are normal.
        decoder.UpdateFromClusters(Frame(93, extraBlobAreaPx: 140), 320, 240, Phase, t += 25_000);
        for (var i = 0; i < 8; i++)
            Assert.False(decoder.UpdateFromClusters(Frame(93), 320, 240, Phase, t += 25_000).SideLeverActive);

        decoder.UpdateFromClusters(Frame(34), 320, 240, Phase, t += 25_000);
        Assert.True(decoder.UpdateFromClusters(Frame(34), 320, 240, Phase, t += 25_000).SideLeverActive);
    }
}
