using System.Globalization;
using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>A benchmark source of a snapshot: id, display name, link, license, the date of its data, whether it is
/// frozen (no longer updated) and the cap its values get while frozen (ADR 0002 step 5).</summary>
public sealed record BenchmarkSource(string Id, string Name, string Url, string License, string AsOf, bool Frozen = false, double? Cap = null,
                                     string Origin = SourceOrigin.Independent, double Weight = 1.0, string? Attribution = null,
                                     string Category = SourceOrigin.BenchmarkKind);

/// <summary>The origin of a source (who produced the values): independent third-party leaderboards, community
/// (crowd-submitted), vendor (self-reported, model cards), curated (name tables only), own (measured here). The default
/// trust per origin is in Weights.Origins.</summary>
public static class SourceOrigin
{
    public const string Independent = "independent", Vendor = "vendor", Community = "community", Curated = "curated", Own = "own";
    public const string BenchmarkKind = "benchmark";
    public static readonly IReadOnlyList<string> All = [Independent, Vendor, Community, Curated, Own];
}

/// <summary>One measured value: the benchmark, the model as the source names it, the raw value (higher is better), the
/// link to the model's entry at the source, the date of the measurement, whether only the vendor reported it, and the
/// variant the row measured (reasoning effort, scaffold).</summary>
public sealed record BenchmarkRow(string SourceId, string Benchmark, string Model, double Raw, string Url = "", string Date = "",
                                  bool VendorOnly = false, string Variant = "");

/// <summary>The evidence tiers (ADR 0002 step 5): how sure it is that a value measured the model at hand.</summary>
public static class EvidenceTier
{
    public const string Direct = "direct", BaseModel = "base_model", Variant = "variant", Line = "line", Vendor = "vendor";
    public const double DirectWeight = 1.0, BaseModelWeight = 0.60, VariantWeight = 0.55, VendorWeight = 0.40;
    public const double LineMaxWeight = 0.40, LineMinWeight = 0.22;
    /// <summary>No value is inherited from a model outside this size ratio.</summary>
    public const double MinSizeRatio = 0.5, MaxSizeRatio = 2.0;

    /// <summary>The weight of a same-line interpolation: 0.40 at the same size, 0.22 at half or double the size.</summary>
    public static double LineWeight(double ratio)
        => Math.Round(LineMaxWeight - (LineMaxWeight - LineMinWeight) * Math.Min(1, Math.Abs(Math.Log2(ratio))), 3, MidpointRounding.ToEven);

    public static bool WithinRatio(double? ours, double? theirs)
        => ours is not > 0 || theirs is not > 0 || (ours.Value / theirs.Value >= MinSizeRatio && ours.Value / theirs.Value <= MaxSizeRatio);
}

/// <summary>Turns names into comparable keys: 'Qwen/Qwen3-8B-Instruct-GGUF' and 'qwen3-8b_high' are both 'qwen3-8b'.
/// Only the id is used, never the text around it.</summary>
public static class ModelKey
{
    static readonly Regex Paren = new(@"\([^)]*\)", RegexOptions.CultureInvariant);
    static readonly Regex Sep = new(@"[\s_.:]+", RegexOptions.CultureInvariant);
    static readonly Regex Dash = new(@"-{2,}", RegexOptions.CultureInvariant);
    static readonly Regex Drop = new(@"^(gguf|ggml|awq|gptq|mlx|exl2|fp8|fp16|bf16|f16|int4|int8|nvfp4|mxfp4|q\d.*|iq\d.*|k|m|s|xs|xxs|l|instruct|it|chat|hf|low|medium|high|xhigh|max|minimal|none|thinking|reasoning|fc|prompt|latest|preview|unknown)$", RegexOptions.CultureInvariant);
    static readonly Regex Qualifier = new(@"^(instruct|it|chat|base|thinking|reasoning|hf|preview|latest|exp|v\d+|\d{4}|gguf|ggml|awq|gptq|mlx|exl2|fp8|fp16|bf16|f16|int4|int8|nvfp4|mxfp4|q\d.*|iq\d.*|k|m|s|xs|xxs|l|low|medium|high|xhigh|max|minimal|none|fc|prompt|unknown)$", RegexOptions.CultureInvariant);
    static readonly Regex SizeToken = new(@"^(\d+(?:\.\d+)?)b$", RegexOptions.CultureInvariant);
    static readonly Regex ActiveToken = new(@"^a\d+(?:\.\d+)?b$", RegexOptions.CultureInvariant);

