using Shouldly;
using TwoSolution.LocalAiWizard.Domain;
using static TwoSolution.LocalAiWizard.Tests.Fx;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>Benchmarks on the common scale, evidence tiers, the configurable weights and the capability layer
/// (ADR 0002, 0004, 0005).</summary>
public sealed class ScoringTests
{
    static BenchmarkRow Eci(string model, double raw) => new("epoch", BenchmarkCatalog.Eci, model, raw);
    static BenchmarkRow Arena(string model, double raw) => new("lmarena", BenchmarkCatalog.ArenaOverall, model, raw);
    static BenchmarkRow Swe(string model, double raw) => new("epoch", BenchmarkCatalog.SweBench, model, raw);

    /// <summary>Two models: alpha strong on the capabilities index, beta strong in the arena.</summary>
    static BenchmarkBook TwoSided() => Book([
        .. Filler(BenchmarkCatalog.ArenaOverall, "lmarena"),
        Eci("alpha-32b", 188), Arena("alpha-32b", 22),
        Eci("beta-32b", 102), Arena("beta-32b", 66),
    ]);

    static readonly GalleryModel[] AlphaBeta =
        [M("alpha-32b", tags: ["instruction-tuned"], size: "18GB"), M("beta-32b", tags: ["instruction-tuned"], size: "18GB")];

    static string Top(Weights w) => Selection.Rank([], AlphaBeta, Gpu, new ScoringContext([], TwoSided(), Weights: w))[0].Name;

    [Fact]
    public void BenchmarksAreFittedToTheCommonScale()
    {
        var book = TwoSided();
        book.Anchor.ShouldBe(BenchmarkCatalog.Eci);
        book.Fits.ShouldContainKey(BenchmarkCatalog.ArenaOverall);
        book.Fits[BenchmarkCatalog.ArenaOverall].Overlap.ShouldBeGreaterThanOrEqualTo(ScaleFitting.MinOverlap);
        book.ScaleVersion.ShouldStartWith("s1:");
        var e = book.Lookup(BenchmarkCatalog.Eci, ModelIdentity.Of("alpha-32b", M("alpha-32b")))!;
        e.Tier.ShouldBe(EvidenceTier.Direct);
        var low = book.Lookup(BenchmarkCatalog.Eci, ModelIdentity.Of("beta-32b", M("beta-32b")))!;
        e.Scaled.ShouldBeGreaterThan(50);                           // above the anchor's mean (50, SD 15)
        low.Scaled.ShouldBeLessThan(50);
    }

    [Fact]
    public void ABenchmarkWithFewOverlappingModelsIsNotScaled()
    {
        var book = Book([.. Filler(BenchmarkCatalog.Eci), Swe("filler-model-1", 30), Swe("filler-model-2", 40), Swe("x-7b", 50)]);
        book.Unscaled.ShouldContain(BenchmarkCatalog.SweBench);
        book.Lookup(BenchmarkCatalog.SweBench, ModelIdentity.Of("x-7b", M("x-7b"))).ShouldBeNull();
    }

    [Fact]
    public void AnotherSizeOfTheLineIsWeakerEvidenceAndFarSizesAreNone()
    {
        var book = Book([.. Filler(BenchmarkCatalog.Eci), Eci("qwen3-32b", 160)]);
        var near = book.Lookup(BenchmarkCatalog.Eci, ModelIdentity.Of("qwen3-30b", M("qwen3-30b")))!;
        near.Tier.ShouldBe(EvidenceTier.Line);
        near.TierWeight.ShouldBeLessThanOrEqualTo(EvidenceTier.LineMaxWeight);
        book.Lookup(BenchmarkCatalog.Eci, ModelIdentity.Of("qwen3-4b", M("qwen3-4b"))).ShouldBeNull();   // 8x smaller: no evidence
    }

    [Fact]
    public void AVendorReportedValueWeighsAtMostTheVendorTier()
    {
        var book = Book([.. Filler(BenchmarkCatalog.Eci), new BenchmarkRow("vendor", BenchmarkCatalog.Eci, "gamma-70b", 170)]);
        var e = book.Lookup(BenchmarkCatalog.Eci, ModelIdentity.Of("gamma-70b", M("gamma-70b")))!;
        e.Tier.ShouldBe(EvidenceTier.Vendor);
        e.TierWeight.ShouldBeLessThanOrEqualTo(EvidenceTier.VendorWeight);
    }

