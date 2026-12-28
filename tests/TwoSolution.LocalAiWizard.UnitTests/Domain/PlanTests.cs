using TwoSolution.LocalAiWizard.Domain;
using Shouldly;
using static TwoSolution.LocalAiWizard.Tests.Fx;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>Ported from aipc test_usecases.py (PlanEngine): the plan picks a main and a fallback per machine and use case.</summary>
public sealed class PlanEngineTests
{
    static (Candidate? C, bool) Fb(IReadOnlyList<string> cats, IReadOnlyList<GalleryModel> installed, MachineTier t, string? main,
                                   IReadOnlyList<GalleryModel>? gallery = null, double mainGb = 0, double mainParams = 0, string? active = null)
        => Selection.FallbackOf(cats, installed, t, main, null, null, gallery, mainGb, mainParams, active);

    [Fact]
    public void ProgrammingPrefersCodeModels()
    {
        (Selection.Rank(["programming"], Gallery, Gpu)[0].Name).ShouldBe("qwen3-coder-30b-a3b");
        var p = Plan(["programming"], Gallery, [M("glm-4.5-air-q4_k_m")], Gpu, onDisk: ["glm-4.5-air-q4_k_m"]);
        p.Main!.Name.ShouldBe("qwen3-coder-30b-a3b");
    }

    [Fact]
    public void NoUseCaseStrengthDecides()
    {
        var small = Gallery.Where(m => m.Name != "qwen3-32b" && !m.Name.StartsWith("whisper") && !m.Name.StartsWith("nomic")).ToList();
        (Plan([], small, [], Gpu).Main!.Name).ShouldBe("qwen3-coder-30b-a3b");   // the biggest that still fits
    }

    [Fact]
    public void SpeechAndEmbeddingNeverCandidates()
    {
        (ModelReading.SpeechOnly("whisper-large-v3", "Speech recognition")).ShouldBeTrue();
        (ModelReading.SpeechOnly("nomic-embed-text-v1.5", "Embedding model")).ShouldBeTrue();
        var names = Names(Selection.Rank(["support"], Gallery, Gpu));
        names.ShouldNotContain("whisper-large-v3");
        names.ShouldNotContain("nomic-embed-text-v1.5");
    }

    [Fact]
    public void SizeFromName()
    {
        (ModelReading.SizeParams("Qwen3-30B-A3B")).ShouldBe(30);
        (ModelReading.SizeParams("GLM-4.5-Air")).ShouldBeNull();
        (ModelReading.SizeParams("llama-3.1")).ShouldBeNull();
        (ModelReading.ActiveParams("Qwen3-30B-A3B")).ShouldBe(3.0);
        (ModelReading.ActiveParams("llama-3.1-8b")).ShouldBeNull();
        (ModelReading.ActiveParams("deepseek-v4-flash",
            "V4-Pro with 1.6T parameters (49B activated) and V4-Flash with 284B parameters (13B activated)", 284)).ShouldBe(13.0);
    }

    [Fact]
    public void SizeFromGalleryField()
    {
        (ModelReading.SizeBytes(M("x", size: "20066211072B"))).ShouldBe(18.7);
        (ModelReading.SizeBytes(M("x", size: "9.3GB"))).ShouldBe(9.3);
        (ModelReading.SizeBytes(M("x", size: "327MB"))).ShouldBe(0.3);
        (ModelReading.SizeBytes(M("qwen3-32b"))).ShouldBeNull();
    }

    [Fact]
    public void AbilitiesFromTags()
    {
        (ModelReading.Sorted(ModelReading.Abilities(M("qwen3-coder", tags: ["coding", "function-calling", "long-context", "llm"])))).ShouldBe(new[] { "code", "long", "tools" });
        (ModelReading.Abilities(M("x", tags: ["instruction-tuned"]))).ShouldNotContain("code");
    }

    [Fact]
    public void TooLargeIsNotACandidate()
    {
        var big = Gallery.Append(M("llama-3.1-405b", "General")).ToList();
        (Names(Selection.Rank([], big, Cpu))).ShouldNotContain("llama-3.1-405b");
        var got = Selection.Rank([], Gallery, Gpu, onDisk: ["llama-3.1-8b-instruct"]);
        got[0].Name.ShouldBe("qwen3-32b");                    // installed is only a tie-breaker
        (got.First(c => c.Name == "llama-3.1-8b-instruct").Installed).ShouldBeTrue();
    }

