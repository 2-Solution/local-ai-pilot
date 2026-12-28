using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Application;

/// <summary>The ports every use case may need, wired once by the composition root.</summary>
public sealed record WizardPorts(IInferenceSystem Inference, IHostActions Host, IStateStore Store, ISourceRegistry Sources, IClock Clock,
                                IIdGenerator Ids, Func<WeightsSettings?>? WeightsSettings = null, Func<ConstraintsRequest?>? Constraints = null)
{
    public IInferenceSystem Runtime => Inference;

    /// <summary>The effective weights: the defaults with the Weights section laid over them (an invalid section: the
    /// defaults, and the error is reported).</summary>
    public Weights Weights => WeightsUseCase.Effective(WeightsSettings?.Invoke()).Weights;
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
    IReadOnlyDictionary<string, ModelConfig> Configs, IReadOnlyList<string> CloudModels, bool RuntimeReachable)
{
    /// <summary>The constraints in force: the request's, the configured defaults for what it leaves open.</summary>
    public ConstraintsRequest Constraints { get; init; } = new();
}

/// <summary>Placement and resource limits (ADR 0016): validation, defaults, the effective values.</summary>
public static class Constraints
{
    public static readonly IReadOnlyList<string> Placements = ["auto", "gpu", "ram"];

    /// <summary>(code, message) when a value is invalid, else null.</summary>
    public static (string Code, string Message)? Invalid(ConstraintsRequest? c)
    {
        if (c is null) return null;
        if (c.Placement is { } p && !Placements.Contains(p.Trim().ToLowerInvariant()))
            return ("placement_invalid", "placement must be auto, gpu or ram");
        if (c.GpuGb is { } g && !(g > 0 && double.IsFinite(g))) return ("limit_invalid", "gpu_gb must be a positive number of GB (empty = all)");
        if (c.RamGb is { } r && !(r > 0 && double.IsFinite(r))) return ("limit_invalid", "ram_gb must be a positive number of GB (empty = all)");
        if (c.Gpus is { } l && l.Any(i => i < 0)) return ("limit_invalid", "gpus must list GPU indexes (0, 1, ...)");
        static bool Bad(double? v, double max) => v is { } x && !(x > 0 && x <= max);
        if (Bad(c.RamBwGbs, 10000) || Bad(c.RamMts, 20000) || Bad(c.CpuMaxRamBwGbs, 10000) || c.RamChannels is < 1 or > 24 || Bad(c.RamReadEfficiency, 1))
            return ("hardware_invalid", "ram_bw_gbs, ram_mts and cpu_max_ram_bw_gbs must be positive, ram_channels 1-24, the read efficiency in (0, 1]");
        if (c.MinSpeedVsLessRamPercent is { } pc && !(pc >= 0 && pc <= 100))
            return ("speed_floor_invalid", "min_speed_vs_less_ram_percent must be between 0 and 100");
        if (c.Concurrency is < 1 or > Throughput.MaxConcurrencyCap || (c.ConcurrencyByUseCase?.Values.Any(v => v is < 1 or > Throughput.MaxConcurrencyCap) ?? false))
            return ("concurrency_invalid", $"concurrency must be between 1 and {Throughput.MaxConcurrencyCap}");
        if (c.Proposals is < 1 or > Variants.MaxProposals)
            return ("proposals_invalid", $"proposals must be between 1 and {Variants.MaxProposals}");
        if (c.BackendRamOverheadGb?.Any(kv => !BackendRam.Defaults.ContainsKey(kv.Key) || !(kv.Value >= 0 && kv.Value <= 1024)) ?? false)
            return ("hardware_invalid", "backend RAM overhead: llama-cpp, vllm or transformers, 0-1024 GB");
        return null;
    }

