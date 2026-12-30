using Microsoft.Data.Sqlite;
using Shouldly;
using Testcontainers.PostgreSql;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Infrastructure;
using TwoSolution.LocalAiWizard.Infrastructure.Persistence;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>What every provider of the EF Core state store must do (ADR 0011): round trips, one row per rating id,
/// snapshot and findings history kept short, source status as rows.</summary>
public abstract class StateStoreContract
{
    internal static CancellationToken Ct => TestContext.Current.CancellationToken;
    private protected abstract EfStateStore Store { get; }

    internal static StateData State(int n) => new(
        ["coding", "general"], new AppliedData($"main-{n}", "fb", "op", "2026-12-25T10:00:00Z", "", "", false, false), null,
        new SetupData("old-main", "old-fb", "2026-12-24T10:00:00Z"),
        [new SetupData("a", "b", "2026-12-20T10:00:00Z"), new SetupData("c", "d", "2026-12-21T10:00:00Z")],
        [new RatingData("r1", "m", "main", "good", "coding", "fine", "", "op", "2026-12-22T10:00:00Z"),
         new RatingData("r2", "m", "main", "bad", "coding", "slow", "speed", "op", "2026-12-23T10:00:00Z")],
        true, new Dictionary<string, ProbeData> { ["m"] = new("ok", 5, 5, "2026-12-25T09:00:00Z") });

    internal static SnapshotData Snapshot(int n) => new($"2026-12-{n:00}T00:00:00Z", [], ["x"], ["y"],
        new Dictionary<string, SourceRunData> { ["livebench"] = new($"2026-12-{n:00}T00:00:00Z", 10 + n, 1, null), ["aa"] = new(null, 0, 0, "403", Refused: true) });

    [Fact]
    public async Task AnEmptyStoreHasNothing()
    {
        (await Store.LoadStateAsync(Ct)).ShouldBeNull();
        (await Store.LoadSnapshotAsync(Ct)).ShouldBeNull();
        (await Store.LoadFindingsAsync(Ct)).ShouldBeNull();
        (await Store.LoadMetadataAsync(Ct)).ShouldBeEmpty();
        (await Store.CanConnectAsync(Ct)).ShouldBeTrue();
    }

    [Fact]
    public async Task TheStateRoundTrips()
    {
        await Store.SaveStateAsync(State(1), Ct);
        var back = await Store.LoadStateAsync(Ct);
        back.ShouldNotBeNull();
        back.Selected.ShouldBe(["coding", "general"]);
        back.Applied!.Main.ShouldBe("main-1");
        back.Previous!.Main.ShouldBe("old-main");
        back.History.Select(h => h.Main).ShouldBe(["a", "c"]);
        back.Ratings.Select(r => r.Id).ShouldBe(["r1", "r2"]);
        back.ToolProbes!["m"].Ok.ShouldBe(5);
        back.Imported.ShouldBeTrue();

        var pending = new PendingData("p", "q", "op", "2026-12-25T11:00:00Z", new Dictionary<string, string> { ["p"] = "job1" }, "downloading",
            new Dictionary<string, double?> { ["p"] = 0.5 }, new Dictionary<string, DownloadData>(), null,
            0, 0, false, "old-main", "old-fb", 8, null, 4, true, 60, new Dictionary<string, string>());
        await Store.SaveStateAsync(State(2) with { Pending = pending, History = [] }, Ct);
        back = await Store.LoadStateAsync(Ct);
        back!.Applied!.Main.ShouldBe("main-2");
        back.Pending!.Jobs["p"].ShouldBe("job1");
        back.History.ShouldBeEmpty();

        await Store.SaveStateAsync(State(3), Ct);
        (await Store.LoadStateAsync(Ct))!.Pending.ShouldBeNull();
    }

    [Fact]
    public async Task OnlyTheLatestSnapshotsAreKeptAndTheSourceStatusIsRows()
    {
        for (var i = 1; i <= EfStateStore.KeepSnapshots + 3; i++) await Store.SaveSnapshotAsync(Snapshot(i), Ct);
        var back = await Store.LoadSnapshotAsync(Ct);
        back!.Fetched.ShouldBe($"2026-12-{EfStateStore.KeepSnapshots + 3:00}T00:00:00Z");
        back.Runs!["livebench"].Rows.ShouldBe(10 + EfStateStore.KeepSnapshots + 3);
        back.Runs["aa"].Refused.ShouldBeTrue();
        await using var db = new WizardDbContext(Options);
        db.Snapshots.Count().ShouldBe(EfStateStore.KeepSnapshots);
        db.SourceRuns.Count().ShouldBe(2);
    }

    [Fact]
    public async Task MetadataAndFindingsRoundTrip()
    {
        await Store.SaveMetadataAsync(new Dictionary<string, RepositoryData> { ["org/m"] = new("org/m", [], "2026-01-01") }, Ct);
        (await Store.LoadMetadataAsync(Ct))["org/m"].CreatedAt.ShouldBe("2026-01-01");
        for (var i = 0; i < EfStateStore.KeepFindings + 2; i++) await Store.SaveFindingsAsync(new FindingsData($"check-{i}", []), Ct);
        (await Store.LoadFindingsAsync(Ct))!.Checked.ShouldBe($"check-{EfStateStore.KeepFindings + 1}");
        await using var db = new WizardDbContext(Options);
        db.Findings.Count().ShouldBe(EfStateStore.KeepFindings);
    }