    static List<string> Parts(string? name)
    {
        var s = (name ?? "").Trim().ToLowerInvariant();
        var slash = s.LastIndexOf('/');
        if (slash >= 0) s = s[(slash + 1)..];
        s = Paren.Replace(s, " ");
        s = Sep.Replace(s, "-");
        s = Dash.Replace(s, "-").Trim('-');
        return [.. s.Split('-', StringSplitOptions.RemoveEmptyEntries)];
    }

    /// <summary>The key of a name: lower case, owner prefix and parenthesised notes dropped, separators unified,
    /// trailing format/quantization/effort/instruct markers dropped.</summary>
    public static string Normalize(string? name)
    {
        var parts = Parts(name);
        while (parts.Count > 1 && Drop.IsMatch(parts[^1])) parts.RemoveAt(parts.Count - 1);
        return string.Join("-", parts);
    }

    /// <summary>The variant key: every qualifier (instruct, thinking, date codes, quantization, effort) dropped
    /// wherever it stands, the size kept: 'qwen3-30b-a3b-instruct-2507' -> 'qwen3-30b-a3b'.</summary>
    public static string VariantKey(string? name)
    {
        var parts = Parts(name);
        var keep = parts.Where((p, i) => i == 0 || !Qualifier.IsMatch(p)).ToList();
        return string.Join("-", keep);
    }

    /// <summary>The line key and the size: the variant key without its size tokens ('qwen3-30b-a3b' -> 'qwen3', 30).
    /// Null when the name carries no size.</summary>
    public static (string Line, double Size)? LineKey(string? name)
    {
        var parts = VariantKey(name).Split('-', StringSplitOptions.RemoveEmptyEntries).ToList();
        double? size = null;
        var rest = new List<string>();
        foreach (var p in parts)
        {
            var m = SizeToken.Match(p);
            if (m.Success && size is null) { size = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture); continue; }
            if (ActiveToken.IsMatch(p)) continue;
            rest.Add(p);
        }
        return size is null || rest.Count == 0 ? null : (string.Join("-", rest), size.Value);
    }

    public static double? SizeOf(string? name) => LineKey(name)?.Size;
}

/// <summary>A linear map of one benchmark onto the common scale (0-100, anchor mean 50, SD 15), with the number of
/// models it was fitted over.</summary>
public sealed record ScaleFit(string Benchmark, double A, double B, int Overlap, string Against)
{
    public double Apply(double raw) => Math.Clamp(A * raw + B, 0, 100);
}

/// <summary>Step 5 (ADR 0002): every benchmark is fitted onto the anchor's scale by matching mean and SD over the
/// models both measured (at least MinOverlap); a benchmark without enough overlap with the anchor is fitted against
/// one that is already fitted; what cannot be fitted is not used (and listed).</summary>
public static class ScaleFitting
{
    public const int MinOverlap = 8;
    public const double Mean = 50, Sd = 15;
    public const string Version = "s1";

    static (double Mean, double Sd) Stats(IReadOnlyList<double> xs)
    {
        var m = xs.Average();
        var sd = Math.Sqrt(xs.Sum(x => (x - m) * (x - m)) / Math.Max(1, xs.Count - 1));
        return (m, sd);
    }

