using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace TwoSolution.LocalAiWizard.Host;

/// <summary>Every error is an RFC 9457 Problem Details answer (application/problem+json, ADR 0014): status, title,
/// detail, instance (the path), plus the stable code as `error`, the text again as `message` (what clients of the
/// first version read) and the `correlation_id` of the request. An unhandled exception answers 500 without its message
/// or stack (it is logged with the correlation id).</summary>
internal static class Problems
{
    public static void Add(IServiceCollection services)
        => services.AddProblemDetails(o => o.CustomizeProblemDetails = c =>
        {
            c.ProblemDetails.Instance ??= c.HttpContext.Request.Path;
            c.ProblemDetails.Extensions["correlation_id"] = c.HttpContext.TraceIdentifier;
            c.ProblemDetails.Extensions.Remove("traceId");
            if (!c.ProblemDetails.Extensions.ContainsKey("error"))
                c.ProblemDetails.Extensions["error"] = Code(c.ProblemDetails.Status ?? c.HttpContext.Response.StatusCode);
            if (!c.ProblemDetails.Extensions.ContainsKey("message"))
                c.ProblemDetails.Extensions["message"] = c.ProblemDetails.Detail ?? c.ProblemDetails.Title ?? "";
        });

    /// <summary>The error answer of a use case outcome: its stable code and message.</summary>
    public static IResult Result(int status, string code, string message)
        => Results.Problem(statusCode: status, title: Title(status), detail: message,
                           extensions: new Dictionary<string, object?> { ["error"] = code, ["message"] = message });

    /// <summary>The 401 of the key check, written by the middleware before routing.</summary>
    public static Task WriteAsync(HttpContext ctx, int status, string code, string message)
    {
        ctx.Response.StatusCode = status;
        var svc = ctx.RequestServices.GetRequiredService<IProblemDetailsService>();
        return svc.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = ctx,
            ProblemDetails = new ProblemDetails
            {
                Status = status, Title = Title(status), Detail = message,
                Extensions = { ["error"] = code, ["message"] = message },
            },
        }).AsTask();
    }

    /// <summary>Unhandled exceptions: logged with the correlation id (by the exception handler), answered without detail.</summary>
    public static void UseHandlers(IApplicationBuilder app)
    {
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            StatusCodeSelector = e => e is BadHttpRequestException b ? b.StatusCode : StatusCodes.Status500InternalServerError,
        });
        app.UseStatusCodePages();
    }

    static string Title(int status) => status switch
    {
        400 => "Bad request", 401 => "Unauthorized", 403 => "Forbidden", 404 => "Not found", 405 => "Method not allowed",
        409 => "Conflict", 413 => "Payload too large", 422 => "Unprocessable content", 429 => "Too many requests",
        500 => "Internal error", 502 => "Bad gateway", 503 => "Service unavailable", 504 => "Gateway timeout",
        _ => "Error",
    };

    static string Code(int status) => status switch
    {
        400 => "bad_request", 401 => "unauthorized", 403 => "forbidden", 404 => "not_found", 405 => "method_not_allowed",
        409 => "conflict", 413 => "payload_too_large", 415 => "unsupported_media_type", 422 => "unprocessable", 429 => "too_many_requests",
        500 => "internal_error", 503 => "unavailable", _ => "error",
    };
}