    /// <summary>The request's values, the defaults for what it leaves open.</summary>
    public static ConstraintsRequest Merge(ConstraintsRequest? req, ConstraintsRequest? def)
        => new(req?.Placement ?? def?.Placement, req?.GpuGb ?? def?.GpuGb, req?.RamGb ?? def?.RamGb, req?.Gpus ?? def?.Gpus)
        {
            RamBwGbs = req?.RamBwGbs ?? def?.RamBwGbs, RamMts = req?.RamMts ?? def?.RamMts, RamChannels = req?.RamChannels ?? def?.RamChannels,
            CpuMaxRamBwGbs = req?.CpuMaxRamBwGbs ?? def?.CpuMaxRamBwGbs, RamReadEfficiency = req?.RamReadEfficiency ?? def?.RamReadEfficiency,
            MinSpeedVsLessRamPercent = req?.MinSpeedVsLessRamPercent ?? def?.MinSpeedVsLessRamPercent,
            Concurrency = req?.Concurrency, ConcurrencyByUseCase = req?.ConcurrencyByUseCase ?? def?.ConcurrencyByUseCase,
            DefaultConcurrency = def?.Concurrency, BackendRamOverheadGb = req?.BackendRamOverheadGb ?? def?.BackendRamOverheadGb,
            Proposals = req?.Proposals,
        };

    /// <summary>The parallel requests in force (ADR 0017): the request's; else the highest configured value of the selected
    /// use cases; else the configured default; else 1.</summary>
    public static int ConcurrencyFor(ConstraintsRequest c, IReadOnlyList<string> useCases)
    {
        if (c.Concurrency is { } n) return n;
        var per = useCases.Select(u => c.ConcurrencyByUseCase is not null && c.ConcurrencyByUseCase.TryGetValue(u, out var v) ? v : (int?)null)
                          .Where(v => v is not null).Select(v => v!.Value).ToList();
        return per.Count > 0 ? per.Max() : c.DefaultConcurrency ?? 1;
    }

    /// <summary>The RAM bandwidth: a measured value (request, configuration, host) wins; else computed from the DIMMs and the
    /// CPU (request and configuration before the host's detection); else assumed.</summary>
    public static RamBandwidth Bandwidth(ConstraintsRequest c, MachineData? host)
        => RamBandwidth.Of(c.RamBwGbs ?? host?.RamBwGbs, c.RamMts ?? host?.RamMts, c.RamChannels ?? host?.RamChannels,
                           c.CpuMaxRamBwGbs ?? host?.CpuMaxRamBwGbs, c.RamReadEfficiency ?? RamBandwidth.DefaultReadEfficiency);

    public static PlacementMode Mode(string? p) => p?.Trim().ToLowerInvariant() switch
    {
        "gpu" => PlacementMode.Gpu,
        "ram" => PlacementMode.Ram,
        _ => PlacementMode.Auto,
    };

    /// <summary>The echo of the constraints: what was asked and what the models may take on this machine.</summary>
    public static LimitsData Echo(ConstraintsRequest c, MachineTier machine, MachineTier effective)
        => new(Mode(c.Placement).ToString().ToLowerInvariant(), c.GpuGb, c.RamGb, c.Gpus, Math.Round(effective.GpuFree, 1), Math.Round(effective.RamUseGb, 1),
               c.GpuGb is { } g && machine.Gpus > 0 && g > machine.GpuFree, c.RamGb is { } r && r > machine.RamUseGb);

