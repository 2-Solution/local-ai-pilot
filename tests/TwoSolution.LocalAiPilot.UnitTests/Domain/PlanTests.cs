using TwoSolution.LocalAiPilot.Domain;
using static TwoSolution.LocalAiPilot.Tests.Fx;

namespace TwoSolution.LocalAiPilot.Tests;

/// <summary>Ported from aipc test_usecases.py (PlanEngine): the plan picks a main and a fallback per machine and use case.</summary>
[UseCase("Plan engine: main and fallback per machine and use case")]
public sealed class PlanEngineTests
{
    static (Candidate? C, bool) Fb(IReadOnlyList<string> cats, IReadOnlyList<GalleryModel> installed, MachineTier t, string? main,
                                   IReadOnlyList<GalleryModel>? gallery = null, double mainGb = 0, double mainParams = 0, string? active = null)
        => Selection.FallbackOf(cats, installed, t, main, null, null, gallery, mainGb, mainParams, active);

    public void TestProgrammingPrefersCodeModels()
    {
        Assert.Equal("qwen3-coder-30b-a3b", Selection.Rank(["programming"], Gallery, Gpu)[0].Name);
        var p = Plan(["programming"], Gallery, [M("glm-4.5-air-q4_k_m")], Gpu, onDisk: ["glm-4.5-air-q4_k_m"]);
        Assert.Equal("qwen3-coder-30b-a3b", p.Main!.Name);
    }

    public void TestNoUseCaseStrengthDecides()
    {
        var small = Gallery.Where(m => m.Name != "qwen3-32b" && !m.Name.StartsWith("whisper") && !m.Name.StartsWith("nomic")).ToList();
        Assert.Equal("qwen3-coder-30b-a3b", Plan([], small, [], Gpu).Main!.Name);   // the biggest that still fits
    }

    public void TestSpeechAndEmbeddingNeverCandidates()
    {
        Assert.True(ModelReading.SpeechOnly("whisper-large-v3", "Speech recognition"));
        Assert.True(ModelReading.SpeechOnly("nomic-embed-text-v1.5", "Embedding model"));
        var names = Names(Selection.Rank(["support"], Gallery, Gpu));
        Assert.NotIn("whisper-large-v3", names);
        Assert.NotIn("nomic-embed-text-v1.5", names);
    }

    public void TestSizeFromName()
    {
        Assert.Equal(30, ModelReading.SizeParams("Qwen3-30B-A3B"));
        Assert.Equal(null, ModelReading.SizeParams("GLM-4.5-Air"));
        Assert.Equal(null, ModelReading.SizeParams("llama-3.1"));
        Assert.Equal(3.0, ModelReading.ActiveParams("Qwen3-30B-A3B"));
        Assert.Equal(null, ModelReading.ActiveParams("llama-3.1-8b"));
        Assert.Equal(13.0, ModelReading.ActiveParams("deepseek-v4-flash",
            "V4-Pro with 1.6T parameters (49B activated) and V4-Flash with 284B parameters (13B activated)", 284));
    }

    public void TestSizeFromGalleryField()
    {
        Assert.Equal(18.7, ModelReading.SizeBytes(M("x", size: "20066211072B")));
        Assert.Equal(9.3, ModelReading.SizeBytes(M("x", size: "9.3GB")));
        Assert.Equal(0.3, ModelReading.SizeBytes(M("x", size: "327MB")));
        Assert.Equal(null, ModelReading.SizeBytes(M("qwen3-32b")));
    }

    public void TestAbilitiesFromTags()
    {
        Assert.Seq(["code", "long", "tools"], ModelReading.Sorted(ModelReading.Abilities(M("qwen3-coder", tags: ["coding", "function-calling", "long-context", "llm"]))));
        Assert.NotIn("code", ModelReading.Abilities(M("x", tags: ["instruction-tuned"])));
    }

