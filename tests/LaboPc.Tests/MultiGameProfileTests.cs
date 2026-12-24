using System.Numerics;
using System.Text;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.Output;
using Xunit;

namespace LaboPc.Tests;

public sealed class MultiGameProfileTests
{
    [Fact]
    public void Ets2DefaultPresetRemainsFrozenAndZeroRegression()
    {
        var ets2 = ControllerMappingProfile.CreateDefaultEts2();
        Assert.Equal("ets2", ets2.ProfileId);
        Assert.Equal(OutputBackendKind.VJoy, ets2.OutputBackend);
        Assert.Equal(GameIntegrationKind.Ets2, ets2.GameIntegration);
        Assert.Equal(900.0, ets2.SteeringRangeDegrees);
        Assert.Equal(1.0, ets2.SteeringGamma);
        Assert.True(ets2.BrakeCutsThrottle);
        Assert.True(ets2.SimpleAutoHoldToReverse);
        Assert.Equal(Ets2TransmissionOption.SimpleAutomatic, ets2.Transmission);
        Assert.Equal(TwoControllerBrakeMode.CarSideLeverHold, ets2.TwoControllerBrake);
        Assert.Empty(ets2.FindConflicts());
        Assert.Equal(Enumerable.Range(1, 32).ToArray(),
            ets2.Bindings.Where(b => b.VJoyButton > 0).Select(b => b.VJoyButton).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void LegacyVersion1Ets2MappingMigratesCleanlyViaGameProfileStore()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"labo-store-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tmpRoot);
            var legacyJson = """
            {
              "Version": 1,
              "UiLanguage": "en",
              "SetupMode": "TwoController",
              "TwoControllerBrake": "CarPullAnalog",
              "Transmission": "RealAutomatic",
              "SimpleAutoHoldToReverse": false,
              "Bindings": [
                {
                  "ActionId": "wheel.key.R",
                  "DisplayName": "汽车钥匙 顶部键 (R)",
                  "Ets2Function": "Custom Horn",
                  "VJoyButton": 7,
                  "Behavior": "Hold"
                }
              ]
            }
            """;
            File.WriteAllText(Path.Combine(tmpRoot, "ets2-mapping.json"), legacyJson, new UTF8Encoding(false));

            var store = new GameProfileStore(tmpRoot);
            var settings = store.LoadAppSettings();
            Assert.Equal("ets2", settings.ActiveProfileId);
            Assert.Equal("en", settings.UiLanguage);

            var loaded = store.LoadProfile("ets2");
            Assert.Equal(2, loaded.Version);
            Assert.Equal("ets2", loaded.ProfileId);
            Assert.Equal(OutputBackendKind.VJoy, loaded.OutputBackend);
            Assert.Equal(GameIntegrationKind.Ets2, loaded.GameIntegration);
            Assert.Equal(900.0, loaded.SteeringRangeDegrees);
            Assert.Equal(1.0, loaded.SteeringGamma);
            Assert.True(loaded.BrakeCutsThrottle);
            Assert.Equal(ControllerSetupMode.TwoController, loaded.SetupMode);
            Assert.Equal(TwoControllerBrakeMode.CarPullAnalog, loaded.TwoControllerBrake);
            Assert.Equal(Ets2TransmissionOption.RealAutomatic, loaded.Transmission);
            Assert.Equal(7, loaded.Bindings.Single(b => b.ActionId == "wheel.key.R").VJoyButton);
            Assert.True(File.Exists(store.UserProfilePath("ets2")));

            // Save custom profile and confirm it appears in catalog
            var custom = ControllerMappingProfile.CreateDefaultForzaHorizon6Xbox();
            custom.ProfileId = "my-fh6-drift";
            custom.ProfileName = "My FH6 Drift";
            store.SaveProfile(custom);
            var catalog = store.ListProfiles(english: true);
            Assert.Contains(catalog, c => c.Id == "my-fh6-drift" && !c.IsBuiltIn && c.OutputBackend == OutputBackendKind.Xbox360);
            Assert.True(store.DeleteCustomProfile("my-fh6-drift"));
            Assert.False(store.DeleteCustomProfile("ets2"));
        }
        finally
        {
            if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true);
        }
    }

    [Fact]
    public void WheelAngleTrackerSupportsLiveTotalRangeChangeWithoutLosingCenter()
    {
        var tracker = WheelAngleTracker.CreateForDriving(900);
        long t = 1_000_000;
        var g0 = new Vector3(0, 1, 0);
        Assert.True(tracker.CenterAt(g0, t, 0, 1).Valid);
        Assert.Equal(900, tracker.TotalRangeDegrees);

        // Rotate +90° (phase = 90° -> gravity along +Z)
        var g90 = new Vector3(0, 0, 1);
        for (var i = 1; i <= 10; i++)
        {
            var frac = i / 10.0;
            var rad = frac * Math.PI / 2.0;
            var g = new Vector3(0, (float)Math.Cos(rad), (float)Math.Sin(rad));
            t += 15_000;
            tracker.Update(g, t, -600, (byte)(1 + i * 3));
        }
        var at900 = tracker.Current;
        Assert.True(at900.Valid);
        Assert.InRange(at900.RelativeDegrees, 85, 95);
        Assert.InRange(at900.Steering, 0.17, 0.22); // ~90/450 = 0.20

        // Switch live to 360° -> halfRange=180°, steering jumps to ~0.50 without recentering!
        tracker.SetTotalRangeDegrees(360);
        var at360 = tracker.Current;
        Assert.True(at360.Valid);
        Assert.Equal(360, tracker.TotalRangeDegrees);
        Assert.Equal(at900.RelativeDegrees, at360.RelativeDegrees, 6);
        Assert.InRange(at360.Steering, 0.46, 0.54);
    }

    [Fact]
    public void SteeringCurveIsIdentityAtOneAndSmoothSymmetricAboveOne()
    {
        Assert.Equal(0.5, DrivingControllerAggregator.ApplySteeringCurve(0.5, 1.0), 6);
        Assert.Equal(-0.5, DrivingControllerAggregator.ApplySteeringCurve(-0.5, 1.0), 6);
        Assert.Equal(0.0, DrivingControllerAggregator.ApplySteeringCurve(0.0, 1.35), 6);
        Assert.Equal(1.0, DrivingControllerAggregator.ApplySteeringCurve(1.0, 1.35), 6);
        Assert.Equal(-1.0, DrivingControllerAggregator.ApplySteeringCurve(-1.0, 1.35), 6);

        var pos = DrivingControllerAggregator.ApplySteeringCurve(0.5, 1.35);
        var neg = DrivingControllerAggregator.ApplySteeringCurve(-0.5, 1.35);
        Assert.True(pos is > 0.35 and < 0.42);
        Assert.Equal(-pos, neg, 6);
    }

    [Fact]
    public void SteeringAntiDeadzoneLiftsSmallInputsButKeepsCenterAndFullLock()
    {
        Assert.Equal(0.0, DrivingControllerAggregator.ApplySteeringCurve(0.0, 1.0, 0.08));
        Assert.Equal(0.08 + 0.92 * 0.001, DrivingControllerAggregator.ApplySteeringCurve(0.001, 1.0, 0.08), 6);
        Assert.Equal(1.0, DrivingControllerAggregator.ApplySteeringCurve(1.0, 1.0, 0.08), 6);
        Assert.Equal(1.0, DrivingControllerAggregator.ApplySteeringCurve(5.0, 1.0, 0.08), 6);
        Assert.Equal(-0.54, DrivingControllerAggregator.ApplySteeringCurve(-0.5, 1.0, 0.08), 6);
        Assert.Equal(-DrivingControllerAggregator.ApplySteeringCurve(0.3, 1.15, 0.12),
            DrivingControllerAggregator.ApplySteeringCurve(-0.3, 1.15, 0.12), 6);
        // Out-of-range anti-deadzone is clamped to 0.30
        Assert.Equal(0.30 + 0.70 * 0.5, DrivingControllerAggregator.ApplySteeringCurve(0.5, 1.0, 0.9), 6);
    }

    [Fact]
    public void AntiDeadzoneOnlyAppliesToXboxBackendAndLoadsSafely()
    {
        Assert.Equal(0.0, ControllerMappingProfile.CreateDefaultForzaHorizon6VJoy().SteeringAntiDeadzone);
        Assert.Equal(0.0, ControllerMappingProfile.CreateDefaultEts2().SteeringAntiDeadzone);

        var tmp = Path.Combine(Path.GetTempPath(), $"labo-adz-{Guid.NewGuid():N}.json");
        try
        {
            var p = ControllerMappingProfile.CreateDefaultForzaHorizon6Xbox();
            p.SteeringAntiDeadzone = 0.9;
            File.WriteAllText(tmp, JsonSerializer.Serialize(p), new UTF8Encoding(false));
            Assert.Equal(0.30, ControllerMappingProfile.LoadOrDefault(tmp, "fh6-xbox").SteeringAntiDeadzone, 6);

            var json = File.ReadAllText(tmp).Replace("\"SteeringAntiDeadzone\":0.9,", "");
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            Assert.Equal(0.0, ControllerMappingProfile.LoadOrDefault(tmp, "fh6-xbox").SteeringAntiDeadzone);
        }
        finally { File.Delete(tmp); }

        var vjoy = ControllerMappingProfile.CreateDefaultForzaHorizon6VJoy();
        Assert.Equal(270.0, vjoy.SteeringRangeDegrees);
        Assert.Equal(1.55, vjoy.SteeringGamma);
        Assert.True(vjoy.SoftOverRotateReturn);
        vjoy.SteeringAntiDeadzone = 0.2;
        Assert.Equal(DrivingControllerAggregator.ApplySteeringCurve(0.1, 1.55), DrivingControllerAggregator.EffectiveSteering(vjoy, 0.1), 6);
        var xbox = ControllerMappingProfile.CreateDefaultForzaHorizon6Xbox();
        Assert.Equal(0.08 + 0.92 * 0.1, DrivingControllerAggregator.EffectiveSteering(xbox, 0.1), 6);
    }

    [Fact]
    public void SoftOverRotateReturnEliminatesDeadReturnTravelWithoutShiftingPhysicalAngleOrCenter()
    {
        var profile = ControllerMappingProfile.CreateDefaultForzaHorizon6VJoy();
        profile.SteeringRangeDegrees = 360.0; // halfRange = 180°
        profile.SteeringGamma = 1.0;
        profile.SoftOverRotateReturn = true;
        var agg = DrivingControllerAggregator.CreateForDriving(profile);
        long t = 1_000_000;
        var p = new PedalTracking(true, 0, 0, t, "released");
        var c = new CarMechanismFrameState(t, true, "Locked", 0, false, false, false, false, 0, false, false, 0, KnobStep.None, 0, false, false, 0, KnobStep.None, 0, 80);

        WheelTracking WheelAt(double relDeg, long ts) =>
            new(true, ((relDeg % 360.0) + 360.0) % 360.0, relDeg, Math.Clamp(relDeg / 180.0, -1.0, 1.0), ts, "centered");

        Assert.True(agg.TryArm(WheelAt(0, t), p, null, c, t).Ok);

        // Turn past +180° full lock up to +240° (+60° over-rotation).
        foreach (var deg in new[] { 60.0, 120.0, 180.0, 210.0, 240.0 })
        {
            t += 15_000;
            var snap = agg.BuildSnapshot(t, WheelAt(deg, t), 0, t, p with { SourceUs = t }, 0, t, null, null, 0, t, c with { SourceUs = t }, false).Snapshot;
            if (deg >= 180.0) Assert.Equal(1.0, snap.Steering, 5);
        }

        // Counter-steer from +240° back to +210°: without SoftOverRotateReturn this would stay pegged at 1.0
        // (dead return travel); with two-stage return it unwinds rapidly toward 30% at +180°, then glides to 0 at 0°!
        t += 15_000;
        var w210 = WheelAt(210.0, t);
        var snap210 = agg.BuildSnapshot(t, w210, 0, t, p with { SourceUs = t }, 0, t, null, null, 0, t, c with { SourceUs = t }, false).Snapshot;
        Assert.Equal(210.0, w210.RelativeDegrees, 6); // Physical relative angle untouched
        Assert.InRange(snap210.Steering, 0.60, 0.68); // 117° / 180° = 0.65 (dropped 35% in first 30° of counter-steer!)

        // Reaching the +180° boundary drops output right to ~30%, and halfway from +180° to 0° (+90°) is ~15%.
        t += 15_000;
        var snap180 = agg.BuildSnapshot(t, WheelAt(180.0, t), 0, t, p with { SourceUs = t }, 0, t, null, null, 0, t, c with { SourceUs = t }, false).Snapshot;
        Assert.InRange(snap180.Steering, 0.27, 0.31);

        t += 15_000;
        var snap90 = agg.BuildSnapshot(t, WheelAt(90.0, t), 0, t, p with { SourceUs = t }, 0, t, null, null, 0, t, c with { SourceUs = t }, false).Snapshot;
        Assert.InRange(snap90.Steering, 0.12, 0.16);

        // Returning to physical 0° lands strictly at 0.0° with zero center offset, then opposite lock works normally.
        t += 15_000;
        var snapZero = agg.BuildSnapshot(t, WheelAt(0.0, t), 0, t, p with { SourceUs = t }, 0, t, null, null, 0, t, c with { SourceUs = t }, false).Snapshot;
        Assert.Equal(0.0, snapZero.Steering, 6);

        t += 15_000;
        var snapNeg90 = agg.BuildSnapshot(t, WheelAt(-90.0, t), 0, t, p with { SourceUs = t }, 0, t, null, null, 0, t, c with { SourceUs = t }, false).Snapshot;
        Assert.InRange(snapNeg90.Steering, -0.51, -0.48);
    }

    [Fact]
    public void ForzaHorizon6XboxTwoControllerModeExposesReachablePauseRewindLbAndHandbrakeSwap()
    {
        var fh6 = ControllerMappingProfile.CreateDefaultForzaHorizon6Xbox();
        fh6.SetupMode = ControllerSetupMode.TwoController;
        fh6.TwoControllerBrake = TwoControllerBrakeMode.CarPullAnalog; // B pull-cord used for analog brake -> Lever A takes over Handbrake!
        Assert.Empty(fh6.FindConflicts());

        var agg = DrivingControllerAggregator.CreateForDriving(fh6);
        var gate = OutputSafetyGate.CreateForDriving();
        long t = 3_000_000;
        var w = new WheelTracking(true, 0, 0, 0, t, "centered");
        var p = new PedalTracking(true, 0, 0, t, "released");
        var c = new CarMechanismFrameState(t, true, "Locked", 0, false, false, false, false, 0, false, false, 0, KnobStep.None, 0, false, false, 0, KnobStep.None, 0, 80);
        gate.Accept(agg.BuildSnapshot(t, w, 0, t, p, 0, t, null, null, 0, 0, c, false).Snapshot, t);
        Assert.True(agg.TryArm(w, p, null, c, t).Ok);
        t += 10_000;
        gate.Accept(agg.BuildSnapshot(t, w with { SourceUs = t }, 0, t, p with { SourceUs = t }, 0, t, null, null, 0, 0, c with { SourceUs = t }, false).Snapshot, t);
        gate.Tick(t);
        Assert.Equal("armed", gate.Status);

        // Exposed Car Key R button -> Start (Pause); Left Knob CW -> Y (Rewind); Side Lever A -> Handbrake A; Pull B -> Analog Brake LT!
        t += 20_000;
        var activeCar = c with
        {
            SourceUs = t,
            PullActive = true,
            PullPosition = 0.75,
            SideLeverActive = true,
            SideLeverChanged = true,
            LeftKnobStep = KnobStep.Clockwise
        };
        var snap = agg.BuildSnapshot(
            t,
            w with { SourceUs = t }, DrivingControllerAggregator.RightButtonR, t,
            p with { SourceUs = t }, 0, t,
            null, null, 0, 0,
            activeCar, true).Snapshot;

        Assert.True(gate.Accept(snap, t));
        var state = gate.Tick(t);
        Assert.Equal(0.75, state.Brake, 3);
        Assert.True(XboxControlBits.Has(state.XboxButtons, XboxControlTarget.Start));
        Assert.True(XboxControlBits.Has(state.XboxButtons, XboxControlTarget.Y));
        Assert.True(XboxControlBits.Has(state.XboxButtons, XboxControlTarget.A));
    }

    [Fact]
    public void ForzaHorizon6XboxPresetSupportsLeftFootBrakingNoReverseDipAndXboxOutputs()
    {
        var fh6 = ControllerMappingProfile.CreateDefaultForzaHorizon6Xbox();
        Assert.Equal(OutputBackendKind.Xbox360, fh6.OutputBackend);
        Assert.Equal(360.0, fh6.SteeringRangeDegrees);
        Assert.Equal(1.0, fh6.SteeringGamma);
        Assert.Equal(0.08, fh6.SteeringAntiDeadzone);
        Assert.False(fh6.BrakeCutsThrottle);
        Assert.False(fh6.SimpleAutoHoldToReverse);
        Assert.True(fh6.AuxStickAsXboxRightStick);
        Assert.Empty(fh6.FindConflicts());

        var agg = DrivingControllerAggregator.CreateForDriving(fh6);
        var gate = OutputSafetyGate.CreateForDriving();
        long t = 2_000_000;
        var w = new WheelTracking(true, 0, 0, 0, t, "centered");
        var p = new PedalTracking(true, 0, 0, t, "released");
        var c = new CarMechanismFrameState(t, true, "Locked", 0, false, false, false, false, 0, false, false, 0, KnobStep.None, 0, false, false, 0, KnobStep.None, 0, 43);
        var trigRest = new PlaneTriggerState(t, true, false, false, 0, 80, 3);
        var centerStick = new JoyStickState(2048, 2048);

        // Disarm -> Arm handshake (no aux IMU calibration needed!)
        gate.Accept(agg.BuildSnapshot(t, w, 0, t, p, 0, t, null, null, 0, t, c, false, centerStick, centerStick, centerStick, trigRest, false).Snapshot, t);
        Assert.True(agg.TryArm(w, p, null, c, t).Ok);
        t += 10_000;
        gate.Accept(agg.BuildSnapshot(t, w with { SourceUs = t }, 0, t, p with { SourceUs = t }, 0, t, null, null, 0, t, c with { SourceUs = t }, false, centerStick, centerStick, centerStick, trigRest with { SourceUs = t }, false).Snapshot, t);
        gate.Tick(t);
        Assert.Equal("armed", gate.Status);

        // Simultaneous 80% Throttle + 100% Brake (Left-Foot Braking / Drift) + Pull-Cord B (Handbrake Xbox A) + Right Paddle D (Shift Up Xbox B) + Plane Trigger (Rewind Xbox Y) + Aux Stick Right Look!
        t += 20_000;
        var carActive = c with { SourceUs = t, SideLeverActive = true, PullActive = true, PullPosition = 0.9, RightPaddleActive = true, RightPaddlePulse = true };
        var trigPull = trigRest with { SourceUs = t, TriggerActive = true, TriggerPulse = true };
        var lookRightStick = new JoyStickState(3100, 2048);
        var built = agg.BuildSnapshot(
            t,
            w with { SourceUs = t, Steering = 0.5 }, 0, t,
            p with { SourceUs = t, Throttle = 0.8 }, 0, t,
            null, null, 0, t,
            carActive, true,
            centerStick, centerStick, lookRightStick,
            trigPull, true);

        // Verify JSON round-trip preserves all extended Xbox fields
        var rt = JsonSerializer.Deserialize<ControlSnapshot>(JsonSerializer.Serialize(built.Snapshot))!;
        Assert.True(gate.Accept(rt, t));
        var state = gate.Tick(t);

        Assert.Equal(0.8, state.Throttle, 5); // BrakeCutsThrottle = false!
        Assert.Equal(1.0, state.Brake, 5);
        Assert.Equal(0.54, state.Steering, 3); // Linear + 8% anti-deadzone: 0.08 + 0.92 * 0.5
        Assert.True(state.RightStickX > 0.8); // Analog right stick look
        Assert.True(XboxControlBits.Has(state.XboxButtons, XboxControlTarget.A)); // Pull B -> Handbrake A
        Assert.True(XboxControlBits.Has(state.XboxButtons, XboxControlTarget.B)); // Right Paddle D -> Shift Up B
        Assert.True(XboxControlBits.Has(state.XboxButtons, XboxControlTarget.Y)); // Plane Trigger -> Rewind Y
        // Because AuxStickAsXboxRightStick is true, pushing aux stick right must NOT double-fire DPadRight
        Assert.False(XboxControlBits.Has(state.XboxButtons, XboxControlTarget.DPadRight));

        // Hold Lever A for 1.30s -> must STAY at 1.0 brake (NO ETS2 reverse dip!)
        var tHold = t + 1_300_000;
        var snapHold = agg.BuildSnapshot(tHold, w with { SourceUs = tHold }, 0, tHold, p with { SourceUs = tHold }, 0, tHold, null, null, 0, tHold, carActive with { SourceUs = tHold, RightPaddlePulse = false }, false).Snapshot;
        Assert.Equal(1.0, snapHold.Brake, 5);
    }

    [Fact]
    public void AxisAndXboxBindAssistWorkOnlySafelyAndReturnToNeutral()
    {
        var agg = DrivingControllerAggregator.CreateForDriving(ControllerMappingProfile.CreateDefaultForzaHorizon6VJoy());
        var gate = OutputSafetyGate.CreateForDriving();
        long t = 1_000_000;

        agg.TriggerBindAssistAxisSweep(BindAssistAxisKind.Throttle, t, durationUs: 1_000_000);
        var mid = t + 500_000;
        var snapMid = agg.BuildSnapshot(mid, default, 0, 0, default, 0, 0, null, null, 0, 0, CarMechanismFrameState.Empty(), false).Snapshot;
        Assert.True(gate.Accept(snapMid, mid));
        var outMid = gate.Tick(mid);
        Assert.Equal("disarmed", gate.Status);
        Assert.InRange(outMid.Throttle, 0.95, 1.0);
        Assert.Equal(0.0, outMid.Brake, 5);

        var end = t + 1_100_000;
        var snapEnd = agg.BuildSnapshot(end, default, 0, 0, default, 0, 0, null, null, 0, 0, CarMechanismFrameState.Empty(), false).Snapshot;
        Assert.True(gate.Accept(snapEnd, end));
        Assert.Equal(0.0, gate.Tick(end).Throttle, 5);

        // Xbox bind assist pulse while disarmed
        agg.TriggerBindAssistXboxPulse(XboxControlTarget.Y, end, durationUs: 300_000);
        var xSnap = agg.BuildSnapshot(end + 50_000, default, 0, 0, default, 0, 0, null, null, 0, 0, CarMechanismFrameState.Empty(), false).Snapshot;
        Assert.True(gate.Accept(xSnap, end + 50_000));
        Assert.True(XboxControlBits.Has(gate.Tick(end + 50_000).XboxButtons, XboxControlTarget.Y));
    }

    [Fact]
    public void AtsConfigInstallerDiscoversAndPatchesAmericanTruckSimulatorProfiles()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"labo-ats-{Guid.NewGuid():N}");
        try
        {
            var profileDir = Path.Combine(tmpRoot, "steam_profiles", "54455354");
            Directory.CreateDirectory(profileDir);
            File.WriteAllText(Path.Combine(profileDir, "controls.sii"), """
            SiiNunit
            {
            input_config : _nameless.1 {
             config_lines[0]: "device joy ``"
             config_lines[1]: "input j_steer ``"
             config_lines[2]: "input j_throttle ``"
             config_lines[3]: "input j_brake ``"
             config_lines[4]: "mix horn `keyboard.h?0`"
            }
            }
            """, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(profileDir, "config_local.cfg"), "uset g_trans \"1\"\n", new UTF8Encoding(false));

            var ats = ControllerMappingProfile.CreateDefaultAts();
            var results = Ets2ConfigInstaller.BackupAndApplyAll(ats, enableSteeringCamera: true, tmpRoot);
            var r = Assert.Single(results);
            Assert.True(File.Exists(r.ControlsBackupPath));
            var patched = File.ReadAllText(Path.Combine(profileDir, "controls.sii"));
            Assert.Contains("input j_steer `joy.x`", patched);
            Assert.Contains("input j_throttle `joy.y`", patched);
            Assert.Contains("input j_brake `joy.rz`", patched);
            Assert.Contains("mix horn `keyboard.h?0 | joy.b1?0`", patched);
        }
        finally
        {
            if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, recursive: true);
        }
    }

    [Fact]
    public void ViGEmAxisAndTriggerScalingMatchesXbox360RangesAndBuiltInPresetsHaveBilingualText()
    {
        Assert.Equal(short.MinValue, ViGEmXboxDevice.ScaleSignedAxis(-1.0));
        Assert.Equal((short)0, ViGEmXboxDevice.ScaleSignedAxis(0.0));
        Assert.Equal(short.MaxValue, ViGEmXboxDevice.ScaleSignedAxis(1.0));
        Assert.Equal((byte)0, ViGEmXboxDevice.ScaleTrigger(0.0));
        Assert.Equal((byte)128, ViGEmXboxDevice.ScaleTrigger(0.5));
        Assert.Equal((byte)255, ViGEmXboxDevice.ScaleTrigger(1.0));

        foreach (var info in ControllerMappingProfile.BuiltInPresets)
        {
            Assert.False(string.IsNullOrWhiteSpace(info.ZhName));
            Assert.False(string.IsNullOrWhiteSpace(info.EnName));
            var preset = ControllerMappingProfile.CreatePreset(info.Id);
            Assert.Equal(info.Id, preset.ProfileId);
            Assert.Equal(info.OutputBackend, preset.OutputBackend);
            Assert.Equal(info.GameIntegration, preset.GameIntegration);
            Assert.NotEmpty(preset.Bindings);
            foreach (var b in preset.Bindings)
            {
                var fn = ControllerMappingProfile.GetPresetActionFunction(info.Id, b.ActionId);
                Assert.False(string.IsNullOrWhiteSpace(fn.ZhFunction), $"Missing ZhFunction for {info.Id}/{b.ActionId}");
                Assert.False(string.IsNullOrWhiteSpace(fn.EnFunction), $"Missing EnFunction for {info.Id}/{b.ActionId}");
            }
        }
    }

    [Fact]
    public void SideLeverBaselineCannotBePoisonedByTransientGlareAndNeverLocksOnAtHighArea()
    {
        // Reproduces real hardware case where Side Lever A sticker sits at ~93 px at rest,
        // experiences a transient 220+ px glare burst, and must NEVER latch into permanent brake at 93 px.
        static IrBlob[] MakeFrame(int sideLeverAreaPx, bool extraGlare = false)
        {
            var list = new List<IrBlob>
            {
                new(0, 153.78, 128.30, 81, 151, 149, 125, 159, 132, false),
                new(1, 176.39, 131.39, 124, 139, 170, 126, 183, 137, false),
                new(2, 151.11, 148.55, 75, 132, 146, 145, 156, 152, false),
                new(3, 173.66, 151.77, 77, 127, 169, 148, 179, 156, false),
                new(5, 167.64, 179.11, 80, 115, 165, 172, 171, 186, false),
                new(8, 122.52, 166.23, sideLeverAreaPx, sideLeverAreaPx >= 30 ? (byte)115 : (byte)79, 119, 163, 126, 170, false)
            };
            if (extraGlare)
                list.Add(new(9, 124.0, 165.0, 140, 130, 115, 158, 133, 173, false));
            return list.ToArray();
        }

        var decoder = new CarMechanismDecoder();
        const double phase = 170.99;
        long t = 1_000_000;

        // Warmup at 93 px
        for (var i = 0; i < 4; i++)
        {
            var s = decoder.UpdateFromClusters(MakeFrame(93), 320, 240, phase, t += 25_000);
            Assert.True(s.ReferenceLocked);
            Assert.False(s.SideLeverActive);
        }

        // Transient glare burst pushing A zone to 93 + 140 = 233 px for 10 frames
        for (var i = 0; i < 10; i++)
        {
            var s = decoder.UpdateFromClusters(MakeFrame(93, extraGlare: true), 320, 240, phase, t += 25_000);
            Assert.False(s.SideLeverActive);
        }

        // Return to normal 93 px rest -> MUST stay released (never false-trigger or lock on!)
        for (var i = 0; i < 6; i++)
        {
            var s = decoder.UpdateFromClusters(MakeFrame(93), 320, 240, phase, t += 25_000);
            Assert.False(s.SideLeverActive);
        }

        // Real lever pull down to 16 px -> still triggers in 2 frames and releases in 1 frame back at 93 px!
        Assert.False(decoder.UpdateFromClusters(MakeFrame(16), 320, 240, phase, t += 25_000).SideLeverActive);
        Assert.True(decoder.UpdateFromClusters(MakeFrame(16), 320, 240, phase, t += 25_000).SideLeverActive);
        Assert.False(decoder.UpdateFromClusters(MakeFrame(93), 320, 240, phase, t += 25_000).SideLeverActive);
    }
}
