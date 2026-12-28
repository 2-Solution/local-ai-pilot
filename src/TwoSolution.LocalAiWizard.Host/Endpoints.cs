using Microsoft.AspNetCore.Mvc;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;
using TwoSolution.LocalAiWizard.Application;

namespace TwoSolution.LocalAiWizard.Host;

/// <summary>The HTTP endpoints: each one calls one use case and turns its outcome into a response.</summary>
internal static class Endpoints
{
    static IResult R<T>(Outcome<T> o) => o.IsOk ? Results.Json(o.Value, statusCode: o.Status) : Error(o);
    static IResult Error<T>(Outcome<T> o) => Problems.Result(o.Status, o.Error ?? "error", o.Message ?? "");

    const string ConstraintsDoc = "Optional query: placement=auto|gpu|ram (main model on GPU and RAM by the memory rules / fully on the GPU / "
        + "RAM only, the fallback then RAM only too), gpu_gb and ram_gb (the most memory the models may take; empty = the configured "
        + "default, else all; above the machine clamped), gpus=0,1 (GPU indexes). Nothing fits: note no_candidate_for_placement or "
        + "no_candidate_within_limits, never a silent relaxation; the answer echoes the effective limits. RAM bandwidth: ram_bw_gbs "
        + "(measured, wins), else ram_mts x 8 B x ram_channels capped by cpu_max_ram_bw_gbs, x the read efficiency; unknown: assumed "
        + "(ram_bandwidth.source). min_speed_vs_less_ram_percent: a candidate using RAM must reach this share of the speed of the best "
        + "candidate needing less RAM (filtered: slower_than_less_ram_alternative). concurrency=1-1024: expected parallel "
        + "requests; above 1 the main model is judged by the per-user speed under that load (plan.main.throughput: single, per-user and "
        + "aggregate tok/s, max_concurrency whose KV cache fits, basis). proposals=1-10 (only /proposal, ADR 0018): from 2 on the plan "
        + "always carries ranked alternatives for the main model - at least one speed-oriented (fastest) and one quality-oriented "
        + "(most_accurate) option plus the recommendation, each variant with rank (1 = the recommendation) and gap (score points below "
        + "it); 1 or empty: variants only on a close call. 400 placement_invalid / limit_invalid / "
        + "hardware_invalid / speed_floor_invalid / concurrency_invalid / proposals_invalid.";