    [Fact]
    public void GpuMemoryIsUsedButNotToTheBrink()
    {
        var t24 = MachineTier.From([new GpuReading(24 * 1024)], 64);
        // the need is the weights, the KV cache of the default context (3.2 GB without architecture or size) and
        // 0.5 GB of compute buffers; a model may take 85 % of the GPU memory, and fits up to 98 % of that (tight band)
        ToTuple(Memory.Fit(M("x", size: "16GB"), t24)).ShouldBe((19.7, true));       // of 24 x 0.85 = 20.4
        ToTuple(Memory.Fit(M("x", size: "16.5GB"), t24)).ShouldBe((20.2, false));    // 99 %: too tight
        ToTuple(Memory.Fit(M("x", size: "19GB"), t24)).ShouldBe((22.7, false));
        ToTuple(Memory.Fit(M("x", size: "76GB"), Gpu)).ShouldBe((79.7, true));      // of 96 x 0.85 = 81.6
        ToTuple(Memory.Fit(M("x", size: "80GB"), Gpu)).ShouldBe((83.7, false));
    }

    static (double, bool) ToTuple((double? Gb, bool Fits) f) => (f.Gb ?? -1, f.Fits);

    [Fact]
    public void QualityBeatsASmallModelOfTheSameUseCase()
    {
        (Selection.Rank([], [M("big-base-70b", "Base model, pretrained", ["llm"]), M("small-chat-8b", "Small general model", ["instruction-tuned"])], Gpu)[0].Name).ShouldBe("small-chat-8b");
        (Selection.Rank([], [M("big-plain-70b", "General", ["llm"]), M("coder-30b", "Code model", ["coding"])], Gpu)[0].Name).ShouldBe("coder-30b");
    }

    [Fact]
    public void FallbackIsLargeWithFewActive()
    {
        (Fb([], [M("glm-4.5-air-q4_k_m", size: "60GB", tags: ["moe", "reasoning"])], Cpu, null).C).ShouldBeNull();   // MoE, active unknown
        var known = M("glm-4.5-air-q4_k_m", "106B total parameters, 12B active parameters", ["moe", "reasoning"], "60GB");
        (Fb([], [known], Cpu, null).C?.Name).ShouldBe("glm-4.5-air-q4_k_m");
        (Fb([], [M("qwen3-4b-instruct")], Cpu, null).C).ShouldBeNull();    // too small
        (Fb([], [M("llama-3.1-70b")], Cpu, null).C).ShouldBeNull();         // dense, too slow from RAM
    }

    [Fact]
    public void FallbackSkipsLargeWeakModels()
    {
        (Fb([], [M("pocket-35b", size: "20GB")], Cpu, null).C).ShouldBeNull();
        (Fb([], [M("pocket-35b-a3b-instruct", size: "20GB")], Cpu, null).C).ShouldNotBeNull();
    }

    [Fact]
    public void FallbackIsNotTheMainModel()
    {
        (Fb([], [M("llama-3.1-70b")], Gpu, "llama-3.1-70b").C).ShouldBeNull();
        (Fb([], [M("glm-4.5-air-106b-a12b", size: "60GB", tags: ["moe", "reasoning"])], Gpu, "glm-4.5-air").C).ShouldNotBeNull();
    }

    [Fact]
    public void NotesSayWhatIsMissing()
    {
        var p = Plan([], [], [], Gpu);
        p.Main.ShouldBeNull();
        p.Notes.ShouldContain("gallery_unavailable");
        p = Plan([], [M("llama-3.1-8b", "chat")], [], Gpu);
        p.Main!.Name.ShouldBe("llama-3.1-8b");
        p.Notes.ShouldContain("download_needed");
        p.Notes.ShouldContain("no_fallback");
    }
}

/// <summary>Ported from LargeFallback: a large fallback answers when the cloud fails; it may take GPU plus RAM.</summary>
public sealed class LargeFallbackTests
{
    const double MainGb = 23.1;

