using System.Globalization;
using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiPilot.Domain;

/// <summary>A benchmark source of a snapshot: id, display name, link, license, the date of its data, whether it is
/// frozen (no longer updated) and the cap its values get while frozen (ADR 0002 step 5).</summary>
public sealed record BenchmarkSource(string Id, string Name, string Url, string License, string AsOf, bool Frozen = false, double? Cap = null,
                                     string Origin = SourceOrigin.Independent, double Weight = 1.0, string? Attribution = null,
                                     IReadOnlyList<BenchmarkDef>? Defs = null, string Category = SourceOrigin.BenchmarksCategory);

/// <summary>One benchmark of a source as configured: its id (source id + "." + key), display name, the use cases it
/// speaks for with their weights ("general" = the general profile), its anchor rank (lower = preferred anchor of the
/// common scale) and the link to its page.</summary>
public sealed record BenchmarkDef(string Id, string Name, IReadOnlyDictionary<string, double> UseCases, int? Anchor = null, string? Url = null);

/// <summary>The origin of a source (who produced the values) and the trust it gets by default: independent third-party
/// leaderboards 1.0, community (crowd-submitted) 0.7, vendor (self-reported, model cards) 0.4; curated tables only map
/// names; own measurements are internal signals. A source may lower its weight, never raise it above its origin's.</summary>
public static class SourceOrigin
{
    public const string Independent = "independent", Vendor = "vendor", Community = "community", Curated = "curated", Own = "own";
    public const string BenchmarksCategory = "benchmarks";
    public static readonly IReadOnlyList<string> All = [Independent, Vendor, Community, Curated, Own];

    /// <summary>The default weight of an origin (null: the origin gives no benchmark values).</summary>
    public static double? DefaultWeight(string origin) => origin switch
    {
        Independent => 1.0,
        Community => 0.7,
        Vendor => 0.4,
        Own => 1.0,
        _ => null,
    };

    /// <summary>The weight a source gets: its own (when set and not above the origin's), else the origin's.</summary>
    public static double WeightOf(string origin, double? configured)
    {
        var d = DefaultWeight(origin) ?? 0;
        return configured is { } c && c >= 0 ? Math.Min(c, d) : d;
    }
}

