using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Abstractions.Protocol;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>Epoch AI's Benchmarking Hub (benchmark_data.zip, CC-BY 4.0): the capabilities index (the anchor of the
/// scale), SWE-bench Verified, Aider polyglot, Terminal-Bench, Fiction.LiveBench. Model names carry effort suffixes
/// ('_high'): kept, the variant column says so. Rows of external leaderboards whose source is the model's own
/// organisation count as first-party (vendor-reported).</summary>
internal sealed class EpochConnector(ConnectorContext ctx, string? baseUrl) : Connector(ctx)
{
    public const string Id = "epoch", DefaultBase = "https://epoch.ai/", Path = "data/benchmark_data.zip";
    public string Url => Join(baseUrl ?? DefaultBase, Path);

    protected override SourceManifest Manifest => new(SourceManifest.V1, Id, "Epoch AI Benchmarking Hub", [SourceKinds.Benchmark],
        SourceOrigins.Independent, "CC-BY-4.0", "Epoch AI, https://epoch.ai (CC BY 4.0)", "https://epoch.ai/benchmarks",
        Description: "Epoch Capabilities Index and benchmark runs of Epoch AI and external leaderboards collected by Epoch AI");

    /// <summary>File in the zip -> evaluation name, model columns, value column, maximum, benchmark page.</summary>
    internal static readonly IReadOnlyList<(string File, string Name, string[] ModelCols, string ValueCol, double? Max, string Link)> Files =
    [
        ("eci_scores.csv", "ECI", ["Model", "Display name"], "eci", null, "https://epoch.ai/benchmarks/eci"),
        ("swe_bench_verified.csv", "SWE-bench Verified", ["Model version"], "mean_score", 1, "https://epoch.ai/benchmarks/swe-bench-verified"),
        ("aider_polyglot_external.csv", "Aider Polyglot", ["Model version"], "Percent correct", 100, "https://epoch.ai/benchmarks/aider-polyglot"),
        ("terminalbench_external.csv", "Terminal Bench", ["Model version", "Name"], "Accuracy mean", 1, "https://epoch.ai/benchmarks/terminal-bench"),
        ("fictionlivebench_external.csv", "Fiction Live Bench", ["Model version"], "120k token score", 1, "https://epoch.ai/benchmarks/fictionlivebench"),
    ];

    static readonly Regex VendorWords = new(@"model card|technical report|tech report|blog|announcement|press release|release notes", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public override Task<SourceDocument<EeeRecord>> ResultsAsync(CancellationToken ct = default)
        => Cached("results", DocumentTtl, async () =>
        {
            var f = await Ctx.Fetcher().GetRequiredAsync(Url, ct);
            return SourceDocument<EeeRecord>.Of(Parse(f.Body, Ctx.Now));
        }, ct);

    internal static IReadOnlyList<EeeRecord> Parse(byte[] zip, DateTimeOffset now)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var files = archive.Entries.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var rows = new List<(string, bool, EeeResult)>();
        foreach (var (file, name, modelCols, valueCol, max, link) in Files)
        {
            if (!files.TryGetValue(file, out var entry)) continue;
            using var r = new StreamReader(entry.Open());
            var external = file.Contains("_external", StringComparison.Ordinal);
            foreach (var row in Csv.Read(r.ReadToEnd()))
            {
                var model = Csv.Get(row, modelCols);
                var value = Csv.Num(Csv.Get(row, valueCol));
                if (model == "" || value is null) continue;
                var date = Http.Date(Csv.Get(row, "date", "Date of evaluation", "Run date", "Started at", "Release date"));
                var src = Csv.Get(row, "Source", "Source link", "Source Link");
                var org = Csv.Get(row, "Organization", "Model Org").Split(',')[0].Trim();
                var vendor = external && src != "" && (VendorWords.IsMatch(src) || (org.Length > 2 && src.Contains(org, StringComparison.OrdinalIgnoreCase)));
                var agent = Csv.Get(row, "Agent");
                var url = Csv.Get(row, "Log viewer", "Source link", "Source Link");
                if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = link;
                rows.Add((model, vendor, Eee.Result(name, link, value.Value, max, url, date, agent == "" ? null : $"{model} ({agent})")));
            }
        }
        return Eee.Records(Id, "Epoch AI Benchmarking Hub", "Epoch AI", "https://epoch.ai", rows, now);
    }
}

