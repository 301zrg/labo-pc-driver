using System.Numerics;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.JoyCon;

namespace LaboPc.Recording;

public sealed record AuxStationaryWindow(long SourceUs, byte DeviceTimer, float[] Gravity, float[] GyroDps);
public sealed record AuxHoldObservation(string Label, int Reports, int UniqueSensorReports, double SpanSeconds,
    double[] MeanGravity, double[] MeanGyroDps, double MeanGravityNorm, double GravityDifferenceDegrees,
    double MaximumGravityDeviationG, double MaximumGyroDps, double MaximumHostGapMs,
    int RepeatedDeviceTimers, int SensorTimerDiscontinuities, bool WholeHoldStationary,
    int AcceptedStationaryWindows, bool StationaryAtEnd, AuxStationaryWindow? LastAcceptedWindow);
public sealed record AuxPoseSummary(string ReferenceLabel, double HoldSeconds, AuxHoldObservation[] Holds);

public sealed record AuxTrackingSummary(string StartLabel, long Samples, long StartupSamples, long RejectedSamples,
    bool Started, double MinimumBrake, double MaximumBrake, double MinimumShift, double MaximumShift,
    int BrakePresses, int BrakeReleases, int ShiftsUp, int ShiftsDown, double FinalBrake, bool FinalValid, double MaximumHostGapMs, string LastReason);

/// <summary>Read-only original-slot pose diagnostics from calibrated raw HID, using the live stationary collector.</summary>
public static class AuxReplay
{
    private readonly record struct Label(long Us, string Name);
    private readonly record struct Sample(long Us, byte Timer, Vector3 Gravity, Vector3 Gyro);
    private sealed record Hold(string Label, long StartUs, long EndUs, List<Sample> Samples);

    public static AuxPoseSummary Analyze(string directory, string[] requestedLabels, string? referenceLabel = null, double holdSeconds = 10)
    {
        if (!double.IsFinite(holdSeconds) || holdSeconds is < 1 or > 30
            || requestedLabels.Length is < 1 or > 32 || requestedLabels.Any(string.IsNullOrWhiteSpace)
            || requestedLabels.Distinct(StringComparer.Ordinal).Count() != requestedLabels.Length)
            throw new ArgumentException("Select 1–32 distinct hold labels and a finite 1–30 second hold.");
        referenceLabel ??= requestedLabels[0];
        if (!requestedLabels.Contains(referenceLabel, StringComparer.Ordinal))
            throw new ArgumentException("The reference label must also be selected.");

        var calibration = ReadCalibration(directory);
        var labels = ReadLabels(directory);
        var stops = labels.Where(l => l.Name == "capture-stop").ToArray();
        if (stops.Length != 1) throw new InvalidDataException("One capture-stop label is required.");
        var stopUs = stops[0].Us;
        var holds = requestedLabels.Select(name =>
        {
            var indices = Enumerable.Range(0, labels.Length).Where(i => labels[i].Name == name).ToArray();
            if (indices.Length != 1) throw new InvalidDataException($"Exactly one hold label is required: {name}.");
            var index = indices[0];
            var startUs = labels[index].Us + 500_000;
            var endUs = Math.Min(stopUs, labels[index].Us + (long)(holdSeconds * 1_000_000));
            if (index + 1 < labels.Length) endUs = Math.Min(endUs, labels[index + 1].Us);
            if (endUs - startUs < 500_000) throw new InvalidDataException($"Hold is too short: {name}.");
            return new Hold(name, startUs, endUs, []);
        }).ToArray();

        long previousUs = 0;
        foreach (var raw in RawReplay.Read(Path.Combine(directory, "hid.bin")))
        {
            if (raw.Output) continue;
            var report = ReportDecoder.Decode(raw.Data, JoyConSide.Right);
            if (report?.Imu.Length is not > 0) continue;
            if (raw.ReceivedUs <= previousUs) throw new InvalidDataException("IMU host timestamps do not advance.");
            previousUs = raw.ReceivedUs;
            var targets = holds.Where(h => raw.ReceivedUs >= h.StartUs && raw.ReceivedUs < h.EndUs).ToArray();
            if (targets.Length == 0) continue;
            var motion = calibration.Apply(report.Imu[^1]);
            var sample = new Sample(raw.ReceivedUs, report.Timer, motion.AccelerationG, motion.GyroDps);
            foreach (var target in targets) target.Samples.Add(sample);
        }

        var reference = holds.Single(h => h.Label == referenceLabel);
        var referenceMean = Mean(Unique(reference.Samples).Select(s => s.Gravity).ToArray());
        var observations = holds.Select(h => Observe(h, referenceMean)).ToArray();
        return new(referenceLabel, holdSeconds, observations);
    }

