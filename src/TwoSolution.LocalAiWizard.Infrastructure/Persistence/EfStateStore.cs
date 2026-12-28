using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;

namespace TwoSolution.LocalAiWizard.Infrastructure.Persistence;

/// <summary>The state store on Entity Framework Core (ADR 0011). A short-lived context per operation; every save is
/// one transaction. Keeps the last snapshots and findings checks (history), the source status as rows.</summary>
internal sealed class EfStateStore : IStateStore, IStoreHealth
{
    public const int KeepSnapshots = 5, KeepFindings = 30;
    static readonly JsonSerializerOptions Json = FileStateStore.Json;
    readonly DbContextOptions<WizardDbContext> options;
    readonly ILogger log;

    public string Provider { get; }

    public EfStateStore(DbContextOptions<WizardDbContext> options, string provider, string? importDir = null, ILogger? log = null)
    {
        this.options = options;
        this.importDir = importDir;
        Provider = provider;
        this.log = log ?? NullLogger.Instance;
    }

    readonly string? importDir;
    readonly SemaphoreSlim initGate = new(1, 1);
    volatile bool ready;

    public bool Ready => ready;

    WizardDbContext Db() => new(options);

    /// <summary>Migrated and imported before the first use (retried on the next use when the database was down).</summary>
    async Task EnsureAsync(CancellationToken ct)
    {
        if (ready) return;
        await initGate.WaitAsync(ct);
        try
        {
            if (ready) return;
            await InitializeCoreAsync(ct);
            ready = true;
        }
        finally { initGate.Release(); }
    }

    public Task InitializeAsync(CancellationToken ct = default) => EnsureAsync(ct);

    /// <summary>Applies the migrations and imports the JSON files of the file store once (renamed to *.imported).</summary>
    async Task InitializeCoreAsync(CancellationToken ct)
    {
        await using (var db = Db()) await db.Database.MigrateAsync(ct);
        ready = true;   // the import below reads and writes through the public methods
        if (string.IsNullOrEmpty(importDir) || !Directory.Exists(importDir)) return;
        try { await ImportAsync(importDir, ct); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or DbUpdateException)
        {
            // a broken import never blocks the service: the files stay in place and are tried again at the next start
            log.LogWarning(e, "Importing the file store from {Dir} failed; the files stay in place", importDir);
        }
    }

    async Task ImportAsync(string importDir, CancellationToken ct)
    {
        var files = new FileStateStore(importDir);
        var imported = new List<string>();
        if (File.Exists(Path.Combine(importDir, "state.json")) && await LoadStateAsync(ct) is null && await files.LoadStateAsync(ct) is { } st)
        { await SaveStateAsync(st, ct); imported.Add("state.json"); }
        if (File.Exists(Path.Combine(importDir, "snapshot.json")) && await LoadSnapshotAsync(ct) is null && await files.LoadSnapshotAsync(ct) is { } sn)
        { await SaveSnapshotAsync(sn, ct); imported.Add("snapshot.json"); }
        if (File.Exists(Path.Combine(importDir, "metadata.json")) && (await LoadMetadataAsync(ct)).Count == 0)
        { await SaveMetadataAsync(await files.LoadMetadataAsync(ct), ct); imported.Add("metadata.json"); }
        if (File.Exists(Path.Combine(importDir, "findings.json")) && await LoadFindingsAsync(ct) is null && await files.LoadFindingsAsync(ct) is { } f)
        { await SaveFindingsAsync(f, ct); imported.Add("findings.json"); }
        foreach (var name in imported) File.Move(Path.Combine(importDir, name), Path.Combine(importDir, name + ".imported"), true);
        if (imported.Count > 0) log.LogInformation("Imported the file store into the database: {Files}", imported);
    }

    public async Task<bool> CanConnectAsync(CancellationToken ct = default)
    {
        await using var db = Db();
        return await db.Database.CanConnectAsync(ct);
    }

    public async Task<string?> SnapshotFetchedAsync(CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await using var db = Db();
        return await db.Snapshots.AsNoTracking().OrderByDescending(x => x.Id).Select(x => x.Fetched).FirstOrDefaultAsync(ct);
    }

    static string Ser<T>(T v) => JsonSerializer.Serialize(v, Json);
    static T? De<T>(string? s) => string.IsNullOrEmpty(s) ? default : JsonSerializer.Deserialize<T>(s, Json);

    public async Task<StateData?> LoadStateAsync(CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await using var db = Db();
        var c = await db.Choices.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (c is null) return null;
        var history = await db.History.AsNoTracking().OrderBy(x => x.Position).Select(x => new SetupData(x.Main, x.Fallback, x.Ts)).ToListAsync(ct);
        var ratings = (await db.Ratings.AsNoTracking().ToListAsync(ct)).OrderBy(x => x.Ts, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal)
            .Select(r => new RatingData(r.Id, r.Model, r.Role, r.Verdict, r.Usecases, r.Comment, r.Reason, r.Who, r.Ts)).ToList();
        var pending = await db.Pending.AsNoTracking().FirstOrDefaultAsync(x => x.Id == 1, ct);
        return new StateData(De<List<string>>(c.Selected) ?? [], De<AppliedData>(c.Applied), De<PendingData>(pending?.Data), De<SetupData>(c.Previous),
                             history, ratings, c.Imported, De<Dictionary<string, ProbeData>>(c.ToolProbes));
    }

