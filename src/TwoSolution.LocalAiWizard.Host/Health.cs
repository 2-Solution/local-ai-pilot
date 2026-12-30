using System.Diagnostics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TwoSolution.LocalAiWizard.Abstractions.Ports;

namespace TwoSolution.LocalAiWizard.Host;

/// <summary>The health endpoints (ADR 0014): /health/live (the process answers, no checks), /health/startup (the
/// database is migrated), /health/ready (database, LocalAI, a source snapshot or an enabled source). No key needed;
/// the answer names each check, its status and duration, never a connection string or a key.</summary>
internal static class Health
{
    public const string Ready = "ready", Startup = "startup";

    public sealed record CheckResult(string Name, string Status, double DurationMs, string? Description);
    public sealed record HealthReportData(string Status, double DurationMs, IReadOnlyList<CheckResult> Checks);

    public static void Add(IServiceCollection services)
        => services.AddHealthChecks()
            .AddCheck<DatabaseCheck>("database", tags: [Ready, Startup])
            .AddCheck<InferenceCheck>("localai", tags: [Ready])
            .AddCheck<DataCheck>("data", tags: [Ready]);

    public static void Map(IEndpointRouteBuilder e)
    {
        e.MapGet("/health/live", () => Results.Json(new HealthReportData("Healthy", 0, [])))
         .Produces<HealthReportData>().WithTags("status").WithSummary("Liveness: the process answers (no checks, no key needed)");
        e.MapGet("/health/startup", (HealthCheckService h, CancellationToken ct) => Run(h, Startup, ct))
         .Produces<HealthReportData>().Produces<HealthReportData>(503).WithTags("status")
         .WithSummary("Startup: the database is reachable and migrated (no key needed)");
        e.MapGet("/health/ready", (HealthCheckService h, CancellationToken ct) => Run(h, Ready, ct))
         .Produces<HealthReportData>().Produces<HealthReportData>(503).WithTags("status")
         .WithSummary("Readiness: database, LocalAI and source data; 503 only when the database fails, Degraded otherwise (no key needed)");
    }

    static async Task<IResult> Run(HealthCheckService h, string tag, CancellationToken ct)
    {
        var report = await h.CheckHealthAsync(r => r.Tags.Contains(tag), ct);
        var data = new HealthReportData(report.Status.ToString(), Math.Round(report.TotalDuration.TotalMilliseconds, 1),
            [.. report.Entries.Select(x => new CheckResult(x.Key, x.Value.Status.ToString(), Math.Round(x.Value.Duration.TotalMilliseconds, 1), x.Value.Description))]);
        return Results.Json(data, statusCode: report.Status == HealthStatus.Unhealthy ? 503 : 200);
    }

    /// <summary>The database answers and is migrated. Unhealthy otherwise: without it nothing can be saved.</summary>
    internal sealed class DatabaseCheck(IStoreHealth store) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            try
            {
                // migrate (and import) first: the check must pass on a database that is up but not yet migrated,
                // and the provider reports both "not reachable" and "migration failed" as an exception anyway
                await store.InitializeAsync(ct);
                return HealthCheckResult.Healthy($"{store.Provider}: migrated");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // the exception type only: a provider message can carry the host or the user of the connection string
                return HealthCheckResult.Unhealthy($"{store.Provider}: {e.GetType().Name}");
            }
        }
    }

    /// <summary>LocalAI answers. Degraded when it does not (proposals need its gallery, but the service still serves
    /// state, sources and findings); Healthy with a note when no inference system is configured.</summary>
    internal sealed class InferenceCheck(IInferenceSystem inference) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            if (!inference.Enabled) return HealthCheckResult.Healthy($"{inference.Provider}: not configured");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                return await inference.ReachableAsync(timeout.Token)
                    ? HealthCheckResult.Healthy($"{inference.Provider}: reachable")
                    : HealthCheckResult.Degraded($"{inference.Provider}: not reachable");
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return HealthCheckResult.Degraded($"{inference.Provider}: timeout"); }
        }
    }

    /// <summary>A source snapshot exists. Degraded before the first refresh (and when no source is enabled).</summary>
    internal sealed class DataCheck(IStoreHealth store, ISourceRegistry sources) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
        {
            var enabled = sources.Sources.Count(s => s.Enabled);
            if (enabled == 0) return HealthCheckResult.Degraded("no source enabled");
            try
            {
                var fetched = await store.SnapshotFetchedAsync(ct);
                return fetched is null
                    ? HealthCheckResult.Degraded($"no snapshot yet ({enabled} sources enabled, first refresh pending)")
                    : HealthCheckResult.Healthy($"snapshot {fetched}, {enabled} sources enabled");
            }
            catch (Exception e) when (e is not OperationCanceledException) { return HealthCheckResult.Degraded($"snapshot unreadable: {e.GetType().Name}"); }
        }
    }

    /// <summary>Migrates the database and imports the old files right at start (instead of on the first request);
    /// a failure is logged and retried on first use. The Host's Startup registers it - the store migration is part
    /// of the service's start-up, not of the library's composition root (ADR 0019).</summary>
    internal sealed class StoreInitializer(IStoreHealth store, ILogger<StoreInitializer> log) : IHostedService
    {
        public async Task StartAsync(CancellationToken ct)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                await store.InitializeAsync(ct);
                log.LogInformation("Database {Provider} ready in {Ms} ms", store.Provider, sw.ElapsedMilliseconds);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogError("Database {Provider} not ready at start ({Error}); retried on first use", store.Provider, e.GetType().Name);
            }
        }

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
