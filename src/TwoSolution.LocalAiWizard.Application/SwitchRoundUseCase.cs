using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Application;

/// <summary>One round of the background switch: a waiting switch moves on (downloads -> unloading only when old and new
/// do not fit and only after every download is complete -> loading -> switching -> applied or failed); otherwise the
/// applied fallback is kept in the routed chain (drift check). Long steps run outside the state gate; a switch that was
/// cancelled or replaced meanwhile is never written back.</summary>
public sealed class SwitchRoundUseCase(WizardPorts ports, ILogger<SwitchRoundUseCase>? log = null)
{
    readonly ILogger log = log ?? NullLogger<SwitchRoundUseCase>.Instance;

    /// <summary>Probe the fallback's tool calls after it loaded; broken fails the switch (the fallback serves agents).</summary>
    public bool ProbeOnSwitch { get; init; } = true;

    public async Task<Outcome<string>> ExecuteAsync(CancellationToken ct = default)
    {
        var rt = ports.Runtime;
        var s = await StateGate.ReadAsync(ports.Store, ct);
        var p = s.Pending;
        if (p is not null && p.State != SwitchPhase.Failed)
        {
            if (!rt.Enabled) return Outcome<string>.Fail(503, "localai_not_connected", "LocalAI gallery not connected");
            var note = await PendingRoundAsync(p, ct);
            log.LogInformation("Switch to {Main} / {Fallback} (phase {Phase}): {Note}", p.Main, p.Fallback, p.State, note);
            return Outcome<string>.Ok(note);
        }
        if (p is not null) return Outcome<string>.Ok("failed: " + Cut(p.Error ?? "", 120));
        if (!rt.Enabled || !rt.ChainConfigured || string.IsNullOrEmpty(s.Applied?.Fallback)) return Outcome<string>.Ok("nothing waits");
        try
        {
            var targets = await rt.ChainTargetsAsync(ct);
            var have = (await rt.InstalledAsync(ct)).ToHashSet();
            var fb = SwitchMachine.ChainDrift(s, Selection.ChainFallback(new ModelConfig(FailoverTargets: targets), rt.CloudModels), targets is not null, have);
            if (fb is null) return Outcome<string>.Ok("nothing waits");
            await rt.PostChainAsync(fb, ct);
            log.LogInformation("Failover chain restored to {Fallback}", fb);
            return Outcome<string>.Ok("chain restored: " + fb);
        }
        catch (Exception e)
        {
            log.LogWarning("Failover chain check failed: {Error}", Cut(e.Message, 120));
            return Outcome<string>.Ok("chain check failed: " + Cut(e.Message, 120));
        }
    }

    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    /// <summary>Writes the switch back unless it was cancelled or replaced meanwhile (its ts differs).</summary>
    Task<bool> Commit(PendingSwitch p, Func<AdvisorState, AdvisorState>? complete = null, CancellationToken ct = default)
        => StateGate.UpdateAsync(ports.Store, s =>
        {
            if (s.Pending?.Ts != p.Ts) return (null, false);
            return (complete is null ? s with { Pending = p } : complete(s), true);
        }, ct).ContinueWith(t => t.Result.Result, ct);

