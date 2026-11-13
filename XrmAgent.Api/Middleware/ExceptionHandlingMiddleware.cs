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
                "Request failed with {ErrorCode} ({ExceptionType}). Correlation ID: {CorrelationId}",
                code,
                exception.GetType().Name,
                CorrelationMiddleware.GetCorrelationId(context));

            context.Response.Clear();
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
        ConversationNotFoundException => (StatusCodes.Status404NotFound, "not_found", "The conversation was not found."),
        ConversationConflictException => (StatusCodes.Status409Conflict, "conversation_conflict", "The conversation is busy or has changed."),
        AssistantTurnTimeoutException => (StatusCodes.Status504GatewayTimeout, "turn_timeout", "The assistant turn exceeded its time limit."),
        BadHttpRequestException badRequest when badRequest.StatusCode == StatusCodes.Status413PayloadTooLarge =>
            (StatusCodes.Status413PayloadTooLarge, "request_too_large", "The request body exceeds the configured limit."),
        BadHttpRequestException badRequest when badRequest.StatusCode == StatusCodes.Status400BadRequest =>
            (StatusCodes.Status400BadRequest, "validation_failed", "The request did not pass validation."),
        BadHttpRequestException badRequest when badRequest.StatusCode == StatusCodes.Status415UnsupportedMediaType =>
            (StatusCodes.Status415UnsupportedMediaType, "unsupported_media_type", "The request content type is not supported."),
        ApiServiceUnavailableException => (
            StatusCodes.Status503ServiceUnavailable,
            "service_unavailable",
            "The requested service is not configured."),
        ToolExecutionException => (
            StatusCodes.Status500InternalServerError,
            "tool_execution_failed",
            "The requested operation could not be completed."),
        _ => (StatusCodes.Status500InternalServerError, "internal_error", "An unexpected error occurred.")
    };
}