    public static AuxTrackingSummary Track(string directory, AuxTiltCalibration calibration,
        string startLabel = "plane-released-natural", string? tracePath = null)
    {
        var labels = ReadLabels(directory);
        var starts = labels.Where(l => l.Name == startLabel).ToArray();
        var stops = labels.Where(l => l.Name == "capture-stop").ToArray();
        if (starts.Length != 1 || stops.Length != 1 || stops[0].Us <= starts[0].Us)
            throw new InvalidDataException("One selected start label and a later capture-stop are required.");
        var imuCalibration = ReadCalibration(directory);
        var tracker = new AuxTiltTracker(calibration);
        var window = new StationaryImuWindow();
        var gesture = new ShiftGesture();
        using var trace = tracePath is null ? null : new StreamWriter(tracePath, false, new System.Text.UTF8Encoding(false));
        trace?.WriteLine("received_us,source_us,forward_degrees,lateral_degrees,brake,shift,valid,event,reason");
        long samples = 0, startup = 0, rejected = 0, previousUs = 0, maximumGap = 0;
        double minimumBrake = 1, maximumBrake = 0, minimumShift = 1, maximumShift = -1;
        var started = false; var brakePressed = false; var brakePresses = 0; var brakeReleases = 0; var shiftsUp = 0; var shiftsDown = 0;
        foreach (var raw in RawReplay.Read(Path.Combine(directory, "hid.bin")))
        {
            if (raw.Output || raw.ReceivedUs < starts[0].Us || raw.ReceivedUs >= stops[0].Us) continue;
            var report = ReportDecoder.Decode(raw.Data, JoyConSide.Right);
            if (report?.Imu.Length is not > 0) continue;
            if (previousUs != 0)
            {
                if (raw.ReceivedUs <= previousUs) throw new InvalidDataException("IMU host timestamps do not advance.");
                maximumGap = Math.Max(maximumGap, raw.ReceivedUs - previousUs);
            }
            previousUs = raw.ReceivedUs; samples++;
            var motion = imuCalibration.Apply(report.Imu[^1]);
            AuxTracking result;
            if (!started)
            {
                window.Add(motion.AccelerationG, motion.GyroDps, raw.ReceivedUs, report.Timer);
                if (!window.TryAverage(raw.ReceivedUs, out var reference, out _)) { startup++; continue; }
                result = tracker.ResumeAtReleased(reference);
                started = result.Valid;
                if (!started) { startup++; continue; }
            }
            else result = tracker.Update(motion.AccelerationG, motion.GyroDps, raw.ReceivedUs, report.Timer);
            var shiftEvent = gesture.Update(result.Position.Shift, result.SourceUs, result.Valid);
            if (shiftEvent == ShiftDirection.Up) shiftsUp++;
            if (shiftEvent == ShiftDirection.Down) shiftsDown++;
            if (!result.Valid) rejected++;
            else
            {
                if (!brakePressed && result.Position.Brake >= 0.85) { brakePressed = true; brakePresses++; }
                if (brakePressed && result.Position.Brake <= 0.10) { brakePressed = false; brakeReleases++; }
                minimumBrake = Math.Min(minimumBrake, result.Position.Brake);
                maximumBrake = Math.Max(maximumBrake, result.Position.Brake);
                minimumShift = Math.Min(minimumShift, result.Position.Shift);
                maximumShift = Math.Max(maximumShift, result.Position.Shift);
            }
            trace?.WriteLine(FormattableString.Invariant($"{raw.ReceivedUs},{result.SourceUs},{result.Position.ForwardDegrees:R},{result.Position.LateralDegrees:R},{result.Position.Brake:R},{result.Position.Shift:R},{result.Valid},{shiftEvent},{result.Reason}"));
        }
        if (samples == 0) throw new InvalidDataException("No calibrated IMU reports in the selected replay.");
        return new(startLabel, samples, startup, rejected, started,
            minimumBrake == 1 && maximumBrake == 0 ? 0 : minimumBrake, maximumBrake,
            minimumShift > maximumShift ? 0 : minimumShift, minimumShift > maximumShift ? 0 : maximumShift,
            brakePresses, brakeReleases, shiftsUp, shiftsDown, tracker.Current.Position.Brake, tracker.Current.Valid, maximumGap / 1000.0, tracker.Current.Reason);
    }


