using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>One GPU as the host reads it: memory in MB, the card's name and bandwidth when known.</summary>
public sealed record GpuReading(double MemTotalMb, double MemUsedMb = 0, string Name = "", double? BandwidthGbs = null)
{
    /// <summary>The card's dense FP16 tensor TFLOPS when the host knows it (else the data-sheet table, ADR 0017).</summary>
    public double? Tflops { get; init; }
}

/// <summary>The part of a LocalAI model config the memory accounting needs.</summary>
public sealed record ModelConfig(string Backend = "", double? GpuMemoryUtilization = null, int? ContextSize = null,
                                 IReadOnlyList<string>? FailoverTargets = null, double? KvBytes = null);

/// <summary>Where the main model may sit (ADR 0016): `Auto` GPU and, by the memory rules, RAM; `Gpu` fully on the GPU;
/// `Ram` in RAM only, the GPU left free (the fallback then sits in RAM too).</summary>
public enum PlacementMode { Auto, Gpu, Ram }

/// <summary>The most memory the models may take (null = all the machine has); a limit above the machine is clamped.</summary>
public sealed record ResourceLimits(double? GpuGb = null, double? RamGb = null)
{
    public static readonly ResourceLimits None = new();
}

/// <summary>The RAM bandwidth every RAM/CPU speed estimate uses (ADR 0016): the bandwidth actually achievable, and
/// where it comes from - `measured`, `computed` from the DIMMs and the CPU, or `assumed` (the default).</summary>
public sealed record RamBandwidth(double Gbs, string Source)
{
    /// <summary>The share of the peak a decode's streaming read reaches (STREAM-like; desktop DDR4/DDR5 0.7-0.8, servers less).</summary>
    public const double DefaultReadEfficiency = 0.7;

    /// <summary>A measured value wins; else min(MT/s x 8 bytes x populated channels, the CPU's memory-controller limit) x
    /// the read efficiency; else the default, marked assumed.</summary>
    public static RamBandwidth Of(double? measuredGbs, double? mtS, int? channels, double? cpuMaxGbs, double efficiency = DefaultReadEfficiency)
    {
        if (measuredGbs is > 0) return new(Math.Round(measuredGbs.Value, 1), "measured");
        if (mtS is > 0 && channels is > 0)
        {
            var peak = mtS.Value * 8 * channels.Value / 1000;                 // GB/s of the populated channels
            if (cpuMaxGbs is > 0) peak = Math.Min(peak, cpuMaxGbs.Value);    // the controller / fabric limit (e.g. CCDs on Ryzen/EPYC)
            return new(Math.Round(peak * efficiency, 1), "computed");
        }
        return new(MachineTier.DefaultRamBw, "assumed");
    }
}

/// <summary>Where a model sits: GB on the GPU and GB in RAM (weights, KV cache and buffers that did not fit the GPU).
/// `RamOverheadGb` is the host RAM the backend process takes besides that (ADR 0016), with its source.</summary>
public sealed record Placement(double GpuGb, double RamGb)
{
    public double RamOverheadGb { get; init; }
    public string RamOverheadSource { get; init; } = BackendRam.Assumed;
    /// <summary>All the host RAM the model takes: the part in RAM plus the backend's overhead.</summary>
    public double RamTotalGb => Math.Round(RamGb + RamOverheadGb, 1, MidpointRounding.ToEven);
}

/// <summary>The host RAM a backend process takes besides the model's part in RAM (ADR 0016): anonymous memory and shared
/// memory of the process (never the page cache, which the kernel reclaims). Defaults per backend kind:
/// llama.cpp 1 GB (the server process, tokenizer, host-side buffers; a projector counts with the weights); vLLM 30 GB,
/// the measured reference of 25.12.2026 (qwen4-35b-a3b-fp8 on an RTX PRO 6000, gpu_memory_utilization 0.55,
/// max_num_seqs 256, 262k context, prefix caching, MTP: EngineCore anon 25.2 GB + shmem 5.4 GB); transformers 4 GB
/// (PyTorch, CUDA context, the loader's host copies; assumed). A configured value (`Hardware:BackendRamOverheadGb`)
/// replaces a default, a value the host measured replaces both.</summary>
public static class BackendRam
{
    public const string LlamaCpp = "llama-cpp", Vllm = "vllm", Transformers = "transformers";
    public const string Measured = "measured", Configured = "configured", Reference = "measured_reference", Assumed = "assumed";

    public static readonly IReadOnlyDictionary<string, RamOverhead> Defaults = new Dictionary<string, RamOverhead>
    {
        [LlamaCpp] = new(1.0, Assumed),
        [Vllm] = new(30.0, Reference),
        [Transformers] = new(4.0, Assumed),
    };

