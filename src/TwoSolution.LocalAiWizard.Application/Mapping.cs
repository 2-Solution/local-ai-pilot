using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Application;

/// <summary>Contracts and port data to domain records and back; no rules here.</summary>
internal static class Mapping
{
    // --- state ---------------------------------------------------------------------------------------------------
    public static AdvisorState ToDomain(StateData? s)
    {
        if (s is null) return AdvisorState.Empty;
        return new AdvisorState(
            s.Applied is { } a ? new AppliedSetup(a.Main, a.Fallback, a.Who, a.Ts, a.Queued, a.HostOut, a.Paused, a.Revert) : null,
            s.Pending is { } p ? ToDomain(p) : null,
            s.Previous is { } pr ? new SetupRecord(pr.Main, pr.Fallback, pr.Ts) : null,
            [.. (s.History ?? []).Select(h => new SetupRecord(h.Main, h.Fallback, h.Ts))],
            [.. (s.Ratings ?? []).Select(ToDomain)])
        {
            Selected = UseCaseCatalog.Known(s.Selected),
            ToolProbes = (s.ToolProbes ?? new Dictionary<string, ProbeData>()).ToDictionary(k => k.Key, k => new ProbeRecord(k.Value.Result, k.Value.Ok, k.Value.Total, k.Value.Ts)),
            Imported = s.Imported,
        };
    }

    public static Rating ToDomain(RatingData r) => new(r.Id, r.Model, r.Role, r.Verdict, r.Usecases ?? "", r.Comment ?? "", r.Reason ?? "rated", r.Who ?? "", r.Ts ?? "");

    public static PendingSwitch ToDomain(PendingData p) => new(
        p.Main, p.Fallback ?? "", p.Who ?? "", p.Ts ?? "", p.Jobs ?? new Dictionary<string, string>(), p.State ?? SwitchPhase.Downloading,
        p.Progress ?? new Dictionary<string, double?>(),
        (p.Download ?? new Dictionary<string, DownloadData>()).ToDictionary(k => k.Key, k => new DownloadInfo(k.Value.DoneGb, k.Value.TotalGb, k.Value.RateMbs, k.Value.EtaS, k.Value.T)),
        p.Error, p.Tries, p.Missing, p.Revert, p.OldMain ?? "", p.OldFallback ?? "", p.MainGpuGb, p.FbGpuGb, p.FallbackRamGb, p.Pauses,
        p.ExpectedLoadS, p.PhaseTs ?? new Dictionary<string, string>());

    public static StateData ToData(AdvisorState s) => new(
        s.Selected,
        s.Applied is { } a ? new AppliedData(a.Main, a.Fallback, a.Who, a.Ts, a.Queued, a.HostOut, a.Paused, a.Revert) : null,
        s.Pending is { } p ? ToData(p) : null,
        s.Previous is { } pr ? new SetupData(pr.Main, pr.Fallback, pr.Ts) : null,
        [.. s.History.Select(h => new SetupData(h.Main, h.Fallback, h.Ts))],
        [.. s.Ratings.Select(ToData)],
        s.Imported,
        s.ToolProbes.ToDictionary(k => k.Key, k => new ProbeData(k.Value.Result, k.Value.Ok, k.Value.Total, k.Value.Ts)));

    public static RatingData ToData(Rating r) => new(r.Id, r.Model, r.Role, r.Verdict, r.UseCases, r.Comment, r.Reason, r.Who, r.Ts);

    public static PendingData ToData(PendingSwitch p) => new(
        p.Main, p.Fallback, p.Who, p.Ts, p.Jobs, p.State, p.Progress,
        p.Download.ToDictionary(k => k.Key, k => new DownloadData(k.Value.DoneGb, k.Value.TotalGb, k.Value.RateMbs, k.Value.EtaS, k.Value.T)),
        p.Error, p.Tries, p.Missing, p.Revert, p.OldMain, p.OldFallback, p.MainGpuGb, p.FbGpuGb, p.FallbackRamGb, p.Pauses, p.ExpectedLoadS, p.PhaseTs);

    // --- catalog, machine, runtime ----------------------------------------------------------------------------------
    public static GalleryModel ToDomain(CatalogEntry e) => new(e.Name, e.Description ?? "", e.Tags ?? [], e.Size ?? "", false, e.Urls ?? [])
    {
        Files = e.Files ?? [],
        ConfigContext = e.ContextSize,
    };

    public static ModelConfig ToDomain(ModelConfigData c) => new(c.Backend ?? "", c.GpuMemoryUtilization, c.ContextSize, c.FailoverTargets, c.KvBytes);

    public static RunStats ToDomain(RunStatsData r) => new(r.Runs, r.Success, r.SuccessLow, r.SuccessHigh, r.TokS);

    public static GpuReading ToDomain(GpuData g) => new(g.MemTotalMb, g.MemUsedMb, g.Name ?? "", g.BandwidthGbs);

    public static JobState ToDomain(JobData j) => new(j.Progress, j.Done, j.Error, j.CurrentBytes, j.TotalBytes);

