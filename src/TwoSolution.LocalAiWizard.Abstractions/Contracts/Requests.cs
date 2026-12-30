namespace TwoSolution.LocalAiWizard.Abstractions.Contracts;

public sealed record SelectionRequest(IReadOnlyList<string>? Selected);

/// <summary>Where the main model may sit (`auto` | `gpu` | `ram`) and the most memory the models may take, per request
/// (ADR 0016); a null field takes the configured default (sections Selection and Resources).</summary>
public sealed record ConstraintsRequest(string? Placement = null, double? GpuGb = null, double? RamGb = null, IReadOnlyList<int>? Gpus = null)
{
    /// <summary>A measured RAM bandwidth in GB/s: wins over everything (section Hardware, ADR 0016).</summary>
    public double? RamBwGbs { get; init; }
    /// <summary>The DIMMs' transfer rate (MT/s) and the populated memory channels: the computed RAM bandwidth.</summary>
    public double? RamMts { get; init; }
    public int? RamChannels { get; init; }
    /// <summary>The CPU's memory-controller limit in GB/s (e.g. the CCD/fabric limit on Ryzen/EPYC).</summary>
    public double? CpuMaxRamBwGbs { get; init; }
    /// <summary>The share of the peak a decode reaches (configuration only; default 0.7).</summary>
    public double? RamReadEfficiency { get; init; }
    /// <summary>A candidate that uses RAM must reach this percentage of the decode speed of the best candidate that needs
    /// less or no RAM (overrides Weights:Ranking:MinSpeedVsLessRamPercent).</summary>
    public double? MinSpeedVsLessRamPercent { get; init; }
    /// <summary>The expected parallel requests (1-1024, ADR 0017): above 1 the main model is judged by the speed each user
    /// sees under that load (overrides Selection:Concurrency and Selection:ConcurrencyByUseCase).</summary>
    public int? Concurrency { get; init; }
    /// <summary>Parallel requests per use case (configuration only); the highest of the selected use cases applies.</summary>
    public IReadOnlyDictionary<string, int>? ConcurrencyByUseCase { get; init; }
    /// <summary>Host RAM per backend kind in GB besides the model's part in RAM (Hardware:BackendRamOverheadGb, ADR 0016).</summary>
    public IReadOnlyDictionary<string, double>? BackendRamOverheadGb { get; init; }
    /// <summary>The configured default (Selection:Concurrency), kept apart from a request's value when merged.</summary>
    public int? DefaultConcurrency { get; init; }
    /// <summary>How many ranked proposals the caller asks for (1-10, ADR 0018): from 2 on, the plan always carries
    /// ranked alternatives for the main model - at least one speed-oriented and one quality-oriented option, each with
    /// its rank and score gap. Null or 1: variants only on a close call (ADR 0016).</summary>
    public int? Proposals { get; init; }

    public bool IsEmpty => Placement is null && GpuGb is null && RamGb is null && Gpus is null && RamBwGbs is null && RamMts is null
                           && RamChannels is null && CpuMaxRamBwGbs is null && MinSpeedVsLessRamPercent is null && Concurrency is null
                           && Proposals is null;
}

/// <summary>POST /apply: a proposal (by its id, made with the same `constraints`) or a model pair.</summary>
public sealed record ApplyRequest(string? Main, string? Fallback, string? Who, string? ProposalId = null, ConstraintsRequest? Constraints = null);

public sealed record WhoRequest(string? Who);

public sealed record RateRequest(string? Model, string? Role, string? Verdict, string? Comment, string? Who);

public sealed record ProbeRequest(string? Model);

/// <summary>An earlier state file to import once (selected, applied, pending, previous, history, ratings).</summary>
public sealed record ImportRequest(IReadOnlyList<string>? Selected, AppliedData? Applied, PendingData? Pending, SetupData? Previous,
                                   IReadOnlyList<SetupData>? History, IReadOnlyList<RatingData>? Ratings);

/// <summary>The outcome of a use case: an HTTP-like status, the value or an error code with a message.</summary>
public sealed record Outcome<T>(int Status, T? Value, string? Error = null, string? Message = null)
{
    public static Outcome<T> Ok(T value, int status = 200) => new(status, value);
    public static Outcome<T> Fail(int status, string error, string message) => new(status, default, error, message);
    public bool IsOk => Status < 300;
}

/// <summary>POST /api/v1/sources/validate: the base URL of a source to check against the Source Protocol v1.</summary>
public sealed record ValidateSourceRequest(string Url);
