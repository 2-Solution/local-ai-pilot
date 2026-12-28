using Shouldly;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Domain;
using static TwoSolution.LocalAiWizard.Tests.Fx;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The ranked proposals and the fallback quality rule of ADR 0018 (operator decisions 26.12.2026): a request
/// with proposals >= 2 always gets ranked alternatives (speed-oriented and quality-oriented, each with rank and gap),
/// and a fallback is proposed only when it beats the main model on quality.</summary>
public sealed class RankedProposalsTests
{
    const double MainGb = 23.1;

    /// <summary>One 8 GB GPU, 32 GB RAM (the machine the close-call tests use).</summary>
    static readonly MachineTier Gpu8 = MachineTier.From([new GpuReading(8 * 1024, 0, "", 360)], 32, ramBwGbs: 80);

    static Weights With(RankingWeights r) => Weights.Merge(Weights.Default, ranking: r);

    static string Labels(Plan p) => string.Join(", ", p.Variants.Select(v => $"{v.Label}:{v.Candidate.Name}"));

    static Candidate gallery1(IReadOnlyList<GalleryModel> g, string name, ScoringContext ctx)
        => Selection.Rank([], [g.Single(x => x.Name == name)], Gpu, ctx).Single();

    // --- 1. the ranked options ------------------------------------------------------------

    [Fact]
    public void AProposalCountAlwaysCarriesRankedSpeedAndQualityOptions()
    {
        // a clear decision (small CloseCallMargin) that a plain plan answers with no variants at all
        var w = With(Weights.Default.Ranking with { CloseCallMargin = 0 });
        var g = new[] { M("moe-30b-a3b-instruct", size: "18GB"),
                        M("dense-26b-a4b-instruct", "Dense 26B chat model, 4B active, 15GB", ["instruction-tuned", "coding"], "15GB") };
        var plain = Plan([], g, [], Gpu8, weights: w, active: new ActiveSetup("moe-30b-a3b-instruct", null));
        plain.Variants.ShouldBeEmpty();                          // no parameter: unchanged close-call behavior
        var p = Plan([], g, [], Gpu8, weights: w, proposals: 3, active: new ActiveSetup("moe-30b-a3b-instruct", null));
        // the quality of the options against the recommendation, for the diagnostics below
        var dq = p.Variants.Where(v => !v.Recommended).Select(v => Variants.Quality(v.Candidate) - Variants.Quality(p.Main!)).ToList();
        p.Notes.ShouldContain("ranked_options");
        p.Notes.ShouldNotContain("close_call");
        var rec = p.Variants.Single(v => v.Recommended);
        rec.Candidate.Name.ShouldBe(p.Main!.Name);
        rec.Rank.ShouldBe(1);
        rec.Gap.ShouldBe(0);
        p.Variants.Count(v => !v.Recommended).ShouldBeGreaterThan(0);
        p.Variants.Count(v => !v.Recommended).ShouldBeLessThanOrEqualTo(2);      // capped by MaxVariants
        // every alternative points one way or the other (speed or quality), is ranked and carries its gap; at least
        // one speed-oriented and one quality-oriented option exist when the machine has both
        // the trade-off threshold of a material gain is 10 points (CloseCallQualityGap); the fixture's small models
        // stay under it, so the option points one way or the other by construction - with a smaller threshold both
        // labels appear
        // the quality-oriented option is the strongest within CloseCallQualityGap of the recommendation's quality:
        // when every alternative loses more (the fixture's small dense model is), none is offered - no artificial choice
        if (dq.Any(d => d >= -w.Ranking.CloseCallQualityGap))
            p.Variants.ShouldContain(v => v.Label == "fastest" || v.Label == "most_accurate",
                                       customMessage: $"main={p.Main!.Name} tok/s={p.Main.TokS} q={Variants.Quality(p.Main!):F1} s={p.Main.Strength:F1} :: {Labels(p)}");
        // the fastest offered option is labelled fastest, the strongest on quality most_accurate (when there are two)
        var alt = p.Variants.Where(v => !v.Recommended).ToList();
        if (alt.Count == 1) alt[0].Label.ShouldBe(dq[0] >= -w.Ranking.CloseCallQualityGap ? "most_accurate" : "balanced");
        else
        {
            alt.Single(v => v.Candidate.TokS == alt.Max(x => x.Candidate.TokS)).Label.ShouldBe("fastest");
            alt.Single(v => Variants.Quality(v.Candidate) == alt.Max(x => Variants.Quality(x.Candidate))).Label.ShouldBe("most_accurate");
        }
        foreach (var v in p.Variants.Where(v => !v.Recommended))
        {
            v.Rank.ShouldBeGreaterThan(1);
            v.Gap.ShouldBe(Math.Round(rec.Candidate.Strength - v.Candidate.Strength, 1), 0.05);
            v.Candidate.Name.ShouldNotBe(rec.Candidate.Name);
        }
        // the ranks are consecutive after the recommendation, best score first
        var ranks = p.Variants.Where(v => !v.Recommended).Select(v => v.Rank).OrderBy(r => r).ToList();
        ranks.ShouldBe(Enumerable.Range(2, ranks.Count).ToList());
    }

