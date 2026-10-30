using Microsoft.AspNetCore.Http.HttpResults;
using XrmAgent.Api.Middleware;

namespace XrmAgent.Api.Contracts;

/// <summary>Creates consistent, correlation-aware API errors from endpoint validation.</summary>
internal static class ApiResults
{
    internal static BadRequest<ApiError> Validation(HttpContext context, string message) =>
        TypedResults.BadRequest(Error(context, "validation_failed", message));

    internal static NotFound<ApiError> NotFound(HttpContext context, string message) =>
        TypedResults.NotFound(Error(context, "not_found", message));

    private static ApiError Error(HttpContext context, string code, string message) =>
        new()
        {
            Code = code,
            Message = message,
            CorrelationId = CorrelationMiddleware.GetCorrelationId(context)
        };
}