    [Fact]
    public void FallbackIsLargerThanTheMainModel()
    {
        var g = new[] { M("small-moe-20b-a3b-instruct", size: "12GB"), M("big-moe-120b-a5b-instruct", size: "70GB") };
        var (fb, _) = Selection.FallbackOf([], [], Gpu, "qwen4-35b-a3b", gallery: g, mainGb: MainGb, mainParams: 35);
        (fb?.Name).ShouldBe("big-moe-120b-a5b-instruct");
        fb!.Installed.ShouldBeFalse();
        (Selection.FallbackOf([], [], Gpu, "qwen4-35b-a3b", gallery: g[..1], mainGb: MainGb, mainParams: 35).Chosen).ShouldBeNull();
    }

    [Fact]
    public void BudgetIsGpuLeftPlusRam()
    {
        (Memory.FallbackBudget(Gpu, MainGb)).ShouldBe(160.9, 0.051);
        (Memory.FallbackBudget(Cpu, 20)).ShouldBe(82.4, 0.051);
        (Selection.FallbackOf([], [], Gpu, "m", gallery: [M("huge-moe-400b-a17b-instruct", size: "220GB")], mainGb: MainGb).Chosen).ShouldBeNull();
        (Selection.FallbackOf([], [], Gpu, "m", gallery: [M("huge-moe-300b-a17b-instruct", size: "150GB")], mainGb: MainGb).Chosen?.Name).ShouldBe("huge-moe-300b-a17b-instruct");
    }

    [Fact]
    public void SpeedDependsOnThePartInRam()
    {
        var g = new[] { M("wide-moe-200b-a30b-instruct", size: "110GB") };
        var fb = Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: MainGb).Chosen;
        (fb!.TokS >= Memory.MinTokS).ShouldBeTrue();
        var cpu256 = MachineTier.From([], 256);
        (Selection.FallbackOf([], [], cpu256, "m", gallery: g, mainGb: MainGb).Chosen).ShouldBeNull();
        (Memory.TokensPerSecond(10, new Placement(10, 0), Gpu) > 100).ShouldBeTrue();
    }

    [Fact]
    public void PlacementSplitsGpuAndRam()
    {
        (Memory.Place(194.7, Gpu, MainGb)).ShouldBe(new Placement(58.5, 136.2));
        (Memory.Place(20, Gpu)).ShouldBe(new Placement(20, 0));
        (Memory.Place(20, Cpu)).ShouldBe(new Placement(0, 20));
    }
}

/// <summary>Ported from RevertAndRating / ModelRules: ratings, margins, unknown is not unfit.</summary>
public sealed class ModelRulesTests
{
    static readonly string[] Tags = CodeTags;
    /// <summary>Tags of the big MoE fallback fixtures: they fit programming (curated tags) and, with the chat tier of
    /// their name, outrank the small coder on quality, so the ADR 0018 fallback quality rule keeps them. They are far
    /// larger than the main model, so the main ranking's speed floor drops them (they spill to RAM) and only the
    /// fallback path considers them.</summary>
    static readonly string[] MoeTags = ["coding", "function-calling", "reasoning", "long-context"];
    /// <summary>The two MoE fallbacks of the rating and probe tests: equal size (both spill, both stay out of the main
    /// ranking), the `-instruct` one the stronger on quality (chat tier) and thus the first fallback, the `-agent` one
    /// its successor when the first is excluded.</summary>
    static GalleryModel[] FallbackGallery() =>
    [
        M("coder-14b", tags: Tags, size: "9GB"),
        M("moe-300b-a5b-agent", tags: MoeTags, size: "165GB"),
        M("moe-300b-a5b-instruct", tags: MoeTags, size: "165GB"),
    ];

    [Fact]
    public void BadRatingExcludesOnlyForItsUseCaseSet()
    {
        var g = new[] { M("coder-32b", tags: Tags, size: "18GB"), M("coder-128b", tags: Tags, size: "64GB") };
        var r = Ratings.Create("r1", "coder-128b", "main", "bad", ["programming"], "admin", "2026-12-25T00:00:00Z");
        (Plan(["programming"], g, [], Gpu, ratings: [r]).Main!.Name).ShouldBe("coder-32b");
        (Plan(["programming", "data"], g, [], Gpu, ratings: [r]).Main!.Name).ShouldBe("coder-128b");
        (Plan(["programming"], g, [], Gpu).Main!.Name).ShouldBe("coder-128b");
    }