/// <summary>Which benchmarks each use case reads, and the anchors of the scale: from the configured sources, else the
/// built-in defaults (BenchmarkCatalog).</summary>
public sealed record BenchmarkProfiles(
    IReadOnlyList<(string Benchmark, double Weight)> General,
    IReadOnlyDictionary<string, IReadOnlyList<(string Benchmark, double Weight)>> Profiles,
    IReadOnlyList<string> Anchors)
{
    public const string GeneralUseCase = "general";
    public static readonly BenchmarkProfiles Default = new(BenchmarkCatalog.General, BenchmarkCatalog.Profiles, BenchmarkCatalog.Anchors);

    /// <summary>The profiles of the sources' benchmark definitions; sources without definitions keep the defaults.</summary>
    public static BenchmarkProfiles From(IEnumerable<BenchmarkSource> sources)
    {
        var defs = sources.SelectMany(s => s.Defs ?? []).ToList();
        if (defs.Count == 0) return Default;
        var general = new List<(string, double)>();
        var profiles = new Dictionary<string, List<(string, double)>>(StringComparer.Ordinal);
        foreach (var d in defs)
            foreach (var (uc, w) in d.UseCases.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (w <= 0) continue;
                if (uc == GeneralUseCase) general.Add((d.Id, w));
                else
                {
                    if (!profiles.TryGetValue(uc, out var l)) profiles[uc] = l = [];
                    l.Add((d.Id, w));
                }
            }
        var anchors = defs.Where(d => d.Anchor is not null).OrderBy(d => d.Anchor).ThenBy(d => d.Id, StringComparer.Ordinal).Select(d => d.Id).ToList();
        return new(general, profiles.ToDictionary(k => k.Key, k => (IReadOnlyList<(string, double)>)k.Value), anchors.Count > 0 ? anchors : BenchmarkCatalog.Anchors);
    }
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
public sealed record Evidence(string Benchmark, BenchmarkRow Row, BenchmarkSource Source, double Scaled, string Tier, double TierWeight, string MatchedAs);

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
    public BenchmarkProfiles Profiles { get; }

    public BenchmarkBook(string date, IEnumerable<BenchmarkSource> sources, IEnumerable<BenchmarkRow> rows, IReadOnlyList<string>? anchors = null)
    {
        Date = date;
        Sources = sources.GroupBy(s => s.Id).ToDictionary(g => g.Key, g => Frozen(g.First(), date));
        // one row per model and benchmark: its best variant counts (efforts and scaffolds are never averaged)
        var best = rows.Where(r => Sources.ContainsKey(r.SourceId) && double.IsFinite(r.Raw) && ModelKey.Normalize(r.Model) != "")
                       .GroupBy(r => (r.Benchmark, Key: ModelKey.Normalize(r.Model)))
                       .Select(g => g.OrderByDescending(r => r.Raw).ThenBy(r => r.Variant, StringComparer.Ordinal).First()).ToList();
        var raw = best.GroupBy(r => r.Benchmark).ToDictionary(g => g.Key,
            g => (IReadOnlyDictionary<string, double>)g.ToDictionary(r => ModelKey.Normalize(r.Model), r => r.Raw));
        Profiles = BenchmarkProfiles.From(Sources.Values);
        anchors ??= Profiles.Anchors;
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
    }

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
            if (direct.TryGetValue(k, out var e)) return Make(benchmark, e, EvidenceTier.Direct, EvidenceTier.DirectWeight, k, newerGenerations);
        foreach (var k in id.BaseKeys)
            if (direct.TryGetValue(k, out var e) && EvidenceTier.WithinRatio(id.ParamsB, ModelKey.SizeOf(e.Row.Model)))
                return Make(benchmark, e, EvidenceTier.BaseModel, EvidenceTier.BaseModelWeight, k, newerGenerations);
        if (byVariant.TryGetValue(benchmark, out var variants))
            foreach (var k in id.DirectKeys.Select(ModelKey.VariantKey).Distinct())
                if (variants.TryGetValue(k, out var e) && EvidenceTier.WithinRatio(id.ParamsB, ModelKey.SizeOf(e.Row.Model)))
                    return Make(benchmark, e, EvidenceTier.Variant, EvidenceTier.VariantWeight, k, newerGenerations);
        foreach (var name in id.DirectKeys)
        {
            if (ModelKey.LineKey(name) is not { } lk || !byLine.TryGetValue(benchmark + "|" + lk.Line, out var line)) continue;
            var near = line.Where(x => x.Size / lk.Size is >= EvidenceTier.MinSizeRatio and <= EvidenceTier.MaxSizeRatio).ToList();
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
        return new Evidence(benchmark, e.Row, src, scaled, tier, weight, matchedAs);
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

/// <summary>Which benchmarks each use case reads (ADR 0002 step 6) and the anchor of the scale. A profile with a
/// single benchmark (with data) is averaged with the general profile.</summary>
public static class BenchmarkCatalog
{
    public const string Eci = "epoch.eci", SweBench = "epoch.swe_bench_verified", Aider = "epoch.aider_polyglot",
        TerminalBench = "epoch.terminalbench", FictionLive = "epoch.fictionlivebench",
        ArenaOverall = "lmarena.overall", ArenaNonEnglish = "lmarena.non_english", ArenaCoding = "lmarena.coding",
        ArenaCreative = "lmarena.creative_writing", ArenaLonger = "lmarena.longer_query",
        Bfcl = "bfcl.overall", LegalBench = "legalbench.overall", LawBench = "lawbench.overall", OpenMedical = "openmedical.overall",
        AaIndex = "artificialanalysis.intelligence";

    /// <summary>The anchor of the common scale, in order of preference: Epoch's capabilities index, then LMArena.</summary>
    public static readonly IReadOnlyList<string> Anchors = [Eci, ArenaOverall, AaIndex];

    public static readonly IReadOnlyList<(string Benchmark, double Weight)> General = [(Eci, 1.0), (ArenaOverall, 1.0), (AaIndex, 1.0)];

    /// <summary>Per use case the matching benchmarks and their weights; BFCL is stale and weighs half.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<(string Benchmark, double Weight)>> Profiles =
        new Dictionary<string, IReadOnlyList<(string, double)>>
        {
            ["programming"] = [(Aider, 1.0), (SweBench, 1.0), (TerminalBench, 1.0), (ArenaCoding, 0.5)],
            ["data"] = [(Bfcl, 0.5)],
            ["support"] = [(Bfcl, 0.5), (ArenaNonEnglish, 1.0)],
            ["legal"] = [(LegalBench, 1.0), (LawBench, 1.0)],
            ["medical"] = [(OpenMedical, 1.0)],
            ["research"] = [(Eci, 1.0), (ArenaOverall, 1.0), (FictionLive, 1.0), (ArenaLonger, 0.5)],
            ["office"] = [(Eci, 1.0), (ArenaOverall, 1.0), (ArenaNonEnglish, 1.0)],
            ["creative"] = [(ArenaCreative, 1.0), (ArenaOverall, 0.5)],
        };
}
