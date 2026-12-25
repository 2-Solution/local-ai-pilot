using System.Text.Json.Serialization;

namespace TwoSolution.LocalAiPilot.Abstractions.Protocol;

/// <summary>LocalAiPilot Source Protocol v1: what a source delivers (its kinds).</summary>
public static class SourceKinds
{
    public const string Catalog = "catalog", Benchmark = "benchmark", Metadata = "metadata", Mapping = "mapping", Measurement = "measurement",
        Capability = "capability";
    public static readonly IReadOnlyList<string> All = [Catalog, Benchmark, Metadata, Mapping, Measurement, Capability];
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
    [property: JsonPropertyName("homepage"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Homepage = null,
    [property: JsonPropertyName("updated"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Updated = null,
    [property: JsonPropertyName("scaleVersion"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ScaleVersion = null,
    [property: JsonPropertyName("frozen"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Frozen = null,
    [property: JsonPropertyName("description"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description = null)
{
    public const string V1 = "localaipilot-source/1";
}

/// <summary>catalog: GET {base}/models -> one installable model.</summary>
public sealed record CatalogModel(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonPropertyName("baseModel"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BaseModel = null,
    [property: JsonPropertyName("params"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Params = null,
    [property: JsonPropertyName("activeParams"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? ActiveParams = null,
    [property: JsonPropertyName("quant"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Quant = null,
    [property: JsonPropertyName("sizeBytes"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SizeBytes = null,
    [property: JsonPropertyName("contextLength"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ContextLength = null,
    [property: JsonPropertyName("license"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? License = null,
    [property: JsonPropertyName("tags"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Tags = null,
    [property: JsonPropertyName("installRef"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? InstallRef = null,
    [property: JsonPropertyName("sourceUrl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceUrl = null,
    [property: JsonPropertyName("description"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description = null,
    [property: JsonPropertyName("urls"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Urls = null,
    [property: JsonPropertyName("files"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Files = null,
    [property: JsonPropertyName("backend"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Backend = null);

/// <summary>The attention shape for the KV cache.</summary>
public sealed record ArchitectureInfo(
    [property: JsonPropertyName("layers")] int Layers,
    [property: JsonPropertyName("kvHeads")] int KvHeads,
    [property: JsonPropertyName("headDim")] int HeadDim,
    [property: JsonPropertyName("slidingWindow"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SlidingWindow = null,
    [property: JsonPropertyName("slidingShare"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? SlidingShare = null,
    /// <summary>Routed experts of a mixture of experts; 0 = a dense model; absent = not known.</summary>
    [property: JsonPropertyName("experts"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Experts = null,
    /// <summary>Experts used per token.</summary>
    [property: JsonPropertyName("activeExperts"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ActiveExperts = null);

/// <summary>A base model of a repository and how it derives (quantized, finetune, adapter, merge).</summary>
public sealed record BaseModelRef(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("relation"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Relation = null);

/// <summary>metadata: GET {base}/models/{id} -> facts about one model.</summary>
public sealed record ModelMetadata(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("baseModel"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? BaseModel = null,
    [property: JsonPropertyName("architecture"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ArchitectureInfo? Architecture = null,
    [property: JsonPropertyName("params"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Params = null,
    [property: JsonPropertyName("releaseDate"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReleaseDate = null,
    [property: JsonPropertyName("license"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? License = null,
    [property: JsonPropertyName("sourceUrl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceUrl = null,
    [property: JsonPropertyName("baseModels"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<BaseModelRef>? BaseModels = null);

/// <summary>mapping: GET {base}/mappings -> a name (as a benchmark or catalog knows it) and the canonical model id.</summary>
public sealed record MappingEntry(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("canonicalId")] string CanonicalId,
    [property: JsonPropertyName("confidence"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Confidence = null);

public sealed record HardwareInfo(
    [property: JsonPropertyName("gpu"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Gpu = null,
    [property: JsonPropertyName("vramGb"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? VramGb = null,
    [property: JsonPropertyName("ramGb"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? RamGb = null,
    [property: JsonPropertyName("bandwidthGbs"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? BandwidthGbs = null);

/// <summary>measurement: GET {base}/measurements -> a speed measurement on given hardware.</summary>
public sealed record MeasurementEntry(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("tokPerSec")] double TokPerSec,
    [property: JsonPropertyName("quant"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Quant = null,
    [property: JsonPropertyName("hardware"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HardwareInfo? Hardware = null,
    [property: JsonPropertyName("ctx"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Ctx = null,
    [property: JsonPropertyName("measuredAt"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MeasuredAt = null,
    [property: JsonPropertyName("sourceUrl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceUrl = null);

/// <summary>capability: GET {base}/capabilities -> what a model can do: has, absent or unknown per ability (code, tools,
/// reasoning, long, translate, creative, vision, chat), with the origin, the evidence (tag, description, config, probe,
/// benchmark) and a link.</summary>
public sealed record CapabilityEntry(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("capability")] string Capability,
    [property: JsonPropertyName("value")] string Value,
    [property: JsonPropertyName("origin"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Origin = null,
    [property: JsonPropertyName("evidence"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Evidence = null,
    [property: JsonPropertyName("sourceUrl"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceUrl = null);
