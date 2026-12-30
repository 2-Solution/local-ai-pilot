using System.Globalization;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>The platform's own run statistics of a model: runs, the success rate with its 95 % confidence interval,
/// and the measured decode speed when known.</summary>
public sealed record RunStats(int Runs, double? Success, double? SuccessLow, double? SuccessHigh, double? TokS = null);

/// <summary>The result of the tool-call probe (ADR 0002 step 8): N tool-call requests through the runtime and the
/// model's real chat template.</summary>
public static class ToolProbe
{
    public const string Ok = "ok", Flaky = "flaky", Broken = "broken";
    public const int Requests = 5;
    public const double OkMin = 0.9, FlakyMin = 0.5;
    /// <summary>A flaky fallback loses these points when tool calls matter.</summary>
    public const double FlakyPenalty = 5.0;

    /// <summary>ok from 90 % valid tool calls, flaky from 50 %, else broken.</summary>
    public static string Judge(int ok, int total)
    {
        if (total <= 0) return Broken;
        var r = (double)ok / total;
        return r >= OkMin ? Ok : r >= FlakyMin ? Flaky : Broken;
    }
}

/// <summary>A model's quality on the 0-100 scale and where it comes from (ADR 0002 step 7): the benchmark part, the
/// estimate that fills the gap, the size term, the quantization penalty, own runs, the speed factor.</summary>
public sealed record ScoreCard(
    double Final, double Estimate, double Coverage, double TierWeight, double Bench, double BenchPart, double EstimatePart,
    double SizeTerm, double QuantPenalty, string QuantLabel, double RunAdjustment, RunStats? Runs, double Penalty,
    double SpeedFactor, double Recency, IReadOnlyList<Evidence> Evidence, string Confidence, bool BenchmarkMode, string Deciding)
{
    /// <summary>The use-case weight each benchmark of the evidence had (summed over the selected use cases).</summary>
    public IReadOnlyDictionary<string, double> ProfileWeights { get; init; } = new Dictionary<string, double>();
    /// <summary>The merged capability evidence per ability.</summary>
    public IReadOnlyDictionary<string, CapabilityEvidence> Capabilities { get; init; } = new Dictionary<string, CapabilityEvidence>();
    /// <summary>Only the LocalAI gallery (curated tag) classifies the model for this use case: its general score plus
    /// the capped CuratedCapabilityBonus counted; confidence low.</summary>
    public (string UseCase, CapabilityEvidence Evidence)? CuratedOnly { get; init; }
    /// <summary>The gallery says the model suits the use case, its benchmarks say it is below its general level: the
    /// benchmark decides, both are shown.</summary>
    public (string UseCase, CapabilityEvidence Evidence, double UseCaseValue, double GeneralValue)? Conflict { get; init; }
    public double CapabilityBonus { get; init; }

    public bool EstimateOnly => Coverage <= 0;
}

/// <summary>Everything the score of a model depends on besides the model itself: the use cases, the snapshot, own
/// runs, the date (the domain has no clock) and the catalog's newest version per family (lineage demotion).</summary>
public sealed record ScoringContext(IReadOnlyList<string> UseCases, BenchmarkBook? Book = null,
                                    IReadOnlyDictionary<string, RunStats>? RunStats = null, string? Today = null,
                                    IReadOnlyDictionary<string, IReadOnlyList<double>>? FamilyVersions = null,
                                    double? SpeedRatio = null, IReadOnlyDictionary<string, string>? ToolProbes = null, Weights? Weights = null)
{
    public Weights W => Weights ?? Domain.Weights.Default;
    /// <summary>Calibration ratios per architecture kind from own measurements (ADR 0013); SpeedRatio covers the rest.</summary>
    public IReadOnlyDictionary<string, double>? SpeedRatios { get; init; }
    /// <summary>The calibration ratio for a model of this kind: its kind's own, else the overall one.</summary>
    public double? RatioFor(string kind) => SpeedRatios is not null && SpeedRatios.TryGetValue(kind, out var r) ? r : SpeedRatio;
    /// <summary>The expected parallel requests (ADR 0017): above 1 the main model is judged by the speed each user sees.</summary>
    public int Concurrency { get; init; } = 1;
    public static ScoringContext Heuristic(IReadOnlyList<string> cats) => new(cats);
    /// <summary>A snapshot with data exists: the benchmark rules apply.</summary>
    public bool BenchmarkMode => Book is { IsEmpty: false };
}

