namespace TwoSolution.LocalAiWizard.Domain;

/// <summary>A code with its numbers (a reason, a trade-off, a filter, a summary): the page words it in its ten
/// languages; the domain never builds sentences.</summary>
public sealed record Coded(string Code, IReadOnlyDictionary<string, object> Params)
{
    public static Coded Of(string code, params (string Key, object? Value)[] ps)
        => new(code, ps.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value!));

    public object? this[string key] => Params.TryGetValue(key, out var v) ? v : null;
}

/// <summary>A rule of the domain was broken by the caller's input (bad role, bad verdict, bad model name).</summary>
public sealed class DomainException(string message) : Exception(message);
