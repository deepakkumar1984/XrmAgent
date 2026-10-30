using XrmAgent.Api.Contracts;
using XrmAgent.Api.Services;
using XrmAgent.Core.Exceptions;

namespace XrmAgent.Api.Middleware;

/// <summary>Maps known failures to stable API errors without exposing exception details.</summary>
public sealed class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    /// <summary>Creates the middleware.</summary>
    public ExceptionHandlingMiddleware(
        RequestDelegate next,
        ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>Invokes the next component and writes a safe response for an unhandled failure.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            var (statusCode, code, message) = MapException(exception);
            _logger.LogError(
                exception,
                "Request failed with {ErrorCode}. Correlation ID: {CorrelationId}",
                code,
                CorrelationMiddleware.GetCorrelationId(context));

            context.Response.StatusCode = statusCode;
            await context.Response.WriteAsJsonAsync(new ApiError
            {
                Code = code,
                Message = message,
                CorrelationId = CorrelationMiddleware.GetCorrelationId(context)
            });
        }
    }

    private static (int StatusCode, string Code, string Message) MapException(Exception exception) => exception switch
    {
        ToolValidationException => (StatusCodes.Status400BadRequest, "validation_failed", "The request did not pass validation."),
        UnauthorizedAccessException => (StatusCodes.Status403Forbidden, "forbidden", "You are not authorized to perform this operation."),
        ApiServiceUnavailableException => (
            StatusCodes.Status503ServiceUnavailable,
            "service_unavailable",
            "The requested service is not configured."),
        ToolExecutionException executionException => (
            StatusCodes.Status500InternalServerError,
            executionException.ErrorCode,
            "The requested operation could not be completed."),
        _ => (StatusCodes.Status500InternalServerError, "internal_error", "An unexpected error occurred.")
    };
}
