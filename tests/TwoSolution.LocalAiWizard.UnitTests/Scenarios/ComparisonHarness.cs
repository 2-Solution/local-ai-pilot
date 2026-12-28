using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>The comparison with other tools (ADR 0009): LocalAI-Wizard, whichllm and llmfit (recorded runs, see
/// tests/Comparison) and two baselines - "largest that fits" and "leaderboard top that fits" - judged by the same
/// reference: the leaderboards' percentile of the pick among every model that fits by the reference's own rule (GPU +
/// RAM split, as the other tools allow), over a pool of the LocalAI catalog plus every model any tool proposed. Metrics:
/// top-3 hit rate, rank percentile, fit correctness, speed claim vs the reference's bandwidth rule, gross outliers, and
/// leave-one-source-out (LocalAI-Wizard without one leaderboard source, judged only by that source).</summary>
public sealed class ComparisonHarness(ScenarioHarness h, JsonNode competitors)
{
    public static readonly IReadOnlyList<string> Tools = ["LocalAI-Wizard", "whichllm", "llmfit", "largest that fits", "leaderboard top that fits"];

    /// <summary>The use cases the other tools know, as LocalAI-Wizard's use case sets.</summary>
    public static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> Profiles = new Dictionary<string, IReadOnlyList<string>>
    {
        ["general"] = [], ["coding"] = ["programming"],
    };

    /// <summary>One tool's top pick in one scenario, judged.</summary>
    public sealed record Pick(string Tool, string Scenario, string? Model, double? Ref, double? Percentile, bool Top3, bool? Fits, double? FitMargin,
                              double? ClaimedTokS, double? RefTokS, string? Outlier, string Why);

    sealed record PoolEntry(string Key, string Example, double Score);

    sealed record Candidate(string Name, string Key, double? TotalB, double? ActiveB, double Bpp, double? ClaimedTokS, GalleryModel Model);

    static string Key(string name) => ModelKey.VariantKey(name.Contains('/') ? name.Split('/')[^1] : name);

    /// <summary>A recorded pick of another tool as a model the reference can judge (name, repository, size, quant).</summary>
    static Candidate FromTool(string tool, JsonNode m)
    {
        var id = (tool == "whichllm" ? m["model_id"] : m["name"])!.GetValue<string>();
        var quant = (tool == "whichllm" ? m["quant_type"] : m["quant"])?.GetValue<string>() ?? "";
        double? total = tool == "whichllm"
            ? m["parameter_count"]?.GetValue<double>() is { } pc ? pc / 1e9 : null
            : m["params_b"]?.GetValue<double>();
        var leaf = id.Split('/')[^1];
        var model = GalleryModel.Named(leaf) with { Repositories = [$"https://huggingface.co/{id}"], Description = total is { } t ? $"{t:0.#}B parameters" : "" };
        var active = total is { } tt ? ScenarioHarness.ActiveFromText(leaf, tt) : null;
        double? claimed = (tool == "whichllm" ? m["estimated_tok_per_sec"] : m["estimated_tps"])?.GetValue<double?>();
        return new Candidate(id, Key(id), total, active, ScenarioHarness.BytesPerParam(quant == "" ? leaf : quant), claimed, model);
    }

    static Candidate FromGallery(GalleryModel m, double? tokS = null)
    {
        var total = ModelReading.SizeParams(m.Name, m.Description);
        var active = total is { } t ? ScenarioHarness.ActiveFromText(string.Join(' ', new[] { m.Name, m.Description ?? "" }.Concat(m.Lineage.Select(l => l.Repository))), t) : null;
        return new Candidate(m.Name, Key(m.Name), total, active, ScenarioHarness.BytesPerParam(m.Name), tokS, m);
    }

    IReadOnlyList<Candidate> ToolPicks(string tool, string scenario)
        => competitors["tools"]?[tool]?["runs"]?[scenario]?["models"]?.AsArray().Select(m => FromTool(tool, m!)).ToList() ?? [];

    /// <summary>The reference pool of a scenario: every fitting model with a leaderboard value, best first, one per key.</summary>
    List<PoolEntry> Pool(ScenarioHarness.Profile p, IReadOnlyList<string> cats, IEnumerable<Candidate> extra, Func<string, bool>? keep)
    {
        var all = h.Gallery.Where(m => !ModelReading.SpeechOnly(m.Name, m.Description) && ModelReading.UnfitReason(m) == "")
                           .Select(m => FromGallery(m)).Concat(extra);
        return [.. all.Where(c => c.TotalB is { } t && ScenarioHarness.FitMarginOf(t, c.ActiveB, c.Bpp, p) >= 1)
                      .Select(c => (c, Ref: h.Reference(c.Model, cats, keep))).Where(x => x.Ref is not null)
                      .GroupBy(x => x.c.Key).Select(g => new PoolEntry(g.Key, g.OrderByDescending(x => x.Ref).First().c.Name, g.Max(x => x.Ref!.Value)))
                      .OrderByDescending(x => x.Score).ThenBy(x => x.Key, StringComparer.Ordinal)];
    }

    Pick Judge(string tool, string scenario, ScenarioHarness.Profile p, IReadOnlyList<string> cats, Candidate? c, List<PoolEntry> pool, Func<string, bool>? keep)
    {
        if (c is null) return new(tool, scenario, null, null, null, false, null, null, null, null, pool.Count > 0 ? "no pick although models fit" : null, "");
        double? margin = c.TotalB is { } t ? ScenarioHarness.FitMarginOf(t, c.ActiveB, c.Bpp, p) : null;
        double? refTokS = c.TotalB is { } t2 ? Math.Round(ScenarioHarness.RefTokS(t2, c.ActiveB, c.Bpp, p), 1) : null;
        var r = h.Reference(c.Model, cats, keep);
        var fits = margin is null ? (bool?)null : margin >= 1;
        double? pct = null;
        var top3 = false;
        int? rank = null;
        if (r is { } rv && fits == true && pool.Count > 0)
        {
            var beaten = pool.Count(x => x.Score < rv);
            pct = Math.Round(100.0 * beaten / Math.Max(1, pool.Count - 1), 1);
            top3 = pool.Count < 3 || rv >= pool[Math.Min(2, pool.Count - 1)].Score;
            rank = pool.Count(x => x.Score > rv) + 1;
        }
        string? outlier = null;
        if (margin is < 0.8) outlier = $"does not fit by the reference's rule (margin {margin:0.00})";
        else if (margin is null) outlier = "size unknown: fit cannot be shown";
        else if (r is { } rr && pool.Count > 0 && rank > 10 && rr < pool[0].Score - 30) outlier = $"#{rank} in the reference ({rr:0} vs top {pool[0].Score:0})";
        var why = r is null ? "no leaderboard value" : $"ref {r:0}" + (rank is { } k ? $", #{k}/{pool.Count}" : "");
        return new(tool, scenario, c.Name, r, pct, top3, fits, margin is { } mm ? Math.Round(mm, 2) : null, c.ClaimedTokS is { } ct ? Math.Round(ct, 1) : null,
                   refTokS, outlier, why);
    }

    /// <summary>All picks: every profile x {general, coding}, every tool; `holdOut` = a source id for leave-one-source-out
    /// (LocalAI-Wizard's book without it, the reference only from its leaderboards).</summary>
    public IReadOnlyList<Pick> Run(string? holdOut = null)
    {
        Func<string, bool>? keep = null;
        var lap = h;
        if (holdOut is not null)
        {
            var benches = h.Rows.Where(r => r.SourceId == holdOut).Select(r => r.Benchmark).ToHashSet();
            keep = benches.Contains;
            var snap = h.Snapshot! with { Sources = [.. h.Snapshot!.Sources.Where(s => s.Source.Id != holdOut)] };
            lap = h.WithBook(Loader.Book(snap, Weights.Default));
        }
        var outp = new List<Pick>();
        foreach (var p in h.Profiles)
            foreach (var (prof, cats) in Profiles)
            {
                var scenario = $"{p.Id}|{prof}";
                var wl = ToolPicks("whichllm", scenario);
                var lf = ToolPicks("llmfit", scenario);
                var plan = Selection.Propose(new PlanInput(cats, h.Gallery, [], ScenarioHarness.Tier(p), Book: lap.Book, Today: h.Today));
                var lapPick = plan.Main is { } mn && h.Gallery.FirstOrDefault(g => g.Name == mn.Name) is { } gm ? FromGallery(gm, mn.TokS) : null;
                var pool = Pool(p, cats, wl.Concat(lf), keep);
                if (keep is not null && pool.Count == 0) continue;            // the held-out source says nothing here
                // the baselines over the catalog: the largest model that fits; the top of the leaderboards that fits (with
                // a held-out source: the top by the other sources)
                var fitting = h.Gallery.Where(m => !ModelReading.SpeechOnly(m.Name, m.Description) && ModelReading.UnfitReason(m) == "")
                                       .Select(m => FromGallery(m)).Where(c => c.TotalB is { } t && ScenarioHarness.FitMarginOf(t, c.ActiveB, c.Bpp, p) >= 1).ToList();
                var largest = fitting.OrderByDescending(c => c.TotalB).ThenBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault();
                Func<string, bool>? others = keep is null ? null : b => !keep(b);
                var lbTop = fitting.Select(c => (c, R: h.Reference(c.Model, cats, others))).Where(x => x.R is not null)
                                   .OrderByDescending(x => x.R).ThenBy(x => x.c.Name, StringComparer.Ordinal).Select(x => x.c).FirstOrDefault();
                outp.Add(Judge("LocalAI-Wizard", scenario, p, cats, lapPick, pool, keep));
                if (competitors["tools"]?["whichllm"]?["runs"]?[scenario] is not null) outp.Add(Judge("whichllm", scenario, p, cats, wl.FirstOrDefault(), pool, keep));
                if (competitors["tools"]?["llmfit"]?["runs"]?[scenario] is not null) outp.Add(Judge("llmfit", scenario, p, cats, lf.FirstOrDefault(), pool, keep));
                outp.Add(Judge("largest that fits", scenario, p, cats, largest, pool, keep));
                outp.Add(Judge("leaderboard top that fits", scenario, p, cats, lbTop, pool, keep));
            }
        return outp;
    }

    static string F(double? v, string fmt = "0") => v is null ? "–" : v.Value.ToString(fmt, CultureInfo.InvariantCulture);

    /// <summary>Per tool: scenarios, top-3 hit rate, median rank percentile, fits, gross outliers, no leaderboard value,
    /// median speed claim error (×) where both are known.</summary>
    public static string Summary(IReadOnlyList<Pick> picks)
    {
        var sb = new StringBuilder();
        sb.AppendLine("| tool | scenarios | top-3 hit rate | median rank percentile | fits (reference rule) | gross outliers | no leaderboard value | speed claim vs reference (median ×) |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var t in Tools)
        {
            var ps = picks.Where(x => x.Tool == t).ToList();
            if (ps.Count == 0) continue;
            var pcts = ps.Where(x => x.Percentile is not null).Select(x => x.Percentile!.Value).OrderBy(v => v).ToList();
            var errs = ps.Where(x => x.ClaimedTokS is > 0 && x.RefTokS is > 0)
                         .Select(x => Math.Exp(Math.Abs(Math.Log(x.ClaimedTokS!.Value / x.RefTokS!.Value)))).OrderBy(v => v).ToList();
            sb.AppendLine($"| {t} | {ps.Count} | {ps.Count(x => x.Top3)}/{ps.Count} ({100.0 * ps.Count(x => x.Top3) / ps.Count:0} %) | {F(pcts.Count > 0 ? pcts[pcts.Count / 2] : null)} | "
                          + $"{ps.Count(x => x.Fits == true)}/{ps.Count} | {ps.Count(x => x.Outlier is not null)} | {ps.Count(x => x.Model is not null && x.Ref is null)} | "
                          + $"{(errs.Count > 0 ? "×" + errs[errs.Count / 2].ToString("0.00", CultureInfo.InvariantCulture) + $" ({errs.Count})" : "–")} |");
        }
        return sb.ToString();
    }

    /// <summary>The scenario rows: each tool's pick with its reference value, rank and outlier.</summary>
    public static string Rows(IReadOnlyList<Pick> picks, Func<IReadOnlyList<Pick>, bool>? include = null)
    {
        var sb = new StringBuilder();
        var tools = Tools.Where(t => picks.Any(p => p.Tool == t)).ToList();
        sb.AppendLine("| scenario | " + string.Join(" | ", tools) + " |");
        sb.AppendLine("|---|" + string.Concat(tools.Select(_ => "---|")));
        foreach (var g in picks.GroupBy(p => p.Scenario))
        {
            var row = g.ToList();
            if (include is not null && !include(row)) continue;
            sb.AppendLine($"| {g.Key.Replace("|", " / ", StringComparison.Ordinal)} | " + string.Join(" | ", tools.Select(t => row.FirstOrDefault(p => p.Tool == t) is { } p
                ? $"{p.Model ?? "(none)"} · {p.Why}{(p.Top3 ? " · top 3" : "")}{(p.Outlier is { } o ? " · **" + o + "**" : "")}" : "–")) + " |");
        }
        return sb.ToString();
    }

    /// <summary>A scenario where LocalAI-Wizard is best or tied: its reference value is at least every other tool's, it fits,
    /// and it is no outlier (the public subset).</summary>
    public static bool LapBestOrTied(IReadOnlyList<Pick> row)
    {
        var lap = row.FirstOrDefault(p => p.Tool == "LocalAI-Wizard");
        if (lap is not { Fits: true, Outlier: null, Ref: { } r }) return false;
        return row.Where(p => p.Tool is "whichllm" or "llmfit").All(p => p.Fits != true || p.Outlier is not null || p.Ref is null || p.Ref <= r);
    }
}
