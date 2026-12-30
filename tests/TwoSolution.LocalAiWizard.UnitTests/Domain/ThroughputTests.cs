using Shouldly;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>Speed under parallel requests (ADR 0017): batched throughput, the MoE's touched experts, the compute bound,
/// the KV-cache limit, no made-up batching gain, and the concurrency setting.</summary>
public sealed class ThroughputTests
{
    static readonly MachineTier Rtx = MachineTier.From([new GpuReading(98304, Name: "NVIDIA RTX PRO 6000 Blackwell Max-Q Workstation Edition")], 256);
    static readonly ModelShape Dense = new(ArchitectureKind.Dense, [], 8, 8, null, null, 0, "count");
    static readonly ModelShape Moe = new(ArchitectureKind.Moe, [ArchitectureTrait.Moe], 35, 3.3, 33, 2.1, 40, "config");
    static readonly ModelArchitecture MoeArch = new(40, 4, 128, Experts: 256, ActiveExperts: 8);

    static LoadSpeed Under(int n, ModelShape s, ModelArchitecture? arch = null, Placement? pl = null, MachineTier? t = null, int? maxConc = null, double? tflops = -1)
    {
        t ??= Rtx;
        pl ??= new Placement(20, 0);
        var est = Memory.TokensPerSecond(s, pl, t, 0.5, 0.1);
        return Throughput.Under(n, est, est, s, arch, pl, t, 0.5, 0.1, null, maxConc, tflops == -1 ? t.GpuTflops : tflops);
    }

    [Fact]
    public void ConcurrencyOneIsTheSingleStream()
    {
        var l = Under(1, Dense);
        l.Basis.ShouldBe(LoadSpeed.Single);
        l.PerUserTokS.ShouldBe(l.SingleTokS);
        l.ThroughputTokS.ShouldBe(l.SingleTokS);
    }

    [Fact]
    public void BatchingRaisesTheThroughputAndLowersEachUsersSpeed()
    {
        var l = Under(16, Dense);
        l.Basis.ShouldBe(LoadSpeed.Batched);
        l.ThroughputTokS!.Value.ShouldBeGreaterThan(l.SingleTokS!.Value * 4);
        l.PerUserTokS!.Value.ShouldBeLessThan(l.SingleTokS!.Value);
        l.PerUserTokS!.Value.ShouldBe(Math.Round(l.ThroughputTokS!.Value / 16, 1), 0.051);
    }

    [Fact]
    public void AMoeBatchTouchesMoreExperts()
    {
        Throughput.DistinctExperts(256, 8, 1).ShouldBe(8);
        Throughput.DistinctExperts(256, 8, 16).ShouldBe(102.0, 0.1);           // 256 x (1 - (248/256)^16)
        Throughput.DistinctExperts(256, 8, 1000).ShouldBe(256, 0.01);
        // a MoE gains less from batching than a dense model of the same active size: every step reads more experts
        var moe = Under(16, Moe, MoeArch);
        var asDense = Under(16, Moe with { Kind = ArchitectureKind.Dense, Traits = [], RoutedTotalB = null, RoutedActiveB = null });
        moe.Basis.ShouldBe(LoadSpeed.Batched);
        (moe.ThroughputTokS!.Value / moe.SingleTokS!.Value).ShouldBeLessThan(asDense.ThroughputTokS!.Value / asDense.SingleTokS!.Value);
    }

    [Fact]
    public void TheGpuComputeBoundsTheThroughput()
    {
        var l = Under(1024, Dense, tflops: 10);
        l.Basis.ShouldBe(LoadSpeed.ComputeBound);
        l.ThroughputTokS!.Value.ShouldBe(10e12 * Throughput.ComputeEfficiency / (2 * 8e9), 0.1);
    }