    /// <summary>The backend kind of a catalog entry: its config's backend, else its name.</summary>
    public static string KindOf(GalleryModel m, string? backend)
    {
        if (ModelReading.Vllm(m, backend)) return Vllm;
        return (backend ?? "").Contains("transformers", StringComparison.OrdinalIgnoreCase)
               || (m.Name ?? "").Contains("transformers", StringComparison.OrdinalIgnoreCase) ? Transformers : LlamaCpp;
    }

    /// <summary>The table in force: the defaults, the configured values over them, the measured ones over both.</summary>
    public static IReadOnlyDictionary<string, RamOverhead> Table(IReadOnlyDictionary<string, double>? configured, IReadOnlyDictionary<string, double>? measured)
    {
        var t = Defaults.ToDictionary(k => k.Key, k => k.Value);
        foreach (var (k, v) in configured ?? new Dictionary<string, double>()) t[k] = new(v, Configured);
        foreach (var (k, v) in measured ?? new Dictionary<string, double>()) t[k] = new(v, Measured);
        return t;
    }
}

/// <summary>The host RAM overhead of a backend in GB and where the figure comes from.</summary>
public sealed record RamOverhead(double Gb, string Source);

/// <summary>The memory the language models may use on this machine.</summary>
public sealed record MachineTier(int Gpus, double VramGb, double VramOtherGb, double? RamGb, double RamOtherGb, double RamUseGb,
                                 double Headroom, double VramHeldGb, double? GpuBwGbs, double? RamBwGbs = null)
{
    public const double GpuUse = 0.85;       // a model may take 85 % of the GPU memory (backend, context, OS need room)
    public const double DefaultGpuBw = 900;   // GB/s when the card's is unknown
    public const double DefaultRamBw = 180;   // GB/s, a server's multi-channel RAM as measured in practice

    /// <summary>GPU memory and the RAM the models may use. What other processes hold counts against it: the GPU memory
    /// in use minus what the models being chosen hold now (`vramHeldGb`), and the RAM in use (`ramUsedGb`).</summary>
    public static MachineTier From(IReadOnlyList<GpuReading> gpus, double? ramGb, double headroom = 0.8, double ramUsedGb = 0, double vramHeldGb = 0, double? ramBwGbs = null)
    {
        var vram = gpus.Sum(g => g.MemTotalMb) / 1024;
        var used = gpus.Sum(g => g.MemUsedMb) / 1024;
        var other = Math.Max(0, used - vramHeldGb);
        var ramUse = Math.Max(0, (ramGb ?? 0) * headroom - ramUsedGb);
        var bws = gpus.Select(g => g.BandwidthGbs ?? GpuBandwidth.Lookup(g.Name)).Where(b => b is > 0).Select(b => b!.Value).ToList();
        var fl = gpus.Select(g => g.Tflops ?? GpuCompute.Lookup(g.Name)).ToList();
        return new(gpus.Count, R1(vram), R1(other), ramGb, R1(ramUsedGb), R1(ramUse), headroom, R1(Math.Min(vramHeldGb, used)),
                   bws.Count > 0 ? bws.Min() : null, ramBwGbs is > 0 ? ramBwGbs : null)
               { GpuTflops = fl.Count > 0 && fl.All(f => f is > 0) ? fl.Min() : null };
    }

    /// <summary>The slowest GPU's dense FP16 tensor TFLOPS (null when any card's is unknown): the compute bound of a
    /// batched decode (ADR 0017).</summary>
    public double? GpuTflops { get; init; }

    /// <summary>Where `RamBwGbs` comes from: measured, computed or assumed (no value: the default, assumed).</summary>
    public string RamBwSource { get; init; } = "measured";

    /// <summary>The RAM bandwidth the speed estimates use and its source.</summary>
    public RamBandwidth RamBandwidth => RamBwGbs is > 0 ? new(RamBwGbs.Value, RamBwSource) : new(DefaultRamBw, "assumed");

    /// <summary>The host RAM overhead per backend kind (ADR 0016); null = the defaults.</summary>
    public IReadOnlyDictionary<string, RamOverhead>? RamOverheads { get; init; }

    /// <summary>The host RAM the backend of this entry takes besides the model's part in RAM.</summary>
    public RamOverhead RamOverheadFor(GalleryModel m, ModelConfig? cfg)
    {
        var kind = BackendRam.KindOf(m, cfg?.Backend);
        return (RamOverheads ?? BackendRam.Defaults).TryGetValue(kind, out var o) ? o : BackendRam.Defaults[kind];
    }

    /// <summary>This machine with `gb` of its RAM taken by a backend's overhead.</summary>
    public MachineTier LessRam(double gb) => gb <= 0 ? this : this with { RamUseGb = R1(Math.Max(0, RamUseGb - gb)) };

    /// <summary>A resource limit on the GPU memory the models may take (null = no limit).</summary>
    public double? GpuCapGb { get; init; }

    /// <summary>The GPU memory the language models may take: GpuUse of it minus what other processes hold, at most the
    /// resource limit.</summary>
    public double GpuFree => Gpus > 0 ? Math.Min(Math.Max(0, VramGb * GpuUse - VramOtherGb), GpuCapGb ?? double.MaxValue) : 0;

    /// <summary>This machine within resource limits (ADR 0016): every budget - main, fallback, placement, speed - then
    /// sees at most `GpuGb` of GPU memory and `RamGb` of RAM; a limit above the machine changes nothing.</summary>
    public MachineTier Within(ResourceLimits? l)
    {
        if (l is null) return this;
        var t = this;
        if (l.GpuGb is { } g && Gpus > 0) t = t with { GpuCapGb = Math.Min(g, GpuCapGb ?? double.MaxValue) };
        if (l.RamGb is { } r) t = t with { RamUseGb = R1(Math.Min(r, RamUseGb)) };
        return t;
    }

    /// <summary>The machine the main model is chosen for: with `Ram` a machine without GPU (the RAM's bandwidth).</summary>
    public MachineTier For(PlacementMode p)
        => p == PlacementMode.Ram ? this with { Gpus = 0, VramGb = 0, VramOtherGb = 0, VramHeldGb = 0, GpuBwGbs = null, GpuCapGb = null, GpuTflops = null } : this;

    static double R1(double v) => Math.Round(v, 1, MidpointRounding.ToEven);
}