    private protected abstract Microsoft.EntityFrameworkCore.DbContextOptions<WizardDbContext> Options { get; }
}

/// <summary>The SQLite provider on a shared in-memory database (kept alive by one open connection).</summary>
public sealed class SqliteStateStoreTests : StateStoreContract, IDisposable
{
    readonly SqliteConnection keepAlive;
    readonly string connection = $"Data Source=lap-{Guid.NewGuid():N};Mode=Memory;Cache=Shared";

    public SqliteStateStoreTests()
    {
        keepAlive = new SqliteConnection(connection);
        keepAlive.Open();
        Options = EfStateStore.Options(DatabaseOptions.Sqlite, connection);
        Store = new EfStateStore(Options, DatabaseOptions.Sqlite);
    }

    public void Dispose() => keepAlive.Dispose();
    private protected override EfStateStore Store { get; }
    private protected override Microsoft.EntityFrameworkCore.DbContextOptions<WizardDbContext> Options { get; }
}

/// <summary>The one-time import of the earlier JSON file store.</summary>
public sealed class FileImportTests : IDisposable
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    readonly string dir = Directory.CreateTempSubdirectory("lap-import-").FullName;
    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public async Task TheJsonFilesAreImportedOnceAndRenamed()
    {
        var files = new FileStateStore(dir);
        await files.SaveStateAsync(StateStoreContract.State(7), Ct);
        await files.SaveSnapshotAsync(StateStoreContract.Snapshot(3), Ct);
        await files.SaveFindingsAsync(new FindingsData("check-x", []), Ct);
        await files.SaveMetadataAsync(new Dictionary<string, RepositoryData> { ["org/m"] = new("org/m", []) }, Ct);

        var db = $"Data Source={Path.Combine(dir, "localai-wizard.db")}";
        var store = new EfStateStore(EfStateStore.Options(DatabaseOptions.Sqlite, db), DatabaseOptions.Sqlite, dir);
        (await store.LoadStateAsync(Ct))!.Applied!.Main.ShouldBe("main-7");
        (await store.LoadSnapshotAsync(Ct))!.Runs!["livebench"].Rows.ShouldBe(13);
        (await store.LoadFindingsAsync(Ct))!.Checked.ShouldBe("check-x");
        (await store.LoadMetadataAsync(Ct)).Keys.ShouldBe(["org/m"]);
        foreach (var f in new[] { "state.json", "snapshot.json", "findings.json", "metadata.json" })
        {
            File.Exists(Path.Combine(dir, f)).ShouldBeFalse();
            File.Exists(Path.Combine(dir, f + ".imported")).ShouldBeTrue();
        }

        // a later start with a stray old file never overwrites the database
        await files.SaveStateAsync(StateStoreContract.State(9), Ct);
        var again = new EfStateStore(EfStateStore.Options(DatabaseOptions.Sqlite, db), DatabaseOptions.Sqlite, dir);
        (await again.LoadStateAsync(Ct))!.Applied!.Main.ShouldBe("main-7");
        File.Exists(Path.Combine(dir, "state.json")).ShouldBeTrue();
    }

    [Fact]
    public async Task TheDefaultStoreIsSqliteInTheDataFolder()
    {
        var store = Adapters.Store(new DataOptions { Dir = dir });
        await store.SaveStateAsync(StateStoreContract.State(1), Ct);
        ((IStoreHealth)store).Provider.ShouldBe(DatabaseOptions.Sqlite);
        File.Exists(Path.Combine(dir, "localai-wizard.db")).ShouldBeTrue();
        new DatabaseOptions { Provider = "postgres" }.Validate().ShouldNotBeEmpty();
        new DatabaseOptions { Provider = "mysql" }.Validate().ShouldNotBeEmpty();
    }

    [Fact]
    public async Task ADatabaseFromBeforeTheRenameStaysInUse()
    {
        // ADR 0020: an installation up to 0.2.x has local-ai-pilot.db; it is used as it is, not moved, not started anew
        var old = Path.Combine(dir, DatabaseOptions.OldFileName);
        var before = new EfStateStore(EfStateStore.Options(DatabaseOptions.Sqlite, $"Data Source={old}"), DatabaseOptions.Sqlite);
        await before.SaveStateAsync(StateStoreContract.State(5), Ct);

        var log = new Lines();
        var store = Adapters.Store(new DataOptions { Dir = dir }, null, log);
        (await store.LoadStateAsync(Ct))!.Applied!.Main.ShouldBe("main-5");
        await store.SaveStateAsync(StateStoreContract.State(6), Ct);
        (await before.LoadStateAsync(Ct))!.Applied!.Main.ShouldBe("main-6");
        File.Exists(Path.Combine(dir, DatabaseOptions.FileName)).ShouldBeFalse();
        log.ShouldContain(l => l.Contains("local-ai-pilot.db") && l.Contains("nothing is moved"));
    }

    [Fact]
    public async Task TheNewDatabaseWinsAndTheIgnoredOldOneIsNamed()
    {
        await Adapters.Store(new DataOptions { Dir = dir }).SaveStateAsync(StateStoreContract.State(1), Ct);
        await File.WriteAllTextAsync(Path.Combine(dir, DatabaseOptions.OldFileName), "left alone", Ct);
        var log = new Lines();
        (await Adapters.Store(new DataOptions { Dir = dir }, null, log).LoadStateAsync(Ct))!.Applied!.Main.ShouldBe("main-1");
        log.ShouldContain(l => l.Contains("local-ai-pilot.db") && l.Contains("is ignored"));
        (await File.ReadAllTextAsync(Path.Combine(dir, DatabaseOptions.OldFileName), Ct)).ShouldBe("left alone");
    }

    sealed class Lines : List<string>, Microsoft.Extensions.Logging.ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id, TState state, Exception? e,
                                Func<TState, Exception?, string> format) => Add(format(state, e));
    }

    [Fact]
    public void TheDefaultConnectionIsAbsoluteAndCreatable()
    {
        // a bare relative "Data Source=" makes the migration fail with "unable to open database file" when
        // the working directory is not the data folder; Microsoft.Data.Sqlite 10 rejects "Directory=", so the
        // workaround is the absolute path plus Mode=ReadWriteCreate
        var o = new DatabaseOptions();
        var cs = o.Connection(dir);
        cs.ShouldStartWith($"Data Source={Path.GetFullPath(Path.Combine(dir, "localai-wizard.db"))}");
        cs.ShouldContain("Mode=ReadWriteCreate");
        // a configured connection string is used as it is
        var configured = "Data Source=custom.db";
        new DatabaseOptions { ConnectionString = configured }.Connection(dir).ShouldBe(configured);
    }

    [Fact]
    public async Task MigrationSucceedsWhenTheWorkingDirectoryIsNotTheDataFolder()
    {
        // the failure of 25.12.2026 on the service host: Migrate() against the default connection built from
        // a data folder while the current directory is somewhere else. The old connection string ("Data
        // Source=<dir>/localai-wizard.db", relative when dir is) threw SqliteException 14 here.
        var original = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(Path.GetPathRoot(original)!);
            var store = Adapters.Store(new DataOptions { Dir = dir });
            await store.SaveStateAsync(StateStoreContract.State(4), Ct);
            (await store.LoadStateAsync(Ct))!.Applied!.Main.ShouldBe("main-4");
            File.Exists(Path.Combine(dir, "localai-wizard.db")).ShouldBeTrue();
        }
        finally { Directory.SetCurrentDirectory(original); }
    }
}

