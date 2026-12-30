using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>One built-in connector: id, kinds, default host, whether it is on by default, and how it is made.</summary>
internal sealed record BuiltIn(string Id, IReadOnlyList<string> Kinds, string? DefaultHost, bool DefaultEnabled,
                               Func<ConnectorContext, SourceRefOptions, ISource> Create);

/// <summary>The configured sources, rebuilt when the options change (IOptionsMonitor, no restart): a built-in id gives
/// its connector (default host or the configured Url), any other id an external ProtocolSource. Built-ins not listed
/// keep their default on/off state. An invalid configuration keeps the last valid set and reports the error.</summary>
internal sealed class SourceRegistry : ISourceRegistry
{
    readonly Func<SourcesOptions> options;
    readonly Func<string> dataDir;
    readonly IInferenceSystem inference;
    readonly InferenceOptions inferenceOptions;
    readonly HttpMessageHandler? handler;
    readonly Func<DateTimeOffset>? clock;
    readonly IReadOnlyList<ISourceConnectorFactory> extra;
    readonly object sync = new();
    readonly Dictionary<string, (string Signature, ISource Source)> made = [];
    SourcesOptions? builtFrom;
    IReadOnlyList<ConfiguredSource> sources = [];
    IReadOnlyList<ConfiguredSource> builtIns = [];
    string? error;

    public SourceRegistry(Func<SourcesOptions> options, Func<string> dataDir, IInferenceSystem inference, InferenceOptions inferenceOptions,
                          IEnumerable<ISourceConnectorFactory>? extra = null, HttpMessageHandler? handler = null, Func<DateTimeOffset>? clock = null)
    {
        this.options = options;
        this.dataDir = dataDir;
        this.inference = inference;
        this.inferenceOptions = inferenceOptions;
        this.extra = [.. extra ?? []];
        this.handler = handler;
        this.clock = clock;
    }

    /// <summary>The built-in connectors with their defaults.</summary>
    public IReadOnlyList<BuiltIn> Catalog => [.. Defaults(), .. extra.Select(f => new BuiltIn(f.Id, f.Kinds, null, true, (_, _) => f.Create()))];

    public static IReadOnlyList<BuiltIn> Defaults() =>
    [
        new(GalleryConnector.Id, [SourceKinds.Catalog, SourceKinds.Capability], null, true, (_, _) => throw new InvalidOperationException("made by the registry")),
        new(EpochConnector.Id, [SourceKinds.Benchmark], EpochConnector.DefaultBase, true, (c, o) => new EpochConnector(c, o.Url)),
        new(LmArenaConnector.Id, [SourceKinds.Benchmark], LmArenaConnector.DefaultBase, true,
            (c, o) => new LmArenaConnector(c, o.Endpoints.GetValueOrDefault("datasets") ?? o.Url)),
        new(BfclConnector.Id, [SourceKinds.Benchmark], BfclConnector.DefaultBase, true, (c, o) => new BfclConnector(c, o.Url)),
        new(ArtificialAnalysisConnector.Id, [SourceKinds.Benchmark], ArtificialAnalysisConnector.DefaultBase, false,
            (c, o) => new ArtificialAnalysisConnector(c, o.Url, o.Key())),
        new(HuggingFaceConnector.Id, [SourceKinds.Metadata], HuggingFaceConnector.DefaultBase, true,
            (c, o) => new HuggingFaceConnector(c, o.Endpoints.GetValueOrDefault("api") ?? o.Url, o.Key())),
        new(WhichllmConnector.Id, [SourceKinds.Mapping], null, true, (c, o) => new WhichllmConnector(c, o.Url)),
        new(WhichllmDataConnector.Id, [SourceKinds.Benchmark, SourceKinds.Mapping, SourceKinds.Measurement], WhichllmDataConnector.DefaultBase, true,
            (c, o) => new WhichllmDataConnector(c, o.Url)),
        new(OverridesConnector.Id, [SourceKinds.Mapping], null, true, (c, _) => new OverridesConnector(c)),
    ];

    public static IReadOnlyList<string> BuiltInIds => [.. Defaults().Select(b => b.Id)];

    ConnectorContext Context(SourcesOptions o)
        => new(o.Allowed, TimeSpan.FromSeconds(o.TimeoutSeconds), o.MaxBytes, dataDir(), handler, clock);