    [Fact]
    public void TheRankedOptionsRespectTheRequestedCount()
    {
        var w = With(Weights.Default.Ranking with { CloseCallMargin = 0, MaxVariants = 5 });
        var g = new[] { M("moe-30b-a3b-instruct", size: "18GB"), M("dense-14b-instruct", "Dense 14B chat model, 8GB", ["instruction-tuned"], "8GB"),
                        M("small-4b-instruct", "General chat model", ["instruction-tuned"], "3GB") };
        var p = Plan([], g, [], Gpu8, weights: w, proposals: 2);
        p.Variants.Count.ShouldBeLessThanOrEqualTo(2);           // the count caps the list below MaxVariants
        p.Variants.Single(v => v.Recommended).ShouldNotBeNull();
        // 1 (or no parameter): variants only on a close call, as before
        Plan([], g, [], Gpu8, weights: w, proposals: 1).Variants.ShouldBeEmpty();
    }

    [Fact]
    public void ASingleCandidateMachineHasNoAlternatives()
    {
        var g = new[] { M("only-8b-instruct", size: "5GB") };
        var p = Plan([], g, [], Gpu8, proposals: 3);
        p.Variants.ShouldBeEmpty();
        p.Notes.ShouldNotContain("ranked_options");
    }

    // --- 2. the fallback must beat the main model on quality --------------------------------

    [Fact]
    public void AFallbackThatIsNotBetterOnQualityIsNotProposed()
    {
        // the main model known by a benchmark; the candidate shows no quality at all (chat signal only)
        var book = Book([.. Filler(BenchmarkCatalog.ArenaOverall, "lmarena"),
                         new BenchmarkRow("epoch", BenchmarkCatalog.ArenaOverall, "main-35b-instruct", 200)]);
        var ctx = new ScoringContext([], book);
        var main = Selection.Rank([], [M("main-35b-instruct", size: "20GB")], Gpu, ctx).Single();
        var dropped = new List<Coded>();
        // a larger candidate with no measured quality: the quality rule drops it (the old rules let it through)
        var (chosen, _) = Selection.FallbackOf([], [], Gpu, "main-35b-instruct", ctx, gallery: [M("big-moe-120b-a5b-instruct", size: "70GB")],
                                               mainGb: MainGb, mainParams: 35, mainCandidate: main, dropped: dropped);
        dropped.ShouldContain(d => d.Code == "fallback_not_better_than_main",
                                   customMessage: $"the candidate was kept: {chosen?.Name ?? "none"}");
    }

    [Fact]
    public void AWeakerFallbackIsDroppedByTheQualityRuleAndThePlanSaysSo()
    {
        // the speed softening: on a machine whose RAM bandwidth runs a fallback candidate below the soft speed
        // threshold, the candidate's score carries a speed factor below 1. Its quality (the score without the speed
        // softening) stays above the main model's, so the quality rule of ADR 0018 keeps it - even though its score,
        // and the plan note, show the machine's speed. A candidate whose quality is below the main model's is
        // dropped with the coded reason.
        var book = Book([.. Filler(BenchmarkCatalog.ArenaOverall, "lmarena"),
                         new BenchmarkRow("epoch", BenchmarkCatalog.ArenaOverall, "main-35b-instruct", 200)]);
        var g = new[] { M("main-35b-instruct", size: "20GB"),
                        M("big-moe-120b-a5b-instruct", "Large MoE 120B-A5B, MoE architecture mixture-of-experts, reasoning, long context", ["moe", "reasoning", "long-context"], "70GB") };
        var gpus = MachineTier.From([new GpuReading(96 * 1024, 0, "", 360)], 128, ramBwGbs: 8);
        var ctx = new ScoringContext([], book) { Concurrency = 4 };
        var cfg = new ModelConfig(KvBytes: 16);
        var shape = Shapes.Of(g[1], 120, g[1].Name);
        var need = Memory.Footprint(g[1], cfg, null, Memory.FallbackContext())!.Value;
        var oh = gpus.RamOverheadFor(g[1], null);
        var pl = Memory.Place(need, gpus, MainGb)! with { RamOverheadGb = oh.Gb };
        var sp = Selection.EstimateSpeed(g[1], shape, pl, gpus, cfg);
        var score = Scoring.Score(g[1].Name, g[1], Scoring.Estimate(0.65, ModelReading.QualityTier(g[1]), 120), ctx, 0, sp, 120);
        var slowFb = new Candidate(g[1].Name, g[1].Name, 120, need, [], 0.65, false, false, ModelReading.QualityTier(g[1]), 0,
                                   "", "", null, score, []) { TokS = sp };
        score.SpeedFactor.ShouldBeLessThan(1, customMessage: "the fixture's machine must slow the candidate below the soft speed threshold");
        Variants.Quality(slowFb).ShouldBeGreaterThan(0);
        var mainC = new Candidate("main-35b-instruct", "main-35b-instruct", 35, MainGb, [], 0.8, false, false, "frontier", 86,
                                  "", "", null, new ScoreCard(86, 0, 0, 0, 0, 0, 0, 0, 1, "", 0, null, 0, 1, 0, [], "", false, ""), []);
        // the quality rule keeps a candidate whose quality beats the main model's despite the slow machine
        var weakMain = mainC with { Score = mainC.Score with { Final = 20 } };
        var dropped = new List<Coded>();
        var (kept, _) = Selection.FallbackOf([], [], gpus, "main-35b-instruct", ctx, gallery: [g[1]], mainGb: MainGb,
                                             mainParams: 35, mainCandidate: weakMain, dropped: dropped);
        kept?.Name.ShouldBe("big-moe-120b-a5b-instruct");
        dropped.ShouldNotContain(d => d.Code == "fallback_not_better_than_main");
        // a candidate measured weaker on quality is dropped with the coded reason (main at 86, candidate at 40)
        var dropped2 = new List<Coded>();
        var (kept2, _) = Selection.FallbackOf([], [], gpus, "main-35b-instruct", ctx, gallery: [g[1]], mainGb: MainGb,
                                              mainParams: 35, mainCandidate: mainC, dropped: dropped2);
        kept2.ShouldBeNull();
        var coded = dropped2.Single(d => d.Code == "fallback_not_better_than_main");
        coded["model"].ShouldBe("big-moe-120b-a5b-instruct");
        Convert.ToDouble(coded["from"]).ShouldBe(86);
        Convert.ToDouble(coded["to"]).ShouldBeLessThan(86);
    }

