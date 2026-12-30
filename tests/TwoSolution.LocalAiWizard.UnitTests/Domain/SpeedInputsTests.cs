using Shouldly;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Domain;
using static TwoSolution.LocalAiWizard.Tests.Fx;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The speed inputs of ADR 0016: the effective RAM bandwidth (measured, computed from the DIMMs and the CPU, or
/// assumed) and the relative speed floor for candidates that use RAM.</summary>
public sealed class SpeedInputsTests
{
    // --- effective RAM bandwidth ----------------------------------------------------------------------------------

    [Fact]
    public void TheBandwidthIsComputedFromTheDimmsAndChannels()
    {
        var b = RamBandwidth.Of(null, 6000, 2, null);              // DDR5-6000 dual channel: 96 GB/s peak
        b.Source.ShouldBe("computed");
        b.Gbs.ShouldBe(Math.Round(96 * RamBandwidth.DefaultReadEfficiency, 1));
        RamBandwidth.Of(null, 6000, 2, null, 0.8).Gbs.ShouldBe(76.8);
    }

    [Fact]
    public void TheCpuCapsTheBandwidth()
    {
        // twelve channels of DDR5-4800 (460.8 GB/s) on a CPU whose fabric reads at most 240 GB/s
        RamBandwidth.Of(null, 4800, 12, 240).Gbs.ShouldBe(Math.Round(240 * RamBandwidth.DefaultReadEfficiency, 1));
        RamBandwidth.Of(null, 4800, 12, 1000).Gbs.ShouldBe(Math.Round(460.8 * RamBandwidth.DefaultReadEfficiency, 1));
    }

    [Fact]
    public void AMeasuredValueWinsAndUnknownIsAssumed()
    {
        RamBandwidth.Of(55, 6000, 2, 40).ShouldBe(new RamBandwidth(55, "measured"));
        RamBandwidth.Of(null, null, 2, 100).ShouldBe(new RamBandwidth(MachineTier.DefaultRamBw, "assumed"));
        // the request's DIMMs before the host's detection, the host's measurement before both
        Constraints.Bandwidth(new ConstraintsRequest { RamMts = 3200, RamChannels = 2 }, new MachineData([], 64, 0, null, 6000, 2)).Gbs
            .ShouldBe(Math.Round(51.2 * RamBandwidth.DefaultReadEfficiency, 1));
        Constraints.Bandwidth(new ConstraintsRequest { RamMts = 3200, RamChannels = 2 }, new MachineData([], 64, 0, 70)).Source.ShouldBe("measured");
        Constraints.Invalid(new ConstraintsRequest { RamChannels = 0 })!.Value.Code.ShouldBe("hardware_invalid");
    }

    [Fact]
    public void TheSpeedFollowsTheBandwidth()
    {
        var shape = new ModelShape(ArchitectureKind.Dense, [], 8, 8, null, null, 0, "count");
        var pl = new Placement(0, 6);
        double? Tps(double bw) => Memory.TokensPerSecond(shape, pl, MachineTier.From([], 64, ramBwGbs: bw));
        Tps(100)!.Value.ShouldBeGreaterThan(Tps(50)!.Value * 1.6);
        MachineTier.From([], 64).RamBandwidth.Source.ShouldBe("assumed");
    }
}

/// <summary>The relative speed floor (ADR 0016): a candidate that uses RAM against the best one needing less RAM.</summary>
public sealed class SpeedFloorTests
{
    static Candidate C(string name, double strength, double ram, double tokS)
        => new(name, name, 8, 8 + ram, [], 1, false, false, "plain", 0, "", "", null,
               new ScoreCard(strength, 0, 0, 1, 0, 0, 0, 0, 0, "", 0, null, 0, 1, 0, [], "", false, ""), [])
        { Placement = new Placement(8, ram), TokS = tokS };

    static readonly MachineTier Gpu = MachineTier.From([new GpuReading(12 * 1024)], 64);

    [Fact]
    public void TheFloorKeepsAndDropsAtTheThreshold()
    {
        var onGpu = C("on-gpu", 50, 0, 40);
        var atFloor = C("spill-at-floor", 60, 4, 20);        // exactly 50 % of 40 tok/s: kept
        var below = C("spill-below", 70, 6, 9.9);            // 49.5 % of the 20 tok/s of the best one with less RAM: dropped
        var dropped = new List<Coded>();
        var kept = Selection.SpeedFloor([onGpu, atFloor, below], Gpu, 50, dropped: dropped);
        kept.Select(c => c.Name).ShouldBe(["on-gpu", "spill-at-floor"]);
        var d = dropped.Single();
        d.Code.ShouldBe("slower_than_less_ram_alternative");
        d["model"].ShouldBe("spill-below");
        d["alternative"].ShouldBe("spill-at-floor");         // the best candidate needing less RAM, not the fastest
        d["tok_s"].ShouldBe(9.9);
        d["alternative_tok_s"].ShouldBe(20.0);
        Selection.SpeedFloor([onGpu, atFloor, below], Gpu, 0).Count.ShouldBe(3);                       // 0 = off
        Selection.SpeedFloor([onGpu, below], MachineTier.From([], 64), 50).Count.ShouldBe(2);           // a CPU machine: all RAM
        Selection.SpeedFloor([onGpu, below with { TokS = 5 }], Gpu, 50, active: "spill-below").Count.ShouldBe(2);  // the running one stays judged
    }

    [Fact]
    public void ThePlanReportsWhatTheFloorDropped()
    {
        var g8 = MachineTier.From([new GpuReading(8 * 1024, 0, "", 360)], 32, ramBwGbs: 80);
        var g = new[] { M("moe-30b-a3b-instruct", size: "18GB"), M("small-4b-instruct", size: "3GB") };
        var w = Weights.Merge(Weights.Default, ranking: Weights.Default.Ranking with { MinSpeedVsLessRamPercent = 100, SwitchMargin = 0 });
        var p = Selection.Propose(new PlanInput([], g, [], g8, Today: "2026-12-25", Weights: w));
        p.Main!.Name.ShouldBe("small-4b-instruct");
        p.Filtered.ShouldContain(f => f.Code == "slower_than_less_ram_alternative" && (string)f["model"]! == "moe-30b-a3b-instruct");
    }
}
