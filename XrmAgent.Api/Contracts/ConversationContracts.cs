using XrmAgent.Core.Models;

namespace XrmAgent.Api.Contracts;

/// <summary>Requests creation of an owner-bound conversation for an authorized environment.</summary>
public sealed class CreateConversationRequest
{
    /// <summary>Gets or sets the environment to bind to the new conversation.</summary>
    public string EnvironmentId { get; init; } = string.Empty;

    /// <summary>Gets or sets an optional caller-visible title for the new clean session.</summary>
    public string? Title { get; init; }
}

/// <summary>Returns safe conversation metadata without exposing serialized agent state.</summary>
public sealed class ConversationResponse
{
    /// <summary>Gets or sets the owner-bound conversation identifier.</summary>
    public string ConversationId { get; init; } = string.Empty;

    /// <summary>Gets or sets the environment bound to the conversation.</summary>
    public string EnvironmentId { get; init; } = string.Empty;

    /// <summary>Gets or sets the persistence schema version.</summary>
    public int SchemaVersion { get; init; }

    /// <summary>Gets or sets the optional caller-visible session title.</summary>
    public string? Title { get; init; }

    /// <summary>Gets or sets when the clean session was created.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Gets or sets when the session was last active.</summary>
    public DateTimeOffset LastActivityAt { get; init; }

    /// <summary>Gets or sets the transcript message count without returning its content.</summary>
    public int MessageCount { get; init; }
}

/// <summary>Returns a bounded page of owner-visible sessions.</summary>
public sealed class ConversationPageResponse
{
    /// <summary>Gets or sets session metadata ordered by the store's configured recency policy.</summary>
    public IReadOnlyList<ConversationResponse> Conversations { get; init; } = Array.Empty<ConversationResponse>();

    /// <summary>Gets or sets an opaque continuation token for the next page.</summary>
    public string? ContinuationToken { get; init; }
}

/// <summary>Returns a safe persisted transcript entry for an authorized conversation.</summary>
public sealed class ConversationMessageResponse
{
    /// <summary>Gets or sets the immutable sequence number within the conversation.</summary>
    public long Sequence { get; init; }

    /// <summary>Gets or sets the message source.</summary>
    public string Role { get; init; } = string.Empty;

    /// <summary>Gets or sets sanitized content retained for the session transcript.</summary>
    public string Content { get; init; } = string.Empty;

    /// <summary>Gets or sets when the message was created.</summary>
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>Gets or sets the originating tool name for a tool message.</summary>
    public string? ToolName { get; init; }
    public string? TurnId { get; init; }
    public string MessageId { get; init; } = string.Empty;
    public IReadOnlyList<ConversationContentPart> Parts { get; init; } = Array.Empty<ConversationContentPart>();
    public ConversationTurnStatus? TurnStatus { get; init; }
    public IReadOnlyList<Guid> ApprovalIds { get; init; } = Array.Empty<Guid>();
}

/// <summary>Returns a bounded page of history for an owner-visible session.</summary>
public sealed class ConversationHistoryPageResponse
{
    /// <summary>Gets or sets transcript entries in chronological order.</summary>
    public IReadOnlyList<ConversationMessageResponse> Messages { get; init; } = Array.Empty<ConversationMessageResponse>();

    /// <summary>Gets or sets an opaque continuation token for the next history page.</summary>
    public string? ContinuationToken { get; init; }
}
