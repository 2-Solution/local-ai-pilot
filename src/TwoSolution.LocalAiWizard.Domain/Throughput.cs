using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>The speed of a model under `Concurrency` parallel requests (ADR 0017): the single-stream decode speed, the
/// aggregate throughput, the speed each user sees (throughput / concurrency), the most parallel requests whose KV cache
/// still fits, and how the throughput was found (`Basis`).</summary>
public sealed record LoadSpeed(int Concurrency, double? SingleTokS, double? PerUserTokS, double? ThroughputTokS, int? MaxConcurrency, string Basis)
{
    /// <summary>Concurrency 1: the single stream, nothing else.</summary>
    public const string Single = "single";
    /// <summary>A batched decode step from the shape: the weights (a MoE: the experts the batch touches) read once per
    /// step, every sequence's KV cache, bounded by the GPU's compute.</summary>
    public const string Batched = "batched";
    /// <summary>As batched, but the GPU's compute is the limit.</summary>
    public const string ComputeBound = "compute_bound";
    /// <summary>No batching gain counted (the shape, the GPU's compute or a RAM part unknown/involved): the requests
    /// share the single stream, per user single / concurrency - never a made-up advantage.</summary>
    public const string Sequential = "sequential";
}

/// <summary>Aggregate decode throughput under parallel requests (ADR 0017). Kept simple and documented:
/// <list type="bullet">
/// <item>A decode step of a batch of n sequences reads the weights once - a dense model all its active weights, a MoE
/// its non-routed weights plus the routed experts the batch touches: per MoE layer with E experts and k picks per token,
/// n tokens touch E x (1 - (1 - k/E)^n) distinct experts (uniform routing) - and the KV cache of every sequence.</item>
/// <item>The step time is the single-stream rule of ADR 0013 with these bytes; throughput = n / step time, scaled by the
/// same calibration as the single stream (measured or calibrated single speed / estimate).</item>
/// <item>Compute bound: 2 x active parameters FLOPs per token against the GPU's dense FP16 tensor throughput x
/// `ComputeEfficiency`; the slowest GPU of a layer split counts.</item>
/// <item>The KV cache of Concurrency x context must fit next to the model: the requests beyond `MaxConcurrency` wait,
/// so the throughput is that of MaxConcurrency sequences shared by all.</item>
/// <item>No batching gain is counted when the shape does not tell it (a MoE without experts / picks / routed size, an
/// unknown speed), when the GPU's compute is unknown, or when part of the model sits in RAM (the CPU's compute is not
/// known): per user single / concurrency.</item>
/// </list></summary>
public static class Throughput
{
    /// <summary>The share of the GPU's dense FP16 tensor peak a batched decode reaches (small matrices, attention, sync).</summary>
    public const double ComputeEfficiency = 0.4;
    public const int MaxConcurrencyCap = 1024;

    static double R1(double v) => Math.Round(v, 1, MidpointRounding.ToEven);

    /// <summary>Expected distinct experts per MoE layer that `n` tokens touch with `k` picks out of `e` (uniform routing).</summary>
    public static double DistinctExperts(int e, int k, int n)
        => e <= 0 || k <= 0 ? 0 : n <= 1 ? Math.Min(k, e) : e * (1 - Math.Pow(1 - Math.Min(1.0, (double)k / e), n));

    /// <summary>The most parallel requests whose KV cache (`kvPerSeqGb` each) fits: the one the footprint already holds
    /// plus what `roomGb` takes. Null when the KV cache per sequence is unknown.</summary>
    public static int? MaxConcurrency(double roomGb, double kvPerSeqGb)
        => kvPerSeqGb > 0 ? Math.Clamp(1 + (int)Math.Floor(Math.Max(0, roomGb) / kvPerSeqGb + 1e-9), 1, MaxConcurrencyCap) : null;

