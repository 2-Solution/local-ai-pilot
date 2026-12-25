namespace TwoSolution.LocalAiPilot.Domain;

/// <summary>One choice of a close call (ADR 0016): a label (fastest, balanced, most_accurate, smallest), the candidate,
/// whether it is the recommendation, and the coded trade-offs against the recommendation.</summary>
public sealed record Variant(string Label, Candidate Candidate, bool Recommended, IReadOnlyList<Coded> Tradeoffs);

/// <summary>Close calls (operator decision 25.12.2026): when other main candidates score within CloseCallMargin of the
/// recommendation and differ from it clearly on a trade-off axis - speed, quality, fully on the GPU against a RAM
/// spill, full context against a reduced context or KV cache, footprint - the caller gets up to MaxVariants labelled
/// choices from the Pareto front, the recommendation marked. A clear decision returns no variants.</summary>
public static class Variants
{
    public const string Fastest = "fastest", Balanced = "balanced", MostAccurate = "most_accurate", Smallest = "smallest";

    /// <summary>The trade-offs that make a variant worth offering: it must be better than the recommendation on at least
    /// one axis (a choice that is only slower, weaker or larger is no choice).</summary>
    /// Only a material gain qualifies: CloseCallSpeedRatio faster or CloseCallQualityGap (default: the switch margin)
    /// more accurate; GPU vs RAM, context and size are described as trade-offs but do not make a close call alone.
    public static readonly IReadOnlySet<string> Advantages = new HashSet<string> { "faster", "more_accurate" };

    /// <summary>The quality without the soft speed factor (the score a fast and a slow model are compared on).</summary>
    public static double Quality(Candidate c) => c.Score.SpeedFactor > 0 ? c.Score.Final / c.Score.SpeedFactor : c.Score.Final;

    static double R1(double v) => Math.Round(v, 1, MidpointRounding.ToEven);

    /// <summary>The coded trade-offs of `x` against the recommendation `r`; empty when they do not differ clearly.</summary>
    public static IReadOnlyList<Coded> Tradeoffs(Candidate x, Candidate r, RankingWeights w)
    {
        var outp = new List<Coded>();
        if (x.TokS is { } xs && r.TokS is { } rs && rs > 0)
        {
            // faster is a material gain only while the recommendation is below a comfortable speed
            if (xs >= rs * w.CloseCallSpeedRatio && rs < w.CloseCallComfortTokPerSec) outp.Add(Coded.Of("faster", ("from_tok_s", rs), ("to_tok_s", xs)));
            else if (rs >= xs * w.CloseCallSpeedRatio) outp.Add(Coded.Of("slower", ("from_tok_s", rs), ("to_tok_s", xs)));
        }
        var dq = Quality(x) - Quality(r);
        if (Math.Abs(dq) >= w.CloseCallQualityGap)
            outp.Add(Coded.Of(dq > 0 ? "more_accurate" : "less_accurate", ("from", R1(Quality(r))), ("to", R1(Quality(x)))));
        bool Spills(Candidate c) => c.Placement?.RamGb > 0;
        if (Spills(x) != Spills(r))
            outp.Add(Spills(x) ? Coded.Of("uses_ram", ("ram_gb", x.Placement!.RamGb)) : Coded.Of("fits_gpu", ("ram_gb", r.Placement!.RamGb)));
        if (x.LoadReduced != r.LoadReduced)
            outp.Add(x.LoadReduced ? Coded.Of("reduced_context", ("context", x.LoadContext), ("kv_cache", x.KvCache))
                                   : Coded.Of("full_context", ("context", x.LoadContext), ("kv_cache", x.KvCache)));
        if (x.SizeGb is { } xg && r.SizeGb is { } rg && rg > 0)
        {
            if (rg >= xg * w.CloseCallSizeRatio) outp.Add(Coded.Of("smaller", ("from_gb", rg), ("to_gb", xg)));
            else if (xg >= rg * w.CloseCallSizeRatio) outp.Add(Coded.Of("larger", ("from_gb", rg), ("to_gb", xg)));
        }
        return outp;
    }

    /// <summary>The variants of a decision: empty when it is not close.</summary>
    public static IReadOnlyList<Variant> Of(Candidate? recommended, IReadOnlyList<Candidate> ranked, RankingWeights w)
    {
        if (recommended is null || w.MaxVariants < 2) return [];
        var close = ranked.Where(c => c.Name != recommended.Name && Math.Abs(c.Strength - recommended.Strength) < w.CloseCallMargin)
                          .Select(c => (C: c, T: Tradeoffs(c, recommended, w))).Where(x => x.T.Any(t => Advantages.Contains(t.Code))).ToList();
        if (close.Count == 0) return [];
        var pool = close.Select(x => x.C).Append(recommended).ToList();
        var picks = new List<Candidate> { recommended };
        void Take(Candidate? c) { if (c is not null && picks.Count < w.MaxVariants && !picks.Any(p => p.Name == c.Name)) picks.Add(c); }
        Take(pool.Where(c => c.TokS is not null).OrderByDescending(c => c.TokS).FirstOrDefault());
        Take(pool.OrderByDescending(Quality).FirstOrDefault());
        Take(pool.Where(c => c.SizeGb is not null).OrderBy(c => c.SizeGb).FirstOrDefault());
        foreach (var x in close.OrderByDescending(x => x.C.Strength)) Take(x.C);
        string Label(Candidate c)
        {
            if (pool.Where(p => p.TokS is not null).OrderByDescending(p => p.TokS).FirstOrDefault()?.Name == c.Name && picks.Count > 1
                && picks.All(p => p.Name == c.Name || (p.TokS ?? 0) < (c.TokS ?? 0))) return Fastest;
            if (picks.All(p => p.Name == c.Name || Quality(p) < Quality(c))) return MostAccurate;
            if (picks.All(p => p.Name == c.Name || (p.SizeGb ?? double.MaxValue) > (c.SizeGb ?? double.MaxValue))) return Smallest;
            return Balanced;
        }
        var labelled = picks.Select(c => new Variant(Label(c), c, c.Name == recommended.Name,
                                                     c.Name == recommended.Name ? [] : Tradeoffs(c, recommended, w))).ToList();
        // two choices with the same label: the recommendation keeps it, the other is "balanced"
        return [.. labelled.Select(v => !v.Recommended && labelled.Any(o => o != v && o.Label == v.Label && (o.Recommended || labelled.IndexOf(o) < labelled.IndexOf(v)))
                                       ? v with { Label = Balanced } : v)];
    }
}
