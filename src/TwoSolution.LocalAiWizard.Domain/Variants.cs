namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>One choice (ADR 0016, ADR 0018): a label (fastest, balanced, most_accurate, smallest), the candidate,
/// whether it is the recommendation, the coded trade-offs against the recommendation, and the rank (1 = the
/// recommendation, then the alternatives best first) with the score gap to the recommendation so the caller can judge
/// how illusory a low-ranked option is (ADR 0018).</summary>
public sealed record Variant(string Label, Candidate Candidate, bool Recommended, IReadOnlyList<Coded> Tradeoffs, int Rank = 1, double Gap = 0);

/// <summary>Close calls (operator decision 25.12.2026): when other main candidates score within CloseCallMargin of the
/// recommendation and differ from it clearly on a trade-off axis - speed, quality, fully on the GPU against a RAM
/// spill, full context against a reduced context or KV cache, footprint - the caller gets up to MaxVariants labelled
/// choices from the Pareto front, the recommendation marked. A clear decision returns no variants.</summary>
public static class Variants
{
    public const string Fastest = "fastest", Balanced = "balanced", MostAccurate = "most_accurate", Smallest = "smallest";
    /// <summary>The most ranked options a request may ask for (ADR 0018, `proposals`).</summary>
    public const int MaxProposals = 10;

    /// <summary>The trade-offs that make a variant worth offering: it must be better than the recommendation on at least
    /// one axis (a choice that is only slower, weaker or larger is no choice).</summary>
    /// Only a material gain qualifies: CloseCallSpeedRatio faster or CloseCallQualityGap (default: the switch margin)
    /// more accurate; GPU vs RAM, context and size are described as trade-offs but do not make a close call alone.
    public static readonly IReadOnlySet<string> Advantages = new HashSet<string> { "faster", "more_accurate" };

    /// <summary>The quality without the soft speed factor (the score a fast and a slow model are compared on).</summary>
    /// <summary>The score without the speed softening (ADR 0018): the quality a model's benchmark and estimate level
    /// carry, independent of how fast this machine runs it. The fallback quality rule (ADR 0018) uses it: a fallback
    /// that is slower only because the machine runs it small must not lose on "quality".</summary>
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

    /// <summary>The ranked options of a decision (ADR 0018, operator decision 26.12.2026): the caller asks for `count`
    /// proposals (1-10) and always gets the recommendation plus ranked alternatives, close call or not - at least one
    /// speed-oriented option and one quality-oriented option when the machine has them. A speed-oriented option is the
    /// fastest candidate that does not lose more than CloseCallQualityGap of quality against the recommendation; a
    /// quality-oriented one the strongest on quality that is not clearly slower (at least 1/CloseCallSpeedRatio of the
    /// recommendation's tok/s). A single-candidate machine returns no alternatives (an empty list). Every alternative
    /// carries its rank (1 = the recommendation) and the score gap to it; when no speed-oriented option exists the
    /// quality-oriented one is labelled `fastest`, so at least two options always appear when the machine has a choice.</summary>
    public static IReadOnlyList<Variant> Ranked(Candidate? recommended, IReadOnlyList<Candidate> ranked, RankingWeights w, int count)
    {
        if (recommended is null || count < 2) return [];
        var others = ranked.Where(c => c.Name != recommended.Name).ToList();
        if (others.Count == 0) return [];
        var rq = Quality(recommended);
        var rtok = recommended.TokS;
        // the strongest candidate that holds at least CloseCallQualityGap of the quality: the quality-oriented option
        var bestQ = others.Where(c => Quality(c) >= rq - w.CloseCallQualityGap)
                          .OrderByDescending(Quality).ThenByDescending(c => c.Strength).FirstOrDefault();
        // the fastest candidate that does not lose more than CloseCallQualityGap of quality
        var bestSpeed = others.Where(c => c.TokS is not null && Quality(c) >= rq - w.CloseCallQualityGap)
                              .OrderByDescending(c => c.TokS!).ThenByDescending(c => c.Strength).FirstOrDefault();
        // no fast alternative without a quality loss: the quality-oriented option, if it is clearly faster, is the speed option
        if (bestQ is not null && bestSpeed is null && rtok is { } rts && bestQ.TokS is { } bq && rts >= bq * w.CloseCallSpeedRatio)
            bestSpeed = bestQ;
        var picks = new List<Candidate> { recommended };
        void Take(Candidate? c) { if (c is not null && !picks.Any(p => p.Name == c.Name)) picks.Add(c); }
        // the quality-oriented option first, so the speed-oriented one inherits the `most_accurate` label when it is
        // also the strongest on quality (and a single fill-in keeps it)
        Take(bestQ);
        Take(bestSpeed);
        var budget = Math.Min(count, w.MaxVariants);
        foreach (var c in others.OrderByDescending(c => c.Strength))
        {
            if (picks.Count >= budget) break;
            Take(c);
        }
        var outp = new List<Variant>();
        foreach (var c in picks)
        {
            if (c.Name == recommended.Name) { outp.Add(new Variant(Balanced, c, true, [], 1, 0)); continue; }
            var label = bestSpeed is not null && c.Name == bestSpeed.Name ? Fastest
                      : bestQ is not null && c.Name == bestQ.Name && c != bestSpeed ? MostAccurate : Balanced;
            outp.Add(new Variant(label, c, false, Tradeoffs(c, recommended, w), 0, R1(recommended.Strength - c.Strength)));
        }
        // the alternatives rank after the recommendation: best score first; the rank shows how illusory an option is
        var alts = outp.Where(v => !v.Recommended).OrderBy(v => v.Candidate.Strength).ThenBy(v => v.Label, StringComparer.Ordinal).ToList();
        for (var i = 0; i < alts.Count; i++)
        {
            var rank = i + 2;
            var at = outp.FindIndex(v => v.Candidate.Name == alts[i].Candidate.Name);
            outp[at] = outp[at] with { Rank = rank };
        }
        return outp;
    }
}
