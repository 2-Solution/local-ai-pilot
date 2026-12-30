using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TwoSolution.LocalAiWizard.Abstractions.Ports;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>LocalAI as catalog (its gallery, GET /models/available) and as runtime: installed models (/v1/models),
/// configs, downloads (/models/apply, /models/jobs), cancel, unload/load, warm-up, the tool-call probe and the routed
/// chain (/models/edit). Disabled or unreachable: the catalog reports "LocalAI gallery not connected", nothing throws
/// out of GalleryAsync.</summary>
internal sealed class LocalAiClient : IInferenceSystem
{
    public string Provider => InferenceOptions.LocalAi;
    public const string SourceId = "localai-gallery";
    public const string NotConnected = "LocalAI gallery not connected";
    readonly InferenceOptions opt;
    readonly ChainOptions chain;
    readonly HttpClient http;
    readonly Func<DateTimeOffset> now;
    readonly SemaphoreSlim gate = new(1, 1);
    CatalogResult? cached;
    DateTimeOffset cachedAt;

    readonly ILogger log;

    public LocalAiClient(InferenceOptions opt, ChainOptions chain, HttpMessageHandler? handler = null, Func<DateTimeOffset>? now = null, ILogger? log = null)
    {
        this.log = log ?? NullLogger.Instance;
        this.opt = opt;
        this.chain = chain;
        this.now = now ?? (() => DateTimeOffset.UtcNow);
        http = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null) { Timeout = Timeout.InfiniteTimeSpan };
        if (opt.Configured && Uri.TryCreate(opt.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute, out var b)) http.BaseAddress = b;
    }

    public bool Enabled => opt.Enabled && http.BaseAddress is not null;
    public bool ChainConfigured => Enabled && !string.IsNullOrWhiteSpace(chain.TemplateFile);
    public IReadOnlyList<string> CloudModels => opt.CloudModelList;

    HttpRequestMessage Req(HttpMethod m, string path, HttpContent? body = null)
    {
        var r = new HttpRequestMessage(m, path.TrimStart('/')) { Content = body };
        if (!string.IsNullOrEmpty(opt.ApiKey)) r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", opt.ApiKey);
        return r;
    }

    async Task<JsonNode?> Send(HttpMethod m, string path, object? body = null, int? timeoutS = null, CancellationToken ct = default, bool allow404 = false)
    {
        if (!Enabled) throw new InvalidOperationException(NotConnected);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(timeoutS ?? opt.TimeoutSeconds));
        HttpContent? content = body switch
        {
            null => null,
            string yaml => new StringContent(yaml, Encoding.UTF8, "text/yaml"),
            _ => new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var res = await http.SendAsync(Req(m, path, content), cts.Token);
        // the path without its query, the status and the duration; never the headers (the API key) or a body
        log.LogDebug("LocalAI {Method} {Path}: HTTP {Status} in {Ms} ms", m.Method, path.Split('?')[0], (int)res.StatusCode,
            (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (!res.IsSuccessStatusCode && !(allow404 && res.StatusCode == HttpStatusCode.NotFound))
            log.LogWarning("LocalAI {Method} {Path} failed: HTTP {Status}", m.Method, path.Split('?')[0], (int)res.StatusCode);
        if (allow404 && res.StatusCode == HttpStatusCode.NotFound) return null;
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"LocalAI {m} {path.Split('?')[0]}: HTTP {(int)res.StatusCode}", null, res.StatusCode);
        var text = await res.Content.ReadAsStringAsync(cts.Token);
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); } catch (JsonException) { return JsonValue.Create(text); }
    }

    // --- catalog ----------------------------------------------------------------------------------------------------
    public async Task<CatalogResult> GalleryAsync(CancellationToken ct = default)
    {
        if (!Enabled) return new CatalogResult(SourceId, false, false, NotConnected, [], null);
        await gate.WaitAsync(ct);
        try
        {
            if (cached is { Connected: true } && now() - cachedAt < opt.GalleryRefresh) return cached;
            try
            {
                var node = await Send(HttpMethod.Get, "models/available", ct: ct);
                var entries = ParseGallery(node);
                cached = new CatalogResult(SourceId, true, true, null, entries, now().UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ"));
                cachedAt = now();
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or JsonException)
            {
                // keep the last good listing for a while, but say that LocalAI is not reachable now
                cached = cached is { Entries.Count: > 0 }
                    ? cached with { Connected = false, Error = NotConnected + ": " + Describe(e) }
                    : new CatalogResult(SourceId, true, false, NotConnected + ": " + Describe(e), [], null);
                cachedAt = now();
            }
            return cached;
        }
        finally { gate.Release(); }
    }

    static string Describe(Exception e) => e switch
    {
        HttpRequestException h when h.StatusCode is { } c => $"HTTP {(int)c}",
        HttpRequestException => "not reachable",
        TaskCanceledException => "timeout",
        _ => e.GetType().Name,
    };

    /// <summary>The gallery listing: name, description, tags, size, urls, file names, license, context and backend from
    /// the overrides.</summary>
    internal static IReadOnlyList<CatalogEntry> ParseGallery(JsonNode? node)
    {
        var outp = new List<CatalogEntry>();
        if (node is not JsonArray arr) return outp;
        foreach (var n in arr.OfType<JsonObject>())
        {
            var name = Str(n["name"]);
            if (string.IsNullOrEmpty(name)) continue;
            var ov = n["overrides"] as JsonObject;
            outp.Add(new CatalogEntry(name, Str(n["description"]) ?? "", Strings(n["tags"]), Str(n["size"]) ?? "", Strings(n["urls"]),
                [.. (n["files"] as JsonArray ?? []).OfType<JsonObject>().Select(f => Str(f["filename"]) ?? "").Where(f => f != "")],
                Str(n["license"]), Int(ov?["context_size"]), Str(ov?["backend"])));
        }
        return outp;
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n is JsonValue v2 ? v2.ToString() : null;
    static int? Int(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : n is JsonValue v2 && int.TryParse(v2.ToString(), out var j) ? j : null;
    static double? Dbl(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : n is JsonValue v2 && double.TryParse(v2.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var e) ? e : null;
    static IReadOnlyList<string> Strings(JsonNode? n) => [.. (n as JsonArray ?? []).Select(Str).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!)];

    // --- runtime ----------------------------------------------------------------------------------------------------
    public async Task<bool> ReachableAsync(CancellationToken ct = default) => (await GalleryAsync(ct)).Connected;

    public async Task<IReadOnlyList<string>> InstalledAsync(CancellationToken ct = default)
    {
        var n = await Send(HttpMethod.Get, "v1/models", ct: ct);
        return [.. (n?["data"] as JsonArray ?? []).Select(x => Str(x?["id"])).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).Order(StringComparer.Ordinal)];
    }

    public async Task<ModelConfigData?> ConfigAsync(string name, CancellationToken ct = default)
        => ParseConfig(await Send(HttpMethod.Get, "api/models/config-json/" + Uri.EscapeDataString(name), ct: ct, allow404: true));

    internal static ModelConfigData? ParseConfig(JsonNode? n)
    {
        if (n is not JsonObject o) return null;
        var util = Dbl(o["engine_args"]?["gpu_memory_utilization"]) ?? Dbl(o["gpu_memory_utilization"]);
        var targets = (o["failover"]?["targets"] as JsonArray ?? []).Select(t => Str(t?["model"])).Where(t => !string.IsNullOrEmpty(t)).Select(t => t!).ToList();
        var kv = (Str(o["cache_type_k"]) ?? "").ToLowerInvariant() switch { "q8_0" => 1.0, "q4_0" or "q4_1" => 0.5, _ => (double?)null };
        return new ModelConfigData(Str(o["backend"]) ?? "", util, Int(o["context_size"]), targets.Count > 0 ? targets : null, kv);
    }

    public async Task<RuntimeSettingsData?> SettingsAsync(CancellationToken ct = default)
    {
        var n = await Send(HttpMethod.Get, "api/settings", ct: ct, allow404: true);
        if (n is not JsonObject o) return null;
        return new RuntimeSettingsData(o["single_backend"] is JsonValue v && v.TryGetValue<bool>(out var b) && b, Int(o["max_active_backends"]));
    }

    public async Task<string?> ApplyAsync(string name, CancellationToken ct = default)
        => Str((await Send(HttpMethod.Post, "models/apply", new { id = name }, ct: ct))?["uuid"]);

    public async Task<JobData> JobAsync(string uuid, CancellationToken ct = default)
    {
        var n = await Send(HttpMethod.Get, "models/jobs/" + Uri.EscapeDataString(uuid), ct: ct, allow404: true);
        if (n is not JsonObject j) return new JobData(null, true, null);
        var err = Str(j["error"]);
        if (string.IsNullOrEmpty(err)) err = null;
        if (j["cancelled"] is JsonValue c && c.TryGetValue<bool>(out var cancelled) && cancelled) err ??= "download cancelled";
        return new JobData(Dbl(j["progress"]), j["processed"] is JsonValue p && p.TryGetValue<bool>(out var done) && done,
                           err is null ? null : err.Length > 300 ? err[..300] : err, Dbl(j["current_bytes"]), Dbl(j["total_bytes"]));
    }

    public Task CancelAsync(string uuid, CancellationToken ct = default)
        => Send(HttpMethod.Post, $"api/operations/{Uri.EscapeDataString(uuid)}/cancel", new { }, ct: ct);

    public Task UnloadAsync(string name, CancellationToken ct = default)
        => Send(HttpMethod.Post, "backend/shutdown", new { model = name }, 120, ct, allow404: true);

    public Task LoadAsync(string name, CancellationToken ct = default)
        => Send(HttpMethod.Post, "backend/load", new { model = name }, opt.WarmupTimeoutSeconds, ct);

    public Task WarmAsync(string name, CancellationToken ct = default)
        => Send(HttpMethod.Post, "v1/chat/completions", new { model = name, messages = new[] { new { role = "user", content = "ok" } }, max_tokens = 1 },
                opt.WarmupTimeoutSeconds, ct);

    /// <summary>The probe's request: one function, a question that needs it.</summary>
    internal static object ToolRequest(string model) => new
    {
        model,
        messages = new[] { new { role = "user", content = "What is the weather in Berlin right now? Use the tool." } },
        tools = new[]
        {
            new
            {
                type = "function",
                function = new
                {
                    name = "get_weather",
                    description = "Current weather of a city",
                    parameters = new { type = "object", properties = new { city = new { type = "string" } }, required = new[] { "city" } },
                },
            },
        },
        tool_choice = "auto",
        max_tokens = 200,
        temperature = 0,
    };

    /// <summary>A valid tool call: get_weather with JSON arguments that carry the city.</summary>
    internal static bool IsValidToolCall(JsonNode? n)
    {
        var call = (n?["choices"]?[0]?["message"]?["tool_calls"] as JsonArray)?.FirstOrDefault();
        if (Str(call?["function"]?["name"]) != "get_weather") return false;
        var args = call?["function"]?["arguments"];
        try
        {
            var a = args is JsonValue v && v.TryGetValue<string>(out var s) ? JsonNode.Parse(s) : args;
            return !string.IsNullOrWhiteSpace(Str(a?["city"]));
        }
        catch (JsonException) { return false; }
    }

    public async Task<bool> ToolCallAsync(string name, CancellationToken ct = default)
        => IsValidToolCall(await Send(HttpMethod.Post, "v1/chat/completions", ToolRequest(name), opt.WarmupTimeoutSeconds, ct));

    public async Task<IReadOnlyList<string>?> ChainTargetsAsync(CancellationToken ct = default)
    {
        if (!Enabled) return null;
        return ParseConfig(await Send(HttpMethod.Get, "api/models/config-json/" + Uri.EscapeDataString(chain.Name), ct: ct, allow404: true))?.FailoverTargets ?? [];
    }

    /// <summary>The chain from the template, @FALLBACK_MODEL@ filled in; the runtime refuses a chain whose target does
    /// not exist, so this runs after the download.</summary>
    public async Task PostChainAsync(string fallback, CancellationToken ct = default)
    {
        if (!ChainConfigured) return;
        if (!System.Text.RegularExpressions.Regex.IsMatch(fallback, "^[A-Za-z0-9._-]{1,80}$")) throw new ArgumentException("model name invalid");
        var yaml = (await File.ReadAllTextAsync(chain.TemplateFile!, ct)).Replace(ChainOptions.Placeholder, fallback);
        await Send(HttpMethod.Post, "models/edit/" + Uri.EscapeDataString(chain.Name), yaml, ct: ct);
    }
}