    public void TestTooLargeIsNotACandidate()
    {
        var big = Gallery.Append(M("llama-3.1-405b", "General")).ToList();
        Assert.NotIn("llama-3.1-405b", Names(Selection.Rank([], big, Cpu)));
        var got = Selection.Rank([], Gallery, Gpu, onDisk: ["llama-3.1-8b-instruct"]);
        Assert.Equal("qwen3-32b", got[0].Name);                    // installed is only a tie-breaker
        Assert.True(got.First(c => c.Name == "llama-3.1-8b-instruct").Installed);
    }

    public void TestGpuMemoryIsUsedButNotToTheBrink()
    {
        var t24 = MachineTier.From([new GpuReading(24 * 1024)], 64);
        Assert.Equal((20.2, true), ToTuple(Memory.Fit(M("x", size: "17GB"), t24)));
        Assert.Equal((22.2, false), ToTuple(Memory.Fit(M("x", size: "19GB"), t24)));
        Assert.Equal((81.2, true), ToTuple(Memory.Fit(M("x", size: "78GB"), Gpu)));
        Assert.Equal((83.2, false), ToTuple(Memory.Fit(M("x", size: "80GB"), Gpu)));
    }

    static (double, bool) ToTuple((double? Gb, bool Fits) f) => (f.Gb ?? -1, f.Fits);

    public void TestQualityBeatsASmallModelOfTheSameUseCase()
    {
        Assert.Equal("small-chat-8b", Selection.Rank([], [M("big-base-70b", "Base model, pretrained", ["llm"]), M("small-chat-8b", "Small general model", ["instruction-tuned"])], Gpu)[0].Name);
        Assert.Equal("coder-30b", Selection.Rank([], [M("big-plain-70b", "General", ["llm"]), M("coder-30b", "Code model", ["coding"])], Gpu)[0].Name);
    }

    public void TestFallbackIsLargeWithFewActive()
    {
        Assert.Null(Fb([], [M("glm-4.5-air-q4_k_m", size: "60GB", tags: ["moe", "reasoning"])], Cpu, null).C);   // MoE, active unknown
        var known = M("glm-4.5-air-q4_k_m", "106B total parameters, 12B active parameters", ["moe", "reasoning"], "60GB");
        Assert.Equal("glm-4.5-air-q4_k_m", Fb([], [known], Cpu, null).C?.Name);
        Assert.Null(Fb([], [M("qwen3-4b-instruct")], Cpu, null).C);    // too small
        Assert.Null(Fb([], [M("llama-3.1-70b")], Cpu, null).C);         // dense, too slow from RAM
    }

    public void TestFallbackSkipsLargeWeakModels()
    {
        Assert.Null(Fb([], [M("pocket-35b", size: "20GB")], Cpu, null).C);
        Assert.NotNull(Fb([], [M("pocket-35b-a3b-instruct", size: "20GB")], Cpu, null).C);
    }

    public void TestFallbackIsNotTheMainModel()
    {
        Assert.Null(Fb([], [M("llama-3.1-70b")], Gpu, "llama-3.1-70b").C);
        Assert.NotNull(Fb([], [M("glm-4.5-air-106b-a12b", size: "60GB", tags: ["moe", "reasoning"])], Gpu, "glm-4.5-air").C);
    }

    public void TestNotesSayWhatIsMissing()
    {
        var p = Plan([], [], [], Gpu);
        Assert.Null(p.Main);
        Assert.In("gallery_unavailable", p.Notes);
        p = Plan([], [M("llama-3.1-8b", "chat")], [], Gpu);
        Assert.Equal("llama-3.1-8b", p.Main!.Name);
        Assert.In("download_needed", p.Notes);
        Assert.In("no_fallback", p.Notes);
    }
}

/// <summary>Ported from LargeFallback: a large fallback answers when the cloud fails; it may take GPU plus RAM.</summary>
[UseCase("Large fallback: GPU left plus RAM, speed from the RAM share")]
public sealed class LargeFallbackTests
{
    const double MainGb = 23.1;

