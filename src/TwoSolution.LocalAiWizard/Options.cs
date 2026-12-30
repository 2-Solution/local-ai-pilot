using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TwoSolution.LocalAiWizard.Abstractions.Contracts;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Domain;
using TwoSolution.LocalAiWizard.Infrastructure;

namespace TwoSolution.LocalAiWizard;

/// <summary>The API key (section `Api`, or env LOCALAI_WIZARD_API_KEY, or LOCAL_AI_PILOT_API_KEY of installations up to
/// 0.2.x, ADR 0020): every /api and /sources route needs it as Bearer token. Never logged, never returned.</summary>
public sealed class ApiOptions
{
    public const int MinKeyLength = 16;
    public const string Variable = "LOCALAI_WIZARD_API_KEY", OldVariable = "LOCAL_AI_PILOT_API_KEY";
    public string? Key { get; set; }

    public IReadOnlyList<string> Validate()
        => string.IsNullOrWhiteSpace(Key) || Key.Length < MinKeyLength
            ? [$"Api:Key (or {Variable}) is required and needs at least {MinKeyLength} characters"]
            : [];

    /// <summary>The key by precedence: Api:Key, the variable, the variable's name before the rename.</summary>
    internal static string? Resolve(string? key, IConfiguration config)
        => new[] { key, config[Variable], config[OldVariable] }.FirstOrDefault(k => !string.IsNullOrWhiteSpace(k));

    /// <summary>True when only the old variable delivers the key: the start says so in the log.</summary>
    public static bool FromOldVariable(IConfiguration config)
        => string.IsNullOrWhiteSpace(config["Api:Key"]) && string.IsNullOrWhiteSpace(config[Variable]) && !string.IsNullOrWhiteSpace(config[OldVariable]);
}

/// <summary>Where the main model may sit by default (section `Selection`, ADR 0016): `auto` (GPU and, by the memory
/// rules, RAM), `gpu` (fully on the GPU) or `ram` (RAM only, the GPU left free). A request may override it.</summary>
public sealed class SelectionOptions
{
    public string Placement { get; set; } = "auto";
    /// <summary>The expected parallel requests (ADR 0017); 1 = single stream.</summary>
    public int Concurrency { get; set; } = 1;
    /// <summary>Parallel requests per use case id; the highest of the selected use cases wins over `Concurrency`.</summary>
    public Dictionary<string, int>? ConcurrencyByUseCase { get; set; }

    public IReadOnlyList<string> Validate()
        => Constraints.Invalid(new ConstraintsRequest(Placement) { Concurrency = Concurrency, ConcurrencyByUseCase = ConcurrencyByUseCase }) is { } e
            ? [$"Selection: {e.Message}"] : [];
}

/// <summary>The most memory the models may take by default (section `Resources`, ADR 0016): `GpuGb`, `RamGb` (null =
/// all), optionally the GPU indexes `Gpus` the models may use. A request may override each; a limit above the machine is
/// clamped to it.</summary>
public sealed class ResourcesOptions
{
    public double? GpuGb { get; set; }
    public double? RamGb { get; set; }
    public List<int>? Gpus { get; set; }

    public IReadOnlyList<string> Validate()
        => Constraints.Invalid(new ConstraintsRequest(null, GpuGb, RamGb, Gpus)) is { } e ? [$"Resources: {e.Message}"] : [];
}

/// <summary>The machine facts the speed estimates need (section `Hardware`, ADR 0016): a measured `RamBwGbs` wins over
/// everything; else the DIMMs' `RamMts` and populated `RamChannels`, capped by the CPU's `CpuMaxRamBwGbs`, times
/// `RamReadEfficiency`; unknown: the default, reported as assumed. The host's detection fills what is left empty; a
/// request may override each.</summary>
public sealed class HardwareOptions
{
    public double? RamBwGbs { get; set; }
    public double? RamMts { get; set; }
    public int? RamChannels { get; set; }
    public double? CpuMaxRamBwGbs { get; set; }
    public double RamReadEfficiency { get; set; } = RamBandwidth.DefaultReadEfficiency;
    /// <summary>Host RAM per backend kind (llama-cpp, vllm, transformers) besides the model's part in RAM; empty = the
    /// defaults (1 / 30 / 4 GB). A value the host measured wins (ADR 0016).</summary>
    public Dictionary<string, double>? BackendRamOverheadGb { get; set; }