    [Fact]
    public void RequestsBeyondTheKvCacheWait()
    {
        Throughput.MaxConcurrency(10, 2).ShouldBe(6);
        Throughput.MaxConcurrency(-1, 2).ShouldBe(1);
        Throughput.MaxConcurrency(10, 0).ShouldBeNull();
        var limited = Under(16, Dense, maxConc: 4);
        var four = Under(4, Dense);
        limited.ThroughputTokS.ShouldBe(four.ThroughputTokS);
        limited.PerUserTokS!.Value.ShouldBe(Math.Round(four.ThroughputTokS!.Value / 16, 1), 0.051);
        limited.MaxConcurrency.ShouldBe(4);
    }

    [Fact]
    public void NoBatchingGainIsMadeUp()
    {
        Under(8, Moe, arch: null).Basis.ShouldBe(LoadSpeed.Sequential);                     // experts per token unknown
        Under(8, Dense, tflops: null).Basis.ShouldBe(LoadSpeed.Sequential);                  // GPU compute unknown
        var ram = Under(8, Dense, pl: new Placement(10, 6));                                 // part in RAM: CPU compute unknown
        ram.Basis.ShouldBe(LoadSpeed.Sequential);
        ram.PerUserTokS!.Value.ShouldBe(Math.Round(ram.SingleTokS!.Value / 8, 1), 0.051);
        var unknown = new ModelShape(ArchitectureKind.Unknown, [], null, null, null, null, 0, "unknown");
        Throughput.Under(8, null, null, unknown, null, new Placement(5, 0), Rtx, 0.5, 0, null, null, 100).PerUserTokS.ShouldBeNull();
        GpuCompute.Lookup("Some Unknown Card").ShouldBeNull();
        MachineTier.From([new GpuReading(24576, Name: "RTX 4090"), new GpuReading(24576, Name: "Mystery")], 64).GpuTflops.ShouldBeNull();
        MachineTier.From([new GpuReading(24576, Name: "Mystery") { Tflops = 50 }], 64).GpuTflops.ShouldBe(50);
    }

    [Fact]
    public void TheConcurrencyComesFromTheRequestTheUseCasesOrTheDefault()
    {
        var def = new ConstraintsRequest { Concurrency = 2, ConcurrencyByUseCase = new Dictionary<string, int> { ["programming"] = 16, ["chat"] = 4 } };
        Constraints.ConcurrencyFor(Constraints.Merge(null, def), ["programming", "chat"]).ShouldBe(16);
        Constraints.ConcurrencyFor(Constraints.Merge(null, def), ["legal"]).ShouldBe(2);
        Constraints.ConcurrencyFor(Constraints.Merge(new ConstraintsRequest { Concurrency = 3 }, def), ["programming"]).ShouldBe(3);
        Constraints.ConcurrencyFor(Constraints.Merge(null, null), []).ShouldBe(1);
        Constraints.Invalid(new ConstraintsRequest { Concurrency = 0 })!.Value.Code.ShouldBe("concurrency_invalid");
        Constraints.Invalid(new ConstraintsRequest { ConcurrencyByUseCase = new Dictionary<string, int> { ["x"] = 5000 } })!.Value.Code.ShouldBe("concurrency_invalid");
    }

    [Fact]
    public void ThePlanJudgesTheMainModelByThePerUserSpeed()
    {
        var g = new[] { Fx.M("dense-8b-instruct", size: "6GB") };
        var one = Selection.Propose(new PlanInput([], g, [], Rtx));
        var many = Selection.Propose(new PlanInput([], g, [], Rtx) { Concurrency = 16 });
        one.Main!.Load!.Basis.ShouldBe(LoadSpeed.Single);
        one.Main.TokS.ShouldBe(one.Main.Load.SingleTokS);
        many.Main!.Load!.Concurrency.ShouldBe(16);
        many.Main.TokS.ShouldBe(many.Main.Load.PerUserTokS);
        many.Main.Load.SingleTokS.ShouldBe(one.Main.TokS);
        many.Main.Load.MaxConcurrency.ShouldNotBeNull();
    }