    /// <summary>The fits per benchmark; `values` = benchmark -> model key -> raw (one per model), `anchors` the anchor
    /// candidates in order of preference (the first with data is the anchor).</summary>
    public static IReadOnlyDictionary<string, ScaleFit> Fit(IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> values, IReadOnlyList<string> anchors)
    {
        var fits = new Dictionary<string, ScaleFit>();
        var anchor = anchors.FirstOrDefault(a => values.TryGetValue(a, out var v) && v.Count >= 2);
        if (anchor is null) return fits;
        var (am, asd) = Stats([.. values[anchor].Values]);
        if (asd <= 0) return fits;
        fits[anchor] = new ScaleFit(anchor, Sd / asd, Mean - Sd / asd * am, values[anchor].Count, anchor);
        bool progress = true;
        while (progress)
        {
            progress = false;
            foreach (var (b, vals) in values.OrderBy(v => v.Key, StringComparer.Ordinal))
            {
                if (fits.ContainsKey(b)) continue;
                // the fitted benchmark with the largest overlap is the reference
                var best = fits.Values.Select(f => (Fit: f, Shared: vals.Keys.Where(values[f.Benchmark].ContainsKey).ToList()))
                               .Where(x => x.Shared.Count >= MinOverlap).OrderByDescending(x => x.Shared.Count)
                               .ThenBy(x => x.Fit.Benchmark, StringComparer.Ordinal).FirstOrDefault();
                if (best.Fit is null) continue;
                var (bm, bsd) = Stats([.. best.Shared.Select(k => vals[k])]);
                var refScaled = best.Shared.Select(k => best.Fit.Apply(values[best.Fit.Benchmark][k])).ToList();
                var (rm, rsd) = Stats(refScaled);
                if (bsd <= 0) continue;
                var a = rsd / bsd;
                fits[b] = new ScaleFit(b, a, rm - a * bm, best.Shared.Count, best.Fit.Benchmark);
                progress = true;
            }
        }
        return fits;
    }

    /// <summary>The scale version a snapshot stores: the scale rules, the snapshot date and the anchor.</summary>
    public static string VersionOf(string snapshotDate, string? anchor) => $"{Version}:{snapshotDate}:{anchor ?? "none"}";
}

/// <summary>One value the score of a model rests on: the benchmark, the row it came from, its value on the common
/// scale, the evidence tier and its weight.</summary>
public sealed record Evidence(string Benchmark, BenchmarkRow Row, BenchmarkSource Source, double Scaled, string Tier, double TierWeight, string MatchedAs)
{
    /// <summary>The consensus check downweighted this value (ADR 0012): why.</summary>
    public string? Consensus { get; init; }
}

/// <summary>A snapshot's values on the common scale, looked up by evidence tier (ADR 0002 step 5).</summary>
public sealed class BenchmarkBook
{
    public const int FrozenAfterDays = 180;
    public const double DemotionPerGeneration = 0.12, DemotionFloor = 0.55;

    sealed record Entry(BenchmarkRow Row, double Scaled);

    readonly Dictionary<string, Dictionary<string, Entry>> byBenchmark = [];
    readonly Dictionary<string, Dictionary<string, Entry>> byVariant = [];
    readonly Dictionary<string, List<(double Size, Entry E)>> byLine = [];   // key: benchmark + "|" + line
    public IReadOnlyDictionary<string, BenchmarkSource> Sources { get; }
    public IReadOnlyDictionary<string, ScaleFit> Fits { get; }
    public string Date { get; }
    public string ScaleVersion { get; }
    public string? Anchor { get; }
    public IReadOnlyList<string> Unscaled { get; }

    readonly Dictionary<BenchmarkRow, ConsensusVerdict> verdicts = [];
    readonly List<(BenchmarkRow Row, string Dimension, double Value, ConsensusVerdict Verdict)> verdictLog = [];

