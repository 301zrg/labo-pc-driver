using System.Numerics;
using System.Globalization;
using LaboPc.Core;

namespace LaboPc.Recording;

public sealed record IrImuSample(long SourceUs, byte Timer, Vector3 Gravity, Vector3 Gyro, string Calibration);
public sealed record IrFramePose(bool Valid, string Reason, double? ImageRotationDegrees = null, double? AngularTravelDegrees = null);

/// <summary>Offline source-time alignment for original-slot car frames. Never opens a device.</summary>
public sealed class IrImuAlignment
{
    private sealed record Pose(long Us, WheelTracking Tracking, double Travel);
    private readonly List<Pose> poses = [];
    private readonly long[] times;

    public IrImuAlignment(IEnumerable<IrImuSample> samples)
    {
        var window = new StationaryImuWindow(); var tracker = new WheelAngleTracker();
        var started = false; long previousUs = 0; byte previousTimer = 0;
        var bias = Vector3.Zero; double travel = 0;
        foreach (var sample in samples)
        {
            if (sample.SourceUs <= previousUs) throw new InvalidDataException("IMU source times must strictly increase.");
            previousUs = sample.SourceUs;
            if (sample.Calibration is not ("factory" or "user")) continue;
            if (!started)
            {
                window.Add(sample.Gravity, sample.Gyro, sample.SourceUs, sample.Timer);
                if (window.TryAverage(sample.SourceUs, out var reference, out _))
                {
                    bias = reference.Gyro;
                    tracker.CenterAt(reference.Gravity, reference.SourceUs, bias.X, reference.DeviceTimer);
                    started = true;
                }
            }
            else
            {
                tracker.Update(sample.Gravity, sample.SourceUs, sample.Gyro.X, sample.Timer);
                var seconds = ((sample.Timer - previousTimer + 256) & 255) * .005;
                travel += (sample.Gyro - bias).Length() * seconds;
            }
            // A fault stays latched for this recording; never reinitialize after a gap.
            poses.Add(new(sample.SourceUs, tracker.Current, travel)); previousTimer = sample.Timer;
        }
        times = poses.Select(p => p.Us).ToArray();
    }

    public IrFramePose ForFrame(long firstUs, long completeUs)
    {
        if (firstUs <= 0 || completeUs < firstUs) throw new ArgumentException("Invalid frame interval.");
        var a = AtOrBefore(firstUs); var b = AtOrBefore(completeUs);
        // Tighter than the live 150 ms fault gate: do not orient a frame using a distant pose.
        if (a < 0 || b < 0 || firstUs - poses[a].Us > 30_000 || completeUs - poses[b].Us > 30_000)
            return new(false, "ImuUnavailable");
        for (var i = a; i <= b; i++)
            if (!poses[i].Tracking.Valid) return new(false, "ImuTrackingInvalid");
        var interval = poses.GetRange(a, b - a + 1);
        var excursion = interval.Max(p => p.Tracking.RelativeDegrees) - interval.Min(p => p.Tracking.RelativeDegrees);
        var travel = Math.Max(poses[b].Travel - poses[a].Travel, excursion);
        // Ten degrees is an offline quality gate, not a proven dynamic camera compensation model.
        if (!double.IsFinite(travel) || travel > 10) return new(false, "ImuMotionDuringFrame", null, travel);
        return new(true, "ImuAligned", -poses[a].Tracking.PhaseDegrees, travel);
    }

    private int AtOrBefore(long us)
    {
        var index = Array.BinarySearch(times, us);
        return index >= 0 ? index : ~index - 1;
    }

    public static IrImuAlignment Read(string path) => new(ReadSamples(path));
    private static IEnumerable<IrImuSample> ReadSamples(string path)
    {
        using var reader = new StreamReader(path);
        if (reader.ReadLine() != "received_us,device_timer,sample_index,sample_relative_ms,ax_raw,ay_raw,az_raw,gx_raw,gy_raw,gz_raw,ax_g,ay_g,az_g,gx_dps,gy_dps,gz_dps,calibration")
            throw new InvalidDataException("Unexpected IMU CSV header.");
        while (reader.ReadLine() is { } line)
        {
            var f = line.Split(',');
            if (f.Length != 17) throw new InvalidDataException("Invalid IMU CSV row.");
            if (f[2] != "2") continue; // Same per-packet sample convention as WheelReplay/desktop.
            float Number(int i) => float.Parse(f[i], CultureInfo.InvariantCulture);
            yield return new(long.Parse(f[0], CultureInfo.InvariantCulture), byte.Parse(f[1], CultureInfo.InvariantCulture),
                new(Number(10), Number(11), Number(12)), new(Number(13), Number(14), Number(15)), f[16]);
        }
    }
}
