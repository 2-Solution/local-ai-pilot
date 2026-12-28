using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TwoSolution.LocalAiWizard.Application;

namespace TwoSolution.LocalAiWizard;

/// <summary>Wakes the switch loop at once after an apply.</summary>
public sealed class SwitchSignal
{
    readonly SemaphoreSlim signal = new(0, 1);

    public void Set()
    {
        try { signal.Release(); } catch (SemaphoreFullException) { /* already set */ }
    }

    public Task<bool> WaitAsync(TimeSpan t, CancellationToken ct) => signal.WaitAsync(t, ct);
}

/// <summary>The switch rounds: every 30 s while a switch waits, every 5 minutes otherwise (chain drift check).</summary>
internal sealed class SwitchLoop(SwitchRoundUseCase round, StateUseCase state, SwitchSignal wake, ILogger<SwitchLoop> log) : BackgroundService
{
    public static readonly TimeSpan WaitingEvery = TimeSpan.FromSeconds(30), IdleEvery = TimeSpan.FromMinutes(5);

    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(20), ct); } catch (OperationCanceledException) { return; }
        while (!ct.IsCancellationRequested)
        {
            var waits = false;
            using var scope = log.BeginScope(new Dictionary<string, object> { ["RunId"] = Guid.NewGuid().ToString("N"), ["Loop"] = "switch" });
            try
            {
                var o = await round.ExecuteAsync(ct);
                if (o.Value is { } note && note != "nothing waits") log.LogInformation("switch round: {Note}", note);
                var p = (await state.GetAsync(ct)).Pending;
                waits = p is not null && p.State != "failed";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { log.LogWarning(e, "Switch round failed: {Error}", e.Message); }
            try { await wake.WaitAsync(waits ? WaitingEvery : IdleEvery, ct); } catch (OperationCanceledException) { break; }
        }
    }
}

/// <summary>The benchmark sources that are due (checked hourly; each source has its own Refresh, default weekly) and
/// the daily findings check.</summary>
internal sealed class RefreshLoop(RefreshBenchmarksUseCase refresh, CheckUseCase check, ILogger<RefreshLoop> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch (OperationCanceledException) { return; }
        var lastCheck = DateTimeOffset.MinValue;
        while (!ct.IsCancellationRequested)
        {
            using var scope = log.BeginScope(new Dictionary<string, object> { ["RunId"] = Guid.NewGuid().ToString("N"), ["Loop"] = "refresh" });
            try
            {
                if (await refresh.RunIfDueAsync(ct) is { } o) log.LogInformation("benchmark snapshot refreshed: {Rows} rows", o.Value?.Rows);
                if (DateTimeOffset.UtcNow - lastCheck > TimeSpan.FromDays(1))
                {
                    var f = await check.CheckAsync(ct);
                    lastCheck = DateTimeOffset.UtcNow;
                    log.LogInformation("findings: {Count}", f.Findings.Count);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { log.LogWarning(e, "Refresh or daily check failed: {Error}", e.Message); }
            try { await Task.Delay(TimeSpan.FromHours(1), ct); } catch (OperationCanceledException) { break; }
        }
    }
}