/// <summary>LMArena's leaderboard dataset on Hugging Face (lmarena-ai/leaderboard-dataset, CC-BY 4.0): ratings per
/// category, read through the datasets-server API.</summary>
internal sealed class LmArenaConnector(ConnectorContext ctx, string? baseUrl) : Connector(ctx)
{
    public const string Id = "lmarena", DefaultBase = "https://datasets-server.huggingface.co/", Link = "https://lmarena.ai/leaderboard/text";
    public static readonly IReadOnlyList<string> Categories = ["overall", "non_english", "coding", "creative_writing", "longer_query"];

    protected override SourceManifest Manifest => new(SourceManifest.V1, Id, "LMArena", [SourceKinds.Benchmark], SourceOrigins.Community,
        "CC-BY-4.0", "LMArena, https://lmarena.ai (CC BY 4.0)", Link, Description: "Crowd-sourced pairwise ratings per category");

    public override Task<SourceDocument<EeeRecord>> ResultsAsync(CancellationToken ct = default)
        => Cached("results", DocumentTtl, async () =>
        {
            var f = Ctx.Fetcher();
            var pages = new List<JsonNode>();
            foreach (var cat in Categories)
                for (var offset = 0; offset < 2000; offset += 100)
                {
                    var path = $"filter?dataset=lmarena-ai/leaderboard-dataset&config=text&split=latest&where={Uri.EscapeDataString($"\"category\"='{cat}'")}&offset={offset}&length=100";
                    var node = JsonNode.Parse((await f.GetRequiredAsync(Join(baseUrl ?? DefaultBase, path), ct)).Body);
                    if (node is null) break;
                    pages.Add(node);
                    if ((node["rows"] as JsonArray)?.Count < 100) break;
                }
            return SourceDocument<EeeRecord>.Of(Parse(pages, Ctx.Now));
        }, ct);

    internal static IReadOnlyList<EeeRecord> Parse(IEnumerable<JsonNode> pages, DateTimeOffset now)
    {
        var rows = new List<(string, bool, EeeResult)>();
        foreach (var page in pages)
            foreach (var item in page["rows"] as JsonArray ?? [])
            {
                var r = item?["row"] ?? item;
                if (r?["model_name"] is not JsonValue nv || !nv.TryGetValue<string>(out var name) || name == "") continue;
                if (r["category"] is not JsonValue cv || !cv.TryGetValue<string>(out var cat) || !Categories.Contains(cat)) continue;
                if (r["rating"] is not JsonValue rv || !rv.TryGetValue<double>(out var rating)) continue;
                var date = r["leaderboard_publish_date"] is JsonValue dv && dv.TryGetValue<string>(out var ds) ? Http.Date(ds) : null;
                var link = Link + (cat == "overall" ? "" : "?category=" + cat);
                rows.Add((name, false, Eee.Result("LMArena " + cat, Link, rating, null, link, date)));
            }
        return Eee.Records(Id, "LMArena", "LMArena", "https://lmarena.ai", rows, now);
    }
}

/// <summary>The Berkeley Function-Calling Leaderboard (data_overall.csv, Apache-2.0): overall accuracy. The data is
/// stale (last update 2025-12): the manifest says frozen.</summary>
internal sealed class BfclConnector(ConnectorContext ctx, string? baseUrl) : Connector(ctx)
{
    public const string Id = "bfcl", DefaultBase = "https://gorilla.cs.berkeley.edu/", Path = "data_overall.csv",
        Link = "https://gorilla.cs.berkeley.edu/leaderboard.html", DefaultAsOf = "2025-12-16";

    protected override SourceManifest Manifest => new(SourceManifest.V1, Id, "Berkeley Function Calling Leaderboard", [SourceKinds.Benchmark],
        SourceOrigins.Independent, "Apache-2.0", "UC Berkeley Gorilla, https://gorilla.cs.berkeley.edu (Apache-2.0)", Link, DefaultAsOf, Frozen: true);

    public override Task<SourceDocument<EeeRecord>> ResultsAsync(CancellationToken ct = default)
        => Cached("results", DocumentTtl, async () =>
        {
            var f = await Ctx.Fetcher().GetRequiredAsync(Join(baseUrl ?? DefaultBase, Path), ct);
            var asOf = f.LastModified?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DefaultAsOf;
            return SourceDocument<EeeRecord>.Of(Parse(System.Text.Encoding.UTF8.GetString(f.Body), asOf, Ctx.Now));
        }, ct);

