using System.Text;
using System.Text.Json.Nodes;
using Shouldly;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The comparison with whichllm and llmfit (ADR 0009) on recorded runs. Runs only with LAP_COMPETITORS set to a
/// competitors.json written by tests/Comparison/record.py (the recordings are not part of the public repo).
/// LAP_COMPARISON_FULL writes the full report, LAP_COMPARISON_PUBLIC the public subset (scenarios where LocalAI-Wizard is
/// best or tied).</summary>
public sealed class ComparisonTests
{
    static readonly string[] HoldOut = ["epoch", "lmarena", "bfcl", "whichllm"];

    [Fact]
    public async Task ComparisonWithOtherTools()
    {
        var file = Environment.GetEnvironmentVariable("LAP_COMPETITORS");
        Assert.SkipWhen(string.IsNullOrEmpty(file) || !File.Exists(file), "LAP_COMPETITORS not set: the recorded competitor runs are private");
        var ct = TestContext.Current.CancellationToken;
        var competitors = JsonNode.Parse(await File.ReadAllTextAsync(file!, ct))!;
        var h = await ScenarioHarness.LoadAsync(ct: ct);
        var c = new ComparisonHarness(h, competitors);
        var picks = c.Run();
        picks.Count(p => p.Tool == "LocalAI-Wizard").ShouldBe(h.Profiles.Count * ComparisonHarness.Profiles.Count);
        var held = HoldOut.Select(s => (Source: s, Picks: c.Run(s))).ToList();

        var head = new StringBuilder();
        head.AppendLine($"Recorded: {competitors["recorded_at"]} · whichllm {competitors["tools"]?["whichllm"]?["version"]} · {competitors["tools"]?["llmfit"]?["version"]} · "
                        + $"{h.Profiles.Count} machine profiles × general/coding.");
        head.AppendLine();
        head.AppendLine("Reference: the mean leaderboard percentile of a tool's top pick among every model that fits the machine by the "
                        + "reference's rule (weights × 1.15 within 90 % of the GPU plus 75 % of the RAM, ≥ 5 tok/s from the bandwidth), "
                        + "over the LocalAI catalog plus every model any tool proposed. Top 3 = at least the third-best reference value of that pool.");
        head.AppendLine();
        var full = new StringBuilder(head.ToString());
        full.AppendLine("## Summary (all leaderboards)").AppendLine().Append(ComparisonHarness.Summary(picks)).AppendLine();
        full.AppendLine("## Leave one source out").AppendLine();
        full.AppendLine("LocalAI-Wizard without one leaderboard source, every tool judged only by that source's leaderboards; the "
                        + "\"leaderboard top\" baseline picks by the other sources.").AppendLine();
        foreach (var (s, ps) in held)
            full.AppendLine($"### without {s}").AppendLine()
                .Append(ps.Count == 0 ? "No reference leaderboard of the general or coding use case comes from this source: nothing to hold out.\n"
                                      : ComparisonHarness.Summary(ps)).AppendLine();
        full.AppendLine("## Explainability").AppendLine();
        full.AppendLine("| tool | what a pick comes with |").AppendLine("|---|---|");
        full.AppendLine("| LocalAI-Wizard | every benchmark value with source, link, date, origin, evidence tier and weight; filters and trade-offs as codes; memory split and load settings |");
        full.AppendLine("| whichllm | quality score, benchmark status/source (direct, base model, estimated), speed confidence, fit type |");
        full.AppendLine("| llmfit | score components (quality, speed, fit, context), fit level, run mode, speed method |");
        full.AppendLine().AppendLine("## Scenarios").AppendLine().Append(ComparisonHarness.Rows(picks));
        if (Environment.GetEnvironmentVariable("LAP_COMPARISON_FULL") is { Length: > 0 } f) await File.WriteAllTextAsync(Path.GetFullPath(f, FakeHttp.Repo()), "# LocalAI-Wizard vs whichllm and llmfit (full, private)\n\n" + full, ct);

        var pub = new StringBuilder("# Comparison with other tools (public subset)\n\n");
        pub.Append(head);
        pub.AppendLine("This page lists only the scenarios where LocalAI-Wizard's pick is at least as good as every other tool's by the "
                       + "reference (and fits); the full comparison is kept privately for improving LocalAI-Wizard.").AppendLine();
        pub.Append(ComparisonHarness.Rows([.. picks.Where(p => p.Tool is not ("largest that fits" or "leaderboard top that fits"))], ComparisonHarness.LapBestOrTied));
        if (Environment.GetEnvironmentVariable("LAP_COMPARISON_PUBLIC") is { Length: > 0 } pf) await File.WriteAllTextAsync(Path.GetFullPath(pf, FakeHttp.Repo()), pub.ToString(), ct);
    }
}