    async Task<string> PendingRoundAsync(PendingSwitch p, CancellationToken ct)
    {
        var rt = ports.Runtime;
        var now = ports.Clock.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        var have = (await rt.InstalledAsync(ct)).ToHashSet();
        var jobs = new Dictionary<string, JobState>();
        foreach (var n in new[] { p.Main, p.Fallback }.Where(n => !string.IsNullOrEmpty(n) && !have.Contains(n)))
        {
            JobState st = JobState.Unknown;
            if (p.Jobs.TryGetValue(n, out var uuid) && !string.IsNullOrEmpty(uuid))
            {
                try { st = Mapping.ToDomain(await rt.JobAsync(uuid, ct)); } catch (Exception) { st = JobState.Unknown; }
            }
            jobs[n] = st;
        }
        var (next, outcome, changed) = SwitchMachine.ObserveDownloads(p, have, jobs, now);
        if (outcome == SwitchMachine.DownloadOutcome.Failed) { await Commit(next, null, ct); return "failed: " + next.Error; }
        if (outcome == SwitchMachine.DownloadOutcome.Downloading)
        {
            if (changed) await Commit(next, null, ct);
            return $"downloading: {next.Main}" + (next.Fallback != "" ? " + " + next.Fallback : "");
        }
        // every download is complete: unload first when old and new do not fit, then load, then switch
        var roomFits = true;
        if (!string.IsNullOrEmpty(next.OldMain) && !ModelReading.SameModel(next.OldMain, next.Main))
        {
            var l = await Loader.LoadAsync(ports, ct);
            roomFits = !Memory.SwitchPauses(l.Input.Tier, next.MainGpuGb, next.FbGpuGb);
        }
        var pause = SwitchMachine.NeedsUnload(next, roomFits);
        var iso = Loader.Now(ports.Clock);
        if (pause)
        {
            next = SwitchMachine.Enter(next, SwitchPhase.Unloading, iso, true);
            if (!await Commit(next, null, ct)) return "cancelled";
            try { await rt.UnloadAsync(next.OldMain, ct); }
            catch (Exception e) { await Commit(SwitchMachine.UnloadFailed(next, e.Message), null, ct); return "failed: unloading"; }
        }
        next = SwitchMachine.Enter(next, SwitchPhase.Loading, iso, pause);
        if (!await Commit(next, null, ct)) return "cancelled";
        try
        {
            if (next.Fallback != "") await ports.Host.PlaceAsync(next.Fallback, next.FallbackRamGb, ct);
            await rt.WarmAsync(next.Main, ct);
            if (next.Fallback != "") await rt.WarmAsync(next.Fallback, ct);
            if (ProbeOnSwitch && next.Fallback != "")
            {
                var probe = await new ProbeUseCase(ports).RunAsync(next.Fallback, ct);
                if (probe.Result == ToolProbe.Broken)
                    throw new InvalidOperationException($"the fallback's tool calls are broken ({probe.Ok}/{probe.Total} valid)");
            }
        }
        catch (Exception e)
        {
            var note = pause ? await Restore(next, ct) : "";
            await Commit(SwitchMachine.LoadFailed(next, e.Message, pause, note), null, ct);
            return "loading failed";
        }
        next = SwitchMachine.Enter(next, SwitchPhase.Switching, Loader.Now(ports.Clock));
        if (!await Commit(next, null, ct)) return "cancelled";
        string output;
        try
        {
            output = await ports.Host.SetDefaultAsync(next.Main, ct);
            if (next.Fallback != "")
            {
                output += " " + await ports.Host.SetFallbackAsync(next.Fallback, ct);
                if (rt.ChainConfigured) { await rt.PostChainAsync(next.Fallback, ct); output += " chain switched"; }
            }
        }
        catch (Exception e)
        {
            var note = pause ? await Restore(next, ct) : "";
            await Commit(SwitchMachine.SwitchFailed(next, e.Message, note), null, ct);
            return "switch failed";
        }
        var done = next;
        await Commit(done, s => SwitchMachine.Complete(s, done, output, pause, Loader.Now(ports.Clock)), ct);
        return "switched to " + done.Main;
    }

    /// <summary>After an unload: the new main model leaves the GPU again and the old one is loaded back (best effort).</summary>
    async Task<string> Restore(PendingSwitch p, CancellationToken ct)
    {
        try { await ports.Runtime.UnloadAsync(p.Main, ct); } catch (Exception) { /* best effort */ }
        try { await ports.Runtime.LoadAsync(p.OldMain, ct); return SwitchMachine.RestoreNote(p.OldMain, null); }
        catch (Exception e) { return SwitchMachine.RestoreNote(p.OldMain, e.Message); }
    }
}

/// <summary>The tool-call probe (ADR 0002 step 8): N tool-call requests through the runtime and the model's chat
/// template give ok / flaky / broken; the result is stored and a broken fallback is excluded.</summary>
public sealed class ProbeUseCase(WizardPorts ports)
{
    internal async Task<ProbeRecord> RunAsync(string model, CancellationToken ct)
    {
        var ok = 0;
        for (var n = 0; n < ToolProbe.Requests; n++)
        {
            try { if (await ports.Runtime.ToolCallAsync(model, ct)) ok++; } catch (Exception) { /* an error is an invalid call */ }
        }
        var rec = new ProbeRecord(ToolProbe.Judge(ok, ToolProbe.Requests), ok, ToolProbe.Requests, Loader.Now(ports.Clock));
        await StateGate.UpdateAsync(ports.Store, s => (s with { ToolProbes = new Dictionary<string, ProbeRecord>(s.ToolProbes) { [model] = rec } }, 0), ct);
        return rec;
    }

    public async Task<Outcome<ProbeData>> ExecuteAsync(ProbeRequest req, CancellationToken ct = default)
    {
        if (!ports.Runtime.Enabled) return Outcome<ProbeData>.Fail(503, "localai_not_connected", "LocalAI gallery not connected");
        var model = req.Model ?? "";
        IReadOnlyList<string> have;
        try { have = await ports.Runtime.InstalledAsync(ct); }
        catch (Exception) { return Outcome<ProbeData>.Fail(503, "localai_not_connected", "LocalAI not reachable"); }
        if (!have.Contains(model)) return Outcome<ProbeData>.Fail(400, "unknown_model", "only installed models can be probed");
        var r = await RunAsync(model, ct);
        return Outcome<ProbeData>.Ok(new ProbeData(r.Result, r.Ok, r.Total, r.Ts));
    }
}