/// <summary>Memory bandwidth from the makers' data sheets (GB/s), first match wins.</summary>
public static class GpuBandwidth
{
    static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    static readonly IReadOnlyList<(Regex Pattern, double Gbs)> Table =
    [
        (R(@"RTX PRO 6000 Blackwell"), 1792), (R(@"RTX 5090"), 1792), (R(@"RTX 5080"), 960), (R(@"RTX 5070 Ti"), 896), (R(@"RTX 5070"), 672), (R(@"RTX 5060 Ti"), 448), (R(@"RTX 5060"), 448),
        (R(@"RTX 4090"), 1008), (R(@"RTX 4080 SUPER"), 736), (R(@"RTX 4080"), 717), (R(@"RTX 4070 Ti SUPER"), 672), (R(@"RTX 4070"), 504),
        (R(@"RTX 4060 Ti"), 288), (R(@"RTX 4060"), 272),
        (R(@"RTX PRO 4500 Blackwell"), 896), (R(@"RTX 3090"), 936), (R(@"RTX 3080 Ti"), 912), (R(@"RTX 3080"), 760), (R(@"RTX 3070"), 448), (R(@"RTX 3060 Ti"), 448), (R(@"RTX 3060"), 360), (R(@"RTX 6000 Ada"), 960), (R(@"L40S?\b"), 864), (R(@"L4\b"), 300), (R(@"A6000"), 768), (R(@"A40\b"), 696),
        (R(@"GB300|B300"), 8000), (R(@"GB200|B200"), 8000), (R(@"H200"), 4800), (R(@"GH200"), 4000), (R(@"H100.*(PCIe|NVL)"), 2000), (R(@"H100"), 3350),
        (R(@"A100.*80"), 2039), (R(@"A100"), 1555), (R(@"V100"), 900), (R(@"GB10\b"), 273),
        (R(@"MI355X?"), 8000), (R(@"MI325X"), 6000), (R(@"MI300X"), 5300), (R(@"MI300A"), 5300), (R(@"MI250X?"), 3277), (R(@"MI210"), 1638), (R(@"MI100"), 1229),
        (R(@"RX 7900 XTX"), 960), (R(@"RX 7900 XT\b"), 800), (R(@"W7900"), 864), (R(@"Max\+? ?395|Strix Halo"), 256),
    ];

    public static double? Lookup(string? name)
    {
        foreach (var (p, g) in Table) if (p.IsMatch(name ?? "")) return g;
        return null;
    }
}

/// <summary>How well a model fits the memory it may use (step 3, ADR 0002): need / budget up to 60 % roomy, up to
/// 85 % good, up to 98 % tight, above that too tight (no candidate).</summary>
public static class FitBand
{
    public const string Roomy = "roomy", Good = "good", Tight = "tight", TooTight = "too_tight";
    public const double RoomyMax = 0.60, GoodMax = 0.85, TightMax = 0.98;

    public static string Of(double needGb, double budgetGb)
    {
        if (budgetGb <= 0) return TooTight;
        var r = needGb / budgetGb;
        return r <= RoomyMax ? Roomy : r <= GoodMax ? Good : r <= TightMax ? Tight : TooTight;
    }
}