    public IReadOnlyList<string> Validate()
        => Constraints.Invalid(new ConstraintsRequest { RamBwGbs = RamBwGbs, RamMts = RamMts, RamChannels = RamChannels, CpuMaxRamBwGbs = CpuMaxRamBwGbs,
                                                        RamReadEfficiency = RamReadEfficiency, BackendRamOverheadGb = BackendRamOverheadGb }) is { } e ? [$"Hardware: {e.Message}"] : [];
}

/// <summary>Swagger UI at /swagger and the OpenAPI documents at /openapi/{name}.json (section `Swagger`).</summary>
public sealed class SwaggerOptions
{
    public bool Enabled { get; set; } = true;
}

/// <summary>Validates an options class through its own Validate() (the messages never carry a secret).</summary>
public sealed class OptionsValidator<T>(Func<T, IReadOnlyList<string>> validate) : IValidateOptions<T> where T : class
{
    public ValidateOptionsResult Validate(string? name, T options)
    {
        var errors = validate(options);
        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}

/// <summary>The current value of a reloadable option; a reload that fails validation keeps the last valid value.</summary>
public sealed class Current<T>(IOptionsMonitor<T> monitor) where T : class
{
    T? last;

    public T Value
    {
        get
        {
            try { return last = monitor.CurrentValue; }
            catch (OptionsValidationException) when (last is not null) { return last; }
        }
    }
}

internal static class OptionsSetup
{
    static void Add<T>(IServiceCollection services, IConfiguration config, string section, Func<IServiceProvider, Func<T, IReadOnlyList<string>>> validate) where T : class
    {
        services.AddOptions<T>().Bind(config.GetSection(section)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<T>>(sp => new OptionsValidator<T>(validate(sp)));
    }

    /// <summary>The Sources dictionary (keyed by id) and the SourceSettings limits.</summary>
    public static SourcesOptions BindSources(IConfiguration config, SourcesOptions? o = null)
    {
        o ??= new SourcesOptions();
        config.GetSection("SourceSettings").Bind(o);
        config.GetSection("Sources").Bind(o.Items);
        o.ApplyScalar(config.GetSection("SourceSettings")["AllowHttp"]);   // a plain scalar list value binds to nothing; add it
        return o;
    }

    public static void AddAll(IServiceCollection services, IConfiguration config)
    {
        Add<InferenceOptions>(services, config, "Inference", _ => o => o.Validate());
        Add<ChainOptions>(services, config, "Chain", _ => o => o.Validate());
        Add<HostActionsOptions>(services, config, "HostActions", _ => o => o.Validate());
        Add<DataOptions>(services, config, "Data", _ => _ => []);
        Add<DatabaseOptions>(services, config, "Database", _ => o => o.Validate());
        Add<SwaggerOptions>(services, config, "Swagger", _ => _ => []);
        Add<SelectionOptions>(services, config, "Selection", _ => o => o.Validate());
        Add<ResourcesOptions>(services, config, "Resources", _ => o => o.Validate());
        Add<HardwareOptions>(services, config, "Hardware", _ => o => o.Validate());
        Add<ApiOptions>(services, config, "Api", _ => o => o.Validate());
        services.PostConfigure<ApiOptions>(o => o.Key = ApiOptions.Resolve(o.Key, config));
        // Sources: a dictionary keyed by id (section Sources) plus the limits (section SourceSettings)
        services.AddOptions<SourcesOptions>()
            .Configure(o => BindSources(config, o))
            .ValidateOnStart();
        services.AddSingleton<IOptionsChangeTokenSource<SourcesOptions>>(new ConfigurationChangeTokenSource<SourcesOptions>(config));
        services.AddSingleton<IValidateOptions<SourcesOptions>>(sp => new OptionsValidator<SourcesOptions>(
            o => o.Validate([.. Adapters.BuiltInSourceIds, .. sp.GetServices<ISourceConnectorFactory>().Select(f => f.Id)])));
        // Weights (optional; defaults in code) plus the gallery tag table (section Capabilities:Tags)
        services.AddOptions<WeightsSettings>()
            .Configure(o =>
            {
                config.GetSection("Weights").Bind(o);
                var tags = config.GetSection("Capabilities:Tags");
                if (tags.Exists()) { o.Tags ??= []; tags.Bind(o.Tags); }
            })
            .ValidateOnStart();
        services.AddSingleton<IOptionsChangeTokenSource<WeightsSettings>>(new ConfigurationChangeTokenSource<WeightsSettings>(config));
        services.AddSingleton<IValidateOptions<WeightsSettings>>(new OptionsValidator<WeightsSettings>(WeightsUseCase.Validate));
        services.AddSingleton(typeof(Current<>));
    }
}
