using System.Text.Json.Nodes;
using Shouldly;
using TwoSolution.LocalAiPilot.Domain;
using TwoSolution.LocalAiPilot.Infrastructure;
using static TwoSolution.LocalAiPilot.Tests.Fx;

namespace TwoSolution.LocalAiPilot.Tests;

/// <summary>The fixes the scenario comparison against the real leaderboards led to (ADR 0009,
/// docs/evaluation/scenario-fixes.md); each test fails without its fix.</summary>
public sealed class ScenarioFixTests
{
    static readonly MachineTier Gpu24 = MachineTier.From([new GpuReading(24 * 1024)], 64);

    [Fact]
    public void TheCardsMaximumContextIsNoLoadSetting()
    {
        var m = M("long-27b", "Supports 256K context natively.");
        ModelReading.ContextLength(m).ShouldBe(262144);
        Memory.ContextOf(m, null).ShouldBe(Memory.DefaultContext);
        Memory.ContextOf(m with { ConfigContext = 131072 }, null).ShouldBe(131072);      // the catalog's config is
        Memory.ContextOf(M("short-7b", "Trained with 8k context."), null).ShouldBe(8192);
    }

    [Fact]
    public void OnlyAttentionLayersHoldAKvCache()
    {
        var types = new JsonArray([.. Enumerable.Range(0, 64).Select(i => (JsonNode)JsonValue.Create(i % 4 == 3 ? "full_attention" : "linear_attention"))]);
        var cfg = new JsonObject { ["num_hidden_layers"] = 64, ["num_attention_heads"] = 24, ["num_key_value_heads"] = 4, ["head_dim"] = 256, ["layer_types"] = types };
        var a = HuggingFaceConnector.Architecture(cfg)!;
        a.Layers.ShouldBe(16);
        a.SlidingShare.ShouldBe(0);
        var mamba = new JsonObject { ["num_hidden_layers"] = 4, ["num_attention_heads"] = 8, ["num_key_value_heads"] = 2, ["head_dim"] = 64,
                                     ["layers_block_type"] = new JsonArray("mamba", "attention", "mamba", "mamba") };
        HuggingFaceConnector.Architecture(mamba)!.Layers.ShouldBe(1);
        var interval = new JsonObject { ["num_hidden_layers"] = 48, ["num_attention_heads"] = 16, ["num_key_value_heads"] = 2, ["head_dim"] = 256, ["full_attention_interval"] = 4 };
        HuggingFaceConnector.Architecture(interval)!.Layers.ShouldBe(12);
    }

    [Fact]
    public void TheConfigsExpertsAreRead()
    {
        var moe = new JsonObject { ["num_hidden_layers"] = 24, ["num_attention_heads"] = 64, ["num_key_value_heads"] = 8, ["head_dim"] = 64,
                                   ["num_local_experts"] = 32, ["num_experts_per_tok"] = 4 };
        var a = HuggingFaceConnector.Architecture(moe)!;
        a.Experts.ShouldBe(32);
        a.ActiveExperts.ShouldBe(4);
        var dense = new JsonObject { ["num_hidden_layers"] = 64, ["num_attention_heads"] = 64, ["num_key_value_heads"] = 8, ["head_dim"] = 128 };
        HuggingFaceConnector.Architecture(dense)!.Experts.ShouldBe(0);
    }

    [Fact]
    public void AVisionProjectorSaysNothingAboutTheWeights()
    {
        var m = M("big-35b-a3b") with { Files = ["models/Big-35B-A3B-Quality.gguf", "mmproj/mmproj-F16.gguf", "models/mtp-Big-Q4_0.gguf"] };
        Quantization.Of(m).ShouldBe(Quantization.Default);
        Memory.WeightsGb(m)!.Value.ShouldBeLessThan(25);
    }

    [Fact]
    public void ActiveParametersComeFromTheCardTheLineageOrTheConfig()
    {
        ModelReading.ActiveParams("pocket-26b", "A Gemma 4 26B-A4B mixture-of-experts model.", 26).ShouldBe(4);
        var tune = M("fancy-tune-30b") with { Lineage = [new LineageLink("someone/Fancy-Tune", Relation.Self, 0), new LineageLink("Qwen/Qwen3-30B-A3B", Relation.Finetune, 1)] };
        ModelReading.ActiveOf(tune, 30).ShouldBe(3);
        var neo = M("gpt-oss-20b-neo", tags: ["moe"]) with { Architecture = new ModelArchitecture(24, 8, 64, Experts: 32, ActiveExperts: 4) };
        ModelReading.ActiveOf(neo, 20)!.Value.ShouldBeInRange(3.5, 5);
    }