/// <summary>The speed estimate's confidence (step 4, ADR 0002): measured on this machine, calibrated by own
/// measurements of other models, or estimated from the bandwidth alone.</summary>
public static class SpeedConfidence
{
    public const string MeasuredLocal = "measured_local", Calibrated = "calibrated", Estimated = "estimated";
    /// <summary>The architecture does not tell the active parameters: no number, never a speed advantage (ADR 0013).</summary>
    public const string Unknown = "unknown";
}

/// <summary>Memory and speed of a model on this machine (steps 3 and 4 of the pipeline, ADR 0002).</summary>
public static class Memory
{
    public const int DefaultContext = 32768;
    public const double VllmUtil = 0.9;        // vLLM's own default gpu_memory_utilization
    public const double OverheadGb = 0.5;      // compute buffers and the runtime next to weights and KV cache
    /// <summary>KV cache when the architecture is unknown: 3.5 MB per billion active parameters per 1k tokens.</summary>
    public const double KvMbPerBPer1K = 3.5;
    /// <summary>KV cache when neither architecture nor parameters are known: 0.1 GB per 1k tokens.</summary>
    public const double KvGbPer1KUnknown = 0.1;
    public const double KvBytesF16 = 2, KvBytesQ8 = 1;
    public const string KvF16 = "f16", KvQ8 = "q8_0";
    /// <summary>The fallback serves an agent (routed coding tasks): at least 64k, or the workload's context.</summary>
    public const int FallbackMinContext = 65536;

    static double R1(double v) => Math.Round(v, 1, MidpointRounding.ToEven);

    /// <summary>The context the fallback is loaded with: max(64k, base + turns x tokens per turn).</summary>
    public static int FallbackContext(int baseTokens = 16384, int turns = 20, int tokensPerTurn = 2048)
        => Math.Max(FallbackMinContext, baseTokens + turns * tokensPerTurn);

    /// <summary>The KV cache of `ctx` tokens in GB: from the architecture 2 x layers x kv_heads x head_dim x ctx x bytes
    /// (the sliding-window layers hold at most the window), else 3.5 MB per B active parameters per 1k tokens, else
    /// 0.1 GB per 1k tokens. `kvBytes` 2 = f16, 1 = q8 KV cache, 0.5 = q4 KV cache.</summary>
    public static double KvGb(int ctx, ModelArchitecture? arch = null, double? activeB = null, double kvBytes = KvBytesF16)
    {
        if (arch is { Layers: > 0, KvHeads: > 0, HeadDim: > 0 })
        {
            var share = Math.Clamp(arch.SlidingShare, 0, 1);
            var slidingCtx = arch.SlidingWindow is > 0 ? Math.Min(ctx, arch.SlidingWindow.Value) : ctx;
            var tokens = (1 - share) * ctx + share * slidingCtx;
            return R1(2.0 * arch.Layers * arch.KvHeads * arch.HeadDim * tokens * kvBytes / Math.Pow(1024, 3));
        }
        if (activeB is > 0) return R1(KvMbPerBPer1K * activeB.Value * ctx / 1024 / 1024 * kvBytes / KvBytesF16);
        return R1(ctx / 1024.0 * KvGbPer1KUnknown * kvBytes / KvBytesF16);
    }

    /// <summary>The weights in GB: the catalog's size field, the card's download size (both cover every file), else the
    /// parameters at the quantization's bytes per weight - all experts of a MoE are resident - plus a vision/audio
    /// projector and an MTP/draft file the entry ships (ADR 0013).</summary>
    public static double? WeightsGb(GalleryModel m)
    {
        var gb = ModelReading.SizeBytes(m) ?? ModelReading.SizeDescription(m);
        if (gb is null)
        {
            var b = ModelReading.SizeParams(m.Name, m.Description);
            gb = b is { } p ? R1(p * Quantization.Of(m).BytesPerParam) : null;
            if (gb is { } w)
                gb = R1(w + (Shapes.HasProjector(m) ? Shapes.ProjectorGb : 0) + (Shapes.HasDraft(m) ? w * Shapes.DraftShare : 0));
        }
        return gb;
    }

    /// <summary>The parameters the KV estimate uses: the active ones of a MoE, else all.</summary>
    public static double? ActiveOrTotal(GalleryModel m)
    {
        var p = ModelReading.SizeParams(m.Name, m.Description);
        return ModelReading.ActiveOf(m, p) ?? p;
    }

    /// <summary>The context a model is loaded with: the config's, the catalog config's, else 32k - or less when the card
    /// says the model supports less. A card's larger maximum (128k, 1M) is no load setting: LocalAI loads the config's
    /// context, so the memory need is never computed for the card's maximum (scenario comparison, ADR 0009).</summary>
    public static int ContextOf(GalleryModel m, ModelConfig? cfg)
        => cfg?.ContextSize ?? m.ConfigContext ?? Math.Min(ModelReading.ContextLength(m) ?? DefaultContext, DefaultContext);

