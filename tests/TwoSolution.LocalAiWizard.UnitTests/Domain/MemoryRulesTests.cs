using Shouldly;
using TwoSolution.LocalAiWizard.Domain;
using static TwoSolution.LocalAiWizard.Tests.Fx;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The memory rules of ADR 0016 (operator decisions 25.12.2026): the fallback may take the whole GPU and RAM,
/// the main model may spill into RAM when it stays fast enough, a tight model loads with a smaller context or a q8_0
/// KV cache before a weaker one is chosen, inherited base-model values are discounted.</summary>
public sealed class MemoryRulesTests
{
    const double MainGb = 23.1;     // on the 96 GB GPU: 58.5 GB GPU left next to it, 102.4 GB RAM

    static Weights With(RankingWeights r) => Weights.Merge(Weights.Default, ranking: r);
    static ScoringContext Ctx(Weights w) => new([], null, null, "2026-12-25", null, null, null, w);

    // --- 1. the fallback may unload the main model ---------------------------------------------------------------

    [Fact]
    public void AFallbackThatFitsOnlyWithoutTheMainModelIsAllowedAndMarked()
    {
        Memory.FallbackBudget(Gpu, MainGb).ShouldBe(160.9, 0.051);         // next to the main model
        Memory.FallbackBudget(Gpu).ShouldBe(184.0, 0.051);                 // the whole GPU (81.6) and RAM (102.4)
        var g = new[] { M("huge-moe-320b-a17b-instruct", size: "170GB") };
        var (fb, _) = Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: MainGb);
        fb.ShouldNotBeNull();
        fb.UnloadsMain.ShouldBeTrue();
        fb.Filters.ShouldContain(f => f.Code == "fallback_unloads_main");
        // its speed comes from its own placement: the whole usable GPU first, the rest in RAM
        fb.Placement!.GpuGb.ShouldBe(Gpu.GpuFree, 0.051);
        fb.Placement.RamGb.ShouldBe(fb.SizeGb!.Value - Gpu.GpuFree, 0.11);