    public async Task SaveStateAsync(StateData state, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await using var db = Db();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var c = await db.Choices.FirstOrDefaultAsync(x => x.Id == 1, ct);
        if (c is null) db.Choices.Add(c = new ChoiceRow());
        c.Selected = Ser(state.Selected);
        c.Imported = state.Imported;
        c.Applied = state.Applied is null ? null : Ser(state.Applied);
        c.Previous = state.Previous is null ? null : Ser(state.Previous);
        c.ToolProbes = state.ToolProbes is null ? null : Ser(state.ToolProbes);
        await db.History.ExecuteDeleteAsync(ct);
        db.History.AddRange(state.History.Select((h, i) => new HistoryRow { Position = i, Main = h.Main, Fallback = h.Fallback, Ts = h.Ts }));
        await db.Ratings.ExecuteDeleteAsync(ct);
        db.Ratings.AddRange(state.Ratings.GroupBy(r => r.Id).Select(g => g.Last()).Select(r => new RatingRow
        {
            Id = r.Id, Model = r.Model, Role = r.Role, Verdict = r.Verdict, Usecases = r.Usecases, Comment = r.Comment, Reason = r.Reason, Who = r.Who, Ts = r.Ts,
        }));
        await db.Pending.ExecuteDeleteAsync(ct);
        if (state.Pending is not null) db.Pending.Add(new PendingRow { Data = Ser(state.Pending) });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<SnapshotData?> LoadSnapshotAsync(CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await using var db = Db();
        var row = await db.Snapshots.AsNoTracking().OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        if (row is null) return null;
        var snap = De<SnapshotData>(row.Data);
        if (snap is null) return null;
        var runs = await db.SourceRuns.AsNoTracking().ToListAsync(ct);
        return snap with { Runs = runs.Count == 0 ? snap.Runs : runs.ToDictionary(r => r.SourceId, r => new SourceRunData(r.LastRefresh, r.Rows, r.Unmapped, r.Error, r.Refused, r.Dropped)) };
    }

    public async Task SaveSnapshotAsync(SnapshotData snapshot, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await using var db = Db();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        db.Snapshots.Add(new SnapshotRow { Fetched = snapshot.Fetched, SavedAt = DateTimeOffset.UtcNow.ToString("O"), Data = Ser(snapshot with { Runs = null }) });
        await db.SourceRuns.ExecuteDeleteAsync(ct);
        db.SourceRuns.AddRange((snapshot.Runs ?? new Dictionary<string, SourceRunData>()).Select(r => new SourceRunRow
        {
            SourceId = r.Key, LastRefresh = r.Value.LastRefresh, Rows = r.Value.Rows, Unmapped = r.Value.Unmapped, Error = r.Value.Error,
            Refused = r.Value.Refused, Dropped = r.Value.Dropped,
        }));
        await db.SaveChangesAsync(ct);
        var keepFrom = await db.Snapshots.OrderByDescending(x => x.Id).Skip(KeepSnapshots - 1).Select(x => (long?)x.Id).FirstOrDefaultAsync(ct);
        if (keepFrom is { } k) await db.Snapshots.Where(x => x.Id < k).ExecuteDeleteAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyDictionary<string, RepositoryData>> LoadMetadataAsync(CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await using var db = Db();
        var rows = await db.Metadata.AsNoTracking().ToListAsync(ct);
        return rows.Select(r => (r.Repository, Data: De<RepositoryData>(r.Data))).Where(x => x.Data is not null)
                   .ToDictionary(x => x.Repository, x => x.Data!);
    }

    public async Task SaveMetadataAsync(IReadOnlyDictionary<string, RepositoryData> metadata, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await using var db = Db();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Metadata.ExecuteDeleteAsync(ct);
        db.Metadata.AddRange(metadata.Select(x => new MetadataRow { Repository = x.Key, Data = Ser(x.Value) }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<FindingsData?> LoadFindingsAsync(CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await using var db = Db();
        var row = await db.Findings.AsNoTracking().OrderByDescending(x => x.Id).FirstOrDefaultAsync(ct);
        return De<FindingsData>(row?.Data);
    }

    public async Task SaveFindingsAsync(FindingsData findings, CancellationToken ct = default)
    {
        await EnsureAsync(ct);
        await using var db = Db();
        db.Findings.Add(new FindingsRow { Checked = findings.Checked, Data = Ser(findings) });
        await db.SaveChangesAsync(ct);
        var keepFrom = await db.Findings.OrderByDescending(x => x.Id).Skip(KeepFindings - 1).Select(x => (long?)x.Id).FirstOrDefaultAsync(ct);
        if (keepFrom is { } k) await db.Findings.Where(x => x.Id < k).ExecuteDeleteAsync(ct);
    }

    /// <summary>The context options of a provider: sqlite (a file, or an in-memory connection string for tests) or
    /// postgres (Npgsql).</summary>
    public static DbContextOptions<WizardDbContext> Options(string provider, string connectionString)
    {
        var b = new DbContextOptionsBuilder<WizardDbContext>();
        if (provider == DatabaseOptions.Postgres) b.UseNpgsql(connectionString);
        else b.UseSqlite(connectionString);
        // the one migration set is written by hand for both providers (no provider-specific model snapshot)
        b.ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
        return b.Options;
    }
}