    [Fact]
    public void AFrozenSourceIsCapped()
    {
        var book = Book([.. Filler(BenchmarkCatalog.Eci), .. Filler(BenchmarkCatalog.Bfcl, "bfcl"), new BenchmarkRow("bfcl", BenchmarkCatalog.Bfcl, "top-70b", 99)],
                        sources: [Src("epoch"), Src("bfcl", asOf: "2025-10-01", cap: 78)]);
        book.Sources["bfcl"].Frozen.ShouldBeTrue();                 // older than 180 days
        book.Lookup(BenchmarkCatalog.Bfcl, ModelIdentity.Of("top-70b", M("top-70b")))!.Scaled.ShouldBeLessThanOrEqualTo(78);
    }

    [Fact]
    public void ChangingAUseCaseWeightChangesTheRanking()
    {
        var noArena = Weights.Merge(Weights.Default, useCases: new Dictionary<string, IReadOnlyDictionary<string, double>>
            { [Weights.General] = new Dictionary<string, double> { [BenchmarkCatalog.ArenaOverall] = 0 } });
        var noEci = Weights.Merge(Weights.Default, useCases: new Dictionary<string, IReadOnlyDictionary<string, double>>
            { [Weights.General] = new Dictionary<string, double> { [BenchmarkCatalog.Eci] = 0 } });
        Top(noArena).ShouldBe("alpha-32b");
        Top(noEci).ShouldBe("beta-32b");
    }

    [Fact]
    public void WeightOverridesMergeOverTheDefaults()
    {
        var w = Weights.Merge(Weights.Default, origins: new Dictionary<string, double> { [SourceOrigin.Vendor] = 0.2 },
                              ranking: Weights.Default.Ranking with { SwitchMargin = 15 });
        w.OriginWeight(SourceOrigin.Vendor).ShouldBe(0.2);
        w.OriginWeight(SourceOrigin.Independent).ShouldBe(1.0);      // untouched default
        w.Ranking.SwitchMargin.ShouldBe(15);
        w.UseCases["programming"][BenchmarkCatalog.SweBench].ShouldBe(1.0);
        w.Validate().ShouldBeEmpty();
    }

    [Fact]
    public void InvalidWeightsAreRefusedWithTheirPath()
    {
        var w = Weights.Merge(Weights.Default, origins: new Dictionary<string, double> { [SourceOrigin.Curated] = 0.5, ["guru"] = 1 },
                              ranking: Weights.Default.Ranking with { MinTokPerSec = 0 },
                              useCases: new Dictionary<string, IReadOnlyDictionary<string, double>> { ["programming"] = new Dictionary<string, double> { ["Bad Id"] = 2 } });
        var errors = w.Validate();
        errors.ShouldContain(e => e.StartsWith("Weights:Origins:curated", StringComparison.Ordinal));
        errors.ShouldContain(e => e.StartsWith("Weights:Origins:guru", StringComparison.Ordinal));
        errors.ShouldContain(e => e.StartsWith("Weights:Ranking:MinTokPerSec", StringComparison.Ordinal));
        errors.ShouldContain(e => e.Contains("Bad Id", StringComparison.Ordinal));
    }

    [Fact]
    public void ASwitchMarginOfZeroSwitchesOnAnyGain()
    {
        var g = new[] { M("coder-32b", tags: CodeTags, size: "18GB"), M("coder-64b", tags: CodeTags, size: "36GB") };
        var act = new ActiveSetup("coder-32b", null);
        Plan(["programming"], g, [M("coder-32b")], Gpu, act).Main!.Name.ShouldBe("coder-32b");
        var eager = Weights.Merge(Weights.Default, ranking: Weights.Default.Ranking with { SwitchMargin = 0 });
        Plan(["programming"], g, [M("coder-32b")], Gpu, act, weights: eager).Main!.Name.ShouldBe("coder-64b");
    }
}

/// <summary>The LocalAI knowledge (ADR 0004): gallery tags are curated capability evidence, merged by origin rank;
/// unknown is not absent; a classification only LocalAI makes counts, capped and with low confidence; benchmarks win a
/// conflict and both are shown; the tool probe overrides tools.</summary>
public sealed class CapabilityTests
{
    static BenchmarkBook GeneralOnly(params BenchmarkRow[] extra) => Book([.. Filler(BenchmarkCatalog.Eci), .. extra]);

