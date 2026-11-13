using XrmAgent.Api.Contracts;
using XrmAgent.Api.Security;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;
using XrmAgent.AgentFramework.Options;
using XrmAgent.AgentFramework.Conversations;

namespace XrmAgent.Api.Endpoints;

/// <summary>Registers owner- and environment-bound conversation routes.</summary>
public static class ConversationEndpoints
{
    private const int MaximumContinuationTokenLength = 2048;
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
            title: request.Title,
            nextMessageSequence: 0,
            transcriptSchemaVersion: 2);
        var savedRecord = await store.SaveAsync(record, expectedVersion: -1, cancellationToken);
        ConversationService.ValidateConversationBoundary(savedRecord, context);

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
        ConversationContextOptions options,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        if (pageSize <= 0 || pageSize > options.MaxHistoryPageSize)
        {
            return ApiResults.Validation(httpContext, $"Page size must be between 1 and {options.MaxHistoryPageSize}.");
        }
        if (continuationToken?.Length > MaximumContinuationTokenLength)
            return ApiResults.Validation(httpContext, "The continuation token is too long.");

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var page = await store.ListAsync(
            contextAccessor.GetRequiredContext(),
            pageSize ?? Math.Min(25, options.MaxHistoryPageSize),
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
        var context = contextAccessor.GetRequiredContext();
        var record = await store.LoadAsync(id, context, cancellationToken);
        if (record is not null) ConversationService.ValidateConversationBoundary(record, context);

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
        ConversationContextOptions options,
        HttpContext httpContext,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environmentId))
        {
            return ApiResults.Validation(httpContext, "An environment ID is required.");
        }

        if (pageSize <= 0 || pageSize > options.MaxHistoryPageSize)
        {
            return ApiResults.Validation(httpContext, $"Page size must be between 1 and {options.MaxHistoryPageSize}.");
        }
        if (continuationToken?.Length > MaximumContinuationTokenLength)
            return ApiResults.Validation(httpContext, "The continuation token is too long.");

        contextAccessor.SetAuthorizedEnvironment(environmentId);
        var context = contextAccessor.GetRequiredContext();
        var record = await store.LoadAsync(id, context, cancellationToken);
        if (record is null) return ApiResults.NotFound(httpContext, "The conversation was not found.");
        ConversationService.ValidateConversationBoundary(record, context);
        var page = await store.LoadHistoryAsync(
            id,
            context,
            pageSize ?? Math.Min(100, options.MaxHistoryPageSize),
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
        var context = contextAccessor.GetRequiredContext();
        var record = await store.LoadAsync(id, context, cancellationToken);
        if (record is null) return ApiResults.NotFound(httpContext, "The conversation was not found.");
        ConversationService.ValidateConversationBoundary(record, context);
        var deleted = await store.DeleteAsync(id, context, cancellationToken);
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
            ToolName = message.ToolName,
            TurnId = message.TurnId,
            MessageId = message.MessageId,
            Parts = message.Parts,
            TurnStatus = message.TurnStatus,
            ApprovalIds = message.ApprovalIds
        };
}
