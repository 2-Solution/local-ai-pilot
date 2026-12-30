namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>How the final score combines the signals besides the benchmarks (ADR 0002 steps 7-8).</summary>
public sealed record SignalWeights(
    double EstimateTrust = 0.6, double SizeTermPerDoubling = 0.5,
    int MinRuns = 20, double RunOkMin = 0.8, double RunGoodMin = 0.95, double RunGoodBonus = 2.0, double RunMaxPenalty = 30.0,
    bool RatingVeto = true, double RecentBonus = 3.0, double FairlyRecentBonus = 1.5, double FlakyToolPenalty = 5.0,
    double UnknownToolsPenalty = 5.0, double CuratedCapabilityBonus = 5.0, double VendorCapabilityWeight = 0.3,
    double UnknownAbilityPenalty = 0.5, double DerivativeDiscount = 0.15);

/// <summary>The ranking rules: the margin a challenger needs over what runs, the extra margin over a model rated
/// "good", the hard speed gate and the speed below which the score is softened; the memory rules of ADR 0016: the
/// main model may spill into RAM when it stays fast enough, the fallback may unload the main model (at a penalty in
/// points), and a tight model may load with a smaller context (down to MinContextTokens) and a q8_0 KV cache; the
/// fallback quality rule of ADR 0018: a fallback must beat the main model on quality by FallbackQualityGap or more
/// (default 0: strictly better), even when that makes it slower.</summary>
public sealed record RankingWeights(double SwitchMargin = 10, double GoodMargin = 10, double MinTokPerSec = 5, double SoftSpeedTokPerSec = 8,
                                    bool MainMayUseRam = true, bool FallbackMayUnloadMain = true, double FallbackUnloadPenalty = 5,
                                    int MinContextTokens = 8192, bool KvCacheQ8 = true,
                                    double CloseCallMargin = 3, int MaxVariants = 3, double CloseCallSpeedRatio = 1.5,
                                    double CloseCallQualityGap = 10, double CloseCallSizeRatio = 1.5, double RamSpillPenalty = 0,
                                    double CloseCallComfortTokPerSec = 20, double MinSpeedVsLessRamPercent = 50,
                                    double FallbackQualityGap = 0);

