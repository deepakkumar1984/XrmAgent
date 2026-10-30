using System.Text.Json;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.Api.Contracts;
using XrmAgent.Api.Middleware;
using XrmAgent.Api.Security;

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
        XrmAssistantService assistant,
        IConfiguration configuration,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateRequest(request, configuration);
        if (validationError is not null)
        {
            return ApiResults.Validation(httpContext, validationError);
        }

        contextAccessor.SetAuthorizedEnvironment(request.EnvironmentId);
        var response = await assistant.RunAsync(ToAssistantRequest(request), contextAccessor.GetRequiredContext(), cancellationToken);

        return Results.Ok(new ChatResponse
        {
            Answer = response.Answer,
            ConversationId = response.ConversationId,
            ExecutionResults = response.ExecutionResults,
            PendingApprovals = response.PendingApprovals.Select(ToApprovalResponse).ToArray(),
            CorrelationId = CorrelationMiddleware.GetCorrelationId(httpContext)
        });
    }

    private static async Task StreamAsync(
        ChatRequest request,
        HttpExecutionContextAccessor contextAccessor,
        XrmAssistantService assistant,
        IConfiguration configuration,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateRequest(request, configuration);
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

        await foreach (var update in assistant.RunStreamingAsync(
            ToAssistantRequest(request),
            contextAccessor.GetRequiredContext(),
            cancellationToken))
        {
            var payload = JsonSerializer.Serialize(update);
            await httpContext.Response.WriteAsync($"event: {update.Kind}\ndata: {payload}\n\n", cancellationToken);
            await httpContext.Response.Body.FlushAsync(cancellationToken);
        }
    }

    private static string? ValidateRequest(ChatRequest request, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return "A chat message is required.";
        }

        var maximumLength = configuration.GetValue("Api:MaxChatMessageLength", 256000);
        if (request.Message.Length > maximumLength)
        {
            return $"A chat message cannot exceed {maximumLength} characters.";
        }

        return string.IsNullOrWhiteSpace(request.EnvironmentId)
            ? "An environment ID is required."
            : null;
    }

    private static AssistantTurnRequest ToAssistantRequest(ChatRequest request) =>
        new(request.Message, request.ConversationId, request.EnvironmentId, request.PluginHints);

    private static ApprovalResponse ToApprovalResponse(XrmAgent.Core.Models.ApprovalRequest approval) =>
        new()
        {
            ApprovalId = approval.ApprovalId,
            Decision = approval.Decision,
            ExpiresAt = approval.ExpiresAt,
            IsConsumed = approval.IsConsumed
        };
}
