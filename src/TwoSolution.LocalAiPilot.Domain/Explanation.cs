namespace TwoSolution.LocalAiPilot.Domain;

/// <summary>What is known about a model by name, for the comparison with the proposal.</summary>
public sealed record ModelFacts(string Name, double ParamsB, double? ActiveB, double? SizeGb, IReadOnlyList<string> Abilities,
                                string Tier, string Family, IReadOnlyList<int>? Version, Placement? Placement, bool Installed = true);

/// <summary>The proposal against what runs now, per role.</summary>
public sealed record RoleComparison(string? From, string? To, bool Same, IReadOnlyList<Coded> Reasons, IReadOnlyList<Coded> Tradeoffs);

public sealed record Comparison(RoleComparison Main, RoleComparison Fallback)
{
    public bool Optimal => Main.Same && Fallback.Same;
}

/// <summary>One signal of an explanation (ADR 0002 step 10): every external value with source, link, snapshot date,
/// scale version and evidence tier; own values (run statistics, tool probe, rating) and the heuristic are labelled,
/// without a link. The deciding signal is marked.</summary>
public sealed record Signal(string Kind, string? Source = null, string? SourceName = null, string? Benchmark = null, string? Model = null,
                            double? Raw = null, double? Value = null, string? Url = null, string? Date = null, string? ScaleVersion = null,
                            string? Tier = null, double? Weight = null, string? License = null, string? Label = null, string? Confidence = null,
                            bool Deciding = false, string? Category = null, string? Origin = null, string? Attribution = null,
                            double? UseCaseWeight = null, double? SourceWeight = null);