        var off = With(Weights.Default.Ranking with { FallbackMayUnloadMain = false });
        Selection.FallbackOf([], [], Gpu, "m", Ctx(off), gallery: g, mainGb: MainGb).Chosen.ShouldBeNull();
        Selection.FallbackOf([], [], Gpu, "m", gallery: [M("huge-moe-400b-a17b-instruct", size: "220GB")], mainGb: MainGb).Chosen.ShouldBeNull();
    }

    [Fact]
    public void AFallbackNextToTheMainModelIsPreferredAtAboutTheSameQuality()
    {
        var g = new[] { M("huge-moe-320b-a17b-instruct", size: "170GB"), M("huge-moe-300b-a17b-instruct", size: "150GB") };
        var (fb, _) = Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: MainGb);
        fb!.Name.ShouldBe("huge-moe-300b-a17b-instruct");
        fb.UnloadsMain.ShouldBeFalse();
        var noPenalty = With(Weights.Default.Ranking with { FallbackUnloadPenalty = 0 });
        Selection.FallbackOf([], [], Gpu, "m", Ctx(noPenalty), gallery: g, mainGb: MainGb).Chosen!.Name.ShouldBe("huge-moe-320b-a17b-instruct");
    }

    [Fact]
    public void ThePlanSaysWhenTheFallbackUnloadsTheMainModel()
    {
        var g = new[] { M("qwen3-32b", "General chat model", ["instruction-tuned"]), M("huge-moe-320b-a17b-instruct", size: "170GB") };
        var p = Plan([], g, [], Gpu, weights: With(Weights.Default.Ranking with { MainMayUseRam = false }));
        p.Fallback!.Name.ShouldBe("huge-moe-320b-a17b-instruct");
        p.Notes.ShouldContain("fallback_unloads_main");
        p.FallbackBudgetGb.ShouldBe(184.0, 0.051);
    }

    // --- 2. the main model may spill into RAM --------------------------------------------------------------------

    static readonly MachineTier Gpu8 = MachineTier.From([new GpuReading(8 * 1024, 0, "", 360)], 32, ramBwGbs: 80);

    [Fact]
    public void AMoeThatDoesNotFitTheGpuRunsWithItsExpertsInRam()
    {
        var g = new[] { M("moe-30b-a3b-instruct", size: "18GB"), M("dense-70b-instruct", size: "40GB") };
        var ranked = Selection.Rank([], g, Gpu8);
        var moe = ranked.Single(c => c.Name == "moe-30b-a3b-instruct");
        moe.Placement!.RamGb.ShouldBeGreaterThan(0);
        moe.TokS!.Value.ShouldBeGreaterThanOrEqualTo(Weights.Default.Ranking.MinTokPerSec);
        var split = moe.Filters.Single(f => f.Code == "memory_split");
        split.Params["experts_in_ram"].ShouldBe(true);
        ((double)split.Params["gpu_gb"]!).ShouldBeGreaterThan(0);
        // a dense 70b reads 40 GB per token, mostly from RAM: below the speed gate, never the main model
        ranked.ShouldNotContain(c => c.Name == "dense-70b-instruct");
        Selection.Rank([], g, Gpu8, Ctx(With(Weights.Default.Ranking with { MainMayUseRam = false }))).ShouldBeEmpty();
    }

    [Fact]
    public void AnUnknownSpeedNeverSpillsIntoRam()
    {
        var g = new[] { M("mystery-model", size: "18GB"), M("mystery-small", size: "4GB") };
        Names(Selection.Rank([], g, Gpu8)).ShouldBe(["mystery-small"]);
    }

    [Fact]
    public void AtEqualQualityTheModelFullyOnTheGpuWins()
    {
        var g = new[] { M("alpha-moe-30b-a3b-instruct", size: "18GB"), M("beta-moe-30b-a3b-instruct", size: "5GB") };
        var ranked = Selection.Rank([], g, Gpu8);
        ranked[0].Name.ShouldBe("beta-moe-30b-a3b-instruct");
        ranked[0].Placement!.RamGb.ShouldBe(0);
    }

    // --- 3. tight memory: smaller context and q8_0 KV cache before a weaker model --------------------------------

    static readonly MachineTier Gpu24 = MachineTier.From([new GpuReading(24 * 1024)], 64);

    [Fact]
    public void ATightModelLoadsWithAQ8KvCacheBeforeAWeakerOneIsChosen()
    {
        var m = M("dense-32b-instruct", size: "17GB");
        var fit = Memory.MainFit(m, Gpu24, mayUseRam: false);
        fit.Fits.ShouldBeTrue();
        fit.Reduced.ShouldBeTrue();
        fit.KvCache.ShouldBe(Memory.KvQ8);
        fit.Context.ShouldBe(Memory.DefaultContext);
        var c = Selection.Rank([], [m], Gpu24).Single();
        c.KvCache.ShouldBe(Memory.KvQ8);
        c.LoadReduced.ShouldBeTrue();
        c.Filters.ShouldContain(f => f.Code == "load_settings");
    }

    [Fact]
    public void WithoutQ8TheContextIsHalvedDownToTheFloor()
    {
        var m = M("dense-32b-instruct", size: "17GB");
        var fit = Memory.MainFit(m, Gpu24, mayUseRam: false, kvQ8: false);
        fit.Fits.ShouldBeTrue();
        fit.Context.ShouldBe(16384);
        fit.KvCache.ShouldBe(Memory.KvF16);
        Memory.MainFit(m, Gpu24, mayUseRam: false, minContext: 32768, kvQ8: false).Fits.ShouldBeFalse();
        Memory.MainFit(M("dense-32b-instruct", size: "15GB"), Gpu24).Reduced.ShouldBeFalse();     // fits as configured
    }

    // --- 4. inherited base-model values are discounted ------------------------------------------------------------

    [Fact]
    public void AFineTuneWithoutOwnValuesRanksBelowItsMeasuredBase()
    {
        var book = Book([.. Filler(BenchmarkCatalog.ArenaOverall, "lmarena"), new BenchmarkRow("epoch", BenchmarkCatalog.Eci, "base-8b", 190)]);
        var tune = M("tune-8b", size: "5GB") with { Lineage = [new LineageLink("someone/tune-8b", Relation.Self, 0), new LineageLink("base-8b", Relation.Finetune, 1)] };
        var ctx = new ScoringContext([], book);
        var with = Scoring.Score("tune-8b", tune, 40, ctx);
        var none = Scoring.Score("tune-8b", tune, 40, new ScoringContext([], book, Weights: Weights.Merge(Weights.Default,
                                 signals: Weights.Default.Signals with { DerivativeDiscount = 0 })));
        Scoring.InheritedShare([.. with.Evidence.Select(e => (e, 1.0))]).ShouldBe(1);
        with.BenchPart.ShouldBeLessThan(none.BenchPart);
        with.BenchPart.ShouldBe(Math.Round((with.Bench * (1 - Weights.Default.Signals.DerivativeDiscount) * Math.Sqrt(with.Coverage) * with.TierWeight
                                            + with.SizeTerm) * (1 - with.QuantPenalty), 2), 0.02);
        new Weights(Weights.Default.Origins, Weights.Default.UseCases, Weights.Default.Signals with { DerivativeDiscount = 0.95 },
                    Weights.Default.Quantization, Weights.Default.Ranking, Weights.Default.Anchors).Validate()
            .ShouldContain(e => e.StartsWith("Weights:Signals:DerivativeDiscount", StringComparison.Ordinal));
    }

    // --- 5. close calls: a few labelled variants instead of one answer --------------------------------------------

    static Weights Close(double margin) => With(Weights.Default.Ranking with { CloseCallMargin = margin, CloseCallComfortTokPerSec = 1000, CloseCallQualityGap = 3, MinSpeedVsLessRamPercent = 0 });

    [Fact]
    public void ACloseCallOffersLabelledVariantsWithTheirTradeoffs()
    {
        var g = new[] { M("moe-30b-a3b-instruct", size: "18GB"), M("small-4b-instruct", size: "3GB") };
        var p = Plan([], g, [], Gpu8, weights: Close(50));
        p.CloseCall.ShouldBeTrue();
        p.Notes.ShouldContain("close_call");
        p.Variants.Count.ShouldBe(2);
        p.Variants.Count(v => v.Recommended).ShouldBe(1);
        p.Variants.Single(v => v.Recommended).Candidate.Name.ShouldBe(p.Main!.Name);
        p.Variants.Select(v => v.Label).Distinct().Count().ShouldBe(2);
        var other = p.Variants.Single(v => !v.Recommended);
        other.Tradeoffs.ShouldNotBeEmpty();
        // the two differ on speed, placement and footprint: each axis is named
        var codes = other.Tradeoffs.Select(t => t.Code).ToList();
        (codes.Contains("faster") || codes.Contains("slower")).ShouldBeTrue();
        (codes.Contains("fits_gpu") || codes.Contains("uses_ram")).ShouldBeTrue();
    }

    [Fact]
    public void AClearDecisionHasNoVariants()
    {
        var g = new[] { M("moe-30b-a3b-instruct", size: "18GB"), M("small-4b-instruct", size: "3GB") };
        var p = Plan([], g, [], Gpu8, weights: Close(0));
        p.CloseCall.ShouldBeFalse();
        p.Variants.ShouldBeEmpty();
        p.Notes.ShouldNotContain("close_call");
        // close in score but alike on every axis: no artificial variants
        var twins = new[] { M("alpha-moe-30b-a3b-instruct", size: "5GB"), M("beta-moe-30b-a3b-instruct", size: "5GB") };
        Plan([], twins, [], Gpu8, weights: Close(50)).Variants.ShouldBeEmpty();
    }
}
