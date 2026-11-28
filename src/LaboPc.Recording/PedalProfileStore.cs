using System.Numerics;
using System.Text.Json;
using LaboPc.Core;

namespace LaboPc.Recording;

public static class PedalProfileStore
{
    private sealed record Profile(int Version, DateTimeOffset SavedAt, float[] ReleasedG, float[] PressedG, double Deadzone, double? PressedDeadzone = null);

    public static PedalCalibration? Load(string path)
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 65_536) throw new InvalidDataException("Pedal profile is too large.");
        var p = JsonSerializer.Deserialize<Profile>(File.ReadAllText(path))
            ?? throw new InvalidDataException("Pedal profile is empty.");
        if (p.Version != 1 || p.ReleasedG?.Length != 3 || p.PressedG?.Length != 3)
            throw new InvalidDataException("Unsupported or incomplete pedal profile.");
        return new(new Vector3(p.ReleasedG[0], p.ReleasedG[1], p.ReleasedG[2]),
            new Vector3(p.PressedG[0], p.PressedG[1], p.PressedG[2]), p.Deadzone, p.PressedDeadzone ?? p.Deadzone);
    }

    public static void Save(string path, PedalCalibration calibration)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var r = calibration.ReleasedGravity; var p = calibration.PressedGravity;
        var profile = new Profile(1, DateTimeOffset.UtcNow, [r.X, r.Y, r.Z], [p.X, p.Y, p.Z], calibration.Deadzone, calibration.PressedDeadzone);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(profile, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
