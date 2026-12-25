using System.Globalization;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TwoSolution.LocalAiPilot.Abstractions.Ports;

namespace TwoSolution.LocalAiPilot.Infrastructure;

/// <summary>A small RFC 4180 CSV reader (quoted fields, doubled quotes, line breaks inside quotes).</summary>
internal static class Csv
{
    public static List<Dictionary<string, string>> Read(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (quoted)
            {
                if (ch == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (ch == '"') quoted = false;
                else field.Append(ch);
                continue;
            }
            switch (ch)
            {
                case '"': quoted = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); break;
                case '\r': break;
                case '\n': row.Add(field.ToString()); field.Clear(); rows.Add(row); row = []; break;
                default: field.Append(ch); break;
            }
        }
        if (field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        if (rows.Count == 0) return [];
        var head = rows[0].Select(h => h.Trim().TrimStart('\uFEFF')).ToList();
        return [.. rows.Skip(1).Where(r => r.Any(x => x != "")).Select(r =>
            head.Select((h, i) => (h, v: i < r.Count ? r[i].Trim() : "")).GroupBy(x => x.h).ToDictionary(g => g.Key, g => g.First().v))];
    }

    public static double? Num(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim().TrimEnd('%');
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
    }

    public static string Get(Dictionary<string, string> r, params string[] keys)
    {
        foreach (var k in keys) if (r.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
        return "";
    }
}

internal static class Http
{
    public static HttpClient Client(HttpMessageHandler? handler, int timeoutS = 120)
    {
        var c = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: handler is null) { Timeout = TimeSpan.FromSeconds(timeoutS) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LocalAiPilot/0.1");
        return c;
    }

    public static string Date(string? s) => string.IsNullOrWhiteSpace(s) ? "" : s.Trim()[..Math.Min(10, s.Trim().Length)];
}

/// <summary>Epoch AI's benchmark data (benchmark_data.zip, CC-BY 4.0): the capabilities index (the anchor of the scale),
/// SWE-bench Verified, Aider polyglot, Terminal-Bench, Fiction.LiveBench. Model names carry effort suffixes
/// ('_high'): the variant is kept, the key drops it. Rows from external leaderboards whose source is the model's own
/// organisation (model card, blog, technical report) count as vendor-reported.</summary>
internal sealed class EpochSource(SourceOptions opt, HttpMessageHandler? handler = null, Func<DateTimeOffset>? now = null) : IBenchmarkSource
{
    public const string Id_ = "epoch";
    public const string DefaultUrl = "https://epoch.ai/data/benchmark_data.zip";
    public string Id => Id_;
    public bool Enabled => opt.Enabled;

    /// <summary>File in the zip -> benchmark id, model column, value column, scale factor, link of the benchmark page.</summary>
    internal static readonly IReadOnlyList<(string File, string Benchmark, string[] ModelCols, string ValueCol, string Link)> Files =
    [
        ("eci_scores.csv", "epoch.eci", ["Model", "Display name"], "eci", "https://epoch.ai/benchmarks/eci"),
        ("swe_bench_verified.csv", "epoch.swe_bench_verified", ["Model version"], "mean_score", "https://epoch.ai/benchmarks/swe-bench-verified"),
        ("aider_polyglot_external.csv", "epoch.aider_polyglot", ["Model version"], "Percent correct", "https://epoch.ai/benchmarks/aider-polyglot"),
        ("terminalbench_external.csv", "epoch.terminalbench", ["Model version", "Name"], "Accuracy mean", "https://epoch.ai/benchmarks/terminal-bench"),
        ("fictionlivebench_external.csv", "epoch.fictionlivebench", ["Model version"], "120k token score", "https://epoch.ai/benchmarks/fictionlivebench"),
    ];

