using XrmAgent.Core.Models;

namespace XrmAgent.Api.Contracts;

/// <summary>Contains safe output returned after a completed chat turn.</summary>
public sealed class ChatResponse
{
    /// <summary>Gets or sets the user-visible answer.</summary>
    public string Answer { get; init; } = string.Empty;

    /// <summary>Gets or sets the owner-bound conversation identifier.</summary>
    public string ConversationId { get; init; } = string.Empty;

    /// <summary>Gets or sets sanitized summaries of tool operations.</summary>
    public IReadOnlyList<ToolExecutionResponse> ExecutionResults { get; init; } = Array.Empty<ToolExecutionResponse>();

    /// <summary>Gets or sets approvals that require an explicit later decision.</summary>
    public IReadOnlyList<ApprovalResponse> PendingApprovals { get; init; } = Array.Empty<ApprovalResponse>();

    public IReadOnlyList<AssistantOutputMessage> Messages { get; init; } = Array.Empty<AssistantOutputMessage>();
    public ConversationTurnStatus CompletionStatus { get; init; } = ConversationTurnStatus.Completed;

    /// <summary>Gets or sets the correlation ID for safe support diagnostics.</summary>
    public string CorrelationId { get; init; } = string.Empty;
}

/// <summary>Public correlation and sanitized outcome for a single tool invocation.</summary>
public sealed class ToolExecutionResponse
{
    public string ToolName { get; init; } = string.Empty;
    public Guid InvocationId { get; init; }
    public string CallId { get; init; } = string.Empty;
    public ToolResult Result { get; init; } = new(ToolResultStatus.Failed);
}
