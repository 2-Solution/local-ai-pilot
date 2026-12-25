namespace TwoSolution.LocalAiPilot.Infrastructure;

/// <summary>The inference system (section `Inference`, env `Inference__BaseUrl` ...): first provider LocalAI. Its
/// gallery is the built-in catalog source, the runtime downloads, loads and answers. Without a BaseUrl the service
/// still runs (recommendations from known models only). The API key is never logged and never returned.</summary>
public sealed class InferenceOptions
{
    public const string LocalAi = "localai";
    public static readonly IReadOnlyList<string> Providers = [LocalAi];
    public string Provider { get; set; } = LocalAi;
    /// <summary>Set false to run without an inference system even when a BaseUrl is configured.</summary>
    public bool Enabled { get; set; } = true;
    public string BaseUrl { get; set; } = "";
    public string? ApiKey { get; set; }
    /// <summary>How long a gallery listing is reused (default 30 minutes).</summary>
    public TimeSpan GalleryRefresh { get; set; } = TimeSpan.FromMinutes(30);
    public int TimeoutSeconds { get; set; } = 20;
    /// <summary>Loading a large model (warm-up, load) may take this long.</summary>
    public int WarmupTimeoutSeconds { get; set; } = 900;
    /// <summary>Comma-separated model names that are cloud models (never candidates, never the chain's fallback).</summary>
    public string CloudModels { get; set; } = "";

    public IReadOnlyList<string> CloudModelList => [.. CloudModels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>True when an inference system is configured (enabled with a BaseUrl).</summary>
    public bool Configured => Enabled && !string.IsNullOrWhiteSpace(BaseUrl);

    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (!Providers.Contains(Provider)) e.Add($"Inference:Provider '{Provider}' is not supported (supported: {string.Join(", ", Providers)})");
        if (!Configured) return e;
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https"))
            e.Add("Inference:BaseUrl must be an absolute http(s) URL");
        if (GalleryRefresh < TimeSpan.FromSeconds(10) || GalleryRefresh > TimeSpan.FromDays(7)) e.Add("Inference:GalleryRefresh must be between 10 seconds and 7 days");
        if (TimeoutSeconds is < 1 or > 600) e.Add("Inference:TimeoutSeconds must be between 1 and 600");
        if (WarmupTimeoutSeconds is < 10 or > 7200) e.Add("Inference:WarmupTimeoutSeconds must be between 10 and 7200");
        return e;
    }
}

/// <summary>The routed failover chain (section `Chain`): its name and the template file whose @FALLBACK_MODEL@ is
/// filled in. No template file: the chain is left alone.</summary>
public sealed class ChainOptions
{
    public const string Placeholder = "@FALLBACK_MODEL@";
    public string Name { get; set; } = "claude-cloud-routed";
    public string? TemplateFile { get; set; }

    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(TemplateFile)) return e;
        if (!System.Text.RegularExpressions.Regex.IsMatch(Name ?? "", "^[A-Za-z0-9._-]{1,80}$")) e.Add("Chain:Name is invalid");
        if (!File.Exists(TemplateFile)) e.Add($"Chain:TemplateFile {TemplateFile} does not exist");
        else if (!File.ReadAllText(TemplateFile).Contains(Placeholder)) e.Add($"Chain:TemplateFile has no {Placeholder}");
        return e;
    }
}

/// <summary>The host application's endpoints for the privileged steps (section `HostActions`).</summary>
public sealed class HostActionsOptions
{
    public string? BaseUrl { get; set; }
    /// <summary>The Bearer key; empty = the service's own API key.</summary>
    public string? Key { get; set; }
    public int TimeoutSeconds { get; set; } = 200;

    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (string.IsNullOrWhiteSpace(BaseUrl)) return e;
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) e.Add("HostActions:BaseUrl must be an absolute http(s) URL");
        if (TimeoutSeconds is < 1 or > 3600) e.Add("HostActions:TimeoutSeconds must be between 1 and 3600");
        return e;
    }
}

/// <summary>One benchmark source's switch and address.</summary>
public sealed class SourceOptions
{
    public bool Enabled { get; set; } = true;
    public string? Url { get; set; }
    public string? ApiKey { get; set; }
    /// <summary>The date of the data when the source does not say it (BFCL).</summary>
    public string? AsOf { get; set; }
}

/// <summary>The benchmark sources (section `Sources`). Artificial Analysis is off by default: its terms forbid
/// model-selection guidance for third parties.</summary>
public sealed class SourcesOptions
{
    public SourceOptions Epoch { get; set; } = new();
    public SourceOptions LmArena { get; set; } = new();
    public SourceOptions Bfcl { get; set; } = new();
    public SourceOptions ArtificialAnalysis { get; set; } = new() { Enabled = false };
    public string HuggingFaceUrl { get; set; } = "https://huggingface.co";
    public string? HuggingFaceToken { get; set; }

    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (ArtificialAnalysis.Enabled && string.IsNullOrWhiteSpace(ArtificialAnalysis.ApiKey)) e.Add("Sources:ArtificialAnalysis:ApiKey is required when the source is enabled");
        foreach (var (n, s) in new[] { ("Epoch", Epoch), ("LmArena", LmArena), ("Bfcl", Bfcl), ("ArtificialAnalysis", ArtificialAnalysis) })
            if (!string.IsNullOrWhiteSpace(s.Url) && !Uri.TryCreate(s.Url, UriKind.Absolute, out _)) e.Add($"Sources:{n}:Url must be an absolute URL");
        return e;
    }
}

/// <summary>Where the service keeps its files (section `Data`).</summary>
public sealed class DataOptions
{
    public string Dir { get; set; } = "/data";
    /// <summary>The override table (catalog name -> benchmark model); default: overrides.json in Dir, else the bundled one.</summary>
    public string? OverridesFile { get; set; }
}
