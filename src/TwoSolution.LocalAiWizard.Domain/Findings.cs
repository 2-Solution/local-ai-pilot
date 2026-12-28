using System.Globalization;
using System.Text;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>What a caller can do about a finding: apply-proposal (with the proposal id), cancel-switch,
/// refresh-benchmarks, probe, or none.</summary>
public sealed record FindingAction(string Kind, string? ProposalId = null, string? Main = null, string? Fallback = null, string? Model = null);

/// <summary>A thing that needs action. The fingerprint is a stable hash of what defines the situation (kind, use-case
/// set, models, the facts that matter) - never of times or scores - so callers can dedupe; a changed situation gets a
/// new fingerprint.</summary>
public sealed record Finding(string Id, string Fingerprint, string Kind, string Severity, string Title, string Explanation,
                             IReadOnlyList<Signal> Signals, IReadOnlyList<string> UseCases, IReadOnlyList<string> Models,
                             FindingAction Action, IReadOnlyDictionary<string, object> Params);

/// <summary>Everything the findings are judged from.</summary>
public sealed record FindingInput(
    Plan Plan, IReadOnlyList<string> UseCases, ActiveSetup Active, PendingSwitch? Pending, string NowIso,
    IReadOnlyDictionary<string, string>? ToolProbes = null, IReadOnlyDictionary<string, RunStats>? RunStats = null,
    IReadOnlyList<Rating>? Ratings = null, string? SnapshotFetched = null, IReadOnlyList<string>? Refused = null,
    bool CatalogConnected = true, BenchmarkBook? Book = null, Weights? Weights = null)
{
    public double Margin => (Weights ?? Domain.Weights.Default).Ranking.SwitchMargin;
}

/// <summary>The findings rules (ADR 0002): better proposal, fallback missing or dominated, broken tool calls of what
/// runs, a failed or stuck switch, poor own run statistics or a bad rating of the active model, a stale snapshot or a
/// refused refresh, the catalog not connected, a source the consensus check excludes unusually often.</summary>
public static class Findings
{
    public const string Info = "info", Warning = "warning", Critical = "critical";
    public const double StuckHours = 2;

    /// <summary>FNV-1a 64 over the parts: stable across processes and platforms.</summary>
    public static string Hash(params string?[] parts)
    {
        ulong h = 14695981039346656037UL;
        foreach (var b in Encoding.UTF8.GetBytes(string.Join("\u001f", parts.Select(p => p ?? ""))))
        {
            h ^= b;
            h *= 1099511628211UL;
        }
        return h.ToString("x16", CultureInfo.InvariantCulture);
    }

    /// <summary>The id of a proposal: use-case set + main + fallback.</summary>
    public static string ProposalId(IReadOnlyList<string> cats, string? main, string? fallback)
        => "p-" + Hash("proposal", UseCaseCatalog.Key(cats), main, fallback)[..8];

    static Finding Make(string kind, string severity, string title, string explanation, IReadOnlyList<string> cats, IReadOnlyList<string> models,
                        FindingAction action, IReadOnlyList<string?> facts, IReadOnlyList<Signal>? signals = null, params (string, object?)[] ps)
    {
        var fp = Hash([kind, UseCaseCatalog.Key(cats), .. models, .. facts]);
        return new Finding($"f-{kind}-{fp[..8]}", fp, kind, severity, title, explanation, signals ?? [], cats, models, action,
                           ps.Where(p => p.Item2 is not null).ToDictionary(p => p.Item1, p => p.Item2!));
    }