    /// <summary>The consensus verdicts (ADR 0012): per value that was downweighted or excluded, why.</summary>
    public IReadOnlyDictionary<BenchmarkRow, ConsensusVerdict> Verdicts => verdicts;
    /// <summary>Every verdict with its dimension and the source's value there (explanations, the scenario report).</summary>
    public IReadOnlyList<(BenchmarkRow Row, string Dimension, double Value, ConsensusVerdict Verdict)> VerdictLog => verdictLog;
    /// <summary>Per source: values the consensus check could judge, downweighted, excluded.</summary>
    public IReadOnlyDictionary<string, ConsensusStats> ConsensusBySource { get; private set; } = new Dictionary<string, ConsensusStats>();

    public BenchmarkBook(string date, IEnumerable<BenchmarkSource> sources, IEnumerable<BenchmarkRow> rows, IReadOnlyList<string>? anchors = null,
                         Weights? weights = null)
    {
        Date = date;
        Sources = sources.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => Frozen(g.First(), date));
        // one row per model and benchmark: its best variant counts (efforts and scaffolds are never averaged)
        var best = rows.Where(r => Sources.ContainsKey(r.SourceId) && double.IsFinite(r.Raw) && ModelKey.Normalize(r.Model) != "")
                       .GroupBy(r => (r.Benchmark, Key: ModelKey.Normalize(r.Model)))
                       .Select(g => g.OrderByDescending(r => r.Raw).ThenBy(r => r.Variant, StringComparer.Ordinal).First()).ToList();
        var raw = best.GroupBy(r => r.Benchmark).ToDictionary(g => g.Key,
            g => (IReadOnlyDictionary<string, double>)g.ToDictionary(r => ModelKey.Normalize(r.Model), r => r.Raw));
        anchors ??= BenchmarkCatalog.Anchors;
        Fits = ScaleFitting.Fit(raw, anchors);
        Anchor = anchors.FirstOrDefault(Fits.ContainsKey);
        ScaleVersion = ScaleFitting.VersionOf(date, Anchor);
        Unscaled = [.. raw.Keys.Where(b => !Fits.ContainsKey(b)).OrderBy(b => b, StringComparer.Ordinal)];
        foreach (var r in best)
        {
            if (!Fits.TryGetValue(r.Benchmark, out var fit)) continue;
            var src = Sources[r.SourceId];
            var scaled = fit.Apply(r.Raw);
            if (src.Frozen && src.Cap is { } cap) scaled = Math.Min(scaled, cap);
            var e = new Entry(r, Math.Round(scaled, 2, MidpointRounding.ToEven));
            Add(byBenchmark, r.Benchmark, ModelKey.Normalize(r.Model), e);
            Add(byVariant, r.Benchmark, ModelKey.VariantKey(r.Model), e);
            if (ModelKey.LineKey(r.Model) is { } lk)
            {
                var k = r.Benchmark + "|" + lk.Line;
                if (!byLine.TryGetValue(k, out var l)) byLine[k] = l = [];
                l.Add((lk.Size, e));
            }
        }
        CheckConsensus(weights ?? Weights.Default);
    }

    /// <summary>The cross-source consensus check (ADR 0012): per model and capability dimension, each source's value
    /// (the mean of its benchmarks there) against the other sources'.</summary>
    void CheckConsensus(Weights w)
    {
        var s = w.Consensus;
        var stats = new Dictionary<string, (int C, int D, int E)>();
        if (!s.Enabled) return;
        var generalIds = w.GeneralProfile.Select(g => g.Benchmark).ToHashSet();
        var ownProfiles = w.Profiles.Values.Select(p => p.Select(x => x.Benchmark).Where(b => !generalIds.Contains(b)).ToHashSet()).Where(p => p.Count > 0).ToList();
        var entries = byBenchmark.SelectMany(b => b.Value.Select(m => (Benchmark: b.Key, Model: m.Key, E: m.Value)));
        foreach (var model in entries.GroupBy(x => x.Model))
        {
            var measured = model.Select(x => x.Benchmark).ToHashSet();
            foreach (var dim in model.GroupBy(x => Consensus.DimensionOf(x.Benchmark)))
            {
                var perSource = dim.GroupBy(x => x.E.Row.SourceId).Select(g => (Source: g.Key, Value: g.Average(x => x.E.Scaled), Rows: g.ToList())).ToList();
                if (perSource.Count - 1 < s.MinSources) continue;
                foreach (var me in perSource)
                {
                    var others = perSource.Where(o => o.Source != me.Source).Select(o => (o.Source, o.Value)).ToList();
                    // the only value a use case has: its benchmark is the only one of a use-case profile that measured the model
                    var only = me.Rows.Any(r => ownProfiles.Any(p => p.Contains(r.Benchmark) && p.Count(measured.Contains) == 1));
                    var v = Consensus.Judge(me.Value, others, s, only);
                    var (c, d, x) = stats.GetValueOrDefault(me.Source);
                    stats[me.Source] = (c + 1, d + (v is { Excluded: false } ? 1 : 0), x + (v is { Excluded: true } ? 1 : 0));
                    if (v is null) continue;
                    verdictLog.Add((me.Rows[0].E.Row, dim.Key, Math.Round(me.Value, 1), v));
                    foreach (var r in me.Rows) verdicts[r.E.Row] = v;
                }
            }
        }
        ConsensusBySource = stats.ToDictionary(k => k.Key, k => new ConsensusStats(k.Value.C, k.Value.D, k.Value.E));
    }

    /// <summary>The excluded values of a model (its direct names) with their verdicts, for the explanation.</summary>
    public IReadOnlyList<(BenchmarkRow Row, string Dimension, double Value, ConsensusVerdict Verdict)> ExcludedFor(ModelIdentity id)
        => [.. verdictLog.Where(x => x.Verdict.Excluded && id.DirectKeys.Contains(ModelKey.Normalize(x.Row.Model)))];

    bool Excluded(Entry e) => verdicts.TryGetValue(e.Row, out var v) && v.Excluded;

    static void Add(Dictionary<string, Dictionary<string, Entry>> d, string b, string key, Entry e)
    {
        if (!d.TryGetValue(b, out var m)) d[b] = m = [];
        if (!m.TryGetValue(key, out var old) || old.Scaled < e.Scaled) m[key] = e;
    }

    /// <summary>A source whose newest data is older than FrozenAfterDays counts as frozen (its cap applies).</summary>
    static BenchmarkSource Frozen(BenchmarkSource s, string date)
    {
        if (s.Frozen) return s;
        if (DateTime.TryParse(s.AsOf, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var a)
            && DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            && (d - a).TotalDays > FrozenAfterDays) return s with { Frozen = true };
        return s;
    }

    public bool IsEmpty => byBenchmark.Count == 0;
    public int Rows => byBenchmark.Values.Sum(v => v.Count);
    public IEnumerable<string> Benchmarks => byBenchmark.Keys;

    /// <summary>The value of one benchmark for a model, at the best evidence tier: direct (its own name, the override,
    /// a repository with the same weights), base model (a fine-tune's base), variant (same model, other qualifiers),
    /// same line (another size of the line, within 0.5-2x, interpolated). Vendor-only values weigh at most 0.40;
    /// a frozen source's value loses 12 % per newer generation of the family (floor 0.55).</summary>
    public Evidence? Lookup(string benchmark, ModelIdentity id, int newerGenerations = 0)
    {
        if (!byBenchmark.TryGetValue(benchmark, out var direct)) return null;
        foreach (var k in id.DirectKeys)
            if (direct.TryGetValue(k, out var e) && !Excluded(e)) return Make(benchmark, e, EvidenceTier.Direct, EvidenceTier.DirectWeight, k, newerGenerations);
        foreach (var k in id.BaseKeys)
            if (direct.TryGetValue(k, out var e) && !Excluded(e) && EvidenceTier.WithinRatio(id.ParamsB, ModelKey.SizeOf(e.Row.Model)))
                return Make(benchmark, e, EvidenceTier.BaseModel, EvidenceTier.BaseModelWeight, k, newerGenerations);
        if (byVariant.TryGetValue(benchmark, out var variants))
            foreach (var k in id.DirectKeys.Select(ModelKey.VariantKey).Distinct())
                if (variants.TryGetValue(k, out var e) && !Excluded(e) && EvidenceTier.WithinRatio(id.ParamsB, ModelKey.SizeOf(e.Row.Model)))
                    return Make(benchmark, e, EvidenceTier.Variant, EvidenceTier.VariantWeight, k, newerGenerations);
        foreach (var name in id.DirectKeys)
        {
            if (ModelKey.LineKey(name) is not { } lk || !byLine.TryGetValue(benchmark + "|" + lk.Line, out var line)) continue;
            var near = line.Where(x => !Excluded(x.E) && x.Size / lk.Size is >= EvidenceTier.MinSizeRatio and <= EvidenceTier.MaxSizeRatio).ToList();
            if (near.Count == 0) continue;
            var below = near.Where(x => x.Size <= lk.Size).OrderByDescending(x => x.Size).FirstOrDefault();
            var above = near.Where(x => x.Size >= lk.Size).OrderBy(x => x.Size).FirstOrDefault();
            var nearest = near.OrderBy(x => Math.Abs(Math.Log2(lk.Size / x.Size))).First();
            var scaled = nearest.E.Scaled;
            if (below.E is not null && above.E is not null && above.Size > below.Size)
            {
                var f = (Math.Log2(lk.Size) - Math.Log2(below.Size)) / (Math.Log2(above.Size) - Math.Log2(below.Size));
                scaled = below.E.Scaled + f * (above.E.Scaled - below.E.Scaled);
            }
            var w = EvidenceTier.LineWeight(lk.Size / nearest.Size);
            return Make(benchmark, nearest.E with { Scaled = Math.Round(scaled, 2, MidpointRounding.ToEven) }, EvidenceTier.Line, w, lk.Line, newerGenerations);
        }
        return null;
    }

    Evidence Make(string benchmark, Entry e, string tier, double weight, string matchedAs, int newerGenerations)
    {
        var src = Sources[e.Row.SourceId];
        if ((e.Row.VendorOnly || src.Origin == SourceOrigin.Vendor) && weight > EvidenceTier.VendorWeight) { tier = EvidenceTier.Vendor; weight = EvidenceTier.VendorWeight; }
        // the source's trust (origin weight, or a lower configured one) caps the tier weight
        if (weight > src.Weight) weight = Math.Round(src.Weight, 3, MidpointRounding.ToEven);
        var scaled = e.Scaled;
        if (src.Frozen && newerGenerations > 0)
            scaled = Math.Round(scaled * Math.Max(DemotionFloor, 1 - DemotionPerGeneration * newerGenerations), 2, MidpointRounding.ToEven);
        string? note = null;
        if (verdicts.TryGetValue(e.Row, out var v) && !v.Excluded) { weight = Math.Round(weight * v.Factor, 3, MidpointRounding.ToEven); note = $"value from {src.Name} {v.Reason}"; }
        return new Evidence(benchmark, e.Row, src, scaled, tier, weight, matchedAs) { Consensus = note };
    }
}