/// <summary>Why the proposal is better than what runs and what it costs (step 10).</summary>
public static class Explanation
{
    /// <summary>The facts of a model by name: from the installed list and the catalog (a name with a suffix matches its
    /// catalog entry); null for an empty name.</summary>
    public static ModelFacts? Facts(string? name, IReadOnlyList<GalleryModel> gallery, IReadOnlyList<GalleryModel> installed, MachineTier? t,
                                    double mainGb = 0, ModelConfig? cfg = null)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var pool = installed.Concat(gallery).ToList();
        static bool Known(GalleryModel x) => x.Tags.Count > 0 || !string.IsNullOrEmpty(x.Description);
        var m = pool.FirstOrDefault(x => x.Name == name && Known(x)) ?? gallery.FirstOrDefault(x => ModelReading.SameModel(x.Name, name))
                ?? pool.FirstOrDefault(x => x.Name == name) ?? GalleryModel.Named(name);
        var desc = m.Description ?? "";
        var p = ModelReading.SizeParams(name, desc) ?? ModelReading.SizeParams(m.Name, desc) ?? 0;
        var gb = Memory.Footprint(m, cfg, t);
        var (fam, ver) = ModelReading.Generation(name);
        var act = ModelReading.ActiveParams(name, desc, p) ?? ModelReading.ActiveParams(m.Name, desc, p);
        return new ModelFacts(name, p, act ?? (p > 0 ? p : null), gb, ModelReading.Sorted(ModelReading.Abilities(m)), ModelReading.QualityTier(m),
                              fam, ver, t is not null && gb is not null ? Memory.Place(gb, t, mainGb) : null);
    }

    /// <summary>Reasons and trade-offs of `nw` against `old` (codes with numbers).</summary>
    public static (IReadOnlyList<Coded> Reasons, IReadOnlyList<Coded> Tradeoffs) Reasons(string role, ModelFacts nw, ModelFacts? old,
                                                                                         IReadOnlyList<string> cats, string? activeMain = null)
    {
        var rs = new List<Coded>();
        var ts = new List<Coded>();
        if (old is null) rs.Add(Coded.Of(role == "fallback" ? "covers_outage" : "nothing_active"));
        else if (role == "fallback" && ModelReading.SameModel(old.Name, activeMain)) rs.Add(Coded.Of("covers_outage", ("before", old.Name)));
        var want = UseCaseCatalog.Categories.Where(c => cats.Contains(c.Id)).SelectMany(c => c.Abilities).ToHashSet();
        var na = nw.Abilities.ToHashSet();
        var oa = (old?.Abilities ?? []).ToHashSet();
        if (old is not null)
        {
            foreach (var (id, ab) in UseCaseCatalog.Categories)
            {
                if (!cats.Contains(id)) continue;
                var gain = ModelReading.Sorted(na.Except(oa).Intersect(ab));
                if (gain.Count > 0) rs.Add(Coded.Of("better_for_usecase", ("usecase", id), ("abilities", gain)));
            }
            var lost = ModelReading.Sorted(oa.Except(na).Intersect(want));
            if (lost.Count > 0) ts.Add(Coded.Of("loses_abilities", ("abilities", lost)));
            var nq = ModelReading.QualityOrder.GetValueOrDefault(nw.Tier);
            var oq = ModelReading.QualityOrder.GetValueOrDefault(old.Tier);
            if (nq > oq) rs.Add(Coded.Of("quality_tier", ("from", old.Tier), ("to", nw.Tier)));
            else if (nq < oq) ts.Add(Coded.Of("quality_tier_lower", ("from", old.Tier), ("to", nw.Tier)));
            if (nw.ParamsB > 0 && old.ParamsB > 0 && nw.ParamsB > old.ParamsB) rs.Add(Coded.Of("larger", ("from_b", old.ParamsB), ("to_b", nw.ParamsB)));
            else if (nw.ParamsB > 0 && old.ParamsB > 0 && nw.ParamsB < old.ParamsB) ts.Add(Coded.Of("smaller", ("from_b", old.ParamsB), ("to_b", nw.ParamsB)));
            if (nw.Family != "" && nw.Family == old.Family && nw.Version is not null && old.Version is not null
                && ModelReading.CompareVersions(nw.Version, old.Version) > 0)
                rs.Add(Coded.Of("newer", ("from", string.Join(".", old.Version)), ("to", string.Join(".", nw.Version))));
            var orr = old.Placement?.RamGb ?? 0;
            if (orr > 0 && (nw.Placement?.RamGb ?? 0) == 0) rs.Add(Coded.Of("fits_gpu", ("ram_gb", orr)));
            double nab = nw.ActiveB ?? 0, oab = old.ActiveB ?? 0;
            if (nab > 0 && oab > 0 && nab < oab) rs.Add(Coded.Of("faster", ("from_b", oab), ("to_b", nab)));
            else if (nab > 0 && oab > 0 && nab > oab) ts.Add(Coded.Of("slower", ("from_b", oab), ("to_b", nab)));
            double ng = nw.SizeGb ?? 0, og = old.SizeGb ?? 0;
            if (ng > 0 && og > 0 && ng > og) ts.Add(Coded.Of("more_memory", ("from_gb", og), ("to_gb", ng)));
        }
        var nr = nw.Placement?.RamGb ?? 0;
        if (nr > 0) ts.Add(Coded.Of("uses_ram", ("ram_gb", nr)));
        if (!nw.Installed && nw.SizeGb is > 0) ts.Add(Coded.Of("download", ("size_gb", nw.SizeGb)));
        if (rs.Count == 0) rs.Add(Coded.Of("proposal_rank"));
        return (rs, ts);
    }

    /// <summary>The proposal against what runs now (per role); a role whose proposal is the model that runs, or that
    /// has no proposal, changes nothing.</summary>
    public static Comparison Compare(IReadOnlyList<string> cats, Plan p, ActiveSetup? active, IReadOnlyList<GalleryModel> gallery,
                                     IReadOnlyList<GalleryModel> installed, MachineTier? t, IReadOnlyDictionary<string, ModelConfig>? configs = null, double switchMargin = Selection.SwitchMargin)
    {
        active ??= new ActiveSetup(null, null);
        var mainGb = p.Main?.SizeGb ?? 0;
        RoleComparison One(string role)
        {
            var nw = role == "main" ? p.Main : p.Fallback;
            var cur = role == "main" ? active.Main : active.Fallback;
            if (nw is null || ModelReading.SameModel(nw.Name, cur)) return new RoleComparison(cur, nw?.Name, true, [], []);
            var mgb = role == "fallback" ? mainGb : 0;
            var old = cur is null ? null : Facts(cur, gallery, installed, t, mgb, configs is not null && configs.TryGetValue(cur, out var c) ? c : null);
            var nf = Facts(nw.Name, gallery, installed, t, mgb)!;
            nf = nf with
            {
                SizeGb = nw.SizeGb ?? nf.SizeGb, Installed = nw.Installed, Abilities = nw.Abilities, Placement = nw.Placement ?? nf.Placement,
                ParamsB = nw.ParamsB > 0 ? nw.ParamsB : nf.ParamsB, ActiveB = nw.ActiveB ?? nf.ActiveB,
            };
            var (rs, ts) = Reasons(role, nf, old, cats, active.Main);
            var reasons = rs.ToList();
            var running = role == "main" ? p.RunningMain : p.RunningFallback;
            if (running is not null && !running.Score.EstimateOnly && !nw.Score.EstimateOnly && nw.Strength > running.Strength)
                reasons.Insert(0, Coded.Of("better_benchmark", ("from", running.Strength), ("to", nw.Strength)));
            // the fallback's score is mostly its size: no "stronger" claim
            if (role == "main" && nw.Margin is { } mg && old is not null) reasons.Insert(0, Coded.Of("clear_gain", ("margin", mg), ("min", switchMargin)));
            return new RoleComparison(cur, nw.Name, false, reasons, ts);
        }
        return new Comparison(One("main"), One("fallback"));
    }

    /// <summary>The signals of a candidate (step 10): its benchmark values with source link, date, scale version and
    /// tier; own runs, tool probe, rating and the heuristic labelled without a link; the speed with its confidence.
    /// The value with the largest share of the deciding part is marked.</summary>
    public static IReadOnlyList<Signal> Signals(Candidate c, BenchmarkBook? book, string? rating = null)
    {
        var outp = new List<Signal>();
        var s = c.Score;
        var top = s.Evidence.OrderByDescending(e => e.Scaled * e.TierWeight).FirstOrDefault();
        foreach (var e in s.Evidence)
            outp.Add(new Signal("benchmark", e.Source.Id, e.Source.Name, e.Benchmark, e.Row.Model, e.Row.Raw, e.Scaled,
                                string.IsNullOrEmpty(e.Row.Url) ? e.Source.Url : e.Row.Url,
                                string.IsNullOrEmpty(e.Row.Date) ? e.Source.AsOf : e.Row.Date, book?.ScaleVersion, e.Tier, e.TierWeight,
                                e.Source.License, Deciding: s.Deciding == "benchmark" && ReferenceEquals(e, top),
                                Category: e.Source.Category, Origin: e.Source.Origin, Attribution: e.Source.Attribution,
                                UseCaseWeight: s.ProfileWeights.TryGetValue(e.Benchmark, out var uw) ? Math.Round(uw, 3) : null, SourceWeight: e.Source.Weight));
        // the consensus check (ADR 0012): downweighted values name it, excluded values of this model are listed
        foreach (var e in s.Evidence.Where(e => e.Consensus is not null))
            outp.Add(new Signal("consensus_downweighted", e.Source.Id, e.Source.Name, e.Benchmark, e.Row.Model, e.Row.Raw, e.Scaled,
                                string.IsNullOrEmpty(e.Row.Url) ? e.Source.Url : e.Row.Url, Label: e.Consensus, Category: "consensus", Origin: e.Source.Origin));
        if (book is not null)
            foreach (var (row, dim, value, v) in book.ExcludedFor(ModelIdentity.Of(c.Name, GalleryModel.Named(c.Gallery))))
                outp.Add(new Signal("consensus_excluded", row.SourceId, book.Sources.TryGetValue(row.SourceId, out var bs) ? bs.Name : row.SourceId,
                                    row.Benchmark, row.Model, row.Raw, value, string.IsNullOrEmpty(row.Url) ? bs?.Url : row.Url,
                                    Label: $"value from {bs?.Name ?? row.SourceId} ({dim}) {v.Reason}: {string.Join(", ", v.OtherSources)}",
                                    Category: "consensus", Origin: bs?.Origin));
        if (s.CuratedOnly is { } co)
            outp.Add(new Signal("capability_only_curated", Label: $"Only the LocalAI gallery classifies this model for {co.UseCase} ({co.Evidence.Evidence}); no independent benchmark yet",
                                Url: co.Evidence.Url, Value: s.CapabilityBonus, Category: "capability", Origin: SourceOrigin.Curated, Benchmark: co.UseCase));
        if (s.Conflict is { } cf)
            outp.Add(new Signal("capability_conflict", Label: $"LocalAI: {cf.Evidence.Ability} ({cf.Evidence.Evidence}) - the {cf.UseCase} benchmarks are below the model's general level; the benchmark decides",
                                Url: cf.Evidence.Url, Value: cf.UseCaseValue, Raw: cf.GeneralValue, Category: "capability", Origin: SourceOrigin.Curated, Benchmark: cf.UseCase));
        foreach (var (ability, e) in s.Capabilities.OrderBy(k => k.Key, StringComparer.Ordinal))
            outp.Add(new Signal("capability", Label: $"{ability}: {e.Value}", Model: e.Evidence, Url: e.Url, Category: "capability", Origin: e.Origin));
        if (s.Runs is { } r) outp.Add(new Signal("run_stats", Value: s.RunAdjustment, Raw: r.Success, Label: $"{r.Runs} runs", Deciding: s.Deciding == "run_stats", Category: SourceOrigin.Own, Origin: SourceOrigin.Own));
        if (c.ToolProbe is { } tp) outp.Add(new Signal("tool_probe", Label: tp, Category: SourceOrigin.Own, Origin: SourceOrigin.Own));
        if (rating is not null) outp.Add(new Signal("rating", Label: rating, Deciding: true, Category: SourceOrigin.Own, Origin: SourceOrigin.Own));
        if (s.EstimatePart > 0 || s.EstimateOnly) outp.Add(new Signal("heuristic", Value: s.Estimate, Label: "estimate", Deciding: s.Deciding == "heuristic"));
        if (c.TokS is { } tok) outp.Add(new Signal("speed", Value: tok, Confidence: c.SpeedConfidence));
        return outp;
    }
}