    public void TestFallbackIsLargerThanTheMainModel()
    {
        var g = new[] { M("small-moe-20b-a3b-instruct", size: "12GB"), M("big-moe-120b-a5b-instruct", size: "70GB") };
        var (fb, _) = Selection.FallbackOf([], [], Gpu, "qwen4-35b-a3b", gallery: g, mainGb: MainGb, mainParams: 35);
        Assert.Equal("big-moe-120b-a5b-instruct", fb?.Name);
        Assert.False(fb!.Installed);
        Assert.Null(Selection.FallbackOf([], [], Gpu, "qwen4-35b-a3b", gallery: g[..1], mainGb: MainGb, mainParams: 35).Chosen);
    }

    public void TestBudgetIsGpuLeftPlusRam()
    {
        Assert.Near(160.9, Memory.FallbackBudget(Gpu, MainGb));
        Assert.Near(82.4, Memory.FallbackBudget(Cpu, 20));
        Assert.Null(Selection.FallbackOf([], [], Gpu, "m", gallery: [M("huge-moe-400b-a17b-instruct", size: "220GB")], mainGb: MainGb).Chosen);
        Assert.Equal("huge-moe-300b-a17b-instruct", Selection.FallbackOf([], [], Gpu, "m", gallery: [M("huge-moe-300b-a17b-instruct", size: "150GB")], mainGb: MainGb).Chosen?.Name);
    }

    public void TestSpeedDependsOnThePartInRam()
    {
        var g = new[] { M("wide-moe-200b-a30b-instruct", size: "110GB") };
        var fb = Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: MainGb).Chosen;
        Assert.True(fb!.TokS >= Memory.MinTokS, "tok/s");
        var cpu256 = MachineTier.From([], 256);
        Assert.Null(Selection.FallbackOf([], [], cpu256, "m", gallery: g, mainGb: MainGb).Chosen);
        Assert.True(Memory.TokensPerSecond(10, new Placement(10, 0), Gpu) > 100);
    }

    public void TestPlacementSplitsGpuAndRam()
    {
        Assert.Equal(new Placement(58.5, 136.2), Memory.Place(194.7, Gpu, MainGb));
        Assert.Equal(new Placement(20, 0), Memory.Place(20, Gpu));
        Assert.Equal(new Placement(0, 20), Memory.Place(20, Cpu));
    }
}

/// <summary>Ported from RevertAndRating / ModelRules: ratings, margins, unknown is not unfit.</summary>
[UseCase("Model rules: ratings, keep-or-switch margin, unknown is not unfit")]
public sealed class ModelRulesTests
{
    static readonly string[] Tags = CodeTags;

    public void TestBadRatingExcludesOnlyForItsUseCaseSet()
    {
        var g = new[] { M("coder-32b", tags: Tags, size: "18GB"), M("coder-128b", tags: Tags, size: "70GB") };
        var r = Ratings.Create("r1", "coder-128b", "main", "bad", ["programming"], "admin", "2026-12-25T00:00:00Z");
        Assert.Equal("coder-32b", Plan(["programming"], g, [], Gpu, ratings: [r]).Main!.Name);
        Assert.Equal("coder-128b", Plan(["programming", "data"], g, [], Gpu, ratings: [r]).Main!.Name);
        Assert.Equal("coder-128b", Plan(["programming"], g, [], Gpu).Main!.Name);
    }

    public void TestBadFallbackRatingExcludesTheFallback()
    {
        var g = new[] { M("coder-14b", tags: Tags, size: "9GB"), M("moe-130b-a5b-instruct", size: "75GB"), M("moe-110b-a5b-instruct", size: "65GB") };
        Assert.Equal("moe-130b-a5b-instruct", Plan(["programming"], g, [], Gpu).Fallback?.Name);
        var r = Ratings.Create("r1", "moe-130b-a5b-instruct", "fallback", "bad", ["programming"], "admin", "2026-12-25T00:00:00Z");
        Assert.Equal("moe-110b-a5b-instruct", Plan(["programming"], g, [], Gpu, ratings: [r]).Fallback?.Name);
    }

