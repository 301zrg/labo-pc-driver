using System.Text.Json;
using LaboPc.Core;
using LaboPc.Recording;
using Xunit;

namespace LaboPc.Tests;

public sealed class BatchStorageTests
{
    [Fact]
    public void SnapshotsStayFrozenAndUnconfirmedPromptDoesNotBecomeHumanEvidence()
    {
        var temporary = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "labo-batch-storage-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(Path.Combine(temporary, "profiles"));
        try
        {
            var profile = Path.Combine(temporary, "profiles", "pedal.json");
            File.WriteAllText(profile, "{\"sentinel\":\"before\"}");
            var store = new BatchRunStore(temporary);
            var plan = TestPlanCatalog.All.Single(p => p.Id == "plane-lateral");
            var attempt = store.Add(plan, "B", "参考中心");
            attempt.Status = "Running";
            attempt.Cues.Add(new() { Index = 0, Cue = plan.Cues[0], DisplayRequestedUs = 1_000_000 });
            store.Save();
            File.WriteAllText(profile, "{\"sentinel\":\"after\"}");
            Assert.Equal("{\"sentinel\":\"before\"}", File.ReadAllText(Path.Combine(store.ProfileDirectory, "pedal.json")));
            using (var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(store.DirectoryPath, "results.json"))))
            {
                var a = saved.RootElement.GetProperty("attempts")[0];
                Assert.Equal("Unconfirmed", a.GetProperty("HumanStatus").GetString());
                Assert.Equal(JsonValueKind.Null, a.GetProperty("ActualCycles").ValueKind);
                Assert.Equal("Running", a.GetProperty("Status").GetString());
                Assert.Equal(1_000_000, a.GetProperty("Cues")[0].GetProperty("DisplayRequestedUs").GetInt64());
            }
            attempt.Status = "Failed"; attempt.Error = "真实断流";
            BatchRunStore.Confirm(attempt, "Deviation", 1, "只完成一次");
            store.Save();
            using var final = JsonDocument.Parse(File.ReadAllText(Path.Combine(attempt.DirectoryPath, "attempt.json")));
            Assert.Equal("Failed", final.RootElement.GetProperty("Status").GetString());
            Assert.Equal("Deviation", final.RootElement.GetProperty("HumanStatus").GetString());
            Assert.Equal("真实断流", final.RootElement.GetProperty("Error").GetString());
        }
        finally
        {
            var prefix = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!temporary.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                || !Path.GetFileName(temporary).StartsWith("labo-batch-storage-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected test cleanup directory.");
            Directory.Delete(temporary, recursive: true);
        }
    }
}
