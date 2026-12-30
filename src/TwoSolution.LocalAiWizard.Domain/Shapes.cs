using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>The architecture classes the memory and speed rules tell apart (ADR 0013).</summary>
public static class ArchitectureKind
{
    public const string Dense = "dense", Moe = "moe", Unknown = "unknown";
}

/// <summary>Traits of an architecture that change memory or speed (ADR 0013).</summary>
public static class ArchitectureTrait
{
    public const string Moe = "moe", SharedExperts = "shared_experts", Mla = "mla", Gqa = "gqa", Mqa = "mqa",
        SlidingWindow = "sliding_window", Hybrid = "hybrid", Mtp = "mtp", Projector = "projector", LowBit = "low_bit";
}

/// <summary>What the memory and speed rules know about a model's architecture: its class and traits, the total and
/// active parameters (B), the routed expert parameters of a MoE (all of them must be resident; per token only the
/// active ones are read), the MoE layers (each adds routing work per token) and where the active count came from.</summary>
public sealed record ModelShape(string Kind, IReadOnlyList<string> Traits, double? TotalB, double? ActiveB, double? RoutedTotalB,
                               double? RoutedActiveB, int MoeLayers, string ActiveFrom)
{
    public bool IsMoe => Kind == ArchitectureKind.Moe;
    /// <summary>Known well enough to estimate the speed: the active parameters are known.</summary>
    public bool SpeedKnown => ActiveB is > 0;
}

/// <summary>Architecture classification from config.json, the catalog entry's name, card and files (ADR 0013).</summary>
public static class Shapes
{
    /// <summary>A vision/audio projector (mmproj) next to the weights, when its size is not known: about 0.9 GB (F16
    /// projectors of 7-30B vision models are 0.6-1.2 GB). Memory only.</summary>
    public const double ProjectorGb = 0.9;
    /// <summary>An MTP/draft head shipped as an extra file, when its size is not known: about 3 % of the weights.
    /// Memory only; a speed-up is not counted (the backend may not use it).</summary>
    public const double DraftShare = 0.03;

