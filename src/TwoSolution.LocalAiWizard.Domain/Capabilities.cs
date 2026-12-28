namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>has / absent / unknown: unknown is not absent (a small penalty, never an exclusion).</summary>
public static class CapabilityValue
{
    public const string Has = "has", Absent = "absent", Unknown = "unknown";
}

/// <summary>One piece of capability evidence: the ability, its value, the origin (own, independent, curated, vendor,
/// heuristic), what shows it (tag:coding, description, name, config:context_size, probe, benchmark:bfcl_overall) and a
/// link.</summary>
public sealed record CapabilityEvidence(string Ability, string Value, string Origin, string Evidence, string? Url = null);

/// <summary>The qualitative layer (ADR 0002, LocalAI knowledge): what a model can do, merged from all evidence by origin
/// rank own &gt; independent &gt; curated (LocalAI gallery tags, config) &gt; vendor (description) &gt; heuristic (name).</summary>
public static class Capabilities
{
    public const string Heuristic = "heuristic";
    public const string Chat = UseCaseCatalog.General;
    public const double BfclToolsMin = 50;   // a BFCL value on the common scale from which tools count as shown
    public const int LongContext = 32768;
    /// <summary>The share of a shown ability an unknown one starts from, before UnknownAbilityPenalty: models whose
    /// catalog entry says nothing about an ability have it far less often than not (aipc's original fit counted only
    /// what shows).</summary>
    public const double UnknownPrior = 0.25;

    public static int Rank(string origin) => origin switch
    {
        SourceOrigin.Own => 5,
        SourceOrigin.Independent => 4,
        SourceOrigin.Curated => 3,
        SourceOrigin.Vendor => 2,
        SourceOrigin.Community => 2,
        _ => 1,
    };

