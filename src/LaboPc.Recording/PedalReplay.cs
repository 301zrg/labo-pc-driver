using System.Numerics;
using System.Text;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.JoyCon;

namespace LaboPc.Recording;

public sealed record PedalReferenceObservation(long Samples, double DurationSeconds, float[] MeanGravity,
    double MaximumGravityDeviation, double MaximumGyroDps, double MaximumInputGapMs)
{
    public Vector3 Gravity() => new(MeanGravity[0], MeanGravity[1], MeanGravity[2]);
}
public sealed record PedalReplaySummary(string StartLabel, long Samples, long StartupSamples, long RejectedSamples,
    double MinimumThrottle, double MaximumThrottle, double FinalThrottle, bool FinalValid,
    int Presses, int Releases, double MaximumInputGapMs, string LastReason);

public static class PedalReplay
{
    private readonly record struct Sample(long SourceUs, byte Timer, Vector3 Gravity, Vector3 Gyro, Vector3 TrackingGravity);
    private readonly record struct Label(long SourceUs, string Name);

    public static PedalReferenceObservation ObserveReference(string directory, string label)
    {
        var labels = ReadLabels(directory);
        var index = Array.FindIndex(labels, l => l.Name == label);
        if (index < 0) throw new InvalidDataException($"Required hold label is missing: {label}.");
        var startUs = labels[index].SourceUs + 500_000;
        var endUs = Math.Min(labels[index].SourceUs + 10_000_000,
            index + 1 < labels.Length ? labels[index + 1].SourceUs : long.MaxValue);
        var unique = new List<Sample>();
        byte? previousTimer = null;
        foreach (var sample in ReadSamples(directory, startUs, endUs))
        {
            if (sample.Timer == previousTimer) continue;
            unique.Add(sample); previousTimer = sample.Timer;
        }
        var values = unique.ToArray();
        if (values.Length < 20 || values[^1].SourceUs - values[0].SourceUs < 500_000)
            throw new InvalidDataException("Hold interval is too short.");
        var mean = new Vector3((float)values.Average(v => (double)v.Gravity.X),
            (float)values.Average(v => (double)v.Gravity.Y), (float)values.Average(v => (double)v.Gravity.Z));
        var deviation = values.Max(v => Vector3.Distance(v.Gravity, mean));
        var gyro = values.Max(v => v.Gyro.Length());
        if (values.Any(v => !float.IsFinite(v.Gravity.X) || !float.IsFinite(v.Gravity.Y) || !float.IsFinite(v.Gravity.Z)
            || !float.IsFinite(v.Gyro.X) || !float.IsFinite(v.Gyro.Y) || !float.IsFinite(v.Gyro.Z)
            || v.Gravity.Length() is < 0.8f or > 1.2f) || deviation > 0.025 || gyro > 8)
            throw new InvalidDataException("Reference interval contains motion or unstable gravity.");
        var gap = MaximumGap(values);
        return new(values.LongLength, (values[^1].SourceUs - values[0].SourceUs) / 1_000_000.0,
            [mean.X, mean.Y, mean.Z], deviation, gyro, gap / 1000.0);
    }