    static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    public static IReadOnlyList<Finding> Evaluate(FindingInput i)
    {
        var outp = new List<Finding>();
        var cats = i.UseCases;
        var p = i.Plan;
        var am = i.Active.Main;
        var af = string.IsNullOrEmpty(i.Active.Fallback) ? null : i.Active.Fallback;
        var pid = ProposalId(cats, p.Main?.Name, p.Fallback?.Name);
        var apply = new FindingAction("apply-proposal", pid, p.Main?.Name, p.Fallback?.Name);
        var changes = p.Main is not null && (!ModelReading.SameModel(p.Main.Name, am) || (p.Fallback is not null && !ModelReading.SameModel(p.Fallback.Name, af)));

        if (!i.CatalogConnected)
            outp.Add(Make("gallery_not_connected", Warning, "LocalAI gallery not connected",
                "The catalog cannot be read; proposals use the installed models only and nothing can be downloaded.",
                cats, [], new FindingAction("none"), ["catalog"]));

        // better proposal: keep-or-switch says switch (the margin counts) - for the main model, or the fallback
        if (p.Main is not null && am is not null && !ModelReading.SameModel(p.Main.Name, am) && p.Main.Margin is { } mg)
            outp.Add(Make("better_proposal", Info, "A clearly better main model is available",
                $"{p.Main.Name} scores {F(p.Main.Strength)} against {F(p.RunningMain?.Strength ?? p.Main.Strength - mg)} (+{F(mg)}, margin {F(i.Margin)}).",
                cats, [p.Main.Name, am, p.Fallback?.Name ?? ""], apply, [p.Main.Name, am, p.Fallback?.Name, af],
                Explanation.Signals(p.Main, i.Book), ("margin", mg), ("min", i.Margin), ("role", "main")));
        else if (p.Fallback is not null && af is not null && !ModelReading.SameModel(p.Fallback.Name, af))
            outp.Add(Make("better_proposal", Info, "A better fallback model is available",
                $"{p.Fallback.Name} replaces the fallback {af} (clearly stronger, margin {F(i.Margin)}).",
                cats, [p.Fallback.Name, af], apply, [p.Main?.Name, p.Fallback.Name, af],
                Explanation.Signals(p.Fallback, i.Book), ("min", i.Margin), ("role", "fallback")));

        if (am is not null && af is null)
            outp.Add(Make("fallback_missing", Warning, "No fallback model runs",
                p.Fallback is not null ? $"When the cloud fails nothing large answers; {p.Fallback.Name} is proposed." : "When the cloud fails nothing large answers, and no candidate fits this machine.",
                cats, [am, p.Fallback?.Name ?? ""], p.Fallback is not null ? apply : new FindingAction("none"), [am, p.Fallback?.Name]));
        else if (p.RunningFallback is { } rf && p.RunningMain is { } rm
                 && ((!rf.Score.EstimateOnly && !rm.Score.EstimateOnly && rf.Strength <= rm.Strength) || Selection.Dominates(rm, rf)))
            outp.Add(Make("fallback_dominated", Warning, "The fallback is no stronger than the main model",
                $"The fallback {rf.Name} ({F(rf.Strength)}) does not beat the main model {rm.Name} ({F(rm.Strength)}).",
                cats, [rf.Name, rm.Name], changes ? apply : new FindingAction("none"), [rf.Name, rm.Name], Explanation.Signals(rf, i.Book)));

        foreach (var (role, name) in new[] { ("main", am), ("fallback", af) })
        {
            if (name is null) continue;
            if (i.ToolProbes is not null && i.ToolProbes.TryGetValue(name, out var probe) && probe == ToolProbe.Broken)
                outp.Add(Make("tool_probe_broken", role == "fallback" ? Critical : Warning, $"Tool calls of the {role} model are broken",
                    $"The tool-call probe of {name} failed; agents that call tools do not work with it.",
                    cats, [name], changes ? apply : new FindingAction("probe", Model: name), [role, name], null, ("role", role)));
            if (i.RunStats is not null && i.RunStats.TryGetValue(name, out var rs) && rs.Runs >= Scoring.MinRuns && rs.SuccessHigh is { } hi && hi < Scoring.OkMin)
                outp.Add(Make("poor_run_stats", Warning, $"The {role} model fails too often",
                    $"{name}: success rate at most {F(hi * 100)} % over {rs.Runs} runs (needs {F(Scoring.OkMin * 100)} %).",
                    cats, [name], changes ? apply : new FindingAction("none"), [role, name],
                    [new Signal("run_stats", Raw: rs.Success, Label: $"{rs.Runs} runs", Category: SourceOrigin.Own, Origin: SourceOrigin.Own)], ("role", role), ("runs", rs.Runs), ("success_high", hi)));
            if (Ratings.For(i.Ratings, cats)[role].IsBad(name))
                outp.Add(Make("bad_rating", Warning, $"The {role} model is rated \"not good\"",
                    $"{name} is rated \"not good\" for these use cases but still runs.",
                    cats, [name], changes ? apply : new FindingAction("none"), [role, name], [new Signal("rating", Label: "bad", Category: SourceOrigin.Own, Origin: SourceOrigin.Own)], ("role", role)));
        }

        if (i.Pending is { } pend)
        {
            if (pend.State == SwitchPhase.Failed)
                outp.Add(Make("switch_failed", Critical, "The model switch failed",
                    pend.Error ?? "The waiting switch failed; the old models keep answering.",
                    cats, [pend.Main, pend.Fallback], new FindingAction("cancel-switch"), [pend.Main, pend.Fallback, pend.Ts], null, ("error", pend.Error)));
            else
            {
                var since = pend.PhaseTs.TryGetValue(pend.State, out var ts) ? ts : pend.Ts;
                if (Hours(since, i.NowIso) is { } h && h > StuckHours)
                    outp.Add(Make("switch_stuck", Warning, "The model switch is stuck",
                        $"The switch to {pend.Main} sits in the phase {pend.State} for {F(h)} hours.",
                        cats, [pend.Main, pend.Fallback], new FindingAction("cancel-switch"), [pend.Main, pend.Fallback, pend.Ts, pend.State],
                        null, ("state", pend.State), ("hours", Math.Round(h, 1))));
            }
        }

        if (i.Refused is { Count: > 0 })
            outp.Add(Make("refresh_refused", Warning, "The benchmark refresh was refused for some sources",
                $"The new data of {string.Join(", ", i.Refused)} lost too many rows; the previous data is kept.",
                cats, [], new FindingAction("refresh-benchmarks"), [i.SnapshotFetched, .. i.Refused], null, ("sources", i.Refused)));
        else if (Snapshots.IsStale(i.SnapshotFetched, i.NowIso))
            outp.Add(Make("snapshot_stale", Info, "The benchmark snapshot is stale",
                i.SnapshotFetched is null ? "No benchmark snapshot yet; the proposal rests on estimates." : $"The benchmark snapshot is from {i.SnapshotFetched}.",
                cats, [], new FindingAction("refresh-benchmarks"), [i.SnapshotFetched ?? "none"], null, ("fetched", i.SnapshotFetched)));

        // a source whose values the consensus check excludes unusually often is likely broken or stale (ADR 0012)
        if (i.Book is { } book)
        {
            var cs = (i.Weights ?? Domain.Weights.Default).Consensus;
            foreach (var (src, st) in book.ConsensusBySource.OrderBy(x => x.Key, StringComparer.Ordinal))
                if (st.Excluded >= cs.SourceFindingMin && st.ExclusionRate >= cs.SourceFindingRate)
                    outp.Add(Make("source_suspect", Warning, $"Source {src} disagrees with the other sources unusually often",
                        $"{st.Excluded} of {st.Checked} values of {src} that other sources also measured deviate grossly from them and were excluded; the source may be broken or stale.",
                        cats, [], new FindingAction("refresh-benchmarks"), [src, book.Date], null, ("source", src), ("excluded", st.Excluded), ("checked", st.Checked)));
        }
        return outp;
    }

    static double? Hours(string? from, string now)
    {
        if (!DateTime.TryParse(from, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var f)
            || !DateTime.TryParse(now, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var n)) return null;
        return (n - f).TotalHours;
    }
}