/// <summary>The use-case score over the matching benchmarks (step 6): the renormalised weighted mean of the values
/// found, the coverage (the share of the profile's weight with data) and the mean evidence-tier weight.</summary>
public sealed record ProfileScore(double Value, double Coverage, double TierWeight, IReadOnlyList<(Evidence E, double Weight)> Used);

/// <summary>Steps 6-8 of the pipeline (ADR 0002).</summary>
public static class Scoring
{
    public const double FitW = 3.0, TierW = 1.0, SizeW = 0.5, CardW = 0.1;
    /// <summary>The heuristic strength times Scale is the estimate on the 0-100 scale.</summary>
    public const double Scale = 10.0;
    public static readonly IReadOnlyDictionary<string, double> TierLevel = new Dictionary<string, double> { ["chat"] = 1.0, ["ability"] = 0.5, ["plain"] = 0.0 };
    /// <summary>While a snapshot exists, an estimate counts this much (unknown is not unfit, but it is no measurement).</summary>
    public const double EstimateTrust = 0.6;
    /// <summary>Points per doubling of the total parameters next to a benchmark (MoE quality is judged by total params).</summary>
    public const double SizeTermPerDoubling = 0.5;
    public const int MinRuns = 20;
    public const double OkMin = 0.8, GoodRunMin = 0.95, GoodRunBonus = 2.0, MaxRunPenalty = 30.0;
    public const double HighCoverage = 0.6, MediumCoverage = 0.3;
    public const double RecentBonus = 3.0, RecentMonths = 3, FairlyRecentBonus = 1.5, FairlyRecentMonths = 9;

    static double R2(double v) => Math.Round(v, 2, MidpointRounding.ToEven);

    /// <summary>The heuristic strength on the 0-100 scale: use-case fit first, then the quality tier, then the size
    /// (log2 of the parameters); the model card's claims only break ties.</summary>
    public static double Estimate(double fit, string tier, double paramsB, int card = 0)
    {
        var s = Math.Round(FitW * fit + TierW * (TierLevel.TryGetValue(tier, out var t) ? t : 0) + SizeW * Math.Log2(Math.Max(1, paramsB))
                           + CardW * Math.Clamp(card, -1, 1), 3, MidpointRounding.ToEven);
        return Math.Clamp(R2(s * Scale), 0, 100);
    }

    /// <summary>The score adjustment from own runs (0 below MinRuns): an upper bound below 0.8 subtracts
    /// (0.8 - upper) x 100, at most 30; a lower bound from 0.95 adds 2.</summary>
    public static double RunAdjustment(RunStats? r, SignalWeights? w = null)
    {
        w ??= Weights.Default.Signals;
        if (r is null || r.Runs < w.MinRuns) return 0;
        if (r.SuccessHigh is { } hi && hi < w.RunOkMin) return -Math.Min(w.RunMaxPenalty, R2((w.RunOkMin - hi) * 100));
        if (r.SuccessLow is { } lo && lo >= w.RunGoodMin) return w.RunGoodBonus;
        return 0;
    }

    /// <summary>+3 under 3 months, +1.5 under 9 months since release; only used without a benchmark.</summary>
    public static double Recency(string? release, string? today, SignalWeights? w = null)
    {
        w ??= Weights.Default.Signals;
        if (release is null || today is null) return 0;
        if (!DateTime.TryParse(release, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var r)
            || !DateTime.TryParse(today, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t)) return 0;
        var months = (t - r).TotalDays / 30.44;
        return months < 0 ? 0 : months < RecentMonths ? w.RecentBonus : months < FairlyRecentMonths ? w.FairlyRecentBonus : 0;
    }

    public static string ConfidenceOf(double coverage, double tierWeight, bool benchmarkMode)
    {
        if (!benchmarkMode || coverage <= 0) return "estimate";
        var c = coverage * tierWeight;
        return c >= HighCoverage ? "high" : c >= MediumCoverage ? "medium" : "low";
    }

    /// <summary>How many newer versions of the model's family the catalog knows (lineage demotion of frozen values).</summary>
    public static int NewerGenerations(string name, IReadOnlyDictionary<string, IReadOnlyList<double>>? familyVersions)
    {
        var (fam, ver) = ModelReading.Generation(name);
        if (familyVersions is null || fam == "" || ver is null || !familyVersions.TryGetValue(fam, out var vs)) return 0;
        var v = ModelReading.VersionNumber(ver);
        return vs.Where(x => x > v + 1e-9).Distinct().Count();
    }

