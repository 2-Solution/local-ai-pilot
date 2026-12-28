namespace TwoSolution.LocalAiWizard.Infrastructure;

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

/// <summary>Where the service keeps its files (section `Data`).</summary>
public sealed class DataOptions
{
    public string Dir { get; set; } = "/data";
    /// <summary>The override table (catalog name -> benchmark model); default: overrides.json in Dir, else the bundled one.</summary>
    public string? OverridesFile { get; set; }
}

/// <summary>The database (section `Database`, ADR 0011): `sqlite` (default; a file in Data:Dir unless ConnectionString
/// is set) or `postgres` (ConnectionString, or ConnectionStringFile for a secret file; never logged).</summary>
public sealed class DatabaseOptions
{
    public const string Sqlite = "sqlite", Postgres = "postgres";
    public string Provider { get; set; } = Sqlite;
    public string? ConnectionString { get; set; }
    public string? ConnectionStringFile { get; set; }
    /// <summary>Import the JSON files of the file store from Data:Dir once (default on).</summary>
    public bool ImportFiles { get; set; } = true;

    public IReadOnlyList<string> Validate()
    {
        var e = new List<string>();
        if (Provider is not (Sqlite or Postgres)) e.Add("Database:Provider must be sqlite or postgres");
        if (Provider == Postgres && string.IsNullOrWhiteSpace(ConnectionString) && string.IsNullOrWhiteSpace(ConnectionStringFile))
            e.Add("Database:ConnectionString (or ConnectionStringFile) is required for postgres");
        return e;
    }

    public const string FileName = "localai-wizard.db", OldFileName = "local-ai-pilot.db";

    /// <summary>The default SQLite file: localai-wizard.db; an installation from before the rename (ADR 0020) goes on
    /// with its local-ai-pilot.db, which is neither moved nor copied.</summary>
    internal static string DefaultFile(string dataDir)
    {
        var file = Path.GetFullPath(Path.Combine(dataDir, FileName));
        var old = Path.GetFullPath(Path.Combine(dataDir, OldFileName));
        return !File.Exists(file) && File.Exists(old) ? old : file;
    }

    /// <summary>The effective connection string; SQLite defaults to a file in the data folder (DefaultFile). The
    /// default is an absolute path with Mode=ReadWriteCreate: a bare relative "Data Source=" makes EF Core's
    /// migration machinery fail with "unable to open database file" whenever the working directory is not the
    /// data folder (observed on the service host, 25.12.2026), and Microsoft.Data.Sqlite 10 rejects the
    /// "Directory=" keyword (its error points to the absolute-path workaround).</summary>
    public string Connection(string dataDir)
    {
        if (!string.IsNullOrWhiteSpace(ConnectionString)) return ConnectionString;
        if (!string.IsNullOrWhiteSpace(ConnectionStringFile)) return File.ReadAllText(ConnectionStringFile).Trim();
        return $"Data Source={DefaultFile(dataDir)};Mode=ReadWriteCreate";
    }
}
