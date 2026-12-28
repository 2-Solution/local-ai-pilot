namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>The cross-source consensus check (ADR 0012). A value is treated as an error of its source only when it is
/// fundamentally wrong, not merely different: at least MinSources other sources measured the same model in the same
/// capability dimension, at least Majority of them lie on the same side of the value and agree with each other, and
/// the value deviates grossly - robust z (median and MAD of the others) at least MinRobustZ and at least MinPointGap
/// points on the common scale. Mode "exclude" (default) drops such a value; "downweight" keeps it at
/// DownweightFactor. A value a use case depends on alone (its benchmark is the only one of a use-case profile that
/// measured the model) is never dropped, only downweighted. The same rule keeps a LocalAI tag or vendor claim from
/// counting when at least Majority of the benchmarks that measure the ability place the model in the bottom quartile.</summary>
public sealed record ConsensusSettings(
    bool Enabled = true, int MinSources = 3, double Majority = 0.67, double MinRobustZ = 3.5, double MinPointGap = 25,
    string Mode = ConsensusSettings.Exclude, double DownweightFactor = 0.25, double WeakBelow = 40, int CapabilityMinBenchmarks = 2,
    double SourceFindingRate = 0.2, int SourceFindingMin = 3)
{
    public const string Exclude = "exclude", Downweight = "downweight";

    /// <summary>The smallest spread the robust z divides by (points on the common scale): a few sources that agree
    /// exactly do not turn a small gap into a huge z.</summary>
    public const double MinSpread = 2.0;

    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (MinSources is < 2 or > 20) e.Add("Weights:Consensus:MinSources: must be between 2 and 20");
        if (Majority is < 0.5 or > 1) e.Add("Weights:Consensus:Majority: must be between 0.5 and 1");
        if (MinRobustZ is < 1 or > 20) e.Add("Weights:Consensus:MinRobustZ: must be between 1 and 20");
        if (MinPointGap is < 5 or > 100) e.Add("Weights:Consensus:MinPointGap: must be between 5 and 100");
        if (Mode is not (Exclude or Downweight)) e.Add("Weights:Consensus:Mode: must be 'exclude' or 'downweight'");
        if (DownweightFactor is < 0 or > 1) e.Add("Weights:Consensus:DownweightFactor: must be between 0 and 1");
        if (WeakBelow is < 0 or > 100) e.Add("Weights:Consensus:WeakBelow: must be between 0 and 100");
        if (CapabilityMinBenchmarks is < 1 or > 20) e.Add("Weights:Consensus:CapabilityMinBenchmarks: must be between 1 and 20");
        if (SourceFindingRate is < 0 or > 1) e.Add("Weights:Consensus:SourceFindingRate: must be between 0 and 1");
        return e;
    }
}

/// <summary>The verdict on one value: its weight factor (1 = untouched, 0 = excluded) and why.</summary>
public sealed record ConsensusVerdict(double Factor, string Reason, int Disagreeing, int Others, IReadOnlyList<string> OtherSources)
{
    public bool Excluded => Factor <= 0;
}

/// <summary>Per source: how many of its values the check could judge, downweighted and excluded.</summary>
public sealed record ConsensusStats(int Checked, int Downweighted, int Excluded)
{
    public double ExclusionRate => Checked == 0 ? 0 : (double)Excluded / Checked;
}

public static class Consensus
{
    /// <summary>The capability dimension a benchmark measures; values are compared only within one dimension.</summary>
    public static readonly IReadOnlyDictionary<string, string> DefaultDimensions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [BenchmarkCatalog.Eci] = "general", [BenchmarkCatalog.ArenaOverall] = "general", [BenchmarkCatalog.AaIndex] = "general", [BenchmarkCatalog.LiveBench] = "general",
        [BenchmarkCatalog.Aider] = "code", [BenchmarkCatalog.SweBench] = "code", [BenchmarkCatalog.TerminalBench] = "code",
        [BenchmarkCatalog.ArenaCoding] = "code",
        [BenchmarkCatalog.Bfcl] = "tools",
        [BenchmarkCatalog.ArenaCreative] = "creative",
        [BenchmarkCatalog.FictionLive] = "long", [BenchmarkCatalog.ArenaLonger] = "long",
        [BenchmarkCatalog.ArenaNonEnglish] = "translate",
        [BenchmarkCatalog.LegalBench] = "legal", [BenchmarkCatalog.LawBench] = "legal",
        [BenchmarkCatalog.OpenMedical] = "medical",
    };

    /// <summary>The dimension of a benchmark: the table's, else the benchmark itself (a custom benchmark is compared
    /// with itself only, i.e. never).</summary>
    public static string DimensionOf(string benchmark) => DefaultDimensions.TryGetValue(benchmark, out var d) ? d : benchmark;

    /// <summary>The benchmarks that measure an ability (capability override): the dimension of the same name.</summary>
    public static IReadOnlyList<string> BenchmarksOf(string ability)
        => [.. DefaultDimensions.Where(x => x.Value == ability).Select(x => x.Key).OrderBy(x => x, StringComparer.Ordinal)];

    static double Median(IReadOnlyList<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    /// <summary>The verdict on `value` of `source` against the other sources' values (one per source) for the same
    /// model and dimension; null when there is no verdict (check off, too few others, no gross deviation).
    /// `onlyMeasure`: the value is the only one a use case has - never excluded, only downweighted.</summary>
    public static ConsensusVerdict? Judge(double value, IReadOnlyList<(string Source, double Value)> others, ConsensusSettings s, bool onlyMeasure = false)
    {
        if (!s.Enabled || others.Count < s.MinSources) return null;
        var vals = others.Select(o => o.Value).ToList();
        var med = Median(vals);
        var mad = Median([.. vals.Select(v => Math.Abs(v - med))]) * 1.4826;
        var gap = Math.Abs(value - med);
        var z = gap / Math.Max(mad, ConsensusSettings.MinSpread);
        if (z < s.MinRobustZ || gap < s.MinPointGap) return null;
        // the others that agree: on the same side as their median and themselves at least MinPointGap from the value
        var side = Math.Sign(med - value);
        var agreeing = others.Where(o => Math.Sign(o.Value - value) == side && Math.Abs(o.Value - value) >= s.MinPointGap).ToList();
        if (agreeing.Count < s.Majority * others.Count) return null;
        var exclude = s.Mode == ConsensusSettings.Exclude && !onlyMeasure;
        var why = $"deviates from {agreeing.Count} of {others.Count} sources ({value:0} vs median {med:0}, robust z {z:0.#})";
        return new ConsensusVerdict(exclude ? 0 : s.DownweightFactor, (exclude ? "excluded: " : "downweighted: ") + why,
                                    agreeing.Count, others.Count, [.. agreeing.Select(a => a.Source)]);
    }

    /// <summary>Whether the benchmarks that measured an ability place the model fundamentally low: at least
    /// CapabilityMinBenchmarks values and at least Majority of them below WeakBelow (bottom quartile).</summary>
    public static (bool Weak, int Low, int Total) Weak(IReadOnlyList<double> measured, ConsensusSettings s)
    {
        if (!s.Enabled || measured.Count < s.CapabilityMinBenchmarks) return (false, 0, measured.Count);
        var low = measured.Count(v => v < s.WeakBelow);
        return (low >= s.Majority * measured.Count, low, measured.Count);
    }
}