    [Fact]
    public void BadFallbackRatingExcludesTheFallback()
    {
        // the MoE fallbacks are tagged and large enough to outrank the small coder on quality (ADR 0018: a fallback
        // that is not better on quality is dropped) and to stay out of the main ranking (the speed floor drops models
        // that spill to RAM); the rating and the probe still decide which of the two serves as fallback
        var g = FallbackGallery();
        (Plan(["programming"], g, [], Gpu).Fallback?.Name).ShouldBe("moe-300b-a5b-instruct");
        var r = Ratings.Create("r1", "moe-300b-a5b-instruct", "fallback", "bad", ["programming"], "admin", "2026-12-25T00:00:00Z");
        (Plan(["programming"], g, [], Gpu, ratings: [r]).Fallback?.Name).ShouldBe("moe-300b-a5b-agent");
    }

    [Fact]
    public void GoodRaisesTheMargin()
    {
        var g = new[] { M("coder-32b", tags: Tags, size: "18GB"), M("coder-128b", tags: Tags, size: "64GB") };
        var act = new ActiveSetup("coder-32b", null);
        (Plan(["programming"], g, [M("coder-32b")], Gpu, act).Main!.Name).ShouldBe("coder-128b");
        var r = Ratings.Create("r1", "coder-32b", "main", "good", ["programming"], "admin", "2026-12-25T00:00:00Z");
        var p = Plan(["programming"], g, [M("coder-32b")], Gpu, act, ratings: [r]);
        p.Main!.Name.ShouldBe("coder-32b");
        p.Notes.ShouldContain("keep_active");
    }

    [Fact]
    public void NewerRatingReplacesTheOlder()
    {
        var a = Ratings.Create("1", "m", "main", "bad", ["legal"], "a", "t1");
        var b = Ratings.Create("2", "m", "main", "good", ["legal"], "a", "t2");
        (Ratings.Add(Ratings.Add([], a), b).Select(r => r.Verdict)).ShouldBe(new[] { "good" });
        Should.Throw<DomainException>(() => Ratings.Create("3", "m", "main", "meh", [], "a", "t"));
    }

    [Fact]
    public void SwitchNeedsAClearMargin()
    {
        var act = new ActiveSetup("coder-32b", null);
        var p = Plan(["programming"], [M("coder-32b", tags: Tags, size: "18GB"), M("coder-64b", tags: Tags, size: "36GB")], [M("coder-32b")], Gpu, act);
        p.Main!.Name.ShouldBe("coder-32b");
        p.Notes.ShouldContain("keep_active");
        p = Plan(["programming"], [M("coder-32b", tags: Tags, size: "18GB"), M("coder-128b", tags: Tags, size: "64GB")], [M("coder-32b")], Gpu, act);
        p.Main!.Name.ShouldBe("coder-128b");
        p.Notes.ShouldNotContain("keep_active");
        (p.Main.Margin >= Selection.SwitchMargin).ShouldBeTrue();
    }

    [Fact]
    public void InstalledIsOnlyATieBreaker()
    {
        var g = new[] { M("chat-8b-instruct", tags: ["instruction-tuned", "coding"]), M("coder-32b", tags: Tags) };
        (Selection.Rank(["programming"], g, Gpu, onDisk: ["chat-8b-instruct"])[0].Name).ShouldBe("coder-32b");
    }

    [Fact]
    public void InstalledModelThatDoesNotFitIsReplaced()
    {
        var g = new[] { M("chat-70b-instruct", tags: ["instruction-tuned"], size: "40GB"), M("coder-8b", tags: ["coding", "function-calling"], size: "5GB") };
        (Plan(["programming"], g, [M("chat-70b-instruct"), M("coder-8b")], Gpu).Main!.Name).ShouldBe("coder-8b");
        // the running one without ability tags is unknown, not unfit: it stays without a clear margin
        (Plan(["programming"], g, [M("chat-70b-instruct")], Gpu, new ActiveSetup("chat-70b-instruct", null)).Main!.Name).ShouldBe("chat-70b-instruct");
    }

