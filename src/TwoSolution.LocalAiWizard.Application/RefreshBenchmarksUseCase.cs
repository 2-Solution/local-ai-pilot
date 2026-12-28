using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Application;

/// <summary>The benchmark snapshot: every enabled benchmark source is read through the Source Protocol (results in the
/// Every Eval Ever schema) when it is due (its Refresh interval, default weekly); the refresh guard keeps a source's
/// previous data when the new data lost many rows; a failed source keeps its last data and never breaks the others; the
/// catalog's lineage is resolved into the metadata cache; per source the rows, dropped records, the catalog models it has
/// no value for and the error are recorded.</summary>
public sealed class RefreshBenchmarksUseCase(WizardPorts ports, ILogger<RefreshBenchmarksUseCase>? log = null)
{
    readonly ILogger log = log ?? NullLogger<RefreshBenchmarksUseCase>.Instance;

    public const int RefreshDays = 7;
    /// <summary>Metadata requests per refresh (the cache fills over several refreshes on a large catalog).</summary>
    public int MaxMetadataRequests { get; init; } = 400;

    static DateTimeOffset? Parse(string? iso)
        => DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var f) ? f : null;

    /// <summary>The enabled benchmark sources due: never fetched, or older than their Refresh interval; a failed
    /// source is retried after a day.</summary>
    async Task<IReadOnlyList<ConfiguredSource>> DueAsync(SnapshotData? s, CancellationToken ct)
    {
        var now = ports.Clock.UtcNow;
        return [.. (await SourceReader.EnabledAsync(ports.Sources, SourceKinds.Benchmark, ct)).Where(x =>
        {
            var run = s?.Runs?.GetValueOrDefault(x.Id);
            var last = Parse(run?.LastRefresh) ?? (s?.Sources.Any(y => y.Source.Id == x.Id) == true ? Parse(s.Fetched) : null);
            if (last is null) return true;
            var every = run?.Error is not null && !run.Refused ? TimeSpan.FromDays(1) : x.Refresh;
            return now - last.Value >= every;
        })];
    }

    /// <summary>Refreshes the sources that are due; -> null when none is.</summary>
    public async Task<Outcome<SnapshotSummary>?> RunIfDueAsync(CancellationToken ct = default)
    {
        var due = await DueAsync(await ports.Store.LoadSnapshotAsync(ct), ct);
        return due.Count == 0 ? null : await RefreshAsync(due, ct);
    }

    /// <summary>Refreshes every enabled benchmark source now.</summary>
    public async Task<Outcome<SnapshotSummary>> ExecuteAsync(CancellationToken ct = default)
        => await RefreshAsync(await SourceReader.EnabledAsync(ports.Sources, SourceKinds.Benchmark, ct), ct);

    async Task<Outcome<SnapshotSummary>> RefreshAsync(IReadOnlyList<ConfiguredSource> sources, CancellationToken ct)
    {
        var w = ports.Weights;
        var prev = await ports.Store.LoadSnapshotAsync(ct);
        var now = Loader.Now(ports.Clock);
        var today = Loader.Today(ports.Clock);
        var fresh = new Dictionary<string, SourceSnapshot?>();
        var freshData = new Dictionary<string, SourceData>();
        var runs = new Dictionary<string, SourceRunData>(prev?.Runs ?? new Dictionary<string, SourceRunData>());
        foreach (var cs in sources)
        {
            try
            {
                var manifest = await cs.Source.ManifestAsync(ct);
                var doc = await cs.Source.ResultsAsync(ct);
                var rows = SourceReader.RowsOf(cs.Id, doc.Items);
                if (rows.Count == 0) throw new InvalidDataException($"the source returned no valid results ({doc.Dropped} dropped)");
                var d = new SourceData(SourceReader.InfoOf(manifest, cs, rows, today), rows);
                fresh[cs.Id] = Mapping.ToDomain(d, w);
                freshData[cs.Id] = d;
                runs[cs.Id] = new SourceRunData(now, rows.Count, 0, null, false, doc.Dropped);
                log.LogInformation("Source {Source} refreshed: {Rows} rows, {Dropped} dropped by the schema check", cs.Id, rows.Count, doc.Dropped);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                fresh[cs.Id] = null;
                log.LogWarning("Source {Source} refresh failed: {Error}", cs.Id, Short(e));
                runs[cs.Id] = (runs.GetValueOrDefault(cs.Id) ?? new SourceRunData(null, 0, 0, null)) with { LastRefresh = now, Error = Short(e), Refused = false };
            }
        }
        // a disabled or removed source's rows leave the snapshot (switching a source off is honoured at once)
        var enabled = (await SourceReader.EnabledAsync(ports.Sources, SourceKinds.Benchmark, ct)).Select(x => x.Id).ToHashSet();
        var prevData = (prev?.Sources ?? []).Where(x => enabled.Contains(x.Source.Id)).ToDictionary(x => x.Source.Id);
        var merged = Snapshots.Merge([.. prevData.Values.Select(x => Mapping.ToDomain(x, w))], fresh);
        foreach (var id in merged.Refused) log.LogWarning("Source {Source}: refresh guard kept the previous data (the new data lost too many rows)", id);
        foreach (var id in merged.Refused) runs[id] = runs[id] with { Refused = true, Error = "refresh guard: the new data lost too many rows; the previous data is kept" };
        var kept = merged.Sources.Select(x => !merged.Refused.Contains(x.Source.Id) && freshData.TryGetValue(x.Source.Id, out var f) ? f : prevData[x.Source.Id]).ToList();
        foreach (var id in runs.Keys.Where(k => !enabled.Contains(k)).ToList()) runs.Remove(id);
        var catalog = await SourceReader.CatalogAsync(ports, ct);
        var meta = await ResolveMetadataAsync(catalog.Entries, ct);
        var refs = await SourceReader.ReferencesAsync(ports.Sources, ct);
        var models = catalog.Entries.Select(e => Loader.WithLineage(Mapping.ToDomain(e), meta, refs)).ToList();
        var data = new SnapshotData(today, kept, merged.Refused, [], runs);
        var book = Loader.Book(data, w);
        if (book is not null)
        {
            data = data with { Unmapped = Snapshots.Unmapped(models, book) };
            foreach (var x in data.Sources)
                if (runs.TryGetValue(x.Source.Id, out var r))
                {
                    var own = Loader.Book(data with { Sources = [x] }, w);
                    runs[x.Source.Id] = r with { Rows = x.Rows.Count, Unmapped = own is null ? models.Count : Snapshots.Unmapped(models, own).Count };
                }
            data = data with { Runs = runs };
        }
        await ports.Store.SaveSnapshotAsync(data, ct);
        return Outcome<SnapshotSummary>.Ok(Loader.Summary(data, book));
    }

    /// <summary>The error text of a failed source, cut to 200 characters (the adapters put the HTTP status into their
    /// messages; the Application knows no HTTP types, ADR 0001).</summary>
    internal static string Short(Exception e)
    {
        var m = e.Message;
        return m.Length > 200 ? m[..200] : m;
    }

    public async Task<SnapshotSummary> GetAsync(CancellationToken ct = default)
    {
        var s = Loader.Current(await ports.Store.LoadSnapshotAsync(ct), ports.Sources);
        return Loader.Summary(s, Loader.Book(s, ports.Weights));
    }

    /// <summary>Fetches the metadata of every catalog repository and its base models (breadth first, up to the lineage
    /// depth) that the cache does not hold yet.</summary>
    async Task<IReadOnlyDictionary<string, RepositoryData>> ResolveMetadataAsync(IReadOnlyList<CatalogEntry> entries, CancellationToken ct)
    {
        var cache = new Dictionary<string, RepositoryData>(await ports.Store.LoadMetadataAsync(ct), StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Repo, int Depth)>();
        foreach (var e in entries)
            if (Loader.HuggingFaceRepo(e.Urls.FirstOrDefault()) is { } r) queue.Enqueue((r, 0));
        var requests = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (queue.Count > 0 && requests < MaxMetadataRequests)
        {
            var (repo, depth) = queue.Dequeue();
            if (!seen.Add(repo)) continue;
            if (!cache.TryGetValue(repo, out var data))
            {
                requests++;
                try { data = await SourceReader.MetadataAsync(ports, repo, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception) { data = null; }
                if (data is null) continue;
                cache[repo] = data;
            }
            if (depth < Lineage.MaxDepth) foreach (var b in data.BaseModels) queue.Enqueue((b.Repository, depth + 1));
        }
        await ports.Store.SaveMetadataAsync(cache, ct);
        return cache;
    }
}

