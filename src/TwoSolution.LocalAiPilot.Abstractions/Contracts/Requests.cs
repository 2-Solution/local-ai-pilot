namespace TwoSolution.LocalAiPilot.Abstractions.Contracts;

public sealed record SelectionRequest(IReadOnlyList<string>? Selected);

/// <summary>Where the main model may sit (`auto` | `gpu` | `ram`) and the most memory the models may take, per request
/// (ADR 0016); a null field takes the configured default (sections Selection and Resources).</summary>
public sealed record ConstraintsRequest(string? Placement = null, double? GpuGb = null, double? RamGb = null, IReadOnlyList<int>? Gpus = null)
{
    public bool IsEmpty => Placement is null && GpuGb is null && RamGb is null && Gpus is null;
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
