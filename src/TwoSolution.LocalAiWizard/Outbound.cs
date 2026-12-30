using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;

namespace TwoSolution.LocalAiWizard;

/// <summary>The outbound HTTP clients (ADR 0014): LocalAI, the sources and the host actions each get the standard
/// resilience handler of Microsoft.Extensions.Http.Resilience (retry with backoff for safe methods only, circuit
/// breaker, attempt and total timeouts), with defaults per client that the `Resilience:{Client}` section overrides
/// (the HttpStandardResilienceOptions shape). `Resilience:Enabled=false` turns them off. A test's OutboundHttp handler
/// replaces the network as the primary handler.</summary>
public static class Outbound
{
    public const string LocalAi = "LocalAi", Sources = "Sources", HostActions = "HostActions";

    /// <summary>An HTTP handler every outbound call uses instead of the network (tests register one; normally none).</summary>
    public sealed record OutboundHttp(HttpMessageHandler Handler);

    public static void Add(IServiceCollection services, IConfiguration configuration)
    {
        var enabled = configuration.GetValue("Resilience:Enabled", true);
        Client(services, configuration, enabled, LocalAi, () => new SocketsHttpHandler(),
               attempt: TimeSpan.FromMinutes(16), total: TimeSpan.FromMinutes(40), retries: 2);
        Client(services, configuration, enabled, Sources,
               () => new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All },
               attempt: TimeSpan.FromMinutes(3), total: TimeSpan.FromMinutes(8), retries: 3);
        Client(services, configuration, enabled, HostActions, () => new SocketsHttpHandler(),
               attempt: TimeSpan.FromMinutes(4), total: TimeSpan.FromMinutes(10), retries: 2);
    }

    /// <summary>One named client. The clients keep their own per-call timeouts; the resilience timeouts are an outer
    /// bound above them (LocalAI's warm-up may take 15 minutes).</summary>
    static void Client(IServiceCollection services, IConfiguration configuration, bool enabled, string name, Func<HttpMessageHandler> primary,
                       TimeSpan attempt, TimeSpan total, int retries)
    {
        var b = services.AddHttpClient(name)
            .ConfigurePrimaryHttpMessageHandler(sp => sp.GetService<OutboundHttp>()?.Handler is { } test ? new NoDispose(test) : primary())
            .SetHandlerLifetime(Timeout.InfiniteTimeSpan)
            // the factory's own logging hands the raw request headers (the Authorization of a source or LocalAI) to the
            // logger as structured state - a Serilog sink would store them; the adapters log their calls themselves
            .RemoveAllLoggers();
        if (!enabled) return;
        var r = b.AddStandardResilienceHandler(o =>
        {
            o.AttemptTimeout.Timeout = attempt;
            o.TotalRequestTimeout.Timeout = total;
            o.CircuitBreaker.SamplingDuration = attempt * 2;
            o.Retry.MaxRetryAttempts = retries;
            o.Retry.DisableForUnsafeHttpMethods();     // never repeat a POST (an install, a switch)
        });
        var section = configuration.GetSection($"Resilience:{name}");
        if (section.Exists()) r.Configure(section);
    }

    /// <summary>The handler pipeline of a named client (resilience + primary), held by the adapter for its lifetime.</summary>
    public static HttpMessageHandler Handler(IServiceProvider sp, string name) => sp.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);

    /// <summary>A URL for the log: scheme, host, port and path; never user info or a query string.</summary>
    public static string? SafeUrl(string? url)
        => string.IsNullOrWhiteSpace(url) ? null : Uri.TryCreate(url, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Authority}{u.AbsolutePath}" : "(invalid)";

    /// <summary>Keeps a test's shared handler alive when a pipeline is disposed.</summary>
    sealed class NoDispose(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override void Dispose(bool disposing) { }
    }
}
