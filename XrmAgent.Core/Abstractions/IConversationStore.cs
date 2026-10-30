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
    /// Saves a conversation using optimistic concurrency and returns the persisted version.
    /// Pass <c>-1</c> as <paramref name="expectedVersion"/> only when creating a clean session.
    /// </summary>
    Task<ConversationRecord> SaveAsync(
        ConversationRecord record,
        long expectedVersion,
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
