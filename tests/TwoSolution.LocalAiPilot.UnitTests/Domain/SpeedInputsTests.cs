using Shouldly;
using TwoSolution.LocalAiPilot.Abstractions.Contracts;
using TwoSolution.LocalAiPilot.Abstractions.Ports;
using TwoSolution.LocalAiPilot.Application;
using TwoSolution.LocalAiPilot.Domain;
using static TwoSolution.LocalAiPilot.Tests.Fx;

namespace TwoSolution.LocalAiPilot.Tests;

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
        Constraints.Bandwidth(new ConstraintsRequest { RamMtS = 3200, RamChannels = 2 }, new MachineData([], 64, 0, null, 6000, 2)).Gbs
            .ShouldBe(Math.Round(51.2 * RamBandwidth.DefaultReadEfficiency, 1));
        Constraints.Bandwidth(new ConstraintsRequest { RamMtS = 3200, RamChannels = 2 }, new MachineData([], 64, 0, 70)).Source.ShouldBe("measured");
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
