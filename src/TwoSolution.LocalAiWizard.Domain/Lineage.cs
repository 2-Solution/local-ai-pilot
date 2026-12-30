using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>How a repository derives from the one it names as its base model (the Hugging Face tags
/// base_model:quantized:X, base_model:finetune:X, base_model:adapter:X, base_model:merge:X).</summary>
public enum Relation { Self, Quantized, Finetune, Adapter, Merge, Override }

/// <summary>One step of a catalog entry's lineage: the repository and how the entry relates to it, depth 0 = the
/// entry's own repository (urls[0]).</summary>
public sealed record LineageLink(string Repository, Relation Relation, int Depth);

/// <summary>What the metadata source says about one repository: its base models with their relation, the creation
/// date and the architecture from config.json.</summary>
public sealed record RepositoryInfo(string Id, IReadOnlyList<(string Repository, Relation Relation)> BaseModels,
                                    string? CreatedAt = null, ModelArchitecture? Architecture = null);

/// <summary>Step 1 of the pipeline (ADR 0002): resolve a catalog entry to the models a benchmark may have measured.
/// urls[0] gives the repository, cardData.base_model (a string or a list) is followed recursively, the override
/// table wins over both. Pure: the caller fetched the metadata before.</summary>
public static class Lineage
{
    public const int MaxDepth = 5;
    static readonly Regex QuantRepo = new(@"gguf|ggml|awq|gptq|mlx|exl2|fp8|nvfp4|mxfp4|int4|int8|bnb|4bit|8bit", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The relation a base-model tag names; a bare cardData.base_model is a quantization when the repository
    /// name says so (GGUF, AWQ, ...), else a fine-tune.</summary>
    public static Relation RelationOf(string? tagKind, string repository)
        => (tagKind ?? "").ToLowerInvariant() switch
        {
            "quantized" => Relation.Quantized,
            "finetune" => Relation.Finetune,
            "adapter" => Relation.Adapter,
            "merge" => Relation.Merge,
            _ => QuantRepo.IsMatch(repository) ? Relation.Quantized : Relation.Finetune,
        };

    /// <summary>The lineage of an entry: its own repository, every base model up to MaxDepth (cycles stop), and the
    /// override first when there is one.</summary>
    public static IReadOnlyList<LineageLink> Resolve(string? repository, Func<string, RepositoryInfo?> info, string? overrideModel = null)
    {
        var outp = new List<LineageLink>();
        if (!string.IsNullOrWhiteSpace(overrideModel)) outp.Add(new LineageLink(overrideModel, Relation.Override, 0));
        if (string.IsNullOrWhiteSpace(repository)) return outp;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Repo, Relation Rel, int Depth)>();
        queue.Enqueue((repository, Relation.Self, 0));
        while (queue.Count > 0)
        {
            var (repo, rel, depth) = queue.Dequeue();
            if (!seen.Add(repo)) continue;
            outp.Add(new LineageLink(repo, rel, depth));
            if (depth >= MaxDepth) continue;
            var i = info(repo);
            if (i is null) continue;
            foreach (var (b, r) in i.BaseModels)
                queue.Enqueue((b, Combine(rel, r), depth + 1));
        }
        return outp;
    }

    /// <summary>A quantization of a quantization is still the same weights; once a fine-tune, adapter or merge is in
    /// the chain, the farther repositories are other weights.</summary>
    static Relation Combine(Relation sofar, Relation step)
        => sofar is Relation.Self or Relation.Quantized or Relation.Override ? step
         : sofar == Relation.Merge || step == Relation.Merge ? Relation.Merge : Relation.Finetune;

    /// <summary>True when the lineage shows a merge of fine-tunes (a hard filter, like the catalog's merge tag).</summary>
    public static bool IsMerge(IReadOnlyList<LineageLink> lineage) => lineage.Any(l => l.Depth == 1 && l.Relation == Relation.Merge);

    /// <summary>The release date of the entry: the creation date of the first repository with a date that holds the
    /// same weights (self, quantized), else of the base model.</summary>
    public static string? ReleaseDate(IReadOnlyList<LineageLink> lineage, Func<string, RepositoryInfo?> info)
    {
        foreach (var l in lineage.OrderByDescending(l => l.Relation is Relation.Quantized ? 1 : 0).ThenByDescending(l => l.Depth))
            if (l.Relation is Relation.Self or Relation.Quantized && info(l.Repository)?.CreatedAt is { } d) return d;
        return lineage.Select(l => info(l.Repository)?.CreatedAt).FirstOrDefault(d => d is not null);
    }

    /// <summary>The architecture from the nearest repository that has a config.json.</summary>
    public static ModelArchitecture? Architecture(IReadOnlyList<LineageLink> lineage, Func<string, RepositoryInfo?> info)
        => lineage.Where(l => l.Relation is not Relation.Override).OrderBy(l => l.Depth)
                  .Select(l => info(l.Repository)?.Architecture).FirstOrDefault(a => a is not null);
}

/// <summary>The reference data of the mapping and table sources: aliases (a name as a benchmark knows it -> the model
/// or repository it stands for; the own override table maps catalog name -> benchmark model the same way) and
/// quantization ratings (a repository's file of type Quant is rated as RatedAs).</summary>
public sealed class ReferenceData
{
    public static readonly ReferenceData Empty = new([], []);
    readonly Dictionary<string, string> byName = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<string>> byTarget = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<(string Quant, string RatedAs)>> ratings = new(StringComparer.OrdinalIgnoreCase);

    public int Aliases { get; }
    public int QuantRatings { get; }

    public ReferenceData(IEnumerable<(string Name, string Target)> aliases, IEnumerable<(string Repository, string Quant, string RatedAs)> quantRatings)
    {
        foreach (var (name, target) in aliases)
        {
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(target)) continue;
            Aliases++;
            byName.TryAdd(name.Trim(), target.Trim());
            var k = ModelKey.Normalize(target);
            if (k == "") continue;
            if (!byTarget.TryGetValue(k, out var l)) byTarget[k] = l = [];
            if (!l.Contains(name.Trim())) l.Add(name.Trim());
        }
        foreach (var (repo, quant, rated) in quantRatings)
        {
            if (string.IsNullOrWhiteSpace(repo) || string.IsNullOrWhiteSpace(rated)) continue;
            QuantRatings++;
            if (!ratings.TryGetValue(repo.Trim(), out var l)) ratings[repo.Trim()] = l = [];
            l.Add((quant ?? "", rated));
        }
    }

    /// <summary>The override of a catalog name (the first alias whose name is the catalog name).</summary>
    public string? OverrideOf(string catalogName) => byName.TryGetValue(catalogName, out var t) ? t : null;

    /// <summary>The entry with the aliases of its own name and same-weights repositories added as override links, and
    /// the quantization rating of its repository.</summary>
    public GalleryModel Apply(GalleryModel m)
    {
        var links = m.Lineage.ToList();
        var keys = new[] { m.Name }.Concat(m.Lineage.Where(l => l.Relation is Relation.Self or Relation.Quantized or Relation.Override).Select(l => l.Repository))
                                    .Select(ModelKey.Normalize).Where(k => k != "").Distinct().ToList();
        foreach (var k in keys)
            if (byTarget.TryGetValue(k, out var names))
                foreach (var n in names)
                    if (!links.Any(l => string.Equals(l.Repository, n, StringComparison.OrdinalIgnoreCase))) links.Add(new LineageLink(n, Relation.Override, 0));
        string? rated = null;
        foreach (var repo in m.Lineage.Where(l => l.Relation is Relation.Self).Select(l => l.Repository))
            if (ratings.TryGetValue(repo, out var rs))
            {
                var own = Quantization.Detect(m.Name, m.Files)?.Label;
                rated = rs.FirstOrDefault(r => own is null || string.Equals(Quantization.Detect(r.Quant)?.Label, own, StringComparison.Ordinal)).RatedAs;
                if (rated is not null) break;
            }
        return m with { Lineage = links, RatedQuant = rated ?? m.RatedQuant };
    }
}