/// <summary>The same contract on a real PostgreSQL (Testcontainers); skipped when no Docker is available, always run in CI.</summary>
public sealed class PostgresStateStoreTests : StateStoreContract, IAsyncLifetime
{
    static readonly Lazy<Task<PostgreSqlContainer?>> Server = new(StartAsync);
    EfStateStore? store;
    Microsoft.EntityFrameworkCore.DbContextOptions<WizardDbContext>? options;

    static async Task<PostgreSqlContainer?> StartAsync()
    {
        try
        {
            var c = new PostgreSqlBuilder("postgres:18-alpine").Build();
            await c.StartAsync();
            return c;
        }
        catch (Exception) when (Environment.GetEnvironmentVariable("CI") is null) { return null; }
    }

    public async ValueTask InitializeAsync()
    {
        var server = await Server.Value;
        if (server is null) Assert.Skip("Docker is not available (the PostgreSQL tests always run in CI)");
        // one database per test: the contract expects an empty store
        var name = $"lap_{Guid.NewGuid():N}";
        await using (var admin = new Npgsql.NpgsqlConnection(server.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var cmd = new Npgsql.NpgsqlCommand($"CREATE DATABASE {name}", admin);
            await cmd.ExecuteNonQueryAsync(Ct);
        }
        var cs = new Npgsql.NpgsqlConnectionStringBuilder(server.GetConnectionString()) { Database = name }.ConnectionString;
        options = EfStateStore.Options(DatabaseOptions.Postgres, cs);
        store = new EfStateStore(options, DatabaseOptions.Postgres);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    private protected override EfStateStore Store => store!;
    private protected override Microsoft.EntityFrameworkCore.DbContextOptions<WizardDbContext> Options => options!;

    [Fact]
    public async Task JsonDocumentsAreJsonbOnPostgres()
    {
        await Store.SaveSnapshotAsync(Snapshot(1), Ct);
        await using var db = new WizardDbContext(Options);
        await using var conn = (Npgsql.NpgsqlConnection)Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.GetDbConnection(db.Database);
        await conn.OpenAsync(Ct);
        await using var cmd = new Npgsql.NpgsqlCommand("SELECT data_type FROM information_schema.columns WHERE table_name = 'snapshots' AND column_name = 'data'", conn);
        (await cmd.ExecuteScalarAsync(Ct)).ShouldBe("jsonb");
    }
}
