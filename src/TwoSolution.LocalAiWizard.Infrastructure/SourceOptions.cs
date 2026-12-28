using System.Text.RegularExpressions;

namespace TwoSolution.LocalAiWizard.Infrastructure;

/// <summary>One entry of the `Sources` dictionary (keyed by source id). A built-in id: the connector, on or off, with
/// its default host unless `Url` (and named `Endpoints`) replace it (mirror, proxy, internal copy). Any other id: an
/// external source that fulfils the Source Protocol v1 at `Url`. Weight (0-1) lowers the origin's trust; ApiKey (Bearer)
/// is a secret: never logged, never returned.</summary>
public sealed class SourceRefOptions
{
    public bool Enabled { get; set; } = true;
    public string? Url { get; set; }
    /// <summary>Named endpoint overrides of a built-in connector with several hosts (e.g. huggingface: "api"; lmarena:
    /// "datasets"); unset ones derive from Url or the default.</summary>
    public Dictionary<string, string> Endpoints { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public double? Weight { get; set; }
    public string? ApiKey { get; set; }
    /// <summary>A file that holds the key (Docker secret).</summary>
    public string? ApiKeyFile { get; set; }
    public TimeSpan? Refresh { get; set; }
    public string? Note { get; set; }

    internal string? Key()
    {
        if (!string.IsNullOrWhiteSpace(ApiKey)) return ApiKey.Trim();
        if (!string.IsNullOrWhiteSpace(ApiKeyFile) && File.Exists(ApiKeyFile)) return File.ReadAllText(ApiKeyFile).Trim();
        return null;
    }
}

/// <summary>The sources: the dictionary (section `Sources`, keyed by id, merged across appsettings, the overlay folder and
/// environment variables, e.g. Sources__epoch__Enabled=false) and the limits that apply to every source (section
/// `SourceSettings`).</summary>
public sealed class SourcesOptions
{
    public Dictionary<string, SourceRefOptions> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Hosts that may be fetched over plain http (internal services); everything else needs https. An
    /// overlay or environment value written as one plain scalar ("AllowHttp": "host", SourceSettings__AllowHttp=host)
    /// binds to an empty list (the binder does not split a scalar), so `ApplyScalar` adds it after the binding; on its
    /// own 0.1.1 broke every http source that way.</summary>
    public List<string> AllowHttp { get; set; } = [];
    /// <summary>A folder of *.json files with a `Sources` list each, merged by Id (same Id overrides, Enabled:false
    /// disables, a new Id adds).</summary>
    public string? OverlayDir { get; set; }
    public int TimeoutSeconds { get; set; } = 120;
    public long MaxBytes { get; set; } = 200_000_000;
    public TimeSpan DefaultRefresh { get; set; } = TimeSpan.FromDays(7);

    /// <summary>The ids of the enabled sources (for the start-up log).</summary>
    public IReadOnlyList<string> EnabledIds() => [.. Items.Where(x => x.Value.Enabled).Select(x => x.Key).Order(StringComparer.Ordinal)];

    /// <summary>Adds a plain scalar `SourceSettings:AllowHttp` value the binder could not split into a list
    /// (a single JSON string, an env variable or one overlay entry); the indexed form is left alone.</summary>
    public void ApplyScalar(string? scalar)
    {
        if (!string.IsNullOrWhiteSpace(scalar) && !AllowHttp.Contains(scalar, StringComparer.OrdinalIgnoreCase)) AllowHttp.Add(scalar);
    }

    static readonly Regex IdPattern = new("^[a-z0-9][a-z0-9_-]{0,47}$", RegexOptions.CultureInvariant);

    /// <summary>True when the URL may be fetched: https, or http to a listed internal host.</summary>
    public bool Allowed(Uri u) => u.Scheme == Uri.UriSchemeHttps
        || (u.Scheme == Uri.UriSchemeHttp && AllowHttp.Any(h => string.Equals(h, u.Host, StringComparison.OrdinalIgnoreCase)));

    void CheckUrl(string at, string url, List<string> e)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) e.Add($"{at}: Url must be an absolute URL");
        else if (!Allowed(u)) e.Add($"{at}: Url must use https (http only for hosts in SourceSettings:AllowHttp)");
        else if (!string.IsNullOrEmpty(u.UserInfo)) e.Add($"{at}: Url must not contain credentials (use ApiKey)");
    }

    /// <summary>The checks of the list: unique valid ids, a built-in id or a Url, allowed URLs, weight 0-1, limits.</summary>
    public IReadOnlyList<string> Validate(IReadOnlyCollection<string> builtIns)
    {
        var e = new List<string>();
        foreach (var (id, s) in Items.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            var at = $"Sources:{id}";
            if (!IdPattern.IsMatch(id)) { e.Add($"{at}: the id must be lower-case letters, digits, '-' or '_' (1-48 characters)"); continue; }
            var builtIn = builtIns.Contains(id);
            if (string.IsNullOrWhiteSpace(s.Url))
            {
                if (!builtIn) e.Add($"{at}: '{id}' is no built-in source (built-in: {string.Join(", ", builtIns)}); an external source needs a Url");
            }
            else CheckUrl(at, s.Url, e);
            foreach (var (name, url) in s.Endpoints)
            {
                if (!builtIn) e.Add($"{at}:Endpoints: only built-in sources have named endpoints");
                CheckUrl($"{at}:Endpoints:{name}", url, e);
            }
            if (s.Weight is < 0 or > 1) e.Add($"{at}: Weight must be between 0 and 1");
            if (s.Refresh is { } r && (r < TimeSpan.FromHours(1) || r > TimeSpan.FromDays(90))) e.Add($"{at}: Refresh must be between 1 hour and 90 days");
        }
        if (TimeoutSeconds is < 1 or > 600) e.Add("SourceSettings:TimeoutSeconds must be between 1 and 600");
        if (MaxBytes is < 1024 or > 1_073_741_824) e.Add("SourceSettings:MaxBytes must be between 1 KB and 1 GB");
        if (DefaultRefresh < TimeSpan.FromHours(1) || DefaultRefresh > TimeSpan.FromDays(90)) e.Add("SourceSettings:DefaultRefresh must be between 1 hour and 90 days");
        foreach (var h in AllowHttp) if (Uri.CheckHostName(h) == UriHostNameType.Unknown) e.Add($"SourceSettings:AllowHttp: '{h}' is not a host name");
        return e;
    }
}