/// <summary>The names a catalog entry is looked up by: direct keys (its name, its catalog entry, the override, the
/// repositories with the same weights) and base keys (the bases of a fine-tune), with its parameter count.</summary>
public sealed record ModelIdentity(IReadOnlyList<string> DirectKeys, IReadOnlyList<string> BaseKeys, double? ParamsB)
{
    public static ModelIdentity Of(string name, GalleryModel m)
    {
        var direct = new List<string>();
        var bases = new List<string>();
        void Add(List<string> l, string? s) { var k = ModelKey.Normalize(s); if (k != "" && !direct.Contains(k) && !l.Contains(k)) l.Add(k); }
        foreach (var o in m.Lineage.Where(l => l.Relation == Relation.Override)) Add(direct, o.Repository);
        Add(direct, name);
        Add(direct, m.Name);
        foreach (var l in m.Lineage.Where(l => l.Relation is Relation.Self or Relation.Quantized).OrderByDescending(l => l.Depth)) Add(direct, l.Repository);
        foreach (var l in m.Lineage.Where(l => l.Relation is Relation.Finetune or Relation.Adapter).OrderBy(l => l.Depth)) Add(bases, l.Repository);
        return new ModelIdentity(direct, bases, ModelReading.SizeParams(m.Name, m.Description));
    }
}

