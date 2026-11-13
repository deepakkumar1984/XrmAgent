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
    private readonly ExtractiveConversationSummarizer _summarizer = new();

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
        if (string.IsNullOrWhiteSpace(_tokenCounter.TokenizerId)) throw new ArgumentException("A stable tokenizer ID is required.", nameof(tokenCounter));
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
                concurrencyVersion: 0,
                nextMessageSequence: 0,
                transcriptSchemaVersion: 2);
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
            if (!record.HasMonotonicSequence || (record.MessageCount > 0 && record.TranscriptSchemaVersion < 2))
                throw new InvalidOperationException("Legacy transcript requires sequence and typed-content migration before another turn.");
            if (!string.Equals(lease.ConversationId, record.ConversationId, StringComparison.Ordinal) ||
                lease.FencingToken <= 0 || !await lease.IsHeldAsync(cancellationToken))
                throw new ConversationConflictException();
            record = await _store.RecoverAbandonedTurnAsync(record.ConversationId, context, lease,
                _tokenCounter, _contextOptions.MaxPersistedConversationTokens, cancellationToken);
            ValidateConversationBoundary(record, context);
            var history = await _store.LoadRecentHistoryAsync(
                record.ConversationId,
                context,
                _contextOptions.MaxPromptTokens,
                _tokenCounter,
                cancellationToken)
                ?? throw new ConversationNotFoundException();
            var currentMessageTokenCount = Count(request.Message);
            var recounted = history.Select(Recount).ToArray();
            var summary = record.SummaryFromSequence.HasValue && record.SummaryThroughSequence.HasValue &&
                !string.IsNullOrWhiteSpace(record.RollingSummary) ? record.RollingSummary : null;
            var remainingHistory = summary is null ? recounted :
                recounted.Where(message => message.Sequence > record.SummaryThroughSequence).ToArray();
            if (summary is not null && remainingHistory.Length > 0 && remainingHistory[0].Role != ConversationMessageRole.User)
            {
                // A summary boundary cannot split a turn. Do not use the suspect summary.
                summary = null;
                remainingHistory = recounted;
            }
            var contextWindow = _contextWindowBuilder.Build(
                remainingHistory,
                summary,
                summary is null ? 0 : Count(summary),
                currentMessageTokenCount);
            var sessionState = _serializer.Deserialize<JsonElement>(record.SerializedSession, record.SchemaVersion);

            var state = new ConversationTurnState(record, sessionState, contextWindow, lease, context, remainingHistory);
            if (summary is null) state.ClearSummary();
            return state;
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
        AssistantRuntimeResult? result,
        ConversationTurnStatus status,
        IReadOnlyList<ToolExecutionRecord> toolExecutions,
        CancellationToken cancellationToken,
        IReadOnlyList<Guid>? observedApprovalIds = null)
    {
        ArgumentNullException.ThrowIfNull(turnState);
        ArgumentException.ThrowIfNullOrWhiteSpace(userMessage);
        ArgumentNullException.ThrowIfNull(toolExecutions);
        if (status == ConversationTurnStatus.Completed && result is null)
            throw new ArgumentException("A completed turn requires a canonical result.", nameof(result));
        if (!await turnState.Lease.IsHeldAsync(cancellationToken)) throw new ConversationConflictException();

        var record = turnState.Record;
        if (!record.HasMonotonicSequence || (record.MessageCount > 0 && record.TranscriptSchemaVersion < 2))
            throw new InvalidOperationException("Legacy transcript requires sequence and typed-content migration before another turn.");
        var nextSequence = record.NextMessageSequence ?? 0;
        var now = DateTimeOffset.UtcNow;
        var messages = new List<ConversationMessage>();
        var approvalIds = status == ConversationTurnStatus.Completed
            ? result!.PendingApprovals.Select(approval => approval.ApprovalId).ToArray()
            : (observedApprovalIds ?? Array.Empty<Guid>()).Distinct().ToArray();
        AddMessage(ConversationMessageRole.User, [new ConversationContentPart(ConversationContentKind.Text, userMessage)], null, approvalIds);
        var output = status == ConversationTurnStatus.Completed ? result!.OutputMessages : InterruptedOutput(toolExecutions);
        foreach (var message in output)
        {
            AddMessage(message.Role, message.Parts, message.MessageId, null);
        }
        void AddMessage(ConversationMessageRole role, IReadOnlyList<ConversationContentPart> parts, string? messageId, IReadOnlyList<Guid>? approvals)
        {
            var serialized = JsonSerializer.Serialize(parts);
            var count = Count(serialized);
            messages.Add(new ConversationMessage(checked(nextSequence + messages.Count), turnState.TurnId,
                role, parts, now, count, _tokenCounter.TokenizerId, messageId, status, approvals));
        }
        // The store must recount retained entries atomically when tokenizer identity changes.
        var priorTokenCount = record.TokenizerId == _tokenCounter.TokenizerId ? record.PersistedTokenCount : 0;
        var persistedTokenCount = checked(priorTokenCount + messages.Sum(message => message.TokenCount));
        var updatedRecord = new ConversationRecord(
            record.ConversationId,
            record.TenantId,
            record.OwnerId,
            record.EnvironmentId,
            _serializer.Serialize(status == ConversationTurnStatus.Completed ? result!.SessionState : turnState.SessionState),
            SessionSerializer.CurrentSchemaVersion,
            record.ConcurrencyVersion,
            record.Title,
            record.CreatedAt,
            now,
            checked(record.MessageCount + messages.Count),
            persistedTokenCount,
            turnState.RollingSummary,
            string.IsNullOrWhiteSpace(turnState.RollingSummary) ? 0 : Count(turnState.RollingSummary),
            checked(nextSequence + messages.Count),
            turnState.TurnId, status, _tokenCounter.TokenizerId, turnState.SummaryThroughSequence, transcriptSchemaVersion: 2,
            summaryFromSequence: turnState.SummaryFromSequence);

        return await _store.SaveTurnAsync(
            updatedRecord,
            messages,
            record.ConcurrencyVersion,
            _contextOptions.MaxPersistedConversationTokens,
            turnState.Context,
            turnState.Lease,
            _tokenCounter,
            cancellationToken);
    }

    /// <summary>Rebounds previously loaded history after routing identifies the selected function definitions.</summary>
    public async Task<ConversationContextWindow> RebuildContextAsync(ConversationTurnState state, string userMessage, string instructions,
        IReadOnlyList<IAssistantTool> tools, CancellationToken cancellationToken)
    {
        var overhead = Count(instructions);
        foreach (var tool in tools)
            overhead = checked(overhead + Count(tool.Descriptor.Name) +
                Count(tool.Descriptor.Description) + Count(tool.Descriptor.ArgumentSchema.GetRawText()));
        var currentTokens = Count(userMessage);
        var prior = state.SummaryFromSequence.HasValue && state.SummaryThroughSequence.HasValue ? state.RollingSummary : null;
        var history = state.LoadedHistory;
        var preliminary = _contextWindowBuilder.Build(history, prior, prior is null ? 0 : Count(prior), currentTokens, overhead);
        var firstLoaded = history.Count == 0 ? state.Record.NextMessageSequence ?? 0 : history[0].Sequence;
        var unseenHistory = prior is null ? state.Record.MessageCount > history.Count : firstLoaded > state.SummaryThroughSequence!.Value + 1;
        if (preliminary.OmittedMessageCount == 0 && !unseenHistory) return preliminary;
        var available = _contextOptions.MaxPromptTokens - currentTokens - overhead;
        var summaryBudget = Math.Min(_contextOptions.MaxSummaryTokens, available / 4);
        if (summaryBudget <= 0) return preliminary;
        var reserved = _contextWindowBuilder.Build(history, null, 0, currentTokens, checked(overhead + summaryBudget));
        var firstSelected = reserved.Messages.Count == 0 ? state.Record.NextMessageSequence ?? 0 : reserved.Messages[0].Sequence;
        var omitted = await _store.LoadSummarySourceAsync(state.Record.ConversationId, state.Context,
            prior is null ? null : state.SummaryThroughSequence, firstSelected, _contextOptions.MaxSummarySourceMessages, cancellationToken)
            ?? throw new ConversationNotFoundException();
        var summary = _summarizer.Build(omitted, prior, state.SummaryFromSequence, state.SummaryThroughSequence,
            _tokenCounter, summaryBudget);
        if (summary is null) return preliminary;
        state.SetSummary(summary.Text, summary.FromSequence, summary.ThroughSequence);
        return new ConversationContextWindow(summary.Text, reserved.Messages,
            checked(reserved.PromptTokenCount - summaryBudget + summary.TokenCount), history.Count - reserved.Messages.Count);
    }

    public int MaxPromptTokens => _contextOptions.MaxPromptTokens;
    public int ReservedOutputTokens => _contextOptions.ReservedOutputTokens;

    public Task BeginTurnAsync(ConversationTurnState state, string userMessage, CancellationToken cancellationToken) =>
        _store.BeginTurnAsync(state.Record.ConversationId, state.TurnId, userMessage,
            state.Record.ConcurrencyVersion, state.Context, state.Lease, cancellationToken);

    public Task RecordToolEvidenceAsync(ConversationTurnState state, ToolExecutionRecord execution, CancellationToken cancellationToken) =>
        _store.RecordToolEvidenceAsync(state.Record.ConversationId, state.TurnId, ToolExecutionEvidence.FromRecord(execution),
            state.Context, state.Lease, cancellationToken);

    public Task RecordApprovalEvidenceAsync(ConversationTurnState state, Guid approvalId, CancellationToken cancellationToken) =>
        _store.RecordApprovalEvidenceAsync(state.Record.ConversationId, state.TurnId, approvalId,
            state.Context, state.Lease, cancellationToken);

    private ConversationMessage Recount(ConversationMessage message)
    {
        if (message.TokenizerId == _tokenCounter.TokenizerId) return message;
        var count = Count(message.TurnId is null ? message.Content : JsonSerializer.Serialize(message.Parts));
        return message.TurnId is null
            ? new ConversationMessage(message.Sequence, message.Role, message.Content, message.CreatedAt, count, message.ToolName, tokenizerId: _tokenCounter.TokenizerId)
            : new ConversationMessage(message.Sequence, message.TurnId, message.Role, message.Parts, message.CreatedAt,
                count, _tokenCounter.TokenizerId, message.MessageId, message.TurnStatus,
                message.ApprovalIds.Count == 0 ? null : message.ApprovalIds);
    }

    private int Count(string text)
    {
        var count = _tokenCounter.CountTokens(text);
        if (count <= 0) throw new InvalidOperationException("The configured tokenizer returned an invalid token count.");
        return count;
    }

    private static IReadOnlyList<AssistantOutputMessage> InterruptedOutput(IReadOnlyList<ToolExecutionRecord> executions)
    {
        var output = new List<AssistantOutputMessage>();
        foreach (var execution in executions.DistinctBy(x => x.InvocationId))
        {
            var id = execution.ProviderCallId;
            output.Add(new AssistantOutputMessage(ConversationMessageRole.Assistant,
                [new ConversationContentPart(ConversationContentKind.ToolCall, "Tool call", id, execution.ToolName)]));
            output.Add(new AssistantOutputMessage(ConversationMessageRole.Tool,
                [new ConversationContentPart(ConversationContentKind.ToolResult, execution.Result.Status.ToString(), id, execution.ToolName)]));
        }
        return output;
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

}