    static (double Sum, double Weight, double TierSum, double Total, List<(Evidence, double)> Used) Over(
        IReadOnlyList<(string Benchmark, double Weight)> profile, Func<string, Evidence?> find)
    {
        double sum = 0, wsum = 0, tsum = 0, total = 0;
        var used = new List<(Evidence, double)>();
        foreach (var (b, w) in profile)
        {
            total += w;
            if (find(b) is not { } e) continue;
            sum += w * e.Scaled; wsum += w; tsum += w * e.TierWeight;
            used.Add((e, w));
        }
        return (sum, wsum, tsum, total, used);
    }

    /// <summary>The score of one use case: its benchmarks' renormalised weighted mean; with fewer than two of its
    /// benchmarks found it is averaged with the general profile (which then counts as one more component).</summary>
    public static ProfileScore Profile(string? useCase, Func<string, Evidence?> find, Weights? profiles = null)
    {
        profiles ??= Weights.Default;
        var general = Over(profiles.GeneralProfile, find);
        if (useCase is null || !profiles.Profiles.TryGetValue(useCase, out var profile))
            return general.Weight > 0
                ? new(R2(general.Sum / general.Weight), Math.Round(general.Weight / general.Total, 3), Math.Round(general.TierSum / general.Weight, 3), general.Used)
                : new(0, 0, 0, []);
        var own = Over(profile, find);
        var found = own.Used.Count;
        if (found >= 2 || (found == 1 && profile.Count == 1 && general.Weight == 0) || general.Weight == 0)
        {
            if (own.Weight == 0) return new(0, 0, 0, []);
            return new(R2(own.Sum / own.Weight), Math.Round(own.Weight / own.Total, 3), Math.Round(own.TierSum / own.Weight, 3), own.Used);
        }
        // averaged with the general profile: two halves, each renormalised; coverage over both
        var ownValue = own.Weight > 0 ? own.Sum / own.Weight : (double?)null;
        var genValue = general.Sum / general.Weight;
        var value = ownValue is { } ov ? (ov + genValue) / 2 : genValue;
        var parts = profile.Count + 1;
        var coverage = ((own.Weight > 0 ? own.Weight / own.Total * profile.Count : 0) + general.Weight / general.Total) / parts;
        var tier = ownValue is not null ? (own.TierSum / own.Weight + general.TierSum / general.Weight) / 2 : general.TierSum / general.Weight;
        return new(R2(value), Math.Round(coverage, 3), Math.Round(tier, 3), [.. own.Used, .. general.Used]);
    }

    /// <summary>The use-case score over the selected use cases: the mean of their profile scores (none selected: the
    /// general profile).</summary>
    public static ProfileScore ForUseCases(IReadOnlyList<string> cats, Func<string, Evidence?> find, Weights? profiles = null)
    {
        profiles ??= Weights.Default;
        var sel = cats.Where(c => profiles.Profiles.ContainsKey(c)).Distinct().ToList();
        if (sel.Count == 0) return Profile(null, find, profiles);
        var ps = sel.Select(c => Profile(c, find, profiles)).ToList();
        var withData = ps.Where(p => p.Coverage > 0).ToList();
        if (withData.Count == 0) return new(0, 0, 0, []);
        var used = withData.SelectMany(p => p.Used).GroupBy(u => u.E.Benchmark).Select(g => (g.First().E, g.Sum(x => x.Weight))).ToList();
        return new(R2(withData.Average(p => p.Value)), Math.Round(ps.Average(p => p.Coverage), 3), Math.Round(withData.Average(p => p.TierWeight), 3), used);
    }

