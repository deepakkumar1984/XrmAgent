using XrmAgent.Api.Contracts;
using XrmAgent.Api.Security;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;

namespace XrmAgent.Api.Endpoints;

/// <summary>Registers owner- and environment-bound conversation routes.</summary>
public static class ConversationEndpoints
{
    /// <summary>Maps clean-session creation, paged loading, history, and deletion routes.</summary>
    public static IEndpointRouteBuilder MapConversationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/conversations").RequireAuthorization();
        group.MapPost("/", CreateAsync);
        group.MapGet("/", ListAsync);
        group.MapGet("/{id}/history", GetHistoryAsync);
        group.MapGet("/{id}", GetAsync);
        group.MapDelete("/{id}", DeleteAsync);
        return endpoints;
    }

    private static async Task<IResult> CreateAsync(
        CreateConversationRequest request,
        HttpExecutionContextAccessor contextAccessor,
        IConversationStore store,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.EnvironmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        if (request.Title?.Length > 200)
        {
            return ApiResults.Validation(httpContext, "A session title cannot exceed 200 characters.");
        }

        contextAccessor.SetAuthorizedEnvironment(request.EnvironmentId);
        var context = contextAccessor.GetRequiredContext();
        var record = new ConversationRecord(
            Guid.NewGuid().ToString("N"),
            context.TenantId,
            context.CallerId,
            context.EnvironmentId,
            "{}",
            schemaVersion: 1,
            concurrencyVersion: 0,
            title: request.Title);
        var savedRecord = await store.SaveAsync(record, expectedVersion: -1, cancellationToken);

        return Results.Created(
            $"/api/conversations/{savedRecord.ConversationId}",
            ToResponse(savedRecord));
    }

    private static async Task<IResult> ListAsync(
        string environmentId,
        int? pageSize,
        string? continuationToken,
        HttpExecutionContextAccessor contextAccessor,
        IConversationStore store,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        if (pageSize is <= 0 or > 100)
        {
            return ApiResults.Validation(httpContext, "Page size must be between 1 and 100.");
        }

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var page = await store.ListAsync(
            contextAccessor.GetRequiredContext(),
            pageSize ?? 25,
            continuationToken,
            cancellationToken);

        return Results.Ok(new ConversationPageResponse
        {
            Conversations = page.Conversations.Select(ToResponse).ToArray(),
            ContinuationToken = page.ContinuationToken
        });
    }

    private static async Task<IResult> GetAsync(
        string id,
        string environmentId,
        HttpExecutionContextAccessor contextAccessor,
        IConversationStore store,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var record = await store.LoadAsync(id, contextAccessor.GetRequiredContext(), cancellationToken);

        return record is null
            ? ApiResults.NotFound(httpContext, "The conversation was not found.")
            : Results.Ok(ToResponse(record));
    }

    private static async Task<IResult> GetHistoryAsync(
        string id,
        string environmentId,
        int? pageSize,
        string? continuationToken,
        HttpExecutionContextAccessor contextAccessor,
        IConversationStore store,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        if (pageSize is <= 0 or > 100)
        {
            return ApiResults.Validation(httpContext, "Page size must be between 1 and 100.");
        }

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var page = await store.LoadHistoryAsync(
            id,
            contextAccessor.GetRequiredContext(),
            pageSize ?? 100,
            continuationToken,
            cancellationToken);

        return page is null
            ? ApiResults.NotFound(httpContext, "The conversation was not found.")
            : Results.Ok(new ConversationHistoryPageResponse
            {
                Messages = page.Messages.Select(ToResponse).ToArray(),
                ContinuationToken = page.ContinuationToken
            });
    }

    private static async Task<IResult> DeleteAsync(
        string id,
        string environmentId,
        HttpExecutionContextAccessor contextAccessor,
        IConversationStore store,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var deleted = await store.DeleteAsync(id, contextAccessor.GetRequiredContext(), cancellationToken);
        return deleted ? Results.NoContent() : ApiResults.NotFound(httpContext, "The conversation was not found.");
    }

    private static ConversationResponse ToResponse(ConversationRecord record) =>
        new()
        {
            ConversationId = record.ConversationId,
            EnvironmentId = record.EnvironmentId,
            SchemaVersion = record.SchemaVersion,
            Title = record.Title,
            CreatedAt = record.CreatedAt,
            LastActivityAt = record.LastActivityAt,
            MessageCount = record.MessageCount
        };

    private static ConversationResponse ToResponse(ConversationSummary summary) =>
        new()
        {
            ConversationId = summary.ConversationId,
            EnvironmentId = summary.EnvironmentId,
            Title = summary.Title,
            CreatedAt = summary.CreatedAt,
            LastActivityAt = summary.LastActivityAt,
            MessageCount = summary.MessageCount
        };

    private static ConversationMessageResponse ToResponse(ConversationMessage message) =>
        new()
        {
            Sequence = message.Sequence,
            Role = message.Role.ToString(),
            Content = message.Content,
            CreatedAt = message.CreatedAt,
            ToolName = message.ToolName
        };
}