    /// <summary>The memory a model needs: a vLLM model its gpu_memory_utilization share of the GPU memory, any other the
    /// weights plus the KV cache of its context plus the overhead; null when nothing tells.</summary>
    public static double? Footprint(GalleryModel m, ModelConfig? cfg = null, MachineTier? t = null, int? context = null)
    {
        cfg ??= new ModelConfig();
        if (cfg.Backend.Contains("vllm", StringComparison.OrdinalIgnoreCase) && t is { Gpus: > 0 })
            return R1((cfg.GpuMemoryUtilization ?? VllmUtil) * t.VramGb);
        var gb = WeightsGb(m);
        if (gb is null) return null;
        var ctx = context ?? ContextOf(m, cfg);
        return R1(gb.Value + KvGb(ctx, m.Architecture, ActiveOrTotal(m), cfg.KvBytes ?? KvBytesF16) + OverheadGb);
    }

    /// <summary>The memory a main model may use: the GPU memory the models may take, else the RAM.</summary>
    public static double MainBudget(MachineTier t) => t.Gpus > 0 ? t.GpuFree : t.RamUseGb;

    /// <summary>(need, fits): against the main budget; fits up to the tight band. Unknown size fits (the runtime's own
    /// size check decides at install).</summary>
    public static (double? Gb, bool Fits) Fit(GalleryModel m, MachineTier t, ModelConfig? cfg = null)
    {
        var gb = Footprint(m, cfg, t);
        if (gb is null) return (null, true);
        return (gb, FitBand.Of(gb.Value, MainBudget(t)) != FitBand.TooTight);
    }

    /// <summary>How a main model fits (ADR 0016): the need in GB, whether it fits, where it sits, the context and KV
    /// cache it loads with, whether those had to be reduced, and whether it spills into RAM on a GPU machine.</summary>
    public sealed record MainFitResult(double? Gb, bool Fits, Placement? Placement, int? Context, string KvCache, bool Reduced, bool Spills, double BudgetGb);

    /// <summary>The main model's fit, in this order: on the GPU (on a CPU machine in RAM) as configured; there with a
    /// q8_0 KV cache, then with half the context and so on down to `minContext` (a tight model keeps its quality
    /// rather than losing to a weaker one); then - on a GPU machine, when `mayUseRam` - spread over the GPU and the RAM
    /// with the configured context (the speed gate decides whether that is fast enough). Unknown size fits (the
    /// runtime's own check decides at install).</summary>
    public static MainFitResult MainFit(GalleryModel m, MachineTier t, ModelConfig? cfg = null, bool mayUseRam = true, int minContext = 8192, bool kvQ8 = true)
    {
        cfg ??= new ModelConfig();
        // the backend's own host RAM comes first (ADR 0016): it never fits a machine whose usable RAM is smaller, and the
        // rest of the RAM budget is what the model's part in RAM may take
        var oh = t.RamOverheadFor(m, cfg);
        var r = MainFitWithin(m, t.LessRam(oh.Gb), cfg, mayUseRam, minContext, kvQ8);
        if (oh.Gb > t.RamUseGb + 1e-9) return r with { Fits = false, Placement = null, Spills = false };
        return r.Placement is null ? r : r with { Placement = r.Placement with { RamOverheadGb = oh.Gb, RamOverheadSource = oh.Source } };
    }

    static MainFitResult MainFitWithin(GalleryModel m, MachineTier t, ModelConfig cfg, bool mayUseRam, int minContext, bool kvQ8)
    {
        var gpuOnly = MainBudget(t);
        var full = Footprint(m, cfg, t);
        var ctx0 = ContextOf(m, cfg);
        var kv0 = cfg.KvBytes is { } kb && kb <= KvBytesQ8 ? KvQ8 : KvF16;
        if (full is null) return new(null, true, null, null, kv0, false, false, gpuOnly);
        if (FitBand.Of(full.Value, gpuOnly) != FitBand.TooTight)
            return new(full, true, Place(full, t), ctx0, kv0, false, false, gpuOnly);
        var vllm = ModelReading.Vllm(m, cfg.Backend);
        if (!vllm)
        {
            var tries = new List<(int Ctx, double Kv)>();
            if (kvQ8 && kv0 == KvF16) tries.Add((ctx0, KvBytesQ8));
            for (var c = ctx0 / 2; c >= minContext; c /= 2) tries.Add((c, kvQ8 ? KvBytesQ8 : cfg.KvBytes ?? KvBytesF16));
            foreach (var (c, kv) in tries)
                if (Footprint(m, cfg with { KvBytes = kv }, t, c) is { } gb && FitBand.Of(gb, gpuOnly) != FitBand.TooTight)
                    return new(gb, true, Place(gb, t), c, kv <= KvBytesQ8 ? KvQ8 : KvF16, true, false, gpuOnly);
        }
        if (mayUseRam && t.Gpus > 0 && !vllm)
        {
            var both = R1(t.GpuFree + t.RamUseGb);
            if (FitBand.Of(full.Value, both) != FitBand.TooTight)
                return new(full, true, Place(full, t), ctx0, kv0, false, true, both);
        }
        return new(full, false, null, ctx0, kv0, false, false, gpuOnly);
    }