/// <summary>The findings: evaluate now (proposal, probes, snapshot, switch state) and store them; read the last ones.</summary>
public sealed class CheckUseCase(WizardPorts ports, ILogger<CheckUseCase>? log = null)
{
    readonly ILogger log = log ?? NullLogger<CheckUseCase>.Instance;

    public async Task<FindingsData> CheckAsync(CancellationToken ct = default) => (await CheckAsync(null, ct)).Value!;

    /// <summary>The check under the request's placement and resource limits (null fields: the configured defaults).</summary>
    public async Task<Outcome<FindingsData>> CheckAsync(ConstraintsRequest? constraints, CancellationToken ct = default)
    {
        if (Constraints.Invalid(constraints) is { } bad) return Outcome<FindingsData>.Fail(400, bad.Code, bad.Message);
        var r = await new ProposeUseCase(ports).ComputeAsync(ct, constraints);
        var l = r.Loaded;
        var i = l.Input;
        var findings = Findings.Evaluate(new FindingInput(r.Plan, i.UseCases, i.Active ?? new ActiveSetup(null, null), l.State.Pending,
            Loader.Now(ports.Clock), i.ToolProbes, i.RunStats, i.Ratings, l.Snapshot?.Fetched, l.Snapshot?.Refused, l.Catalog.Connected, l.Book, i.W));
        var data = new FindingsData(Loader.Now(ports.Clock), [.. findings.Select(Mapping.ToData)]);
        await ports.Store.SaveFindingsAsync(data, ct);
        log.LogInformation("Daily check: {Count} findings {Codes}", data.Findings.Count, data.Findings.Select(f => f.Kind).Distinct().ToArray());
        return Outcome<FindingsData>.Ok(data);
    }

    public async Task<FindingsData> GetAsync(CancellationToken ct = default)
        => await ports.Store.LoadFindingsAsync(ct) ?? await CheckAsync(ct);

    /// <summary>The last findings; with constraints evaluated now under them.</summary>
    public async Task<Outcome<FindingsData>> GetAsync(ConstraintsRequest? constraints, CancellationToken ct = default)
        => constraints is null || constraints.IsEmpty ? Outcome<FindingsData>.Ok(await GetAsync(ct)) : await CheckAsync(constraints, ct);
}
