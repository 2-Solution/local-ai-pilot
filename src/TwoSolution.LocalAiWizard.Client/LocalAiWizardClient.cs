using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;

namespace TwoSolution.LocalAiWizard.Client;

/// <summary>A typed client for the LocalAI-Wizard service's REST API (ADR 0019). The contracts of
/// TwoSolution.LocalAiWizard.Abstractions are the wire format (snake_case JSON); the answers of the endpoints whose
/// payload is a small wrapper (status, cancel, rating, ...) are the records below, which mirror the service's
/// responses. Every method answers the parsed value; a non-success status (including the Problem Details answers of
/// the service and the Bearer 401) throws <see cref="LocalAiWizardApiException"/> with the status, the stable `error`
/// code and the `message`.</summary>
public sealed class LocalAiWizardClient : IDisposable
{
    readonly HttpClient http;
    readonly bool disposeHttp;

    /// <summary>The service's base address (scheme, host, port; the /api/v1 routes hang below it).</summary>
    public Uri BaseAddress => http.BaseAddress!;

    /// <summary>The client over a new HttpClient (the service's URL and the API key as Bearer token).</summary>
    public LocalAiWizardClient(string baseAddress, string apiKey, TimeSpan? timeout = null)
        : this(NewHttpClient(baseAddress, apiKey, timeout), disposeHttp: true) { }

    /// <summary>The client over a caller-owned HttpClient (the caller configures and disposes it; the Bearer key is
    /// set per instance from `apiKey`).</summary>
    public LocalAiWizardClient(HttpClient http, string apiKey)
        : this(http, disposeHttp: false) => http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

    LocalAiWizardClient(HttpClient http, bool disposeHttp)
    {
        this.http = http;
        this.disposeHttp = disposeHttp;
    }

    static HttpClient NewHttpClient(string baseAddress, string apiKey, TimeSpan? timeout)
    {
        var c = new HttpClient { BaseAddress = new Uri(baseAddress), Timeout = timeout ?? Timeout.InfiniteTimeSpan };
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        return c;
    }

    /// <summary>The client over a caller-built HttpClient factory (the primary handler comes from the factory; the
    /// Bearer key is set per instance).</summary>
    public LocalAiWizardClient(HttpClient http, Uri baseAddress, string apiKey)
        : this(http, disposeHttp: false)
    {
        http.BaseAddress = baseAddress;
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
    }

    /// <summary>The wire format: the service writes snake_case JSON (its own HTTP options use
    /// <see cref="JsonNamingPolicy.SnakeCaseLower"/>); the client reads and writes the same.</summary>
    static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DictionaryKeyPolicy = null,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>The use case catalog.</summary>
    public Task<IReadOnlyList<UseCaseData>> GetUseCasesAsync(CancellationToken ct = default)
        => SendAsync<IReadOnlyList<UseCaseData>>(r => r.GetAsync("/api/v1/usecases", ct));

    /// <summary>The stored state: selection, applied setup, pending switch, ratings, probes.</summary>
    public Task<StateData> GetStateAsync(CancellationToken ct = default)
        => SendAsync<StateData>(r => r.GetAsync("/api/v1/state", ct));

    /// <summary>Health plus the stored state (the service's /status wrapper).</summary>
    public Task<StatusData> GetStatusAsync(CancellationToken ct = default)
        => SendAsync<StatusData>(r => r.GetAsync("/api/v1/status", ct));

