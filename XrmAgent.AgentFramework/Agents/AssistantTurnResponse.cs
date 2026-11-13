using XrmAgent.Core.Models;

namespace XrmAgent.AgentFramework.Agents;

/// <summary>Contains safe, API-neutral output from a completed assistant turn.</summary>
public sealed class AssistantTurnResponse
{
    /// <summary>Creates a response with bounded execution summaries and pending approvals.</summary>
    public AssistantTurnResponse(
        string answer,
        string conversationId,
        IReadOnlyList<ToolExecutionRecord>? executionResults = null,
        IReadOnlyList<ApprovalRequest>? pendingApprovals = null,
        IReadOnlyList<AssistantOutputMessage>? messages = null)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);

        Answer = answer;
        ConversationId = conversationId;
        ExecutionResults = Array.AsReadOnly((executionResults ?? Array.Empty<ToolExecutionRecord>()).ToArray());
        PendingApprovals = Array.AsReadOnly((pendingApprovals ?? Array.Empty<ApprovalRequest>()).ToArray());
        Messages = Array.AsReadOnly((messages ?? Array.Empty<AssistantOutputMessage>()).ToArray());
    }

    /// <summary>Gets the model's final user-visible answer.</summary>
    public string Answer { get; }

    /// <summary>Gets the owner-bound conversation identifier.</summary>
    public string ConversationId { get; }

    /// <summary>Gets sanitized summaries of attempted tool operations.</summary>
    public IReadOnlyList<ToolExecutionRecord> ExecutionResults { get; }

    /// <summary>Gets approval records that require a later structured user decision.</summary>
    public IReadOnlyList<ApprovalRequest> PendingApprovals { get; }
    public IReadOnlyList<AssistantOutputMessage> Messages { get; }
    public ConversationTurnStatus CompletionStatus => ConversationTurnStatus.Completed;
}
