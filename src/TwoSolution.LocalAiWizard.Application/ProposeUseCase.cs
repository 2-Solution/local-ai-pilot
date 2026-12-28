using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Application;

/// <summary>The proposal for the selected use cases: main + fallback with their signals, the comparison with what runs,
/// the machine, the state, the catalog and the snapshot.</summary>
public sealed class ProposeUseCase(WizardPorts ports, ILogger<ProposeUseCase>? log = null)
{
    readonly ILogger log = log ?? NullLogger<ProposeUseCase>.Instance;

    internal sealed record Result(ProposalData Data, Plan Plan, Loaded Loaded);

    internal async Task<Result> ComputeAsync(CancellationToken ct, ConstraintsRequest? constraints = null)
    {
        var l = await Loader.LoadAsync(ports, ct, constraints);
        var i = l.Input;
        var plan = Selection.Propose(i, l.CloudModels);
        var effective = plan.Effective ?? i.EffectiveTier;
        var cmp = Explanation.Compare(i.UseCases, plan, i.Active, i.Gallery, i.Installed, effective, l.Configs, i.W.Ranking.SwitchMargin);
        var verdicts = Ratings.For(i.Ratings, i.UseCases);
        CandidateData? Cand(Candidate? c, string role)
        {
            if (c is null) return null;
            var st = Selection.RoleStatus(c.Name, role, i.Active, l.State.Pending);
            var progress = st["progress"] is double d ? d : (double?)null;
            var rating = verdicts[role].IsGood(c.Name) ? "good" : null;
            return Mapping.ToData(c, new StatusData(st.Code, progress), l.Book, rating);
        }
        var data = new ProposalData(
            i.UseCases, UseCaseCatalog.Key(i.UseCases), Findings.ProposalId(i.UseCases, plan.Main?.Name, plan.Fallback?.Name),
            new ActiveData(i.Active?.Main, i.Active?.Fallback), Mapping.ToData(i.Tier),
            new PlanData(Cand(plan.Main, "main"), Cand(plan.Fallback, "fallback"), plan.Notes, plan.FallbackBudgetGb,
                         [.. plan.Memory.Select(Mapping.ToData)], plan.BenchmarkMode)
            {
                CloseCall = plan.CloseCall,
                Variants = [.. plan.Variants.Select(Mapping.ToData)],
                Filtered = [.. plan.Filtered.Select(Mapping.ToData)],
            },
            new CompareData(Mapping.ToData(cmp.Main), Mapping.ToData(cmp.Fallback), cmp.Optimal),
            Mapping.ToData(l.State), l.Catalog, Loader.Summary(l.Snapshot, l.Book))
        { Limits = Constraints.Echo(l.Constraints, i.Tier, effective, i.Concurrency), RamBandwidth = new RamBandwidthData(i.Tier.RamBandwidth.Gbs, i.Tier.RamBandwidth.Source) };
        return new Result(data, plan, l);
    }

    public Task<Outcome<ProposalData>> ExecuteAsync(CancellationToken ct = default) => ExecuteAsync(null, ct);

    /// <summary>The proposal under the request's placement and resource limits (null fields: the configured defaults).</summary>
    public async Task<Outcome<ProposalData>> ExecuteAsync(ConstraintsRequest? constraints, CancellationToken ct = default)
    {
        if (Constraints.Invalid(constraints) is { } bad) return Outcome<ProposalData>.Fail(400, bad.Code, bad.Message);
        var r = await ComputeAsync(ct, constraints);
        log.LogInformation("Proposal {ProposalId} for {UseCases}: main {Main}, fallback {Fallback}, optimal {Optimal}",
            r.Data.ProposalId, r.Data.Usecases, r.Plan.Main?.Name, r.Plan.Fallback?.Name, r.Data.Compare.Optimal);
        return Outcome<ProposalData>.Ok(r.Data);
    }
}

/// <summary>The use-case catalog.</summary>
public sealed class ListUseCasesUseCase
{
    public static readonly IReadOnlySet<string> Privacy = new HashSet<string> { "legal", "medical" };

    public IReadOnlyList<UseCaseData> Execute()
        => [.. UseCaseCatalog.Categories.Select(c => new UseCaseData(c.Id, c.Abilities, Privacy.Contains(c.Id)))];
}

/// <summary>The stored state and the selection.</summary>
public sealed class StateUseCase(WizardPorts ports)
{
    public async Task<StateData> GetAsync(CancellationToken ct = default) => Mapping.ToData(await StateGate.ReadAsync(ports.Store, ct));

    public async Task<Outcome<IReadOnlyList<string>>> SelectAsync(SelectionRequest req, CancellationToken ct = default)
    {
        var sel = UseCaseCatalog.Known(req.Selected);
        await StateGate.UpdateAsync(ports.Store, s => (s with { Selected = sel }, 0), ct);
        return Outcome<IReadOnlyList<string>>.Ok(sel);
    }
}

/// <summary>Liveness plus the catalog and snapshot status (no secrets).</summary>
public sealed class StatusUseCase(WizardPorts ports, string version)
{
    public async Task<HealthData> ExecuteAsync(CancellationToken ct = default)
    {
        var catalog = Loader.Status(await SourceReader.CatalogAsync(ports, ct));
        var snap = Loader.Current(await ports.Store.LoadSnapshotAsync(ct), ports.Sources);
        return new HealthData("ok", version, catalog, Loader.Summary(snap, Loader.Book(snap, ports.Weights)), ports.Host.Configured);
    }
}
