using System.Text.Json.Nodes;
using Shouldly;
using TwoSolution.LocalAiWizard.Domain;
using TwoSolution.LocalAiWizard.Infrastructure;
using static TwoSolution.LocalAiWizard.Tests.Fx;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>Architecture-aware memory and speed (ADR 0013): the estimates against the recorded real measurements, one
/// test per architecture type, the speed order on the same hardware, and the memory rules per type.</summary>
public sealed class ArchitectureAwareTests
{
    public const double Low = 0.6, High = 1.6;

    static IEnumerable<MeasuredSpeed> Of(Func<MeasuredSpeed, bool> type)
    {
        var rows = MeasurementSet.Rows.Where(type).ToList();
        rows.ShouldNotBeEmpty("the reference set needs a measurement of this architecture type");
        return rows;
    }

    static void WithinTolerance(IEnumerable<MeasuredSpeed> rows)
    {
        foreach (var r in rows)
        {
            r.Ratio.ShouldNotBeNull($"{r}: no estimate");
            r.Ratio!.Value.ShouldBeInRange(Low, High, $"{r}: estimated {r.Estimate} tok/s, measured {r.Entry.TokPerSec} ({r.Entry.SourceUrl})");
        }
    }

    static bool Has(MeasuredSpeed r, string trait) => r.Shape.Traits.Contains(trait);

    [Fact] public void DenseFullAttention() => WithinTolerance(Of(r => r.Shape.Kind == ArchitectureKind.Dense && !Has(r, ArchitectureTrait.Gqa) && !Has(r, ArchitectureTrait.SlidingWindow)));
    [Fact] public void DenseGroupedQueryAttention() => WithinTolerance(Of(r => r.Shape.Kind == ArchitectureKind.Dense && Has(r, ArchitectureTrait.Gqa) && !Has(r, ArchitectureTrait.Hybrid)));
    [Fact] public void SlidingWindow() => WithinTolerance(Of(r => Has(r, ArchitectureTrait.SlidingWindow)));
    [Fact] public void MixtureOfExperts() => WithinTolerance(Of(r => r.Shape.IsMoe && !Has(r, ArchitectureTrait.Hybrid)));
    [Fact] public void HybridLinearAttention() => WithinTolerance(Of(r => Has(r, ArchitectureTrait.Hybrid) && !r.Shape.IsMoe));
    [Fact] public void HybridMixtureOfExperts() => WithinTolerance(Of(r => Has(r, ArchitectureTrait.Hybrid) && r.Shape.IsMoe));
    [Fact] public void MultiGpuLayerSplit() => WithinTolerance(Of(r => r.Tier.Gpus > 1));

    [Fact]
    public void EveryMeasurementIsWithinTolerance() => WithinTolerance(MeasurementSet.Rows);

    [Fact]
    public void MoeActiveParametersComeFromTheConfig()
    {
        var oss = MeasurementSet.Rows.First(r => r.Entry.Model.StartsWith("gpt-oss-120b", StringComparison.Ordinal)).Shape;
        oss.ActiveFrom.ShouldBe("config");
        oss.ActiveB!.Value.ShouldBeInRange(4.5, 6.5);              // OpenAI states 5.1B active
        oss.RoutedTotalB!.Value.ShouldBeGreaterThan(100);          // every expert is resident
    }

    [Fact]
    public void TheSpeedOrderOnTheSameHardwareMatches()
    {
        foreach (var g in MeasurementSet.Rows.GroupBy(r => r.Hardware).Where(g => g.Count() > 1))
        {
            var rows = g.ToList();
            for (var i = 0; i < rows.Count; i++)
                for (var j = 0; j < rows.Count; j++)
                    if (rows[i].Entry.TokPerSec > rows[j].Entry.TokPerSec * 1.1)
                        rows[i].Estimate!.Value.ShouldBeGreaterThan(rows[j].Estimate!.Value,
                            $"{g.Key}: {rows[i].Entry.Model} is measured faster than {rows[j].Entry.Model}");
        }
    }