    [Fact]
    public void GalleryTagsAreCuratedEvidenceAndTheNameIsOnlyAHeuristic()
    {
        var caps = Capabilities.Merge(Capabilities.Of(M("qwen3-coder-30b", tags: ["coding", "long-context"]), Weights.Default));
        caps["code"].Origin.ShouldBe(SourceOrigin.Curated);
        caps["code"].Evidence.ShouldBe("tag:coding");
        caps["long"].Value.ShouldBe(CapabilityValue.Has);
        var byName = Capabilities.Merge(Capabilities.Of(M("some-coder-7b"), Weights.Default));
        byName["code"].Origin.ShouldBe(Capabilities.Heuristic);
    }

    [Fact]
    public void UnknownIsNotAbsent()
    {
        var s = Weights.Default.Signals;
        Capabilities.Credit(null, s).ShouldBeGreaterThan(0);
        Capabilities.Credit(new CapabilityEvidence("tools", CapabilityValue.Absent, SourceOrigin.Own, "probe:broken"), s).ShouldBe(0);
        Capabilities.Credit(null, s).ShouldBeLessThan(Capabilities.Credit(new CapabilityEvidence("code", CapabilityValue.Has, SourceOrigin.Vendor, "description"), s));
        // a model that shows nothing stays a candidate
        Selection.Rank(["programming"], [M("plain-chat-70b-instruct", tags: ["instruction-tuned"])], Gpu).Count.ShouldBe(1);
    }

    [Fact]
    public void TheToolProbeOverridesEveryOtherEvidence()
    {
        var m = M("agent-30b", tags: ["function-calling"]);
        var caps = Capabilities.Merge(Capabilities.Of(m, Weights.Default, ToolProbe.Broken));
        caps["tools"].Value.ShouldBe(CapabilityValue.Absent);
        caps["tools"].Origin.ShouldBe(SourceOrigin.Own);
    }

    [Fact]
    public void OnlyLocalAiClassifiesTheModelForTheUseCase()
    {
        // the gallery tags it "coding"; no programming benchmark knows it, only the general index does
        var book = GeneralOnly(new BenchmarkRow("epoch", BenchmarkCatalog.Eci, "lawcoder-32b", 150));
        var m = M("lawcoder-32b", tags: ["coding"], size: "18GB");
        var ctx = new ScoringContext(["programming"], book);
        var card = Scoring.Score("lawcoder-32b", m, 50, ctx, totalParamsB: 32);
        card.CuratedOnly.ShouldNotBeNull();
        card.CuratedOnly.Value.UseCase.ShouldBe("programming");
        card.CapabilityBonus.ShouldBe(Weights.Default.Signals.CuratedCapabilityBonus);
        card.Confidence.ShouldBe("low");
        var without = Scoring.Score("lawcoder-32b", m with { Tags = [] }, 50, ctx, totalParamsB: 32);
        card.Final.ShouldBeGreaterThan(without.Final);
        (card.Final - without.Final).ShouldBeLessThanOrEqualTo(Weights.Default.Signals.CuratedCapabilityBonus + 0.01);   // capped
    }

    [Fact]
    public void TheBenchmarkWinsAConflictAndBothAreShown()
    {
        var rows = new List<BenchmarkRow>(Filler(BenchmarkCatalog.Eci));
        rows.AddRange(Filler(BenchmarkCatalog.SweBench).Where(r => r.Benchmark == BenchmarkCatalog.SweBench));
        rows.AddRange(Filler(BenchmarkCatalog.Aider).Where(r => r.Benchmark == BenchmarkCatalog.Aider));
        rows.Add(new BenchmarkRow("epoch", BenchmarkCatalog.Eci, "brag-32b", 185));        // strong in general
        rows.Add(new BenchmarkRow("epoch", BenchmarkCatalog.SweBench, "brag-32b", 38));    // weaker at coding (not fundamentally low: ADR 0012)
        rows.Add(new BenchmarkRow("epoch", BenchmarkCatalog.Aider, "brag-32b", 38));
        var card = Scoring.Score("brag-32b", M("brag-32b", tags: ["coding"]), 50, new ScoringContext(["programming"], Book(rows)), totalParamsB: 32);
        card.Conflict.ShouldNotBeNull();
        card.Conflict.Value.UseCaseValue.ShouldBeLessThan(card.Conflict.Value.GeneralValue);
        card.CapabilityBonus.ShouldBe(0);
        var signals = Explanation.Signals(new Candidate("brag-32b", "brag-32b", 32, 18, ["code"], 1, false, false, "ability", 0, "", "brag", null, card, []), Book(rows));
        signals.ShouldContain(s => s.Kind == "capability_conflict");
    }