    public void TestGoodRaisesTheMargin()
    {
        var g = new[] { M("coder-32b", tags: Tags, size: "18GB"), M("coder-128b", tags: Tags, size: "70GB") };
        var act = new ActiveSetup("coder-32b", null);
        Assert.Equal("coder-128b", Plan(["programming"], g, [M("coder-32b")], Gpu, act).Main!.Name);
        var r = Ratings.Create("r1", "coder-32b", "main", "good", ["programming"], "admin", "2026-12-25T00:00:00Z");
        var p = Plan(["programming"], g, [M("coder-32b")], Gpu, act, ratings: [r]);
        Assert.Equal("coder-32b", p.Main!.Name);
        Assert.In("keep_active", p.Notes);
    }

    public void TestNewerRatingReplacesTheOlder()
    {
        var a = Ratings.Create("1", "m", "main", "bad", ["legal"], "a", "t1");
        var b = Ratings.Create("2", "m", "main", "good", ["legal"], "a", "t2");
        Assert.Seq(["good"], Ratings.Add(Ratings.Add([], a), b).Select(r => r.Verdict));
        Assert.Throws<DomainException>(() => Ratings.Create("3", "m", "main", "meh", [], "a", "t"));
    }

    public void TestSwitchNeedsAClearMargin()
    {
        var act = new ActiveSetup("coder-32b", null);
        var p = Plan(["programming"], [M("coder-32b", tags: Tags, size: "18GB"), M("coder-64b", tags: Tags, size: "36GB")], [M("coder-32b")], Gpu, act);
        Assert.Equal("coder-32b", p.Main!.Name);
        Assert.In("keep_active", p.Notes);
        p = Plan(["programming"], [M("coder-32b", tags: Tags, size: "18GB"), M("coder-128b", tags: Tags, size: "70GB")], [M("coder-32b")], Gpu, act);
        Assert.Equal("coder-128b", p.Main!.Name);
        Assert.NotIn("keep_active", p.Notes);
        Assert.True(p.Main.Margin >= Selection.SwitchMargin, "margin");
    }

    public void TestInstalledIsOnlyATieBreaker()
    {
        var g = new[] { M("chat-8b-instruct", tags: ["instruction-tuned", "coding"]), M("coder-32b", tags: Tags) };
        Assert.Equal("coder-32b", Selection.Rank(["programming"], g, Gpu, onDisk: ["chat-8b-instruct"])[0].Name);
    }

    public void TestInstalledModelThatDoesNotFitIsReplaced()
    {
        var g = new[] { M("chat-70b-instruct", tags: ["instruction-tuned"], size: "40GB"), M("coder-8b", tags: ["coding", "function-calling"], size: "5GB") };
        Assert.Equal("coder-8b", Plan(["programming"], g, [M("chat-70b-instruct"), M("coder-8b")], Gpu).Main!.Name);
        // the running one without ability tags is unknown, not unfit: it stays without a clear margin
        Assert.Equal("chat-70b-instruct", Plan(["programming"], g, [M("chat-70b-instruct")], Gpu, new ActiveSetup("chat-70b-instruct", null)).Main!.Name);
    }

    public void TestNewerVersionWinsATie()
    {
        Assert.Equal("qwen4-32b", Selection.Rank([], [M("qwen3-32b", tags: ["instruction-tuned"], size: "18GB"), M("qwen4-32b", tags: ["instruction-tuned"], size: "18GB")], Gpu)[0].Name);
        Assert.Equal("zzz-3-32b", Selection.Rank([], [M("aaa-2-32b", tags: ["instruction-tuned"], size: "18GB"), M("zzz-3-32b", tags: ["instruction-tuned"], size: "18GB")], Gpu)[0].Name);
    }