    [Fact]
    public void AnUnknownArchitectureHasNoMadeUpSpeed()
    {
        // a MoE nothing tells the active share of: speed unknown, low confidence, never a speed advantage
        var m = M("mystery-moe-100b", "A mixture of experts model.") with { Tags = ["moe"] };
        var s = Shapes.Of(m);
        s.IsMoe.ShouldBeTrue();
        s.SpeedKnown.ShouldBeFalse();
        Memory.TokensPerSecond(s, new Placement(60, 0), MachineTier.From([new GpuReading(80 * 1024)], 128)).ShouldBeNull();
        Memory.JudgedSpeed(null, null, null).Confidence.ShouldBe(SpeedConfidence.Unknown);
        Memory.SpeedFactor(null).ShouldBe(1.0);                    // no penalty, but no number to win with either
        var card = Scoring.Score("a-30b", M("a-30b"), 50, new ScoringContext(["chat"]), totalParamsB: 30);
        var known = new Candidate("a-30b", "a-30b", 30, 20, [], 1, false, false, "ability", 0, "", "a", null, card, []) { TokS = 30 };
        var unknown = known with { Name = "b", TokS = null };
        Selection.Dominates(unknown, known).ShouldBeFalse();
    }

    [Fact]
    public void MoeExpertsOffloadToRamFirst()
    {
        var t = MachineTier.From([new GpuReading(24 * 1024, 0, "RTX 4090")], 128, ramBwGbs: 80);
        var moe = new ModelShape(ArchitectureKind.Moe, [ArchitectureTrait.Moe], 120, 5, 115, 3.6, 36, "config");
        var allGpu = Memory.TokensPerSecond(moe, new Placement(64, 0), t, 0.53)!.Value;
        var offload = Memory.TokensPerSecond(moe, new Placement(20, 44), t, 0.53)!.Value;
        var dense = new ModelShape(ArchitectureKind.Dense, [], 120, 120, null, null, 0, "dense");
        var denseSplit = Memory.TokensPerSecond(dense, new Placement(20, 44), t, 0.53)!.Value;
        offload.ShouldBeLessThan(allGpu);
        offload.ShouldBeGreaterThan(denseSplit * 10);              // only the picked experts' RAM share is read per token
        offload.ShouldBeGreaterThan(5);                            // a 120B MoE with experts in RAM still answers
    }

    [Fact]
    public void KvReadsAndBackendsSlowTheToken()
    {
        var t = MachineTier.From([new GpuReading(24 * 1024, 0, "RTX 4090")], 64);
        var s = new ModelShape(ArchitectureKind.Dense, [], 8, 8, null, null, 0, "dense");
        var pl = new Placement(6, 0);
        var bare = Memory.TokensPerSecond(s, pl, t)!.Value;
        Memory.TokensPerSecond(s, pl, t, kvReadGb: 4)!.Value.ShouldBeLessThan(bare);
        Memory.TokensPerSecond(s, pl, t, backend: "transformers")!.Value.ShouldBe(Math.Round(bare * 0.5, 1), 0.1);
        Memory.TokensPerSecond(s, pl, t, backend: "llama-cpp")!.Value.ShouldBe(bare);
    }

    [Fact]
    public void EachArchitectureKindIsCalibratedOnItsOwn()
    {
        var ctx = new ScoringContext(["chat"], SpeedRatio: 0.8) { SpeedRatios = new Dictionary<string, double> { [ArchitectureKind.Moe] = 1.4 } };
        ctx.RatioFor(ArchitectureKind.Moe).ShouldBe(1.4);
        ctx.RatioFor(ArchitectureKind.Dense).ShouldBe(0.8);
    }

