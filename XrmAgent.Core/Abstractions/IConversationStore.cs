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
    /// Implementations use tokenizer-specific counts stored with each message. This operation
    /// avoids loading an unbounded transcript only to discard it before a model request.
    /// </remarks>
    Task<IReadOnlyList<ConversationMessage>?> LoadRecentHistoryAsync(
        string conversationId,
        PluginExecutionContext context,
        int maxTokens,
        CancellationToken cancellationToken = default);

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
    /// Implementations must reject a stale <paramref name="expectedVersion"/> so concurrent turns
    /// cannot overwrite each other's session state or transcript entries.
    /// </remarks>
    Task<ConversationRecord> SaveTurnAsync(
        ConversationRecord record,
        IReadOnlyList<ConversationMessage> appendedMessages,
        long expectedVersion,
        int maximumPersistedTokenCount,
        PluginExecutionContext context,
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
