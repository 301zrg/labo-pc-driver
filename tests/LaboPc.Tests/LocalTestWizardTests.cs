using LaboPc.Core;
using LaboPc.JoyCon;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class LocalTestWizardTests
{
    private sealed class FakeClock : ITestClock
    {
        public long NowUs { get; set; } = 1_000_000;
        public Action? OnDelay { get; set; }
        public Task DelayAsync(int milliseconds, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            NowUs += milliseconds * 1000L; OnDelay?.Invoke();
            cancellationToken.ThrowIfCancellationRequested(); return Task.CompletedTask;
        }
    }
    [Fact]
    public async Task DelayedDisplayGetsFullIntervalRatherThanCatchUp()
    {
        var clock = new FakeClock(); var intervals = new List<(long Start, long End)>();
        var cues = new[] { new TestCue("left", "move", "左", 1000), new TestCue("right", "move", "右", 1000) };
        await new LocalCueRunner(clock).RunAsync(cues, _ => { clock.NowUs += 400_000; return Task.CompletedTask; },
            () => null, (n, end) => { intervals.Add((n.DisplayedUs, end)); return Task.CompletedTask; }, CancellationToken.None);
        Assert.Equal(2, intervals.Count);
        Assert.All(intervals, item => Assert.Equal(1_000_000, item.End - item.Start));
        Assert.Equal(3_800_000, clock.NowUs);
    }
    [Fact]
    public async Task BlockedPromptStopsInsteadOfIssuingFollowingAction()
    {
        var clock = new FakeClock(); var displays = 0; var completed = 0;
        var cues = new[] { new TestCue("left", "move", "左", 1000), new TestCue("right", "move", "右", 1000) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new LocalCueRunner(clock).RunAsync(cues,
            _ => { displays++; clock.NowUs += 600_000; return Task.CompletedTask; }, () => null,
            (_, _) => { completed++; return Task.CompletedTask; }, CancellationToken.None));
        Assert.Equal(1, displays); Assert.Equal(0, completed);
    }
    [Fact]
    public async Task FaultDuringHoldStopsAndDoesNotMarkHoldComplete()
    {
        var clock = new FakeClock(); var displays = 0; var completed = 0;
        var cues = new[] { new TestCue("hold", "hold", "保持", 1000), new TestCue("release", "move", "松开", 1000) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new LocalCueRunner(clock).RunAsync(cues,
            _ => { displays++; return Task.CompletedTask; }, () => clock.NowUs >= 1_100_000 ? "断流" : null,
            (_, _) => { completed++; return Task.CompletedTask; }, CancellationToken.None));
        Assert.Equal(1, displays); Assert.Equal(0, completed);
    }
    [Fact]
    public async Task CancellationDoesNotCompleteCurrentCueOrStartNext()
    {
        var clock = new FakeClock(); using var cancel = new CancellationTokenSource();
        clock.OnDelay = cancel.Cancel; var complete = 0; var shown = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new LocalCueRunner(clock).RunAsync(
            [new("left", "move", "左", 1000), new("right", "move", "右", 1000)],
            _ => { shown++; return Task.CompletedTask; }, () => null,
            (_, _) => { complete++; return Task.CompletedTask; }, cancel.Token));
        Assert.Equal(1, shown); Assert.Equal(0, complete);
    }
    [Fact]
    public void MissingReportsExpireWithoutNeedForAnotherPacket()
    {
        var health = new InputFreshnessMonitor(); health.Begin(1_000_000, 0);
        Assert.Null(health.Check(1_149_999)); Assert.NotNull(health.Check(1_150_001));
    }
    [Fact]
    public void FreshHostPacketsCannotKeepFrozenSensorTimerAlive()
    {
        var health = new InputFreshnessMonitor(); health.Begin(1_000_000, 1);
        health.Observe(1_100_000, 1); Assert.Null(health.Check(1_100_000));
        health.Observe(1_160_000, 1); Assert.NotNull(health.Check(1_160_000));
    }
    [Fact]
    public void GapFaultRemainsLatchedAfterPacketsResume()
    {
        var health = new InputFreshnessMonitor(); health.Begin(1_000_000, 1);
        health.Observe(1_151_000, 4); Assert.NotNull(health.Check(1_151_000));
        health.Observe(1_166_000, 7); Assert.NotNull(health.Check(1_166_000));
    }
    [Fact]
    public void TimerWrapIsNormalAndExplicitNewAttemptCanResume()
    {
        var health = new InputFreshnessMonitor(); health.Begin(1_000_000, 255);
        health.Observe(1_005_000, 0); Assert.Null(health.Check(1_005_000));
        Assert.NotNull(health.Check(1_200_000));
        health.Begin(2_000_000, 10); health.Observe(2_015_000, 13); Assert.Null(health.Check(2_015_000));
    }
    [Fact]
    public void CatalogSeparatesInfraredTriggerFromPhysicalKeyAndSubmarineFromAxes()
    {
        Assert.False(Plan("plane-key").Infrared); Assert.True(Plan("plane-trigger").Infrared);
        Assert.True(Plan("sub-button").Infrared);
        Assert.False(Plan("sub-left-wheel").AnalyzeAxes); Assert.False(Plan("sub-right-wheel").AnalyzeAxes);
        Assert.Equal(TestPlanCatalog.All.Count, TestPlanCatalog.All.Select(p => p.Id).Distinct().Count());
        Assert.All(TestPlanCatalog.All, p => Assert.All(p.Cues, c => Assert.InRange(c.DurationMs, 100, 1_800_000)));
    }
    [Fact]
    public void CatalogHasExactRequestedCyclesAndDistinctReleaseTargets()
    {
        Assert.Equal(20, Plan("pedal-cycles").Cues.Count(c => c.Target == "pedal-full" && c.Phase == "hold"));
        Assert.Equal(3, Plan("plane-lateral").Cues.Count(c => c.Target == "plane-left" && c.Phase == "hold"));
        Assert.Equal(3, Plan("plane-lateral").Cues.Count(c => c.Target == "plane-right" && c.Phase == "hold"));
        Assert.Equal(3, Plan("plane-trigger").Cues.Count(c => c.Target == "plane-trigger" && c.Phase == "hold"));
        Assert.Equal(3, Plan("plane-trigger").Cues.Count(c => c.Target == "plane-trigger-released" && c.Phase == "hold"));
    }
    [Fact]
    public void NamedButtonsUseActualReportBitsAndDoNotBorrowOtherSidesButtons()
    {
        var bytes = new byte[49]; bytes[0] = 0x30; bytes[3] = 0x40;
        var input = ReportDecoder.Decode(bytes, JoyConSide.Right)!;
        Assert.Equal("R", JoyConButtons.Describe(input.Buttons, JoyConSide.Right));
        bytes[3] = 0x80;
        Assert.Equal("ZR", JoyConButtons.Describe(ReportDecoder.Decode(bytes, JoyConSide.Right)!.Buttons, JoyConSide.Right));
        Assert.Equal("全部松开", JoyConButtons.Describe(0x40, JoyConSide.Left));
    }
    private static BatchSensorSummary Signals(bool axis = true, double peak = 0) =>
        new(true, axis, "", 100, 15, 0, 0, 0, 0, 0, 0, 3, 3, peak, -1, 1, 0, true, 0, 0, 0, null);
    private static LocalTestPlan Plan(string id) => TestPlanCatalog.All.Single(p => p.Id == id);
    [Fact]
    public void TinyBrakePulseFailsPureLateralDespiteCorrectCounts()
    {
        Assert.Equal("SignalsMatchExpected", BatchRunStore.Assess(Plan("plane-lateral"), Signals(), "Completed"));
        Assert.Equal("MappingFailure", BatchRunStore.Assess(Plan("plane-lateral"), Signals(peak: 0.01), "Completed"));
        Assert.Equal("CaptureIncomplete", BatchRunStore.Assess(Plan("plane-lateral"), Signals(), "Failed"));
    }
    [Fact]
    public void MismatchedCalibrationAndOldInfraredAreNeverMappingPasses()
    {
        Assert.Equal("CalibrationMismatchDiagnostic", BatchRunStore.Assess(Plan("plane-lateral"), Signals(axis: false), "Completed"));
        var ir = Signals() with { IrFrames = 20, IrFramesOver150Ms = 20 };
        Assert.Equal("IrDiagnosticOnly", BatchRunStore.Assess(Plan("plane-trigger"), ir, "Completed"));
    }
    [Fact]
    public void ProgramCuesCannotSupplyPhysicalCompletionAndWrongCountsBecomeDeviation()
    {
        var attempt = new BatchAttempt { Id = "1", PlanId = "plane-lateral", Title = "", Component = "飞机",
            InstallationFace = "A", WheelReference = "", DirectoryPath = "unused", Status = "Completed" };
        attempt.Cues.Add(new() { Index = 0, Cue = new("left", "hold", "保持", 2000), DisplayRequestedUs = 1_000_000 });
        Assert.Equal("Unconfirmed", attempt.HumanStatus); Assert.Null(attempt.ActualCycles);
        Assert.Throws<ArgumentException>(() => BatchRunStore.Confirm(attempt, "CompletedAsPrompted", null, ""));
        BatchRunStore.Confirm(attempt, "CompletedAsPrompted", 6, "实际多做一组");
        Assert.Equal("Deviation", attempt.HumanStatus); Assert.Equal(6, attempt.ActualCycles);
        Assert.Equal("Completed", attempt.Status); // Human notes do not overwrite the capture result.
    }
}
