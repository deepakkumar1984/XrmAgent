using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>Stores conversations within their tenant, owner, and environment boundary.</summary>
public interface IConversationStore
{
    /// <summary>
    /// Lists only conversations owned by the caller in the authorized environment.
    /// </summary>
    Task<ConversationPage> ListAsync(
        PluginExecutionContext context,
        int pageSize,
        string? continuationToken = null,
        CancellationToken cancellationToken = default);

    /// <summary>Loads a caller-owned conversation or returns <see langword="null"/> when absent.</summary>
    Task<ConversationRecord?> LoadAsync(
        string conversationId,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads a bounded transcript page only when the conversation belongs to the caller.
    /// </summary>
    Task<ConversationHistoryPage?> LoadHistoryAsync(
        string conversationId,
        PluginExecutionContext context,
        int pageSize,
        string? continuationToken = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the most recent contiguous history suffix that fits within a token budget.
    /// </summary>
    /// <remarks>
    /// Recalculate stale counts with the supplied tokenizer before applying the limit, and return
    /// whole turn groups. The first returned group must start with its user message.
    /// </remarks>
    Task<IReadOnlyList<ConversationMessage>?> LoadRecentHistoryAsync(
        string conversationId,
        PluginExecutionContext context,
        int maxTokens,
        ITextTokenCounter tokenCounter,
        CancellationToken cancellationToken = default);

    /// <summary>Loads a bounded chronological excerpt strictly between the supplied sequence boundaries.</summary>
    /// <remarks>Used only for explicitly lossy summary construction; never deletes or changes history.</remarks>
    Task<IReadOnlyList<ConversationMessage>?> LoadSummarySourceAsync(string conversationId, PluginExecutionContext context,
        long? afterSequence, long beforeSequence, int maxMessages, CancellationToken cancellationToken = default);

    /// <summary>
    /// Acquires exclusive ownership of a conversation before an assistant turn can invoke tools.
    /// </summary>
    /// <returns>
    /// A lease that must be asynchronously disposed after the atomic turn save, or
    /// <see langword="null"/> when another turn already owns the conversation.
    /// </returns>
    Task<IConversationTurnLease?> TryAcquireTurnLeaseAsync(
        string conversationId,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>Atomically converts an abandoned prior-fence journal into an interrupted turn.</summary>
    /// <remarks>Must verify the current owner and lease fence in the same transaction. Return the current
    /// record unchanged when no abandoned journal exists; never recover a journal from the live fence.</remarks>
    Task<ConversationRecord> RecoverAbandonedTurnAsync(string conversationId, PluginExecutionContext context,
        IConversationTurnLease lease, ITextTokenCounter tokenCounter, int maximumPersistedTokenCount,
        CancellationToken cancellationToken = default);

    /// <summary>Durably records a started turn before any model request or tool call.</summary>
    Task BeginTurnAsync(string conversationId, string turnId, string userMessage, long expectedVersion,
        PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default);

    /// <summary>Durably records a returned tool outcome without raw arguments or result data.</summary>
    /// <remarks>The store checks the owner, current unexpired fence and active turn. Repeating identical
    /// evidence is idempotent; reusing an invocation ID with different evidence fails.</remarks>
    Task RecordToolEvidenceAsync(string conversationId, string turnId, ToolExecutionEvidence evidence,
        PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default);

    /// <summary>Durably associates a public approval ID with the active turn.</summary>
    Task RecordApprovalEvidenceAsync(string conversationId, string turnId, Guid approvalId,
        PluginExecutionContext context, IConversationTurnLease lease, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a conversation using optimistic concurrency and returns the persisted version.
    /// Pass <c>-1</c> as <paramref name="expectedVersion"/> only when creating a clean session.
    /// </summary>
    Task<ConversationRecord> SaveAsync(
        ConversationRecord record,
        long expectedVersion,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Atomically appends transcript entries and saves the updated conversation session.
    /// </summary>
    /// <remarks>
    /// In one transaction, implementations must verify owner, expected version, unexpired lease
    /// and fencing token, allocate/check monotonic sequences, append messages, and update the record.
    /// An expired or superseded fence must never commit, even if the version is unchanged. When
    /// tokenizer identity changes, recalculate retained-message and summary counts atomically
    /// before applying retention and writing the aggregate persisted-token count. A successfully
    /// committed turn must close its matching journal in this same transaction.
    /// </remarks>
    Task<ConversationRecord> SaveTurnAsync(
        ConversationRecord record,
        IReadOnlyList<ConversationMessage> appendedMessages,
        long expectedVersion,
        int maximumPersistedTokenCount,
        PluginExecutionContext context,
        IConversationTurnLease lease,
        ITextTokenCounter tokenCounter,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a conversation within the supplied caller and environment boundary.
    /// </summary>
    /// <returns><see langword="true"/> when a matching record was deleted.</returns>
    Task<bool> DeleteAsync(
        string conversationId,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);
}
