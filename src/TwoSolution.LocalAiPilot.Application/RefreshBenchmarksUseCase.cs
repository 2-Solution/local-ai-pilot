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

    static readonly TimeSpan DefaultRefresh = TimeSpan.FromDays(RefreshDays);

    static DateTimeOffset? Parse(string? iso)
        => DateTimeOffset.TryParse(iso, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var f) ? f : null;

    /// <summary>The enabled benchmark sources due for a refresh: never fetched, or older than their Refresh interval
    /// (default weekly); a failed source is retried after a day.</summary>
    IReadOnlyList<IBenchmarkSource> Due(SnapshotData? s)
    {
        var now = ports.Clock.UtcNow;
        return [.. ports.Sources.Benchmarks.Where(x => x.Definition.Enabled).Where(x =>
        {
            var run = s?.Runs?.GetValueOrDefault(x.Definition.Id);
            var last = Parse(run?.LastRefresh) ?? (s?.Sources.Any(y => y.Source.Id == x.Definition.Id) == true ? Parse(s.Fetched) : null);
            if (last is null) return true;
            var every = run?.Error is not null ? TimeSpan.FromDays(1) : x.Definition.Refresh ?? DefaultRefresh;
            return now - last.Value >= every;
        })];
    }

    /// <summary>Refreshes the sources that are due; -> null when none is.</summary>
    public async Task<Outcome<SnapshotSummary>?> RunIfDueAsync(CancellationToken ct = default)
    {
        var due = Due(await ports.Store.LoadSnapshotAsync(ct));
        return due.Count == 0 ? null : await RefreshAsync(due, ct);
    }

    /// <summary>Refreshes every enabled source now.</summary>
    public Task<Outcome<SnapshotSummary>> ExecuteAsync(CancellationToken ct = default)
        => RefreshAsync([.. ports.Sources.Benchmarks.Where(x => x.Definition.Enabled)], ct);

    /// <summary>Fetches the given sources, each on its own (a broken source never breaks the others), merges them into
    /// the snapshot with the refresh guard per source, resolves the catalog's lineage and records per source the rows,
    /// the catalog models it has no value for, and the error.</summary>
    async Task<Outcome<SnapshotSummary>> RefreshAsync(IReadOnlyList<IBenchmarkSource> sources, CancellationToken ct)
    {
        var prev = await ports.Store.LoadSnapshotAsync(ct);
        var now = Loader.Now(ports.Clock);
        var fresh = new Dictionary<string, SourceSnapshot?>();
        var freshData = new Dictionary<string, SourceData>();
        var runs = new Dictionary<string, SourceRunData>(prev?.Runs ?? new Dictionary<string, SourceRunData>());
        foreach (var src in sources)
        {
            var id = src.Definition.Id;
            try
            {
                var d = await src.FetchAsync(ct);
                d = d with { Source = d.Source with { Id = id }, Rows = [.. d.Rows.Select(r => r with { SourceId = id })] };
                if (d.Rows.Count == 0) throw new InvalidDataException("the source returned no rows");
                fresh[id] = Mapping.ToDomain(d);
                freshData[id] = d;
                runs[id] = new SourceRunData(now, d.Rows.Count, 0, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                fresh[id] = null;
                runs[id] = (runs.GetValueOrDefault(id) ?? new SourceRunData(null, 0, 0, null)) with { LastRefresh = now, Error = Short(e) };
            }
        }
        // a disabled or removed source's old rows leave the snapshot (switching a source off is honoured at once)
        var enabled = ports.Sources.Benchmarks.Where(x => x.Definition.Enabled).Select(x => x.Definition.Id).ToHashSet();
        var prevData = (prev?.Sources ?? []).Where(x => enabled.Contains(x.Source.Id)).ToDictionary(x => x.Source.Id);
        var merged = Snapshots.Merge([.. prevData.Values.Select(Mapping.ToDomain)], fresh);
        foreach (var id in merged.Refused) runs[id] = runs[id] with { Refused = true, Error = "refresh guard: the new data lost too many rows; the previous data is kept" };
        var kept = merged.Sources.Select(x => !merged.Refused.Contains(x.Source.Id) && freshData.TryGetValue(x.Source.Id, out var f) ? f : prevData[x.Source.Id]).ToList();
        foreach (var id in runs.Keys.Where(k => !enabled.Contains(k)).ToList()) runs.Remove(id);
        var catalog = await ports.Catalog.ReadAsync(ct);
        var meta = await ResolveMetadataAsync(catalog.Entries, ct);
        var today = Loader.Today(ports.Clock);
        var refs = await Loader.ReferencesAsync(ports.Sources, ct);
        var models = catalog.Entries.Select(e => Loader.WithLineage(Mapping.ToDomain(e), meta, refs)).ToList();
        var data = Loader.Current(new SnapshotData(today, kept, merged.Refused, [], runs), ports.Sources)!;
        var book = Loader.Book(data);
        if (book is not null)
        {
            data = data with { Unmapped = Snapshots.Unmapped(models, book) };
            foreach (var x in data.Sources)
                if (runs.TryGetValue(x.Source.Id, out var r))
                {
                    var own = Loader.Book(data with { Sources = [x] });
                    runs[x.Source.Id] = r with { Rows = x.Rows.Count, Unmapped = own is null ? models.Count : Snapshots.Unmapped(models, own).Count };
                }
            data = data with { Runs = runs };
        }
        await ports.Store.SaveSnapshotAsync(data, ct);
        return Outcome<SnapshotSummary>.Ok(Loader.Summary(data, book));
    }

    static string Short(Exception e)
    {
        var m = e is HttpRequestException h && h.StatusCode is { } sc ? $"HTTP {(int)sc}" : e.GetType().Name + ": " + e.Message;
        return m.Length > 200 ? m[..200] : m;
    }

    public async Task<SnapshotSummary> GetAsync(CancellationToken ct = default)
    {
        var s = Loader.Current(await ports.Store.LoadSnapshotAsync(ct), ports.Sources);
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

/// <summary>The configured sources of every category with their last refresh, rows, unmapped count and error, plus the
/// internal "own" signals (run statistics, tool probe, ratings); filterable by category and origin. No secrets.</summary>
public sealed class ListSourcesUseCase(PilotPorts ports)
{
    public async Task<SourcesData> ExecuteAsync(string? category = null, string? origin = null, CancellationToken ct = default)
    {
        var snap = await ports.Store.LoadSnapshotAsync(ct);
        var catalog = await ports.Catalog.ReadAsync(ct);
        var outp = new List<SourceStatusData>();
        foreach (var d in ports.Sources.Definitions)
        {
            var run = snap?.Runs?.GetValueOrDefault(d.Id);
            var stored = snap?.Sources.FirstOrDefault(x => x.Source.Id == d.Id);
            string? last = run?.LastRefresh;
            int rows = run?.Rows ?? stored?.Rows.Count ?? 0;
            string? error = run?.Error;
            if (d.Category == SourceCategories.Catalogs && d.Type == "localai-gallery")
            {
                last = catalog.Refreshed; rows = catalog.Entries.Count; error = catalog.Connected ? null : catalog.Error ?? "LocalAI gallery not connected";
            }
            else if (d.Category is SourceCategories.Mappings or SourceCategories.Tables or SourceCategories.Measurements && d.Enabled)
                (rows, error) = await CountAsync(d, ct);
            outp.Add(new SourceStatusData(d.Id, d.Name, d.Category, d.Type, d.Origin, d.Enabled, d.License, d.Attribution, d.Homepage,
                d.Category == SourceCategories.Benchmarks ? SourceOrigin.WeightOf(d.Origin, d.Weight) : null, d.Frozen, d.Note, last, rows,
                run?.Unmapped ?? 0, error, d.Benchmarks?.Select(b => d.Id + "." + b.Key).ToList()));
        }
        foreach (var (id, name) in new[] { ("own-runs", "Own run statistics"), ("own-tool-probe", "Tool-call probe"), ("own-ratings", "User ratings") })
            outp.Add(new SourceStatusData(id, name, SourceCategories.Own, "internal", SourceOrigins.Own, true, null, null, null, 1.0, false,
                                          "measured on this machine; beats external values", null, 0, 0, null));
        var list = outp.Where(x => string.IsNullOrEmpty(category) || string.Equals(x.Category, category, StringComparison.OrdinalIgnoreCase))
                       .Where(x => string.IsNullOrEmpty(origin) || string.Equals(x.Origin, origin, StringComparison.OrdinalIgnoreCase)).ToList();
        return new SourcesData(list, ports.Sources.ConfigError);
    }

    async Task<(int Rows, string? Error)> CountAsync(SourceDefinition d, CancellationToken ct)
    {
        try
        {
            if (ports.Sources.Mappings.FirstOrDefault(x => x.Definition.Id == d.Id) is { } m) return ((await m.ReadAsync(ct)).Count, null);
            if (ports.Sources.Tables.FirstOrDefault(x => x.Definition.Id == d.Id) is { } t) return ((await t.ReadAsync(ct)).Rows, null);
            if (ports.Sources.Measurements.FirstOrDefault(x => x.Definition.Id == d.Id) is { } ms) return ((await ms.ReadAsync(ct)).Count, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { return (0, e.Message.Length > 200 ? e.Message[..200] : e.Message); }
        return (0, null);
    }
}
