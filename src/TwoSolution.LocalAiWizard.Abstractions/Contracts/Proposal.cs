namespace TwoSolution.LocalAiWizard.Abstractions.Contracts;

/// <summary>GET /api/proposal (docs/api.md).</summary>
public sealed record ProposalData(
    IReadOnlyList<string> Usecases, string UsecaseKey, string ProposalId, ActiveData Active, HardwareData Hardware, PlanData Plan,
    CompareData Compare, StateData State, CatalogStatus Catalog, SnapshotSummary Snapshot)
{
    /// <summary>The placement and resource limits the proposal was made with (ADR 0016).</summary>
    public LimitsData? Limits { get; init; }
    /// <summary>The RAM bandwidth every RAM/CPU speed estimate used, and whether it was measured, computed or assumed.</summary>
    public RamBandwidthData? RamBandwidth { get; init; }
}

public sealed record ActiveData(string? Main, string? Fallback);

/// <summary>The RAM bandwidth in GB/s and its source: measured | computed | assumed (ADR 0016).</summary>
public sealed record RamBandwidthData(double Value, string Source);

/// <summary>The constraints a proposal was made with (ADR 0016): the placement, the limits asked for (null = all), the
/// GPUs used, and the effective memory the models may take - a limit above the machine clamped to it.</summary>
public sealed record LimitsData(string Placement, double? RequestedGpuGb, double? RequestedRamGb, IReadOnlyList<int>? Gpus,
                                double GpuGb, double RamGb, bool GpuClamped, bool RamClamped)
{
    /// <summary>The parallel requests the main model was judged for (ADR 0017).</summary>
    public int Concurrency { get; init; } = 1;
}

public sealed record HardwareData(int Gpus, double VramGb, double VramOtherGb, double? RamGb, double RamOtherGb, double RamUseGb,
                                  double Headroom, double VramHeldGb, double? GpuBwGbs, double? RamBwGbs, double GpuFreeGb);

public sealed record PlanData(CandidateData? Main, CandidateData? Fallback, IReadOnlyList<string> Notes, double FallbackBudgetGb,
                              IReadOnlyList<MemoryRowData> Memory, bool BenchmarkMode)
{
    /// <summary>True when the decision was close: `variants` then holds the choices (ADR 0016).</summary>
    public bool CloseCall { get; init; }
    /// <summary>A close call's choices for the main model (empty when the decision is clear), the recommendation marked.</summary>
    public IReadOnlyList<VariantData> Variants { get; init; } = [];
    /// <summary>Candidates a filter dropped, each with its code and numbers (e.g. slower_than_less_ram_alternative).</summary>
    public IReadOnlyList<IReadOnlyDictionary<string, object?>> Filtered { get; init; } = [];
}

/// <summary>One choice (ADR 0016, ADR 0018): label (fastest, balanced, most_accurate, smallest), the recommendation flag, the
/// numbers (score, quality without the speed factor, tok/s, size, placement, load settings), the coded trade-offs
/// against the recommendation, and `rank` (1 = the recommendation, then the alternatives best first) with `gap` (score
/// points below the recommendation) so the caller can judge how illusory a low-ranked option is. A `proposals=2..10`
/// query makes the plan carry ranked alternatives always, not only on a close call. Applying a variant = POST /api/v1/apply
/// with its `name` as main.</summary>
public sealed record VariantData(string Label, bool Recommended, string Name, double Score, double Quality, double? TokS, double? SizeGb,
                                 PlacementData? Placement, int? Context, string KvCache, IReadOnlyList<IReadOnlyDictionary<string, object?>> Tradeoffs)
{
    public int Rank { get; init; } = 1;
    public double Gap { get; init; }
}

public sealed record MemoryRowData(string Memory, double CapacityGb, double UsableGb, double MainGb, double FallbackGb, double OtherGb, double FreeGb);

/// <summary>Where a model sits: `ram_gb` is its part in RAM (spilled weights, KV cache), `ram_overhead_gb` the host RAM its
/// backend process takes besides that, `ram_overhead_source` measured | configured | measured_reference | assumed (ADR 0016).</summary>
public sealed record PlacementData(double GpuGb, double RamGb)
{
    public double RamOverheadGb { get; init; }
    public string? RamOverheadSource { get; init; }
}

public sealed record StatusData(string State, double? Progress = null);

public sealed record CandidateData(
    string Name, string Gallery, double ParamsB, double? ActiveB, double? SizeGb, PlacementData? Placement, bool Installed,
    IReadOnlyList<string> Abilities, double Fit, bool FitAssumed, string Tier, double Quality, double? Margin, int? Context,
    string? FitBand, double? TokS, string SpeedConfidence, string? ToolProbe, string Confidence, StatusData Status,
    IReadOnlyList<SignalData> Signals, string Deciding, double Coverage, string Quant, IReadOnlyList<IReadOnlyDictionary<string, object?>> Filters,
    LoadSettingsData? Load = null, bool UnloadsMain = false)
{
    /// <summary>The speed under the expected parallel requests (ADR 0017); null for the fallback.</summary>
    public ThroughputData? Throughput { get; init; }
}

/// <summary>Speed under load (ADR 0017): `tok_s` of the candidate is `per_user_tok_s` when concurrency is above 1.
/// `basis`: single | batched | compute_bound | sequential (no batching gain counted). `max_concurrency`: the most
/// parallel requests whose KV cache at the loaded context still fits (null: unknown).</summary>
public sealed record ThroughputData(int Concurrency, double? SingleTokS, double? PerUserTokS, double? ThroughputTokS, int? MaxConcurrency, string Basis);

