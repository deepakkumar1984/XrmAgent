namespace XrmAgent.Core.Models;

/// <summary>Represents one immutable, persisted entry in an owner-bound chat transcript.</summary>
public sealed class ConversationMessage
{
    /// <summary>Creates a transcript entry whose token count was measured by the active model tokenizer.</summary>
    public ConversationMessage(
        long sequence,
        ConversationMessageRole role,
        string content,
        DateTimeOffset createdAt,
        int tokenCount,
        string? toolName = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tokenCount);

        Sequence = sequence;
        Role = role;
        Content = content;
        CreatedAt = createdAt;
        TokenCount = tokenCount;
        ToolName = toolName;
    }

    /// <summary>Gets the monotonically increasing sequence within one conversation.</summary>
    public long Sequence { get; }

    /// <summary>Gets the source of the message.</summary>
    public ConversationMessageRole Role { get; }

    /// <summary>Gets sanitized content retained for the conversation transcript.</summary>
    public string Content { get; }

    /// <summary>Gets when this message was created.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>Gets the token count measured with the tokenizer used to build the model context.</summary>
    public int TokenCount { get; }

    /// <summary>Gets the originating tool name for a tool message, when applicable.</summary>
    public string? ToolName { get; }
}