    /// <summary>The score of a model (step 7 + 8): quality = (bench x sqrt(coverage) x tier weight + size term) x
    /// (1 - quant penalty), plus the uncovered share (without a snapshot the estimate in full; with one the estimate
    /// at EstimateTrust, or - once a benchmark measured the model - EstimateTrust x the measured level plus the rest of
    /// the estimate), plus own runs, minus penalties, times the soft speed factor below 8 tok/s. The recency bonus
    /// counts only without a benchmark.</summary>
    /// <summary>The merged capability evidence of a model (gallery tags, config, description, name, capability sources,
    /// BFCL, the tool probe).</summary>
    public static IReadOnlyDictionary<string, CapabilityEvidence> CapabilitiesOf(string name, GalleryModel m, ScoringContext ctx)
    {
        Evidence? bfcl = null;
        if (ctx.Book is { IsEmpty: false } book) bfcl = book.Lookup(BenchmarkCatalog.Bfcl, ModelIdentity.Of(name, m), NewerGenerations(m.Name, ctx.FamilyVersions));
        string? probe = null;
        ctx.ToolProbes?.TryGetValue(name, out probe);
        var all = Capabilities.Of(m, ctx.W, probe, bfcl).ToList();
        if (ctx.Book is { IsEmpty: false } b) all.AddRange(Overruled(name, m, all, b, ctx.W.Consensus).ToList());
        return Capabilities.Merge(all);
    }

    /// <summary>The consensus check on capability claims (ADR 0012): a LocalAI tag or vendor claim of an ability stops
    /// counting when at least Majority of the benchmarks that measured the ability on the model itself place it in the
    /// bottom quartile; the verdict is independent evidence "unknown" that outranks the claim.</summary>
    public static IEnumerable<CapabilityEvidence> Overruled(string name, GalleryModel m, IReadOnlyList<CapabilityEvidence> evidence, BenchmarkBook book, ConsensusSettings s)
    {
        if (!s.Enabled) yield break;
        var id = ModelIdentity.Of(name, m);
        foreach (var ability in evidence.Where(e => e.Value == CapabilityValue.Has && e.Origin is SourceOrigin.Curated or SourceOrigin.Vendor)
                                        .Select(e => e.Ability).Distinct())
        {
            var measured = Consensus.BenchmarksOf(ability).Select(bm => book.Lookup(bm, id)).OfType<Evidence>()
                                    .Where(e => e.Tier == EvidenceTier.Direct).ToList();
            var (weak, low, total) = Consensus.Weak([.. measured.Select(e => e.Scaled)], s);
            if (!weak) continue;
            yield return new CapabilityEvidence(ability, CapabilityValue.Unknown, SourceOrigin.Independent,
                $"consensus: {low} of {total} benchmarks place it in the bottom quartile ({string.Join(", ", measured.Select(e => $"{e.Benchmark} {e.Scaled:0}"))}); the claim does not count",
                measured.FirstOrDefault()?.Row.Url);
        }
    }

    /// <summary>The share of the used benchmark weight that measured the model itself (direct or vendor rows, not a
    /// base model, a variant or the line).</summary>
    public static double OwnShare(IReadOnlyList<(Evidence E, double Weight)> used)
    {
        var total = used.Sum(u => u.Weight);
        return total <= 0 ? 0 : used.Where(u => u.E.Tier is EvidenceTier.Direct or EvidenceTier.Vendor).Sum(u => u.Weight) / total;
    }

    /// <summary>The share of the used benchmark weight inherited from a fine-tune's base model (ADR 0016).</summary>
    public static double InheritedShare(IReadOnlyList<(Evidence E, double Weight)> used)
    {
        var total = used.Sum(u => u.Weight);
        return total <= 0 ? 0 : used.Where(u => u.E.Tier == EvidenceTier.BaseModel).Sum(u => u.Weight) / total;
    }

