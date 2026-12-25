using Shouldly;
using TwoSolution.LocalAiPilot.Domain;

namespace TwoSolution.LocalAiPilot.Tests;

/// <summary>The scenario comparison against the real leaderboards (ADR 0009) on recorded data: no gross outlier. With
/// LAP_SCENARIO_REPORT set, the run writes the report (before = the baseline file, after = this run).</summary>
public sealed class ScenarioTests
{
    /// <summary>The gross outliers this run may have: 88 before the fixes, 10 after; docs/evaluation/scenario-fixes.md
    /// explains each accepted one. A change that adds an outlier fails here.</summary>
    const int AcceptedOutliers = 10;

    [Fact]
    public async Task NoGrossOutlierAgainstTheLeaderboards()
    {
        var ct = TestContext.Current.CancellationToken;
        var h = await ScenarioHarness.LoadAsync(ct: ct);
        h.Gallery.Count.ShouldBeGreaterThan(1000);
        h.Book.ShouldNotBeNull();
        var outcomes = h.Profiles.SelectMany(p => h.UseCaseSets.Select(c => h.Run(p, c))).ToList();
        outcomes.Count.ShouldBe(h.Profiles.Count * h.UseCaseSets.Count);

        var report = Environment.GetEnvironmentVariable("LAP_SCENARIO_REPORT");
        if (!string.IsNullOrWhiteSpace(report))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(report, FakeHttp.Repo()))!;
            Directory.CreateDirectory(dir);
            var baselineFile = Path.Combine(dir, "scenario-baseline.json");
            var baseline = Environment.GetEnvironmentVariable("LAP_SCENARIO_BASELINE") == "write" || !File.Exists(baselineFile)
                ? outcomes : System.Text.Json.JsonSerializer.Deserialize<List<ScenarioHarness.Outcome>>(await File.ReadAllTextAsync(baselineFile, ct), Json)!;
            if (Environment.GetEnvironmentVariable("LAP_SCENARIO_BASELINE") == "write")
                await File.WriteAllTextAsync(baselineFile, System.Text.Json.JsonSerializer.Serialize(outcomes, Json), ct);
            var fixesFile = Path.Combine(dir, "scenario-fixes.md");
            var fixes = File.Exists(fixesFile) ? await File.ReadAllTextAsync(fixesFile, ct) : "None yet.";
            await File.WriteAllTextAsync(Path.GetFullPath(report, FakeHttp.Repo()), ScenarioHarness.Report(baseline, outcomes, fixes), ct);
        }
        outcomes.Count(o => o.Outlier is not null).ShouldBeLessThanOrEqualTo(AcceptedOutliers,
            string.Join("\n", outcomes.Where(o => o.Outlier is not null).Select(o => $"{o.Profile} {string.Join("+", o.UseCases)}: {o.Outlier}")));
    }

    static readonly System.Text.Json.JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = false };
}