    ISource Make(BuiltIn b, SourcesOptions o, SourceRefOptions r)
    {
        var sig = $"{r.Url}|{string.Join(",", r.Endpoints.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value))}|{(r.Key() ?? "").GetHashCode()}|{o.TimeoutSeconds}|{o.MaxBytes}|{string.Join(",", o.AllowHttp)}";
        if (made.TryGetValue(b.Id, out var m) && m.Signature == sig) return m.Source;
        ISource s;
        if (b.Id == GalleryConnector.Id)
        {
            // the gallery comes from the inference system unless the source has its own Url
            var inf = string.IsNullOrWhiteSpace(r.Url) ? inference
                : new LocalAiClient(new InferenceOptions { BaseUrl = r.Url, ApiKey = r.Key() ?? inferenceOptions.ApiKey, GalleryRefresh = inferenceOptions.GalleryRefresh,
                                                           TimeoutSeconds = inferenceOptions.TimeoutSeconds }, new ChainOptions(), handler);
            s = new GalleryConnector(Context(o), inf);
        }
        else s = b.Create(Context(o), r);
        made[b.Id] = (sig, s);
        return s;
    }

    ISource External(string id, SourcesOptions o, SourceRefOptions r, TimeSpan refresh)
    {
        var sig = $"ext|{r.Url}|{(r.Key() ?? "").GetHashCode()}|{o.TimeoutSeconds}|{o.MaxBytes}|{refresh}";
        if (made.TryGetValue(id, out var m) && m.Signature == sig) return m.Source;
        var s = new ProtocolSource(r.Url!, new SafeFetcher(o.Allowed, r.Key(), TimeSpan.FromSeconds(o.TimeoutSeconds), o.MaxBytes, handler), refresh, clock);
        made[id] = (sig, s);
        return s;
    }

    void Refresh()
    {
        SourcesOptions o;
        try { o = options(); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            lock (sync) error = "configuration not applied, the last valid one stays: " + e.Message;
            return;
        }
        lock (sync)
        {
            if (ReferenceEquals(o, builtFrom)) return;
            var errs = o.Validate([.. Catalog.Select(b => b.Id)]);
            if (errs.Count > 0 && builtFrom is not null) { error = "configuration not applied, the last valid one stays: " + string.Join("; ", errs); return; }
            error = errs.Count > 0 ? string.Join("; ", errs) : null;
            var list = new List<ConfiguredSource>();
            var bis = new List<ConfiguredSource>();
            foreach (var b in Catalog)
            {
                var has = o.Items.TryGetValue(b.Id, out var r);
                r ??= new SourceRefOptions { Enabled = b.DefaultEnabled };
                var src = Make(b, o, r);
                var overridden = !string.IsNullOrWhiteSpace(r.Url) || r.Endpoints.Count > 0;
                var host = HostOf(overridden ? r.Endpoints.Values.FirstOrDefault() ?? r.Url : b.Id == GalleryConnector.Id ? inferenceOptions.BaseUrl : b.DefaultHost);
                var cs = new ConfiguredSource(b.Id, has ? r.Enabled : b.DefaultEnabled, true, null, r.Weight, r.Refresh ?? o.DefaultRefresh, src, b.Kinds,
                                              r.Note, host, overridden);
                bis.Add(cs);
                list.Add(cs);
            }
            foreach (var (id, r) in o.Items.Where(k => !Catalog.Any(b => b.Id == k.Key)).OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (string.IsNullOrWhiteSpace(r.Url)) continue;
                var refresh = r.Refresh ?? o.DefaultRefresh;
                list.Add(new ConfiguredSource(id, r.Enabled, false, Redacted(r.Url), r.Weight, refresh, External(id, o, r, refresh), [], r.Note, HostOf(r.Url), true));
            }
            sources = list;
            builtIns = bis;
            builtFrom = o;
        }
    }

    static string? HostOf(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Authority}" : null;

    /// <summary>The URL without query string (a key in a query never shows).</summary>
    static string Redacted(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Path) : url;

    public IReadOnlyList<ConfiguredSource> Sources { get { Refresh(); lock (sync) return sources; } }
    public IReadOnlyList<ConfiguredSource> BuiltIns { get { Refresh(); lock (sync) return builtIns; } }
    public string? ConfigError { get { Refresh(); lock (sync) return error; } }

    public ISource Open(string url)
    {
        var o = options();
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || !o.Allowed(u)) throw new ArgumentException("url must use https (http only for hosts in SourceSettings:AllowHttp)");
        return new ProtocolSource(url, new SafeFetcher(o.Allowed, null, TimeSpan.FromSeconds(o.TimeoutSeconds), o.MaxBytes, handler), TimeSpan.Zero, clock);
    }
}