    [Fact]
    public void NewerVersionWinsATie()
    {
        (Selection.Rank([], [M("qwen3-32b", tags: ["instruction-tuned"], size: "18GB"), M("qwen4-32b", tags: ["instruction-tuned"], size: "18GB")], Gpu)[0].Name).ShouldBe("qwen4-32b");
        (Selection.Rank([], [M("aaa-2-32b", tags: ["instruction-tuned"], size: "18GB"), M("zzz-3-32b", tags: ["instruction-tuned"], size: "18GB")], Gpu)[0].Name).ShouldBe("zzz-3-32b");
    }

    [Fact]
    public void CardClaimsOnlyBreakTies()
    {
        (ModelReading.QualityScore(M("x", "Benchmark results below.")).Score).ShouldBe(0);
        var g = new[]
        {
            M("chat-32b-instruct", "state-of-the-art, outperforms everything", ["instruction-tuned", "coding"], "18GB"),
            M("coder-32b-instruct", tags: ["instruction-tuned", "coding", "function-calling", "reasoning"], size: "18GB"),
        };
        (Selection.Rank(["programming"], g, Gpu)[0].Name).ShouldBe("coder-32b-instruct");
    }

    [Fact]
    public void OtherGpuMemoryCountsAndVllmTakesItsShare()
    {
        var t = MachineTier.From([new GpuReading(96 * 1024, 55 * 1024)], 246, ramUsedGb: 64, vramHeldGb: 52.8);
        t.VramOtherGb.ShouldBe(2.2, 0.051);
        t.RamUseGb.ShouldBe(132.8, 0.051);
        (Memory.Footprint(M("qwen4-35b-a3b-fp8"), new ModelConfig("cuda13-vllm-fork", 0.55), t) ?? 0).ShouldBe(52.8, 0.051);
    }

    [Fact]
    public void GalleryNameIsMappedToTheRunningVariant()
    {
        var p = Plan(["programming"], [M("qwen4-35b-a3b", tags: ["coding", "function-calling"], size: "20GB")],
                     [M("qwen4-35b-a3b-nvfp4"), M("qwen4-35b-a3b-fp8")], Gpu, new ActiveSetup("qwen4-35b-a3b-fp8", null));
        p.Main!.Name.ShouldBe("qwen4-35b-a3b-fp8");
        p.Main.Installed.ShouldBeTrue();
    }