/// <summary>How the model is to be loaded (ADR 0016): the context and the KV cache type the memory accounting chose;
/// the caller applies them to the runtime's model config (LocalAI: context_size, cache_type_k / cache_type_v).</summary>
public sealed record LoadSettingsData(int? Context, string KvCache, bool Reduced);

/// <summary>One value the quality rests on; every external value has url, date, scale_version and tier.</summary>
public sealed record SignalData(
    string Kind, string? Source = null, string? SourceName = null, string? Benchmark = null, string? Model = null, double? Raw = null,
    double? Value = null, string? Url = null, string? Date = null, string? ScaleVersion = null, string? Tier = null, double? Weight = null,
    string? License = null, string? Label = null, string? Confidence = null, bool Deciding = false,
    string? Category = null, string? Origin = null, string? Attribution = null, double? UseCaseWeight = null, double? SourceWeight = null);

public sealed record RoleCompareData(string? From, string? To, bool Same, IReadOnlyList<IReadOnlyDictionary<string, object?>> Reasons,
                                     IReadOnlyList<IReadOnlyDictionary<string, object?>> Tradeoffs);

public sealed record CompareData(RoleCompareData Main, RoleCompareData Fallback, bool Optimal);

public sealed record CatalogStatus(string Source, bool Enabled, bool Connected, int Count, string? Refreshed, string? Error);

public sealed record ScaleData(double A, double B, int Overlap, string Against);

public sealed record SourceSummary(string Id, string Name, string Url, string License, string AsOf, bool Frozen, int Rows, double? Cap,
                                   string Origin = "independent", double? Weight = null, string? Attribution = null);

public sealed record SnapshotSummary(string? Date, string? Fetched, string? ScaleVersion, int Rows, IReadOnlyList<SourceSummary> Sources,
                                     IReadOnlyDictionary<string, ScaleData> Scales, IReadOnlyList<string> Unscaled,
                                     IReadOnlyList<string> Unmapped, IReadOnlyList<string> Refused);

public sealed record HealthData(string Status, string Version, CatalogStatus Catalog, SnapshotSummary Snapshot, bool HostActions);

public sealed record UseCaseData(string Id, IReadOnlyList<string> Abilities, bool Privacy);

public sealed record FindingActionData(string Kind, string? ProposalId = null, string? Main = null, string? Fallback = null, string? Model = null);

public sealed record FindingData(string Id, string Fingerprint, string Kind, string Severity, string Title, string Explanation,
                                 IReadOnlyList<SignalData> Signals, IReadOnlyList<string> Usecases, IReadOnlyList<string> Models,
                                 FindingActionData Action, IReadOnlyDictionary<string, object> Params);

public sealed record FindingsData(string? Checked, IReadOnlyList<FindingData> Findings);

/// <summary>One source as GET /api/v1/sources lists it (no secrets): kinds, origin and the effective weight, built-in
/// or external, license and attribution, and its last refresh (rows, records dropped by the schema check, catalog models
/// it has no value for, error).</summary>
public sealed record SourceStatusData(string Id, string Name, IReadOnlyList<string> Kinds, string Origin, bool Enabled, bool BuiltIn,
                                      string? Url, string? License, string? Attribution, string? Homepage, double? Weight, bool Frozen,
                                      string? Updated, string? Note, string? LastRefresh, int Rows, int Dropped, int Unmapped, string? Error,
                                      string? Host = null, bool HostOverridden = false)
{
    /// <summary>The consensus check on this source's values (ADR 0012): judged, downweighted, excluded.</summary>
    public ConsensusStatusData? Consensus { get; init; }
}

/// <summary>How many values of a source the consensus check could judge, downweighted and excluded.</summary>
public sealed record ConsensusStatusData(int Checked, int Downweighted, int Excluded);

public sealed record SourcesData(IReadOnlyList<SourceStatusData> Sources, string? ConfigError);

/// <summary>The result of checking a URL against the Source Protocol v1: the manifest, and per kind the valid items,
/// the dropped ones and the first errors.</summary>
public sealed record KindReport(string Kind, int Items, int Dropped, IReadOnlyList<string> Errors);

public sealed record ValidationReport(string Url, bool Valid, Protocol.SourceManifest? Manifest, IReadOnlyList<KindReport> Kinds, IReadOnlyList<string> Errors);

/// <summary>The effective weights (defaults merged with the Weights section).</summary>
public sealed record WeightsData(
    IReadOnlyDictionary<string, double> Origins,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> UseCases,
    IReadOnlyDictionary<string, object> Signals,
    IReadOnlyDictionary<string, double> Quantization,
    IReadOnlyDictionary<string, object> Ranking,
    IReadOnlyList<string> Anchors,
    string? ConfigError)
{
    /// <summary>Per use case the weight per ability (capability fit).</summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Abilities { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, double>>();
    /// <summary>LocalAI gallery tag -> ability.</summary>
    public IReadOnlyDictionary<string, string> Tags { get; init; } = new Dictionary<string, string>();
    /// <summary>The cross-source consensus check (ADR 0012).</summary>
    public IReadOnlyDictionary<string, object> Consensus { get; init; } = new Dictionary<string, object>();
}
