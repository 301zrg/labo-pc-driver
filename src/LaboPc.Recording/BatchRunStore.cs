using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LaboPc.Core;

namespace LaboPc.Recording;

public sealed class BatchAttempt
{
    public required string Id { get; init; }
    public required string PlanId { get; init; }
    public required string Title { get; init; }
    public required string Component { get; init; }
    public required string InstallationFace { get; init; }
    public required string WheelReference { get; init; }
    public required string DirectoryPath { get; init; }
    public string Status { get; set; } = "Preparing";
    public string Assessment { get; set; } = "AwaitingData";
    public string? Error { get; set; }
    public string? RecordingPath { get; set; }
    public string? DeviceMac { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public BatchSensorSummary? Signals { get; set; }
    public string HumanStatus { get; set; } = "Unconfirmed";
    public int? ActualCycles { get; set; }
    public string HumanNotes { get; set; } = "";
    public DateTimeOffset? HumanConfirmedAt { get; set; }
    public List<CueEvidence> Cues { get; init; } = [];
}
public sealed class CueEvidence
{
    public required int Index { get; init; }
    public required TestCue Cue { get; init; }
    public required long DisplayRequestedUs { get; init; }
    public long? IntervalStartedUs { get; set; }
    public long? IntervalEndedUs { get; set; }
    public string Meaning { get; init; } = "Program cue only; not proof that physical position was reached";
}

public sealed class BatchRunStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly List<BatchAttempt> attempts = [];
    public string DirectoryPath { get; }
    public string ProfileDirectory => Path.Combine(DirectoryPath, "profiles");
    public BatchRunStore(string projectRoot)
    {
        DirectoryPath = Path.Combine(Path.GetFullPath(projectRoot), "test-runs",
            $"{DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..40]);
        Directory.CreateDirectory(ProfileDirectory);
        foreach (var name in new[] { "pedal.json", "aux-plane-wide-zero-candidate-20261006.json" })
        {
            var source = Path.Combine(projectRoot, "profiles", name);
            if (File.Exists(source)) File.Copy(source, Path.Combine(ProfileDirectory, name));
        }
        var assemblies = new[] { typeof(LocalCueRunner).Assembly.Location, typeof(BatchRunStore).Assembly.Location,
            typeof(LaboPc.JoyCon.JoyConSession).Assembly.Location,
            System.Reflection.Assembly.GetEntryAssembly()?.Location ?? "" }.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        AtomicJson(Path.Combine(DirectoryPath, "run.json"), new {
            format = "labo-local-test-v1", createdAt = DateTimeOffset.UtcNow,
            clientTimezone = "+08:00", profilesFrozen = true, gameOutputEnabled = false,
            profileHashes = Directory.GetFiles(ProfileDirectory).ToDictionary(file => Path.GetFileName(file)!,
                file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))),
            programHashes = assemblies.ToDictionary(file => Path.GetFileName(file)!,
                file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))),
            cueMeaning = "Prompts describe requested actions, not observed physical actions.",
            installationFace = "A/B are user-reported within this run; historical profiles have unknown mounting orientation.",
            plans = TestPlanCatalog.All });
        Save();
    }
    public BatchAttempt Add(LocalTestPlan plan, string face, string wheelReference)
    {
        var id = $"{attempts.Count + 1:D3}-{plan.Id}-{Guid.NewGuid().ToString("N")[..6]}";
        var attempt = new BatchAttempt { Id = id, PlanId = plan.Id, Title = plan.Title,
            Component = plan.Component, InstallationFace = face, WheelReference = wheelReference,
            DirectoryPath = Path.Combine(DirectoryPath, id) };
        Directory.CreateDirectory(attempt.DirectoryPath);
        attempts.Add(attempt); Save(); return attempt;
    }
    public void Save()
    {
        foreach (var attempt in attempts) AtomicJson(Path.Combine(attempt.DirectoryPath, "attempt.json"), attempt);
        AtomicJson(Path.Combine(DirectoryPath, "results.json"), new { format = "labo-local-results-v1", attempts });
        var report = new StringBuilder("# 本地批量测试记录\n\n");
        report.AppendLine("提示记录不等于实物到位。未确认、异常、标定不匹配和IR诊断不计为映射通过。\n");
        report.AppendLine("| 编号 | 项目 | 安装面 | 采集状态 | 信号判断 | 用户确认 |");
        report.AppendLine("| --- | --- | --- | --- | --- | --- |");
        foreach (var a in attempts)
        {
            report.AppendLine($"| {a.Id} | {a.Title} | {a.InstallationFace} | {a.Status} | {a.Assessment} | {a.HumanStatus} |");
            if (a.Error is not null) report.AppendLine($"\n{a.Id}：{a.Error.Replace("\n", " ")}\n");
        }
        AtomicText(Path.Combine(DirectoryPath, "report.md"), report.ToString());
    }
    public static void Confirm(BatchAttempt attempt, string humanStatus, int? actualCycles, string notes)
    {
        if (humanStatus is not ("CompletedAsPrompted" or "Deviation" or "MechanicalImpossible" or "Skipped"))
            throw new ArgumentException("请选择实际完成情况。");
        if (actualCycles < 0) throw new ArgumentException("动作次数不能是负数。");
        var plan = TestPlanCatalog.All.Single(p => p.Id == attempt.PlanId);
        if (humanStatus == "CompletedAsPrompted" && plan.ExpectedCycles is int expected)
        {
            if (actualCycles is null) throw new ArgumentException("请填写实际完成次数。");
            if (actualCycles != expected) humanStatus = "Deviation";
        }
        attempt.HumanStatus = humanStatus; attempt.ActualCycles = actualCycles; attempt.HumanNotes = notes.Trim();
        attempt.HumanConfirmedAt = DateTimeOffset.UtcNow;
    }
    public static string Assess(LocalTestPlan plan, BatchSensorSummary? s, string status)
    {
        if (status != "Completed") return status == "Skipped" ? "Skipped" : "CaptureIncomplete";
        if (s is null || s.InputReports == 0 || s.Fault is not null) return "CommunicationFailure";
        if (plan.Infrared) return s.IrFrames == 0 ? "NoIrFrames" : "IrDiagnosticOnly";
        if (plan.Id.EndsWith("-key", StringComparison.Ordinal))
            return s.RPresses == 3 && s.RReleases == 3 && s.ZRPresses == 0 ? "SignalsMatchExpected" : "ButtonMismatch";
        if (!plan.AnalyzeAxes) return "DiagnosticOnly";
        if (!s.AxisAnalysisEnabled) return "CalibrationMismatchDiagnostic";
        if (s.FinalValid != true) return "MappingFailure";
        return plan.Id switch {
            "plane-lateral" => s.ShiftsUp == 3 && s.ShiftsDown == 3 && s.MaximumPrimary == 0
                ? "SignalsMatchExpected" : "MappingFailure",
            "plane-brake" => s.FullPresses == 3 && s.FullReleases == 3 && s.ShiftsUp == 0 && s.ShiftsDown == 0 && s.FinalPrimary == 0
                ? "SignalsMatchExpected" : "MappingFailure",
            "pedal-cycles" => s.FullPresses == 20 && s.FullReleases == 20 && s.FinalPrimary == 0
                ? "SignalsMatchExpected" : "MappingFailure",
            _ => "NeedsOfflineReview"
        };
    }
    public static void WriteSemanticTrace(string directory, IEnumerable<BatchSemanticSample> samples)
    {
        using var writer = new StreamWriter(Path.Combine(directory, "semantic.csv"), false, new UTF8Encoding(false));
        writer.WriteLine("received_us,source_us,valid,primary,secondary,event,buttons_hex");
        foreach (var s in samples)
            writer.WriteLine(string.Join(",", s.ReceivedUs, s.SourceUs, s.Valid?.ToString() ?? "",
                s.Primary?.ToString("R", CultureInfo.InvariantCulture) ?? "", s.Secondary?.ToString("R", CultureInfo.InvariantCulture) ?? "",
                s.Event, s.Buttons.ToString("X6", CultureInfo.InvariantCulture)));
    }
    public static void AtomicJson(string path, object value) => AtomicText(path, JsonSerializer.Serialize(value, JsonOptions));
    private static void AtomicText(string path, string text)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, text, new UTF8Encoding(false)); File.Move(temporary, path, overwrite: true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
