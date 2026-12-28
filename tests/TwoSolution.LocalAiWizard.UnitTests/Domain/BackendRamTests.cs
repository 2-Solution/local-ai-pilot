using Shouldly;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Domain;
using static TwoSolution.LocalAiWizard.Tests.Fx;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The host RAM a backend process takes besides the model's part in RAM (ADR 0016): defaults per backend, the
/// configured and measured figures over them, the RAM budget and the RAM limit it counts against.</summary>
public sealed class BackendRamTests
{
    [Fact]
    public void EachBackendHasADocumentedDefault()
    {
        BackendRam.KindOf(M("granite-4.2-8b:vllm"), null).ShouldBe(BackendRam.Vllm);
        BackendRam.KindOf(M("qwen4-35b-a3b-fp8"), "cuda13-vllm-fork").ShouldBe(BackendRam.Vllm);
        BackendRam.KindOf(M("phi-5"), "transformers").ShouldBe(BackendRam.Transformers);
        BackendRam.KindOf(M("qwen3-8b"), "llama-cpp").ShouldBe(BackendRam.LlamaCpp);
        BackendRam.Defaults[BackendRam.LlamaCpp].ShouldBe(new RamOverhead(1.0, BackendRam.Assumed));
        BackendRam.Defaults[BackendRam.Vllm].ShouldBe(new RamOverhead(30.0, BackendRam.Reference));   // the prod measurement, 25.12.2026
        BackendRam.Defaults[BackendRam.Transformers].Source.ShouldBe(BackendRam.Assumed);
    }

    [Fact]
    public void MeasuredBeatsConfiguredBeatsDefault()
    {
        var t = BackendRam.Table(new Dictionary<string, double> { ["vllm"] = 20, ["transformers"] = 6 }, new Dictionary<string, double> { ["vllm"] = 24.6 });
        t["vllm"].ShouldBe(new RamOverhead(24.6, BackendRam.Measured));
        t["transformers"].ShouldBe(new RamOverhead(6, BackendRam.Configured));
        t["llama-cpp"].ShouldBe(BackendRam.Defaults["llama-cpp"]);
        Constraints.Invalid(new ConstraintsRequest { BackendRamOverheadGb = new Dictionary<string, double> { ["ollama"] = 1 } })!.Value.Code.ShouldBe("hardware_invalid");
        Constraints.Invalid(new ConstraintsRequest { BackendRamOverheadGb = new Dictionary<string, double> { ["vllm"] = -1 } })!.Value.Code.ShouldBe("hardware_invalid");
    }

    [Fact]
    public void AModelFullyOnTheGpuStillTakesHostRam()
    {
        var fit = Memory.MainFit(M("qwen4-35b-a3b-fp8"), Gpu, new ModelConfig("cuda13-vllm-fork", 0.55));
        fit.Fits.ShouldBeTrue();
        fit.Placement!.RamGb.ShouldBe(0);
        fit.Placement.RamOverheadGb.ShouldBe(30);
        fit.Placement.RamOverheadSource.ShouldBe(BackendRam.Reference);
        fit.Placement.RamTotalGb.ShouldBe(30);
    }

    [Fact]
    public void TheOverheadCountsAgainstTheRamBudgetAndItsLimit()
    {
        // 128 GB RAM x 0.8 = 102.4 GB usable; a RAM limit of 20 GB leaves no room for vLLM's 30 GB
        var limited = Gpu.Within(new ResourceLimits(RamGb: 20));
        Memory.MainFit(M("qwen4-35b-a3b-fp8"), limited, new ModelConfig("cuda13-vllm-fork", 0.55)).Fits.ShouldBeFalse();
        Memory.MainFit(M("qwen4-35b-a3b-fp8"), limited with { RamOverheads = BackendRam.Table(null, new Dictionary<string, double> { ["vllm"] = 12 }) },
                       new ModelConfig("cuda13-vllm-fork", 0.55)).Fits.ShouldBeTrue();
        // on a CPU machine the model's RAM plus the overhead must fit the RAM
        var cpu = MachineTier.From([], 16);                       // 12.8 GB usable
        var m = M("dense-11b-instruct", size: "11.5GB");
        Memory.MainFit(m, cpu with { RamOverheads = BackendRam.Table(new Dictionary<string, double> { ["llama-cpp"] = 0 }, null) }).Fits.ShouldBeTrue();
        Memory.MainFit(m, cpu).Fits.ShouldBeFalse();
        // the RAM row of the memory graphic shows the overhead with the model
        var rows = MemoryGraphic.Rows(Gpu, new Placement(40, 0) { RamOverheadGb = 30 }, null);
        rows.Single(r => r.Memory == "ram").MainGb.ShouldBe(30);
        rows.Single(r => r.Memory == "gpu").MainGb.ShouldBe(40);
    }

    [Fact]
    public void TheFallbackLeavesRoomForBothBackends()
    {
        var g = new[] { M("big-moe-120b-a5b-instruct", size: "70GB") };
        var t = MachineTier.From([new GpuReading(96 * 1024)], 100);           // 80 GB usable RAM
        (Selection.FallbackOf([], [], t, "m", gallery: g, mainGb: 60, mainParams: 35).Chosen?.Placement?.RamOverheadGb).ShouldBe(1);
        // a main model whose backend takes 79.5 GB of host RAM leaves the fallback's backend none beside it: it fits only
        // with the main model unloaded
        var beside = Selection.FallbackOf([], [], t, "m", gallery: g, mainGb: 60, mainParams: 35, mainRamGb: 79.5).Chosen;
        beside!.UnloadsMain.ShouldBeTrue();
        var small = MachineTier.From([new GpuReading(96 * 1024)], 1);           // 0.8 GB usable RAM: no room for any backend
        (Selection.FallbackOf([], [], small, "m", gallery: g, mainGb: 10, mainParams: 35).Chosen).ShouldBeNull();
    }

    [Fact]
    public void TheHostsMeasurementReachesThePlan()
    {
        new MachineData([], 64, 0) { RamOverheadGb = new Dictionary<string, double> { ["vllm"] = 24 } }.RamOverheadGb!["vllm"].ShouldBe(24);
        Mapping.ToData(new Placement(40, 0) { RamOverheadGb = 24, RamOverheadSource = BackendRam.Measured })!
            .ShouldBe(new PlacementData(40, 0) { RamOverheadGb = 24, RamOverheadSource = BackendRam.Measured });
    }
}
