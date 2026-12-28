namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>The phases of a switch: downloading -> unloading (only when old and new do not fit, only
/// after every download is complete) -> loading -> switching -> done (the pending switch becomes `applied`) or failed.</summary>
public static class SwitchPhase
{
    public const string Downloading = "downloading", Unloading = "unloading", Loading = "loading", Switching = "switching", Failed = "failed";
}

/// <summary>A LocalAI download job as the switch reads it (GET /models/jobs/&lt;uuid&gt;).</summary>
public sealed record JobState(double? Progress, bool Done, string? Error, double? CurrentBytes = null, double? TotalBytes = null)
{
    /// <summary>A job LocalAI no longer knows (or none queued) reads as done.</summary>
    public static readonly JobState Unknown = new(null, true, null);
}

/// <summary>The download figures of one model for the page.</summary>
public sealed record DownloadInfo(double DoneGb, double? TotalGb, double? RateMbs, int? EtaS, double T);

/// <summary>A switch that waits for its models. Until it is done the models in use keep answering.</summary>
public sealed record PendingSwitch(
    string Main, string Fallback, string Who, string Ts, IReadOnlyDictionary<string, string> Jobs, string State,
    IReadOnlyDictionary<string, double?> Progress, IReadOnlyDictionary<string, DownloadInfo> Download, string? Error,
    int Tries, int Missing, bool Revert, string OldMain, string OldFallback, double? MainGpuGb, double? FbGpuGb,
    double? FallbackRamGb, bool Pauses, int? ExpectedLoadS, IReadOnlyDictionary<string, string> PhaseTs);

/// <summary>A setup that ran: main + fallback and when it was replaced.</summary>
public sealed record SetupRecord(string Main, string Fallback, string Ts);

/// <summary>The applied setup.</summary>
public sealed record AppliedSetup(string Main, string Fallback, string Who, string Ts, string Queued, string HostOut, bool Paused, bool Revert);

/// <summary>The advisor's state: what was applied, what waits, the setups before (history of 5) and the
/// admin's ratings.</summary>
public sealed record AdvisorState(AppliedSetup? Applied, PendingSwitch? Pending, SetupRecord? Previous,
                                  IReadOnlyList<SetupRecord> History, IReadOnlyList<Rating> Ratings)
{
    public static readonly AdvisorState Empty = new(null, null, null, [], []);

    /// <summary>The use cases the admin selected (default: the first three of the catalog).</summary>
    public IReadOnlyList<string> Selected { get; init; } = [.. UseCaseCatalog.Ids.Take(3)];
    /// <summary>The tool-call probe results per model.</summary>
    public IReadOnlyDictionary<string, ProbeRecord> ToolProbes { get; init; } = new Dictionary<string, ProbeRecord>();
    /// <summary>True once an earlier state was imported (or the import was declined by a first write).</summary>
    public bool Imported { get; init; }
}

/// <summary>One tool-call probe: the result, valid calls of all, when.</summary>
public sealed record ProbeRecord(string Result, int Ok, int Total, string Ts);

/// <summary>The switch as a state machine: pure transitions; the Application runs the side effects in between
/// (download, unload, place + load, switch, restore) and feeds their results back.</summary>
public static class SwitchMachine
{
    public const int WarmupTries = 3;
    public const int MissingRounds = 3;     // a finished download whose model LocalAI does not list after this many rounds failed
    public const int HistoryKeep = 5;
    public const int ErrorLength = 300;

    static string Cut(string s, int n) => s.Length > n ? s[..n] : s;

    /// <summary>A new waiting switch (Apply or Revert).</summary>
    public static PendingSwitch Queue(string main, string fallback, string who, string ts, IReadOnlyDictionary<string, string> jobs, bool revert,
                                      string oldMain, string oldFallback, double? mainGpuGb = null, double? fbGpuGb = null,
                                      double? fallbackRamGb = null, bool pauses = false, int? expectedLoadS = null)
        => new(main, fallback, who, ts, jobs, SwitchPhase.Downloading, new Dictionary<string, double?>(), new Dictionary<string, DownloadInfo>(),
               null, 0, 0, revert, oldMain, oldFallback, mainGpuGb, fbGpuGb, fallbackRamGb, pauses, expectedLoadS, new Dictionary<string, string>());

    public static bool Waits(PendingSwitch? p) => p is not null && p.State != SwitchPhase.Failed;

    /// <summary>The download figures from the previous sample and the bytes LocalAI reports now; null without bytes.</summary>
    public static DownloadInfo? Download(DownloadInfo? prev, JobState st, double now)
    {
        if (st.CurrentBytes is not > 0) return null;
        var cur = st.CurrentBytes.Value;
        var tot = st.TotalBytes;
        const double Gi = 1024d * 1024 * 1024, Mi = 1024d * 1024;
        var rate = prev?.RateMbs;
        if (prev is not null && prev.T > 0 && now > prev.T && cur >= prev.DoneGb * Gi)
        {
            var r = (cur - prev.DoneGb * Gi) / (now - prev.T) / Mi;
            if (r > 0) rate = Math.Round(r, 1, MidpointRounding.ToEven);
        }
        int? eta = rate is > 0 && tot is { } tt && tt > cur ? (int)((tt - cur) / Mi / rate.Value) : null;
        return new DownloadInfo(Math.Round(cur / Gi, 2, MidpointRounding.ToEven), tot is { } t2 ? Math.Round(t2 / Gi, 2, MidpointRounding.ToEven) : null, rate, eta, now);
    }

    public enum DownloadOutcome { Failed, Downloading, Complete }

    /// <summary>One look at the downloads: progress and figures per model; an error fails the switch; a model LocalAI
    /// does not list counts as incomplete even when its job reads as processed (MissingRounds, then failed).</summary>
    public static (PendingSwitch Next, DownloadOutcome Outcome, bool Changed) ObserveDownloads(
        PendingSwitch p, IReadOnlySet<string> have, IReadOnlyDictionary<string, JobState> jobs, double now)
    {
        var progress = new Dictionary<string, double?>(p.Progress);
        var download = new Dictionary<string, DownloadInfo>(p.Download);
        var missing = p.Missing;
        var changed = false;
        var incomplete = false;
        foreach (var name in new[] { p.Main, p.Fallback })
        {
            if (string.IsNullOrEmpty(name)) continue;
            JobState st;
            if (have.Contains(name)) st = new JobState(100, true, null);
            else
            {
                st = jobs.TryGetValue(name, out var j) ? j : JobState.Unknown;
                incomplete = true;
                var info = Download(download.TryGetValue(name, out var prev) ? prev : null, st, now);
                if (info is not null) { download[name] = info; changed = true; }
            }
            if (st.Error is not null)
                return (p with { Progress = progress, Download = download, Error = $"{name}: {Cut(st.Error, ErrorLength)}", State = SwitchPhase.Failed }, DownloadOutcome.Failed, true);
            if (!progress.TryGetValue(name, out var old) || old != st.Progress) { progress[name] = st.Progress; changed = true; }
            if (!have.Contains(name) && st.Done)
            {
                missing++; changed = true;
                if (missing >= MissingRounds)
                    return (p with { Progress = progress, Download = download, Missing = missing, Error = $"{name}: downloaded, but LocalAI does not list it", State = SwitchPhase.Failed },
                            DownloadOutcome.Failed, true);
            }
        }
        var next = p with { Progress = progress, Download = download, Missing = missing };
        if (incomplete)
        {
            if (p.State != SwitchPhase.Downloading) { next = next with { State = SwitchPhase.Downloading }; changed = true; }
            return (next, DownloadOutcome.Downloading, changed);
        }
        return (next, DownloadOutcome.Complete, changed);
    }

    /// <summary>The old main model is unloaded first when the new models do not fit next to it (and it is another model).</summary>
    public static bool NeedsUnload(PendingSwitch p, bool roomFits)
        => !string.IsNullOrEmpty(p.OldMain) && !ModelReading.SameModel(p.OldMain, p.Main) && !roomFits;

    /// <summary>A phase starts (the page shows it at once).</summary>
    public static PendingSwitch Enter(PendingSwitch p, string phase, string nowIso, bool? pauses = null)
        => p with { State = phase, Pauses = pauses ?? p.Pauses, PhaseTs = new Dictionary<string, string>(p.PhaseTs) { [phase] = nowIso } };

    public static PendingSwitch UnloadFailed(PendingSwitch p, string error)
        => p with { Error = $"unloading the old main model failed: {Cut(error, 200)}", State = SwitchPhase.Failed };

    /// <summary>Loading failed: retried up to WarmupTries; after an unload at once failed, with the restore note.</summary>
    public static PendingSwitch LoadFailed(PendingSwitch p, string error, bool paused, string restoreNote = "")
    {
        var tries = p.Tries + 1;
        var err = $"loading failed: {Cut(error, 200)}";
        if (paused) return p with { Tries = tries, Error = err + restoreNote, State = SwitchPhase.Failed };
        return p with { Tries = tries, Error = err, State = tries >= WarmupTries ? SwitchPhase.Failed : p.State };
    }

    public static PendingSwitch SwitchFailed(PendingSwitch p, string error, string restoreNote = "")
        => p with { Error = $"switch failed: {Cut(error, 200)}{restoreNote}", State = SwitchPhase.Failed };

    /// <summary>The note after a restore: the new main left the GPU and the old one is loaded again (or not).</summary>
    public static string RestoreNote(string old, string? reloadError)
        => reloadError is null ? $"; the old main model {old} is loaded again" : $"; reloading the old main model {old} failed too: {Cut(reloadError, 120)}";

    /// <summary>The switch is done: the setup it replaced becomes `previous` and goes into the history (5), the new
    /// one is applied, nothing waits any more.</summary>
    public static AdvisorState Complete(AdvisorState s, PendingSwitch p, string hostOut, bool paused, string nowIso)
    {
        var prev = new SetupRecord(
            !string.IsNullOrEmpty(p.OldMain) ? p.OldMain : s.Applied?.Main ?? "",
            p.OldFallback ?? s.Applied?.Fallback ?? "", nowIso);
        var previous = s.Previous;
        var history = s.History;
        if (prev.Main != "" && !(ModelReading.SameModel(prev.Main, p.Main) && prev.Fallback == p.Fallback))
        {
            previous = prev;
            history = [.. new[] { prev }.Concat(s.History).Take(HistoryKeep)];
        }
        var outp = hostOut.Length > 300 ? hostOut[^300..] : hostOut;
        return s with
        {
            Applied = new AppliedSetup(p.Main, p.Fallback, p.Who, nowIso, p.Ts, outp, paused, p.Revert),
            Pending = null, Previous = previous, History = history,
        };
    }

    /// <summary>Back to the previous setup: the models left are rated "not good" (reason "reverted") for these use cases.</summary>
    public static IReadOnlyList<Rating> RateLeft(IReadOnlyList<Rating> ratings, ActiveSetup left, string main, string fallback,
                                                 IReadOnlyList<string> cats, string who, string ts, Func<string> newId)
    {
        var outp = ratings;
        foreach (var role in Ratings.Roles)
        {
            var l = role == "main" ? left.Main : left.Fallback;
            var target = role == "main" ? main : fallback;
            if (!string.IsNullOrEmpty(l) && !ModelReading.SameModel(l, target))
                outp = Ratings.Add(outp, Ratings.Create(newId(), l, role, "bad", cats, who, ts, "", "reverted"));
        }
        return outp;
    }

    /// <summary>Keeps the applied fallback in LocalAI's chain: the fallback to post again, or null.</summary>
    public static string? ChainDrift(AdvisorState s, string? chainFallback, bool chainRead, IReadOnlySet<string> have)
    {
        var fb = s.Applied?.Fallback;
        if (string.IsNullOrEmpty(fb) || s.Pending is not null || !chainRead) return null;
        if (chainFallback == fb || !have.Contains(fb)) return null;
        return fb;
    }
}