    [Fact]
    public void MlaKeepsASmallKvCache()
    {
        // DeepSeek-V3: 61 layers, 128 heads, kv_lora_rank 512 + rope 64 per token and layer instead of 128 x 2 x 192
        var cfg = new JsonObject
        {
            ["num_hidden_layers"] = 61, ["num_attention_heads"] = 128, ["num_key_value_heads"] = 128, ["hidden_size"] = 7168,
            ["kv_lora_rank"] = 512, ["qk_rope_head_dim"] = 64, ["n_routed_experts"] = 256, ["num_experts_per_tok"] = 8,
            ["moe_intermediate_size"] = 2048, ["intermediate_size"] = 18432, ["first_k_dense_replace"] = 3, ["n_shared_experts"] = 1,
            ["num_nextn_predict_layers"] = 1, ["model_type"] = "deepseek_v3",
        };
        var a = Arch(cfg);
        Memory.KvGb(32768, a).ShouldBeLessThan(2.5);               // about 2.1 GB at f16; full MHA would be ~150 GB
        var m = M("DeepSeek-V3-671B") with { Architecture = a };
        var s = Shapes.Of(m, 671);
        s.Traits.ShouldContain(ArchitectureTrait.Mla);
        s.Traits.ShouldContain(ArchitectureTrait.Mtp);
        s.Traits.ShouldContain(ArchitectureTrait.SharedExperts);
        s.ActiveB!.Value.ShouldBeInRange(25, 45);                   // DeepSeek states 37B active
    }

    [Fact]
    public void ProjectorsAndDraftHeadsAddMemory()
    {
        var plain = M("vision-12b-Q4_K_M") with { Files = ["vision-12b-Q4_K_M.gguf"] };
        var withProjector = plain with { Files = ["vision-12b-Q4_K_M.gguf", "mmproj-vision-12b-F16.gguf"] };
        var withDraft = plain with { Files = ["vision-12b-Q4_K_M.gguf", "vision-12b-mtp-Q8_0.gguf"] };
        Memory.WeightsGb(withProjector)!.Value.ShouldBe(Memory.WeightsGb(plain)!.Value + Shapes.ProjectorGb, 0.11);
        Memory.WeightsGb(withDraft)!.Value.ShouldBeGreaterThan(Memory.WeightsGb(plain)!.Value);
        Shapes.Of(withProjector).Traits.ShouldContain(ArchitectureTrait.Projector);
        Quantization.Of(withProjector).Label.ShouldBe("Q4_K_M");    // the projector's F16 says nothing about the weights
    }

    [Fact]
    public void BitNetIsALowBitFormatWithoutPenalty()
    {
        var m = M("bitnet-b1.58-2B-4T") with { Files = ["ggml-model-i2_s.gguf"] };
        var q = Quantization.Of(m);
        q.Label.ShouldBe("BitNet");
        q.Penalty.ShouldBe(0);
        q.BytesPerParam.ShouldBeLessThan(0.3);
        ModelReading.UnfitReason(m).ShouldBe("");
        Shapes.Of(m).Traits.ShouldContain(ArchitectureTrait.LowBit);
    }

    [Fact]
    public void AllExpertsOfAMoeAreResident()
    {
        var oss = MeasurementSet.Rows.First(r => r.Entry.Model.StartsWith("gpt-oss-20b", StringComparison.Ordinal));
        Memory.Footprint(oss.Model, new ModelConfig(ContextSize: 4096), oss.Tier)!.Value.ShouldBeGreaterThan(11);   // 10.8 GiB file
        (oss.Shape.ActiveB!.Value * Quantization.Of(oss.Model).BytesPerParam).ShouldBeLessThan(3.5);                // per token
    }

    static ModelArchitecture Arch(JsonObject cfg)
    {
        var a = HuggingFaceConnector.Architecture(cfg)!;
        return new ModelArchitecture(a.Layers, a.KvHeads, a.HeadDim, a.SlidingWindow, a.SlidingShare ?? 0, a.Experts, a.ActiveExperts)
        {
            Dims = a.Dims is { } d ? new ModelDims(d.HiddenSize, d.IntermediateSize, d.MoeIntermediateSize, d.SharedIntermediateSize, d.VocabSize,
                                                   d.KvLoraRank, d.QkRopeHeadDim, d.MtpLayers, d.DenseLayers, d.ModelType, d.TotalLayers) : null,
        };
    }
}