    /// <summary>The speed under `n` parallel requests. `single` is the judged single-stream speed (measured > calibrated >
    /// estimate), `singleEstimate` the plain estimate it was judged from; `kvReadGb` the KV cache one token reads; `maxConc`
    /// the KV-cache limit (null: not limiting).</summary>
    public static LoadSpeed Under(int n, double? single, double? singleEstimate, ModelShape s, ModelArchitecture? arch, Placement? pl, MachineTier t,
                                  double bytesPerParam, double kvReadGb, string? backend, int? maxConc, double? gpuTflops)
    {
        n = Math.Max(1, n);
        if (n == 1 || single is not > 0) return new(n, single, single, single, maxConc, n == 1 ? LoadSpeed.Single : LoadSpeed.Sequential);
        LoadSpeed Seq() => new(n, single, R1(single.Value / n), single, maxConc, LoadSpeed.Sequential);
        if (!s.SpeedKnown || pl is null || pl.RamGb > 0 || t.Gpus == 0 || gpuTflops is not > 0 || singleEstimate is not > 0) return Seq();
        var batch = Math.Min(n, maxConc ?? n);
        var shape = s;
        if (s.IsMoe)
        {
            if (arch is not { Experts: > 0 and var e, ActiveExperts: > 0 and var k } || s.RoutedTotalB is not > 0 || s.RoutedActiveB is not { } ra) return Seq();
            var touched = s.RoutedTotalB.Value * DistinctExperts(e, k, batch) / e;
            shape = s with { ActiveB = s.ActiveB!.Value - ra + touched, RoutedActiveB = touched };
        }
        var steps = Memory.TokensPerSecond(shape, pl, t, bytesPerParam, kvReadGb * batch, backend);
        if (steps is not > 0) return Seq();
        var memory = batch * steps.Value * (single.Value / singleEstimate.Value);
        var compute = gpuTflops.Value * 1e12 * ComputeEfficiency / (2 * s.ActiveB!.Value * 1e9);
        var tp = Math.Max(single.Value, Math.Min(memory, compute));
        return new(n, single, R1(tp / n), R1(tp), maxConc, compute < memory ? LoadSpeed.ComputeBound : LoadSpeed.Batched);
    }
}

/// <summary>Dense FP16/BF16 tensor throughput in TFLOPS from the makers' data sheets (no sparsity), first match wins;
/// unknown cards get no number (ADR 0017).</summary>
public static class GpuCompute
{
    static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly IReadOnlyList<(Regex Pattern, double Tflops)> Table =
    [
        (R(@"RTX PRO 6000 Blackwell"), 250), (R(@"RTX 5090"), 209), (R(@"RTX 5080"), 113), (R(@"RTX 5070 Ti"), 88), (R(@"RTX 5070"), 62), (R(@"RTX 5060 Ti"), 47), (R(@"RTX 5060"), 38),
        (R(@"RTX 4090"), 165), (R(@"RTX 4080 SUPER"), 104), (R(@"RTX 4080"), 97), (R(@"RTX 4070 Ti SUPER"), 88), (R(@"RTX 4070 Ti"), 80), (R(@"RTX 4070"), 58),
        (R(@"RTX 4060 Ti"), 44), (R(@"RTX 4060"), 30),
        (R(@"RTX PRO 4500 Blackwell"), 165), (R(@"RTX 3090"), 71), (R(@"RTX 3080 Ti"), 68), (R(@"RTX 3080"), 60), (R(@"RTX 3070"), 41), (R(@"RTX 3060 Ti"), 32), (R(@"RTX 3060"), 25),
        (R(@"RTX 6000 Ada"), 182), (R(@"L40S"), 362), (R(@"L40\b"), 181), (R(@"L4\b"), 121), (R(@"A6000"), 155), (R(@"A40\b"), 150),
        (R(@"GB300|B300"), 2250), (R(@"GB200|B200"), 2250), (R(@"H200"), 989), (R(@"GH200"), 989), (R(@"H100.*(PCIe|NVL)"), 756), (R(@"H100"), 989),
        (R(@"A100"), 312), (R(@"V100"), 125),
        (R(@"MI355X?"), 2500), (R(@"MI325X"), 1307), (R(@"MI300X"), 1307), (R(@"MI300A"), 980), (R(@"MI250X?"), 383), (R(@"MI210"), 181), (R(@"MI100"), 184),
        (R(@"RX 7900 XTX"), 123), (R(@"RX 7900 XT\b"), 103), (R(@"W7900"), 122),
    ];

    public static double? Lookup(string? name)
    {
        foreach (var (p, f) in Table) if (p.IsMatch(name ?? "")) return f;
        return null;
    }
}