    /// <summary>The optional query of the proposal, findings and check: placement, resource limits, RAM bandwidth facts,
    /// the relative speed floor (ADR 0016).</summary>
    public sealed record ConstraintsQuery(
        [property: FromQuery(Name = "placement")] string? Placement,
        [property: FromQuery(Name = "gpu_gb")] double? GpuGb,
        [property: FromQuery(Name = "ram_gb")] double? RamGb,
        [property: FromQuery(Name = "gpus")] string? Gpus,
        [property: FromQuery(Name = "ram_bw_gbs")] double? RamBwGbs,
        [property: FromQuery(Name = "ram_mts")] double? RamMts,
        [property: FromQuery(Name = "ram_channels")] int? RamChannels,
        [property: FromQuery(Name = "cpu_max_ram_bw_gbs")] double? CpuMaxRamBwGbs,
        [property: FromQuery(Name = "min_speed_vs_less_ram_percent")] double? MinSpeedVsLessRamPercent,
        [property: FromQuery(Name = "concurrency")] int? Concurrency,
        [property: FromQuery(Name = "proposals")] int? Proposals)
    {
        /// <summary>The request's constraints; null when `gpus` is no list of indexes.</summary>
        public ConstraintsRequest? Request()
        {
            List<int>? list = null;
            if (!string.IsNullOrWhiteSpace(Gpus))
            {
                list = [];
                foreach (var part in Gpus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (int.TryParse(part, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var i)) list.Add(i);
                    else return null;
            }
            return new ConstraintsRequest(string.IsNullOrWhiteSpace(Placement) ? null : Placement, GpuGb, RamGb, list)
            {
                RamBwGbs = RamBwGbs, RamMts = RamMts, RamChannels = RamChannels, CpuMaxRamBwGbs = CpuMaxRamBwGbs,
                MinSpeedVsLessRamPercent = MinSpeedVsLessRamPercent, Concurrency = Concurrency, Proposals = Proposals,
            };
        }
    }

    static IResult BadGpus() => Problems.Result(400, "limit_invalid", "gpus must list GPU indexes (0, 1, ...)");

    public sealed record CancelData(bool Ok, PendingData? Cancelled);
    public sealed record RatingResult(RatingData? Rating);
    public sealed record OkData(bool Ok);
    public sealed record ImportResult(bool Imported);
    public sealed record NoteData(string? Note);
    public sealed record PendingResult(PendingData? Pending);
    public sealed record ProbeResult(string Model, string Result, int Ok, int Total, string Ts);
    public sealed record StatusResult(HealthData Health, StateData State);

    static RouteHandlerBuilder Doc(this RouteHandlerBuilder b, string tag, string summary, string? description = null)
    {
        b.WithTags(tag).WithSummary(summary);
        if (description is not null) b.WithDescription(description);
        return b;
    }

    public static void Map(RouteGroupBuilder g, bool documented)
    {
        g.MapGet("/status", async (StatusUseCase s, StateUseCase st, CancellationToken ct) => Results.Json(new StatusResult(await s.ExecuteAsync(ct), await st.GetAsync(ct))))
         .Produces<StatusResult>().Doc("status", "Health plus the stored state");
        g.MapGet("/usecases", (ListUseCasesUseCase u) => Results.Json(u.Execute()))
         .Produces<IReadOnlyList<UseCaseData>>().Doc("recommendation", "The use cases and the abilities each needs");
        g.MapGet("/state", async (StateUseCase u, CancellationToken ct) => Results.Json(await u.GetAsync(ct)))
         .Produces<StateData>().Doc("recommendation", "The stored state: selection, applied setup, pending switch, ratings, probes");
        g.MapPut("/selection", async (SelectionRequest req, StateUseCase u, CancellationToken ct) => R(await u.SelectAsync(req, ct)))
         .Produces<IReadOnlyList<string>>().Doc("recommendation", "Select the use cases", "Unknown ids are dropped; the answer is the stored selection.");
        g.MapGet("/proposal", async (ProposeUseCase u, [AsParameters] ConstraintsQuery q, CancellationToken ct)
                => q.Request() is { } c ? R(await u.ExecuteAsync(c, ct)) : BadGpus())
         .Produces<ProposalData>().ProducesProblem(400).Doc("recommendation", "The proposal: main and fallback with signals, comparison and memory",
            "Every external value carries its source, link, date, origin and the weights that applied; the proposal_id identifies main + fallback. "
            + ConstraintsDoc);
        g.MapPost("/apply", async (ApplyRequest req, ApplyUseCase u, SwitchSignal wake, CancellationToken ct) => Wake(wake, await u.ApplyAsync(req, ct)))
         .Produces<PendingResult>(202).ProducesProblem(409).ProducesProblem(503)
         .Doc("switch", "Apply a proposal (download, load, then switch)",
            "409 proposal_changed when proposal_id no longer matches; 503 localai_not_connected / host_actions_not_configured.");
        g.MapPost("/revert", async (WhoRequest req, ApplyUseCase u, SwitchSignal wake, CancellationToken ct) => Wake(wake, await u.RevertAsync(req, ct)))
         .Produces<PendingResult>(202).Doc("switch", "Go back to the previous setup");
        g.MapPost("/cancel", async (WhoRequest req, CancelUseCase u, CancellationToken ct) =>
        {
            var o = await u.ExecuteAsync(req, ct);
            return o.IsOk ? Results.Json(new CancelData(true, o.Value)) : Error(o);
        }).Produces<CancelData>().Doc("switch", "Cancel a waiting switch");
        g.MapPost("/ratings", async (RateRequest req, RateUseCase u, CancellationToken ct) =>
        {
            var o = await u.RateAsync(req, ct);
            return o.IsOk ? Results.Json(new RatingResult(o.Value)) : Error(o);
        }).Produces<RatingResult>().Doc("ratings", "Rate a model for the selected use cases (good / bad)");
        g.MapDelete("/ratings/{id}", async (string id, RateUseCase u, CancellationToken ct) =>
        {
            var o = await u.UnrateAsync(id, ct);
            return o.IsOk ? Results.Json(new OkData(true)) : Error(o);
        }).Produces<OkData>().Doc("ratings", "Remove a rating");
        g.MapGet("/benchmarks", async (RefreshBenchmarksUseCase u, CancellationToken ct) => Results.Json(await u.GetAsync(ct)))
         .Produces<SnapshotSummary>().Doc("sources", "The benchmark snapshot: sources, scale fits, unmapped models");
        g.MapPost("/benchmarks/refresh", async (RefreshBenchmarksUseCase u, CancellationToken ct) => R(await u.ExecuteAsync(ct)))
         .Produces<SnapshotSummary>().Doc("sources", "Refresh every enabled benchmark source now");
        g.MapPost("/import", async (ImportRequest req, ImportStateUseCase u, CancellationToken ct) =>
        {
            var o = await u.ExecuteAsync(req, ct);
            return o.IsOk ? Results.Json(new ImportResult(true)) : Error(o);
        }).Produces<ImportResult>().ProducesProblem(409).Doc("status", "One-time import of a previous state (409 already_imported)");
        g.MapPost("/switch/round", async (SwitchRoundUseCase u, CancellationToken ct) =>
        {
            var o = await u.ExecuteAsync(ct);
            return o.IsOk ? Results.Json(new NoteData(o.Value)) : Error(o);
        }).Produces<NoteData>().Doc("switch", "Run one switch round now (normally the background loop does)");
        g.MapGet("/findings", async (CheckUseCase u, [AsParameters] ConstraintsQuery q, CancellationToken ct)
                => q.Request() is { } c ? R(await u.GetAsync(c, ct)) : BadGpus())
         .Produces<FindingsData>().ProducesProblem(400).Doc("findings", "The last findings (things that need action), each with a stable fingerprint",
            "With placement or a limit the findings are evaluated now under them. " + ConstraintsDoc);
        g.MapPost("/check", async (CheckUseCase u, [AsParameters] ConstraintsQuery q, CancellationToken ct)
                => q.Request() is { } c ? R(await u.CheckAsync(c, ct)) : BadGpus())
         .Produces<FindingsData>().ProducesProblem(400).Doc("findings", "Evaluate the findings now", ConstraintsDoc);
        g.MapPost("/probe", async (ProbeRequest req, ProbeUseCase u, CancellationToken ct) =>
        {
            var o = await u.ExecuteAsync(req, ct);
            return o.IsOk ? Results.Json(new ProbeResult(req.Model ?? "", o.Value!.Result, o.Value.Ok, o.Value.Total, o.Value.Ts)) : Error(o);
        }).Produces<ProbeResult>().Doc("findings", "Run the tool-call probe on an installed model (ok / flaky / broken)");
        g.MapGet("/sources", async (string? kind, string? origin, ListSourcesUseCase u, CancellationToken ct) => Results.Json(await u.ExecuteAsync(kind, origin, ct)))
         .Produces<SourcesData>().Doc("sources", "The sources: kinds, origin, weight, host (default or overridden), license, last refresh, errors",
            "Filter with ?kind=benchmark and ?origin=independent. Keys are never shown.");
        g.MapPost("/sources/validate", async (ValidateSourceRequest req, ValidateSourceUseCase u, CancellationToken ct) => R(await u.ExecuteAsync(req, ct)))
         .Produces<ValidationReport>().Doc("sources", "Check a URL against the Source Protocol v1",
            "Reads the manifest and every listed kind; invalid records are counted and their first errors shown.");
        g.MapGet("/settings/weights", (WeightsUseCase u) => Results.Json(u.Execute()))
         .Produces<WeightsData>().Doc("settings", "The effective weights (defaults merged with the Weights section)");
    }

    /// <summary>The built-in connectors in the Source Protocol v1 (the same contract external sources fulfil).</summary>
    public static void MapSources(RouteGroupBuilder g)
    {
        static async Task<IResult> Serve(string id, string doc, string? model, ServeSourceUseCase u, CancellationToken ct)
        {
            var o = await u.ExecuteAsync(id, doc, model, ct);
            return o.IsOk ? Results.Json(o.Value, Protocol) : Error(o);
        }
        g.MapGet("/{id}/manifest", (string id, ServeSourceUseCase u, CancellationToken ct) => Serve(id, "manifest", null, u, ct))
         .Produces<SourceManifest>().Doc("source-protocol", "manifest: who the source is and which kinds it delivers");
        g.MapGet("/{id}/results", (string id, ServeSourceUseCase u, CancellationToken ct) => Serve(id, "results", null, u, ct))
         .Produces<IReadOnlyList<EeeRecord>>().Doc("source-protocol", "benchmark: evaluation records in the Every Eval Ever schema");
        g.MapGet("/{id}/models", (string id, ServeSourceUseCase u, CancellationToken ct) => Serve(id, "models", null, u, ct))
         .Produces<IReadOnlyList<CatalogModel>>().Doc("source-protocol", "catalog: installable models");
        g.MapGet("/{id}/models/{**model}", (string id, string model, ServeSourceUseCase u, CancellationToken ct) => Serve(id, "models", model, u, ct))
         .Produces<ModelMetadata>().Doc("source-protocol", "metadata: facts about one model (e.g. Qwen/Qwen3-8B)");
        g.MapGet("/{id}/mappings", (string id, ServeSourceUseCase u, CancellationToken ct) => Serve(id, "mappings", null, u, ct))
         .Produces<IReadOnlyList<MappingEntry>>().Doc("source-protocol", "mapping: names to canonical model ids");
        g.MapGet("/{id}/measurements", (string id, ServeSourceUseCase u, CancellationToken ct) => Serve(id, "measurements", null, u, ct))
         .Produces<IReadOnlyList<MeasurementEntry>>().Doc("source-protocol", "measurement: speed measurements with hardware");
        g.MapGet("/{id}/capabilities", (string id, ServeSourceUseCase u, CancellationToken ct) => Serve(id, "capabilities", null, u, ct))
         .Produces<IReadOnlyList<CapabilityEntry>>().Doc("source-protocol", "capability: has / absent / unknown per ability with origin and evidence");
    }

    /// <summary>The protocol documents keep their own property names (camelCase, Every Eval Ever snake_case).</summary>
    static readonly System.Text.Json.JsonSerializerOptions Protocol = new() { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    static IResult Wake(SwitchSignal wake, Outcome<PendingData> o)
    {
        if (o.IsOk) wake.Set();
        return o.IsOk ? Results.Json(new PendingResult(o.Value), statusCode: o.Status) : Error(o);
    }
}
