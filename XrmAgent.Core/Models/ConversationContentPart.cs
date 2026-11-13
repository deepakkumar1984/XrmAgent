namespace XrmAgent.Core.Models;

/// <summary>Supported, displayable transcript content. Hidden provider reasoning is never a part.</summary>
public enum ConversationContentKind { Text, ThinkingSummary, ToolCall, ToolResult, Refusal }
public enum ConversationContentPhase { Progress, Final }

/// <summary>A safe, ordered part. Tool text must be a deliberately safe summary, never raw arguments.</summary>
public sealed class ConversationContentPart
{
    public ConversationContentPart(ConversationContentKind kind, string text, string? callId = null, string? toolName = null, string? partId = null,
        ConversationContentPhase? phase = null)
    {
        if (!Enum.IsDefined(kind)) throw new ArgumentOutOfRangeException(nameof(kind));
        // A provider may stream whitespace as its own valid text fragment.
        ArgumentException.ThrowIfNullOrEmpty(text);
        if (kind is ConversationContentKind.ToolCall or ConversationContentKind.ToolResult)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(callId);
            ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
            ValidateIdentity(callId, nameof(callId));
            if (toolName.Length > 256 || !toolName.All(character => char.IsAsciiLetterOrDigit(character) || character == '_'))
                throw new ArgumentException("Invalid tool name.", nameof(toolName));
        }
        else if (callId is not null || toolName is not null)
            throw new ArgumentException("Call metadata is only valid for tool content.");
        if (phase.HasValue && (kind != ConversationContentKind.Text || !Enum.IsDefined(phase.Value)))
            throw new ArgumentException("Only text supports a progress or final phase.");
        Kind = kind;
        Text = text;
        CallId = callId;
        ToolName = toolName;
        PartId = partId ?? Guid.NewGuid().ToString("N");
        Phase = phase;
        ArgumentException.ThrowIfNullOrWhiteSpace(PartId);
        ValidateIdentity(PartId, nameof(partId));
    }
    public ConversationContentKind Kind { get; }
    public string Text { get; }
    public string? CallId { get; }
    public string? ToolName { get; }
    public string PartId { get; }
    public ConversationContentPhase? Phase { get; }

    internal static void ValidateIdentity(string value, string parameterName)
    {
        if (value.Length > 256 || !value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' or ':'))
            throw new ArgumentException("Invalid content identity.", parameterName);
    }
}

/// <summary>A runtime-produced assistant or tool message, before sequence allocation.</summary>
public sealed class AssistantOutputMessage
{
    public AssistantOutputMessage(ConversationMessageRole role, IReadOnlyList<ConversationContentPart> parts, string? messageId = null)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (role is not (ConversationMessageRole.Assistant or ConversationMessageRole.Tool) || parts.Count == 0 ||
            parts.Any(p => p is null) || parts.Select(p => p.PartId).Distinct(StringComparer.Ordinal).Count() != parts.Count ||
            (role == ConversationMessageRole.Tool && parts.Any(p => p.Kind != ConversationContentKind.ToolResult)) ||
            (role == ConversationMessageRole.Assistant && parts.Any(p => p.Kind == ConversationContentKind.ToolResult)))
            throw new ArgumentException("Invalid output message or content parts.");
        Role = role;
        Parts = Array.AsReadOnly(parts.ToArray());
        MessageId = messageId ?? Guid.NewGuid().ToString("N");
        ArgumentException.ThrowIfNullOrWhiteSpace(MessageId);
        ConversationContentPart.ValidateIdentity(MessageId, nameof(messageId));
    }
    public ConversationMessageRole Role { get; }
    public IReadOnlyList<ConversationContentPart> Parts { get; }
    public string MessageId { get; }
}

public enum ConversationTurnStatus { Completed, Interrupted, TimedOut, Failed }
