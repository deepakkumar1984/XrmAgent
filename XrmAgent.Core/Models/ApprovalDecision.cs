namespace XrmAgent.Core.Models;

/// <summary>Represents the lifecycle decision for an approval-bound tool invocation.</summary>
public enum ApprovalDecision
{
    /// <summary>No decision has been recorded, so execution is prohibited.</summary>
    Pending,

    /// <summary>The owner approved the unchanged, still-valid operation.</summary>
    Approved,

    /// <summary>The owner rejected the requested operation.</summary>
    Rejected,

    /// <summary>The approval lifetime elapsed before it could be consumed.</summary>
    Expired
}
