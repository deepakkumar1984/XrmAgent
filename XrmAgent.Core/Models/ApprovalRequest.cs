namespace XrmAgent.Core.Models;

/// <summary>Represents an approval decision that is bound to one exact proposed operation.</summary>
public sealed class ApprovalRequest
{
    /// <summary>Creates an approval record with its caller, environment, and expiry boundaries.</summary>
    public ApprovalRequest(
        Guid approvalId,
        string invocationHash,
        string tenantId,
        string ownerId,
        string environmentId,
        DateTimeOffset expiresAt,
        ApprovalDecision decision,
        bool isConsumed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(invocationHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentId);

        ApprovalId = approvalId;
        InvocationHash = invocationHash;
        TenantId = tenantId;
        OwnerId = ownerId;
        EnvironmentId = environmentId;
        ExpiresAt = expiresAt;
        Decision = decision;
        IsConsumed = isConsumed;
    }

    /// <summary>Gets the approval record identifier.</summary>
    public Guid ApprovalId { get; }

    /// <summary>Gets the hash of the canonical tool name and arguments being approved.</summary>
    public string InvocationHash { get; }

    /// <summary>Gets the tenant allowed to use this approval.</summary>
    public string TenantId { get; }

    /// <summary>Gets the caller who owns this approval.</summary>
    public string OwnerId { get; }

    /// <summary>Gets the environment in which the operation may run.</summary>
    public string EnvironmentId { get; }

    /// <summary>Gets when the decision becomes invalid.</summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>Gets the current pending, approved, rejected, or expired decision.</summary>
    public ApprovalDecision Decision { get; }

    /// <summary>Gets whether an approved decision has already authorized an execution.</summary>
    public bool IsConsumed { get; }
}
