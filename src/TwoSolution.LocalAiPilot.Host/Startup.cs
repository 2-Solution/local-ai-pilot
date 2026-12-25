using Serilog;
using ILogger = Microsoft.Extensions.Logging.ILogger;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using TwoSolution.LocalAiPilot.Abstractions.Contracts;
using TwoSolution.LocalAiPilot.Abstractions.Ports;
using TwoSolution.LocalAiPilot.Application;
using TwoSolution.LocalAiPilot.Infrastructure;

namespace TwoSolution.LocalAiPilot.Host;

/// <summary>An HTTP handler every outbound call uses instead of the network (tests register one; normally none).</summary>
public sealed record OutboundHttp(HttpMessageHandler Handler);

/// <summary>The composition root: options (validated at start, reloaded on change), adapters behind the ports, the use
/// cases, the background loops; the HTTP pipeline with the Bearer check, the endpoints (which only call use cases), the
/// OpenAPI documents and Swagger UI.</summary>
public sealed class Startup(IConfiguration configuration)
{
    public static string Version => typeof(Startup).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public void ConfigureServices(IServiceCollection services)
    {
        OptionsSetup.AddAll(services, configuration);
        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            o.SerializerOptions.DictionaryKeyPolicy = null;
        });
        Outbound.Add(services, configuration);
        services.AddSingleton(sp =>
        {
            var inf = sp.GetRequiredService<IOptions<InferenceOptions>>().Value;
            return Adapters.Inference(inf, sp.GetRequiredService<IOptions<ChainOptions>>().Value, Outbound.Handler(sp, Outbound.LocalAi),
                                      sp.GetRequiredService<ILoggerFactory>().CreateLogger("TwoSolution.LocalAiPilot.Infrastructure.LocalAi"));
        });
        services.AddSingleton(sp =>
        {
            var inf = sp.GetRequiredService<IOptions<InferenceOptions>>().Value;
            var sources = sp.GetRequiredService<Current<SourcesOptions>>();
            var data = sp.GetRequiredService<IOptionsMonitor<DataOptions>>();
            return Adapters.Sources(() => sources.Value, () => data.CurrentValue.Dir, sp.GetRequiredService<IInferenceSystem>(), inf,
                                    sp.GetServices<ISourceConnectorFactory>(), Outbound.Handler(sp, Outbound.Sources));
        });
        services.AddSingleton(sp => Adapters.Store(sp.GetRequiredService<IOptions<DataOptions>>().Value, sp.GetRequiredService<IOptions<DatabaseOptions>>().Value,
                                                   sp.GetRequiredService<ILoggerFactory>().CreateLogger("TwoSolution.LocalAiPilot.Infrastructure.Persistence")));
        services.AddSingleton(sp => (IStoreHealth)sp.GetRequiredService<IStateStore>());
        services.AddSingleton(sp =>
        {
            var host = sp.GetRequiredService<IOptions<HostActionsOptions>>().Value;
            var api = sp.GetRequiredService<IOptions<ApiOptions>>().Value;
            var weights = sp.GetRequiredService<Current<WeightsSettings>>();
            var selection = sp.GetRequiredService<Current<SelectionOptions>>();
            var resources = sp.GetRequiredService<Current<ResourcesOptions>>();
            var hardware = sp.GetRequiredService<Current<HardwareOptions>>();
            return new PilotPorts(sp.GetRequiredService<IInferenceSystem>(), Adapters.HostActions(host, api.Key, Outbound.Handler(sp, Outbound.HostActions)),
                                  sp.GetRequiredService<IStateStore>(), sp.GetRequiredService<ISourceRegistry>(),
                                  Adapters.Clock(), Adapters.Ids(), () => weights.Value,
                                  () =>
                                  {
                                      var hw = hardware.Value;
                                      return new ConstraintsRequest(selection.Value.Placement, resources.Value.GpuGb, resources.Value.RamGb, resources.Value.Gpus)
                                      {
                                          RamBwGbs = hw.RamBwGbs, RamMts = hw.RamMts, RamChannels = hw.RamChannels, CpuMaxRamBwGbs = hw.CpuMaxRamBwGbs,
                                          RamReadEfficiency = hw.RamReadEfficiency, BackendRamOverheadGb = hw.BackendRamOverheadGb,
                                          Concurrency = selection.Value.Concurrency, ConcurrencyByUseCase = selection.Value.ConcurrencyByUseCase,
                                      };
                                  });
        });
        services.AddSingleton(sp => new StatusUseCase(sp.GetRequiredService<PilotPorts>(), Version));
        foreach (var t in new[]
                 {
                     typeof(ProposeUseCase), typeof(ListUseCasesUseCase), typeof(StateUseCase), typeof(ApplyUseCase), typeof(CancelUseCase),
                     typeof(RateUseCase), typeof(ImportStateUseCase), typeof(SwitchRoundUseCase), typeof(ProbeUseCase),
                     typeof(RefreshBenchmarksUseCase), typeof(CheckUseCase), typeof(ListSourcesUseCase), typeof(ServeSourceUseCase),
                     typeof(ValidateSourceUseCase), typeof(WeightsUseCase),
                 })
            services.AddSingleton(t);
        services.AddSingleton<SwitchSignal>();
        services.AddHostedService<SwitchLoop>();
        services.AddHostedService<RefreshLoop>();
        services.AddHostedService<Health.StoreInitializer>();
        Health.Add(services);
        Problems.Add(services);
        OpenApiSetup.Add(services);
    }

    public void Configure(IApplicationBuilder app)
    {
        var key = app.ApplicationServices.GetRequiredService<IOptions<ApiOptions>>().Value.Key ?? "";
        var swagger = app.ApplicationServices.GetRequiredService<IOptions<SwaggerOptions>>().Value.Enabled;
        var log = app.ApplicationServices.GetRequiredService<ILogger<Startup>>();
        LogStartup(app.ApplicationServices, log, swagger, key.Length > 0);
        app.Use((ctx, next) => Logging.CorrelationAsync(ctx, next));
        app.UseSerilogRequestLogging(Logging.RequestLogging);
        Problems.UseHandlers(app);
        app.Use(async (ctx, next) =>
        {
            var p = ctx.Request.Path;
            if ((p.StartsWithSegments("/api") || p.StartsWithSegments("/sources")) && !Authorized(ctx.Request.Headers.Authorization.ToString(), key))
            {
                // the path and the client address only: never the header or the token that was sent
                log.LogWarning("Unauthorized request to {Path} from {Remote} ({Reason})", p.Value, ctx.Connection.RemoteIpAddress?.ToString(),
                    ctx.Request.Headers.Authorization.Count == 0 ? "no Authorization header" : "wrong or malformed key");
                ctx.Response.Headers.WWWAuthenticate = "Bearer";
                await Problems.WriteAsync(ctx, 401, "unauthorized", "Bearer key missing or wrong");
                return;
            }
            await next();
        });
        var spec = Path.Combine(AppContext.BaseDirectory, "spec");
        if (Directory.Exists(spec))
            app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(spec), RequestPath = "/spec", ServeUnknownFileTypes = false,
                ContentTypeProvider = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider { Mappings = { [".yaml"] = "application/yaml" } } });
        var assets = Path.Combine(AppContext.BaseDirectory, "assets");
        if (swagger && Directory.Exists(assets))
            app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(assets), RequestPath = "/assets", ServeUnknownFileTypes = false });
        app.UseRouting();
        if (swagger) OpenApiSetup.UseSwaggerUi(app);
        app.UseEndpoints(e =>
        {
            e.MapGet("/health", async (StatusUseCase u, CancellationToken ct) => Results.Json(await u.ExecuteAsync(ct)))
             .WithTags("status").WithSummary("Version, catalog and snapshot status (no key needed; probes use /health/live and /health/ready)");
            Health.Map(e);
            Endpoints.Map(e.MapGroup("/api/v1").WithGroupName(OpenApiSetup.ServiceDoc), true);
            Endpoints.Map(e.MapGroup("/api").ExcludeFromDescription(), false);
            Endpoints.MapSources(e.MapGroup("/sources").WithGroupName(OpenApiSetup.ProtocolDoc));
            if (swagger) e.MapOpenApi("/openapi/{documentName}.json");
        });
    }

    /// <summary>The configuration summary at start: what is connected and enabled, never a key (only whether one is set).</summary>
    static void LogStartup(IServiceProvider sp, ILogger log, bool swagger, bool keySet)
    {
        var inf = sp.GetRequiredService<IOptions<InferenceOptions>>().Value;
        var host = sp.GetRequiredService<IOptions<HostActionsOptions>>().Value;
        var data = sp.GetRequiredService<IOptions<DataOptions>>().Value;
        var sources = sp.GetRequiredService<Current<SourcesOptions>>().Value;
        log.LogInformation(
            "LocalAiPilot {Version} starting: inference {Provider} at {InferenceUrl} (key set: {InferenceKeySet}), host actions {HostActions}, " +
            "data {DataDir}, database {Database}, sources enabled {Sources}, Swagger {Swagger}, service key set: {ServiceKeySet}",
            Version, inf.Provider, Outbound.SafeUrl(inf.BaseUrl), !string.IsNullOrEmpty(inf.ApiKey), Outbound.SafeUrl(host.BaseUrl), data.Dir,
            sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.Provider, sources.EnabledIds(), swagger, keySet);
        if (!keySet) log.LogWarning("No service key (LOCAL_AI_PILOT_API_KEY / Api:Key) is set: every /api and /sources request is refused");
    }

    /// <summary>Constant-time comparison of the Bearer token with the key.</summary>
    public static bool Authorized(string header, string key)
    {
        if (key.Length == 0 || !header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header[7..].Trim()), Encoding.UTF8.GetBytes(key));
    }
}