    /// <summary>Selects the use cases; the answer is the stored selection.</summary>
    public Task<IReadOnlyList<string>> SelectUseCasesAsync(IReadOnlyList<string> selected, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<string>>(r => r.PutAsJsonAsync("/api/v1/selection", new SelectionRequest(selected), Wire));

    /// <summary>The proposal for the selected use cases under optional constraints (placement, limits, RAM facts,
    /// the speed floor, the expected parallel requests).</summary>
    public Task<ProposalData> GetProposalAsync(ConstraintsRequest? constraints = null, CancellationToken ct = default)
        => SendAsync<ProposalData>(r => r.GetAsync(ProposalUrl(constraints), ct));

    /// <summary>The last findings (things that need action), each with a stable fingerprint.</summary>
    public Task<FindingsData> GetFindingsAsync(ConstraintsRequest? constraints = null, CancellationToken ct = default)
        => SendAsync<FindingsData>(r => r.GetAsync(WithQuery("/api/v1/findings", constraints), ct));

    /// <summary>Applies a proposal (download, load, then switch); 202 with the waiting switch, or an error
    /// (409 proposal_changed, 503 localai_not_connected / host_actions_not_configured).</summary>
    public Task<PendingData?> ApplyAsync(ApplyRequest request, CancellationToken ct = default)
        => SendWrapperAsync<PendingData>(r => r.PostAsJsonAsync("/api/v1/apply", request, Wire), ct);

    /// <summary>Goes back to the previous setup (202 with the waiting switch).</summary>
    public Task<PendingData?> RevertAsync(string? who = null, CancellationToken ct = default)
        => SendWrapperAsync<PendingData>(r => r.PostAsJsonAsync("/api/v1/revert", new WhoRequest(who), Wire), ct);

    /// <summary>Cancels a waiting switch.</summary>
    public Task<CancelResult?> CancelAsync(string? who = null, CancellationToken ct = default)
        => SendWrapperAsync<CancelResult>(r => r.PostAsJsonAsync("/api/v1/cancel", new WhoRequest(who), Wire), ct);

    /// <summary>Rates a model for the selected use cases (verdict "good" or "bad").</summary>
    public Task<RatingData?> RateAsync(string model, string role, string verdict, string? comment = null, string? who = null, CancellationToken ct = default)
        => SendWrapperAsync<RatingData>(r => r.PostAsJsonAsync("/api/v1/ratings", new RateRequest(model, role, verdict, comment, who), Wire), ct);

    /// <summary>Removes a rating.</summary>
    public Task<OkResult> UnrateAsync(string id, CancellationToken ct = default)
        => SendAsync<OkResult>(r => r.DeleteAsync($"/api/v1/ratings/{Uri.EscapeDataString(id)}", ct), ct);

    /// <summary>The benchmark snapshot: sources, scale fits, unmapped models.</summary>
    public Task<SnapshotSummary> GetBenchmarksAsync(CancellationToken ct = default)
        => SendAsync<SnapshotSummary>(r => r.GetAsync("/api/v1/benchmarks", ct));

    /// <summary>Refreshes every enabled benchmark source now.</summary>
    public Task<SnapshotSummary> RefreshBenchmarksAsync(CancellationToken ct = default)
        => SendAsync<SnapshotSummary>(r => r.PostAsync("/api/v1/benchmarks/refresh", null, ct));

    /// <summary>The sources: kinds, origin, weight, host, license, last refresh, errors (no keys).</summary>
    public Task<SourcesData> GetSourcesAsync(string? kind = null, string? origin = null, CancellationToken ct = default)
    {
        var q = new List<string>();
        if (kind is not null) q.Add($"kind={Uri.EscapeDataString(kind)}");
        if (origin is not null) q.Add($"origin={Uri.EscapeDataString(origin)}");
        var url = q.Count == 0 ? "/api/v1/sources" : "/api/v1/sources?" + string.Join('&', q);
        return SendAsync<SourcesData>(r => r.GetAsync(url, ct));
    }

    /// <summary>The effective weights (defaults merged with the Weights section).</summary>
    public Task<WeightsData> GetWeightsAsync(CancellationToken ct = default)
        => SendAsync<WeightsData>(r => r.GetAsync("/api/v1/settings/weights", ct));

    static string ProposalUrl(ConstraintsRequest? c) => WithQuery("/api/v1/proposal", c);

    /// <summary>The constraints as the query the service reads (the names of its ConstraintsQuery).</summary>
    static string WithQuery(string path, ConstraintsRequest? c)
    {
        if (c is null || c.IsEmpty) return path;
        var q = new List<string>();
        void Add(string name, string? v) { if (!string.IsNullOrEmpty(v)) q.Add($"{name}={Uri.EscapeDataString(v)}"); }
        Add("placement", c.Placement);
        Add("gpu_gb", c.GpuGb?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("ram_gb", c.RamGb?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("gpus", c.Gpus is { Count: > 0 } g ? string.Join(',', g) : null);
        Add("ram_bw_gbs", c.RamBwGbs?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("ram_mts", c.RamMts?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("ram_channels", c.RamChannels?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("cpu_max_ram_bw_gbs", c.CpuMaxRamBwGbs?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("min_speed_vs_less_ram_percent", c.MinSpeedVsLessRamPercent?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Add("concurrency", c.Concurrency?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return q.Count == 0 ? path : path + "?" + string.Join('&', q);
    }

    async Task<T> SendAsync<T>(Func<HttpClient, Task<HttpResponseMessage>> call, CancellationToken ct = default)
    {
        var r = await call(http).ConfigureAwait(false);
        await EnsureSuccessAsync(r, ct).ConfigureAwait(false);
        var value = await r.Content.ReadFromJsonAsync<T>(Wire, ct).ConfigureAwait(false)
                    ?? throw new LocalAiWizardApiException(r.StatusCode, "empty_answer", "The service answered an empty body.");
        return value;
    }

    /// <summary>The endpoints whose answer is a small wrapper (the service's own records, mirrored here).</summary>
    async Task<T?> SendWrapperAsync<T>(Func<HttpClient, Task<HttpResponseMessage>> call, CancellationToken ct) where T : class
    {
        var r = await call(http).ConfigureAwait(false);
        await EnsureSuccessAsync(r, ct).ConfigureAwait(false);
        return await r.Content.ReadFromJsonAsync<T>(Wire, ct).ConfigureAwait(false);
    }

    static async Task EnsureSuccessAsync(HttpResponseMessage r, CancellationToken ct)
    {
        if (r.IsSuccessStatusCode) return;
        // the service answers every error as Problem Details (application/problem+json) with `error` and `message`;
        // the Bearer check answers a plain 401 with a Problem Details body too
        string code = "http_error", message = $"{(int)r.StatusCode} {r.ReasonPhrase}";
        try
        {
            var doc = await r.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonNode>(Wire, ct).ConfigureAwait(false)
                      as System.Text.Json.Nodes.JsonObject;
            if (doc is not null)
            {
                if (doc["error"]?.GetValue<string>() is { } e) code = e;
                if (doc["message"]?.GetValue<string>() is { } m) message = m;
                else if (doc["detail"]?.GetValue<string>() is { } d) message = d;
            }
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or OperationCanceledException) { /* the raw status stands */ }
        throw new LocalAiWizardApiException(r.StatusCode, code, message);
    }

    public void Dispose() { if (disposeHttp) http.Dispose(); }
}

/// <summary>The GET /status wrapper of the service: health plus the stored state.</summary>
public sealed record StatusData(HealthData Health, StateData State);

/// <summary>The POST /cancel answer of the service.</summary>
public sealed record CancelResult(bool Ok, PendingData? Cancelled);

/// <summary>The DELETE /ratings/{id} answer of the service.</summary>
public sealed record OkResult(bool Ok);

/// <summary>An answer of the service that was not a success: the HTTP status, the stable `error` code and the
/// `message` of the Problem Details body (or the raw status when the body was no Problem Details).</summary>
public sealed class LocalAiWizardApiException(HttpStatusCode code, string error, string message) : Exception(message)
{
    public int StatusCode { get; } = (int)code;
    public string Error { get; } = error;
}
