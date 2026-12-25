using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using TwoSolution.LocalAiPilot.Abstractions.Ports;

namespace TwoSolution.LocalAiPilot.Infrastructure;

/// <summary>Hugging Face model metadata: GET /api/models/{repo} (cardData.base_model as a string or a list, the
/// base_model:{relation}:{repo} tags, createdAt) and the repository's config.json (layers, KV heads, head size, sliding
/// window) for the KV cache.</summary>
internal sealed class HuggingFaceMetadata : IModelMetadataSource
{
    readonly HttpClient http;

    public HuggingFaceMetadata(SourcesOptions opt, HttpMessageHandler? handler = null)
    {
        http = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null)
        { BaseAddress = new Uri(opt.HuggingFaceUrl.TrimEnd('/') + "/"), Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LocalAiPilot/0.1");
        if (!string.IsNullOrWhiteSpace(opt.HuggingFaceToken)) http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", opt.HuggingFaceToken);
    }

    async Task<JsonNode?> Get(string path, CancellationToken ct)
    {
        using var res = await http.GetAsync(path, ct);
        if (res.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return null;
        res.EnsureSuccessStatusCode();
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(ct));
    }

    public async Task<RepositoryData?> GetAsync(string repository, CancellationToken ct = default)
    {
        var info = await Get("api/models/" + repository, ct);
        if (info is null) return null;
        JsonNode? cfg = null;
        try { cfg = await Get(repository + "/resolve/main/config.json", ct); } catch (Exception) { cfg = null; }
        return Parse(repository, info, cfg);
    }

    internal static RepositoryData Parse(string repository, JsonNode info, JsonNode? config)
    {
        var bases = new List<BaseModelData>();
        foreach (var t in (info["tags"] as JsonArray ?? []).Select(x => x?.GetValue<string>() ?? ""))
        {
            var parts = t.Split(':');
            if (parts.Length == 3 && parts[0] == "base_model") bases.Add(new BaseModelData(parts[2], parts[1]));
        }
        var card = info["cardData"]?["base_model"];
        var cardBases = card switch
        {
            JsonArray a => a.Select(x => x?.GetValue<string>()).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToList(),
            JsonValue v when v.TryGetValue<string>(out var s) => [s],
            _ => new List<string>(),
        };
        foreach (var b in cardBases)
            if (!bases.Any(x => string.Equals(x.Repository, b, StringComparison.OrdinalIgnoreCase))) bases.Add(new BaseModelData(b, ""));
        bases.RemoveAll(b => string.Equals(b.Repository, repository, StringComparison.OrdinalIgnoreCase));
        var created = info["createdAt"] is JsonValue c && c.TryGetValue<string>(out var cs) ? cs[..Math.Min(10, cs.Length)] : null;
        return new RepositoryData(info["id"]?.GetValue<string>() ?? repository, bases, created, Architecture(config));
    }

    static int? I(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    internal static ArchitectureData? Architecture(JsonNode? cfg)
    {
        if (cfg is null) return null;
        var c = cfg["text_config"] is JsonObject tc ? tc : cfg;
        var layers = I(c["num_hidden_layers"]);
        var heads = I(c["num_attention_heads"]);
        var kv = I(c["num_key_value_heads"]) ?? heads;
        var hd = I(c["head_dim"]) ?? (I(c["hidden_size"]) is { } h && heads is > 0 ? h / heads : null);
        if (layers is not > 0 || kv is not > 0 || hd is not > 0) return null;
        var window = I(c["sliding_window"]);
        double share = 0;
        if (c["layer_types"] is JsonArray lt && lt.Count > 0)
            share = (double)lt.Count(x => x?.GetValue<string>() == "sliding_attention") / lt.Count;
        else if (window is > 0 && c["use_sliding_window"] is JsonValue u && u.TryGetValue<bool>(out var use) && use) share = 1;
        return new ArchitectureData(layers.Value, kv.Value, hd.Value, window is > 0 ? window : null, share);
    }
}
