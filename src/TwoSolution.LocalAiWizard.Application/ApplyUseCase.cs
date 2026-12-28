using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.RegularExpressions;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Application;

/// <summary>Apply and Revert: only queue the downloads; the models in use keep answering, the switch round switches once
/// both new models are downloaded and loaded. Revert queues the previous setup the same way and rates the setup it
/// leaves "not good" for these use cases. A new apply replaces a waiting one (its downloads are cancelled).</summary>
public sealed class ApplyUseCase(WizardPorts ports, ILogger<ApplyUseCase>? log = null)
{
    readonly ILogger log = log ?? NullLogger<ApplyUseCase>.Instance;

    static readonly Regex Name = new(@"^[A-Za-z0-9._-]{1,80}$", RegexOptions.CultureInvariant);

    public static Outcome<PendingData>? NotConnected(WizardPorts ports, bool reachable)
    {
        if (!ports.Runtime.Enabled || !reachable)
            return Outcome<PendingData>.Fail(503, "localai_not_connected", "LocalAI gallery not connected: nothing can be downloaded or switched.");
        if (!ports.Host.Configured)
            return Outcome<PendingData>.Fail(503, "host_actions_not_configured", "The host actions are not configured: the switch cannot be made.");
        return null;
    }

    public Task<Outcome<PendingData>> ApplyAsync(ApplyRequest req, CancellationToken ct = default) => QueueAsync(req, false, ct);

    public Task<Outcome<PendingData>> RevertAsync(WhoRequest req, CancellationToken ct = default) => QueueAsync(new ApplyRequest(null, null, req.Who), true, ct);

    async Task<Outcome<PendingData>> QueueAsync(ApplyRequest req, bool revert, CancellationToken ct)
    {
        if (Constraints.Invalid(req.Constraints) is { } bad) return Outcome<PendingData>.Fail(400, bad.Code, bad.Message);
        var proposal = await new ProposeUseCase(ports).ComputeAsync(ct, req.Constraints);
        var l = proposal.Loaded;
        if (NotConnected(ports, l.RuntimeReachable) is { } fail) return fail;
        string main, fb;
        if (revert)
        {
            var prev = l.State.Previous;
            if (prev is null || prev.Main == "") return Outcome<PendingData>.Fail(404, "no_previous", "There is no previous setup.");
            (main, fb) = (prev.Main, prev.Fallback ?? "");
        }
        else if (!string.IsNullOrEmpty(req.ProposalId))
        {
            if (req.ProposalId != proposal.Data.ProposalId)
                return Outcome<PendingData>.Fail(409, "proposal_changed", "The proposal changed since it was shown; reload it.");
            (main, fb) = (proposal.Plan.Main?.Name ?? "", proposal.Plan.Fallback?.Name ?? "");
        }
        else (main, fb) = (req.Main ?? "", req.Fallback ?? "");
        if (!Name.IsMatch(main) || (fb != "" && !Name.IsMatch(fb))) return Outcome<PendingData>.Fail(400, "model_name_invalid", "model name invalid");
        var i = l.Input;
        var have = i.Installed.Select(m => m.Name).ToHashSet();
        var gal = i.Gallery.GroupBy(m => m.Name).ToDictionary(g => g.Key, g => g.First());
        foreach (var n in new[] { main, fb }.Where(n => n != ""))
            if (!gal.ContainsKey(n) && !have.Contains(n)) return Outcome<PendingData>.Fail(400, "unknown_model", $"the catalog has no model {n}");
        var jobs = new Dictionary<string, string>();
        try
        {
            foreach (var n in new[] { main, fb }.Where(n => n != "").Distinct())
                if (!have.Contains(n) && await ports.Runtime.ApplyAsync(n, ct) is { } uuid) jobs[n] = uuid;
        }
        catch (Exception e)
        {
            log.LogWarning("Download for the switch to {Main} / {Fallback} failed: {Error}", main, fb, Cut(e.Message, 300));
            return Outcome<PendingData>.Fail(502, "download_failed", Cut(e.Message, 300));
        }
        var mem = SwitchMemory(i, gal, main, fb, i.Active?.Main, l.Configs);
        var now = Loader.Now(ports.Clock);
        var who = string.IsNullOrWhiteSpace(req.Who) ? "api" : req.Who!;
        var replaced = new List<string>();
        var (_, pending) = await StateGate.UpdateAsync(ports.Store, s =>
        {
            replaced.AddRange((s.Pending?.Jobs.Values ?? []).Where(u => !jobs.ContainsValue(u)));
            var ratings = s.Ratings;
            if (revert)
                ratings = SwitchMachine.RateLeft(ratings, new ActiveSetup(i.Active?.Main ?? s.Applied?.Main, i.Active?.Fallback ?? s.Applied?.Fallback),
                                                 main, fb, s.Selected, who, now, ports.Ids.NewId);
            var p = SwitchMachine.Queue(main, fb, who, now, jobs, revert, i.Active?.Main ?? s.Applied?.Main ?? "",
                                        i.Active?.Fallback ?? s.Applied?.Fallback ?? "", mem.MainGpu, mem.FbGpu, mem.FbRam, mem.Pauses, mem.LoadS);
            return (s with { Pending = p, Ratings = ratings }, p);
        }, ct);
        foreach (var u in replaced) await TryCancel(u, ct);
        log.LogInformation("Switch queued ({Kind}) by {Who}: main {Main}, fallback {Fallback}, downloads {Downloads}, replaced {Replaced}",
            revert ? "revert" : "apply", who, main, fb, jobs.Count, replaced.Count);
        return Outcome<PendingData>.Ok(Mapping.ToData(pending), 202);
    }