    static readonly Regex Projector = new(@"(?:^|/)mmproj", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Draft = new(@"(?:^|/)(?:mtp-|draft)|[-_.]mtp[-_.]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool HasProjector(GalleryModel m) => m.Files.Any(f => Projector.IsMatch(f));
    public static bool HasDraft(GalleryModel m) => m.Files.Any(f => Draft.IsMatch(f) && !Projector.IsMatch(f));

    /// <summary>The shape of a catalog entry. `total` defaults to the parameters its name or card states.</summary>
    public static ModelShape Of(GalleryModel m, double? total = null, string? name = null)
    {
        total ??= ModelReading.SizeParams(name ?? m.Name, m.Description) ?? ModelReading.SizeParams(m.Name, m.Description);
        var a = m.Architecture;
        var d = a?.Dims;
        var traits = new List<string>();
        if (d?.KvLoraRank is > 0) traits.Add(ArchitectureTrait.Mla);
        else if (a is { KvHeads: 1 }) traits.Add(ArchitectureTrait.Mqa);
        else if (a is { KvHeads: > 1 } && d?.HiddenSize is { } h && a.HeadDim > 0 && a.KvHeads * a.HeadDim < h) traits.Add(ArchitectureTrait.Gqa);
        if (a is { SlidingShare: > 0 }) traits.Add(ArchitectureTrait.SlidingWindow);
        if (d?.TotalLayers is { } tl && a is not null && a.Layers < tl) traits.Add(ArchitectureTrait.Hybrid);
        if (d?.MtpLayers is > 0 || HasDraft(m)) traits.Add(ArchitectureTrait.Mtp);
        if (HasProjector(m)) traits.Add(ArchitectureTrait.Projector);
        if (Quantization.Of(m).BytesPerParam < 0.3) traits.Add(ArchitectureTrait.LowBit);
        if (d?.SharedIntermediateSize is > 0) traits.Add(ArchitectureTrait.SharedExperts);

        var configMoe = a?.Experts is { } e ? e > 0 : (bool?)null;
        var stated = ModelReading.ActiveParams(name ?? m.Name, m.Description, total) ?? (name is not null ? ModelReading.ActiveParams(m.Name, m.Description, total) : null);
        var moe = configMoe ?? (ModelReading.LooksLikeMoe(m) || stated is not null || ModelReading.ActiveFromLineage(m) is not null);
        if (!moe)
        {
            var dense = total is > 0 ? total : null;
            return new(dense is null ? ArchitectureKind.Unknown : ArchitectureKind.Dense, traits, dense, dense, null, null, 0, dense is null ? "unknown" : "dense");
        }
        traits.Insert(0, ArchitectureTrait.Moe);
        var layers = d?.TotalLayers ?? a?.Layers ?? 0;
        var moeLayers = Math.Max(0, layers - (d?.DenseLayers ?? 0));
        double? routedTotal = null, routedActive = null;
        if (a is { Experts: > 0 and var ex, ActiveExperts: > 0 and var k } && d?.HiddenSize is { } hs && (d.MoeIntermediateSize ?? d.IntermediateSize) is { } mi && moeLayers > 0)
        {
            var rt = moeLayers * (double)ex * 3 * hs * mi / 1e9;
            if (total is { } t && rt < t) { routedTotal = R1(rt); routedActive = R1(rt * Math.Min(1.0, (double)k / ex)); }
        }
        // the active parameters, most specific first: the name or card ('-A3B', '3B active'), the config's dimensions
        // (non-routed parameters + the routed share), the config's expert ratio, a lineage repository's name
        if (stated is { } st)
            return new(ArchitectureKind.Moe, traits, total, st, routedTotal, routedActive is not null && total is { } t1 ? R1(Math.Max(0, st - (t1 - routedTotal!.Value))) : null, moeLayers, "name");
        if (routedTotal is { } rtot && total is { } tt)
        {
            // the non-routed parameters from the dimensions when they are known (a name's rounded total, '120b' for
            // 116.8B, would otherwise land in the active share), else the total minus the routed experts
            var rest = NonRoutedB(a!, d!, layers, moeLayers) is { } nr && nr < tt - rtot + 1 ? nr : tt - rtot;
            return new(ArchitectureKind.Moe, traits, total, R1(rest + routedActive!.Value), routedTotal, routedActive, moeLayers, "config");
        }
        if (a is { Experts: > 0 and var e2, ActiveExperts: > 0 and var k2 } && total is { } t2)
        {
            var act = R1(t2 * (ModelReading.MoeSharedShare + (1 - ModelReading.MoeSharedShare) * Math.Min(1.0, (double)k2 / e2)));
            return new(ArchitectureKind.Moe, traits, total, act, R1(t2 * (1 - ModelReading.MoeSharedShare)), R1(act - t2 * ModelReading.MoeSharedShare), moeLayers, "expert ratio");
        }
        if (ModelReading.ActiveFromLineage(m) is { } fromLineage)
            return new(ArchitectureKind.Moe, traits, total, fromLineage, null, null, moeLayers, "lineage");
        // a MoE whose active share nothing tells: its speed is unknown, never a made-up number
        return new(ArchitectureKind.Moe, traits, total, null, null, null, moeLayers, "unknown");
    }

    /// <summary>Parameters outside the routed experts (B): attention (q/o about hidden^2 each, k/v hidden x kv x head_dim
    /// each) in every layer, the dense FFN layers, the shared experts and the embeddings (input and output); null when the
    /// dimensions are missing.</summary>
    static double? NonRoutedB(ModelArchitecture a, ModelDims d, int layers, int moeLayers)
    {
        if (d.HiddenSize is not { } h || d.VocabSize is not { } v || layers <= 0) return null;
        double hd = h;
        var attention = layers * (2 * hd * hd + 2 * hd * a.KvHeads * a.HeadDim);
        var denseFfn = (d.DenseLayers ?? 0) * 3 * hd * (d.IntermediateSize ?? 0);
        var shared = moeLayers * 3 * hd * (d.SharedIntermediateSize ?? 0);
        return (attention + denseFfn + shared + 2.0 * v * hd) / 1e9;
    }

    static double R1(double v) => Math.Round(v, 1, MidpointRounding.ToEven);
}