    /// <summary>The echo with the parallel requests the plan was judged for.</summary>
    public static LimitsData Echo(ConstraintsRequest c, MachineTier machine, MachineTier effective, int concurrency)
        => Echo(c, machine, effective) with { Concurrency = concurrency };
}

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

    /// <summary>The snapshot's sources with the current configuration applied: a source switched off or removed since
    /// is dropped, the configured weight wins over the stored one.</summary>
    public static SnapshotData? Current(SnapshotData? s, ISourceRegistry? r)
    {
        if (s is null || r is null) return s;
        var on = r.Sources.Where(x => x.Enabled).ToDictionary(x => x.Id, StringComparer.Ordinal);
        var sources = s.Sources.Where(x => on.ContainsKey(x.Source.Id))
                               .Select(x => x with { Source = x.Source with { Weight = on[x.Source.Id].Weight } }).ToList();
        return s with { Sources = sources };
    }

    /// <summary>The benchmark book of a stored snapshot (null without one).</summary>
    public static BenchmarkBook? Book(SnapshotData? s, Weights? w = null)
    {
        if (s is null || s.Sources.Count == 0) return null;
        w ??= Weights.Default;
        var src = s.Sources.Select(x => Mapping.ToDomain(x, w)).ToList();
        var book = new BenchmarkBook(s.Fetched, src.Select(x => x.Source), src.SelectMany(x => x.Rows), w.Anchors, w);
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

    /// <summary>The entry with the evidence of the capability sources that name it (by its name or a same-weights repository).</summary>
    public static GalleryModel WithCapabilities(GalleryModel m, IReadOnlyDictionary<string, List<CapabilityEvidence>> caps)
    {
        if (caps.Count == 0) return m;
        var keys = new[] { m.Name }.Concat(m.Lineage.Where(l => l.Relation is Relation.Self or Relation.Quantized or Relation.Override).Select(l => l.Repository))
                                    .Select(ModelKey.Normalize).Where(k => k != "").Distinct();
        var found = keys.SelectMany(k => caps.TryGetValue(k, out var l) ? l : []).ToList();
        return found.Count == 0 ? m : m with { Capabilities = [.. m.Capabilities, .. found] };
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

    public static async Task<Loaded> LoadAsync(WizardPorts ports, CancellationToken ct, ConstraintsRequest? request = null)
    {
        var limits = Constraints.Merge(request, ports.Constraints?.Invoke());
        var catalog = await SourceReader.CatalogAsync(ports, ct);
        var runtime = ports.Runtime;
        var reachable = runtime.Enabled && (await Try(async () => (object)await runtime.ReachableAsync(ct)) is true);
        IReadOnlyList<string> names = reachable ? await Try(() => runtime.InstalledAsync(ct)) ?? [] : [];
        var cloud = runtime.CloudModels;
        var meta = await ports.Store.LoadMetadataAsync(ct);
        var refs = await SourceReader.ReferencesAsync(ports.Sources, ct);
        var capSources = await SourceReader.CapabilitiesAsync(ports.Sources, ct);
        var gallery = catalog.Entries.Select(e => WithCapabilities(WithLineage(Mapping.ToDomain(e), meta, refs), capSources)).ToList();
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
        var weights = ports.Weights;
        if (limits.MinSpeedVsLessRamPercent is { } floor)
            weights = Weights.Merge(weights, ranking: weights.Ranking with { MinSpeedVsLessRamPercent = floor });
        var book = Book(snapshot, weights);
        var state = await StateGate.ReadAsync(ports.Store, ct);
        // the GPUs the models may use (Resources:Gpus, by index); none listed: all
        var gpus = (machine?.Gpus ?? []).Where(g => limits.Gpus is not { Count: > 0 } || limits.Gpus.Contains(g.Index)).Select(Mapping.ToDomain).ToList();
        var am = active?.Main;
        var bw = Constraints.Bandwidth(limits, machine);
        double? ramBw = bw.Source == "assumed" ? null : bw.Gbs;
        var overheads = BackendRam.Table(limits.BackendRamOverheadGb, machine?.RamOverheadGb);
        var t0 = MachineTier.From(gpus, machine?.RamGb, ramUsedGb: machine?.RamUsedGb ?? 0, ramBwGbs: ramBw) with { RamBwSource = bw.Source, RamOverheads = overheads };
        double held = 0;
        if (am is not null)
        {
            var m = installed.FirstOrDefault(x => x.Name == am) ?? gallery.FirstOrDefault(x => ModelReading.SameModel(x.Name, am)) ?? GalleryModel.Named(am);
            held = Memory.Footprint(m, configs.GetValueOrDefault(am), t0) ?? 0;
        }
        var t = held > 0 ? MachineTier.From(gpus, machine?.RamGb, ramUsedGb: machine?.RamUsedGb ?? 0, vramHeldGb: held, ramBwGbs: ramBw) with { RamBwSource = bw.Source, RamOverheads = overheads } : t0;
        var input = new PlanInput(state.Selected, gallery, installed, t, [.. cloud], [.. installed.Select(m => m.Name)],
            new ActiveSetup(am, active?.Fallback), configs, settings is null ? null : new RuntimeSettings(settings.SingleBackend, settings.MaxActiveBackends),
            state.Ratings, book, runs.ToDictionary(k => k.Key, k => Mapping.ToDomain(k.Value)), Today(ports.Clock),
            state.ToolProbes.ToDictionary(k => k.Key, k => k.Value.Result), weights)
        {
            Placement = Constraints.Mode(limits.Placement),
            Limits = new ResourceLimits(limits.GpuGb, limits.RamGb),
            Concurrency = Constraints.ConcurrencyFor(limits, state.Selected),
            Proposals = limits.Proposals,
        };
        return new Loaded(input, Status(catalog), state, book, snapshot, configs, cloud, reachable) { Constraints = limits };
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
