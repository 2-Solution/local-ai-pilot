using System.Globalization;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>What every connector shares: the safety limits, the clock, the data folder, a test handler.</summary>
internal sealed record ConnectorContext(Func<Uri, bool> Allowed, TimeSpan Timeout, long MaxBytes, string DataDir,
                                        HttpMessageHandler? Handler = null, Func<DateTimeOffset>? Clock = null)
{
    public DateTimeOffset Now => (Clock ?? (() => DateTimeOffset.UtcNow))();
    public SafeFetcher Fetcher(string? key = null, IReadOnlyDictionary<string, string>? headers = null) => new(Allowed, key, Timeout, MaxBytes, Handler, headers);
}

/// <summary>A built-in connector: implements the Source Protocol v1 for one upstream (Epoch AI, LMArena, ...). Kinds
/// it does not deliver throw NotSupportedException. Documents are cached for a while (an upstream is never hit per
/// request).</summary>
internal abstract class Connector : ISource
{
    public static readonly TimeSpan DocumentTtl = TimeSpan.FromHours(6);
    readonly Dictionary<string, (DateTimeOffset At, object Value)> cache = [];
    readonly SemaphoreSlim gate = new(1, 1);

    protected Connector(ConnectorContext ctx) => Ctx = ctx;
    protected ConnectorContext Ctx { get; }
    protected abstract SourceManifest Manifest { get; }

    public virtual Task<SourceManifest> ManifestAsync(CancellationToken ct = default) => Task.FromResult(Manifest);
    public virtual Task<SourceDocument<EeeRecord>> ResultsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public virtual Task<SourceDocument<CatalogModel>> ModelsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public virtual Task<ModelMetadata?> ModelAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
    public virtual Task<SourceDocument<MappingEntry>> MappingsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public virtual Task<SourceDocument<MeasurementEntry>> MeasurementsAsync(CancellationToken ct = default) => throw new NotSupportedException();
    public virtual Task<SourceDocument<CapabilityEntry>> CapabilitiesAsync(CancellationToken ct = default) => throw new NotSupportedException();

    /// <summary>The value of `key`, computed at most once per `ttl` (failures are not cached).</summary>
    protected async Task<T> Cached<T>(string key, TimeSpan ttl, Func<Task<T>> compute, CancellationToken ct) where T : class
    {
        await gate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue(key, out var c) && Ctx.Now - c.At < ttl) return (T)c.Value;
            var v = await compute();
            cache[key] = (Ctx.Now, v);
            return v;
        }
        finally { gate.Release(); }
    }

    /// <summary>The base URL with the connector's path: an overridden base (mirror, proxy) keeps the path.</summary>
    protected static string Join(string baseUrl, string path) => baseUrl.TrimEnd('/') + "/" + path.TrimStart('/');
}

/// <summary>Builds Every Eval Ever records (schema 0.3.0) for the built-in benchmark connectors.</summary>
internal static class Eee
{
    public static string Unix(DateTimeOffset t) => t.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);

    public static EeeResult Result(string evaluationName, string datasetUrl, double score, double? maxScore, string? sourceUrl, string? date,
                                   string? variant = null, string? description = null)
    {
        var details = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(sourceUrl)) details["source_url"] = sourceUrl;
        if (!string.IsNullOrWhiteSpace(variant)) details["variant"] = variant;
        return new EeeResult(evaluationName, new EeeSourceData(evaluationName, "url", [datasetUrl]),
            new EeeMetricConfig(false, description, MinScore: maxScore is null ? null : 0, MaxScore: maxScore),
            new EeeScoreDetails(score, details.Count == 0 ? null : details), EvaluationTimestamp: string.IsNullOrWhiteSpace(date) ? null : date);
    }

    /// <summary>One record per model (and per evaluator relationship): first_party when the vendor reported it.</summary>
    public static IReadOnlyList<EeeRecord> Records(string sourceId, string sourceName, string organization, string? organizationUrl,
        IEnumerable<(string Model, bool FirstParty, EeeResult Result)> rows, DateTimeOffset now)
    {
        var unix = Unix(now);
        return [.. rows.GroupBy(r => (r.Model, r.FirstParty)).Select(g => new EeeRecord(
            EeeRecord.SchemaVersionWritten, $"{sourceId}/{g.Key.Model}/{unix}{(g.Key.FirstParty ? "/first_party" : "")}", unix,
            new EeeSourceMetadata(sourceName, "documentation", organization, g.Key.FirstParty ? "first_party" : "third_party", organizationUrl),
            new EeeModelInfo(g.Key.Model, g.Key.Model, new Dictionary<string, string> { ["deployment_type"] = "unknown", ["model_availability"] = "unknown" }),
            new EeeLibrary(sourceId, "unknown"),
            [.. g.Select(x => x.Result)]))];
    }
}