/// <summary>The built-in benchmark ids (sources name their results so; ids are independent of the source, two sources
/// of the same benchmark meet), the default use-case profiles (ADR 0002 step 6) and the anchors of the scale. A
/// profile with a single benchmark (with data) is averaged with the general profile.</summary>
public static class BenchmarkCatalog
{
    public const string Eci = "eci", SweBench = "swe_bench_verified", Aider = "aider_polyglot",
        TerminalBench = "terminal_bench", FictionLive = "fiction_live_bench",
        ArenaOverall = "lmarena_overall", ArenaNonEnglish = "lmarena_non_english", ArenaCoding = "lmarena_coding",
        ArenaCreative = "lmarena_creative_writing", ArenaLonger = "lmarena_longer_query",
        Bfcl = "bfcl_overall", LegalBench = "legalbench", LawBench = "lawbench", OpenMedical = "open_medical_llm",
        AaIndex = "aa_intelligence_index", LiveBench = "livebench";

    /// <summary>The anchor of the common scale, in order of preference: Epoch's capabilities index, then LMArena.</summary>
    public static readonly IReadOnlyList<string> Anchors = [Eci, ArenaOverall, AaIndex];

    /// <summary>The id of a benchmark as a result names it: lower case, runs of other characters become '_'
    /// ('SWE-bench Verified' -> 'swe_bench_verified').</summary>
    public static string IdOf(string? name)
        => System.Text.RegularExpressions.Regex.Replace((name ?? "").Trim().ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');

    /// <summary>Per use case the matching benchmarks and their weights (BFCL is stale and weighs half, so does LiveBench:
    /// a copy of a January snapshot through an aggregator); "general" is
    /// the general profile.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> DefaultUseCases() =>
        new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.OrdinalIgnoreCase)
        {
            [Weights.General] = new Dictionary<string, double> { [Eci] = 1.0, [ArenaOverall] = 1.0, [AaIndex] = 1.0, [LiveBench] = 0.5 },
            ["programming"] = new Dictionary<string, double> { [Aider] = 1.0, [SweBench] = 1.0, [TerminalBench] = 1.0, [ArenaCoding] = 0.5 },
            ["data"] = new Dictionary<string, double> { [Bfcl] = 0.5 },
            ["support"] = new Dictionary<string, double> { [Bfcl] = 0.5, [ArenaNonEnglish] = 1.0 },
            ["legal"] = new Dictionary<string, double> { [LegalBench] = 1.0, [LawBench] = 1.0 },
            ["medical"] = new Dictionary<string, double> { [OpenMedical] = 1.0 },
            ["research"] = new Dictionary<string, double> { [Eci] = 1.0, [ArenaOverall] = 1.0, [FictionLive] = 1.0, [ArenaLonger] = 0.5 },
            ["office"] = new Dictionary<string, double> { [Eci] = 1.0, [ArenaOverall] = 1.0, [ArenaNonEnglish] = 1.0 },
            ["creative"] = new Dictionary<string, double> { [ArenaCreative] = 1.0, [ArenaOverall] = 0.5 },
        };
}
