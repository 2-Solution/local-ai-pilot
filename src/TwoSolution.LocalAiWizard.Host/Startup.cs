using Serilog;
using ILogger = Microsoft.Extensions.Logging.ILogger;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using TwoSolution.LocalAiWizard;
using TwoSolution.LocalAiWizard.Abstractions.Ports;
using TwoSolution.LocalAiWizard.Application;
using TwoSolution.LocalAiWizard.Infrastructure;

namespace TwoSolution.LocalAiWizard.Host;

/// <summary>The composition root: the library composes everything (`AddLocalAiWizard`, ADR 0019), the Host adds the
/// HTTP pipeline - the Bearer check, the endpoints (which only call use cases), the OpenAPI documents, the health
/// endpoints and Swagger UI.</summary>
public sealed class Startup(IConfiguration configuration)
{
    public static string Version => LocalAiWizardServiceCollectionExtensions.Version;

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddLocalAiWizard(configuration);
        services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
            o.SerializerOptions.DictionaryKeyPolicy = null;
        });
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
        if (ApiOptions.FromOldVariable(configuration))
            log.LogWarning("The service key comes from {OldVariable}, the name before the rename to LocalAI-Wizard. It still works; please rename it to {Variable}",
                ApiOptions.OldVariable, ApiOptions.Variable);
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
            "LocalAI-Wizard {Version} starting: inference {Provider} at {InferenceUrl} (key set: {InferenceKeySet}), host actions {HostActions}, " +
            "data {DataDir}, database {Database}, sources enabled {Sources}, Swagger {Swagger}, service key set: {ServiceKeySet}",
            Version, inf.Provider, Outbound.SafeUrl(inf.BaseUrl), !string.IsNullOrEmpty(inf.ApiKey), Outbound.SafeUrl(host.BaseUrl), data.Dir,
            sp.GetRequiredService<IOptions<DatabaseOptions>>().Value.Provider, sources.EnabledIds(), swagger, keySet);
        if (!keySet) log.LogWarning("No service key (LOCALAI_WIZARD_API_KEY / Api:Key) is set: every /api and /sources request is refused");
    }

    /// <summary>Constant-time comparison of the Bearer token with the key.</summary>
    public static bool Authorized(string header, string key)
    {
        if (key.Length == 0 || !header.StartsWith("Bearer ", StringComparison.Ordinal)) return false;
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header[7..].Trim()), Encoding.UTF8.GetBytes(key));
    }
}
