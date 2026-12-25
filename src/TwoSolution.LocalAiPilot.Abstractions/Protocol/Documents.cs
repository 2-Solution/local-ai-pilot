using System.Text.Json.Serialization;

namespace TwoSolution.LocalAiPilot.Abstractions.Protocol;

/// <summary>LocalAiPilot Source Protocol v1: what a source delivers (its kinds).</summary>
public static class SourceKinds
{
    public const string Catalog = "catalog", Benchmark = "benchmark", Metadata = "metadata", Mapping = "mapping", Measurement = "measurement";
    public static readonly IReadOnlyList<string> All = [Catalog, Benchmark, Metadata, Mapping, Measurement];
}

/// <summary>Who produced a source's values; sets the default trust (Weights:Origins).</summary>
public static class SourceOrigins
{
    public const string Independent = "independent", Vendor = "vendor", Community = "community", Curated = "curated", Own = "own";
    public static readonly IReadOnlyList<string> All = [Independent, Vendor, Community, Curated, Own];
}

/// <summary>GET {base}/manifest: who the source is and what it delivers.</summary>
public sealed record SourceManifest(
    [property: JsonPropertyName("protocol")] string Protocol,
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("kinds")] IReadOnlyList<string> Kinds,
    [property: JsonPropertyName("origin")] string Origin,
    [property: JsonPropertyName("license")] string License,
    [property: JsonPropertyName("attribution")] string Attribution,
    [property: JsonPropertyName("homepage")] string? Homepage = null,
    [property: JsonPropertyName("updated")] string? Updated = null,
    [property: JsonPropertyName("scaleVersion")] string? ScaleVersion = null,
    [property: JsonPropertyName("frozen")] bool? Frozen = null,
    [property: JsonPropertyName("description")] string? Description = null)
{
    public const string V1 = "localaipilot-source/1";
}

/// <summary>catalog: GET {base}/models -> one installable model.</summary>
public sealed record CatalogModel(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("baseModel")] string? BaseModel = null,
    [property: JsonPropertyName("params")] double? Params = null,
    [property: JsonPropertyName("activeParams")] double? ActiveParams = null,
    [property: JsonPropertyName("quant")] string? Quant = null,
    [property: JsonPropertyName("sizeBytes")] long? SizeBytes = null,
    [property: JsonPropertyName("contextLength")] int? ContextLength = null,
    [property: JsonPropertyName("license")] string? License = null,
    [property: JsonPropertyName("tags")] IReadOnlyList<string>? Tags = null,
    [property: JsonPropertyName("installRef")] string? InstallRef = null,
    [property: JsonPropertyName("sourceUrl")] string? SourceUrl = null,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("urls")] IReadOnlyList<string>? Urls = null,
    [property: JsonPropertyName("files")] IReadOnlyList<string>? Files = null,
    [property: JsonPropertyName("backend")] string? Backend = null);

/// <summary>The attention shape for the KV cache.</summary>
public sealed record ArchitectureInfo(
    [property: JsonPropertyName("layers")] int Layers,
    [property: JsonPropertyName("kvHeads")] int KvHeads,
    [property: JsonPropertyName("headDim")] int HeadDim,
    [property: JsonPropertyName("slidingWindow")] int? SlidingWindow = null,
    [property: JsonPropertyName("slidingShare")] double? SlidingShare = null);

/// <summary>A base model of a repository and how it derives (quantized, finetune, adapter, merge).</summary>
public sealed record BaseModelRef(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("relation")] string? Relation = null);

/// <summary>metadata: GET {base}/models/{id} -> facts about one model.</summary>
public sealed record ModelMetadata(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("baseModel")] string? BaseModel = null,
    [property: JsonPropertyName("architecture")] ArchitectureInfo? Architecture = null,
    [property: JsonPropertyName("params")] double? Params = null,
    [property: JsonPropertyName("releaseDate")] string? ReleaseDate = null,
    [property: JsonPropertyName("license")] string? License = null,
    [property: JsonPropertyName("sourceUrl")] string? SourceUrl = null,
    [property: JsonPropertyName("baseModels")] IReadOnlyList<BaseModelRef>? BaseModels = null);

/// <summary>mapping: GET {base}/mappings -> a name (as a benchmark or catalog knows it) and the canonical model id.</summary>
public sealed record MappingEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("canonicalId")] string CanonicalId,
    [property: JsonPropertyName("confidence")] double? Confidence = null);

public sealed record HardwareInfo(
    [property: JsonPropertyName("gpu")] string? Gpu = null,
    [property: JsonPropertyName("vramGb")] double? VramGb = null,
    [property: JsonPropertyName("ramGb")] double? RamGb = null,
    [property: JsonPropertyName("bandwidthGbs")] double? BandwidthGbs = null);

/// <summary>measurement: GET {base}/measurements -> a speed measurement on given hardware.</summary>
public sealed record MeasurementEntry(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("tokPerSec")] double TokPerSec,
    [property: JsonPropertyName("quant")] string? Quant = null,
    [property: JsonPropertyName("hardware")] HardwareInfo? Hardware = null,
    [property: JsonPropertyName("ctx")] int? Ctx = null,
    [property: JsonPropertyName("measuredAt")] string? MeasuredAt = null,
    [property: JsonPropertyName("sourceUrl")] string? SourceUrl = null);