    /// <summary>The parallel requests whose KV cache fits a main model loaded as `fit` says (ADR 0017): each request
    /// holds the KV cache of the loaded context. llama.cpp and the like: one cache is in the footprint, more fit into the
    /// room the tight band of the budget leaves. vLLM: its share of the GPU minus the weights and buffers is the KV pool.
    /// Null when the size or, for vLLM, the weights are unknown.</summary>
    public static int? Slots(GalleryModel m, ModelConfig? cfg, MainFitResult fit, double? activeB)
    {
        if (fit.Gb is not { } gb) return null;
        var kvBytes = fit.KvCache == KvQ8 ? KvBytesQ8 : cfg?.KvBytes ?? KvBytesF16;
        var perSeq = KvGb(fit.Context ?? ContextOf(m, cfg), m.Architecture, activeB, kvBytes);
        if (ModelReading.Vllm(m, cfg?.Backend))
        {
            if (WeightsGb(m) is not { } w || perSeq <= 0) return null;
            return Math.Clamp((int)Math.Floor(Math.Max(0, gb - w - OverheadGb) / perSeq + 1e-9), 1, Throughput.MaxConcurrencyCap);
        }
        return Throughput.MaxConcurrency(fit.BudgetGb * FitBand.TightMax - gb, perSeq);
    }

    /// <summary>Load settings that give a main model room for `n` parallel requests (ADR 0017), the way tight memory is
    /// handled (ADR 0016): the q8_0 KV cache, then half the context and so on down to `minContext` - a smaller context per
    /// request buys more requests at once. Null when none reaches `n` (or the model is sized by vLLM's share).</summary>
    public static MainFitResult? SlotFit(GalleryModel m, MachineTier t, ModelConfig? cfg, MainFitResult fit, int n, double? activeB, int minContext = 8192, bool kvQ8 = true)
    {
        cfg ??= new ModelConfig();
        if (fit.Placement is null || fit.Gb is null || ModelReading.Vllm(m, cfg.Backend)) return null;
        var ctx0 = fit.Context ?? ContextOf(m, cfg);
        var kv0 = fit.KvCache == KvQ8 ? KvBytesQ8 : cfg.KvBytes ?? KvBytesF16;
        var tries = new List<(int Ctx, double Kv)>();
        if (kvQ8 && kv0 > KvBytesQ8) tries.Add((ctx0, KvBytesQ8));
        for (var c = ctx0 / 2; c >= minContext; c /= 2) tries.Add((c, kvQ8 ? Math.Min(kv0, KvBytesQ8) : kv0));
        foreach (var (c, kv) in tries)
        {
            if (Footprint(m, cfg with { KvBytes = kv }, t, c) is not { } gb || FitBand.Of(gb, fit.BudgetGb) == FitBand.TooTight) continue;
            var pl = Place(gb, t)! with { RamOverheadGb = fit.Placement.RamOverheadGb, RamOverheadSource = fit.Placement.RamOverheadSource };
            var r = new MainFitResult(gb, true, pl, c, kv <= KvBytesQ8 ? KvQ8 : KvF16, true, fit.Spills, fit.BudgetGb);
            if (Slots(m, cfg with { KvBytes = kv }, r, activeB) >= n) return r;
        }
        return null;
    }

    /// <summary>The memory the fallback may take next to the main model: the GPU memory the main model leaves plus the
    /// RAM it leaves (operator decision 25.12.2026); on a CPU machine the RAM the main model leaves. Without a main model
    /// (`mainGb` 0) the whole GPU and RAM: what a fallback may take when it unloads the main model (ADR 0016).</summary>
    public static double FallbackBudget(MachineTier t, double mainGb = 0, double mainRamGb = 0)
    {
        if (t.Gpus > 0) return R1(Math.Max(0, t.GpuFree - mainGb) + Math.Max(0, t.RamUseGb - mainRamGb));
        return R1(Math.Max(0, t.RamUseGb - mainGb));
    }

    /// <summary>Where a model of `gb` GB sits next to the main model (`mainGb` on the GPU).</summary>
    public static Placement? Place(double? gb, MachineTier t, double mainGb = 0)
    {
        if (gb is null) return null;
        var free = t.Gpus > 0 ? Math.Max(0, t.GpuFree - mainGb) : 0;
        var g = R1(Math.Min(gb.Value, free));
        return new Placement(g, R1(Math.Max(0, gb.Value - g)));
    }