    static readonly Regex VendorWords = new(@"model card|technical report|tech report|blog|announcement|press release|release notes", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public async Task<SourceData> FetchAsync(CancellationToken ct = default)
    {
        using var http = Http.Client(handler, 300);
        var bytes = await http.GetByteArrayAsync(opt.Url ?? DefaultUrl, ct);
        return Parse(bytes, (now ?? (() => DateTimeOffset.UtcNow))());
    }

    internal static SourceData Parse(byte[] zip, DateTimeOffset now)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        var files = archive.Entries.ToDictionary(e => e.Name, e => e, StringComparer.OrdinalIgnoreCase);
        var rows = new List<BenchmarkRowData>();
        var dates = new List<string>();
        foreach (var (file, bench, modelCols, valueCol, link) in Files)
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
                if (date != "" && string.CompareOrdinal(date, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) <= 0) dates.Add(date);
                var src = Csv.Get(row, "Source", "Source link", "Source Link");
                var org = Csv.Get(row, "Organization", "Model Org").Split(',')[0].Trim();
                var vendor = external && src != "" && (VendorWords.IsMatch(src) || (org.Length > 2 && src.Contains(org, StringComparison.OrdinalIgnoreCase)));
                var variant = Csv.Get(row, "Agent");
                // the model's own entry: the run's log viewer, the external leaderboard's page, else the benchmark page
                var url = Csv.Get(row, "Log viewer", "Source link", "Source Link");
                if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = link;
                rows.Add(new BenchmarkRowData(Id_, bench, model, value.Value, url, date, vendor, variant == "" ? model : $"{model} ({variant})"));
            }
        }
        var asOf = dates.Count > 0 ? dates.Max(StringComparer.Ordinal)! : now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return new SourceData(new SourceInfo(Id_, "Epoch AI", "https://epoch.ai/benchmarks", "CC-BY-4.0", asOf), rows);
    }
}

/// <summary>LMArena's leaderboard dataset on Hugging Face (lmarena-ai/leaderboard-dataset, CC-BY 4.0): ratings per
/// category (overall, non_english, coding, creative_writing, longer_query), read through the datasets-server API.</summary>
internal sealed class LmArenaSource(SourceOptions opt, HttpMessageHandler? handler = null) : IBenchmarkSource
{
    public const string Id_ = "lmarena";
    public const string DefaultUrl = "https://datasets-server.huggingface.co";
    public const string Link = "https://lmarena.ai/leaderboard/text";
    public const double Cap = 82;
    public static readonly IReadOnlyList<string> Categories = ["overall", "non_english", "coding", "creative_writing", "longer_query"];
    public string Id => Id_;
    public bool Enabled => opt.Enabled;

    public async Task<SourceData> FetchAsync(CancellationToken ct = default)
    {
        using var http = Http.Client(handler, 60);
        var baseUrl = (opt.Url ?? DefaultUrl).TrimEnd('/');
        var pages = new List<JsonNode>();
        foreach (var cat in Categories)
            for (var offset = 0; offset < 2000; offset += 100)
            {
                var url = $"{baseUrl}/filter?dataset=lmarena-ai/leaderboard-dataset&config=text&split=latest&where={Uri.EscapeDataString($"\"category\"='{cat}'")}&offset={offset}&length=100";
                var node = JsonNode.Parse(await http.GetStringAsync(url, ct));
                if (node is null) break;
                pages.Add(node);
                if ((node["rows"] as JsonArray)?.Count < 100) break;
            }
        return Parse(pages);
    }

    internal static SourceData Parse(IEnumerable<JsonNode> pages)
    {
        var rows = new List<BenchmarkRowData>();
        var dates = new List<string>();
        foreach (var page in pages)
            foreach (var item in page["rows"] as JsonArray ?? [])
            {
                var r = item?["row"] ?? item;
                var name = r?["model_name"]?.GetValue<string>();
                var cat = r?["category"]?.GetValue<string>();
                if (string.IsNullOrEmpty(name) || cat is null || !Categories.Contains(cat)) continue;
                if (r?["rating"] is not JsonValue rv || !rv.TryGetValue<double>(out var rating)) continue;
                var date = Http.Date(r["leaderboard_publish_date"]?.GetValue<string>());
                if (date != "") dates.Add(date);
                rows.Add(new BenchmarkRowData(Id_, "lmarena." + cat, name, rating, Link + (cat == "overall" ? "" : "?category=" + cat), date, false, name));
            }
        var asOf = dates.Count > 0 ? dates.Max(StringComparer.Ordinal)! : "";
        return new SourceData(new SourceInfo(Id_, "LMArena", Link, "CC-BY-4.0", asOf, false, Cap), rows);
    }
}

