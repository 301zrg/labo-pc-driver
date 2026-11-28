using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.JoyCon;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class CarDrivingTests
{
    private static byte[] RenderSyntheticCarFrame(
        int width,
        int height,
        double wheelPhaseDegrees,
        double pullU = 0.02,
        bool sideLeverVisible = true,
        double leftStalkDelta = 0.0,
        int leftKnobState = 0,
        double rightStalkDelta = 0.0,
        int rightKnobState = 0,
        byte centerPeak = 230,
        byte peripheralPeak = 140)
    {
        var pixels = new byte[width * height];
        Array.Fill(pixels, (byte)4);

        var cx = width * 0.5;
        var cy = height * 0.5;
        var scale = Math.Min(width, height) * 0.12;
        // Image rotation = -wheelPhaseDegrees, so unit-square +u rotates by -wheelPhaseDegrees in image space.
        var rad = -wheelPhaseDegrees * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        (double X, double Y) MapToImage(double u, double v)
        {
            var du = u - 0.5;
            var dv = v - 0.5;
            var rx = du * cos - dv * sin;
            var ry = du * sin + dv * cos;
            return (cx + rx * scale, cy + ry * scale);
        }

        void DrawSpot(double u, double v, byte peak, double radiusScale = 0.20)
        {
            var (px, py) = MapToImage(u, v);
            var r = Math.Max(0.95, scale * radiusScale);
            var rCeil = (int)Math.Ceiling(r + 1);
            for (var y = Math.Max(0, (int)Math.Floor(py) - rCeil); y <= Math.Min(height - 1, (int)Math.Ceiling(py) + rCeil); y++)
            for (var x = Math.Max(0, (int)Math.Floor(px) - rCeil); x <= Math.Min(width - 1, (int)Math.Floor(px) + rCeil); x++)
            {
                var d = Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py));
                if (d > r) continue;
                var val = (byte)Math.Clamp((int)Math.Round(peak * (1.0 - 0.35 * (d / r))), 0, 255);
                if (val > pixels[y * width + x]) pixels[y * width + x] = val;
            }
        }

        // 4 central reference stickers
        DrawSpot(0, 0, centerPeak, 0.22);
        DrawSpot(1, 0, centerPeak, 0.22);
        DrawSpot(1, 1, centerPeak, 0.24);
        DrawSpot(0, 1, centerPeak, 0.22);

        // B: Right pull-cord (top-left in camera space)
        DrawSpot(pullU, -1.25, peripheralPeak, 0.18);

        // A: Left side lever (top-right in camera space)
        if (sideLeverVisible)
            DrawSpot(2.13, -1.05, peripheralPeak, 0.17);

        // Helper for 3-slot stalk + 4-state Gray knob:
        // State 0 = 011 (s1, s2), State 1 = 111 (s0, s1, s2), State 2 = 110 (s0, s1), State 3 = 010 (s1)
        void DrawStalk(double baseU, double baseV, double delta, int knobState)
        {
            var rayX = baseU - 0.5;
            var rayY = baseV - 0.5;
            var rayLen = Math.Sqrt(rayX * rayX + rayY * rayY);
            var dx = rayX / rayLen;
            var dy = rayY / rayLen;
            // Pulling stalk shifts center marker along tangent/inward
            var s1U = baseU - dy * delta;
            var s1V = baseV + dx * delta;
            var s0On = knobState is 1 or 2;
            var s2On = knobState is 0 or 1;
            if (s0On) DrawSpot(s1U - dx * 0.68, s1V - dy * 0.68, peripheralPeak, 0.17);
            DrawSpot(s1U, s1V, (byte)Math.Min(255, peripheralPeak + 20), 0.19);
            if (s2On) DrawSpot(s1U + dx * 0.68, s1V + dy * 0.68, peripheralPeak, 0.17);
        }

        // Camera right (u > 1) = physical left stalk (C + E)
        DrawStalk(2.04, 1.96, leftStalkDelta, leftKnobState);
        // Camera left (u < 0) = physical right stalk (D + F)
        DrawStalk(-0.96, 2.16, rightStalkDelta, rightKnobState);

        return pixels;
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(90.0)]
    [InlineData(-90.0)]
    [InlineData(179.0)]
    public void CarDecoderTracksPullPaddlesAndSideLeverAcrossAllWheelAngles(double phaseDegrees)
    {
        var decoder = new CarMechanismDecoder(new(RightKnobSinglePulseFallback: false));
        long t = 1_000_000;

        // Establish neutral baseline & stalk rest anchor
        for (var i = 0; i < 3; i++)
        {
            var rest = RenderSyntheticCarFrame(80, 60, phaseDegrees);
            var s = decoder.Update(rest, 80, 60, phaseDegrees, t += 50_000);
            Assert.True(s.ReferenceLocked);
            Assert.False(s.PullActive);
            Assert.False(s.SideLeverActive);
            Assert.False(s.LeftPaddleActive);
            Assert.False(s.RightPaddleActive);
        }

        // Pull B full: 1st frame is debounced (0% spike protection), 2nd consecutive frame confirms full pull
        var pulled = RenderSyntheticCarFrame(80, 60, phaseDegrees, pullU: -1.62);
        var pullFirst = decoder.Update(pulled, 80, 60, phaseDegrees, t += 50_000);
        Assert.False(pullFirst.PullActive);
        Assert.Equal(0.0, pullFirst.PullPosition);
        var pullState = decoder.Update(pulled, 80, 60, phaseDegrees, t += 50_000);
        Assert.True(pullState.PullActive);
        Assert.True(pullState.PullPulse);
        Assert.InRange(pullState.PullPosition, 0.85, 1.0);

        // Push A down (occluded for 2 frames; releasing B immediately zeroes PullPosition)
        var aDown = RenderSyntheticCarFrame(80, 60, phaseDegrees, pullU: 0.02, sideLeverVisible: false);
        var aFirst = decoder.Update(aDown, 80, 60, phaseDegrees, t += 50_000);
        Assert.Equal(0.0, aFirst.PullPosition);
        Assert.False(aFirst.SideLeverActive);
        var aTriggered = decoder.Update(aDown, 80, 60, phaseDegrees, t += 50_000);
        Assert.True(aTriggered.SideLeverActive);
        Assert.True(aTriggered.SideLeverChanged);

        // Pull Left Paddle C (2 consecutive frames required)
        var cPulled = RenderSyntheticCarFrame(80, 60, phaseDegrees, leftStalkDelta: 0.55);
        Assert.False(decoder.Update(cPulled, 80, 60, phaseDegrees, t += 50_000).LeftPaddleActive);
        var cState = decoder.Update(cPulled, 80, 60, phaseDegrees, t += 50_000);
        Assert.True(cState.LeftPaddleActive);
        Assert.True(cState.LeftPaddlePulse);
        Assert.False(cState.RightPaddleActive);

        // Pull Right Paddle D (2 consecutive frames required)
        var dPulled = RenderSyntheticCarFrame(80, 60, phaseDegrees, rightStalkDelta: 0.55);
        Assert.False(decoder.Update(dPulled, 80, 60, phaseDegrees, t += 50_000).RightPaddleActive);
        var dState = decoder.Update(dPulled, 80, 60, phaseDegrees, t += 50_000);
        Assert.True(dState.RightPaddleActive);
        Assert.True(dState.RightPaddlePulse);
    }

    [Fact]
    public void RotaryKnobsDecodeFourStateGrayCycleAndSupportFallback()
    {
        var decoder = new CarMechanismDecoder(new(LeftKnobSinglePulseFallback: false, RightKnobSinglePulseFallback: true));
        long t = 1_000_000;

        void Feed(int leftState, int rightState, int frames, out CarMechanismFrameState last)
        {
            last = CarMechanismFrameState.Empty();
            for (var i = 0; i < frames; i++)
            {
                var px = RenderSyntheticCarFrame(80, 60, 0, leftKnobState: leftState, rightKnobState: rightState);
                last = decoder.Update(px, 80, 60, 0, t += 40_000);
            }
        }

        // 1st frame seeds stalk rest candidate, frames 2..4 confirm KnobConfirmFrames=3 at code 0
        Feed(0, 0, frames: 4, out var init);
        Assert.Equal(0, init.LeftKnobCode);
        Assert.Equal(KnobStep.None, init.LeftKnobStep);

        // Clockwise sequence 0 -> 1 -> 2 -> 3 -> 0 on Left Knob E (3 calm frames per detent)
        foreach (var next in new[] { 1, 2, 3, 0 })
        {
            Feed(next, 0, frames: 3, out var step);
            Assert.Equal(KnobStep.Clockwise, step.LeftKnobStep);
        }

        // Counter-clockwise sequence 0 -> 3 -> 2 on Left Knob E
        foreach (var next in new[] { 3, 2 })
        {
            Feed(next, 0, frames: 3, out var step);
            Assert.Equal(KnobStep.CounterClockwise, step.LeftKnobStep);
        }

        // Ambiguous 2-step jump (2 -> 0) on Left Knob E (normal mode) is ignored;
        // same 2-step jump (0 -> 2) on Right Knob F (fallback enabled) emits Clockwise step!
        Feed(0, 2, frames: 3, out var jump);
        Assert.Equal(KnobStep.None, jump.LeftKnobStep);
        Assert.Equal(KnobStep.Clockwise, jump.RightKnobStep);
    }

    [Fact]
    public void AdaptiveFortyByThirtyHighBrightnessAndAsymmetricCornersLockAndBridge()
    {
        var settings = IrSettings.CarDriving40x30();
        settings.Validate();
        Assert.Equal(0x00, settings.ExternalLightFilter);
        Assert.Equal(115, settings.ExposureUs);
        Assert.Equal(1, settings.Gain);

        var decoder = new CarMechanismDecoder();
        var bright40 = RenderSyntheticCarFrame(40, 30, 15.0, pullU: -1.60, centerPeak: 255, peripheralPeak: 180);
        // Inject 4 dim 1-pixel noise speckles forming a tight central square (peak=20) to ensure AnalyzeAdaptive never locks onto dust
        bright40[14 * 40 + 19] = 20;
        bright40[14 * 40 + 21] = 20;
        bright40[16 * 40 + 21] = 20;
        bright40[16 * 40 + 19] = 20;

        var first = decoder.Update(bright40, 40, 30, 15.0, 1_000_000);
        Assert.True(first.ReferenceLocked);
        Assert.False(first.PullActive);

        var state = decoder.Update(bright40, 40, 30, 15.0, 1_060_000);
        Assert.True(state.ReferenceLocked);
        Assert.True(state.PullActive);
        Assert.True(state.PullPosition > 0.85);

        // Single missed IR frame within HoldBridgeUs must keep ReferenceLocked and analog PullPosition alive!
        var blank = new byte[40 * 30];
        var bridged = decoder.Update(blank, 40, 30, 15.0, 1_250_000);
        Assert.True(bridged.ReferenceLocked);
        Assert.True(bridged.PullPosition > 0.85);

        // After HoldBridgeUs expires (e.g. +900 ms), held pull state safely releases to 0
        var expired = decoder.Update(blank, 40, 30, 15.0, 2_000_000);
        Assert.False(expired.ReferenceLocked);
        Assert.Equal(0.0, expired.PullPosition);
    }

    private sealed record ReplayFrameTrace(long FirstUs, long CompletedUs, CarMechanismFrameState State);

    private sealed record ReplaySummary(
        int TotalFrames,
        int LockedFrames,
        double MaxPullPosition,
        int PullPulses,
        int SideLeverChanges,
        int LeftPaddlePulses,
        int RightPaddlePulses,
        int LeftKnobSteps,
        int RightKnobSteps,
        IReadOnlyList<ReplayFrameTrace> Traces);

    private static string? TryFindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "global.json"))
                && Directory.Exists(Path.Combine(dir.FullName, "recordings")))
            {
                return dir.FullName;
            }
        }
        return null;
    }

    private static List<(long Us, string Label)> ReadActionLabels(string actionsCsvPath)
    {
        var list = new List<(long Us, string Label)>();
        foreach (var line in File.ReadLines(actionsCsvPath).Skip(1))
        {
            var comma = line.IndexOf(',');
            if (comma <= 0) continue;
            var us = long.Parse(line[..comma], CultureInfo.InvariantCulture);
            var label = line[(comma + 1)..].Trim('"');
            list.Add((us, label));
        }
        return list;
    }

    private static ReplaySummary ReplayRealWheelDirectory(string recordingDir)
    {
        var imuWindow = new StationaryImuWindow();
        var wheelTracker = WheelAngleTracker.CreateForDriving();
        var centered = false;
        var imuHistory = new List<(long TimeUs, double PhaseDegrees, float GyroXDps)>(4096);

        foreach (var line in File.ReadLines(Path.Combine(recordingDir, "imu.csv")).Skip(1))
        {
            var f = line.Split(',');
            if (f.Length < 17 || f[2] != "2") continue;
            var timeUs = long.Parse(f[0], CultureInfo.InvariantCulture);
            var timer = byte.Parse(f[1], CultureInfo.InvariantCulture);
            var gravity = new Vector3(
                float.Parse(f[10], CultureInfo.InvariantCulture),
                float.Parse(f[11], CultureInfo.InvariantCulture),
                float.Parse(f[12], CultureInfo.InvariantCulture));
            var gyro = new Vector3(
                float.Parse(f[13], CultureInfo.InvariantCulture),
                float.Parse(f[14], CultureInfo.InvariantCulture),
                float.Parse(f[15], CultureInfo.InvariantCulture));

            imuWindow.Add(gravity, gyro, timeUs, timer);
            WheelTracking tracked;
            if (!centered && imuWindow.TryAverage(timeUs, out var stationary, out _))
            {
                tracked = wheelTracker.CenterAt(stationary.Gravity, stationary.SourceUs, stationary.Gyro.X, stationary.DeviceTimer);
                centered = tracked.Valid;
                if (centered && timeUs > stationary.SourceUs)
                    tracked = wheelTracker.Update(gravity, timeUs, gyro.X, timer);
            }
            else
            {
                tracked = wheelTracker.Update(gravity, timeUs, gyro.X, timer);
            }

            var phase = tracked.Valid
                ? tracked.PhaseDegrees
                : CarMechanismDecoder.TryComputeGravityPhaseDegrees(gravity, out var gp) ? gp : double.NaN;
            imuHistory.Add((timeUs, phase, gyro.X));
        }

        var imuTimes = imuHistory.Select(x => x.TimeUs).ToArray();
        (double? PhaseAtExposure, double MaxAbsGyro, double SpanDeg) QueryMotion(long firstUs, long compUs)
        {
            var targetUs = firstUs > 20_000 ? firstUs - 20_000 : firstUs;
            var winStart = firstUs > 35_000 ? firstUs - 35_000 : 0;
            var winEnd = compUs + 10_000;

            var idx = Array.BinarySearch(imuTimes, targetUs);
            var nearIdx = idx >= 0 ? idx : Math.Clamp(~idx - 1, 0, imuTimes.Length - 1);
            double? bestPhase = null;
            var bestDt = long.MaxValue;
            for (var k = Math.Max(0, nearIdx - 4); k <= Math.Min(imuTimes.Length - 1, nearIdx + 4); k++)
            {
                if (!double.IsFinite(imuHistory[k].PhaseDegrees)) continue;
                var dt = Math.Abs(imuHistory[k].TimeUs - targetUs);
                if (dt < bestDt && dt <= 200_000)
                {
                    bestDt = dt;
                    bestPhase = imuHistory[k].PhaseDegrees;
                }
            }

            var lo = Array.BinarySearch(imuTimes, winStart);
            if (lo < 0) lo = ~lo;
            var maxGyro = 0.0;
            double? minD = null;
            double? maxD = null;
            for (var k = lo; k < imuTimes.Length && imuHistory[k].TimeUs <= winEnd; k++)
            {
                maxGyro = Math.Max(maxGyro, Math.Abs(imuHistory[k].GyroXDps));
                if (bestPhase is double anchor && double.IsFinite(imuHistory[k].PhaseDegrees))
                {
                    var d = CarMechanismDecoder.ShortestSignedDegrees(imuHistory[k].PhaseDegrees, anchor);
                    minD = minD is null ? d : Math.Min(minD.Value, d);
                    maxD = maxD is null ? d : Math.Max(maxD.Value, d);
                }
            }
            var span = minD is not null && maxD is not null ? maxD.Value - minD.Value : 0.0;
            return (bestPhase, maxGyro, span);
        }

        var decoder = new CarMechanismDecoder();
        var traces = new List<ReplayFrameTrace>();
        int total = 0, locked = 0, pullPulses = 0, sideChanges = 0, lpPulses = 0, rpPulses = 0, lkSteps = 0, rkSteps = 0;
        var maxPull = 0.0;

        foreach (var line in File.ReadLines(Path.Combine(recordingDir, "frames.csv")).Skip(1))
        {
            var f = line.Split(',');
            var firstUs = long.Parse(f[1], CultureInfo.InvariantCulture);
            var compUs = long.Parse(f[2], CultureInfo.InvariantCulture);
            var width = int.Parse(f[4], CultureInfo.InvariantCulture);
            var height = int.Parse(f[5], CultureInfo.InvariantCulture);
            var pgmBytes = File.ReadAllBytes(Path.Combine(recordingDir, f[6]));
            var pixels = IrGeometryReplay.ReadProjectPgm(pgmBytes, width, height);

            var (phaseAtExp, maxGyro, spanDeg) = QueryMotion(firstUs, compUs);
            var state = decoder.Update(pixels, width, height, phaseAtExp, compUs, maxGyro, spanDeg);
            total++;
            if (state.ReferenceLocked) locked++;
            maxPull = Math.Max(maxPull, state.PullPosition);
            if (state.PullPulse) pullPulses++;
            if (state.SideLeverChanged) sideChanges++;
            if (state.LeftPaddlePulse) lpPulses++;
            if (state.RightPaddlePulse) rpPulses++;
            if (state.LeftKnobStep != KnobStep.None) lkSteps++;
            if (state.RightKnobStep != KnobStep.None) rkSteps++;
            traces.Add(new(firstUs, compUs, state));
        }

        return new(total, locked, maxPull, pullPulses, sideChanges, lpPulses, rpPulses, lkSteps, rkSteps, traces);
    }

    private static void AssertZeroPaddlePulses(string dir, ReplaySummary summary)
    {
        Assert.Equal(0, summary.LeftPaddlePulses);
        if (summary.RightPaddlePulses == 0) return;
        var recName = Path.GetFileName(dir);
        var hitDetails = string.Join(" | ", summary.Traces
            .Select((t, idx) => (t, idx))
            .Where(x => x.t.State.RightPaddlePulse)
            .Select(x =>
            {
                var lines = File.ReadLines(Path.Combine(dir, "frames.csv")).Skip(1).ElementAt(x.idx).Split(',');
                var w = int.Parse(lines[4], CultureInfo.InvariantCulture);
                var h = int.Parse(lines[5], CultureInfo.InvariantCulture);
                var px = IrGeometryReplay.ReadProjectPgm(File.ReadAllBytes(Path.Combine(dir, lines[6])), w, h);
                var raw = IrMarkerGeometry.AnalyzeAdaptive(px, w, h);
                var corners = raw.Reference is null ? "null" : string.Join(";", raw.Reference.Corners.Select(c => $"({c.X:F1},{c.Y:F1})"));
                var blobs = string.Join(";", raw.Blobs.Select(b => $"[{b.X:F1},{b.Y:F1},A={b.Area},P={b.Peak}]"));
                return $"{recName} idx={x.idx} seq={lines[0]} status={x.t.State.GeometryStatus} pull={x.t.State.PullPosition:F2} rTravel={x.t.State.RightPaddleTravel:F2} bg={x.t.State.BackgroundLevel} corners={corners} blobs={blobs}";
            }));
        Assert.Fail($"Unexpected RightPaddlePulses={summary.RightPaddlePulses}: {hitDetails}");
    }

    [Fact]
    public void RealHardwareWheelSweepsProduceZeroFalseTriggersAndRealPullAndSideLeverSucceed()
    {
        var root = TryFindRepoRoot();
        if (root is null) return;
        var recordingsRoot = Path.Combine(root, "recordings");

        // 1. Pure steering / fixed-angle wheel recordings (including -90°/+90° holds and multi-turn sweeps):
        // MUST produce ZERO brake (PullPosition == 0), ZERO turn-signal pulses, ZERO parking-brake changes, ZERO knob steps!
        string[] pureWheelDirs =
        [
            "20261005-183742-wheel-4492d1",
            "20261005-184314-wheel-ba2383",
            "20261005-184702-wheel-ee073f",
            "20261005-185242-wheel-636333",
            "20261005-190357-wheel-57e99c"
        ];

        foreach (var name in pureWheelDirs)
        {
            var dir = Path.Combine(recordingsRoot, name);
            if (!Directory.Exists(dir)) continue;
            var summary = ReplayRealWheelDirectory(dir);
            Assert.True(summary.LockedFrames >= summary.TotalFrames * 0.85, $"{name}: expected >=85% locked frames, got {summary.LockedFrames}/{summary.TotalFrames}");
            Assert.Equal(0.0, summary.MaxPullPosition);
            Assert.Equal(0, summary.PullPulses);
            AssertZeroPaddlePulses(dir, summary);
            Assert.Equal(0, summary.SideLeverChanges);
            Assert.Equal(0, summary.LeftKnobSteps);
            Assert.Equal(0, summary.RightKnobSteps);
        }

        // 2. Real B right pull-cord recordings (both 40x30 and 80x60): full pull reaches >=90% brake and cleanly releases to 0%
        foreach (var pullName in new[] { "20261005-210035-wheel-acaba9", "20261005-211804-wheel-914523" })
        {
            var dir = Path.Combine(recordingsRoot, pullName);
            if (!Directory.Exists(dir)) continue;
            var labels = ReadActionLabels(Path.Combine(dir, "actions.csv"));
            var summary = ReplayRealWheelDirectory(dir);

            var tReleased = labels[0].Us;
            var tFull = labels[1].Us;
            var tReleasedRepeat = labels[2].Us;
            var tEnd = labels[3].Us;

            // Manual capture protocol: user puts mechanism into state, clicks label, and holds for ~10-20s
            // before moving to the next state and clicking the next label (see IrGeometryReplay.cs hold window).
            var initialRestEnd = Math.Min(tReleased + 18_000_000, tFull - 2_000_000);
            var fullPullEnd = Math.Min(tFull + 18_000_000, tReleasedRepeat - 2_000_000);
            var repeatRestEnd = Math.Min(tReleasedRepeat + 18_000_000, tEnd - 1_000_000);

            var initialRestMax = summary.Traces
                .Where(x => x.FirstUs >= tReleased + 1_000_000 && x.CompletedUs <= initialRestEnd)
                .Max(x => x.State.PullPosition);
            var fullPullMax = summary.Traces
                .Where(x => x.FirstUs >= tFull + 1_000_000 && x.CompletedUs <= fullPullEnd)
                .Max(x => x.State.PullPosition);
            var repeatRestMax = summary.Traces
                .Where(x => x.FirstUs >= tReleasedRepeat + 2_000_000 && x.CompletedUs <= repeatRestEnd)
                .Max(x => x.State.PullPosition);

            Assert.Equal(0.0, initialRestMax);
            Assert.True(fullPullMax >= 0.90, $"{pullName}: expected full pull >= 0.90, got {fullPullMax}");
            Assert.True(summary.PullPulses >= 1, $"{pullName}: expected >=1 pull pulse");
            Assert.Equal(0.0, repeatRestMax);
            AssertZeroPaddlePulses(dir, summary);
        }

        // 3. Real A left side-lever recording (40x30): 0% false pull across 2071 frames, clean Up -> Down -> Up detection
        var leverDir = Path.Combine(recordingsRoot, "20261005-205130-wheel-a94775");
        if (Directory.Exists(leverDir))
        {
            var labels = ReadActionLabels(Path.Combine(leverDir, "actions.csv"));
            var summary = ReplayRealWheelDirectory(leverDir);

            Assert.Equal(0.0, summary.MaxPullPosition);
            AssertZeroPaddlePulses(leverDir, summary);

            var tUp = labels[0].Us;
            var tDown = labels[1].Us;
            var tUpRepeat = labels[2].Us;
            var tEnd = labels[3].Us;

            var upWindow = summary.Traces.Where(x => x.FirstUs >= tUp + 1_000_000 && x.CompletedUs <= Math.Min(tUp + 15_000_000, tDown - 2_000_000)).ToArray();
            var downWindow = summary.Traces.Where(x => x.FirstUs >= tDown + 1_500_000 && x.CompletedUs <= Math.Min(tDown + 15_000_000, tUpRepeat - 2_000_000)).ToArray();
            var upRepeatWindow = summary.Traces.Where(x => x.FirstUs >= tUpRepeat + 1_500_000 && x.CompletedUs <= Math.Min(tUpRepeat + 15_000_000, tEnd - 1_500_000)).ToArray();

            Assert.All(upWindow, x => Assert.False(x.State.SideLeverActive));
            Assert.All(downWindow, x => Assert.True(x.State.SideLeverActive));
            Assert.All(upRepeatWindow, x => Assert.False(x.State.SideLeverActive));
        }
    }

    [Fact]
    public void DrivingTrackersAndGateSurviveJitterOvertravelAndAutoRecover()
    {
        // 1. Wheel driving tracker survives 450 ms Bluetooth burst and auto-recovers after 900 ms stall
        var wheel = WheelAngleTracker.CreateForDriving();
        var g0 = new Vector3(0.4f, 0.9165f, 0f);
        var g45 = new Vector3(0.4f, (float)(0.9165 * Math.Cos(Math.PI / 4)), (float)(0.9165 * Math.Sin(Math.PI / 4)));
        Assert.True(wheel.CenterAt(g0, 1_000_000, gyroX: 0, deviceTimer: 10).Valid);
        // 450 ms Bluetooth burst (90 timer ticks)
        var burst = wheel.Update(g45, 1_450_000, gyroX: -100, deviceTimer: 100);
        Assert.True(burst.Valid);
        // 900 ms disconnect expires CheckFresh, then next valid packet auto-recovers without CenterAt!
        Assert.False(wheel.CheckFresh(2_400_000).Valid);
        var recoveredWheel = wheel.Update(g0, 2_450_000, gyroX: 0, deviceTimer: 44);
        Assert.True(recoveredWheel.Valid);

        // 2. Pedal driving tracker clamps overtravel (+25° stomp and -15° spring bounce) instead of faulting
        static Vector3 PedalG(double deg) => new((float)Math.Cos(deg * Math.PI / 180), (float)Math.Sin(deg * Math.PI / 180), 0);
        var pedalCal = new PedalCalibration(PedalG(0), PedalG(35));
        var pedal = PedalAngleTracker.CreateForDriving(pedalCal);
        Assert.True(pedal.ResumeAtReleased(PedalG(0), Vector3.Zero, 1_000_000, 0).Valid);
        var stomped = pedal.Update(PedalG(55), Vector3.Zero, 1_050_000, 10);
        Assert.True(stomped.Valid);
        Assert.Equal(1.0, stomped.Throttle, 5);
        var bounced = pedal.Update(PedalG(-18), Vector3.Zero, 1_100_000, 20);
        Assert.True(bounced.Valid);
        Assert.Equal(0.0, bounced.Throttle, 5);

        // 3. Driving safety gate supports BindAssistButtons while disarmed and auto-recovers at neutral
        var gate = OutputSafetyGate.CreateForDriving();
        var agg = DrivingControllerAggregator.CreateForDriving();
        agg.Profile.SetupMode = ControllerSetupMode.TwoController;
        agg.TriggerBindAssistPulse(5, 3_000_000, durationUs: 400_000);
        var disarmedAssist = agg.BuildSnapshot(3_000_000, default, 0, 0, default, 0, 0, null, null, 0, 0, CarMechanismFrameState.Empty(), false);
        Assert.True(gate.Accept(disarmedAssist.Snapshot, 3_000_000));
        Assert.Equal(1u << 4, gate.Tick(3_100_000).Buttons);

        // Arm, trigger expiry (> 650 ms), then verify auto-resume when neutral snapshot arrives
        var wOk = new WheelTracking(true, 0, 0, 0, 4_000_000, "centered");
        var pOk = new PedalTracking(true, 0, 0, 4_000_000, "released");
        var cOk = new CarMechanismFrameState(4_000_000, true, "Locked", 0, false, false, false, false, 0, false, false, 0, KnobStep.None, 0, false, false, 0, KnobStep.None, 5, 60);
        Assert.True(agg.TryArm(wOk, pOk, null, cOk, 4_000_000).Ok);
        gate.Accept(agg.BuildSnapshot(4_000_000, wOk, 0, 4_000_000, pOk, 0, 4_000_000, null, null, 0, 0, cOk, false).Snapshot, 4_000_000);
        Assert.Equal("armed", gate.Tick(4_000_000).Throttle == 0 ? gate.Status : "");

        // Stall for 800 ms -> recovering status (not permanently requiring disarm!)
        gate.Tick(4_800_000);
        Assert.StartsWith("recovering", gate.Status);

        // Fresh neutral packet arrives -> automatically back to armed!
        var wResumed = wOk with { SourceUs = 4_850_000, Steering = 0.02 };
        var pResumed = pOk with { SourceUs = 4_850_000, Throttle = 0.0 };
        var cResumed = cOk with { SourceUs = 4_850_000 };
        gate.Accept(agg.BuildSnapshot(4_850_000, wResumed, 0, 4_850_000, pResumed, 0, 4_850_000, null, null, 0, 0, cResumed, false).Snapshot, 4_850_000);
        gate.Tick(4_850_000);
        Assert.Equal("armed", gate.Status);
    }

    [Fact]
    public void Ets2ConfigPatcherBindsAxesButtonsIsolatesCameraAndCleansGhostShifter()
    {
        const string sampleControls = """
            SiiNunit
            {
            input_config : _nameless.1 {
             version: 32
             config_lines: 20
             config_lines[0]: "device joy `di8.'{11111111-2222-3333-4444-555555555555}|{BEAD1234-0000-0000-0000-504944564944}'`"
             config_lines[1]: "device joy2 `di8.'raw-joycon'`"
             config_lines[2]: "input j_steer `joy.x`"
             config_lines[3]: "input j_throttle `joy.y`"
             config_lines[4]: "input j_brake ``"
             config_lines[5]: "input j_look_lr `joy.rx`"
             config_lines[6]: "constant c_jzbrake 1.000000"
             config_lines[7]: "mix cstm_mod_1 `unbound?0 | joy.lb?0`"
             config_lines[8]: "mix camlr `-mouse.rel_position.x?0 * c_msens - semantical.camlr?0`"
             config_lines[9]: "mix steering `dsteering - semantical.steering?0`"
             config_lines[10]: "mix horn `keyboard.h?0 || modifier(no_cstm_mod?0, joy.context3?0) | semantical.horn?0`"
             config_lines[11]: "mix parkingbrake `keyboard.space?0 | semantical.parkingbrake?0`"
             config_lines[12]: "mix lookpos1 `keyboard.num5?0 | semantical.lookpos1?0`"
             config_lines[13]: "mix engine `keyboard.e?0 | semantical.engine?0`"
             config_lines[14]: "mix gearsel1tgl `joy.b1?0 | semantical.gearsel1tgl?0`"
             config_lines[15]: "mix gear2 `joy.b9?0 | semantical.gear2?0`"
            }
            }
            """;

        var profile = ControllerMappingProfile.CreateDefaultEts2();
        var (patched, count, brakeBound) = Ets2ConfigInstaller.PatchControlsSii(sampleControls, profile);
        Assert.True(brakeBound);
        Assert.Equal(5, count); // B1 (horn), B16 (parkingbrake), B12+B25 (lookpos1), B11 (engine)
        Assert.Contains("device joy2 ``", patched);
        Assert.Contains("input j_brake `joy.rz`", patched);
        Assert.Contains("input j_look_lr ``", patched);
        Assert.Contains("constant c_jzbrake 0.000000", patched);
        Assert.Contains("mix cstm_mod_1 ``", patched);
        Assert.Contains("mix camlr `-mouse.rel_position.x?0 * c_msens`", patched);
        Assert.DoesNotContain("semantical.", patched);
        Assert.Contains("mix horn `keyboard.h?0 | joy.b1?0`", patched);
        Assert.Contains("mix parkingbrake `keyboard.space?0 | joy.b16?0`", patched);
        Assert.Contains("mix lookpos1 `keyboard.num5?0 | joy.b12?0 | joy.b25?0`", patched);
        Assert.Contains("mix engine `keyboard.e?0 | joy.b11?0`", patched);
        Assert.Contains("mix gearsel1tgl ``", patched);
        Assert.Contains("mix gear2 ``", patched);

        var localCfg = Ets2ConfigInstaller.PatchConfigLocal("uset g_cam_steering \"0\"\nuset g_trans \"0\"", enableSteeringCamera: true, Ets2TransmissionOption.RealAutomatic);
        Assert.Contains("uset g_cam_steering \"1\"", localCfg);
        Assert.Contains("uset g_cam_steering_value \"0.65\"", localCfg);
        Assert.Contains("uset g_trans \"1\"", localCfg);
    }

    [Fact]
    public void HardwareClusterModeDecodesRealPresetBBlobsMergedKnobsPaddlesPullAndPreservesSideLeverAcrossExpiry()
    {
        var settings = IrSettings.CarClustering320x240();
        settings.Validate();
        Assert.Equal(IrCaptureMode.Clustering, settings.Mode);
        Assert.Equal(1, settings.FragmentCount);

        // Real 320x240 hardware clusters captured via ir-cluster-probe on Right Joy-Con (phase = +170.99°)
        static IrBlob[] BuildRealHardwareClusterFrame(
            double pullShiftX = 0.0,
            int sideLeverAreaPx = 43,
            double leftStalkTangentialShiftY = 0.0,
            double rightStalkTangentialShiftY = 0.0,
            int mergedLeftKnobCode = 3)
        {
            var list = new List<IrBlob>
            {
                // 4 central reference stickers
                new(0, 153.78125, 128.296875, 81, 151, 149, 125, 159, 132, false),
                new(1, 176.390625, 131.390625, 124, 139, 170, 126, 183, 137, false),
                new(2, 151.109375, 148.546875, 75, 132, 146, 145, 156, 152, false),
                new(3, 173.65625, 151.765625, 77, 127, 169, 148, 179, 156, false),

                // Clipped border glare (must be ignored)
                new(4, 156.484375, 7.59375, 1475, 80, 79, 0, 219, 25, true),

                // B right pull-cord (pulling moves +u -> -u, which in -171° image moves +X)
                new(5, 167.640625 + pullShiftX, 179.109375, 80, 115,
                    (int)Math.Round(165 + pullShiftX), 172, (int)Math.Round(171 + pullShiftX), 186, false),

                // D/F right stalk + knob (u < -0.3, v > 1.3 -> around X=202..214, Y=100..110)
                new(6, 202.28125 + rightStalkTangentialShiftY * 0.65, 109.71875 + rightStalkTangentialShiftY * 0.75, 85, 140,
                    197, 104, 208, 115, false),
                new(7, 213.75 + rightStalkTangentialShiftY * 0.65, 99.640625 + rightStalkTangentialShiftY * 0.75, 32, 101,
                    210, 96, 218, 103, false)
            };

            if (sideLeverAreaPx > 0)
            {
                // A left side lever (43 px at rest; ~16 px residual edge sliver when pushed down!)
                list.Add(new(8, 122.515625, 166.234375, sideLeverAreaPx, sideLeverAreaPx >= 30 ? (byte)102 : (byte)79, 119, 163, 126, 170, false));
            }

            // C/E left stalk + knob (around X=135.5, Y=103.9; radial outward from center (163.7,140) is (-0.616, -0.788))
            var cx = 135.46875 - leftStalkTangentialShiftY * 0.788;
            var cy = 103.890625 + leftStalkTangentialShiftY * 0.616;
            // Test merged single-blob radial envelope decoding:
            // code 3 (010): tight box; code 0 (011): extended outward (-X,-Y); code 1 (111): extended both ways; code 2 (110): extended inward (+X,+Y)
            var (inExt, outExt, px) = mergedLeftKnobCode switch
            {
                0 => (3, 16, 78),
                1 => (15, 16, 115),
                2 => (15, 3, 78),
                _ => (3, 3, 45)
            };
            var left = (int)Math.Round(cx - outExt * 0.62 - 2);
            var right = (int)Math.Round(cx + inExt * 0.62 + 2);
            var top = (int)Math.Round(cy - outExt * 0.79 - 2);
            var bottom = (int)Math.Round(cy + inExt * 0.79 + 2);
            var midX = 0.5 * (left + right);
            var midY = 0.5 * (top + bottom);
            list.Add(new(9, midX, midY, px, 98, left, top, right, bottom, false));

            return list.ToArray();
        }

        var decoder = new CarMechanismDecoder(new(LeftKnobSinglePulseFallback: false, RightKnobSinglePulseFallback: true));
        const double phase = 170.99;
        long t = 1_000_000;

        // 1. Neutral lock (4 frames warms up stalk rest, side lever baseline, and knob code 3)
        CarMechanismFrameState last = CarMechanismFrameState.Empty();
        for (var i = 0; i < 4; i++)
        {
            last = decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(), 320, 240, phase, t += 25_000);
            Assert.True(last.ReferenceLocked);
            Assert.Equal(0.0, last.PullPosition);
            Assert.False(last.SideLeverActive);
            Assert.False(last.LeftPaddleActive);
            Assert.False(last.RightPaddleActive);
        }
        Assert.Equal(3, last.LeftKnobCode);

        // 2. Merged single-cluster rotary knob cycle 3 -> 0 -> 1 -> 2 -> 3 emits Clockwise steps without firing LeftPaddle!
        foreach (var code in new[] { 0, 1, 2, 3 })
        {
            CarMechanismFrameState kState = CarMechanismFrameState.Empty();
            for (var i = 0; i < 3; i++)
            {
                kState = decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(mergedLeftKnobCode: code), 320, 240, phase, t += 25_000);
                Assert.False(kState.LeftPaddlePulse);
            }
            Assert.Equal(KnobStep.Clockwise, kState.LeftKnobStep);
        }

        // 3. Pull B right cord -> clean linear brake 0..1
        decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(pullShiftX: 38.0), 320, 240, phase, t += 25_000);
        var bPulled = decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(pullShiftX: 38.0), 320, 240, phase, t += 25_000);
        Assert.True(bPulled.PullActive);
        Assert.InRange(bPulled.PullPosition, 0.85, 1.0);

        // 4. Pull C left turn-signal paddle
        decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(leftStalkTangentialShiftY: 13.5), 320, 240, phase, t += 25_000);
        var cPulled = decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(leftStalkTangentialShiftY: 13.5), 320, 240, phase, t += 25_000);
        Assert.True(cPulled.LeftPaddleActive);
        Assert.True(cPulled.LeftPaddlePulse);

        // 5. Flip A side lever down WITH a realistic 16 px residual edge sliver (Peak=79):
        // Relative area drop (43 px -> 16 px < 52%) triggers brake in 2 frames, survives >900 ms IR expiry without phantom pulse, and releases in 1 frame!
        Assert.False(decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(sideLeverAreaPx: 16), 320, 240, phase, t += 25_000).SideLeverActive);
        var aDown = decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(sideLeverAreaPx: 16), 320, 240, phase, t += 25_000);
        Assert.True(aDown.SideLeverActive);
        Assert.True(aDown.SideLeverChanged);

        // Expire IR (> HoldBridgeUs)
        var expired = decoder.CheckFresh(t += 1_000_000);
        Assert.False(expired.ReferenceLocked);

        // Re-lock for 5 frames while A is still physically down (16 px sliver) -> SideLeverActive remains true with ZERO extra SideLeverChanged pulse!
        for (var i = 0; i < 5; i++)
        {
            var relocked = decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(sideLeverAreaPx: 16), 320, 240, phase, t += 25_000);
            Assert.True(relocked.ReferenceLocked);
            Assert.True(relocked.SideLeverActive);
            Assert.False(relocked.SideLeverChanged);
        }

        // Flip A back up (43 px) -> 1-frame instant brake release!
        var aReleased = decoder.UpdateFromClusters(BuildRealHardwareClusterFrame(sideLeverAreaPx: 43), 320, 240, phase, t += 25_000);
        Assert.False(aReleased.SideLeverActive);
        Assert.True(aReleased.SideLeverChanged);
    }

    [Fact]
    public void ThreeControllerForwardSaggedPlaneAdaptsPureRollShiftAndSupportsInvertedKey()
    {
        var baseCal = new AuxTiltCalibration(
            new Vector3(0.9706799f, 0.1057637f, 0.0101066f),
            new Vector3(0.8742926f, -0.4343812f, 0.0419743f),
            new Vector3(0.8658665f, -0.0043829f, -0.4510776f),
            new Vector3(0.8810417f, 0.0142533f, 0.4581713f),
            new Vector3(0.8653362f, 0.4563238f, 0.0635224f),
            brakeDeadzone: 0.40, fullBrakeDeadzone: 0.05, forwardOvertravelDegrees: 15, lateralOvertravelDegrees: 20, filterBrakeOnset: true);

        var tracker = AuxTiltTracker.CreateForDriving(baseCal);
        var gesture = ShiftGesture.CreateForDriving();

        // Aged Plane cardboard naturally sagging 31° FORWARD at rest (g.Y = -0.51 < 0, standard Face A where +Z = Right):
        // Old AdaptToRest mistook forward sag for a 180° key flip; new sag-tolerant frame keeps +Z = Right (+Shift) and gentle ~11° tilt shifts cleanly!
        var forwardSaggedRest = Vector3.Normalize(new Vector3(0.85f, -0.51f, 0.02f));
        var resumed = tracker.ResumeForDriving(new StationaryReference(forwardSaggedRest, Vector3.Zero, 1_000_000, 10), invertLateral: false);
        Assert.True(resumed.Valid);
        Assert.Equal(0.0, resumed.Position.Brake, 4);
        Assert.Equal(0.0, resumed.Position.Shift, 4);

        long auxTime = 1_000_000;
        byte auxTimer = 10;
        // Re-arm ShiftGesture at neutral (~80 ms)
        for (var i = 0; i < 3; i++)
        {
            auxTime += 35_000;
            auxTimer += 7;
            var n = tracker.Update(forwardSaggedRest, Vector3.Zero, auxTime, auxTimer);
            Assert.Null(gesture.Update(n.Position.Shift, n.SourceUs, n.Valid));
        }

        // Gentle ~12° Right roll (+Z = +0.23) while still sagging forward -> fires ShiftDirection.Up!
        var gentleRight = Vector3.Normalize(new Vector3(0.83f, -0.50f, +0.23f));
        ShiftDirection? firedUp = null;
        for (var step = 0; step < 9; step++)
        {
            auxTime += 35_000;
            auxTimer += 7;
            var trk = tracker.Update(gentleRight, Vector3.Zero, auxTime, auxTimer);
            firedUp ??= gesture.Update(trk.Position.Shift, trk.SourceUs, trk.Valid);
        }
        Assert.Equal(ShiftDirection.Up, firedUp);

        // Return to sagged rest, then verify asymmetric ~7° gentle Left roll (-Z = -0.14) ALSO fires ShiftDirection.Down!
        for (var i = 0; i < 6; i++)
        {
            auxTime += 35_000;
            auxTimer += 7;
            var n = tracker.Update(forwardSaggedRest, Vector3.Zero, auxTime, auxTimer);
            gesture.Update(n.Position.Shift, n.SourceUs, n.Valid);
        }
        var gentleLeft = Vector3.Normalize(new Vector3(0.84f, -0.51f, -0.14f));
        ShiftDirection? firedDown = null;
        for (var step = 0; step < 9; step++)
        {
            auxTime += 35_000;
            auxTimer += 7;
            var trk = tracker.Update(gentleLeft, Vector3.Zero, auxTime, auxTimer);
            firedDown ??= gesture.Update(trk.Position.Shift, trk.SourceUs, trk.Valid);
        }
        Assert.Equal(ShiftDirection.Down, firedDown);

        // Also verify invertLateral = true cleanly swaps direction when key is inserted 180° flipped (-Z = physical Right)
        Assert.True(tracker.ResumeForDriving(new StationaryReference(forwardSaggedRest, Vector3.Zero, auxTime += 50_000, auxTimer += 10), invertLateral: true).Valid);
        var flippedRight = Vector3.Normalize(new Vector3(0.83f, -0.50f, -0.23f));
        Assert.True(tracker.Calibration.TryPosition(flippedRight, out var invPos) && invPos.Shift > 0.45);

        // Verify default profile in 3-controller mode uses Left Side Lever A for instant 100% Brake (ignoring Plane forward tilt)
        // and maps Right Pull B to Button 11 (engine ignition/shutoff pulse)
        var agg = DrivingControllerAggregator.CreateForDriving();
        var gate = OutputSafetyGate.CreateForDriving();
        const long t0 = 5_000_000;
        var w = new WheelTracking(true, 0, 0, 0, t0, "centered");
        var p = new PedalTracking(true, 0, 0, t0, "released");
        var a = new AuxTracking(true, new(25, 0, 0.9, 0), t0, "forward-pushed");
        var carRest = new CarMechanismFrameState(t0, true, "Locked", 0, false, false, false, false, 0, false, false, 3, KnobStep.None, 0, false, false, 0, KnobStep.None, 0, 43);

        gate.Accept(agg.BuildSnapshot(t0, w, 0, t0, p, 0, t0, a, null, 0, t0, carRest, false).Snapshot, t0);
        Assert.True(agg.TryArm(w, p, a, carRest, t0).Ok);
        // Initial neutral armed snapshot clears OutputSafetyGate faulted state
        gate.Accept(agg.BuildSnapshot(t0 + 5_000, w with { SourceUs = t0 + 5_000 }, 0, t0 + 5_000, p with { SourceUs = t0 + 5_000 }, 0, t0 + 5_000, a with { SourceUs = t0 + 5_000 }, null, 0, t0 + 5_000, carRest with { SourceUs = t0 + 5_000 }, false).Snapshot, t0 + 5_000);
        gate.Tick(t0 + 5_000);

        gate.Accept(agg.BuildSnapshot(t0 + 10_000, w with { SourceUs = t0 + 10_000 }, 0, t0 + 10_000, p with { Throttle = 0.7, SourceUs = t0 + 10_000 }, 0, t0 + 10_000, a with { SourceUs = t0 + 10_000 }, null, 0, t0 + 10_000, carRest with { SourceUs = t0 + 10_000 }, false).Snapshot, t0 + 10_000);
        var cruising = gate.Tick(t0 + 10_000);
        Assert.Equal(0.0, cruising.Brake, 5);
        Assert.Equal(0.7, cruising.Throttle, 5);

        // Flip A down -> instant 100% Brake + Throttle cut to 0; pull B -> Button 11 ignition pulse!
        var carBrakeAndIgnition = carRest with { SourceUs = t0 + 20_000, SideLeverActive = true, SideLeverChanged = true, PullActive = true, PullPulse = true, PullPosition = 0.9 };
        gate.Accept(agg.BuildSnapshot(t0 + 20_000, w with { SourceUs = t0 + 20_000 }, 0, t0 + 20_000, p with { Throttle = 0.7, SourceUs = t0 + 20_000 }, 0, t0 + 20_000, a with { SourceUs = t0 + 20_000 }, null, 0, t0 + 20_000, carBrakeAndIgnition, true).Snapshot, t0 + 20_000);
        var braked = gate.Tick(t0 + 20_000);
        Assert.Equal(1.0, braked.Brake, 5);
        Assert.Equal(0.0, braked.Throttle, 5);
        Assert.NotEqual(0u, braked.Buttons & (1u << 10)); // Button 11 = Engine Ignition/Shutoff!
    }

    [Fact]
    public void AggregatorSupportsBothThreeAndTwoControllerModesAndExtendedButtons()
    {
        var profile = ControllerMappingProfile.CreateDefaultEts2();
        profile.SetupMode = ControllerSetupMode.ThreeController;
        profile.Transmission = Ets2TransmissionOption.RealAutomatic; // Test retained 3-controller Plane shift mode
        // Swap wheel.key.ZR (B12) and wheel.key.Plus (B32) to verify custom 32nd button Hold pipeline
        var zrIdx = profile.Bindings.FindIndex(b => b.ActionId == "wheel.key.ZR");
        var plusIdx = profile.Bindings.FindIndex(b => b.ActionId == "wheel.key.Plus");
        profile.Bindings[plusIdx] = profile.Bindings[plusIdx] with { VJoyButton = 12 };
        profile.Bindings[zrIdx] = profile.Bindings[zrIdx] with { VJoyButton = 32, Behavior = ButtonBindBehavior.Hold };

        var agg = new DrivingControllerAggregator(profile);
        var gate = new OutputSafetyGate();
        const long now = 2_000_000;

        var wheelNeutral = new WheelTracking(true, 0, 0, 0, now, "centered");
        var pedalNeutral = new PedalTracking(true, 0, 0, now, "released");
        var auxNeutral = new AuxTracking(true, new(0, 0, 0, 0), now, "released");
        var carLocked = new CarMechanismFrameState(now, true, "Locked", 0, false, false, false, false,
            0, false, false, 0, KnobStep.None, 0, false, false, 0, KnobStep.None, 5, 60);

        // 1. Disarmed initial snapshot clears gate
        var init = agg.BuildSnapshot(now, wheelNeutral, 0, now, pedalNeutral, 0, now, auxNeutral, null, 0, now, carLocked, false);
        Assert.True(gate.Accept(init.Snapshot, now));
        Assert.Equal("disarmed", gate.Status);

        // 2. 3-controller mode requires Aux; fails to arm if Aux missing
        Assert.False(agg.TryArm(wheelNeutral, pedalNeutral, null, carLocked, now).Ok);
        Assert.True(agg.TryArm(wheelNeutral, pedalNeutral, auxNeutral, carLocked, now).Ok);

        var armed3 = agg.BuildSnapshot(now + 10_000,
            wheelNeutral with { Steering = 0.25, SourceUs = now + 10_000 },
            DrivingControllerAggregator.RightButtonR | DrivingControllerAggregator.RightButtonZR, now + 10_000,
            pedalNeutral with { Throttle = 0.60, SourceUs = now + 10_000 }, 0, now + 10_000,
            auxNeutral with { SourceUs = now + 10_000 }, ShiftDirection.Up, 0, now + 10_000,
            carLocked with { SourceUs = now + 10_000, LeftPaddlePulse = true }, true);

        // Verify JSON serialization preserves BrakeSourceRequired and 32nd button
        var roundTrip = JsonSerializer.Deserialize<ControlSnapshot>(JsonSerializer.Serialize(armed3.Snapshot))!;
        Assert.True(gate.Accept(roundTrip, now + 10_000));
        // Neutral arm handshake first, then active values:
        agg.Disarm();
        var d1 = agg.BuildSnapshot(now + 20_000, wheelNeutral with { SourceUs = now + 20_000 }, 0, now + 20_000,
            pedalNeutral with { SourceUs = now + 20_000 }, 0, now + 20_000, auxNeutral with { SourceUs = now + 20_000 }, null, 0, now + 20_000, carLocked, false);
        gate.Accept(d1.Snapshot, now + 20_000);
        agg.TryArm(wheelNeutral with { SourceUs = now + 20_000 }, pedalNeutral with { SourceUs = now + 20_000 }, auxNeutral with { SourceUs = now + 20_000 }, carLocked, now + 20_000);
        var aNeutral = agg.BuildSnapshot(now + 25_000, wheelNeutral with { SourceUs = now + 25_000 }, 0, now + 25_000,
            pedalNeutral with { SourceUs = now + 25_000 }, 0, now + 25_000, auxNeutral with { SourceUs = now + 25_000 }, null, 0, now + 25_000, carLocked, false);
        gate.Accept(aNeutral.Snapshot, now + 25_000);
        Assert.Equal("armed", gate.Tick(now + 25_000).Buttons == 0 ? gate.Status : "");

        var drive3 = agg.BuildSnapshot(now + 30_000,
            wheelNeutral with { Steering = 0.4, SourceUs = now + 30_000 },
            DrivingControllerAggregator.RightButtonR | DrivingControllerAggregator.RightButtonZR, now + 30_000,
            pedalNeutral with { Throttle = 0.5, SourceUs = now + 30_000 }, 0, now + 30_000,
            auxNeutral with { SourceUs = now + 30_000 }, ShiftDirection.Up, 0, now + 30_000,
            carLocked with { SourceUs = now + 30_000, LeftPaddlePulse = true }, true);
        gate.Accept(drive3.Snapshot, now + 30_000);
        var out3 = gate.Tick(now + 30_000);
        Assert.Equal(0.4, out3.Steering, 5);
        Assert.Equal(0.5, out3.Throttle, 5);
        // Button 1 (R), Button 2 (LeftPaddle pulse), Button 7 (Shift Up pulse), Button 32 (ZR)
        Assert.NotEqual(0u, out3.Buttons & 1u);
        Assert.NotEqual(0u, out3.Buttons & (1u << 1));
        Assert.NotEqual(0u, out3.Buttons & (1u << 6));
        Assert.NotEqual(0u, out3.Buttons & (1u << 31));

        // 3. Switch to 2-Controller Mode (no Aux!) with CarPullAnalog brake + KeyboardOrButton brake
        agg.Disarm();
        profile.SetupMode = ControllerSetupMode.TwoController;
        profile.TwoControllerBrake = TwoControllerBrakeMode.CarPullAnalog;
        agg.UpdateProfile(profile);

        var t2 = now + 40_000;
        gate.Accept(agg.BuildSnapshot(t2, wheelNeutral with { SourceUs = t2 }, 0, t2, pedalNeutral with { SourceUs = t2 }, 0, t2, null, null, 0, 0, carLocked with { SourceUs = t2 }, false).Snapshot, t2);
        Assert.True(agg.TryArm(wheelNeutral with { SourceUs = t2 }, pedalNeutral with { SourceUs = t2 }, null, carLocked with { SourceUs = t2 }, t2).Ok);
        gate.Accept(agg.BuildSnapshot(t2 + 5_000, wheelNeutral with { SourceUs = t2 + 5_000 }, 0, t2 + 5_000, pedalNeutral with { SourceUs = t2 + 5_000 }, 0, t2 + 5_000, null, null, 0, 0, carLocked with { SourceUs = t2 + 5_000 }, false).Snapshot, t2 + 5_000);
        gate.Tick(t2 + 5_000);

        var pullBrakeSnap = agg.BuildSnapshot(t2 + 10_000,
            wheelNeutral with { SourceUs = t2 + 10_000 }, 0, t2 + 10_000,
            pedalNeutral with { Throttle = 0.8, SourceUs = t2 + 10_000 }, 0, t2 + 10_000,
            null, null, 0, 0,
            carLocked with { SourceUs = t2 + 10_000, PullPosition = 0.75, PullActive = true }, false);
        gate.Accept(pullBrakeSnap.Snapshot, t2 + 10_000);
        var out2Pull = gate.Tick(t2 + 10_000);
        Assert.Equal(0.75, out2Pull.Brake, 5);
        Assert.Equal(0.0, out2Pull.Throttle, 5); // Brake overrides throttle!

        // Keyboard brake mode (BrakeSourceRequired = false)
        agg.Disarm();
        profile.TwoControllerBrake = TwoControllerBrakeMode.KeyboardOrButton;
        agg.UpdateProfile(profile);
        var t3 = t2 + 20_000;
        gate.Accept(agg.BuildSnapshot(t3, wheelNeutral with { SourceUs = t3 }, 0, t3, pedalNeutral with { SourceUs = t3 }, 0, t3, null, null, 0, 0, carLocked, false).Snapshot, t3);
        Assert.True(agg.TryArm(wheelNeutral with { SourceUs = t3 }, pedalNeutral with { SourceUs = t3 }, null, carLocked, t3).Ok);
        gate.Accept(agg.BuildSnapshot(t3 + 5_000, wheelNeutral with { SourceUs = t3 + 5_000 }, 0, t3 + 5_000, pedalNeutral with { SourceUs = t3 + 5_000 }, 0, t3 + 5_000, null, null, 0, 0, carLocked, false).Snapshot, t3 + 5_000);
        gate.Tick(t3 + 5_000);
        Assert.Equal("armed", gate.Status);
        var kbSnap = agg.BuildSnapshot(t3 + 10_000, wheelNeutral with { SourceUs = t3 + 10_000 }, 0, t3 + 10_000,
            pedalNeutral with { Throttle = 0.65, SourceUs = t3 + 10_000 }, 0, t3 + 10_000, null, null, 0, 0, carLocked, false);
        Assert.False(kbSnap.Snapshot.BrakeSourceRequired);
        gate.Accept(kbSnap.Snapshot, t3 + 10_000);
        Assert.Equal(0.65, gate.Tick(t3 + 10_000).Throttle, 5);
    }

    [Fact]
    public void Full32ButtonCockpitPlaneTriggerAndThumbstickDirectionsWorkEndToEnd()
    {
        var profile = ControllerMappingProfile.CreateDefaultEts2();
        Assert.Empty(profile.FindConflicts());
        Assert.Equal(Ets2TransmissionOption.SimpleAutomatic, profile.Transmission);
        Assert.True(profile.SimpleAutoHoldToReverse);

        var assignedButtons = profile.Bindings.Where(b => b.VJoyButton > 0).Select(b => b.VJoyButton).OrderBy(x => x).ToArray();
        Assert.Equal(Enumerable.Range(1, 32).ToArray(), assignedButtons);

        // 1. Verify PlaneTriggerDecoder self-calibrates on 320x240 T-reference + Trigger bar and fires liftaxle pulse
        var planeSettings = IrSettings.PlaneClustering320x240();
        planeSettings.Validate();
        Assert.Equal(IrCaptureMode.Clustering, planeSettings.Mode);

        static IrBlob[] BuildPlaneClusters(double triggerY = 44.0) =>
        [
            new(0, 160.0, 118.0, 95, 145, 155, 110, 165, 126, false),
            new(1, 160.0, 136.0, 110, 140, 146, 132, 174, 140, false),
            new(2, 161.0, triggerY, 82, 118, 148, (int)Math.Max(0, triggerY - 4), 174, (int)(triggerY + 4), triggerY <= 4.0)
        ];

        var trigDecoder = new PlaneTriggerDecoder();
        long t = 1_000_000;
        for (var i = 0; i < 3; i++)
        {
            var rest = trigDecoder.UpdateFromClusters(BuildPlaneClusters(44.0), t += 45_000);
            Assert.True(rest.ReferenceLocked);
            Assert.False(rest.TriggerActive);
        }

        // Pull trigger (shifts Y from 44 -> 18 px, 2-frame debounce -> TriggerPulse!)
        Assert.False(trigDecoder.UpdateFromClusters(BuildPlaneClusters(18.0), t += 45_000).TriggerPulse);
        var pulled = trigDecoder.UpdateFromClusters(BuildPlaneClusters(18.0), t += 45_000);
        Assert.True(pulled.TriggerActive);
        Assert.True(pulled.TriggerPulse);

        // Release trigger (Y back to 44 px -> 1-frame release)
        var released = trigDecoder.UpdateFromClusters(BuildPlaneClusters(44.0), t += 45_000);
        Assert.False(released.TriggerActive);

        // 2. Verify Aggregator + OutputSafetyGate across Plane trigger (B15), Aux face buttons (B16..B22), Aux stick (B23..B27), Wheel face (B28..B32), Pedal Minus (B4)
        var agg = DrivingControllerAggregator.CreateForDriving(profile);
        var gate = OutputSafetyGate.CreateForDriving();
        var w = new WheelTracking(true, 0, 0, 0, t, "centered");
        var p = new PedalTracking(true, 0, 0, t, "released");
        var a = new AuxTracking(true, new(0, 0, 0, 0), t, "released");
        var c = new CarMechanismFrameState(t, true, "Locked", 0, false, false, false, false, 0, false, false, 0, KnobStep.None, 0, false, false, 0, KnobStep.None, 0, 43);
        var centerStick = new JoyStickState(2048, 2048);

        // Disarmed + neutral arm in SimpleAutomatic 3-controller mode SUCCEEDS even when aux IMU is null (no Plane calibration needed!)
        gate.Accept(agg.BuildSnapshot(t, w, 0, t, p, 0, t, null, null, 0, t, c, false, centerStick, centerStick, centerStick, released, false).Snapshot, t);
        Assert.True(agg.TryArm(w, p, null, c, t).Ok);
        t += 10_000;
        gate.Accept(agg.BuildSnapshot(t, w with { SourceUs = t }, 0, t, p with { SourceUs = t }, 0, t, a with { SourceUs = t }, ShiftDirection.Up, 0, t, c with { SourceUs = t }, false, centerStick, centerStick, centerStick, released with { SourceUs = t }, false).Snapshot, t);
        // In SimpleAutomatic mode, stray Plane ShiftDirection.Up (B7) is suppressed!
        Assert.Equal(0u, gate.Tick(t).Buttons);

        // Press Plane trigger (B15), Aux B (B16 parkingbrake), Aux A (B17 activate Hold), Aux Stick Left (B23 lookleft Hold), Wheel X (B28 airhorn Hold), Pedal Minus (B4 beacon)
        t += 10_000;
        var activeSnap = agg.BuildSnapshot(
            t,
            w with { SourceUs = t }, DrivingControllerAggregator.RightButtonX, t,
            p with { SourceUs = t }, DrivingControllerAggregator.LeftButtonMinus, t,
            null, null, DrivingControllerAggregator.RightButtonB | DrivingControllerAggregator.RightButtonA, t,
            c with { SourceUs = t }, false,
            centerStick, centerStick, new JoyStickState(1100, 2048),
            pulled with { SourceUs = t }, true);
        gate.Accept(activeSnap.Snapshot, t);
        var outBits = gate.Tick(t).Buttons;

        Assert.NotEqual(0u, outBits & (1u << 3));  // B4: pedal.key.Minus (beacon)
        Assert.NotEqual(0u, outBits & (1u << 14)); // B15: aux.plane.trigger (liftaxle)
        Assert.NotEqual(0u, outBits & (1u << 15)); // B16: aux.key.B (parkingbrake)
        Assert.NotEqual(0u, outBits & (1u << 16)); // B17: aux.key.A (activate)
        Assert.NotEqual(0u, outBits & (1u << 22)); // B23: aux.stick.left (lookleft)
        Assert.NotEqual(0u, outBits & (1u << 27)); // B28: wheel.key.X (airhorn)

        // 3. Verify holding Left Side Lever A in SimpleAutomatic brakes at 100%, emits auto-reverse dip at 1.30s, then holds 100% reverse!
        var holdStart = t + 20_000;
        var cHold = c with { SourceUs = holdStart, SideLeverActive = true };
        var snapBrake = agg.BuildSnapshot(holdStart, w with { SourceUs = holdStart }, 0, holdStart, p with { SourceUs = holdStart }, 0, holdStart, null, null, 0, holdStart, cHold, false).Snapshot;
        Assert.Equal(1.0, snapBrake.Brake, 5);

        var tDip = holdStart + 1_300_000;
        var snapDip = agg.BuildSnapshot(tDip, w with { SourceUs = tDip }, 0, tDip, p with { SourceUs = tDip }, 0, tDip, null, null, 0, tDip, cHold with { SourceUs = tDip }, false).Snapshot;
        Assert.Equal(0.0, snapDip.Brake, 5);

        var tReverse = holdStart + 1_500_000;
        var snapRev = agg.BuildSnapshot(tReverse, w with { SourceUs = tReverse }, 0, tReverse, p with { SourceUs = tReverse }, 0, tReverse, null, null, 0, tReverse, cHold with { SourceUs = tReverse }, false).Snapshot;
        Assert.Equal(1.0, snapRev.Brake, 5);
    }

    [Fact]
    public void BilingualActionCatalogReadinessConflictsAndProfileUiLanguageRoundTrip()
    {
        var profile = ControllerMappingProfile.CreateDefaultEts2();
        Assert.Equal(33, profile.Bindings.Count);

        // Every default binding has non-empty, distinct Chinese & English names and ETS2 descriptions
        foreach (var b in profile.Bindings)
        {
            var txt = ControllerMappingProfile.GetActionText(b.ActionId);
            Assert.False(string.IsNullOrWhiteSpace(txt.ZhName), $"Missing ZhName for {b.ActionId}");
            Assert.False(string.IsNullOrWhiteSpace(txt.EnName), $"Missing EnName for {b.ActionId}");
            Assert.False(string.IsNullOrWhiteSpace(txt.ZhFunction), $"Missing ZhFunction for {b.ActionId}");
            Assert.False(string.IsNullOrWhiteSpace(txt.EnFunction), $"Missing EnFunction for {b.ActionId}");
            Assert.NotEqual(txt.ZhName, txt.EnName);
            Assert.NotEqual(txt.ZhFunction, txt.EnFunction);
        }

        // Conflict formatting supports both Chinese and English
        profile.Bindings[2] = profile.Bindings[2] with { VJoyButton = 1 }; // collide with wheel.key.R (B1)
        var zhConflicts = profile.FindConflicts(english: false);
        var enConflicts = profile.FindConflicts(english: true);
        Assert.Single(zhConflicts);
        Assert.Single(enConflicts);
        Assert.Contains("同时被分配给", zhConflicts[0]);
        Assert.Contains("vJoy Button 1 is assigned to multiple actions", enConflicts[0]);
        Assert.Contains("Car Key Top Button (R)", enConflicts[0]);

        // English readiness & arming messages
        var agg = DrivingControllerAggregator.CreateForDriving(profile);
        var missingWheelEn = agg.CheckReadiness(default, default, null, CarMechanismFrameState.Empty(), 1_000_000, requireNeutral: true, english: true);
        Assert.False(missingWheelEn.Ready);
        Assert.Contains("Connect Right Joy-Con as 'wheel'", missingWheelEn.Reason);

        var wOk = new WheelTracking(true, 0, 0, 0, 1_000_000, "centered");
        var pOk = new PedalTracking(true, 0, 0, 1_000_000, "released");
        var cOk = new CarMechanismFrameState(1_000_000, true, "Locked", 0, false, false, false, false, 0, false, false, 0, KnobStep.None, 0, false, false, 0, KnobStep.None, 0, 43);
        var readyEn = agg.CheckReadiness(wOk, pOk, null, cOk, 1_000_000, requireNeutral: true, english: true);
        Assert.True(readyEn.Ready);
        Assert.Contains("3-Controller Ready", readyEn.Reason);

        var armEn = agg.TryArm(wOk, pOk, null, cOk, 1_000_000, english: true);
        Assert.True(armEn.Ok);
        Assert.Contains("Armed", armEn.Message);

        // UiLanguage persists cleanly across JSON save/load
        var tmpFile = Path.Combine(Path.GetTempPath(), $"labo-lang-test-{Guid.NewGuid():N}.json");
        try
        {
            profile.UiLanguage = "en";
            profile.Save(tmpFile);
            var reloaded = ControllerMappingProfile.LoadOrDefault(tmpFile);
            Assert.Equal("en", reloaded.UiLanguage);
        }
        finally
        {
            if (File.Exists(tmpFile)) File.Delete(tmpFile);
        }
    }
}
