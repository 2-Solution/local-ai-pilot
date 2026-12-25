using Shouldly;
using TwoSolution.LocalAiPilot.Domain;
using static TwoSolution.LocalAiPilot.Tests.Fx;

namespace TwoSolution.LocalAiPilot.Tests;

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
        var p = Plan([], g, [], Gpu);
        p.Fallback!.Name.ShouldBe("huge-moe-320b-a17b-instruct");
        p.Notes.ShouldContain("fallback_unloads_main");
        p.FallbackBudgetGb.ShouldBe(184.0, 0.051);
    }
}
