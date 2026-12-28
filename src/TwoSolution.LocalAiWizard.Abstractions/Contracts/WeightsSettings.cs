namespace TwoSolution.LocalAiWizard.Abstractions.Contracts;

/// <summary>Section Weights: every value is optional and overrides the code default (see appsettings.Weights.example.json).</summary>
public sealed class WeightsSettings
{
    /// <summary>Default trust per origin (independent 1.0, community 0.7, vendor 0.4, own 1.0; curated must stay 0).</summary>
    public Dictionary<string, double>? Origins { get; set; }
    /// <summary>Per use case: Abilities (capability fit, weight 0-1 per ability) and Benchmarks (weight 0-1 per benchmark
    /// id; 0 removes one); "general" is the general profile.</summary>
    public Dictionary<string, UseCaseWeightsSettings>? UseCases { get; set; }
    /// <summary>Section Capabilities:Tags (bound by the host): LocalAI gallery tag -> ability ("" removes a default).</summary>
    public Dictionary<string, string>? Tags { get; set; }
    public SignalSettings? Signals { get; set; }
    /// <summary>Quantization label -> quality penalty (0-0.9), e.g. "Q4_K_M": 0.05.</summary>
    public Dictionary<string, double>? Quantization { get; set; }
    public RankingSettings? Ranking { get; set; }
    /// <summary>The benchmark ids that anchor the common scale, in order of preference.</summary>
    public List<string>? Anchors { get; set; }
    /// <summary>Source id -> the cap (0-100) of its values on the common scale while frozen.</summary>
    public Dictionary<string, double>? FrozenCaps { get; set; }
    /// <summary>The cross-source consensus check (ADR 0012).</summary>
    public ConsensusWeightsSettings? Consensus { get; set; }
}

/// <summary>The cross-source consensus check: a value counts as an error of its source only when it is fundamentally
/// wrong - at least MinSources other sources measured the model in the same dimension, at least Majority of them agree
/// on the other side, and the gap is at least MinRobustZ (MAD units) and MinPointGap points on the common scale.</summary>
public sealed class ConsensusWeightsSettings
{
    /// <summary>On or off (default true).</summary>
    public bool? Enabled { get; set; }
    /// <summary>Other sources needed for a verdict (default 3).</summary>
    public int? MinSources { get; set; }
    /// <summary>Share of the other sources that must agree (default 0.67).</summary>
    public double? Majority { get; set; }
    /// <summary>Gross deviation, robust z in MAD units of the other sources (default 3.5).</summary>
    public double? MinRobustZ { get; set; }
    /// <summary>Gross deviation in points of the common 0-100 scale (default 25).</summary>
    public double? MinPointGap { get; set; }
    /// <summary>"exclude" (default) drops a fundamentally wrong value; "downweight" keeps it at DownweightFactor.</summary>
    public string? Mode { get; set; }
    /// <summary>The weight a downweighted value keeps (default 0.25).</summary>
    public double? DownweightFactor { get; set; }
    /// <summary>A capability claim stops counting when Majority of the measuring benchmarks are below this (bottom
    /// quartile of the common scale, default 40).</summary>
    public double? WeakBelow { get; set; }
    /// <summary>Benchmarks needed before a capability claim can be overruled (default 2).</summary>
    public int? CapabilityMinBenchmarks { get; set; }
    /// <summary>A source whose judged values are excluded at this rate or more becomes a finding (default 0.2).</summary>
    public double? SourceFindingRate { get; set; }
    /// <summary>... with at least this many excluded values (default 3).</summary>
    public int? SourceFindingMin { get; set; }
}

/// <summary>The weights of one use case.</summary>
public sealed class UseCaseWeightsSettings
{
    public Dictionary<string, double>? Abilities { get; set; }
    public Dictionary<string, double>? Benchmarks { get; set; }
}

