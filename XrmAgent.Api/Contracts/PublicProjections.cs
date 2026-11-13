using XrmAgent.AgentFramework.Agents;
using XrmAgent.AgentFramework.Tools;
using XrmAgent.Core.Models;

namespace XrmAgent.Api.Contracts;

internal static class PublicProjections
{
    internal static ApprovalResponse Approval(ApprovalRequest approval) => new()
    {
        ApprovalId = approval.ApprovalId,
        Decision = approval.Decision,
        ExpiresAt = approval.ExpiresAt,
        IsConsumed = approval.IsConsumed
    };

    internal static ToolExecutionResponse Execution(ToolExecutionRecord execution, ToolResultSanitizer sanitizer) => new()
    {
        ToolName = execution.ToolName,
        InvocationId = execution.InvocationId,
        CallId = execution.ProviderCallId,
        Result = sanitizer.Sanitize(execution.Result)
    };

    internal static ChatResponse Chat(AssistantTurnResponse response, string correlationId, ToolResultSanitizer sanitizer) => new()
    {
        Answer = response.Answer,
        ConversationId = response.ConversationId,
        ExecutionResults = response.ExecutionResults.Select(execution => Execution(execution, sanitizer)).ToArray(),
        PendingApprovals = response.PendingApprovals.Select(Approval).ToArray(),
        Messages = response.Messages,
        CompletionStatus = response.CompletionStatus,
        CorrelationId = correlationId
    };
}
