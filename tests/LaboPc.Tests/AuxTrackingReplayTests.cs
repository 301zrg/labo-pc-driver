using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class AuxTrackingReplayTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void CalibratedPacketReplayCountsHeldShiftsOnceAndLatchesAGap(bool withGap, bool filterOnset)
    {
        var directory = Fixture(withGap);
        try
        {
            var calibration = new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
                Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0), filterBrakeOnset: filterOnset);
            var result = AuxReplay.Track(directory, calibration, "released");
            Assert.True(result.Started);
            Assert.InRange(result.StartupSamples, 33, 40);
            Assert.Equal(1, result.ShiftsUp); Assert.Equal(1, result.ShiftsDown);
            Assert.Equal(1, result.BrakePresses); Assert.Equal(1, result.BrakeReleases);
            Assert.Equal(0, result.MinimumBrake); Assert.Equal(1, result.MaximumBrake);
            Assert.InRange(result.MinimumShift, -1, -0.99);
            Assert.InRange(result.MaximumShift, 0.99, 1);
            Assert.Equal(0, result.FinalBrake);
            Assert.Equal(!withGap, result.FinalValid);
            if (withGap)
            {
                Assert.True(result.RejectedSamples > 0);
                Assert.Equal(215, result.MaximumHostGapMs);
                Assert.Contains("sample gap", result.LastReason);
            }
            else
            {
                Assert.Equal(0, result.RejectedSamples);
                Assert.Equal(15, result.MaximumHostGapMs);
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    private static string Fixture(bool withGap)
    {
        var points = new List<(double Pitch, double Roll)>();
        void Hold(double pitch, double roll) { for (var i = 0; i < 100; i++) points.Add((pitch, roll)); }
        void Move(double fromPitch, double fromRoll, double toPitch, double toRoll)
        {
            for (var i = 1; i <= 100; i++)
                points.Add((fromPitch + (toPitch - fromPitch) * i / 100, fromRoll + (toRoll - fromRoll) * i / 100));
        }
        Hold(-20, 0); Move(-20, 0, 30, 0); Hold(30, 0);
        Move(30, 0, 25, 40); Hold(25, 40); Move(25, 40, 25, 0); Hold(25, 0);
        Move(25, 0, 25, -35); Hold(25, -35); Move(25, -35, -20, 0); Hold(-20, 0);
        var directory = Path.Combine(Path.GetTempPath(), "labo-aux-track-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(new
        {
            complete = true, role = "aux", identity = new { Side = 2 }, error = (string?)null, sessionError = (string?)null,
            calibration = new { Source = "factory", accelerationScale = new[] { 1f / 4096, 1f / 4096, 1f / 4096 },
                gyroOffset = new[] { 0f, 0f, 0f }, gyroScale = new[] { 0.1f, 0.1f, 0.1f } }
        }));
        var stop = 3_000_000 + points.Count * 15_000L + (withGap ? 200_000 : 0);
        File.WriteAllText(Path.Combine(directory, "actions.csv"), $"time_us,label\n3000000,\"released\"\n{stop},\"capture-stop\"\n");
        using var writer = new BinaryWriter(File.Create(Path.Combine(directory, "hid.bin")));
        writer.Write(Encoding.ASCII.GetBytes("LABORAW1"));
        var previous = Gravity(-20, 0);
        for (var i = 0; i < points.Count; i++)
        {
            var gravity = Gravity(points[i].Pitch, points[i].Roll);
            var axis = Vector3.Cross(previous, gravity);
            var angle = Math.Acos(Math.Clamp(Vector3.Dot(previous, gravity), -1f, 1f)) * 180 / Math.PI;
            var gyro = axis.Length() > 0.000001f ? -Vector3.Normalize(axis) * (float)(angle / 0.015) : Vector3.Zero;
            gyro += new Vector3(2.5f, -0.3f, 3.8f);
            var interrupted = withGap && i >= points.Count - 60;
            var us = 3_000_000 + i * 15_000L + (interrupted ? 200_000 : 0);
            var timer = (byte)((i * 3 + (interrupted ? 40 : 0)) & 255);
            var data = new byte[49]; data[0] = 0x30; data[1] = timer;
            for (var j = 0; j < 3; j++)
            {
                var offset = 13 + j * 12;
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset), (short)Math.Round(gravity.X * 4096));
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 2), (short)Math.Round(gravity.Y * 4096));
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 4), (short)Math.Round(gravity.Z * 4096));
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 6), (short)Math.Round(gyro.X / 0.1));
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 8), (short)Math.Round(gyro.Y / 0.1));
                BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 10), (short)Math.Round(gyro.Z / 0.1));
            }
            writer.Write(us); writer.Write(false); writer.Write(data.Length); writer.Write(data);
            previous = gravity;
        }
        return directory;
    }

    private static Vector3 Gravity(double pitch, double roll) =>
        Vector3.Normalize(new(1, (float)-Math.Tan(pitch * Math.PI / 180), (float)Math.Tan(roll * Math.PI / 180)));
}
