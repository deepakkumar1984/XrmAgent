using System.Text.Json;
using XrmAgent.AgentFramework.Agents;
using XrmAgent.AgentFramework.Options;
using XrmAgent.Core.Abstractions;
using XrmAgent.Core.Models;
using XrmAgent.Core.Exceptions;

namespace XrmAgent.AgentFramework.Conversations;

/// <summary>Loads, validates, bounds, and atomically saves owner-bound conversation turns.</summary>
public sealed class ConversationService
{
    private readonly IConversationStore _store;
    private readonly SessionSerializer _serializer;
    private readonly ConversationContextWindowBuilder _contextWindowBuilder;
    private readonly ITextTokenCounter _tokenCounter;
    private readonly ConversationContextOptions _contextOptions;

    /// <summary>Creates the conversation service from its persistence and token-budget dependencies.</summary>
    public ConversationService(
        IConversationStore store,
        SessionSerializer serializer,
        ConversationContextWindowBuilder contextWindowBuilder,
        ITextTokenCounter tokenCounter,
        ConversationContextOptions contextOptions)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        _contextWindowBuilder = contextWindowBuilder ?? throw new ArgumentNullException(nameof(contextWindowBuilder));
        _tokenCounter = tokenCounter ?? throw new ArgumentNullException(nameof(tokenCounter));
        _contextOptions = contextOptions ?? throw new ArgumentNullException(nameof(contextOptions));
    }

    /// <summary>
    /// Loads an existing caller-owned session or persists a clean session before the first turn.
    /// </summary>
    public async Task<ConversationTurnState> LoadOrCreateAsync(
        AssistantTurnRequest request,
        PluginExecutionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        ValidateRequestEnvironment(request, context);

        string conversationId;
        if (string.IsNullOrWhiteSpace(request.ConversationId))
        {
            var emptySession = CreateEmptySession();
            var newRecord = new ConversationRecord(
                Guid.NewGuid().ToString("N"),
                context.TenantId,
                context.CallerId,
                context.EnvironmentId,
                _serializer.Serialize(emptySession),
                SessionSerializer.CurrentSchemaVersion,
                concurrencyVersion: 0);
            var savedRecord = await _store.SaveAsync(newRecord, expectedVersion: -1, cancellationToken);
            conversationId = savedRecord.ConversationId;
        }
        else
        {
            conversationId = request.ConversationId;
            // Check owner visibility before reporting a busy lease, then reload under the lease.
            var visible = await _store.LoadAsync(conversationId, context, cancellationToken)
                ?? throw new ConversationNotFoundException();
            ValidateConversationBoundary(visible, context);
        }

        var lease = await _store.TryAcquireTurnLeaseAsync(
            conversationId,
            context,
            cancellationToken)
            ?? throw new ConversationConflictException();
        try
        {
            var record = await _store.LoadAsync(conversationId, context, cancellationToken)
                ?? throw new ConversationNotFoundException();
            ValidateConversationBoundary(record, context);
            var history = await _store.LoadRecentHistoryAsync(
                record.ConversationId,
                context,
                _contextOptions.MaxPromptTokens,
                cancellationToken)
                ?? throw new ConversationNotFoundException();
            var currentMessageTokenCount = _tokenCounter.CountTokens(request.Message);
            var contextWindow = _contextWindowBuilder.Build(
                history,
                record.RollingSummary,
                record.RollingSummaryTokenCount,
                currentMessageTokenCount);
            var sessionState = _serializer.Deserialize<JsonElement>(record.SerializedSession, record.SchemaVersion);

            return new ConversationTurnState(record, sessionState, contextWindow, lease, context);
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Atomically appends the completed user/assistant turn and updated provider session state.
    /// </summary>
    public async Task<ConversationRecord> AppendTurnAsync(
        ConversationTurnState turnState,
        string userMessage,
        string assistantMessage,
        JsonElement sessionState,
        IReadOnlyList<ToolExecutionRecord> toolExecutions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(turnState);
        ArgumentException.ThrowIfNullOrWhiteSpace(userMessage);
        ArgumentException.ThrowIfNullOrWhiteSpace(assistantMessage);
        ArgumentNullException.ThrowIfNull(toolExecutions);

        var record = turnState.Record;
        var now = DateTimeOffset.UtcNow;
        var messages = new List<ConversationMessage>
        {
            new ConversationMessage(
                record.MessageCount,
                ConversationMessageRole.User,
                userMessage,
                now,
                _tokenCounter.CountTokens(userMessage))
        };
        foreach (var execution in toolExecutions)
        {
            var content = SerializeToolExecution(execution);
            messages.Add(new ConversationMessage(
                record.MessageCount + messages.Count,
                ConversationMessageRole.Tool,
                content,
                now,
                _tokenCounter.CountTokens(content),
                execution.ToolName));
        }

        messages.Add(new ConversationMessage(
            record.MessageCount + messages.Count,
            ConversationMessageRole.Assistant,
            assistantMessage,
            now,
            _tokenCounter.CountTokens(assistantMessage)));
        var persistedTokenCount = checked(
            record.PersistedTokenCount + messages.Sum(message => message.TokenCount));
        var updatedRecord = new ConversationRecord(
            record.ConversationId,
            record.TenantId,
            record.OwnerId,
            record.EnvironmentId,
            _serializer.Serialize(sessionState),
            SessionSerializer.CurrentSchemaVersion,
            record.ConcurrencyVersion,
            record.Title,
            record.CreatedAt,
            now,
            record.MessageCount + messages.Count,
            persistedTokenCount,
            record.RollingSummary,
            record.RollingSummaryTokenCount);

        return await _store.SaveTurnAsync(
            updatedRecord,
            messages,
            record.ConcurrencyVersion,
            _contextOptions.MaxPersistedConversationTokens,
            turnState.Context,
            cancellationToken);
    }

    /// <summary>Ensures an existing conversation cannot be used across caller, tenant, or environment boundaries.</summary>
    public static void ValidateConversationBoundary(
        ConversationRecord record,
        PluginExecutionContext context)
    {
        if (!string.Equals(record.TenantId, context.TenantId, StringComparison.Ordinal) ||
            !string.Equals(record.OwnerId, context.CallerId, StringComparison.Ordinal) ||
            !string.Equals(record.EnvironmentId, context.EnvironmentId, StringComparison.Ordinal))
        {
            throw new ConversationNotFoundException();
        }
    }

    private static void ValidateRequestEnvironment(
        AssistantTurnRequest request,
        PluginExecutionContext context)
    {
        if (!string.Equals(request.EnvironmentId, context.EnvironmentId, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException("The requested environment does not match the authorized context.");
        }
    }

    private static JsonElement CreateEmptySession()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private static string SerializeToolExecution(ToolExecutionRecord execution)
    {
        ArgumentNullException.ThrowIfNull(execution);
        return JsonSerializer.Serialize(new
        {
            execution.ToolName,
            execution.InvocationId,
            Status = execution.Result.Status.ToString(),
            execution.Result.Data,
            execution.Result.ErrorCode,
            execution.Result.ApprovalId,
            execution.Result.ContinuationToken,
            execution.Result.IsTruncated
        });
    }
}
