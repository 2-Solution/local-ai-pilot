namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>A catalog entry (the LocalAI gallery, GET /models/available) or a model of this machine: name, model card,
/// the catalog's own tags, its size field, the Hugging Face repositories it is built from (urls), its file names
/// (they carry the quantization), the context its config names, and what the lineage resolution found out
/// (step 1 of the pipeline, ADR 0002): the architecture from config.json and the release date.</summary>
public sealed record GalleryModel(string Name, string Description, IReadOnlyList<string> Tags, string Size,
                                  bool Installed = false, IReadOnlyList<string>? Repositories = null)
{
    public static GalleryModel Named(string name) => new(name, "", [], "");

    public IReadOnlyList<string> Files { get; init; } = [];
    public int? ConfigContext { get; init; }
    public ModelArchitecture? Architecture { get; init; }
    public string? ReleaseDate { get; init; }
    /// <summary>The lineage of the entry (ADR 0002 step 1): the repositories it derives from and how.</summary>
    public IReadOnlyList<LineageLink> Lineage { get; init; } = [];
    /// <summary>The quantization type a reference table rates this file as (an independent measurement shows it matches that type).</summary>
    public string? RatedQuant { get; init; }
    /// <summary>Capability evidence from capability sources (their origin), merged with what the entry itself shows.</summary>
    public IReadOnlyList<CapabilityEvidence> Capabilities { get; init; } = [];
}

/// <summary>What config.json says about the attention (for the KV cache): layers, KV heads, head size, the sliding
/// window and the share of layers that use it; the routed experts (0 = dense, null = not known) and the experts used per
/// token.</summary>
public sealed record ModelArchitecture(int Layers, int KvHeads, int HeadDim, int? SlidingWindow = null, double SlidingShare = 0,
                                       int? Experts = null, int? ActiveExperts = null)
{
    /// <summary>The dimensions from config.json (active parameters of a MoE, MLA, MTP heads), when known.</summary>
    public ModelDims? Dims { get; init; }
}

/// <summary>Dimensions from config.json: hidden size, FFN sizes (dense, per routed expert, shared), vocabulary, MLA's
/// compressed KV (kv_lora_rank + qk_rope_head_dim), MTP heads, the leading dense layers of a MoE, the model type.</summary>
public sealed record ModelDims(int? HiddenSize, int? IntermediateSize, int? MoeIntermediateSize, int? SharedIntermediateSize, int? VocabSize,
                               int? KvLoraRank, int? QkRopeHeadDim, int? MtpLayers, int? DenseLayers, string? ModelType,
                               int? TotalLayers = null);

/// <summary>The use cases the admin picks (ADR 0002): id and the abilities each needs from a model.</summary>
public static class UseCaseCatalog
{
    public const string General = "chat";

    public static readonly IReadOnlyList<(string Id, IReadOnlyList<string> Abilities)> Categories =
    [
        ("programming", ["code", "tools", "reasoning", "long"]),
        ("legal", ["long", "reasoning", "chat"]),
        ("medical", ["reasoning", "chat"]),
        ("research", ["long", "reasoning", "chat"]),
        ("data", ["reasoning", "tools", "chat"]),
        ("office", ["chat", "translate"]),
        ("creative", ["chat", "creative"]),
        ("support", ["chat", "translate"]),
    ];

    /// <summary>Use cases whose routed tasks call tools: the fallback should show code or tools.</summary>
    public static readonly IReadOnlySet<string> ToolCases = new HashSet<string> { "programming", "data" };

    public static IReadOnlyList<string> Ids => [.. Categories.Select(c => c.Id)];

    /// <summary>The selected ids the catalog knows, in the given order, without duplicates.</summary>
    public static IReadOnlyList<string> Known(IEnumerable<string>? selected)
        => [.. (selected ?? []).Where(s => Categories.Any(c => c.Id == s)).Distinct()];

    /// <summary>The abilities of the selected use cases, in catalog order; without a selection every ability.</summary>
    public static IReadOnlyList<string> AbilitiesFor(IReadOnlyCollection<string> cats)
    {
        var sel = Categories.Where(c => cats.Contains(c.Id)).ToList();
        if (sel.Count == 0) sel = [.. Categories];
        var outp = new List<string>();
        foreach (var c in sel) foreach (var a in c.Abilities) if (!outp.Contains(a)) outp.Add(a);
        return outp;
    }

    /// <summary>The use-case set a rating belongs to: the selected ids, sorted ('legal,programming').</summary>
    public static string Key(IEnumerable<string>? cats) => string.Join(",", (cats ?? []).Distinct().OrderBy(c => c, StringComparer.Ordinal));
}
