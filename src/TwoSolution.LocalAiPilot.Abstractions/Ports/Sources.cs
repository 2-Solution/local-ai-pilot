namespace TwoSolution.LocalAiPilot.Abstractions.Ports;

/// <summary>What a source provides (its role): each category has its own config section, schema and port.</summary>
public static class SourceCategories
{
    public const string Catalogs = "catalogs", Benchmarks = "benchmarks", Metadata = "metadata", Mappings = "mappings",
        Tables = "tables", Measurements = "measurements";
    /// <summary>Own run statistics, tool probe and user ratings: internal signals, never configured, listed alongside.</summary>
    public const string Own = "own";
    public static readonly IReadOnlyList<string> Configurable = [Catalogs, Benchmarks, Metadata, Mappings, Tables, Measurements];
}

/// <summary>Who produced a source's values (sets its default trust, see the domain's SourceOrigin).</summary>
public static class SourceOrigins
{
    public const string Independent = "independent", Vendor = "vendor", Community = "community", Curated = "curated", Own = "own";
    public static readonly IReadOnlyList<string> All = [Independent, Vendor, Community, Curated, Own];
}

/// <summary>Name normalisation rules of a generic source: applied to the model names before matching.</summary>
public sealed record NameRules(bool Lowercase = false, IReadOnlyList<string>? StripSuffixes = null, IReadOnlyDictionary<string, string>? Replace = null);

/// <summary>Where a generic adapter finds its values: CSV column names, or JSON paths ($.a.b[*].c) relative to a row.</summary>
public sealed record SourceMapping(string? Rows = null, string? Model = null, string? Score = null, string? Date = null, string? Variant = null,
                                   string? Url = null, string? Benchmark = null, string? Vendor = null, string? From = null, string? To = null,
                                   string? Hardware = null, NameRules? Names = null);

/// <summary>One benchmark a source provides: key (the benchmark id is source id + "." + key), name, the use cases it
/// speaks for with weights ("general" = the general profile), direction, an optional maximum (lower-is-better values
/// become max - value), anchor rank, page link; for zips the file, for generic sources the value of the Benchmark column
/// that selects its rows (Match) and a mapping that overrides the source's.</summary>
public sealed record BenchmarkDefinition(string Key, string Name, IReadOnlyDictionary<string, double> UseCases, bool HigherIsBetter = true,
                                         double? ScaleMax = null, int? Anchor = null, string? Url = null, string? File = null,
                                         string? Match = null, SourceMapping? Mapping = null);

/// <summary>A configured source, as the adapters see it (never carries a secret: keys stay in the fetcher).</summary>
public sealed record SourceDefinition(
    string Id, string Name, string Category, string Type, string Origin, bool Enabled,
    string? Url = null, string? File = null, string? License = null, string? Attribution = null, string? Homepage = null,
    string? ModelLinkTemplate = null, double? Weight = null, bool Frozen = false, string? ScaleVersion = null, string? AsOf = null,
    double? Cap = null, TimeSpan? Refresh = null, int TimeoutSeconds = 60, long MaxBytes = 100_000_000,
    IReadOnlyList<BenchmarkDefinition>? Benchmarks = null, SourceMapping? Mapping = null,
    IReadOnlyDictionary<string, string>? Settings = null, string? Note = null)
{
    public string Setting(string key, string fallback = "")
        => Settings is not null && Settings.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

    /// <summary>The link of a model's entry: the template with {model} (and {benchmark}) filled in, else the homepage.</summary>
    public string LinkOf(string model, string? benchmark = null)
        => string.IsNullOrWhiteSpace(ModelLinkTemplate) ? Homepage ?? Url ?? ""
           : ModelLinkTemplate.Replace("{model}", Uri.EscapeDataString(model), StringComparison.Ordinal)
                              .Replace("{benchmark}", Uri.EscapeDataString(benchmark ?? ""), StringComparison.Ordinal);
}

/// <summary>A fetched document with the server's Last-Modified date.</summary>
public sealed record FetchResult(byte[] Body, DateTimeOffset? LastModified);

/// <summary>Fetches a source's data safely: https only (http for listed internal hosts), no redirect to another host,
/// size and time limits, the source's key added as configured, local files only below the allowed folders.</summary>
public interface ISourceFetcher
{
    Task<FetchResult> GetAsync(string urlOrFile, CancellationToken ct = default);
}

/// <summary>The code extension point: an adapter type for benchmark sources, registered by Type through DI.</summary>
public interface IBenchmarkSourceFactory
{
    string Type { get; }
    IBenchmarkSource Create(SourceDefinition definition, ISourceFetcher fetcher);
}

/// <summary>One alias: a name (as a benchmark or catalog knows it) and the model or repository it stands for.</summary>
public sealed record AliasData(string Name, string Target);

/// <summary>Name -> base model / repository / alias tables (the own override table, whichllm's aa_names).</summary>
public interface IMappingSource
{
    SourceDefinition Definition { get; }
    Task<IReadOnlyList<AliasData>> ReadAsync(CancellationToken ct = default);
}

/// <summary>A file rated as a better quantization type by an independent measurement (whichllm quant_quality).</summary>
public sealed record QuantRatingData(string Repository, string Quant, string RatedAs, string? Source = null);

public sealed record TableData(IReadOnlyList<QuantRatingData> QuantRatings, int Rows);

/// <summary>Reference tables (quantization ratings, ...).</summary>
public interface ITableSource
{
    SourceDefinition Definition { get; }
    Task<TableData> ReadAsync(CancellationToken ct = default);
}

/// <summary>An external speed measurement of a model on some hardware.</summary>
public sealed record MeasurementData(string Model, double TokS, string? Hardware = null, string? Url = null, string? Date = null);

public interface IMeasurementSource
{
    SourceDefinition Definition { get; }
    Task<IReadOnlyList<MeasurementData>> ReadAsync(CancellationToken ct = default);
}

/// <summary>The configured sources of all categories, current after a config reload (a reload with an invalid config
/// keeps the last valid set and reports the error).</summary>
public interface ISourceRegistry
{
    IReadOnlyList<SourceDefinition> Definitions { get; }
    ICatalogSource Catalog { get; }
    IModelMetadataSource Metadata { get; }
    IReadOnlyList<IBenchmarkSource> Benchmarks { get; }
    IReadOnlyList<IMappingSource> Mappings { get; }
    IReadOnlyList<ITableSource> Tables { get; }
    IReadOnlyList<IMeasurementSource> Measurements { get; }
    string? ConfigError { get; }
}
