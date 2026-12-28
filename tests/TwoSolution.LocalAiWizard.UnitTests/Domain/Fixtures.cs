using TwoSolution.LocalAiWizard.Domain;

namespace TwoSolution.LocalAiWizard.Tests;

/// <summary>Machines and catalog entries the domain tests share (ported from aipc's test_usecases.py).</summary>
public static class Fx
{
    /// <summary>One 96 GB GPU, 128 GB RAM.</summary>
    public static readonly MachineTier Gpu = MachineTier.From([new GpuReading(96 * 1024)], 128);
    /// <summary>No GPU, 128 GB RAM.</summary>
    public static readonly MachineTier Cpu = MachineTier.From([], 128);

    public static GalleryModel M(string name, string desc = "", string[]? tags = null, string size = "", bool installed = false)
        => new(name, desc, tags ?? [], size, installed);

    public static readonly string[] CodeTags = ["coding", "function-calling", "reasoning", "long-context"];

    public static readonly IReadOnlyList<GalleryModel> Gallery =
    [
        M("qwen3-coder-30b-a3b", "Code model with tool calling"),
        M("qwen3-32b", "General chat model, 128k context", ["instruction-tuned", "long-context"]),
        M("glm-4.5-air", "Large MoE, long context", ["moe", "reasoning", "long-context"]),
        M("llama-3.1-8b-instruct", "Small general model"),
        M("devstral-24b", "Mistral code model"),
        M("whisper-large-v3", "Speech recognition"),
        M("nomic-embed-text-v1.5", "Embedding model"),
    ];

    public static readonly IReadOnlyList<GalleryModel> Installed = [M("qwen3-32b"), M("glm-4.5-air-q4_k_m"), M("qwen3-4b-instruct")];

    public static Plan Plan(IReadOnlyList<string> cats, IReadOnlyList<GalleryModel> gallery, IReadOnlyList<GalleryModel> installed, MachineTier t,
                            ActiveSetup? active = null, IReadOnlyList<string>? onDisk = null, IReadOnlyList<Rating>? ratings = null,
                            BenchmarkBook? book = null, RuntimeSettings? settings = null, Weights? weights = null, IReadOnlyDictionary<string, string>? probes = null,
                            int? proposals = null)
        => Selection.Propose(new PlanInput(cats, gallery, installed, t, OnDisk: onDisk, Active: active, Ratings: ratings, Book: book,
                                           Settings: settings, Weights: weights, Today: "2026-12-25", ToolProbes: probes)
                             { Proposals = proposals });

    public static IReadOnlyList<string> Names(IEnumerable<Candidate> cs) => [.. cs.Select(c => c.Name)];

    /// <summary>A snapshot from (source, benchmark, model, raw) rows; the anchor values are spread so that every
    /// benchmark fits the common scale (at least 8 overlapping models).</summary>
    public static BenchmarkBook Book(IEnumerable<BenchmarkRow> rows, string date = "2026-12-20", IEnumerable<BenchmarkSource>? sources = null)
        => new(date, sources ?? [Src("epoch"), Src("lmarena", origin: SourceOrigin.Community, weight: 0.7), Src("vendor", origin: SourceOrigin.Vendor, weight: 0.4)], rows);

    public static BenchmarkSource Src(string id, string asOf = "2026-12-20", string origin = SourceOrigin.Independent, double weight = 1.0, bool frozen = false, double? cap = null)
        => new(id, id, "https://example.org/" + id, "CC-BY-4.0", asOf, frozen, cap, origin, weight);

    /// <summary>Filler models that tie a benchmark to the anchor (eci): the same order on both, so the fit is linear.</summary>
    public static IEnumerable<BenchmarkRow> Filler(string benchmark, string source = "epoch", int n = 10, double offset = 0)
    {
        for (var i = 0; i < n; i++)
        {
            var name = $"filler-model-{i}";
            yield return new BenchmarkRow("epoch", BenchmarkCatalog.Eci, name, 100 + 10 * i);
            if (benchmark != BenchmarkCatalog.Eci) yield return new BenchmarkRow(source, benchmark, name, 20 + 5 * i + offset);
        }
    }
}