    internal static IReadOnlyList<EeeRecord> Parse(string csv, string asOf, DateTimeOffset now)
    {
        var rows = new List<(string, bool, EeeResult)>();
        foreach (var r in Csv.Read(csv))
        {
            var model = Csv.Get(r, "Model");
            var acc = Csv.Num(Csv.Get(r, "Overall Acc"));
            if (model == "" || acc is null) continue;
            rows.Add((model, false, Eee.Result("BFCL overall", Link, acc.Value, 100, Link, asOf)));
        }
        return Eee.Records(Id, "Berkeley Function Calling Leaderboard", "UC Berkeley Gorilla", "https://gorilla.cs.berkeley.edu", rows, now);
    }
}

/// <summary>Artificial Analysis (API v2, needs ApiKey, sent as x-api-key). OFF by default: its terms allow internal use
/// only and forbid model-selection guidance for third parties; only an operator who holds a licence for that may switch
/// it on.</summary>
internal sealed class ArtificialAnalysisConnector(ConnectorContext ctx, string? baseUrl, string? key) : Connector(ctx)
{
    public const string Id = "artificial-analysis", DefaultBase = "https://artificialanalysis.ai/", Path = "api/v2/language/models";

    protected override SourceManifest Manifest => new(SourceManifest.V1, Id, "Artificial Analysis", [SourceKinds.Benchmark], SourceOrigins.Independent,
        "proprietary (internal use only)", "Artificial Analysis, https://artificialanalysis.ai", "https://artificialanalysis.ai",
        Description: "Off by default: the terms forbid model-selection guidance for third parties");

    public override Task<SourceDocument<EeeRecord>> ResultsAsync(CancellationToken ct = default)
        => Cached("results", DocumentTtl, async () =>
        {
            if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("Sources:artificial-analysis:ApiKey is not set");
            var f = Ctx.Fetcher(headers: new Dictionary<string, string> { ["x-api-key"] = key });
            var pages = new List<JsonNode>();
            for (var page = 1; page <= 20; page++)
            {
                var node = JsonNode.Parse((await f.GetRequiredAsync(Join(baseUrl ?? DefaultBase, $"{Path}?page={page}&page_size=200"), ct)).Body);
                if (node is null) break;
                pages.Add(node);
                if (node["pagination"]?["has_more"] is not JsonValue more || !more.TryGetValue<bool>(out var m) || !m) break;
            }
            return SourceDocument<EeeRecord>.Of(Parse(pages, Ctx.Now));
        }, ct);

    internal static IReadOnlyList<EeeRecord> Parse(IEnumerable<JsonNode> pages, DateTimeOffset now)
    {
        var rows = new List<(string, bool, EeeResult)>();
        foreach (var page in pages)
            foreach (var m in page["data"] as JsonArray ?? [])
            {
                var name = m?["name"] is JsonValue n && n.TryGetValue<string>(out var ns) ? ns : null;
                var slug = m?["slug"] is JsonValue s && s.TryGetValue<string>(out var ss) ? ss : null;
                if (string.IsNullOrEmpty(name) || m?["evaluations"]?["artificial_analysis_intelligence_index"] is not JsonValue v || !v.TryGetValue<double>(out var idx)) continue;
                var date = m["release_date"] is JsonValue d && d.TryGetValue<string>(out var dss) ? Http.Date(dss) : null;
                rows.Add((slug ?? name, false, Eee.Result("AA intelligence index", "https://artificialanalysis.ai", idx, null,
                    "https://artificialanalysis.ai/models/" + (slug ?? ""), date, name)));
            }
        return Eee.Records(Id, "Artificial Analysis", "Artificial Analysis", "https://artificialanalysis.ai", rows, now);
    }
}

/// <summary>Hugging Face model metadata: GET /api/models/{repo} (cardData.base_model, base_model:{relation}:{repo} tags,
/// createdAt, license) and the repository's config.json (layers, KV heads, head size, sliding window) for the KV
/// cache.</summary>
internal sealed class HuggingFaceConnector(ConnectorContext ctx, string? baseUrl, string? token) : Connector(ctx)
{
    public const string Id = "huggingface", DefaultBase = "https://huggingface.co/";

