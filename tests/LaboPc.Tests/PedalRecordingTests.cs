using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class PedalRecordingTests
{
    [Fact]
    public void ReferencesExcludeInitializationAndRequireCorrectStationaryLabels()
    {
        var directory = Fixture("pedal-full", Enumerable.Repeat(40.0, 60).ToArray());
        try
        {
            var observed = PedalReplay.ObserveReference(directory, "pedal-full");
            Assert.InRange(observed.Samples, 30, 36);
            Assert.InRange(observed.Gravity().Length(), 0.99f, 1.01f);
            Assert.Throws<InvalidDataException>(() => PedalReplay.ObserveReference(directory, "pedal-released"));
            // A moving interval may look plausible on average, but cannot define an endpoint.
            var moving = Fixture("pedal-full", Enumerable.Range(0, 100).Select(i => i * 0.5).ToArray());
            try { Assert.Throws<InvalidDataException>(() => PedalReplay.ObserveReference(moving, "pedal-full")); }
            finally { Directory.Delete(moving, true); }
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void RealPacketReplayCountsPressAndReleaseAndLatchesADataGap()
    {
        var phases = Enumerable.Repeat(0.0, 100).Concat(Enumerable.Range(1, 100).Select(i => i * 0.4))
            .Concat(Enumerable.Repeat(40.0, 100)).Concat(Enumerable.Range(1, 100).Select(i => 40 - i * 0.4))
            .Concat(Enumerable.Repeat(0.0, 100)).ToArray();
        var directory = Fixture("pedal-released", phases);
        try
        {
            var calibration = new PedalCalibration(Gravity(0), Gravity(40));
            var result = PedalReplay.Analyze(directory, calibration);
            Assert.Equal(1, result.Presses); Assert.Equal(1, result.Releases);
            Assert.True(result.FinalValid); Assert.Equal(0, result.RejectedSamples);
            Assert.Equal(0, result.FinalThrottle);
            var frozen = Fixture("pedal-released", phases, frozenAt: 450);
            try
            {
                var stalled = PedalReplay.Analyze(frozen, calibration);
                Assert.False(stalled.FinalValid); Assert.Equal(0, stalled.FinalThrottle);
                Assert.Contains("sensor timer stopped", stalled.LastReason);
            }
            finally { Directory.Delete(frozen, true); }
            var interrupted = Fixture("pedal-released", phases, gapAt: 450);
            try
            {
                var lost = PedalReplay.Analyze(interrupted, calibration);
                Assert.False(lost.FinalValid); Assert.Equal(0, lost.FinalThrottle);
                Assert.True(lost.RejectedSamples > 0);
            }
            finally { Directory.Delete(interrupted, true); }
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void FootImpactUsesAvailableGravityOnlyWithinTheCurrentReport(int invalidTail, bool expectedValid)
    {
        var phases = Enumerable.Repeat(0.0, 120).Concat(Enumerable.Repeat(15.0, 40)).ToArray();
        var directory = Fixture("pedal-released", phases, invalidTail: invalidTail);
        try
        {
            var result = PedalReplay.Analyze(directory, new(Gravity(0), Gravity(40)));
            Assert.Equal(expectedValid, result.FinalValid);
            if (expectedValid) Assert.InRange(result.FinalThrottle, 0.33, 0.40);
            else Assert.Equal(0, result.FinalThrottle);
        }
        finally { Directory.Delete(directory, true); }
    }

    private static string Fixture(string label, double[] phases, int gapAt = -1, int frozenAt = -1, int invalidTail = 0)
    {
        var directory = Path.Combine(Path.GetTempPath(), "labo-pedal-recording-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var stopUs = 3_000_000 + phases.Length * 20_000L + (gapAt >= 0 ? 200_000 : 0);
        File.WriteAllText(Path.Combine(directory, "manifest.json"), JsonSerializer.Serialize(new
        {
            complete = true, role = "pedal", identity = new { Side = 1 }, error = (string?)null, sessionError = (string?)null,
            calibration = new { Source = "factory", accelerationScale = new[] { 1f / 4096, 1f / 4096, 1f / 4096 },
                gyroOffset = new[] { 0f, 0f, 0f }, gyroScale = new[] { 0.1f, 0.1f, 0.1f } }
        }));
        File.WriteAllText(Path.Combine(directory, "actions.csv"),
            $"time_us,label\n3000000,\"{label}\"\n{stopUs},\"capture-stop\"\n");
        using var writer = new BinaryWriter(File.Create(Path.Combine(directory, "hid.bin")));
        writer.Write(Encoding.ASCII.GetBytes("LABORAW1"));
        Write(writer, 1_000_000, 0, Vector3.Zero); // Deliberate pre-initialization junk must not affect reference.
        for (var i = 0; i < phases.Length; i++)
            Write(writer, 3_000_000 + i * 20_000L + (gapAt >= 0 && i >= gapAt ? 200_000 : 0),
                (byte)(((frozenAt >= 0 && i >= frozenAt ? frozenAt : i) * 4 + (gapAt >= 0 && i >= gapAt ? 40 : 0)) & 255),
                Gravity(phases[i]), i >= 120 ? invalidTail : 0);
        return directory;
    }

    private static void Write(BinaryWriter writer, long time, byte timer, Vector3 gravity, int invalidTail = 0)
    {
        var data = new byte[49]; data[0] = 0x30; data[1] = timer;
        for (var i = 0; i < 3; i++)
        {
            if (i >= 3 - invalidTail) gravity = new Vector3(2, 2, 2);
            var offset = 13 + i * 12;
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset), (short)Math.Round(gravity.X * 4096));
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 2), (short)Math.Round(gravity.Y * 4096));
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(offset + 4), (short)Math.Round(gravity.Z * 4096));
        }
        writer.Write(time); writer.Write(false); writer.Write(data.Length); writer.Write(data);
    }

    private static Vector3 Gravity(double degrees) => new((float)Math.Cos(degrees * Math.PI / 180),
        (float)Math.Sin(degrees * Math.PI / 180), 0);
}
