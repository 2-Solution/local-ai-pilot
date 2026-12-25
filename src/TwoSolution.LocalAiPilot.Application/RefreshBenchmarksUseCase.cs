using TwoSolution.LocalAiPilot.Abstractions.Contracts;
using TwoSolution.LocalAiPilot.Abstractions.Ports;
using TwoSolution.LocalAiPilot.Domain;

namespace TwoSolution.LocalAiPilot.Application;

/// <summary>The weekly benchmark snapshot: every enabled source is fetched, the refresh guard keeps a source's previous
/// data when the new data lost many rows (its date is not advanced), a failed source keeps its last data; the catalog's
/// lineage (Hugging Face base models, config.json) is resolved into the metadata cache; the models no source knows are
/// listed for review.</summary>
public sealed class RefreshBenchmarksUseCase(PilotPorts ports)
{
    public const int RefreshDays = 7;
    /// <summary>Metadata requests per refresh (the cache fills over several refreshes on a large catalog).</summary>
    public int MaxMetadataRequests { get; init; } = 400;

    /// <summary>Refreshes when the snapshot is older than RefreshDays (or missing); -> null when not due.</summary>
    public async Task<Outcome<SnapshotSummary>?> RunIfDueAsync(CancellationToken ct = default)
    {
        var s = await ports.Store.LoadSnapshotAsync(ct);
        if (s is not null && DateTimeOffset.TryParse(s.Fetched, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var f) && (ports.Clock.UtcNow - f).TotalDays < RefreshDays) return null;
        return await ExecuteAsync(ct);
    }

    public async Task<Outcome<SnapshotSummary>> ExecuteAsync(CancellationToken ct = default)
    {
        var prev = await ports.Store.LoadSnapshotAsync(ct);
        var fresh = new Dictionary<string, SourceSnapshot?>();
        foreach (var src in ports.Sources.Where(x => x.Enabled))
        {
            try { fresh[src.Id] = Mapping.ToDomain(await src.FetchAsync(ct)); }
            catch (Exception) { fresh[src.Id] = null; }
        }
        // a disabled source's old rows leave the snapshot (switching a source off is honoured at once)
        var enabled = ports.Sources.Where(x => x.Enabled).Select(x => x.Id).ToHashSet();
        var previous = (prev?.Sources ?? []).Where(x => enabled.Contains(x.Source.Id)).Select(Mapping.ToDomain).ToList();
        var merged = Snapshots.Merge(previous, fresh);
        var catalog = await ports.Catalog.ReadAsync(ct);
        var meta = await ResolveMetadataAsync(catalog.Entries, ct);
        var today = Loader.Today(ports.Clock);
        var book = new BenchmarkBook(today, merged.Sources.Select(x => x.Source), merged.Sources.SelectMany(x => x.Rows));
        var overrides = ports.Overrides.Overrides;
        var models = catalog.Entries.Select(e => Loader.WithLineage(Mapping.ToDomain(e), meta, overrides));
        var data = new SnapshotData(today, [.. merged.Sources.Select(Mapping.ToData)], merged.Refused,
                                    book.IsEmpty ? [] : Snapshots.Unmapped(models, book));
        await ports.Store.SaveSnapshotAsync(data, ct);
        return Outcome<SnapshotSummary>.Ok(Loader.Summary(data, Loader.Book(data)));
    }

    public async Task<SnapshotSummary> GetAsync(CancellationToken ct = default)
    {
        var s = await ports.Store.LoadSnapshotAsync(ct);
        return Loader.Summary(s, Loader.Book(s));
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
                try { data = await ports.Metadata.GetAsync(repo, ct); } catch (Exception) { data = null; }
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
public sealed class CheckUseCase(PilotPorts ports)
{
    public async Task<FindingsData> CheckAsync(CancellationToken ct = default)
    {
        var r = await new ProposeUseCase(ports).ComputeAsync(ct);
        var l = r.Loaded;
        var i = l.Input;
        var findings = Findings.Evaluate(new FindingInput(r.Plan, i.UseCases, i.Active ?? new ActiveSetup(null, null), l.State.Pending,
            Loader.Now(ports.Clock), i.ToolProbes, i.RunStats, i.Ratings, l.Snapshot?.Fetched, l.Snapshot?.Refused, l.Catalog.Connected, l.Book));
        var data = new FindingsData(Loader.Now(ports.Clock), [.. findings.Select(Mapping.ToData)]);
        await ports.Store.SaveFindingsAsync(data, ct);
        return data;
    }

    public async Task<FindingsData> GetAsync(CancellationToken ct = default)
        => await ports.Store.LoadFindingsAsync(ct) ?? await CheckAsync(ct);
}
