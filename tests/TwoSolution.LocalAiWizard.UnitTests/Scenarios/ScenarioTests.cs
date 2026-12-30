using Shouldly;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The scenario comparison against the real leaderboards (ADR 0009) on recorded data: no gross outlier. With
/// LAP_SCENARIO_REPORT set, the run writes the report (before = the baseline file, after = this run).</summary>
public sealed class ScenarioTests
{
    /// <summary>The gross outliers this run may have: 88 before the fixes, 10 after round 1, 6 after round 3 (ADR 0013), 7 with the whichllm source, 5 with the shipped defaults of ADR 0016 (GPU-only reference, like-for-like); docs/evaluation/scenario-fixes.md
    /// explains each accepted one. A change that adds an outlier fails here.</summary>
    const int AcceptedOutliers = 5;

    [Fact]
    public async Task NoGrossOutlierAgainstTheLeaderboards()
    {
        var ct = TestContext.Current.CancellationToken;
        // LAP_SCENARIO_CONSENSUS=off reproduces the round before the consensus check (ADR 0012)
        var weights = Environment.GetEnvironmentVariable("LAP_SCENARIO_CONSENSUS") == "off"
            ? Weights.Default with { ConsensusRules = new ConsensusSettings(Enabled: false) } : Weights.Default;
        var h = await ScenarioHarness.LoadAsync(weights, ct);
        h.Gallery.Count.ShouldBeGreaterThan(1000);
        h.Book.ShouldNotBeNull();
        // the shipped defaults against both references (ADR 0009): the GPU-only fit rule of rounds 1-4 (like-for-like
        // with round 4, the one the accepted outliers count) and the GPU + RAM rule of rounds 5-6
        h.SplitReference = true;
        var splitOutcomes = h.Profiles.SelectMany(p => h.UseCaseSets.Select(c => h.Run(p, c, weights))).ToList();
        h.SplitReference = false;
        var outcomes = h.Profiles.SelectMany(p => h.UseCaseSets.Select(c => h.Run(p, c, weights))).ToList();
        outcomes.Count.ShouldBe(h.Profiles.Count * h.UseCaseSets.Count);

        // LAP_SCENARIO_REPORT writes the report; its columns are the stored stages (scenario-<stage>.json next to it,
        // in the order of scenario-stages.txt: "file|label" per line) plus this run. LAP_SCENARIO_STAGE=<name> stores
        // this run as a stage.
        var report = Environment.GetEnvironmentVariable("LAP_SCENARIO_REPORT");
        if (!string.IsNullOrWhiteSpace(report))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(report, FakeHttp.Repo()))!;
            Directory.CreateDirectory(dir);
            if (Environment.GetEnvironmentVariable("LAP_SCENARIO_STAGE") is { Length: > 0 } stage)
                await File.WriteAllTextAsync(Path.Combine(dir, $"scenario-{stage}.json"), System.Text.Json.JsonSerializer.Serialize(outcomes, Json), ct);
            var stages = new List<(string, IReadOnlyList<ScenarioHarness.Outcome>)>();
            var stagesFile = Path.Combine(dir, "scenario-stages.txt");
            foreach (var line in File.Exists(stagesFile) ? await File.ReadAllLinesAsync(stagesFile, ct) : [])
            {
                var parts = line.Split('|', 2);
                var f = Path.Combine(dir, $"scenario-{parts[0].Trim()}.json");
                if (parts.Length == 2 && File.Exists(f))
                    stages.Add((parts[1].Trim(), System.Text.Json.JsonSerializer.Deserialize<List<ScenarioHarness.Outcome>>(await File.ReadAllTextAsync(f, ct), Json)!));
            }
            stages.Add(("+ speed floor 50 %, GPU + RAM reference (as rounds 5-6)", splitOutcomes));
            stages.Add(("+ speed floor 50 %, GPU-only reference (as rounds 1-4)", outcomes));
            var fixesFile = Path.Combine(dir, "scenario-fixes.md");
            var fixes = File.Exists(fixesFile) ? await File.ReadAllTextAsync(fixesFile, ct) : "None yet.";
            await File.WriteAllTextAsync(Path.GetFullPath(report, FakeHttp.Repo()), ScenarioHarness.Report(stages, fixes, h.Book, h.OverruledClaims(weights), MeasurementSet.Rows), ct);
        }
        // speed misjudged against a real measurement (off by more than x2) is a gross outlier too (ADR 0013)
        var speedOutliers = ScenarioHarness.SpeedMisjudged(MeasurementSet.Rows);
        speedOutliers.ShouldBeEmpty(string.Join("\n", speedOutliers.Select(r => $"{r}: estimated {r.Estimate}, measured {r.Entry.TokPerSec}")));
        outcomes.Count(o => o.Outlier is not null).ShouldBeLessThanOrEqualTo(AcceptedOutliers,
            string.Join("\n", outcomes.Where(o => o.Outlier is not null).Select(o => $"{o.Profile} {string.Join("+", o.UseCases)}: {o.Outlier}")));
    }

    static readonly System.Text.Json.JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = false };
}
