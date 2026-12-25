using TwoSolution.LocalAiPilot.Abstractions.Contracts;
using TwoSolution.LocalAiPilot.Abstractions.Ports;
using TwoSolution.LocalAiPilot.Domain;

namespace TwoSolution.LocalAiPilot.Application;

/// <summary>The ports every use case may need, wired once by the composition root.</summary>
public sealed record PilotPorts(IModelRuntime Runtime, IHostActions Host, IStateStore Store, ISourceRegistry Sources, IClock Clock, IIdGenerator Ids)
{
    public ICatalogSource Catalog => Sources.Catalog;
    public IModelMetadataSource Metadata => Sources.Metadata;
}

/// <summary>Serialises every read-modify-write of the state (the routes and the background rounds write it).</summary>
internal static class StateGate
{
    static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<AdvisorState> ReadAsync(IStateStore store, CancellationToken ct)
        => Mapping.ToDomain(await store.LoadStateAsync(ct));

    /// <summary>Loads, changes and saves the state under the gate; `change` returns null to leave it unchanged.</summary>
    public static async Task<(AdvisorState State, T Result)> UpdateAsync<T>(IStateStore store, Func<AdvisorState, (AdvisorState? Next, T Result)> change, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var s = Mapping.ToDomain(await store.LoadStateAsync(ct));
            var (next, result) = change(s);
            if (next is not null) { await store.SaveStateAsync(Mapping.ToData(next), ct); s = next; }
            return (s, result);
        }
        finally { Gate.Release(); }
    }
}

/// <summary>Everything a plan is made from, read through the ports once per request.</summary>
internal sealed record Loaded(
    PlanInput Input, CatalogStatus Catalog, AdvisorState State, BenchmarkBook? Book, SnapshotData? Snapshot,
    IReadOnlyDictionary<string, ModelConfig> Configs, IReadOnlyList<string> CloudModels, bool RuntimeReachable);

internal static class Loader
{
    static async Task<T?> Try<T>(Func<Task<T>> f) where T : class?
    {
        try { return await f(); } catch (Exception) { return null; }
    }

    public static string Today(IClock c) => c.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    public static string Now(IClock c) => c.UtcNow.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    public static CatalogStatus Status(CatalogResult c) => new(c.Source, c.Enabled, c.Connected, c.Entries.Count, c.Refreshed,
        c.Connected ? null : c.Error ?? "LocalAI gallery not connected");

    /// <summary>The reference data of the enabled mapping and table sources (a failing source is skipped).</summary>
    public static async Task<ReferenceData> ReferencesAsync(ISourceRegistry r, CancellationToken ct)
    {
        var aliases = new List<(string, string)>();
        var ratings = new List<(string, string, string)>();
        foreach (var m in r.Mappings.Where(x => x.Definition.Enabled))
            if (await Try(() => m.ReadAsync(ct)) is { } l) aliases.AddRange(l.Select(a => (a.Name, a.Target)));
        foreach (var t in r.Tables.Where(x => x.Definition.Enabled))
            if (await Try(() => t.ReadAsync(ct)) is { } d) ratings.AddRange(d.QuantRatings.Select(q => (q.Repository, q.Quant, q.RatedAs)));
        return new ReferenceData(aliases, ratings);
    }

    /// <summary>The snapshot's sources with the current configuration applied: a source switched off since is
    /// dropped, the current name, origin, weight, attribution and benchmark definitions win over the stored ones.</summary>
    public static SnapshotData? Current(SnapshotData? s, ISourceRegistry? r)
    {
        if (s is null || r is null) return s;
        var defs = r.Definitions.Where(d => d.Category == SourceCategories.Benchmarks).ToDictionary(d => d.Id, StringComparer.Ordinal);
        var sources = s.Sources.Where(x => !defs.TryGetValue(x.Source.Id, out var d) || d.Enabled)
            .Select(x => defs.TryGetValue(x.Source.Id, out var d)
                ? x with { Source = x.Source with { Name = d.Name, Origin = d.Origin, Weight = d.Weight, Attribution = d.Attribution,
                                                    License = d.License ?? x.Source.License, Frozen = x.Source.Frozen || d.Frozen,
                                                    Cap = d.Cap ?? x.Source.Cap, Benchmarks = d.Benchmarks ?? x.Source.Benchmarks } }
                : x).ToList();
        return s with { Sources = sources };
    }

    /// <summary>The benchmark book of a stored snapshot (null without one).</summary>
    public static BenchmarkBook? Book(SnapshotData? s)
    {
        if (s is null || s.Sources.Count == 0) return null;
        var src = s.Sources.Select(Mapping.ToDomain).ToList();
        var book = new BenchmarkBook(s.Fetched, src.Select(x => x.Source), src.SelectMany(x => x.Rows));
        return book.IsEmpty ? null : book;
    }

    /// <summary>A catalog entry with its lineage from the metadata cache and the override table.</summary>
    public static GalleryModel WithLineage(GalleryModel m, IReadOnlyDictionary<string, RepositoryData> meta, ReferenceData refs)
    {
        RepositoryInfo? Info(string repo) => meta.TryGetValue(repo, out var r) ? Mapping.ToDomain(r) : null;
        var repo = HuggingFaceRepo(m.Repositories?.FirstOrDefault());
        var lineage = Lineage.Resolve(repo, Info, refs.OverrideOf(m.Name));
        return refs.Apply(m with { Lineage = lineage, Architecture = Lineage.Architecture(lineage, Info), ReleaseDate = Lineage.ReleaseDate(lineage, Info) });
    }

