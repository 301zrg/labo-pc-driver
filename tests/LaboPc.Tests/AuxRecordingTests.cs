using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class AuxRecordingTests
{
    [Fact]
    public void RawReplayUsesCalibrationLastImuSampleAndKeepsSubDegreeReturns()
    {
        var directory = Fixture([0.0, 0.36]);
        try
        {
            var result = AuxReplay.Analyze(directory, ["hold-0", "hold-1"], "hold-0");
            Assert.Equal(2, result.Holds.Length);
            Assert.All(result.Holds, h =>
            {
                Assert.True(h.WholeHoldStationary);
                Assert.True(h.StationaryAtEnd);
                Assert.True(h.AcceptedStationaryWindows > 0);
                Assert.NotNull(h.LastAcceptedWindow);
                Assert.InRange(h.UniqueSensorReports, 110, 120);
                Assert.InRange(h.MeanGravityNorm, 0.99, 1.01);
                Assert.Equal(15.0, h.MaximumHostGapMs);
            });
            Assert.InRange(result.Holds[1].GravityDifferenceDegrees, 0.35, 0.38);
            Assert.Throws<InvalidDataException>(() => AuxReplay.Analyze(directory, ["missing"]));
            Assert.Throws<ArgumentException>(() => AuxReplay.Analyze(directory, ["hold-0", "hold-0"]));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void AStableLaterWindowDoesNotEraseTransportGapAndFrozenTimerCannotRemainFresh()
    {
        var gapDirectory = Fixture([0.0], gapAt: 100);
        var frozenDirectory = Fixture([0.0], frozenAt: 100);
        var movingDirectory = Fixture([0.0], moving: true);
        try
        {
            var gap = AuxReplay.Analyze(gapDirectory, ["hold-0"]).Holds[0];
            Assert.False(gap.WholeHoldStationary);
            Assert.True(gap.StationaryAtEnd);
            Assert.Equal(215.0, gap.MaximumHostGapMs);
            Assert.Equal(1, gap.SensorTimerDiscontinuities);

            var frozen = AuxReplay.Analyze(frozenDirectory, ["hold-0"]).Holds[0];
            Assert.False(frozen.WholeHoldStationary);
            Assert.False(frozen.StationaryAtEnd);
            Assert.True(frozen.RepeatedDeviceTimers > 0);
            Assert.NotNull(frozen.LastAcceptedWindow); // Historical validity does not imply a valid final window.
            Assert.Equal(3_000_000L + 100 * 15_000L, frozen.LastAcceptedWindow.SourceUs); // The first frozen value still advances from the preceding timer.

            var moving = AuxReplay.Analyze(movingDirectory, ["hold-0"]).Holds[0];
            Assert.False(moving.WholeHoldStationary);
            Assert.False(moving.StationaryAtEnd);
            Assert.Equal(0, moving.AcceptedStationaryWindows);
        }
        finally
        {
            Directory.Delete(gapDirectory, true);
            Directory.Delete(frozenDirectory, true);
            Directory.Delete(movingDirectory, true);
        }
    }

    [Fact]
    public void IncompleteOrWrongRoleRecordingsCannotSupplyAuxiliaryCalibration()
    {
        var directory = Fixture([0.0], complete: false);
        var wrongRole = Fixture([0.0], role: "wheel");
        try
        {
            Assert.Throws<InvalidDataException>(() => AuxReplay.Analyze(directory, ["hold-0"]));
            Assert.Throws<InvalidDataException>(() => AuxReplay.Analyze(wrongRole, ["hold-0"]));
        }
        finally { Directory.Delete(directory, true); Directory.Delete(wrongRole, true); }
    }

    private static string Fixture(double[] angles, int gapAt = -1, int frozenAt = -1,
        bool moving = false, bool complete = true, string role = "aux")
    {
        var directory = Path.Combine(Path.GetTempPath(), "labo-aux-recording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(new
        {
            complete, role, identity = new { Side = 2 }, error = (string?)null, sessionError = (string?)null,
            calibration = new { Source = "factory", accelerationScale = new[] { 1f / 4096, 1f / 4096, 1f / 4096 },
                gyroOffset = new[] { 0f, 0f, 0f }, gyroScale = new[] { 0.1f, 0.1f, 0.1f } }
        }));
        var labels = new List<string> { "time_us,label" };
        for (var pose = 0; pose < angles.Length; pose++)
            labels.Add($"{3_000_000 + pose * 4_000_000L},\"hold-{pose}\"");
        labels.Add($"{3_000_000 + angles.Length * 4_000_000L},\"capture-stop\"");
        File.WriteAllLines(Path.Combine(directory, "actions.csv"), labels);
        using var writer = new BinaryWriter(File.Create(Path.Combine(directory, "hid.bin")));
        writer.Write(Encoding.ASCII.GetBytes("LABORAW1"));
        Write(writer, 1_000_000, 0, Vector3.Zero); // Pre-initialization junk must not enter a hold.
        for (var pose = 0; pose < angles.Length; pose++)
            for (var i = 0; i < 150; i++)
            {
                var angle = (moving ? angles[pose] + i * 0.5 : angles[pose]) * Math.PI / 180;
                var gravity = new Vector3((float)Math.Cos(angle), (float)Math.Sin(angle), 0);
                var us = 3_000_000 + pose * 4_000_000L + i * 15_000L + (gapAt >= 0 && i >= gapAt ? 200_000 : 0);
                var timer = (byte)(((frozenAt >= 0 && i >= frozenAt ? frozenAt : i) * 3
                    + (gapAt >= 0 && i >= gapAt ? 40 : 0)) & 255);
                Write(writer, us, timer, gravity);
            }
        return directory;
    }

    private static void Write(BinaryWriter writer, long us, byte timer, Vector3 gravity)
    {
        var data = new byte[49]; data[0] = 0x30; data[1] = timer;
        for (var i = 0; i < 3; i++)
        {
            var value = i == 2 ? gravity : new Vector3(7, 7, 7); // The replay must choose the packet's last sample.
            var offset = 13 + i * 12;
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset), (short)Math.Round(value.X * 4096));
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 2), (short)Math.Round(value.Y * 4096));
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 4), (short)Math.Round(value.Z * 4096));
        }
        writer.Write(us); writer.Write(false); writer.Write(data.Length); writer.Write(data);
    }
}
