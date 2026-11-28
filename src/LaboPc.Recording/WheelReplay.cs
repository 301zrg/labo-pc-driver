using System.Numerics;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.JoyCon;

namespace LaboPc.Recording;

public sealed record WheelReplaySummary(long Samples, long RejectedSamples, double MinimumDegrees,
    double MaximumDegrees, double FinalDegrees, bool FinalValid, double MaximumInputGapMs, string LastReason);

public static class WheelReplay
{
    public static WheelReplaySummary Analyze(string recordingDirectory)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(recordingDirectory, "manifest.json")));
        var data = manifest.RootElement.GetProperty("calibration");
        var calibration = new ImuCalibration(ReadVector(data, "accelerationScale"), ReadVector(data, "gyroOffset"),
            ReadVector(data, "gyroScale"), data.GetProperty("Source").GetString() ?? "unknown");
        var side = (JoyConSide)manifest.RootElement.GetProperty("identity").GetProperty("Side").GetInt32();
        if (side != JoyConSide.Right) throw new InvalidDataException("Wheel replay requires a right Joy-Con recording.");
        long startUs = 0, stopUs = long.MaxValue;
        var actions = Path.Combine(recordingDirectory, "actions.csv");
        if (File.Exists(actions))
            foreach (var line in File.ReadLines(actions).Skip(1))
            {
                var comma = line.IndexOf(',');
                if (comma <= 0 || !long.TryParse(line[..comma], out var labelUs)) continue;
                if (startUs == 0) startUs = labelUs;
                if (line[(comma + 1)..] == "\"capture-stop\"") stopUs = labelUs;
            }
        var tracker = new WheelAngleTracker(); var started = false;
        long samples = 0, rejected = 0, previousUs = 0, maximumGap = 0;
        double minimum = 0, maximum = 0;
        foreach (var raw in RawReplay.Read(Path.Combine(recordingDirectory, "hid.bin")))
        {
            if (raw.Output || raw.ReceivedUs < startUs || raw.ReceivedUs > stopUs) continue;
            var input = ReportDecoder.Decode(raw.Data, side);
            if (input?.Imu.Length is not > 0) continue;
            var imu = calibration.Apply(input.Imu[^1]);
            var current = started ? tracker.Update(imu.AccelerationG, raw.ReceivedUs, imu.GyroDps.X, input.Timer)
                : tracker.CenterAt(imu.AccelerationG, raw.ReceivedUs, imu.GyroDps.X, input.Timer);
            started = true; samples++;
            if (previousUs != 0) maximumGap = Math.Max(maximumGap, raw.ReceivedUs - previousUs);
            previousUs = raw.ReceivedUs;
            if (!current.Valid) { rejected++; continue; }
            minimum = Math.Min(minimum, current.RelativeDegrees); maximum = Math.Max(maximum, current.RelativeDegrees);
        }
        return new(samples, rejected, minimum, maximum, tracker.Current.RelativeDegrees, tracker.Current.Valid,
            maximumGap / 1000.0, tracker.Current.Reason);
    }

    private static Vector3 ReadVector(JsonElement parent, string name)
    {
        var a = parent.GetProperty(name);
        if (a.GetArrayLength() != 3) throw new InvalidDataException("Invalid calibration vector.");
        return new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle());
    }
}