    protected override SourceManifest Manifest => new(SourceManifest.V1, Id, "Hugging Face model API", [SourceKinds.Metadata], SourceOrigins.Vendor,
        "per model (see each model card)", "Hugging Face, https://huggingface.co", "https://huggingface.co",
        Description: "base_model lineage, creation date and config.json shape of each repository");

    async Task<JsonNode?> Get(string path, CancellationToken ct)
    {
        var f = await Ctx.Fetcher(token).GetAsync(Join(baseUrl ?? DefaultBase, path), null, ct);
        return f.Status == HttpStatusCode.NotFound ? null : JsonNode.Parse(f.Body);
    }

    public override async Task<ModelMetadata?> ModelAsync(string id, CancellationToken ct = default)
    {
        if (!Regex.IsMatch(id, @"^[A-Za-z0-9][\w.-]*/[\w.-]+$")) return null;
        JsonNode? info;
        try { info = await Get("api/models/" + id, ct); }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { return null; }
        if (info is null) return null;
        JsonNode? cfg;
        try { cfg = await Get(id + "/resolve/main/config.json", ct); }
        catch (Exception e) when (e is HttpRequestException or JsonException) { cfg = null; }
        return Parse(id, info, cfg, Join(baseUrl ?? DefaultBase, id));
    }

    internal static ModelMetadata Parse(string repository, JsonNode info, JsonNode? config, string? url = null)
    {
        var bases = new List<BaseModelRef>();
        foreach (var t in (info["tags"] as JsonArray ?? []).Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : ""))
        {
            var parts = t.Split(':');
            if (parts.Length == 3 && parts[0] == "base_model") bases.Add(new BaseModelRef(parts[2], parts[1]));
        }
        var card = info["cardData"]?["base_model"];
        var cardBases = card switch
        {
            JsonArray a => a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToList(),
            JsonValue v when v.TryGetValue<string>(out var s) => [s],
            _ => new List<string>(),
        };
        foreach (var b in cardBases)
            if (!bases.Any(x => string.Equals(x.Id, b, StringComparison.OrdinalIgnoreCase))) bases.Add(new BaseModelRef(b, ""));
        bases.RemoveAll(b => string.Equals(b.Id, repository, StringComparison.OrdinalIgnoreCase));
        var created = info["createdAt"] is JsonValue c && c.TryGetValue<string>(out var cs) ? cs[..Math.Min(10, cs.Length)] : null;
        var id = info["id"] is JsonValue iv && iv.TryGetValue<string>(out var ids) ? ids : repository;
        var license = info["cardData"]?["license"] is JsonValue lv && lv.TryGetValue<string>(out var ls) ? ls : null;
        return new ModelMetadata(id, bases.FirstOrDefault()?.Id, Architecture(config), null, created, license, url ?? "https://huggingface.co/" + id,
                                 bases.Count == 0 ? null : bases);
    }

    static int? I(JsonNode? n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    internal static ArchitectureInfo? Architecture(JsonNode? cfg)
    {
        if (cfg is null) return null;
        var c = cfg["text_config"] is JsonObject tc ? tc : cfg;
        var layers = I(c["num_hidden_layers"]);
        var totalLayers = layers;
        var heads = I(c["num_attention_heads"]);
        var kv = I(c["num_key_value_heads"]) ?? heads;
        var hd = I(c["head_dim"]) ?? (I(c["hidden_size"]) is { } h && heads is > 0 ? h / heads : null);
        if (layers is not > 0 || kv is not > 0 || hd is not > 0) return null;
        var window = I(c["sliding_window"]);
        double share = 0;
        var types = (c["layer_types"] ?? c["layers_block_type"]) is JsonArray lt && lt.Count > 0
            ? lt.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").ToList()
            : null;
        if (types is not null)
        {
            // hybrid models (Qwen3.5+, Nemotron-H, Jamba, LFM2): linear-attention, Mamba and conv layers keep a small
            // fixed state, no KV cache; only the attention layers grow with the context (scenario comparison, ADR 0009)
            var attention = types.Where(HoldsKv).ToList();
            if (attention.Count > 0) layers = attention.Count;
            share = attention.Count == 0 ? 0 : (double)attention.Count(t => t == "sliding_attention") / attention.Count;
        }
        else if (I(c["full_attention_interval"]) is > 1 and var every) layers = Math.Max(1, layers.Value / every);
        if (types is null && window is > 0 && c["use_sliding_window"] is JsonValue u && u.TryGetValue<bool>(out var use) && use) share = 1;
        var experts = I(c["num_local_experts"]) ?? I(c["num_experts"]) ?? I(c["n_routed_experts"]) ?? 0;
        var perToken = I(c["num_experts_per_tok"]) ?? I(c["num_experts_per_token"]) ?? I(c["moe_top_k"]);
        var mla = I(c["kv_lora_rank"]);
        // MLA (DeepSeek-style): one compressed latent of kv_lora_rank + qk_rope_head_dim per token and layer, shared by
        // all heads - as 2 x 1 x hd with hd = half the latent
        if (mla is > 0) { kv = 1; hd = Math.Max(1, (mla.Value + (I(c["qk_rope_head_dim"]) ?? 0) + 1) / 2); }
        var shared = I(c["shared_expert_intermediate_size"])
                     ?? ((I(c["n_shared_experts"]) ?? I(c["num_shared_experts"])) is > 0 and var ns && I(c["moe_intermediate_size"]) is { } mi ? ns * mi : null);
        var dims = new ArchitectureDims(I(c["hidden_size"]), I(c["intermediate_size"]), I(c["moe_intermediate_size"]), shared, I(c["vocab_size"]),
            mla, I(c["qk_rope_head_dim"]), I(c["num_nextn_predict_layers"]) ?? I(c["mtp_num_hidden_layers"]), I(c["first_k_dense_replace"]),
            (c["model_type"] ?? cfg["model_type"]) is JsonValue mt && mt.TryGetValue<string>(out var t) ? t : null, totalLayers);
        return new ArchitectureInfo(layers.Value, kv.Value, hd.Value, window is > 0 ? window : null, share,
                                    experts, experts > 0 ? perToken : null, dims);
    }

    /// <summary>Whether a layer type keeps a KV cache: attention does; linear attention, Mamba and conv layers do not.</summary>
    internal static bool HoldsKv(string type)
        => type.Contains("attention", StringComparison.OrdinalIgnoreCase) && !type.Contains("linear", StringComparison.OrdinalIgnoreCase);
}