    // speed (step 4, ADR 0013): a token reads the active weights once (a MoE: the routed experts it picks plus the shared
    // experts, attention and embeddings) and the KV cache filled so far: bytes / (0.96 x bandwidth) + 2.4 ms; from RAM a
    // MoE expert reads 0.43 of the RAM bandwidth, whole dense layers 0.30; a GPU/CPU split adds 3 ms per token, every
    // further GPU of a layer split 0.5 ms, every MoE layer 0.05 ms of routing work
    public const double GpuEfficiency = 0.96, RamExpertShare = 0.43, RamLayerShare = 0.30;
    public const double TokenOverheadMs = 2.4, SplitOverheadMs = 3.0, GpuHopMs = 0.5, MoeRoutingMs = 0.05;
    public const double MinTokS = 5, SoftTokS = 8;
    /// <summary>The KV cache a token reads in a working chat: the cache of this many tokens.</summary>
    public const int KvReadContext = 4096;

    /// <summary>Single-stream decode efficiency of a backend against llama.cpp (1.0): plain transformers reads the
    /// weights about half as fast; unknown backends count as llama.cpp.</summary>
    public static double BackendFactor(string? backend)
        => (backend ?? "").Contains("transformers", StringComparison.OrdinalIgnoreCase) ? 0.5 : 1.0;

    /// <summary>Decode speed in tokens/s of a dense model with `activeB` active parameters (kept for callers that know
    /// only the count); null when unknown.</summary>
    public static double? TokensPerSecond(double? activeB, Placement? pl, MachineTier? t, bool moe = false, double bytesPerParam = ModelReading.BytesPerParam)
        => activeB is > 0
            ? TokensPerSecond(new ModelShape(moe ? ArchitectureKind.Moe : ArchitectureKind.Dense, [], activeB, activeB, null, null, 0, "count"), pl, t, bytesPerParam)
            : null;

    /// <summary>Decode speed in tokens/s from the model's shape (ADR 0013); null when the active parameters are unknown -
    /// an unknown architecture gets no made-up number. `kvReadGb` is the KV cache a token reads (0 for a short prompt).
    /// A MoE whose experts do not all fit the GPU keeps routed experts in RAM first (llama.cpp --n-cpu-moe): per token
    /// only the picked experts' share of them is read from RAM.</summary>
    public static double? TokensPerSecond(ModelShape s, Placement? pl, MachineTier? t, double bytesPerParam = ModelReading.BytesPerParam,
                                          double kvReadGb = 0, string? backend = null)
    {
        if (!s.SpeedKnown || pl is null) return null;
        var total = pl.GpuGb + pl.RamGb;
        var share = total > 0 ? pl.RamGb / total : 1.0;
        var activeGb = s.ActiveB!.Value * bytesPerParam;
        var gpuBw = (t?.GpuBwGbs ?? MachineTier.DefaultGpuBw) * GpuEfficiency;
        var ramBw = t?.RamBwGbs ?? MachineTier.DefaultRamBw;
        double gpuRead, expertRam = 0, layerRam;
        if (s.IsMoe && pl.GpuGb <= 0) { expertRam = activeGb; layerRam = 0; }    // CPU only: the MoE rule of ADR 0002
        else if (s.IsMoe && s.RoutedTotalB is > 0 && s.RoutedActiveB is { } ra && pl.RamGb > 0)
        {
            var routedGb = s.RoutedTotalB.Value * bytesPerParam;
            var inRam = Math.Min(1.0, pl.RamGb / routedGb);
            expertRam = ra * bytesPerParam * inRam;
            // what RAM holds beyond the routed experts is the rest of the model (attention, shared experts, embeddings)
            var spill = pl.RamGb > routedGb ? Math.Min(1.0, (pl.RamGb - routedGb) / Math.Max(1e-9, total - routedGb)) : 0;
            layerRam = Math.Max(0, activeGb - ra * bytesPerParam) * spill;
        }
        else if (s.IsMoe) { expertRam = activeGb * share; layerRam = 0; }
        else layerRam = activeGb * share;
        gpuRead = Math.Max(0, activeGb - expertRam - layerRam) + kvReadGb * (1 - share);
        var ms = gpuRead / gpuBw * 1000 + expertRam / (ramBw * RamExpertShare) * 1000 + (layerRam + kvReadGb * share) / (ramBw * RamLayerShare) * 1000
                 + TokenOverheadMs + (share > 0 && share < 1 ? SplitOverheadMs : 0) + GpuHopMs * Math.Max(0, GpusUsed(pl, t) - 1)
                 + MoeRoutingMs * (s.IsMoe ? s.MoeLayers : 0);
        return R1(1000 / ms * BackendFactor(backend));
    }

