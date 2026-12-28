using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>A candidate for the main or the fallback model, with its score and the hard filters it passed.</summary>
public sealed record Candidate(
    string Name, string Gallery, double ParamsB, double? SizeGb, IReadOnlyList<string> Abilities, double Fit,
    bool Installed, bool FitAssumed, string Tier, int Card, string Note, string Family, IReadOnlyList<int>? Version,
    ScoreCard Score, IReadOnlyList<Coded> Filters)
{
    public double Strength => Score.Final;
    public double? Margin { get; init; }
    public Placement? Placement { get; init; }
    public double? ActiveB { get; init; }
    public double? TokS { get; init; }
    public string SpeedConfidence { get; init; } = Domain.SpeedConfidence.Estimated;
    public string? FitBand { get; init; }
    public int? Context { get; init; }
    public string? ToolProbe { get; init; }
    public string? ReleaseDate { get; init; }
    /// <summary>The model shows (has, any origin) at least one ability the selected use cases weigh besides chat; a
    /// model that shows none ranks below the others unless a benchmark knows it (unknown is not unfit, but it is no
    /// fit either).</summary>
    public bool ShowsUseCase { get; init; } = true;
    /// <summary>The fallback fits only with the main model unloaded: switching to it pauses the main model (ADR 0016).</summary>
    public bool UnloadsMain { get; init; }
    /// <summary>The context the memory accounting loaded the model with (null: the model's own default).</summary>
    public int? LoadContext { get; init; }
    /// <summary>The KV cache type: f16, or q8_0 when that made a tight model fit (ADR 0016).</summary>
    public string KvCache { get; init; } = Memory.KvF16;
    /// <summary>A smaller context or the q8_0 KV cache was needed to fit.</summary>
    public bool LoadReduced { get; init; }
    /// <summary>The speed under the expected parallel requests (ADR 0017); `TokS` is then the per-user speed.</summary>
    public LoadSpeed? Load { get; init; }
}

/// <summary>The runtime's settings the plan reads (read-only).</summary>
public sealed record RuntimeSettings(bool SingleBackend = false, int? MaxActiveBackends = null);

/// <summary>What runs now: the platform's default (main) model and the routed chain's fallback.</summary>
public sealed record ActiveSetup(string? Main, string? Fallback);

/// <summary>The proposal: main + fallback, or what is missing and why; the running models' candidates for the
/// explanation; the memory graphic.</summary>
public sealed record Plan(Candidate? Main, Candidate? Fallback, IReadOnlyList<string> Notes, double FallbackBudgetGb,
                          Candidate? RunningMain, Candidate? RunningFallback, IReadOnlyList<MemoryRow> Memory, bool BenchmarkMode)
{
    /// <summary>The choices of a close call for the main model (ADR 0016); empty when the decision is clear.</summary>
    public IReadOnlyList<Variant> Variants { get; init; } = [];
    public bool CloseCall => Variants.Count > 1;
    /// <summary>Candidates a filter dropped with its coded reason (`slower_than_less_ram_alternative`, ADR 0016).</summary>
    public IReadOnlyList<Coded> Filtered { get; init; } = [];
    /// <summary>The machine the plan was made for: the resource limits and the placement applied (ADR 0016).</summary>
    public MachineTier? Effective { get; init; }
}

/// <summary>The input of a plan.</summary>
public sealed record PlanInput(
    IReadOnlyList<string> UseCases, IReadOnlyList<GalleryModel> Gallery, IReadOnlyList<GalleryModel> Installed, MachineTier Tier,
    IReadOnlyList<string>? Exclude = null, IReadOnlyList<string>? OnDisk = null, ActiveSetup? Active = null,
    IReadOnlyDictionary<string, ModelConfig>? Configs = null, RuntimeSettings? Settings = null, IReadOnlyList<Rating>? Ratings = null,
    BenchmarkBook? Book = null, IReadOnlyDictionary<string, RunStats>? RunStats = null, string? Today = null,
    IReadOnlyDictionary<string, string>? ToolProbes = null, Weights? Weights = null)
{
    public Weights W => Weights ?? Domain.Weights.Default;
    /// <summary>Where the main model may sit (ADR 0016).</summary>
    public PlacementMode Placement { get; init; } = PlacementMode.Auto;
    /// <summary>The most GPU memory and RAM the models may take (null = all).</summary>
    public ResourceLimits? Limits { get; init; }
    /// <summary>The expected parallel requests (ADR 0017); 1 = single stream.</summary>
    public int Concurrency { get; init; } = 1;
    /// <summary>How many ranked proposals the caller asks for (ADR 0018, 1-10); null or 1: variants only on a close call.</summary>
    public int? Proposals { get; init; }
    /// <summary>The machine within the limits, for the placement.</summary>
    public MachineTier EffectiveTier => Tier.Within(Limits).For(Placement);
}