    public static RepositoryInfo ToDomain(RepositoryData r) => new(r.Id,
        [.. (r.BaseModels ?? []).Select(b => (b.Repository, Lineage.RelationOf(b.Relation, b.Repository)))], r.CreatedAt,
        r.Architecture is { } a ? new ModelArchitecture(a.Layers, a.KvHeads, a.HeadDim, a.SlidingWindow, a.SlidingShare, a.Experts, a.ActiveExperts)
        {
            Dims = a.Dims is { } d ? new ModelDims(d.HiddenSize, d.IntermediateSize, d.MoeIntermediateSize, d.SharedIntermediateSize, d.VocabSize,
                                                   d.KvLoraRank, d.QkRopeHeadDim, d.MtpLayers, d.DenseLayers, d.ModelType, d.TotalLayers) : null,
        } : null);

    public static BenchmarkSource ToDomain(SourceInfo s, Weights w) => new(s.Id, s.Name, s.Url, s.License, s.AsOf, s.Frozen,
        s.Cap ?? w.CapOf(s.Id), s.Origin, w.SourceWeight(s.Origin, s.Weight), s.Attribution, s.Kind);

    public static BenchmarkRow ToDomain(BenchmarkRowData r) => new(r.SourceId, r.Benchmark, r.Model, r.Raw, r.Url ?? "", r.Date ?? "", r.VendorOnly, r.Variant ?? "");

    public static SourceSnapshot ToDomain(SourceData s, Weights w) => new(ToDomain(s.Source, w), [.. s.Rows.Select(ToDomain)]);

    // --- answers -----------------------------------------------------------------------------------------------------
    public static IReadOnlyDictionary<string, object?> ToData(Coded c)
    {
        var d = new Dictionary<string, object?> { ["code"] = c.Code };
        foreach (var (k, v) in c.Params) d[k] = v;
        return d;
    }

    public static SignalData ToData(Signal s) => new(s.Kind, s.Source, s.SourceName, s.Benchmark, s.Model, s.Raw, s.Value, s.Url, s.Date,
                                                     s.ScaleVersion, s.Tier, s.Weight, s.License, s.Label, s.Confidence, s.Deciding,
                                                     s.Category, s.Origin, s.Attribution, s.UseCaseWeight, s.SourceWeight);

    public static VariantData ToData(Variant v) => new(v.Label, v.Recommended, v.Candidate.Name, v.Candidate.Strength,
        Math.Round(Variants.Quality(v.Candidate), 2), v.Candidate.TokS, v.Candidate.SizeGb, ToData(v.Candidate.Placement), v.Candidate.LoadContext,
        v.Candidate.KvCache, [.. v.Tradeoffs.Select(ToData)])
    { Rank = v.Rank, Gap = v.Gap };

    public static PlacementData? ToData(Placement? p) => p is null ? null : new(p.GpuGb, p.RamGb) { RamOverheadGb = p.RamOverheadGb, RamOverheadSource = p.RamOverheadSource };

    public static CandidateData ToData(Candidate c, StatusData status, BenchmarkBook? book, string? rating) => new(
        c.Name, c.Gallery, c.ParamsB, c.ActiveB, c.SizeGb, ToData(c.Placement), c.Installed, c.Abilities, c.Fit, c.FitAssumed, c.Tier,
        c.Strength, c.Margin, c.Context, c.FitBand, c.TokS, c.SpeedConfidence, c.ToolProbe, c.Score.Confidence, status,
        [.. Explanation.Signals(c, book, rating).Select(ToData)], rating is not null ? "rating" : c.Score.Deciding, c.Score.Coverage,
        c.Score.QuantLabel, [.. c.Filters.Select(ToData)],
        c.LoadContext is null && c.KvCache == Memory.KvF16 ? null : new LoadSettingsData(c.LoadContext, c.KvCache, c.LoadReduced), c.UnloadsMain)
    {
        Throughput = c.Load is { } l ? new ThroughputData(l.Concurrency, l.SingleTokS, l.PerUserTokS, l.ThroughputTokS, l.MaxConcurrency, l.Basis) : null,
    };

    public static HardwareData ToData(MachineTier t) => new(t.Gpus, t.VramGb, t.VramOtherGb, t.RamGb, t.RamOtherGb, t.RamUseGb, t.Headroom,
                                                             t.VramHeldGb, t.GpuBwGbs, t.RamBwGbs, Math.Round(t.GpuFree, 1));

    public static MemoryRowData ToData(MemoryRow r) => new(r.Memory, r.CapacityGb, r.UsableGb, r.MainGb, r.FallbackGb, r.OtherGb, r.FreeGb);

    public static RoleCompareData ToData(RoleComparison r) => new(r.From, r.To, r.Same, [.. r.Reasons.Select(ToData)], [.. r.Tradeoffs.Select(ToData)]);

    public static FindingData ToData(Finding f) => new(f.Id, f.Fingerprint, f.Kind, f.Severity, f.Title, f.Explanation,
        [.. f.Signals.Select(ToData)], f.UseCases, [.. f.Models.Where(m => m != "")],
        new FindingActionData(f.Action.Kind, f.Action.ProposalId, f.Action.Main, f.Action.Fallback, f.Action.Model), f.Params);
}