    /// <summary>The GPUs a layer split spreads `pl` over: its GPU part over the usable memory per card.</summary>
    public static int GpusUsed(Placement pl, MachineTier? t)
    {
        if (t is not { Gpus: > 1 } || pl.GpuGb <= 0) return t is { Gpus: > 0 } && pl.GpuGb > 0 ? 1 : 0;
        var per = t.VramGb / t.Gpus * MachineTier.GpuUse;
        return per > 0 ? Math.Clamp((int)Math.Ceiling(pl.GpuGb / per - 1e-9), 1, t.Gpus) : 1;
    }

    /// <summary>The calibration ratio from own measurements: the median of measured / estimated over the models that
    /// have both, clamped to 0.3-3; null without measurements.</summary>
    public static double? CalibrationRatio(IEnumerable<(double Measured, double Estimated)> pairs)
    {
        var r = pairs.Where(p => p.Measured > 0 && p.Estimated > 0).Select(p => p.Measured / p.Estimated).OrderBy(x => x).ToList();
        if (r.Count == 0) return null;
        var med = r.Count % 2 == 1 ? r[r.Count / 2] : (r[r.Count / 2 - 1] + r[r.Count / 2]) / 2;
        return Math.Clamp(Math.Round(med, 3, MidpointRounding.ToEven), 0.3, 3.0);
    }

    /// <summary>The speed a candidate is judged by and its confidence: measured here > calibrated estimate > estimate.</summary>
    public static (double? TokS, string Confidence) JudgedSpeed(double? estimate, double? measured, double? ratio)
    {
        if (measured is > 0) return (R1(measured.Value), SpeedConfidence.MeasuredLocal);
        if (estimate is null) return (null, SpeedConfidence.Unknown);
        if (ratio is { } r) return (R1(estimate.Value * r), SpeedConfidence.Calibrated);
        return (estimate, SpeedConfidence.Estimated);
    }

    /// <summary>The soft speed term below 8 tok/s: quality x sqrt(tps / 8).</summary>
    public static double SpeedFactor(double? tokS, double soft = SoftTokS) => tokS is { } s && s < soft && soft > 0 ? Math.Sqrt(Math.Max(0, s) / soft) : 1.0;

    /// <summary>True when the new main model plus the fallback's GPU part do not fit next to the old main model: the
    /// switch unloads the old one first (operator decision 25.12.2026).</summary>
    public static bool SwitchPauses(MachineTier t, double? mainGpuGb, double? fbGpuGb)
    {
        if (t.Gpus == 0) return false;
        var room = Math.Max(0, t.GpuFree - t.VramHeldGb);
        return (mainGpuGb ?? 0) + (fbGpuGb ?? 0) > room + 0.05;
    }

    public const int LoadBaseSeconds = 30;
    public const double LoadGbPerSecond = 0.5;

    /// <summary>The expected time to load models of these sizes, for the progress display.</summary>
    public static int ExpectedLoadSeconds(params double?[] sizesGb)
        => (int)(LoadBaseSeconds * sizesGb.Count(g => g is not null) + sizesGb.Sum(g => g ?? 0) / LoadGbPerSecond);
}

/// <summary>One row of the page's memory graphic: capacity, what the models may use, the main and the
/// fallback model's parts, what other processes hold and what is left.</summary>
public sealed record MemoryRow(string Memory, double CapacityGb, double UsableGb, double MainGb, double FallbackGb, double OtherGb, double FreeGb);

/// <summary>Bug 25.12.2026: the page subtracted the RAM other processes hold twice (it is already out of RamUseGb) and
/// showed "free 0.0 GB" with room left; the free figure is computed here once.</summary>
public static class MemoryGraphic
{
    static double R1(double v) => Math.Round(v, 1, MidpointRounding.ToEven);

    public static IReadOnlyList<MemoryRow> Rows(MachineTier t, Placement? main, Placement? fallback)
    {
        var rows = new List<MemoryRow>();
        if (t.Gpus > 0)
        {
            var usable = t.GpuFree;                          // GpuUse of the card minus what others hold
            double a = main?.GpuGb ?? 0, b = fallback?.GpuGb ?? 0;      // the backends' overhead is host RAM only
            rows.Add(new("gpu", t.VramGb, R1(usable), a, b, t.VramOtherGb, R1(Math.Max(0, usable - a - b))));
        }
        double ra = main?.RamTotalGb ?? 0, rb = fallback?.RamTotalGb ?? 0;
        rows.Add(new("ram", t.RamGb ?? 0, t.RamUseGb, ra, rb, t.RamOtherGb, R1(Math.Max(0, t.RamUseGb - ra - rb))));
        return rows;
    }
}
