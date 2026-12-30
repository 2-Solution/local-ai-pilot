using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>The host application's endpoints for the privileged steps (docs/api.md "Host actions"), Bearer key.</summary>
internal sealed class HostActionsClient : IHostActions
{
    readonly HttpClient http;
    readonly string? key;

    public HostActionsClient(HostActionsOptions opt, string? fallbackKey, HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null) { Timeout = TimeSpan.FromSeconds(opt.TimeoutSeconds) };
        if (!string.IsNullOrWhiteSpace(opt.BaseUrl)) http.BaseAddress = new Uri(opt.BaseUrl.TrimEnd('/') + "/");
        key = string.IsNullOrWhiteSpace(opt.Key) ? fallbackKey : opt.Key;
    }

    public bool Configured => http.BaseAddress is not null;

    async Task<JsonNode?> Send(HttpMethod m, string path, object? body, CancellationToken ct)
    {
        if (!Configured) throw new InvalidOperationException("host actions not configured");
        using var req = new HttpRequestMessage(m, path) { Content = body is null ? null : JsonContent.Create(body) };
        if (!string.IsNullOrEmpty(key)) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var res = await http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode) throw new HttpRequestException($"host action {path}: HTTP {(int)res.StatusCode} {(text.Length > 200 ? text[..200] : text)}", null, res.StatusCode);
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    static double? D(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && s != "" ? s : null;

    public async Task<MachineData?> MachineAsync(CancellationToken ct = default)
    {
        var n = await Send(HttpMethod.Get, "machine", null, ct);
        if (n is not JsonObject o) return null;
        var gpus = (o["gpus"] as JsonArray ?? []).OfType<JsonObject>().Select((g, i) =>
            new GpuData((int)(D(g["index"]) ?? i), S(g["name"]) ?? "", D(g["mem_total_mb"]) ?? 0, D(g["mem_used_mb"]) ?? 0, D(g["bandwidth_gbs"]))).ToList();
        return new MachineData(gpus, D(o["ram_gb"]), D(o["ram_used_gb"]), D(o["ram_bw_gbs"]));
    }

    public async Task<ActiveData?> ActiveAsync(CancellationToken ct = default)
    {
        var n = await Send(HttpMethod.Get, "active", null, ct);
        return n is JsonObject o ? new ActiveData(S(o["main"]), S(o["fallback"])) : null;
    }

    public async Task<IReadOnlyDictionary<string, RunStatsData>> RunStatsAsync(CancellationToken ct = default)
    {
        var n = await Send(HttpMethod.Get, "runstats", null, ct);
        var outp = new Dictionary<string, RunStatsData>();
        if (n?["models"] is JsonObject models)
            foreach (var (name, v) in models)
                if (v is JsonObject r)
                    outp[name] = new RunStatsData((int)(D(r["runs"]) ?? 0), D(r["success"]), D(r["success_low"]), D(r["success_high"]), D(r["tok_s"]));
        return outp;
    }

    public async Task<string> SetDefaultAsync(string model, CancellationToken ct = default)
        => S((await Send(HttpMethod.Post, "default", new { model }, ct))?["output"]) ?? "";

    public async Task<string> SetFallbackAsync(string model, CancellationToken ct = default)
        => S((await Send(HttpMethod.Post, "fallback", new { model }, ct))?["output"]) ?? "";

    public Task PlaceAsync(string model, double? ramGb, CancellationToken ct = default)
        => Send(HttpMethod.Post, "placement", new { model, ram_gb = ramGb }, ct);
}