/// <summary>Every weight of the scoring, with the defaults in code; the operator overrides single values (section
/// Weights). Origins: the default trust per source origin. UseCases: per use case the weight per benchmark id
/// ("general" = the general profile). Quantization: penalty per quantization label. Anchors: the benchmarks that
/// anchor the common scale, in order.</summary>
public sealed record Weights(
    IReadOnlyDictionary<string, double> Origins,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> UseCases,
    SignalWeights Signals,
    IReadOnlyDictionary<string, double> Quantization,
    RankingWeights Ranking,
    IReadOnlyList<string> Anchors,
    IReadOnlyDictionary<string, double>? FrozenCaps = null,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>>? AbilityWeights = null,
    IReadOnlyDictionary<string, string>? TagTable = null,
    ConsensusSettings? ConsensusRules = null)
{
    /// <summary>The cross-source consensus check (ADR 0012).</summary>
    public ConsensusSettings Consensus => ConsensusRules ?? new ConsensusSettings();

    /// <summary>Per use case the weight per ability (capability fit).</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Abilities => AbilityWeights ?? Capabilities.DefaultAbilities();

    /// <summary>LocalAI gallery tag -> ability (comma-separated for several).</summary>
    public IReadOnlyDictionary<string, string> Tags => TagTable ?? Capabilities.DefaultTags();

    public const double DefaultFrozenCap = 80;

    /// <summary>The cap of a frozen source's values on the common scale.</summary>
    public double CapOf(string sourceId) => FrozenCaps is not null && FrozenCaps.TryGetValue(sourceId, out var c) ? c : DefaultFrozenCap;
    public const string General = "general";

    public static readonly Weights Default = new(
        new Dictionary<string, double>
        {
            [SourceOrigin.Independent] = 1.0, [SourceOrigin.Community] = 0.7, [SourceOrigin.Vendor] = 0.4, [SourceOrigin.Own] = 1.0,
        },
        BenchmarkCatalog.DefaultUseCases(),
        new SignalWeights(),
        Domain.Quantization.DefaultPenalties(),
        new RankingWeights(),
        BenchmarkCatalog.Anchors,
        new Dictionary<string, double> { ["lmarena"] = 82, ["bfcl"] = 78 },
        Capabilities.DefaultAbilities(),
        Capabilities.DefaultTags());

    /// <summary>The trust of an origin (curated: none, it only maps names).</summary>
    public double OriginWeight(string origin) => Origins.TryGetValue(origin, out var w) ? w : 0;

    /// <summary>The weight a source gets: its own (0-1) when set, else its origin's.</summary>
    public double SourceWeight(string origin, double? configured) => configured is { } c && c >= 0 ? Math.Min(1, c) : OriginWeight(origin);

    public IReadOnlyList<(string Benchmark, double Weight)> GeneralProfile
        => UseCases.TryGetValue(General, out var g) ? [.. g.Where(x => x.Value > 0).Select(x => (x.Key, x.Value))] : [];

    public IReadOnlyDictionary<string, IReadOnlyList<(string Benchmark, double Weight)>> Profiles
        => UseCases.Where(k => k.Key != General).ToDictionary(k => k.Key,
               k => (IReadOnlyList<(string, double)>)[.. k.Value.Where(x => x.Value > 0).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => (x.Key, x.Value))]);

    /// <summary>The defaults with the overrides laid over them: single values replace, new benchmark ids and use
    /// cases are added, a weight of 0 removes a benchmark from a profile.</summary>
    public static Weights Merge(Weights b, IReadOnlyDictionary<string, double>? origins = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>>? useCases = null, SignalWeights? signals = null,
        IReadOnlyDictionary<string, double>? quantization = null, RankingWeights? ranking = null, IReadOnlyList<string>? anchors = null,
        IReadOnlyDictionary<string, double>? frozenCaps = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>>? abilities = null, IReadOnlyDictionary<string, string>? tags = null,
        ConsensusSettings? consensus = null)
    {
        static Dictionary<string, double> Over(IReadOnlyDictionary<string, double> a, IReadOnlyDictionary<string, double>? o)
        {
            var d = new Dictionary<string, double>(a, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in o ?? new Dictionary<string, double>()) d[k] = v;
            return d;
        }
        var uc = b.UseCases.ToDictionary(k => k.Key, k => (IReadOnlyDictionary<string, double>)Over(k.Value, null), StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in useCases ?? new Dictionary<string, IReadOnlyDictionary<string, double>>())
            uc[k] = Over(uc.TryGetValue(k, out var old) ? old : new Dictionary<string, double>(), v);
        var ab = b.Abilities.ToDictionary(k => k.Key, k => (IReadOnlyDictionary<string, double>)Over(k.Value, null), StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in abilities ?? new Dictionary<string, IReadOnlyDictionary<string, double>>())
            ab[k] = Over(ab.TryGetValue(k, out var old) ? old : new Dictionary<string, double>(), v);
        var tg = new Dictionary<string, string>(b.Tags, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in tags ?? new Dictionary<string, string>()) { if (string.IsNullOrWhiteSpace(v)) tg.Remove(k); else tg[k] = v; }
        return new Weights(Over(b.Origins, origins), uc, signals ?? b.Signals, Over(b.Quantization, quantization), ranking ?? b.Ranking,
                           anchors is { Count: > 0 } ? anchors : b.Anchors, Over(b.FrozenCaps ?? new Dictionary<string, double>(), frozenCaps), ab, tg,
                           consensus ?? b.ConsensusRules);
    }

    /// <summary>The range checks (an invalid set is refused, the last valid one stays).</summary>
    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        foreach (var (k, v) in Origins)
        {
            if (!SourceOrigin.All.Contains(k)) e.Add($"Weights:Origins:{k}: unknown origin (known: {string.Join(", ", SourceOrigin.All)})");
            if (v is < 0 or > 1) e.Add($"Weights:Origins:{k}: must be between 0 and 1");
        }
        if (Origins.TryGetValue(SourceOrigin.Curated, out var cu) && cu > 0) e.Add("Weights:Origins:curated: curated sources only map names; the weight must be 0");
        foreach (var (uc, bs) in UseCases)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(uc, "^[a-z0-9_-]{1,40}$")) e.Add($"Weights:UseCases:{uc}: invalid use case id");
            foreach (var (b, w) in bs)
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(b, "^[a-z0-9_]{1,64}$")) e.Add($"Weights:UseCases:{uc}:{b}: invalid benchmark id (lower-case letters, digits, '_')");
                if (w is < 0 or > 1) e.Add($"Weights:UseCases:{uc}:{b}: must be between 0 and 1");
            }
        }
        foreach (var (uc, abs) in Abilities)
            foreach (var (a, wt) in abs)
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(a, "^[a-z0-9_-]{1,40}$")) e.Add($"Weights:UseCases:{uc}:Abilities:{a}: invalid ability id");
                if (wt is < 0 or > 1) e.Add($"Weights:UseCases:{uc}:Abilities:{a}: must be between 0 and 1");
            }
        foreach (var (t, a) in Tags)
            if (!System.Text.RegularExpressions.Regex.IsMatch(a, "^[a-z0-9_-]{1,40}(,[a-z0-9_-]{1,40})*$")) e.Add($"Capabilities:Tags:{t}: '{a}' is not an ability id (or a comma-separated list)");
        var s = Signals;
        if (s.EstimateTrust is < 0 or > 1) e.Add("Weights:Signals:EstimateTrust: must be between 0 and 1");
        if (s.SizeTermPerDoubling is < 0 or > 5) e.Add("Weights:Signals:SizeTermPerDoubling: must be between 0 and 5");
        if (s.MinRuns is < 1 or > 10000) e.Add("Weights:Signals:MinRuns: must be between 1 and 10000");
        if (s.RunOkMin is < 0 or > 1 || s.RunGoodMin is < 0 or > 1) e.Add("Weights:Signals:RunOkMin/RunGoodMin: must be between 0 and 1");
        if (s.RunGoodBonus is < 0 or > 20) e.Add("Weights:Signals:RunGoodBonus: must be between 0 and 20");
        if (s.RunMaxPenalty is < 0 or > 100) e.Add("Weights:Signals:RunMaxPenalty: must be between 0 and 100");
        if (s.RecentBonus is < 0 or > 20 || s.FairlyRecentBonus is < 0 or > 20) e.Add("Weights:Signals:RecentBonus/FairlyRecentBonus: must be between 0 and 20");
        if (s.CuratedCapabilityBonus is < 0 or > 20) e.Add("Weights:Signals:CuratedCapabilityBonus: must be between 0 and 20");
        if (s.VendorCapabilityWeight is < 0 or > 1 || s.UnknownAbilityPenalty is < 0 or > 1) e.Add("Weights:Signals:VendorCapabilityWeight/UnknownAbilityPenalty: must be between 0 and 1");
        if (s.FlakyToolPenalty is < 0 or > 50 || s.UnknownToolsPenalty is < 0 or > 50) e.Add("Weights:Signals:FlakyToolPenalty/UnknownToolsPenalty: must be between 0 and 50");
        foreach (var (k, v) in Quantization)
            if (v is < 0 or > 0.9) e.Add($"Weights:Quantization:{k}: the penalty must be between 0 and 0.9");
        foreach (var (k, v) in FrozenCaps ?? new Dictionary<string, double>())
            if (v is < 0 or > 100) e.Add($"Weights:FrozenCaps:{k}: must be between 0 and 100");
        foreach (var a in Anchors)
            if (!System.Text.RegularExpressions.Regex.IsMatch(a, "^[a-z0-9_]{1,64}$")) e.Add($"Weights:Anchors: '{a}' is not a benchmark id");
        var r = Ranking;
        if (r.SwitchMargin is < 0 or > 50 || r.GoodMargin is < 0 or > 50) e.Add("Weights:Ranking:SwitchMargin/GoodMargin: must be between 0 and 50");
        if (r.MinTokPerSec is < 0.5 or > 100) e.Add("Weights:Ranking:MinTokPerSec: must be between 0.5 and 100");
        if (r.SoftSpeedTokPerSec < r.MinTokPerSec || r.SoftSpeedTokPerSec > 200) e.Add("Weights:Ranking:SoftSpeedTokPerSec: must be between MinTokPerSec and 200");
        if (r.FallbackUnloadPenalty is < 0 or > 50) e.Add("Weights:Ranking:FallbackUnloadPenalty: must be between 0 and 50");
        if (r.MinContextTokens is < 2048 or > 1048576) e.Add("Weights:Ranking:MinContextTokens: must be between 2048 and 1048576");
        if (r.CloseCallMargin is < 0 or > 50) e.Add("Weights:Ranking:CloseCallMargin: must be between 0 and 50");
        if (r.MaxVariants is < 1 or > 5) e.Add("Weights:Ranking:MaxVariants: must be between 1 and 5");
        if (r.CloseCallSpeedRatio is < 1 or > 10 || r.CloseCallSizeRatio is < 1 or > 10) e.Add("Weights:Ranking:CloseCallSpeedRatio/CloseCallSizeRatio: must be between 1 and 10");
        if (r.CloseCallComfortTokPerSec is < 0 or > 1000) e.Add("Weights:Ranking:CloseCallComfortTokPerSec: must be between 0 and 1000");
        if (r.RamSpillPenalty is < 0 or > 50) e.Add("Weights:Ranking:RamSpillPenalty: must be between 0 and 50");
        if (r.MinSpeedVsLessRamPercent is < 0 or > 100) e.Add("Weights:Ranking:MinSpeedVsLessRamPercent: must be between 0 and 100");
        if (r.CloseCallQualityGap is < 0 or > 50) e.Add("Weights:Ranking:CloseCallQualityGap: must be between 0 and 50");
        if (r.FallbackQualityGap is < 0 or > 50) e.Add("Weights:Ranking:FallbackQualityGap: must be between 0 and 50");
        if (s.DerivativeDiscount is < 0 or > 0.9) e.Add("Weights:Signals:DerivativeDiscount: must be between 0 and 0.9");
        e.AddRange(Consensus.Validate());
        return e;
    }
}