/// <summary>The selection rules (ADR 0002 steps 2-4 and 9): hard filters (positively unfit, too small a context, does
/// not fit the memory, below 5 tok/s, rated "not good" for these use cases), the score ranks, a Pareto filter drops
/// what another candidate beats on quality, speed and memory together, the running model stays unless another is
/// stronger by SwitchMargin (GoodMargin more when the admin rated it "good"); a difference that rests only on estimates
/// while benchmark data exists never switches away from a running model on its own.</summary>
public static class Selection
{
    public const double SwitchMargin = 1.0 * Scoring.Scale;    // 10 points: a full quality tier, 4x the parameters, or a third more of the abilities
    public const double GoodMargin = 1.0 * Scoring.Scale;
    public const int FallbackMinParams = 30;
    public const double MinTokS = Memory.MinTokS;
    public const int FallbackMinContext = Memory.FallbackMinContext;
    public const int MainMinContext = 8192;
    public const double UnknownToolsPenalty = 0.5 * Scoring.Scale;
    static readonly Regex Moe = new(@"mixture[- ]of[- ]experts", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static double R1(double v) => Math.Round(v, 1, MidpointRounding.ToEven);
    static double R2(double v) => Math.Round(v, 2, MidpointRounding.ToEven);

    /// <summary>How well a model's abilities cover the selected use cases (0..1); without a selection 1.</summary>
    public static double FitShare(IReadOnlySet<string> has, IReadOnlyCollection<string> cats)
    {
        if (cats.Count == 0) return 1.0;
        var want = UseCaseCatalog.AbilitiesFor(cats).Where(a => a != UseCaseCatalog.General).ToHashSet();
        if (want.Count == 0) return has.Contains(UseCaseCatalog.General) ? 1.0 : 0.0;
        return Math.Round((double)has.Count(want.Contains) / want.Count, 3, MidpointRounding.ToEven);
    }

    /// <summary>The candidate to propose: the best, unless `base` is within `margin` of it, or the gain rests only on
    /// estimates while benchmark data exists. -> (chosen, kept, keptBecauseEstimateOnly).</summary>
    public static (Candidate? Chosen, bool Kept, bool EstimateOnly) KeepOrSwitch(IReadOnlyList<Candidate> cands, Candidate? @base, double margin, bool benchmarkMode)
    {
        if (cands.Count == 0) return (null, false, false);
        var best = cands[0];
        if (@base is null || @base.Name == best.Name) return (best, false, false);
        if (best.Strength - @base.Strength < margin) return (@base, true, false);
        if (benchmarkMode && best.Score.EstimateOnly && @base.Score.EstimateOnly) return (@base, true, true);
        return (best with { Margin = R2(best.Strength - @base.Strength) }, false, false);
    }

    /// <summary>True when `y` beats `x` on quality, speed and memory together (all three known, one strictly).</summary>
    public static bool Dominates(Candidate y, Candidate x)
    {
        if (y.TokS is not { } ys || x.TokS is not { } xs || y.SizeGb is not { } yg || x.SizeGb is not { } xg) return false;
        return y.Strength >= x.Strength && ys >= xs && yg <= xg && (y.Strength > x.Strength || ys > xs || yg < xg);
    }

    /// <summary>The Pareto filter (step 9): drops candidates another one dominates; installed and trusted (running)
    /// models stay, keep-or-switch decides about them.</summary>
    public static IReadOnlyList<Candidate> Pareto(IReadOnlyList<Candidate> cands)
        => [.. cands.Where(x => x.Installed || x.FitAssumed || !cands.Any(y => !ReferenceEquals(x, y) && Dominates(y, x)))];

    /// <summary>The estimated decode speed of a catalog entry on this machine (ADR 0013): its shape, the quantization,
    /// the KV cache of a working chat and the backend.</summary>
    public static double? EstimateSpeed(GalleryModel m, ModelShape shape, Placement? pl, MachineTier t, ModelConfig? cfg = null)
    {
        var kv = Memory.KvGb(Memory.KvReadContext, m.Architecture, shape.ActiveB, cfg?.KvBytes ?? Memory.KvBytesF16);
        return Memory.TokensPerSecond(shape, pl, t, Quantization.Of(m).BytesPerParam, kv, cfg?.Backend);
    }

    /// <summary>The main candidate's speed under the expected parallel requests (ADR 0017): the KV cache per sequence at
    /// the loaded context, the room the fit leaves for more sequences, the batched throughput.</summary>
    static LoadSpeed LoadOf(GalleryModel m, ModelShape shape, Placement? pl, MachineTier t, ScoringContext ctx, ModelConfig? cfg, double? single,
                            Memory.MainFitResult fit)
    {
        var kvBytes = cfg?.KvBytes ?? Memory.KvBytesF16;
        var maxConc = Memory.Slots(m, cfg, fit, shape.ActiveB);
        if (ctx.Concurrency <= 1) return new LoadSpeed(1, single, single, single, maxConc, LoadSpeed.Single);
        var kvRead = Memory.KvGb(Memory.KvReadContext, m.Architecture, shape.ActiveB, kvBytes);
        return Throughput.Under(ctx.Concurrency, single, EstimateSpeed(m, shape, pl, t, cfg), shape, m.Architecture, pl, t,
                                Quantization.Of(m).BytesPerParam, kvRead, cfg?.Backend, maxConc, t.GpuTflops);
    }

    static (double? TokS, string Confidence) Speed(GalleryModel m, string name, ModelShape shape, Placement? pl, MachineTier t, ScoringContext ctx, ModelConfig? cfg = null)
    {
        var est = EstimateSpeed(m, shape, pl, t, cfg);
        RunStats? rs = null;
        ctx.RunStats?.TryGetValue(name, out rs);
        return Memory.JudgedSpeed(est, rs?.TokS, ctx.RatioFor(shape.Kind));
    }

    /// <summary>Main model candidates, best first.</summary>
    public static IReadOnlyList<Candidate> Rank(IReadOnlyList<string> cats, IReadOnlyList<GalleryModel> gallery, MachineTier t,
        ScoringContext? ctx = null, IReadOnlyList<string>? exclude = null, IReadOnlyList<string>? onDisk = null, string? active = null,
        IReadOnlyDictionary<string, ModelConfig>? configs = null, IReadOnlyList<string>? trusted = null, IReadOnlyList<string>? avoid = null,
        PlacementMode placement = PlacementMode.Auto, List<Coded>? dropped = null)
    {
        ctx ??= ScoringContext.Heuristic(cats);
        if (placement == PlacementMode.Gpu && t.Gpus == 0) return [];      // fully on the GPU: a machine without one has no candidate
        exclude ??= []; avoid ??= []; trusted ??= [];
        var have = (onDisk ?? []).Where(n => !string.IsNullOrEmpty(n)).ToList();
        var outp = new List<Candidate>();
        var tooFewSlots = new List<Candidate>();            // cannot hold the expected parallel requests (ADR 0017)
        var seen = new HashSet<string>();
        foreach (var m in gallery)
        {
            var gname = m.Name ?? "";
            if (gname == "" || exclude.Contains(gname) || ModelReading.SpeechOnly(gname, m.Description)) continue;
            var variants = have.Where(h => ModelReading.SameModel(gname, h)).ToList();
            var name = active is not null && variants.Contains(active) ? active : variants.Contains(gname) ? gname : variants.FirstOrDefault() ?? gname;
            if (seen.Contains(name) || exclude.Contains(name) || avoid.Any(a => ModelReading.SameModel(name, a) || ModelReading.SameModel(gname, a))) continue;
            var cfg = configs is not null && configs.TryGetValue(name, out var c) ? c : null;
            var rk = ctx.W.Ranking;
            var fit = Memory.MainFit(m, t, cfg, rk.MainMayUseRam && placement != PlacementMode.Gpu, rk.MinContextTokens, rk.KvCacheQ8);
            var (size, ok) = (fit.Gb, fit.Fits);
            if (!ok) continue;
            // a download whose size nothing tells cannot be shown to fit: never proposed (the scenario comparison found
            // trillion-parameter models proposed for 8 GB GPUs); an installed one is on disk, the runtime knows it
            if (size is null && !m.Installed && variants.Count == 0) continue;
            if (ModelReading.UnfitReason(m) != "" || Lineage.IsMerge(m.Lineage)) continue;   // positively unfit: a hard filter
            var ctxLen = ModelReading.ContextLength(m) ?? m.ConfigContext;
            if (ctxLen is { } cl && cl < MainMinContext) continue;
            var caps = Scoring.CapabilitiesOf(name, m, ctx);
            var share = Capabilities.Fit(caps, cats, ctx.W);
            var assumed = trusted.Contains(name) && ModelReading.AbilitiesUnknown(m);
            if (assumed) share = 1.0;                                     // the model that runs: unknown is not unfit
            var p = ModelReading.SizeParams(gname) ?? 0;
            var shape = Shapes.Of(m, p > 0 ? p : null, gname);
            double? activeB = shape.ActiveB;
            // too few parallel slots for the expected requests: a smaller KV cache or context per request first (ADR 0017)
            if (ctx.Concurrency > 1 && Memory.Slots(m, fit.KvCache == Memory.KvQ8 ? (cfg ?? new ModelConfig()) with { KvBytes = Memory.KvBytesQ8 } : cfg, fit, activeB) is { } s0
                && s0 < ctx.Concurrency && Memory.SlotFit(m, t, cfg, fit, ctx.Concurrency, activeB, rk.MinContextTokens, rk.KvCacheQ8) is { } more)
                (fit, size) = (more, more.Gb);
            var pl = fit.Placement ?? Memory.Place(size, t);
            var loadCfg = fit.KvCache == Memory.KvQ8 ? (cfg ?? new ModelConfig()) with { KvBytes = Memory.KvBytesQ8 } : cfg;
            var (tokS, conf) = Speed(m, name, shape, pl, t, ctx, loadCfg);
            var load = LoadOf(m, shape, pl, t, ctx, loadCfg, tokS, fit);
            if (ctx.Concurrency > 1) tokS = load.PerUserTokS;        // judged by the speed each user sees under load (ADR 0017)
            if (tokS is { } ts && ts < ctx.W.Ranking.MinTokPerSec && name != active) continue; // too slow to answer (the running one stays judged)
            if (fit.Spills && tokS is null && name != active) continue;                         // RAM spill needs a known speed (ADR 0016)
            seen.Add(name);
            var (fam, ver) = ModelReading.Generation(gname);
            var (card, note) = ModelReading.QualityScore(m);
            var tier = ModelReading.QualityTier(m);
            var score = Scoring.Score(name, m, Scoring.Estimate(share, tier, p, card), ctx, fit.Spills ? rk.RamSpillPenalty : 0, tokS, p, caps);
            var filters = new List<Coded>
            {
                Coded.Of("memory", ("need_gb", size), ("budget_gb", R1(fit.BudgetGb))),
                Coded.Of("not_unfit"),
                Coded.Of("not_rated_bad"),
            };
            if (tokS is not null) filters.Add(Coded.Of("speed", ("tok_s", tokS), ("min", ctx.W.Ranking.MinTokPerSec)));
            if (fit.Spills && pl is not null)
                filters.Add(Coded.Of("memory_split", ("gpu_gb", pl.GpuGb), ("ram_gb", pl.RamGb), ("experts_in_ram", shape.IsMoe), ("tok_s", tokS)));
            if (fit.Reduced) filters.Add(Coded.Of("load_settings", ("context", fit.Context), ("kv_cache", fit.KvCache)));
            var cand = new Candidate(name, gname, p, size, ModelReading.Sorted(caps.Where(c => c.Value.Value == CapabilityValue.Has).Select(c => c.Key)), share, m.Installed || variants.Count > 0, assumed,
                                   tier, card, note, fam, ver, score, filters)
            {
                ActiveB = activeB, TokS = tokS, SpeedConfidence = conf, Context = ctxLen, ReleaseDate = m.ReleaseDate,
                ShowsUseCase = assumed || Capabilities.Shows(caps, cats, ctx.W),
                FitBand = size is { } sg ? Domain.FitBand.Of(sg, fit.BudgetGb) : null,
                Placement = pl, LoadContext = fit.Context, KvCache = fit.KvCache, LoadReduced = fit.Reduced, Load = load,
            };
            if (ctx.Concurrency > 1 && load.MaxConcurrency is { } mc && mc < ctx.Concurrency) tooFewSlots.Add(cand);
            else outp.Add(cand);
        }
        // a model that cannot hold the expected parallel requests at once cannot serve the load (ADR 0017); when none can,
        // the one with the most room is taken and the plan says so
        foreach (var x in tooFewSlots)
            dropped?.Add(Coded.Of("too_few_parallel_slots", ("model", x.Name), ("max_concurrency", x.Load!.MaxConcurrency), ("concurrency", ctx.Concurrency)));
        if (outp.Count == 0 && tooFewSlots.Count > 0)
        {
            var most = tooFewSlots.OrderByDescending(x => x.Load!.MaxConcurrency).ThenByDescending(x => x.Strength).ThenBy(x => x.Name, StringComparer.Ordinal).First();
            dropped?.RemoveAll(c => c.Code == "too_few_parallel_slots" && Equals(c["model"], most.Name));
            dropped?.Add(Coded.Of("no_candidate_for_concurrency", ("model", most.Name), ("max_concurrency", most.Load!.MaxConcurrency), ("concurrency", ctx.Concurrency)));
            outp.Add(most);
        }
        outp = SpeedFloor(outp, t, ctx.W.Ranking.MinSpeedVsLessRamPercent, active, dropped, "main");
        // a RAM spill must buy a clear quality gain (ADR 0016): a spilling model stays only when no model fully on the GPU
        // (or in RAM on a CPU machine) is within the switch margin of it
        var mainStays = outp.Where(x => x.Placement is not { RamGb: > 0 } || t.Gpus == 0).ToList();
        outp = [.. outp.Where(x => t.Gpus == 0 || x.Placement is not { RamGb: > 0 } || x.Name == active
                                   || !mainStays.Any(y => y.Strength >= x.Strength - ctx.W.Ranking.SwitchMargin))];
        // a model that shows nothing, or none of the use cases' abilities, ranks below the others - unless a benchmark
        // knows it (the catalog's strongest models often carry no tags at all); ties: the newer generation, then installed
        return [.. Pareto(outp).OrderBy(x => x.Tier == "plain" && x.Score.EstimateOnly)
                       .ThenBy(x => cats.Count > 0 && !x.ShowsUseCase && x.Score.EstimateOnly)
                       .ThenByDescending(x => x.Strength).ThenBy(x => x.Placement?.RamGb > 0)        // equal quality: fully on the GPU wins
                       .ThenByDescending(x => ModelReading.VersionNumber(x.Version))
                       .ThenByDescending(x => x.Installed).ThenBy(x => x.Name, StringComparer.Ordinal)];
    }

    /// <summary>The fallback model: larger than the main model, may take GPU plus RAM, known active parameters, shows
    /// an ability, a context of at least 64k (loaded with the agent workload's context), at least 5 tok/s, tool calls
    /// not broken (probe). It must beat the main model on quality - by at least Weights:Ranking:FallbackQualityGap
    /// (default 0: strictly better), even when that makes it slower (operator decision 26.12.2026, ADR 0018) - unless
    /// it is the running fallback. With benchmark data on both sides it must also score higher than the main model
    /// (ADR 0009). The running one stays without a clear gain.</summary>
    public static (Candidate? Chosen, bool EstimateOnlyKept) FallbackOf(IReadOnlyList<string> cats, IReadOnlyList<GalleryModel> installed, MachineTier t, string? main,
        ScoringContext? ctx = null, IReadOnlyList<string>? exclude = null, IReadOnlyList<GalleryModel>? gallery = null, double mainGb = 0,
        double mainParams = 0, string? active = null, double mainRamGb = 0, IReadOnlyList<string>? avoid = null, double? margin = null,
        IReadOnlyList<string>? cloudModels = null, Candidate? mainCandidate = null, List<Coded>? dropped = null)
    {
        ctx ??= ScoringContext.Heuristic(cats);
        exclude ??= []; avoid ??= []; cloudModels ??= [];
        var rk = ctx.W.Ranking;
        var budget = Memory.FallbackBudget(t, mainGb, mainRamGb);      // next to the main model
        var whole = Memory.FallbackBudget(t);                           // the whole GPU and RAM, the main model unloaded (ADR 0016)
        var context = Memory.FallbackContext();
        var seen = new HashSet<string>();
        var cands = new List<Candidate>();
        var pool = installed.Select(m => m with { Installed = true }).Concat((gallery ?? []).Select(m => m with { Installed = false }));
        var toolCases = cats.Any(UseCaseCatalog.ToolCases.Contains);
        foreach (var m in pool)
        {
            var name = m.Name ?? "";
            if (name == "" || seen.Contains(name) || name == main || exclude.Contains(name) || cloudModels.Contains(name)
                || ModelReading.SpeechOnly(name, m.Description) || avoid.Any(a => ModelReading.SameModel(name, a))) continue;
            seen.Add(name);
            var probe = ctx.ToolProbes is not null && ctx.ToolProbes.TryGetValue(name, out var pr) ? pr : null;
            if (probe == ToolProbe.Broken) continue;                  // the fallback serves an agent: broken tool calls exclude it
            var trusted = !string.IsNullOrEmpty(active) && ModelReading.SameModel(name, active) && ModelReading.AbilitiesUnknown(m);
            var desc = m.Description ?? "";
            var p = ModelReading.SizeParams(name, desc);
            if (p is null || p < FallbackMinParams || (mainParams > 0 && p <= mainParams)) continue;
            var shape = Shapes.Of(m, p, name);
            if (shape.ActiveB is not { } activeB || (!shape.IsMoe && Moe.IsMatch(desc) && m.Architecture?.Experts is null))
                continue;                                            // a MoE that does not say how many are active
            var (q, note) = ModelReading.FallbackQuality(m);
            if (q < 0 && !trusted) continue;                         // nothing shows: large but possibly weak
            if (Lineage.IsMerge(m.Lineage)) continue;
            var caps = Scoring.CapabilitiesOf(name, m, ctx);
            bool Shows(string a) => caps.TryGetValue(a, out var e) && e.Value == CapabilityValue.Has;
            var noTools = toolCases && !Shows("code") && !Shows("tools") && !trusted && probe != ToolProbe.Ok;
            var ctxLen = ModelReading.ContextLength(m) ?? m.ConfigContext;
            if (ctxLen is { } cl && cl < FallbackMinContext) continue;
            var need = Memory.Footprint(m, null, null, context);
            if (need is null || need == 0) continue;
            // the backend's host RAM (ADR 0016) comes out of the RAM the fallback may take, beside or instead of the main model
            var oh = t.RamOverheadFor(m, null);
            var ramBeside = Math.Max(0, t.RamUseGb - mainRamGb) - oh.Gb;
            var ramWhole = t.RamUseGb - oh.Gb;
            // next to the main model first; else, when allowed, with the main model unloaded: the whole GPU first, the
            // rest in RAM (a MoE's routed experts first), and the speed from that placement
            var alongside = ramBeside >= 0 && need <= budget - oh.Gb;
            if (!alongside && (!rk.FallbackMayUnloadMain || ramWhole < 0 || need > whole - oh.Gb)) continue;
            var pl = (alongside ? Memory.Place(need, t, mainGb) : Memory.Place(need, t))! with { RamOverheadGb = oh.Gb, RamOverheadSource = oh.Source };
            var (speed, conf) = Speed(m, name, shape, pl, t, ctx);
            if (speed is null || speed < ctx.W.Ranking.MinTokPerSec) continue;
            var share = trusted ? 1.0 : Capabilities.Fit(caps, cats, ctx.W);
            var tier = ModelReading.QualityTier(m);
            var penalty = (noTools ? ctx.W.Signals.UnknownToolsPenalty : 0) + (toolCases && probe == ToolProbe.Flaky ? ctx.W.Signals.FlakyToolPenalty : 0)
                          + (alongside ? 0 : rk.FallbackUnloadPenalty);
            var score = Scoring.Score(name, m, Scoring.Estimate(share, tier, p.Value, q), ctx, penalty, speed, p, caps);
            var (fam, ver) = ModelReading.Generation(name);
            var filters = new List<Coded>
            {
                Coded.Of("memory", ("need_gb", need), ("budget_gb", alongside ? budget : whole)),
                Coded.Of("speed", ("tok_s", speed), ("min", ctx.W.Ranking.MinTokPerSec)),
                Coded.Of("not_unfit"),
                Coded.Of("not_rated_bad"),
            };
            var cand = new Candidate(name, name, p.Value, need, ModelReading.Sorted(caps.Where(c => c.Value.Value == CapabilityValue.Has).Select(c => c.Key)), share, m.Installed, trusted, tier, q, note, fam, ver, score, filters)
            {
                ActiveB = activeB, Placement = pl, TokS = speed, SpeedConfidence = conf, Context = ctxLen, ToolProbe = probe,
                ReleaseDate = m.ReleaseDate, FitBand = Domain.FitBand.Of(need.Value, alongside ? budget : whole), UnloadsMain = !alongside,
                LoadContext = context,
            };
            if (!alongside) filters.Add(Coded.Of("fallback_unloads_main", ("gpu_gb", pl!.GpuGb), ("ram_gb", pl.RamGb)));
            // never dominated by the main model (stronger, faster and smaller: the fallback would add nothing); measured on
            // both sides it must also be the stronger model (scenario comparison, ADR 0009)
            if (mainCandidate is not null && (Dominates(mainCandidate, cand)
                || (!mainCandidate.Score.EstimateOnly && !cand.Score.EstimateOnly && cand.Strength <= mainCandidate.Strength))) continue;
            // the fallback must beat the main model on quality, even when that makes it slower (ADR 0018); the
            // running fallback stays judged by keep-or-switch - but only while nothing measures it to be weaker:
            // with benchmark data on both sides the measured quality decides (ADR 0009)
            var measured = mainCandidate is not null && !mainCandidate.Score.EstimateOnly && !cand.Score.EstimateOnly;
            if (mainCandidate is not null && (!trusted || measured)
                && Variants.Quality(cand) < Variants.Quality(mainCandidate) + rk.FallbackQualityGap)
            {
                dropped?.Add(Coded.Of("fallback_not_better_than_main", ("model", cand.Name),
                                      ("from", Math.Round(Variants.Quality(mainCandidate), 1, MidpointRounding.ToEven)),
                                      ("to", Math.Round(Variants.Quality(cand), 1, MidpointRounding.ToEven)),
                                      ("gap", rk.FallbackQualityGap)));
                continue;
            }
            cands.Add(cand);
        }
        cands = SpeedFloor(cands, t, rk.MinSpeedVsLessRamPercent, active, dropped, "fallback");
        var sorted = Pareto(cands).OrderByDescending(x => x.Strength).ThenBy(x => x.ActiveB).ThenByDescending(x => x.Installed)
                                  .ThenBy(x => x.Name, StringComparer.Ordinal).ToList();
        var @base = sorted.FirstOrDefault(c => ModelReading.SameModel(c.Name, active)) ?? sorted.FirstOrDefault(c => c.Installed);
        var (chosen, _, estimateOnly) = KeepOrSwitch(sorted, @base, margin ?? ctx.W.Ranking.SwitchMargin, ctx.BenchmarkMode);
        return (chosen, estimateOnly);
    }

    /// <summary>The relative speed floor (ADR 0016): on a machine with a GPU a candidate that puts part of itself in RAM must
    /// reach `percent` of the decode speed of the best candidate (by strength) that needs less or no RAM; the running model
    /// stays judged. Dropped ones are reported with both speeds.</summary>
    public static List<Candidate> SpeedFloor(List<Candidate> cs, MachineTier t, double percent, string? active = null, List<Coded>? dropped = null, string role = "main")
    {
        if (t.Gpus == 0 || percent <= 0) return cs;
        var keep = new List<Candidate>();
        foreach (var x in cs)
        {
            var ram = x.Placement?.RamGb ?? 0;
            var y = ram <= 0 || x.TokS is null || ModelReading.SameModel(x.Name, active) ? null
                : cs.Where(o => (o.Placement?.RamGb ?? 0) < ram && o.TokS is not null).OrderByDescending(o => o.Strength).FirstOrDefault();
            if (y is null || x.TokS >= y.TokS!.Value * percent / 100) { keep.Add(x); continue; }
            dropped?.Add(Coded.Of("slower_than_less_ram_alternative", ("model", x.Name), ("role", role), ("tok_s", x.TokS), ("alternative", y.Name),
                                  ("alternative_tok_s", y.TokS), ("percent", R1(100 * x.TokS!.Value / y.TokS!.Value)), ("min_percent", percent)));
        }
        return keep;
    }

    public static string? ParallelNote(RuntimeSettings? s) => s is not null && (s.SingleBackend || s.MaxActiveBackends == 1) ? "no_parallel" : null;

    /// <summary>The versions per family in the catalog (lineage demotion of frozen sources).</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<double>> FamilyVersions(IEnumerable<GalleryModel> models)
        => models.Select(m => ModelReading.Generation(m.Name)).Where(g => g.Family != "" && g.Version is not null)
                 .GroupBy(g => g.Family).ToDictionary(g => g.Key, g => (IReadOnlyList<double>)[.. g.Select(x => ModelReading.VersionNumber(x.Version)).Distinct()]);

    /// <summary>The calibration ratio from the models that have a measured speed: measured / estimated with the model
    /// alone on this machine.</summary>
    public static double? SpeedRatio(PlanInput i) => Memory.CalibrationRatio(SpeedPairs(i).Select(x => (x.Measured, x.Estimated)));

    /// <summary>Calibration ratios per architecture kind (ADR 0013): a dense measurement says little about a MoE's routing
    /// and expert reads, so every kind with own measurements gets its own ratio.</summary>
    public static IReadOnlyDictionary<string, double> SpeedRatios(PlanInput i)
        => SpeedPairs(i).GroupBy(x => x.Kind)
                        .Select(g => (g.Key, Ratio: Memory.CalibrationRatio(g.Select(x => (x.Measured, x.Estimated)))))
                        .Where(x => x.Ratio is not null).ToDictionary(x => x.Key, x => x.Ratio!.Value);

    static IEnumerable<(string Kind, double Measured, double Estimated)> SpeedPairs(PlanInput i)
    {
        if (i.RunStats is null) yield break;
        foreach (var (name, rs) in i.RunStats)
        {
            if (rs.TokS is not > 0) continue;
            var m = i.Installed.Concat(i.Gallery).FirstOrDefault(x => x.Name == name && (x.Tags.Count > 0 || x.Description != ""))
                    ?? i.Gallery.FirstOrDefault(x => ModelReading.SameModel(x.Name, name));
            if (m is null) continue;
            var shape = Shapes.Of(m, ModelReading.SizeParams(m.Name, m.Description));
            var cfg = i.Configs is not null && i.Configs.TryGetValue(name, out var c) ? c : null;
            var est = EstimateSpeed(m, shape, Memory.Place(Memory.Footprint(m, cfg, i.Tier), i.Tier), i.Tier, cfg);
            if (est is > 0) yield return (shape.Kind, rs.TokS.Value, est.Value);
        }
    }

    /// <summary>The proposal for the selected use cases.</summary>
    public static Plan Propose(PlanInput i, IReadOnlyList<string>? cloudModels = null)
    {
        var cats = i.UseCases;
        var t = i.EffectiveTier;
        var notes = new List<string>();
        var active = i.Active ?? new ActiveSetup(null, null);
        var v = Ratings.For(i.W.Signals.RatingVeto ? i.Ratings : (i.Ratings ?? []).Where(r => r.Verdict != "bad").ToList(), cats);
        var rk = i.W.Ranking;
        var ctx = new ScoringContext(cats, i.Book, i.RunStats, i.Today, FamilyVersions(i.Gallery.Concat(i.Installed)), SpeedRatio(i), i.ToolProbes, i.W) { SpeedRatios = SpeedRatios(i), Concurrency = Math.Max(1, i.Concurrency) };
        var onDisk = i.OnDisk is { Count: > 0 } ? i.OnDisk : [.. i.Installed.Select(m => m.Name).Where(n => !string.IsNullOrEmpty(n))];
        var am = active.Main;
        // without a catalog the installed models are the catalog (unknown is not unfit)
        var catalog = i.Gallery.Count > 0 ? i.Gallery : i.Installed;
        var dropped = new List<Coded>();
        var cands = Rank(cats, catalog, t, ctx, i.Exclude, onDisk, am, i.Configs, am is null ? [] : [am], v["main"].Bad, i.Placement, dropped);
        var fits = cands.Where(c => c.ShowsUseCase || cats.Count == 0 || !c.Score.EstimateOnly).ToList();
        var @base = fits.FirstOrDefault(c => ModelReading.SameModel(c.Name, am)) ?? fits.FirstOrDefault(c => c.Installed);
        var (main, kept, estOnly) = KeepOrSwitch(cands, @base, rk.SwitchMargin + (@base is not null && v["main"].IsGood(@base.Name) ? rk.GoodMargin : 0), ctx.BenchmarkMode);
        if (kept && @base is not null && ModelReading.SameModel(@base.Name, am)) notes.Add("keep_active");
        if (estOnly) notes.Add("estimate_only_kept");
        if (i.Gallery.Count == 0) notes.Add("gallery_unavailable");
        if (main is null) notes.Add("no_candidate");
        // a restriction never relaxes silently: when nothing fits, the reason says which one (ADR 0016)
        if (main is null && i.Placement != PlacementMode.Auto) notes.Add("no_candidate_for_placement");
        else if (main is null && Limited(i.Tier, i.Limits)) notes.Add("no_candidate_within_limits");
        var variants = i.Proposals is >= 2 ? Variants.Ranked(main, cands, rk, i.Proposals.Value) : Variants.Of(main, cands, rk);
        if (variants.Count > 1) notes.Add(i.Proposals is { } np && np >= 2 ? "ranked_options" : "close_call");
        if (dropped.Any(c => c.Code == "no_candidate_for_concurrency")) notes.Add("no_candidate_for_concurrency");
        var mainGb = main?.SizeGb ?? 0;
        if (main is not null) main = main with { Placement = main.Placement ?? Memory.Place(mainGb > 0 ? mainGb : null, t) };
        var mainGpu = main?.Placement?.GpuGb ?? 0;
        var mainRam = main?.Placement?.RamTotalGb ?? 0;          // its part in RAM plus its backend's overhead (ADR 0016)
        var (fb, fbEstOnly) = FallbackOf(cats, i.Installed, t, main?.Name, ctx, i.Exclude, i.Gallery, mainGpu, main?.ParamsB ?? 0,
                                         active.Fallback, mainRam, v["fallback"].Bad,
                                         rk.SwitchMargin + (v["fallback"].IsGood(active.Fallback) ? rk.GoodMargin : 0), cloudModels, main, dropped);
        if (fbEstOnly && !notes.Contains("estimate_only_kept")) notes.Add("estimate_only_kept");
        if (main is not null && fb is null) notes.Add("no_fallback");
        if (fb is null && dropped.Any(c => c.Code == "fallback_not_better_than_main")) notes.Add("no_better_fallback");
        if (main is not null && !main.Installed) notes.Add("download_needed");
        if (fb is not null && !fb.Installed) notes.Add("fallback_download_needed");
        if (fb is { UnloadsMain: true }) notes.Add("fallback_unloads_main");
        if (fb is not null && ParallelNote(i.Settings) is { } pn) notes.Add(pn);
        if (main is not null && am is not null && !ModelReading.SameModel(main.Name, am))
        {
            var fbNew = fb is not null && !ModelReading.SameModel(fb.Name, active.Fallback);
            if (Memory.SwitchPauses(t, mainGpu, fbNew ? fb!.Placement?.GpuGb : 0)) notes.Add("switch_pauses_local");
        }
        if (!ctx.BenchmarkMode) notes.Add("no_benchmark_data");
        var runningMain = cands.FirstOrDefault(c => ModelReading.SameModel(c.Name, am));
        var (runningFb, _) = active.Fallback is null ? (null, false)
            : FallbackOf(cats, i.Installed, t, main?.Name, ctx, i.Exclude, i.Gallery, mainGpu, 0, active.Fallback, mainRam, [], double.MaxValue, cloudModels);
        if (runningFb is not null && !ModelReading.SameModel(runningFb.Name, active.Fallback)) runningFb = null;
        return new Plan(main, fb, notes, rk.FallbackMayUnloadMain ? Memory.FallbackBudget(t) : Memory.FallbackBudget(t, mainGpu, mainRam), runningMain, runningFb,
                        MemoryGraphic.Rows(t, main?.Placement, fb?.Placement), ctx.BenchmarkMode)
        { Effective = t, Filtered = dropped, Variants = [.. variants.Select(v => v.Recommended && main is not null ? v with { Candidate = main } : v)] };
    }

    /// <summary>True when a resource limit takes something away from what the machine has.</summary>
    public static bool Limited(MachineTier t, ResourceLimits? l)
        => l is not null && ((l.GpuGb is { } g && t.Gpus > 0 && g < t.GpuFree) || (l.RamGb is { } r && r < t.RamUseGb));

    /// <summary>The fallback the routed chain really uses: its last failover target that is no cloud model.</summary>
    public static string? ChainFallback(ModelConfig? chain, IReadOnlyList<string> cloudModels)
        => chain?.FailoverTargets?.Where(x => !string.IsNullOrEmpty(x) && !cloudModels.Contains(x)).LastOrDefault();

    /// <summary>The badge of a proposed model: active, a phase of a waiting switch with its progress, or proposed.</summary>
    public static Coded RoleStatus(string name, string role, ActiveSetup? active, PendingSwitch? pending)
    {
        var pname = pending is null ? null : role == "main" ? pending.Main : pending.Fallback;
        if (pending is not null && !string.IsNullOrEmpty(pname) && ModelReading.SameModel(pname, name))
            return Coded.Of(pending.State, ("progress", pending.Progress.TryGetValue(pname, out var pr) ? pr : null));
        if (ModelReading.SameModel(name, role == "main" ? active?.Main : active?.Fallback)) return Coded.Of("active");
        return Coded.Of("proposed");
    }
}
