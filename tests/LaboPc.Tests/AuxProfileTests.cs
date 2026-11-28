using System.Numerics;
using System.Text.Json;
using LaboPc.Core;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class AuxProfileTests
{
    [Fact]
    public void RoundTripPreservesDesignCenterAndRearRestAndRejectsIncompleteProfiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "labo-aux-profile-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "aux-plane.json");
        try
        {
            Assert.Null(AuxProfileStore.Load(path));
            var original = new AuxTiltCalibration(Gravity(0, 0), Gravity(30, 0),
                Gravity(0, -35), Gravity(0, 40), Gravity(-20, 0), 0.27, 0.05, 15, 15, true);
            Assert.Throws<ArgumentException>(() => AuxProfileStore.Save(Path.Combine(directory, "AUX.json"), original));
            AuxProfileStore.Save(path, original);
            var loaded = AuxProfileStore.Load(path)!;
            Assert.Equal(original.CenterGravity, loaded.CenterGravity);
            Assert.Equal(original.ReleasedGravity, loaded.ReleasedGravity);
            Assert.NotEqual(loaded.CenterGravity, loaded.ReleasedGravity);
            Assert.Equal(0.27, loaded.BrakeDeadzone); Assert.Equal(0.05, loaded.FullBrakeDeadzone);
            Assert.Equal(15, loaded.ForwardOvertravelDegrees);
            Assert.Equal(15, loaded.LateralOvertravelDegrees); Assert.True(loaded.FilterBrakeOnset);
            var legacy = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            legacy.Remove("ForwardOvertravelDegrees"); legacy.Remove("LateralOvertravelDegrees"); legacy.Remove("FilterBrakeOnset");
            File.WriteAllText(path, legacy.ToJsonString());
            Assert.Equal(10, AuxProfileStore.Load(path)!.ForwardOvertravelDegrees);
            Assert.Equal(10, AuxProfileStore.Load(path)!.LateralOvertravelDegrees); Assert.False(AuxProfileStore.Load(path)!.FilterBrakeOnset);
            Assert.Single(Directory.GetFiles(directory));
            var tracker = new AuxTiltTracker(loaded);
            Assert.False(tracker.Current.Valid); // Loading geometry never restores an armed controller.
            File.WriteAllText(path, JsonSerializer.Serialize(new { Version = 1, CenterG = new[] { 1, 0, 0 } }));
            Assert.Throws<InvalidDataException>(() => AuxProfileStore.Load(path));
            File.WriteAllText(path, "{\"Version\":2}");
            Assert.Throws<InvalidDataException>(() => AuxProfileStore.Load(path));
        }
        finally { Directory.Delete(directory, true); }
    }
    private static Vector3 Gravity(double forward, double right) =>
        Vector3.Normalize(new(1, (float)-Math.Tan(forward * Math.PI / 180), (float)Math.Tan(right * Math.PI / 180)));
}
