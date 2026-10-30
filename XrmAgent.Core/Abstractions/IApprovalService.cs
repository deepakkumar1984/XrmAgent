using XrmAgent.Core.Models;

namespace XrmAgent.Core.Abstractions;

/// <summary>Obtains an approval decision bound to one exact invocation and environment.</summary>
public interface IApprovalService
{
    /// <summary>Gets pending approval records owned by the authenticated caller.</summary>
    Task<IReadOnlyList<ApprovalRequest>> GetPendingAsync(
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records an explicit approval or rejection after validating ownership, expiry, and policy.
    /// </summary>
    Task<ApprovalRequest> DecideAsync(
        Guid approvalId,
        ApprovalDecision decision,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns an approval record whose decision is tied to canonical invocation arguments.
    /// A pending decision means the tool must not execute.
    /// </summary>
    Task<ApprovalRequest> RequireApprovalAsync(
        ToolInvocation invocation,
        PluginExecutionContext context,
        CancellationToken cancellationToken = default);
}