/// <summary>whichllm's name table (MIT, bundled: aa_names.json maps leaderboard names to Hugging Face repositories);
/// with a Url, aa_names.json is read from there instead.</summary>
internal sealed class WhichllmConnector(ConnectorContext ctx, string? baseUrl) : Connector(ctx)
{
    public const string Id = "whichllm-tables";

    protected override SourceManifest Manifest => new(SourceManifest.V1, Id, "whichllm name tables", [SourceKinds.Mapping], SourceOrigins.Curated,
        "MIT", "whichllm by Andyyyy64, https://github.com/Andyyyy64/whichllm (MIT)", "https://github.com/Andyyyy64/whichllm",
        Description: "leaderboard display name -> Hugging Face repositories (name table only; no scraped values)");

    public override Task<SourceDocument<MappingEntry>> MappingsAsync(CancellationToken ct = default)
        => Cached("mappings", DocumentTtl, async () =>
        {
            var body = baseUrl is null ? Bundled.Read("bundled.whichllm.aa_names.json")
                                       : (await Ctx.Fetcher().GetRequiredAsync(Join(baseUrl, "aa_names.json"), ct)).Body;
            return SourceDocument<MappingEntry>.Of(Parse(body));
        }, ct);

    internal static IReadOnlyList<MappingEntry> Parse(byte[] json)
    {
        var outp = new List<MappingEntry>();
        if (JsonNode.Parse(json)?["names"] is not JsonObject names) return outp;
        foreach (var (name, v) in names)
            foreach (var repo in v as JsonArray ?? [])
                if (repo is JsonValue rv && rv.TryGetValue<string>(out var r) && r != "") outp.Add(new MappingEntry(name, r, 1));
        return outp;
    }
}

