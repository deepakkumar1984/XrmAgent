using System.Text.Json.Serialization;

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
        string? toolName = null,
        string? turnId = null,
        string? tokenizerId = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        ArgumentException.ThrowIfNullOrWhiteSpace(content);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tokenCount);
        if (!Enum.IsDefined(role)) throw new ArgumentOutOfRangeException(nameof(role));

        Sequence = sequence;
        Role = role;
        Content = content;
        CreatedAt = createdAt;
        TokenCount = tokenCount;
        ToolName = toolName;
        TurnId = turnId;
        TokenizerId = tokenizerId;
        TurnStatus = ConversationTurnStatus.Completed;
        Parts = Array.AsReadOnly(new[] { new ConversationContentPart(ConversationContentKind.Text, content) });
        MessageId = Guid.NewGuid().ToString("N");
        ApprovalIds = Array.Empty<Guid>();
    }

    /// <summary>Creates a typed message for a version 2 transcript.</summary>
    [JsonConstructor]
    public ConversationMessage(long sequence, string turnId, ConversationMessageRole role,
        IReadOnlyList<ConversationContentPart> parts, DateTimeOffset createdAt, int tokenCount, string tokenizerId, string? messageId = null,
        ConversationTurnStatus turnStatus = ConversationTurnStatus.Completed, IReadOnlyList<Guid>? approvalIds = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sequence);
        ArgumentException.ThrowIfNullOrWhiteSpace(turnId);
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenizerId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tokenCount);
        ArgumentNullException.ThrowIfNull(parts);
        if (!Enum.IsDefined(turnStatus)) throw new ArgumentOutOfRangeException(nameof(turnStatus));
        if (approvalIds is not null && ((role != ConversationMessageRole.User && approvalIds.Count > 0) || approvalIds.Any(id => id == Guid.Empty) ||
            approvalIds.Distinct().Count() != approvalIds.Count)) throw new ArgumentException("Invalid turn approval IDs.");
        if (parts.Count == 0 || parts.Any(p => p is null) || parts.Select(p => p.PartId).Distinct(StringComparer.Ordinal).Count() != parts.Count)
            throw new ArgumentException("A message needs unique content parts.", nameof(parts));
        if (role == ConversationMessageRole.User && parts.Any(p => p.Kind != ConversationContentKind.Text) ||
            role == ConversationMessageRole.Tool && parts.Any(p => p.Kind != ConversationContentKind.ToolResult) ||
            role == ConversationMessageRole.Assistant && parts.Any(p => p.Kind == ConversationContentKind.ToolResult) ||
            !Enum.IsDefined(role)) throw new ArgumentException("Content does not match its role.");
        Sequence = sequence;
        TurnId = turnId;
        Role = role;
        Parts = Array.AsReadOnly(parts.ToArray());
        Content = string.Join("\n", Parts.Select(part => part.Text));
        ToolName = Parts.FirstOrDefault(part => part.Kind == ConversationContentKind.ToolResult)?.ToolName;
        CreatedAt = createdAt;
        TokenCount = tokenCount;
        TokenizerId = tokenizerId;
        MessageId = messageId ?? Guid.NewGuid().ToString("N");
        TurnStatus = turnStatus;
        ApprovalIds = Array.AsReadOnly((approvalIds ?? Array.Empty<Guid>()).ToArray());
        ArgumentException.ThrowIfNullOrWhiteSpace(MessageId);
        ConversationContentPart.ValidateIdentity(MessageId, nameof(messageId));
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

    public string? TurnId { get; }
    public string? TokenizerId { get; }
    public string MessageId { get; }
    public IReadOnlyList<ConversationContentPart> Parts { get; }
    public ConversationTurnStatus TurnStatus { get; }
    public IReadOnlyList<Guid> ApprovalIds { get; }
}
