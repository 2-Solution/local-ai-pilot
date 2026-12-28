using Serilog;
using TwoSolution.LocalAiWizard;

namespace TwoSolution.LocalAiWizard.Host;

/// <summary>LocalAI-Wizard (a project by 2Solution GmbH): the generic host with Startup. `--probe` is the container's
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
            .ConfigureAppConfiguration((_, b) => OverlayConfiguration.AddOverlay(b))
            .UseSerilog((ctx, services, log) => Logging.Configure(log, ctx.Configuration, ctx.HostingEnvironment.EnvironmentName, services))
            .ConfigureWebHostDefaults(w => w.UseStartup<Startup>());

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