    /// <summary>The default LocalAI tag -> ability table (ported from usecases.py ABILITY_PATTERNS); Weights.Tags extends
    /// or overrides it. A tag may give several abilities ("agent" -> tools and code).</summary>
    public static IReadOnlyDictionary<string, string> DefaultTags()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (ability, tags) in ModelReading.AbilityPatterns)
            foreach (var t in tags)
                d[t] = d.TryGetValue(t, out var old) && old != ability ? old + "," + ability : ability;
        d["vision"] = "vision";
        d["multimodal"] = "vision";
        return d;
    }

    /// <summary>Tags of desktop/browser agents: for them the generic "agent" tag means tool use, not programming
    /// (scenario comparison, ADR 0009: a computer-use fine-tune was proposed as the coding model).</summary>
    public static readonly IReadOnlySet<string> UiAgentTags = new HashSet<string> { "computer-use", "gui-agent", "browser-use", "gui" };
    static readonly IReadOnlySet<string> GenericAgentTags = new HashSet<string> { "agent", "agentic" };

    /// <summary>All evidence for a model: gallery tags (curated), config facts (curated), description (vendor), name
    /// (heuristic), external capability sources (their origin), BFCL (independent, tools), the tool probe (own).</summary>
    public static IReadOnlyList<CapabilityEvidence> Of(GalleryModel m, Weights w, string? toolProbe = null, Evidence? bfcl = null)
    {
        var outp = new List<CapabilityEvidence>();
        var link = m.Repositories?.FirstOrDefault();
        var tags = m.Tags.Select(t => t.ToLowerInvariant()).Distinct().ToList();
        var uiAgent = tags.Any(UiAgentTags.Contains);
        foreach (var tag in tags)
            if (w.Tags.TryGetValue(tag, out var abilities))
                foreach (var a in abilities.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    if (!(uiAgent && a == "code" && GenericAgentTags.Contains(tag)))
                        outp.Add(new CapabilityEvidence(a, CapabilityValue.Has, SourceOrigin.Curated, "tag:" + tag, link));
        if ((ModelReading.ContextLength(m) ?? m.ConfigContext) is { } ctx)
            outp.Add(new CapabilityEvidence("long", ctx >= LongContext ? CapabilityValue.Has : CapabilityValue.Absent, SourceOrigin.Curated, "config:context_size", link));
        var desc = m.Description ?? "";
        var name = (m.Name ?? "").ToLowerInvariant();
        foreach (var (a, nameRx, descRx) in ModelReading.AbilityWords)
        {
            if (descRx.IsMatch(desc)) outp.Add(new CapabilityEvidence(a, CapabilityValue.Has, SourceOrigin.Vendor, "description", link));
            if (nameRx.IsMatch(name)) outp.Add(new CapabilityEvidence(a, CapabilityValue.Has, Heuristic, "name", null));
        }
        if (ModelReading.UnfitReason(m) == "") outp.Add(new CapabilityEvidence(Chat, CapabilityValue.Has, Heuristic, "language model", null));
        foreach (var c in m.Capabilities) outp.Add(c);
        if (bfcl is not null && bfcl.Scaled >= BfclToolsMin)
            outp.Add(new CapabilityEvidence("tools", CapabilityValue.Has, SourceOrigin.Independent, "benchmark:" + bfcl.Benchmark, bfcl.Row.Url));
        if (toolProbe is not null)
            outp.Add(new CapabilityEvidence("tools", toolProbe == ToolProbe.Broken ? CapabilityValue.Absent : CapabilityValue.Has, SourceOrigin.Own, "probe:" + toolProbe, null));
        return outp;
    }

    /// <summary>Per ability the evidence of the highest origin rank (on a tie: has before absent before unknown).</summary>
    public static IReadOnlyDictionary<string, CapabilityEvidence> Merge(IEnumerable<CapabilityEvidence> evidence)
        => evidence.GroupBy(e => e.Ability)
                   .ToDictionary(g => g.Key, g => g.OrderByDescending(e => Rank(e.Origin))
                                                   .ThenBy(e => e.Value == CapabilityValue.Has ? 0 : e.Value == CapabilityValue.Absent ? 1 : 2).First());

    /// <summary>How much an ability counts: shown by own, independent or curated evidence 1.0, by the name 0.8, only by
    /// the vendor's description 0.5 + 0.5 x VendorCapabilityWeight, unknown UnknownPrior x (1 - UnknownAbilityPenalty)
    /// (default 0.125: a model that does not say it can do something is not excluded, but it does not count as if it
    /// could either), absent 0.</summary>
    public static double Credit(CapabilityEvidence? e, SignalWeights s)
    {
        if (e is null || e.Value == CapabilityValue.Unknown) return UnknownPrior * (1 - s.UnknownAbilityPenalty);
        if (e.Value == CapabilityValue.Absent) return 0;
        return e.Origin switch
        {
            SourceOrigin.Vendor or SourceOrigin.Community => 0.5 + 0.5 * s.VendorCapabilityWeight,
            Heuristic => 0.8,
            _ => 1.0,
        };
    }

    /// <summary>The capability fit over the selected use cases (mean of their weighted ability credits); without a
    /// selection every use case's abilities count.</summary>
    public static double Fit(IReadOnlyDictionary<string, CapabilityEvidence> merged, IReadOnlyCollection<string> cats, Weights w)
    {
        var sel = cats.Where(w.Abilities.ContainsKey).ToList();
        if (sel.Count == 0) sel = [.. w.Abilities.Keys];
        var fits = new List<double>();
        foreach (var uc in sel)
        {
            double sum = 0, tot = 0;
            foreach (var (a, wt) in w.Abilities[uc])
            {
                if (wt <= 0) continue;
                tot += wt;
                sum += wt * Credit(merged.GetValueOrDefault(a), w.Signals);
            }
            if (tot > 0) fits.Add(sum / tot);
        }
        return fits.Count == 0 ? 0 : Math.Round(fits.Average(), 3, MidpointRounding.ToEven);
    }

    /// <summary>True when the merged evidence shows (has) at least one ability the selected use cases weigh besides
    /// chat; without a selection true.</summary>
    public static bool Shows(IReadOnlyDictionary<string, CapabilityEvidence> merged, IReadOnlyCollection<string> cats, Weights w)
    {
        var sel = cats.Where(w.Abilities.ContainsKey).ToList();
        if (sel.Count == 0) return true;
        return sel.SelectMany(uc => w.Abilities[uc]).Where(a => a.Key != Chat && a.Value > 0)
                  .Any(a => merged.TryGetValue(a.Key, out var e) && e.Value == CapabilityValue.Has);
    }

    /// <summary>The use case's leading ability (the highest weight, chat aside).</summary>
    public static string? Leading(string useCase, Weights w)
        => w.Abilities.TryGetValue(useCase, out var a)
            ? a.Where(x => x.Key != Chat && x.Value > 0).OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Key).FirstOrDefault()
            : null;

    /// <summary>The default ability weights per use case.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> DefaultAbilities() =>
        new Dictionary<string, IReadOnlyDictionary<string, double>>(StringComparer.OrdinalIgnoreCase)
        {
            ["programming"] = new Dictionary<string, double> { ["code"] = 1, ["tools"] = 1, ["reasoning"] = 0.5, ["long"] = 0.5 },
            ["support"] = new Dictionary<string, double> { [Chat] = 1, ["translate"] = 0.7, ["tools"] = 0.5 },
            ["legal"] = new Dictionary<string, double> { ["long"] = 1, ["reasoning"] = 1, [Chat] = 0.5 },
            ["medical"] = new Dictionary<string, double> { ["reasoning"] = 1, [Chat] = 1 },
            ["research"] = new Dictionary<string, double> { ["long"] = 1, ["reasoning"] = 0.7, [Chat] = 0.5 },
            ["data"] = new Dictionary<string, double> { ["reasoning"] = 1, ["tools"] = 0.7, [Chat] = 0.5 },
            ["office"] = new Dictionary<string, double> { [Chat] = 1, ["translate"] = 0.7 },
            ["creative"] = new Dictionary<string, double> { ["creative"] = 1, [Chat] = 0.5 },
        };
}