    public void TestCardClaimsOnlyBreakTies()
    {
        Assert.Equal(0, ModelReading.QualityScore(M("x", "Benchmark results below.")).Score);
        var g = new[]
        {
            M("chat-32b-instruct", "state-of-the-art, outperforms everything", ["instruction-tuned", "coding"], "18GB"),
            M("coder-32b-instruct", tags: ["instruction-tuned", "coding", "function-calling", "reasoning"], size: "18GB"),
        };
        Assert.Equal("coder-32b-instruct", Selection.Rank(["programming"], g, Gpu)[0].Name);
    }

    public void TestOtherGpuMemoryCountsAndVllmTakesItsShare()
    {
        var t = MachineTier.From([new GpuReading(96 * 1024, 55 * 1024)], 246, ramUsedGb: 64, vramHeldGb: 52.8);
        Assert.Near(2.2, t.VramOtherGb);
        Assert.Near(132.8, t.RamUseGb);
        Assert.Near(52.8, Memory.Footprint(M("qwen4-35b-a3b-fp8"), new ModelConfig("cuda13-vllm-fork", 0.55), t) ?? 0);
    }

    public void TestGalleryNameIsMappedToTheRunningVariant()
    {
        var p = Plan(["programming"], [M("qwen4-35b-a3b", tags: ["coding", "function-calling"], size: "20GB")],
                     [M("qwen4-35b-a3b-nvfp4"), M("qwen4-35b-a3b-fp8")], Gpu, new ActiveSetup("qwen4-35b-a3b-fp8", null));
        Assert.Equal("qwen4-35b-a3b-fp8", p.Main!.Name);
        Assert.True(p.Main.Installed);
    }

