using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>The admin's verdict on a model of a setup, per use-case set (operator decision 25.12.2026): "bad" (or
/// going back from a setup, reason "reverted") keeps the model out of every proposal for these use cases - no
/// benchmark overrides it; "good" makes it stickier (GoodMargin more is needed to replace it).</summary>
public sealed record Rating(string Id, string Model, string Role, string Verdict, string UseCases, string Comment,
                            string Reason, string Who, string Ts);

public sealed record RoleVerdicts(IReadOnlyList<string> Good, IReadOnlyList<string> Bad)
{
    public bool IsGood(string? name) => !string.IsNullOrEmpty(name) && Good.Any(g => ModelReading.SameModel(name, g));
    public bool IsBad(string? name) => !string.IsNullOrEmpty(name) && Bad.Any(g => ModelReading.SameModel(name, g));
}

public static class Ratings
{
    public static readonly IReadOnlyList<string> VerdictValues = ["good", "bad"];
    public static readonly IReadOnlyList<string> Roles = ["main", "fallback"];
    static readonly Regex ModelName = new(@"^[A-Za-z0-9._:/-]{1,120}$", RegexOptions.CultureInvariant);

    /// <summary>A new rating; DomainException on a bad role, verdict or model name.</summary>
    public static Rating Create(string id, string? model, string? role, string? verdict, IEnumerable<string> cats, string who,
                                string ts, string? comment = "", string reason = "rated")
    {
        if (role is null || !Roles.Contains(role)) throw new DomainException("role must be main or fallback");
        if (verdict is null || !VerdictValues.Contains(verdict)) throw new DomainException("verdict must be good or bad");
        if (model is null || !ModelName.IsMatch(model)) throw new DomainException("model name invalid");
        var c = (comment ?? "").Trim();
        return new Rating(id, model, role, verdict, UseCaseCatalog.Key(cats), c.Length > 200 ? c[..200] : c, reason, who, ts);
    }

    /// <summary>Adds a rating; a newer one for the same model, role and use-case set replaces the older.</summary>
    public static IReadOnlyList<Rating> Add(IReadOnlyList<Rating> ratings, Rating row)
        => [.. ratings.Where(r => (r.Model, r.Role, r.UseCases) != (row.Model, row.Role, row.UseCases)), row];

    /// <summary>The verdicts that hold for the selected use cases, per role.</summary>
    public static IReadOnlyDictionary<string, RoleVerdicts> For(IReadOnlyList<Rating>? ratings, IEnumerable<string> cats)
    {
        var k = UseCaseCatalog.Key(cats);
        var rows = (ratings ?? []).Where(r => r.UseCases == k).ToList();
        return Roles.ToDictionary(role => role, role => new RoleVerdicts(
            [.. rows.Where(r => r.Role == role && r.Verdict == "good").Select(r => r.Model)],
            [.. rows.Where(r => r.Role == role && r.Verdict == "bad").Select(r => r.Model)]));
    }
}
