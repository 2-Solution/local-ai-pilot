using Serilog;
using Serilog.Context;
using Serilog.Core;
using Serilog.Events;

namespace TwoSolution.LocalAiWizard.Host;

/// <summary>Structured logging (ADR 0010): Serilog configured from the `Serilog` section (JSON to the console by
/// default, a rolling file when configured), enriched with the application, its version and the environment; the
/// correlation id of each request. Never logged: API keys, tokens, Authorization headers, request bodies, prompts.</summary>
public static class Logging
{
    public const string CorrelationHeader = "X-Correlation-Id";
    public const string Application = "LocalAI-Wizard";

    public static void Configure(LoggerConfiguration log, IConfiguration configuration, string environment, IServiceProvider services)
        => log.ReadFrom.Configuration(configuration)
              .ReadFrom.Services(services)
              .Enrich.FromLogContext()
              .Enrich.WithProperty("Application", Application)
              .Enrich.WithProperty("Version", Startup.Version)
              .Enrich.WithProperty("Environment", environment)
              .Destructure.With<NoSecrets>();

    /// <summary>The correlation id: the caller's X-Correlation-Id (letters, digits, '-', '_', '.', at most 64), else a
    /// new one; returned in the response header and attached to every log event of the request.</summary>
    public static async Task CorrelationAsync(HttpContext ctx, Func<Task> next)
    {
        var given = ctx.Request.Headers[CorrelationHeader].ToString();
        var id = given.Length is > 0 and <= 64 && given.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ? given : Guid.NewGuid().ToString("N");
        ctx.TraceIdentifier = id;
        ctx.Response.OnStarting(() => { ctx.Response.Headers[CorrelationHeader] = id; return Task.CompletedTask; });
        using (LogContext.PushProperty("CorrelationId", id)) await next();
    }

    /// <summary>The request log line: method, path (no query string), status, duration, correlation id; no headers.</summary>
    public static void RequestLogging(Serilog.AspNetCore.RequestLoggingOptions o)
    {
        o.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0} ms";
        o.GetLevel = (ctx, _, ex) => ex is not null || ctx.Response.StatusCode >= 500 ? LogEventLevel.Error
            : ctx.Request.Path.StartsWithSegments("/health") ? LogEventLevel.Verbose : LogEventLevel.Information;
        o.EnrichDiagnosticContext = (diag, ctx) => diag.Set("CorrelationId", ctx.TraceIdentifier);
    }

    /// <summary>Never destructures an object whose type looks like options carrying a key or token.</summary>
    sealed class NoSecrets : IDestructuringPolicy
    {
        public bool TryDestructure(object value, ILogEventPropertyValueFactory factory, out LogEventPropertyValue result)
        {
            var t = value.GetType();
            if (t.GetProperties().Any(p => p.Name.Contains("Key", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Token", StringComparison.OrdinalIgnoreCase)))
            {
                result = new ScalarValue($"[{t.Name}]");
                return true;
            }
            result = null!;
            return false;
        }
    }
}
