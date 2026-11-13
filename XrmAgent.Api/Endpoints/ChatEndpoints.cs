using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Api.Contracts;
using XrmAgent.Api.Middleware;
using XrmAgent.Api.Security;
using XrmAgent.Router.Options;
using XrmAgent.Core.Exceptions;

namespace XrmAgent.Api.Endpoints;

/// <summary>Registers authenticated chat routes that delegate orchestration to AgentFramework.</summary>
public static class ChatEndpoints
{
    /// <summary>Maps standard and server-sent-event chat routes.</summary>
    public static IEndpointRouteBuilder MapChatEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/chat").RequireAuthorization();
        group.MapPost("/", SendAsync);
        group.MapPost("/stream", StreamAsync);
        return endpoints;
    }

    private static async Task<IResult> SendAsync(
        ChatRequest request,
        HttpExecutionContextAccessor contextAccessor,
        IAssistantService assistant,
        IConfiguration configuration,
        ToolRoutingOptions routingOptions,
        ToolResultSanitizer sanitizer,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var validationError = ChatRequestValidator.Validate(request, configuration.GetValue("Api:MaxChatMessageLength", 256000), routingOptions);
        if (validationError is not null)
        {
            return ApiResults.Validation(httpContext, validationError);
        }

        contextAccessor.SetAuthorizedEnvironment(request.EnvironmentId);
        var response = await assistant.RunAsync(ToAssistantRequest(request), contextAccessor.GetRequiredContext(), cancellationToken);

        return Results.Ok(PublicProjections.Chat(response, CorrelationMiddleware.GetCorrelationId(httpContext), sanitizer));
    }

    private static async Task StreamAsync(
        ChatRequest request,
        HttpExecutionContextAccessor contextAccessor,
        IAssistantService assistant,
        IConfiguration configuration,
        ToolRoutingOptions routingOptions,
        ToolResultSanitizer sanitizer,
        IOptions<JsonOptions> jsonOptions,
        ILoggerFactory loggerFactory,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var validationError = ChatRequestValidator.Validate(request, configuration.GetValue("Api:MaxChatMessageLength", 256000), routingOptions);
        if (validationError is not null)
        {
            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            await httpContext.Response.WriteAsJsonAsync(new ApiError
            {
                Code = "validation_failed",
                Message = validationError,
                CorrelationId = CorrelationMiddleware.GetCorrelationId(httpContext)
            }, cancellationToken);
            return;
        }

        contextAccessor.SetAuthorizedEnvironment(request.EnvironmentId);
        httpContext.Response.ContentType = "text/event-stream";
        httpContext.Response.Headers.CacheControl = "no-cache";
        httpContext.Response.Headers.Connection = "keep-alive";

        var correlationId = CorrelationMiddleware.GetCorrelationId(httpContext);
        try
        {
            await foreach (var update in assistant.RunStreamingAsync(
                ToAssistantRequest(request),
                contextAccessor.GetRequiredContext(),
                cancellationToken))
            {
                if ((update.Kind == AssistantStreamEventKind.Message && update.Message is null) ||
                    (update.Kind == AssistantStreamEventKind.ToolResult && update.ToolExecution is null) ||
                    (update.Kind == AssistantStreamEventKind.ApprovalRequired && update.Approval is null) ||
                    (update.Kind == AssistantStreamEventKind.Content && (update.ContentMessageId is null || update.ContentPart is null)) ||
                    (update.Kind == AssistantStreamEventKind.Completed && update.Response is null))
                    throw new InvalidOperationException("The assistant emitted an incomplete stream event.");

                var eventName = update.Kind switch
                {
                    AssistantStreamEventKind.Message => "message",
                    AssistantStreamEventKind.ToolResult => "toolResult",
                    AssistantStreamEventKind.ApprovalRequired => "approvalRequired",
                    AssistantStreamEventKind.Content => "content",
                    AssistantStreamEventKind.Completed => "completed",
                    _ => throw new InvalidOperationException("Unsupported stream event.")
                };
                var publicEvent = new ChatStreamResponse
                {
                    Text = update.Message,
                    ToolExecution = update.ToolExecution is null ? null : PublicProjections.Execution(update.ToolExecution, sanitizer),
                    Approval = update.Approval is null ? null : PublicProjections.Approval(update.Approval),
                    MessageId = update.ContentMessageId,
                    ContentPart = update.ContentPart,
                    Response = update.Response is null ? null : PublicProjections.Chat(update.Response, correlationId, sanitizer),
                    CorrelationId = correlationId
                };
                await WriteEventAsync(httpContext, eventName, publicEvent, jsonOptions.Value.SerializerOptions, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A disconnected caller cannot receive another event.
        }
        catch (Exception exception) when (httpContext.Response.HasStarted)
        {
            loggerFactory.CreateLogger("XrmAgent.Stream").LogWarning("Stream failed with {ExceptionType}; correlation ID {CorrelationId}",
                exception.GetType().Name, correlationId);
            if (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    await WriteEventAsync(httpContext, "error", new ChatStreamResponse { Code = exception is AssistantTurnTimeoutException ? "turn_timeout" : "stream_failed", CorrelationId = correlationId },
                        jsonOptions.Value.SerializerOptions, cancellationToken);
                }
                catch (Exception writeException) when (writeException is IOException or OperationCanceledException)
                {
                    // The connection may already be closed; never attempt to replace SSE with JSON.
                }
            }
        }
    }

    private static async Task WriteEventAsync(HttpContext context, string eventName, ChatStreamResponse payload,
        JsonSerializerOptions options, CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload, options);
        await context.Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
    }

    private static AssistantTurnRequest ToAssistantRequest(ChatRequest request) =>
        new(request.Message, request.ConversationId, request.EnvironmentId, request.PluginHints);

}
