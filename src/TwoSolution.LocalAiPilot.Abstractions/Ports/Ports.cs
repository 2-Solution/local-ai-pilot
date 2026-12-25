using TwoSolution.LocalAiPilot.Abstractions.Contracts;

namespace TwoSolution.LocalAiPilot.Abstractions.Ports;


/// <summary>One catalog entry as a catalog source reads it (the LocalAI gallery: GET /models/available).</summary>
public sealed record CatalogEntry(string Name, string Description, IReadOnlyList<string> Tags, string Size, IReadOnlyList<string> Urls,
                                  IReadOnlyList<string> Files, string? License = null, int? ContextSize = null, string? Backend = null);

public sealed record CatalogResult(string Source, bool Enabled, bool Connected, string? Error, IReadOnlyList<CatalogEntry> Entries, string? Refreshed);

/// <summary>The catalog of installable models; the LocalAI gallery is the first adapter, others can follow.</summary>
public interface ICatalogSource
{
    Task<CatalogResult> ReadAsync(CancellationToken ct = default);
}

public sealed record ModelConfigData(string Backend = "", double? GpuMemoryUtilization = null, int? ContextSize = null,
                                     IReadOnlyList<string>? FailoverTargets = null, double? KvBytes = null);

public sealed record RuntimeSettingsData(bool SingleBackend, int? MaxActiveBackends);

public sealed record JobData(double? Progress, bool Done, string? Error, double? CurrentBytes = null, double? TotalBytes = null);

/// <summary>The model runtime (LocalAI): installed models, configs, downloads, loading, the routed chain, probes.</summary>
public interface IModelRuntime
{
    bool Enabled { get; }
    bool ChainConfigured { get; }
    IReadOnlyList<string> CloudModels { get; }
    Task<bool> ReachableAsync(CancellationToken ct = default);
    Task<IReadOnlyList<string>> InstalledAsync(CancellationToken ct = default);
    Task<ModelConfigData?> ConfigAsync(string name, CancellationToken ct = default);
    Task<RuntimeSettingsData?> SettingsAsync(CancellationToken ct = default);
    Task<string?> ApplyAsync(string name, CancellationToken ct = default);
    Task<JobData> JobAsync(string uuid, CancellationToken ct = default);
    Task CancelAsync(string uuid, CancellationToken ct = default);
    Task UnloadAsync(string name, CancellationToken ct = default);
    Task LoadAsync(string name, CancellationToken ct = default);
    Task WarmAsync(string name, CancellationToken ct = default);
    /// <summary>One tool-call request through the model's chat template: true when a valid tool call comes back.</summary>
    Task<bool> ToolCallAsync(string name, CancellationToken ct = default);
    /// <summary>The failover targets of the routed chain, or null when it cannot be read.</summary>
    Task<IReadOnlyList<string>?> ChainTargetsAsync(CancellationToken ct = default);
    Task PostChainAsync(string fallback, CancellationToken ct = default);
}

public sealed record GpuData(int Index, string Name, double MemTotalMb, double MemUsedMb, double? BandwidthGbs = null);

public sealed record MachineData(IReadOnlyList<GpuData> Gpus, double? RamGb, double? RamUsedGb, double? RamBwGbs = null);

public sealed record RunStatsData(int Runs, double? Success, double? SuccessLow, double? SuccessHigh, double? TokS = null);

/// <summary>The privileged steps, done by the host application (never by this service): machine facts, what runs,
/// own run statistics, the default model, the persisted fallback, the fallback's placement.</summary>
public interface IHostActions
{
    bool Configured { get; }
    Task<MachineData?> MachineAsync(CancellationToken ct = default);
    Task<ActiveData?> ActiveAsync(CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, RunStatsData>> RunStatsAsync(CancellationToken ct = default);
    Task<string> SetDefaultAsync(string model, CancellationToken ct = default);
    Task<string> SetFallbackAsync(string model, CancellationToken ct = default);
    Task PlaceAsync(string model, double? ramGb, CancellationToken ct = default);
}

/// <summary>A benchmark source as a snapshot keeps it: identity, link, license and attribution, the date of its data,
/// frozen/cap, its origin and weight, and its benchmark definitions (the profiles are built from them).</summary>
public sealed record SourceInfo(string Id, string Name, string Url, string License, string AsOf, bool Frozen = false, double? Cap = null,
                                string Origin = "independent", double? Weight = null, string? Attribution = null,
                                IReadOnlyList<BenchmarkDefinition>? Benchmarks = null, string Type = "", string Category = SourceCategories.Benchmarks);

public sealed record BenchmarkRowData(string SourceId, string Benchmark, string Model, double Raw, string Url = "", string Date = "",
                                      bool VendorOnly = false, string Variant = "");

public sealed record SourceData(SourceInfo Source, IReadOnlyList<BenchmarkRowData> Rows);

/// <summary>A benchmark source (Epoch AI, LMArena, BFCL, a user's CSV ...). Disabled sources are never fetched.</summary>
public interface IBenchmarkSource
{
    SourceDefinition Definition { get; }
    Task<SourceData> FetchAsync(CancellationToken ct = default);
}

public sealed record ArchitectureData(int Layers, int KvHeads, int HeadDim, int? SlidingWindow = null, double SlidingShare = 0);

public sealed record BaseModelData(string Repository, string Relation);

public sealed record RepositoryData(string Id, IReadOnlyList<BaseModelData> BaseModels, string? CreatedAt = null, ArchitectureData? Architecture = null);

/// <summary>Model metadata (Hugging Face: cardData.base_model, base_model tags, createdAt, config.json).</summary>
public interface IModelMetadataSource
{
    Task<RepositoryData?> GetAsync(string repository, CancellationToken ct = default);
}

/// <summary>The last refresh of one source: when, how many rows, how many catalog models it has no value for, the error.</summary>
public sealed record SourceRunData(string? LastRefresh, int Rows, int Unmapped, string? Error, bool Refused = false);

public sealed record SnapshotData(string Fetched, IReadOnlyList<SourceData> Sources, IReadOnlyList<string> Refused, IReadOnlyList<string> Unmapped,
                                  IReadOnlyDictionary<string, SourceRunData>? Runs = null);

/// <summary>The service's files: state, snapshot, metadata cache, findings.</summary>
public interface IStateStore
{
    Task<StateData?> LoadStateAsync(CancellationToken ct = default);
    Task SaveStateAsync(StateData state, CancellationToken ct = default);
    Task<SnapshotData?> LoadSnapshotAsync(CancellationToken ct = default);
    Task SaveSnapshotAsync(SnapshotData snapshot, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, RepositoryData>> LoadMetadataAsync(CancellationToken ct = default);
    Task SaveMetadataAsync(IReadOnlyDictionary<string, RepositoryData> metadata, CancellationToken ct = default);
    Task<FindingsData?> LoadFindingsAsync(CancellationToken ct = default);
    Task SaveFindingsAsync(FindingsData findings, CancellationToken ct = default);
}

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public interface IIdGenerator
{
    string NewId();
}
