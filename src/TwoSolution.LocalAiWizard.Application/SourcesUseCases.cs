using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Application;

/// <summary>GET /api/v1/sources: every configured source (kinds, origin, effective weight, built-in or external,
/// license, attribution, last refresh, rows, dropped records, unmapped models, error) plus the internal "own" signals;
/// filterable by kind and origin. No secrets.</summary>
public sealed class ListSourcesUseCase(WizardPorts ports)
{
    public async Task<SourcesData> ExecuteAsync(string? kind = null, string? origin = null, CancellationToken ct = default)
    {
        var snap = await ports.Store.LoadSnapshotAsync(ct);
        var w = ports.Weights;
        var outp = new List<SourceStatusData>();
        var consensus = Loader.Book(Loader.Current(snap, ports.Sources), w)?.ConsensusBySource;
        foreach (var cs in ports.Sources.Sources)
        {
            var kinds = await SourceReader.KindsAsync(cs, ct);
            SourceManifest? m = null;
            string? error = null;
            try { m = await cs.Source.ManifestAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { error = RefreshBenchmarksUseCase.Short(e); }
            var run = snap?.Runs?.GetValueOrDefault(cs.Id);
            var (rows, dropped, last) = (run?.Rows ?? 0, run?.Dropped ?? 0, run?.LastRefresh);
            if (cs.Enabled && m is not null && !kinds.Contains(SourceKinds.Benchmark))
                (rows, dropped, error) = await CountAsync(cs, kinds, ct);
            var o = m?.Origin ?? "unknown";
            outp.Add(new SourceStatusData(cs.Id, m?.Name ?? cs.Id, kinds, o, cs.Enabled, cs.BuiltIn, cs.BuiltIn ? null : cs.Url, m?.License,
                m?.Attribution, m?.Homepage, kinds.Contains(SourceKinds.Benchmark) ? w.SourceWeight(o, cs.Weight) : null, m?.Frozen == true,
                m?.Updated, cs.Note, last, rows, dropped, run?.Unmapped ?? 0, error ?? run?.Error, cs.Host, cs.HostOverridden)
            {
                Consensus = consensus is not null && consensus.TryGetValue(cs.Id, out var c) ? new ConsensusStatusData(c.Checked, c.Downweighted, c.Excluded) : null,
            });
        }
        foreach (var (id, name) in new[] { ("own-runs", "Own run statistics"), ("own-tool-probe", "Tool-call probe"), ("own-ratings", "User ratings") })
            outp.Add(new SourceStatusData(id, name, ["signal"], SourceOrigins.Own, true, true, null, null, null, null, w.OriginWeight(SourceOrigins.Own),
                                          false, null, "measured on this machine; beats external values", null, 0, 0, 0, null));
        var list = outp.Where(x => string.IsNullOrEmpty(kind) || x.Kinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
                       .Where(x => string.IsNullOrEmpty(origin) || string.Equals(x.Origin, origin, StringComparison.OrdinalIgnoreCase)).ToList();
        return new SourcesData(list, ports.Sources.ConfigError);
    }

    static async Task<(int Rows, int Dropped, string? Error)> CountAsync(ConfiguredSource cs, IReadOnlyList<string> kinds, CancellationToken ct)
    {
        try
        {
            if (kinds.Contains(SourceKinds.Capability) && !kinds.Contains(SourceKinds.Catalog)) { var d = await cs.Source.CapabilitiesAsync(ct); return (d.Items.Count, d.Dropped, null); }
            if (kinds.Contains(SourceKinds.Catalog)) { var d = await cs.Source.ModelsAsync(ct); return (d.Items.Count, d.Dropped, null); }
            if (kinds.Contains(SourceKinds.Mapping)) { var d = await cs.Source.MappingsAsync(ct); return (d.Items.Count, d.Dropped, null); }
            if (kinds.Contains(SourceKinds.Measurement)) { var d = await cs.Source.MeasurementsAsync(ct); return (d.Items.Count, d.Dropped, null); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { return (0, 0, RefreshBenchmarksUseCase.Short(e)); }
        return (0, 0, null);
    }
}

/// <summary>Serves the built-in connectors under /sources/{id}/... in the Source Protocol v1 (manifest, results,
/// models, models/{id}, mappings, measurements) - so the protocol is proven by the built-ins and reusable by others.</summary>
public sealed class ServeSourceUseCase(WizardPorts ports)
{
    ConfiguredSource? Find(string id) => ports.Sources.BuiltIns.FirstOrDefault(s => s.Id == id);

    public async Task<Outcome<object>> ExecuteAsync(string id, string document, string? modelId = null, CancellationToken ct = default)
    {
        if (Find(id) is not { } cs) return Outcome<object>.Fail(404, "unknown_source", $"no built-in source '{id}'");
        try
        {
            object? result = document switch
            {
                "manifest" => await cs.Source.ManifestAsync(ct),
                "results" when cs.Kinds.Contains(SourceKinds.Benchmark) => (await cs.Source.ResultsAsync(ct)).Items,
                "models" when modelId is null && cs.Kinds.Contains(SourceKinds.Catalog) => (await cs.Source.ModelsAsync(ct)).Items,
                "models" when modelId is not null && cs.Kinds.Contains(SourceKinds.Metadata) => await cs.Source.ModelAsync(modelId, ct),
                "mappings" when cs.Kinds.Contains(SourceKinds.Mapping) => (await cs.Source.MappingsAsync(ct)).Items,
                "measurements" when cs.Kinds.Contains(SourceKinds.Measurement) => (await cs.Source.MeasurementsAsync(ct)).Items,
                "capabilities" when cs.Kinds.Contains(SourceKinds.Capability) && cs.Kinds.Contains(SourceKinds.Catalog)
                    => SourceReader.CatalogCapabilities((await cs.Source.ModelsAsync(ct)).Items, ports.Weights),
                "capabilities" when cs.Kinds.Contains(SourceKinds.Capability) => (await cs.Source.CapabilitiesAsync(ct)).Items,
                _ => null,
            };
            return result is null ? Outcome<object>.Fail(404, "not_found", $"source '{id}' has no '{document}'{(modelId is null ? "" : " for " + modelId)}")
                                  : Outcome<object>.Ok(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (NotSupportedException) { return Outcome<object>.Fail(404, "not_found", $"source '{id}' has no '{document}'"); }
        catch (Exception e) { return Outcome<object>.Fail(502, "source_failed", RefreshBenchmarksUseCase.Short(e)); }
    }
}

/// <summary>POST /api/v1/sources/validate: checks a URL against the Source Protocol v1 - the manifest, then every kind
/// it lists, with the schema check per record (invalid records are counted and their first errors shown).</summary>
public sealed class ValidateSourceUseCase(WizardPorts ports, ILogger<ValidateSourceUseCase>? log = null)
{
    readonly ILogger log = log ?? NullLogger<ValidateSourceUseCase>.Instance;

    public async Task<Outcome<ValidationReport>> ExecuteAsync(ValidateSourceRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.Url) || !Uri.TryCreate(req.Url, UriKind.Absolute, out _))
            return Outcome<ValidationReport>.Fail(400, "invalid_url", "url must be an absolute URL");
        ISource src;
        try { src = ports.Sources.Open(req.Url); }
        catch (ArgumentException e) { return Outcome<ValidationReport>.Fail(400, "url_not_allowed", e.Message); }
        var errors = new List<string>();
        SourceManifest? m = null;
        try { m = await src.ManifestAsync(ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { errors.Add("manifest: " + RefreshBenchmarksUseCase.Short(e)); }
        var kinds = new List<KindReport>();
        foreach (var k in m?.Kinds ?? [])
        {
            try
            {
                kinds.Add(k switch
                {
                    SourceKinds.Benchmark => Report(k, await src.ResultsAsync(ct)),
                    SourceKinds.Catalog => Report(k, await src.ModelsAsync(ct)),
                    SourceKinds.Mapping => Report(k, await src.MappingsAsync(ct)),
                    SourceKinds.Measurement => Report(k, await src.MeasurementsAsync(ct)),
                    SourceKinds.Capability => Report(k, await src.CapabilitiesAsync(ct)),
                    SourceKinds.Metadata => new KindReport(k, 0, 0, ["metadata is per model (GET models/{id}); not checked without an id"]),
                    _ => new KindReport(k, 0, 0, [$"unknown kind '{k}'"]),
                });
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e) { kinds.Add(new KindReport(k, 0, 0, [RefreshBenchmarksUseCase.Short(e)])); }
        }
        var valid = m is not null && errors.Count == 0 && kinds.All(x => x.Errors.Count == 0 || x.Kind == SourceKinds.Metadata) && kinds.Any(x => x.Items > 0 || x.Kind == SourceKinds.Metadata);
        if (!valid)
            log.LogWarning("Source validation failed for {Host}: {Errors}", new Uri(req.Url).Host,
                errors.Concat(kinds.SelectMany(x => x.Errors.Select(e => $"{x.Kind}: {e}"))).Take(5).ToArray());
        return Outcome<ValidationReport>.Ok(new ValidationReport(req.Url, valid, m, kinds, errors));
    }

    static KindReport Report<T>(string kind, SourceDocument<T> d)
        => new(kind, d.Items.Count, d.Dropped, d.Items.Count == 0 && d.Dropped == 0 ? ["no records"] : d.Errors ?? []);
}

/// <summary>The weights: the defaults in code with the Weights section laid over them, validated (an invalid section
/// keeps the defaults and reports the error); GET /api/v1/settings/weights shows the effective values.</summary>
public sealed class WeightsUseCase(WizardPorts ports)
{
    public static (Weights Weights, string? Error) Effective(WeightsSettings? s)
    {
        if (s is null) return (Weights.Default, null);
        var w = Merge(s);
        var errors = w.Validate();
        return errors.Count == 0 ? (w, null) : (Weights.Default, string.Join("; ", errors));
    }

    /// <summary>The errors of a Weights section (empty when valid) - the start-up and reload check.</summary>
    public static IReadOnlyList<string> Validate(WeightsSettings? s) => s is null ? [] : Merge(s).Validate();

    static Weights Merge(WeightsSettings s)
    {
        var d = Weights.Default;
        var sg = s.Signals;
        var signals = sg is null ? null : new SignalWeights(
            sg.EstimateTrust ?? d.Signals.EstimateTrust, sg.SizeTermPerDoubling ?? d.Signals.SizeTermPerDoubling, sg.MinRuns ?? d.Signals.MinRuns,
            sg.RunOkMin ?? d.Signals.RunOkMin, sg.RunGoodMin ?? d.Signals.RunGoodMin, sg.RunGoodBonus ?? d.Signals.RunGoodBonus,
            sg.RunMaxPenalty ?? d.Signals.RunMaxPenalty, sg.RatingVeto ?? d.Signals.RatingVeto, sg.RecentBonus ?? d.Signals.RecentBonus,
            sg.FairlyRecentBonus ?? d.Signals.FairlyRecentBonus, sg.FlakyToolPenalty ?? d.Signals.FlakyToolPenalty,
            sg.UnknownToolsPenalty ?? d.Signals.UnknownToolsPenalty, sg.CuratedCapabilityBonus ?? d.Signals.CuratedCapabilityBonus,
            sg.VendorCapabilityWeight ?? d.Signals.VendorCapabilityWeight, sg.UnknownAbilityPenalty ?? d.Signals.UnknownAbilityPenalty,
            sg.DerivativeDiscount ?? d.Signals.DerivativeDiscount);
        var rk = s.Ranking;
        var ranking = rk is null ? null : new RankingWeights(rk.SwitchMargin ?? d.Ranking.SwitchMargin, rk.GoodMargin ?? d.Ranking.GoodMargin,
            rk.MinTokPerSec ?? d.Ranking.MinTokPerSec, rk.SoftSpeedTokPerSec ?? d.Ranking.SoftSpeedTokPerSec,
            rk.MainMayUseRam ?? d.Ranking.MainMayUseRam, rk.FallbackMayUnloadMain ?? d.Ranking.FallbackMayUnloadMain,
            rk.FallbackUnloadPenalty ?? d.Ranking.FallbackUnloadPenalty, rk.MinContextTokens ?? d.Ranking.MinContextTokens,
            rk.KvCacheQ8 ?? d.Ranking.KvCacheQ8, rk.CloseCallMargin ?? d.Ranking.CloseCallMargin, rk.MaxVariants ?? d.Ranking.MaxVariants,
            rk.CloseCallSpeedRatio ?? d.Ranking.CloseCallSpeedRatio, rk.CloseCallQualityGap ?? d.Ranking.CloseCallQualityGap,
            rk.CloseCallSizeRatio ?? d.Ranking.CloseCallSizeRatio, rk.RamSpillPenalty ?? d.Ranking.RamSpillPenalty,
            rk.CloseCallComfortTokPerSec ?? d.Ranking.CloseCallComfortTokPerSec, rk.MinSpeedVsLessRamPercent ?? d.Ranking.MinSpeedVsLessRamPercent,
            rk.FallbackQualityGap ?? d.Ranking.FallbackQualityGap);
        var cs = s.Consensus;
        var dc = d.Consensus;
        var consensus = cs is null ? null : new ConsensusSettings(cs.Enabled ?? dc.Enabled, cs.MinSources ?? dc.MinSources, cs.Majority ?? dc.Majority,
            cs.MinRobustZ ?? dc.MinRobustZ, cs.MinPointGap ?? dc.MinPointGap, (cs.Mode ?? dc.Mode).ToLowerInvariant(), cs.DownweightFactor ?? dc.DownweightFactor,
            cs.WeakBelow ?? dc.WeakBelow, cs.CapabilityMinBenchmarks ?? dc.CapabilityMinBenchmarks, cs.SourceFindingRate ?? dc.SourceFindingRate,
            cs.SourceFindingMin ?? dc.SourceFindingMin);
        static IReadOnlyDictionary<string, double> Low(Dictionary<string, double> d) => d.ToDictionary(x => x.Key.ToLowerInvariant(), x => x.Value);
        return Weights.Merge(d, s.Origins,
            s.UseCases?.Where(k => k.Value.Benchmarks is not null).ToDictionary(k => k.Key.ToLowerInvariant(), k => Low(k.Value.Benchmarks!)),
            signals, s.Quantization, ranking, s.Anchors, s.FrozenCaps,
            s.UseCases?.Where(k => k.Value.Abilities is not null).ToDictionary(k => k.Key.ToLowerInvariant(), k => Low(k.Value.Abilities!)),
            s.Tags?.ToDictionary(k => k.Key.ToLowerInvariant(), k => (k.Value ?? "").ToLowerInvariant()), consensus);
    }

    public WeightsData Execute()
    {
        var (w, error) = Effective(ports.WeightsSettings?.Invoke());
        var sg = w.Signals;
        return new WeightsData(w.Origins, w.UseCases, new Dictionary<string, object>
        {
            ["estimate_trust"] = sg.EstimateTrust, ["size_term_per_doubling"] = sg.SizeTermPerDoubling, ["min_runs"] = sg.MinRuns,
            ["run_ok_min"] = sg.RunOkMin, ["run_good_min"] = sg.RunGoodMin, ["run_good_bonus"] = sg.RunGoodBonus,
            ["run_max_penalty"] = sg.RunMaxPenalty, ["rating_veto"] = sg.RatingVeto, ["recent_bonus"] = sg.RecentBonus,
            ["fairly_recent_bonus"] = sg.FairlyRecentBonus, ["flaky_tool_penalty"] = sg.FlakyToolPenalty, ["unknown_tools_penalty"] = sg.UnknownToolsPenalty,
            ["curated_capability_bonus"] = sg.CuratedCapabilityBonus, ["vendor_capability_weight"] = sg.VendorCapabilityWeight,
            ["unknown_ability_penalty"] = sg.UnknownAbilityPenalty, ["derivative_discount"] = sg.DerivativeDiscount,
        }, w.Quantization, new Dictionary<string, object>
        {
            ["switch_margin"] = w.Ranking.SwitchMargin, ["good_margin"] = w.Ranking.GoodMargin,
            ["min_tok_per_sec"] = w.Ranking.MinTokPerSec, ["soft_speed_tok_per_sec"] = w.Ranking.SoftSpeedTokPerSec,
            ["main_may_use_ram"] = w.Ranking.MainMayUseRam, ["fallback_may_unload_main"] = w.Ranking.FallbackMayUnloadMain,
            ["fallback_unload_penalty"] = w.Ranking.FallbackUnloadPenalty, ["min_context_tokens"] = w.Ranking.MinContextTokens,
            ["kv_cache_q8"] = w.Ranking.KvCacheQ8, ["close_call_margin"] = w.Ranking.CloseCallMargin, ["max_variants"] = w.Ranking.MaxVariants,
            ["close_call_speed_ratio"] = w.Ranking.CloseCallSpeedRatio, ["close_call_quality_gap"] = w.Ranking.CloseCallQualityGap,
            ["close_call_size_ratio"] = w.Ranking.CloseCallSizeRatio, ["ram_spill_penalty"] = w.Ranking.RamSpillPenalty,
            ["close_call_comfort_tok_per_sec"] = w.Ranking.CloseCallComfortTokPerSec, ["min_speed_vs_less_ram_percent"] = w.Ranking.MinSpeedVsLessRamPercent,
            ["fallback_quality_gap"] = w.Ranking.FallbackQualityGap,
        }, w.Anchors, error)
        {
            Abilities = w.Abilities, Tags = w.Tags,
            Consensus = new Dictionary<string, object>
            {
                ["enabled"] = w.Consensus.Enabled, ["min_sources"] = w.Consensus.MinSources, ["majority"] = w.Consensus.Majority,
                ["min_robust_z"] = w.Consensus.MinRobustZ, ["min_point_gap"] = w.Consensus.MinPointGap, ["mode"] = w.Consensus.Mode,
                ["downweight_factor"] = w.Consensus.DownweightFactor, ["weak_below"] = w.Consensus.WeakBelow,
                ["capability_min_benchmarks"] = w.Consensus.CapabilityMinBenchmarks, ["source_finding_rate"] = w.Consensus.SourceFindingRate,
                ["source_finding_min"] = w.Consensus.SourceFindingMin,
            },
        };
    }
}
