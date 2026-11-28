using System.Text;
using LaboPc.Core;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class IrGeometryTests
{
    [Fact]
    public void ProjectiveCoordinatesRecoverKnownPerspectiveAndRejectSingularCorners()
    {
        static IrPoint Camera(double u, double v) => new((30 + 12 * u + 2 * v) / (1 + .08 * u + .03 * v),
            (18 + u + 11 * v) / (1 + .08 * u + .03 * v));
        var map = IrProjectiveMap.ToUnitSquare([Camera(0, 0), Camera(1, 0), Camera(1, 1), Camera(0, 1)]);
        Assert.NotNull(map);
        foreach (var p in new[] { new IrPoint(.3, .7), new(-.8, -1.2), new(2, .4) })
        {
            var actual = map.Map(Camera(p.X, p.Y))!.Value;
            Assert.InRange(Math.Abs(actual.X - p.X), 0, 1e-9);
            Assert.InRange(Math.Abs(actual.Y - p.Y), 0, 1e-9);
        }
        Assert.Null(IrProjectiveMap.ToUnitSquare([new(1, 1), new(2, 2), new(3, 3), new(4, 4)]));
        Assert.Null(IrProjectiveMap.ToUnitSquare([new(double.NaN, 1), new(2, 3), new(4, 5), new(1, 7)]));
    }

    [Theory]
    [InlineData(0, 1, 0, 0)]
    [InlineData(20, 1.2, 3, 1)]
    [InlineData(-18, .85, -3, 2)]
    public void ReferenceCoordinatesSurviveTranslationScaleAndModerateRotation(double angle, double scale, double dx, double dy)
    {
        var radians = angle * Math.PI / 180;
        IrPoint Camera(double u, double v)
        {
            var x = (u - .5) * 8 * scale; var y = (v - .5) * 8 * scale;
            return new(39 + dx + x * Math.Cos(radians) - y * Math.Sin(radians),
                27 + dy + x * Math.Sin(radians) + y * Math.Cos(radians));
        }
        var points = new[] { Camera(0, 0), Camera(1, 0), Camera(1, 1), Camera(0, 1), Camera(-.8, -1.2) };
        foreach (byte threshold in new byte[] { 30, 40, 60 })
        {
            var result = IrMarkerGeometry.Analyze(Render(points), 80, 60, threshold);
            Assert.Equal("ReferenceFound", result.Status);
            var marker = Assert.Single(result.RelativeMarkers);
            Assert.InRange(Math.Abs(marker.U + .8), 0, .12);
            Assert.InRange(Math.Abs(marker.V + 1.2), 0, .12);
        }
    }

    [Fact]
    public void MissingMergedOrEquallyPlausibleReferencesRemainUnknown()
    {
        Assert.Null(IrMarkerGeometry.Analyze(new byte[4800], 80, 60).Reference);
        Assert.Null(IrMarkerGeometry.Analyze(Render([new(35, 23), new(43, 23), new(43, 31)]), 80, 60).Reference);
        var saturated = Enumerable.Repeat((byte)255, 4800).ToArray();
        Assert.Null(IrMarkerGeometry.Analyze(saturated, 80, 60).Reference);
        var equalSquares = Render([new(27, 25), new(37, 25), new(37, 35), new(27, 35),
            new(43, 25), new(53, 25), new(53, 35), new(43, 35)]);
        Assert.Equal("AmbiguousReference", IrMarkerGeometry.Analyze(equalSquares, 80, 60).Status);
    }

    [Theory]
    [InlineData(-180)]
    [InlineData(-90)]
    [InlineData(-45)]
    [InlineData(45)]
    [InlineData(90)]
    [InlineData(180)]
    public void ImuOrientationKeepsPhysicalMarkerCoordinatesAcrossQuarterTurns(double angle)
    {
        var radians = angle * Math.PI / 180;
        IrPoint Camera(double u, double v)
        {
            var x = (u - .5) * 8; var y = (v - .5) * 8;
            return new(40 + x * Math.Cos(radians) - y * Math.Sin(radians),
                30 + x * Math.Sin(radians) + y * Math.Cos(radians));
        }
        var result = IrMarkerGeometry.Analyze(Render([Camera(0, 0), Camera(1, 0), Camera(1, 1),
            Camera(0, 1), Camera(-.8, -1.2)]), 80, 60);
        var aligned = IrMarkerGeometry.Orient(result, angle);
        var marker = Assert.Single(aligned.RelativeMarkers);
        Assert.InRange(Math.Abs(marker.U + .8), 0, .12);
        Assert.InRange(Math.Abs(marker.V + 1.2), 0, .12);
    }

    [Fact]
    public void OrientationDisagreementRemainsUnknownInsteadOfPickingQuarterTurn()
    {
        var result = IrMarkerGeometry.Analyze(Render([new(35, 23), new(43, 23), new(43, 31), new(35, 31), new(28, 13)]), 80, 60);
        var aligned = IrMarkerGeometry.Orient(result, 45);
        Assert.Null(aligned.Reference); Assert.Empty(aligned.RelativeMarkers);
        Assert.Equal("OrientationMismatch", aligned.Status);
    }

    [Fact]
    public void ReplayPreservesStaleFramesAsDiagnosisAndExcludesBoundaryCrossingFramesFromHolds()
    {
        var temp = Path.Combine(Path.GetTempPath(), "labo-ir-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var recording = Path.Combine(temp, "input"); Directory.CreateDirectory(Path.Combine(recording, "ir"));
            File.WriteAllText(Path.Combine(recording, "manifest.json"), "{\"complete\":true,\"role\":\"wheel\",\"identity\":{\"Side\":2}}");
            File.WriteAllText(Path.Combine(recording, "actions.csv"), "time_us,label\n1000000,\"released\"\n2000000,\"next\"\n");
            File.WriteAllText(Path.Combine(recording, "frames.csv"),
                "sequence,first_fragment_us,completed_us,assembly_ms,width,height,file\n1,1600000,1850000,250,80,60,ir/1.pgm\n2,1900000,2100000,200,80,60,ir/2.pgm\n");
            var pixels = Render([new(35, 23), new(43, 23), new(43, 31), new(35, 31), new(28, 13)]);
            var pgm = Encoding.ASCII.GetBytes("P5\n80 60\n255\n").Concat(pixels).ToArray();
            File.WriteAllBytes(Path.Combine(recording, "ir/1.pgm"), pgm);
            File.WriteAllBytes(Path.Combine(recording, "ir/2.pgm"), pgm);
            var output = Path.Combine(temp, "analysis");
            var result = IrGeometryReplay.Analyze(recording, output);
            Assert.Equal(2, result.Frames); Assert.Equal(2, result.References);
            Assert.Equal(0, result.FreshAtCompletion);
            var hold = Assert.Single(result.Holds); Assert.Equal(1, hold.Frames); Assert.Equal("released", hold.Label);
            Assert.Contains("1600000,1850000,250", File.ReadAllText(Path.Combine(output, "geometry.csv")));
            Assert.Throws<IOException>(() => IrGeometryReplay.Analyze(recording, output));
            Assert.Throws<ArgumentException>(() => IrGeometryReplay.Analyze(recording, Path.Combine(recording, "analysis")));
            Assert.Throws<InvalidDataException>(() => IrGeometryReplay.ReadProjectPgm(pgm[..^1], 80, 60));

            // The same physical marker appears below/right with a 180-degree camera turn.
            var flipped = Encoding.ASCII.GetBytes("P5\n80 60\n255\n").Concat(
                Render([new(35, 23), new(43, 23), new(43, 31), new(35, 31), new(50, 41)])).ToArray();
            File.WriteAllBytes(Path.Combine(recording, "ir/1.pgm"), flipped);
            File.WriteAllBytes(Path.Combine(recording, "ir/2.pgm"), flipped);
            using (var imu = new StreamWriter(Path.Combine(recording, "imu.csv")))
            {
                imu.WriteLine("received_us,device_timer,sample_index,sample_relative_ms,ax_raw,ay_raw,az_raw,gx_raw,gy_raw,gz_raw,ax_g,ay_g,az_g,gx_dps,gy_dps,gz_dps,calibration");
                for (var i = 0; i < 100; i++)
                    imu.WriteLine($"{1_000_000 + i * 15000},{i * 3 % 256},2,0,0,0,0,0,0,0,0,-1,0,0,0,0,factory");
            }
            var aligned = IrGeometryReplay.Analyze(recording, Path.Combine(temp, "aligned"), alignImu: true);
            Assert.Equal(2, aligned.PullCandidates); Assert.Equal(0, aligned.FreshAtCompletion);
            Assert.Equal(1, Assert.Single(aligned.Holds).Frames);
            Assert.Contains("imu.csv", aligned.InputHashes.Keys);
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }

    [Fact]
    public void ResearchCaptureReusesThreeCyclesAndNeverEnablesAxisMapping()
    {
        var plan = Assert.Single(TestPlanCatalog.IrResearch, p => p.Id == "car-pull");
        Assert.Equal("car-pull", plan.Id); Assert.True(plan.Infrared); Assert.False(plan.AnalyzeAxes);
        Assert.Equal(3, plan.ExpectedCycles);
        Assert.Equal(3, plan.Cues.Count(c => c.Target == "car-pull" && c.Phase == "hold"));
        Assert.Equal(3, plan.Cues.Count(c => c.Target == "car-pull-released" && c.Phase == "hold"));
    }

    [Fact]
    public void ResearchIncludesConcurrentTurningAndUninterruptedIdleObservation()
    {
        var combined = Assert.Single(TestPlanCatalog.IrResearch, p => p.Id == "car-turn-pull");
        Assert.True(combined.Infrared); Assert.False(combined.AnalyzeAxes);
        Assert.Equal(3, combined.Cues.Count(c => c.Target == "wheel-turn-pulling"));
        Assert.Equal(3, combined.Cues.Count(c => c.Target == "wheel-return-releasing"));
        var idle = Assert.Single(TestPlanCatalog.IrResearch, p => p.Id == "car-ir-idle");
        Assert.True(idle.Infrared); Assert.True(idle.DurationSeconds > 15 * 60);
        Assert.All(TestPlanCatalog.IrResearch, p => Assert.Contains(p, TestPlanCatalog.All));
    }

    private static byte[] Render(IReadOnlyList<IrPoint> points)
    {
        var pixels = new byte[80 * 60];
        for (var y = 0; y < 60; y++)
        for (var x = 0; x < 80; x++)
        {
            var value = points.Max(p => 180 * Math.Exp(-((x - p.X) * (x - p.X) + (y - p.Y) * (y - p.Y)) / 1.5));
            pixels[y * 80 + x] = (byte)Math.Round(value);
        }
        return pixels;
    }
}