    async Task TryCancel(string uuid, CancellationToken ct)
    {
        try { await ports.Runtime.CancelAsync(uuid, ct); } catch (Exception) { /* a failed cancel is no error here */ }
    }

    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    /// <summary>The memory figures of a queued switch with the plan's accounting (the old main model's memory counts as
    /// free): the GPU parts, the fallback's RAM part, whether the old main is unloaded first, the expected load time.</summary>
    internal static (double? MainGpu, double? FbGpu, double? FbRam, bool Pauses, int? LoadS) SwitchMemory(
        PlanInput i, IReadOnlyDictionary<string, GalleryModel> gal, string main, string fb, string? old, IReadOnlyDictionary<string, ModelConfig> configs)
    {
        var t = i.Tier;
        GalleryModel M(string n) => gal.GetValueOrDefault(n) ?? i.Installed.FirstOrDefault(x => x.Name == n) ?? GalleryModel.Named(n);
        var mgb = Memory.Footprint(M(main), configs.GetValueOrDefault(main), t);
        var mpl = Memory.Place(mgb, t);
        var fgb = fb != "" ? Memory.Footprint(M(fb), configs.GetValueOrDefault(fb), null, Memory.FallbackContext()) : null;
        var fpl = Memory.Place(fgb, t, mpl?.GpuGb ?? 0);
        var pauses = old is not null && !ModelReading.SameModel(old, main) && Memory.SwitchPauses(t, mpl?.GpuGb, fpl?.GpuGb);
        return (mpl?.GpuGb, fpl?.GpuGb, fpl?.RamGb is > 0 ? fpl.RamGb : null, pauses,
                mgb is not null || fgb is not null ? Memory.ExpectedLoadSeconds(mgb, fgb) : null);
    }
}

/// <summary>Cancels a waiting switch: the models in use keep running, LocalAI's downloads are cancelled.</summary>
public sealed class CancelUseCase(WizardPorts ports)
{
    public async Task<Outcome<PendingData>> ExecuteAsync(WhoRequest req, CancellationToken ct = default)
    {
        var (_, p) = await StateGate.UpdateAsync(ports.Store, s => s.Pending is null ? (null, (PendingSwitch?)null) : (s with { Pending = null }, s.Pending), ct);
        if (p is null) return Outcome<PendingData>.Fail(404, "nothing_waits", "nothing waits");
        if (ports.Runtime.Enabled && p.State is SwitchPhase.Downloading)
            foreach (var u in p.Jobs.Values.Where(u => !string.IsNullOrEmpty(u)))
                try { await ports.Runtime.CancelAsync(u, ct); } catch (Exception) { /* best effort */ }
        return Outcome<PendingData>.Ok(Mapping.ToData(p));
    }
}

/// <summary>The admin's verdicts: rate the main or the fallback model per use-case set, remove a rating.</summary>
public sealed class RateUseCase(WizardPorts ports)
{
    public async Task<Outcome<RatingData>> RateAsync(RateRequest req, CancellationToken ct = default)
    {
        var model = req.Model;
        if (string.IsNullOrEmpty(model) && req.Role is "main" or "fallback" && ports.Host.Configured)
        {
            try
            {
                var a = await ports.Host.ActiveAsync(ct);
                model = req.Role == "main" ? a?.Main : a?.Fallback;
            }
            catch (Exception) { model = null; }
        }
        try
        {
            var now = Loader.Now(ports.Clock);
            var (_, row) = await StateGate.UpdateAsync(ports.Store, s =>
            {
                var r = Ratings.Create(ports.Ids.NewId(), model, req.Role, req.Verdict, s.Selected, req.Who ?? "api", now, req.Comment);
                return (s with { Ratings = Ratings.Add(s.Ratings, r) }, r);
            }, ct);
            return Outcome<RatingData>.Ok(Mapping.ToData(row));
        }
        catch (DomainException e) { return Outcome<RatingData>.Fail(400, "invalid", e.Message); }
    }

    public async Task<Outcome<bool>> UnrateAsync(string id, CancellationToken ct = default)
    {
        var (_, gone) = await StateGate.UpdateAsync(ports.Store, s =>
            s.Ratings.Any(r => r.Id == id) ? (s with { Ratings = [.. s.Ratings.Where(r => r.Id != id)] }, true) : (null, false), ct);
        return gone ? Outcome<bool>.Ok(true) : Outcome<bool>.Fail(404, "unknown", "unknown rating");
    }
}

/// <summary>The one-time import of an earlier state file (the host application's former use-case choice).</summary>
public sealed class ImportStateUseCase(WizardPorts ports)
{
    public async Task<Outcome<bool>> ExecuteAsync(ImportRequest req, CancellationToken ct = default)
    {
        var (_, ok) = await StateGate.UpdateAsync(ports.Store, s =>
        {
            if (s.Imported) return (null, false);
            var data = new StateData(req.Selected ?? s.Selected, req.Applied, req.Pending, req.Previous, req.History ?? [], req.Ratings ?? [], true,
                                     Mapping.ToData(s).ToolProbes);
            return (Mapping.ToDomain(data) with { Imported = true }, true);
        }, ct);
        return ok ? Outcome<bool>.Ok(true) : Outcome<bool>.Fail(409, "already_imported", "the state was imported before");
    }
}