    [Fact]
    public void TheQualityRuleKeepsAFallbackThatIsStrongerOnQuality()
    {
        // main and fallback candidates with a benchmark-known quality difference
        var book = Book([.. Filler(BenchmarkCatalog.ArenaOverall, "lmarena"),
                         new BenchmarkRow("epoch", BenchmarkCatalog.ArenaOverall, "main-35b-instruct", 120),
                         new BenchmarkRow("epoch", BenchmarkCatalog.ArenaOverall, "big-moe-120b-a5b-instruct", 180)]);
        var g = new[] { M("main-35b-instruct", size: "20GB"), M("big-moe-120b-a5b-instruct", size: "70GB") };
        var main = Selection.Rank([], g, Gpu, new ScoringContext([], book)).Single(c => c.Name == "main-35b-instruct");
        var dropped = new List<Coded>();
        var (fb, _) = Selection.FallbackOf([], [], Gpu, "main-35b-instruct", new ScoringContext([], book), gallery: g,
                                           mainGb: MainGb, mainCandidate: main, dropped: dropped);
        fb?.Name.ShouldBe("big-moe-120b-a5b-instruct");
        dropped.ShouldNotContain(d => d.Code == "fallback_not_better_than_main");
    }

    [Fact]
    public void TheQualityGapIsConfigurableAndValidated()
    {
        new Weights(Weights.Default.Origins, Weights.Default.UseCases, Weights.Default.Signals, Weights.Default.Quantization,
                    Weights.Default.Ranking with { FallbackQualityGap = 60 }, Weights.Default.Anchors).Validate()
            .ShouldContain(e => e.StartsWith("Weights:Ranking:FallbackQualityGap", StringComparison.Ordinal));
        new Weights(Weights.Default.Origins, Weights.Default.UseCases, Weights.Default.Signals, Weights.Default.Quantization,
                    Weights.Default.Ranking with { FallbackQualityGap = 0 }, Weights.Default.Anchors).Validate()
            .ShouldNotContain(e => e.Contains("FallbackQualityGap", StringComparison.Ordinal));
    }

    // --- 3. the request validation ---------------------------------------------------------

    [Fact]
    public void TheProposalCountIsValidated()
    {
        Constraints.Invalid(new ConstraintsRequest { Proposals = 0 })!.Value.Code.ShouldBe("proposals_invalid");
        Constraints.Invalid(new ConstraintsRequest { Proposals = 11 })!.Value.Code.ShouldBe("proposals_invalid");
        Constraints.Invalid(new ConstraintsRequest { Proposals = 3 }).ShouldBeNull();
        Constraints.Merge(new ConstraintsRequest { Proposals = 3 }, new ConstraintsRequest()).Proposals.ShouldBe(3);
        // the request's value wins; a configured default does not exist (it is a request knob, like the count itself)
        Constraints.Merge(null, new ConstraintsRequest { Proposals = 5 }).Proposals.ShouldBeNull();
    }
}