namespace XrmAgent.Core.Models;

/// <summary>Provides list-friendly session metadata without exposing serialized state or transcript content.</summary>
public sealed class ConversationSummary
{
    /// <summary>Creates metadata used by the session list endpoint.</summary>
    public ConversationSummary(
        string conversationId,
        string environmentId,
        string? title,
        DateTimeOffset createdAt,
        DateTimeOffset lastActivityAt,
        int messageCount)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentId);
        ArgumentOutOfRangeException.ThrowIfNegative(messageCount);

        ConversationId = conversationId;
        EnvironmentId = environmentId;
        Title = title;
        CreatedAt = createdAt;
        LastActivityAt = lastActivityAt;
        MessageCount = messageCount;
    }

    /// <summary>Gets the owner-bound conversation identifier.</summary>
    public string ConversationId { get; }

    /// <summary>Gets the authorized environment bound to the conversation.</summary>
    public string EnvironmentId { get; }

    /// <summary>Gets the caller-visible title, if available.</summary>
    public string? Title { get; }

    /// <summary>Gets when the conversation was created.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Gets when the conversation was last active.</summary>
    public DateTimeOffset LastActivityAt { get; }

    /// <summary>Gets the transcript message count without returning transcript content.</summary>
    public int MessageCount { get; }
}