    static readonly MachineTier Rtx4090 = MachineTier.From([new GpuReading(24576, Name: "NVIDIA GeForce RTX 4090")], 64);

    [Fact]
    public void ASmallerContextPerRequestBuysParallelSlots()
    {
        var g = new[] { Fx.M("dense-14b-instruct", size: "9GB") };
        var one = Selection.Propose(new PlanInput([], g, [], Rtx4090));
        one.Main!.LoadContext.ShouldBe(32768);
        one.Main.Load!.MaxConcurrency!.Value.ShouldBeLessThan(16);
        var many = Selection.Propose(new PlanInput([], g, [], Rtx4090) { Concurrency = 16 });
        many.Main!.Name.ShouldBe("dense-14b-instruct");
        many.Main.LoadReduced.ShouldBeTrue();
        many.Main.KvCache.ShouldBe(Memory.KvQ8);
        many.Main.LoadContext!.Value.ShouldBeLessThan(32768);
        many.Main.Load!.MaxConcurrency!.Value.ShouldBeGreaterThanOrEqualTo(16);
    }

    [Fact]
    public void AModelWithTooFewSlotsIsDroppedWithBothNumbers()
    {
        var g = new[] { Fx.M("dense-14b-instruct", size: "9GB"), Fx.M("dense-3b-instruct", size: "2GB") };
        var plan = Selection.Propose(new PlanInput([], g, [], Rtx4090) { Concurrency = 60 });
        plan.Main!.Name.ShouldBe("dense-3b-instruct");
        var f = plan.Filtered.Single(c => c.Code == "too_few_parallel_slots");
        f["model"].ShouldBe("dense-14b-instruct");
        ((int)f["max_concurrency"]!).ShouldBeLessThan(60);
        f["concurrency"].ShouldBe(60);
        plan.Notes.ShouldNotContain("no_candidate_for_concurrency");
        // at concurrency 1 nothing is dropped for slots
        Selection.Propose(new PlanInput([], g, [], Rtx4090)).Filtered.ShouldNotContain(c => c.Code == "too_few_parallel_slots");
    }

    [Fact]
    public void WhenNoneHasEnoughSlotsTheRoomiestIsTakenAndSaid()
    {
        var g = new[] { Fx.M("dense-14b-instruct", size: "9GB") };
        var plan = Selection.Propose(new PlanInput([], g, [], Rtx4090) { Concurrency = 60 });
        plan.Main!.Name.ShouldBe("dense-14b-instruct");
        plan.Notes.ShouldContain("no_candidate_for_concurrency");
        var f = plan.Filtered.Single(c => c.Code == "no_candidate_for_concurrency");
        ((int)f["max_concurrency"]!).ShouldBe(plan.Main.Load!.MaxConcurrency!.Value);
        plan.Filtered.ShouldNotContain(c => c.Code == "too_few_parallel_slots");
        // the requests beyond the slots wait: per user = throughput of the slots / all requests
        plan.Main.Load.PerUserTokS!.Value.ShouldBe(Math.Round(plan.Main.Load.ThroughputTokS!.Value / 60, 1), 0.051);
    }

    [Fact]
    public void VllmSlotsComeFromItsKvPool()
    {
        var m = Fx.M("dense-14b-instruct:vllm", size: "18GB");
        var cfg = new ModelConfig("vllm", 0.9);
        var fit = Memory.MainFit(m, Rtx4090, cfg);
        var perSeq = Memory.KvGb(Memory.ContextOf(m, cfg), m.Architecture, 14);
        Memory.Slots(m, cfg, fit, 14).ShouldBe(Math.Max(1, (int)Math.Floor((fit.Gb!.Value - 18 - Memory.OverheadGb) / perSeq)));
        Memory.SlotFit(m, Rtx4090, cfg, fit, 64, 14).ShouldBeNull();       // vLLM is sized by its share, no reduction
    }
}
