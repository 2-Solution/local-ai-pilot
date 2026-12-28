using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSubstitute;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Domain;
using TwoSolution.LocalAiWizard.Infrastructure;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The scenario comparison (ADR 0009): LocalAI-Wizard's proposal for every hardware profile and use-case set
/// against what the real leaderboards recommend for the models that fit, on recorded real data (the LocalAI gallery,
/// Epoch AI, LMArena, BFCL of 2026-12-25). Writes docs/evaluation/scenario-report.md when LAP_SCENARIO_REPORT names a
/// file.</summary>
public sealed class ScenarioHarness
{
    public sealed record Gpu(double VramGb, double BwGbs, string? Name);
    public sealed record Profile(string Id, IReadOnlyList<Gpu> Gpus, double RamGb, double RamBwGbs, bool Unified, string? Note);

    /// <summary>One scenario's outcome.</summary>
    public sealed record Outcome(
        string Profile, IReadOnlyList<string> UseCases, string? Main, string? MainKey, double? MainRef, int? MainRefRank,
        IReadOnlyList<string> OurTop5, IReadOnlyList<(string Key, double Score, string Example)> RefTop5, int Overlap5, bool Hit3, bool Hit5,
        string? Fallback, double? FallbackTokS, double? FallbackRef, string? FallbackProblem, IReadOnlyList<string> Excluded,
        int RefEligible, string? Outlier, bool Evidence, bool CloseCall = false, string? MainPlacement = null);

    public static string Root(params string[] parts) => FakeHttp.Repo(["tests", "Scenarios", .. parts]);

    public IReadOnlyList<Profile> Profiles { get; private set; } = [];
    public IReadOnlyList<IReadOnlyList<string>> UseCaseSets { get; private set; } = [];
    public IReadOnlyDictionary<string, IReadOnlyList<string>> References { get; private set; } = new Dictionary<string, IReadOnlyList<string>>();
    public IReadOnlyList<GalleryModel> Gallery { get; private set; } = [];
    public BenchmarkBook? Book { get; private set; }
    public IReadOnlyList<BenchmarkRowData> Rows { get; private set; } = [];
    /// <summary>The refreshed snapshot (the comparison builds held-out books from it).</summary>
    public SnapshotData? Snapshot { get; private set; }

    /// <summary>This harness with another benchmark book for LocalAI-Wizard (the reference is unchanged).</summary>
    public ScenarioHarness WithBook(BenchmarkBook? book)
    {
        var c = (ScenarioHarness)MemberwiseClone();
        c.Book = book;
        return c;
    }
    public string Today { get; } = "2026-12-25";