    public static PedalReplaySummary Analyze(string directory, PedalCalibration calibration, string? tracePath = null, string startLabel = "pedal-released")
    {
        var labels = ReadLabels(directory);
        var start = labels.FirstOrDefault(l => l.Name == startLabel);
        if (start.SourceUs == 0) throw new InvalidDataException("Replay requires its selected start label.");
        var stop = labels.FirstOrDefault(l => l.Name == "capture-stop");
        if (stop.SourceUs <= start.SourceUs) throw new InvalidDataException("Capture stop label is missing.");
        var tracker = new PedalAngleTracker(calibration);
        var window = new StationaryImuWindow();
        using var trace = tracePath is null ? null : new StreamWriter(tracePath, false, new UTF8Encoding(false));
        trace?.WriteLine("source_us,gravity_degrees,fused_degrees,throttle,valid,reason");
        long samples = 0, startup = 0, rejected = 0, previous = 0, maxGap = 0;
        double minimum = 1, maximum = 0;
        var started = false; var pressed = false; var presses = 0; var releases = 0;
        foreach (var value in ReadSamples(directory, start.SourceUs, stop.SourceUs, calibration))
        {
            samples++;
            if (previous != 0) maxGap = Math.Max(maxGap, value.SourceUs - previous);
            previous = value.SourceUs;
            PedalTracking result;
            if (!started)
            {
                window.Add(value.Gravity, value.Gyro, value.SourceUs, value.Timer);
                if (!window.TryAverage(value.SourceUs, out var reference, out _)) { startup++; continue; }
                result = tracker.ResumeAtReleased(reference.Gravity, reference.Gyro, reference.SourceUs, reference.DeviceTimer);
                started = result.Valid;
                if (!started) { startup++; continue; }
            }
            else result = tracker.Update(value.TrackingGravity, value.Gyro, value.SourceUs, value.Timer);
            if (!result.Valid) rejected++;
            else
            {
                minimum = Math.Min(minimum, result.Throttle); maximum = Math.Max(maximum, result.Throttle);
                if (!pressed && result.Throttle >= 0.85) { pressed = true; presses++; }
                if (pressed && result.Throttle <= 0.1) { pressed = false; releases++; }
            }
            var measured = calibration.TryAngle(value.TrackingGravity, out var angle)
                ? angle.ToString("R", System.Globalization.CultureInfo.InvariantCulture) : "";
            trace?.WriteLine(FormattableString.Invariant($"{value.SourceUs},{measured},{result.Degrees:R},{result.Throttle:R},{result.Valid},{result.Reason}"));
        }
        return new(startLabel, samples, startup, rejected, minimum == 1 && maximum == 0 ? 0 : minimum, maximum,
            tracker.Current.Throttle, tracker.Current.Valid, presses, releases, maxGap / 1000.0, tracker.Current.Reason);
    }

    private static IEnumerable<Sample> ReadSamples(string directory, long startUs, long endUs, PedalCalibration? pedal = null)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")));
        var root = manifest.RootElement;
        if (!root.GetProperty("complete").GetBoolean() || root.GetProperty("role").GetString() != "pedal"
            || root.GetProperty("identity").GetProperty("Side").GetInt32() != (int)JoyConSide.Left
            || root.GetProperty("error").ValueKind != JsonValueKind.Null
            || root.GetProperty("sessionError").ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("A complete, successful left Joy-Con pedal recording is required.");
        var c = root.GetProperty("calibration");
        var source = c.GetProperty("Source").GetString();
        if (source is not ("factory" or "user")) throw new InvalidDataException("Verified IMU calibration is required.");
        var calibration = new ImuCalibration(Vector(c, "accelerationScale"), Vector(c, "gyroOffset"), Vector(c, "gyroScale"), source);
        foreach (var raw in RawReplay.Read(Path.Combine(directory, "hid.bin")))
        {
            if (raw.Output || raw.ReceivedUs < startUs || raw.ReceivedUs >= endUs) continue;
            var input = ReportDecoder.Decode(raw.Data, JoyConSide.Left);
            if (input?.Imu.Length is not > 0) continue; // Feed repeated timers to runtime fusion so a frozen sensor still faults.
            var imu = calibration.Apply(input.Imu[^1]);
            var gravity = pedal is null ? imu.AccelerationG : calibration.SelectPedalGravity(input.Imu, imu.AccelerationG, pedal);
            yield return new(raw.ReceivedUs, input.Timer, imu.AccelerationG, imu.GyroDps, gravity);
        }
    }

    private static Label[] ReadLabels(string directory)
    {
        var labels = new List<Label>();
        foreach (var line in File.ReadLines(Path.Combine(directory, "actions.csv")).Skip(1))
        {
            var comma = line.IndexOf(',');
            if (comma < 1 || !long.TryParse(line[..comma], out var timeUs)) throw new InvalidDataException("Invalid action timestamp.");
            var text = line[(comma + 1)..];
            if (text.Length < 2 || text[0] != '"' || text[^1] != '"') throw new InvalidDataException("Invalid action label.");
            var label = text[1..^1].Replace("\"\"", "\"");
            if (timeUs <= 0 || labels.Count > 0 && timeUs < labels[^1].SourceUs) throw new InvalidDataException("Action timestamps are out of order.");
            labels.Add(new(timeUs, label));
        }
        return labels.ToArray();
    }

    private static Vector3 Vector(JsonElement parent, string name)
    {
        var v = parent.GetProperty(name);
        if (v.GetArrayLength() != 3) throw new InvalidDataException("Invalid calibration vector.");
        return new(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
    }

    private static long MaximumGap(Sample[] values)
    {
        long maximum = 0;
        for (var i = 1; i < values.Length; i++) maximum = Math.Max(maximum, values[i].SourceUs - values[i - 1].SourceUs);
        return maximum;
    }
}
