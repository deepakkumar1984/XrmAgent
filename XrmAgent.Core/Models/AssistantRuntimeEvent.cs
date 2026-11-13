namespace XrmAgent.Core.Models;

/// <summary>Defines the safe runtime event categories exposed to streaming application layers.</summary>
public enum AssistantRuntimeEventKind
{
    /// <summary>A user-visible answer fragment.</summary>
    Message,

    /// <summary>A named, sanitized tool outcome.</summary>
    ToolExecution,

    /// <summary>A structured approval requirement.</summary>
    ApprovalRequired,

    /// <summary>The completed result whose session state may be persisted.</summary>
    Completed,

    /// <summary>A safe typed content fragment; thinking summaries must be explicitly displayable.</summary>
    Content
}

/// <summary>Represents one safe event emitted by an assistant runtime.</summary>
public sealed class AssistantRuntimeEvent
{
    private AssistantRuntimeEvent(
        AssistantRuntimeEventKind kind,
        string? message,
        ToolExecutionRecord? toolExecution,
        ApprovalRequest? approval,
        AssistantRuntimeResult? completedResult,
        string? contentMessageId = null,
        ConversationContentPart? contentPart = null)
    {
        Kind = kind;
        Message = message;
        ToolExecution = toolExecution;
        Approval = approval;
        CompletedResult = completedResult;
        ContentMessageId = contentMessageId;
        ContentPart = contentPart;
    }

    /// <summary>Gets the application-defined event category.</summary>
    public AssistantRuntimeEventKind Kind { get; }

    /// <summary>Gets a user-visible text fragment when <see cref="Kind"/> is <c>Message</c>.</summary>
    public string? Message { get; }

    /// <summary>Gets a named tool outcome when <see cref="Kind"/> is <c>ToolExecution</c>.</summary>
    public ToolExecutionRecord? ToolExecution { get; }

    /// <summary>Gets a pending approval when <see cref="Kind"/> is <c>ApprovalRequired</c>.</summary>
    public ApprovalRequest? Approval { get; }

    /// <summary>Gets the completed result when <see cref="Kind"/> is <c>Completed</c>.</summary>
    public AssistantRuntimeResult? CompletedResult { get; }
    public string? ContentMessageId { get; }
    public ConversationContentPart? ContentPart { get; }

    /// <summary>Creates a user-visible message event.</summary>
    public static AssistantRuntimeEvent MessageFragment(string message) =>
        new(AssistantRuntimeEventKind.Message, message, null, null, null);

    /// <summary>Creates a named tool-execution event.</summary>
    public static AssistantRuntimeEvent ToolOutcome(ToolExecutionRecord toolExecution) =>
        new(AssistantRuntimeEventKind.ToolExecution, null, toolExecution, null, null);

    /// <summary>Creates a structured approval event.</summary>
    public static AssistantRuntimeEvent ApprovalNeeded(ApprovalRequest approval) =>
        new(AssistantRuntimeEventKind.ApprovalRequired, null, null, approval, null);

    /// <summary>Creates the required final event for a successfully completed streamed turn.</summary>
    public static AssistantRuntimeEvent Completed(AssistantRuntimeResult result) =>
        new(AssistantRuntimeEventKind.Completed, null, null, null, result);

    public static AssistantRuntimeEvent Content(string messageId, ConversationContentPart part)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        ArgumentNullException.ThrowIfNull(part);
        ConversationContentPart.ValidateIdentity(messageId, nameof(messageId));
        return new(AssistantRuntimeEventKind.Content, null, null, null, null, messageId, part);
    }
}
