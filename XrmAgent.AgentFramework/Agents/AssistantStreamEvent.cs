using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Agents;

/// <summary>Defines the safe event categories that can be sent by the chat streaming endpoint.</summary>
public enum AssistantStreamEventKind
{
    /// <summary>A user-visible piece of the assistant answer.</summary>
    Message,

    /// <summary>A sanitized tool outcome available for user-visible progress reporting.</summary>
    ToolResult,

    /// <summary>An operation is paused until a structured approval decision is made.</summary>
    ApprovalRequired,

    /// <summary>The assistant turn completed.</summary>
    Completed,
    Content
}

/// <summary>Represents one application-defined server-sent event.</summary>
public sealed class AssistantStreamEvent
{
    /// <summary>Creates a safe streaming event.</summary>
    public AssistantStreamEvent(
        AssistantStreamEventKind kind,
        string? message = null,
        ToolExecutionRecord? toolExecution = null,
        ApprovalRequest? approval = null,
        AssistantTurnResponse? response = null,
        string? contentMessageId = null,
        ConversationContentPart? contentPart = null)
    {
        Kind = kind;
        Message = message;
        ToolExecution = toolExecution;
        Approval = approval;
        Response = response;
        ContentMessageId = contentMessageId;
        ContentPart = contentPart;
    }

    /// <summary>Gets the application-defined event category.</summary>
    public AssistantStreamEventKind Kind { get; }

    /// <summary>Gets optional user-visible answer content.</summary>
    public string? Message { get; }

    /// <summary>Gets an optional sanitized tool result.</summary>
    public ToolExecutionRecord? ToolExecution { get; }

    /// <summary>Gets an optional pending approval record.</summary>
    public ApprovalRequest? Approval { get; }

    /// <summary>Gets the canonical response after a completed turn is persisted.</summary>
    public AssistantTurnResponse? Response { get; }
    public string? ContentMessageId { get; }
    public ConversationContentPart? ContentPart { get; }
}
