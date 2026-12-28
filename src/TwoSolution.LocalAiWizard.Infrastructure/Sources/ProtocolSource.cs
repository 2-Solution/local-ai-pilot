using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>An external source that fulfils the Source Protocol v1 at a base URL: GET {base}manifest, results, models,
/// models/{id}, mappings, measurements, capabilities - or the same documents as static files with ".json" (GitHub raw,
/// any web server). Every record is checked against the protocol's JSON Schema (results: Every Eval Ever); invalid
/// records are dropped and counted. Documents are cached for the refresh interval and revalidated with ETags.</summary>
internal sealed class ProtocolSource : ISource
{
    const int MaxErrors = 5;
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = false };
    readonly string baseUrl;
    readonly SafeFetcher fetcher;
    readonly TimeSpan ttl;
    readonly Func<DateTimeOffset> now;
    readonly Dictionary<string, (DateTimeOffset At, string? ETag, byte[] Body, string Url)> cache = [];
    readonly SemaphoreSlim gate = new(1, 1);

    public ProtocolSource(string url, SafeFetcher fetcher, TimeSpan ttl, Func<DateTimeOffset>? now = null)
    {
        baseUrl = url.EndsWith('/') ? url : url + "/";
        this.fetcher = fetcher;
        this.ttl = ttl;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>A document: {base}{name}, else the static {base}{name}.json; cached for the ttl, then revalidated.</summary>
    async Task<JsonNode?> Document(string name, CancellationToken ct, bool required = true)
    {
        await gate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue(name, out var c) && now() - c.At < ttl) return JsonNode.Parse(c.Body);
            foreach (var url in new[] { baseUrl + name, baseUrl + name + ".json" })
            {
                var etag = c.Url == url ? c.ETag : null;
                var f = await fetcher.GetAsync(url, etag, ct);
                if (f.Status == HttpStatusCode.NotFound) continue;
                var body = f.Status == HttpStatusCode.NotModified ? c.Body : f.Body;
                cache[name] = (now(), f.ETag, body, url);
                try { return JsonNode.Parse(body); }
                catch (JsonException e) { throw new InvalidDataException($"{name}: not valid JSON ({e.Message})"); }
            }
            return required ? throw new HttpRequestException($"{name}: HTTP 404 (also {name}.json)", null, HttpStatusCode.NotFound) : null;
        }
        finally { gate.Release(); }
    }

    /// <summary>The items of a list document, each checked against the schema: valid ones deserialised, the others
    /// dropped and counted (with the first errors).</summary>
    static SourceDocument<T> Items<T>(JsonNode? doc, JsonSchema schema, string name)
    {
        var list = doc switch
        {
            JsonArray a => a,
            JsonObject o when o["items"] is JsonArray a => a,
            JsonObject o => new JsonArray(o.DeepClone()),
            _ => throw new InvalidDataException($"{name}: expected a JSON array"),
        };
        var items = new List<T>();
        var errors = new List<string>();
        var dropped = 0;
        for (var i = 0; i < list.Count; i++)
        {
            var errs = schema.Validate(list[i], 3);
            T? item = default;
            if (errs.Count == 0)
            {
                try { item = list[i].Deserialize<T>(Json); }
                catch (JsonException e) { errs = [e.Message]; }
            }
            if (errs.Count > 0 || item is null)
            {
                dropped++;
                if (errors.Count < MaxErrors) errors.Add($"{name}[{i}]: {string.Join("; ", errs)}");
                continue;
            }
            items.Add(item);
        }
        return new SourceDocument<T>(items, dropped, errors);
    }

    public async Task<SourceManifest> ManifestAsync(CancellationToken ct = default)
    {
        var doc = await Document("manifest", ct);
        var errs = ProtocolSchemas.Manifest.Validate(doc);
        if (errs.Count > 0) throw new InvalidDataException("manifest: " + string.Join("; ", errs));
        return doc.Deserialize<SourceManifest>(Json) ?? throw new InvalidDataException("manifest: empty");
    }

    public async Task<SourceDocument<EeeRecord>> ResultsAsync(CancellationToken ct = default)
        => Items<EeeRecord>(await Document("results", ct), ProtocolSchemas.EvalRecord, "results");

    public async Task<SourceDocument<CatalogModel>> ModelsAsync(CancellationToken ct = default)
        => Items<CatalogModel>(await Document("models", ct), ProtocolSchemas.CatalogModel, "models");

    public async Task<ModelMetadata?> ModelAsync(string id, CancellationToken ct = default)
    {
        if (id.Contains("..", StringComparison.Ordinal) || id.StartsWith('/')) return null;
        var path = "models/" + string.Join("/", id.Split('/').Select(Uri.EscapeDataString));
        var doc = await Document(path, ct, required: false);
        if (doc is null) return null;
        var errs = ProtocolSchemas.ModelMetadata.Validate(doc);
        return errs.Count > 0 ? throw new InvalidDataException($"{path}: " + string.Join("; ", errs)) : doc.Deserialize<ModelMetadata>(Json);
    }

    public async Task<SourceDocument<MappingEntry>> MappingsAsync(CancellationToken ct = default)
        => Items<MappingEntry>(await Document("mappings", ct), ProtocolSchemas.Mapping, "mappings");

    public async Task<SourceDocument<MeasurementEntry>> MeasurementsAsync(CancellationToken ct = default)
        => Items<MeasurementEntry>(await Document("measurements", ct), ProtocolSchemas.Measurement, "measurements");

    public async Task<SourceDocument<CapabilityEntry>> CapabilitiesAsync(CancellationToken ct = default)
        => Items<CapabilityEntry>(await Document("capabilities", ct), ProtocolSchemas.Capability, "capabilities");
}