    [Fact]
    public void FallbackFollowsTheUseCases()
    {
        var g = new[] { M("talk-120b-a5b-instruct", size: "70GB"), M("agent-110b-a5b-instruct", size: "65GB", tags: ["function-calling"]) };
        (Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: g, mainGb: 20).Chosen?.Name).ShouldBe("agent-110b-a5b-instruct");
        (Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: g[..1], mainGb: 20).Chosen?.Name).ShouldBe("talk-120b-a5b-instruct");
        var shortCtx = new[] { M("agent-110b-a5b-instruct", "32k context", ["function-calling"], "65GB") };
        (Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: shortCtx, mainGb: 20).Chosen).ShouldBeNull();
    }

    [Fact]
    public void FallbackKeepsTheRunningOneWithoutAClearGain()
    {
        var g = new[] { M("moe-110b-a5b-instruct", size: "65GB"), M("moe-130b-a5b-instruct", size: "75GB") };
        (Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: 10, active: "moe-110b-a5b-instruct").Chosen?.Name).ShouldBe("moe-110b-a5b-instruct");
        (Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: 10).Chosen?.Name).ShouldBe("moe-130b-a5b-instruct");
    }

    [Fact]
    public void OneOrTwoBitQuantsCountAsWeak()
    {
        var g = new[] { M("ling-3.0-flash-iq1", "124B parameters, 5.5B active", ["coding", "reasoning"], "40GB") };
        (Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: 20).Chosen).ShouldBeNull();
        (ModelReading.QualityTier(M("big-moe-q2_k", tags: ["coding"]))).ShouldBe("plain");
        (ModelReading.QualityTier(M("qwen3-coder-q4_k_m", tags: ["coding"]))).ShouldBe("ability");
        var merge = new[]
        {
            M("ml-ms-etheris-123b", tags: ["merge", "instruction-tuned", "reasoning", "function-calling"], size: "60GB"),
            M("coder-32b-instruct", tags: ["instruction-tuned", "coding", "function-calling", "reasoning"], size: "18GB"),
        };
        (Selection.Rank(["programming"], merge, Gpu)[0].Name).ShouldBe("coder-32b-instruct");
    }

    [Fact]
    public void RunningModelWithUnknownAbilitiesIsKept()
    {
        var g = new[]
        {
            M("qwen4-35b-a3b", "Qwen4-35B-A3B post-trained model, tool calling and long context.", ["llm", "gguf", "qwen", "mtp", "vision"], "20GB"),
            M("gpt-oss-120b", tags: ["moe", "reasoning", "agentic", "chat"], size: "66GB"),
        };
        string[] cats = ["programming", "legal", "medical"];
        var p = Plan(cats, g, [M("qwen4-35b-a3b-fp8")], Gpu, new ActiveSetup("qwen4-35b-a3b-fp8", null), onDisk: ["qwen4-35b-a3b-fp8"]);
        p.Main!.Name.ShouldBe("qwen4-35b-a3b-fp8");
        p.Main.FitAssumed.ShouldBeTrue();
        p.Notes.ShouldContain("keep_active");
    }

    [Fact]
    public void RunningModelThatShowsItIsUnfitIsReplaced()
    {
        var g = new[] { M("big-70b-q2_k", tags: ["llm", "gguf"], size: "26GB"), M("coder-32b-instruct", tags: ["instruction-tuned", "coding", "function-calling", "reasoning"], size: "18GB") };
        (Plan(["programming"], g, [M("big-70b-q2_k")], Gpu, new ActiveSetup("big-70b-q2_k", null)).Main!.Name).ShouldBe("coder-32b-instruct");
        (ModelReading.UnfitReason(M("x-base", "This is the base model."))).ShouldBe("model card says: base model");
        (ModelReading.AbilitiesUnknown(M("qwen4-35b-a3b", tags: ["llm", "vision"]))).ShouldBeTrue();
    }

    [Fact]
    public void RunningFallbackWithUnknownAbilitiesIsKept()
    {
        var g = new[] { M("hy3-120b-a10b", tags: ["llm", "gguf", "mtp"], size: "65GB"), M("agent-130b-a10b-instruct", tags: ["function-calling"], size: "70GB") };
        (Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: g, mainGb: 10, active: "hy3-120b-a10b").Chosen?.Name).ShouldBe("hy3-120b-a10b");
        (Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: g, mainGb: 10).Chosen?.Name).ShouldBe("agent-130b-a10b-instruct");
    }

    [Fact]
    public void SingleBackendIsReported()
    {
        (Selection.ParallelNote(new RuntimeSettings(true))).ShouldBe("no_parallel");
        (Selection.ParallelNote(new RuntimeSettings(false, 1))).ShouldBe("no_parallel");
        (Selection.ParallelNote(new RuntimeSettings(false, 0))).ShouldBeNull();
        var g = new[] { M("coder-32b", tags: ["coding"], size: "18GB"), M("moe-110b-a5b-instruct", size: "90GB") };
        // the main model stays on the GPU here (with RAM spill the 110b MoE would be the main model and no fallback is left)
        var gpuOnly = Weights.Merge(Weights.Default, ranking: Weights.Default.Ranking with { MainMayUseRam = false });
        (Plan([], g, [], Gpu, settings: new RuntimeSettings(true), weights: gpuOnly).Notes).ShouldContain("no_parallel");
    }

    [Fact]
    public void BrokenToolProbeExcludesTheFallback()
    {
        var g = FallbackGallery();
        (Plan(["programming"], g, [], Gpu).Fallback?.Name).ShouldBe("moe-300b-a5b-instruct");
        var p = Plan(["programming"], g, [], Gpu, probes: new Dictionary<string, string> { ["moe-300b-a5b-instruct"] = ToolProbe.Broken });
        (p.Fallback?.Name).ShouldBe("moe-300b-a5b-agent");
        (ToolProbe.Judge(5, 5)).ShouldBe(ToolProbe.Ok);
        (ToolProbe.Judge(3, 5)).ShouldBe(ToolProbe.Flaky);
        (ToolProbe.Judge(2, 5)).ShouldBe(ToolProbe.Broken);
    }

    [Fact]
    public void StatusBadges()
    {
        var act = new ActiveSetup("qwen4-35b-a3b-fp8", null);
        (Selection.RoleStatus("qwen4-35b-a3b", "main", act, null).Code).ShouldBe("active");
        (Selection.RoleStatus("hy3", "fallback", act, null).Code).ShouldBe("proposed");
    }
}
