namespace TwoSolution.LocalAiWizard.Abstractions.Contracts;

/// <summary>The stored state, also what GET /api/state answers: the selection, what was applied, what waits, the
/// setups before (history of 5), the admin's ratings, the tool-call probes and whether an earlier state was imported.</summary>
public sealed record StateData(
    IReadOnlyList<string> Selected, AppliedData? Applied, PendingData? Pending, SetupData? Previous,
    IReadOnlyList<SetupData> History, IReadOnlyList<RatingData> Ratings, bool Imported,
    IReadOnlyDictionary<string, ProbeData>? ToolProbes = null);

public sealed record AppliedData(string Main, string Fallback, string Who, string Ts, string Queued, string HostOut, bool Paused, bool Revert);

public sealed record SetupData(string Main, string Fallback, string Ts);

public sealed record RatingData(string Id, string Model, string Role, string Verdict, string Usecases, string Comment, string Reason, string Who, string Ts);

public sealed record ProbeData(string Result, int Ok, int Total, string Ts);

public sealed record DownloadData(double DoneGb, double? TotalGb, double? RateMbs, int? EtaS, double T);

public sealed record PendingData(
    string Main, string Fallback, string Who, string Ts, IReadOnlyDictionary<string, string> Jobs, string State,
    IReadOnlyDictionary<string, double?> Progress, IReadOnlyDictionary<string, DownloadData> Download, string? Error,
    int Tries, int Missing, bool Revert, string OldMain, string OldFallback, double? MainGpuGb, double? FbGpuGb,
    double? FallbackRamGb, bool Pauses, int? ExpectedLoadS, IReadOnlyDictionary<string, string> PhaseTs);