    public void TestFallbackFollowsTheUseCases()
    {
        var g = new[] { M("talk-120b-a5b-instruct", size: "70GB"), M("agent-110b-a5b-instruct", size: "65GB", tags: ["function-calling"]) };
        Assert.Equal("agent-110b-a5b-instruct", Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: g, mainGb: 20).Chosen?.Name);
        Assert.Equal("talk-120b-a5b-instruct", Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: g[..1], mainGb: 20).Chosen?.Name);
        var shortCtx = new[] { M("agent-110b-a5b-instruct", "32k context", ["function-calling"], "65GB") };
        Assert.Null(Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: shortCtx, mainGb: 20).Chosen);
    }

    public void TestFallbackKeepsTheRunningOneWithoutAClearGain()
    {
        var g = new[] { M("moe-110b-a5b-instruct", size: "65GB"), M("moe-130b-a5b-instruct", size: "75GB") };
        Assert.Equal("moe-110b-a5b-instruct", Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: 10, active: "moe-110b-a5b-instruct").Chosen?.Name);
        Assert.Equal("moe-130b-a5b-instruct", Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: 10).Chosen?.Name);
    }

    public void TestOneOrTwoBitQuantsCountAsWeak()
    {
        var g = new[] { M("ling-3.0-flash-iq1", "124B parameters, 5.5B active", ["coding", "reasoning"], "40GB") };
        Assert.Null(Selection.FallbackOf([], [], Gpu, "m", gallery: g, mainGb: 20).Chosen);
        Assert.Equal("plain", ModelReading.QualityTier(M("big-moe-q2_k", tags: ["coding"])));
        Assert.Equal("ability", ModelReading.QualityTier(M("qwen3-coder-q4_k_m", tags: ["coding"])));
        var merge = new[]
        {
            M("ml-ms-etheris-123b", tags: ["merge", "instruction-tuned", "reasoning", "function-calling"], size: "60GB"),
            M("coder-32b-instruct", tags: ["instruction-tuned", "coding", "function-calling", "reasoning"], size: "18GB"),
        };
        Assert.Equal("coder-32b-instruct", Selection.Rank(["programming"], merge, Gpu)[0].Name);
    }

    public void TestRunningModelWithUnknownAbilitiesIsKept()
    {
        var g = new[]
        {
            M("qwen4-35b-a3b", "Qwen4-35B-A3B post-trained model, tool calling and long context.", ["llm", "gguf", "qwen", "mtp", "vision"], "20GB"),
            M("gpt-oss-120b", tags: ["moe", "reasoning", "agentic", "chat"], size: "66GB"),
        };
        string[] cats = ["programming", "legal", "medical"];
        var p = Plan(cats, g, [M("qwen4-35b-a3b-fp8")], Gpu, new ActiveSetup("qwen4-35b-a3b-fp8", null), onDisk: ["qwen4-35b-a3b-fp8"]);
        Assert.Equal("qwen4-35b-a3b-fp8", p.Main!.Name);
        Assert.True(p.Main.FitAssumed);
        Assert.In("keep_active", p.Notes);
    }

    public void TestRunningModelThatShowsItIsUnfitIsReplaced()
    {
        var g = new[] { M("big-70b-q2_k", tags: ["llm", "gguf"], size: "26GB"), M("coder-32b-instruct", tags: ["instruction-tuned", "coding", "function-calling", "reasoning"], size: "18GB") };
        Assert.Equal("coder-32b-instruct", Plan(["programming"], g, [M("big-70b-q2_k")], Gpu, new ActiveSetup("big-70b-q2_k", null)).Main!.Name);
        Assert.Equal("model card says: base model", ModelReading.UnfitReason(M("x-base", "This is the base model.")));
        Assert.True(ModelReading.AbilitiesUnknown(M("qwen4-35b-a3b", tags: ["llm", "vision"])));
    }

    public void TestRunningFallbackWithUnknownAbilitiesIsKept()
    {
        var g = new[] { M("hy3-120b-a10b", tags: ["llm", "gguf", "mtp"], size: "65GB"), M("agent-130b-a10b-instruct", tags: ["function-calling"], size: "70GB") };
        Assert.Equal("hy3-120b-a10b", Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: g, mainGb: 10, active: "hy3-120b-a10b").Chosen?.Name);
        Assert.Equal("agent-130b-a10b-instruct", Selection.FallbackOf(["programming"], [], Gpu, "m", gallery: g, mainGb: 10).Chosen?.Name);
    }

    public void TestSingleBackendIsReported()
    {
        Assert.Equal("no_parallel", Selection.ParallelNote(new RuntimeSettings(true)));
        Assert.Equal("no_parallel", Selection.ParallelNote(new RuntimeSettings(false, 1)));
        Assert.Equal(null, Selection.ParallelNote(new RuntimeSettings(false, 0)));
        var g = new[] { M("coder-32b", tags: ["coding"], size: "18GB"), M("moe-110b-a5b-instruct", size: "90GB") };
        Assert.In("no_parallel", Plan([], g, [], Gpu, settings: new RuntimeSettings(true)).Notes);
    }

    public void TestBrokenToolProbeExcludesTheFallback()
    {
        var g = new[] { M("coder-14b", tags: Tags, size: "9GB"), M("moe-130b-a5b-instruct", size: "75GB", tags: ["function-calling"]), M("moe-110b-a5b-instruct", size: "65GB", tags: ["function-calling"]) };
        var p = Plan(["programming"], g, [], Gpu, probes: new Dictionary<string, string> { ["moe-130b-a5b-instruct"] = ToolProbe.Broken });
        Assert.Equal("moe-110b-a5b-instruct", p.Fallback?.Name);
        Assert.Equal(ToolProbe.Ok, ToolProbe.Judge(5, 5));
        Assert.Equal(ToolProbe.Flaky, ToolProbe.Judge(3, 5));
        Assert.Equal(ToolProbe.Broken, ToolProbe.Judge(2, 5));
    }

    public void TestStatusBadges()
    {
        var act = new ActiveSetup("qwen4-35b-a3b-fp8", null);
        Assert.Equal("active", Selection.RoleStatus("qwen4-35b-a3b", "main", act, null).Code);
        Assert.Equal("proposed", Selection.RoleStatus("hy3", "fallback", act, null).Code);
    }
}