/// <summary>whichllm's published data (MIT), pinned to a release tag; Url overrides the base (any mirror with the same
/// paths). Only values whichllm copies from an independent source with a link and a date are taken: the LiveBench
/// global averages (livebench.json `models`), the leaderboard name table, and the llama.cpp reference-model speed runs.
/// Never taken: anything derived from Artificial Analysis (aa_index.json, aa_evals.json and the index that blends them -
/// their terms), hand estimates (livebench.json `carryover`) and the curated vision blend (vision.json). Origin
/// community (an aggregator); its LiveBench values keep LiveBench's benchmark id, so a mirror of the same benchmark is
/// one witness in the consensus check, never a second one (ADR 0012).</summary>
internal sealed class WhichllmDataConnector(ConnectorContext ctx, string? baseUrl) : Connector(ctx)
{
    public const string Id = "whichllm", Tag = "v0.6.11", DefaultBase = "https://raw.githubusercontent.com/Andyyyy64/whichllm/" + Tag + "/",
        LiveBenchPath = "src/whichllm/data/livebench.json", NamesPath = "src/whichllm/data/aa_names.json", SpeedPath = "tests/data/speed_runs.csv",
        Home = "https://github.com/Andyyyy64/whichllm";
    /// <summary>The llama.cpp performance discussions benchmark one reference file: Llama 2 7B Q4_0, 3.56 GiB.</summary>
    public const string ReferenceModel = "TheBloke/Llama-2-7B-GGUF", ReferenceQuant = "Q4_0";
    public const double ReferenceGib = 3.56;

    protected override SourceManifest Manifest => new(SourceManifest.V1, Id, "whichllm data", [SourceKinds.Benchmark, SourceKinds.Mapping, SourceKinds.Measurement],
        SourceOrigins.Community, "MIT", "whichllm by Andyyyy64, https://github.com/Andyyyy64/whichllm (MIT); LiveBench values from https://livebench.ai",
        Home, Description: $"whichllm {Tag}: LiveBench copy, name table, llama.cpp speed runs; nothing derived from Artificial Analysis, no hand estimates");

    string Base => baseUrl ?? DefaultBase;

    public override Task<SourceDocument<EeeRecord>> ResultsAsync(CancellationToken ct = default)
        => Cached("results", DocumentTtl, async () =>
            SourceDocument<EeeRecord>.Of(ParseLiveBench((await Ctx.Fetcher().GetRequiredAsync(Join(Base, LiveBenchPath), ct)).Body, Ctx.Now)), ct);

    public override Task<SourceDocument<MappingEntry>> MappingsAsync(CancellationToken ct = default)
        => Cached("mappings", DocumentTtl, async () =>
            SourceDocument<MappingEntry>.Of(WhichllmConnector.Parse((await Ctx.Fetcher().GetRequiredAsync(Join(Base, NamesPath), ct)).Body)), ct);

    public override Task<SourceDocument<MeasurementEntry>> MeasurementsAsync(CancellationToken ct = default)
        => Cached("measurements", DocumentTtl, async () =>
        {
            var (items, dropped) = ParseSpeedRuns(System.Text.Encoding.UTF8.GetString((await Ctx.Fetcher().GetRequiredAsync(Join(Base, SpeedPath), ct)).Body));
            return new SourceDocument<MeasurementEntry>(items, dropped);
        }, ct);

    /// <summary>LiveBench's global average per model (raw 0-100) as whichllm copied it; the `carryover` hand estimates
    /// are left out.</summary>
    internal static IReadOnlyList<EeeRecord> ParseLiveBench(byte[] json, DateTimeOffset now)
    {
        var doc = JsonNode.Parse(json);
        var src = (string?)doc?["source"] ?? "https://livebench.ai";
        var date = (string?)doc?["read_at"];
        var rows = new List<(string, bool, EeeResult)>();
        foreach (var (model, v) in doc?["models"] as JsonObject ?? [])
            if (v is JsonValue jv && jv.TryGetValue<double>(out var score) && score is >= 0 and <= 100 && model.Contains('/'))
                rows.Add((model, false, Eee.Result("LiveBench", "https://livebench.ai", score, 100, src, date,
                    description: "LiveBench global average, copied by whichllm")));
        return Eee.Records(Id, "whichllm data (LiveBench copy)", "whichllm", Home, rows, now);
    }

