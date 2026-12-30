using Shouldly;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Domain;
using static TwoSolution.LocalAiWizard.Tests.Fx;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The placement filter and the resource limits of ADR 0016: where the main model may sit (auto, fully on the
/// GPU, RAM only) and the most GPU memory and RAM the models may take; nothing fitting is said, never relaxed.</summary>
public sealed class PlacementAndLimitsTests
{
    static readonly MachineTier Gpu8 = MachineTier.From([new GpuReading(8 * 1024, 0, "", 360)], 32, ramBwGbs: 80);
    static readonly MachineTier Gpu24 = MachineTier.From([new GpuReading(24 * 1024)], 64);
    static readonly MachineTier Cpu = MachineTier.From([], 64, ramBwGbs: 80);
    static readonly GalleryModel Moe = M("moe-30b-a3b-instruct", size: "18GB");
    static readonly GalleryModel Small = M("small-4b-instruct", size: "3GB");

    static Plan Run(MachineTier t, IReadOnlyList<GalleryModel> g, PlacementMode p = PlacementMode.Auto, ResourceLimits? limits = null, Weights? w = null)
        => Selection.Propose(new PlanInput([], g, [], t, Today: "2026-12-25", Weights: w) { Placement = p, Limits = limits });

    // --- placement ------------------------------------------------------------------------------------------------

    [Fact]
    public void AutoLetsTheMainModelSpillIntoRam()
    {
        var p = Run(Gpu8, [Moe]);
        p.Main!.Name.ShouldBe(Moe.Name);
        p.Main.Placement!.RamGb.ShouldBeGreaterThan(0);
        p.Effective!.Gpus.ShouldBe(1);
    }

    [Fact]
    public void GpuKeepsTheMainModelFullyOnTheGpu()
    {
        var p = Run(Gpu8, [Moe, Small], PlacementMode.Gpu);
        p.Main!.Name.ShouldBe(Small.Name);
        p.Main.Placement!.RamGb.ShouldBe(0);
        Run(Cpu, [Small], PlacementMode.Gpu).Notes.ShouldContain("no_candidate_for_placement");     // no GPU at all
    }

    [Fact]
    public void RamLeavesTheGpuFreeForTheMainAndTheFallback()
    {
        var huge = M("huge-moe-120b-a5b-instruct", size: "40GB");
        var p = Run(Gpu24, [Small, huge], PlacementMode.Ram);
        p.Main!.Placement!.GpuGb.ShouldBe(0);
        p.Fallback?.Placement!.GpuGb.ShouldBe(0);
        p.Effective!.Gpus.ShouldBe(0);
        p.Memory.ShouldAllBe(r => r.Memory != "gpu");
    }

    [Fact]
    public void NothingForThePlacementIsSaidNotRelaxed()
    {
        var p = Run(Gpu8, [Moe], PlacementMode.Gpu);
        p.Main.ShouldBeNull();
        p.Notes.ShouldContain("no_candidate");
        p.Notes.ShouldContain("no_candidate_for_placement");
    }

    // --- resource limits ------------------------------------------------------------------------------------------

    [Fact]
    public void ALimitBelowTheBestModelLeadsToASmallerOne()
    {
        var big = M("dense-32b-instruct", size: "15GB");
        var gpuOnly = Weights.Merge(Weights.Default, ranking: Weights.Default.Ranking with { MainMayUseRam = false });
        Run(Gpu24, [big, Small], w: gpuOnly).Main!.Name.ShouldBe(big.Name);
        var p = Run(Gpu24, [big, Small], limits: new ResourceLimits(GpuGb: 8), w: gpuOnly);
        p.Main!.Name.ShouldBe(Small.Name);
        p.Effective!.GpuFree.ShouldBe(8);
        // every budget sees the limit: the fallback's whole GPU + RAM too
        Memory.FallbackBudget(Gpu24.Within(new ResourceLimits(10, 20))).ShouldBe(30);
    }

    [Fact]
    public void ALimitAboveTheMachineIsClamped()
    {
        var t = Gpu24.Within(new ResourceLimits(1000, 1000));
        t.GpuFree.ShouldBe(Gpu24.GpuFree);
        t.RamUseGb.ShouldBe(Gpu24.RamUseGb);
        var echo = Constraints.Echo(new ConstraintsRequest("auto", 1000, 1000), Gpu24, t);
        echo.GpuGb.ShouldBe(Math.Round(Gpu24.GpuFree, 1));
        echo.GpuClamped.ShouldBeTrue();
        echo.RamClamped.ShouldBeTrue();
        Run(Gpu24, [Small], limits: new ResourceLimits(1000, 1000)).Notes.ShouldNotContain("no_candidate_within_limits");
    }

    [Fact]
    public void NothingWithinTheLimitsIsSaid()
    {
        var p = Run(Gpu24, [Small], limits: new ResourceLimits(GpuGb: 1, RamGb: 1));
        p.Main.ShouldBeNull();
        p.Notes.ShouldContain("no_candidate_within_limits");
    }

    [Fact]
    public void InvalidConstraintsAreRejected()
    {
        Constraints.Invalid(new ConstraintsRequest("cloud"))!.Value.Code.ShouldBe("placement_invalid");
        Constraints.Invalid(new ConstraintsRequest(GpuGb: 0))!.Value.Code.ShouldBe("limit_invalid");
        Constraints.Invalid(new ConstraintsRequest(Gpus: [-1]))!.Value.Code.ShouldBe("limit_invalid");
        Constraints.Invalid(new ConstraintsRequest("GPU", 8, 16, [0, 1])).ShouldBeNull();
        var merged = Constraints.Merge(new ConstraintsRequest(GpuGb: 4), new ConstraintsRequest("ram", 8, 16));
        (merged.Placement, merged.GpuGb, merged.RamGb).ShouldBe(("ram", (double?)4, (double?)16));
    }
}