    /// <summary>Loads the recorded data through the real sources (connectors, refresh, loader), offline.</summary>
    public static async Task<ScenarioHarness> LoadAsync(Weights? weights = null, CancellationToken ct = default)
    {
        var h = new ScenarioHarness();
        var spec = JsonNode.Parse(await File.ReadAllTextAsync(Root("scenarios.json"), ct))!;
        h.Profiles = [.. spec["profiles"]!.AsArray().Select(p => new Profile(
            p!["id"]!.GetValue<string>(),
            p["unified"]?.GetValue<bool>() == true
                ? [new Gpu(p["memoryGb"]!.GetValue<double>() * 0.75, p["bwGbs"]!.GetValue<double>(), null)]
                : [.. (p["gpus"]?.AsArray() ?? []).Select(g => new Gpu(g!["vramGb"]!.GetValue<double>(), g["bwGbs"]!.GetValue<double>(), g["name"]?.GetValue<string>()))],
            p["unified"]?.GetValue<bool>() == true ? p["memoryGb"]!.GetValue<double>() * 0.25 : p["ramGb"]!.GetValue<double>(),
            p["unified"]?.GetValue<bool>() == true ? p["bwGbs"]!.GetValue<double>() : p["ramBwGbs"]!.GetValue<double>(),
            p["unified"]?.GetValue<bool>() == true, p["note"]?.GetValue<string>()))];
        h.UseCaseSets = [.. spec["useCaseSets"]!.AsArray().Select(s => (IReadOnlyList<string>)[.. s!.AsArray().Select(x => x!.GetValue<string>())])];
        h.References = spec["references"]!.AsObject().Where(k => !k.Key.StartsWith('_'))
                          .ToDictionary(k => k.Key, k => (IReadOnlyList<string>)[.. k.Value!.AsArray().Select(x => x!.GetValue<string>())]);

        using var kit = new SourceTestKit { Now = new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero) };
        kit.Only("localai-gallery", "epoch", "lmarena", "bfcl", "huggingface", "whichllm-tables", "whichllm", "overrides");
        kit.WithWhichllm(await File.ReadAllBytesAsync(Root("recorded", "whichllm-livebench.json"), ct), await File.ReadAllBytesAsync(Root("recorded", "whichllm-speed_runs.csv"), ct));
        kit.Http.On("https://epoch.ai/data/benchmark_data.zip", await File.ReadAllBytesAsync(Root("recorded", "epoch-benchmark_data.zip"), ct), "application/zip");
        kit.Http.On("https://gorilla.cs.berkeley.edu/data_overall.csv", await File.ReadAllBytesAsync(Root("recorded", "bfcl-data_overall.csv"), ct), "text/csv");
        JsonObject pages;
        await using (var gz = new GZipStream(File.OpenRead(Root("recorded", "lmarena-pages.json.gz")), CompressionMode.Decompress))
            pages = JsonNode.Parse(gz)!.AsObject();
        kit.Http.On("https://datasets-server.huggingface.co/filter", r =>
        {
            var q = Uri.UnescapeDataString(r.RequestUri!.Query);
            var cat = LmArenaConnector.Categories.First(c => q.Contains($"'{c}'", StringComparison.Ordinal));
            var off = System.Text.RegularExpressions.Regex.Match(q, @"offset=(\d+)").Groups[1].Value;
            var body = pages[$"{cat}_{off}"]?.ToJsonString() ?? """{"rows":[]}""";
            return FakeHttp.Ok(Encoding.UTF8.GetBytes(body), "application/json");
        });
        JsonObject hf;
        await using (var gz = new GZipStream(File.OpenRead(Root("recorded", "huggingface-metadata.json.gz")), CompressionMode.Decompress))
            hf = JsonNode.Parse(gz)!.AsObject();
        kit.Http.On("https://huggingface.co/", r =>
        {
            var path = Uri.UnescapeDataString(r.RequestUri!.AbsolutePath).TrimStart('/');
            var cfg = path.EndsWith("/resolve/main/config.json", StringComparison.Ordinal);
            var repo = cfg ? path[..^"/resolve/main/config.json".Length] : path.StartsWith("api/models/", StringComparison.Ordinal) ? path["api/models/".Length..] : null;
            var rec = repo is null ? null : hf.FirstOrDefault(k => string.Equals(k.Key, repo, StringComparison.OrdinalIgnoreCase)).Value;
            var doc = rec?[cfg ? "config" : "api"];
            return doc is null ? new HttpResponseMessage(System.Net.HttpStatusCode.NotFound) { Content = new StringContent("") }
                               : FakeHttp.Ok(Encoding.UTF8.GetBytes(doc.ToJsonString()), "application/json");
        });
        JsonNode gallery;
        await using (var gz = new GZipStream(File.OpenRead(Root("recorded", "localai-gallery.json.gz")), CompressionMode.Decompress))
            gallery = JsonNode.Parse(gz)!;
        var entries = LocalAiClient.ParseGallery(gallery);
        kit.Inference.Enabled.Returns(true);
        kit.Inference.CloudModels.Returns([]);
        kit.Inference.GalleryAsync(Arg.Any<CancellationToken>()).Returns(new CatalogResult("localai-gallery", true, true, null, entries, "2026-12-25T12:00:00Z"));
        kit.Inference.ReachableAsync(Arg.Any<CancellationToken>()).Returns(false);
        var ports = kit.Ports() with { WeightsSettings = null };
        var refresh = await new RefreshBenchmarksUseCase(ports) { MaxMetadataRequests = 5000 }.ExecuteAsync(ct);
        if (!refresh.IsOk) throw new InvalidOperationException("refresh failed: " + refresh.Message);
        var loaded = await Loader.LoadAsync(ports, ct);
        h.Gallery = loaded.Input.Gallery;
        var snapshot = await ports.Store.LoadSnapshotAsync(ct);
        h.Book = Loader.Book(snapshot, weights ?? Weights.Default);
        h.Rows = [.. snapshot!.Sources.SelectMany(s => s.Rows)];
        h.Snapshot = snapshot;
        return h;
    }

    public static MachineTier Tier(Profile p)
        => MachineTier.From([.. p.Gpus.Select(g => new GpuReading(g.VramGb * 1024, 0, g.Name ?? "", g.BwGbs))], p.RamGb, ramBwGbs: p.RamBwGbs);

    // --- the reference: what the leaderboards say about the models that fit ------------------------------------------

    /// <summary>The model identity both sides compare by: the variant key (quantization, instruct, dates dropped).</summary>
    static string Key(string name) => ModelKey.VariantKey(name);

    static IEnumerable<string> Names(GalleryModel m)
    {
        yield return m.Name;
        foreach (var u in m.Repositories ?? [])
            if (Loader.HuggingFaceRepo(u) is { } r) yield return r.Split('/')[1];
    }

    Dictionary<string, Dictionary<string, double>>? percentiles;

    /// <summary>Per benchmark, per model key: the percentile of its best raw value among all models of that benchmark.</summary>
    Dictionary<string, Dictionary<string, double>> Percentiles()
    {
        if (percentiles is not null) return percentiles;
        percentiles = [];
        foreach (var g in Rows.GroupBy(r => r.Benchmark))
        {
            var best = g.GroupBy(r => Key(r.Model)).Where(x => x.Key != "").ToDictionary(x => x.Key, x => x.Max(r => r.Raw));
            var sorted = best.Values.OrderBy(v => v).ToList();
            percentiles[g.Key] = best.ToDictionary(k => k.Key, k => 100.0 * sorted.FindLastIndex(v => v <= k.Value) / Math.Max(1, sorted.Count - 1));
        }
        return percentiles;
    }

    /// <summary>The reference score of a catalog entry for the use cases: the mean percentile over their reference
    /// leaderboards (exact model, any of its names); null when no leaderboard knows it.</summary>
    public double? Reference(GalleryModel m, IReadOnlyList<string> cats) => Reference(m, cats, null);

    /// <summary>The reference score over only the leaderboards `keep` admits (leave-one-source-out); null when none of
    /// them knows the model.</summary>
    public double? Reference(GalleryModel m, IReadOnlyList<string> cats, Func<string, bool>? keep)
    {
        var p = Percentiles();
        var lists = (cats.Count == 0 ? ["general"] : cats).Select(c => References.GetValueOrDefault(c) ?? References["general"])
                                                           .Select(l => keep is null ? l : [.. l.Where(keep)]).ToList();
        var perCase = new List<double>();
        foreach (var benches in lists)
        {
            var vals = new List<double>();
            foreach (var b in benches)
                if (p.TryGetValue(b, out var byKey))
                    foreach (var n in Names(m).Select(Key).Distinct())
                        if (byKey.TryGetValue(n, out var v)) { vals.Add(v); break; }
            if (vals.Count > 0) perCase.Add(vals.Average());
        }
        return perCase.Count == 0 ? null : Math.Round(perCase.Average(), 1);
    }

    public static double BytesPerParam(string name)
    {
        var n = name.ToLowerInvariant();
        if (n.Contains("bf16") || n.Contains("f16")) return 2.0;
        if (n.Contains("q8") || n.Contains("fp8") || n.Contains("int8")) return 1.06;
        if (n.Contains("q6")) return 0.82;
        if (n.Contains("q5")) return 0.69;
        if (n.Contains("q3") || n.Contains("iq3")) return 0.45;
        if (n.Contains("q2") || n.Contains("iq2")) return 0.33;
        if (n.Contains("iq1")) return 0.25;
        return 0.57;   // Q4_K_M, NVFP4, MXFP4, AWQ
    }

    static readonly System.Text.RegularExpressions.Regex RefActive = new(@"(?:[-\s_]|^)A(\d+(?:\.\d+)?)B\b|(\d+(?:\.\d+)?)\s*B\s+active",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>The reference's own reading of a MoE's active parameters (as the leaderboard-by-fit tools read model
    /// names): '-A3B' in the name, a lineage repository or the card, or 'NB active' in the card; else dense.</summary>
    static double? ActiveOf(GalleryModel m, double total)
    {
        foreach (var s in new[] { m.Name }.Concat(m.Lineage.Select(l => l.Repository.Split('/')[^1])).Concat(m.Repositories ?? []).Append(m.Description ?? ""))
            if (RefActive.Match(s) is { Success: true } x)
            {
                var v = double.Parse(x.Groups[1].Success ? x.Groups[1].Value : x.Groups[2].Value, CultureInfo.InvariantCulture);
                if (v > 0 && v < total) return v;
            }
        return null;
    }

    /// <summary>The reference's own, simple fit rule (as leaderboard-by-fit tools do): weights x 1.15 within 90 % of the
    /// GPU memory (or 75 % of the RAM without a GPU), and at least 5 tok/s from the memory bandwidth. Since round 5 the
    /// operator's memory policy (ADR 0016) admits a GPU + RAM split, as whichllm and llmfit do: weights x 1.15 within
    /// 90 % of the GPU plus 75 % of the RAM, the speed from the bandwidth of each part (the share in RAM read at the RAM
    /// bandwidth; no expert-first placement, so stricter than LocalAI-Wizard's own rule for a MoE).</summary>
    public static bool Fits(GalleryModel m, Profile p) => FitMargin(m, p) is >= 1;

    /// <summary>The reference's fit rule: true = GPU + RAM (since round 5), false = the GPU alone on a GPU machine
    /// (rounds 1-4). The final report shows both, judged like-for-like against round 4 with the GPU-only rule.</summary>
    public bool SplitReference { get; set; } = true;

    /// <summary>How clearly the reference's fit rule holds: min(budget / need, tok/s / 5); null when the size is unknown.</summary>
    public static double? FitMargin(GalleryModel m, Profile p, bool split = true)
    {
        var total = ModelReading.SizeParams(m.Name, m.Description);
        if (total is null) return null;
        return FitMarginOf(total.Value, ActiveOf(m, total.Value), BytesPerParam(m.Name), p, split);
    }

    /// <summary>The reference's fit rule for a model given by its size, active parameters and bytes per parameter (the
    /// comparison applies it to the other tools' picks).</summary>
    public static double FitMarginOf(double total, double? activeB, double bpp, Profile p, bool split = true)
    {
        var active = activeB ?? total;
        var onGpu = p.Gpus.Count > 0;
        var need = total * bpp * 1.15;
        var gpu = onGpu ? p.Gpus.Sum(g => g.VramGb) * 0.9 : 0;
        var budget = onGpu && !split ? gpu : gpu + p.RamGb * 0.75;
        var ramShare = need <= gpu ? 0 : onGpu ? (split ? (need - gpu) / need : 0) : 1;
        var secondsPerToken = active * bpp * ((1 - ramShare) / (onGpu ? p.Gpus.Min(g => g.BwGbs) : p.RamBwGbs) + ramShare / p.RamBwGbs) / 0.7;
        return Math.Min(budget / need, 1 / secondsPerToken / 5);
    }

    /// <summary>The reference's decode speed in tok/s for a model on a profile (the bandwidth rule above).</summary>
    public static double RefTokS(double total, double? activeB, double bpp, Profile p, bool split = true)
        => FitMarginOf(total, activeB, bpp, p with { RamGb = 1e9 }, split) * 5;   // memory unlimited: the speed term decides

    /// <summary>The reference's reading of the active parameters from a name or card ('-A3B', 'NB active').</summary>
    public static double? ActiveFromText(string text, double total)
    {
        if (RefActive.Match(text) is { Success: true } x)
        {
            var v = double.Parse(x.Groups[1].Success ? x.Groups[1].Value : x.Groups[2].Value, CultureInfo.InvariantCulture);
            if (v > 0 && v < total) return v;
        }
        return null;
    }

    // --- one scenario --------------------------------------------------------------------------------------------------

    public Outcome Run(Profile p, IReadOnlyList<string> cats, Weights? w = null)
    {
        w ??= Weights.Default;
        var t = Tier(p);
        var input = new PlanInput(cats, Gallery, [], t, Book: Book, Today: Today, Weights: w);
        var plan = Selection.Propose(input);
        var ctx = new ScoringContext(cats, Book, null, Today, Selection.FamilyVersions(Gallery), null, null, w);
        var ranked = Selection.Rank(cats, Gallery, t, ctx);
        var ourTop = ranked.Select(c => Key(c.Name)).Distinct().Take(5).ToList();

        var scored = Gallery.Where(m => !ModelReading.SpeechOnly(m.Name, m.Description) && ModelReading.UnfitReason(m) == "" && FitMargin(m, p, SplitReference) is >= 1)
                            .Select(m => (M: m, Ref: Reference(m, cats))).Where(x => x.Ref is not null)
                            .GroupBy(x => Key(x.M.Name)).Select(g => (Key: g.Key, Score: g.Max(x => x.Ref!.Value), Example: g.OrderByDescending(x => x.Ref).First().M.Name))
                            .OrderByDescending(x => x.Score).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
        var refTop = scored.Take(5).ToList();
        var main = plan.Main;
        var mainKey = main is null ? null : Key(main.Name);
        var mainModel = main is null ? null : Gallery.FirstOrDefault(g => g.Name == main.Name);
        double? mainRef = mainModel is null ? null : Reference(mainModel, cats);
        int? mainRank = mainKey is null ? null : scored.FindIndex(x => x.Key == mainKey) is var i and >= 0 ? i + 1 : null;
        var overlap = ourTop.Intersect(refTop.Select(x => x.Key)).Count();
        var hit3 = mainKey is not null && refTop.Take(3).Any(x => x.Key == mainKey);
        var hit5 = mainKey is not null && refTop.Any(x => x.Key == mainKey);
        var candidates = ranked.Select(c => Key(c.Name)).ToHashSet();
        var excluded = refTop.Where(x => !candidates.Contains(x.Key))
                             .Select(x => $"{x.Example}: {WhyExcluded(Gallery.First(g => g.Name == x.Example), t, cats, ctx)}").ToList();

        string? fbProblem = null;
        double? fbRef = null;
        var fb = plan.Fallback;
        if (fb is not null)
        {
            var fbModel = Gallery.FirstOrDefault(g => g.Name == fb.Name);
            fbRef = fbModel is null ? null : Reference(fbModel, cats);
            if (fb.TokS is null || fb.TokS < w.Ranking.MinTokPerSec) fbProblem = "slower than the speed gate";
            else if (main is not null && fb.ParamsB <= main.ParamsB) fbProblem = "not larger than the main model";
            else if (main is not null && Selection.Dominates(main, fb)) fbProblem = "dominated by the main model";
            else if (fbRef is { } fr && mainRef is { } mr && fr < mr - 30) fbProblem = $"the leaderboards rate it far below the main model ({fr:0} vs {mr:0})";
        }

        // gross outliers (ADR 0009)
        string? outlier = null;
        if (main is null && scored.Count > 0) outlier = "no main model although the reference has fitting models";
        else if (mainModel is not null && !main!.Installed && FitMargin(mainModel, p, SplitReference) is not >= 0.8)
            outlier = $"main {main.Name} is not known to fit this machine ({(ModelReading.SizeParams(mainModel.Name, mainModel.Description) is { } pb ? $"{pb}B parameters, clearly too large or too slow by the reference's rule" : "size unknown")})";
        else if (main is not null && mainRef is { } r && scored.Count > 0 && mainRank > 10 && r < scored[0].Score - 30)
            outlier = $"main {main.Name} is #{mainRank} in the reference ({r:0} vs top {scored[0].Score:0})";
        else if (main is not null && mainRef is null && scored.Count >= 3 && !ourTop.Intersect(scored.Take(10).Select(x => x.Key)).Any())
            outlier = $"main {main.Name} has no leaderboard value and none of our top 5 is in the reference top 10";
        else if (fbProblem is not null) outlier = $"fallback {fb!.Name}: {fbProblem}";

        return new Outcome(p.Id, cats, main?.Name, mainKey, mainRef, mainRank, ourTop, refTop, overlap, hit3, hit5, fb?.Name, fb?.TokS, fbRef,
                           fbProblem, excluded, scored.Count, outlier, main is not null && !main.Score.EstimateOnly, plan.CloseCall,
                           main?.Placement is { RamGb: > 0 } mp ? $"{mp.GpuGb:0.#} GB GPU + {mp.RamGb:0.#} GB RAM" : null);
    }

    /// <summary>Why a model the reference picks is not among our candidates.</summary>
    string WhyExcluded(GalleryModel m, MachineTier t, IReadOnlyList<string> cats, ScoringContext ctx)
    {
        if (Lineage.IsMerge(m.Lineage)) return "a merge";
        if (ModelReading.UnfitReason(m) is { Length: > 0 } u) return u;
        var (gb, ok) = Memory.Fit(m, t);
        if (gb is null) return "size unknown";
        if (!ok) return $"needs {gb:0.#} GB with KV cache and buffers, budget {Memory.MainBudget(t):0.#} GB";
        var c = ModelReading.ContextLength(m) ?? m.ConfigContext;
        if (c is < Selection.MainMinContext) return $"context {c} below {Selection.MainMinContext}";
        var alone = Selection.Rank(cats, [m], t, ctx);
        if (alone.Count == 0) return "below the speed gate";
        var top = Selection.Rank(cats, Gallery, t, ctx).FirstOrDefault(y => Selection.Dominates(y, alone[0]));
        return top is null ? $"ranked lower (score {alone[0].Strength:0.#})" : $"dominated by {top.Name} (score {alone[0].Strength:0.#} vs {top.Strength:0.#})";
    }

    // --- the report --------------------------------------------------------------------------------------------------

    /// <summary>The capability claims the consensus check overrules on the recorded data (ADR 0012): model, ability, why.</summary>
    public IReadOnlyList<string> OverruledClaims(Weights? w = null)
    {
        if (Book is null) return [];
        w ??= Weights.Default;
        var outp = new List<string>();
        foreach (var m in Gallery)
        {
            var ev = Capabilities.Of(m, w).ToList();
            foreach (var o in Scoring.Overruled(m.Name, m, ev, Book, w.Consensus))
                outp.Add($"{m.Name} · {o.Ability}: {o.Evidence}");
        }
        return outp;
    }

    /// <summary>The breadth check (ADR 0013): whichllm's recorded llama.cpp runs of the reference model (Llama 2 7B Q4_0,
    /// dense) on many GPUs, each with the bandwidth the run states: estimate / measured per GPU.</summary>
    public static IReadOnlyList<(string Gpu, double Measured, double Estimate)> BreadthCheck()
    {
        var (items, _) = Infrastructure.WhichllmDataConnector.ParseSpeedRuns(File.ReadAllText(Root("recorded", "whichllm-speed_runs.csv")));
        var shape = new ModelShape(ArchitectureKind.Dense, [], 6.74, 6.74, null, null, 0, "dense");
        var bpp = Quantization.Detect("Q4_0")!.BytesPerParam;
        return [.. items.Where(x => x.Hardware?.BandwidthGbs is > 0).Select(x =>
        {
            var t = MachineTier.From([new GpuReading(24 * 1024, 0, x.Hardware!.Gpu ?? "", x.Hardware.BandwidthGbs)], 64);
            var gb = 3.56 * 1.073741824 + 0.6;
            return (x.Hardware.Gpu ?? "", x.TokPerSec, Memory.TokensPerSecond(shape, new Placement(gb, 0), t, bpp) ?? 0);
        })];
    }

    /// <summary>Speed estimates off by more than ×2 against a real measurement, or without a number (ADR 0013).</summary>
    public static IReadOnlyList<MeasuredSpeed> SpeedMisjudged(IReadOnlyList<MeasuredSpeed> speed)
        => [.. speed.Where(r => r.Ratio is not { } q || q > 2 || q < 0.5)];

    public static string Report(IReadOnlyList<(string Label, IReadOnlyList<Outcome> O)> stages, string fixes, BenchmarkBook? book,
                                IReadOnlyList<string>? overruled = null, IReadOnlyList<MeasuredSpeed>? speed = null)
    {
        static string Cases(IReadOnlyList<string> c) => c.Count == 0 ? "(none)" : string.Join("+", c);
        static string F(double? v) => v is null ? "–" : v.Value.ToString("0", CultureInfo.InvariantCulture);
        var before = stages[0].O;
        var after = stages[^1].O;
        var sb = new StringBuilder();
        sb.AppendLine("# Scenario comparison: LocalAI-Wizard against the leaderboards");
        sb.AppendLine();
        sb.AppendLine("Generated by `ScenarioTests` (ADR 0009) on recorded real data of 2026-12-25: the LocalAI gallery (1480 language models), Epoch AI (ECI, SWE-bench Verified, Aider Polyglot, Terminal-Bench, Fiction.LiveBench), LMArena (5 categories), BFCL. Rerun: `LAP_SCENARIO_REPORT=docs/evaluation/scenario-report.md dotnet test --project tests/TwoSolution.LocalAiWizard.UnitTests -- --filter-class \"*ScenarioTests\"`.");
        sb.AppendLine();
        sb.AppendLine("**Reference.** For each use case the leaderboards that measure it (`tests/Scenarios/scenarios.json`), raw values, the exact model only (any of its names, quantization and instruct suffixes ignored), as a percentile among all models of that leaderboard, averaged. Only catalog models that fit the machine by a simple rule of its own (weights × 1.15 within 90 % of the GPU memory plus 75 % of the RAM, ≥ 5 tok/s from the bandwidth of each part; before round 5 the GPU alone on a GPU machine) count. Legal and medical have no usable leaderboard: their reference is the general one. Not run: whichllm and llmfit (Python/Rust tools that would have to be installed and run outside the pipeline) and localmodel.run (no downloadable data); the reference applies their approach (leaderboard by fit) instead.");
        sb.AppendLine();
        sb.AppendLine("**Gross outlier** (any of): no main model although fitting reference models exist; the main model is not known to fit the machine (size unknown, or more than 25 % over the reference's memory or speed rule); our main model is beyond #10 of the reference *and* more than 30 points below the reference's best; our main model has no leaderboard value while ≥ 3 fitting models have one and none of our top 5 is in the reference top 10; the fallback is slower than 5 tok/s, not larger than the main model, dominated by it, or rated more than 30 points below it.");
        sb.AppendLine();
        string Row(string name, Func<IReadOnlyList<Outcome>, string> cell) => $"| {name} | {string.Join(" | ", stages.Select(x => cell(x.O)))} |";
        sb.AppendLine($"| | {string.Join(" | ", stages.Select(x => x.Label))} |");
        sb.AppendLine($"|---|{string.Concat(stages.Select(_ => "---|"))}");
        sb.AppendLine(Row("scenarios", o => o.Count.ToString(CultureInfo.InvariantCulture)));
        sb.AppendLine(Row("gross outliers", o => $"**{o.Count(x => x.Outlier is not null)}**"));
        sb.AppendLine(Row("main in reference top 3 / top 5", o => $"{o.Count(x => x.Hit3)} / {o.Count(x => x.Hit5)}"));
        sb.AppendLine(Row("mean overlap@5", o => o.Average(x => x.Overlap5).ToString("0.00", CultureInfo.InvariantCulture)));
        sb.AppendLine(Row("main backed by a benchmark", o => o.Count(x => x.Evidence).ToString(CultureInfo.InvariantCulture)));
        sb.AppendLine(Row("fallback proposed / with a problem", o => $"{o.Count(x => x.Fallback is not null)} / {o.Count(x => x.FallbackProblem is not null)}"));
        sb.AppendLine(Row("main spills into RAM (GPU machines)", o => o.Count(x => x.MainPlacement is not null).ToString(CultureInfo.InvariantCulture)));
        sb.AppendLine(Row("close calls (variants offered)", o => o.Count(x => x.CloseCall).ToString(CultureInfo.InvariantCulture)));
        if (speed is not null) sb.AppendLine($"| speed checks against real measurements: misjudged (off by more than ×2, gross outlier) | {string.Join(" | ", stages.Select((_, i) => i == stages.Count - 1 ? $"**{SpeedMisjudged(speed).Count}** of {speed.Count}" : "–"))} |");
        sb.AppendLine();
        if (speed is not null)
        {
            // architecture-aware speed (ADR 0013): every estimate against a recorded real measurement
            sb.AppendLine("## Speed against real measurements");
            sb.AppendLine();
            sb.AppendLine("llama-bench decode speeds from the llama.cpp performance discussions (`tests/Scenarios/recorded/measurements-llamacpp.json`, one link and date per row), each model's config.json run through the real parsing, shape, memory and speed rules (ADR 0013). Off by more than ×2 counts as a gross outlier; the unit tests require 0.6–1.6.");
            sb.AppendLine();
            sb.AppendLine("| model | architecture | hardware | measured tok/s | estimated tok/s | estimate / measured | source |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var r in speed)
                sb.AppendLine($"| {r.Entry.Model} | {r.Shape.Kind}{(r.Shape.Traits.Count > 0 ? " (" + string.Join(", ", r.Shape.Traits) + ")" : "")} | {r.Hardware} | {r.Entry.TokPerSec:0.0} | {F(r.Estimate)} | {(r.Ratio is { } q ? q.ToString("0.00", CultureInfo.InvariantCulture) : "–")} | [{r.Entry.MeasuredAt}]({r.Entry.SourceUrl}) |");
            var logs = speed.Where(r => r.Ratio is > 0).Select(r => Math.Abs(Math.Log(r.Ratio!.Value))).OrderBy(x => x).ToList();
            if (logs.Count > 0)
                sb.AppendLine($"\nMedian |log(estimate / measured)| {logs[logs.Count / 2]:0.00} (×{Math.Exp(logs[logs.Count / 2]):0.00}); worst ×{Math.Exp(logs[^1]):0.00}.");
            sb.AppendLine();
        }
        if (speed is not null)
        {
            var breadth = BreadthCheck();
            var ls = breadth.Select(b => Math.Abs(Math.Log(b.Estimate / b.Measured))).OrderBy(x => x).ToList();
            var off = breadth.Where(b => b.Estimate / b.Measured is > 2 or < 0.5).ToList();
            sb.AppendLine("### Breadth check: one dense model on many GPUs");
            sb.AppendLine();
            sb.AppendLine($"whichllm's recorded llama.cpp runs of the reference model (Llama 2 7B Q4_0) on {breadth.Count} GPUs with the bandwidth each run states (source `whichllm`, kind measurement): median |log(estimate / measured)| {ls[ls.Count / 2]:0.00} (×{Math.Exp(ls[ls.Count / 2]):0.00}); {off.Count} off by more than ×2 - " +
                          "GPUs where compute or the backend, not the memory bandwidth, limits decoding (" + string.Join(", ", off.Select(o => o.Gpu).Distinct().Take(12)) + "). These rows test one model on hardware outside the scenario profiles; they are reported, tracked as an improvement (a compute floor for old GPUs and Vulkan), and not counted as scenario outliers.");
            sb.AppendLine();
        }
        // the consensus check (ADR 0012): every value it excluded or downweighted, so the rule can be seen not to drop legitimate data
        sb.AppendLine("## Values excluded by consensus");
        sb.AppendLine();
        var log = book?.VerdictLog ?? [];
        if (log.Count == 0) sb.AppendLine("None: no value on the recorded data is fundamentally wrong by the rule (ADR 0012).");
        else
        {
            sb.AppendLine("| source | model | dimension | value | others (median) | agreeing sources | verdict |");
            sb.AppendLine("|---|---|---|---|---|---|---|");
            foreach (var (row, dim, value, v) in log.OrderBy(x => x.Row.SourceId, StringComparer.Ordinal).ThenBy(x => x.Row.Model, StringComparer.Ordinal))
                sb.AppendLine($"| {row.SourceId} | {row.Model} | {dim} | {value:0} | {v.Reason.Replace("|", "/")} | {v.Disagreeing} of {v.Others} ({string.Join(", ", v.OtherSources)}) | {(v.Excluded ? "excluded" : "downweighted")} |");
        }
        if (book is not null)
        {
            sb.AppendLine();
            sb.AppendLine("Values the check could judge per source (enough other sources measured the same model in the same dimension): " +
                (book.ConsensusBySource.Count == 0 ? "none." : string.Join(", ", book.ConsensusBySource.OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => $"{x.Key} {x.Value.Checked} (excluded {x.Value.Excluded}, downweighted {x.Value.Downweighted})")) + "."));
        }
        sb.AppendLine();
        sb.AppendLine("### Capability claims overruled by the benchmarks");
        sb.AppendLine();
        if (overruled is not { Count: > 0 }) sb.AppendLine("None.");
        else foreach (var o in overruled) sb.AppendLine($"- {o}");
        sb.AppendLine();
        sb.AppendLine("## Causes found and fixed");
        sb.AppendLine();
        sb.AppendLine(fixes);
        sb.AppendLine();
        sb.AppendLine("## Gross outliers before the fixes");
        sb.AppendLine();
        foreach (var o in before.Where(o => o.Outlier is not null)) sb.AppendLine($"- {o.Profile} · {Cases(o.UseCases)}: {o.Outlier}");
        if (!before.Any(o => o.Outlier is not null)) sb.AppendLine("None.");
        sb.AppendLine();
        sb.AppendLine("## Gross outliers after the fixes");
        sb.AppendLine();
        foreach (var o in after.Where(o => o.Outlier is not null)) sb.AppendLine($"- {o.Profile} · {Cases(o.UseCases)}: {o.Outlier}");
        if (!after.Any(o => o.Outlier is not null)) sb.AppendLine("None.");
        sb.AppendLine();
        sb.AppendLine("## Every scenario (after the fixes)");
        sb.AppendLine();
        sb.AppendLine("Main-only mode is the *main* columns; main+fallback adds the *fallback* columns. Rank = position of our main model among the fitting models the reference can score; ref = reference percentile.");
        sb.AppendLine();
        sb.AppendLine("| profile | use cases | our main | ref | rank | reference #1 | overlap@5 | fallback | fb tok/s | fitting scored | outlier | reference picks we exclude |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var o in after)
            sb.AppendLine($"| {o.Profile} | {Cases(o.UseCases)} | {o.Main ?? "–"} | {F(o.MainRef)} | {(o.MainRefRank is { } r ? r.ToString(CultureInfo.InvariantCulture) : "–")} | {(o.RefTop5.Count > 0 ? $"{o.RefTop5[0].Example} ({o.RefTop5[0].Score:0})" : "–")} | {o.Overlap5} | {o.Fallback ?? "–"} | {F(o.FallbackTokS)} | {o.RefEligible} | {(o.Outlier is null ? "" : "**yes**")} | {string.Join("; ", o.Excluded).Replace("|", "/")} |");
        return sb.ToString();
    }
}