    /// <summary>'https://huggingface.co/Qwen/Qwen3-8B' -> 'Qwen/Qwen3-8B'; 'hf://owner/repo' too; null for other hosts.</summary>
    public static string? HuggingFaceRepo(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Trim();
        foreach (var p in new[] { "https://huggingface.co/", "http://huggingface.co/", "huggingface://", "hf://" })
            if (u.StartsWith(p, StringComparison.OrdinalIgnoreCase))
            {
                var parts = u[p.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
                return parts.Length >= 2 ? parts[0] + "/" + parts[1] : null;
            }
        return null;
    }

    public static async Task<Loaded> LoadAsync(PilotPorts ports, CancellationToken ct)
    {
        var catalog = await ports.Catalog.ReadAsync(ct);
        var runtime = ports.Runtime;
        var reachable = runtime.Enabled && catalog.Connected;
        IReadOnlyList<string> names = reachable ? await Try(() => runtime.InstalledAsync(ct)) ?? [] : [];
        var cloud = runtime.CloudModels;
        var meta = await ports.Store.LoadMetadataAsync(ct);
        var refs = await ReferencesAsync(ports.Sources, ct);
        var gallery = catalog.Entries.Select(e => WithLineage(Mapping.ToDomain(e), meta, refs)).ToList();
        var byName = gallery.GroupBy(g => g.Name).ToDictionary(g => g.Key, g => g.First());
        var installed = names.Where(n => !cloud.Contains(n))
                             .Select(n => byName.TryGetValue(n, out var g) ? g with { Installed = true } : GalleryModel.Named(n) with { Installed = true })
                             .ToList();
        var machine = ports.Host.Configured ? await Try(() => ports.Host.MachineAsync(ct)) : null;
        var active = ports.Host.Configured ? await Try(() => ports.Host.ActiveAsync(ct)) : null;
        if (active?.Fallback is null && reachable)
        {
            var chain = await Try(() => runtime.ChainTargetsAsync(ct));
            var fb = Selection.ChainFallback(new ModelConfig(FailoverTargets: chain), cloud);
            active = new ActiveData(active?.Main, fb);
        }
        var configs = new Dictionary<string, ModelConfig>();
        if (reachable)
            foreach (var n in new[] { active?.Main, active?.Fallback }.Where(n => !string.IsNullOrEmpty(n)).Distinct())
                if (await Try(() => runtime.ConfigAsync(n!, ct)) is { } c) configs[n!] = Mapping.ToDomain(c);
        var settings = reachable ? await Try(() => runtime.SettingsAsync(ct)) : null;
        IReadOnlyDictionary<string, RunStatsData> runs = ports.Host.Configured
            ? await Try(() => ports.Host.RunStatsAsync(ct)) ?? new Dictionary<string, RunStatsData>() : new Dictionary<string, RunStatsData>();
        var snapshot = Current(await ports.Store.LoadSnapshotAsync(ct), ports.Sources);
        var book = Book(snapshot);
        var state = await StateGate.ReadAsync(ports.Store, ct);
        var gpus = (machine?.Gpus ?? []).Select(Mapping.ToDomain).ToList();
        var am = active?.Main;
        var t0 = MachineTier.From(gpus, machine?.RamGb, ramUsedGb: machine?.RamUsedGb ?? 0, ramBwGbs: machine?.RamBwGbs);
        double held = 0;
        if (am is not null)
        {
            var m = installed.FirstOrDefault(x => x.Name == am) ?? gallery.FirstOrDefault(x => ModelReading.SameModel(x.Name, am)) ?? GalleryModel.Named(am);
            held = Memory.Footprint(m, configs.GetValueOrDefault(am), t0) ?? 0;
        }
        var t = held > 0 ? MachineTier.From(gpus, machine?.RamGb, ramUsedGb: machine?.RamUsedGb ?? 0, vramHeldGb: held, ramBwGbs: machine?.RamBwGbs) : t0;
        var input = new PlanInput(state.Selected, gallery, installed, t, [.. cloud], [.. installed.Select(m => m.Name)],
            new ActiveSetup(am, active?.Fallback), configs, settings is null ? null : new RuntimeSettings(settings.SingleBackend, settings.MaxActiveBackends),
            state.Ratings, book, runs.ToDictionary(k => k.Key, k => Mapping.ToDomain(k.Value)), Today(ports.Clock),
            state.ToolProbes.ToDictionary(k => k.Key, k => k.Value.Result));
        return new Loaded(input, Status(catalog), state, book, snapshot, configs, cloud, reachable);
    }

    public static SnapshotSummary Summary(SnapshotData? s, BenchmarkBook? book) => new(
        book?.Date ?? s?.Fetched, s?.Fetched, book?.ScaleVersion, book?.Rows ?? 0,
        [.. (s?.Sources ?? []).Select(x =>
        {
            var bs = book?.Sources.GetValueOrDefault(x.Source.Id);
            return new SourceSummary(x.Source.Id, x.Source.Name, x.Source.Url, x.Source.License, x.Source.AsOf, bs?.Frozen ?? x.Source.Frozen,
                                     x.Rows.Count, x.Source.Cap, x.Source.Origin, bs?.Weight ?? x.Source.Weight, x.Source.Attribution);
        })],
        (book?.Fits ?? new Dictionary<string, ScaleFit>()).ToDictionary(k => k.Key, k => new ScaleData(Math.Round(k.Value.A, 4), Math.Round(k.Value.B, 3), k.Value.Overlap, k.Value.Against)),
        book?.Unscaled ?? [], s?.Unmapped ?? [], s?.Refused ?? []);
}