/// <summary>How the final score combines benchmark evidence, the heuristic estimate, own run statistics and ratings.</summary>
public sealed class SignalSettings
{
    /// <summary>How much an estimate counts while benchmark data exists (0-1, default 0.6).</summary>
    public double? EstimateTrust { get; set; }
    /// <summary>Points per doubling of the total parameters next to a benchmark (default 0.5).</summary>
    public double? SizeTermPerDoubling { get; set; }
    /// <summary>Own run statistics count from this many runs (default 20).</summary>
    public int? MinRuns { get; set; }
    /// <summary>An upper success bound below this subtracts (RunOkMin - upper) x 100 points (default 0.8).</summary>
    public double? RunOkMin { get; set; }
    /// <summary>A lower success bound from this adds RunGoodBonus (default 0.95 / 2).</summary>
    public double? RunGoodMin { get; set; }
    public double? RunGoodBonus { get; set; }
    /// <summary>The largest run penalty (default 30).</summary>
    public double? RunMaxPenalty { get; set; }
    /// <summary>A "bad" rating excludes the model for that use-case set (default true).</summary>
    public bool? RatingVeto { get; set; }
    /// <summary>Recency bonus without a benchmark: under 3 months (default 3) and under 9 months (default 1.5).</summary>
    public double? RecentBonus { get; set; }
    public double? FairlyRecentBonus { get; set; }
    /// <summary>Points a fallback with flaky tool calls loses in tool use cases (default 5).</summary>
    public double? FlakyToolPenalty { get; set; }
    /// <summary>Points a fallback without visible tool support loses (default 5).</summary>
    public double? UnknownToolsPenalty { get; set; }
    /// <summary>Points for a model only the LocalAI gallery classifies for a use case (on top of its general score, default 5).</summary>
    public double? CuratedCapabilityBonus { get; set; }
    /// <summary>How much an ability shown only by the vendor's description counts (0-1, default 0.3).</summary>
    public double? VendorCapabilityWeight { get; set; }
    /// <summary>The penalty of an unknown ability (0-1, default 0.5; unknown is not absent).</summary>
    public double? UnknownAbilityPenalty { get; set; }
    /// <summary>The share a benchmark value loses when it is inherited from the base model of a fine-tune that has no
    /// value of its own (0-0.9, default 0.15).</summary>
    public double? DerivativeDiscount { get; set; }
}

/// <summary>The ranking rules.</summary>
public sealed class RankingSettings
{
    /// <summary>Points a challenger needs over the running model (default 10).</summary>
    public double? SwitchMargin { get; set; }
    /// <summary>Extra points over a model rated "good" (default 10).</summary>
    public double? GoodMargin { get; set; }
    /// <summary>The hard speed gate in tokens per second (default 5).</summary>
    public double? MinTokPerSec { get; set; }
    /// <summary>Below this speed the score is softened by sqrt(tok/s / this) (default 8).</summary>
    public double? SoftSpeedTokPerSec { get; set; }
    /// <summary>The main model may put the part that does not fit the GPU into RAM when its estimated speed stays at
    /// MinTokPerSec or more (default true).</summary>
    public bool? MainMayUseRam { get; set; }
    /// <summary>The fallback may take the whole GPU and RAM when it fits only with the main model unloaded (default true).</summary>
    public bool? FallbackMayUnloadMain { get; set; }
    /// <summary>Points a fallback loses when it fits only with the main model unloaded (default 5).</summary>
    public double? FallbackUnloadPenalty { get; set; }
    /// <summary>The smallest context a tight main model may be loaded with before a weaker model is chosen (default 8192).</summary>
    public int? MinContextTokens { get; set; }
    /// <summary>A tight model may load with a q8_0 KV cache (half of f16) before a weaker model is chosen (default true).</summary>
    public bool? KvCacheQ8 { get; set; }
    /// <summary>Other main candidates within this many points of the recommendation make a close call (default 3).</summary>
    public double? CloseCallMargin { get; set; }
    /// <summary>The most choices a close call offers, the recommendation included (default 3; 1 switches variants off).</summary>
    public int? MaxVariants { get; set; }
    /// <summary>A material trade-off: this much faster (default 1.5x), this many quality points (default 10); a size
    /// difference of this ratio is described (default 1.5x).</summary>
    public double? CloseCallSpeedRatio { get; set; }
    public double? CloseCallQualityGap { get; set; }
    public double? CloseCallSizeRatio { get; set; }
    /// <summary>Points a main model loses when part of it sits in RAM: at about equal quality the model fully on the
    /// GPU wins (default 0: a spill is allowed only when no model fully on the GPU is within SwitchMargin).</summary>
    public double? RamSpillPenalty { get; set; }
    /// <summary>Above this speed of the recommendation, a faster variant is no material gain (default 20 tok/s).</summary>
    public double? CloseCallComfortTokPerSec { get; set; }
    /// <summary>A candidate that uses RAM must reach this percentage of the decode speed of the best candidate that needs
    /// less or no RAM, else it is filtered (`slower_than_less_ram_alternative`; default 50, 0 = off).</summary>
    public double? MinSpeedVsLessRamPercent { get; set; }
    /// <summary>Quality points a fallback must have over the main model (default 0: strictly better), even when that
    /// makes it slower (ADR 0018; 0 disables nothing - the rule is on by default).</summary>
    public double? FallbackQualityGap { get; set; }
}
