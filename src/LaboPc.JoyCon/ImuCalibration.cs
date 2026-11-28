using System.Buffers.Binary;
using System.Numerics;
using LaboPc.Core;

namespace LaboPc.JoyCon;

public sealed record ImuCalibration(Vector3 AccelerationScale, Vector3 GyroOffset, Vector3 GyroScale, string Source)
{
    public static ImuCalibration Default => new(new(4f / 16384), Vector3.Zero, new(0.07f), "default-unverified");

    public static ImuCalibration FromSpi(ReadOnlySpan<byte> factory, ReadOnlySpan<byte> user)
    {
        var calibration = factory;
        var source = "factory";
        if (user.Length >= 26 && user[0] == 0xB2 && user[1] == 0xA1) { calibration = user[2..26]; source = "user"; }
        if (calibration.Length < 24) return Default;
        var origin = ReadVector(calibration);
        var accSensitivity = ReadVector(calibration[6..]);
        var gyroOrigin = ReadVector(calibration[12..]);
        var gyroSensitivity = ReadVector(calibration[18..]);
        var accDenominator = accSensitivity - origin;
        var gyroDenominator = gyroSensitivity - gyroOrigin;
        if (!Valid(accDenominator) || !Valid(gyroDenominator)) return Default;
        // Nintendo's accelerometer origin is a scale reference, not a gravity bias to subtract.
        return new(new(4 / accDenominator.X, 4 / accDenominator.Y, 4 / accDenominator.Z),
            gyroOrigin, new(936 / gyroDenominator.X, 936 / gyroDenominator.Y, 936 / gyroDenominator.Z), source);
    }

    public CalibratedImu Apply(RawImuSample s) => new(
        new Vector3(s.Ax, s.Ay, s.Az) * AccelerationScale,
        (new Vector3(s.Gx, s.Gy, s.Gz) - GyroOffset) * GyroScale);

    public Vector3 SelectPedalGravity(ReadOnlySpan<RawImuSample> samples, Vector3 latestGravity, PedalCalibration pedal)
    {
        if (pedal.TryProject(latestGravity, out _)) return latestGravity;
        // The readings are 5 ms apart. A foot impact can contaminate only the tail of a report.
        for (var i = samples.Length - 2; i >= 0; i--)
        {
            var gravity = Apply(samples[i]).AccelerationG;
            if (pedal.TryProject(gravity, out _)) return gravity;
        }
        return latestGravity;
    }

    private static bool Valid(Vector3 v) => v.X > 1000 && v.Y > 1000 && v.Z > 1000 && v.X < 32768 && v.Y < 32768 && v.Z < 32768;
    private static Vector3 ReadVector(ReadOnlySpan<byte> d) => new(
        BinaryPrimitives.ReadInt16LittleEndian(d), BinaryPrimitives.ReadInt16LittleEndian(d[2..]), BinaryPrimitives.ReadInt16LittleEndian(d[4..]));
}
