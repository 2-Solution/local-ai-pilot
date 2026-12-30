using TwoSolution.LocalAiWizard.Abstractions.Protocol;

namespace TwoSolution.LocalAiWizard.Abstractions.Ports;

/// <summary>A protocol document as read: its valid items, how many were dropped by the schema check, and the first
/// errors (for the source's status and the validate endpoint).</summary>
public sealed record SourceDocument<T>(IReadOnlyList<T> Items, int Dropped = 0, IReadOnlyList<string>? Errors = null)
{
    public static SourceDocument<T> Of(IReadOnlyList<T> items) => new(items);
}

/// <summary>A source that fulfils the LocalAI-Wizard Source Protocol v1: a built-in connector (Epoch AI, LMArena, ...)
/// or an external URL. Methods of kinds the manifest does not list throw NotSupportedException.</summary>
public interface ISource
{
    Task<SourceManifest> ManifestAsync(CancellationToken ct = default);
    Task<SourceDocument<EeeRecord>> ResultsAsync(CancellationToken ct = default);
    Task<SourceDocument<CatalogModel>> ModelsAsync(CancellationToken ct = default);
    Task<ModelMetadata?> ModelAsync(string id, CancellationToken ct = default);
    Task<SourceDocument<MappingEntry>> MappingsAsync(CancellationToken ct = default);
    Task<SourceDocument<MeasurementEntry>> MeasurementsAsync(CancellationToken ct = default);
    Task<SourceDocument<CapabilityEntry>> CapabilitiesAsync(CancellationToken ct = default);
}

/// <summary>A source as configured: its id, whether it is on, built-in or external (Url), the operator's weight
/// (0-1, lowers the origin's) and refresh interval, and the source itself. Never carries a key.</summary>
/// <summary>A source as configured: its id, on or off, built-in or external, the effective host (no secrets) and
/// whether it is the default or overridden, the operator's weight (0-1, lowers the origin's), the refresh interval, the
/// kinds it delivers (built-ins: known; external: from its manifest) and the source itself. Never carries a key.</summary>
public sealed record ConfiguredSource(string Id, bool Enabled, bool BuiltIn, string? Url, double? Weight, TimeSpan Refresh, ISource Source,
                                      IReadOnlyList<string> Kinds, string? Note = null, string? Host = null, bool HostOverridden = false);

/// <summary>The configured sources, current after a config reload (an invalid reload keeps the last valid set and
/// reports the error); opens an arbitrary URL for the validate endpoint.</summary>
public interface ISourceRegistry
{
    IReadOnlyList<ConfiguredSource> Sources { get; }
    string? ConfigError { get; }
    /// <summary>The built-in connectors (served under /sources/{id}/...), enabled or not.</summary>
    IReadOnlyList<ConfiguredSource> BuiltIns { get; }
    ISource Open(string url);
}

/// <summary>The code extension point: further built-in connectors, registered through DI.</summary>
public interface ISourceConnectorFactory
{
    string Id { get; }
    IReadOnlyList<string> Kinds { get; }
    ISource Create();
}
