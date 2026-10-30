using XrmAgent.Core.Models;

namespace XrmAgent.Api.Contracts;

/// <summary>Returns approval metadata that the approval owner may safely view.</summary>
public sealed class ApprovalResponse
{
    /// <summary>Gets or sets the approval identifier.</summary>
    public Guid ApprovalId { get; init; }

    /// <summary>Gets or sets the decision currently recorded for this approval.</summary>
    public ApprovalDecision Decision { get; init; }

    /// <summary>Gets or sets when the decision becomes invalid.</summary>
    public DateTimeOffset ExpiresAt { get; init; }

    /// <summary>Gets or sets whether the approval has already authorized an execution.</summary>
    public bool IsConsumed { get; init; }
}

/// <summary>Captures an explicit structured approval decision.</summary>
public sealed class ApprovalDecisionRequest
{
    /// <summary>Gets or sets the user's approval or rejection decision.</summary>
    public ApprovalDecision Decision { get; init; }
}
