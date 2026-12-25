using Serilog;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace TwoSolution.LocalAiPilot.Host;

/// <summary>LocalAiPilot (a project by 2Solution GmbH): the generic host with Startup. `--probe` is the container's
/// health check (GET /health/live on the local port; `--probe /health/ready` checks readiness, e.g. in a compose
/// healthcheck).</summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var i = Array.IndexOf(args, "--probe");
        if (i >= 0) return await Probe(i + 1 < args.Length && args[i + 1] is "/health/ready" or "/health/startup" or "/health/live" ? args[i + 1] : "/health/live");
        await CreateHostBuilder(args).Build().RunAsync();
        return 0;
    }

    /// <summary>Configuration layers: appsettings.json &lt; appsettings.{Environment}.json &lt; the overlay folder
    /// (SourceSettings:OverlayDir, *.json) &lt; environment variables &lt; command line.</summary>
    public static IHostBuilder CreateHostBuilder(string[] args)
        => Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder(args)
            .ConfigureAppConfiguration((_, b) => AddOverlay(b))
            .UseSerilog((ctx, services, log) => Logging.Configure(log, ctx.Configuration, ctx.HostingEnvironment.EnvironmentName, services))
            .ConfigureWebHostDefaults(w => w.UseStartup<Startup>());

    /// <summary>Inserts the overlay folder after the last JSON file and before the environment variables.</summary>
    public static void AddOverlay(IConfigurationBuilder b)
    {
        var dir = b.Build()["SourceSettings:OverlayDir"];
        if (string.IsNullOrWhiteSpace(dir)) return;
        var lastJson = -1;
        for (var i = 0; i < b.Sources.Count; i++) if (b.Sources[i] is JsonConfigurationSource) lastJson = i;
        var env = -1;
        for (var i = lastJson + 1; i < b.Sources.Count; i++) if (b.Sources[i] is EnvironmentVariablesConfigurationSource) { env = i; break; }
        var at = env >= 0 ? env : lastJson + 1;
        b.Sources.Insert(Math.Clamp(at, 0, b.Sources.Count), new OverlayConfigurationSource(dir));
    }

    static async Task<int> Probe(string path)
    {
        var port = (Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "8080").Split(';', ',')[0];
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(4) };
            return (await http.GetAsync($"http://127.0.0.1:{port}{path}")).IsSuccessStatusCode ? 0 : 1;
        }
        catch (HttpRequestException) { return 1; }
        catch (TaskCanceledException) { return 1; }
    }
}
