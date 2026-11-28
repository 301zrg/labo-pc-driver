using System.Numerics;
using System.Text.Json;
using LaboPc.Core;

namespace LaboPc.Recording;

public static class AuxProfileStore
{
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private sealed record Profile(int Version, DateTimeOffset SavedAt, float[] CenterG, float[] ForwardG,
        float[] LeftG, float[] RightG, float[] ReleasedG, double BrakeDeadzone, double FullBrakeDeadzone,
        double? ForwardOvertravelDegrees = null, double? LateralOvertravelDegrees = null, bool FilterBrakeOnset = false);

    public static AuxTiltCalibration? Load(string path)
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 65_536) throw new InvalidDataException("Auxiliary profile is too large.");
        var profile = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Auxiliary profile is empty.");
        if (profile.Version != 1) throw new InvalidDataException("Unsupported auxiliary profile version.");
        return new(Vector(profile.CenterG), Vector(profile.ForwardG), Vector(profile.LeftG), Vector(profile.RightG),
            Vector(profile.ReleasedG), profile.BrakeDeadzone, profile.FullBrakeDeadzone, profile.ForwardOvertravelDegrees ?? 10, profile.LateralOvertravelDegrees ?? 10, profile.FilterBrakeOnset);
    }

    public static void Save(string path, AuxTiltCalibration calibration)
    {
        var rawStem = Path.GetFileName(path).Split('.')[0];
        path = Path.GetFullPath(path);
        var parent = Path.GetDirectoryName(path);
        var fileName = Path.GetFileName(path);
        var stem = fileName.Split('.')[0];
        if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrEmpty(fileName) ||
            ReservedDeviceNames.Contains(rawStem) || ReservedDeviceNames.Contains(stem))
            throw new ArgumentException("Use a regular profile filename, not a Windows device name or directory root.", nameof(path));
        Directory.CreateDirectory(parent);
        var profile = new Profile(1, DateTimeOffset.UtcNow, Components(calibration.CenterGravity),
            Components(calibration.ForwardGravity), Components(calibration.LeftGravity), Components(calibration.RightGravity),
            Components(calibration.ReleasedGravity), calibration.BrakeDeadzone, calibration.FullBrakeDeadzone, calibration.ForwardOvertravelDegrees, calibration.LateralOvertravelDegrees, calibration.FilterBrakeOnset);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static Vector3 Vector(float[]? values)
    {
        if (values?.Length != 3) throw new InvalidDataException("Incomplete auxiliary gravity reference.");
        return new(values[0], values[1], values[2]);
    }
    private static float[] Components(Vector3 value) => [value.X, value.Y, value.Z];
}
