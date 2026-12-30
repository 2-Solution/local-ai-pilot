using System.Globalization;
using System.Text;
using Shouldly;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The workstation check of ADR 0017: the main pick and where qwen4-35b-a3b lands, at concurrency 1 and 16, for
/// every use-case set. Runs with LAP_CONCURRENCY_REPORT=&lt;file&gt;; no tuning against references.</summary>
public sealed class ConcurrencyCheckTests
{
    static string F(double? v) => v is { } x ? x.ToString("0.#", CultureInfo.InvariantCulture) : "–";
    static string L(LoadSpeed? l) => l is null ? "–" : $"{F(l.SingleTokS)} / {F(l.PerUserTokS)} / {F(l.ThroughputTokS)}, max {l.MaxConcurrency?.ToString(CultureInfo.InvariantCulture) ?? "–"}, {l.Basis}";

    [Fact]
    public async Task WorkstationPicksAtConcurrencyOneAndSixteen()
    {
        var file = Environment.GetEnvironmentVariable("LAP_CONCURRENCY_REPORT");
        Assert.SkipWhen(string.IsNullOrEmpty(file), "LAP_CONCURRENCY_REPORT not set");
        var ct = TestContext.Current.CancellationToken;
        var h = await ScenarioHarness.LoadAsync(ct: ct);
        var p = h.Profiles.Single(x => x.Id == "workstation");
        var t = ScenarioHarness.Tier(p);
        var sb = new StringBuilder();
        sb.Append("# Concurrency check: workstation\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"Profile `workstation`: {string.Join(", ", p.Gpus.Select(g => g.Name))}, {p.RamGb} GB RAM. ");
        sb.Append("Speeds as single / per user / aggregate tok/s, the most parallel requests whose KV cache fits, and the basis ");
        sb.Append("([ADR 0017](../adr/0017-throughput-under-parallel-requests.md)). Rank = place of the best qwen4-35b-a3b entry among the ranked main candidates.\n\n");
        sb.Append("| use cases | concurrency | pick | pick speed | qwen4-35b-a3b rank | its entry | its speed |\n|---|---|---|---|---|---|---|\n");
        foreach (var cats in h.UseCaseSets)
            foreach (var n in new[] { 1, 16 })
            {
                var plan = Selection.Propose(new PlanInput(cats, h.Gallery, [], t, Book: h.Book, Today: h.Today) { Concurrency = n });
                var ctx = new ScoringContext(cats, h.Book, null, h.Today, Selection.FamilyVersions(h.Gallery)) { Concurrency = n };
                var ranked = Selection.Rank(cats, h.Gallery, t, ctx);
                var qi = ranked.Select((c, i) => (c, i)).FirstOrDefault(x => x.c.Name.Contains("qwen4-35b-a3b", StringComparison.OrdinalIgnoreCase));
                var label = cats.Count == 0 ? "general" : string.Join(" + ", cats);
                sb.Append(CultureInfo.InvariantCulture,
                    $"| {label} | {n} | {plan.Main?.Name ?? "–"} | {L(plan.Main?.Load)} | {(qi.c is null ? "not ranked" : (qi.i + 1).ToString(CultureInfo.InvariantCulture))} | {qi.c?.Name ?? "–"} | {L(qi.c?.Load)} |\n");
                plan.Main.ShouldNotBeNull();
            }
        await File.WriteAllTextAsync(Path.GetFullPath(file!, FakeHttp.Repo()), sb.ToString(), ct);
    }
}