    [Fact]
    public void BaseModelValuesAreInheritedOnlyWithinTheSizeRange()
    {
        var book = GeneralOnly(new BenchmarkRow("epoch", BenchmarkCatalog.Eci, "base-llm-70b", 170));
        var tune = M("my-tune-70b") with { Lineage = [new LineageLink("org/base-llm-70b", Relation.Finetune, 1)] };
        var e = book.Lookup(BenchmarkCatalog.Eci, ModelIdentity.Of("my-tune-70b", tune))!;
        e.Tier.ShouldBe(EvidenceTier.BaseModel);
        e.TierWeight.ShouldBe(EvidenceTier.BaseModelWeight);
        var distill = M("tiny-distill-7b") with { Lineage = [new LineageLink("org/base-llm-70b", Relation.Finetune, 1)] };
        book.Lookup(BenchmarkCatalog.Eci, ModelIdentity.Of("tiny-distill-7b", distill)).ShouldBeNull();   // 10x smaller
    }

    [Fact]
    public void TheTagTableCanBeOverridden()
    {
        var w = Weights.Merge(Weights.Default, tags: new Dictionary<string, string> { ["law"] = "reasoning,long", ["coding"] = "" });
        var caps = Capabilities.Merge(Capabilities.Of(M("x-32b", tags: ["law", "coding"]), w));
        caps["reasoning"].Evidence.ShouldBe("tag:law");
        caps["long"].Evidence.ShouldBe("tag:law");
        caps.ContainsKey("code").ShouldBeFalse();                      // "coding" removed from the table
        w.Validate().ShouldBeEmpty();
        Weights.Merge(Weights.Default, tags: new Dictionary<string, string> { ["x"] = "Not An Ability" }).Validate().ShouldNotBeEmpty();
    }
}

/// <summary>Findings (ADR 0006): stable fingerprints, an action per finding; switches are only proposed.</summary>
public sealed class FindingTests
{
    static readonly string[] Tags = CodeTags;

    static IReadOnlyList<Finding> Evaluate(Plan p, ActiveSetup act, string[] cats, PendingSwitch? pending = null, bool connected = true)
        => Findings.Evaluate(new FindingInput(p, cats, act, pending, "2026-12-25T12:00:00Z", CatalogConnected: connected, SnapshotFetched: "2026-12-24"));

    [Fact]
    public void ABetterMainModelIsAFindingWithAnApplyAction()
    {
        var g = new[] { M("coder-32b", tags: Tags, size: "18GB"), M("coder-128b", tags: Tags, size: "64GB") };
        var act = new ActiveSetup("coder-32b", null);
        var p = Plan(["programming"], g, [M("coder-32b")], Gpu, act);
        var f = Evaluate(p, act, ["programming"]).Single(x => x.Kind == "better_proposal");
        f.Action.Kind.ShouldBe("apply-proposal");
        f.Action.Main.ShouldBe("coder-128b");
        f.Action.ProposalId.ShouldBe(Findings.ProposalId(["programming"], p.Main!.Name, p.Fallback?.Name));
        // the fingerprint is stable for the same situation and changes with it
        Evaluate(p, act, ["programming"]).Single(x => x.Kind == "better_proposal").Fingerprint.ShouldBe(f.Fingerprint);
        var other = Plan(["programming", "data"], g, [M("coder-32b")], Gpu, act);
        Evaluate(other, act, ["programming", "data"]).Single(x => x.Kind == "better_proposal").Fingerprint.ShouldNotBe(f.Fingerprint);
    }

    [Fact]
    public void ANotConnectedCatalogAndAMissingFallbackAreReported()
    {
        var p = Plan([], [], [M("qwen3-32b", tags: ["instruction-tuned"])], Gpu, new ActiveSetup("qwen3-32b", null));
        var kinds = Evaluate(p, new ActiveSetup("qwen3-32b", null), [], connected: false).Select(f => f.Kind).ToList();
        kinds.ShouldContain("gallery_not_connected");
        kinds.ShouldContain("fallback_missing");
    }

    [Fact]
    public void AFailedSwitchOffersCancel()
    {
        var p = Plan([], [M("qwen3-32b", tags: ["instruction-tuned"])], [], Gpu);
        var pend = SwitchMachine.Queue("qwen3-32b", "", "admin", "2026-12-25T10:00:00Z", new Dictionary<string, string>(), false, "", "")
                   with { State = SwitchPhase.Failed, Error = "load failed" };
        var f = Evaluate(p, new ActiveSetup(null, null), [], pend).Single(x => x.Kind == "switch_failed");
        f.Severity.ShouldBe(Findings.Critical);
        f.Action.Kind.ShouldBe("cancel-switch");
    }
}
