namespace XrmAgent.Core.Models;

/// <summary>Persists one owner-bound conversation without sharing mutable agent session state.</summary>
public sealed class ConversationRecord
{
    [System.Text.Json.Serialization.JsonConstructor]
    public ConversationRecord(string conversationId, string tenantId, string ownerId, string environmentId,
        string serializedSession, int schemaVersion, long concurrencyVersion, string? title,
        DateTimeOffset createdAt, DateTimeOffset lastActivityAt, int messageCount, int persistedTokenCount,
        string? rollingSummary, int rollingSummaryTokenCount, long? nextMessageSequence, string? lastTurnId,
        ConversationTurnStatus? lastTurnStatus, string? tokenizerId, long? summaryThroughSequence, int transcriptSchemaVersion = 1,
        long? summaryFromSequence = null)
        : this(conversationId, tenantId, ownerId, environmentId, serializedSession, schemaVersion, concurrencyVersion,
            title, (DateTimeOffset?)createdAt, (DateTimeOffset?)lastActivityAt, messageCount, persistedTokenCount,
            rollingSummary, rollingSummaryTokenCount, nextMessageSequence, lastTurnId, lastTurnStatus,
            tokenizerId, summaryThroughSequence, transcriptSchemaVersion, summaryFromSequence) { }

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
        int rollingSummaryTokenCount = 0,
        long? nextMessageSequence = null,
        string? lastTurnId = null,
        ConversationTurnStatus? lastTurnStatus = null,
        string? tokenizerId = null,
        long? summaryThroughSequence = null,
        int transcriptSchemaVersion = 1,
        long? summaryFromSequence = null)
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
        if (nextMessageSequence < 0 || summaryThroughSequence < 0 || summaryFromSequence < 0 || transcriptSchemaVersion is < 1 or > 2)
            throw new ArgumentOutOfRangeException(nameof(nextMessageSequence));
        if ((lastTurnId is null) != (lastTurnStatus is null)) throw new ArgumentException("Turn ID and status must be supplied together.");
        if (lastTurnId is not null && (string.IsNullOrWhiteSpace(lastTurnId) || !Enum.IsDefined(lastTurnStatus!.Value)))
            throw new ArgumentException("Invalid turn ID or status.");
        if (nextMessageSequence.HasValue && (nextMessageSequence < messageCount || summaryThroughSequence >= nextMessageSequence))
            throw new ArgumentException("Transcript sequence metadata is inconsistent.");
        if (summaryFromSequence.HasValue && (!summaryThroughSequence.HasValue || summaryFromSequence > summaryThroughSequence))
            throw new ArgumentException("Summary provenance is inconsistent.");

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
        NextMessageSequence = nextMessageSequence;
        HasMonotonicSequence = nextMessageSequence.HasValue || messageCount == 0;
        LastTurnId = lastTurnId;
        LastTurnStatus = lastTurnStatus;
        TokenizerId = tokenizerId;
        SummaryThroughSequence = summaryThroughSequence;
        TranscriptSchemaVersion = transcriptSchemaVersion;
        SummaryFromSequence = summaryFromSequence;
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
    public long? NextMessageSequence { get; }
    public bool HasMonotonicSequence { get; }
    public string? LastTurnId { get; }
    public ConversationTurnStatus? LastTurnStatus { get; }
    public string? TokenizerId { get; }
    public long? SummaryThroughSequence { get; }
    public int TranscriptSchemaVersion { get; }
    public long? SummaryFromSequence { get; }
}