/// <summary>The Berkeley Function-Calling Leaderboard (data_overall.csv, Apache-2.0): overall accuracy. The data is stale
/// (last update 2025-12): frozen with a cap of 78, half weight in the profiles.</summary>
internal sealed class BfclSource(SourceOptions opt, HttpMessageHandler? handler = null) : IBenchmarkSource
{
    public const string Id_ = "bfcl";
    public const string DefaultUrl = "https://gorilla.cs.berkeley.edu/data_overall.csv";
    public const string Link = "https://gorilla.cs.berkeley.edu/leaderboard.html";
    public const string DefaultAsOf = "2025-12-16";
    public const double Cap = 78;
    public string Id => Id_;
    public bool Enabled => opt.Enabled;

    public async Task<SourceData> FetchAsync(CancellationToken ct = default)
    {
        using var http = Http.Client(handler, 60);
        using var res = await http.GetAsync(opt.Url ?? DefaultUrl, ct);
        res.EnsureSuccessStatusCode();
        var asOf = opt.AsOf ?? res.Content.Headers.LastModified?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? DefaultAsOf;
        return Parse(await res.Content.ReadAsStringAsync(ct), asOf);
    }

    internal static SourceData Parse(string csv, string asOf)
    {
        var rows = new List<BenchmarkRowData>();
        foreach (var r in Csv.Read(csv))
        {
            var model = Csv.Get(r, "Model");
            var acc = Csv.Num(Csv.Get(r, "Overall Acc"));
            if (model == "" || acc is null) continue;
            rows.Add(new BenchmarkRowData(Id_, "bfcl.overall", model, acc.Value, Link, asOf, false, model));
        }
        return new SourceData(new SourceInfo(Id_, "BFCL", Link, "Apache-2.0", asOf, false, Cap), rows);
    }
}

/// <summary>Artificial Analysis (API v2, needs a key). OFF by default: its terms allow internal use only and forbid
/// model-selection guidance for third parties; only an operator who holds a licence for that may switch it on.</summary>
internal sealed class ArtificialAnalysisSource(SourceOptions opt, HttpMessageHandler? handler = null, Func<DateTimeOffset>? now = null) : IBenchmarkSource
{
    public const string Id_ = "artificialanalysis";
    public const string DefaultUrl = "https://artificialanalysis.ai/api/v2/language/models";
    public string Id => Id_;
    public bool Enabled => opt.Enabled && !string.IsNullOrWhiteSpace(opt.ApiKey);

    public async Task<SourceData> FetchAsync(CancellationToken ct = default)
    {
        using var http = Http.Client(handler, 60);
        var pages = new List<JsonNode>();
        for (var page = 1; page <= 20; page++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{opt.Url ?? DefaultUrl}?page={page}&page_size=200");
            req.Headers.Add("x-api-key", opt.ApiKey);
            using var res = await http.SendAsync(req, ct);
            res.EnsureSuccessStatusCode();
            var node = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct));
            if (node is null) break;
            pages.Add(node);
            if (node["pagination"]?["has_more"] is not JsonValue more || !more.TryGetValue<bool>(out var m) || !m) break;
        }
        return Parse(pages, (now ?? (() => DateTimeOffset.UtcNow))());
    }

    internal static SourceData Parse(IEnumerable<JsonNode> pages, DateTimeOffset now)
    {
        var rows = new List<BenchmarkRowData>();
        foreach (var page in pages)
            foreach (var m in page["data"] as JsonArray ?? [])
            {
                var name = m?["name"]?.GetValue<string>();
                var slug = m?["slug"]?.GetValue<string>();
                if (string.IsNullOrEmpty(name) || m?["evaluations"]?["artificial_analysis_intelligence_index"] is not JsonValue v || !v.TryGetValue<double>(out var idx)) continue;
                rows.Add(new BenchmarkRowData(Id_, "artificialanalysis.intelligence", slug ?? name, idx,
                    "https://artificialanalysis.ai/models/" + (slug ?? ""), Http.Date(m["release_date"]?.GetValue<string>()), false, name));
            }
        return new SourceData(new SourceInfo(Id_, "Artificial Analysis", "https://artificialanalysis.ai", "proprietary (internal use only)",
                                             now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), rows);
    }
}