    public static ScoreCard Score(string name, GalleryModel m, double estimate, ScoringContext ctx, double penalty = 0,
                                  double? tokS = null, double? totalParamsB = null, IReadOnlyDictionary<string, CapabilityEvidence>? caps = null)
    {
        caps ??= CapabilitiesOf(name, m, ctx);
        (string, CapabilityEvidence)? curatedOnly = null;
        (string, CapabilityEvidence, double, double)? conflict = null;
        var evidence = new List<Evidence>();
        var profileWeights = new Dictionary<string, double>();
        double coverage = 0, tierW = 0, bench = 0, ownShare = 0, inherited = 0;
        if (ctx.Book is { IsEmpty: false } book)
        {
            var id = ModelIdentity.Of(name, m);
            var gens = NewerGenerations(m.Name, ctx.FamilyVersions);
            var cache = new Dictionary<string, Evidence?>();
            Evidence? Find(string b) => cache.TryGetValue(b, out var e) ? e : cache[b] = book.Lookup(b, id, gens);
            var ps = ForUseCases(ctx.UseCases, Find, ctx.W);
            coverage = ps.Coverage; tierW = ps.TierWeight; bench = ps.Value;
            ownShare = OwnShare(ps.Used);
            inherited = InheritedShare(ps.Used);
            evidence.AddRange(ps.Used.Select(u => u.E));
            foreach (var (e, pw) in ps.Used) profileWeights[e.Benchmark] = profileWeights.GetValueOrDefault(e.Benchmark) + pw;
            // the LocalAI gallery's classification against the use case's own benchmarks
            var general = Profile(null, Find, ctx.W);
            var generalIds = ctx.W.GeneralProfile.Select(g => g.Benchmark).ToHashSet();
            foreach (var uc in ctx.UseCases.Distinct())
            {
                if (Capabilities.Leading(uc, ctx.W) is not { } lead || !caps.TryGetValue(lead, out var cap)) continue;
                if (cap.Origin != SourceOrigin.Curated || cap.Value != CapabilityValue.Has) continue;
                var ucIds = ctx.W.Profiles.TryGetValue(uc, out var pr) ? pr.Select(x => x.Benchmark).Where(b => !generalIds.Contains(b)).ToHashSet() : [];
                var own = ucIds.Count == 0 ? null : Profile(uc, b => ucIds.Contains(b) ? Find(b) : null, ctx.W);
                if (own is null || own.Used.Count == 0) { curatedOnly ??= (uc, cap); }
                else if (general.Coverage > 0 && own.Value < general.Value - 5) conflict ??= (uc, cap, own.Value, general.Value);
            }
        }
        var w = ctx.W.Signals;
        var quant = Quantization.Of(m, ctx.W.Quantization);
        RunStats? runs = null;
        ctx.RunStats?.TryGetValue(name, out runs);
        var adj = RunAdjustment(runs, w);
        double benchPart = 0, sizeTerm = 0, qp = 0;
        if (coverage > 0)
        {
            sizeTerm = R2(w.SizeTermPerDoubling * Math.Log2(Math.Max(1, totalParamsB ?? ModelReading.SizeParams(m.Name, m.Description) ?? 1)));
            qp = quant.Penalty;
            // a fine-tune that has no value of its own and inherits its base model's loses DerivativeDiscount of it (ADR 0016)
            var derived = 1 - w.DerivativeDiscount * inherited;
            benchPart = R2((bench * derived * Math.Sqrt(coverage) * tierW + sizeTerm) * (1 - qp));
        }
        var trust = ctx.BenchmarkMode ? w.EstimateTrust : 1.0;
        // the uncovered share: without a benchmark the heuristic at EstimateTrust; with one, the model's own measured
        // level carries over at EstimateTrust and the heuristic fills the rest - an unmeasured benchmark is unknown, not
        // bad (scenario comparison, ADR 0009: well measured older models beat newer, better ones with fewer rows)
        // only the model's own rows carry over: a fine-tune's inherited base values do not (fine-tunes beat measured
        // models otherwise)
        var carry = trust * ownShare;
        var fill = coverage > 0 ? carry * bench + (1 - carry) * estimate * trust : estimate * trust;
        var estPart = R2(fill * (1 - Math.Sqrt(coverage) * tierW));
        var recency = coverage > 0 ? 0 : Recency(m.ReleaseDate, ctx.Today, w);
        var speed = Memory.SpeedFactor(tokS, ctx.W.Ranking.SoftSpeedTokPerSec);
        var bonus = curatedOnly is not null && coverage > 0 ? w.CuratedCapabilityBonus : 0;
        var final = R2((benchPart + estPart + recency + adj + bonus - penalty) * speed);
        var deciding = Math.Abs(adj) > Math.Max(benchPart, estPart) ? "run_stats" : benchPart >= estPart && coverage > 0 ? "benchmark" : "heuristic";
        return new ScoreCard(final, estimate, coverage, tierW, bench, benchPart, estPart, sizeTerm, qp, quant.Label, adj, runs, penalty,
                             Math.Round(speed, 3), recency, evidence, bonus > 0 ? "low" : ConfidenceOf(coverage, tierW, ctx.BenchmarkMode), ctx.BenchmarkMode, deciding)
        { ProfileWeights = profileWeights, Capabilities = caps, CuratedOnly = curatedOnly, Conflict = conflict, CapabilityBonus = bonus };
    }
}
