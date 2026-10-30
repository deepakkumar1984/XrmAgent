using System.Text.RegularExpressions;

namespace XrmAgent.Api.Middleware;

/// <summary>Creates a safe correlation ID and propagates it through the HTTP response.</summary>
public sealed partial class CorrelationMiddleware
{
    private const string CorrelationHeaderName = "X-Correlation-ID";
    private const string CorrelationItemKey = "XrmAgent.Api.CorrelationId";
    private readonly RequestDelegate _next;

    /// <summary>Creates the middleware.</summary>
    public CorrelationMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    /// <summary>Stores an accepted or generated correlation ID before the request reaches handlers.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        var suppliedId = context.Request.Headers[CorrelationHeaderName].ToString();
        var correlationId = IsValidCorrelationId(suppliedId) ? suppliedId : Guid.NewGuid().ToString("N");

        context.Items[CorrelationItemKey] = correlationId;
        context.TraceIdentifier = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[CorrelationHeaderName] = correlationId;
            return Task.CompletedTask;
        });

        await _next(context);
    }

    /// <summary>Gets the request correlation ID or a safe fallback for non-HTTP test calls.</summary>
    public static string GetCorrelationId(HttpContext context) =>
        context.Items[CorrelationItemKey] as string ?? context.TraceIdentifier;

    private static bool IsValidCorrelationId(string value) =>
        value.Length is > 0 and <= 64 && CorrelationIdPattern().IsMatch(value);

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex CorrelationIdPattern();
}
