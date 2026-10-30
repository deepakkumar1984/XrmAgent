namespace XrmAgent.Core.Models;

/// <summary>Persists one owner-bound conversation without sharing mutable agent session state.</summary>
public sealed class ConversationRecord
{
    /// <summary>Creates a serialized conversation record for optimistic persistence.</summary>
    public ConversationRecord(
        string conversationId,
        string tenantId,
        string ownerId,
        string environmentId,
        string serializedSession,
        int schemaVersion,
        long concurrencyVersion,
        string? title = null,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? lastActivityAt = null,
        int messageCount = 0,
        int persistedTokenCount = 0,
        string? rollingSummary = null,
        int rollingSummaryTokenCount = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentId);
        ArgumentNullException.ThrowIfNull(serializedSession);
        ArgumentOutOfRangeException.ThrowIfNegative(schemaVersion);
        ArgumentOutOfRangeException.ThrowIfNegative(concurrencyVersion);
        ArgumentOutOfRangeException.ThrowIfNegative(messageCount);
        ArgumentOutOfRangeException.ThrowIfNegative(persistedTokenCount);
        ArgumentOutOfRangeException.ThrowIfNegative(rollingSummaryTokenCount);

        ConversationId = conversationId;
        TenantId = tenantId;
        OwnerId = ownerId;
        EnvironmentId = environmentId;
        SerializedSession = serializedSession;
        SchemaVersion = schemaVersion;
        ConcurrencyVersion = concurrencyVersion;
        Title = title;
        CreatedAt = createdAt ?? DateTimeOffset.UtcNow;
        LastActivityAt = lastActivityAt ?? CreatedAt;
        MessageCount = messageCount;
        PersistedTokenCount = persistedTokenCount;
        RollingSummary = rollingSummary;
        RollingSummaryTokenCount = rollingSummaryTokenCount;
    }

    /// <summary>Gets the conversation identifier.</summary>
    public string ConversationId { get; }

    /// <summary>Gets the tenant that owns the conversation.</summary>
    public string TenantId { get; }

    /// <summary>Gets the authenticated user or service principal that owns the conversation.</summary>
    public string OwnerId { get; }

    /// <summary>Gets the authorized environment bound to the conversation.</summary>
    public string EnvironmentId { get; }

    /// <summary>Gets the framework session payload serialized by the conversation service.</summary>
    public string SerializedSession { get; }

    /// <summary>Gets the payload schema version used to reject incompatible session formats.</summary>
    public int SchemaVersion { get; }

    /// <summary>Gets the optimistic-concurrency version assigned by the store.</summary>
    public long ConcurrencyVersion { get; }

    /// <summary>Gets the caller-visible session title, if one has been assigned.</summary>
    public string? Title { get; }

    /// <summary>Gets when the clean conversation session was created.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Gets when the transcript or session state last changed.</summary>
    public DateTimeOffset LastActivityAt { get; }

    /// <summary>Gets the number of persisted transcript messages without loading their content.</summary>
    public int MessageCount { get; }

    /// <summary>Gets the total token count of the persisted transcript for retention management.</summary>
    public int PersistedTokenCount { get; }

    /// <summary>
    /// Gets the bounded summary of older messages that no longer fit in the active context window.
    /// The full transcript remains available through the conversation store.
    /// </summary>
    public string? RollingSummary { get; }

    /// <summary>Gets the tokenizer-specific size of <see cref="RollingSummary"/>.</summary>
    public int RollingSummaryTokenCount { get; }
}