    [Fact]
    public void TheConfigDecidesWhetherAModelIsAMixtureOfExperts()
    {
        var tagged = M("qwen3-32b", tags: ["moe"]);
        ModelReading.LooksLikeMoe(tagged).ShouldBeTrue();
        ModelReading.LooksLikeMoe(tagged with { Architecture = new ModelArchitecture(64, 8, 128, Experts: 0) }).ShouldBeFalse();
    }

    [Fact]
    public void AComputerUseAgentIsNoCodingModel()
    {
        var caps = Capabilities.Merge(Capabilities.Of(M("ui-mate-27b", tags: ["agent", "computer-use"]), Weights.Default));
        caps.ShouldNotContainKey("code");
        caps["tools"].Value.ShouldBe(CapabilityValue.Has);
        Capabilities.Merge(Capabilities.Of(M("coder-27b", tags: ["agent"]), Weights.Default))["code"].Value.ShouldBe(CapabilityValue.Has);
    }

    [Fact]
    public void AModelOfUnknownSizeIsNotProposed()
    {
        var ranked = Selection.Rank([], [M("mystery"), M("known-8b", size: "5GB")], Gpu24, ScoringContext.Heuristic([]));
        Names(ranked).ShouldNotContain("mystery");
        Names(ranked).ShouldContain("known-8b");
    }

    static BenchmarkRow Eci(string model, double raw) => new("epoch", BenchmarkCatalog.Eci, model, raw);
    static BenchmarkRow Arena(string model, double raw) => new("lmarena", BenchmarkCatalog.ArenaOverall, model, raw);

    [Fact]
    public void AnUnmeasuredBenchmarkIsUnknownNotBad()
    {
        // new-27b: measured only in the arena, high; old-30b: measured on both, lower - the better model wins
        var book = Book([.. Filler(BenchmarkCatalog.ArenaOverall, "lmarena"), Arena("new-27b", 70), Eci("old-30b", 150), Arena("old-30b", 50)]);
        var ctx = new ScoringContext([], book);
        var gallery = new[] { M("new-27b", size: "17GB"), M("old-30b", tags: ["instruction-tuned", "chat"], size: "18GB") };
        Selection.Rank([], gallery, Gpu, ctx)[0].Name.ShouldBe("new-27b");
    }

    [Fact]
    public void AFineTunesInheritedValuesDoNotCarryOverTheGap()
    {
        var book = Book([.. Filler(BenchmarkCatalog.ArenaOverall, "lmarena"), Eci("base-8b", 190)]);
        var tune = M("tune-8b", size: "5GB") with { Lineage = [new LineageLink("someone/tune-8b", Relation.Self, 0), new LineageLink("base-8b", Relation.Finetune, 1)] };
        var own = M("base-8b", size: "5GB");
        var ctx = new ScoringContext([], book);
        var t = Scoring.Score("tune-8b", tune, 40, ctx);
        var b = Scoring.Score("base-8b", own, 40, ctx);
        t.Evidence.ShouldAllBe(e => e.Tier == EvidenceTier.BaseModel);
        Scoring.OwnShare([.. t.Evidence.Select(e => (e, 1.0))]).ShouldBe(0);
        t.Final.ShouldBeLessThan(b.Final);
        t.EstimatePart.ShouldBe(Math.Round(40 * Scoring.EstimateTrust * (1 - Math.Sqrt(t.Coverage) * t.TierWeight), 2), 0.01);
    }

    [Fact]
    public void TheFallbackIsNeverDominatedByTheMainModel()
    {
        var gallery = new[]
        {
            M("main-32b", "General chat model", ["instruction-tuned", "coding", "function-calling"], "19GB"),
            M("weak-70b", "Older big chat model", ["instruction-tuned"], "40GB"),
        };
        var plan = Plan(["programming"], gallery, [], Gpu);
        plan.Main.ShouldNotBeNull();
        if (plan.Fallback is { } fb) Selection.Dominates(plan.Main, fb).ShouldBeFalse();
    }
}
