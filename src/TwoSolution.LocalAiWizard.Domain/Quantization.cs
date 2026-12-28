using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>A quantization: its label, the share of benchmark quality it loses and the bytes per weight it needs.</summary>
public sealed record QuantInfo(string Label, double Penalty, double BytesPerParam);

/// <summary>Step 7 of the pipeline (ADR 0002): the graded quantization table. Benchmarks measure the full-precision
/// model; a quantized copy keeps its size class but loses quality, a little at 8 bit and much at 1-2 bit. The penalties
/// follow the published perplexity/KL measurements collected by whichllm (MIT, concept adopted, ADR 0002).</summary>
public static class Quantization
{
    /// <summary>Unknown quantization: the catalog's usual Q4_K_M is assumed.</summary>
    public static readonly QuantInfo Default = new("Q4_K_M?", 0.05, ModelReading.BytesPerParam);

    // order matters: the first pattern that matches a name or file name wins
    static readonly IReadOnlyList<(Regex Pattern, QuantInfo Info)> Table =
    [
        // BitNet b1.58 (ternary weights trained as such, i2_s / tq1_0 / tq2_0 files): the model's own quality, about 2 bits
        // per weight with the scales (ADR 0013)
        (R("bitnet|b1[._]58|i2_s|tq1_0|tq2_0"), new("BitNet", 0.0, 0.26)),
        (R("iq1(_[a-z]+)?"), new("IQ1", 0.52, 0.22)),
        (R("iq2(_[a-z]+)?"), new("IQ2", 0.35, 0.29)),
        (R("q2_k(_[a-z]+)?|q2"), new("Q2_K", 0.25, 0.33)),
        (R("iq3(_[a-z]+)?"), new("IQ3", 0.17, 0.43)),
        (R("q3_k(_[a-z]+)?|q3"), new("Q3_K_M", 0.08, 0.49)),
        (R("iq4_xs|iq4_nl|iq4"), new("IQ4_XS", 0.05, 0.53)),
        (R("q4_k(_[a-z]+)?|q4_0|q4_1|q4"), new("Q4_K_M", 0.05, 0.60)),
        (R("q5_k(_[a-z]+)?|q5_0|q5_1|q5"), new("Q5_K_M", 0.03, 0.71)),
        (R("q6_k|q6"), new("Q6_K", 0.02, 0.82)),
        (R("q8_0|q8"), new("Q8_0", 0.01, 1.06)),
        (R("mxfp4"), new("MXFP4", 0.06, 0.53)),
        (R("nvfp4"), new("NVFP4", 0.06, 0.56)),
        (R("awq|gptq|int4|4bit"), new("AWQ/GPTQ", 0.05, 0.56)),
        (R("fp8|int8|8bit"), new("FP8", 0.02, 1.0)),
        (R("bf16|fp16|f16"), new("BF16", 0.0, 2.0)),
    ];

    static Regex R(string p) => new(@"(?:^|[-_.\s/])(?:" + p + @")(?:[-_.\s]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly Regex NotWeights = new(@"(?:^|/)(?:mmproj|mtp-|draft)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The quantization a name or one of its file names shows, or null.</summary>
    public static QuantInfo? Detect(string? name, IEnumerable<string>? files = null)
    {
        // a vision projector (mmproj-F16) or a speculative draft says nothing about the weights' quantization
        foreach (var s in new[] { name ?? "" }.Concat((files ?? []).Where(f => !NotWeights.IsMatch(f))))
            foreach (var (p, info) in Table)
                if (p.IsMatch(s)) return info;
        return null;
    }

    /// <summary>The quantization of a catalog entry, the default when nothing shows.</summary>
    /// <summary>The default penalty per label (Weights:Quantization overrides single entries).</summary>
    public static IReadOnlyDictionary<string, double> DefaultPenalties()
    {
        var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, i) in Table) d.TryAdd(i.Label, i.Penalty);
        d.TryAdd(Default.Label.TrimEnd('?') + "?", Default.Penalty);
        d.TryAdd(FullPrecision.Label, FullPrecision.Penalty);
        return d;
    }

    /// <summary>An unquantized entry of a full-precision backend (vLLM, transformers, SGLang load the safetensors as
    /// published): BF16, 2 bytes per weight - not the GGUF default (bug found in the round-6 review: a ':vllm' entry
    /// was sized and timed as a Q4 file).</summary>
    public static readonly QuantInfo FullPrecision = new("BF16?", 0.0, 2.0);

    public static QuantInfo Of(GalleryModel m, IReadOnlyDictionary<string, double>? penalties = null)
    {
        var own = Detect(m.Name, m.Files) ?? (ModelReading.FullPrecisionBackend(m.Name) ? FullPrecision : Default);
        if (penalties is not null && penalties.TryGetValue(own.Label, out var p)) own = own with { Penalty = p };
        // a reference table may rate a file as a better type when an independent measurement shows it (whichllm quant_quality)
        if (m.RatedQuant is { } rated && Detect(rated) is { } better && better.Penalty < own.Penalty)
            return own with { Label = $"{own.Label} (rated as {better.Label})", Penalty = better.Penalty };
        return own;
    }
}