    private static AuxHoldObservation Observe(Hold hold, double[] referenceMean)
    {
        var reports = hold.Samples;
        var unique = Unique(reports).ToArray();
        if (unique.Length < 20 || reports[^1].Us - reports[0].Us < 500_000)
            throw new InvalidDataException($"Fewer than 20 advancing sensor reports: {hold.Label}.");
        var gravity = Mean(unique.Select(s => s.Gravity).ToArray());
        var gyro = Mean(unique.Select(s => s.Gyro).ToArray());
        var gravityNorm = Norm(gravity);
        if (gravityNorm < 0.1 || Norm(referenceMean) < 0.1)
            throw new InvalidDataException("Mean gravity has no observable direction.");
        var deviation = unique.Max(s => Distance(s.Gravity, gravity));
        var maxGyro = unique.Max(s => (double)s.Gyro.Length());
        var maxGap = 0L;
        var repeated = 0;
        var discontinuities = 0;
        for (var i = 1; i < reports.Count; i++)
        {
            maxGap = Math.Max(maxGap, reports[i].Us - reports[i - 1].Us);
            var step = (reports[i].Timer - reports[i - 1].Timer + 256) & 255;
            if (step == 0) repeated++;
            if (step > 30) discontinuities++;
        }
        var wholeStationary = unique.All(s => Finite(s.Gravity) && Finite(s.Gyro)
            && s.Gravity.Length() is >= 0.8f and <= 1.2f && s.Gyro.Length() <= 8)
            && deviation <= 0.025 && maxGap <= 150_000 && repeated == 0 && discontinuities == 0;

        var window = new StationaryImuWindow();
        var accepted = 0;
        AuxStationaryWindow? lastAccepted = null;
        byte? previousTimer = null;
        foreach (var sample in reports)
        {
            window.Add(sample.Gravity, sample.Gyro, sample.Us, sample.Timer);
            if (sample.Timer != previousTimer && window.TryAverage(sample.Us, out var value, out _))
            {
                accepted++;
                lastAccepted = new(value.SourceUs, value.DeviceTimer, Components(value.Gravity), Components(value.Gyro));
            }
            previousTimer = sample.Timer;
        }
        var stationaryAtEnd = window.TryAverage(reports[^1].Us, out _, out _);
        var cosine = Dot(gravity, referenceMean) / (gravityNorm * Norm(referenceMean));
        var difference = Math.Acos(Math.Clamp(cosine, -1.0, 1.0)) * 180 / Math.PI;
        return new(hold.Label, reports.Count, unique.Length, (reports[^1].Us - reports[0].Us) / 1_000_000.0,
            gravity, gyro, gravityNorm, difference, deviation, maxGyro, maxGap / 1000.0,
            repeated, discontinuities, wholeStationary, accepted, stationaryAtEnd, lastAccepted);
    }

    private static IEnumerable<Sample> Unique(IEnumerable<Sample> samples)
    {
        byte? previous = null;
        foreach (var sample in samples)
        {
            if (sample.Timer != previous) yield return sample;
            previous = sample.Timer;
        }
    }

    private static double[] Mean(Vector3[] values)
    {
        if (values.Length < 20 || values.Any(v => !Finite(v)))
            throw new InvalidDataException("At least 20 finite calibrated sensor samples are required.");
        return [values.Average(v => (double)v.X), values.Average(v => (double)v.Y), values.Average(v => (double)v.Z)];
    }

    private static ImuCalibration ReadCalibration(string directory)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")));
        var root = manifest.RootElement;
        if (!root.GetProperty("complete").GetBoolean() || root.GetProperty("role").GetString() != "aux"
            || root.GetProperty("identity").GetProperty("Side").GetInt32() != (int)JoyConSide.Right
            || root.GetProperty("error").ValueKind != JsonValueKind.Null
            || root.GetProperty("sessionError").ValueKind != JsonValueKind.Null)
            throw new InvalidDataException("A complete, successful right Joy-Con auxiliary recording is required.");
        var c = root.GetProperty("calibration");
        var source = c.GetProperty("Source").GetString();
        if (source is not ("factory" or "user")) throw new InvalidDataException("Verified IMU calibration is required.");
        return new(Vector(c, "accelerationScale"), Vector(c, "gyroOffset"), Vector(c, "gyroScale"), source);
    }

    private static Label[] ReadLabels(string directory)
    {
        var labels = new List<Label>();
        foreach (var line in File.ReadLines(Path.Combine(directory, "actions.csv")).Skip(1))
        {
            var comma = line.IndexOf(',');
            if (comma < 1 || !long.TryParse(line[..comma], out var us))
                throw new InvalidDataException("Invalid action timestamp.");
            var text = line[(comma + 1)..];
            if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
                throw new InvalidDataException("Invalid action label.");
            if (us <= 0 || labels.Count > 0 && us < labels[^1].Us)
                throw new InvalidDataException("Action timestamps are out of order.");
            labels.Add(new(us, text[1..^1].Replace("\"\"", "\"")));
        }
        return labels.ToArray();
    }

    private static Vector3 Vector(JsonElement parent, string name)
    {
        var v = parent.GetProperty(name);
        if (v.GetArrayLength() != 3) throw new InvalidDataException("Invalid calibration vector.");
        var result = new Vector3(v[0].GetSingle(), v[1].GetSingle(), v[2].GetSingle());
        if (!Finite(result)) throw new InvalidDataException("Nonfinite calibration vector.");
        return result;
    }
    private static float[] Components(Vector3 value) => [value.X, value.Y, value.Z];
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
    private static double Norm(double[] v) => Math.Sqrt(Dot(v, v));
    private static double Distance(Vector3 v, double[] mean) =>
        Norm([v.X - mean[0], v.Y - mean[1], v.Z - mean[2]]);
}