    /// <summary>The speed runs of the llama.cpp discussions' reference model (3.56 GiB = Llama 2 7B Q4_0) with the GPU,
    /// its bandwidth and the discussion as the link. Runs of other files name no model and are dropped.</summary>
    internal static (IReadOnlyList<MeasurementEntry> Items, int Dropped) ParseSpeedRuns(string csv)
    {
        var outp = new List<MeasurementEntry>();
        var dropped = 0;
        foreach (var r in Csv.Read(csv))
        {
            var source = Csv.Get(r, "source");
            var gib = Csv.Num(Csv.Get(r, "file_gib"));
            var tok = Csv.Num(Csv.Get(r, "tok_per_sec"));
            var m = System.Text.RegularExpressions.Regex.Match(source, @"^llama\.cpp#(\d+)$");
            if (gib is not { } g || Math.Abs(g - ReferenceGib) > 0.005 || tok is not > 0 || !m.Success) { dropped++; continue; }
            outp.Add(new MeasurementEntry(ReferenceModel, tok.Value, ReferenceQuant,
                new HardwareInfo(Csv.Get(r, "gpu"), BandwidthGbs: Csv.Num(Csv.Get(r, "bandwidth_gbps")), Count: 1), 128, null,
                $"https://github.com/ggml-org/llama.cpp/discussions/{m.Groups[1].Value}"));
        }
        return (outp, dropped);
    }
}

/// <summary>The own override table (curated): the bundled base-model-overrides.json plus overrides.json in the data
/// folder (the operator's; it wins).</summary>
internal sealed class OverridesConnector(ConnectorContext ctx) : Connector(ctx)
{
    public const string Id = "overrides";

    protected override SourceManifest Manifest => new(SourceManifest.V1, Id, "Own override table", [SourceKinds.Mapping], SourceOrigins.Curated,
        "Apache-2.0", "LocalAI-Wizard override table (2Solution GmbH and the operator)",
        Description: "catalog name -> the repository or benchmark name a benchmark knows the model by");

    public override Task<SourceDocument<MappingEntry>> MappingsAsync(CancellationToken ct = default)
        => Cached("mappings", TimeSpan.FromMinutes(1), () =>
        {
            var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in Parse(Bundled.Read("bundled.base-model-overrides.json"))) table[k] = v;
            var own = System.IO.Path.Combine(Ctx.DataDir, "overrides.json");
            if (File.Exists(own)) foreach (var (k, v) in Parse(File.ReadAllBytes(own))) table[k] = v;
            return Task.FromResult(SourceDocument<MappingEntry>.Of([.. table.Select(k => new MappingEntry(k.Key, k.Value, 1))]));
        }, ct);

    internal static IEnumerable<(string, string)> Parse(byte[] json)
    {
        if (JsonNode.Parse(json) is not JsonObject o) yield break;
        foreach (var (k, v) in o)
            if (!k.StartsWith('_') && v is JsonValue sv && sv.TryGetValue<string>(out var s) && s != "") yield return (k, s);
    }
}

/// <summary>The inference system's gallery as the catalog (the capabilities its entries show - tags, config,
/// description, name - are derived by the application). Not connected: "LocalAI gallery not connected".</summary>
internal sealed class GalleryConnector(ConnectorContext ctx, IInferenceSystem inference) : Connector(ctx)
{
    public const string Id = "localai-gallery";

    protected override SourceManifest Manifest => new(SourceManifest.V1, Id, "LocalAI gallery", [SourceKinds.Catalog, SourceKinds.Capability],
        SourceOrigins.Curated, "per model (see each entry)", "LocalAI model gallery, https://github.com/mudler/LocalAI", "https://models.localai.io",
        Description: "installable models with tags, files and configs; read from the configured inference system");

    public override async Task<SourceDocument<CatalogModel>> ModelsAsync(CancellationToken ct = default)
    {
        var g = await inference.GalleryAsync(ct);
        if (!g.Connected) throw new InvalidOperationException(g.Error ?? LocalAiClient.NotConnected);
        return SourceDocument<CatalogModel>.Of([.. g.Entries.Select(ToModel)]);
    }

    internal static CatalogModel ToModel(CatalogEntry e)
    {
        long? bytes = null;
        var size = (e.Size ?? "").Trim().ToUpperInvariant();
        foreach (var (unit, f) in new[] { ("GB", 1e9), ("MB", 1e6), ("TB", 1e12) })
            if (size.EndsWith(unit, StringComparison.Ordinal) && double.TryParse(size[..^unit.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            { bytes = (long)(v * f); break; }
        return new CatalogModel(e.Name, e.Name, null, null, null, null, bytes, e.ContextSize, e.License, e.Tags, e.Name,
                                "https://models.localai.io/?term=" + Uri.EscapeDataString(e.Name), e.Description, e.Urls, e.Files, e.Backend);
    }
}

internal static class Bundled
{
    public static byte[] Read(string name)
    {
        using var s = typeof(Bundled).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"{name} is not embedded");
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
